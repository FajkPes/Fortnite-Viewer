using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using ZstdSharp;

namespace FortnitePorting.Rendering.MapSnapshot;

public enum EFdatSection : uint
{
    ManifestJson = 1,
    Texture = 10,
    Material = 11,
    SkeletalMesh = 12,
    StaticMesh = 13,
    AnimClip = 14,
    Icon = 15
}

public readonly record struct FdatDirectoryEntry(
    EFdatSection Section,
    int Key,
    EFpmapCodec Codec,
    long Offset,
    int CompressedSize,
    int RawSize);

public sealed class FdatPartDto
{
    public string Name { get; set; } = string.Empty;
    public bool IsSkeletal { get; set; } = true;
    public int MeshId { get; set; } = -1;
    public int[] MaterialIds { get; set; } = [];
    public float[] Position { get; set; } = [0f, 0f, 0f];
    public float[] Rotation { get; set; } = [0f, 0f, 0f, 1f];
    public float[] Scale { get; set; } = [1f, 1f, 1f];
    public bool IsPrimaryBody { get; set; }
    public bool IsPrimaryHead { get; set; }
    public bool IsKicks { get; set; }
    public bool HasSocketAttach { get; set; }
    public string? AttachSocket { get; set; }
    public string AttachFallbackSocket { get; set; } = string.Empty;
    public bool AttachToSocket { get; set; } = true;
    public bool AttachIsBackpack { get; set; }
    public bool AttachIsHatOrHead { get; set; }
}

public sealed class FdatCosmeticItem
{
    public string Category { get; set; } = string.Empty; // outfit | backbling | pickaxe | kicks | sidekick | emote
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string StyleKey { get; set; } = "Default";
    public int IconId { get; set; } = -1;
    public int ClipId { get; set; } = -1;
    public int IdleClipId { get; set; } = -1;
    public int Gender { get; set; }
    public int BodyType { get; set; }
    public List<FdatPartDto> Parts { get; set; } = [];
    public string UpdatedUtc { get; set; } = string.Empty;
}

public sealed class FdatWheelSlotDto
{
    public int Index { get; set; }
    public string? EmoteId { get; set; }
    public string? Label { get; set; }
    public int IconId { get; set; } = -1;
    public int ClipId { get; set; } = -1;
}

public sealed class FdatLoadoutDto
{
    public string OutfitId { get; set; } = string.Empty;
    public string OutfitName { get; set; } = string.Empty;
    public string OutfitStyle { get; set; } = "Default";
    public string BackBlingId { get; set; } = string.Empty;
    public string BackBlingName { get; set; } = string.Empty;
    public string BackBlingStyle { get; set; } = "Default";
    public string PickaxeId { get; set; } = string.Empty;
    public string PickaxeName { get; set; } = string.Empty;
    public string PickaxeStyle { get; set; } = "Default";
    public string KicksId { get; set; } = string.Empty;
    public string KicksName { get; set; } = string.Empty;
    public string SidekickId { get; set; } = string.Empty;
    public string SidekickName { get; set; } = string.Empty;
    public string SidekickStyle { get; set; } = "Default";
}

public sealed class FdatManifest
{
    public string CreatedUtc { get; set; } = string.Empty;
    public string UpdatedUtc { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;

    public Dictionary<string, int> TexHashToId { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> MatHashToId { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> SkelMeshHashToId { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> StaticMeshHashToId { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> ClipHashToId { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> IconHashToId { get; set; } = new(StringComparer.Ordinal);

    public List<FdatCosmeticItem> Items { get; set; } = [];
    public List<FdatWheelSlotDto> EmoteWheelSlots { get; set; } = [];
    public FdatLoadoutDto LastLoadout { get; set; } = new();

    public int CountByCategory(string category)
        => Items.Count(i => i.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
}

public sealed class FdatWriteStats
{
    public string OutputPath { get; init; } = string.Empty;
    public long FinalFileBytes { get; init; }
    public long ElapsedMs { get; init; }
    public int TotalItems { get; init; }
    public int OutfitCount { get; init; }
    public int BackBlingCount { get; init; }
    public int PickaxeCount { get; init; }
    public int KicksCount { get; init; }
    public int SidekickCount { get; init; }
    public int EmoteCount { get; init; }
    public int CopiedBlobs { get; init; }
    public int AddedBlobs { get; init; }
    public int DedupHits { get; init; }

    public string FormatSummary() =>
        $"Size={FinalFileBytes / (1024.0 * 1024.0):0.0} MB in {ElapsedMs} ms | " +
        $"Items={TotalItems} (O={OutfitCount}, BB={BackBlingCount}, P={PickaxeCount}, K={KicksCount}, S={SidekickCount}, E={EmoteCount}) | " +
        $"Blobs copied={CopiedBlobs}, added={AddedBlobs}, dedup={DedupHits}";
}

/// <summary>
/// Incremental, content-addressed, atomic writer for standalone .fdat locker snapshots.
/// Writes strictly to &lt;targetPath&gt;.tmp inside the target directory (zero SSD temp files)
/// and supports zero-decompression raw copy-through when updating an existing .fdat archive.
/// </summary>
public sealed class FdatWriter : IDisposable
{
    public static ReadOnlySpan<byte> MagicBytes => "FDAT0001"u8;
    public const uint FormatVersion = 1u;
    public const int HeaderSize = 64;
    private const int DirectoryRecordSize = 25;

    private readonly string _finalPath;
    private readonly string _tmpPath;
    private readonly FileStream _stream;
    private readonly Compressor _compressor;
    private readonly List<FdatDirectoryEntry> _entries = [];
    private bool _committed;
    private bool _disposed;

    public FdatWriter(string finalPath, int compressionLevel = 2)
    {
        if (string.IsNullOrWhiteSpace(finalPath))
            throw new ArgumentException("Locker data output path cannot be empty.", nameof(finalPath));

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

    public void WriteRawEntry(EFdatSection section, int key, EFpmapCodec codec, ReadOnlySpan<byte> storedBytes, int rawSize)
    {
        if (_disposed || _committed)
            throw new InvalidOperationException("Cannot write after commit or dispose.");
        var offset = _stream.Position;
        _stream.Write(storedBytes);
        _entries.Add(new FdatDirectoryEntry(section, key, codec, offset, storedBytes.Length, rawSize));
    }

    public void WriteSection(EFdatSection section, int key, ReadOnlySpan<byte> rawPayload, bool tryCompress = true)
    {
        if (_disposed || _committed)
            throw new InvalidOperationException("Cannot write after commit or dispose.");

        var offset = _stream.Position;
        var rawLen = rawPayload.Length;
        var codec = EFpmapCodec.Raw;
        var writtenLen = rawLen;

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

        _entries.Add(new FdatDirectoryEntry(section, key, codec, offset, writtenLen, rawLen));
    }

    public long Commit(FdatManifest manifest)
    {
        if (_disposed || _committed)
            throw new InvalidOperationException("Writer already committed or disposed.");

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = false });
        var manifestOffset = _stream.Position;
        WriteSection(EFdatSection.ManifestJson, 0, manifestBytes, tryCompress: true);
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

        File.Move(_tmpPath, _finalPath, overwrite: true);
        _committed = true;
        return finalLen;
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
/// Random-access read-only reader for standalone .fdat locker snapshots.
/// </summary>
public sealed class FdatReader : IDisposable
{
    private const int DirectoryRecordSize = 25;

    private readonly SafeFileHandle _handle;
    private readonly Dictionary<EFdatSection, Dictionary<int, FdatDirectoryEntry>> _bySection = [];
    private readonly Decompressor _decompressor;
    private readonly object _readLock = new();
    private bool _disposed;

    public string FilePath { get; }
    public uint Version { get; }
    public FdatManifest Manifest { get; }

    public FdatReader(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        _handle = File.OpenHandle(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        _decompressor = new Decompressor();

        try
        {
            Span<byte> header = stackalloc byte[FdatWriter.HeaderSize];
            var hdrRead = RandomAccess.Read(_handle, header, 0);
            if (hdrRead < FdatWriter.HeaderSize || !header[..8].SequenceEqual(FdatWriter.MagicBytes))
                throw new InvalidDataException($"'{filePath}' is not a valid .fdat locker archive (bad header magic).");

            Version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            if (Version != FdatWriter.FormatVersion)
                throw new InvalidDataException($"Unsupported .fdat format version {Version} (expected {FdatWriter.FormatVersion}).");

            var manifestOffset = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(16, 8));
            var manifestCompSize = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(24, 4));
            var manifestRawSize = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(28, 4));
            var manifestCodec = (EFpmapCodec)header[32];
            var dirOffset = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(36, 8));
            var dirCount = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(44, 4));

            var manifestEntry = new FdatDirectoryEntry(EFdatSection.ManifestJson, 0, manifestCodec, manifestOffset, manifestCompSize, manifestRawSize);
            var manifestBytes = ReadEntry(manifestEntry);
            Manifest = JsonSerializer.Deserialize<FdatManifest>(manifestBytes)
                       ?? throw new InvalidDataException("Failed to deserialize .fdat manifest JSON.");

            if (dirCount > 0)
            {
                var dirBytes = new byte[checked(dirCount * DirectoryRecordSize)];
                ReadExact(_handle, dirBytes, dirOffset);
                for (var i = 0; i < dirCount; i++)
                {
                    var off = i * DirectoryRecordSize;
                    var sec = (EFdatSection)BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off, 4));
                    var key = BinaryPrimitives.ReadInt32LittleEndian(dirBytes.AsSpan(off + 4, 4));
                    var codec = (EFpmapCodec)dirBytes[off + 8];
                    var entryOff = BinaryPrimitives.ReadInt64LittleEndian(dirBytes.AsSpan(off + 9, 8));
                    var compSz = BinaryPrimitives.ReadInt32LittleEndian(dirBytes.AsSpan(off + 17, 4));
                    var rawSz = BinaryPrimitives.ReadInt32LittleEndian(dirBytes.AsSpan(off + 21, 4));
                    if (!_bySection.TryGetValue(sec, out var dict))
                    {
                        dict = [];
                        _bySection[sec] = dict;
                    }
                    dict[key] = new FdatDirectoryEntry(sec, key, codec, entryOff, compSz, rawSz);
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

    public static FdatManifest PeekManifest(string filePath)
    {
        using var reader = new FdatReader(filePath);
        return reader.Manifest;
    }

    public FdatDirectoryEntry? FindEntry(EFdatSection section, int key)
        => _bySection.TryGetValue(section, out var dict) && dict.TryGetValue(key, out var e) ? e : null;

    public IEnumerable<FdatDirectoryEntry> EnumerateSection(EFdatSection section)
        => _bySection.TryGetValue(section, out var dict) ? dict.Values : [];

    public byte[] ReadRawEntry(FdatDirectoryEntry entry)
    {
        var buf = new byte[entry.CompressedSize];
        lock (_readLock)
            ReadExact(_handle, buf, entry.Offset);
        return buf;
    }

    public byte[] ReadEntry(FdatDirectoryEntry entry)
    {
        if (entry.RawSize == 0) return [];
        lock (_readLock)
        {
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
                    throw new InvalidDataException($"Zstd size mismatch for .fdat {entry.Section}/{entry.Key}: decoded {decoded}, expected {entry.RawSize}.");
                return raw;
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static void ReadExact(SafeFileHandle handle, Span<byte> destination, long fileOffset)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = RandomAccess.Read(handle, destination[total..], fileOffset + total);
            if (read <= 0)
                throw new EndOfStreamException($"Unexpected EOF in .fdat archive at offset {fileOffset + total}.");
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
