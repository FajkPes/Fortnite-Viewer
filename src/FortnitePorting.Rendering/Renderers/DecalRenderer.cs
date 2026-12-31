using System.Runtime.InteropServices;
using CUE4Parse.UE4.Assets.Exports.Material;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Data.Textures;
using OpenTK.Mathematics;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Renderers;

public readonly record struct DeferredDecalEntry(
    Transform WorldTransform,
    Vector3 HalfSizeMetersUe, // (DecalSize.X, DecalSize.Y, DecalSize.Z) * 0.01f in UE axis order
    string MaterialPath,
    int SortOrder,
    UMaterialInterface? MaterialObject = null);

/// <summary>
/// Screen-space depth-projected UE5 Deferred Decal renderer using the existing opaque uSceneDepthTex.
/// Projects real UDecalComponent materials cleanly onto walls, floors, slopes, rocks, and roads with zero Z-fighting.
/// </summary>
public sealed class DecalRenderer
{
    public const int MaxDecalsPerFrame = 160;
    public const float MaxDrawDistanceMeters = 240f;

    private sealed class ResolvedDecal
    {
        public required Matrix4 Model;
        public required Matrix4 InvModel;
        public required Vector3 Center;
        public required float Radius;
        public required string MaterialPath;
        public required int SortOrder;
        public UMaterialInterface? MaterialObject;
        public RenderMaterial? Material;
        public bool MaterialResolved;
    }

    private static readonly float[] UnitCubeVerts =
    [
        -1f, -1f, -1f,  1f, -1f, -1f,  1f,  1f, -1f, -1f,  1f, -1f,
        -1f, -1f,  1f,  1f, -1f,  1f,  1f,  1f,  1f, -1f,  1f,  1f
    ];

    private static readonly uint[] UnitCubeIndices =
    [
        0, 2, 1, 0, 3, 2, // -Z
        4, 5, 6, 4, 6, 7, // +Z
        0, 1, 5, 0, 5, 4, // -Y
        3, 6, 2, 3, 7, 6, // +Y
        0, 4, 7, 0, 7, 3, // -X
        1, 2, 6, 1, 6, 5  // +X
    ];

    private int _vao;
    private int _vbo;
    private int _ebo;
    private ShaderProgram? _shader;
    private readonly List<DeferredDecalEntry> _pending = [];
    private readonly List<ResolvedDecal> _decals = [];
    private readonly List<(ResolvedDecal Decal, float DistSq)> _visibleScratch = [];
    private bool _dirty;

    public int ActiveDecalCount => _decals.Count;
    public int LastDrawCalls { get; private set; }
    public int LastRenderedCount { get; private set; }
    public int LastVisibleCount { get; private set; }
    public string BuildDiagnosticSummary(Vector3 camPos, int maxItems = 12)
    {
        var sb = new System.Text.StringBuilder();
        var count = Math.Min(_decals.Count, maxItems);
        sb.Append($"Total={_decals.Count} Visible={LastVisibleCount} Drawn={LastRenderedCount}");
        for (var i = 0; i < count; i++)
        {
            var d = _decals[i];
            var dist = (d.Center - camPos).Length;
            var mat = d.Material;
            var diff = mat?.Diffuse[0];
            var op = mat?.OpacityMask;
            var name = d.MaterialPath.Contains('.') ? d.MaterialPath[(d.MaterialPath.LastIndexOf('.') + 1)..] : d.MaterialPath;
            var resolvedTag = mat is not null && !string.Equals(mat.SourceName, name, StringComparison.OrdinalIgnoreCase)
                ? $"({mat.SourceName})"
                : string.Empty;
            sb.Append($" | [{i}] {name}{resolvedTag} d={dist:0.0}m r={d.Radius:0.0}m res={d.MaterialResolved} proxy={mat?.IsShadowProxy} diff={diff?.Width ?? 0}x{diff?.Height ?? 0} op={op?.Width ?? 0}x{op?.Height ?? 0}");
        }
        return sb.ToString();
    }

    public void AddDecals(IReadOnlyList<DeferredDecalEntry> decals)
    {
        if (decals.Count == 0) return;
        lock (_pending)
        {
            _pending.AddRange(decals);
            _dirty = true;
        }
    }

    public void Clear()
    {
        lock (_pending)
        {
            _pending.Clear();
            _dirty = false;
        }
        _decals.Clear();
        _visibleScratch.Clear();
        LastDrawCalls = 0;
        LastRenderedCount = 0;
    }

    public void ReleaseAll()
    {
        Clear();
        if (_ebo != 0) { GL.DeleteBuffer(_ebo); _ebo = 0; }
        if (_vbo != 0) { GL.DeleteBuffer(_vbo); _vbo = 0; }
        if (_vao != 0) { GL.DeleteVertexArray(_vao); _vao = 0; }
        _shader = null;
    }

    private void FlushPendingOnGlThread()
    {
        List<DeferredDecalEntry> snapshot;
        lock (_pending)
        {
            if (!_dirty) return;
            _dirty = false;
            snapshot = new List<DeferredDecalEntry>(_pending);
            _pending.Clear();
        }

        if (_vao == 0)
        {
            _vao = GL.GenVertexArray();
            _vbo = GL.GenBuffer();
            _ebo = GL.GenBuffer();

            GL.BindVertexArray(_vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, UnitCubeVerts.Length * sizeof(float), UnitCubeVerts, BufferUsage.StaticDraw);
            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), 0);

            GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
            GL.BufferData(BufferTarget.ElementArrayBuffer, UnitCubeIndices.Length * sizeof(uint), UnitCubeIndices, BufferUsage.StaticDraw);
            GL.BindVertexArray(0);
        }

        for (var i = 0; i < snapshot.Count; i++)
        {
            var e = snapshot[i];
            var xf = e.WorldTransform;
            // UE5 Transform.cs maps (X, Y, Z) -> GL (X, Z, Y)
            var halfGl = new Vector3(
                MathF.Max(MathF.Abs(e.HalfSizeMetersUe.X * xf.Scale.X), 0.08f),
                MathF.Max(MathF.Abs(e.HalfSizeMetersUe.Z * xf.Scale.Y), 0.08f),
                MathF.Max(MathF.Abs(e.HalfSizeMetersUe.Y * xf.Scale.Z), 0.08f));

            var model = Matrix4.CreateScale(halfGl)
                        * Matrix4.CreateFromQuaternion(xf.Rotation)
                        * Matrix4.CreateTranslation(xf.Position);
            if (MathF.Abs(model.Determinant) < 1e-6f) continue;

            _decals.Add(new ResolvedDecal
            {
                Model = model,
                InvModel = Matrix4.Invert(model),
                Center = xf.Position,
                Radius = halfGl.Length,
                MaterialPath = e.MaterialPath,
                SortOrder = e.SortOrder,
                MaterialObject = e.MaterialObject
            });
        }
    }

    public int Render(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        if (!settings.UseTextures || settings.ViewMode is not (ERenderViewMode.Lit or ERenderViewMode.Unlit))
            return 0;

        if (_dirty)
            FlushPendingOnGlThread();
        if (_decals.Count == 0 || _vao == 0)
            return 0;

        var fbo = Scene.ActiveSceneFramebuffer;
        if (fbo is not { IsReady: true }) return 0;
        if (!fbo.HasValidSsrCopy)
            fbo.CopyOpaqueToSsrTextures();
        if (!fbo.HasValidSsrCopy) return 0;

        var camPos = camera.WorldPosition;
        _visibleScratch.Clear();
        for (var i = 0; i < _decals.Count; i++)
        {
            var d = _decals[i];
            var maxD = MaxDrawDistanceMeters + d.Radius;
            var distSq = (d.Center - camPos).LengthSquared;
            if (distSq > maxD * maxD) continue;
            _visibleScratch.Add((d, distSq));
        }

        if (_visibleScratch.Count == 0)
        {
            LastDrawCalls = 0;
            LastRenderedCount = 0;
            LastVisibleCount = 0;
            return 0;
        }
        LastVisibleCount = _visibleScratch.Count;

        if (_visibleScratch.Count > MaxDecalsPerFrame)
        {
            _visibleScratch.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
            _visibleScratch.RemoveRange(MaxDecalsPerFrame, _visibleScratch.Count - MaxDecalsPerFrame);
        }
        _visibleScratch.Sort((a, b) =>
        {
            var so = a.Decal.SortOrder.CompareTo(b.Decal.SortOrder);
            return so != 0 ? so : b.DistSq.CompareTo(a.DistSq);
        });

        if (_shader is null)
        {
            _shader = ShaderProgram.GetOrCreate("decal");
            _shader.Generate();
            _shader.Link();
        }
        else if (!_shader.IsLinked)
        {
            _shader.Generate();
            _shader.Link();
        }
        if (!_shader.IsLinked) return 0;

        var view = camera.ViewMatrix();
        var proj = camera.ProjectionMatrix();
        var vp = view * proj;
        if (MathF.Abs(vp.Determinant) < 1e-8f) return 0;
        var invVp = Matrix4.Invert(vp);

        _shader.Use();
        _shader.SetMatrix4("uViewProj", vp);
        _shader.SetMatrix4("uInvViewProj", invVp);
        _shader.SetUniform2("uViewportSize", new Vector2(fbo.Width, fbo.Height));
        _shader.SetUniform("uSceneDepthTex", Scene.SsrDepthTextureUnitIndex);
        _shader.SetUniform("uDiffuseTex", 0);
        _shader.SetUniform("uOpacityTex", 1);
        _shader.SetUniform("uLightIntensity", settings.LightIntensity);
        _shader.SetUniform("uUnlitMode", settings.ViewMode == ERenderViewMode.Unlit ? 1 : 0);
        _shader.SetUniform("uHdrActive", Scene.IsHdrActive ? 1 : 0);

        fbo.BindSsrTextures(Scene.SsrColorTextureUnitIndex, Scene.SsrDepthTextureUnitIndex);

        GL.Enable(EnableCap.Blend);
        GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.One);
        GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(false);
        // Draw back faces of the decal volume so projecting works cleanly even when the camera enters the box!
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(TriangleFace.Front);
        GL.BindVertexArray(_vao);

        var draws = 0;
        var defaultDiff = RenderMaterial.DefaultDiffuse.Value;
        var isAdditiveState = false;
        var materialBudget = 24; // avoid stalling frames when first loading decals

        for (var i = 0; i < _visibleScratch.Count; i++)
        {
            var d = _visibleScratch[i].Decal;
            if (!d.MaterialResolved && materialBudget > 0)
            {
                d.MaterialResolved = true;
                materialBudget--;
                if (MaterialCache.TryGetOrCreateByPath(d.MaterialPath, out var loadedMat) && loadedMat is not null)
                    d.Material = loadedMat;
                else if (d.MaterialObject is not null)
                    d.Material = MaterialCache.GetOrCreate(d.MaterialObject);
                d.MaterialObject = null;
            }
            var mat = d.Material;
            if (mat is null || mat.IsShadowProxy) continue;
            var diff = mat.Diffuse[0];
            var hasDiff = diff is not null && !ReferenceEquals(diff, defaultDiff) && (diff.Width > 1 || diff.Height > 1);
            var op = mat.OpacityMask;
            var hasOp = op is not null && (op.Width > 1 || op.Height > 1);
            if (!hasDiff && !hasOp) continue;

            if (mat.IsAdditive != isAdditiveState)
            {
                isAdditiveState = mat.IsAdditive;
                if (isAdditiveState)
                    GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.One, BlendingFactor.Zero, BlendingFactor.One);
                else
                    GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.One);
            }

            _shader.SetMatrix4("uModel", d.Model);
            _shader.SetMatrix4("uInvModel", d.InvModel);
            _shader.SetUniform3("uTint", mat.BaseColorTint);
            _shader.SetUniform("uHasDiffuse", hasDiff ? 1 : 0);
            _shader.SetUniform("uHasOpacity", hasOp ? 1 : 0);
            _shader.SetUniform("uOpacityChannel", Math.Clamp(mat.OpacityMaskChannel, 0, 3));
            _shader.SetUniform("uIsAdditive", mat.IsAdditive ? 1 : 0);
            if (hasDiff) diff!.Bind(TextureUnit.Texture0);
            if (hasOp) op!.Bind(TextureUnit.Texture1);

            GL.DrawElements(PrimitiveType.Triangles, UnitCubeIndices.Length, DrawElementsType.UnsignedInt, IntPtr.Zero);
            draws++;
        }

        GL.BindVertexArray(0);
        GL.CullFace(TriangleFace.Back);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.Disable(EnableCap.Blend);
        if (!settings.BackfaceCulling)
            GL.Disable(EnableCap.CullFace);
        Texture.InvalidateUnit(TextureUnit.Texture0);
        Texture.InvalidateUnit(TextureUnit.Texture1);

        LastDrawCalls = draws;
        LastRenderedCount = draws;
        return draws;
    }
}
