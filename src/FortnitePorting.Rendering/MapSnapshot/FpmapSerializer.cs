using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Rendering.Systems;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.MapSnapshot;

public sealed record FpmapSaveOptions(
    string OutputPath,
    string MapName,
    string DisplayName,
    string SourceMapPath,
    string GameVersion,
    string TextureMode,
    int TextureCap,
    bool IncludeTextures,
    bool IncludeTerrain,
    bool IncludeWater,
    float MinimapScale,
    int XOffset,
    int YOffset,
    int MinGridDistance,
    bool RotateGrid,
    float BaseWaterLevel,
    byte[]? MinimapBytes,
    string MinimapMime,
    int MinimapWidth,
    int MinimapHeight,
    int CompressionLevel = 2,
    bool IsLobby = false,
    FpmapLobbyMetadata? LobbyMeta = null);

public sealed record FpmapLoadOptions(
    string InputPath,
    HashSet<int>? SelectedCellIds = null,
    bool IncludeTerrain = true,
    bool IncludeWater = true,
    bool IncludeTextures = true,
    bool IncludeHlods = true);

public sealed class FpmapLoadResult
{
    public FpmapManifest Manifest { get; init; } = new();
    public List<Actor> WorldActors { get; } = [];
    public List<Actor> TerrainActors { get; } = [];
    public int LoadedCells { get; set; }
    public int LoadedMeshes { get; set; }
    public long LoadedTriangles { get; set; }
    public int LoadedGeometries { get; set; }
    public int LoadedMaterials { get; set; }
    public int LoadedTextures { get; set; }
    public int LoadedTerrainTiles { get; set; }
    public int LoadedWaterBodies { get; set; }
    public long ElapsedMs { get; set; }
    public Vector3 WorldCenter { get; set; }
    public float WorldRadius { get; set; } = 100f;
    public FpmapLobbyMetadata? LobbyMeta { get; set; }
}

/// <summary>
/// Full bidirectional serializer between a live OpenGL 3D Viewer scene and a standalone .fpmap archive.
/// Saving streams chunk-by-chunk and frees readback buffers immediately to keep peak RAM flat.
/// Loading is 100% offline (zero CUE4Parse/VFS calls) and supports selective grid cell streaming.
/// </summary>
public static class FpmapSerializer
{
    private sealed class OpenTkVector3Converter : System.Text.Json.Serialization.JsonConverter<Vector3>
    {
        public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected array for Vector3.");
            reader.Read(); var x = reader.GetSingle();
            reader.Read(); var y = reader.GetSingle();
            reader.Read(); var z = reader.GetSingle();
            reader.Read(); // EndArray
            return new Vector3(x, y, z);
        }

        public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(value.X);
            writer.WriteNumberValue(value.Y);
            writer.WriteNumberValue(value.Z);
            writer.WriteEndArray();
        }
    }

    private sealed class OpenTkVector4Converter : System.Text.Json.Serialization.JsonConverter<Vector4>
    {
        public override Vector4 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected array for Vector4.");
            reader.Read(); var x = reader.GetSingle();
            reader.Read(); var y = reader.GetSingle();
            reader.Read(); var z = reader.GetSingle();
            reader.Read(); var w = reader.GetSingle();
            reader.Read(); // EndArray
            return new Vector4(x, y, z, w);
        }

        public override void Write(Utf8JsonWriter writer, Vector4 value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(value.X);
            writer.WriteNumberValue(value.Y);
            writer.WriteNumberValue(value.Z);
            writer.WriteNumberValue(value.W);
            writer.WriteEndArray();
        }
    }

    private static readonly JsonSerializerOptions EnvJsonOptions = new()
    {
        IgnoreReadOnlyProperties = true,
        WriteIndented = false,
        Converters = { new OpenTkVector3Converter(), new OpenTkVector4Converter() }
    };

    internal const int TexSentinelNull = -1;
    internal const int TexSentinelDefDiff = -2;
    internal const int TexSentinelDefNorm = -3;
    internal const int TexSentinelDefSpec = -4;
    private const int GeomChunkTargetBytes = 16 * 1024 * 1024;
    private const int TexChunkTargetBytes = 10 * 1024 * 1024;

    internal sealed class StringTableBuilder
    {
        private readonly Dictionary<string, int> _map = new(StringComparer.Ordinal);
        public readonly List<string> Values = [];

        public int Intern(string? s)
        {
            if (string.IsNullOrEmpty(s)) return -1;
            if (_map.TryGetValue(s, out var idx)) return idx;
            idx = Values.Count;
            Values.Add(s);
            _map[s] = idx;
            return idx;
        }

        public byte[] ToBytes()
        {
            using var ms = new MemoryStream(Values.Count * 24 + 16);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(Values.Count);
            for (var i = 0; i < Values.Count; i++)
                bw.Write(Values[i]);
            bw.Flush();
            return ms.ToArray();
        }
    }

    internal static string[] ReadStringTable(byte[] data)
    {
        if (data.Length == 0) return [];
        using var ms = new MemoryStream(data, writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8);
        var count = br.ReadInt32();
        var arr = new string[count];
        for (var i = 0; i < count; i++)
            arr[i] = br.ReadString();
        return arr;
    }

    internal static string? GetStr(string[] table, int id)
        => id >= 0 && id < table.Length ? table[id] : null;

    private sealed class CapturedInstance
    {
        public int GeomId;
        public int[] MatIds = [];
        public int ActorNameId;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;
        public byte HlodLevel;
        public int HlodGridX;
        public int HlodGridZ;
        public float HlodGridSizeMeters;
        public byte HlodGridLayer;
        public byte Flags; // bit0=ExplicitHlod, bit1=ImpostorOnly, bit2=NeverCull, bit3=GroundFoliage, bit4=ShadowProxy, bit5=HasExactMatrix
        public Matrix4 ExactMatrix;
        public Vector3 WorldMin;
        public Vector3 WorldMax;
        public long TriCount;
    }

    private static (int Hlod, int GX, int GZ, float SizeM) ComputeCellKey(CapturedInstance inst, float defaultCellSizeM)
    {
        if (inst.HlodLevel == 0)
        {
            if ((inst.Flags & 1) != 0 && inst.HlodGridSizeMeters > 1f)
                return (0, inst.HlodGridX, inst.HlodGridZ, inst.HlodGridSizeMeters);
            return (0, (int)MathF.Floor(inst.Position.X / defaultCellSizeM), (int)MathF.Floor(inst.Position.Z / defaultCellSizeM), defaultCellSizeM);
        }
        var sz = inst.HlodGridSizeMeters > 1f ? inst.HlodGridSizeMeters : MathF.Max(defaultCellSizeM * 2f, 256f);
        if ((inst.Flags & 1) != 0)
            return (inst.HlodLevel, inst.HlodGridX, inst.HlodGridZ, sz);
        return (inst.HlodLevel, (int)MathF.Floor(inst.Position.X / sz), (int)MathF.Floor(inst.Position.Z / sz), sz);
    }

    private static int RegisterTexture(
        Texture2D? tex,
        Dictionary<Texture2D, int> texIds,
        List<Texture2D> texList,
        bool saveTextures)
    {
        if (tex is null) return TexSentinelNull;
        if (RenderMaterial.DefaultDiffuse.IsValueCreated && ReferenceEquals(tex, RenderMaterial.DefaultDiffuse.Value)) return TexSentinelDefDiff;
        if (RenderMaterial.DefaultNormal.IsValueCreated && ReferenceEquals(tex, RenderMaterial.DefaultNormal.Value)) return TexSentinelDefNorm;
        if (RenderMaterial.DefaultSpecular.IsValueCreated && ReferenceEquals(tex, RenderMaterial.DefaultSpecular.Value)) return TexSentinelDefSpec;
        if (!saveTextures || tex.TextureHandle == 0 || tex.Width <= 0 || tex.Height <= 0) return TexSentinelNull;
        if (texIds.TryGetValue(tex, out var id)) return id;
        id = texList.Count;
        texIds[tex] = id;
        texList.Add(tex);
        return id;
    }

    private static int RegisterMaterial(
        RenderMaterial? mat,
        Dictionary<RenderMaterial, int> matIds,
        List<RenderMaterial> matList)
    {
        if (mat is null) return -1;
        if (matIds.TryGetValue(mat, out var id)) return id;
        id = matList.Count;
        matIds[mat] = id;
        matList.Add(mat);
        return id;
    }

    private static int RegisterGeometry(
        SharedStaticMeshGeometry? geom,
        Dictionary<SharedStaticMeshGeometry, int> geomIds,
        List<SharedStaticMeshGeometry> geomList)
    {
        if (geom is null || geom.VertexCount <= 0 || geom.IndexCount <= 0) return -1;
        if (geomIds.TryGetValue(geom, out var id)) return id;
        id = geomList.Count;
        geomIds[geom] = id;
        geomList.Add(geom);
        // Ensure child LODs are also registered so IDs resolve cleanly when serializing
        RegisterGeometry(geom.MidLodGeometry, geomIds, geomList);
        RegisterGeometry(geom.FarLodGeometry, geomIds, geomList);
        RegisterGeometry(geom.ImpostorLodGeometry, geomIds, geomList);
        return id;
    }

    private static void ComputeWorldAabb(FBox localBoxCm, Matrix4 world, out Vector3 minW, out Vector3 maxW)
    {
        var lMin = new Vector3(localBoxCm.Min.X * 0.01f, localBoxCm.Min.Z * 0.01f, localBoxCm.Min.Y * 0.01f);
        var lMax = new Vector3(localBoxCm.Max.X * 0.01f, localBoxCm.Max.Z * 0.01f, localBoxCm.Max.Y * 0.01f);
        var center = (lMin + lMax) * 0.5f;
        var half = (lMax - lMin) * 0.5f;
        var wc = Vector3.TransformPosition(center, world);
        var ex = MathF.Abs(world.M11) * half.X + MathF.Abs(world.M21) * half.Y + MathF.Abs(world.M31) * half.Z;
        var ey = MathF.Abs(world.M12) * half.X + MathF.Abs(world.M22) * half.Y + MathF.Abs(world.M32) * half.Z;
        var ez = MathF.Abs(world.M13) * half.X + MathF.Abs(world.M23) * half.Y + MathF.Abs(world.M33) * half.Z;
        minW = new Vector3(wc.X - ex, wc.Y - ey, wc.Z - ez);
        maxW = new Vector3(wc.X + ex, wc.Y + ey, wc.Z + ez);
    }

    internal static ulong PackMaterialFlags(RenderMaterial m)
    {
        ulong f = 0;
        if (m.DisableSkinShader) f |= 1UL << 0;
        if (m.IsCompanionFurShell) f |= 1UL << 1;
        if (m.SwizzleRoughnessToGreen) f |= 1UL << 2;
        if (m.HasRealSpecularMap) f |= 1UL << 3;
        if (m.IsVehicleLightMask) f |= 1UL << 4;
        if (m.IsTwoSided) f |= 1UL << 5;
        if (m.UseLayers) f |= 1UL << 6;
        if (m.IsMasked) f |= 1UL << 7;
        if (m.IsTranslucent) f |= 1UL << 8;
        if (m.IsAdditive) f |= 1UL << 9;
        if (m.IsModulate) f |= 1UL << 10;
        if (m.IsHlodFlatten) f |= 1UL << 11;
        if (m.IsVolumetricOverlay) f |= 1UL << 12;
        if (m.IsSplineRoad) f |= 1UL << 13;
        if (m.CanUseTreeWpo) f |= 1UL << 14;
        if (m.IsVfxMaterial) f |= 1UL << 15;
        if (m.IsTwoSidedFoliage) f |= 1UL << 16;
        if (m.IsUnlit) f |= 1UL << 17;
        if (m.IsImpostor) f |= 1UL << 18;
        if (m.IsShadowProxy) f |= 1UL << 19;
        if (m.IsTerrainRock) f |= 1UL << 20;
        if (m.IsPropRock) f |= 1UL << 21;
        if (m.SuppressRvtGrass) f |= 1UL << 22;
        if (m.HasTopSnow) f |= 1UL << 23;
        if (m.IsBiomeGrass) f |= 1UL << 24;
        if (m.IsMossyCover) f |= 1UL << 25;
        if (m.IsWaterSurface) f |= 1UL << 26;
        if (m.IsPlanarReflective) f |= 1UL << 27;
        if (m.IsArchWindowGlass) f |= 1UL << 28;
        if (m.TintAllLayers) f |= 1UL << 29;
        if (m.IsMatteNaturalSurface) f |= 1UL << 30;
        if (m.AcceptsCustomPrimitiveColor) f |= 1UL << 31;
        if (m.ExplicitlyUsesPrimitiveData) f |= 1UL << 32;
        if (m.HasExplicitMaterialLeafColor) f |= 1UL << 33;
        if (m.IsOpaqueBarkOrTrunk) f |= 1UL << 34;
        if (m.IsPreColoredFoliage) f |= 1UL << 35;
        if (m.HasSfxTint) f |= 1UL << 36;
        if (m.ImpostorBaseColorIsSrgb) f |= 1UL << 37;
        return f;
    }

    internal static void UnpackMaterialFlags(RenderMaterial m, ulong f)
    {
        m.DisableSkinShader = (f & (1UL << 0)) != 0;
        m.IsCompanionFurShell = (f & (1UL << 1)) != 0;
        m.SwizzleRoughnessToGreen = (f & (1UL << 2)) != 0;
        m.HasRealSpecularMap = (f & (1UL << 3)) != 0;
        m.IsVehicleLightMask = (f & (1UL << 4)) != 0;
        m.IsTwoSided = (f & (1UL << 5)) != 0;
        m.UseLayers = (f & (1UL << 6)) != 0;
        m.IsMasked = (f & (1UL << 7)) != 0;
        m.IsTranslucent = (f & (1UL << 8)) != 0;
        m.IsAdditive = (f & (1UL << 9)) != 0;
        m.IsModulate = (f & (1UL << 10)) != 0;
        m.IsHlodFlatten = (f & (1UL << 11)) != 0;
        m.IsVolumetricOverlay = (f & (1UL << 12)) != 0;
        m.IsSplineRoad = (f & (1UL << 13)) != 0;
        m.CanUseTreeWpo = (f & (1UL << 14)) != 0;
        m.IsVfxMaterial = (f & (1UL << 15)) != 0;
        m.IsTwoSidedFoliage = (f & (1UL << 16)) != 0;
        m.IsUnlit = (f & (1UL << 17)) != 0;
        m.IsImpostor = (f & (1UL << 18)) != 0;
        m.IsShadowProxy = (f & (1UL << 19)) != 0;
        m.IsTerrainRock = (f & (1UL << 20)) != 0;
        m.IsPropRock = (f & (1UL << 21)) != 0;
        m.SuppressRvtGrass = (f & (1UL << 22)) != 0;
        m.HasTopSnow = (f & (1UL << 23)) != 0;
        m.IsBiomeGrass = (f & (1UL << 24)) != 0;
        m.IsMossyCover = (f & (1UL << 25)) != 0;
        m.IsWaterSurface = (f & (1UL << 26)) != 0;
        m.IsPlanarReflective = (f & (1UL << 27)) != 0;
        m.IsArchWindowGlass = (f & (1UL << 28)) != 0;
        m.TintAllLayers = (f & (1UL << 29)) != 0;
        m.IsMatteNaturalSurface = (f & (1UL << 30)) != 0;
        m.AcceptsCustomPrimitiveColor = (f & (1UL << 31)) != 0;
        m.ExplicitlyUsesPrimitiveData = (f & (1UL << 32)) != 0;
        m.HasExplicitMaterialLeafColor = (f & (1UL << 33)) != 0;
        m.IsOpaqueBarkOrTrunk = (f & (1UL << 34)) != 0;
        m.IsPreColoredFoliage = (f & (1UL << 35)) != 0;
        m.HasSfxTint = (f & (1UL << 36)) != 0;
        m.ImpostorBaseColorIsSrgb = (f & (1UL << 37)) != 0;
    }

    private static void WriteExactMatrix(BinaryWriter bw, in Matrix4 m)
    {
        bw.Write(m.M11); bw.Write(m.M12); bw.Write(m.M13); bw.Write(m.M14);
        bw.Write(m.M21); bw.Write(m.M22); bw.Write(m.M23); bw.Write(m.M24);
        bw.Write(m.M31); bw.Write(m.M32); bw.Write(m.M33); bw.Write(m.M34);
        bw.Write(m.M41); bw.Write(m.M42); bw.Write(m.M43); bw.Write(m.M44);
    }

    private static Matrix4 ReadExactMatrix(BinaryReader br) => new(
        br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
        br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
        br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
        br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

    private static bool IsParentTransformIdentity(MeshComponent mc, Actor previewRoot)
    {
        var cur = mc.Actor?.Parent;
        while (cur is not null && !ReferenceEquals(cur, previewRoot))
        {
            if (cur.RootComponent is { } pr)
            {
                if (pr.ExactMatrixOverride.HasValue) return false;
                if (pr.Transform.Position != Vector3.Zero
                    || pr.Transform.Rotation != Quaternion.Identity
                    || pr.Transform.Scale != Vector3.One)
                    return false;
            }
            cur = cur.Parent;
        }
        return true;
    }

    private static void ExtractWorldTransformOrExact(
        in Matrix4 wm,
        bool forceExact,
        out Vector3 pos,
        out Quaternion rot,
        out Vector3 scale,
        out bool useExact,
        out bool isMirrored)
    {
        var r0 = wm.Row0.Xyz;
        var r1 = wm.Row1.Xyz;
        var r2 = wm.Row2.Xyz;
        pos = wm.Row3.Xyz;

        var sx = r0.Length;
        var sy = r1.Length;
        var sz = r2.Length;
        var det = Vector3.Dot(r0, Vector3.Cross(r1, r2));
        isMirrored = det < 0f;
        if (isMirrored) sx = -sx;

        scale = new Vector3(sx, sy, sz);
        useExact = forceExact;

        if (MathF.Abs(sx) > 1e-6f && MathF.Abs(sy) > 1e-6f && MathF.Abs(sz) > 1e-6f)
        {
            var n0 = r0 / sx;
            var n1 = r1 / sy;
            var n2 = r2 / sz;
            if (!useExact)
            {
                if (MathF.Abs(Vector3.Dot(n0, n1)) > 1e-3f
                    || MathF.Abs(Vector3.Dot(n1, n2)) > 1e-3f
                    || MathF.Abs(Vector3.Dot(n0, n2)) > 1e-3f)
                {
                    useExact = true;
                }
            }
            rot = Quaternion.FromMatrix(Matrix3.Transpose(new Matrix3(n0, n1, n2)));
            rot.Normalize();
        }
        else
        {
            rot = Quaternion.Identity;
            useExact = true;
        }
    }

    internal static void WriteTransform(BinaryWriter bw, in Vector3 pos, in Quaternion rot, in Vector3 scale)
    {
        bw.Write(pos.X); bw.Write(pos.Y); bw.Write(pos.Z);
        bw.Write(rot.X); bw.Write(rot.Y); bw.Write(rot.Z); bw.Write(rot.W);
        bw.Write(scale.X); bw.Write(scale.Y); bw.Write(scale.Z);
    }

    internal static Transform ReadTransform(BinaryReader br) => new()
    {
        Position = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()),
        Rotation = new Quaternion(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle()),
        Scale = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle())
    };

    internal static void WriteBox(BinaryWriter bw, FBox b)
    {
        bw.Write(b.Min.X); bw.Write(b.Min.Y); bw.Write(b.Min.Z);
        bw.Write(b.Max.X); bw.Write(b.Max.Y); bw.Write(b.Max.Z);
    }

    internal static FBox ReadBox(BinaryReader br) => new(
        new FVector(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()),
        new FVector(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()));

    internal static void WriteVec3(BinaryWriter bw, Vector3 v) { bw.Write(v.X); bw.Write(v.Y); bw.Write(v.Z); }
    internal static Vector3 ReadVec3(BinaryReader br) => new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
    internal static void WriteVec4(BinaryWriter bw, Vector4 v) { bw.Write(v.X); bw.Write(v.Y); bw.Write(v.Z); bw.Write(v.W); }
    internal static Vector4 ReadVec4(BinaryReader br) => new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

    internal static void WriteMaterialRecord(BinaryWriter bw, RenderMaterial m, ReadOnlySpan<int> tIds, StringTableBuilder strings)
    {
        for (var k = 0; k < 16; k++) bw.Write(tIds[k]);
        bw.Write(strings.Intern(m.SourceName));
        bw.Write(strings.Intern(m.BaseMaterialName));
        bw.Write(strings.Intern(m.DiffuseTexName));
        bw.Write(strings.Intern(m.NormalTexName));
        bw.Write(strings.Intern(m.SpecularTexName));
        bw.Write(strings.Intern(m.MaterialMaskTexName));
        bw.Write(PackMaterialFlags(m));
        WriteVec4(bw, m.SkinColor);
        WriteVec3(bw, m.EmissiveColor);
        WriteVec3(bw, m.BaseColorTint);
        WriteVec3(bw, m.ImpostorPivotOffset);
        bw.Write(m.FurShellMaxLength);
        bw.Write(m.RoughnessMin);
        bw.Write(m.RoughnessMax);
        bw.Write(m.ScalarMetallic);
        bw.Write(m.ScalarRoughness);
        bw.Write(m.ClearCoatWeight);
        bw.Write(m.ClearCoatRoughness);
        bw.Write(m.SnowAmount);
        bw.Write(m.ImpostorFramesXY);
        bw.Write(m.ImpostorMeshSize);
        bw.Write(m.AlphaCutoff);
        bw.Write(m.OpacityMaskChannel);
        bw.Write(m.OpacityMaskLayerMask);
        bw.Write(m.SfxLayer2MaskChannel);
        bw.Write(m.SfxEmissiveChannel);
        bw.Write(m.SpecularMaskLayout);
        bw.Write(m.ShadingModelId);
        bw.Write(m.MaxLayer);
        bw.Write(m.DirtPathEndMode);
    }

    internal static RenderMaterial ReadMaterialRecord(BinaryReader br, string[] strings, Func<int, Texture2D?> resolveTex)
    {
        var mat = new RenderMaterial();
        for (var k = 0; k < 4; k++) mat.Diffuse[k] = resolveTex(br.ReadInt32()) ?? RenderMaterial.DefaultDiffuse.Value;
        for (var k = 0; k < 4; k++) mat.Normals[k] = resolveTex(br.ReadInt32()) ?? RenderMaterial.DefaultNormal.Value;
        for (var k = 0; k < 4; k++) mat.SpecularMasks[k] = resolveTex(br.ReadInt32()) ?? RenderMaterial.DefaultSpecular.Value;
        mat.OpacityMask = resolveTex(br.ReadInt32());
        mat.Emissive = resolveTex(br.ReadInt32());
        mat.MaterialMask = resolveTex(br.ReadInt32());
        mat.FurShellMap = resolveTex(br.ReadInt32());
        mat.SourceName = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        mat.BaseMaterialName = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        mat.DiffuseTexName = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        mat.NormalTexName = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        mat.SpecularTexName = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        mat.MaterialMaskTexName = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        UnpackMaterialFlags(mat, br.ReadUInt64());
        mat.SkinColor = ReadVec4(br);
        mat.EmissiveColor = ReadVec3(br);
        mat.BaseColorTint = ReadVec3(br);
        mat.ImpostorPivotOffset = ReadVec3(br);
        mat.FurShellMaxLength = br.ReadSingle();
        mat.RoughnessMin = br.ReadSingle();
        mat.RoughnessMax = br.ReadSingle();
        mat.ScalarMetallic = br.ReadSingle();
        mat.ScalarRoughness = br.ReadSingle();
        mat.ClearCoatWeight = br.ReadSingle();
        mat.ClearCoatRoughness = br.ReadSingle();
        mat.SnowAmount = br.ReadSingle();
        mat.ImpostorFramesXY = br.ReadSingle();
        mat.ImpostorMeshSize = br.ReadSingle();
        mat.AlphaCutoff = br.ReadSingle();
        mat.OpacityMaskChannel = br.ReadInt32();
        mat.OpacityMaskLayerMask = br.ReadInt32();
        mat.SfxLayer2MaskChannel = br.ReadInt32();
        mat.SfxEmissiveChannel = br.ReadInt32();
        mat.SpecularMaskLayout = br.ReadInt32();
        mat.ShadingModelId = br.ReadInt32();
        mat.MaxLayer = br.ReadInt32();
        mat.DirtPathEndMode = br.ReadInt32();
        return mat;
    }

    internal static void WriteTextureSnapshot(BinaryWriter bw, in Texture2D.SnapshotTextureData snap, int assetStrId, int dbgStrId)
    {
        bw.Write(snap.Width);
        bw.Write(snap.Height);
        bw.Write((int)snap.InternalFormat);
        bw.Write((int)snap.Format);
        bw.Write((int)snap.PixelType);
        byte tFlags = 0;
        if (snap.IsCompressed) tFlags |= 1;
        if (snap.IsSrgb) tFlags |= 2;
        if (snap.IsNonDiffuse) tFlags |= 4;
        bw.Write(tFlags);
        bw.Write(assetStrId);
        bw.Write(dbgStrId);

        if (snap.IsCompressed && snap.CompressedMips is { Length: > 0 } mips)
        {
            bw.Write(mips.Length);
            for (var i = 0; i < mips.Length; i++)
            {
                bw.Write(mips[i].Width);
                bw.Write(mips[i].Height);
                bw.Write(mips[i].Data.Length);
                bw.Write(mips[i].Data);
            }
        }
        else
        {
            var raw = snap.RawPixels ?? [];
            bw.Write(raw.Length);
            bw.Write(raw);
        }
    }

    internal static Texture2D.SnapshotTextureData ReadTextureSnapshot(BinaryReader br, string[] strings)
    {
        var w = br.ReadInt32();
        var h = br.ReadInt32();
        var internalFmt = (InternalFormat)br.ReadInt32();
        var fmt = (PixelFormat)br.ReadInt32();
        var pxType = (PixelType)br.ReadInt32();
        var tFlags = br.ReadByte();
        var isComp = (tFlags & 1) != 0;
        var isSrgb = (tFlags & 2) != 0;
        var isNonDiff = (tFlags & 4) != 0;
        var assetPath = GetStr(strings, br.ReadInt32()) ?? string.Empty;
        var dbgName = GetStr(strings, br.ReadInt32()) ?? string.Empty;

        if (isComp)
        {
            var mipCount = br.ReadInt32();
            var mips = new Texture2D.CompressedMip[mipCount];
            for (var i = 0; i < mipCount; i++)
            {
                var mw = br.ReadInt32();
                var mh = br.ReadInt32();
                var len = br.ReadInt32();
                var data = br.ReadBytes(len);
                mips[i] = new Texture2D.CompressedMip(mw, mh, data);
            }
            return new Texture2D.SnapshotTextureData(w, h, internalFmt, fmt, pxType, true, isSrgb, isNonDiff, assetPath, dbgName, mips, null);
        }

        var rawLen = br.ReadInt32();
        var raw = br.ReadBytes(rawLen);
        return new Texture2D.SnapshotTextureData(w, h, internalFmt, fmt, pxType, false, isSrgb, isNonDiff, assetPath, dbgName, null, raw);
    }

    /// <summary>
    /// Saves the currently loaded OpenGL scene into a standalone .fpmap snapshot.
    /// Must be invoked on the active OpenGL thread!
    /// </summary>
    public static FpmapWriteStats SaveScene(
        Actor previewRoot,
        Actor? terrainRoot,
        HashSet<Actor>? excludeRoots,
        FpmapSaveOptions options,
        Action<string, int, int>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var strings = new StringTableBuilder();
        var geomIds = new Dictionary<SharedStaticMeshGeometry, int>(ReferenceEqualityComparer.Instance);
        var geomList = new List<SharedStaticMeshGeometry>(8192);
        var matIds = new Dictionary<RenderMaterial, int>(ReferenceEqualityComparer.Instance);
        var matList = new List<RenderMaterial>(4096);
        var texIds = new Dictionary<Texture2D, int>(ReferenceEqualityComparer.Instance);
        var texList = new List<Texture2D>(4096);

        var instances = new List<CapturedInstance>(65536);
        var terrainTiles = new List<(StaticMeshRenderer Smr, MeshComponent Comp)>(256);
        var waterBodies = new List<(WaterRenderer Wr, MeshComponent Comp)>(128);
        var seenWaterRefs = new HashSet<WaterRenderer>(ReferenceEqualityComparer.Instance);

        progress?.Invoke("Collecting scene objects...", 5, 100);

        void Collect(Actor node, bool inTerrainSubtree)
        {
            if (excludeRoots is not null && excludeRoots.Contains(node)) return;
            var isTerHere = inTerrainSubtree || (terrainRoot is not null && ReferenceEquals(node, terrainRoot));
            var aName = node.Name ?? string.Empty;

            for (var ci = 0; ci < node.Components.Count; ci++)
            {
                if (node.Components[ci] is not MeshComponent mc) continue;
                if (mc.Renderer is StaticMeshRenderer smr)
                {
                    if (smr.IsLandscape)
                    {
                        if (options.IncludeTerrain)
                            terrainTiles.Add((smr, mc));
                        continue;
                    }
                    if (isTerHere || smr.SharedGeometry is null || smr.SharedGeometry.IndexCount <= 0)
                        continue;

                    var gid = RegisterGeometry(smr.SharedGeometry, geomIds, geomList);
                    if (gid < 0) continue;

                    var mats = smr.Materials;
                    var mIds = new int[mats.Length];
                    for (var mi = 0; mi < mats.Length; mi++)
                        mIds[mi] = RegisterMaterial(mats[mi], matIds, matList);

                    // Compute exact transform preserving full parent rotation, nested non-uniform scale, shear, and mirrored det < 0!
                    var wm = mc.WorldMatrix;
                    var isRootIdentity = !mc.ExactMatrixOverride.HasValue && IsParentTransformIdentity(mc, previewRoot);
                    Vector3 pos;
                    Quaternion rot;
                    Vector3 scale;
                    bool useExact;
                    if (isRootIdentity)
                    {
                        pos = mc.Transform.Position;
                        rot = mc.Transform.Rotation;
                        scale = mc.Transform.Scale;
                        useExact = false;
                    }
                    else
                    {
                        ExtractWorldTransformOrExact(wm, forceExact: true, out pos, out rot, out scale, out useExact, out _);
                    }

                    byte iFlags = 0;
                    if (mc.HasExplicitHlodGrid) iFlags |= 1;
                    if (mc.IsImpostorOnly) iFlags |= 2;
                    if (mc.NeverDistanceCull) iFlags |= 4;
                    if (smr.IsGroundFoliage) iFlags |= 8;
                    if (smr.IsShadowProxyMesh) iFlags |= 16;
                    if (useExact) iFlags |= 32;

                    ComputeWorldAabb(smr.BoundingBox, wm, out var wMin, out var wMax);
                    instances.Add(new CapturedInstance
                    {
                        GeomId = gid,
                        MatIds = mIds,
                        ActorNameId = strings.Intern(aName),
                        Position = pos,
                        Rotation = rot,
                        Scale = scale,
                        HlodLevel = mc.HlodLevel,
                        HlodGridX = mc.HlodGridX,
                        HlodGridZ = mc.HlodGridZ,
                        HlodGridSizeMeters = mc.HlodGridSizeMeters,
                        HlodGridLayer = mc.HlodGridLayer,
                        Flags = iFlags,
                        ExactMatrix = wm,
                        WorldMin = wMin,
                        WorldMax = wMax,
                        TriCount = smr.SharedGeometry.IndexCount / 3L
                    });
                }
                else if (mc.Renderer is WaterRenderer wr && options.IncludeWater && seenWaterRefs.Add(wr))
                {
                    waterBodies.Add((wr, mc));
                }
            }

            for (var i = 0; i < node.Children.Count; i++)
                Collect(node.Children[i], isTerHere);
        }

        Collect(previewRoot, false);
        if (terrainRoot is not null && !IsActorInside(terrainRoot, previewRoot) && (options.IncludeTerrain || options.IncludeWater))
        {
            void CollectTerrain(Actor node)
            {
                for (var ci = 0; ci < node.Components.Count; ci++)
                {
                    if (node.Components[ci] is not MeshComponent mc) continue;
                    if (mc.Renderer is StaticMeshRenderer { IsLandscape: true } smr && options.IncludeTerrain)
                        terrainTiles.Add((smr, mc));
                    else if (mc.Renderer is WaterRenderer wr && options.IncludeWater && seenWaterRefs.Add(wr))
                        waterBodies.Add((wr, mc));
                }
                for (var i = 0; i < node.Children.Count; i++)
                    CollectTerrain(node.Children[i]);
            }
            CollectTerrain(terrainRoot);
        }

        static bool IsActorInside(Actor target, Actor root)
        {
            if (ReferenceEquals(target, root)) return true;
            for (var p = target.Parent; p is not null; p = p.Parent)
                if (ReferenceEquals(p, root)) return true;
            return false;
        }

        // Register all materials & textures referenced by terrain tiles too
        for (var i = 0; i < terrainTiles.Count; i++)
        {
            var mats = terrainTiles[i].Smr.Materials;
            for (var mi = 0; mi < mats.Length; mi++)
                RegisterMaterial(mats[mi], matIds, matList);
        }

        // Pre-intern material strings & register textures
        var matTexIds = new int[matList.Count][];
        for (var mi = 0; mi < matList.Count; mi++)
        {
            var m = matList[mi];
            var ids = new int[16];
            for (var k = 0; k < 4; k++) ids[k] = RegisterTexture(m.Diffuse[k], texIds, texList, options.IncludeTextures);
            for (var k = 0; k < 4; k++) ids[4 + k] = RegisterTexture(m.Normals[k], texIds, texList, options.IncludeTextures);
            for (var k = 0; k < 4; k++) ids[8 + k] = RegisterTexture(m.SpecularMasks[k], texIds, texList, options.IncludeTextures);
            ids[12] = RegisterTexture(m.OpacityMask, texIds, texList, options.IncludeTextures);
            ids[13] = RegisterTexture(m.Emissive, texIds, texList, options.IncludeTextures);
            ids[14] = RegisterTexture(m.MaterialMask, texIds, texList, options.IncludeTextures);
            ids[15] = RegisterTexture(m.FurShellMap, texIds, texList, options.IncludeTextures);
            matTexIds[mi] = ids;

            strings.Intern(m.SourceName);
            strings.Intern(m.BaseMaterialName);
            strings.Intern(m.DiffuseTexName);
            strings.Intern(m.NormalTexName);
            strings.Intern(m.SpecularTexName);
            strings.Intern(m.MaterialMaskTexName);
        }

        // Register global terrain/water/grass/MP textures
        var globalTexIds = new int[13];
        Texture2D?[] globalTexRefs =
        [
            Scene.ActiveRvtTexture,
            Scene.ActiveFarmColorProjTexture,
            Scene.ActiveFarmFieldGuideTexture,
            Scene.ActiveFarmWheatTexture,
            Scene.ActiveFarmCropDetailTexture,
            Scene.ActiveFarmWheatNormalTexture,
            Scene.ActiveWaterNormalTexture,
            Scene.ActiveWaterFoamTexture,
            Scene.ActiveGrassDetailTexture,
            Scene.ActiveMpGrassTexture,
            Scene.ActiveMpSandTexture,
            Scene.ActiveMpRockTexture,
            Scene.ActiveMpSnowTexture
        ];
        for (var i = 0; i < globalTexRefs.Length; i++)
            globalTexIds[i] = RegisterTexture(globalTexRefs[i], texIds, texList, options.IncludeTextures);

        // Intern all geometry default material paths
        for (var gi = 0; gi < geomList.Count; gi++)
        {
            var dp = geomList[gi].DefaultMaterialPaths;
            for (var k = 0; k < dp.Length; k++)
                strings.Intern(dp[k]);
        }

        ct.ThrowIfCancellationRequested();

        // Group instances into seekable grid cells
        var cellBuckets = new Dictionary<(int Hlod, int GX, int GZ, float SizeM), List<CapturedInstance>>();
        var worldMin = new Vector3(float.MaxValue);
        var worldMax = new Vector3(float.MinValue);
        long totalTris = 0;

        var defaultCellSizeM = options.MinGridDistance > 0 ? options.MinGridDistance * 0.01f : 128f;
        for (var i = 0; i < instances.Count; i++)
        {
            var inst = instances[i];
            totalTris += inst.TriCount;
            worldMin = Vector3.ComponentMin(worldMin, inst.WorldMin);
            worldMax = Vector3.ComponentMax(worldMax, inst.WorldMax);
            var key = ComputeCellKey(inst, defaultCellSizeM);
            if (!cellBuckets.TryGetValue(key, out var list))
            {
                list = [];
                cellBuckets[key] = list;
            }
            list.Add(inst);
        }
        if (instances.Count == 0 && terrainTiles.Count == 0)
        {
            worldMin = Vector3.Zero;
            worldMax = Vector3.Zero;
        }

        using var writer = new FpmapWriter(options.OutputPath, options.CompressionLevel);
        var flags = EFpmapFlags.None;
        if (options.IncludeTextures && texList.Count > 0) flags |= EFpmapFlags.HasTextures;
        if (options.IncludeTerrain && terrainTiles.Count > 0) flags |= EFpmapFlags.HasTerrain;
        if (options.IncludeWater && waterBodies.Count > 0) flags |= EFpmapFlags.HasWater;
        if (options.MinimapBytes is { Length: > 0 }) flags |= EFpmapFlags.HasMinimap;
        if (Scene.ActiveAtmosphere is not null) flags |= EFpmapFlags.HasEnvironment;
        if (options.IncludeTextures && Scene.ActiveColorGradingLut is not null) flags |= EFpmapFlags.HasLut;
        if (options.IsLobby) flags |= EFpmapFlags.IsLobby;
        flags |= EFpmapFlags.HasTerrainGlobals;
        writer.Flags = flags;

        // 0. Lobby metadata (for .flobby archives)
        if (options.IsLobby && options.LobbyMeta is not null)
            writer.WriteSectionBytes(EFpmapSection.LobbyMeta, 0, JsonSerializer.SerializeToUtf8Bytes(options.LobbyMeta, EnvJsonOptions), tryCompress: true);

        // 1. Minimap
        if (options.MinimapBytes is { Length: > 0 })
            writer.WriteSectionBytes(EFpmapSection.Minimap, 0, options.MinimapBytes, tryCompress: false);

        // 2. Environment (Atmosphere + SceneEnvironment JSON)
        var envPayload = new SnapshotEnvironmentDto
        {
            Atmosphere = Scene.ActiveAtmosphere,
            SceneEnv = Scene.ActiveSceneEnvironment,
            LutStrength = Scene.ActiveLutStrength
        };
        writer.WriteSectionBytes(EFpmapSection.Environment, 0, JsonSerializer.SerializeToUtf8Bytes(envPayload, EnvJsonOptions));

        // 3. LUT (if present)
        if (options.IncludeTextures && Scene.ActiveColorGradingLut is { TextureHandle: > 0 } lutTex
            && lutTex.TryCaptureForSnapshot(out var lutSnap))
        {
            using var ms = new MemoryStream(64 * 1024);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            WriteTextureSnapshot(bw, lutSnap, -1, -1);
            bw.Flush();
            writer.WriteSectionBytes(EFpmapSection.Lut, 0, ms.ToArray(), tryCompress: true);
        }

        // 3b. EnvPanorama HDR texture (keeps ambient reflections & shadow brightness identical offline!)
        if (options.IncludeTextures && Scene.ActiveEnvPanoramaHandle > 0)
        {
            unsafe
            {
                GL.BindTexture(TextureTarget.Texture2d, Scene.ActiveEnvPanoramaHandle);
                Span<int> tmp = stackalloc int[1];
                GL.GetTexLevelParameteri(TextureTarget.Texture2d, 0, GetTextureParameter.TextureWidth, tmp);
                var pw = tmp[0];
                GL.GetTexLevelParameteri(TextureTarget.Texture2d, 0, GetTextureParameter.TextureHeight, tmp);
                var ph = tmp[0];
                if (pw >= 8 && ph >= 4 && pw <= 4096 && ph <= 2048)
                {
                    var halfBytes = new byte[pw * ph * 4 * sizeof(ushort)];
                    fixed (byte* ptr = halfBytes)
                        GL.GetTexImage(TextureTarget.Texture2d, 0, PixelFormat.Rgba, PixelType.HalfFloat, ptr);
                    using var ms = new MemoryStream(halfBytes.Length + 16);
                    using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
                    bw.Write(pw);
                    bw.Write(ph);
                    bw.Write(Scene.ActiveEnvPanoramaIntensity);
                    bw.Write(halfBytes.Length);
                    bw.Write(halfBytes);
                    bw.Flush();
                    writer.WriteSectionBytes(EFpmapSection.EnvPanorama, 0, ms.ToArray(), tryCompress: true);
                }
            }
        }

        // 4. String Table
        writer.WriteSectionBytes(EFpmapSection.StringTable, 0, strings.ToBytes(), tryCompress: true);

        // 5. Geometries (chunked ~16 MB raw blocks to keep peak RAM flat!)
        progress?.Invoke($"Saving {geomList.Count:N0} unique geometries...", 18, 100);
        var geomChunkIdx = 0;
        using (var ms = new MemoryStream(GeomChunkTargetBytes + 1024 * 1024))
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            var chunkCount = 0;
            var countPos = 0L;
            bw.Write(0); // placeholder entry count in chunk

            void FlushGeomChunk()
            {
                if (chunkCount == 0) return;
                bw.Flush();
                var curPos = ms.Position;
                ms.Position = countPos;
                bw.Write(chunkCount);
                ms.Position = curPos;
                bw.Flush();
                writer.WriteSection(EFpmapSection.Geometries, geomChunkIdx++, ms.GetBuffer().AsSpan(0, (int)curPos), tryCompress: true);
                ms.SetLength(0);
                ms.Position = 0;
                bw.Write(0);
                chunkCount = 0;
            }

            for (var gi = 0; gi < geomList.Count; gi++)
            {
                if ((gi & 63) == 0) ct.ThrowIfCancellationRequested();
                var g = geomList[gi];
                if (!g.TryReadBackGeometry(out var verts, out var inds))
                    continue;

                bw.Write(gi);
                WriteBox(bw, g.BoundingBox);
                bw.Write(g.VertexCount);
                bw.Write(inds.Length);
                bw.Write(g.MidLodGeometry is not null && geomIds.TryGetValue(g.MidLodGeometry, out var midId) ? midId : -1);
                bw.Write(g.FarLodGeometry is not null && geomIds.TryGetValue(g.FarLodGeometry, out var farId) ? farId : -1);
                bw.Write(g.ImpostorLodGeometry is not null && geomIds.TryGetValue(g.ImpostorLodGeometry, out var impId) ? impId : -1);

                bw.Write(g.Sections.Count);
                for (var si = 0; si < g.Sections.Count; si++)
                {
                    var sec = g.Sections[si];
                    bw.Write(sec.MaterialIndex);
                    bw.Write(sec.FaceCount);
                    bw.Write(sec.FirstFaceIndex);
                }

                bw.Write(g.DefaultMaterialPaths.Length);
                for (var pi = 0; pi < g.DefaultMaterialPaths.Length; pi++)
                    bw.Write(strings.Intern(g.DefaultMaterialPaths[pi]));

                var vBytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(verts.AsSpan());
                bw.Write(vBytes);

                var useU16 = g.VertexCount <= ushort.MaxValue;
                bw.Write(useU16);
                if (useU16)
                {
                    for (var ii = 0; ii < inds.Length; ii++)
                        bw.Write((ushort)inds[ii]);
                }
                else
                {
                    var iBytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(inds.AsSpan());
                    bw.Write(iBytes);
                }

                var hasRvt = g.RvtSurfacePositions is { Length: > 0 } && g.RvtSurfaceIndices is { Length: > 0 };
                bw.Write(hasRvt);
                if (hasRvt)
                {
                    var rp = g.RvtSurfacePositions!;
                    var ri = g.RvtSurfaceIndices!;
                    bw.Write(rp.Length);
                    for (var k = 0; k < rp.Length; k++) WriteVec3(bw, rp[k]);
                    bw.Write(ri.Length);
                    bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ri.AsSpan()));
                }

                chunkCount++;
                if (ms.Position >= GeomChunkTargetBytes)
                    FlushGeomChunk();
                if ((gi & 511) == 0)
                    progress?.Invoke($"Saving geometries ({gi:N0} / {geomList.Count:N0})...", 18 + (int)(gi * 20L / Math.Max(1, geomList.Count)), 100);
            }
            FlushGeomChunk();
        }

        // 6. Materials
        progress?.Invoke($"Saving {matList.Count:N0} materials...", 40, 100);
        using (var ms = new MemoryStream(matList.Count * 160 + 16))
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(matList.Count);
            for (var mi = 0; mi < matList.Count; mi++)
            {
                WriteMaterialRecord(bw, matList[mi], matTexIds[mi], strings);
            }
            bw.Flush();
            writer.WriteSection(EFpmapSection.Materials, 0, ms.GetBuffer().AsSpan(0, (int)ms.Position), tryCompress: true);
        }

        // 7. Textures (chunked ~10 MB raw blocks directly from GPU — zero re-decode & low RAM!)
        var savedTexCount = 0;
        if (options.IncludeTextures && texList.Count > 0)
        {
            progress?.Invoke($"Saving {texList.Count:N0} GPU textures...", 45, 100);
            var texChunkIdx = 0;
            using var ms = new MemoryStream(TexChunkTargetBytes + 2 * 1024 * 1024);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            var chunkCount = 0;
            bw.Write(0);

            void FlushTexChunk()
            {
                if (chunkCount == 0) return;
                bw.Flush();
                var curPos = ms.Position;
                ms.Position = 0;
                bw.Write(chunkCount);
                ms.Position = curPos;
                bw.Flush();
                writer.WriteSection(EFpmapSection.Textures, texChunkIdx++, ms.GetBuffer().AsSpan(0, (int)curPos), tryCompress: true);
                ms.SetLength(0);
                ms.Position = 0;
                bw.Write(0);
                chunkCount = 0;
            }

            for (var ti = 0; ti < texList.Count; ti++)
            {
                if ((ti & 15) == 0) ct.ThrowIfCancellationRequested();
                var tex = texList[ti];
                if (!tex.TryCaptureForSnapshot(out var snap))
                    continue;
                bw.Write(ti);
                WriteTextureSnapshot(bw, snap, strings.Intern(snap.AssetPath), strings.Intern(snap.DebugName));
                savedTexCount++;
                chunkCount++;
                if (ms.Position >= TexChunkTargetBytes)
                    FlushTexChunk();
                if ((ti & 63) == 0)
                    progress?.Invoke($"Saving textures ({ti:N0} / {texList.Count:N0})...", 45 + (int)(ti * 32L / Math.Max(1, texList.Count)), 100);
            }
            FlushTexChunk();
        }

        // 8. Terrain globals
        using (var ms = new MemoryStream(512))
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            for (var i = 0; i < globalTexIds.Length; i++) bw.Write(globalTexIds[i]);
            WriteVec4(bw, Scene.ActiveRvtParams);
            bw.Write(Scene.ActiveRvtRotateGrid);
            bw.Write(Scene.ActiveIsDelilahMap);
            WriteVec4(bw, Scene.ActiveBiomeMaskBounds);
            bw.Write(Scene.ActiveBiomeMaskUvScale);
            bw.Write(Scene.ActiveBiomeMaskMode);
            bw.Write(Scene.ActiveHasBiomeColorMap);
            WriteVec4(bw, Scene.ActiveFarmColorProjBounds);
            WriteVec4(bw, Scene.ActiveFarmFieldGuideBounds);
            WriteVec4(bw, Scene.ActiveTerrainBiomeFlags);
            WriteVec3(bw, Scene.ActiveTerrainGrassColor);
            WriteVec3(bw, Scene.ActiveTerrainGravelColor);
            WriteVec3(bw, Scene.ActiveTerrainSandColor);
            WriteVec3(bw, Scene.ActiveTerrainMudColor);
            WriteVec3(bw, Scene.ActiveTerrainAsphaltColor);
            WriteVec3(bw, Scene.ActiveTerrainSlurpGrassColor);
            WriteVec3(bw, Scene.ActiveTerrainSlurpGlowColor);
            WriteVec3(bw, Scene.ActiveTerrainFarmlandColor);
            WriteVec3(bw, Scene.ActiveTerrainBlueBellColor);
            WriteVec3(bw, Scene.ActiveTerrainSnowColor);
            WriteVec3(bw, Scene.ActiveTerrainBiomeAColor);
            WriteVec3(bw, Scene.ActiveTerrainBiomeBColor);
            WriteVec3(bw, Scene.ActiveTerrainBiomeCColor);
            WriteVec3(bw, Scene.ActiveTerrainAutumnColor);
            WriteVec3(bw, Scene.ActiveTerrainCoastalColor);
            WriteVec3(bw, Scene.ActiveTerrainBorealColor);
            WriteVec3(bw, Scene.ActiveTerrainYellowColor);
            WriteVec3(bw, Scene.ActiveTerrainGravelTexAvg);
            WriteVec3(bw, Scene.ActiveTerrainSandTexAvg);
            bw.Write(Scene.ActiveHasTerrainMinimap);
            bw.Write(Scene.ActiveWaterSurfaceY);
            bw.Write(TerrainFoliageRenderer.HasGrassAlphaCutout);
            bw.Flush();
            writer.WriteSection(EFpmapSection.TerrainGlobals, 0, ms.GetBuffer().AsSpan(0, (int)ms.Position), tryCompress: true);
        }

        // 9. Terrain tiles (streamed one tile at a time!)
        var savedTerrainTiles = 0;
        if (options.IncludeTerrain && terrainTiles.Count > 0)
        {
            progress?.Invoke($"Saving {terrainTiles.Count:N0} terrain tiles...", 80, 100);
            for (var ti = 0; ti < terrainTiles.Count; ti++)
            {
                ct.ThrowIfCancellationRequested();
                var (smr, comp) = terrainTiles[ti];
                if (!smr.TryReadTerrainSnapshot(
                        out var verts, out var inds, out var lodInds,
                        out var w0, out var w1, out var w2,
                        out var wW, out var wH, out var wMinX, out var wMinZ, out var wSpanX, out var wSpanZ))
                    continue;

                using var ms = new MemoryStream(verts.Length * 4 + inds.Length * 4 + 1024);
                using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
                bw.Write(strings.Intern(comp.Actor?.Name));
                var tWm = comp.WorldMatrix;
                Vector3 tPos, tScale;
                Quaternion tRot;
                if (!comp.ExactMatrixOverride.HasValue && IsParentTransformIdentity(comp, previewRoot))
                {
                    tPos = comp.Transform.Position;
                    tRot = comp.Transform.Rotation;
                    tScale = comp.Transform.Scale;
                }
                else
                {
                    ExtractWorldTransformOrExact(tWm, forceExact: false, out tPos, out tRot, out tScale, out _, out _);
                }
                WriteTransform(bw, tPos, tRot, tScale);
                WriteBox(bw, smr.BoundingBox);
                bw.Write(smr.Materials.Length > 0 && matIds.TryGetValue(smr.Materials[0], out var tmId) ? tmId : -1);
                bw.Write(verts.Length);
                bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(verts.AsSpan()));
                bw.Write(inds.Length);
                bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(inds.AsSpan()));

                var lodCount = lodInds?.Length ?? 0;
                bw.Write(lodCount);
                for (var li = 0; li < lodCount; li++)
                {
                    var arr = lodInds![li];
                    bw.Write(arr.Length);
                    if (arr.Length > 0)
                        bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(arr.AsSpan()));
                }

                var hasW = wW >= 2 && wH >= 2 && w0 is not null && w1 is not null && w2 is not null;
                bw.Write(hasW);
                if (hasW)
                {
                    bw.Write(wW); bw.Write(wH);
                    bw.Write(wMinX); bw.Write(wMinZ); bw.Write(wSpanX); bw.Write(wSpanZ);
                    bw.Write(w0!.Length);
                    bw.Write(w0);
                    bw.Write(w1!);
                    bw.Write(w2!);
                }

                bw.Flush();
                writer.WriteSection(EFpmapSection.Terrain, savedTerrainTiles++, ms.GetBuffer().AsSpan(0, (int)ms.Position), tryCompress: true);
            }
        }

        // 10. Water bodies
        var savedWater = 0;
        if (options.IncludeWater && waterBodies.Count > 0)
        {
            progress?.Invoke($"Saving {waterBodies.Count:N0} water bodies...", 88, 100);
            using var ms = new MemoryStream(256 * 1024);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(0);
            for (var wi = 0; wi < waterBodies.Count; wi++)
            {
                var (wr, comp) = waterBodies[wi];
                if (!wr.TryReadWaterGeometry(out var wVerts, out var wInds) || wVerts.Length < 9 || wInds.Length < 3)
                    continue;
                bw.Write(strings.Intern(comp.Actor?.Name));
                var wWm = comp.WorldMatrix;
                Vector3 wPos, wScale;
                Quaternion wRot;
                if (!comp.ExactMatrixOverride.HasValue && IsParentTransformIdentity(comp, previewRoot))
                {
                    wPos = comp.Transform.Position;
                    wRot = comp.Transform.Rotation;
                    wScale = comp.Transform.Scale;
                }
                else
                {
                    ExtractWorldTransformOrExact(wWm, forceExact: false, out wPos, out wRot, out wScale, out _, out _);
                }
                WriteTransform(bw, wPos, wRot, wScale);
                WriteBox(bw, wr.BoundingBox);
                byte wf = 0;
                if (wr.IsLocalWaterBody) wf |= 1;
                if (wr.IsCookedOceanMesh) wf |= 2;
                if (wr.IsOuterHorizonRing) wf |= 4;
                if (wr.IsSlurpWater) wf |= 8;
                bw.Write(wf);
                bw.Write(wr.BaseWaterY);
                bw.Write(wr.WaterLodTier);
                bw.Write(wVerts.Length);
                bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(wVerts.AsSpan()));
                bw.Write(wInds.Length);
                bw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(wInds.AsSpan()));
                savedWater++;
            }
            bw.Flush();
            var endPos = ms.Position;
            ms.Position = 0;
            bw.Write(savedWater);
            ms.Position = endPos;
            bw.Flush();
            writer.WriteSection(EFpmapSection.Water, 0, ms.GetBuffer().AsSpan(0, (int)endPos), tryCompress: true);
        }

        // 11. Per-cell instance records (enables selective grid cell loading!)
        progress?.Invoke($"Saving {cellBuckets.Count:N0} grid cells ({instances.Count:N0} meshes)...", 92, 100);
        var manifestCells = new List<FpmapCellInfo>(cellBuckets.Count);
        var cellId = 0;
        var exactMatSaved = 0;
        foreach (var (key, list) in cellBuckets.OrderBy(kv => kv.Key.Hlod).ThenBy(kv => kv.Key.GX).ThenBy(kv => kv.Key.GZ))
        {
            ct.ThrowIfCancellationRequested();
            var cMin = new Vector3(float.MaxValue);
            var cMax = new Vector3(float.MinValue);
            long cTris = 0;

            using var ms = new MemoryStream(list.Count * 84 + 16);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                var inst = list[i];
                cTris += inst.TriCount;
                cMin = Vector3.ComponentMin(cMin, inst.WorldMin);
                cMax = Vector3.ComponentMax(cMax, inst.WorldMax);

                bw.Write(inst.GeomId);
                bw.Write(inst.ActorNameId);
                WriteTransform(bw, inst.Position, inst.Rotation, inst.Scale);
                bw.Write(inst.HlodLevel);
                bw.Write(inst.HlodGridX);
                bw.Write(inst.HlodGridZ);
                bw.Write(inst.HlodGridSizeMeters);
                bw.Write(inst.HlodGridLayer);
                bw.Write(inst.Flags);
                if ((inst.Flags & 32) != 0)
                {
                    WriteExactMatrix(bw, inst.ExactMatrix);
                    exactMatSaved++;
                }
                bw.Write((ushort)Math.Min(inst.MatIds.Length, ushort.MaxValue));
                for (var mi = 0; mi < Math.Min(inst.MatIds.Length, ushort.MaxValue); mi++)
                    bw.Write(inst.MatIds[mi]);
            }
            bw.Flush();
            writer.WriteSection(EFpmapSection.CellData, cellId, ms.GetBuffer().AsSpan(0, (int)ms.Position), tryCompress: true);

            manifestCells.Add(new FpmapCellInfo
            {
                CellId = cellId,
                Name = key.Hlod > 0 ? $"HLOD{key.Hlod}_X{key.GX}_Z{key.GZ}" : $"Cell_X{key.GX}_Z{key.GZ}",
                GridX = key.GX,
                GridZ = key.GZ,
                CellSizeM = key.SizeM,
                HlodLevel = (byte)key.Hlod,
                IsAlwaysLoaded = false,
                BoundsMin = [cMin.X, cMin.Y, cMin.Z],
                BoundsMax = [cMax.X, cMax.Y, cMax.Z],
                InstanceCount = list.Count,
                TriangleCount = cTris
            });
            cellId++;
        }

        var manifest = new FpmapManifest
        {
            Name = options.MapName,
            DisplayName = options.DisplayName,
            SourceMapPath = options.SourceMapPath,
            CreatedUtc = DateTime.UtcNow.ToString("O"),
            GameVersion = options.GameVersion,
            TextureMode = options.IncludeTextures ? options.TextureMode : "GeometryOnly",
            TextureCap = options.IncludeTextures ? options.TextureCap : 0,
            MinimapMime = options.MinimapMime,
            MinimapWidth = options.MinimapWidth,
            MinimapHeight = options.MinimapHeight,
            MinimapScale = options.MinimapScale,
            XOffset = options.XOffset,
            YOffset = options.YOffset,
            MinGridDistance = options.MinGridDistance,
            RotateGrid = options.RotateGrid,
            IsDelilahMap = Scene.ActiveIsDelilahMap,
            IsLobby = options.IsLobby,
            HasTerrainMinimap = Scene.ActiveHasTerrainMinimap,
            BaseWaterLevel = options.BaseWaterLevel,
            WorldBoundsMin = [worldMin.X, worldMin.Y, worldMin.Z],
            WorldBoundsMax = [worldMax.X, worldMax.Y, worldMax.Z],
            TotalCells = manifestCells.Count,
            TotalMeshes = instances.Count,
            TotalTriangles = totalTris,
            TotalUniqueGeometries = geomList.Count,
            TotalUniqueMaterials = matList.Count,
            TotalUniqueTextures = savedTexCount,
            TotalTerrainTiles = savedTerrainTiles,
            TotalWaterBodies = savedWater,
            Cells = manifestCells
        };

        sw.Stop();
        var stats = writer.Commit(manifest, sw.ElapsedMilliseconds);
        Log.Information("[FPMAP] Saved {Path}: {Summary} | ExactMatrices={Exact}", stats.OutputPath, stats.FormatSummary(), exactMatSaved);
        progress?.Invoke($"Saved snapshot ({stats.FinalFileBytes / (1024.0 * 1024.0):0.0} MB)", 100, 100);
        return stats;
    }

    /// <summary>
    /// Loads a standalone .fpmap snapshot straight into OpenGL with ZERO CUE4Parse/VFS access.
    /// Must be invoked on the active OpenGL thread!
    /// </summary>
    public static FpmapLoadResult LoadScene(
        FpmapLoadOptions options,
        Action<string, int, int>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var reader = new FpmapReader(options.InputPath);
        var manifest = reader.Manifest;
        var result = new FpmapLoadResult { Manifest = manifest };

        progress?.Invoke($"Opening {manifest.Name}...", 2, 100);

        // 1. String table
        var strEntry = reader.FindSingleEntry(EFpmapSection.StringTable, 0);
        var strings = strEntry.HasValue ? ReadStringTable(reader.ReadEntry(strEntry.Value)) : [];

        // 2. Environment (Atmosphere + PPV)
        var envEntry = reader.FindSingleEntry(EFpmapSection.Environment, 0);
        if (envEntry.HasValue)
        {
            var envDto = JsonSerializer.Deserialize<SnapshotEnvironmentDto>(reader.ReadEntry(envEntry.Value), EnvJsonOptions);
            if (envDto?.Atmosphere is not null)
                Scene.ActiveAtmosphere = envDto.Atmosphere;
            Scene.ActiveSceneEnvironment = envDto?.SceneEnv;
            Scene.ActiveLutStrength = envDto?.LutStrength ?? 0f;
        }

        // 2b. Lobby metadata (.flobby archives)
        if (reader.FindSingleEntry(EFpmapSection.LobbyMeta, 0) is { } lobbyMetaEntry)
        {
            var lMeta = JsonSerializer.Deserialize<FpmapLobbyMetadata>(reader.ReadEntry(lobbyMetaEntry), EnvJsonOptions);
            if (lMeta is not null)
            {
                result.LobbyMeta = lMeta;
                Scene.ActiveLobbyLights.Clear();
                foreach (var ll in lMeta.LobbyLights)
                {
                    if (ll.Position.Length == 3 && ll.Forward.Length == 3 && ll.ColorLinear.Length == 3)
                    {
                        Scene.ActiveLobbyLights.Add(new ActiveLobbyLight(
                            new Vector3(ll.Position[0], ll.Position[1], ll.Position[2]),
                            new Vector3(ll.Forward[0], ll.Forward[1], ll.Forward[2]),
                            new Vector3(ll.ColorLinear[0], ll.ColorLinear[1], ll.ColorLinear[2]),
                            ll.Intensity,
                            ll.RangeMeters,
                            ll.CosOuterCone,
                            ll.CosInnerCone,
                            ll.FalloffExp,
                            ll.IsSpot));
                    }
                }
            }
        }

        // 3. LUT
        if (options.IncludeTextures && reader.FindSingleEntry(EFpmapSection.Lut, 0) is { } lutEntry)
        {
            using var ms = new MemoryStream(reader.ReadEntry(lutEntry), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var snap = ReadTextureSnapshot(br, strings);
            var lutTex = Texture2D.CreateFromSnapshot(snap);
            lutTex.Generate();
            GL.BindTexture(TextureTarget.Texture2d, lutTex.TextureHandle);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMaxLevel, 0);
            Scene.ActiveColorGradingLut = lutTex;
        }

        // 3b. EnvPanorama HDR texture
        if (options.IncludeTextures && reader.FindSingleEntry(EFpmapSection.EnvPanorama, 0) is { } panoEntry)
        {
            using var ms = new MemoryStream(reader.ReadEntry(panoEntry), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var pw = br.ReadInt32();
            var ph = br.ReadInt32();
            var pIntensity = br.ReadSingle();
            var pLen = br.ReadInt32();
            var pBytes = br.ReadBytes(pLen);
            if (pw >= 8 && ph >= 4 && pBytes.Length == pLen)
            {
                var handle = GL.GenTexture();
                GL.BindTexture(TextureTarget.Texture2d, handle);
                unsafe
                {
                    fixed (byte* ptr = pBytes)
                        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba16f, pw, ph, 0, PixelFormat.Rgba, PixelType.HalfFloat, (IntPtr)ptr);
                }
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
                GL.GenerateMipmap(TextureTarget.Texture2d);
                Scene.ActiveEnvPanoramaHandle = handle;
                Scene.ActiveEnvPanoramaIntensity = Math.Clamp(pIntensity, 0.1f, 3.0f);
            }
        }

        // 4. Textures (uploaded directly to GPU via glCompressedTexImage2D / glTexImage2D; CPU arrays dropped immediately!)
        var loadedTextures = new Dictionary<int, Texture2D>();
        if (options.IncludeTextures)
        {
            var texEntries = reader.GetEntries(EFpmapSection.Textures);
            for (var ei = 0; ei < texEntries.Count; ei++)
            {
                ct.ThrowIfCancellationRequested();
                using var ms = new MemoryStream(reader.ReadEntry(texEntries[ei]), writable: false);
                using var br = new BinaryReader(ms, Encoding.UTF8);
                var count = br.ReadInt32();
                for (var i = 0; i < count; i++)
                {
                    var tid = br.ReadInt32();
                    var snap = ReadTextureSnapshot(br, strings);
                    var tex = Texture2D.CreateFromSnapshot(snap);
                    tex.Generate();
                    loadedTextures[tid] = tex;
                    result.LoadedTextures++;
                }
                progress?.Invoke($"Loading textures ({result.LoadedTextures:N0} / {manifest.TotalUniqueTextures:N0})...",
                    5 + (int)((ei + 1) * 35L / Math.Max(1, texEntries.Count)), 100);
            }
        }

        Texture2D? ResolveTex(int tid) => tid switch
        {
            TexSentinelNull => null,
            TexSentinelDefDiff => RenderMaterial.DefaultDiffuse.Value,
            TexSentinelDefNorm => RenderMaterial.DefaultNormal.Value,
            TexSentinelDefSpec => RenderMaterial.DefaultSpecular.Value,
            _ => loadedTextures.GetValueOrDefault(tid)
        };

        // 5. Materials
        var loadedMaterials = new List<RenderMaterial>(manifest.TotalUniqueMaterials);
        if (reader.FindSingleEntry(EFpmapSection.Materials, 0) is { } matEntry)
        {
            progress?.Invoke("Restoring materials...", 42, 100);
            using var ms = new MemoryStream(reader.ReadEntry(matEntry), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var matCount = br.ReadInt32();
            for (var mi = 0; mi < matCount; mi++)
            {
                var mat = ReadMaterialRecord(br, strings, ResolveTex);
                loadedMaterials.Add(mat);
                if (!string.IsNullOrEmpty(mat.SourceName))
                    MaterialCache.RegisterSnapshotMaterial($"fpmap:{mi}:{mat.SourceName}", mat);
            }
            result.LoadedMaterials = loadedMaterials.Count;
            BindlessTextureManager.PreRegisterMaterials(loadedMaterials);
        }

        // 6. Geometries (uploaded directly into StaticMeshMegaBuffer!)
        var loadedGeoms = new Dictionary<int, SharedStaticMeshGeometry>(manifest.TotalUniqueGeometries);
        var lodLinks = new List<(int Gid, int Mid, int Far, int Imp)>(manifest.TotalUniqueGeometries);
        var geomEntries = reader.GetEntries(EFpmapSection.Geometries);
        for (var ei = 0; ei < geomEntries.Count; ei++)
        {
            ct.ThrowIfCancellationRequested();
            using var ms = new MemoryStream(reader.ReadEntry(geomEntries[ei]), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var count = br.ReadInt32();
            for (var i = 0; i < count; i++)
            {
                var gid = br.ReadInt32();
                var box = ReadBox(br);
                var vCount = br.ReadInt32();
                var iCount = br.ReadInt32();
                var midId = br.ReadInt32();
                var farId = br.ReadInt32();
                var impId = br.ReadInt32();

                var secCount = br.ReadInt32();
                var sections = new List<Section>(secCount);
                for (var si = 0; si < secCount; si++)
                    sections.Add(new Section(br.ReadInt32(), br.ReadInt32(), br.ReadInt32()));

                var dpLen = br.ReadInt32();
                var defaultPaths = new string?[dpLen];
                for (var pi = 0; pi < dpLen; pi++)
                    defaultPaths[pi] = GetStr(strings, br.ReadInt32());

                var vBytesLen = checked(vCount * StaticMeshMegaBuffer.BytesPerVertex);
                var verts = new float[vCount * StaticMeshMegaBuffer.FloatsPerVertex];
                var rawV = br.ReadBytes(vBytesLen);
                System.Buffer.BlockCopy(rawV, 0, verts, 0, vBytesLen);

                var useU16 = br.ReadBoolean();
                var inds = new uint[iCount];
                if (useU16)
                {
                    for (var ii = 0; ii < iCount; ii++)
                        inds[ii] = br.ReadUInt16();
                }
                else
                {
                    var iBytesLen = checked(iCount * sizeof(uint));
                    var rawI = br.ReadBytes(iBytesLen);
                    System.Buffer.BlockCopy(rawI, 0, inds, 0, iBytesLen);
                }

                Vector3[]? rvtPos = null;
                uint[]? rvtIdx = null;
                if (br.ReadBoolean())
                {
                    var rpLen = br.ReadInt32();
                    rvtPos = new Vector3[rpLen];
                    for (var k = 0; k < rpLen; k++) rvtPos[k] = ReadVec3(br);
                    var riLen = br.ReadInt32();
                    rvtIdx = new uint[riLen];
                    var rawRi = br.ReadBytes(checked(riLen * sizeof(uint)));
                    System.Buffer.BlockCopy(rawRi, 0, rvtIdx, 0, rawRi.Length);
                }

                var geom = new SharedStaticMeshGeometry(box, verts, inds, sections, defaultPaths)
                {
                    RvtSurfacePositions = rvtPos,
                    RvtSurfaceIndices = rvtIdx
                };
                geom.EnsureUploaded();
                loadedGeoms[gid] = geom;
                if (midId >= 0 || farId >= 0 || impId >= 0)
                    lodLinks.Add((gid, midId, farId, impId));
                result.LoadedGeometries++;
            }
            progress?.Invoke($"Loading geometries ({result.LoadedGeometries:N0} / {manifest.TotalUniqueGeometries:N0})...",
                45 + (int)((ei + 1) * 25L / Math.Max(1, geomEntries.Count)), 100);
        }

        // Link LOD chains
        for (var i = 0; i < lodLinks.Count; i++)
        {
            var (gid, mid, far, imp) = lodLinks[i];
            var g = loadedGeoms[gid];
            if (mid >= 0 && loadedGeoms.TryGetValue(mid, out var mg)) g.MidLodGeometry = mg;
            if (far >= 0 && loadedGeoms.TryGetValue(far, out var fg)) g.FarLodGeometry = fg;
            if (imp >= 0 && loadedGeoms.TryGetValue(imp, out var ig)) g.ImpostorLodGeometry = ig;
        }

        // 7. Terrain Globals
        if (reader.FindSingleEntry(EFpmapSection.TerrainGlobals, 0) is { } tgEntry)
        {
            using var ms = new MemoryStream(reader.ReadEntry(tgEntry), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            Scene.ActiveRvtTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveFarmColorProjTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveFarmFieldGuideTexture = ResolveTex(br.ReadInt32());
            // World-projected RVT/farm textures must clamp at island bounds (never repeat across edges!)
            static void ClampLinear(Texture2D? t, bool disableMip = false)
            {
                if (t is null || t.TextureHandle == 0) return;
                GL.BindTexture(TextureTarget.Texture2d, t.TextureHandle);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
                if (disableMip)
                {
                    GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                    GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMaxLevel, 0);
                }
            }
            ClampLinear(Scene.ActiveRvtTexture);
            ClampLinear(Scene.ActiveFarmColorProjTexture, disableMip: true);
            ClampLinear(Scene.ActiveFarmFieldGuideTexture, disableMip: true);
            Scene.ActiveFarmWheatTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveFarmCropDetailTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveFarmWheatNormalTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveWaterNormalTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveWaterFoamTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveGrassDetailTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveMpGrassTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveMpSandTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveMpRockTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveMpSnowTexture = ResolveTex(br.ReadInt32());
            Scene.ActiveRvtParams = ReadVec4(br);
            Scene.ActiveRvtRotateGrid = br.ReadBoolean();
            Scene.ActiveIsDelilahMap = br.ReadBoolean();
            Scene.ActiveBiomeMaskBounds = ReadVec4(br);
            Scene.ActiveBiomeMaskUvScale = br.ReadSingle();
            Scene.ActiveBiomeMaskMode = br.ReadInt32();
            Scene.ActiveHasBiomeColorMap = br.ReadBoolean();
            Scene.ActiveFarmColorProjBounds = ReadVec4(br);
            Scene.ActiveFarmFieldGuideBounds = ReadVec4(br);
            Scene.ActiveTerrainBiomeFlags = ReadVec4(br);
            Scene.ActiveTerrainGrassColor = ReadVec3(br);
            Scene.ActiveTerrainGravelColor = ReadVec3(br);
            Scene.ActiveTerrainSandColor = ReadVec3(br);
            Scene.ActiveTerrainMudColor = ReadVec3(br);
            Scene.ActiveTerrainAsphaltColor = ReadVec3(br);
            Scene.ActiveTerrainSlurpGrassColor = ReadVec3(br);
            Scene.ActiveTerrainSlurpGlowColor = ReadVec3(br);
            Scene.ActiveTerrainFarmlandColor = ReadVec3(br);
            Scene.ActiveTerrainBlueBellColor = ReadVec3(br);
            Scene.ActiveTerrainSnowColor = ReadVec3(br);
            Scene.ActiveTerrainBiomeAColor = ReadVec3(br);
            Scene.ActiveTerrainBiomeBColor = ReadVec3(br);
            Scene.ActiveTerrainBiomeCColor = ReadVec3(br);
            Scene.ActiveTerrainAutumnColor = ReadVec3(br);
            Scene.ActiveTerrainCoastalColor = ReadVec3(br);
            Scene.ActiveTerrainBorealColor = ReadVec3(br);
            Scene.ActiveTerrainYellowColor = ReadVec3(br);
            Scene.ActiveTerrainGravelTexAvg = ReadVec3(br);
            Scene.ActiveTerrainSandTexAvg = ReadVec3(br);
            Scene.ActiveHasTerrainMinimap = br.ReadBoolean();
            Scene.ActiveWaterSurfaceY = br.ReadSingle();
            TerrainFoliageRenderer.HasGrassAlphaCutout = br.ReadBoolean();
        }

        // 8. Terrain Tiles
        if (options.IncludeTerrain)
        {
            var tEntries = reader.GetEntries(EFpmapSection.Terrain);
            for (var ti = 0; ti < tEntries.Count; ti++)
            {
                ct.ThrowIfCancellationRequested();
                using var ms = new MemoryStream(reader.ReadEntry(tEntries[ti]), writable: false);
                using var br = new BinaryReader(ms, Encoding.UTF8);
                var name = GetStr(strings, br.ReadInt32()) ?? $"TerrainTile_{ti}";
                var tf = ReadTransform(br);
                var box = ReadBox(br);
                var tmId = br.ReadInt32();
                var vLen = br.ReadInt32();
                var verts = new float[vLen];
                var rawV = br.ReadBytes(checked(vLen * sizeof(float)));
                System.Buffer.BlockCopy(rawV, 0, verts, 0, rawV.Length);
                var iLen = br.ReadInt32();
                var inds = new uint[iLen];
                var rawI = br.ReadBytes(checked(iLen * sizeof(uint)));
                System.Buffer.BlockCopy(rawI, 0, inds, 0, rawI.Length);

                var lodCount = br.ReadInt32();
                uint[][]? lods = lodCount > 0 ? new uint[lodCount][] : null;
                for (var li = 0; li < lodCount; li++)
                {
                    var lc = br.ReadInt32();
                    var arr = new uint[lc];
                    if (lc > 0)
                    {
                        var rawL = br.ReadBytes(checked(lc * sizeof(uint)));
                        System.Buffer.BlockCopy(rawL, 0, arr, 0, rawL.Length);
                    }
                    lods![li] = arr;
                }

                byte[]? w0 = null, w1 = null, w2 = null;
                int wW = 0, wH = 0;
                float wMinX = 0f, wMinZ = 0f, wSpanX = 0f, wSpanZ = 0f;
                if (br.ReadBoolean())
                {
                    wW = br.ReadInt32(); wH = br.ReadInt32();
                    wMinX = br.ReadSingle(); wMinZ = br.ReadSingle();
                    wSpanX = br.ReadSingle(); wSpanZ = br.ReadSingle();
                    var wLen = br.ReadInt32();
                    w0 = br.ReadBytes(wLen);
                    w1 = br.ReadBytes(wLen);
                    w2 = br.ReadBytes(wLen);
                }

                var tMat = (tmId >= 0 && tmId < loadedMaterials.Count) ? loadedMaterials[tmId] : null;
                var prep = new StaticMeshRenderer.PreparedLandscapeData(
                    verts, inds, box, VertexStride: 24, BaseSurfaceVertexCount: vLen / 24,
                    DynamicLodIndices: lods, WeightRgba0: w0, WeightRgba1: w1, WeightRgba2: w2,
                    WeightWidth: wW, WeightHeight: wH, WeightLocalMinX: wMinX, WeightLocalMinZ: wMinZ,
                    WeightLocalSpanX: wSpanX, WeightLocalSpanZ: wSpanZ);
                var smr = new StaticMeshRenderer(prep, tMat);
                var actor = new Actor(name);
                var comp = new MeshComponent(smr) { Transform = tf };
                actor.Components.Add(comp);
                result.TerrainActors.Add(actor);
                result.LoadedTerrainTiles++;
            }
        }

        // 9. Water Bodies
        if (options.IncludeWater && reader.FindSingleEntry(EFpmapSection.Water, 0) is { } waterEntry)
        {
            using var ms = new MemoryStream(reader.ReadEntry(waterEntry), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var wCount = br.ReadInt32();
            for (var wi = 0; wi < wCount; wi++)
            {
                var name = GetStr(strings, br.ReadInt32()) ?? $"Water_{wi}";
                var tf = ReadTransform(br);
                var box = ReadBox(br);
                var wf = br.ReadByte();
                var baseWaterY = br.ReadSingle();
                var lodTier = br.ReadInt32();
                var vLen = br.ReadInt32();
                var verts = new float[vLen];
                var rawV = br.ReadBytes(checked(vLen * sizeof(float)));
                System.Buffer.BlockCopy(rawV, 0, verts, 0, rawV.Length);
                var iLen = br.ReadInt32();
                var inds = new uint[iLen];
                var rawI = br.ReadBytes(checked(iLen * sizeof(uint)));
                System.Buffer.BlockCopy(rawI, 0, inds, 0, rawI.Length);

                var wr = new WaterRenderer(
                    verts, inds, box,
                    isLocalWaterBody: (wf & 1) != 0,
                    isCookedOceanMesh: (wf & 2) != 0,
                    baseWaterY: baseWaterY,
                    isOuterHorizonRing: (wf & 4) != 0)
                {
                    WaterLodTier = lodTier,
                    IsSlurpWater = (wf & 8) != 0
                };
                var actor = new Actor(name);
                actor.Components.Add(new MeshComponent(wr) { Transform = tf });
                result.TerrainActors.Add(actor);
                result.LoadedWaterBodies++;
            }
        }

        // 10. Selected Cell Instances (read ONLY selected cells' byte ranges via RandomAccess!)
        var cellEntries = reader.GetEntries(EFpmapSection.CellData);
        var cellById = manifest.Cells.ToDictionary(c => c.CellId);
        var l0Xs = new List<float>(4096);
        var l0Ys = new List<float>(4096);
        var l0Zs = new List<float>(4096);
        var worldMin = new Vector3(float.MaxValue);
        var worldMax = new Vector3(float.MinValue);

        for (var ci = 0; ci < cellEntries.Count; ci++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = cellEntries[ci];
            if (cellById.TryGetValue(entry.Key, out var info))
            {
                if (info.HlodLevel > 0 && !options.IncludeHlods) continue;
                if (options.SelectedCellIds is not null && info.HlodLevel == 0 && !options.SelectedCellIds.Contains(info.CellId))
                    continue;
            }
            else if (options.SelectedCellIds is not null && !options.SelectedCellIds.Contains(entry.Key))
            {
                continue;
            }

            var cellRoot = new Actor(info?.Name ?? $"FpmapCell_{entry.Key}");
            cellRoot.Components.Add(new SpatialComponent("CellRoot", new Transform { Position = Vector3.Zero }));

            using var ms = new MemoryStream(reader.ReadEntry(entry), writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);
            var instCount = br.ReadInt32();
            for (var i = 0; i < instCount; i++)
            {
                var gid = br.ReadInt32();
                var nameId = br.ReadInt32();
                var tf = ReadTransform(br);
                var hlod = br.ReadByte();
                var gx = br.ReadInt32();
                var gz = br.ReadInt32();
                var gSz = br.ReadSingle();
                var gLayer = br.ReadByte();
                var iFlags = br.ReadByte();
                Matrix4? exactMat = (iFlags & 32) != 0 ? ReadExactMatrix(br) : null;
                var matCount = br.ReadUInt16();
                var mats = new RenderMaterial[matCount];
                for (var mi = 0; mi < matCount; mi++)
                {
                    var mid = br.ReadInt32();
                    mats[mi] = (mid >= 0 && mid < loadedMaterials.Count) ? loadedMaterials[mid] : new RenderMaterial();
                }

                if (!loadedGeoms.TryGetValue(gid, out var geom)) continue;

                var smr = new StaticMeshRenderer(geom, mats)
                {
                    IsGroundFoliage = (iFlags & 8) != 0,
                    IsShadowProxyMesh = (iFlags & 16) != 0
                };
                var actor = new Actor(GetStr(strings, nameId) ?? "Mesh");
                var mc = new MeshComponent(smr)
                {
                    Transform = tf,
                    ExactMatrixOverride = exactMat,
                    HlodLevel = hlod,
                    HlodGridX = gx,
                    HlodGridZ = gz,
                    HlodGridSizeMeters = gSz,
                    HlodGridLayer = gLayer,
                    HasExplicitHlodGrid = (iFlags & 1) != 0,
                    IsImpostorOnly = (iFlags & 2) != 0,
                    NeverDistanceCull = (iFlags & 4) != 0
                };
                actor.Components.Add(mc);
                cellRoot.Children.Add(actor);

                result.LoadedMeshes++;
                result.LoadedTriangles += geom.IndexCount / 3L;
                var wp = exactMat.HasValue ? exactMat.Value.Row3.Xyz : tf.Position;
                worldMin = Vector3.ComponentMin(worldMin, wp);
                worldMax = Vector3.ComponentMax(worldMax, wp);
                if (hlod == 0 && l0Xs.Count < 50000)
                {
                    l0Xs.Add(wp.X);
                    l0Ys.Add(wp.Y);
                    l0Zs.Add(wp.Z);
                }
            }

            result.WorldActors.Add(cellRoot);
            result.LoadedCells++;
            if ((ci & 31) == 0)
                progress?.Invoke($"Streaming cells ({result.LoadedCells:N0}, {result.LoadedMeshes:N0} meshes)...",
                    72 + (int)((ci + 1) * 26L / Math.Max(1, cellEntries.Count)), 100);
        }

        // Compute playable WorldCenter/WorldRadius from terrain tile AABBs first (ignores 30-50 km vista/ocean/wall outliers!),
        // falling back to robust p5..p95 percentile bounds of L0 instances when no terrain is loaded.
        var hasPlayableBounds = false;
        if (result.LoadedTerrainTiles > 0)
        {
            var tMin = new Vector3(float.MaxValue);
            var tMax = new Vector3(float.MinValue);
            var tValid = 0;
            foreach (var ta in result.TerrainActors)
            {
                var mc = ta.Components.OfType<MeshComponent>().FirstOrDefault(c => c.Renderer is StaticMeshRenderer { IsLandscape: true });
                if (mc?.Renderer is StaticMeshRenderer tSmr)
                {
                    ComputeWorldAabb(tSmr.BoundingBox, mc.WorldMatrix, out var mn, out var mx);
                    tMin = Vector3.ComponentMin(tMin, mn);
                    tMax = Vector3.ComponentMax(tMax, mx);
                    tValid++;
                }
            }
            if (tValid > 0)
            {
                result.WorldCenter = (tMin + tMax) * 0.5f;
                var spanXZ = MathF.Max(tMax.X - tMin.X, tMax.Z - tMin.Z);
                result.WorldRadius = MathF.Max(spanXZ * 0.5f, 10f);
                hasPlayableBounds = true;
            }
        }
        if (!hasPlayableBounds && l0Xs.Count >= 16)
        {
            l0Xs.Sort(); l0Ys.Sort(); l0Zs.Sort();
            var iLo = (int)(l0Xs.Count * 0.05);
            var iHi = Math.Clamp((int)(l0Xs.Count * 0.95), iLo, l0Xs.Count - 1);
            var pMin = new Vector3(l0Xs[iLo], l0Ys[iLo], l0Zs[iLo]);
            var pMax = new Vector3(l0Xs[iHi], l0Ys[iHi], l0Zs[iHi]);
            result.WorldCenter = (pMin + pMax) * 0.5f;
            result.WorldRadius = MathF.Max((pMax - pMin).Length * 0.5f, 10f);
            hasPlayableBounds = true;
        }
        if (!hasPlayableBounds && result.LoadedMeshes > 0)
        {
            result.WorldCenter = (worldMin + worldMax) * 0.5f;
            result.WorldRadius = MathF.Max((worldMax - worldMin).Length * 0.5f, 10f);
        }
        else if (!hasPlayableBounds && manifest.WorldBoundsMax.Length == 3 && manifest.WorldBoundsMin.Length == 3)
        {
            var mn = new Vector3(manifest.WorldBoundsMin[0], manifest.WorldBoundsMin[1], manifest.WorldBoundsMin[2]);
            var mx = new Vector3(manifest.WorldBoundsMax[0], manifest.WorldBoundsMax[1], manifest.WorldBoundsMax[2]);
            result.WorldCenter = (mn + mx) * 0.5f;
            result.WorldRadius = MathF.Max((mx - mn).Length * 0.5f, 10f);
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        Log.Information("[FPMAP] Loaded offline {Path}: {Cells} cells, {Meshes:N0} meshes, {Tris:N0} tris, {Geoms:N0} geoms, {Mats:N0} mats, {Tex:N0} tex, {Ter} terrain, {Wat} water in {Ms} ms",
            options.InputPath, result.LoadedCells, result.LoadedMeshes, result.LoadedTriangles,
            result.LoadedGeometries, result.LoadedMaterials, result.LoadedTextures,
            result.LoadedTerrainTiles, result.LoadedWaterBodies, result.ElapsedMs);
        progress?.Invoke($"Loaded {result.LoadedMeshes:N0} meshes in {result.ElapsedMs} ms", 100, 100);
        return result;
    }

    private sealed class SnapshotEnvironmentDto
    {
        public MapAtmosphereProfile? Atmosphere { get; set; }
        public SceneEnvironmentLoader.ExtractedSceneEnvironment? SceneEnv { get; set; }
        public float LutStrength { get; set; }
    }
}
