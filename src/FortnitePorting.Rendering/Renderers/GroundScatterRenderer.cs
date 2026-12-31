using System.Runtime.InteropServices;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Systems;

namespace FortnitePorting.Rendering.Renderers;

public enum EScatterLayerKind
{
    GravelPebbles = 0,
    SandPebbles = 1,
    Wildflowers = 2,
    Wheat = 3,
    FallenLeaves = 4
}

public sealed class GroundScatterLayerConfig : IDisposable
{
    public EScatterLayerKind Kind { get; init; }
    public string Name { get; init; } = string.Empty;
    public float MaxDistance { get; init; } = 48f;
    public float WindScale { get; init; } = 0f;
    public float SlopeAlign { get; init; } = 0.92f;
    public bool AlphaCutout { get; init; }
    public bool IsFoliageScatter { get; init; } = true;
    public bool UseInstanceTint { get; init; }
    public Vector3 LayerTint { get; init; } = Vector3.One;
    public float DensityScale { get; init; } = 1.0f;
    public Data.Textures.Texture2D? DiffuseTex { get; init; }
    public Data.Textures.Texture2D? NormalTex { get; init; }
    public Data.Textures.Texture2D? MaskTex { get; init; }

    internal int MeshVbo;
    internal int MeshEbo;
    internal int MeshIndexCount;
    internal int Lod1Vbo;
    internal int Lod1Ebo;
    internal int Lod1IndexCount;
    public float[]? PendingVerts;
    public uint[]? PendingIndices;
    public float[]? PendingLod1Verts;
    public uint[]? PendingLod1Indices;
    public bool MeshUploaded { get; private set; }

    public void EnsureMeshUploaded()
    {
        if (MeshUploaded || PendingVerts is null || PendingIndices is null || PendingIndices.Length == 0)
            return;

        MeshIndexCount = PendingIndices.Length;
        MeshVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, MeshVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, PendingVerts.Length * sizeof(float), PendingVerts, BufferUsage.StaticDraw);

        MeshEbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, MeshEbo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, PendingIndices.Length * sizeof(uint), PendingIndices, BufferUsage.StaticDraw);

        // Upload authentic cooked UE5 LOD1 mesh when available (identical atlas UVs + normals, zero broken square cards!).
        if (PendingLod1Verts is { Length: >= 27 } && PendingLod1Indices is { Length: >= 3 })
        {
            Lod1IndexCount = PendingLod1Indices.Length;
            Lod1Vbo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, Lod1Vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, PendingLod1Verts.Length * sizeof(float), PendingLod1Verts, BufferUsage.StaticDraw);

            Lod1Ebo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, Lod1Ebo);
            GL.BufferData(BufferTarget.ElementArrayBuffer, PendingLod1Indices.Length * sizeof(uint), PendingLod1Indices, BufferUsage.StaticDraw);
        }

        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
        PendingVerts = null;
        PendingIndices = null;
        PendingLod1Verts = null;
        PendingLod1Indices = null;
        MeshUploaded = true;
    }

    public void Dispose()
    {
        if (MeshVbo != 0) { GL.DeleteBuffer(MeshVbo); MeshVbo = 0; }
        if (MeshEbo != 0) { GL.DeleteBuffer(MeshEbo); MeshEbo = 0; }
        if (Lod1Vbo != 0) { GL.DeleteBuffer(Lod1Vbo); Lod1Vbo = 0; }
        if (Lod1Ebo != 0) { GL.DeleteBuffer(Lod1Ebo); Lod1Ebo = 0; }
        MeshIndexCount = 0;
        Lod1IndexCount = 0;
        MeshUploaded = false;
        PendingVerts = null;
        PendingIndices = null;
        PendingLod1Verts = null;
        PendingLod1Indices = null;
    }
}

/// <summary>
/// Data-driven GPU-instanced close-up ground scatter renderer reusing TerrainFoliageRenderer's
/// 32-byte FoliageInstance struct, 12x12 chunk packing, and NativeCuller AVX2 chunk culling.
/// Drives real Fortnite LGT_* pebbles, beach details, wildflowers, 3D wheat stalks, and
/// biome-tinted fallen leaves beneath placed trees via glMultiDrawElementsIndirect.
/// </summary>
public sealed class GroundScatterRenderer : MeshRenderer
{
    public GroundScatterLayerConfig Layer { get; }
    public Vector3 WorldCenter { get; }
    public float WorldRadius { get; }
    public int InstanceCount { get; private set; }
    public int ChunkCount { get; }

    private TerrainFoliageRenderer.FoliageInstance[]? _pendingInstances;
    private int _vao;
    private int _vaoLod1;
    private int _instanceVbo;
    private bool _uploaded;

    private readonly float[] _chunkCx;
    private readonly float[] _chunkCy;
    private readonly float[] _chunkCz;
    private readonly float[] _chunkRadii;
    private readonly int[] _chunkBaseInstance;
    private readonly int[] _chunkInstanceCount;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScatterIndirectCmd
    {
        public uint Count;
        public uint InstanceCount;
        public uint FirstIndex;
        public int BaseVertex;
        public uint BaseInstance;
    }

    private struct ScatterTileBatch
    {
        public int Vao;
        public int StartCmd;
        public int CmdCount;
        public float MinDistSq;
        public byte LodTier;
    }

    private static ShaderProgram? _scatterShader;
    private static ShaderProgram? _scatterPrepassedShader;
    private static ShaderProgram? _scatterZPrepassShader;
    private static readonly int[] _cmdBufs = new int[24];
    private static readonly int[] _cmdCaps = new int[24];
    private static int _ringIdx;
    private static readonly List<ScatterIndirectCmd> _frameCmds = new(1024);
    private static readonly List<ScatterTileBatch> _frameBatches = new(128);
    private static readonly List<ScatterIndirectCmd> _tileLod0Cmds = new(128);
    private static readonly List<ScatterIndirectCmd> _tileLod1Cmds = new(128);

    public static ShaderProgram SharedShader => _scatterShader ??= ShaderProgram.GetOrCreate("ground_scatter");
    public static ShaderProgram SharedPrepassedShader => _scatterPrepassedShader ??= ShaderProgram.GetOrCreate("ground_scatter", "ground_scatter_prepassed");
    public static ShaderProgram SharedZPrepassShader => _scatterZPrepassShader ??= ShaderProgram.GetOrCreate("ground_scatter", "ground_scatter_zprepass");

    public GroundScatterRenderer(GroundScatterLayerConfig layer, TerrainFoliageRenderer.PreparedTileFoliage prepared)
        : base(SharedShader)
    {
        Layer = layer;
        _pendingInstances = prepared.Instances;
        InstanceCount = prepared.Instances.Length;
        _chunkCx = prepared.ChunkCx;
        _chunkCy = prepared.ChunkCy;
        _chunkCz = prepared.ChunkCz;
        _chunkRadii = prepared.ChunkRadii;
        _chunkBaseInstance = prepared.ChunkBaseInstance;
        _chunkInstanceCount = prepared.ChunkInstanceCount;
        ChunkCount = prepared.ChunkCx.Length;
        BoundingBox = prepared.Bounds;
        WorldCenter = prepared.WorldCenter;
        WorldRadius = prepared.WorldRadius;
        IsGroundFoliage = true;
    }

    public static bool TryExtractScatterMeshPair(
        UStaticMesh? staticMesh,
        int lod0MaxTris,
        int lod1MaxTris,
        float targetMaxHeightM,
        float targetMaxRadiusM,
        out float[] lod0Verts,
        out uint[] lod0Indices,
        out float[]? lod1Verts,
        out uint[]? lod1Indices)
    {
        lod0Verts = [];
        lod0Indices = [];
        lod1Verts = null;
        lod1Indices = null;
        if (!TryExtractScatterMesh(staticMesh, lod0MaxTris, targetMaxHeightM, targetMaxRadiusM, out lod0Verts, out lod0Indices))
            return false;
        if (lod1MaxTris > 0 && lod1MaxTris < lod0MaxTris
            && TryExtractScatterMesh(staticMesh, lod1MaxTris, targetMaxHeightM, targetMaxRadiusM, out var v1, out var i1)
            && i1.Length > 0 && i1.Length < lod0Indices.Length)
        {
            lod1Verts = v1;
            lod1Indices = i1;
        }
        return true;
    }

    public static bool TryExtractScatterMesh(
        UStaticMesh? staticMesh,
        int preferredMaxTris,
        float targetMaxHeightM,
        float targetMaxRadiusM,
        out float[] verts,
        out uint[] indices)
    {
        verts = [];
        indices = [];
        if (staticMesh?.RenderData?.LODs is not { Length: > 0 } lods)
            return false;

        try
        {
            FStaticMeshLODResources? chosen = null;
            // Prefer the highest-detail LOD that fits inside preferredMaxTris (keeps close-ups sharp & fast!)
            for (var li = 0; li < lods.Length; li++)
            {
                var cand = lods[li];
                if (cand?.PositionVertexBuffer?.Verts is not { Length: >= 3 }
                    || cand.IndexBuffer?.Buffer is not { Length: >= 3 }
                    || cand.VertexBuffer?.UV is not { Length: >= 3 })
                    continue;
                var tris = cand.IndexBuffer.Buffer.Length / 3;
                chosen = cand;
                if (tris <= preferredMaxTris)
                    break;
            }
            if (chosen is null) return false;

            var posVerts = chosen.PositionVertexBuffer!.Verts;
            var uvVerts = chosen.VertexBuffer!.UV;
            var idxBuf = chosen.IndexBuffer!.Buffer;
            var vertCount = Math.Min(posVerts.Length, uvVerts.Length);
            if (vertCount < 3 || idxBuf.Length < 3) return false;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (var i = 0; i < vertCount; i++)
            {
                var p = posVerts[i];
                var gx = p.X * 0.01f; var gy = p.Z * 0.01f; var gz = p.Y * 0.01f;
                if (gx < minX) minX = gx; if (gx > maxX) maxX = gx;
                if (gy < minY) minY = gy; if (gy > maxY) maxY = gy;
                if (gz < minZ) minZ = gz; if (gz > maxZ) maxZ = gz;
            }

            var cx = (minX + maxX) * 0.5f;
            var cz = (minZ + maxZ) * 0.5f;
            var rawH = MathF.Max(maxY - minY, 0.02f);
            var rawR = MathF.Max(MathF.Max(maxX - minX, maxZ - minZ) * 0.5f, 0.02f);
            var scaleXZ = (targetMaxRadiusM > 0f && rawR > targetMaxRadiusM) ? (targetMaxRadiusM / rawR) : 1f;
            var scaleY = (targetMaxHeightM > 0f && rawH > targetMaxHeightM) ? (targetMaxHeightM / rawH) : scaleXZ;
            var yShift = -minY;

            var packed = new float[vertCount * 9];
            var dst = 0;
            for (var i = 0; i < vertCount; i++)
            {
                var p = posVerts[i];
                var gx = (p.X * 0.01f - cx) * scaleXZ;
                var rawGy = p.Z * 0.01f + yShift;
                var gy = rawGy * scaleY;
                var gz = (p.Y * 0.01f - cz) * scaleXZ;
                var n = (FVector)uvVerts[i].Normal[2];
                var uv = uvVerts[i].UV.Length > 0 ? uvVerts[i].UV[0] : default;
                var normH = Math.Clamp(rawGy / rawH, 0f, 1f);

                packed[dst++] = gx; packed[dst++] = gy; packed[dst++] = gz;
                packed[dst++] = n.X; packed[dst++] = MathF.Max(n.Z, 0.1f); packed[dst++] = n.Y;
                packed[dst++] = uv.U; packed[dst++] = uv.V; packed[dst++] = normH;
            }

            var outIdx = new uint[idxBuf.Length];
            Array.Copy(idxBuf, outIdx, idxBuf.Length);
            verts = packed;
            indices = outIdx;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void ResetSharedResources()
    {
        for (var i = 0; i < _cmdBufs.Length; i++)
        {
            if (_cmdBufs[i] != 0)
            {
                GL.DeleteBuffer(_cmdBufs[i]);
                _cmdBufs[i] = 0;
                _cmdCaps[i] = 0;
            }
        }
        _ringIdx = 0;
        _scatterShader = null;
        _scatterPrepassedShader = null;
        _scatterZPrepassShader = null;
    }

    private static int CreateScatterVao(int meshVbo, int meshEbo, int instanceVbo, int instStride)
    {
        var vao = GL.GenVertexArray();
        GL.BindVertexArray(vao);

        GL.BindBuffer(BufferTarget.ArrayBuffer, meshVbo);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, meshEbo);
        const int vStride = 9 * sizeof(float);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, vStride, 0);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, vStride, 3 * sizeof(float));
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, vStride, 6 * sizeof(float));
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(3, 1, VertexAttribPointerType.Float, false, vStride, 8 * sizeof(float));
        GL.EnableVertexAttribArray(3);

        GL.BindBuffer(BufferTarget.ArrayBuffer, instanceVbo);
        GL.VertexAttribPointer(4, 4, VertexAttribPointerType.Float, false, instStride, 0);
        GL.EnableVertexAttribArray(4);
        GL.VertexAttribDivisor(4, 1);
        GL.VertexAttribPointer(5, 2, VertexAttribPointerType.Float, false, instStride, 4 * sizeof(float));
        GL.EnableVertexAttribArray(5);
        GL.VertexAttribDivisor(5, 1);
        GL.VertexAttribPointer(6, 4, VertexAttribPointerType.UnsignedByte, true, instStride, 6 * sizeof(float));
        GL.EnableVertexAttribArray(6);
        GL.VertexAttribDivisor(6, 1);
        GL.VertexAttribPointer(7, 4, VertexAttribPointerType.Byte, true, instStride, 7 * sizeof(float));
        GL.EnableVertexAttribArray(7);
        GL.VertexAttribDivisor(7, 1);
        return vao;
    }

    public override void Initialize()
    {
        if (!Shader.IsLinked)
        {
            Shader.Generate();
            Shader.Link();
        }
        Layer.EnsureMeshUploaded();
        if (_uploaded || _pendingInstances is null || _pendingInstances.Length == 0 || !Layer.MeshUploaded)
            return;

        _instanceVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
        var instStride = Marshal.SizeOf<TerrainFoliageRenderer.FoliageInstance>();
        GL.BufferData(BufferTarget.ArrayBuffer, _pendingInstances.Length * instStride, _pendingInstances, BufferUsage.StaticDraw);

        _vao = CreateScatterVao(Layer.MeshVbo, Layer.MeshEbo, _instanceVbo, instStride);
        _vaoLod1 = (Layer.Lod1Vbo != 0 && Layer.Lod1Ebo != 0)
            ? CreateScatterVao(Layer.Lod1Vbo, Layer.Lod1Ebo, _instanceVbo, instStride)
            : _vao;

        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        _pendingInstances = null;
        _uploaded = true;
    }

    private static void UploadColorPassUniforms(ShaderProgram shader, GroundScatterLayerConfig layer, CameraComponent camera, float timeSec)
    {
        var settings = Scene.CurrentRenderSettings;
        if (!shader.IsLinked)
        {
            shader.Generate();
            shader.Link();
        }
        shader.Use();
        var vp = (ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix()) * (ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix());
        shader.SetMatrix4("uViewProj", vp);
        shader.SetUniform3("fCameraPosition", camera.WorldPosition);
        shader.SetUniform("uTime", timeSec);
        shader.SetUniform("uEnableWpo", settings.EnableFoliageWpo ? 1 : 0);
        shader.SetUniform("uWpoMaxDist", MathF.Max(settings.WpoMaxDistance, 10f));
        shader.SetUniform("uMaxDist", MathF.Max(layer.MaxDistance, 12f));
        shader.SetUniform("uDensityFrac", Math.Clamp(settings.TerrainFoliageDensity * 0.25f * layer.DensityScale, 0.05f, 1.0f));
        shader.SetUniform("uWindScale", layer.WindScale);
        shader.SetUniform("uSlopeAlign", layer.SlopeAlign);
        shader.SetUniform("uAlphaCutout", layer.AlphaCutout ? 1 : 0);
        var aoCat = layer.Kind == EScatterLayerKind.Wheat ? 0 : (layer.IsFoliageScatter ? 1 : 2);
        shader.SetUniform("uIsFoliageScatter", layer.IsFoliageScatter ? 1 : 0);
        shader.SetUniform("uScatterAoCategory", aoCat);
        shader.SetUniform("uUseInstanceTint", layer.UseInstanceTint ? 1 : 0);
        shader.SetUniform3("uLayerTint", layer.LayerTint);
        shader.SetUniform("uUseTextures", settings.UseTextures ? 1 : 0);
        shader.SetUniform("uViewMode", (int)settings.ViewMode);
        shader.SetUniform("uEnableCelShading", settings.EnableCelShading ? 1 : 0);
        shader.SetUniform("uLightIntensity", settings.LightIntensity);
        shader.SetUniform("uHasDiffuseTex", layer.DiffuseTex is not null ? 1 : 0);
        shader.SetUniform("uDiffuseTex", 0);
        shader.SetUniform("uHasNormalTex", layer.NormalTex is not null ? 1 : 0);
        shader.SetUniform("uNormalTex", 1);
        shader.SetUniform("uHasMaskTex", layer.MaskTex is not null ? 1 : 0);
        shader.SetUniform("uMaskTex", 2);

        var shadow = Scene.ActiveShadowMap;
        var useShadow = settings.EnableShadows && shadow is { IsReady: true };
        shader.SetUniform("uEnableShadows", useShadow ? 1 : 0);
        if (useShadow)
        {
            shader.SetMatrix4("uLightSpaceMatrix", shadow!.LightSpaceMatrix);
            shader.SetMatrix4("uLightSpaceMatrixFar", shadow.FarLightSpaceMatrix);
            shader.SetUniform("uShadowMap", ShadowMap.ShadowTextureUnitIndex);
            shader.SetUniform("uHasFarShadow", shadow.HasFarCascade ? 1 : 0);
            shader.SetUniform("uShadowFarDist", shadow.ActiveFarShadowDistance);
        }
    }

    public static void BeginLayerPass(GroundScatterLayerConfig layer, CameraComponent camera, float timeSec, bool willRunZPrepass = false)
    {
        var settings = Scene.CurrentRenderSettings;
        if (layer.DiffuseTex is not null) layer.DiffuseTex.Bind(TextureUnit.Texture0);
        if (layer.NormalTex is not null) layer.NormalTex.Bind(TextureUnit.Texture1);
        if (layer.MaskTex is not null) layer.MaskTex.Bind(TextureUnit.Texture2);

        if (!willRunZPrepass || !layer.AlphaCutout)
            UploadColorPassUniforms(SharedShader, layer, camera, timeSec);

        if (layer.AlphaCutout)
            GL.Disable(EnableCap.CullFace);
        else
            GL.Enable(EnableCap.CullFace);

        if (settings.ViewMode == ERenderViewMode.Overdraw)
        {
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
            GL.DepthMask(false);
            GL.DepthFunc(settings.WireframeUseCulling ? DepthFunction.Lequal : DepthFunction.Always);
        }

        _frameCmds.Clear();
        _frameBatches.Clear();
    }

    internal long RenderTileChunked(
        ref NativeCuller.CullFoliageChunksParams parms,
        NativeCuller.NativeFoliageChunkDraw[] scratchDraws)
    {
        if (!_uploaded || _vao == 0 || ChunkCount == 0 || Layer.MeshIndexCount == 0)
            return 0;

        var drawCount = NativeCuller.CullFoliageChunks(
            ChunkCount, _chunkCx, _chunkCy, _chunkCz, _chunkRadii,
            _chunkBaseInstance, _chunkInstanceCount, ref parms, scratchDraws);
        if (drawCount <= 0)
            return 0;

        long renderedTris = 0;
        _tileLod0Cmds.Clear();
        _tileLod1Cmds.Clear();
        var minLod0DistSq = float.MaxValue;
        var minLod1DistSq = float.MaxValue;
        var idx0 = (uint)Layer.MeshIndexCount;
        var hasLod1 = Layer.Lod1IndexCount > 0 && _vaoLod1 != _vao;
        var idx1 = hasLod1 ? (uint)Layer.Lod1IndexCount : idx0;
        for (var i = 0; i < drawCount; i++)
        {
            ref readonly var d = ref scratchDraws[i];
            if (d.DrawCount <= 0) continue;
            if (!hasLod1 || d.LodTier == 0)
            {
                if (d.DistSq < minLod0DistSq) minLod0DistSq = d.DistSq;
                _tileLod0Cmds.Add(new ScatterIndirectCmd
                {
                    Count = idx0,
                    InstanceCount = (uint)d.DrawCount,
                    FirstIndex = 0u,
                    BaseVertex = 0,
                    BaseInstance = (uint)d.BaseInstance
                });
                renderedTris += (idx0 / 3L) * d.DrawCount;
            }
            else
            {
                if (d.DistSq < minLod1DistSq) minLod1DistSq = d.DistSq;
                _tileLod1Cmds.Add(new ScatterIndirectCmd
                {
                    Count = idx1,
                    InstanceCount = (uint)d.DrawCount,
                    FirstIndex = 0u,
                    BaseVertex = 0,
                    BaseInstance = (uint)d.BaseInstance
                });
                renderedTris += (idx1 / 3L) * d.DrawCount;
            }
        }
        if (_tileLod0Cmds.Count > 0)
        {
            var start = _frameCmds.Count;
            _frameCmds.AddRange(_tileLod0Cmds);
            _frameBatches.Add(new ScatterTileBatch { Vao = _vao, StartCmd = start, CmdCount = _tileLod0Cmds.Count, MinDistSq = minLod0DistSq, LodTier = 0 });
        }
        if (_tileLod1Cmds.Count > 0)
        {
            var start = _frameCmds.Count;
            _frameCmds.AddRange(_tileLod1Cmds);
            _frameBatches.Add(new ScatterTileBatch { Vao = _vaoLod1, StartCmd = start, CmdCount = _tileLod1Cmds.Count, MinDistSq = minLod1DistSq, LodTier = 1 });
        }
        return renderedTris;
    }

    private static int UploadFrameCommands(out int cmdSize)
    {
        cmdSize = System.Runtime.CompilerServices.Unsafe.SizeOf<ScatterIndirectCmd>();
        var span = CollectionsMarshal.AsSpan(_frameCmds);
        var byteLen = span.Length * cmdSize;

        _ringIdx = (_ringIdx + 1) % _cmdBufs.Length;
        if (_cmdBufs[_ringIdx] == 0)
            _cmdBufs[_ringIdx] = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, _cmdBufs[_ringIdx]);
        var needed = Math.Max(byteLen, 128 * 1024);
        if (_cmdCaps[_ringIdx] < byteLen)
        {
            var newCap = Math.Max(needed, _cmdCaps[_ringIdx] * 2);
            GL.BufferData(BufferTarget.DrawIndirectBuffer, newCap, IntPtr.Zero, BufferUsage.StreamDraw);
            _cmdCaps[_ringIdx] = newCap;
        }
        unsafe
        {
            fixed (ScatterIndirectCmd* p = span)
                GL.BufferSubData(BufferTarget.DrawIndirectBuffer, IntPtr.Zero, byteLen, (IntPtr)p);
        }
        return _cmdBufs[_ringIdx];
    }

    private static void DrawStagedBatches(int cmdSize)
    {
        if (_frameBatches.Count > 1)
        {
            // Sort cross-tile batches LOD0-before-LOD1 and nearest-first for maximum hardware Early-Z rejection!
            _frameBatches.Sort(static (a, b) =>
            {
                var lodCmp = a.LodTier.CompareTo(b.LodTier);
                return lodCmp != 0 ? lodCmp : a.MinDistSq.CompareTo(b.MinDistSq);
            });
        }
        var batches = CollectionsMarshal.AsSpan(_frameBatches);
        for (var i = 0; i < batches.Length; i++)
        {
            ref readonly var b = ref batches[i];
            GL.BindVertexArray(b.Vao);
            GL.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedInt, (IntPtr)(b.StartCmd * cmdSize), b.CmdCount, 0);
        }
    }

    public static void EndLayerPass(GroundScatterLayerConfig? layer = null, CameraComponent? camera = null, float timeSec = 0f, bool runZPrepass = false)
    {
        var settings = Scene.CurrentRenderSettings;
        if (_frameCmds.Count > 0 && _frameBatches.Count > 0)
        {
            var cmdSize = 0;
            UploadFrameCommands(out cmdSize);
            if (runZPrepass && layer is not null && camera is not null && layer.AlphaCutout)
            {
                var zShader = SharedZPrepassShader;
                if (!zShader.IsLinked)
                {
                    zShader.Generate();
                    zShader.Link();
                }
                zShader.Use();
                var zVp = (ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix()) * (ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix());
                zShader.SetMatrix4("uViewProj", zVp);
                zShader.SetUniform3("fCameraPosition", camera.WorldPosition);
                zShader.SetUniform("uTime", timeSec);
                zShader.SetUniform("uEnableWpo", settings.EnableFoliageWpo ? 1 : 0);
                zShader.SetUniform("uWpoMaxDist", MathF.Max(settings.WpoMaxDistance, 10f));
                zShader.SetUniform("uMaxDist", MathF.Max(layer.MaxDistance, 12f));
                zShader.SetUniform("uDensityFrac", Math.Clamp(settings.TerrainFoliageDensity * 0.25f * layer.DensityScale, 0.05f, 1.0f));
                zShader.SetUniform("uWindScale", layer.WindScale);
                zShader.SetUniform("uSlopeAlign", layer.SlopeAlign);
                zShader.SetUniform("uAlphaCutout", 1);
                zShader.SetUniform("uHasDiffuseTex", layer.DiffuseTex is not null ? 1 : 0);
                zShader.SetUniform("uDiffuseTex", 0);
                zShader.SetUniform("uHasMaskTex", layer.MaskTex is not null ? 1 : 0);
                zShader.SetUniform("uMaskTex", 2);

                GL.Disable(EnableCap.Blend);
                GL.ColorMask(false, false, false, false);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Less);
                DrawStagedBatches(cmdSize);

                GL.ColorMask(true, true, true, true);
                // Use discard-free Early-Z shader in pass 2: every pixel surviving DepthFunc.Equal already passed alpha-test!
                UploadColorPassUniforms(SharedPrepassedShader, layer, camera, timeSec);
                if (settings.ViewMode == ERenderViewMode.Overdraw)
                {
                    GL.Enable(EnableCap.Blend);
                    GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
                }
                GL.DepthMask(false);
                GL.DepthFunc(DepthFunction.Equal);
                DrawStagedBatches(cmdSize);
                GL.DepthFunc(DepthFunction.Less);
                GL.DepthMask(true);
            }
            else
            {
                DrawStagedBatches(cmdSize);
            }
            _frameCmds.Clear();
            _frameBatches.Clear();
        }
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
        GL.BindVertexArray(0);
        if (settings.ViewMode == ERenderViewMode.Overdraw)
        {
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            GL.Disable(EnableCap.Blend);
        }
        if (settings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
    }

    public override void Render(CameraComponent camera) { }

    public override void Destroy()
    {
        if (_vao != 0) { GL.DeleteVertexArray(_vao); _vao = 0; }
        if (_vaoLod1 != 0 && _vaoLod1 != _vao) { GL.DeleteVertexArray(_vaoLod1); }
        _vaoLod1 = 0;
        if (_instanceVbo != 0) { GL.DeleteBuffer(_instanceVbo); _instanceVbo = 0; }
        _pendingInstances = null;
        InstanceCount = 0;
        _uploaded = false;
    }

    public static uint PackInstanceProps(float yawNorm, float seed, Vector3 tintRgb)
    {
        var bYaw = (uint)Math.Clamp((int)(yawNorm * 255f + 0.5f), 0, 255);
        var bSeed = (uint)Math.Clamp((int)(seed * 255f + 0.5f), 0, 255);
        var bR = (uint)Math.Clamp((int)(tintRgb.X * 255f + 0.5f), 0, 255);
        var bG = (uint)Math.Clamp((int)(tintRgb.Y * 255f + 0.5f), 0, 255);
        return bYaw | (bSeed << 8) | (bR << 16) | (bG << 24);
    }

    public static uint PackSlopeWithBlue(Vector3 rawNormal, float tintB)
    {
        var baseSlope = TerrainFoliageRenderer.PackSlopeNormal(rawNormal);
        var bB = (byte)(sbyte)(Math.Clamp((int)(tintB * 255f + 0.5f), 0, 255) - 128);
        return (baseSlope & 0xFFFFu) | ((uint)bB << 16);
    }

    /// <summary>
    /// Fast CPU lookup for projecting tree-understory fallen leaves onto loaded terrain tiles.
    /// </summary>
    public sealed class TerrainHeightSampler
    {
        private readonly struct TileGrid
        {
            public readonly float MinX, MinZ, InvSpanX, InvSpanZ;
            public readonly int W, H;
            public readonly float[] Heights;
            public readonly Vector3[] Normals;
            public readonly byte[] Asphalt;
            public readonly byte[] Snow;

            public TileGrid(float minX, float minZ, float spanX, float spanZ, int w, int h, float[] heights, Vector3[] normals, byte[] asphalt, byte[] snow)
            {
                MinX = minX; MinZ = minZ;
                InvSpanX = 1f / spanX; InvSpanZ = 1f / spanZ;
                W = w; H = h;
                Heights = heights; Normals = normals;
                Asphalt = asphalt; Snow = snow;
            }
        }

        private readonly List<TileGrid> _tiles = [];

        public void AddTile(StaticMeshRenderer.PreparedLandscapeData data, Transform xf)
        {
            var w = data.WeightWidth;
            var h = data.WeightHeight;
            if (w < 2 || h < 2 || data.WeightRgba2 is null || data.WeightRgba1 is null) return;
            var stride = data.VertexStride;
            var verts = data.Vertices;
            var vc = data.BaseSurfaceVertexCount > 0 ? data.BaseSurfaceVertexCount : verts.Length / stride;
            var lxMin = data.WeightLocalMinX; var lzMin = data.WeightLocalMinZ;
            var lxSpan = data.WeightLocalSpanX; var lzSpan = data.WeightLocalSpanZ;
            if (lxSpan < 0.1f || lzSpan < 0.1f) return;

            var wm = Matrix4.CreateScale(xf.Scale) * Matrix4.CreateFromQuaternion(xf.Rotation) * Matrix4.CreateTranslation(xf.Position);
            if (MathF.Abs(wm.M13) > 1e-3f || MathF.Abs(wm.M31) > 1e-3f) return;

            var p0 = Vector3.TransformPosition(new Vector3(lxMin, 0f, lzMin), wm);
            var p1 = Vector3.TransformPosition(new Vector3(lxMin + lxSpan, 0f, lzMin + lzSpan), wm);
            var mnX = MathF.Min(p0.X, p1.X); var mxX = MathF.Max(p0.X, p1.X);
            var mnZ = MathF.Min(p0.Z, p1.Z); var mxZ = MathF.Max(p0.Z, p1.Z);
            if (mxX - mnX < 0.5f || mxZ - mnZ < 0.5f) return;

            // Downsample 2x for tiny RAM (~16 KB per tile!) while keeping ~2.5m exact height precision!
            var gw = Math.Max(2, (w + 1) / 2);
            var gh = Math.Max(2, (h + 1) / 2);
            var heights = new float[gw * gh];
            var normals = new Vector3[gw * gh];
            var asphalt = new byte[gw * gh];
            var snow = new byte[gw * gh];
            var invLx = (gw - 1) / lxSpan;
            var invLz = (gh - 1) / lzSpan;

            for (var vi = 0; vi < vc; vi++)
            {
                var o = vi * stride;
                var ix = Math.Clamp((int)MathF.Round((verts[o] - lxMin) * invLx), 0, gw - 1);
                var iy = Math.Clamp((int)MathF.Round((verts[o + 2] - lzMin) * invLz), 0, gh - 1);
                var gi = iy * gw + ix;
                var wp = Vector3.TransformPosition(new Vector3(verts[o], verts[o + 1], verts[o + 2]), wm);
                heights[gi] = wp.Y;
                normals[gi] = new Vector3(verts[o + 3], verts[o + 4], verts[o + 5]);
                asphalt[gi] = (byte)Math.Clamp((int)(verts[o + 20] * 255f), 0, 255);
                snow[gi] = (byte)Math.Clamp((int)(verts[o + 8] * 255f), 0, 255);
            }
            _tiles.Add(new TileGrid(mnX, mnZ, mxX - mnX, mxZ - mnZ, gw, gh, heights, normals, asphalt, snow));
        }

        public bool TrySample(float worldX, float worldZ, out float y, out Vector3 normal, out float asphalt01, out float snow01)
        {
            for (var i = 0; i < _tiles.Count; i++)
            {
                var t = _tiles[i];
                var u = (worldX - t.MinX) * t.InvSpanX;
                var v = (worldZ - t.MinZ) * t.InvSpanZ;
                if (u < 0f || u > 1f || v < 0f || v > 1f) continue;

                var fx = u * (t.W - 1);
                var fz = v * (t.H - 1);
                var x0 = Math.Clamp((int)fx, 0, t.W - 1);
                var z0 = Math.Clamp((int)fz, 0, t.H - 1);
                var x1 = Math.Min(x0 + 1, t.W - 1);
                var z1 = Math.Min(z0 + 1, t.H - 1);
                var tx = fx - x0;
                var tz = fz - z0;

                var i00 = z0 * t.W + x0;
                var i10 = z0 * t.W + x1;
                var i01 = z1 * t.W + x0;
                var i11 = z1 * t.W + x1;
                var h0 = t.Heights[i00] + (t.Heights[i10] - t.Heights[i00]) * tx;
                var h1 = t.Heights[i01] + (t.Heights[i11] - t.Heights[i01]) * tx;
                y = h0 + (h1 - h0) * tz;
                normal = t.Normals[i00];
                asphalt01 = t.Asphalt[i00] * (1f / 255f);
                snow01 = t.Snow[i00] * (1f / 255f);
                return true;
            }
            y = 0f;
            normal = Vector3.UnitY;
            asphalt01 = 0f;
            snow01 = 0f;
            return false;
        }
    }

    public static TerrainFoliageRenderer.PreparedTileFoliage? GenerateTerrainScatterForTile(
        EScatterLayerKind kind,
        StaticMeshRenderer.PreparedLandscapeData data,
        Transform tileTransform,
        float waterY,
        TerrainFoliageRenderer.FoliageOcclusionGrid? occlusionGrid,
        Func<float, float, Vector3?>? farmWheatColorFn = null)
    {
        static float SmoothStep(float e0, float e1, float x)
        {
            var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        var verts = data.Vertices;
        var indices = data.Indices;
        var stride = Math.Max(data.VertexStride, 24);
        if (verts.Length < stride * 3 || indices.Length < 3)
            return null;

        var worldMat = Matrix4.CreateScale(tileTransform.Scale)
                     * Matrix4.CreateFromQuaternion(tileTransform.Rotation)
                     * Matrix4.CreateTranslation(tileTransform.Position);
        var triCount = indices.Length / 3;
        var tileSeed = (uint)(tileTransform.Position.X * 19.7f + tileTransform.Position.Z * 41.9f) ^ ((uint)kind * 0x9E3779B9u);

        float densityPerSqm = kind switch
        {
            EScatterLayerKind.GravelPebbles => 0.48f,
            EScatterLayerKind.SandPebbles => 0.28f,
            EScatterLayerKind.Wildflowers => 0.22f,
            EScatterLayerKind.Wheat => 2.65f,
            _ => 0.1f
        };
        int maxCap = kind == EScatterLayerKind.Wheat ? 68000 : 12000;
        int maxPerTri = kind == EScatterLayerKind.Wheat ? 52 : 22;
        var list = new List<TerrainFoliageRenderer.FoliageInstance>(Math.Min(maxCap, 4096));

        for (var t = 0; t < triCount; t++)
        {
            var i0 = (int)indices[t * 3] * stride;
            var i1 = (int)indices[t * 3 + 1] * stride;
            var i2 = (int)indices[t * 3 + 2] * stride;
            if (i0 + 23 >= verts.Length || i1 + 23 >= verts.Length || i2 + 23 >= verts.Length)
                continue;

            var nySum = verts[i0 + 4] + verts[i1 + 4] + verts[i2 + 4];
            if (nySum < 2.34f) continue;

            var g0 = verts[i0 + 12]; var g1 = verts[i1 + 12]; var g2 = verts[i2 + 12];
            var r0w = verts[i0 + 13]; var r1w = verts[i1 + 13]; var r2w = verts[i2 + 13];
            var s0w = verts[i0 + 14]; var s1w = verts[i1 + 14]; var s2w = verts[i2 + 14];
            var sn0 = verts[i0 + 8]; var sn1 = verts[i1 + 8]; var sn2 = verts[i2 + 8];
            var asp0 = verts[i0 + 20]; var asp1 = verts[i1 + 20]; var asp2 = verts[i2 + 20];
            var frm0 = verts[i0 + 22]; var frm1 = verts[i1 + 22]; var frm2 = verts[i2 + 22];

            if ((sn0 + sn1 + sn2) > 1.1f) continue;
            switch (kind)
            {
                case EScatterLayerKind.GravelPebbles:
                    if ((r0w + r1w + r2w) < 0.85f || (asp0 + asp1 + asp2) > 0.65f) continue;
                    break;
                case EScatterLayerKind.SandPebbles:
                    if ((s0w + s1w + s2w) < 1.15f || (asp0 + asp1 + asp2) > 0.45f) continue;
                    break;
                case EScatterLayerKind.Wildflowers:
                    if ((g0 + g1 + g2) < 1.45f || (asp0 + asp1 + asp2) > 0.45f || (frm0 + frm1 + frm2) > 0.45f) continue;
                    break;
                case EScatterLayerKind.Wheat:
                    if ((asp0 + asp1 + asp2) < 0.14f && (verts[i0 + 15] + verts[i1 + 15] + verts[i2 + 15]) < 0.14f && (frm0 + frm1 + frm2) < 0.14f) continue;
                    break;
            }

            var p0 = Vector3.TransformPosition(new Vector3(verts[i0], verts[i0 + 1], verts[i0 + 2]), worldMat);
            var p1 = Vector3.TransformPosition(new Vector3(verts[i1], verts[i1 + 1], verts[i1 + 2]), worldMat);
            var p2 = Vector3.TransformPosition(new Vector3(verts[i2], verts[i2 + 1], verts[i2 + 2]), worldMat);
            var avgY = (p0.Y + p1.Y + p2.Y) * (1f / 3f);
            if (avgY < waterY + 0.35f) continue;

            var triCross = Vector3.Cross(p1 - p0, p2 - p0);
            var area = triCross.Length * 0.5f;
            if (area < 0.35f) continue;

            var expected = area * densityPerSqm;
            var cnt = (int)expected;
            var hSeed = tileSeed ^ ((uint)t * 2654435761u);
            if (TerrainFoliageRenderer.HashFloat(hSeed) < expected - cnt) cnt++;
            if (cnt <= 0) continue;
            if (cnt > maxPerTri) cnt = maxPerTri;

            for (var s = 0; s < cnt; s++)
            {
                var k = hSeed + (uint)(s * 977 + 53);
                var b1 = TerrainFoliageRenderer.HashFloat(k);
                var b2 = TerrainFoliageRenderer.HashFloat(k + 1u);
                if (b1 + b2 > 1f) { b1 = 1f - b1; b2 = 1f - b2; }
                var b0 = 1f - b1 - b2;

                var lg = g0 * b0 + g1 * b1 + g2 * b2;
                var lr = r0w * b0 + r1w * b1 + r2w * b2;
                var ls = s0w * b0 + s1w * b1 + s2w * b2;
                var lsn = sn0 * b0 + sn1 * b1 + sn2 * b2;
                var lasp = asp0 * b0 + asp1 * b1 + asp2 * b2;
                var lfrm = frm0 * b0 + frm1 * b1 + frm2 * b2;
                if (lsn > 0.28f) continue;

                var wp = p0 * b0 + p1 * b1 + p2 * b2;
                if (wp.Y < waterY + 0.32f)
                {
                    Interlocked.Increment(ref Scene.GrassInteractionStats.ScatterBlockedByWater);
                    continue;
                }

                var lmud = verts[i0 + 15] * b0 + verts[i1 + 15] * b1 + verts[i2 + 15] * b2;
                var instTint = Vector3.One;
                switch (kind)
                {
                    case EScatterLayerKind.GravelPebbles:
                        if (lr < 0.34f || lasp > 0.16f || lr < lg * 0.85f) continue;
                        break;
                    case EScatterLayerKind.SandPebbles:
                        if (ls < 0.44f || lr > 0.45f || lasp > 0.14f) continue;
                        break;
                    case EScatterLayerKind.Wildflowers:
                        if (lg < 0.54f || lasp > 0.14f || lfrm > 0.20f) continue;
                        break;
                    case EScatterLayerKind.Wheat:
                        if (farmWheatColorFn is not null)
                        {
                            if (farmWheatColorFn(wp.X, wp.Z) is not { } bc) continue;
                            // Exact parity with landscape.frag:784-794 so wheat NEVER leaks onto gravel paths!
                            var gravelPathCut = 1f - SmoothStep(0.16f, 0.44f, lr - lasp * 1.15f);
                            var farmAsphaltBed = SmoothStep(0.24f, 0.56f, lasp) * gravelPathCut;
                            var mudPepperBed = (bc.X > bc.Y + 0.08f) ? SmoothStep(0.24f, 0.58f, lmud) * gravelPathCut : 0f;
                            if (MathF.Max(farmAsphaltBed, mudPepperBed) < 0.25f) continue;
                            instTint = bc;
                        }
                        else if (lfrm < 0.25f) continue;
                        else
                        {
                            instTint = new Vector3(0.96f, 0.82f, 0.18f);
                        }
                        break;
                }

                if (occlusionGrid is not null && occlusionGrid.IsOccluded(wp))
                {
                    Interlocked.Increment(ref Scene.GrassInteractionStats.ScatterBlockedByObj);
                    continue;
                }

                var sink = kind is EScatterLayerKind.GravelPebbles or EScatterLayerKind.SandPebbles ? 0.008f : 0.020f;
                wp.Y -= sink;
                var randSeed = TerrainFoliageRenderer.HashFloat(k + 2u);
                var yawNorm = TerrainFoliageRenderer.HashFloat(k + 3u);
                var scale = kind switch
                {
                    EScatterLayerKind.GravelPebbles => 0.85f + TerrainFoliageRenderer.HashFloat(k + 4u) * 0.50f,
                    EScatterLayerKind.SandPebbles => 0.68f + TerrainFoliageRenderer.HashFloat(k + 4u) * 0.42f,
                    EScatterLayerKind.Wildflowers => 0.68f + TerrainFoliageRenderer.HashFloat(k + 4u) * 0.48f,
                    EScatterLayerKind.Wheat => 1.22f + TerrainFoliageRenderer.HashFloat(k + 4u) * 0.60f,
                    _ => 0.8f
                };

                list.Add(new TerrainFoliageRenderer.FoliageInstance
                {
                    PosScale = new Vector4(wp.X, wp.Y, wp.Z, scale),
                    BiomeUv = Vector2.Zero,
                    PackedProps = PackInstanceProps(yawNorm, randSeed, instTint),
                    PackedSlope = PackSlopeWithBlue(triCross, instTint.Z)
                });
            }
        }

        return list.Count > 0 ? TerrainFoliageRenderer.PackChunkedFoliage(list.ToArray(), tileSeed, maxCap) : null;
    }

    public readonly record struct TreeDropSource(Vector3 WorldPos, float CrownRadius, Vector3 LeafTint);

    public static List<TerrainFoliageRenderer.PreparedTileFoliage> GenerateTreeLeafScatterBuckets(
        IReadOnlyList<TreeDropSource> trees,
        TerrainHeightSampler heightSampler,
        float waterY,
        TerrainFoliageRenderer.FoliageOcclusionGrid? occlusionGrid)
    {
        var results = new List<TerrainFoliageRenderer.PreparedTileFoliage>();
        if (trees.Count == 0) return results;

        var buckets = new Dictionary<(int Bx, int Bz), List<TerrainFoliageRenderer.FoliageInstance>>();
        for (var ti = 0; ti < trees.Count; ti++)
        {
            var tree = trees[ti];
            var r = Math.Clamp(tree.CrownRadius, 2.0f, 11.0f);
            var count = Math.Clamp((int)(r * 4.2f), 20, 40);
            var tSeed = (uint)(tree.WorldPos.X * 17.3f + tree.WorldPos.Z * 31.7f) ^ ((uint)ti * 2654435761u);

            // Blend 68% real tree leaf tint + 32% earthy autumn brown for natural grounded fallen leaves
            var warmEarth = new Vector3(0.46f, 0.34f, 0.18f);
            var leafRgb = new Vector3(
                Math.Clamp(tree.LeafTint.X * 0.68f + warmEarth.X * 0.32f, 0.08f, 1.0f),
                Math.Clamp(tree.LeafTint.Y * 0.68f + warmEarth.Y * 0.32f, 0.08f, 1.0f),
                Math.Clamp(tree.LeafTint.Z * 0.68f + warmEarth.Z * 0.32f, 0.05f, 1.0f));

            for (var s = 0; s < count; s++)
            {
                var k = tSeed + (uint)(s * 977 + 19);
                var ang = TerrainFoliageRenderer.HashFloat(k) * MathF.Tau;
                var dist = r * (0.24f + MathF.Sqrt(TerrainFoliageRenderer.HashFloat(k + 1u)) * 0.82f);
                var wx = tree.WorldPos.X + MathF.Cos(ang) * dist;
                var wz = tree.WorldPos.Z + MathF.Sin(ang) * dist;

                if (!heightSampler.TrySample(wx, wz, out var wy, out var norm, out var asp, out var snow))
                    continue;
                if (wy < waterY + 0.32f || asp > 0.25f || snow > 0.45f || norm.Y < 0.72f)
                    continue;

                var wp = new Vector3(wx, wy, wz);
                if (occlusionGrid is not null && occlusionGrid.IsOccluded(wp))
                {
                    Interlocked.Increment(ref Scene.GrassInteractionStats.ScatterBlockedByObj);
                    continue;
                }
                // Lift slightly above terrain so flat 7cm leaf scatter clusters don't get clipped by sloped triangles
                wp.Y += 0.035f;

                var key = ((int)MathF.Floor(wx / 256f), (int)MathF.Floor(wz / 256f));
                if (!buckets.TryGetValue(key, out var list))
                {
                    list = [];
                    buckets[key] = list;
                }
                var scale = 0.85f + TerrainFoliageRenderer.HashFloat(k + 2u) * 0.55f;
                var yaw = TerrainFoliageRenderer.HashFloat(k + 3u);
                var seed = TerrainFoliageRenderer.HashFloat(k + 4u);
                list.Add(new TerrainFoliageRenderer.FoliageInstance
                {
                    PosScale = new Vector4(wp.X, wp.Y, wp.Z, scale),
                    BiomeUv = Vector2.Zero,
                    PackedProps = PackInstanceProps(yaw, seed, leafRgb),
                    PackedSlope = PackSlopeWithBlue(norm, leafRgb.Z)
                });
            }
        }

        var bSeed = 0x51C3D7A1u;
        foreach (var (key, list) in buckets)
        {
            var packed = TerrainFoliageRenderer.PackChunkedFoliage(list.ToArray(), bSeed ^ (uint)(key.Bx * 73856093 ^ key.Bz * 19349663), 16000);
            if (packed is { } p) results.Add(p);
        }
        return results;
    }
}
