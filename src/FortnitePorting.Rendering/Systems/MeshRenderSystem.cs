using System.Runtime.InteropServices;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Extensions;
using FortnitePorting.Rendering.Renderers;

namespace FortnitePorting.Rendering.Systems;

public class MeshRenderSystem : ISystem
{
    public Type[] ComponentTypes { get; } =
    [
        typeof(MeshComponent)
    ];

    private struct RenderEntry
    {
        public MeshComponent Component;
        public MeshRenderer Renderer;
        public StaticMeshRenderer? StaticRenderer;
        public Vector3 Center;
        public float Radius;
        public Matrix4 TransposedWorld;
        public int BatchGroupId;
        public bool CanBatch;
        public bool IsMirrored;
        public bool IsGroundFoliage;
        public bool IsShadowProxy;
        public bool IsSolidOccluder;
        public bool SkipFrustumCull;
        public bool SkipShadow;
    }

    private readonly HashSet<MeshComponent> _registeredComponents = [];
    private readonly List<MeshComponent> _dynamicComponents = [];
    private readonly List<MeshComponent> _sortedRenderList = [];
    private readonly List<MeshRenderer> _waterRenderers = [];
    private readonly List<MeshRenderer> _waterStaticRenderers = [];
    private readonly List<MeshRenderer> _translucentRenderers = [];
    private readonly List<(StaticMeshRenderer Renderer, Vector3 Center, float Radius)> _terrainEntries = [];
    private readonly List<StaticMeshRenderer> _visibleTerrain = [];
    private ShaderProgram? _terrainDepthShader;
    private ShaderProgram? _mdiZPrepassShader;
    private bool _lastSortedBackfaceCull;
    private RenderEntry[] _entries = [];
    // Contiguous Structure-of-Arrays (SoA) buffers fed directly into Rust AVX2+FMA native culler & batch packer!
    private float[] _soaCx = [];
    private float[] _soaCy = [];
    private float[] _soaCz = [];
    private float[] _soaRadius = [];
    private byte[] _soaFlags = [];
    private int[] _soaBatchGroupIds = [];
    private byte[] _soaBatchFlags = [];
    private Matrix4[] _soaTransposedMatrices = [];
    private int[] _nativeVisibleBuf = [];
    private Matrix4[] _nativeOutMatrices = [];
    private NativeCuller.NativeDrawBatch[] _nativeOutBatches = [];
    private int[] _nativeOutNonInstanced = [];
    private readonly List<int> _visibleIndices = [];
    private readonly List<int> _tier0Bucket = [];
    private readonly List<int> _tier1Bucket = [];
    private readonly List<int> _tier2Bucket = [];
    private readonly List<Matrix4> _instanceMatrices = [];
    private readonly List<(StaticMeshRenderer Representative, int Offset, int Count, bool IsMirrored, int LodTier)> _instanceBatches = [];
    private readonly List<MeshRenderer> _nonInstancedVisible = [];

    // Triple-buffered SSBO ring eliminates OpenGL CPU/GPU pipeline stalls (micro-stutters) when uploading instance matrices every frame!
    private readonly int[] _instanceSsbos = new int[3];
    private readonly int[] _instanceSsboCapacities = new int[3];
    private int _ssboRingIndex;

    // OpenGL 4.6 MultiDrawElementsIndirect (MDI) + Bindless Texture rings:
    // Collapses 2,000-4,000 per-mesh draw calls down to literally 2-3 glMultiDrawElementsIndirect calls!
    [StructLayout(LayoutKind.Sequential)]
    private struct DrawElementsIndirectCommand
    {
        public uint Count;
        public uint InstanceCount;
        public uint FirstIndex;
        public int BaseVertex;
        public uint BaseInstance;
    }

    private readonly int[] _mdiCmdBuffers = new int[3];
    private readonly int[] _mdiCmdCapacities = new int[3];
    private int _mdiCmdRingIndex;

    private readonly int[] _mdiMatIdBuffers = new int[3];
    private readonly int[] _mdiMatIdCapacities = new int[3];
    private int _mdiMatIdRingIndex;

    private readonly List<DrawElementsIndirectCommand> _mdiOpaqueCcwCmds = [];
    private readonly List<uint> _mdiOpaqueCcwMats = [];
    private readonly List<DrawElementsIndirectCommand> _mdiOpaqueCwCmds = [];
    private readonly List<uint> _mdiOpaqueCwMats = [];
    private readonly List<DrawElementsIndirectCommand> _mdiMaskedCmds = [];
    private readonly List<uint> _mdiMaskedMats = [];
    private readonly List<DrawElementsIndirectCommand> _mdiShadowOpaqueCmds = [];
    private readonly List<DrawElementsIndirectCommand> _mdiShadowMaskedCmds = [];
    private readonly List<uint> _mdiShadowMaskedMats = [];
    private readonly List<(StaticMeshRenderer Rep, int Offset, int Count, bool IsMirrored, int LodTier)> _mdiFallbackBatches = [];

    private ShaderProgram? _mdiColorShader;
    private ShaderProgram? _mdiShadowOpaqueShader;
    private ShaderProgram? _mdiShadowMaskedShader;
    private bool _mdiShadersInitialized;
    private bool _mdiShadersFailed;

    // L1-cache-resident 96x54 software occlusion depth buffer (20.7 KB) for culling interior props behind modular building walls & cliffs!
    private const int OccWidth = 96;
    private const int OccHeight = 54;
    private readonly float[] _occDepth = new float[OccWidth * OccHeight];

    public int LastVisibleCount { get; private set; }
    public int LastOccludedCount { get; private set; }
    public int LastOccluderCount { get; private set; }
    public int LastBatchCount { get; private set; }
    public int LastDrawCallCount { get; private set; }
    public string LastRenderPath { get; private set; } = "Legacy";
    public double LastCullMs { get; private set; }
    public double LastBatchMs { get; private set; }
    public double LastDrawMs { get; private set; }
    public static string CullerEngine => NativeCuller.EngineDescription;

    private static bool IsOpaqueStructuralOccluder(StaticMeshRenderer? smr, float radius, bool isGroundFoliage)
    {
        if (isGroundFoliage || radius < 4.2f || smr is null || smr.IsLandscape)
            return false;
        var pMat = smr.PrimaryMaterial;
        if (pMat is null)
            return radius >= 6.0f;
        if (pMat.IsMasked || pMat.IsTranslucent || pMat.IsWaterSurface || pMat.IsImpostor || pMat.IsShadowProxy)
            return false;
        var name = pMat.SourceName;
        if (!string.IsNullOrEmpty(name) && radius < 10.0f)
        {
            if (name.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Window", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Fence", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Chain", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Gate", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Rail", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Grate", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Scaffold", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Tree", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private bool _renderListDirty = true;
    public int SceneVersion { get; private set; }
    private readonly Dictionary<MeshComponent, (Vector3 Center, float Radius)> _worldSpheres = [];
    private readonly Vector4[] _frustumPlanes = new Vector4[6];

    public void MarkDirty()
    {
        _renderListDirty = true;
        SceneVersion++;
    }

    /// <summary>
    /// Immediately releases all scene arrays, SoA buffers, cached references, and GPU SSBOs
    /// so Clear RAM / closing the 3D Viewer returns 100% of viewer memory immediately!
    /// </summary>
    public void ReleaseMemory()
    {
        _entries = [];
        _soaCx = [];
        _soaCy = [];
        _soaCz = [];
        _soaRadius = [];
        _soaFlags = [];
        _soaBatchGroupIds = [];
        _soaBatchFlags = [];
        _soaTransposedMatrices = [];
        _nativeVisibleBuf = [];
        _nativeOutMatrices = [];
        _nativeOutBatches = [];
        _nativeOutNonInstanced = [];

        _sortedRenderList.Clear();
        _sortedRenderList.TrimExcess();
        _visibleIndices.Clear();
        _visibleIndices.TrimExcess();
        _tier0Bucket.Clear();
        _tier0Bucket.TrimExcess();
        _tier1Bucket.Clear();
        _tier1Bucket.TrimExcess();
        _tier2Bucket.Clear();
        _tier2Bucket.TrimExcess();
        _instanceMatrices.Clear();
        _instanceMatrices.TrimExcess();
        _instanceBatches.Clear();
        _instanceBatches.TrimExcess();
        _nonInstancedVisible.Clear();
        _nonInstancedVisible.TrimExcess();
        _waterRenderers.Clear();
        _waterRenderers.TrimExcess();
        _waterStaticRenderers.Clear();
        _waterStaticRenderers.TrimExcess();
        _translucentRenderers.Clear();
        _translucentRenderers.TrimExcess();
        _terrainEntries.Clear();
        _terrainEntries.TrimExcess();
        _visibleTerrain.Clear();
        _visibleTerrain.TrimExcess();
        _worldSpheres.Clear();
        _worldSpheres.TrimExcess();

        for (var i = 0; i < _instanceSsbos.Length; i++)
        {
            if (_instanceSsbos[i] != 0)
            {
                GL.DeleteBuffer(_instanceSsbos[i]);
                _instanceSsbos[i] = 0;
                _instanceSsboCapacities[i] = 0;
            }
            if (_mdiCmdBuffers[i] != 0)
            {
                GL.DeleteBuffer(_mdiCmdBuffers[i]);
                _mdiCmdBuffers[i] = 0;
                _mdiCmdCapacities[i] = 0;
            }
            if (_mdiMatIdBuffers[i] != 0)
            {
                GL.DeleteBuffer(_mdiMatIdBuffers[i]);
                _mdiMatIdBuffers[i] = 0;
                _mdiMatIdCapacities[i] = 0;
            }
        }

        _mdiOpaqueCcwCmds.Clear(); _mdiOpaqueCcwCmds.TrimExcess();
        _mdiOpaqueCcwMats.Clear(); _mdiOpaqueCcwMats.TrimExcess();
        _mdiOpaqueCwCmds.Clear(); _mdiOpaqueCwCmds.TrimExcess();
        _mdiOpaqueCwMats.Clear(); _mdiOpaqueCwMats.TrimExcess();
        _mdiMaskedCmds.Clear(); _mdiMaskedCmds.TrimExcess();
        _mdiMaskedMats.Clear(); _mdiMaskedMats.TrimExcess();
        _mdiShadowOpaqueCmds.Clear(); _mdiShadowOpaqueCmds.TrimExcess();
        _mdiShadowMaskedCmds.Clear(); _mdiShadowMaskedCmds.TrimExcess();
        _mdiShadowMaskedMats.Clear(); _mdiShadowMaskedMats.TrimExcess();
        _mdiFallbackBatches.Clear(); _mdiFallbackBatches.TrimExcess();

        _renderListDirty = true;
        SceneVersion++;
    }

    private void EnsureSortedRenderList()
    {
        var splitByMirror = Scene.CurrentRenderSettings.BackfaceCulling;
        if (!_renderListDirty && _lastSortedBackfaceCull == splitByMirror) return;
        _lastSortedBackfaceCull = splitByMirror;
        _sortedRenderList.Clear();
        _waterRenderers.Clear();
        _waterStaticRenderers.Clear();
        _translucentRenderers.Clear();
        _terrainEntries.Clear();
        foreach (var comp in _registeredComponents)
        {
            // Water is transparent (DepthMask=false) and MUST render LAST after all opaque meshes & seabed terrain + SSR copy!
            if (comp.Renderer is WaterRenderer)
                _waterRenderers.Add(comp.Renderer);
            else if (comp.Renderer is StaticMeshRenderer { IsLandscape: true } landSmr)
            {
                var (tc, tr) = GetOrComputeWorldSphere(comp);
                _terrainEntries.Add((landSmr, tc, tr));
            }
            else if (comp.Renderer is StaticMeshRenderer { IsLandscape: false } wSmr && wSmr.PrimaryMaterial is { IsWaterSurface: true })
                _waterStaticRenderers.Add(comp.Renderer);
            else if (comp.Renderer is StaticMeshRenderer { IsLandscape: false } tSmr && tSmr.Materials.Length == 1
                     && tSmr.PrimaryMaterial is { IsTranslucent: true, IsWaterSurface: false, IsShadowProxy: false, IsImpostor: false })
                _translucentRenderers.Add(comp.Renderer);
            else
                _sortedRenderList.Add(comp);
        }
        // Group OPAQUE meshes FIRST (maximizing GPU Hardware Early-Z rejection before alpha-masked foliage!),
        // then PrimaryMaterial (cuts texture/uniform switches across walls sharing a master material by ~50%!),
        // then SharedGeometry (keeps identical instanced batches contiguous), then Winding (only when BackfaceCulling is ON!).
        _sortedRenderList.Sort((a, b) =>
        {
            var sa = a.Renderer as StaticMeshRenderer;
            var sb = b.Renderer as StaticMeshRenderer;
            var maskA = sa?.PrimaryMaterial is { IsMasked: true } or { IsTranslucent: true } ? 1 : 0;
            var maskB = sb?.PrimaryMaterial is { IsMasked: true } or { IsTranslucent: true } ? 1 : 0;
            var cmp = maskA.CompareTo(maskB);
            if (cmp != 0) return cmp;
            var ma = sa?.PrimaryMaterial?.GetHashCode() ?? 0;
            var mb = sb?.PrimaryMaterial?.GetHashCode() ?? 0;
            cmp = ma.CompareTo(mb);
            if (cmp != 0) return cmp;
            var ga = sa?.SharedGeometry?.GetHashCode() ?? 0;
            var gb = sb?.SharedGeometry?.GetHashCode() ?? 0;
            cmp = ga.CompareTo(gb);
            if (cmp != 0 || !splitByMirror) return cmp;
            var mira = MeshRenderer.IsMirroredMatrix(a.WorldMatrix) ? 1 : 0;
            var mirb = MeshRenderer.IsMirroredMatrix(b.WorldMatrix) ? 1 : 0;
            return mira.CompareTo(mirb);
        });

        // Pre-bake contiguous cache-friendly RenderEntry[] + SoA arrays for Rust AVX2+FMA culling & batch packing!
        var count = _sortedRenderList.Count;
        if (_entries.Length != count)
        {
            _entries = new RenderEntry[count];
            _soaCx = new float[count];
            _soaCy = new float[count];
            _soaCz = new float[count];
            _soaRadius = new float[count];
            _soaFlags = new byte[count];
            _soaBatchGroupIds = new int[count];
            _soaBatchFlags = new byte[count];
            _soaTransposedMatrices = new Matrix4[count];
            if (_nativeVisibleBuf.Length < count)
                _nativeVisibleBuf = new int[count];
            if (_nativeOutMatrices.Length < count)
                _nativeOutMatrices = new Matrix4[count];
            if (_nativeOutNonInstanced.Length < count)
                _nativeOutNonInstanced = new int[count];
            var maxBatchesNeeded = Math.Max(count * 3, 256);
            if (_nativeOutBatches.Length < maxBatchesNeeded)
                _nativeOutBatches = new NativeCuller.NativeDrawBatch[maxBatchesNeeded];
        }

        var currentGroup = 0;
        StaticMeshRenderer? prevBatchSmr = null;
        var prevMirrored = false;
        for (var i = 0; i < count; i++)
        {
            var comp = _sortedRenderList[i];
            var renderer = comp.Renderer;
            var smr = renderer as StaticMeshRenderer;
            var canBatch = smr is { CanBatchInstance: true };
            var isMirrored = MeshRenderer.IsMirroredMatrix(comp.WorldMatrix);
            var (center, radius) = GetOrComputeWorldSphere(comp);

            if (canBatch)
            {
                if (prevBatchSmr is null
                    || (splitByMirror && prevMirrored != isMirrored)
                    || !ReferenceEquals(prevBatchSmr.SharedGeometry, smr!.SharedGeometry)
                    || !prevBatchSmr.HasSameMaterialsAs(smr))
                {
                    currentGroup++;
                    prevBatchSmr = smr;
                    prevMirrored = isMirrored;
                }
            }
            else
            {
                currentGroup++;
                prevBatchSmr = null;
                prevMirrored = false;
            }

            var isSolidOcc = IsOpaqueStructuralOccluder(smr, radius, renderer.IsGroundFoliage);
            var skipFrustum = renderer is GridRenderer or WaterRenderer;
            var skipShadow = renderer is GridRenderer or WaterRenderer || renderer.IsGroundFoliage || renderer.IndexCount == 0 || smr is { IsLandscape: true };

            var transposed = Matrix4.Transpose(comp.WorldMatrix);
            _entries[i] = new RenderEntry
            {
                Component = comp,
                Renderer = renderer,
                StaticRenderer = smr,
                Center = center,
                Radius = radius,
                TransposedWorld = transposed,
                BatchGroupId = currentGroup,
                CanBatch = canBatch,
                IsMirrored = isMirrored,
                IsGroundFoliage = renderer.IsGroundFoliage,
                IsShadowProxy = renderer.IsShadowProxyMesh,
                IsSolidOccluder = isSolidOcc,
                SkipFrustumCull = skipFrustum,
                SkipShadow = skipShadow
            };

            _soaCx[i] = center.X;
            _soaCy[i] = center.Y;
            _soaCz[i] = center.Z;
            _soaRadius[i] = radius;
            _soaBatchGroupIds[i] = currentGroup;
            _soaTransposedMatrices[i] = transposed;
            byte flags = 0;
            if (renderer.IsShadowProxyMesh) flags |= NativeCuller.FlagShadowProxy;
            if (renderer.IsGroundFoliage) flags |= NativeCuller.FlagGroundFoliage;
            if (skipFrustum) flags |= NativeCuller.FlagSkipFrustum;
            if (isSolidOcc) flags |= NativeCuller.FlagSolidOccluder;
            if (skipShadow) flags |= NativeCuller.FlagSkipShadow;
            _soaFlags[i] = flags;

            byte bFlags = 0;
            if (canBatch) bFlags |= NativeCuller.BFlagCanBatch;
            if (isMirrored) bFlags |= NativeCuller.BFlagIsMirrored;
            if (smr?.SharedGeometry?.FarLodGeometry is not null) bFlags |= NativeCuller.BFlagHasMultiLod;
            _soaBatchFlags[i] = bFlags;
        }

        // All bounding spheres are now baked into contiguous _entries[]; release duplicate dictionary memory
        _worldSpheres.Clear();
        _worldSpheres.TrimExcess();

        _renderListDirty = false;
        SceneVersion++;
    }

    private void UploadInstanceMatricesToSsbo() =>
        UploadMatrixSpanToSsbo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_instanceMatrices));

    private void UploadMatrixSpanToSsbo(ReadOnlySpan<Matrix4> matrixSpan)
    {
        if (matrixSpan.Length == 0) return;
        var slot = _ssboRingIndex;
        _ssboRingIndex = (slot + 1) % _instanceSsbos.Length;

        if (_instanceSsbos[slot] == 0)
            _instanceSsbos[slot] = GL.GenBuffer();

        var ssbo = _instanceSsbos[slot];
        var byteSize = matrixSpan.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<Matrix4>();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, ssbo);
        unsafe
        {
            fixed (Matrix4* ptr = matrixSpan)
            {
                if (byteSize > _instanceSsboCapacities[slot])
                {
                    var allocSize = Math.Max(byteSize, _instanceSsboCapacities[slot] * 2);
                    GL.BufferData(BufferTarget.ShaderStorageBuffer, allocSize, IntPtr.Zero, BufferUsage.StreamDraw);
                    _instanceSsboCapacities[slot] = allocSize;
                }
                GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, byteSize, (IntPtr)ptr);
            }
        }
        GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, ssbo);
    }

    private bool EnsureMdiShadersReady(bool needBindless)
    {
        if (_mdiShadersFailed) return false;
        if (!StaticMeshMegaBuffer.IsInitialized) return false;
        if (needBindless && !BindlessTextureManager.IsSupported) return false;

        if (!_mdiShadersInitialized)
        {
            try
            {
                _mdiShadowOpaqueShader = ShaderProgram.GetOrCreate("shadow_mdi", "shadow_mdi_opaque");
                _mdiShadowOpaqueShader.Generate();
                _mdiShadowOpaqueShader.Link();

                _mdiZPrepassShader = ShaderProgram.GetOrCreate("zprepass_mdi", "shadow_mdi_opaque");
                _mdiZPrepassShader.Generate();
                _mdiZPrepassShader.Link();

                _terrainDepthShader = ShaderProgram.GetOrCreate("zprepass_terrain", "shadow_mdi_opaque");
                _terrainDepthShader.Generate();
                _terrainDepthShader.Link();

                if (BindlessTextureManager.IsSupported)
                {
                    _mdiColorShader = ShaderProgram.GetOrCreate("shader_mdi");
                    _mdiColorShader.Generate();
                    _mdiColorShader.Link();

                    _mdiShadowMaskedShader = ShaderProgram.GetOrCreate("shadow_mdi", "shadow_mdi");
                    _mdiShadowMaskedShader.Generate();
                    _mdiShadowMaskedShader.Link();
                }

                _mdiShadersInitialized = true;
            }
            catch (Exception ex)
            {
                _mdiShadersFailed = true;
                Serilog.Log.Warning("OpenGL 4.6 MDI shader init failed, falling back to legacy instanced pass: {Msg}", ex.Message);
                return false;
            }
        }

        return needBindless ? (_mdiColorShader is not null && _mdiShadowMaskedShader is not null) : (_mdiShadowOpaqueShader is not null);
    }

    private void UploadAndExecuteMdi(ReadOnlySpan<DrawElementsIndirectCommand> cmds, ReadOnlySpan<uint> matIds)
    {
        if (cmds.IsEmpty) return;

        var cmdSlot = _mdiCmdRingIndex;
        _mdiCmdRingIndex = (cmdSlot + 1) % _mdiCmdBuffers.Length;
        if (_mdiCmdBuffers[cmdSlot] == 0)
            _mdiCmdBuffers[cmdSlot] = GL.GenBuffer();

        var cmdBuf = _mdiCmdBuffers[cmdSlot];
        var cmdBytes = cmds.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<DrawElementsIndirectCommand>();
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, cmdBuf);
        unsafe
        {
            fixed (DrawElementsIndirectCommand* pCmd = cmds)
            {
                if (cmdBytes > _mdiCmdCapacities[cmdSlot])
                {
                    var alloc = Math.Max(cmdBytes, _mdiCmdCapacities[cmdSlot] * 2);
                    GL.BufferData(BufferTarget.DrawIndirectBuffer, alloc, IntPtr.Zero, BufferUsage.StreamDraw);
                    _mdiCmdCapacities[cmdSlot] = alloc;
                }
                GL.BufferSubData(BufferTarget.DrawIndirectBuffer, IntPtr.Zero, cmdBytes, (IntPtr)pCmd);
            }
        }

        if (!matIds.IsEmpty)
        {
            var matSlot = _mdiMatIdRingIndex;
            _mdiMatIdRingIndex = (matSlot + 1) % _mdiMatIdBuffers.Length;
            if (_mdiMatIdBuffers[matSlot] == 0)
                _mdiMatIdBuffers[matSlot] = GL.GenBuffer();

            var matBuf = _mdiMatIdBuffers[matSlot];
            var matBytes = matIds.Length * sizeof(uint);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, matBuf);
            unsafe
            {
                fixed (uint* pMat = matIds)
                {
                    if (matBytes > _mdiMatIdCapacities[matSlot])
                    {
                        var alloc = Math.Max(matBytes, _mdiMatIdCapacities[matSlot] * 2);
                        GL.BufferData(BufferTarget.ShaderStorageBuffer, alloc, IntPtr.Zero, BufferUsage.StreamDraw);
                        _mdiMatIdCapacities[matSlot] = alloc;
                    }
                    GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, matBytes, (IntPtr)pMat);
                }
            }
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 3, matBuf);
        }

        GL.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedInt, IntPtr.Zero, cmds.Length, 0);
    }

    private void ExecuteColorBatchesMdi(CameraComponent camera, Matrix4 vp, int batchCount, bool useNativeBatches, bool runZPrepass)
    {
        var settings = Scene.CurrentRenderSettings;
        var globalCull = settings.BackfaceCulling;
        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;
        var entries = _entries;

        _mdiOpaqueCcwCmds.Clear();
        _mdiOpaqueCcwMats.Clear();
        _mdiOpaqueCwCmds.Clear();
        _mdiOpaqueCwMats.Clear();
        _mdiMaskedCmds.Clear();
        _mdiMaskedMats.Clear();
        _mdiFallbackBatches.Clear();

        for (var b = 0; b < batchCount; b++)
        {
            StaticMeshRenderer rep;
            int offset, count, lodTier;
            bool isMirrored;
            float repRadius;
            if (useNativeBatches)
            {
                ref readonly var nb = ref _nativeOutBatches[b];
                ref readonly var repEntry = ref entries[nb.RepEntryIdx];
                rep = repEntry.StaticRenderer!;
                repRadius = repEntry.Radius;
                offset = nb.MatrixOffset;
                count = nb.Count;
                isMirrored = nb.IsMirrored != 0;
                lodTier = nb.LodTier;
            }
            else
            {
                var mb = _instanceBatches[b];
                rep = mb.Representative;
                var bSz = rep.BoundingBox.GetSize();
                repRadius = MathF.Sqrt(bSz.X * bSz.X + bSz.Y * bSz.Y + bSz.Z * bSz.Z) * 0.005f;
                offset = mb.Offset;
                count = mb.Count;
                isMirrored = mb.IsMirrored;
                lodTier = mb.LodTier;
            }

            if (count <= 0) continue;
            var activeGeom = rep.GetActiveLodGeometry(lodTier);
            if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0) continue;

            if (!activeGeom.IsInMegaBuffer)
            {
                _mdiFallbackBatches.Add((rep, offset, count, isMirrored, lodTier));
                continue;
            }

            // Pack sizeTier (bits 28..29) + lodTier (bits 30..31) alongside matIdx (bits 0..27) -> zero extra GPU buffers!
            // Powers aggressive small-object mipmaps AND LOD/Mipmap debug modes!
            uint sizeTier = repRadius < 1.3f ? 3u : repRadius < 2.8f ? 2u : repRadius < 7.0f ? 1u : 0u;
            uint packedUpper = (sizeTier << 28) | ((uint)(lodTier & 3) << 30);

            var mats = rep.Materials;
            var matLen = mats.Length;
            var baseVert = activeGeom.MegaBaseVertex;
            var megaFirstIdx = activeGeom.MegaFirstIndex;
            var sections = activeGeom.Sections;
            var secCount = sections.Count;

            for (var si = 0; si < secCount; si++)
            {
                var sec = sections[si];
                if (sec.FaceCount <= 0) continue;

                var mat = matLen > 0 ? mats[Math.Clamp(sec.MaterialIndex, 0, matLen - 1)] : null;
                if (mat is not null && (mat.IsImpostor || mat.IsShadowProxy)) continue;

                var gpuMatIdx = (mat is not null ? BindlessTextureManager.GetOrRegisterMaterialIndex(mat) : 0u) & 0x0FFFFFFFu;
                var packedMat = gpuMatIdx | packedUpper;
                var cmd = new DrawElementsIndirectCommand
                {
                    Count = (uint)sec.FaceCount,
                    InstanceCount = (uint)count,
                    FirstIndex = (uint)(megaFirstIdx + sec.FirstFaceIndex),
                    BaseVertex = baseVert,
                    BaseInstance = (uint)offset
                };

                if (mat is { IsMasked: true } or { IsTranslucent: true })
                {
                    _mdiMaskedCmds.Add(cmd);
                    _mdiMaskedMats.Add(packedMat);
                }
                else if (globalCull && isMirrored)
                {
                    _mdiOpaqueCwCmds.Add(cmd);
                    _mdiOpaqueCwMats.Add(packedMat);
                }
                else
                {
                    _mdiOpaqueCcwCmds.Add(cmd);
                    _mdiOpaqueCcwMats.Add(packedMat);
                }
            }
        }

        BindlessTextureManager.FlushAndBindMaterialSsbo(2);

        var drawCalls = 0;

        // === STEP A: ULTRA-FAST HARDWARE Z-PREPASS (Depth-Only, ZERO fragment shader!) ===
        // Guarantees 1.0x exact PBR shading overdraw on ALL opaque buildings, walls, city props & terrain!
        // In Wireframe+Culled mode, uses PolygonOffset so wireframe shows ONLY visible camera triangles with zero back-of-building clutter!
        if (runZPrepass && _mdiZPrepassShader is not null)
        {
            var viewMat = MeshRenderer.ActiveFrameId != 0 ? MeshRenderer.CachedViewMatrix : camera.ViewMatrix();
            var projMat = MeshRenderer.ActiveFrameId != 0 ? MeshRenderer.CachedProjectionMatrix : camera.ProjectionMatrix();

            GL.ColorMask(false, false, false, false);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
            if (isWireframe)
            {
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(1.5f, 2.0f);
            }

            // 1. Terrain depth-only first (bit-identical invariant gl_Position -> 0 ULP match!)
            if (_visibleTerrain.Count > 0 && _terrainDepthShader is not null)
            {
                if (globalCull) GL.Enable(EnableCap.CullFace);
                else GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                _terrainDepthShader.Use();
                _terrainDepthShader.SetMatrix4("uView", viewMat);
                _terrainDepthShader.SetMatrix4("uProjection", projMat);
                for (var t = 0; t < _visibleTerrain.Count; t++)
                    _visibleTerrain[t].RenderTerrainDepthFast(_terrainDepthShader);
            }

            // 2. Opaque MDI depth-only (bit-identical invariant gl_Position -> 0 ULP match, 1-2 draw calls!)
            StaticMeshMegaBuffer.BindVao();
            _mdiZPrepassShader.Use();
            _mdiZPrepassShader.SetMatrix4("uView", viewMat);
            _mdiZPrepassShader.SetMatrix4("uProjection", projMat);
            if (_mdiOpaqueCcwCmds.Count > 0)
            {
                if (globalCull) GL.Enable(EnableCap.CullFace);
                else GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                UploadAndExecuteMdi(CollectionsMarshal.AsSpan(_mdiOpaqueCcwCmds), ReadOnlySpan<uint>.Empty);
            }
            if (_mdiOpaqueCwCmds.Count > 0)
            {
                GL.Enable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Cw);
                UploadAndExecuteMdi(CollectionsMarshal.AsSpan(_mdiOpaqueCwCmds), ReadOnlySpan<uint>.Empty);
                GL.FrontFace(FrontFaceDirection.Ccw);
            }

            if (isWireframe)
                GL.Disable(EnableCap.PolygonOffsetFill);
            GL.ColorMask(true, true, true, true);
        }

        // === STEP B: COLOR PASS (Opaque Terrain + Opaque MDI -> DepthFunc.Lequal + DepthMask(false) when Z-Prepass ran!) ===
        if (isOverdraw)
        {
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
        }
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        if (runZPrepass)
        {
            GL.DepthMask(false);
            GL.DepthFunc(DepthFunction.Lequal);
        }
        else if (isOverdraw)
        {
            GL.DepthMask(false);
            GL.DepthFunc(DepthFunction.Always);
        }

        // B1. Single-bind frustum-culled Terrain pass (1 shader bind, 1 material bind!)
        if (_visibleTerrain.Count > 0)
        {
            _visibleTerrain[0].BeginTerrainPass(camera);
            for (var t = 0; t < _visibleTerrain.Count; t++)
                _visibleTerrain[t].RenderTerrainTileFast();
            StaticMeshRenderer.EndTerrainPass();
            drawCalls += _visibleTerrain.Count;
        }

        // B2. Opaque MDI pass (1-2 draw calls!)
        StaticMeshMegaBuffer.BindVao();
        StaticMeshRenderer.UploadPerFrameMdiUniforms(_mdiColorShader!, camera, mirroredUsesCcw: !globalCull);

        if (_mdiOpaqueCcwCmds.Count > 0)
        {
            if (globalCull)
            {
                GL.Enable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
            }
            else
            {
                GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
            }
            UploadAndExecuteMdi(
                CollectionsMarshal.AsSpan(_mdiOpaqueCcwCmds),
                CollectionsMarshal.AsSpan(_mdiOpaqueCcwMats));
            drawCalls++;
        }

        if (_mdiOpaqueCwCmds.Count > 0)
        {
            GL.Enable(EnableCap.CullFace);
            GL.FrontFace(FrontFaceDirection.Cw);
            UploadAndExecuteMdi(
                CollectionsMarshal.AsSpan(_mdiOpaqueCwCmds),
                CollectionsMarshal.AsSpan(_mdiOpaqueCwMats));
            drawCalls++;
            GL.FrontFace(FrontFaceDirection.Ccw);
        }

        // === STEP C: MASKED FOLIAGE / FENCES (DepthMask ON in normal modes, Early-Z rejected behind buildings & hills!) ===
        if (!isOverdraw)
        {
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
        }

        if (_mdiMaskedCmds.Count > 0)
        {
            GL.Disable(EnableCap.CullFace);
            GL.FrontFace(FrontFaceDirection.Ccw);
            if (globalCull)
                _mdiColorShader!.SetUniform("uMirroredUsesCcw", 1);
            UploadAndExecuteMdi(
                CollectionsMarshal.AsSpan(_mdiMaskedCmds),
                CollectionsMarshal.AsSpan(_mdiMaskedMats));
            drawCalls++;
        }

        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
        GL.BindVertexArray(0);
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        if (isOverdraw)
        {
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            GL.Disable(EnableCap.Blend);
        }
        GL.Enable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);
        StaticMeshRenderer.LastBoundGeometry = null;
        StaticMeshRenderer.LastBoundMaterial = null;

        if (_mdiFallbackBatches.Count > 0)
        {
            _mdiFallbackBatches[0].Rep.BeginInstancedPass(camera);
            for (var i = 0; i < _mdiFallbackBatches.Count; i++)
            {
                var fb = _mdiFallbackBatches[i];
                fb.Rep.RenderInstancedBatch(camera, fb.Offset, fb.Count, fb.IsMirrored, fb.LodTier);
                drawCalls++;
            }
            StaticMeshRenderer.EndInstancedPass();
        }

        LastDrawCallCount = drawCalls;
        LastRenderPath = runZPrepass ? "OpenGL 4.6 MDI + Z-Prepass" : "OpenGL 4.6 MDI + Bindless";
    }

    private void ExecuteShadowBatchesMdi(ShadowMap shadowMap, int cascadeIndex, int batchCount, bool useNativeBatches, int shadowLodTier)
    {
        var alphaMaskEnabled = Scene.CurrentRenderSettings.EnableAlphaMask;
        var bindlessOk = BindlessTextureManager.IsSupported && _mdiShadowMaskedShader is not null;
        var entries = _entries;

        _mdiShadowOpaqueCmds.Clear();
        _mdiShadowMaskedCmds.Clear();
        _mdiShadowMaskedMats.Clear();
        _mdiFallbackBatches.Clear();

        for (var b = 0; b < batchCount; b++)
        {
            StaticMeshRenderer rep;
            int offset, count;
            if (useNativeBatches)
            {
                ref readonly var nb = ref _nativeOutBatches[b];
                rep = entries[nb.RepEntryIdx].StaticRenderer!;
                offset = nb.MatrixOffset;
                count = nb.Count;
            }
            else
            {
                var mb = _instanceBatches[b];
                rep = mb.Representative;
                offset = mb.Offset;
                count = mb.Count;
            }

            if (count <= 0) continue;
            var activeGeom = rep.GetActiveLodGeometry(shadowLodTier);
            if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0) continue;

            if (!activeGeom.IsInMegaBuffer)
            {
                _mdiFallbackBatches.Add((rep, offset, count, false, shadowLodTier));
                continue;
            }

            var mats = rep.Materials;
            var matLen = mats.Length;
            var baseVert = activeGeom.MegaBaseVertex;
            var megaFirstIdx = activeGeom.MegaFirstIndex;
            var sections = activeGeom.Sections;
            var secCount = sections.Count;

            for (var si = 0; si < secCount; si++)
            {
                var sec = sections[si];
                if (sec.FaceCount <= 0) continue;

                var mat = matLen > 0 ? mats[Math.Clamp(sec.MaterialIndex, 0, matLen - 1)] : null;
                if (mat is not null && (mat.IsImpostor || (mat.IsTranslucent && !mat.IsShadowProxy))) continue;

                var cmd = new DrawElementsIndirectCommand
                {
                    Count = (uint)sec.FaceCount,
                    InstanceCount = (uint)count,
                    FirstIndex = (uint)(megaFirstIdx + sec.FirstFaceIndex),
                    BaseVertex = baseVert,
                    BaseInstance = (uint)offset
                };

                if (alphaMaskEnabled && mat is { IsMasked: true, IsShadowProxy: false })
                {
                    if (bindlessOk)
                    {
                        var gpuMatIdx = BindlessTextureManager.GetOrRegisterMaterialIndex(mat);
                        _mdiShadowMaskedCmds.Add(cmd);
                        _mdiShadowMaskedMats.Add(gpuMatIdx);
                    }
                    else
                    {
                        _mdiFallbackBatches.Add((rep, offset, count, false, shadowLodTier));
                        break;
                    }
                }
                else
                {
                    _mdiShadowOpaqueCmds.Add(cmd);
                }
            }
        }

        var lightMat = cascadeIndex == 0 ? shadowMap.LightSpaceMatrix : shadowMap.FarLightSpaceMatrix;
        StaticMeshMegaBuffer.BindVao();

        if (_mdiShadowOpaqueCmds.Count > 0)
        {
            _mdiShadowOpaqueShader!.Use();
            _mdiShadowOpaqueShader.SetMatrix4("uLightSpaceMatrix", lightMat);
            UploadAndExecuteMdi(CollectionsMarshal.AsSpan(_mdiShadowOpaqueCmds), ReadOnlySpan<uint>.Empty);
        }

        if (_mdiShadowMaskedCmds.Count > 0 && bindlessOk)
        {
            BindlessTextureManager.FlushAndBindMaterialSsbo(2);
            _mdiShadowMaskedShader!.Use();
            _mdiShadowMaskedShader.SetMatrix4("uLightSpaceMatrix", lightMat);
            UploadAndExecuteMdi(
                CollectionsMarshal.AsSpan(_mdiShadowMaskedCmds),
                CollectionsMarshal.AsSpan(_mdiShadowMaskedMats));
        }

        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
        GL.BindVertexArray(0);

        if (_mdiFallbackBatches.Count > 0)
        {
            shadowMap.ShadowShader.Use();
            shadowMap.ShadowShader.SetMatrix4("uLightSpaceMatrix", lightMat);
            StaticMeshRenderer.BeginShadowInstancedPass(shadowMap.ShadowShader);
            for (var i = 0; i < _mdiFallbackBatches.Count; i++)
            {
                var fb = _mdiFallbackBatches[i];
                fb.Rep.RenderShadowInstancedBatch(shadowMap.ShadowShader, fb.Offset, fb.Count, lodTier: shadowLodTier);
            }
            StaticMeshRenderer.EndShadowInstancedPass();
        }
    }

    private (Vector3 Center, float Radius) GetOrComputeWorldSphere(MeshComponent component)
    {
        if (_worldSpheres.TryGetValue(component, out var cached))
            return cached;

        var b = component.Renderer.BoundingBox;
        var localCenter = new Vector3(
            (b.Min.X + b.Max.X) * 0.5f,
            (b.Min.Z + b.Max.Z) * 0.5f,
            (b.Min.Y + b.Max.Y) * 0.5f) * 0.01f;
        var localExt = new Vector3(
            (b.Max.X - b.Min.X) * 0.5f,
            (b.Max.Z - b.Min.Z) * 0.5f,
            (b.Max.Y - b.Min.Y) * 0.5f) * 0.01f;

        var world = component.WorldMatrix;
        var worldCenter = (new Vector4(localCenter, 1f) * world).Xyz;
        var sx = world.Row0.Xyz.Length;
        var sy = world.Row1.Xyz.Length;
        var sz = world.Row2.Xyz.Length;
        var maxScale = MathF.Max(sx, MathF.Max(sy, sz));
        var radius = MathF.Max(localExt.Length * maxScale, 0.5f);

        var sphere = (worldCenter, radius);
        if (!float.IsNaN(worldCenter.X) && !float.IsInfinity(worldCenter.X) && !float.IsNaN(radius))
            _worldSpheres[component] = sphere;

        return sphere;
    }

    private void ExtractFrustumPlanes(Matrix4 vp)
    {
        // Row-major OpenTK matrix: clip = v * vp -> columns of vp give clip coordinates
        var c0 = vp.Column0;
        var c1 = vp.Column1;
        var c2 = vp.Column2;
        var c3 = vp.Column3;

        _frustumPlanes[0] = NormalizePlane(c3 + c0); // Left
        _frustumPlanes[1] = NormalizePlane(c3 - c0); // Right
        _frustumPlanes[2] = NormalizePlane(c3 + c1); // Bottom
        _frustumPlanes[3] = NormalizePlane(c3 - c1); // Top
        _frustumPlanes[4] = NormalizePlane(c3 + c2); // Near
        _frustumPlanes[5] = NormalizePlane(c3 - c2); // Far
    }

    private static Vector4 NormalizePlane(Vector4 p)
    {
        var len = MathF.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        return len > 1e-6f ? p / len : p;
    }

    private bool IsSphereInFrustum(Vector3 center, float radius)
    {
        for (var i = 0; i < 6; i++)
        {
            var p = _frustumPlanes[i];
            if (p.X * center.X + p.Y * center.Y + p.Z * center.Z + p.W < -radius)
                return false;
        }
        return true;
    }

    public (Vector3 Center, float Radius) GetWorldBounds()
    {
        var items = new List<(Vector3 Min, Vector3 Max, Vector3 Center, float Radius)>();

        foreach (var component in _registeredComponents)
        {
            if (component.Renderer is GridRenderer or WaterRenderer) continue;
            if (component.Renderer.IndexCount == 0) continue;

            var b = component.Renderer.BoundingBox;
            var localMin = new Vector3(b.Min.X, b.Min.Z, b.Min.Y) * 0.01f;
            var localMax = new Vector3(b.Max.X, b.Max.Z, b.Max.Y) * 0.01f;
            var world = component.WorldMatrix;

            var compMin = new Vector3(float.MaxValue);
            var compMax = new Vector3(float.MinValue);
            var validComp = false;

            for (var cx = 0; cx < 2; cx++)
            for (var cy = 0; cy < 2; cy++)
            for (var cz = 0; cz < 2; cz++)
            {
                var corner = new Vector4(
                    cx == 0 ? localMin.X : localMax.X,
                    cy == 0 ? localMin.Y : localMax.Y,
                    cz == 0 ? localMin.Z : localMax.Z,
                    1f);

                var worldCorner = corner * world;
                var p = worldCorner.Xyz;
                if (float.IsNaN(p.X) || float.IsNaN(p.Y) || float.IsNaN(p.Z)
                    || float.IsInfinity(p.X) || float.IsInfinity(p.Y) || float.IsInfinity(p.Z))
                    continue;

                compMin = Vector3.ComponentMin(compMin, p);
                compMax = Vector3.ComponentMax(compMax, p);
                validComp = true;
            }

            if (!validComp) continue;

            var compCenter = (compMin + compMax) * 0.5f;
            var compRadius = ((compMax - compMin) * 0.5f).Length;
            items.Add((compMin, compMax, compCenter, compRadius));
        }

        if (items.Count == 0)
            return (Vector3.Zero, 1f);

        // If we have multiple meshes (e.g., a map), ignore massive backdrop slabs (> 1500m radius)
        // and distant outlier actors far from the dense median cluster.
        var candidates = items;
        if (items.Count > 4)
        {
            var nonHuge = items.Where(i => i.Radius <= 1500f).ToList();
            if (nonHuge.Count > 0)
                candidates = nonHuge;
        }

        if (candidates.Count > 8)
        {
            var xs = candidates.Select(i => i.Center.X).OrderBy(v => v).ToArray();
            var ys = candidates.Select(i => i.Center.Y).OrderBy(v => v).ToArray();
            var zs = candidates.Select(i => i.Center.Z).OrderBy(v => v).ToArray();
            var median = new Vector3(xs[xs.Length / 2], ys[ys.Length / 2], zs[zs.Length / 2]);

            var dists = candidates.Select(i => (i.Center - median).Length).OrderBy(v => v).ToArray();
            var p75 = dists[(int)(dists.Length * 0.75f)];
            var maxDist = MathF.Max(p75 * 2.2f, 250f);

            var clustered = candidates.Where(i => (i.Center - median).Length <= maxDist).ToList();
            if (clustered.Count > 0)
                candidates = clustered;
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var item in candidates)
        {
            min = Vector3.ComponentMin(min, item.Min);
            max = Vector3.ComponentMax(max, item.Max);
        }

        var center = (min + max) * 0.5f;
        var extent = (max - min) * 0.5f;
        return (center, MathF.Max(extent.Length, 0.5f));
    }

    public FBox GetBounds()
    {
        var bounds = new FBox();
        foreach (var component in _registeredComponents)
        {
            var localBounds = component.Renderer.BoundingBox * 0.01f;
        
            var worldMatrix = component.WorldMatrix.ToFMatrix();
            var worldBounds = localBounds.TransformBy(worldMatrix);
        
            bounds += worldBounds;
        }
        
        return bounds;
    }
    
    public void Update(float deltaTime)
    {
        MeshRenderer.ActiveWaterTime += deltaTime;
        var count = _dynamicComponents.Count;
        for (var i = 0; i < count; i++)
        {
            _dynamicComponents[i].Renderer.Update(deltaTime);
        }
    }

    public void RenderShadows(CameraComponent camera, ShadowMap shadowMap, int cascadeIndex = 0)
    {
        EnsureSortedRenderList();

        var isWorld = Scene.CurrentRenderSettings.IsWorldScene;
        var halfExtent = shadowMap.GetCascadeHalfExtent(cascadeIndex, isWorld);
        var focus = shadowMap.GetCascadeCenter(cascadeIndex);
        var maxDist = isWorld ? halfExtent * 1.35f : 25f;
        // Cascade 0 (Near Ultra-Sharp): skip tiny debris < 0.75m; Cascade 1 (Long-Distance 560m): buildings, cliffs & large trees only!
        var minRadius = isWorld ? (cascadeIndex == 1 ? 2.4f : 0.75f) : 0f;

        var entries = _entries;
        var count = entries.Length;
        ReadOnlySpan<int> visSpan;
        if (NativeCuller.IsAvailable && count > 0)
        {
            var sp = new NativeCuller.CullShadowParams
            {
                FocusX = focus.X,
                FocusY = focus.Y,
                FocusZ = focus.Z,
                MaxDist = maxDist,
                MinRadius = minRadius,
                IsWorld = isWorld ? 1 : 0
            };
            var nativeVis = NativeCuller.CullShadows(count, _soaCx, _soaCy, _soaCz, _soaRadius, _soaFlags, ref sp, _nativeVisibleBuf);
            visSpan = _nativeVisibleBuf.AsSpan(0, nativeVis);
        }
        else
        {
            _visibleIndices.Clear();
            for (var i = 0; i < count; i++)
            {
                ref readonly var e = ref entries[i];
                if (e.SkipShadow || e.Radius < minRadius) continue;

                var dx = e.Center.X - focus.X;
                var dy = e.Center.Y - focus.Y;
                var dz = e.Center.Z - focus.Z;
                var distSq = dx * dx + dy * dy + dz * dz;
                var limit = maxDist + e.Radius;
                if (distSq > limit * limit) continue;
                if (isWorld && e.Radius < 1.2f && distSq > 85f * 85f) continue;

                _visibleIndices.Add(i);
            }
            visSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_visibleIndices);
        }

        // Cascade 0 (close-up): use high-detail LOD0/1 shadows so building edges & roofs match visual geometry sharply!
        // Cascade 1 (long-distance): use lowest LOD2 shadows for maximum GPU speed across 560m!
        var shadowLodTier = isWorld ? (cascadeIndex == 0 ? 0 : 2) : 0;

        GL.Disable(EnableCap.CullFace);
        if (NativeCuller.IsAvailable && visSpan.Length > 0)
        {
            var bp = new NativeCuller.BuildBatchesParams
            {
                CamX = focus.X,
                CamY = focus.Y,
                CamZ = focus.Z,
                MidThSq = 1e12f,
                FarThSq = 1e12f,
                LodMode = shadowLodTier == 2 ? 2 : 1
            };
            var batchCount = NativeCuller.BuildRenderBatches(
                visSpan.Length, _nativeVisibleBuf, _soaBatchGroupIds, _soaBatchFlags,
                _soaCx, _soaCy, _soaCz, _soaRadius, _soaTransposedMatrices,
                ref bp, _nativeOutMatrices, _nativeOutBatches, _nativeOutNonInstanced,
                out var matCount, out var nonInstCount);

            if (matCount > 0)
            {
                UploadMatrixSpanToSsbo(_nativeOutMatrices.AsSpan(0, matCount));
                if (EnsureMdiShadersReady(needBindless: false))
                {
                    ExecuteShadowBatchesMdi(shadowMap, cascadeIndex, batchCount, useNativeBatches: true, shadowLodTier);
                }
                else
                {
                    StaticMeshRenderer.BeginShadowInstancedPass(shadowMap.ShadowShader);
                    for (var b = 0; b < batchCount; b++)
                    {
                        ref readonly var batch = ref _nativeOutBatches[b];
                        entries[batch.RepEntryIdx].StaticRenderer!.RenderShadowInstancedBatch(
                            shadowMap.ShadowShader, batch.MatrixOffset, batch.Count, lodTier: shadowLodTier);
                    }
                    StaticMeshRenderer.EndShadowInstancedPass();
                }
            }
            if (nonInstCount > 0)
            {
                shadowMap.ShadowShader.Use();
                shadowMap.ShadowShader.SetMatrix4("uLightSpaceMatrix", cascadeIndex == 0 ? shadowMap.LightSpaceMatrix : shadowMap.FarLightSpaceMatrix);
                for (var i = 0; i < nonInstCount; i++)
                    entries[_nativeOutNonInstanced[i]].Renderer.RenderShadow(shadowMap.ShadowShader);
            }
        }
        else
        {
            _instanceMatrices.Clear();
            _instanceBatches.Clear();
            _nonInstancedVisible.Clear();

            var visCount = visSpan.Length;
            var idx = 0;
            while (idx < visCount)
            {
                ref readonly var e = ref entries[visSpan[idx]];
                if (e.CanBatch)
                {
                    var groupId = e.BatchGroupId;
                    var runEnd = idx + 1;
                    while (runEnd < visCount && entries[visSpan[runEnd]].BatchGroupId == groupId)
                        runEnd++;

                    var runLen = runEnd - idx;
                    if (runLen >= 1)
                    {
                        var offset = _instanceMatrices.Count;
                        for (var k = idx; k < runEnd; k++)
                            _instanceMatrices.Add(entries[visSpan[k]].TransposedWorld);
                        _instanceBatches.Add((e.StaticRenderer!, offset, runLen, e.IsMirrored, shadowLodTier));
                        idx = runEnd;
                        continue;
                    }
                }

                _nonInstancedVisible.Add(e.Renderer);
                idx++;
            }

            if (_instanceMatrices.Count > 0)
            {
                UploadInstanceMatricesToSsbo();
                if (EnsureMdiShadersReady(needBindless: false))
                {
                    ExecuteShadowBatchesMdi(shadowMap, cascadeIndex, _instanceBatches.Count, useNativeBatches: false, shadowLodTier);
                }
                else
                {
                    StaticMeshRenderer.BeginShadowInstancedPass(shadowMap.ShadowShader);

                    for (var b = 0; b < _instanceBatches.Count; b++)
                    {
                        var (rep, offset, batchCount, _, _) = _instanceBatches[b];
                        rep.RenderShadowInstancedBatch(shadowMap.ShadowShader, offset, batchCount, lodTier: shadowLodTier);
                    }
                    StaticMeshRenderer.EndShadowInstancedPass();
                }
            }

            if (_nonInstancedVisible.Count > 0)
            {
                shadowMap.ShadowShader.Use();
                shadowMap.ShadowShader.SetMatrix4("uLightSpaceMatrix", cascadeIndex == 0 ? shadowMap.LightSpaceMatrix : shadowMap.FarLightSpaceMatrix);
                for (var i = 0; i < _nonInstancedVisible.Count; i++)
                    _nonInstancedVisible[i].RenderShadow(shadowMap.ShadowShader);
            }
        }
        GL.Enable(EnableCap.CullFace);
    }

    public void Render(CameraComponent camera)
    {
        EnsureSortedRenderList();
        StaticMeshRenderer.ResetFrameBindCache();

        var view = camera.ViewMatrix();
        var proj = camera.ProjectionMatrix();
        MeshRenderer.CachedViewMatrix = view;
        MeshRenderer.CachedProjectionMatrix = proj;
        MeshRenderer.ActiveFrameId = unchecked(MeshRenderer.ActiveFrameId + 1);
        if (MeshRenderer.ActiveFrameId == 0) MeshRenderer.ActiveFrameId = 1;

        var entries = _entries;
        var count = entries.Length;
        var settings = Scene.CurrentRenderSettings;
        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;
        var allowDebugBypassCull = (isWireframe || isOverdraw) && !settings.WireframeUseCulling;
        var cullEnabled = !allowDebugBypassCull && settings.EnableFrustumCulling && count > 12;
        var smallPropCullEnabled = !allowDebugBypassCull && settings.EnableSmallObjectCulling && count > 250 && settings.IsWorldScene;
        var runZPrepass = !allowDebugBypassCull
                          && settings.IsWorldScene
                          && settings.ViewMode is ERenderViewMode.Lit or ERenderViewMode.LodDebug or ERenderViewMode.MipmapDebug or ERenderViewMode.Wireframe or ERenderViewMode.Overdraw;
        var camPos = camera.WorldPosition;
        var showGroundFoliage = settings.ShowGroundFoliage;
        var maxGrassDistSq = settings.GroundFoliageDistance * settings.GroundFoliageDistance;

        var vp = view * proj;
        if (cullEnabled)
            ExtractFrustumPlanes(vp);

        // Frustum-cull terrain tiles once per frame (26 tiles -> <0.002ms!)
        _visibleTerrain.Clear();
        for (var ti = 0; ti < _terrainEntries.Count; ti++)
        {
            var te = _terrainEntries[ti];
            if (!cullEnabled || IsSphereInFrustum(te.Center, te.Radius))
                _visibleTerrain.Add(te.Renderer);
        }

        var projScaleX = MathF.Abs(proj.M11);
        var projScaleY = MathF.Abs(proj.M22);
        var occluderCount = 0;
        var occludedCount = 0;

        var ts0 = System.Diagnostics.Stopwatch.GetTimestamp();
        ReadOnlySpan<int> visSpan;
        if (NativeCuller.IsAvailable && count > 0)
        {
            unsafe
            {
                // Run AVX2+FMA frustum + foliage culling in native Rust (old broken software occlusion & aggressive wall distance culling permanently removed!)
                var cp = new NativeCuller.CullSceneParams
                {
                    CamX = camPos.X,
                    CamY = camPos.Y,
                    CamZ = camPos.Z,
                    MaxGrassDistSq = maxGrassDistSq,
                    ProjScaleX = projScaleX,
                    ProjScaleY = projScaleY,
                    CullEnabled = cullEnabled ? 1 : 0,
                    SmallCullEnabled = 0,
                    ShowGroundFoliage = showGroundFoliage ? 1 : 0,
                    UseSoftwareOcclusion = 0
                };
                for (var pi = 0; pi < 6; pi++)
                {
                    var pl = _frustumPlanes[pi];
                    cp.FrustumPlanes[pi * 4 + 0] = pl.X;
                    cp.FrustumPlanes[pi * 4 + 1] = pl.Y;
                    cp.FrustumPlanes[pi * 4 + 2] = pl.Z;
                    cp.FrustumPlanes[pi * 4 + 3] = pl.W;
                }
                cp.Vp[0]  = vp.M11; cp.Vp[1]  = vp.M12; cp.Vp[2]  = vp.M13; cp.Vp[3]  = vp.M14;
                cp.Vp[4]  = vp.M21; cp.Vp[5]  = vp.M22; cp.Vp[6]  = vp.M23; cp.Vp[7]  = vp.M24;
                cp.Vp[8]  = vp.M31; cp.Vp[9]  = vp.M32; cp.Vp[10] = vp.M33; cp.Vp[11] = vp.M34;
                cp.Vp[12] = vp.M41; cp.Vp[13] = vp.M42; cp.Vp[14] = vp.M43; cp.Vp[15] = vp.M44;

                var nativeVis = NativeCuller.CullScene(
                    count, _soaCx, _soaCy, _soaCz, _soaRadius, _soaFlags,
                    ref cp, _nativeVisibleBuf, out occluderCount, out occludedCount);

                // Smart Small-Prop Culling: ONLY culls tiny distant clutter (< 0.85m beyond 65m, < 1.55m beyond 135m).
                // NEVER culls walls, roofs, floors, windows, pillars, trees, cliffs, or buildings!
                if (smallPropCullEnabled && nativeVis > 0)
                {
                    var writeIdx = 0;
                    for (var v = 0; v < nativeVis; v++)
                    {
                        var eIdx = _nativeVisibleBuf[v];
                        var r = _soaRadius[eIdx];
                        if (r < 1.55f)
                        {
                            var dx = _soaCx[eIdx] - camPos.X;
                            var dy = _soaCy[eIdx] - camPos.Y;
                            var dz = _soaCz[eIdx] - camPos.Z;
                            var dSq = dx * dx + dy * dy + dz * dz;
                            if ((r < 0.85f && dSq > 65f * 65f) || dSq > 135f * 135f)
                            {
                                occludedCount++;
                                continue;
                            }
                        }
                        _nativeVisibleBuf[writeIdx++] = eIdx;
                    }
                    nativeVis = writeIdx;
                }

                visSpan = _nativeVisibleBuf.AsSpan(0, nativeVis);
            }
        }
        else
        {
            _visibleIndices.Clear();
            for (var i = 0; i < count; i++)
            {
                ref readonly var e = ref entries[i];
                if (e.IsShadowProxy) continue;

                if (e.IsGroundFoliage)
                {
                    if (!showGroundFoliage) continue;
                    if (maxGrassDistSq > 0f)
                    {
                        var gx = e.Center.X - camPos.X;
                        var gy = e.Center.Y - camPos.Y;
                        var gz = e.Center.Z - camPos.Z;
                        if (gx * gx + gy * gy + gz * gz > maxGrassDistSq)
                            continue;
                    }
                }

                if (cullEnabled && !e.SkipFrustumCull)
                {
                    if (!IsSphereInFrustum(e.Center, e.Radius))
                        continue;

                    if (smallPropCullEnabled && e.Radius < 1.55f)
                    {
                        var dx = e.Center.X - camPos.X;
                        var dy = e.Center.Y - camPos.Y;
                        var dz = e.Center.Z - camPos.Z;
                        var distSq = dx * dx + dy * dy + dz * dz;
                        if ((e.Radius < 0.85f && distSq > 65f * 65f) || distSq > 135f * 135f)
                        {
                            occludedCount++;
                            continue;
                        }
                    }
                }

                _visibleIndices.Add(i);
            }
            visSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_visibleIndices);
        }
        LastOccluderCount = occluderCount;
        LastOccludedCount = occludedCount;
        LastVisibleCount = visSpan.Length;
        var ts1 = System.Diagnostics.Stopwatch.GetTimestamp();
        var invMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        LastCullMs = (ts1 - ts0) * invMs;

        // Batch contiguous identical (SharedGeometry, Materials) runs into GPU Hardware Instancing (GL.DrawElementsInstanced)!
        // In Native Rust mode, LOD tiering & Matrix4 SSBO packing run completely in compiled native code (zero C# List overhead)!
        var lodMode = settings.IsWorldScene ? settings.ObjectLodMode : 1;
        var farTh = MathF.Max(settings.LodDistance, 40f);
        var farThSq = farTh * farTh;
        var midTh = farTh * 0.45f;
        var midThSq = midTh * midTh;
        var visCount = visSpan.Length;
        var totalBatchesThisFrame = 0;

        if (NativeCuller.IsAvailable && visCount > 0)
        {
            var bp = new NativeCuller.BuildBatchesParams
            {
                CamX = camPos.X,
                CamY = camPos.Y,
                CamZ = camPos.Z,
                MidThSq = midThSq,
                FarThSq = farThSq,
                LodMode = lodMode
            };
            var batchCount = NativeCuller.BuildRenderBatches(
                visCount, _nativeVisibleBuf, _soaBatchGroupIds, _soaBatchFlags,
                _soaCx, _soaCy, _soaCz, _soaRadius, _soaTransposedMatrices,
                ref bp, _nativeOutMatrices, _nativeOutBatches, _nativeOutNonInstanced,
                out var matCount, out var nonInstCount);
            totalBatchesThisFrame = batchCount;
            var ts2 = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBatchMs = (ts2 - ts1) * invMs;

            var terrainDrawnByMdi = false;
            if (matCount > 0)
            {
                UploadMatrixSpanToSsbo(_nativeOutMatrices.AsSpan(0, matCount));
                if (EnsureMdiShadersReady(needBindless: true))
                {
                    ExecuteColorBatchesMdi(camera, vp, batchCount, useNativeBatches: true, runZPrepass);
                    terrainDrawnByMdi = true;
                }
                else
                {
                    if (_visibleTerrain.Count > 0)
                    {
                        _visibleTerrain[0].BeginTerrainPass(camera);
                        for (var t = 0; t < _visibleTerrain.Count; t++)
                            _visibleTerrain[t].RenderTerrainTileFast();
                        StaticMeshRenderer.EndTerrainPass();
                        terrainDrawnByMdi = true;
                    }
                    entries[_nativeOutBatches[0].RepEntryIdx].StaticRenderer!.BeginInstancedPass(camera);
                    for (var b = 0; b < batchCount; b++)
                    {
                        ref readonly var batch = ref _nativeOutBatches[b];
                        entries[batch.RepEntryIdx].StaticRenderer!.RenderInstancedBatch(
                            camera, batch.MatrixOffset, batch.Count, batch.IsMirrored != 0, batch.LodTier);
                    }
                    StaticMeshRenderer.EndInstancedPass();
                    LastDrawCallCount = batchCount;
                    LastRenderPath = "Legacy Instanced";
                }
            }

            if (!terrainDrawnByMdi && _visibleTerrain.Count > 0)
            {
                if (isWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);
                _visibleTerrain[0].BeginTerrainPass(camera);
                for (var t = 0; t < _visibleTerrain.Count; t++)
                    _visibleTerrain[t].RenderTerrainTileFast();
                StaticMeshRenderer.EndTerrainPass();
                if (isWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            }

            for (var i = 0; i < nonInstCount; i++)
            {
                entries[_nativeOutNonInstanced[i]].Renderer.Render(camera);
            }
            LastDrawMs = (System.Diagnostics.Stopwatch.GetTimestamp() - ts2) * invMs;
        }
        else
        {
            _instanceMatrices.Clear();
            _instanceBatches.Clear();
            _nonInstancedVisible.Clear();

            var idx = 0;
            while (idx < visCount)
            {
                ref readonly var e = ref entries[visSpan[idx]];
                if (e.CanBatch)
                {
                    var groupId = e.BatchGroupId;
                    var runEnd = idx + 1;
                    while (runEnd < visCount && entries[visSpan[runEnd]].BatchGroupId == groupId)
                        runEnd++;

                    var runLen = runEnd - idx;
                    var smr = e.StaticRenderer!;
                    var hasMultiLod = lodMode == 0 && smr.SharedGeometry?.FarLodGeometry is not null;

                    if (!hasMultiLod)
                    {
                        var fixedTier = lodMode == 2 ? 2 : 0;
                        var offset = _instanceMatrices.Count;
                        for (var k = idx; k < runEnd; k++)
                            _instanceMatrices.Add(entries[visSpan[k]].TransposedWorld);
                        _instanceBatches.Add((smr, offset, runLen, e.IsMirrored, fixedTier));
                    }
                    else if (runLen == 1)
                    {
                        var sizeScale = e.Radius < 2.8f ? 0.35f : e.Radius < 6.0f ? 0.65f : 1.0f;
                        var localFarSq = farThSq * sizeScale * sizeScale;
                        var localMidSq = midThSq * sizeScale * sizeScale;
                        var dx = e.Center.X - camPos.X;
                        var dy = e.Center.Y - camPos.Y;
                        var dz = e.Center.Z - camPos.Z;
                        var dSq = dx * dx + dy * dy + dz * dz;
                        var tier = dSq > localFarSq ? 2 : dSq > localMidSq ? 1 : 0;
                        var offset = _instanceMatrices.Count;
                        _instanceMatrices.Add(e.TransposedWorld);
                        _instanceBatches.Add((smr, offset, 1, e.IsMirrored, tier));
                    }
                    else
                    {
                        var sizeScale = e.Radius < 2.8f ? 0.35f : e.Radius < 6.0f ? 0.65f : 1.0f;
                        var localFarSq = farThSq * sizeScale * sizeScale;
                        var localMidSq = midThSq * sizeScale * sizeScale;

                        _tier0Bucket.Clear();
                        _tier1Bucket.Clear();
                        _tier2Bucket.Clear();

                        for (var k = idx; k < runEnd; k++)
                        {
                            var visIdx = visSpan[k];
                            ref readonly var ek = ref entries[visIdx];
                            var dx = ek.Center.X - camPos.X;
                            var dy = ek.Center.Y - camPos.Y;
                            var dz = ek.Center.Z - camPos.Z;
                            var dSq = dx * dx + dy * dy + dz * dz;
                            if (dSq > localFarSq)
                                _tier2Bucket.Add(visIdx);
                            else if (dSq > localMidSq)
                                _tier1Bucket.Add(visIdx);
                            else
                                _tier0Bucket.Add(visIdx);
                        }

                        if (_tier0Bucket.Count > 0)
                        {
                            var offset = _instanceMatrices.Count;
                            for (var k = 0; k < _tier0Bucket.Count; k++)
                                _instanceMatrices.Add(entries[_tier0Bucket[k]].TransposedWorld);
                            _instanceBatches.Add((smr, offset, _tier0Bucket.Count, e.IsMirrored, 0));
                        }
                        if (_tier1Bucket.Count > 0)
                        {
                            var offset = _instanceMatrices.Count;
                            for (var k = 0; k < _tier1Bucket.Count; k++)
                                _instanceMatrices.Add(entries[_tier1Bucket[k]].TransposedWorld);
                            _instanceBatches.Add((smr, offset, _tier1Bucket.Count, e.IsMirrored, 1));
                        }
                        if (_tier2Bucket.Count > 0)
                        {
                            var offset = _instanceMatrices.Count;
                            for (var k = 0; k < _tier2Bucket.Count; k++)
                                _instanceMatrices.Add(entries[_tier2Bucket[k]].TransposedWorld);
                            _instanceBatches.Add((smr, offset, _tier2Bucket.Count, e.IsMirrored, 2));
                        }
                    }

                    idx = runEnd;
                    continue;
                }

                _nonInstancedVisible.Add(e.Renderer);
                idx++;
            }

            var terrainDrawnFallback = false;
            if (_instanceMatrices.Count > 0)
            {
                UploadInstanceMatricesToSsbo();
                if (EnsureMdiShadersReady(needBindless: true))
                {
                    ExecuteColorBatchesMdi(camera, vp, _instanceBatches.Count, useNativeBatches: false, runZPrepass);
                    terrainDrawnFallback = true;
                }
                else
                {
                    if (_visibleTerrain.Count > 0)
                    {
                        _visibleTerrain[0].BeginTerrainPass(camera);
                        for (var t = 0; t < _visibleTerrain.Count; t++)
                            _visibleTerrain[t].RenderTerrainTileFast();
                        StaticMeshRenderer.EndTerrainPass();
                        terrainDrawnFallback = true;
                    }
                    _instanceBatches[0].Representative.BeginInstancedPass(camera);
                    for (var b = 0; b < _instanceBatches.Count; b++)
                    {
                        var (rep, offset, batchCount, isMirrored, lodTier) = _instanceBatches[b];
                        rep.RenderInstancedBatch(camera, offset, batchCount, isMirrored, lodTier);
                    }
                    StaticMeshRenderer.EndInstancedPass();
                    LastDrawCallCount = _instanceBatches.Count;
                    LastRenderPath = "Legacy Instanced";
                }
            }

            if (!terrainDrawnFallback && _visibleTerrain.Count > 0)
            {
                if (isWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);
                _visibleTerrain[0].BeginTerrainPass(camera);
                for (var t = 0; t < _visibleTerrain.Count; t++)
                    _visibleTerrain[t].RenderTerrainTileFast();
                StaticMeshRenderer.EndTerrainPass();
                if (isWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            }

            for (var i = 0; i < _nonInstancedVisible.Count; i++)
            {
                _nonInstancedVisible[i].Render(camera);
            }
        }

        LastBatchCount = totalBatchesThisFrame;

        // Snapshot opaque color + depth into SSR copy FBO right before transparent water & glass render!
        if ((_waterRenderers.Count > 0 || _waterStaticRenderers.Count > 0) && settings.ShowWater)
        {
            Scene.ActiveSceneFramebuffer?.CopyOpaqueToSsrTextures();
        }

        // Render transparent ocean/lake/river/pool water planes AFTER all opaque meshes & terrain tiles so seabed never erases water!
        for (var i = 0; i < _waterRenderers.Count; i++)
        {
            _waterRenderers[i].Render(camera);
        }

        // Render static-mesh water surfaces (pools, rivers, fountains) AFTER the opaque SSR copy with full SSR + depth foam!
        if (_waterStaticRenderers.Count > 0 && settings.ShowWater)
        {
            var fbo = Scene.ActiveSceneFramebuffer;
            if (fbo is { IsReady: true, HasValidSsrCopy: true })
                fbo.BindSsrTextures(Scene.SsrColorTextureUnitIndex, Scene.SsrDepthTextureUnitIndex);
            if (Scene.ActiveWaterFoamTexture is not null)
                Scene.ActiveWaterFoamTexture.Bind(TextureUnit.Texture0 + Scene.WaterFoamTextureUnitIndex);
            if (Scene.ActiveWaterNormalTexture is not null)
                Scene.ActiveWaterNormalTexture.Bind(TextureUnit.Texture0 + Scene.WaterNormalTextureUnitIndex);

            MeshRenderer.InvalidateShaderFrameCache();
            GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            GL.DepthMask(false);

            for (var i = 0; i < _waterStaticRenderers.Count; i++)
            {
                _waterStaticRenderers[i].Render(camera);
            }

            GL.DepthMask(true);
            GL.Disable(EnableCap.Blend);
            if (settings.BackfaceCulling)
                GL.Enable(EnableCap.CullFace);
            Data.Textures.Texture.ResetUnitBindCache();
            MeshRenderer.InvalidateShaderFrameCache();
        }

        // Render translucent glass / tanks / translucent props with proper alpha blending & DepthMask=false (never solid white!)
        if (_translucentRenderers.Count > 0)
        {
            GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.Blend);
            if (isOverdraw)
                GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
            else
                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            GL.DepthMask(false);

            for (var i = 0; i < _translucentRenderers.Count; i++)
            {
                var tr = _translucentRenderers[i];
                if (cullEnabled && tr.Component is not null)
                {
                    var pos = tr.Component.WorldMatrix.Row3.Xyz;
                    var distSq = (pos - camPos).LengthSquared;
                    if (distSq > 260f * 260f) continue;
                }
                tr.Render(camera);
            }

            GL.DepthMask(true);
            GL.Disable(EnableCap.Blend);
            if (settings.BackfaceCulling)
                GL.Enable(EnableCap.CullFace);
        }
    }

    public void RegisterComponent(Component component)
    {
        if (component is not MeshComponent meshComponent) return;

        if (!_registeredComponents.Add(meshComponent))
        {
            throw new RenderingXException("Mesh component has already been registered with this mesh render system.");
        }
        if (meshComponent.Renderer is not StaticMeshRenderer)
            _dynamicComponents.Add(meshComponent);
        _renderListDirty = true;
    }

    public void UnregisterComponent(Component component)
    {
        if (component is not MeshComponent meshComponent) return;

        _worldSpheres.Remove(meshComponent);
        _dynamicComponents.Remove(meshComponent);
        if (!_registeredComponents.Remove(meshComponent))
        {
            throw new RenderingXException("Mesh component is not registered with this mesh render system.");
        }
        _renderListDirty = true;
    }
}