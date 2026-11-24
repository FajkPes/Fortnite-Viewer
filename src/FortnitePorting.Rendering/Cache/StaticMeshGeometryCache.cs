using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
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
    public int IndexCount { get; }
    public List<Section> Sections { get; }
    public SharedStaticMeshGeometry? MidLodGeometry { get; set; }
    public SharedStaticMeshGeometry? FarLodGeometry { get; set; }

    public VertexArray<float> VertexArray { get; private set; } = null!;
    private Buffer<float>? _vertexBuffer;
    private Buffer<uint>? _indexBuffer;
    public int MegaBaseVertex { get; private set; } = -1;
    public int MegaFirstIndex { get; private set; } = -1;
    public bool IsInMegaBuffer => MegaBaseVertex >= 0 && MegaFirstIndex >= 0;

    private float[]? _pendingVertices;
    private uint[]? _pendingIndices;
    public bool IsUploaded { get; private set; }

    public SharedStaticMeshGeometry(FBox boundingBox, float[] vertices, uint[] indices, List<Section> sections)
    {
        BoundingBox = boundingBox;
        _pendingVertices = vertices;
        _pendingIndices = indices;
        IndexCount = indices.Length;
        Sections = sections;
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

            // Position(3), Normal(3), Tangent(3), TexCoord(2), MaterialLayer(1) = 12 floats stride
            const int stride = 12;
            VertexArray.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, stride, 0);
            VertexArray.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, stride, 3);
            VertexArray.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, stride, 6);
            VertexArray.VertexAttribPointer(3, 2, VertexAttribPointerType.Float, stride, 9);
            VertexArray.VertexAttribPointer(4, 1, VertexAttribPointerType.Float, stride, 11);
        }

        // Immediately free managed CPU geometry buffers after GPU upload
        _pendingVertices = null;
        _pendingIndices = null;
        IsUploaded = true;

        MidLodGeometry?.EnsureUploaded();
        FarLodGeometry?.EnsureUploaded();
    }

    public void Delete()
    {
        if (!IsUploaded) return;

        _vertexBuffer?.Delete();
        _indexBuffer?.Delete();
        VertexArray?.Delete();
        _vertexBuffer = null;
        _indexBuffer = null;
        MegaBaseVertex = -1;
        MegaFirstIndex = -1;
        IsUploaded = false;
    }
}

public static class StaticMeshGeometryCache
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SharedStaticMeshGeometry> _cache = new();

    public static int Count => _cache.Count;

    public static bool Contains(string meshPath, int lodLevel) =>
        _cache.ContainsKey($"{meshPath}@LOD{lodLevel}");

    public static SharedStaticMeshGeometry GetOrCreate(UStaticMesh staticMesh, int lodLevel)
    {
        var key = $"{staticMesh.GetPathName()}@LOD{lodLevel}";
        if (_cache.TryGetValue(key, out var existing))
            return existing;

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
                var vertCount = Math.Min(verts.Length, uvs.Length);
                var fastHasExtraUv0 = chosenLod.VertexBuffer.NumTexCoords > 1;

                var packedFast = new float[vertCount * 12];
                var dstFast = 0;
                for (var i = 0; i < vertCount; i++)
                {
                    var pos = verts[i] * 0.01f;
                    var uvData = uvs[i];
                    var hasNormals = uvData.Normal is { Length: >= 3 };
                    var normal = hasNormals ? (FVector)uvData.Normal[2] : FVector.UpVector;
                    var tangent = hasNormals ? (FVector)uvData.Normal[0] : FVector.ForwardVector;
                    var hasUv0 = uvData.UV is { Length: >= 1 };
                    var uv0 = hasUv0 ? uvData.UV[0] : default;
                    var materialLayer = fastHasExtraUv0 && uvData.UV is { Length: >= 2 } ? uvData.UV[1].U : 0f;

                    packedFast[dstFast++] = pos.X;
                    packedFast[dstFast++] = pos.Z;
                    packedFast[dstFast++] = pos.Y;
                    packedFast[dstFast++] = normal.X;
                    packedFast[dstFast++] = normal.Z;
                    packedFast[dstFast++] = normal.Y;
                    packedFast[dstFast++] = tangent.X;
                    packedFast[dstFast++] = tangent.Z;
                    packedFast[dstFast++] = tangent.Y;
                    packedFast[dstFast++] = uv0.U;
                    packedFast[dstFast++] = uv0.V;
                    packedFast[dstFast++] = materialLayer;
                }

                var fastSections = new List<Section>(chosenLod.Sections.Length);
                foreach (var section in chosenLod.Sections)
                {
                    fastSections.Add(new Section(section.MaterialIndex, section.NumTriangles * 3, section.FirstIndex));
                }

                var fastBounds = renderData.Bounds.GetBox();
                var fastShared = new SharedStaticMeshGeometry(fastBounds, packedFast, chosenLod.IndexBuffer!.Buffer, fastSections);
                var result = _cache.GetOrAdd(key, fastShared);

                // Attach 3-Tier Dynamic LOD chain (Best -> Mid -> Lowest/Far) so huge 80M+ tris scenes scale dynamically by camera distance!
                // Never use Fortnite's final octahedral billboard impostor LOD (typically <= 64 tris or referencing an Impostor material slot);
                // use the lowest real 3D mesh LOD instead!
                if (lodLevel <= 1 && renderData.LODs.Length >= 2 && result.FarLodGeometry is null)
                {
                    var farIdx = renderData.LODs.Length - 1;
                    while (farIdx > targetIdx + 1)
                    {
                        var candFar = renderData.LODs[farIdx];
                        var totalTris = candFar?.Sections?.Sum(s => s.NumTriangles) ?? 0;
                        var hasImpostorMat = false;
                        if (candFar?.Sections is not null && staticMesh.Materials is not null)
                        {
                            foreach (var sec in candFar.Sections)
                            {
                                if (sec.MaterialIndex >= 0 && sec.MaterialIndex < staticMesh.Materials.Length)
                                {
                                    var mName = staticMesh.Materials[sec.MaterialIndex]?.ResolvedObject?.Name.Text ?? string.Empty;
                                    if (mName.Contains("Impostor", StringComparison.OrdinalIgnoreCase)
                                        || mName.Contains("Imposter", StringComparison.OrdinalIgnoreCase)
                                        || mName.Contains("Billboard", StringComparison.OrdinalIgnoreCase)
                                        || mName.Contains("Octahedral", StringComparison.OrdinalIgnoreCase))
                                    {
                                        hasImpostorMat = true;
                                        break;
                                    }
                                }
                            }
                        }
                        var hasExtraSlot = candFar?.Sections?.Any(s => s.MaterialIndex >= 2) ?? false;
                        if (totalTris is > 0 and < 48 || hasImpostorMat || (hasExtraSlot && chosenLod.Sections.All(s => s.MaterialIndex < 2)))
                        {
                            farIdx--;
                            continue;
                        }
                        break;
                    }

                    if (farIdx > targetIdx)
                    {
                        result.FarLodGeometry = GetOrCreate(staticMesh, farIdx);
                        var midIdx = Math.Clamp(targetIdx + 1, targetIdx, farIdx);
                        result.MidLodGeometry = midIdx != targetIdx && midIdx != farIdx
                            ? GetOrCreate(staticMesh, midIdx)
                            : result.FarLodGeometry;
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

        var packed = new float[vertices.Length * 12];
        var dst = 0;
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            var position = vertex.Position * 0.01f;
            var normal = vertex.Normal;
            var tangent = vertex.Tangent;
            var uv = vertex.Uv;
            var materialLayer = hasExtraUv0 ? extraUVs[0][i].U : 0f;

            packed[dst++] = position.X;
            packed[dst++] = position.Z;
            packed[dst++] = position.Y;
            packed[dst++] = normal.X;
            packed[dst++] = normal.Z;
            packed[dst++] = normal.Y;
            packed[dst++] = tangent.X;
            packed[dst++] = tangent.Z;
            packed[dst++] = tangent.Y;
            packed[dst++] = uv.U;
            packed[dst++] = uv.V;
            packed[dst++] = materialLayer;
        }

        var sections = new List<Section>(lod.Sections.Length);
        foreach (var section in lod.Sections)
        {
            sections.Add(new Section(section.MaterialIndex, section.NumFaces * 3, section.FirstIndex));
        }

        var shared = new SharedStaticMeshGeometry(convertedMesh.Bounds, packed, lod.Indices, sections);
        return _cache.GetOrAdd(key, shared);
    }

    public static void Clear()
    {
        foreach (var geom in _cache.Values)
            geom.Delete();

        _cache.Clear();
        StaticMeshMegaBuffer.Clear();
    }
}
