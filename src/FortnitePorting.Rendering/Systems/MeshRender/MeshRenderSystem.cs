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

public partial class MeshRenderSystem : ISystem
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
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public Matrix4 TransposedWorld;
        public int BatchGroupId;
        public bool CanBatch;
        public bool IsMirrored;
        public bool IsGroundFoliage;
        public bool IsShadowProxy;
        public bool IsSolidOccluder;
        public bool SkipFrustumCull;
        public bool SkipShadow;
        public bool IsVfx;
    }

    private readonly struct CachedWaterEntry
    {
        public MeshRenderer Renderer { get; init; }
        public Vector3 Min { get; init; }
        public Vector3 Max { get; init; }
        public Vector3 Center { get; init; }
        public float Radius { get; init; }
        public bool IsSlurp { get; init; }
    }

    private readonly HashSet<MeshComponent> _registeredComponents = [];
    private readonly HashSet<MeshComponent> _auxComponents = [];
    private readonly List<MeshComponent> _dynamicComponents = [];
    private readonly List<MeshComponent> _sortedRenderList = [];
    private readonly List<MeshRenderer> _waterRenderers = [];
    private readonly List<CachedWaterEntry> _waterEntries = [];
    private readonly List<MeshRenderer> _waterStaticRenderers = [];
    private readonly List<CachedWaterEntry> _waterStaticEntries = [];
    private readonly List<MeshRenderer> _visibleWaterStaticScratch = [];
    private readonly struct CachedTranslucentEntry
    {
        public MeshRenderer Renderer { get; init; }
        public Vector3 Center { get; init; }
        public float Radius { get; init; }
        public bool HasBounds { get; init; }
        public bool IsPinnedCloud { get; init; }
        public bool IsRoad { get; init; }
    }

    private readonly List<MeshRenderer> _translucentRenderers = [];
    private readonly List<SkeletalMeshRenderer> _deferredSkeletalTranslucent = [];
    private readonly List<CachedTranslucentEntry> _translucentEntries = [];
    private readonly List<(MeshRenderer Renderer, float DistSq)> _translucentSortBuf = [];
    private readonly NiagaraBillboardRenderer _vfxBillboards = new();
    public NiagaraBillboardRenderer VfxBillboards => _vfxBillboards;
    private readonly DecalRenderer _decals = new();
    public DecalRenderer Decals => _decals;
    public int LastDecalCount => _decals.ActiveDecalCount;
    public int LastDecalDrawCalls { get; private set; }
    public int LastVfxEmitterCount => _vfxBillboards.ActiveEmitterCount;
    public int LastVfxParticleCount => _vfxBillboards.ActiveParticleCount;
    private readonly List<TerrainFoliageRenderer> _foliageRenderers = [];
    private readonly List<GroundScatterRenderer> _scatterRenderers = [];
    private readonly Dictionary<GroundScatterLayerConfig, List<GroundScatterRenderer>> _scatterGroups = [];
    private readonly List<(StaticMeshRenderer Renderer, Vector3 Center, Vector3 Min, Vector3 Max)> _terrainEntries = [];
    private readonly List<StaticMeshRenderer> _visibleTerrain = [];
    private ShaderProgram? _terrainDepthShader;
    private ShaderProgram? _mdiZPrepassShader;
    private ShaderProgram? _mdiMaskedZPrepassShader;
    private int _planarReflFbo;
    private int _planarReflTex;
    private int _planarReflDepthRbo;
    private int _planarReflW;
    private int _planarReflH;
    private readonly List<MeshRenderer> _planarTranslucentScratch = [];
    private readonly Actors.Actor _mirrorCamActor = new() { Name = "PlanarReflCam" };
    private readonly CameraComponent _mirrorCam = new();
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
    private int[] _soaCellIds = [];
    private byte[] _soaHlodLevels = [];
    private Matrix4[] _soaTransposedMatrices = [];


    private int[] _nativeVisibleBuf = [];
    private float[] _terrainOccBuf = [];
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
    private ulong[] _sortKeysScratch = [];
    private MeshComponent[] _sortCompScratch = [];
    private readonly Dictionary<(int Gx, int Gz), int> _foliageGridCountsScratch = new(256);
    private readonly HashSet<(int Bx, int Bz)> _l0TreePos2mScratch = new(512);
    private readonly HashSet<(int Bx, int Bz)> _coloredImpostorPos2mScratch = new(1024);
    private readonly List<(Vector3 Min, Vector3 Max, bool IsMacroWall)> _persistentStructuralAabbsScratch = new(256);
    private readonly List<MeshRenderer> _prevWaterRefs = [];
    private GridRenderer? _gridRenderer;


    public int LastVisibleCount { get; private set; }
    public int LastObjectsOnScreen { get; private set; }
    public int LastTotalDrawCalls { get; private set; }
    public int TotalMeshEntryCount { get; private set; }
    public int LastOccludedCount { get; private set; }
    public int LastSoftwareOccludedCount { get; private set; }
    public int LastSmallCulledCount { get; private set; }
    public int LastOccluderCount { get; private set; }
    public int LastBatchCount { get; private set; }
    public int LastDrawCallCount { get; private set; }
    public long TotalSceneTriangles { get; private set; }
    public long LastRenderedTriangles { get; private set; }
    public long LastTerrainTriangles { get; private set; }
    public long LastWaterTriangles { get; private set; }
    public long LastFoliageTriangles { get; private set; }
    public long LastTranslucentTriangles { get; private set; }
    public long LastCulledTriangles => Math.Max(0, TotalSceneTriangles - LastRenderedTriangles);
    private readonly List<MeshRenderer> _visibleWaterScratch = [];
    private int _lastZPrepassDrawCalls;
    private int _lastShadowDrawCalls;
    public string LastRenderPath { get; private set; } = "Legacy";
    public string LastMdiError { get; private set; } = string.Empty;
    public double LastCullMs { get; private set; }
    public double LastBatchMs { get; private set; }
    public double LastDrawMs { get; private set; }
    public double LastTerrainZMs { get; private set; }
    public double LastOpaqueZMs { get; private set; }
    public double LastTerrainColorMs { get; private set; }
    public double LastOpaqueMdiMs { get; private set; }
    public double LastMaskedMdiMs { get; private set; }
    public double LastFoliageMs { get; private set; }
    public double LastWaterMs { get; private set; }
    public double LastTransMs { get; private set; }
    public double LastShadowMs { get; set; }
    public string LastShadowBreakdown { get; private set; } = string.Empty;
    private string _shadowBreakdownC0 = string.Empty;
    private string _shadowBreakdownC1 = string.Empty;
    private string _shadowMdiDetail = string.Empty;
    public int LastShadowCascadeMask { get; set; }
    public int ShadowPassCounter { get; set; }
    public double ShadowMsAccumulator { get; set; }
    public int LastHiZCulledInstances { get; private set; }
    public int LastHiZFrustumCulledInstances { get; private set; }
    public long LastHiZCulledTris { get; private set; }
    public int LastVisibleFoliageTiles { get; private set; }
    public int LastFoliageDrawCalls { get; private set; }
    public int LastScatterDrawCalls { get; private set; }
    public int LastZPrepassDrawCalls => _lastZPrepassDrawCalls;
    public int LastShadowDrawCalls => _lastShadowDrawCalls;
    public int LastWaterDrawCalls { get; private set; }
    public int LastTranslucentDrawCalls { get; private set; }
    public int LastVfxDrawCalls { get; private set; }
    public int LastTerrainTileDraws { get; private set; }
    public static string CullerEngine => NativeCuller.EngineDescription;

    private static bool IsDetailFoliageTree(MeshComponent comp, StaticMeshRenderer? smr)
    {
        if (comp.Actor?.Name is { } aName && (
            aName.Contains("Tree", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Palm", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Cypress", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Willow", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Bamboo", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Oak", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Birch", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Maple", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Katsura", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
            || aName.Contains("Bush", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (smr?.PrimaryMaterial?.SourceName is { } mName && (
            mName.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
            || mName.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
            || mName.Contains("Tree", StringComparison.OrdinalIgnoreCase)
            || mName.Contains("Bark", StringComparison.OrdinalIgnoreCase)
            || mName.Contains("Trunk", StringComparison.OrdinalIgnoreCase)
            || mName.Contains("Canopy", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private static bool IsMacroWallOrFortress(string? s) =>
        !string.IsNullOrEmpty(s) && (
            s.Contains("LargeIndestructible", StringComparison.OrdinalIgnoreCase)
            || s.Contains("MegaWall", StringComparison.OrdinalIgnoreCase)
            || s.Contains("WallProto", StringComparison.OrdinalIgnoreCase)
            || s.Contains("BSG_Wall", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
            || s.Contains("SlurpFalls", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Vault", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Dam_", StringComparison.OrdinalIgnoreCase));

    private static bool IsLargeFogOrCloud(MeshComponent comp, StaticMeshRenderer? smr, float radius)
    {
        // ContinentalClouds_v2 (SM_LowCloudCover_Vega, SM_LowCloudUnderFog_Valley) cook with r=0.5m bounds!
        // Always exempt them regardless of radius so they NEVER frustum-cull when moving close!
        var a = comp.Actor?.Name;
        var hasAlwaysCloudMat = false;
        if (smr?.Materials is { Length: > 0 } mats)
        {
            for (var i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m is null) continue;
                var sn = m.SourceName;
                var bn = m.BaseMaterialName;
                if ((!string.IsNullOrEmpty(sn) && (sn.Contains("LowCloud", StringComparison.OrdinalIgnoreCase) || sn.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase)))
                    || (!string.IsNullOrEmpty(bn) && (bn.Contains("LowCloud", StringComparison.OrdinalIgnoreCase) || bn.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase))))
                {
                    return true;
                }
                if (BindlessTextureManager.IsFogCloudMaterial(m))
                    hasAlwaysCloudMat = true;
            }
        }
        if (!string.IsNullOrEmpty(a) && (
                a.Contains("LowCloud", StringComparison.OrdinalIgnoreCase)
                || a.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (radius < 60f) return false;
        if (!string.IsNullOrEmpty(a) && (
                a.Contains("FogCover", StringComparison.OrdinalIgnoreCase)
                || a.Contains("CloudLayer", StringComparison.OrdinalIgnoreCase)))
            return true;
        return hasAlwaysCloudMat;
    }

    private static bool IsMacroIndestructibleHlod(MeshComponent comp, StaticMeshRenderer? smr)
    {
        if (comp.NeverDistanceCull) return true;
        return IsMacroWallOrFortress(comp.Actor?.Name)
            || IsMacroWallOrFortress(smr?.PrimaryMaterial?.SourceName)
            || IsMacroWallOrFortress(comp.Name);
    }

    private static bool IsStructuralArchitecture(string? actorName, StaticMeshRenderer? smr)
    {
        if (smr is null) return true;
        if (smr.IsLandscape) return true;
        var n = actorName ?? string.Empty;
        if (n.Length > 0 && (
            n.Contains("Wall", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Window", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Door", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Floor", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Roof", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Stair", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Pillar", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Column", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Arch", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Balcony", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Fence", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Rail", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Gate", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Trim", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Frame", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Bridge", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Road", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Foundation", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Rock", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Tree", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Hedge", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Awning", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Porch", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Blockout", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Building", StringComparison.OrdinalIgnoreCase)
            || n.Contains("House", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Vault", StringComparison.OrdinalIgnoreCase)
            || n.Contains("SlurpFalls", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private static bool IsOpaqueStructuralOccluder(MeshComponent comp, StaticMeshRenderer? smr, float radius, Vector3 bMin, Vector3 bMax, bool isGroundFoliage)
    {
        // Composite HLOD proxies pack streets, gaps, and open alleys inside one wide bounding sphere;
        // never stamp them as solid sphere occluders or they erase visible buildings inside the block.
        if (isGroundFoliage || radius < 4.5f || smr is null || smr.IsLandscape || comp.HlodLevel > 0 || comp.IsImpostorOnly)
            return false;

        // Compactness guard: tall cylinders, narrow walls, towers, silos, and L-shapes have spheres that
        // protrude far into empty air and cause already-loaded objects beside them to flicker!
        var ex = bMax.X - bMin.X;
        var ey = bMax.Y - bMin.Y;
        var ez = bMax.Z - bMin.Z;
        var minExt = MathF.Min(ex, MathF.Min(ey, ez));
        var maxExt = MathF.Max(ex, MathF.Max(ey, ez));
        if (minExt < 4.0f || maxExt > minExt * 2.2f || minExt < radius * 0.42f)
            return false;

        var actorName = comp.Actor?.Name;
        if (!string.IsNullOrEmpty(actorName))
        {
            if (actorName.Contains("Road", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Street", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Plaza", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Floor", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Tower", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Silo", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Pillar", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Column", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Pole", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Beam", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Roof", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Awning", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Pipe", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Chimney", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Sign", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Billboard", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Crane", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Bridge", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Stair", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Fence", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Gate", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Rail", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Scaffold", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("Tree", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        var pMat = smr.PrimaryMaterial;
        if (pMat is null)
            return radius >= 6.0f;
        if (pMat.IsMasked || pMat.IsTranslucent || pMat.IsWaterSurface || pMat.IsImpostor || pMat.IsShadowProxy)
            return false;
        var name = pMat.SourceName;
        if (!string.IsNullOrEmpty(name))
        {
            if (name.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Window", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Fence", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Chain", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Gate", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Rail", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Grate", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Scaffold", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Bridge", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Stair", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Road", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Floor", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Tree", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private bool _renderListDirty = true;
    private bool _auxListsDirty = true;
    public int SceneVersion { get; private set; }
    private readonly Dictionary<MeshComponent, (Vector3 Center, float Radius)> _worldSpheres = [];
    private readonly Lock _worldSpheresLock = new();
    private readonly Vector4[] _frustumPlanes = new Vector4[6];

    public void MarkDirty()
    {
        _renderListDirty = true;
        _auxListsDirty = true;
        SceneVersion++;
    }

    public void MarkAuxDirty() => _auxListsDirty = true;

    public void FlushPendingSort() => EnsureSortedRenderList();

    public static int DebugOverdrawBucketMask { get; set; } = 0x3F; // 1=Ter, 2=Opq, 4=TwoSided, 8=Masked, 16=MdiTrans, 32=LegacyTrans

    private static bool IsAuxComponent(MeshComponent comp) =>
        comp.Renderer is GridRenderer or WaterRenderer or TerrainFoliageRenderer or GroundScatterRenderer
        || comp.Renderer is StaticMeshRenderer { IsLandscape: true };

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
        _sortKeysScratch = [];
        _sortCompScratch = [];
        _foliageGridCountsScratch.Clear();
        _l0TreePos2mScratch.Clear();
        _coloredImpostorPos2mScratch.Clear();
        _persistentStructuralAabbsScratch.Clear();
        _prevWaterRefs.Clear();
        _prevWaterRefs.TrimExcess();
        _gridRenderer = null;
        _waterRenderers.Clear();
        _waterRenderers.TrimExcess();
        _waterEntries.Clear();
        _waterEntries.TrimExcess();
        _waterStaticRenderers.Clear();
        _waterStaticRenderers.TrimExcess();
        _waterStaticEntries.Clear();
        _waterStaticEntries.TrimExcess();
        DestroyWaterMegaBuffer();
        DestroyWaterStaticMdiResources();
        _translucentRenderers.Clear();
        _translucentRenderers.TrimExcess();
        _deferredSkeletalTranslucent.Clear();
        _foliageRenderers.Clear();
        _foliageRenderers.TrimExcess();
        _scatterRenderers.Clear();
        _scatterRenderers.TrimExcess();
        _scatterGroups.Clear();
        _terrainEntries.Clear();
        _terrainEntries.TrimExcess();
        _visibleTerrain.Clear();
        _visibleTerrain.TrimExcess();
        lock (_worldSpheresLock)
        {
            _worldSpheres.Clear();
            _worldSpheres.TrimExcess();
        }
        _lastVisibleSnapshot.Clear();
        _lastVisibleSnapshot.TrimExcess();
        _skeletalEntryIndices.Clear();
        _skeletalEntryIndices.TrimExcess();
        SelectedInspectEntryIndex = -1;
        HoveredInspectEntryIndex = -1;
        _vfxBillboards.ReleaseAll();
        _decals.ReleaseAll();
        _hiZCuller.Dispose();
        DisposePlanarReflectionResources();
        DisposeDebugAndInspectResources();

        for (var i = 0; i < _instanceSsbos.Length; i++)
        {
            if (_instanceSsbos[i] != 0)
            {
                GL.DeleteBuffer(_instanceSsbos[i]);
                _instanceSsbos[i] = 0;
                _instanceSsboCapacities[i] = 0;
            }
        }
        for (var i = 0; i < _mdiCmdBuffers.Length; i++)
        {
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
        _mdiOpaqueCcwDistSq.Clear(); _mdiOpaqueCcwDistSq.TrimExcess();
        _mdiOpaqueCwCmds.Clear(); _mdiOpaqueCwCmds.TrimExcess();
        _mdiOpaqueCwMats.Clear(); _mdiOpaqueCwMats.TrimExcess();
        _mdiOpaqueCwDistSq.Clear(); _mdiOpaqueCwDistSq.TrimExcess();
        _mdiMaskedCmds.Clear(); _mdiMaskedCmds.TrimExcess();
        _mdiMaskedMats.Clear(); _mdiMaskedMats.TrimExcess();
        _mdiMaskedDistSq.Clear(); _mdiMaskedDistSq.TrimExcess();
        _mdiSortIndices = [];
        _mdiCmdScratch = [];
        _mdiMatScratch = [];
        _terrainSortDistSq.Clear(); _terrainSortDistSq.TrimExcess();
        _visibleWaterScratch.Clear(); _visibleWaterScratch.TrimExcess();
        _mdiShadowOpaqueCmds.Clear(); _mdiShadowOpaqueCmds.TrimExcess();
        _mdiShadowMaskedCmds.Clear(); _mdiShadowMaskedCmds.TrimExcess();
        _mdiShadowMaskedMats.Clear(); _mdiShadowMaskedMats.TrimExcess();
        _mdiFallbackBatches.Clear(); _mdiFallbackBatches.TrimExcess();
        _hlodCells.Clear(); _hlodCells.TrimExcess();
        _hlodGridLookup.Clear(); _hlodGridLookup.TrimExcess();
        _origMovedTransforms.Clear();
        _loadedDetailBounds.Clear(); _loadedDetailBounds.TrimExcess();
        _cellActiveTiers = [];
        _terrainOccBuf = [];
        _lastFrameCellVisDetail = [];
        _lastFrameCellVisHlod = [];
        _lastHlodSceneVer = -1;

        // Preserve still-registered persistent aux components (e.g. GridMeshComponent on Root/Grid)
        // so scene reloads never demote the sky dome / floor grid into the frustum-culled mesh list!
        _auxComponents.Clear();
        foreach (var comp in _registeredComponents)
        {
            if (IsAuxComponent(comp))
                _auxComponents.Add(comp);
        }
        _auxListsDirty = true;
        _renderListDirty = true;
        SceneVersion++;
    }

    private void RebuildAuxLists()
    {
        _waterRenderers.Clear();
        _waterEntries.Clear();
        _foliageRenderers.Clear();
        _scatterRenderers.Clear();
        _scatterGroups.Clear();
        _terrainEntries.Clear();
        _gridRenderer = null;

        long terrainTris = 0;
        var localWaterCount = 0;
        foreach (var comp in _auxComponents)
        {
            if (comp.Renderer is GridRenderer gridRenderer)
                _gridRenderer = gridRenderer;
            else if (comp.Renderer is WaterRenderer wrEntry)
            {
                _waterRenderers.Add(wrEntry);
                var (wMin, wMax) = GetWorldAabb(comp);
                var (wc, wrad) = GetOrComputeWorldSphere(comp);
                _waterEntries.Add(new CachedWaterEntry
                {
                    Renderer = wrEntry,
                    Min = wMin,
                    Max = wMax,
                    Center = wc,
                    Radius = wrad,
                    IsSlurp = wrEntry.IsSlurpWater
                });
                if (wrEntry.IsLocalWaterBody) localWaterCount++;
            }
            else if (comp.Renderer is TerrainFoliageRenderer folRenderer)
                _foliageRenderers.Add(folRenderer);
            else if (comp.Renderer is GroundScatterRenderer scatterRenderer)
            {
                _scatterRenderers.Add(scatterRenderer);
                if (!_scatterGroups.TryGetValue(scatterRenderer.Layer, out var grp))
                {
                    grp = [];
                    _scatterGroups[scatterRenderer.Layer] = grp;
                }
                grp.Add(scatterRenderer);
            }
            else if (comp.Renderer is StaticMeshRenderer { IsLandscape: true } landSmr)
            {
                var (tMin, tMax) = GetWorldAabb(comp);
                tMin.Y -= 1.5f;
                tMax.Y += 1.5f;
                var tc = (tMin + tMax) * 0.5f;
                _terrainEntries.Add((landSmr, tc, tMin, tMax));
                terrainTris += landSmr.IndexCount / 3;
            }
        }
        Scene.GrassInteractionStats.WaterBodiesCount = localWaterCount;

        var waterChanged = _prevWaterRefs.Count != _waterRenderers.Count;
        if (!waterChanged)
        {
            for (var wi = 0; wi < _waterRenderers.Count; wi++)
            {
                if (!ReferenceEquals(_prevWaterRefs[wi], _waterRenderers[wi]))
                {
                    waterChanged = true;
                    break;
                }
            }
        }
        if (waterChanged)
        {
            _prevWaterRefs.Clear();
            _prevWaterRefs.AddRange(_waterRenderers);
            _waterMegaDirty = true;
        }
        TotalMeshEntryCount = _entries.Length + _terrainEntries.Count + _translucentRenderers.Count + _waterStaticRenderers.Count;
        _auxListsDirty = false;
    }

    private void EnsureSortedRenderList()
    {
        var splitByMirror = Scene.CurrentRenderSettings.BackfaceCulling;
        if (!_renderListDirty && _lastSortedBackfaceCull == splitByMirror)
        {
            if (_auxListsDirty)
                RebuildAuxLists();
            return;
        }
        _lastSortedBackfaceCull = splitByMirror;
        var sortSw = System.Diagnostics.Stopwatch.StartNew();
        _sortedRenderList.Clear();
        _waterStaticRenderers.Clear();
        _waterStaticEntries.Clear();
        _translucentRenderers.Clear();
        RebuildAuxLists();
        foreach (var comp in _registeredComponents)
        {
            if (_auxComponents.Contains(comp))
                continue;
            if (comp.Renderer is StaticMeshRenderer { IsLandscape: false } wSmr && AllDrawableSectionsAreWater(wSmr))
            {
                _waterStaticRenderers.Add(comp.Renderer);
                var (swMin, swMax) = GetWorldAabb(comp);
                var (swc, swrad) = GetOrComputeWorldSphere(comp);
                var pm = wSmr.PrimaryMaterial;
                var isSlurpS = (pm?.SourceName?.Contains("Slurp", StringComparison.OrdinalIgnoreCase) ?? false)
                               || (pm?.SourceName?.Contains("Slrup", StringComparison.OrdinalIgnoreCase) ?? false)
                               || (pm?.BaseMaterialName?.Contains("Slurp", StringComparison.OrdinalIgnoreCase) ?? false)
                               || (pm?.BaseMaterialName?.Contains("Slrup", StringComparison.OrdinalIgnoreCase) ?? false);
                _waterStaticEntries.Add(new CachedWaterEntry
                {
                    Renderer = comp.Renderer,
                    Min = swMin,
                    Max = swMax,
                    Center = swc,
                    Radius = swrad,
                    IsSlurp = isSlurpS
                });
            }
            else if (comp.Renderer is StaticMeshRenderer { IsLandscape: false } tSmr && tSmr.Materials.Length == 1
                     && tSmr.PrimaryMaterial is { IsTranslucent: true, IsWaterSurface: false, IsShadowProxy: false, IsImpostor: false }
                     && (tSmr.PrimaryMaterial.IsVolumetricOverlay || tSmr.PrimaryMaterial.IsSplineRoad || IsLargeFogOrCloud(comp, tSmr, GetOrComputeWorldSphere(comp).Radius)))
                _translucentRenderers.Add(comp.Renderer);
            else
                _sortedRenderList.Add(comp);
        }
        // Precompute O(N) compact sort keys once before sorting using reusable scratch arrays (zero LOH churn on MarkDirty!)
        var sortCount = _sortedRenderList.Count;
        if (sortCount > 1)
        {
            if (_sortKeysScratch.Length < sortCount)
                _sortKeysScratch = new ulong[Math.Max(sortCount, Math.Max(_sortKeysScratch.Length * 2, 256))];
            if (_sortCompScratch.Length < sortCount)
                _sortCompScratch = new MeshComponent[Math.Max(sortCount, Math.Max(_sortCompScratch.Length * 2, 256))];
            var keys = _sortKeysScratch;
            var compArr = _sortCompScratch;
            var comps = CollectionsMarshal.AsSpan(_sortedRenderList);
            for (var i = 0; i < sortCount; i++)
            {
                var comp = comps[i];
                var smr = comp.Renderer as StaticMeshRenderer;
                ulong maskBit = smr?.PrimaryMaterial is { IsMasked: true } or { IsTranslucent: true } ? 1UL : 0UL;
                ulong hlodBits = (ulong)((comp.IsImpostorOnly ? 1 : comp.HlodLevel) & 3);
                ulong impBit = comp.IsImpostorOnly ? 1UL : 0UL;
                ulong matHash = (uint)(smr?.PrimaryMaterial?.GetHashCode() ?? 0) & 0x0FFFFFFFUL;
                ulong geomHash = (uint)(smr?.SharedGeometry?.GetHashCode() ?? 0) & 0x1FFFFFFFUL;
                ulong mirBit = (splitByMirror && MeshRenderer.IsMirroredMatrix(comp.WorldMatrix)) ? 1UL : 0UL;
                keys[i] = (maskBit << 62) | (hlodBits << 60) | (impBit << 59) | (matHash << 31) | (geomHash << 2) | mirBit;
                compArr[i] = comp;
            }
            Array.Sort(keys, compArr, 0, sortCount);
            _sortedRenderList.Clear();
            _sortedRenderList.AddRange(compArr.AsSpan(0, sortCount));
            Array.Clear(compArr, 0, sortCount);
        }

        // Only rebuild the water mega-buffer when the actual water renderer set changed!
        var waterChanged = _prevWaterRefs.Count != _waterRenderers.Count;
        if (!waterChanged)
        {
            for (var wi = 0; wi < _waterRenderers.Count; wi++)
            {
                if (!ReferenceEquals(_prevWaterRefs[wi], _waterRenderers[wi]))
                {
                    waterChanged = true;
                    break;
                }
            }
        }
        if (waterChanged)
        {
            _prevWaterRefs.Clear();
            _prevWaterRefs.AddRange(_waterRenderers);
            _waterMegaDirty = true;
        }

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
            _soaCellIds = new int[count];
            _soaHlodLevels = new byte[count];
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

        // Rebuild HLOD cells from true world-space bounding-sphere centers so baked-origin HLOD proxies (pivot at 0,0,0)
        // ALWAYS map into the exact same cell as the detailed buildings/trees they represent (strict exclusive HLOD <-> LOD switching!)
        var anyHlodInScene = _hlodCells.Count > 0;
        var foliageGridCounts = _foliageGridCountsScratch; foliageGridCounts.Clear();
        var l0TreePos2m = _l0TreePos2mScratch; l0TreePos2m.Clear();
        var coloredImpostorPos2m = _coloredImpostorPos2mScratch; coloredImpostorPos2m.Clear();
        var persistentStructuralAabbs = _persistentStructuralAabbsScratch; persistentStructuralAabbs.Clear();
        for (var i = 0; i < count; i++)
        {
            var cPre = _sortedRenderList[i];
            if (cPre.HlodLevel > 0) anyHlodInScene = true;
            var preSmr = cPre.Renderer as StaticMeshRenderer;
            if (cPre.HlodLevel == 0 && !cPre.IsImpostorOnly)
            {
                if (IsDetailFoliageTree(cPre, preSmr))
                {
                    var (tc, _) = GetOrComputeWorldSphere(cPre);
                    l0TreePos2m.Add(((int)MathF.Floor(tc.X * 0.5f), (int)MathF.Floor(tc.Z * 0.5f)));
                }
                else
                {
                    var (_, pr) = GetOrComputeWorldSphere(cPre);
                    var aName = cPre.Actor?.Name;
                    var isMegaWallDetail = IsMacroWallOrFortress(aName);
                    // Exclude sky/cloud sheets, giant MeshPartition/CompiledSection mountain meshes, and Vista backdrop planes:
                    // their kilometer-wide AABBs previously matched & erased dozens of valid HLOD0/HLOD1 cells and MegaWall slabs!
                    var isGiantBackdrop = pr > 180f
                        || IsLargeFogOrCloud(cPre, preSmr, pr)
                        || (!string.IsNullOrEmpty(aName) && (
                            aName.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase)
                            || aName.Contains("UnderOcean", StringComparison.OrdinalIgnoreCase)
                            || aName.Contains("VistaMountain", StringComparison.OrdinalIgnoreCase)))
                        || (preSmr?.PrimaryMaterial?.BaseMaterialName is { } bm && (
                            bm.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase)
                            || bm.Contains("VistaMountain", StringComparison.OrdinalIgnoreCase)
                            || bm.Contains("UnderOcean", StringComparison.OrdinalIgnoreCase)));
                    if (!isGiantBackdrop)
                    {
                        var isPersistentPre = cPre.NeverDistanceCull
                            || isMegaWallDetail
                            || (preSmr is { IsLandscape: false } && pr >= 16f && aName is { } cNm
                                && (cNm.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                                    || cNm.Contains("Mountain", StringComparison.OrdinalIgnoreCase)));
                        if (isPersistentPre && pr >= 4f)
                        {
                            var (pMin, pMax) = GetWorldAabb(cPre);
                            if (pMax.X - pMin.X <= 320f && pMax.Z - pMin.Z <= 320f)
                                persistentStructuralAabbs.Add((pMin, pMax, isMegaWallDetail));
                        }
                    }
                }
            }
        }
        for (var i = 0; i < count; i++)
        {
            var cPre = _sortedRenderList[i];
            if (!cPre.IsImpostorOnly) continue;
            var (tc, _) = GetOrComputeWorldSphere(cPre);
            if (IsPointInsideExplicitDetailCell(tc.X, tc.Z, padMeters: 1.5f)) continue;
            var tbx = (int)MathF.Floor(tc.X * 0.5f);
            var tbz = (int)MathF.Floor(tc.Z * 0.5f);
            var nearL0 = false;
            for (var ox = -3; ox <= 3 && !nearL0; ox++)
            for (var oz = -3; oz <= 3; oz++)
            {
                if (l0TreePos2m.Contains((tbx + ox, tbz + oz))) { nearL0 = true; break; }
            }
            if (!nearL0)
                coloredImpostorPos2m.Add((tbx, tbz));
        }
        for (var i = 0; i < count; i++)
        {
            var cPre = _sortedRenderList[i];
            var preSmr = cPre.Renderer as StaticMeshRenderer;
            if (cPre.HlodLevel == 0 && preSmr is { IsLandscape: false, HasAnyMaskedMaterial: true })
            {
                var (fc, fr) = GetOrComputeWorldSphere(cPre);
                if (fr >= 1.2f)
                {
                    var gx = (int)MathF.Floor(fc.X / 16f);
                    var gz = (int)MathF.Floor(fc.Z / 16f);
                    foliageGridCounts[(gx, gz)] = foliageGridCounts.TryGetValue((gx, gz), out var cur) ? cur + 1 : 1;
                }
            }
        }
        ResetHlodCells();

        var currentGroup = 0;
        StaticMeshRenderer? prevBatchSmr = null;
        var prevMirrored = false;
        byte prevHlodLevel = 0;
        var prevImpostorOnly = false;
        var islandImpostorTrees = 0;
        var suppressedImpostorTrees = 0;
        for (var i = 0; i < count; i++)
        {
            var comp = _sortedRenderList[i];
            var renderer = comp.Renderer;
            var smr = renderer as StaticMeshRenderer;
            var canBatch = smr is { CanBatchInstance: true } && !HasPlanarReflectiveMat(smr);
            var isMirrored = MeshRenderer.IsMirroredMatrix(comp.WorldMatrix);
            var (center, radius) = GetOrComputeWorldSphere(comp);
            var normHlodForBatch = (byte)(comp.IsImpostorOnly ? 1 : Math.Clamp(comp.HlodLevel, (byte)0, (byte)2));

            if (canBatch)
            {
                if (prevBatchSmr is null
                    || prevHlodLevel != normHlodForBatch
                    || prevImpostorOnly != comp.IsImpostorOnly
                    || (splitByMirror && prevMirrored != isMirrored)
                    || !ReferenceEquals(prevBatchSmr.SharedGeometry, smr!.SharedGeometry)
                    || !prevBatchSmr.HasSameMaterialsAs(smr))
                {
                    currentGroup++;
                    prevBatchSmr = smr;
                    prevMirrored = isMirrored;
                    prevHlodLevel = normHlodForBatch;
                    prevImpostorOnly = comp.IsImpostorOnly;
                }
            }
            else
            {
                currentGroup++;
                prevBatchSmr = null;
                prevMirrored = false;
                prevHlodLevel = 0;
                prevImpostorOnly = false;
            }

            var (bMin, bMax) = GetWorldAabb(comp);
            var isGroundFol = renderer.IsGroundFoliage || (smr?.PrimaryMaterial is { IsBiomeGrass: true });
            var isBigFogCloud = IsLargeFogOrCloud(comp, smr, radius);
            var isSolidOcc = !isBigFogCloud && IsOpaqueStructuralOccluder(comp, smr, radius, bMin, bMax, isGroundFol);
            var skipFrustum = renderer is GridRenderer || isBigFogCloud;
            var actorNameLower = comp.Actor?.Name;
            var isLobbyBackdrop = !string.IsNullOrEmpty(actorNameLower) && (
                actorNameLower.Contains("BackPlate", StringComparison.OrdinalIgnoreCase)
                || actorNameLower.Contains("OpaquePlane", StringComparison.OrdinalIgnoreCase)
                || actorNameLower.Contains("InfinityBackplate", StringComparison.OrdinalIgnoreCase)
                || actorNameLower.Contains("InfinityFogPlate", StringComparison.OrdinalIgnoreCase)
                || actorNameLower.Contains("InfinityRibbon", StringComparison.OrdinalIgnoreCase)
                || actorNameLower.Contains("GroundMist", StringComparison.OrdinalIgnoreCase)
                || actorNameLower.Contains("FogCube", StringComparison.OrdinalIgnoreCase)
                || (actorNameLower.Equals("Plane_GEN_VARIABLE", StringComparison.OrdinalIgnoreCase) && !Scene.CurrentRenderSettings.IsWorldScene));
            var skipShadow = renderer is GridRenderer or WaterRenderer || isGroundFol || isBigFogCloud || isLobbyBackdrop || comp.IsImpostorOnly || renderer.IndexCount == 0 || smr is { IsLandscape: true };

            var isVfxEntry = false;
            if (smr?.Materials is { Length: > 0 } eMats)
            {
                for (var mi = 0; mi < eMats.Length; mi++)
                {
                    if (eMats[mi]?.IsVfxMaterial == true)
                    {
                        isVfxEntry = true;
                        break;
                    }
                }
            }

            var transposed = Matrix4.Transpose(comp.WorldMatrix);
            _entries[i] = new RenderEntry
            {
                Component = comp,
                Renderer = renderer,
                StaticRenderer = smr,
                Center = center,
                Radius = radius,
                BoundsMin = bMin,
                BoundsMax = bMax,
                TransposedWorld = transposed,
                BatchGroupId = currentGroup,
                CanBatch = canBatch,
                IsMirrored = isMirrored,
                IsGroundFoliage = isGroundFol,
                IsShadowProxy = renderer.IsShadowProxyMesh,
                IsSolidOccluder = isSolidOcc,
                SkipFrustumCull = skipFrustum,
                SkipShadow = skipShadow,
                IsVfx = isVfxEntry
            };

            _soaCx[i] = center.X;
            _soaCy[i] = center.Y;
            _soaCz[i] = center.Z;
            _soaRadius[i] = radius;
            _soaBatchGroupIds[i] = currentGroup;
            _soaTransposedMatrices[i] = transposed;
            byte flags = 0;
            if (renderer.IsShadowProxyMesh) flags |= NativeCuller.FlagShadowProxy;
            if (isGroundFol) flags |= NativeCuller.FlagGroundFoliage;
            if (skipFrustum) flags |= NativeCuller.FlagSkipFrustum;
            if (isSolidOcc) flags |= NativeCuller.FlagSolidOccluder;
            if (skipShadow) flags |= NativeCuller.FlagSkipShadow;
            if (comp.NeverDistanceCull
                || IsMacroWallOrFortress(comp.Actor?.Name)
                || (comp.HlodLevel == 0 && radius >= 3.2f && IsStructuralArchitecture(comp.Actor?.Name, smr)))
                flags |= NativeCuller.FlagStructural;
            else if (comp.HlodLevel > 0)
            {
                var actorNm = comp.Actor?.Name;
                var isImportantCliff = !string.IsNullOrEmpty(actorNm) && (
                    actorNm.Contains("Vega_Cliff_Medium", StringComparison.OrdinalIgnoreCase)
                    || actorNm.Contains("Vega_Cliff_Large", StringComparison.OrdinalIgnoreCase)
                    || actorNm.Contains("Cliff_Large", StringComparison.OrdinalIgnoreCase)
                    || actorNm.Contains("Cliff_Medium", StringComparison.OrdinalIgnoreCase));
                if (IsMacroIndestructibleHlod(comp, smr) || isImportantCliff || radius >= 38f)
                    flags |= NativeCuller.FlagStructural;
                else if (!comp.IsImpostorOnly && !IsDetailFoliageTree(comp, smr))
                    flags |= NativeCuller.FlagHlodSmall;
            }
            if (comp.IsImpostorOnly || (comp.HlodLevel > 0 && IsDetailFoliageTree(comp, smr)))
                flags |= NativeCuller.FlagImpostorTree;
            _soaFlags[i] = flags;

            byte bFlags = 0;
            if (canBatch) bFlags |= NativeCuller.BFlagCanBatch;
            if (isMirrored) bFlags |= NativeCuller.BFlagIsMirrored;
            if (smr?.SharedGeometry?.FarLodGeometry is not null || smr?.SharedGeometry?.ImpostorLodGeometry is not null) bFlags |= NativeCuller.BFlagHasMultiLod;
            var normHlod = (byte)Math.Clamp(comp.HlodLevel, (byte)0, (byte)2);
            if (normHlod == 0 && smr is { IsLandscape: false } && smr.SharedGeometry?.FarLodGeometry is not null)
            {
                // Universal ultra-dense small-prop/foliage LOD demotion (e.g. 10K-tri 1.6m garlands/foliage past 26m).
                var triDensityPerM2 = (smr.IndexCount / 3f) / MathF.Max(radius * radius, 0.5f);
                if (radius < 4.0f && triDensityPerM2 > 1200f)
                {
                    bFlags |= NativeCuller.BFlagDenseFoliage;
                }
                else if (smr.HasAnyMaskedMaterial && radius >= 1.2f && foliageGridCounts.Count > 0)
                {
                    var fgx = (int)MathF.Floor(center.X / 16f);
                    var fgz = (int)MathF.Floor(center.Z / 16f);
                    var clusterCount = 0;
                    for (var ox = -1; ox <= 1; ox++)
                    for (var oz = -1; oz <= 1; oz++)
                        if (foliageGridCounts.TryGetValue((fgx + ox, fgz + oz), out var cNum))
                            clusterCount += cNum;
                    // High-overdraw foliage cluster (bamboo groves, dense tree canopies): eligible for adaptive LOD demotion!
                    if (clusterCount >= 14)
                        bFlags |= NativeCuller.BFlagDenseFoliage;
                }
            }
            _soaBatchFlags[i] = bFlags;
            // FortMainHLOD proxies (HLOD0/HLOD1) bake buildings/ships/cliffs but NOT foliage trees!
            // Keep detail trees exempt from HLOD cell hiding so distant forests transition smoothly via 3D Far-LOD instead of popping out!
            var isDetailFoliageTree = normHlod == 0 && IsDetailFoliageTree(comp, smr);

            // Universal UE5 rule: actors with bNeverDistanceCull / !bIsSpatiallyLoaded / !bIsHLODRelevant / !bEnableAutoLODGeneration,
            // massive cliffs (>16m), MegaWall architecture, and detail foliage trees (unless IsImpostorOnly!) stay exempt from HLOD cell hiding.
            // TerrainRock / PropRock meshes ARE baked into FortMainHLOD so they belong to their HLOD cell to prevent double-draw overlap!
            var isMegaWallActor = IsMacroWallOrFortress(comp.Actor?.Name);
            var isDetailSplineRoad = normHlod == 0 && !comp.IsImpostorOnly && (
                (comp.Actor?.Name is { } rAct && (
                    rAct.Contains("LandscapeSplineMeshesActor", StringComparison.OrdinalIgnoreCase)
                    || rAct.Contains("SplineMeshComponent", StringComparison.OrdinalIgnoreCase)))
                || smr?.PrimaryMaterial is { IsSplineRoad: true });
            var isPersistentWorldActor = comp.NeverDistanceCull
                || isBigFogCloud
                || isDetailSplineRoad
                || (normHlod == 0 && !comp.IsImpostorOnly && isMegaWallActor)
                || (isDetailFoliageTree && !comp.IsImpostorOnly)
                || (normHlod == 0 && !comp.IsImpostorOnly && smr is { IsLandscape: false }
                    && radius >= 16f && comp.Actor?.Name is { } cliffNm && (
                        cliffNm.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                        || cliffNm.Contains("Mountain", StringComparison.OrdinalIgnoreCase)));
            var aabbMaxY = bMax.Y;

            if (comp.IsImpostorOnly)
            {
                var tbx = (int)MathF.Floor(center.X * 0.5f);
                var tbz = (int)MathF.Floor(center.Z * 0.5f);
                var overlapsDetailTree = IsPointInsideExplicitDetailCell(center.X, center.Z, padMeters: 1.5f);
                if (!overlapsDetailTree && l0TreePos2m.Count > 0)
                {
                    for (var ox = -3; ox <= 3 && !overlapsDetailTree; ox++)
                    for (var oz = -3; oz <= 3; oz++)
                    {
                        if (l0TreePos2m.Contains((tbx + ox, tbz + oz)))
                        {
                            overlapsDetailTree = true;
                            break;
                        }
                    }
                }
                if (overlapsDetailTree)
                {
                    _soaFlags[i] |= NativeCuller.FlagShadowProxy;
                    _soaCellIds[i] = -1;
                    _soaHlodLevels[i] = 255;
                    suppressedImpostorTrees++;
                }
                else
                {
                    var cellId = RegisterOrGetHlodCell(center, 128f, 0f, isHlodProxy: true, worldRadius: radius, hlodTier: 1, isImpostorOnly: true);
                    comp.HlodCellId = cellId;
                    _soaCellIds[i] = cellId;
                    _soaHlodLevels[i] = 1;
                    islandImpostorTrees++;
                }
            }
            else if (normHlod > 0 && IsDetailFoliageTree(comp, smr) && (l0TreePos2m.Count > 0 || coloredImpostorPos2m.Count > 0))
            {
                var actorName = comp.Actor?.Name ?? string.Empty;
                // Split multi-part giant trunks (e.g. MegaBananaTree_Trunk) have no matching standalone impostor proxy;
                // never hide them just because a nearby bush/tree sits inside their wide canopy AABB!
                var isSplitTrunk = actorName.Contains("_Trunk", StringComparison.OrdinalIgnoreCase);
                var tbx = (int)MathF.Floor(center.X * 0.5f);
                var tbz = (int)MathF.Floor(center.Z * 0.5f);
                var overlapsBetterTree = false;
                if (!isSplitTrunk)
                {
                    // Tight trunk-center matching (±4m) so neighboring trees never erase each other
                    const int searchBuckets = 2;
                    for (var ox = -searchBuckets; ox <= searchBuckets && !overlapsBetterTree; ox++)
                    for (var oz = -searchBuckets; oz <= searchBuckets; oz++)
                    {
                        var k = (tbx + ox, tbz + oz);
                        if (l0TreePos2m.Contains(k) || coloredImpostorPos2m.Contains(k))
                        {
                            overlapsBetterTree = true;
                            break;
                        }
                    }
                }
                if (overlapsBetterTree)
                {
                    _soaFlags[i] |= NativeCuller.FlagShadowProxy;
                    _soaCellIds[i] = -1;
                    _soaHlodLevels[i] = 255;
                    suppressedImpostorTrees++;
                }
                else
                {
                    var cellId = RegisterOrGetHlodCell(
                        center, 256f, 260f, normHlod > 0,
                        worldRadius: radius, hlodTier: normHlod,
                        hasExplicitGrid: comp.HasExplicitHlodGrid,
                        explicitGx: comp.HlodGridX,
                        explicitGz: comp.HlodGridZ,
                        explicitCellSize: comp.HlodGridSizeMeters,
                        aabbMaxY: aabbMaxY);
                    comp.HlodCellId = cellId;
                    _soaCellIds[i] = cellId;
                    _soaHlodLevels[i] = normHlod;
                }
            }
            else if (normHlod > 0 && persistentStructuralAabbs.Count > 0 && IsOverlappedByPersistentDetail(bMin, bMax, center, persistentStructuralAabbs, IsMacroWallOrFortress(comp.Actor?.Name)))
            {
                // Suppress duplicate HLOD proxies that sit directly on top of AlwaysLoaded/NeverDistanceCull rocks or MegaWall!
                _soaFlags[i] |= NativeCuller.FlagShadowProxy;
                _soaCellIds[i] = -1;
                _soaHlodLevels[i] = 255;
            }
            else if (!isPersistentWorldActor && (anyHlodInScene || comp.HlodCellId >= 0 || normHlod > 0))
            {
                var isPersistentMacro = normHlod == 1 && IsMacroIndestructibleHlod(comp, smr);
                var cellId = RegisterOrGetHlodCell(
                    center, normHlod >= 2 ? 256f : 128f, 420f,
                    isHlodProxy: normHlod > 0, worldRadius: radius, hlodTier: normHlod,
                    hasExplicitGrid: comp.HasExplicitHlodGrid, explicitGx: comp.HlodGridX,
                    explicitGz: comp.HlodGridZ, explicitCellSize: comp.HlodGridSizeMeters,
                    aabbMaxY: aabbMaxY, isPersistentMacro: isPersistentMacro);
                comp.HlodCellId = cellId;
                _soaCellIds[i] = cellId;
                // Prevent premature small-prop / pixel culling of major buildings & landmarks (>3.2m) before their cell switches to HLOD,
                // while letting tiny <3.2m clutter/fence/debris props cleanly distance- & pixel-cull on giant full maps!
                if (normHlod == 0 && radius >= 3.2f)
                    _soaFlags[i] |= NativeCuller.FlagStructural;
                _soaHlodLevels[i] = normHlod;
            }
            else
            {
                if (isDetailFoliageTree && anyHlodInScene)
                {
                    // Record forest cell detail presence so overlapping HLOD tree proxies stay hidden up close,
                    // while keeping _soaCellIds[i] = -1 so detail trees never disappear when FortMainHLOD lacks them!
                    RegisterOrGetHlodCell(center, 128f, 420f, isHlodProxy: false, worldRadius: radius, hlodTier: 0, aabbMaxY: aabbMaxY);
                }
                else if (isPersistentWorldActor && !isDetailFoliageTree && anyHlodInScene)
                {
                    // Report true persistent wall/cliff height to overlapping 128m/256m HLOD cells without hiding the persistent actor
                    RegisterOrGetHlodCell(center, 128f, 420f, isHlodProxy: false, worldRadius: radius, hlodTier: 0, aabbMaxY: aabbMaxY);
                    RegisterOrGetHlodCell(center, 256f, 420f, isHlodProxy: false, worldRadius: radius, hlodTier: 0, aabbMaxY: aabbMaxY);
                }
                if (isPersistentWorldActor)
                    _soaFlags[i] |= NativeCuller.FlagStructural;
                _soaCellIds[i] = -1;
                _soaHlodLevels[i] = normHlod;
            }
        }
        IslandImpostorTreeCount = islandImpostorTrees;
        SuppressedDuplicateImpostorTreeCount = suppressedImpostorTrees;
        LinkHlod128To256Blocks();

        // Compute total scene triangle budget once per scene rebuild (zero per-frame overhead!)
        long totalSceneTris = 0;
        for (var i = 0; i < count; i++)
        {
            ref readonly var e = ref _entries[i];
            if (!e.IsShadowProxy && e.Renderer is not GridRenderer)
                totalSceneTris += e.Renderer.IndexCount / 3;
        }
        for (var i = 0; i < _terrainEntries.Count; i++)
            totalSceneTris += _terrainEntries[i].Renderer.IndexCount / 3;
        for (var i = 0; i < _waterRenderers.Count; i++)
            totalSceneTris += _waterRenderers[i].IndexCount / 3;
        var localWaterCount = 0;
        for (var i = 0; i < _waterEntries.Count; i++)
        {
            if (_waterEntries[i].Renderer is WaterRenderer { IsLocalWaterBody: true })
                localWaterCount++;
        }
        Scene.GrassInteractionStats.WaterBodiesCount = localWaterCount;
        for (var i = 0; i < _waterStaticRenderers.Count; i++)
            totalSceneTris += _waterStaticRenderers[i].IndexCount / 3;
        for (var i = 0; i < _translucentRenderers.Count; i++)
            totalSceneTris += _translucentRenderers[i].IndexCount / 3;
        TotalSceneTriangles = totalSceneTris;
        TotalMeshEntryCount = count + _terrainEntries.Count + _translucentRenderers.Count + _waterStaticRenderers.Count;

        _translucentEntries.Clear();
        for (var i = 0; i < _translucentRenderers.Count; i++)
        {
            var tr = _translucentRenderers[i];
            if (tr.Component is { } tComp)
            {
                var (tc, trad) = GetOrComputeWorldSphere(tComp);
                _translucentEntries.Add(new CachedTranslucentEntry
                {
                    Renderer = tr,
                    Center = tc,
                    Radius = trad,
                    HasBounds = true,
                    IsPinnedCloud = IsLargeFogOrCloud(tComp, tr as StaticMeshRenderer, trad),
                    IsRoad = tr is StaticMeshRenderer rSmr && rSmr.PrimaryMaterial is { IsSplineRoad: true }
                });
            }
            else
            {
                _translucentEntries.Add(new CachedTranslucentEntry { Renderer = tr });
            }
        }

        // All bounding spheres are now baked into contiguous _entries[] & _translucentEntries[]; release duplicate dictionary memory
        lock (_worldSpheresLock)
        {
            _worldSpheres.Clear();
            _worldSpheres.TrimExcess();
        }
        _lastVisibleSnapshot.Clear();
        _lastVisibleSnapshot.TrimExcess();
        _skeletalEntryIndices.Clear();
        for (var i = 0; i < count; i++)
        {
            if (_entries[i].Renderer is SkeletalMeshRenderer)
                _skeletalEntryIndices.Add(i);
        }
        // Preserve hidden flags & selected inspected component across rebuilds!
        if (_hiddenComponents.Count > 0)
        {
            for (var i = 0; i < count; i++)
            {
                if (_hiddenComponents.Contains(_entries[i].Component))
                {
                    _hiddenOrigFlags[_entries[i].Component] = _soaFlags[i];
                    _soaFlags[i] |= (byte)(NativeCuller.FlagShadowProxy | NativeCuller.FlagSkipShadow);
                    _entries[i].IsShadowProxy = true;
                    _entries[i].SkipShadow = true;
                }
            }
        }
        var prevSelectedComp = _selectedInspectComponent;
        if (prevSelectedComp is null && SelectedInspectEntryIndex >= 0 && SelectedInspectEntryIndex < _entries.Length)
            prevSelectedComp = _entries[SelectedInspectEntryIndex].Component;
        SelectedInspectEntryIndex = -1;
        if (prevSelectedComp is not null)
        {
            for (var i = 0; i < count; i++)
            {
                if (ReferenceEquals(_entries[i].Component, prevSelectedComp) && !_hiddenComponents.Contains(prevSelectedComp))
                {
                    SelectedInspectEntryIndex = i;
                    break;
                }
            }
        }
        HoveredInspectEntryIndex = -1;
        DisposeDebugAndInspectResources();

        _renderListDirty = false;
        SceneVersion++;
        sortSw.Stop();
        if (count >= 5000 || sortSw.ElapsedMilliseconds >= 20)
            Serilog.Log.Information("[SORT_REBUILD] ms={Ms:0.0} entries={Count} sceneVer={Ver} aux={Aux}",
                sortSw.Elapsed.TotalMilliseconds, count, SceneVersion, _auxComponents.Count);
    }


    private (Vector3 Center, float Radius) GetOrComputeWorldSphere(MeshComponent component)
    {
        lock (_worldSpheresLock)
        {
            if (_worldSpheres.TryGetValue(component, out var cached))
                return cached;
        }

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
        {
            lock (_worldSpheresLock)
                _worldSpheres[component] = sphere;
        }

        return sphere;
    }

    private (Vector3 Min, Vector3 Max) GetWorldAabb(MeshComponent component)
    {
        var b = component.Renderer.BoundingBox;
        var minL = new Vector3(b.Min.X, b.Min.Z, b.Min.Y) * 0.01f;
        var maxL = new Vector3(b.Max.X, b.Max.Z, b.Max.Y) * 0.01f;
        if ((maxL - minL).LengthSquared < 1e-6f)
        {
            var (c, r) = GetOrComputeWorldSphere(component);
            return (c - new Vector3(r), c + new Vector3(r));
        }

        var world = component.WorldMatrix;
        var wMin = new Vector3(float.MaxValue);
        var wMax = new Vector3(float.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var pt = new Vector3(
                (corner & 1) != 0 ? maxL.X : minL.X,
                (corner & 2) != 0 ? maxL.Y : minL.Y,
                (corner & 4) != 0 ? maxL.Z : minL.Z);
            var wp = (new Vector4(pt, 1f) * world).Xyz;
            wMin = Vector3.ComponentMin(wMin, wp);
            wMax = Vector3.ComponentMax(wMax, wp);
        }
        return (wMin, wMax);
    }

    private static bool IsOverlappedByPersistentDetail(
        Vector3 hlodMin,
        Vector3 hlodMax,
        Vector3 hlodCenter,
        List<(Vector3 Min, Vector3 Max, bool IsMacroWall)> persistentAabbs,
        bool isMacroWall = false)
    {
        var hlodSpanX = MathF.Max(hlodMax.X - hlodMin.X, 1f);
        var hlodSpanZ = MathF.Max(hlodMax.Z - hlodMin.Z, 1f);
        var maxSpan = isMacroWall ? 300f : 180f;
        if (hlodSpanX > maxSpan || hlodSpanZ > maxSpan) return false;
        var minCoverage = isMacroWall ? 0.45f : 0.45f;
        var heightTol = isMacroWall ? 28f : 12f;

        for (var i = 0; i < persistentAabbs.Count; i++)
        {
            var (pMin, pMax, pIsMacroWall) = persistentAabbs[i];
            // Never let non-wall cliffs/rocks suppress macro fortress/MegaWall HLOD proxies!
            if (isMacroWall && !pIsMacroWall) continue;
            if (pMax.Y < hlodMax.Y - heightTol) continue;
            if (hlodCenter.X >= pMin.X - 6f && hlodCenter.X <= pMax.X + 6f
                && hlodCenter.Z >= pMin.Z - 6f && hlodCenter.Z <= pMax.Z + 6f)
            {
                var ovX = MathF.Max(0f, MathF.Min(hlodMax.X, pMax.X + 4f) - MathF.Max(hlodMin.X, pMin.X - 4f));
                var ovZ = MathF.Max(0f, MathF.Min(hlodMax.Z, pMax.Z + 4f) - MathF.Max(hlodMin.Z, pMin.Z - 4f));
                if ((ovX * ovZ) / (hlodSpanX * hlodSpanZ) >= minCoverage)
                    return true;
            }
        }
        return false;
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

    private bool IsAabbInFrustum(Vector3 min, Vector3 max)
    {
        for (var i = 0; i < 6; i++)
        {
            var p = _frustumPlanes[i];
            var px = p.X >= 0f ? max.X : min.X;
            var py = p.Y >= 0f ? max.Y : min.Y;
            var pz = p.Z >= 0f ? max.Z : min.Z;
            if (p.X * px + p.Y * py + p.Z * pz + p.W < 0f)
                return false;
        }
        return true;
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

    public bool TryGetSkeletalWorldBounds(out Vector3 center, out float radius)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var found = false;
        foreach (var component in _registeredComponents)
        {
            if (component.Renderer is not SkeletalMeshRenderer || component.Renderer.IndexCount == 0) continue;
            var b = component.Renderer.BoundingBox;
            var localMin = new Vector3(b.Min.X, b.Min.Z, b.Min.Y) * 0.01f;
            var localMax = new Vector3(b.Max.X, b.Max.Z, b.Max.Y) * 0.01f;
            var world = component.WorldMatrix;
            for (var cx = 0; cx < 2; cx++)
            for (var cy = 0; cy < 2; cy++)
            for (var cz = 0; cz < 2; cz++)
            {
                var p = (new Vector4(cx == 0 ? localMin.X : localMax.X, cy == 0 ? localMin.Y : localMax.Y, cz == 0 ? localMin.Z : localMax.Z, 1f) * world).Xyz;
                if (float.IsNaN(p.X) || float.IsNaN(p.Y) || float.IsNaN(p.Z) || float.IsInfinity(p.X) || float.IsInfinity(p.Y) || float.IsInfinity(p.Z))
                    continue;
                min = Vector3.ComponentMin(min, p);
                max = Vector3.ComponentMax(max, p);
                found = true;
            }
        }
        if (!found) { center = Vector3.Zero; radius = 1f; return false; }
        center = (min + max) * 0.5f;
        radius = Math.Clamp(((max - min) * 0.5f).Length, 0.5f, 8f);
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
        var showWaterNow = Scene.CurrentRenderSettings.ShowWater;
        var count = _dynamicComponents.Count;
        for (var i = 0; i < count; i++)
        {
            var rend = _dynamicComponents[i].Renderer;
            if (!showWaterNow && rend is WaterRenderer) continue;
            rend.Update(deltaTime);
        }
    }

    private static bool AllDrawableSectionsAreWater(StaticMeshRenderer smr)
    {
        var mats = smr.Materials;
        if (mats.Length == 0) return false;
        var anyWater = false;
        for (var i = 0; i < mats.Length; i++)
        {
            var m = mats[i];
            if (m is null || m.IsImpostor || m.IsShadowProxy) continue;
            if (!m.IsWaterSurface) return false;
            anyWater = true;
        }
        return anyWater;
    }

    public void RenderShadows(CameraComponent camera, ShadowMap shadowMap, int cascadeIndex = 0)
    {
        var shInvMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var shT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        EnsureSortedRenderList();
        var shT1 = System.Diagnostics.Stopwatch.GetTimestamp();

        var isWorld = Scene.CurrentRenderSettings.IsWorldScene;
        var halfExtent = shadowMap.GetCascadeHalfExtent(cascadeIndex, isWorld);
        var focus = shadowMap.GetCascadeCenter(cascadeIndex);
        var maxDist = isWorld ? halfExtent * 1.35f : 25f;
        // Match ExecuteShadowBatchesMdi minShadowRadius (0.85m / 4.0m) so culled shadows are never batched/uploaded!
        var minRadius = isWorld
            ? (cascadeIndex == 1 ? 5.5f : 0.85f)
            : 0f;

        var entries = _entries;
        var count = entries.Length;
        var lightMat = cascadeIndex == 0 ? shadowMap.LightSpaceMatrix : shadowMap.FarLightSpaceMatrix;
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
                IsWorld = isWorld ? 1 : 0,
                UseFrustum = 1,
                OnlyHlods = (isWorld && Scene.CurrentRenderSettings.ObjectLodMode == 3) ? 1 : 0
            };
            // Extract 6 orthographic shadow-frustum planes directly from lightMat -> cuts ~35-45% off-map shadow casters!
            unsafe
            {
                var c0 = lightMat.Column0;
                var c1 = lightMat.Column1;
                var c2 = lightMat.Column2;
                var c3 = lightMat.Column3;
                Span<Vector4> sPlanes = stackalloc Vector4[6]
                {
                    NormalizePlane(c3 + c0),
                    NormalizePlane(c3 - c0),
                    NormalizePlane(c3 + c1),
                    NormalizePlane(c3 - c1),
                    NormalizePlane(c3 + c2),
                    NormalizePlane(c3 - c2)
                };
                for (var pi = 0; pi < 6; pi++)
                {
                    var p = sPlanes[pi];
                    sp.FrustumPlanes[pi * 4 + 0] = p.X;
                    sp.FrustumPlanes[pi * 4 + 1] = p.Y;
                    sp.FrustumPlanes[pi * 4 + 2] = p.Z;
                    sp.FrustumPlanes[pi * 4 + 3] = p.W;
                }
            }
            var hlodCellCnt = _hlodCells.Count;
            var nativeVis = NativeCuller.CullShadows(
                count, _soaCx, _soaCy, _soaCz, _soaRadius, _soaFlags,
                _soaCellIds, _soaHlodLevels, _cellActiveTiers, hlodCellCnt,
                ref sp, _nativeVisibleBuf);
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
        var shT2 = System.Diagnostics.Stopwatch.GetTimestamp();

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
            var shT3 = System.Diagnostics.Stopwatch.GetTimestamp();

            if (matCount > 0)
            {
                UploadMatrixSpanToSsbo(_nativeOutMatrices.AsSpan(0, matCount));
                if (EnsureMdiShadersReady(needBindless: false))
                {
                    ExecuteShadowBatchesMdi(camera, shadowMap, cascadeIndex, batchCount, useNativeBatches: true, shadowLodTier);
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
            var shT4 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (nonInstCount > 0)
            {
                shadowMap.ShadowShader.Use();
                shadowMap.ShadowShader.SetMatrix4("uLightSpaceMatrix", cascadeIndex == 0 ? shadowMap.LightSpaceMatrix : shadowMap.FarLightSpaceMatrix);
                for (var i = 0; i < nonInstCount; i++)
                {
                    entries[_nativeOutNonInstanced[i]].Renderer.RenderShadow(shadowMap.ShadowShader);
                }
            }
            var shT5 = System.Diagnostics.Stopwatch.GetTimestamp();
            var bd = $"c{cascadeIndex} sort={(shT1 - shT0) * shInvMs:0.0} cull={(shT2 - shT1) * shInvMs:0.0} batch={(shT3 - shT2) * shInvMs:0.0} draw={(shT4 - shT3) * shInvMs:0.0}({_shadowMdiDetail}) nonInst={(shT5 - shT4) * shInvMs:0.0} vis={visSpan.Length} b={batchCount} m={matCount} ni={nonInstCount}";
            if (cascadeIndex == 0) { _shadowBreakdownC0 = bd; _shadowBreakdownC1 = string.Empty; }
            else { _shadowBreakdownC1 = bd; }
            LastShadowBreakdown = string.IsNullOrEmpty(_shadowBreakdownC1) ? _shadowBreakdownC0 : $"{_shadowBreakdownC0} | {_shadowBreakdownC1}";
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
                    ExecuteShadowBatchesMdi(camera, shadowMap, cascadeIndex, _instanceBatches.Count, useNativeBatches: false, shadowLodTier);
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

    private static bool HasPlanarReflectiveMat(StaticMeshRenderer? smr)
    {
        var mats = smr?.Materials;
        if (mats is null) return false;
        for (var i = 0; i < mats.Length; i++)
        {
            if (mats[i] is { IsPlanarReflective: true }) return true;
        }
        return false;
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
                          && settings.ViewMode is ERenderViewMode.Lit or ERenderViewMode.LodDebug or ERenderViewMode.MipmapDebug or ERenderViewMode.Wireframe or ERenderViewMode.Overdraw or ERenderViewMode.TerrainLodDebug or ERenderViewMode.OceanLodDebug or ERenderViewMode.DensityDebug or ERenderViewMode.WpoDebug;
        var camPos = camera.WorldPosition;
        var isOrthoCamera = camera.UseOrthographic;
        var showGroundFoliage = settings.ShowGroundFoliage;
        var maxGrassDistSq = settings.GroundFoliageDistance * settings.GroundFoliageDistance;

        var vp = view * proj;
        if (cullEnabled)
            ExtractFrustumPlanes(vp);

        // Frustum-cull terrain tiles once per frame (26-64 tiles -> <0.002ms!), sort front-to-back for Early-Z, and pack conservative terrain occluders
        _visibleTerrain.Clear();
        _terrainSortDistSq.Clear();
        var terrainOccBuf = _terrainOccBuf;
        if (terrainOccBuf.Length < _terrainEntries.Count * 4)
        {
            terrainOccBuf = new float[Math.Max(_terrainEntries.Count * 4, 64)];
            _terrainOccBuf = terrainOccBuf;
        }
        var terrainOccCount = 0;
        if (settings.ShowTerrain)
        {
            for (var ti = 0; ti < _terrainEntries.Count; ti++)
            {
                var te = _terrainEntries[ti];
                if (!cullEnabled || IsAabbInFrustum(te.Min, te.Max))
                {
                    _visibleTerrain.Add(te.Renderer);
                    var tdx = te.Center.X - camPos.X;
                    var tdy = te.Center.Y - camPos.Y;
                    var tdz = te.Center.Z - camPos.Z;
                    _terrainSortDistSq.Add(tdx * tdx + tdy * tdy + tdz * tdz);
                    // Flat 128x128m terrain tiles cannot be represented accurately by a sphere without falsely
                    // occluding props standing near slopes (e.g. crane towers). True terrain occlusion belongs
                    // to the GPU Hi-Z depth pyramid (Step 2); keep CPU software occlusion strictly on solid LOD0 buildings/rocks.
                }
            }
        }
        if (_visibleTerrain.Count > 1 && !(isOverdraw && !settings.WireframeUseCulling))
        {
            // Terrain tile count is tiny (16-64); in-place insertion sort has zero allocations and keeps exact front-to-back order.
            var tCount = _visibleTerrain.Count;
            for (var ti = 1; ti < tCount; ti++)
            {
                var curR = _visibleTerrain[ti];
                var curD = _terrainSortDistSq[ti];
                var j = ti - 1;
                while (j >= 0 && _terrainSortDistSq[j] > curD)
                {
                    _visibleTerrain[j + 1] = _visibleTerrain[j];
                    _terrainSortDistSq[j + 1] = _terrainSortDistSq[j];
                    j--;
                }
                _visibleTerrain[j + 1] = curR;
                _terrainSortDistSq[j + 1] = curD;
            }
        }

        var projScaleX = MathF.Abs(proj.M11);
        var projScaleY = MathF.Abs(proj.M22);
        var occluderCount = 0;
        var occludedCount = 0;

        var ts0 = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateHlodCellTiers(camPos, settings);
        var hlodCellCount = _hlodCells.Count;
        ReadOnlySpan<int> visSpan;
        if (NativeCuller.IsAvailable && count > 0)
        {
            unsafe
            {
                fixed (float* pTerrainOcc = terrainOccBuf)
                {
                    // Run AVX2+FMA frustum + small-prop + foliage + HLOD + terrain/building occlusion culling in native Rust
                    var cp = new NativeCuller.CullSceneParams
                    {
                        CamX = camPos.X,
                        CamY = camPos.Y,
                        CamZ = camPos.Z,
                        MaxGrassDistSq = maxGrassDistSq,
                        ProjScaleX = projScaleX,
                        ProjScaleY = projScaleY,
                        CullEnabled = cullEnabled ? 1 : 0,
                        SmallCullEnabled = smallPropCullEnabled ? 1 : 0,
                        SmallCullDist = MathF.Max(settings.SmallObjectCullDistance, 25f),
                        SmallCullMaxRadius = Math.Clamp(settings.SmallObjectCullMaxRadius, 0.35f, 8.0f),
                        ShowGroundFoliage = showGroundFoliage ? 1 : 0,
                        UseSoftwareOcclusion = (cullEnabled && settings.EnableTerrainOcclusionCulling && !isOrthoCamera) ? 1 : 0,
                        CullAggressiveness = Math.Clamp(settings.CullingAggressiveness, 0, 2),
                        OnlyHlods = (settings.IsWorldScene && settings.ObjectLodMode == 3) ? 1 : 0,
                        TerrainOccCount = terrainOccCount,
                        HlodCullEnabled = (!allowDebugBypassCull && settings.EnableHlodSmallCulling && settings.IsWorldScene) ? 1 : 0,
                        HlodCullDist = MathF.Max(settings.HlodSmallCullDistance, 150f),
                        HlodCullMaxRadius = Math.Clamp(settings.HlodSmallCullMaxRadius, 2.0f, 35.0f),
                        ImpostorTreeCullDist = MathF.Max(settings.ImpostorTreeCullDistance, 250f),
                        ImpostorSmallCullEnabled = (!allowDebugBypassCull && settings.EnableImpostorSmallCulling && settings.IsWorldScene) ? 1 : 0,
                        ImpostorSmallCullDist = MathF.Max(settings.ImpostorSmallCullDistance, 150f),
                        ImpostorSmallCullMinPx = Math.Clamp(settings.ImpostorSmallCullMinPixels, 0.5f, 16.0f),
                        TerrainOccPtr = terrainOccCount > 0 ? (ulong)pTerrainOcc : 0UL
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
                        _soaCellIds, _soaHlodLevels, _cellActiveTiers, hlodCellCount,
                        ref cp, _nativeVisibleBuf, out occluderCount, out occludedCount);

                    // Refine giant meshes (>120m radius) with exact World-AABB frustum test to eliminate off-screen Vista/CompiledSection peaks!
                    if (cullEnabled && nativeVis > 0)
                    {
                        var writeIdx = 0;
                        for (var ri = 0; ri < nativeVis; ri++)
                        {
                            var idx = _nativeVisibleBuf[ri];
                            ref readonly var e = ref entries[idx];
                            if (e.Radius > 120f && !e.SkipFrustumCull && !IsAabbInFrustum(e.BoundsMin, e.BoundsMax))
                                continue;
                            _nativeVisibleBuf[writeIdx++] = idx;
                        }
                        nativeVis = writeIdx;
                    }

                    visSpan = _nativeVisibleBuf.AsSpan(0, nativeVis);
                }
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

                if (cullEnabled && !e.SkipFrustumCull && (!IsSphereInFrustum(e.Center, e.Radius) || (e.Radius > 120f && !IsAabbInFrustum(e.BoundsMin, e.BoundsMax))))
                    continue;

                if (smallPropCullEnabled && !e.SkipFrustumCull && e.Radius < 1.35f)
                {
                    var dx = e.Center.X - camPos.X;
                    var dy = e.Center.Y - camPos.Y;
                    var dz = e.Center.Z - camPos.Z;
                    var distSq = dx * dx + dy * dy + dz * dz;
                    if ((e.Radius < 0.75f && distSq > 65f * 65f) || distSq > 115f * 115f)
                    {
                        occludedCount++;
                        continue;
                    }
                }

                _visibleIndices.Add(i);
            }
            visSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_visibleIndices);
        }
        LastOccluderCount = occluderCount;
        LastOccludedCount = occludedCount;
        if (NativeCuller.IsAvailable)
        {
            NativeCuller.GetLastOcclusionStats(out var swOcc, out var smallCulled);
            LastSoftwareOccludedCount = swOcc;
            LastSmallCulledCount = smallCulled;
        }
        else
        {
            LastSoftwareOccludedCount = 0;
            LastSmallCulledCount = occludedCount;
        }
        LastVisibleCount = visSpan.Length;
        if (settings.ObjectInspectMode || settings.ViewMode == ERenderViewMode.VfxDebug)
        {
            _lastVisibleSnapshot.Clear();
            for (var vi = 0; vi < visSpan.Length; vi++)
                _lastVisibleSnapshot.Add(visSpan[vi]);
        }
        if (TrackCellVisibilityDiagnostics && hlodCellCount > 0)
        {
            if (_lastFrameCellVisDetail.Length < hlodCellCount)
                _lastFrameCellVisDetail = new int[hlodCellCount];
            if (_lastFrameCellVisHlod.Length < hlodCellCount)
                _lastFrameCellVisHlod = new int[hlodCellCount];
            Array.Clear(_lastFrameCellVisDetail, 0, hlodCellCount);
            Array.Clear(_lastFrameCellVisHlod, 0, hlodCellCount);
            for (var vi = 0; vi < visSpan.Length; vi++)
            {
                var idx = visSpan[vi];
                var cid = _soaCellIds[idx];
                if (cid < 0 || cid >= hlodCellCount) continue;
                if (_soaHlodLevels[idx] == 0) _lastFrameCellVisDetail[cid]++;
                else _lastFrameCellVisHlod[cid]++;
            }
        }
        var ts1 = System.Diagnostics.Stopwatch.GetTimestamp();
        var invMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        LastCullMs = (ts1 - ts0) * invMs;

        // Batch contiguous identical (SharedGeometry, Materials) runs into GPU Hardware Instancing (GL.DrawElementsInstanced)!
        // In Native Rust mode, LOD tiering & Matrix4 SSBO packing run completely in compiled native code (zero C# List overhead)!
        var lodMode = settings.IsWorldScene ? (settings.ObjectLodMode == 3 ? 0 : settings.ObjectLodMode) : 1;
        var baseFarTh = MathF.Max(settings.LodDistance, 40f);
        var effFarTh = MathF.Max(baseFarTh * 0.72f, 40f);
        var farThSq = effFarTh * effFarTh;
        var midTh = baseFarTh * 0.28f;
        var midThSq = midTh * midTh;
        var visCount = visSpan.Length;
        var totalBatchesThisFrame = 0;
        long frameRenderedTris = 0;

        if (NativeCuller.IsAvailable && visCount > 0)
        {
            var bp = new NativeCuller.BuildBatchesParams
            {
                CamX = camPos.X,
                CamY = camPos.Y,
                CamZ = camPos.Z,
                MidThSq = midThSq,
                FarThSq = farThSq,
                LodMode = lodMode,
                SmartFoliageOverdraw = settings.EnableSmartFoliageOverdrawReduction ? 1 : 0
            };
            var batchCount = NativeCuller.BuildRenderBatches(
                visCount, _nativeVisibleBuf, _soaBatchGroupIds, _soaBatchFlags,
                _soaCx, _soaCy, _soaCz, _soaRadius, _soaTransposedMatrices,
                ref bp, _nativeOutMatrices, _nativeOutBatches, _nativeOutNonInstanced,
                out var matCount, out var nonInstCount);
            if (settings.IsWorldScene && (settings.IncludeHlods || settings.ObjectLodMode == 3) && batchCount > 0)
            {
                SplitFarImpostorBatches(camPos, settings, ref batchCount);
            }
            if (settings.IsWorldScene && batchCount > 0)
            {
                SplitFarWindowBatches(camPos, settings, ref batchCount);
            }
            totalBatchesThisFrame = batchCount;
            var ts2 = System.Diagnostics.Stopwatch.GetTimestamp();
            LastBatchMs = (ts2 - ts1) * invMs;

            var terrainDrawnByMdi = false;
            if (matCount > 0)
            {
                UploadMatrixSpanToSsbo(_nativeOutMatrices.AsSpan(0, matCount));
                if (EnsureMdiShadersReady(needBindless: true))
                {
                    frameRenderedTris += ExecuteColorBatchesMdi(camera, vp, batchCount, useNativeBatches: true, runZPrepass);
                    terrainDrawnByMdi = true;
                }
                else
                {
                    if (_visibleTerrain.Count > 0)
                    {
                        _visibleTerrain[0].BeginTerrainPass(camera);
                        for (var t = 0; t < _visibleTerrain.Count; t++)
                        {
                            frameRenderedTris += _visibleTerrain[t].RenderTerrainTileFast(camPos);
                        }
                        StaticMeshRenderer.EndTerrainPass();
                        terrainDrawnByMdi = true;
                    }
                    entries[_nativeOutBatches[0].RepEntryIdx].StaticRenderer!.BeginInstancedPass(camera);
                    for (var b = 0; b < batchCount; b++)
                    {
                        ref readonly var batch = ref _nativeOutBatches[b];
                        var rep = entries[batch.RepEntryIdx].StaticRenderer!;
                        rep.RenderInstancedBatch(
                            camera, batch.MatrixOffset, batch.Count, batch.IsMirrored != 0, batch.LodTier);
                        var g = rep.GetActiveLodGeometry(batch.LodTier);
                        if (g is not null) frameRenderedTris += (g.IndexCount / 3L) * batch.Count;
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
                {
                    frameRenderedTris += _visibleTerrain[t].RenderTerrainTileFast(camPos);
                }
                StaticMeshRenderer.EndTerrainPass();
                if (isWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            }

            _deferredSkeletalTranslucent.Clear();
            for (var i = 0; i < nonInstCount; i++)
            {
                var r = entries[_nativeOutNonInstanced[i]].Renderer;
                if (r is SkeletalMeshRenderer sk)
                {
                    sk.DeferTranslucentPass = true;
                    sk.Render(camera);
                    sk.DeferTranslucentPass = false;
                    if (sk.HasTranslucentSections)
                        _deferredSkeletalTranslucent.Add(sk);
                }
                else
                {
                    r.Render(camera);
                }
                if (r is not GridRenderer) frameRenderedTris += r.IndexCount / 3;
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
                        var sizeScale = e.Radius < 2.8f ? 0.35f : e.Radius < 6.0f ? 0.65f : e.Radius > 30.0f ? Math.Clamp(e.Radius / 16.0f, 1.0f, 16.0f) : 1.0f;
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
                        var sizeScale = e.Radius < 2.8f ? 0.35f : e.Radius < 6.0f ? 0.65f : e.Radius > 30.0f ? Math.Clamp(e.Radius / 16.0f, 1.0f, 16.0f) : 1.0f;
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
                    frameRenderedTris += ExecuteColorBatchesMdi(camera, vp, _instanceBatches.Count, useNativeBatches: false, runZPrepass);
                    terrainDrawnFallback = true;
                }
                else
                {
                    if (_visibleTerrain.Count > 0)
                    {
                        _visibleTerrain[0].BeginTerrainPass(camera);
                        for (var t = 0; t < _visibleTerrain.Count; t++)
                        {
                            frameRenderedTris += _visibleTerrain[t].RenderTerrainTileFast(camPos);
                        }
                        StaticMeshRenderer.EndTerrainPass();
                        terrainDrawnFallback = true;
                    }
                    _instanceBatches[0].Representative.BeginInstancedPass(camera);
                    for (var b = 0; b < _instanceBatches.Count; b++)
                    {
                        var (rep, offset, batchCount, isMirrored, lodTier) = _instanceBatches[b];
                        rep.RenderInstancedBatch(camera, offset, batchCount, isMirrored, lodTier);
                        var g = rep.GetActiveLodGeometry(lodTier);
                        if (g is not null) frameRenderedTris += (g.IndexCount / 3L) * batchCount;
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
                {
                    frameRenderedTris += _visibleTerrain[t].RenderTerrainTileFast(camPos);
                }
                StaticMeshRenderer.EndTerrainPass();
                if (isWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            }

            _deferredSkeletalTranslucent.Clear();
            for (var i = 0; i < _nonInstancedVisible.Count; i++)
            {
                var r = _nonInstancedVisible[i];
                if (r is SkeletalMeshRenderer sk)
                {
                    sk.DeferTranslucentPass = true;
                    sk.Render(camera);
                    sk.DeferTranslucentPass = false;
                    if (sk.HasTranslucentSections)
                        _deferredSkeletalTranslucent.Add(sk);
                }
                else
                {
                    r.Render(camera);
                }
                if (r is not GridRenderer) frameRenderedTris += r.IndexCount / 3;
            }
        }

        LastBatchCount = totalBatchesThisFrame;

        // Render GPU-instanced 3D terrain grass (and RVT rock/turtle surface grass!) via native Rust spatial chunk culling + 2-LOD!
        // Skip 3D grass in Wireframe mode or "Only HLODs" debug mode!
        var stFol = System.Diagnostics.Stopwatch.GetTimestamp();
        GpuProfiler.MarkPassStart(EGpuPass.FoliageGrass);
        var visFolTiles = 0;
        var folCalls = 0;
        var scatterCalls = 0;
        long frameFolTris = 0;
        if (settings.ShowTerrain && _foliageRenderers.Count > 0 && !isWireframe && settings.ObjectLodMode != 3 && settings.ShowGeneratedTerrainFoliage && settings.TerrainFoliageDensity > 0.01f)
        {
            var maxFolDist = MathF.Max(settings.GroundFoliageDistance, 25f);
            var densityFrac = Math.Clamp(settings.TerrainFoliageDensity * 0.25f, 0.0f, 1.0f);
            var begun = false;
            unsafe
            {
                var fcp = new NativeCuller.CullFoliageChunksParams
                {
                    CamX = camPos.X,
                    CamY = camPos.Y,
                    CamZ = camPos.Z,
                    MaxDist = maxFolDist,
                    DensityFrac = densityFrac,
                    LodDist = settings.EnableSmartFoliageOverdrawReduction ? 14.0f : 22.0f,
                    CullEnabled = cullEnabled ? 1 : 0
                };
                for (var pi = 0; pi < 6; pi++)
                {
                    var pl = _frustumPlanes[pi];
                    fcp.FrustumPlanes[pi * 4 + 0] = pl.X;
                    fcp.FrustumPlanes[pi * 4 + 1] = pl.Y;
                    fcp.FrustumPlanes[pi * 4 + 2] = pl.Z;
                    fcp.FrustumPlanes[pi * 4 + 3] = pl.W;
                }

                for (var i = 0; i < _foliageRenderers.Count; i++)
                {
                    var fol = _foliageRenderers[i];
                    if (fol.IsRvtSurfaceFoliage && !settings.EnableRvtTerrainBlend) continue;
                    var d = (fol.WorldCenter - camPos).Length - fol.WorldRadius;
                    if (d > maxFolDist) continue;
                    if (cullEnabled)
                    {
                        var bb = fol.BoundingBox;
                        if (bb.IsValid != 0)
                        {
                            // FBox is stored in UE centimeters (X=GL.X*100, Y=GL.Z*100, Z=GL.Y*100)
                            var bMin = new Vector3(MathF.Min(bb.Min.X, bb.Max.X) * 0.01f, MathF.Min(bb.Min.Z, bb.Max.Z) * 0.01f - 0.5f, MathF.Min(bb.Min.Y, bb.Max.Y) * 0.01f);
                            var bMax = new Vector3(MathF.Max(bb.Min.X, bb.Max.X) * 0.01f, MathF.Max(bb.Min.Z, bb.Max.Z) * 0.01f + 2.0f, MathF.Max(bb.Min.Y, bb.Max.Y) * 0.01f);
                            if ((bMax - bMin).LengthSquared > 0.001f && !IsAabbInFrustum(bMin, bMax)) continue;
                        }
                        else if (!IsSphereInFrustum(fol.WorldCenter, fol.WorldRadius)) continue;
                    }

                    if (!begun)
                    {
                        TerrainFoliageRenderer.BeginFoliagePass(TerrainFoliageRenderer.ActiveFoliageShader, camera);
                        begun = true;
                    }
                    visFolTiles++;
                    if (NativeCuller.IsAvailable && fol.ChunkCount > 0)
                    {
                        var ft = fol.RenderTileChunked(ref fcp, _foliageChunkDraws);
                        frameFolTris += ft;
                        if (ft > 0) folCalls++;
                    }
                    else
                    {
                        frameFolTris += fol.RenderTileFast(settings.TerrainFoliageDensity);
                        folCalls++;
                    }
                }
            }
            if (begun)
            {
                // Only run a grass Z-prepass when grass uses alpha-cutout discard; opaque discard-free grass is already
                // front-to-back sorted by Rust chunk culling, so a Z-prepass would double vertex/raster work for zero gain!
                var runGrassZPrepass = settings.EnableSmartFoliageOverdrawReduction
                                       && TerrainFoliageRenderer.HasGrassAlphaCutout
                                       && !isWireframe
                                       && !(isOverdraw && !settings.WireframeUseCulling);
                TerrainFoliageRenderer.EndFoliagePass(camera, runZPrepass: runGrassZPrepass);
            }
        }
        GpuProfiler.MarkPassEnd(EGpuPass.FoliageGrass);

        // Data-driven close-up LGT_* scatter layers (gravel pebbles, sand pebbles, wildflowers, 3D wheat, red/green crops, fallen leaves under trees)
        GpuProfiler.MarkPassStart(EGpuPass.GroundScatter);
        if (settings.ShowTerrain && _scatterGroups.Count > 0 && !isWireframe && settings.ObjectLodMode != 3 && settings.ShowGeneratedTerrainFoliage && settings.TerrainFoliageDensity > 0.01f)
        {
            var atmClock = settings.AtmosphereClockSec;
            // Benchmarked at 2204x1268: Ground Scatter is strongly overdraw/fragment-bound (scales ~3.1x with pixels),
            // so Z-prepass + discard-free Early-Z pass 2 eliminates 3-6x overlapping wheat shading per pixel!
            var runScatterZPrepass = settings.EnableSmartFoliageOverdrawReduction && !isWireframe && !(isOverdraw && !settings.WireframeUseCulling);
            foreach (var (layer, list) in _scatterGroups)
            {
                if (list.Count == 0 || !layer.MeshUploaded) continue;
                var maxLayerDist = MathF.Max(layer.MaxDistance, 12f);
                var densityFrac = Math.Clamp(settings.TerrainFoliageDensity * 0.25f * layer.DensityScale, 0.05f, 1.0f);
                var scatterLodDist = layer.Kind switch
                {
                    EScatterLayerKind.Wheat => settings.EnableSmartFoliageOverdrawReduction ? 18.0f : 32.0f,
                    EScatterLayerKind.Wildflowers => settings.EnableSmartFoliageOverdrawReduction ? 14.0f : 24.0f,
                    EScatterLayerKind.FallenLeaves => 14.0f,
                    EScatterLayerKind.GravelPebbles or EScatterLayerKind.SandPebbles => 12.0f,
                    _ => maxLayerDist
                };
                var layerBegun = false;
                unsafe
                {
                    var scp = new NativeCuller.CullFoliageChunksParams
                    {
                        CamX = camPos.X,
                        CamY = camPos.Y,
                        CamZ = camPos.Z,
                        MaxDist = maxLayerDist,
                        DensityFrac = densityFrac,
                        LodDist = scatterLodDist,
                        CullEnabled = cullEnabled ? 1 : 0
                    };
                    for (var pi = 0; pi < 6; pi++)
                    {
                        var pl = _frustumPlanes[pi];
                        scp.FrustumPlanes[pi * 4 + 0] = pl.X;
                        scp.FrustumPlanes[pi * 4 + 1] = pl.Y;
                        scp.FrustumPlanes[pi * 4 + 2] = pl.Z;
                        scp.FrustumPlanes[pi * 4 + 3] = pl.W;
                    }
                    for (var i = 0; i < list.Count; i++)
                    {
                        var sc = list[i];
                        var d = (sc.WorldCenter - camPos).Length - sc.WorldRadius;
                        if (d > maxLayerDist) continue;
                        if (cullEnabled)
                        {
                            var bb = sc.BoundingBox;
                            if (bb.IsValid != 0)
                            {
                                // FBox is stored in UE centimeters (X=GL.X*100, Y=GL.Z*100, Z=GL.Y*100)
                                var bMin = new Vector3(MathF.Min(bb.Min.X, bb.Max.X) * 0.01f, MathF.Min(bb.Min.Z, bb.Max.Z) * 0.01f - 0.5f, MathF.Min(bb.Min.Y, bb.Max.Y) * 0.01f);
                                var bMax = new Vector3(MathF.Max(bb.Min.X, bb.Max.X) * 0.01f, MathF.Max(bb.Min.Z, bb.Max.Z) * 0.01f + 2.0f, MathF.Max(bb.Min.Y, bb.Max.Y) * 0.01f);
                                if ((bMax - bMin).LengthSquared > 0.001f && !IsAabbInFrustum(bMin, bMax)) continue;
                            }
                            else if (!IsSphereInFrustum(sc.WorldCenter, sc.WorldRadius)) continue;
                        }
                        if (!layerBegun)
                        {
                            GroundScatterRenderer.BeginLayerPass(layer, camera, atmClock, willRunZPrepass: runScatterZPrepass && layer.AlphaCutout);
                            layerBegun = true;
                        }
                        if (NativeCuller.IsAvailable && sc.ChunkCount > 0)
                        {
                            var st = sc.RenderTileChunked(ref scp, _foliageChunkDraws);
                            frameFolTris += st;
                            if (st > 0) scatterCalls++;
                        }
                    }
                }
                if (layerBegun)
                    GroundScatterRenderer.EndLayerPass(layer, camera, atmClock, runZPrepass: runScatterZPrepass && layer.AlphaCutout);
            }
        }
        frameRenderedTris += frameFolTris;
        LastFoliageTriangles = frameFolTris;
        LastVisibleFoliageTiles = visFolTiles;
        LastFoliageDrawCalls = folCalls;
        LastScatterDrawCalls = scatterCalls;
        LastFoliageMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stFol) * invMs;
        GpuProfiler.MarkPassEnd(EGpuPass.GroundScatter);

        // Frustum-cull ALL WaterRenderer meshes using pre-cached world AABBs & spheres (0 Matrix4 corner transforms/frame!).
        // Looking straight up at the sky -> 0 visible water bodies, 0 water tris, 0 water draw calls, 0 SSR blit!
        _visibleWaterScratch.Clear();
        _visibleWaterStaticScratch.Clear();
        long frameWaterTris = 0;
        var visibleWaterDraws = 0;
        var nearestWaterDist = float.MaxValue;
        var anySsrEligibleWater = false;
        const float waterMinPxNdc = 2.2f / 540f;
        var waterPxThreshSq = waterMinPxNdc * waterMinPxNdc;
        if (settings.ShowWater && (settings.ShowOceanWater || settings.ShowInlandWaterBodies) && _waterEntries.Count > 0)
        {
            // Reuse cached view/proj from start of Render() to avoid redundant camera matrix math.
            var waterView = view;
            var waterProj = proj;
            var minRayDirY = -waterView.M23;
            if (MathF.Abs(waterProj.M22) > 1e-4f && MathF.Abs(waterProj.M11) > 1e-4f)
            {
                var rightY = waterView.M21;
                var upY = waterView.M22;
                var fwdY = -waterView.M23;
                minRayDirY = fwdY - MathF.Abs(upY) * (1f / MathF.Abs(waterProj.M22)) - MathF.Abs(rightY) * (1f / MathF.Abs(waterProj.M11));
            }
            var frustumLooksStrictlyUp = cullEnabled && minRayDirY > 0.002f;

            for (var i = 0; i < _waterEntries.Count; i++)
            {
                ref readonly var we = ref CollectionsMarshal.AsSpan(_waterEntries)[i];
                var wr = we.Renderer;
                var wd = 0f;
                if (wr.Component is not null)
                {
                    var waterR = wr as WaterRenderer;
                    var isLocalBody = waterR is { IsLocalWaterBody: true };
                    if (isLocalBody ? !settings.ShowInlandWaterBodies : !settings.ShowOceanWater)
                        continue;
                    if (cullEnabled)
                    {
                        var yOff = waterR is { IsCookedOceanMesh: true } ? (settings.WaterLevel - waterR.BaseWaterY) : (waterR is { IsLocalWaterBody: false } ? settings.WaterLevel : 0f);
                        var wMin = new Vector3(we.Min.X, we.Min.Y + yOff - 2f, we.Min.Z);
                        var wMax = new Vector3(we.Max.X, we.Max.Y + yOff + 2f, we.Max.Z);
                        if (frustumLooksStrictlyUp && wMax.Y < camPos.Y) continue;
                        if (!IsAabbInFrustum(wMin, wMax)) continue;
                    }
                    var distVec = we.Center - camPos;
                    var distSq = distVec.LengthSquared;
                    var dist = MathF.Sqrt(distSq);
                    wd = MathF.Max(0f, dist - we.Radius);
                    if (waterR is not null)
                    {
                        if (cullEnabled && waterR.IsLocalWaterBody)
                        {
                            // Skip tiny/distant inland ponds covering < 2.2px on screen (saves dozens of unbatched water draw calls!)
                            if (we.Radius < 14f && wd > 420f) continue;
                            if (!isOrthoCamera && wd > 160f && we.Radius * projScaleY * (we.Radius * projScaleY) < waterPxThreshSq * distSq) continue;
                        }
                        waterR.WaterLodTier = waterR.IsOuterHorizonRing
                            ? (wd > 2400f ? 3 : 2)
                            : waterR.IsCookedOceanMesh
                                ? (wd > 900f ? 2 : 1)
                                : (wd > 210f ? 1 : 0);
                        if (waterR.WaterLodTier < 2 && wd < 200f)
                            anySsrEligibleWater = true;
                    }
                }
                if (wd < nearestWaterDist) nearestWaterDist = wd;
                _visibleWaterScratch.Add(wr);
            }
        }
        if (settings.ShowWater && settings.ShowInlandWaterBodies && _waterStaticEntries.Count > 0)
        {
            for (var i = 0; i < _waterStaticEntries.Count; i++)
            {
                ref readonly var we = ref CollectionsMarshal.AsSpan(_waterStaticEntries)[i];
                var wr = we.Renderer;
                var wd = 0f;
                if (wr.Component is not null)
                {
                    var distVec = we.Center - camPos;
                    var distSq = distVec.LengthSquared;
                    wd = MathF.Max(0f, MathF.Sqrt(distSq) - we.Radius);
                    if (cullEnabled)
                    {
                        if ((we.Radius < 14f && wd > 380f) || !IsSphereInFrustum(we.Center, we.Radius)) continue;
                        if (!isOrthoCamera && wd > 140f && we.Radius * projScaleY * (we.Radius * projScaleY) < waterPxThreshSq * distSq) continue;
                    }
                }
                if (wd < nearestWaterDist) nearestWaterDist = wd;
                if (wd < 320f) anySsrEligibleWater = true;
                _visibleWaterStaticScratch.Add(wr);
            }
        }

        // Render sky dome / floor grid right after opaque + terrain + 3D grass (Early-Z rejects occluded pixels in 0 cycles)
        // and BEFORE the SSR copy so water reflections automatically capture the real sky, sun, moon, and clouds!
        // Timed OUTSIDE EGpuPass.Water and EGpuPass.SsrBlit so STAT GPU reports pure, non-overlapping pass costs.
        _gridRenderer?.Render(camera);

        // Project deferred UE5 decals onto opaque geometry BEFORE water/translucent passes so decals never stamp over water or glass.
        var decalDraws = (!isOverdraw && settings.UseTextures && settings.ViewMode is (ERenderViewMode.Lit or ERenderViewMode.Unlit))
            ? _decals.Render(camera)
            : 0;
        if (decalDraws > 0)
            MeshRenderer.InvalidateShaderFrameCache();
        LastDecalDrawCalls = decalDraws;

        // Snapshot opaque color + depth into half-res SSR copy FBO ONLY in Lit mode when SSR/foam-eligible water is within 200m!
        // (Own EGpuPass.SsrBlit timer — never nested inside EGpuPass.Water!)
        if (anySsrEligibleWater && settings.ShowWater && settings.EnableWaterSsr && settings.ViewMode == ERenderViewMode.Lit)
        {
            if (settings.UseTextures && Scene.ActiveSceneFramebuffer is { HasValidSsrCopy: false } waterSsrFbo)
                waterSsrFbo.CopyOpaqueToSsrTextures();
        }

        var stWat = System.Diagnostics.Stopwatch.GetTimestamp();
        GpuProfiler.MarkPassStart(EGpuPass.Water);

        // Render frustum-visible water planes via MultiDrawElementsBaseVertex (collapses 65 local water bodies -> 1-4 draws!).
        if (settings.ShowWater && _visibleWaterScratch.Count > 0)
        {
            WaterRenderer.BeginWaterPass(camera, (float)(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency));
            visibleWaterDraws += RenderVisibleWaterBatched(camera, settings, out var batchedWaterTris);
            frameWaterTris += batchedWaterTris;
            frameRenderedTris += batchedWaterTris;
            WaterRenderer.EndWaterPass();
        }

        // Render static-mesh water surfaces (pools, rivers, fountains) AFTER the opaque SSR copy with full SSR + depth foam!
        if (_visibleWaterStaticScratch.Count > 0 && settings.ShowWater)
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
            if (isOverdraw)
            {
                GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
                if (!settings.WireframeUseCulling)
                    GL.DepthFunc(DepthFunction.Always);
            }
            else
                GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.Zero);
            GL.DepthMask(false);

            visibleWaterDraws += RenderVisibleWaterStaticBatched(camera, settings, view, proj, out var staticWaterTris);
            frameWaterTris += staticWaterTris;
            frameRenderedTris += staticWaterTris;

            GL.DepthMask(true);
            if (isOverdraw && !settings.WireframeUseCulling)
                GL.DepthFunc(DepthFunction.Less);
            GL.Disable(EnableCap.Blend);
            if (settings.BackfaceCulling)
                GL.Enable(EnableCap.CullFace);
            Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0 + Scene.SsrColorTextureUnitIndex);
            Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0 + Scene.SsrDepthTextureUnitIndex);
            Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0 + Scene.WaterFoamTextureUnitIndex);
            Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0 + Scene.WaterNormalTextureUnitIndex);
            MeshRenderer.InvalidateShaderFrameCache();
        }
        LastWaterTriangles = frameWaterTris;
        LastWaterMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stWat) * invMs;
        GpuProfiler.MarkPassEnd(EGpuPass.Water);
        var stTr = System.Diagnostics.Stopwatch.GetTimestamp();
        GpuProfiler.MarkPassStart(EGpuPass.TranslucentAndVfx);

        // Render translucent glass / tanks / translucent props sorted back-to-front with proper alpha & additive blending!
        // Large map fog/cloud sheets ALWAYS bypass the 115m cull and 192-item closest-center cap so they never vanish up close!
        long frameTransTris = 0;
        var visibleTransDraws = 0;
        var legacyTransMask = !isOverdraw || (DebugOverdrawBucketMask & 32) != 0;
        if (legacyTransMask && settings.EnableTranslucentWindows && _translucentRenderers.Count > 0 && settings.ObjectLodMode != 3)
        {
            _translucentSortBuf.Clear();
            var bigCloudPinned = 0;
            for (var i = 0; i < _translucentEntries.Count; i++)
            {
                var te = _translucentEntries[i];
                var tr = te.Renderer;
                var distSq = 0f;
                if (te.HasBounds)
                {
                    distSq = (te.Center - camPos).LengthSquared;
                    if (!te.IsPinnedCloud)
                    {
                        var maxD = (te.IsRoad ? 480f : 115f) + te.Radius;
                        if (cullEnabled && (distSq > maxD * maxD || (!te.IsRoad && distSq > 900f && te.Radius * te.Radius < distSq * 0.00014f) || !IsSphereInFrustum(te.Center, te.Radius))) continue;
                    }
                    else
                    {
                        // Sort pinned clouds to the front of the list so cap eviction never drops them!
                        distSq = -1e9f - te.Radius;
                        bigCloudPinned++;
                    }
                }
                _translucentSortBuf.Add((tr, distSq));
            }

            var maxTranslucentPerFrame = 192 + bigCloudPinned;
            if (_translucentSortBuf.Count > maxTranslucentPerFrame)
            {
                _translucentSortBuf.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
                _translucentSortBuf.RemoveRange(maxTranslucentPerFrame, _translucentSortBuf.Count - maxTranslucentPerFrame);
            }
            if (_translucentSortBuf.Count > 1)
                _translucentSortBuf.Sort((a, b) => b.DistSq.CompareTo(a.DistSq));

            if (_translucentSortBuf.Count > 0)
            {
                if (!isOverdraw && Scene.ActiveSceneFramebuffer is { IsReady: true } ssrFbo)
                {
                    var needsTransDepthCopy = false;
                    if (!ssrFbo.HasValidSsrCopy && settings.EnableWaterSsr)
                    {
                        for (var ti = 0; ti < _translucentSortBuf.Count; ti++)
                        {
                            if (_translucentSortBuf[ti].Renderer is StaticMeshRenderer tSmr
                                && tSmr.PrimaryMaterial is { IsVolumetricOverlay: true } or { IsVfxMaterial: true })
                            {
                                needsTransDepthCopy = true;
                                break;
                            }
                        }
                    }
                    if (needsTransDepthCopy)
                    {
                        ssrFbo.CopyOpaqueToSsrTextures();
                        MeshRenderer.InvalidateShaderFrameCache();
                    }
                    if (ssrFbo.HasValidSsrCopy)
                        ssrFbo.BindSsrTextures(Scene.SsrColorTextureUnitIndex, Scene.SsrDepthTextureUnitIndex);
                }

                GL.Disable(EnableCap.CullFace);
                GL.Enable(EnableCap.Blend);
                GL.DepthMask(false);
                if (isOverdraw && !settings.WireframeUseCulling)
                    GL.DepthFunc(DepthFunction.Always);
                var currentAdditive = isOverdraw;
                var currentModulate = false;
                if (currentAdditive)
                    GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.One, BlendingFactor.Zero, BlendingFactor.One);
                else
                    GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.One);

                for (var i = 0; i < _translucentSortBuf.Count; i++)
                {
                    var tr = _translucentSortBuf[i].Renderer;
                    var blendMode = isOverdraw ? 1
                        : (tr is StaticMeshRenderer smr && smr.PrimaryMaterial is { IsAdditive: true, IsVolumetricOverlay: false }) ? 1
                        : (tr is StaticMeshRenderer smrMod && smrMod.PrimaryMaterial is { IsModulate: true, IsVolumetricOverlay: false }) ? 2
                        : 0;
                    if (blendMode != (currentAdditive ? 1 : currentModulate ? 2 : 0))
                    {
                        currentAdditive = blendMode == 1;
                        currentModulate = blendMode == 2;
                        if (blendMode == 1)
                            GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.One, BlendingFactor.Zero, BlendingFactor.One);
                        else if (blendMode == 2)
                            GL.BlendFuncSeparate(BlendingFactor.DstColor, BlendingFactor.Zero, BlendingFactor.Zero, BlendingFactor.One);
                        else
                            GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.One);
                    }
                    tr.Render(camera);
                    var tri = tr.IndexCount / 3;
                    frameTransTris += tri;
                    frameRenderedTris += tri;
                    visibleTransDraws++;
                }

                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
                if (isOverdraw && !settings.WireframeUseCulling)
                    GL.DepthFunc(DepthFunction.Less);
                GL.DepthMask(true);
                GL.Disable(EnableCap.Blend);
                if (settings.BackfaceCulling)
                    GL.Enable(EnableCap.CullFace);
            }
        }
        if (_deferredSkeletalTranslucent.Count > 0 && settings.ViewMode != ERenderViewMode.Wireframe)
        {
            MeshRenderer.InvalidateShaderFrameCache();
            for (var i = 0; i < _deferredSkeletalTranslucent.Count; i++)
                _deferredSkeletalTranslucent[i].RenderDeferredTranslucent(camera);
            _deferredSkeletalTranslucent.Clear();
        }
        var vfxDraws = (settings.ShowVfxParticles && settings.ViewMode != ERenderViewMode.Wireframe)
            ? _vfxBillboards.Render(camera, settings.AtmosphereClockSec)
            : 0;
        LastTranslucentTriangles = frameTransTris;
        LastTransMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stTr) * invMs;
        GpuProfiler.MarkPassEnd(EGpuPass.TranslucentAndVfx);
        LastWaterDrawCalls = visibleWaterDraws;
        LastTranslucentDrawCalls = visibleTransDraws;
        LastVfxDrawCalls = vfxDraws;
        LastObjectsOnScreen = LastVisibleCount + _visibleTerrain.Count + _visibleWaterScratch.Count + _visibleWaterStaticScratch.Count + visibleTransDraws;
        LastTotalDrawCalls = LastDrawCallCount + _lastZPrepassDrawCalls + _lastShadowDrawCalls + decalDraws + visibleWaterDraws + visibleTransDraws + folCalls + scatterCalls + vfxDraws + 1;

        LastRenderedTriangles = frameRenderedTris;

        // Universal underwater detection: covers ALL water bodies (ocean, elevated rivers, mountain lakes, pools, Slurp rivers)!
        if (settings.IsWorldScene && settings.ShowWater && settings.ViewMode == ERenderViewMode.Lit
            && TryGetWaterSurfaceAt(camPos, settings.WaterLevel, out var uwSurfY, out var uwIsSlurp))
        {
            Scene.ActiveWaterSurfaceY = uwSurfY;
            Scene.ActiveUnderwaterDepth = MathF.Max(0f, uwSurfY - camPos.Y);
            Scene.ActiveUnderwaterIsSlurp = uwIsSlurp;
        }
        else
        {
            Scene.ActiveWaterSurfaceY = settings.WaterLevel;
            Scene.ActiveUnderwaterDepth = 0f;
            Scene.ActiveUnderwaterIsSlurp = false;
        }

        if (settings.ViewMode == ERenderViewMode.VfxDebug)
            RenderVfxBoundingBoxes(vp);
        if (settings.ViewMode == ERenderViewMode.LightsCameras)
        {
            GpuProfiler.MarkPassStart(EGpuPass.Gizmos);
            RenderLightsAndCamerasGizmos(camera, settings.IsWorldScene);
            GpuProfiler.MarkPassEnd(EGpuPass.Gizmos);
        }
        else if (settings.ViewMode == ERenderViewMode.Collisions)
        {
            GpuProfiler.MarkPassStart(EGpuPass.Gizmos);
            RenderCollisionGizmos(camera, settings.IsWorldScene);
            GpuProfiler.MarkPassEnd(EGpuPass.Gizmos);
        }
        else if (settings.GpuStatsLevel >= 2 && _entries.Length <= 512)
        {
            var rigCols = 0;
            for (var i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].Component is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent sk
                    && sk.Renderer is SkeletalMeshRenderer smr)
                {
                    rigCols += smr.Pose.BodyColliderCount;
                }
            }
            Scene.GrassInteractionStats.BodyCollidersActive = rigCols;
        }

        if (settings.ObjectInspectMode)
        {
            var t = (float)(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
            var pulse = 0.5f + 0.5f * MathF.Sin(t * 7.5f);

            if (SelectedInspectEntryIndex >= 0 && SelectedInspectEntryIndex < _entries.Length)
            {
                var isSameHovered = HoveredInspectEntryIndex == SelectedInspectEntryIndex;
                var selCol = isSameHovered
                    ? new Vector4(1.0f, 0.72f + 0.24f * pulse, 0.08f + 0.45f * pulse, 0.65f + 0.35f * pulse)
                    : new Vector4(1.0f, 0.72f, 0.08f, 0.98f);
                var selWidth = isSameHovered ? (2.6f + 1.4f * pulse) : 2.8f;
                var selFill = isSameHovered ? (0.06f + 0.08f * pulse) : 0.06f;
                RenderMeshSilhouetteOutline(vp, SelectedInspectEntryIndex, selCol, selWidth, selFill);
            }

            if (HoveredInspectEntryIndex >= 0 && HoveredInspectEntryIndex < _entries.Length && HoveredInspectEntryIndex != SelectedInspectEntryIndex)
            {
                var hoverCol = new Vector4(0.15f + 0.50f * pulse, 0.92f + 0.08f * pulse, 1.0f, 0.30f + 0.70f * pulse);
                RenderMeshSilhouetteOutline(vp, HoveredInspectEntryIndex, hoverCol, 2.0f + 1.6f * pulse, 0.02f + 0.11f * pulse);
            }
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
        if (IsAuxComponent(meshComponent))
        {
            _auxComponents.Add(meshComponent);
            _auxListsDirty = true;
        }
        else
        {
            _renderListDirty = true;
        }
    }


    public void UnregisterComponent(Component component)
    {
        if (component is not MeshComponent meshComponent) return;

        lock (_worldSpheresLock)
            _worldSpheres.Remove(meshComponent);
        _dynamicComponents.Remove(meshComponent);
        if (!_registeredComponents.Remove(meshComponent))
        {
            throw new RenderingXException("Mesh component is not registered with this mesh render system.");
        }
        if (_auxComponents.Remove(meshComponent))
            _auxListsDirty = true;
        else
            _renderListDirty = true;
    }
}
