using System.Runtime.InteropServices;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Data.Textures;
using OpenTK.Mathematics;

namespace FortnitePorting.Rendering.Renderers;

public readonly record struct VfxBillboardEmitter(
    Vector3 PositionMeters,
    Vector3 ColorSrgb,
    Vector2 SubImageSize,
    string? SpriteTexturePath,
    int Kind,
    float BaseScaleMeters,
    float SpreadMeters,
    int ParticlesPerEmitter,
    bool IsAdditive,
    float EmissiveGain = 1.0f,
    float Opacity = 1.0f,
    float RateScale = 1.0f,
    float StretchAspect = 1.0f);

/// <summary>
/// Ultra-lightweight GPU-instanced Niagara billboard sprite renderer (0% Niagara VM cost).
/// Reads real UNiagaraSpriteRendererProperties metadata (Material texture, SubImageSize, tint)
/// and animates all particles purely inside niagara_billboard.vert in ~2-6 draw calls total!
/// </summary>
public sealed class NiagaraBillboardRenderer
{
    public const int MaxTotalParticles = 4096;

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceData
    {
        public Vector4 PosScale;     // xyz = pos, w = size
        public Vector4 ColorKind;    // rgb = tint, w = kind
        public Vector4 SubUvPhase;   // xy = cols/rows, z = phase seed, w = spread
        public Vector4 ExtraParams;  // x = emissiveGain, y = opacity, z = rateScale, w = stretchAspect
    }

    private sealed class SpriteBatch
    {
        public Texture2D? Texture;
        public string? TexturePath;
        public Vector2 SubUv;
        public bool IsAdditive;
        public readonly List<InstanceData> Instances = [];
        public int Vao;
        public int InstanceVbo;
        public int InstanceCount;
    }

    private static readonly float[] QuadVerts =
    [
        -0.5f, -0.5f,
         0.5f, -0.5f,
         0.5f,  0.5f,
        -0.5f, -0.5f,
         0.5f,  0.5f,
        -0.5f,  0.5f
    ];

    private int _quadVbo;
    private ShaderProgram? _shader;
    private readonly List<SpriteBatch> _batches = [];
    private readonly List<VfxBillboardEmitter> _pendingEmitters = [];
    private bool _dirty;

    public int ActiveEmitterCount { get; private set; }
    public int ActiveParticleCount { get; private set; }
    public int BatchDrawCalls => _batches.Count;
    public int PendingEmitterCount { get { lock (_pendingEmitters) return _pendingEmitters.Count; } }
    public bool IsDirty => _dirty;

    public void MarkDirty()
    {
        lock (_pendingEmitters)
        {
            if (_pendingEmitters.Count > 0)
                _dirty = true;
        }
    }

    public void AddEmitters(IReadOnlyList<VfxBillboardEmitter> emitters)
    {
        if (emitters.Count == 0) return;
        lock (_pendingEmitters)
        {
            _pendingEmitters.AddRange(emitters);
            _dirty = true;
        }
    }

    public void Clear()
    {
        lock (_pendingEmitters)
        {
            _pendingEmitters.Clear();
            _dirty = false;
        }
        ActiveEmitterCount = 0;
        ActiveParticleCount = 0;
        ReleaseGpuBatches();
    }

    private void ReleaseGpuBatches()
    {
        foreach (var b in _batches)
        {
            if (b.InstanceVbo != 0) GL.DeleteBuffer(b.InstanceVbo);
            if (b.Vao != 0) GL.DeleteVertexArray(b.Vao);
        }
        _batches.Clear();
    }

    public void ReleaseAll()
    {
        Clear();
        if (_quadVbo != 0)
        {
            GL.DeleteBuffer(_quadVbo);
            _quadVbo = 0;
        }
        _shader = null;
    }

    private void RebuildGpuBatchesOnGlThread()
    {
        List<VfxBillboardEmitter> snapshot;
        lock (_pendingEmitters)
        {
            if (!_dirty) return;
            _dirty = false;
            snapshot = new List<VfxBillboardEmitter>(_pendingEmitters);
        }

        ReleaseGpuBatches();
        if (snapshot.Count == 0)
        {
            ActiveEmitterCount = 0;
            ActiveParticleCount = 0;
            return;
        }

        if (_quadVbo == 0)
        {
            _quadVbo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, _quadVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, QuadVerts.Length * sizeof(float), QuadVerts, BufferUsage.StaticDraw);
        }

        var batchLookup = new Dictionary<(string TexKey, int Cols, int Rows, bool Additive), SpriteBatch>(8);
        var totalParticles = 0;
        var usedEmitters = 0;

        for (var ei = 0; ei < snapshot.Count && totalParticles < MaxTotalParticles; ei++)
        {
            var e = snapshot[ei];
            var cols = Math.Max(1, (int)MathF.Round(e.SubImageSize.X));
            var rows = Math.Max(1, (int)MathF.Round(e.SubImageSize.Y));
            var texKey = e.SpriteTexturePath ?? string.Empty;
            var key = (texKey, cols, rows, e.IsAdditive);

            if (!batchLookup.TryGetValue(key, out var batch))
            {
                Texture2D? tex = null;
                if (!string.IsNullOrEmpty(e.SpriteTexturePath))
                    TextureCache.TryGetOrCreateByPath(e.SpriteTexturePath, rejectNonDiffuse: false, out tex, 512);

                batch = new SpriteBatch
                {
                    Texture = tex,
                    TexturePath = e.SpriteTexturePath,
                    SubUv = new Vector2(cols, rows),
                    IsAdditive = e.IsAdditive
                };
                batchLookup[key] = batch;
                _batches.Add(batch);
            }

            var count = Math.Clamp(e.ParticlesPerEmitter, 2, 36);
            if (totalParticles + count > MaxTotalParticles)
                count = MaxTotalParticles - totalParticles;

            // Deterministic Golden-Ratio hash seed per emitter & particle so visuals are stable across frames
            var emitterSeed = (ei * 0.61803398875f) % 1f;
            for (var pi = 0; pi < count; pi++)
            {
                var seed = (emitterSeed + pi / (float)count + ((pi * 0.381966f) % 0.13f)) % 1f;
                batch.Instances.Add(new InstanceData
                {
                    PosScale = new Vector4(e.PositionMeters, Math.Max(e.BaseScaleMeters, 0.25f)),
                    ColorKind = new Vector4(e.ColorSrgb, e.Kind),
                    SubUvPhase = new Vector4(cols, rows, seed, Math.Max(e.SpreadMeters, 0.5f)),
                    ExtraParams = new Vector4(
                        Math.Clamp(e.EmissiveGain, 0.2f, 4.0f),
                        Math.Clamp(e.Opacity, 0.1f, 2.0f),
                        Math.Clamp(e.RateScale, 0.25f, 3.0f),
                        Math.Clamp(e.StretchAspect, 0.5f, 4.0f))
                });
            }

            totalParticles += count;
            usedEmitters++;
        }

        foreach (var b in _batches)
        {
            if (b.Instances.Count == 0) continue;
            var arr = CollectionsMarshal.AsSpan(b.Instances);
            b.InstanceCount = arr.Length;
            b.Vao = GL.GenVertexArray();
            b.InstanceVbo = GL.GenBuffer();

            GL.BindVertexArray(b.Vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _quadVbo);
            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, 2 * sizeof(float), 0);

            GL.BindBuffer(BufferTarget.ArrayBuffer, b.InstanceVbo);
            var stride = Marshal.SizeOf<InstanceData>();
            GL.BufferData(BufferTarget.ArrayBuffer, arr.Length * stride, ref arr[0], BufferUsage.StaticDraw);

            GL.EnableVertexAttribArray(1);
            GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, stride, 0);
            GL.VertexAttribDivisor(1, 1);

            GL.EnableVertexAttribArray(2);
            GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, 16);
            GL.VertexAttribDivisor(2, 1);

            GL.EnableVertexAttribArray(3);
            GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, stride, 32);
            GL.VertexAttribDivisor(3, 1);

            GL.EnableVertexAttribArray(4);
            GL.VertexAttribPointer(4, 4, VertexAttribPointerType.Float, false, stride, 48);
            GL.VertexAttribDivisor(4, 1);

            b.Instances.Clear(); // free CPU list once uploaded to GPU!
        }

        // Always render alpha-blended smoke/mist/splash batches before additive fire/glow batches!
        _batches.Sort((a, b) => a.IsAdditive.CompareTo(b.IsAdditive));
        GL.BindVertexArray(0);
        ActiveEmitterCount = usedEmitters;
        ActiveParticleCount = totalParticles;
    }

    public int Render(CameraComponent camera, float timeSec)
    {
        var settings = Scene.CurrentRenderSettings;
        if (!settings.ShowVfxParticles) return 0;

        if (_dirty)
            RebuildGpuBatchesOnGlThread();
        if (_batches.Count == 0) return 0;

        if (_shader is null)
        {
            _shader = ShaderProgram.GetOrCreate("niagara_billboard");
            _shader.Generate();
            _shader.Link();
        }
        else if (!_shader.IsLinked)
        {
            _shader.Generate();
            _shader.Link();
        }
        _shader.Use();

        var view = camera.ViewMatrix();
        var proj = camera.ProjectionMatrix();
        var camRight = new Vector3(view.M11, view.M21, view.M31);
        var camUp = new Vector3(view.M12, view.M22, view.M32);

        _shader.SetMatrix4("uView", view);
        _shader.SetMatrix4("uProjection", proj);
        _shader.SetUniform3("uCamRight", camRight);
        _shader.SetUniform3("uCamUp", camUp);
        _shader.SetUniform3("uCamPos", camera.Transform.Position);
        _shader.SetUniform("uTime", timeSec);
        _shader.SetUniform("uLightIntensity", settings.LightIntensity);
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;
        _shader.SetUniform("uViewMode", (int)settings.ViewMode);
        _shader.SetUniform("uSpriteTex", 0);
        if (Scene.ActiveSceneFramebuffer is { IsReady: true, HasValidSsrCopy: true } sceneFbo)
        {
            sceneFbo.BindSsrTextures(Scene.SsrColorTextureUnitIndex, Scene.SsrDepthTextureUnitIndex);
            _shader.SetUniform("uSceneDepthTex", Scene.SsrDepthTextureUnitIndex);
            _shader.SetUniform("uHasSceneDepth", 1);
            _shader.SetUniform2("uViewportSize", new Vector2(sceneFbo.Width, sceneFbo.Height));
            _shader.SetUniform2("uCameraNearFar", new Vector2(camera.EffectiveNear, camera.EffectiveFar));
        }
        else
        {
            _shader.SetUniform("uHasSceneDepth", 0);
        }

        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(isOverdraw ? (settings.WireframeUseCulling ? DepthFunction.Lequal : DepthFunction.Always) : DepthFunction.Less);
        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.Blend);
        GL.DepthMask(false);

        var draws = 0;
        for (var i = 0; i < _batches.Count; i++)
        {
            var b = _batches[i];
            if (b.Vao == 0 || b.InstanceCount <= 0) continue;

            if (isOverdraw)
                GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
            else if (b.IsAdditive)
                GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.One, BlendingFactor.Zero, BlendingFactor.One);
            else
                GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.One);

            var hasTex = b.Texture is { TextureHandle: > 0 };
            _shader.SetUniform("uHasSpriteTex", hasTex ? 1 : 0);
            _shader.SetUniform("uIsAdditive", b.IsAdditive ? 1 : 0);
            _shader.SetUniform2("uSubUv", b.SubUv);
            if (hasTex)
                b.Texture!.Bind(TextureUnit.Texture0);

            GL.BindVertexArray(b.Vao);
            GL.DrawArraysInstanced(PrimitiveType.Triangles, 0, 6, b.InstanceCount);
            draws++;
        }

        GL.BindVertexArray(0);
        GL.DepthMask(true);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.Disable(EnableCap.Blend);
        if (settings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
        Texture.InvalidateUnit(TextureUnit.Texture0);
        return draws;
    }
}
