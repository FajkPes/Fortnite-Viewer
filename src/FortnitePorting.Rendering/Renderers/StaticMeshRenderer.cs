using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Shared.Options;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Renderers;

public class StaticMeshRenderer : MeshRenderer
{
    private static Lazy<RenderMaterial> SharedDefaultMaterial = new(() => new RenderMaterial());
    public static void ResetSharedDefaultMaterial()
    {
        SharedDefaultMaterial = new(() => new RenderMaterial());
        _cachedInstancedShader = null;
        _cachedShadowShader = null;
        LastBoundGeometry = null;
        LastBoundMaterial = null;
        LastShadowBoundGeometry = null;
    }
    private static readonly List<Section> EmptySections = [];

    public List<Section> Sections = EmptySections;
    public RenderMaterial[] Materials = [];
    public string?[]? DeferredMaterialPaths { get; private set; }
    public string?[]? DebugMaterialPaths { get; private set; }
    public List<(string Path, int Index)>? DebugTextureDataPaths { get; private set; }
    public List<(string Path, int Index)>? DeferredTextureDataPaths { get; private set; }
    public Vector3? DeferredCustomPrimitiveColor { get; set; }
    public float DeferredCustomPrimitiveAlpha { get; set; }
    public bool DeferredCustomPrimitiveColorIsInstance { get; set; }
    public bool HasDeferredMaterials => DeferredMaterialPaths is not null;

    private readonly SharedStaticMeshGeometry? _sharedGeometry;
    private readonly bool _isLandscape;
    public bool IsLandscape => _isLandscape;
    private static int _lastLandscapeUniformFrameId;
    private static ShaderProgram? _lastLandscapeUniformShader;
    private static ShaderProgram? _landscapeRealLitShader;
    private static ShaderProgram? _activeTerrainShader;
    private static ShaderProgram EnsureLandscapeRealLitShader()
    {
        if (_landscapeRealLitShader is null)
        {
            _landscapeRealLitShader = ShaderProgram.GetOrCreate("landscape", "landscape_real_lit");
        }
        if (!_landscapeRealLitShader.IsLinked)
        {
            _landscapeRealLitShader.Generate();
            _landscapeRealLitShader.Link();
        }
        return _landscapeRealLitShader;
    }
    private uint[][]? _pendingTerrainLodIndices;
    private int[]? _terrainLodIbos;
    private int[]? _terrainLodIndexCounts;
    private Vector3 _terrainWorldMin;
    private Vector3 _terrainWorldMax;
    private bool _terrainWorldBoundsCached;
    private byte[]? _pendingWeightRgba0;
    private byte[]? _pendingWeightRgba1;
    private byte[]? _pendingWeightRgba2;
    private int _weightWidth;
    private int _weightHeight;
    private float _weightLocalMinX;
    private float _weightLocalMinZ;
    private float _weightLocalSpanX;
    private float _weightLocalSpanZ;
    private int _tileWeightArrayTex;
    private Vector4 _tileWeightWorldBounds;
    private bool _tileWeightAxisAligned;
    private bool _tileWeightBoundsComputed;
    public bool HasDynamicTerrainLod => _terrainLodIbos is { Length: > 1 };
    public int LastTerrainLodLevel { get; private set; }
    public bool HasAnyMaskedMaterial
    {
        get
        {
            var mats = Materials;
            for (var i = 0; i < mats.Length; i++)
                if (mats[i] is { IsMasked: true, IsShadowProxy: false, IsImpostor: false })
                    return true;
            return false;
        }
    }

    public override int IndexCount => _sharedGeometry?.IndexCount ?? base.IndexCount;

    /// <summary>
    /// Fast offline constructor for snapshot-loaded static meshes (.fpmap):
    /// attaches already-reconstructed materials directly (HasDeferredMaterials == false).
    /// </summary>
    public StaticMeshRenderer(
        SharedStaticMeshGeometry sharedGeometry,
        RenderMaterial[] materials) : base(ShaderProgram.GetOrCreate("shader"))
    {
        _sharedGeometry = sharedGeometry;
        BoundingBox = _sharedGeometry.BoundingBox;
        Sections = _sharedGeometry.Sections;
        Materials = materials.Length > 0 ? materials : SharedDefaultMaterial.Value.SingleArray;
    }

    /// <summary>
    /// Fast zero-UStaticMesh constructor for world instances whose geometry and default material paths
    /// are already cached in StaticMeshGeometryCache (zero .utoc reads, zero IoPackage RAM retention!).
    /// </summary>
    public StaticMeshRenderer(
        SharedStaticMeshGeometry sharedGeometry,
        Dictionary<int, string>? overrideMaterialPaths = null,
        List<(string Path, int Index)>? deferredTextureDataPaths = null) : base(ShaderProgram.GetOrCreate("shader"))
    {
        _sharedGeometry = sharedGeometry;
        BoundingBox = _sharedGeometry.BoundingBox;

        var sharedSections = _sharedGeometry.Sections;
        var defaultPaths = _sharedGeometry.DefaultMaterialPaths;
        var slotCount = ComputeSlotCount(sharedSections, _sharedGeometry.MidLodGeometry, _sharedGeometry.FarLodGeometry, defaultPaths.Length);

        Sections = sharedSections;
        Materials = SharedDefaultMaterial.Value.SingleArray;
        if (slotCount > 0)
        {
            if (overrideMaterialPaths is null && defaultPaths.Length >= slotCount)
            {
                // Share the immutable defaultPaths array directly across thousands of identical instances (saves millions of allocations!)
                DeferredMaterialPaths = defaultPaths;
            }
            else
            {
                var paths = new string?[slotCount];
                for (var matIdx = 0; matIdx < slotCount; matIdx++)
                {
                    if (overrideMaterialPaths is not null && overrideMaterialPaths.TryGetValue(matIdx, out var slotOverridePath))
                        paths[matIdx] = slotOverridePath;
                    else if (matIdx < defaultPaths.Length)
                        paths[matIdx] = defaultPaths[matIdx];
                }
                DeferredMaterialPaths = paths;
            }
            if (RenderMaterial.EnableDiagnostics)
            {
                DebugMaterialPaths = DeferredMaterialPaths;
                DebugTextureDataPaths = deferredTextureDataPaths;
            }
            DeferredTextureDataPaths = deferredTextureDataPaths;
        }
    }

    public StaticMeshRenderer(
        UStaticMesh staticMesh,
        List<KeyValuePair<UBuildingTextureData, int>>? textureData = null,
        int lodLevel = 0,
        Dictionary<int, UMaterialInterface>? overrideMaterials = null,
        Dictionary<string, UMaterialInterface>? swapMaterials = null,
        bool skipMaterials = false,
        Dictionary<int, string>? overrideMaterialPaths = null,
        List<(string Path, int Index)>? deferredTextureDataPaths = null) : base(ShaderProgram.GetOrCreate("shader"))
    {
        _sharedGeometry = StaticMeshGeometryCache.GetOrCreate(staticMesh, lodLevel);
        BoundingBox = _sharedGeometry.BoundingBox;

        var sharedSections = _sharedGeometry.Sections;
        var slotCount = ComputeSlotCount(sharedSections, _sharedGeometry.MidLodGeometry, _sharedGeometry.FarLodGeometry, staticMesh.Materials.Length);

        if (skipMaterials)
        {
            Sections = sharedSections;
            Materials = SharedDefaultMaterial.Value.SingleArray;
            if (slotCount > 0)
            {
                var defaultPaths = _sharedGeometry.DefaultMaterialPaths;
                if (overrideMaterialPaths is null && overrideMaterials is null && defaultPaths.Length >= slotCount)
                {
                    DeferredMaterialPaths = defaultPaths;
                }
                else
                {
                    var paths = new string?[slotCount];
                    for (var matIdx = 0; matIdx < slotCount; matIdx++)
                    {
                        if (overrideMaterialPaths is not null && overrideMaterialPaths.TryGetValue(matIdx, out var slotOverridePath))
                        {
                            paths[matIdx] = slotOverridePath;
                        }
                        else if (overrideMaterials is not null && overrideMaterials.TryGetValue(matIdx, out var slotOverride))
                        {
                            paths[matIdx] = slotOverride.GetPathName();
                        }
                        else if (matIdx < defaultPaths.Length)
                        {
                            paths[matIdx] = defaultPaths[matIdx];
                        }
                        else if (matIdx < staticMesh.Materials.Length && staticMesh.Materials[matIdx] is { IsNull: false } matRef)
                        {
                            // Resolve path string WITHOUT loading the material package or decoding any textures!
                            paths[matIdx] = matRef.ResolvedObject?.GetPathName();
                        }
                    }
                    DeferredMaterialPaths = paths;
                }
                if (RenderMaterial.EnableDiagnostics)
                {
                    DebugMaterialPaths = DeferredMaterialPaths;
                    DebugTextureDataPaths = deferredTextureDataPaths;
                }
                DeferredTextureDataPaths = deferredTextureDataPaths;
            }
            return;
        }

        Sections = sharedSections;
        Materials = new RenderMaterial[slotCount];
        if (Materials.Length == 0) return;

        for (var i = 0; i < Materials.Length; i++)
            Materials[i] = SharedDefaultMaterial.Value;

        for (var matIdx = 0; matIdx < slotCount; matIdx++)
        {
            UMaterialInterface? resolvedMaterial = null;
            if (overrideMaterials is not null && overrideMaterials.TryGetValue(matIdx, out var slotOverride))
            {
                resolvedMaterial = slotOverride;
            }
            else if (matIdx < staticMesh.Materials.Length
                     && (staticMesh.Materials[matIdx]?.TryLoad(out var sectionMaterial) ?? false)
                     && sectionMaterial is UMaterialInterface matInterface)
            {
                resolvedMaterial = matInterface;
            }

            if (resolvedMaterial is not null && swapMaterials is not null
                && swapMaterials.TryGetValue(resolvedMaterial.Name, out var swapped))
            {
                resolvedMaterial = swapped;
            }

            if (resolvedMaterial is not null)
            {
                var hasTextureData = textureData?.Count > 0;
                Materials[matIdx] = hasTextureData
                    ? MaterialCache.GetOrCreateWithTextureData(resolvedMaterial, textureData!, allowOverrideMaterial: matIdx == 0)
                    : MaterialCache.GetOrCreate(resolvedMaterial);
            }
        }
        PropagateSnowOverrideToFoliageSlots(Materials);
    }

    private static int ComputeSlotCount(
        List<Section> sections,
        SharedStaticMeshGeometry? midGeom,
        SharedStaticMeshGeometry? farGeom,
        int minMaterialArrayLen)
    {
        var maxIdx = -1;
        for (var i = 0; i < sections.Count; i++)
            if (sections[i].MaterialIndex > maxIdx) maxIdx = sections[i].MaterialIndex;
        if (midGeom is { Sections: { } midSecs })
            for (var i = 0; i < midSecs.Count; i++)
                if (midSecs[i].MaterialIndex > maxIdx) maxIdx = midSecs[i].MaterialIndex;
        if (farGeom is { Sections: { } farSecs })
            for (var i = 0; i < farSecs.Count; i++)
                if (farSecs[i].MaterialIndex > maxIdx) maxIdx = farSecs[i].MaterialIndex;
        var slotCount = Math.Max(sections.Count, maxIdx + 1);
        return Math.Max(slotCount, minMaterialArrayLen);
    }

    public readonly record struct PreparedLandscapeData(
        float[] Vertices,
        uint[] Indices,
        FBox Bounds,
        int VertexStride = 19,
        int BaseSurfaceVertexCount = 0,
        uint[][]? DynamicLodIndices = null,
        byte[]? WeightRgba0 = null,
        byte[]? WeightRgba1 = null,
        byte[]? WeightRgba2 = null,
        int WeightWidth = 0,
        int WeightHeight = 0,
        float WeightLocalMinX = 0f,
        float WeightLocalMinZ = 0f,
        float WeightLocalSpanX = 0f,
        float WeightLocalSpanZ = 0f);

    private static int[] BuildLodGridAxisNodes(int compVerts, int step)
    {
        var last = compVerts - 1;
        var list = new List<int>((compVerts / Math.Max(step, 1)) + 2);
        for (var p = 0; p < last; p += step)
            list.Add(p);
        if (list.Count == 0 || list[^1] != last)
            list.Add(last);
        return list.ToArray();
    }

    public static PreparedLandscapeData? PrepareLandscapeData(
        ALandscapeProxy landscapeProxy,
        int mipLevel = 3,
        Func<FVector, (float U, float V)>? terrainUvMapper = null,
        float localScaleY = 100f)
    {
        var isDynamicAutoLod = mipLevel < 0;
        var effectiveMip = isDynamicAutoLod ? 0 : mipLevel;
        using var convertedMesh = LandscapeMeshDto.CreateFastPreview(landscapeProxy, effectiveMip);
        if (convertedMesh.LODs.Count == 0)
            return null;

        var lod = convertedMesh.LODs[0];
        var indices = lod.Indices;
        var bounds = convertedMesh.Bounds;

        var vertices = lod.Vertices;
        var colors = lod.VertexColors is { Length: > 0 } ? lod.VertexColors[0].Colors : null;
        var biomeMeta = lod.VertexColors is { Length: > 1 } ? lod.VertexColors[1].Colors : null;
        const int stride = 24; // Pos(3), Norm(3), Tan/BiomeWeights(4), UV(2), Color(4), MorphDelta(4), BiomeMeta(4)
        var baseVertCount = vertices.Length;

        var compCount = Math.Max(landscapeProxy.LandscapeComponents?.Length ?? 0, 1);
        var vertsPerComp = baseVertCount / compCount;
        var compVerts = (int)Math.Round(Math.Sqrt(vertsPerComp));
        var canBuildDynamicLod = isDynamicAutoLod
                                 && compVerts >= 17
                                 && compVerts * compVerts * compCount == baseVertCount
                                 && indices.Length >= 3;

        var skirtPerComp = canBuildDynamicLod ? compVerts * 4 : 0;
        var totalVertCount = baseVertCount + (canBuildDynamicLod ? compCount * skirtPerComp : 0);
        var packed = new float[totalVertCount * stride];
        var dst = 0;

        for (var i = 0; i < baseVertCount; i++)
        {
            var vertex = vertices[i];
            var position = vertex.Position * 0.01f;
            var normal = vertex.Normal;
            var tangent = vertex.Tangent;
            var u = vertex.Uv.U;
            var v = vertex.Uv.V;
            if (terrainUvMapper is not null)
            {
                (u, v) = terrainUvMapper(vertex.Position);
            }

            float cr = 0.40f, cg = 0.54f, cb = 0.28f, ca = 0.85f;
            if (colors is not null && i < colors.Length)
            {
                var c = colors[i];
                cr = c.R * (1f / 255f);
                cg = c.G * (1f / 255f);
                cb = c.B * (1f / 255f);
                ca = c.A * (1f / 255f);
            }

            float bmR = 0f, bmG = 0f, bmB = 0f, bmA = 0f;
            if (biomeMeta is not null && i < biomeMeta.Length)
            {
                var bm = biomeMeta[i];
                bmR = bm.R * (1f / 255f);
                bmG = bm.G * (1f / 255f);
                bmB = bm.B * (1f / 255f);
                bmA = bm.A * (1f / 255f);
            }

            packed[dst++] = position.X;
            packed[dst++] = position.Z;
            packed[dst++] = position.Y;
            packed[dst++] = normal.X;
            packed[dst++] = normal.Z;
            packed[dst++] = normal.Y;
            packed[dst++] = tangent.X;
            packed[dst++] = tangent.Y;
            packed[dst++] = tangent.Z;
            packed[dst++] = tangent.W;
            packed[dst++] = u;
            packed[dst++] = v;
            packed[dst++] = cr;
            packed[dst++] = cg;
            packed[dst++] = cb;
            packed[dst++] = ca;
            packed[dst++] = 0f; // morphDelta 0->1
            packed[dst++] = 0f; // morphDelta 1->2
            packed[dst++] = 0f; // morphDelta 2->3
            packed[dst++] = 0f; // morphDelta 3->4
            packed[dst++] = bmR; // Asphalt
            packed[dst++] = bmG; // SlurpBleed
            packed[dst++] = bmB; // Farmland
            packed[dst++] = bmA; // BlueBell
        }

        if (!canBuildDynamicLod)
            return new PreparedLandscapeData(packed, indices, bounds, stride, baseVertCount, null);

        var compQuads = compVerts - 1;
        // Reconstruct exact hole mask per component quad from Mip-0 indices so caves/cenotes stay open in all LODs!
        var solidQuads = new bool[compCount * compQuads * compQuads];
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var a = (int)indices[t];
            var b = (int)indices[t + 1];
            var c = (int)indices[t + 2];
            var compIdx = a / vertsPerComp;
            if ((uint)compIdx >= (uint)compCount) continue;
            var la = a - compIdx * vertsPerComp;
            var lb = b - compIdx * vertsPerComp;
            var lc = c - compIdx * vertsPerComp;
            var qx = Math.Min(la % compVerts, Math.Min(lb % compVerts, lc % compVerts));
            var qy = Math.Min(la / compVerts, Math.Min(lb / compVerts, lc / compVerts));
            if ((uint)qx < (uint)compQuads && (uint)qy < (uint)compQuads)
                solidQuads[compIdx * compQuads * compQuads + qy * compQuads + qx] = true;
        }

        // Compute exact UE5/CDLOD per-vertex height morph deltas (0->1, 1->2, 2->3, 3->4) so LOD transitions have ZERO height pop!
        int[] steps = [1, 2, 4, 8, 16];
        var axisNodes = new int[5][];
        for (var l = 0; l < 5; l++)
            axisNodes[l] = BuildLodGridAxisNodes(compVerts, steps[l]);

        static void FindBracket(int[] nodes, int val, out int lo, out int hi)
        {
            lo = nodes[0];
            hi = nodes[^1];
            for (var k = 0; k < nodes.Length - 1; k++)
            {
                if (val >= nodes[k] && val <= nodes[k + 1])
                {
                    lo = nodes[k];
                    hi = nodes[k + 1];
                    return;
                }
            }
        }

        for (var ci = 0; ci < compCount; ci++)
        {
            var cBase = ci * vertsPerComp;
            for (var level = 0; level < 4; level++)
            {
                var coarseNodes = axisNodes[level + 1];
                var morphSlot = 16 + level;
                for (var y = 0; y < compVerts; y++)
                {
                    FindBracket(coarseNodes, y, out var y0, out var y1);
                    var ty = y1 > y0 ? (float)(y - y0) / (y1 - y0) : 0f;
                    for (var x = 0; x < compVerts; x++)
                    {
                        FindBracket(coarseNodes, x, out var x0, out var x1);
                        var tx = x1 > x0 ? (float)(x - x0) / (x1 - x0) : 0f;
                        var vi = cBase + y * compVerts + x;
                        var hSelf = packed[vi * stride + 1];
                        var h00 = packed[(cBase + y0 * compVerts + x0) * stride + 1];
                        var h10 = packed[(cBase + y0 * compVerts + x1) * stride + 1];
                        var h01 = packed[(cBase + y1 * compVerts + x0) * stride + 1];
                        var h11 = packed[(cBase + y1 * compVerts + x1) * stride + 1];
                        // Match triangle diagonal (00-11) for bit-exact plane alignment when morph == 1.0!
                        var hTarget = tx >= ty
                            ? h00 + (h10 - h00) * tx + (h11 - h10) * ty
                            : h00 + (h01 - h00) * ty + (h11 - h01) * tx;
                        packed[vi * stride + morphSlot] = hTarget - hSelf;
                    }
                }
            }
        }

        // Append compact perimeter skirt vertices (-4.5m in WORLD space, scaled by 1/localScaleY!) per component
        // -> closes steep Mip 0..4 LOD cracks cleanly while EdgeSpanSolid keeps skirts out of caves/cenotes!
        var skirtDropY = 4.5f / MathF.Max(MathF.Abs(localScaleY), 1f);
        var skirtBaseAll = baseVertCount;
        for (var ci = 0; ci < compCount; ci++)
        {
            var cBase = ci * vertsPerComp;
            var sBase = skirtBaseAll + ci * skirtPerComp;
            void CopySkirtVert(int srcLocalIdx, int dstSkirtOffset)
            {
                var sOff = (cBase + srcLocalIdx) * stride;
                var dOff = (sBase + dstSkirtOffset) * stride;
                Array.Copy(packed, sOff, packed, dOff, stride);
                packed[dOff + 1] -= skirtDropY;
            }
            for (var k = 0; k < compVerts; k++)
            {
                CopySkirtVert(k, k);                                         // Top edge (y = 0)
                CopySkirtVert((compVerts - 1) * compVerts + k, compVerts + k); // Bottom edge (y = last)
                CopySkirtVert(k * compVerts, compVerts * 2 + k);             // Left edge (x = 0)
                CopySkirtVert(k * compVerts + (compVerts - 1), compVerts * 3 + k); // Right edge (x = last)
            }
        }

        // Build 5 LOD index buffers (LOD0 = Mip0 .. LOD4 = Mip4) sharing the single VBO!
        var lodIndices = new uint[5][];
        for (var l = 0; l < 5; l++)
        {
            var nodes = axisNodes[l];
            var nLen = nodes.Length;
            var list = new List<uint>(compCount * ((nLen - 1) * (nLen - 1) * 6 + (nLen - 1) * 24));
            for (var ci = 0; ci < compCount; ci++)
            {
                var cBase = (uint)(ci * vertsPerComp);
                var sBase = (uint)(skirtBaseAll + ci * skirtPerComp);
                var qBase = ci * compQuads * compQuads;

                for (var ny = 0; ny < nLen - 1; ny++)
                {
                    var y0 = nodes[ny];
                    var y1 = nodes[ny + 1];
                    for (var nx = 0; nx < nLen - 1; nx++)
                    {
                        var x0 = nodes[nx];
                        var x1 = nodes[nx + 1];

                        // Respect visibility holes (skip coarse quad if any covered Mip-0 quad is a cave hole!)
                        var hasHole = false;
                        for (var qy = y0; qy < y1 && !hasHole; qy++)
                            for (var qx = x0; qx < x1; qx++)
                                if (!solidQuads[qBase + qy * compQuads + qx]) { hasHole = true; break; }
                        if (hasHole) continue;

                        var v00 = cBase + (uint)(y0 * compVerts + x0);
                        var v10 = cBase + (uint)(y0 * compVerts + x1);
                        var v01 = cBase + (uint)(y1 * compVerts + x0);
                        var v11 = cBase + (uint)(y1 * compVerts + x1);
                        // Exact same CCW winding as MeshLodDto.LandscapeMesh.cs so gl_FrontFacing is true & normals point UP!
                        list.Add(v00); list.Add(v11); list.Add(v10);
                        list.Add(v00); list.Add(v01); list.Add(v11);
                    }
                }

                // Emit perimeter skirts along all 4 edges ONLY where edge quads are solid (never across LandscapeVisibility cave/cenote holes!)
                bool EdgeSpanSolid(int startQ, int endQ, bool horizontal, int fixedQ)
                {
                    for (var q = startQ; q < endQ; q++)
                    {
                        var idx = horizontal ? (qBase + fixedQ * compQuads + q) : (qBase + q * compQuads + fixedQ);
                        if (!solidQuads[idx]) return false;
                    }
                    return true;
                }

                for (var k = 0; k < nLen - 1; k++)
                {
                    var p0 = nodes[k];
                    var p1 = nodes[k + 1];
                    // Top (y=0, outward CCW)
                    if (EdgeSpanSolid(p0, p1, true, 0))
                    {
                        var t0 = cBase + (uint)p0; var t1 = cBase + (uint)p1;
                        var ts0 = sBase + (uint)p0; var ts1 = sBase + (uint)p1;
                        list.Add(t0); list.Add(t1); list.Add(ts0); list.Add(t1); list.Add(ts1); list.Add(ts0);
                    }
                    // Bottom (y=last, outward CCW)
                    if (EdgeSpanSolid(p0, p1, true, compQuads - 1))
                    {
                        var b0 = cBase + (uint)((compVerts - 1) * compVerts + p0); var b1 = cBase + (uint)((compVerts - 1) * compVerts + p1);
                        var bs0 = sBase + (uint)(compVerts + p0); var bs1 = sBase + (uint)(compVerts + p1);
                        list.Add(b0); list.Add(bs0); list.Add(b1); list.Add(b1); list.Add(bs0); list.Add(bs1);
                    }
                    // Left (x=0, outward CCW)
                    if (EdgeSpanSolid(p0, p1, false, 0))
                    {
                        var l0 = cBase + (uint)(p0 * compVerts); var l1 = cBase + (uint)(p1 * compVerts);
                        var ls0 = sBase + (uint)(compVerts * 2 + p0); var ls1 = sBase + (uint)(compVerts * 2 + p1);
                        list.Add(l0); list.Add(ls0); list.Add(l1); list.Add(l1); list.Add(ls0); list.Add(ls1);
                    }
                    // Right (x=last, outward CCW)
                    if (EdgeSpanSolid(p0, p1, false, compQuads - 1))
                    {
                        var r0 = cBase + (uint)(p0 * compVerts + (compVerts - 1)); var r1 = cBase + (uint)(p1 * compVerts + (compVerts - 1));
                        var rs0 = sBase + (uint)(compVerts * 3 + p0); var rs1 = sBase + (uint)(compVerts * 3 + p1);
                        list.Add(r0); list.Add(r1); list.Add(rs0); list.Add(r1); list.Add(rs1); list.Add(rs0);
                    }
                }
            }
            lodIndices[l] = list.ToArray();
        }

        // Build lossless per-tile mip-0 RGBA8x3 weightmap arrays (Grass/Gravel/Sand/Mud, BiomeA/C/Snow/B, Asphalt/Slurp/Farm/BlueBell)
        // Mapped directly from actual vertex (X, Z) coordinates -> mathematically exact 1:1 world alignment on ANY map!
        byte[]? weightRgba0 = null, weightRgba1 = null, weightRgba2 = null;
        int weightW = 0, weightH = 0;
        float wMinX = 0f, wMinZ = 0f, wSpanX = 0f, wSpanZ = 0f;
        if (compVerts >= 2 && baseVertCount >= compVerts * 2)
        {
            var lxMin = float.MaxValue; var lxMax = float.MinValue;
            var lzMin = float.MaxValue; var lzMax = float.MinValue;
            for (var vi = 0; vi < baseVertCount; vi++)
            {
                var o = vi * stride;
                var lx = packed[o];
                var lz = packed[o + 2];
                if (lx < lxMin) lxMin = lx; if (lx > lxMax) lxMax = lx;
                if (lz < lzMin) lzMin = lz; if (lz > lzMax) lzMax = lz;
            }
            var stepX = MathF.Abs(packed[stride] - packed[0]);
            var stepZ = MathF.Abs(packed[compVerts * stride + 2] - packed[2]);
            if (stepX > 1e-4f && stepZ > 1e-4f && lxMax > lxMin && lzMax > lzMin)
            {
                var candW = (int)MathF.Round((lxMax - lxMin) / stepX) + 1;
                var candH = (int)MathF.Round((lzMax - lzMin) / stepZ) + 1;
                if (candW >= 2 && candH >= 2 && candW <= 1025 && candH <= 1025 && (long)candW * candH <= 512L * 512L)
                {
                    weightW = candW;
                    weightH = candH;
                    wMinX = lxMin;
                    wMinZ = lzMin;
                    wSpanX = lxMax - lxMin;
                    wSpanZ = lzMax - lzMin;
                    var invSX = 1f / stepX;
                    var invSZ = 1f / stepZ;
                    var byteCount = weightW * weightH * 4;
                    weightRgba0 = new byte[byteCount];
                    weightRgba1 = new byte[byteCount];
                    weightRgba2 = new byte[byteCount];
                    static byte ToB(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
                    for (var vi = 0; vi < baseVertCount; vi++)
                    {
                        var o = vi * stride;
                        var ix = Math.Clamp((int)MathF.Round((packed[o] - lxMin) * invSX), 0, weightW - 1);
                        var iy = Math.Clamp((int)MathF.Round((packed[o + 2] - lzMin) * invSZ), 0, weightH - 1);
                        var dstPx = (iy * weightW + ix) * 4;
                        weightRgba0[dstPx + 0] = ToB(packed[o + 12]); // Grass
                        weightRgba0[dstPx + 1] = ToB(packed[o + 13]); // Gravel
                        weightRgba0[dstPx + 2] = ToB(packed[o + 14]); // Sand
                        weightRgba0[dstPx + 3] = ToB(packed[o + 15]); // Mud
                        weightRgba1[dstPx + 0] = ToB(packed[o + 6]);  // BiomeA
                        weightRgba1[dstPx + 1] = ToB(packed[o + 7]);  // BiomeC
                        weightRgba1[dstPx + 2] = ToB(packed[o + 8]);  // Snow
                        weightRgba1[dstPx + 3] = ToB(packed[o + 9]);  // BiomeB
                        weightRgba2[dstPx + 0] = ToB(packed[o + 20]); // Asphalt
                        weightRgba2[dstPx + 1] = ToB(packed[o + 21]); // Slurp
                        weightRgba2[dstPx + 2] = ToB(packed[o + 22]); // Farmland
                        weightRgba2[dstPx + 3] = ToB(packed[o + 23]); // BlueBell
                    }
                }
            }
        }

        // Keep clean hole-respecting Mip-0 indices in `Indices` for foliage generator, and 5 dynamic LODs in DynamicLodIndices!
        return new PreparedLandscapeData(
            packed, indices, bounds, stride, baseVertCount, lodIndices,
            weightRgba0, weightRgba1, weightRgba2,
            weightW, weightH, wMinX, wMinZ, wSpanX, wSpanZ);
    }

    public StaticMeshRenderer(
        PreparedLandscapeData prepared,
        RenderMaterial? terrainMaterial = null)
        : base(ShaderProgram.GetOrCreate("landscape"))
    {
        _isLandscape = true;
        Vertices = prepared.Vertices;
        Indices = prepared.Indices;
        _pendingTerrainLodIndices = prepared.DynamicLodIndices;
        _pendingWeightRgba0 = prepared.WeightRgba0;
        _pendingWeightRgba1 = prepared.WeightRgba1;
        _pendingWeightRgba2 = prepared.WeightRgba2;
        _weightWidth = prepared.WeightWidth;
        _weightHeight = prepared.WeightHeight;
        _weightLocalMinX = prepared.WeightLocalMinX;
        _weightLocalMinZ = prepared.WeightLocalMinZ;
        _weightLocalSpanX = prepared.WeightLocalSpanX;
        _weightLocalSpanZ = prepared.WeightLocalSpanZ;
        BoundingBox = prepared.Bounds;
        Materials = (terrainMaterial ?? SharedDefaultMaterial.Value).SingleArray;
        if (Indices.Length > 0)
        {
            Sections = [new Section(0, Indices.Length, 0)];
        }
    }

    public StaticMeshRenderer(
        ALandscapeProxy landscapeProxy,
        int mipLevel = 3,
        RenderMaterial? terrainMaterial = null,
        Func<FVector, (float U, float V)>? terrainUvMapper = null)
        : this(
            PrepareLandscapeData(landscapeProxy, mipLevel, terrainUvMapper)
                ?? throw new RenderingXException("Failed to convert landscape mesh."),
            terrainMaterial)
    {
    }

    public override void Initialize()
    {
        if (_sharedGeometry is not null)
        {
            if (!Shader.IsLinked)
            {
                Shader.Generate();
                Shader.Link();
            }
            _sharedGeometry.EnsureUploaded();
        }
        else
        {
            base.Initialize();
        }
    }

    protected override void BuildMesh()
    {
        RegisterAttribute("Position", 3, VertexAttribPointerType.Float);
        RegisterAttribute("Normal", 3, VertexAttribPointerType.Float);
        RegisterAttribute("Tangent", _isLandscape ? 4 : 3, VertexAttribPointerType.Float);
        RegisterAttribute("TexCoord", 2, VertexAttribPointerType.Float);
        if (_isLandscape)
        {
            RegisterAttribute("Color", 4, VertexAttribPointerType.Float);
            RegisterAttribute("MorphDelta", 4, VertexAttribPointerType.Float);
            RegisterAttribute("BiomeMeta", 4, VertexAttribPointerType.Float);
        }
        else
        {
            RegisterAttribute("MaterialLayer", 1, VertexAttribPointerType.Float);
        }
        
        base.BuildMesh();

        if (_isLandscape && _pendingTerrainLodIndices is { Length: > 0 } lods)
        {
            _terrainLodIbos = new int[lods.Length];
            _terrainLodIndexCounts = new int[lods.Length];
            for (var i = 0; i < lods.Length; i++)
            {
                var arr = lods[i];
                _terrainLodIndexCounts[i] = arr.Length;
                var ibo = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibo);
                GL.BufferData(BufferTarget.ElementArrayBuffer, arr.Length * sizeof(uint), arr, BufferUsage.StaticDraw);
                _terrainLodIbos[i] = ibo;
            }
            GL.BindVertexArray(0);
            _pendingTerrainLodIndices = null;
        }

        if (_isLandscape && _weightWidth >= 2 && _weightHeight >= 2
            && _pendingWeightRgba0 is { } w0 && _pendingWeightRgba1 is { } w1 && _pendingWeightRgba2 is { } w2)
        {
            _tileWeightArrayTex = GL.GenTexture();
            GL.ActiveTexture(TextureUnit.Texture25);
            GL.BindTexture(TextureTarget.Texture2dArray, _tileWeightArrayTex);
            GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 1);
            GL.TexImage3D(TextureTarget.Texture2dArray, 0, InternalFormat.Rgba8, _weightWidth, _weightHeight, 3, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
            unsafe
            {
                fixed (byte* p0 = w0)
                    GL.TexSubImage3D(TextureTarget.Texture2dArray, 0, 0, 0, 0, _weightWidth, _weightHeight, 1, PixelFormat.Rgba, PixelType.UnsignedByte, (IntPtr)p0);
                fixed (byte* p1 = w1)
                    GL.TexSubImage3D(TextureTarget.Texture2dArray, 0, 0, 0, 1, _weightWidth, _weightHeight, 1, PixelFormat.Rgba, PixelType.UnsignedByte, (IntPtr)p1);
                fixed (byte* p2 = w2)
                    GL.TexSubImage3D(TextureTarget.Texture2dArray, 0, 0, 0, 2, _weightWidth, _weightHeight, 1, PixelFormat.Rgba, PixelType.UnsignedByte, (IntPtr)p2);
            }
            GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 4);
            GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindTexture(TextureTarget.Texture2dArray, 0);
            Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture25);
            _pendingWeightRgba0 = null;
            _pendingWeightRgba1 = null;
            _pendingWeightRgba2 = null;
        }
    }

    public static void InvalidateLandscapeUniformCache()
    {
        _lastLandscapeUniformFrameId = -1;
        _lastLandscapeUniformShader = null;
    }

    protected override void RenderShader(CameraComponent camera)
    {
        base.RenderShader(camera);
        if (_isLandscape && (_lastLandscapeUniformFrameId != ActiveFrameId || !ReferenceEquals(_lastLandscapeUniformShader, Shader) || ActiveFrameId == 0))
        {
            _lastLandscapeUniformFrameId = ActiveFrameId;
            _lastLandscapeUniformShader = Shader;
            var rs = Core.Scene.CurrentRenderSettings;
            Shader.SetUniform("uTerrainShadingMode", rs.TerrainShadingMode);
            Shader.SetUniform("uTerrainBlendSharpness", rs.TerrainBlendSharpness);
            Shader.SetUniform("uTerrainBrightness", rs.TerrainBrightness);
            Shader.SetUniform("uTerrainSaturation", rs.TerrainSaturation);
            Shader.SetUniform("uTerrainSandSaturation", rs.TerrainSandSaturation);
            Shader.SetUniform("uEnableCelShading", rs.EnableCelShading ? 1 : 0);
            Shader.SetUniform4("uTerrainLayerWeights", new Vector4(rs.TerrainGrassWeight, rs.TerrainGravelWeight, rs.TerrainSandWeight, rs.TerrainMudWeight));
            Shader.SetUniform4("uTerrainLayerBrightness", new Vector4(rs.TerrainGrassBrightness, rs.TerrainGravelBrightness, rs.TerrainSandBrightness, rs.TerrainMudBrightness));
            Shader.SetUniform("uTerrainRoadBrightness", rs.TerrainRoadBrightness);
            Shader.SetUniform4("uTerrainLayerSaturation", new Vector4(rs.TerrainGrassSaturation, rs.TerrainGravelSaturation, rs.TerrainSandSaturation, rs.TerrainMudSaturation));
            Shader.SetUniform("uTerrainCliffStrength", rs.TerrainCliffStrength);
            Shader.SetUniform("uTerrainCliffBrightness", rs.TerrainCliffBrightness);
            Shader.SetUniform("uTerrainCliffSaturation", rs.TerrainCliffSaturation);
            Shader.SetUniform3("uTerrainBiomeWeights", new Vector3(rs.TerrainCherryWeight, rs.TerrainCherryBrightness, rs.TerrainTealWeight));
            Shader.SetUniform4("uTerrainBiomeAdjust", new Vector4(rs.TerrainCherrySaturation, rs.TerrainTealSaturation, rs.TerrainTealBrightness, 1.0f));
            Shader.SetUniform4("uTerrainBiomeFlags", Core.Scene.ActiveTerrainBiomeFlags);
            Shader.SetUniform3("uTerrainGrassColor", Core.Scene.ActiveTerrainGrassColor);
            Shader.SetUniform3("uTerrainGravelColor", Core.Scene.ActiveTerrainGravelColor);
            Shader.SetUniform3("uTerrainSandColor", Core.Scene.ActiveTerrainSandColor);
            Shader.SetUniform3("uTerrainMudColor", Core.Scene.ActiveTerrainMudColor);
            Shader.SetUniform3("uTerrainAsphaltColor", Core.Scene.ActiveTerrainAsphaltColor);
            Shader.SetUniform3("uTerrainSlurpGrassColor", Core.Scene.ActiveTerrainSlurpGrassColor);
            Shader.SetUniform3("uTerrainSlurpGlowColor", Core.Scene.ActiveTerrainSlurpGlowColor);
            Shader.SetUniform3("uTerrainFarmlandColor", Core.Scene.ActiveTerrainFarmlandColor);
            Shader.SetUniform3("uTerrainBlueBellColor", Core.Scene.ActiveTerrainBlueBellColor);
            Shader.SetUniform3("uTerrainSnowColor", Core.Scene.ActiveTerrainSnowColor);
            Shader.SetUniform3("uTerrainBiomeAColor", Core.Scene.ActiveTerrainBiomeAColor);
            Shader.SetUniform3("uTerrainBiomeBColor", Core.Scene.ActiveTerrainBiomeBColor);
            Shader.SetUniform3("uTerrainBiomeCColor", Core.Scene.ActiveTerrainBiomeCColor);
            Shader.SetUniform3("uTerrainAutumnColor", Core.Scene.ActiveTerrainAutumnColor);
            Shader.SetUniform3("uTerrainCoastalColor", Core.Scene.ActiveTerrainCoastalColor);
            Shader.SetUniform3("uTerrainBorealColor", Core.Scene.ActiveTerrainBorealColor);
            Shader.SetUniform3("uTerrainYellowColor", Core.Scene.ActiveTerrainYellowColor);
            Shader.SetUniform3("uTerrainGravelTexAvg", Core.Scene.ActiveTerrainGravelTexAvg);
            Shader.SetUniform3("uTerrainSandTexAvg", Core.Scene.ActiveTerrainSandTexAvg);
            Shader.SetUniform("uHasTerrainMinimap", Core.Scene.ActiveHasTerrainMinimap ? 1 : 0);
            Shader.SetUniform4("uBiomeMaskBounds", Core.Scene.ActiveBiomeMaskBounds);
            Shader.SetUniform("uBiomeMaskUvScale", Core.Scene.ActiveBiomeMaskUvScale);
            Shader.SetUniform("uBiomeMaskMode", Core.Scene.ActiveBiomeMaskMode);
            Shader.SetUniform("uHasBiomeColorMap", Core.Scene.ActiveHasBiomeColorMap ? 1 : 0);
            var fcTex = Core.Scene.ActiveFarmColorProjTexture;
            var fgTex = Core.Scene.ActiveFarmFieldGuideTexture;
            var fwTex = Core.Scene.ActiveFarmWheatTexture;
            var cdTex = Core.Scene.ActiveFarmCropDetailTexture;
            var wnTex = Core.Scene.ActiveFarmWheatNormalTexture;
            Shader.SetUniform("uHasFarmColorProj", fcTex is not null ? 1 : 0);
            Shader.SetUniform4("uFarmColorBounds", Core.Scene.ActiveFarmColorProjBounds);
            Shader.SetUniform("uHasFarmFieldGuide", fgTex is not null ? 1 : 0);
            Shader.SetUniform4("uFarmFieldGuideBounds", Core.Scene.ActiveFarmFieldGuideBounds);
            Shader.SetUniform("uHasFarmWheatTex", fwTex is not null ? 1 : 0);
            Shader.SetUniform("uHasFarmCropDetailTex", cdTex is not null ? 1 : 0);
            Shader.SetUniform("uHasFarmWheatNormTex", wnTex is not null ? 1 : 0);
            if (fcTex is not null) { fcTex.Bind(TextureUnit.Texture22); Shader.SetUniform("uFarmColorProjTex", 22); }
            if (fgTex is not null) { fgTex.Bind(TextureUnit.Texture23); Shader.SetUniform("uFarmFieldGuideTex", 23); }
            if (fwTex is not null) { fwTex.Bind(TextureUnit.Texture24); Shader.SetUniform("uFarmWheatTex", 24); }
            if (cdTex is not null) { cdTex.Bind(TextureUnit.Texture26); Shader.SetUniform("uFarmCropDetailTex", 26); }
            if (wnTex is not null) { wnTex.Bind(TextureUnit.Texture27); Shader.SetUniform("uFarmWheatNormTex", 27); }
            Shader.SetUniform("uTileWeightArray", 25);
        }
    }

    private static int _lastTerrainWeightTex = -1;
    private static int _lastTerrainHasWeight = -1;
    private static int _lastTerrainLodSent = -1;
    private static float _lastTerrainMorphSent = -1f;
    private static int _lastTerrainIbo = -1;

    public void BeginTerrainPass(CameraComponent camera)
    {
        var settings = Core.Scene.CurrentRenderSettings;
        // ALandscapeProxy triangles have CW winding from above; single-sheet heightfield terrain never needs backface culling.
        GL.Disable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);
        GL.Enable(EnableCap.PolygonOffsetFill);
        GL.PolygonOffset(1.5f, 2.5f);
        _lastTerrainWeightTex = -1;
        _lastTerrainHasWeight = -1;
        _lastTerrainLodSent = -1;
        _lastTerrainMorphSent = -1f;
        _lastTerrainIbo = -1;

        var useFast = settings.ViewMode == Core.ERenderViewMode.Lit
                      && settings.TerrainShadingMode == 1
                      && !settings.EnableCelShading
                      && settings.UseTextures;
        var targetShader = useFast ? EnsureLandscapeRealLitShader() : Shader;
        _activeTerrainShader = targetShader;
        var prevShader = Shader;
        Shader = targetShader;
        try
        {
            RenderShader(camera);
            if (Materials.Length > 0)
            {
                var mat = Materials[0];
                mat.SetUniformsCached(targetShader);
                if (settings.UseTextures && settings.ViewMode != Core.ERenderViewMode.Solid)
                    mat.Bind();
            }
        }
        finally
        {
            Shader = prevShader;
        }
    }

    private void ComputeTerrainDynamicLod(Vector3 camPos, out int lod, out float morphFactor)
    {
        if (!_terrainWorldBoundsCached && Component is not null)
        {
            var minL = new Vector3(BoundingBox.Min.X * 0.01f, BoundingBox.Min.Z * 0.01f, BoundingBox.Min.Y * 0.01f);
            var maxL = new Vector3(BoundingBox.Max.X * 0.01f, BoundingBox.Max.Z * 0.01f, BoundingBox.Max.Y * 0.01f);
            var w0 = Vector3.TransformPosition(minL, Component.WorldMatrix);
            var w1 = Vector3.TransformPosition(maxL, Component.WorldMatrix);
            _terrainWorldMin = Vector3.ComponentMin(w0, w1);
            _terrainWorldMax = Vector3.ComponentMax(w0, w1);
            _terrainWorldBoundsCached = true;
        }

        var dx = camPos.X < _terrainWorldMin.X ? _terrainWorldMin.X - camPos.X : (camPos.X > _terrainWorldMax.X ? camPos.X - _terrainWorldMax.X : 0f);
        var dy = camPos.Y < _terrainWorldMin.Y ? _terrainWorldMin.Y - camPos.Y : (camPos.Y > _terrainWorldMax.Y ? camPos.Y - _terrainWorldMax.Y : 0f);
        var dz = camPos.Z < _terrainWorldMin.Z ? _terrainWorldMin.Z - camPos.Z : (camPos.Z > _terrainWorldMax.Z ? camPos.Z - _terrainWorldMax.Z : 0f);
        var dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);

        // Smooth UE5/CDLOD transition bands scaled by user TerrainLodAggressiveness (2.0x default -> 95m/220m/475m/925m -> Mip 4 far!)
        static float SmoothBand(float d, float start, float end)
        {
            var t = Math.Clamp((d - start) / MathF.Max(end - start, 1f), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        var aggr = Math.Clamp(Core.Scene.CurrentRenderSettings.TerrainLodAggressiveness, 0.5f, 6.0f);
        var d0 = 190f / aggr;
        var d1 = 440f / aggr;
        var d2 = 950f / aggr;
        var d3 = 1850f / aggr;

        if (dist < d0)
        {
            lod = 0;
            morphFactor = SmoothBand(dist, d0 * 0.63f, d0);
        }
        else if (dist < d1)
        {
            lod = 1;
            morphFactor = SmoothBand(dist, d1 * 0.66f, d1);
        }
        else if (dist < d2)
        {
            lod = 2;
            morphFactor = SmoothBand(dist, d2 * 0.67f, d2);
        }
        else if (dist < d3)
        {
            lod = 3;
            morphFactor = SmoothBand(dist, d3 * 0.68f, d3);
        }
        else
        {
            lod = 4;
            morphFactor = 0f;
        }
    }

    private int _cachedTerrainLodFrameId = -1;
    private int _cachedTerrainLodLevel;
    private float _cachedTerrainMorphFactor;

    private void BindTileWeightArray()
    {
        if (_tileWeightArrayTex == 0 || Component is null)
        {
            if (_lastTerrainHasWeight != 0)
            {
                Shader.SetUniform("uHasTileWeightTex", 0);
                _lastTerrainHasWeight = 0;
            }
            return;
        }
        if (!_tileWeightBoundsComputed)
        {
            _tileWeightBoundsComputed = true;
            var wm = Component.WorldMatrix;
            _tileWeightAxisAligned = MathF.Abs(wm.M13) < 1e-3f && MathF.Abs(wm.M31) < 1e-3f
                                     && MathF.Abs(wm.M11) > 1e-4f && MathF.Abs(wm.M33) > 1e-4f;
            if (_tileWeightAxisAligned)
            {
                var p0 = Vector3.TransformPosition(new Vector3(_weightLocalMinX, 0f, _weightLocalMinZ), wm);
                var p1 = Vector3.TransformPosition(new Vector3(_weightLocalMinX + _weightLocalSpanX, 0f, _weightLocalMinZ + _weightLocalSpanZ), wm);
                var mnX = MathF.Min(p0.X, p1.X); var mxX = MathF.Max(p0.X, p1.X);
                var mnZ = MathF.Min(p0.Z, p1.Z); var mxZ = MathF.Max(p0.Z, p1.Z);
                var spX = mxX - mnX; var spZ = mxZ - mnZ;
                if (spX > 0.1f && spZ > 0.1f)
                    _tileWeightWorldBounds = new Vector4(mnX, mnZ, 1f / spX, 1f / spZ);
                else
                    _tileWeightAxisAligned = false;
            }
        }
        if (!_tileWeightAxisAligned || _tileWeightWorldBounds.Z <= 0f)
        {
            if (_lastTerrainHasWeight != 0)
            {
                Shader.SetUniform("uHasTileWeightTex", 0);
                _lastTerrainHasWeight = 0;
            }
            return;
        }
        if (_lastTerrainWeightTex != _tileWeightArrayTex)
        {
            GL.ActiveTexture(TextureUnit.Texture25);
            GL.BindTexture(TextureTarget.Texture2dArray, _tileWeightArrayTex);
            _lastTerrainWeightTex = _tileWeightArrayTex;
        }
        if (_lastTerrainHasWeight != 1)
        {
            Shader.SetUniform("uHasTileWeightTex", 1);
            _lastTerrainHasWeight = 1;
        }
        Shader.SetUniform4("uTileWeightBounds", _tileWeightWorldBounds);
        Shader.SetUniform2("uTileWeightSize", new Vector2(_weightWidth, _weightHeight));
    }

    public int RenderTerrainTileFast(Vector3? camPos = null)
    {
        if (IndexCount == 0 || VertexArray is null) return 0;
        var prevShader = Shader;
        if (_activeTerrainShader is not null) Shader = _activeTerrainShader;
        try
        {
            Shader.SetMatrix4("uTransform", Component.WorldMatrix);
            BindTileWeightArray();
            VertexArray.Bind();
            if (_terrainLodIbos is { Length: >= 4 } ibos && _terrainLodIndexCounts is { Length: >= 4 } counts && camPos.HasValue)
            {
                int lod;
                float morph;
                if (_cachedTerrainLodFrameId == ActiveFrameId && ActiveFrameId != 0)
                {
                    lod = _cachedTerrainLodLevel;
                    morph = _cachedTerrainMorphFactor;
                }
                else
                {
                    ComputeTerrainDynamicLod(camPos.Value, out lod, out morph);
                    lod = Math.Clamp(lod, 0, ibos.Length - 1);
                    _cachedTerrainLodFrameId = ActiveFrameId;
                    _cachedTerrainLodLevel = lod;
                    _cachedTerrainMorphFactor = morph;
                }
                LastTerrainLodLevel = lod;
                if (_lastTerrainLodSent != lod)
                {
                    Shader.SetUniform("uTerrainLodLevel", lod);
                    _lastTerrainLodSent = lod;
                }
                if (MathF.Abs(_lastTerrainMorphSent - morph) > 1e-4f)
                {
                    Shader.SetUniform("uTerrainMorphFactor", morph);
                    _lastTerrainMorphSent = morph;
                }
                var targetIbo = ibos[lod];
                if (_lastTerrainIbo != targetIbo)
                {
                    GL.BindBuffer(BufferTarget.ElementArrayBuffer, targetIbo);
                    _lastTerrainIbo = targetIbo;
                }
                var cnt = counts[lod];
                GL.DrawElements(PrimitiveType.Triangles, cnt, DrawElementsType.UnsignedInt, 0);
                return cnt / 3;
            }
            if (_lastTerrainLodSent != 4)
            {
                Shader.SetUniform("uTerrainLodLevel", 4);
                _lastTerrainLodSent = 4;
            }
            if (MathF.Abs(_lastTerrainMorphSent) > 1e-4f)
            {
                Shader.SetUniform("uTerrainMorphFactor", 0f);
                _lastTerrainMorphSent = 0f;
            }
            GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
            return IndexCount / 3;
        }
        finally
        {
            Shader = prevShader;
        }
    }

    public void RenderTerrainBakeRaw()
    {
        if (IndexCount == 0 || VertexArray is null) return;
        var prevShader = Shader;
        if (_activeTerrainShader is not null) Shader = _activeTerrainShader;
        try
        {
            Shader.SetMatrix4("uTransform", Component.WorldMatrix);
            BindTileWeightArray();
            VertexArray.Bind();
            if (_terrainLodIbos is { Length: > 0 } ibos && _terrainLodIndexCounts is { Length: > 0 } counts)
            {
                var lod = Math.Min(1, ibos.Length - 1);
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibos[lod]);
                GL.DrawElements(PrimitiveType.Triangles, counts[lod], DrawElementsType.UnsignedInt, 0);
                return;
            }
            GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
        }
        finally
        {
            Shader = prevShader;
        }
    }

    private static int _lastDepthLodSent = -1;
    private static float _lastDepthMorphSent = -1f;
    private static int _lastDepthIbo = -1;

    public static void BeginTerrainDepthPass()
    {
        _lastDepthLodSent = -1;
        _lastDepthMorphSent = -1f;
        _lastDepthIbo = -1;
    }

    public void RenderTerrainDepthFast(ShaderProgram depthShader, Vector3? camPos = null)
    {
        if (IndexCount == 0 || VertexArray is null) return;
        depthShader.SetMatrix4("uTransform", Component.WorldMatrix);
        VertexArray.Bind();
        if (_terrainLodIbos is { Length: >= 4 } ibos && _terrainLodIndexCounts is { Length: >= 4 } counts && camPos.HasValue)
        {
            ComputeTerrainDynamicLod(camPos.Value, out var lod, out var morph);
            lod = Math.Clamp(lod, 0, ibos.Length - 1);
            _cachedTerrainLodFrameId = ActiveFrameId;
            _cachedTerrainLodLevel = lod;
            _cachedTerrainMorphFactor = morph;
            if (_lastDepthLodSent != lod)
            {
                depthShader.SetUniform("uTerrainLodLevel", lod);
                _lastDepthLodSent = lod;
            }
            if (MathF.Abs(_lastDepthMorphSent - morph) > 1e-4f)
            {
                depthShader.SetUniform("uTerrainMorphFactor", morph);
                _lastDepthMorphSent = morph;
            }
            var targetIbo = ibos[lod];
            if (_lastDepthIbo != targetIbo)
            {
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, targetIbo);
                _lastDepthIbo = targetIbo;
            }
            GL.DrawElements(PrimitiveType.Triangles, counts[lod], DrawElementsType.UnsignedInt, 0);
            return;
        }
        if (_lastDepthLodSent != 4)
        {
            depthShader.SetUniform("uTerrainLodLevel", 4);
            _lastDepthLodSent = 4;
        }
        if (MathF.Abs(_lastDepthMorphSent) > 1e-4f)
        {
            depthShader.SetUniform("uTerrainMorphFactor", 0f);
            _lastDepthMorphSent = 0f;
        }
        GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
    }

    public static void EndTerrainPass()
    {
        _activeTerrainShader = null;
        GL.Disable(EnableCap.PolygonOffsetFill);
        GL.BindVertexArray(0);
        Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture25);
        if (Core.Scene.CurrentRenderSettings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
        else
            GL.Disable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);
    }

    public static SharedStaticMeshGeometry? LastBoundGeometry;
    public static RenderMaterial? LastBoundMaterial;
    public static SharedStaticMeshGeometry? LastShadowBoundGeometry;
    private static int _lastShadowAlphaMask = -1;
    private static ShaderProgram? _cachedInstancedShader;
    private static int _locInstOffset = -1;
    private static ShaderProgram? _cachedShadowShader;
    private static int _locShadowInstanced = -1;
    private static int _locShadowInstOffset = -1;
    private static int _locShadowAlphaMask = -1;
    private static int _locShadowHasOpacity = -1;
    private static int _locShadowAlphaCutoff = -1;
    private static bool _instancedPassMirrored;
    private static bool _instancedPassWireframe;
    private static bool _instancedPassCullEnabled;

    public static void BeginShadowInstancedPass(ShaderProgram shadowShader)
    {
        shadowShader.SetUniform("uSkinned", 0);
        if (!ReferenceEquals(_cachedShadowShader, shadowShader))
        {
            _cachedShadowShader = shadowShader;
            _locShadowInstanced = shadowShader.GetUniformLocation("uInstanced");
            _locShadowInstOffset = shadowShader.GetUniformLocation("uInstanceOffset");
            _locShadowAlphaMask = shadowShader.GetUniformLocation("uAlphaMask");
            _locShadowHasOpacity = shadowShader.GetUniformLocation("uHasOpacityMask");
            _locShadowAlphaCutoff = shadowShader.GetUniformLocation("uAlphaCutoff");
            shadowShader.SetUniform("diffuse0", 0);
            shadowShader.SetUniform("opacityMask", 1);
        }
        LastShadowBoundGeometry = null;
        _lastShadowAlphaMask = -1;
        ShaderProgram.SetUniformLoc(_locShadowInstanced, 1);
    }

    public static void EndShadowInstancedPass()
    {
        LastShadowBoundGeometry = null;
        _lastShadowAlphaMask = -1;
    }

    public SharedStaticMeshGeometry? SharedGeometry => _sharedGeometry;
    public RenderMaterial? PrimaryMaterial => Materials.Length > 0 ? Materials[0] : null;
    public bool CanBatchInstance => _sharedGeometry is not null && !_isLandscape && IndexCount > 0 && Sections.Count > 0;

    public bool HasSameMaterialsAs(StaticMeshRenderer other)
    {
        if (ReferenceEquals(Materials, other.Materials)) return true;
        if (Materials.Length != other.Materials.Length) return false;
        for (var i = 0; i < Materials.Length; i++)
        {
            if (!ReferenceEquals(Materials[i], other.Materials[i]))
                return false;
        }
        return true;
    }

    public SharedStaticMeshGeometry? GetActiveLodGeometry(int lodTier)
    {
        if (_sharedGeometry is null) return null;
        return lodTier switch
        {
            2 => _sharedGeometry.FarLodGeometry ?? _sharedGeometry.MidLodGeometry ?? _sharedGeometry,
            1 => _sharedGeometry.MidLodGeometry ?? _sharedGeometry.FarLodGeometry ?? _sharedGeometry,
            _ => _sharedGeometry
        };
    }

    public void BeginInstancedPass(CameraComponent camera)
    {
        var settings = Core.Scene.CurrentRenderSettings;
        _instancedPassCullEnabled = settings.BackfaceCulling;
        if (_instancedPassCullEnabled)
            GL.Enable(EnableCap.CullFace);
        else
            GL.Disable(EnableCap.CullFace);

        _instancedPassMirrored = false;
        GL.FrontFace(FrontFaceDirection.Ccw);

        _instancedPassWireframe = settings.ViewMode == Core.ERenderViewMode.Wireframe;
        if (_instancedPassWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        RenderShader(camera);
        if (!ReferenceEquals(_cachedInstancedShader, Shader))
        {
            _cachedInstancedShader = Shader;
            _locInstOffset = Shader.GetUniformLocation("uInstanceOffset");
        }
        Shader.SetUniform("uInstanced", 1);
        // When BackfaceCulling is OFF, mirrored & non-mirrored instances are merged in 1 batch with GL.FrontFace=CCW,
        // so shader.frag flips gl_FrontFacing for fMirrorFlip < 0 to preserve true outward normals!
        Shader.SetUniform("uMirroredUsesCcw", _instancedPassCullEnabled ? 0 : 1);
    }

    public static void EndInstancedPass()
    {
        if (_instancedPassMirrored)
        {
            GL.FrontFace(FrontFaceDirection.Ccw);
            _instancedPassMirrored = false;
        }
        if (_instancedPassWireframe)
        {
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            _instancedPassWireframe = false;
        }
        if (!_instancedPassCullEnabled)
        {
            GL.Enable(EnableCap.CullFace);
            _instancedPassCullEnabled = true;
        }
    }

    public void RenderInstancedBatch(CameraComponent camera, int instanceOffset, int instanceCount, bool isMirrored = false, int lodTier = 0)
    {
        var activeGeom = GetActiveLodGeometry(lodTier);
        if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0 || instanceCount <= 0) return;

        var settings = Core.Scene.CurrentRenderSettings;
        var globalCull = settings.BackfaceCulling;
        // When BackfaceCulling is ON, mirrored batches are split and MUST always sync GL.FrontFace so gl_FrontFacing stays exact (even on two-sided sections)!
        if (globalCull && isMirrored != _instancedPassMirrored)
        {
            _instancedPassMirrored = isMirrored;
            GL.FrontFace(isMirrored ? FrontFaceDirection.Cw : FrontFaceDirection.Ccw);
        }

        ShaderProgram.SetUniformLoc(_locInstOffset, instanceOffset);

        var inMega = activeGeom.IsInMegaBuffer;
        if (inMega)
        {
            if (LastBoundGeometry is not null || !StaticMeshMegaBuffer.IsInitialized)
            {
                StaticMeshMegaBuffer.BindVao();
                LastBoundGeometry = null;
            }
            else
            {
                StaticMeshMegaBuffer.BindVao();
            }
        }
        else if (!ReferenceEquals(LastBoundGeometry, activeGeom))
        {
            activeGeom.VertexArray.Bind();
            LastBoundGeometry = activeGeom;
        }

        var texturesOn = settings.UseTextures && settings.ViewMode != Core.ERenderViewMode.Solid;

        var secCount = activeGeom.Sections.Count;
        for (var si = 0; si < secCount; si++)
        {
            var section = activeGeom.Sections[si];
            if (section.FaceCount <= 0) continue;
            var wantCull = globalCull;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || mat.IsShadowProxy) continue;
                if (mat.IsMasked || mat.IsTranslucent || mat.IsTwoSided)
                    wantCull = false;

                if (!ReferenceEquals(LastBoundMaterial, mat))
                {
                    mat.SetUniformsCached(Shader);
                    if (texturesOn)
                        mat.Bind();
                    LastBoundMaterial = mat;
                }
            }
            if (wantCull != _instancedPassCullEnabled)
            {
                _instancedPassCullEnabled = wantCull;
                if (wantCull)
                {
                    GL.Enable(EnableCap.CullFace);
                    if (isMirrored != _instancedPassMirrored)
                    {
                        _instancedPassMirrored = isMirrored;
                        GL.FrontFace(isMirrored ? FrontFaceDirection.Cw : FrontFaceDirection.Ccw);
                    }
                }
                else
                {
                    GL.Disable(EnableCap.CullFace);
                }
            }
            if (inMega)
            {
                var idxPtr = new IntPtr((long)(activeGeom.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsInstancedBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, instanceCount, activeGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElementsInstanced(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr, instanceCount);
            }
        }
    }

    public static int ComputeDistanceLodTier(in Vector3 camPos, in Vector3 objPos, float lodDist)
    {
        var dx = objPos.X - camPos.X;
        var dy = objPos.Y - camPos.Y;
        var dz = objPos.Z - camPos.Z;
        var distSq = dx * dx + dy * dy + dz * dz;
        var farThreshold = MathF.Max(lodDist, 40f);
        if (distSq > farThreshold * farThreshold) return 2;
        var midThreshold = farThreshold * 0.45f;
        if (distSq > midThreshold * midThreshold) return 1;
        return 0;
    }

    public static void ResetFrameBindCache()
    {
        LastBoundGeometry = null;
        LastBoundMaterial = null;
        RenderMaterial.ResetUniformStateCache();
        Data.Textures.Texture.ResetUnitBindCache();
    }

    public static void UploadPerFrameMdiUniforms(ShaderProgram mdiShader, CameraComponent camera, bool mirroredUsesCcw)
    {
        var settings = Core.Scene.CurrentRenderSettings;
        mdiShader.Use();
        mdiShader.SetMatrix4("uView", ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix());
        mdiShader.SetMatrix4("uProjection", ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix());
        mdiShader.SetUniform3("fCameraDirection", camera.Forward);
        mdiShader.SetUniform3("fCameraPosition", camera.WorldPosition);
        mdiShader.SetUniform("uViewMode", (int)settings.ViewMode);
        mdiShader.SetUniform("uUseTextures", settings.UseTextures ? 1 : 0);
        mdiShader.SetUniform("uUseNormalMaps", settings.UseNormalMaps ? 1 : 0);
        mdiShader.SetUniform("uTextureMipMode", settings.TextureMipMode);
        mdiShader.SetUniform("uEnableSubsurface", settings.EnableSubsurface ? 1 : 0);
        mdiShader.SetUniform("uEnableCelShading", settings.EnableCelShading ? 1 : 0);
        mdiShader.SetUniform("uEnableRimLight", settings.EnableRimLight ? 1 : 0);
        mdiShader.SetUniform("uRimLightStrength", settings.RimLightStrength);
        mdiShader.SetUniform("uEnableAlphaMask", settings.EnableAlphaMask ? 1 : 0);
        mdiShader.SetUniform("uEnableCharGloss", settings.EnableCharacterGloss ? 1 : 0);
        mdiShader.SetUniform("uSmartFoliageOverdraw", settings.EnableSmartFoliageOverdrawReduction ? 1 : 0);
        mdiShader.SetUniform("uEnableTreeWpo", settings.EnableTreeWpo ? 1 : 0);
        mdiShader.SetUniform("uWpoMaxDist", MathF.Max(settings.WpoMaxDistance, 10f));
        mdiShader.SetUniform("uWpoTime", settings.AtmosphereClockSec);
        mdiShader.SetUniform("uLightIntensity", settings.LightIntensity);
        mdiShader.SetUniform("uSceneSaturation", settings.SceneSaturation);
        mdiShader.SetUniform("uCustomEnvActive", settings.UseCustomEnvLighting ? 1 : 0);
        if (settings.UseCustomEnvLighting)
        {
            mdiShader.SetUniform3("uCustomEnvSkyTop", settings.CustomEnvSkyTop);
            mdiShader.SetUniform3("uCustomEnvSkyHorizon", settings.CustomEnvSkyHorizon);
            mdiShader.SetUniform3("uCustomEnvGroundBounce", settings.CustomEnvGroundBounce);
            mdiShader.SetUniform3("uCustomEnvKeyColor", settings.CustomEnvKeyColor);
            mdiShader.SetUniform3("uCustomEnvFillColor", settings.CustomEnvFillColor);
            mdiShader.SetUniform3("uCustomEnvRimColor", settings.CustomEnvRimColor);
            mdiShader.SetUniform("uCustomShadowLift", settings.CustomShadowLift);
        }
        Core.Scene.UploadLobbyLights(mdiShader, settings);
        Core.Scene.UploadEnvPanorama(mdiShader, settings);
        mdiShader.SetUniform("uMirroredUsesCcw", mirroredUsesCcw ? 1 : 0);
        mdiShader.SetUniform("uFogDensity", settings.EnableFog ? settings.FogDensity : 0.0f);
        mdiShader.SetUniform3("uFogColor", settings.BackgroundColor);
        mdiShader.SetUniform("uIsWorldScene", settings.IsWorldScene ? 1 : 0);
        mdiShader.SetUniform("uIsDelilahMap", Core.Scene.ActiveIsDelilahMap ? 1 : 0);

        var shadowMap = Core.Scene.ActiveShadowMap;
        var shadowsOn = settings.EnableShadows && shadowMap is { IsReady: true };
        mdiShader.SetUniform("uEnableShadows", shadowsOn ? 1 : 0);
        if (shadowsOn)
        {
            mdiShader.SetMatrix4("uLightSpaceMatrix", shadowMap!.LightSpaceMatrix);
            mdiShader.SetMatrix4("uLightSpaceMatrixFar", shadowMap.FarLightSpaceMatrix);
            mdiShader.SetUniform("uShadowMap", Core.ShadowMap.ShadowTextureUnitIndex);
            mdiShader.SetUniform("uHasFarShadow", shadowMap.HasFarCascade ? 1 : 0);
            mdiShader.SetUniform("uShadowFarDist", shadowMap.ActiveFarShadowDistance);
        }

        var hasBakedRvt = settings.IsWorldScene && Core.Scene.BakedRvtTextureHandle != 0 && Core.Scene.BakedRvtBounds.Z > 0f;
        var hasRvt = hasBakedRvt || (settings.IsWorldScene && Core.Scene.ActiveIsDelilahMap && Core.Scene.ActiveRvtTexture is not null);
        var rvtOn = settings.EnableRvtTerrainBlend && hasRvt;
        mdiShader.SetUniform("uEnableRvtBlend", rvtOn ? 1 : 0);
        if (hasBakedRvt)
        {
            mdiShader.SetUniform("uRvtMap", Core.Scene.RvtTextureUnitIndex);
            mdiShader.SetUniform4("uRvtParams", Core.Scene.BakedRvtBounds);
            mdiShader.SetUniform("uRvtRotateGrid", 1); // 1 = universal Baked World-Space RVT mode!
            mdiShader.SetUniform("uRvtTerrainBrightness", settings.TerrainBrightness);
            mdiShader.SetUniform("uRvtTerrainSaturation", settings.TerrainSaturation * settings.TerrainGrassSaturation);
            mdiShader.SetUniform("uRvtGrassBrightness", settings.TerrainGrassBrightness);
        }
        else if (hasRvt)
        {
            mdiShader.SetUniform("uRvtMap", Core.Scene.RvtTextureUnitIndex);
            mdiShader.SetUniform4("uRvtParams", Vector4.Zero);
            mdiShader.SetUniform("uRvtRotateGrid", 0);
            mdiShader.SetUniform("uRvtTerrainBrightness", settings.TerrainBrightness);
            mdiShader.SetUniform("uRvtTerrainSaturation", settings.TerrainSaturation * settings.TerrainGrassSaturation);
            mdiShader.SetUniform("uRvtGrassBrightness", settings.TerrainGrassBrightness);
        }
        else
        {
            mdiShader.SetUniform4("uRvtParams", Vector4.Zero);
            mdiShader.SetUniform("uRvtRotateGrid", 0);
        }

        // Bind real non-VT landscape detail textures on free units 6..9 for seamless MeshPartition (Start Island / Vista)
        var hasMp = settings.IsWorldScene
                    && Core.Scene.ActiveMpGrassTexture is not null
                    && Core.Scene.ActiveMpSandTexture is not null
                    && Core.Scene.ActiveMpRockTexture is not null;
        mdiShader.SetUniform("uHasMpDetailTex", hasMp ? 1 : 0);
        if (hasMp)
        {
            Core.Scene.ActiveMpGrassTexture!.Bind(TextureUnit.Texture0 + Core.Scene.MpGrassTextureUnitIndex);
            Core.Scene.ActiveMpSandTexture!.Bind(TextureUnit.Texture0 + Core.Scene.MpSandTextureUnitIndex);
            Core.Scene.ActiveMpRockTexture!.Bind(TextureUnit.Texture0 + Core.Scene.MpRockTextureUnitIndex);
            (Core.Scene.ActiveMpSnowTexture ?? Core.Scene.ActiveMpRockTexture!).Bind(TextureUnit.Texture0 + Core.Scene.MpSnowTextureUnitIndex);
            mdiShader.SetUniform("uMpGrassTex", Core.Scene.MpGrassTextureUnitIndex);
            mdiShader.SetUniform("uMpSandTex", Core.Scene.MpSandTextureUnitIndex);
            mdiShader.SetUniform("uMpRockTex", Core.Scene.MpRockTextureUnitIndex);
            mdiShader.SetUniform("uMpSnowTex", Core.Scene.MpSnowTextureUnitIndex);
        }
    }

    protected override void RenderGeometry(CameraComponent camera)
    {
        if (IndexCount == 0 || Sections.Count == 0) return;

        var settings = Core.Scene.CurrentRenderSettings;
        var activeGeom = _sharedGeometry;
        if (activeGeom is not null && settings.IsWorldScene)
        {
            var lodTier = settings.ObjectLodMode switch
            {
                2 => 2,
                1 => 0,
                _ => ComputeDistanceLodTier(camera.WorldPosition, Component.WorldPosition, settings.LodDistance)
            };
            activeGeom = GetActiveLodGeometry(lodTier);
        }

        var activeSections = activeGeom?.Sections ?? Sections;
        var inMega = activeGeom is { IsInMegaBuffer: true };

        if (activeGeom is not null)
        {
            if (inMega)
            {
                StaticMeshMegaBuffer.BindVao();
                LastBoundGeometry = null;
            }
            else if (!ReferenceEquals(LastBoundGeometry, activeGeom))
            {
                activeGeom.VertexArray.Bind();
                LastBoundGeometry = activeGeom;
            }
        }
        else
        {
            VertexArray.Bind();
            LastBoundGeometry = null;
        }

        var globalCull = settings.BackfaceCulling;
        var texturesOn = settings.UseTextures && settings.ViewMode != Core.ERenderViewMode.Solid;
        if (settings.ViewMode == Core.ERenderViewMode.LodDebug)
            Shader.SetUniform("uHlodLevel", Component?.HlodLevel ?? 0);

        foreach (var section in activeSections)
        {
            var twoSided = false;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || mat.IsShadowProxy) continue;
                twoSided = mat.IsMasked || mat.IsTranslucent || mat.IsTwoSided;
                if (twoSided && globalCull)
                    GL.Disable(EnableCap.CullFace);

                if (texturesOn || _isLandscape)
                {
                    if (!ReferenceEquals(LastBoundMaterial, mat))
                    {
                        mat.SetUniforms(Shader);
                        mat.Bind();
                        LastBoundMaterial = mat;
                    }
                }
            }
            if (inMega)
            {
                var idxPtr = new IntPtr((long)(activeGeom!.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, activeGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
            }
            if (twoSided && globalCull)
                GL.Enable(EnableCap.CullFace);
        }
    }

    public override void RenderShadow(ShaderProgram shadowShader)
    {
        if (IndexCount == 0 || Sections.Count == 0) return;

        shadowShader.SetUniform("uInstanced", 0);
        shadowShader.SetUniform("uSkinned", 0);
        shadowShader.SetMatrix4("uTransform", Component.WorldMatrix);

        var shadowGeom = Core.Scene.CurrentRenderSettings.IsWorldScene
            ? GetActiveLodGeometry(2)
            : _sharedGeometry;
        var shadowSections = shadowGeom?.Sections ?? Sections;
        var inMega = shadowGeom is { IsInMegaBuffer: true };

        if (shadowGeom is not null)
        {
            if (inMega)
                StaticMeshMegaBuffer.BindVao();
            else
                shadowGeom.VertexArray.Bind();
        }
        else
            VertexArray.Bind();

        var alphaMaskEnabled = Core.Scene.CurrentRenderSettings.EnableAlphaMask;

        foreach (var section in shadowSections)
        {
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || (mat.IsTranslucent && !mat.IsShadowProxy)) continue;

                // ShadowProxy meshes cast solid opaque shadows even though they are invisible in the color pass!
                var useMask = alphaMaskEnabled && mat.IsMasked && !mat.IsShadowProxy;
                shadowShader.SetUniform("uAlphaMask", useMask ? 1 : 0);
                if (useMask)
                {
                    var hasOpacity = mat.OpacityMask is not null ? (1 + mat.OpacityMaskChannel) : 0;
                    shadowShader.SetUniform("uHasOpacityMask", hasOpacity);
                    shadowShader.SetUniform("uAlphaCutoff", mat.AlphaCutoff);
                    shadowShader.SetUniform("diffuse0", 0);
                    shadowShader.SetUniform("opacityMask", 1);
                    (mat.Diffuse[0] ?? RenderMaterial.DefaultDiffuse.Value).Bind(TextureUnit.Texture0);
                    (mat.OpacityMask ?? RenderMaterial.DefaultDiffuse.Value).Bind(TextureUnit.Texture1);
                }
            }
            else
            {
                shadowShader.SetUniform("uAlphaMask", 0);
            }

            if (inMega)
            {
                var idxPtr = new IntPtr((long)(shadowGeom!.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, shadowGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
            }
        }
    }

    public void RenderShadowInstancedBatch(ShaderProgram shadowShader, int instanceOffset, int instanceCount, int lodTier = 0)
    {
        var activeGeom = GetActiveLodGeometry(lodTier);
        if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0 || instanceCount <= 0) return;

        ShaderProgram.SetUniformLoc(_locShadowInstOffset, instanceOffset);
        var inMega = activeGeom.IsInMegaBuffer;
        if (inMega)
        {
            StaticMeshMegaBuffer.BindVao();
            LastShadowBoundGeometry = null;
        }
        else if (!ReferenceEquals(LastShadowBoundGeometry, activeGeom))
        {
            activeGeom.VertexArray.Bind();
            LastShadowBoundGeometry = activeGeom;
        }

        var alphaMaskEnabled = Core.Scene.CurrentRenderSettings.EnableAlphaMask;
        var secCount = activeGeom.Sections.Count;
        for (var si = 0; si < secCount; si++)
        {
            var section = activeGeom.Sections[si];
            if (section.FaceCount <= 0) continue;
            var wantMask = 0;
            RenderMaterial? maskMat = null;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || (mat.IsTranslucent && !mat.IsShadowProxy)) continue;

                if (alphaMaskEnabled && mat.IsMasked && !mat.IsShadowProxy)
                {
                    wantMask = 1;
                    maskMat = mat;
                }
            }

            if (wantMask != _lastShadowAlphaMask)
            {
                ShaderProgram.SetUniformLoc(_locShadowAlphaMask, wantMask);
                _lastShadowAlphaMask = wantMask;
            }

            if (maskMat is not null)
            {
                ShaderProgram.SetUniformLoc(_locShadowHasOpacity, maskMat.OpacityMask is not null ? (1 + maskMat.OpacityMaskChannel) : 0);
                ShaderProgram.SetUniformLoc(_locShadowAlphaCutoff, maskMat.AlphaCutoff);
                (maskMat.Diffuse[0] ?? RenderMaterial.DefaultDiffuse.Value).Bind(TextureUnit.Texture0);
                if (maskMat.OpacityMask is not null)
                    maskMat.OpacityMask.Bind(TextureUnit.Texture1);
            }

            if (inMega)
            {
                var idxPtr = new IntPtr((long)(activeGeom.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsInstancedBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, instanceCount, activeGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElementsInstanced(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr, instanceCount);
            }
        }
    }

    public void ApplyLoadedMaterials(
        Dictionary<string, RenderMaterial> loadedByPath,
        Func<string, int, List<(string Path, int Index)>, RenderMaterial?>? resolveWithTextureData = null)
    {
        if (DeferredMaterialPaths is null) return;
        var paths = DeferredMaterialPaths;
        var tdPaths = DeferredTextureDataPaths;
        var cpdColor = DeferredCustomPrimitiveColor;
        if (paths.Length == 1)
        {
            RenderMaterial mat0 = SharedDefaultMaterial.Value;
            if (paths[0] is { Length: > 0 } p0)
            {
                if (tdPaths is { Count: > 0 } && resolveWithTextureData is not null
                    && resolveWithTextureData(p0, 0, tdPaths) is { } tdMat0)
                {
                    mat0 = tdMat0;
                }
                else if (loadedByPath.TryGetValue(p0, out var found0))
                {
                    mat0 = found0;
                }
                if (cpdColor.HasValue && !ReferenceEquals(mat0, SharedDefaultMaterial.Value))
                    mat0 = MaterialCache.GetOrCreateWithCustomColor(p0, mat0, cpdColor.Value, DeferredCustomPrimitiveColorIsInstance, DeferredCustomPrimitiveAlpha);
            }
            Materials = mat0.SingleArray;
            DeferredMaterialPaths = null;
            DeferredTextureDataPaths = null;
            DeferredCustomPrimitiveColor = null;
            DeferredCustomPrimitiveAlpha = 0f;
            DeferredCustomPrimitiveColorIsInstance = false;
            return;
        }

        var mats = new RenderMaterial[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            if (paths[i] is { Length: > 0 } p)
            {
                RenderMaterial resolved;
                var allowTdOnSlot = i == 0 || (tdPaths is { Count: > 0 } && tdPaths.Any(x => x.Index == i));
                if (allowTdOnSlot && tdPaths is { Count: > 0 } && resolveWithTextureData is not null
                    && resolveWithTextureData(p, i, tdPaths) is { } tdMat)
                {
                    resolved = tdMat;
                }
                else if (loadedByPath.TryGetValue(p, out var found))
                {
                    resolved = found;
                }
                else
                {
                    resolved = SharedDefaultMaterial.Value;
                }
                if (cpdColor.HasValue && !ReferenceEquals(resolved, SharedDefaultMaterial.Value))
                    resolved = MaterialCache.GetOrCreateWithCustomColor(p, resolved, cpdColor.Value, DeferredCustomPrimitiveColorIsInstance, DeferredCustomPrimitiveAlpha);
                mats[i] = resolved;
            }
            else
            {
                mats[i] = SharedDefaultMaterial.Value;
            }
        }
        PropagateSnowOverrideToFoliageSlots(mats);
        SyncImpostorTintFromLeafSlot(mats);
        Materials = mats;
        DeferredMaterialPaths = null;
        DeferredTextureDataPaths = null;
        DeferredCustomPrimitiveColor = null;
        DeferredCustomPrimitiveAlpha = 0f;
        DeferredCustomPrimitiveColorIsInstance = false;
    }

    public static void PropagateSnowOverrideToFoliageSlots(RenderMaterial[] mats)
    {
        if (mats.Length < 2) return;
        var hasSnowSlot = false;
        for (var i = 0; i < mats.Length; i++)
        {
            var m = mats[i];
            // Only propagate snow from explicitly snow-flagged slots (HasTopSnow or _snow/Snow_/Winter names),
            // never from Blueprint Color default alpha (c1.A == 1.0) on green trees (e.g. Vega CypressTree)!
            if (m.HasTopSnow || m.SourceName.Contains("_snow", StringComparison.OrdinalIgnoreCase)
                || m.SourceName.Contains("Snow_", StringComparison.OrdinalIgnoreCase)
                || m.SourceName.Contains("Winter", StringComparison.OrdinalIgnoreCase))
            {
                hasSnowSlot = true;
                break;
            }
        }
        if (!hasSnowSlot) return;

        for (var i = 0; i < mats.Length; i++)
        {
            var m = mats[i];
            if ((m.IsMasked || m.IsImpostor) && !m.IsOpaqueBarkOrTrunk && !m.HasTopSnow && m.SnowAmount < 0.25f)
                mats[i] = MaterialCache.GetOrCreateWithSnowOverride(m, 1.0f);
        }
    }

    /// <summary>
    /// Ensures a tree mesh's octahedral impostor slot uses the same foliage tint as its 3D/fallback leaf slot
    /// when both exist on the same mesh and have no explicit CustomPrimitiveData override.
    /// </summary>
    public static void SyncImpostorTintFromLeafSlot(RenderMaterial[] mats)
    {
        if (mats.Length < 2) return;
        RenderMaterial? leafMat = null;
        for (var i = 0; i < mats.Length; i++)
        {
            var m = mats[i];
            if (m.IsMasked && !m.IsImpostor && !m.IsOpaqueBarkOrTrunk
                && !m.SourceName.Contains("Ornament", StringComparison.OrdinalIgnoreCase)
                && m.BaseColorTint != Vector3.One)
            {
                leafMat = m;
                break;
            }
        }
        if (leafMat is null) return;

        // Do not copy dark-texture brightness lifts (> 1.05) onto normally exposed octahedral impostors!
        var t = leafMat.BaseColorTint;
        if (MathF.Max(t.X, MathF.Max(t.Y, t.Z)) > 1.05f) return;
        var targetTint = new Vector3(Math.Clamp(t.X, 0f, 1f), Math.Clamp(t.Y, 0f, 1f), Math.Clamp(t.Z, 0f, 1f));

        for (var i = 0; i < mats.Length; i++)
        {
            var m = mats[i];
            if (!m.IsImpostor) continue;
            var diff = (m.BaseColorTint - targetTint).Length;
            if (diff > 0.12f)
            {
                var synced = m.Clone();
                synced.BaseColorTint = targetTint;
                mats[i] = synced;
            }
        }
    }

    public int WeightWidth => _weightWidth;
    public int WeightHeight => _weightHeight;
    public float WeightLocalMinX => _weightLocalMinX;
    public float WeightLocalMinZ => _weightLocalMinZ;
    public float WeightLocalSpanX => _weightLocalSpanX;
    public float WeightLocalSpanZ => _weightLocalSpanZ;

    public unsafe bool TryReadTerrainSnapshot(
        out float[] vertices,
        out uint[] indices,
        out uint[][]? lodIndices,
        out byte[]? weightRgba0,
        out byte[]? weightRgba1,
        out byte[]? weightRgba2,
        out int weightW,
        out int weightH,
        out float wMinX,
        out float wMinZ,
        out float wSpanX,
        out float wSpanZ)
    {
        lodIndices = null;
        weightRgba0 = null;
        weightRgba1 = null;
        weightRgba2 = null;
        weightW = _weightWidth;
        weightH = _weightHeight;
        wMinX = _weightLocalMinX;
        wMinZ = _weightLocalMinZ;
        wSpanX = _weightLocalSpanX;
        wSpanZ = _weightLocalSpanZ;

        if (!_isLandscape || !TryReadBackBuffers(out vertices, out indices))
        {
            vertices = [];
            indices = [];
            return false;
        }

        if (_pendingTerrainLodIndices is { Length: > 0 })
        {
            lodIndices = _pendingTerrainLodIndices;
        }
        else if (_terrainLodIbos is { Length: > 0 } ibos && _terrainLodIndexCounts is { Length: > 0 } counts)
        {
            lodIndices = new uint[ibos.Length][];
            for (var i = 0; i < ibos.Length; i++)
            {
                var cnt = i < counts.Length ? counts[i] : 0;
                if (ibos[i] == 0 || cnt <= 0)
                {
                    lodIndices[i] = [];
                    continue;
                }
                var arr = new uint[cnt];
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibos[i]);
                fixed (uint* ptr = arr)
                    GL.GetBufferSubData(BufferTarget.ElementArrayBuffer, 0, (nint)(cnt * sizeof(uint)), ptr);
                lodIndices[i] = arr;
            }
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
        }

        if (_pendingWeightRgba0 is not null && _pendingWeightRgba1 is not null && _pendingWeightRgba2 is not null)
        {
            weightRgba0 = _pendingWeightRgba0;
            weightRgba1 = _pendingWeightRgba1;
            weightRgba2 = _pendingWeightRgba2;
        }
        else if (_tileWeightArrayTex != 0 && _weightWidth >= 2 && _weightHeight >= 2)
        {
            var layerBytes = _weightWidth * _weightHeight * 4;
            var all = new byte[layerBytes * 3];
            GL.ActiveTexture(TextureUnit.Texture25);
            GL.BindTexture(TextureTarget.Texture2dArray, _tileWeightArrayTex);
            GL.PixelStorei(PixelStoreParameter.PackAlignment, 1);
            fixed (byte* ptr = all)
                GL.GetTexImage(TextureTarget.Texture2dArray, 0, PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
            GL.PixelStorei(PixelStoreParameter.PackAlignment, 4);
            GL.BindTexture(TextureTarget.Texture2dArray, 0);
            Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture25);

            weightRgba0 = new byte[layerBytes];
            weightRgba1 = new byte[layerBytes];
            weightRgba2 = new byte[layerBytes];
            System.Buffer.BlockCopy(all, 0, weightRgba0, 0, layerBytes);
            System.Buffer.BlockCopy(all, layerBytes, weightRgba1, 0, layerBytes);
            System.Buffer.BlockCopy(all, layerBytes * 2, weightRgba2, 0, layerBytes);
        }

        return true;
    }

    public override void Destroy()
    {
        if (_tileWeightArrayTex != 0)
        {
            GL.DeleteTexture(_tileWeightArrayTex);
            _tileWeightArrayTex = 0;
        }
        _pendingWeightRgba0 = null;
        _pendingWeightRgba1 = null;
        _pendingWeightRgba2 = null;
        if (_terrainLodIbos is not null)
        {
            for (var i = 0; i < _terrainLodIbos.Length; i++)
                if (_terrainLodIbos[i] != 0) GL.DeleteBuffer(_terrainLodIbos[i]);
            _terrainLodIbos = null;
            _terrainLodIndexCounts = null;
        }
        if (_sharedGeometry is not null)
        {
            // Shared GPU geometry is owned by StaticMeshGeometryCache and freed on scene clear
            return;
        }

        base.Destroy();
    }
}
