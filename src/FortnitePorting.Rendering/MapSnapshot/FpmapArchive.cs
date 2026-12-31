using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using ZstdSharp;

namespace FortnitePorting.Rendering.MapSnapshot;

[Flags]
public enum EFpmapFlags : uint
{
    None = 0,
    HasTextures = 1u << 0,
    HasTerrain = 1u << 1,
    HasWater = 1u << 2,
    HasMinimap = 1u << 3,
    HasEnvironment = 1u << 4,
    HasLut = 1u << 5,
    HasTerrainGlobals = 1u << 6,
    IsLobby = 1u << 7
}

public enum EFpmapSection : uint
{
    ManifestJson = 1,
    Minimap = 2,
    Environment = 3,
    StringTable = 4,
    Geometries = 5,
    Materials = 6,
    Textures = 7,
    Terrain = 8,
    Water = 9,
    Lut = 10,
    TerrainGlobals = 11,
    CellData = 12,
    EnvPanorama = 13,
    LobbyMeta = 14
}

public enum EFpmapCodec : byte
{
    Raw = 0,
    Zstd = 1
}

public readonly record struct FpmapDirectoryEntry(
    EFpmapSection Section,
    int Key,
    EFpmapCodec Codec,
    long Offset,
    int CompressedSize,
    int RawSize);

public sealed class FpmapCellInfo
{
    public int CellId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int GridX { get; set; }
    public int GridZ { get; set; }
    public float CellSizeM { get; set; } = 128f;
    public byte HlodLevel { get; set; }
    public bool IsAlwaysLoaded { get; set; }
    public float[] BoundsMin { get; set; } = [0f, 0f, 0f];
    public float[] BoundsMax { get; set; } = [0f, 0f, 0f];
    public int InstanceCount { get; set; }
    public long TriangleCount { get; set; }
}

public sealed class FpmapManifest
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string SourceMapPath { get; set; } = string.Empty;
    public string CreatedUtc { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string TextureMode { get; set; } = "Current";
    public int TextureCap { get; set; }
    public string MinimapMime { get; set; } = "image/webp";
    public int MinimapWidth { get; set; }
    public int MinimapHeight { get; set; }

    public float MinimapScale { get; set; } = 0.0146f;
    public int XOffset { get; set; }
    public int YOffset { get; set; }
    public int MinGridDistance { get; set; } = 12800;
    public bool RotateGrid { get; set; }

    public bool IsDelilahMap { get; set; }
    public bool IsLobby { get; set; }
    public bool HasTerrainMinimap { get; set; }
    public float BaseWaterLevel { get; set; } = -0.46f;

    public float[] WorldBoundsMin { get; set; } = [0f, 0f, 0f];
    public float[] WorldBoundsMax { get; set; } = [0f, 0f, 0f];

    public int TotalCells { get; set; }
    public int TotalMeshes { get; set; }
    public long TotalTriangles { get; set; }
    public int TotalUniqueGeometries { get; set; }
    public int TotalUniqueMaterials { get; set; }
    public int TotalUniqueTextures { get; set; }
    public int TotalTerrainTiles { get; set; }
    public int TotalWaterBodies { get; set; }

    public List<FpmapCellInfo> Cells { get; set; } = [];
}

public sealed class FpmapLobbyLightDto
{
    public float[] Position { get; set; } = [0f, 0f, 0f];
    public float[] Forward { get; set; } = [0f, -1f, 0f];
    public float[] ColorLinear { get; set; } = [1f, 1f, 1f];
    public float Intensity { get; set; } = 1f;
    public float RangeMeters { get; set; } = 10f;
    public float CosOuterCone { get; set; }
    public float CosInnerCone { get; set; }
    public float FalloffExp { get; set; } = 1f;
    public int IsSpot { get; set; }
}

public sealed class FpmapLobbyMetadata
{
    public string LobbySceneName { get; set; } = string.Empty;
    public bool IsCustomLobbyEnv { get; set; }
    public bool IsInfinityLobbyEnv { get; set; }
    public bool IsDesertLobbyEnv { get; set; }
    public string BackgroundLabel { get; set; } = "Midnight Blue";
    public float[] BackgroundColor { get; set; } = [0.04f, 0.08f, 0.16f];
    public float LightIntensity { get; set; } = 1.2f;
    public int TimeOfDayPresetIndex { get; set; }
    public float TimeOfDayHours { get; set; } = 1.5f;
    public float[] CameraPosition { get; set; } = [0f, 1.5f, 8f];
    public float[] CameraForward { get; set; } = [0f, 0f, -1f];
    public float CameraFov { get; set; } = 14f;
    public float CameraNear { get; set; } = 0.08f;
    public float CameraFar { get; set; } = 5000f;
    public List<FpmapLobbyLightDto> LobbyLights { get; set; } = [];
}

public sealed class FpmapWriteStats
{
    public string OutputPath { get; init; } = string.Empty;
    public long FinalFileBytes { get; init; }
    public long NonTextureBytes { get; init; }
    public long ElapsedMs { get; init; }
    public Dictionary<EFpmapSection, long> RawBytesBySection { get; } = [];
    public Dictionary<EFpmapSection, long> CompressedBytesBySection { get; } = [];

    public string FormatSummary()
    {
        var sb = new StringBuilder();
        sb.Append($"Total={FinalFileBytes / (1024.0 * 1024.0):0.0} MB (NoTex≈{NonTextureBytes / (1024.0 * 1024.0):0.0} MB) in {ElapsedMs} ms");
        foreach (var kv in CompressedBytesBySection.OrderByDescending(k => k.Value))
        {
            var raw = RawBytesBySection.GetValueOrDefault(kv.Key);
            var ratio = raw > 0 ? (kv.Value * 100.0 / raw) : 100.0;
            sb.Append($" | {kv.Key}={kv.Value / (1024.0 * 1024.0):0.0}MB ({ratio:0}% of {raw / (1024.0 * 1024.0):0.0}MB)");
        }
        return sb.ToString();
    }
}

/// <summary>
/// Single-pass sequential atomic writer for standalone .fpmap snapshots.
/// Writes strictly to &lt;targetPath&gt;.tmp inside the target folder (zero SSD temp files!)
/// and atomically replaces &lt;targetPath&gt; on Commit().
/// </summary>
public sealed class FpmapWriter : IDisposable
{
    public static ReadOnlySpan<byte> MagicBytes => "FPMAP001"u8;
    public const uint FormatVersion = 1u;
    public const int HeaderSize = 64;
    private const int DirectoryRecordSize = 25;

    private readonly string _finalPath;
    private readonly string _tmpPath;
    private readonly FileStream _stream;
    private readonly Compressor _compressor;
    private readonly List<FpmapDirectoryEntry> _entries = [];
    private readonly Dictionary<EFpmapSection, long> _rawBySection = [];
    private readonly Dictionary<EFpmapSection, long> _compBySection = [];
    private bool _committed;
    private bool _disposed;

    public EFpmapFlags Flags { get; set; }

    public FpmapWriter(string finalPath, int compressionLevel = 2)
    {
        if (string.IsNullOrWhiteSpace(finalPath))
            throw new ArgumentException("Snapshot output path cannot be empty.", nameof(finalPath));

        _finalPath = Path.GetFullPath(finalPath);
        var dir = Path.GetDirectoryName(_finalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _tmpPath = _finalPath + ".tmp";
        _stream = new FileStream(_tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1024 * 1024);
        _compressor = new Compressor(Math.Clamp(compressionLevel, 1, 9));

        Span<byte> placeholder = stackalloc byte[HeaderSize];
        placeholder.Clear();
        _stream.Write(placeholder);
    }

    public void WriteSection(EFpmapSection section, int key, ReadOnlySpan<byte> rawPayload, bool tryCompress = true)
    {
        if (_disposed || _committed)
            throw new InvalidOperationException("Cannot write after commit or dispose.");

        var offset = _stream.Position;
        var rawLen = rawPayload.Length;
        EFpmapCodec codec = EFpmapCodec.Raw;
        int writtenLen = rawLen;

        if (tryCompress && rawLen >= 256)
        {
            var maxBound = Compressor.GetCompressBound(rawLen);
            var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(maxBound);
            try
            {
                var compLen = _compressor.Wrap(rawPayload, rented.AsSpan(0, maxBound));
                if (compLen > 0 && compLen < rawLen - 16)
                {
                    codec = EFpmapCodec.Zstd;
                    writtenLen = compLen;
                    _stream.Write(rented, 0, compLen);
                }
                else
                {
                    _stream.Write(rawPayload);
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }
        else
        {
            _stream.Write(rawPayload);
        }

        _entries.Add(new FpmapDirectoryEntry(section, key, codec, offset, writtenLen, rawLen));
        _rawBySection[section] = _rawBySection.GetValueOrDefault(section) + rawLen;
        _compBySection[section] = _compBySection.GetValueOrDefault(section) + writtenLen;
    }

    public void WriteSectionBytes(EFpmapSection section, int key, byte[] rawPayload, bool tryCompress = true)
        => WriteSection(section, key, rawPayload.AsSpan(), tryCompress);

    public FpmapWriteStats Commit(FpmapManifest manifest, long elapsedMs = 0)
    {
        if (_disposed || _committed)
            throw new InvalidOperationException("Snapshot writer already committed or disposed.");

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = false });
        var manifestOffset = _stream.Position;
        WriteSection(EFpmapSection.ManifestJson, 0, manifestBytes, tryCompress: true);
        var manifestEntry = _entries[^1];

        var dirOffset = _stream.Position;
        var dirBuf = new byte[_entries.Count * DirectoryRecordSize];
        for (var i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            var off = i * DirectoryRecordSize;
            BinaryPrimitives.WriteUInt32LittleEndian(dirBuf.AsSpan(off, 4), (uint)e.Section);
            BinaryPrimitives.WriteInt32LittleEndian(dirBuf.AsSpan(off + 4, 4), e.Key);
            dirBuf[off + 8] = (byte)e.Codec;
            BinaryPrimitives.WriteInt64LittleEndian(dirBuf.AsSpan(off + 9, 8), e.Offset);
            BinaryPrimitives.WriteInt32LittleEndian(dirBuf.AsSpan(off + 17, 4), e.CompressedSize);
            BinaryPrimitives.WriteInt32LittleEndian(dirBuf.AsSpan(off + 21, 4), e.RawSize);
        }
        _stream.Write(dirBuf);

        Span<byte> header = stackalloc byte[HeaderSize];
        header.Clear();
        MagicBytes.CopyTo(header[..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8, 4), FormatVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12, 4), (uint)Flags);
        BinaryPrimitives.WriteInt64LittleEndian(header.Slice(16, 8), manifestOffset);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(24, 4), manifestEntry.CompressedSize);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(28, 4), manifestEntry.RawSize);
        header[32] = (byte)manifestEntry.Codec;
        BinaryPrimitives.WriteInt64LittleEndian(header.Slice(36, 8), dirOffset);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(44, 4), _entries.Count);

        _stream.Flush();
        _stream.Seek(0, SeekOrigin.Begin);
        _stream.Write(header);
        _stream.Flush(flushToDisk: false);
        var finalLen = _stream.Length;
        _stream.Dispose();
        _compressor.Dispose();

        // Single atomic replace on the target volume (never leaves half-written .fpmap!)
        File.Move(_tmpPath, _finalPath, overwrite: true);
        _committed = true;

        var texComp = _compBySection.GetValueOrDefault(EFpmapSection.Textures);
        var stats = new FpmapWriteStats
        {
            OutputPath = _finalPath,
            FinalFileBytes = finalLen,
            NonTextureBytes = Math.Max(0, finalLen - texComp),
            ElapsedMs = elapsedMs
        };
        foreach (var kv in _rawBySection) stats.RawBytesBySection[kv.Key] = kv.Value;
        foreach (var kv in _compBySection) stats.CompressedBytesBySection[kv.Key] = kv.Value;
        return stats;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_committed)
        {
            try { _stream.Dispose(); } catch { }
            try { _compressor.Dispose(); } catch { }
            try
            {
                if (File.Exists(_tmpPath))
                    File.Delete(_tmpPath);
            }
            catch { }
        }
    }
}

/// <summary>
/// Strictly read-only random-access reader for .fpmap archives.
/// Loads manifest + directory in &lt;10 ms and decompresses only requested sections/cells.
/// </summary>
public sealed class FpmapReader : IDisposable
{
    private const int DirectoryRecordSize = 25;

    private readonly SafeFileHandle _handle;
    private readonly List<FpmapDirectoryEntry> _entries;
    private readonly Dictionary<EFpmapSection, List<FpmapDirectoryEntry>> _bySection;
    private readonly Decompressor _decompressor;
    private bool _disposed;

    public string FilePath { get; }
    public uint Version { get; }
    public EFpmapFlags Flags { get; }
    public FpmapManifest Manifest { get; }

    public FpmapReader(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        _handle = File.OpenHandle(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        _decompressor = new Decompressor();

        try
        {
            Span<byte> header = stackalloc byte[FpmapWriter.HeaderSize];
            var hdrRead = RandomAccess.Read(_handle, header, 0);
            if (hdrRead < FpmapWriter.HeaderSize || !header[..8].SequenceEqual(FpmapWriter.MagicBytes))
                throw new InvalidDataException($"'{filePath}' is not a valid .fpmap snapshot (bad header magic).");

            Version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            if (Version != FpmapWriter.FormatVersion)
                throw new InvalidDataException($"Unsupported .fpmap format version {Version} (expected {FpmapWriter.FormatVersion}).");

            Flags = (EFpmapFlags)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
            var manifestOffset = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(16, 8));
            var manifestCompSize = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(24, 4));
            var manifestRawSize = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(28, 4));
            var manifestCodec = (EFpmapCodec)header[32];
            var dirOffset = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(36, 8));
            var dirCount = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(44, 4));

            var manifestEntry = new FpmapDirectoryEntry(EFpmapSection.ManifestJson, 0, manifestCodec, manifestOffset, manifestCompSize, manifestRawSize);
            var manifestBytes = ReadEntry(manifestEntry);
            Manifest = JsonSerializer.Deserialize<FpmapManifest>(manifestBytes)
                       ?? throw new InvalidDataException("Failed to deserialize .fpmap manifest JSON.");

            _entries = new List<FpmapDirectoryEntry>(Math.Max(0, dirCount));
            _bySection = [];
            if (dirCount > 0)
            {
                var dirBytes = new byte[checked(dirCount * DirectoryRecordSize)];
                ReadExact(_handle, dirBytes, dirOffset);
                for (var i = 0; i < dirCount; i++)
                {
                    var off = i * DirectoryRecordSize;
                    var sec = (EFpmapSection)BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off, 4));
                    var key = BinaryPrimitives.ReadInt32LittleEndian(dirBytes.AsSpan(off + 4, 4));
                    var codec = (EFpmapCodec)dirBytes[off + 8];
                    var entryOff = BinaryPrimitives.ReadInt64LittleEndian(dirBytes.AsSpan(off + 9, 8));
                    var compSz = BinaryPrimitives.ReadInt32LittleEndian(dirBytes.AsSpan(off + 17, 4));
                    var rawSz = BinaryPrimitives.ReadInt32LittleEndian(dirBytes.AsSpan(off + 21, 4));
                    var entry = new FpmapDirectoryEntry(sec, key, codec, entryOff, compSz, rawSz);
                    _entries.Add(entry);
                    if (!_bySection.TryGetValue(sec, out var list))
                    {
                        list = [];
                        _bySection[sec] = list;
                    }
                    list.Add(entry);
                }
            }
        }
        catch
        {
            _decompressor.Dispose();
            _handle.Dispose();
            throw;
        }
    }

    public static FpmapManifest PeekManifest(string filePath, out byte[]? minimapBytes)
    {
        using var reader = new FpmapReader(filePath);
        minimapBytes = reader.ReadMinimapBytes();
        return reader.Manifest;
    }

    public IReadOnlyList<FpmapDirectoryEntry> GetEntries(EFpmapSection section)
        => _bySection.TryGetValue(section, out var list) ? list : [];

    public FpmapDirectoryEntry? FindSingleEntry(EFpmapSection section, int key = 0)
    {
        if (!_bySection.TryGetValue(section, out var list)) return null;
        for (var i = 0; i < list.Count; i++)
            if (list[i].Key == key) return list[i];
        return null;
    }

    public byte[]? ReadMinimapBytes()
    {
        var entry = FindSingleEntry(EFpmapSection.Minimap, 0);
        return entry.HasValue ? ReadEntry(entry.Value) : null;
    }

    public byte[] ReadEntry(FpmapDirectoryEntry entry)
    {
        if (entry.RawSize == 0) return [];
        if (entry.Codec == EFpmapCodec.Raw)
        {
            var raw = new byte[entry.CompressedSize];
            ReadExact(_handle, raw, entry.Offset);
            return raw;
        }

        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(entry.CompressedSize);
        try
        {
            ReadExact(_handle, rented.AsSpan(0, entry.CompressedSize), entry.Offset);
            var raw = new byte[entry.RawSize];
            var decoded = _decompressor.Unwrap(rented.AsSpan(0, entry.CompressedSize), raw.AsSpan());
            if (decoded != entry.RawSize)
                throw new InvalidDataException($"Zstd size mismatch for section {entry.Section}/{entry.Key}: decoded {decoded}, expected {entry.RawSize}.");
            return raw;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void ReadExact(SafeFileHandle handle, Span<byte> destination, long fileOffset)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = RandomAccess.Read(handle, destination[total..], fileOffset + total);
            if (read <= 0)
                throw new EndOfStreamException($"Unexpected EOF in .fpmap archive at offset {fileOffset + total}.");
            total += read;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _decompressor.Dispose();
        _handle.Dispose();
    }
}
