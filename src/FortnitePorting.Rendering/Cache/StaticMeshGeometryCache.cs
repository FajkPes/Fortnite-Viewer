using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Data.Buffers;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Shared.Options;

namespace FortnitePorting.Rendering.Cache;

public sealed class SharedStaticMeshGeometry
{
    public FBox BoundingBox { get; }
    public int VertexCount { get; }
    public int IndexCount { get; }
    public List<Section> Sections { get; }
    public string?[] DefaultMaterialPaths { get; }
    public SharedStaticMeshGeometry? MidLodGeometry { get; set; }
    public SharedStaticMeshGeometry? FarLodGeometry { get; set; }
    public SharedStaticMeshGeometry? ImpostorLodGeometry { get; set; }
    // Lightweight local-space surface copy kept ONLY for RVT rock/cliff/turtle meshes so 3D terrain grass can grow on their mossy tops!
    public Vector3[]? RvtSurfacePositions { get; set; }
    public uint[]? RvtSurfaceIndices { get; set; }

    public VertexArray<float> VertexArray { get; private set; } = null!;
    private Buffer<float>? _vertexBuffer;
    private Buffer<uint>? _indexBuffer;
    public int MegaBaseVertex { get; private set; } = -1;
    public int MegaFirstIndex { get; private set; } = -1;
    public bool IsInMegaBuffer => MegaBaseVertex >= 0 && MegaFirstIndex >= 0;

    private float[]? _pendingVertices;
    private uint[]? _pendingIndices;
    public bool IsUploaded { get; private set; }

    public SharedStaticMeshGeometry(FBox boundingBox, float[] vertices, uint[] indices, List<Section> sections, string?[]? defaultMaterialPaths = null)
    {
        BoundingBox = boundingBox;
        _pendingVertices = vertices;
        _pendingIndices = indices;
        VertexCount = vertices.Length / StaticMeshMegaBuffer.FloatsPerVertex;
        IndexCount = indices.Length;
        Sections = sections;
        DefaultMaterialPaths = defaultMaterialPaths ?? [];
    }

    public unsafe bool TryReadBackGeometry(out float[] vertices, out uint[] indices)
    {
        if (_pendingVertices is not null && _pendingIndices is not null)
        {
            vertices = _pendingVertices;
            indices = _pendingIndices;
            return vertices.Length > 0 && indices.Length > 0;
        }
        if (IsInMegaBuffer && VertexCount > 0 && IndexCount > 0)
        {
            vertices = StaticMeshMegaBuffer.ReadVertices(MegaBaseVertex, VertexCount);
            indices = StaticMeshMegaBuffer.ReadIndices(MegaFirstIndex, IndexCount);
            return vertices.Length > 0 && indices.Length > 0;
        }
        if (_vertexBuffer is not null && _indexBuffer is not null && VertexCount > 0 && IndexCount > 0)
        {
            vertices = new float[VertexCount * StaticMeshMegaBuffer.FloatsPerVertex];
            indices = new uint[IndexCount];
            _vertexBuffer.Bind();
            fixed (float* vp = vertices)
                GL.GetBufferSubData(BufferTarget.ArrayBuffer, 0, (nint)(vertices.Length * sizeof(float)), vp);
            _indexBuffer.Bind();
            fixed (uint* ip = indices)
                GL.GetBufferSubData(BufferTarget.ElementArrayBuffer, 0, (nint)(indices.Length * sizeof(uint)), ip);
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
            return true;
        }
        vertices = [];
        indices = [];
        return false;
    }

    public void EnsureUploaded()
    {
        if (IsUploaded) return;

        var verts = _pendingVertices ?? [];
        var inds = _pendingIndices ?? [];

        // Pack into the single unified GPU MegaBuffer (enables 1-2 draw call MultiDrawElementsIndirect!)
        // If Bindless MDI is unavailable on an older GPU, we also still have MegaBuffer VAO (DrawElementsInstancedBaseVertex)!
        if (StaticMeshMegaBuffer.Append(verts, inds, out var baseVert, out var firstIdx))
        {
            MegaBaseVertex = baseVert;
            MegaFirstIndex = firstIdx;
        }
        else
        {
            VertexArray = new VertexArray<float>();
            VertexArray.Generate();
            VertexArray.Bind();

            _vertexBuffer = new Buffer<float>(BufferTarget.ArrayBuffer);
            _vertexBuffer.Generate();
            _vertexBuffer.Fill(verts);

            _indexBuffer = new Buffer<uint>(BufferTarget.ElementArrayBuffer);
            _indexBuffer.Generate();
            _indexBuffer.Fill(inds);

            StaticMeshMegaBuffer.ConfigureVaoAttributes();
        }

        // Immediately free managed CPU geometry buffers after GPU upload
        _pendingVertices = null;
        _pendingIndices = null;
        IsUploaded = true;

        MidLodGeometry?.EnsureUploaded();
        FarLodGeometry?.EnsureUploaded();
        ImpostorLodGeometry?.EnsureUploaded();
    }

    public void Delete()
    {
        if (!IsUploaded) return;

        _vertexBuffer?.Delete();
        _indexBuffer?.Delete();
        VertexArray?.Delete();
        _vertexBuffer = null;
        _indexBuffer = null;
        RvtSurfacePositions = null;
        RvtSurfaceIndices = null;
        MegaBaseVertex = -1;
        MegaFirstIndex = -1;
        IsUploaded = false;
    }
}

public static class StaticMeshGeometryCache
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SharedStaticMeshGeometry> _cache = new();

    public static long LoadStatTotalPacks;
    public static long LoadStatDuplicatePacks;
    public static long LoadStatRecursiveLodPacks;
    public static long LoadStatSplinePacks;
    public static long LoadStatPackTicks;
    public static long LoadStatRvtCopies;

    public static void ResetLoadStats()
    {
        LoadStatTotalPacks = 0;
        LoadStatDuplicatePacks = 0;
        LoadStatRecursiveLodPacks = 0;
        LoadStatSplinePacks = 0;
        LoadStatPackTicks = 0;
        LoadStatRvtCopies = 0;
    }

    public static int Count => _cache.Count;

    public static bool Contains(string meshPath, int lodLevel) =>
        _cache.ContainsKey($"{meshPath}@LOD{lodLevel}");

    public static bool TryGet(string meshPath, int lodLevel, out SharedStaticMeshGeometry? geom) =>
        _cache.TryGetValue($"{meshPath}@LOD{lodLevel}", out geom);

    public static void RegisterSnapshotGeometry(string key, SharedStaticMeshGeometry geometry)
    {
        _cache[key] = geometry;
    }

    private static string?[] ExtractDefaultMaterialPaths(UStaticMesh staticMesh)
    {
        var mats = staticMesh.Materials;
        if (mats is null || mats.Length == 0) return [];
        var paths = new string?[mats.Length];
        for (var i = 0; i < mats.Length; i++)
        {
            if (mats[i] is { IsNull: false } matRef)
                paths[i] = matRef.ResolvedObject?.GetPathName();
        }
        return paths;
    }

    private static bool IsPotentialRvtSurfaceMesh(UStaticMesh staticMesh, string?[] defaultMaterialPaths)
    {
        static bool HasRvtHint(string? s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                || s.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase)
                || s.Contains("TerrainRock", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Turtle", StringComparison.OrdinalIgnoreCase)
                || s.Contains("FrogStatue", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Moss", StringComparison.OrdinalIgnoreCase)
                || s.Contains("RockCliff", StringComparison.OrdinalIgnoreCase)
                || s.Contains("ApolloRocks", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsExcluded(string? s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Vehicle", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Impostor", StringComparison.OrdinalIgnoreCase)
                || (s.Contains("NoRVT", StringComparison.OrdinalIgnoreCase) && !s.Contains("GrassTop", StringComparison.OrdinalIgnoreCase));
        }

        if (IsExcluded(staticMesh.Name))
            return false;

        if (HasRvtHint(staticMesh.Name))
            return true;

        for (var i = 0; i < defaultMaterialPaths.Length; i++)
        {
            var mp = defaultMaterialPaths[i];
            if (!IsExcluded(mp) && HasRvtHint(mp))
                return true;
        }
        return false;
    }

    private static void TryAttachRvtSurfaceCopy(SharedStaticMeshGeometry geom, float[] packedVerts, uint[] indices)
    {
        if (geom.RvtSurfacePositions is not null || packedVerts.Length < StaticMeshMegaBuffer.FloatsPerVertex * 3 || indices.Length < 3)
            return;
        // Skip ultra-high-poly meshes > 24k tris here; FarLodGeometry will attach a compact copy instead
        if (indices.Length > 72000)
            return;

        var vCount = packedVerts.Length / StaticMeshMegaBuffer.FloatsPerVertex;
        var pos = new Vector3[vCount];
        for (var i = 0; i < vCount; i++)
        {
            var o = i * StaticMeshMegaBuffer.FloatsPerVertex;
            pos[i] = new Vector3(packedVerts[o], packedVerts[o + 1], packedVerts[o + 2]);
        }
        var idxCopy = new uint[indices.Length];
        Array.Copy(indices, idxCopy, indices.Length);
        geom.RvtSurfacePositions = pos;
        geom.RvtSurfaceIndices = idxCopy;
        System.Threading.Interlocked.Increment(ref LoadStatRvtCopies);
    }

    public static SharedStaticMeshGeometry GetOrCreate(UStaticMesh staticMesh, int lodLevel)
    {
        var key = $"{staticMesh.GetPathName()}@LOD{lodLevel}";
        if (_cache.TryGetValue(key, out var existing))
            return existing;

        var packT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        // Fast zero-intermediate-allocation path: read ONLY the requested LOD directly from UStaticMesh.RenderData
        if (staticMesh.RenderData is { LODs.Length: > 0 } renderData)
        {
            var targetIdx = Math.Clamp(lodLevel, 0, renderData.LODs.Length - 1);
            FStaticMeshLODResources? chosenLod = null;
            for (var idx = targetIdx; idx >= 0; idx--)
            {
                var cand = renderData.LODs[idx];
                if (cand?.PositionVertexBuffer?.Verts is { Length: > 0 }
                    && cand.VertexBuffer?.UV is { Length: > 0 }
                    && cand.IndexBuffer?.Buffer is { Length: > 0 })
                {
                    chosenLod = cand;
                    break;
                }
            }

            if (chosenLod is not null)
            {
                var verts = chosenLod.PositionVertexBuffer!.Verts;
                var uvs = chosenLod.VertexBuffer!.UV;
                var vertColors = chosenLod.ColorVertexBuffer?.Data;
                var vertCount = Math.Min(verts.Length, uvs.Length);
                var fastHasExtraUv0 = chosenLod.VertexBuffer.NumTexCoords > 1;

                var packedFast = new float[vertCount * StaticMeshMegaBuffer.FloatsPerVertex];
                var dstFast = 0;
                for (var i = 0; i < vertCount; i++)
                {
                    var pos = verts[i] * 0.01f;
                    var uvData = uvs[i];
                    var hasNormals = uvData.Normal is { Length: >= 3 };
                    var normal4 = hasNormals ? (FVector4)uvData.Normal[2] : new FVector4(0f, 0f, 1f, 1f);
                    var normal = new FVector(normal4.X, normal4.Y, normal4.Z);
                    var tangent = hasNormals ? (FVector)uvData.Normal[0] : FVector.ForwardVector;
                    var w2 = normal4.W < 0f ? -1 : 1;
                    var hasUv0 = uvData.UV is { Length: >= 1 };
                    var uv0 = hasUv0 ? uvData.UV[0] : default;
                    var materialLayer = fastHasExtraUv0 && uvData.UV is { Length: >= 2 } ? uvData.UV[1].U : 0f;
                    var colFloat = vertColors is not null && i < vertColors.Length
                        ? StaticMeshMegaBuffer.PackRgba8AsFloat(vertColors[i].R, vertColors[i].G, vertColors[i].B, vertColors[i].A)
                        : StaticMeshMegaBuffer.DefaultWhiteColorFloat;

                    packedFast[dstFast++] = pos.X;
                    packedFast[dstFast++] = pos.Z;
                    packedFast[dstFast++] = pos.Y;
                    packedFast[dstFast++] = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(normal.X, normal.Z, normal.Y, w2);
                    packedFast[dstFast++] = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(tangent.X, tangent.Z, tangent.Y, 1);
                    packedFast[dstFast++] = uv0.U;
                    packedFast[dstFast++] = uv0.V;
                    packedFast[dstFast++] = materialLayer;
                    packedFast[dstFast++] = colFloat;
                }

                var fastSections = new List<Section>(chosenLod.Sections.Length);
                foreach (var section in chosenLod.Sections)
                {
                    fastSections.Add(new Section(section.MaterialIndex, section.NumTriangles * 3, section.FirstIndex));
                }

                var fastBounds = renderData.Bounds.GetBox();
                var defaultMatPaths = ExtractDefaultMaterialPaths(staticMesh);
                var fastShared = new SharedStaticMeshGeometry(fastBounds, packedFast, chosenLod.IndexBuffer!.Buffer, fastSections, defaultMatPaths);
                if (IsPotentialRvtSurfaceMesh(staticMesh, defaultMatPaths))
                    TryAttachRvtSurfaceCopy(fastShared, packedFast, chosenLod.IndexBuffer!.Buffer);
                var result = _cache.GetOrAdd(key, fastShared);
                System.Threading.Interlocked.Increment(ref LoadStatTotalPacks);
                System.Threading.Interlocked.Add(ref LoadStatPackTicks, System.Diagnostics.Stopwatch.GetTimestamp() - packT0);
                if (!ReferenceEquals(result, fastShared))
                    System.Threading.Interlocked.Increment(ref LoadStatDuplicatePacks);

                // Attach 3-Tier Dynamic LOD chain (Best -> Mid -> Lowest/Far) so huge 80M+ tris scenes scale dynamically by camera distance!
                // Never use Fortnite's final octahedral billboard impostor LOD or any LOD that drops tree leaf/canopy sections!
                if (lodLevel <= 1 && renderData.LODs.Length >= 2 && result.FarLodGeometry is null)
                {
                    var isFoliageOrTreeMesh = staticMesh.Materials is not null && staticMesh.Materials.Any(m =>
                    {
                        var mn = m?.ResolvedObject?.Name.Text ?? string.Empty;
                        return mn.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                               || mn.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                               || mn.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
                               || mn.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                               || mn.Contains("Frond", StringComparison.OrdinalIgnoreCase)
                               || mn.Contains("Bush", StringComparison.OrdinalIgnoreCase)
                               || mn.Contains("CherryBlossom", StringComparison.OrdinalIgnoreCase);
                    });

                    bool IsBadDistanceLod(int lodIdx)
                    {
                        var cand = renderData.LODs[lodIdx];
                        if (cand?.Sections is null || cand.Sections.Length == 0) return true;
                        var totalTris = 0;
                        var hasImpostorOrProxyMat = false;
                        for (var si = 0; si < cand.Sections.Length; si++)
                        {
                            var sec = cand.Sections[si];
                            totalTris += sec.NumTriangles;
                            if (staticMesh.Materials is not null && sec.MaterialIndex >= 0 && sec.MaterialIndex < staticMesh.Materials.Length)
                            {
                                var mName = staticMesh.Materials[sec.MaterialIndex]?.ResolvedObject?.Name.Text ?? string.Empty;
                                if (mName.Contains("Impostor", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("Imposter", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("Billboard", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("Octahedral", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("OpaqueCanopy", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("CanopyCore", StringComparison.OrdinalIgnoreCase)
                                    || mName.StartsWith("APPROX_", StringComparison.OrdinalIgnoreCase))
                                {
                                    hasImpostorOrProxyMat = true;
                                    break;
                                }
                            }
                        }
                        if (totalTris < 48 || hasImpostorOrProxyMat) return true;
                        if (isFoliageOrTreeMesh && chosenLod.Sections.Length >= 2 && cand.Sections.Length < chosenLod.Sections.Length)
                            return true;
                        // Allow valid mobile/LOD2 bark or rock slot remaps (e.g. SM_BalsaTree_Bake LOD2 uses slot 3 Bark_Mobile + slot 1 Leaves),
                        // while still rejecting proxy/impostor slots checked above!
                        return false;
                    }

                    var farIdx = renderData.LODs.Length - 1;
                    while (farIdx > targetIdx && IsBadDistanceLod(farIdx))
                        farIdx--;

                    if (farIdx > targetIdx)
                    {
                        System.Threading.Interlocked.Increment(ref LoadStatRecursiveLodPacks);
                        result.FarLodGeometry = GetOrCreate(staticMesh, farIdx);
                        var midIdx = Math.Clamp(targetIdx + 1, targetIdx, farIdx);
                        if (midIdx != targetIdx && midIdx != farIdx && IsBadDistanceLod(midIdx))
                            midIdx = farIdx;
                        if (midIdx != targetIdx && midIdx != farIdx)
                            System.Threading.Interlocked.Increment(ref LoadStatRecursiveLodPacks);
                        result.MidLodGeometry = midIdx != targetIdx && midIdx != farIdx
                            ? GetOrCreate(staticMesh, midIdx)
                            : result.FarLodGeometry;
                    }

                    // Extract universal UE5 Octahedral Impostor LOD (4-vertex camera-facing sprite quad for distant trees!)
                    if (result.ImpostorLodGeometry is null && staticMesh.Materials is not null)
                    {
                        var impMatIdx = -1;
                        for (var li = renderData.LODs.Length - 1; li > targetIdx && impMatIdx < 0; li--)
                        {
                            var cand = renderData.LODs[li];
                            if (cand?.Sections is null) continue;
                            for (var si = 0; si < cand.Sections.Length; si++)
                            {
                                var mi = cand.Sections[si].MaterialIndex;
                                if (mi >= 0 && mi < staticMesh.Materials.Length)
                                {
                                    var mName = staticMesh.Materials[mi]?.ResolvedObject?.Name.Text ?? string.Empty;
                                    if (mName.Contains("Impostor", StringComparison.OrdinalIgnoreCase)
                                        || mName.Contains("Imposter", StringComparison.OrdinalIgnoreCase)
                                        || mName.Contains("Octahedral", StringComparison.OrdinalIgnoreCase))
                                    {
                                        impMatIdx = mi;
                                        break;
                                    }
                                }
                            }
                        }

                        if (impMatIdx >= 0)
                        {
                            var bCenter = fastBounds.GetCenter() * 0.01f;
                            var bExt = fastBounds.GetExtent() * 0.01f;
                            var bbHalf = MathF.Max(MathF.Max(bExt.X, bExt.Y), bExt.Z) * 1.12f;
                            if (bbHalf > 0.5f)
                            {
                                // Standardized 4-vertex billboard quad:
                                // Pos = local bounding center (X, Z, Y), MaterialLayer = bbHalf, Color = white
                                var cx = bCenter.X;
                                var cy = bCenter.Z;
                                var cz = bCenter.Y;
                                var impN = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(0f, 1f, 0f, 1);
                                var impT = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(1f, 0f, 0f, 1);
                                var impC = StaticMeshMegaBuffer.DefaultWhiteColorFloat;
                                float[] impVerts =
                                [
                                    cx, cy, cz, impN, impT, 0f, 0f, bbHalf, impC,
                                    cx, cy, cz, impN, impT, 1f, 0f, bbHalf, impC,
                                    cx, cy, cz, impN, impT, 1f, 1f, bbHalf, impC,
                                    cx, cy, cz, impN, impT, 0f, 1f, bbHalf, impC
                                ];
                                uint[] impIndices = [0, 1, 2, 0, 2, 3];
                                var impSections = new List<Section>(1) { new(impMatIdx, 6, 0) };
                                result.ImpostorLodGeometry = new SharedStaticMeshGeometry(fastBounds, impVerts, impIndices, impSections, defaultMatPaths);
                            }
                        }
                    }
                }

                return result;
            }
        }

        using var convertedMesh = new StaticMeshDto(staticMesh, SharedExportOptions.Create(EMeshQuality.All));
        if (convertedMesh.LODs.Count == 0)
            throw new RenderingXException("Failed to convert static mesh.");

        var lod = convertedMesh.LODs[Math.Min(lodLevel, convertedMesh.LODs.Count - 1)];
        var vertices = lod.Vertices;
        var extraUVs = lod.ExtraUvs;
        var hasExtraUv0 = extraUVs.Length > 0 && extraUVs[0].Length == vertices.Length;
        var colors = lod.VertexColors is { Length: > 0 } ? lod.VertexColors[0].Colors : null;

        var packed = new float[vertices.Length * StaticMeshMegaBuffer.FloatsPerVertex];
        var dst = 0;
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            var position = vertex.Position * 0.01f;
            var normal = vertex.Normal;
            var tangent = vertex.Tangent;
            var uv = vertex.Uv;
            var materialLayer = hasExtraUv0 ? extraUVs[0][i].U : 0f;
            var colFloat = colors is not null && i < colors.Length
                ? StaticMeshMegaBuffer.PackRgba8AsFloat(colors[i].R, colors[i].G, colors[i].B, colors[i].A)
                : StaticMeshMegaBuffer.DefaultWhiteColorFloat;

            packed[dst++] = position.X;
            packed[dst++] = position.Z;
            packed[dst++] = position.Y;
            packed[dst++] = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(normal.X, normal.Z, normal.Y, 1);
            packed[dst++] = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(tangent.X, tangent.Z, tangent.Y, 1);
            packed[dst++] = uv.U;
            packed[dst++] = uv.V;
            packed[dst++] = materialLayer;
            packed[dst++] = colFloat;
        }

        var sections = new List<Section>(lod.Sections.Length);
        foreach (var section in lod.Sections)
        {
            sections.Add(new Section(section.MaterialIndex, section.NumFaces * 3, section.FirstIndex));
        }

        var shared = new SharedStaticMeshGeometry(convertedMesh.Bounds, packed, lod.Indices, sections, ExtractDefaultMaterialPaths(staticMesh));
        return _cache.GetOrAdd(key, shared);
    }

    /// <summary>
    /// Builds a Hermite-deformed SharedStaticMeshGeometry directly from a UE5 USplineMeshComponent
    /// (curved roads, bridges, farm furrows, cables) using CUE4Parse's exact spline deformation math!
    /// </summary>
    private static int _splineErrorLogs;

    public static SharedStaticMeshGeometry? CreateFromSplineMesh(USplineMeshComponent splineComp)
    {
        var key = $"spline:{splineComp.GetPathName()}:{splineComp.GetMeshId()}";
        if (_cache.TryGetValue(key, out var existing))
            return existing;

        try
        {
            using var convertedMesh = new StaticMeshDto(splineComp, SharedExportOptions.Create(EMeshQuality.All));
            if (convertedMesh.LODs.Count == 0)
                return null;

            var lod = convertedMesh.LODs[0];
            var vertices = lod.Vertices;
            if (vertices.Length == 0 || lod.Indices.Length == 0)
                return null;

            var extraUVs = lod.ExtraUvs;
            var hasExtraUv0 = extraUVs.Length > 0 && extraUVs[0].Length == vertices.Length;
            var colors = lod.VertexColors is { Length: > 0 } ? lod.VertexColors[0].Colors : null;

            var packed = new float[vertices.Length * StaticMeshMegaBuffer.FloatsPerVertex];
            var dst = 0;
            for (var i = 0; i < vertices.Length; i++)
            {
                var vertex = vertices[i];
                var position = vertex.Position * 0.01f;
                var normal = vertex.Normal;
                var tangent = vertex.Tangent;
                var uv = vertex.Uv;
                var materialLayer = hasExtraUv0 ? extraUVs[0][i].U : 0f;
                var colFloat = colors is not null && i < colors.Length
                    ? StaticMeshMegaBuffer.PackRgba8AsFloat(colors[i].R, colors[i].G, colors[i].B, colors[i].A)
                    : StaticMeshMegaBuffer.DefaultWhiteColorFloat;

                packed[dst++] = position.X;
                packed[dst++] = position.Z;
                packed[dst++] = position.Y;
                packed[dst++] = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(normal.X, normal.Z, normal.Y, 1);
                packed[dst++] = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(tangent.X, tangent.Z, tangent.Y, 1);
                packed[dst++] = uv.U;
                packed[dst++] = uv.V;
                packed[dst++] = materialLayer;
                packed[dst++] = colFloat;
            }

            var sections = new List<Section>(lod.Sections.Length);
            foreach (var section in lod.Sections)
                sections.Add(new Section(section.MaterialIndex, section.NumFaces * 3, section.FirstIndex));

            var baseSm = splineComp.GetStaticMesh()?.Load<UStaticMesh>();
            var defaultPaths = baseSm is not null ? ExtractDefaultMaterialPaths(baseSm) : [];
            var shared = new SharedStaticMeshGeometry(convertedMesh.Bounds, packed, lod.Indices, sections, defaultPaths);
            System.Threading.Interlocked.Increment(ref LoadStatSplinePacks);
            return _cache.GetOrAdd(key, shared);
        }
        catch (Exception ex)
        {
            if (System.Threading.Interlocked.Increment(ref _splineErrorLogs) <= 12)
                Serilog.Log.Warning("[SPLINE_ERR] Failed building spline mesh '{Name}' ({Path}): {Msg}",
                    splineComp.Name, splineComp.GetPathName(), ex.Message);
            return null;
        }
    }

    public static void Clear()
    {
        foreach (var geom in _cache.Values)
        {
            geom.ImpostorLodGeometry?.Delete();
            geom.ImpostorLodGeometry = null;
            geom.Delete();
        }

        _cache.Clear();
        StaticMeshMegaBuffer.Clear();
    }
}
