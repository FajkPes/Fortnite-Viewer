using System.Collections.Concurrent;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports.Texture;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.Shared.Options;
using SkiaSharp;

namespace FortnitePorting.Rendering.Cache;

public static class TextureCache
{
    private readonly record struct CachedDecodedPixels(
        int Width,
        int Height,
        bool IsBgra,
        bool IsNonDiffuse,
        byte[]? Pixels,
        InternalFormat CompressedFormat,
        Texture2D.CompressedMip[]? CompressedMips);

    private static readonly Dictionary<string, Texture2D> _textures = [];
    private static readonly Dictionary<string, bool> _textureNonDiffuse = [];
    private static readonly ConcurrentDictionary<string, CachedDecodedPixels> _predecoded = new();

    // Direct OpenGL 4.6 hardware-compressed formats (zero disk writes, zero CPU BC7/DXT decode, 4x-8x less VRAM!)
    private const InternalFormat GlCompressedRgbaS3tcDxt1Ext = (InternalFormat)0x83F1;
    private const InternalFormat GlCompressedRgbaS3tcDxt5Ext = (InternalFormat)0x83F3;
    private const InternalFormat GlCompressedRgbaBptcUnorm   = (InternalFormat)0x8E8C;

    // Cap decoded texture mip size (256px for huge maps saves 16x-64x RAM/VRAM; 1024px for characters/props)
    public static int MaxTextureSize { get; set; } = 1024;
    public static int CompressedGpuUploads => _compressedGpuUploads;
    public static int CpuDecodedUploads => _cpuDecodedUploads;
    private static int _compressedGpuUploads;
    private static int _cpuDecodedUploads;

    public static int Count => _textures.Count;

    public static void ResetStats()
    {
        Interlocked.Exchange(ref _compressedGpuUploads, 0);
        Interlocked.Exchange(ref _cpuDecodedUploads, 0);
    }

    private static bool IsNonDiffuseTexture(UTexture2D tex)
    {
        return tex.IsNormalMap
               || !tex.SRGB
               || tex.CompressionSettings is TextureCompressionSettings.TC_Normalmap
                   or TextureCompressionSettings.TC_Masks
                   or TextureCompressionSettings.TC_Alpha
                   or TextureCompressionSettings.TC_Grayscale
                   or TextureCompressionSettings.TC_VectorDisplacementmap;
    }

    private static bool TryExtractCompressedGpuMips(UTexture2D inputTexture, int maxSize, out CachedDecodedPixels result)
    {
        result = default;
        if (inputTexture.PlatformData is not { Mips.Length: > 0 } pd || pd.VTData is not null)
            return false;

        InternalFormat glCompressed;
        int blockBytes;
        switch (inputTexture.Format)
        {
            case EPixelFormat.PF_DXT1:
                glCompressed = GlCompressedRgbaS3tcDxt1Ext;
                blockBytes = 8;
                break;
            case EPixelFormat.PF_DXT5:
                glCompressed = GlCompressedRgbaS3tcDxt5Ext;
                blockBytes = 16;
                break;
            case EPixelFormat.PF_BC7:
                glCompressed = GlCompressedRgbaBptcUnorm;
                blockBytes = 16;
                break;
            default:
                return false;
        }

        try
        {
            var baseIdx = maxSize > 0 ? inputTexture.GetMipIndexByMaxSize(maxSize) : inputTexture.GetFirstMipIndex();
            if (baseIdx < 0 || baseIdx >= pd.Mips.Length) return false;

            var mipList = new List<Texture2D.CompressedMip>(10);
            var expectedW = 0;
            var expectedH = 0;
            for (var lvl = 0; lvl < 10 && baseIdx + lvl < pd.Mips.Length; lvl++)
            {
                var mip = inputTexture.GetMip(baseIdx + lvl);
                var raw = mip?.BulkData?.Data;
                if (mip is null || raw is null || raw.Length == 0) break;

                var w = mip.SizeX;
                var h = mip.SizeY;
                if (w < 4 || h < 4 || (w & 3) != 0 || (h & 3) != 0) break;
                if (lvl > 0 && (w != Math.Max(4, expectedW >> 1) || h != Math.Max(4, expectedH >> 1))) break;

                var expectedBytes = ((w + 3) / 4) * ((h + 3) / 4) * blockBytes;
                if (raw.Length != expectedBytes) break;

                mipList.Add(new Texture2D.CompressedMip(w, h, raw));
                expectedW = w;
                expectedH = h;
            }

            if (mipList.Count == 0) return false;

            result = new CachedDecodedPixels(
                mipList[0].Width,
                mipList[0].Height,
                IsBgra: false,
                IsNonDiffuse: IsNonDiffuseTexture(inputTexture),
                Pixels: null,
                CompressedFormat: glCompressed,
                CompressedMips: mipList.ToArray());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDecodeToPixels(UTexture2D inputTexture, int maxSize, out CachedDecodedPixels decoded)
    {
        // Fast path: grab pre-baked BC1/BC3/BC7 GPU blocks directly from UE5 mip chain (0 CPU decode, 0 disk writes, 4x-8x less VRAM!)
        if (TryExtractCompressedGpuMips(inputTexture, maxSize, out decoded))
            return true;

        decoded = default;
        CTexture? cTex;
        try
        {
            cTex = maxSize > 0
                ? inputTexture.Decode(maxSize, SharedExportOptions.Default)
                : inputTexture.Decode();
        }
        catch
        {
            try { cTex = inputTexture.Decode(); }
            catch { return false; }
        }

        if (cTex is null) return false;
        var isNonDiff = IsNonDiffuseTexture(inputTexture);

        if (cTex.PixelFormat is EPixelFormat.PF_R8G8B8A8 or EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_A8R8G8B8)
        {
            decoded = new CachedDecodedPixels(cTex.Width, cTex.Height, cTex.PixelFormat != EPixelFormat.PF_R8G8B8A8, isNonDiff, cTex.Data, 0, null);
            return true;
        }

        using var bitmap = cTex.ToSkBitmap();
        if (bitmap is null) return false;
        var byteLen = bitmap.ByteCount;
        var copy = new byte[byteLen];
        System.Runtime.InteropServices.Marshal.Copy(bitmap.GetPixels(), copy, 0, byteLen);
        decoded = new CachedDecodedPixels(bitmap.Width, bitmap.Height, bitmap.ColorType == SKColorType.Bgra8888, isNonDiff, copy, 0, null);
        return true;
    }

    private static Texture2D UploadToGpu(in CachedDecodedPixels decoded)
    {
        Texture2D texture;
        if (decoded.CompressedMips is { Length: > 0 } compMips)
        {
            texture = new Texture2D(decoded.Width, decoded.Height, decoded.CompressedFormat, compMips);
            Interlocked.Increment(ref _compressedGpuUploads);
        }
        else
        {
            var glFormat = decoded.IsBgra ? PixelFormat.Bgra : PixelFormat.Rgba;
            texture = new Texture2D(decoded.Width, decoded.Height, decoded.Pixels!,
                internalFormat: InternalFormat.Rgba8, format: glFormat);
            Interlocked.Increment(ref _cpuDecodedUploads);
        }
        texture.Generate();
        return texture;
    }

    /// <summary>
    /// Thread-safe CPU-only pre-extraction / pre-decoding on background worker threads (zero disk writes!).
    /// </summary>
    public static void Predecode(UTexture2D? inputTexture, int? maxSizeOverride = null)
    {
        if (inputTexture is null) return;
        var maxSize = maxSizeOverride ?? MaxTextureSize;
        var cacheKey = $"{inputTexture.GetPathName()}@{maxSize}";
        if (_textures.ContainsKey(cacheKey) || _predecoded.ContainsKey(cacheKey))
            return;

        if (!TryDecodeToPixels(inputTexture, maxSize, out var decoded))
            return;

        _predecoded.TryAdd(cacheKey, decoded);
    }

    /// <summary>
    /// GL-thread fast path: returns GPU texture from RAM/_predecoded by path string WITHOUT loading UTexture2D a second time!
    /// </summary>
    public static bool TryGetOrCreateByPath(string? texturePath, bool rejectNonDiffuse, out Texture2D? result, int? maxSizeOverride = null)
    {
        result = null;
        if (string.IsNullOrEmpty(texturePath)) return false;
        var maxSize = maxSizeOverride ?? MaxTextureSize;
        var cacheKey = $"{texturePath}@{maxSize}";

        if (_textures.TryGetValue(cacheKey, out var existing))
        {
            if (rejectNonDiffuse && _textureNonDiffuse.TryGetValue(cacheKey, out var isNd) && isNd)
                return true;
            result = existing;
            return true;
        }

        if (_predecoded.TryRemove(cacheKey, out var decoded))
        {
            if (rejectNonDiffuse && decoded.IsNonDiffuse)
            {
                _predecoded.TryAdd(cacheKey, decoded);
                return true;
            }
            var texture = UploadToGpu(decoded);
            _textures[cacheKey] = texture;
            _textureNonDiffuse[cacheKey] = decoded.IsNonDiffuse;
            result = texture;
            return true;
        }

        return false;
    }

    public static Texture2D? GetOrCreate(UTexture2D inputTexture, int? maxSizeOverride = null)
    {
        var maxSize = maxSizeOverride ?? MaxTextureSize;
        var cacheKey = $"{inputTexture.GetPathName()}@{maxSize}";
        if (_textures.TryGetValue(cacheKey, out var existingTexture))
            return existingTexture;

        if (!_predecoded.TryRemove(cacheKey, out var decoded))
        {
            if (!TryDecodeToPixels(inputTexture, maxSize, out decoded))
                return null;
        }

        var texture = UploadToGpu(decoded);
        _textures.Add(cacheKey, texture);
        _textureNonDiffuse[cacheKey] = decoded.IsNonDiffuse;
        return texture;
    }

    public static void ClearPredecoded()
    {
        _predecoded.Clear();
    }

    public static void Clear()
    {
        _predecoded.Clear();

        foreach (var tex in _textures.Values)
            tex.Delete();

        _textures.Clear();
        _textureNonDiffuse.Clear();
    }
}
