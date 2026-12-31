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
        Texture2D.CompressedMip[]? CompressedMips,
        int WaveId = 0,
        bool IsGray8 = false,
        bool IsSrgb = true,
        string AssetPath = "");

    private static readonly ConcurrentDictionary<string, Texture2D> _textures = new();
    private static readonly ConcurrentDictionary<string, bool> _textureNonDiffuse = new();
    private static readonly ConcurrentDictionary<string, bool> _textureIsSrgb = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CachedDecodedPixels> _predecoded = new();

    // Direct OpenGL 4.6 hardware-compressed formats (zero disk writes, zero CPU BC1/BC3/BC4/BC5/BC7 decode, 4x-8x less VRAM!)
    private const InternalFormat GlCompressedRgbaS3tcDxt1Ext = (InternalFormat)0x83F1;
    private const InternalFormat GlCompressedRgbaS3tcDxt5Ext = (InternalFormat)0x83F3;
    private const InternalFormat GlCompressedRedRgtc1        = (InternalFormat)0x8DBB;
    private const InternalFormat GlCompressedRgRgtc2         = (InternalFormat)0x8DBD;
    private const InternalFormat GlCompressedRgbaBptcUnorm   = (InternalFormat)0x8E8C;

    // Cap decoded texture mip size (256px for huge maps saves 16x-64x RAM/VRAM; 1024px for characters/props)
    public static int MaxTextureSize { get; set; } = 1024;
    public static int CompressedGpuUploads => _compressedGpuUploads;
    public static int CpuDecodedUploads => _cpuDecodedUploads;
    private static int _compressedGpuUploads;
    private static int _cpuDecodedUploads;
    private static int _failedTextureLoads;
    private static int _lowResMipWarnings;
    private static int _glSyncFallbackLoads;
    public static int FailedTextureLoads => _failedTextureLoads;
    public static int GlSyncFallbackLoads => _glSyncFallbackLoads;
    public static ConcurrentDictionary<string, string> FailedTextureReasons { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static void RecordTextureFailure(string? path, string reason)
    {
        if (string.IsNullOrEmpty(reason)) return;
        Interlocked.Increment(ref _failedTextureLoads);
        if (FailedTextureReasons.Count < 500 && FailedTextureReasons.TryAdd(path ?? "<null>", reason))
            Serilog.Log.Warning("[TEXTURE_FAIL] {Path} ({Reason})", path, reason);
    }

    public static int Count => _textures.Count;

    public static void ResetStats()
    {
        Interlocked.Exchange(ref _compressedGpuUploads, 0);
        Interlocked.Exchange(ref _cpuDecodedUploads, 0);
        Interlocked.Exchange(ref _failedTextureLoads, 0);
        Interlocked.Exchange(ref _glSyncFallbackLoads, 0);
        FailedTextureReasons.Clear();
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
            case EPixelFormat.PF_BC4:
                glCompressed = GlCompressedRedRgtc1;
                blockBytes = 8;
                break;
            case EPixelFormat.PF_BC5:
                glCompressed = GlCompressedRgRgtc2;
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
                var mipIdx = baseIdx + lvl;
                var mip = inputTexture.GetMip(mipIdx);
                if (mip is null) break;
                if (mip.BulkData?.Data is null or { Length: 0 })
                    mip.EnsureValidBulkData(inputTexture.MipDataProvider, mipIdx);
                var raw = mip.BulkData?.Data;
                if (raw is null || raw.Length == 0) break;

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
                CompressedMips: mipList.ToArray(),
                IsSrgb: inputTexture.SRGB,
                AssetPath: inputTexture.GetPathName());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDecodeToPixels(UTexture2D inputTexture, int maxSize, out CachedDecodedPixels decoded, out string failReason)
    {
        failReason = string.Empty;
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
            try
            {
                cTex = inputTexture.Decode();
            }
            catch (Exception ex2)
            {
                failReason = $"{ex2.GetType().Name}: {ex2.Message}";
                return false;
            }
        }

        if (cTex is null && maxSize > 0)
        {
            try
            {
                cTex = inputTexture.Decode();
            }
            catch { }
        }

        if (cTex is null)
        {
            var hasAnyMipData = inputTexture.PlatformData?.Mips?.Any(m => m?.BulkData?.Data is { Length: > 0 }) == true;
            if (!hasAnyMipData)
            {
                // Cooked stub / empty mip chain (no bulk payload in pak) - fall back quietly to default texture
                return false;
            }
            failReason = "DecodeReturnedNull";
            return false;
        }
        var isNonDiff = IsNonDiffuseTexture(inputTexture);

        if (cTex.PixelFormat is EPixelFormat.PF_G8 or EPixelFormat.PF_A8)
        {
            var expectedGray = (long)cTex.Width * cTex.Height;
            if (cTex.Width <= 0 || cTex.Height <= 0 || cTex.Data is null || cTex.Data.Length < expectedGray)
            {
                failReason = $"InvalidGrayBuffer({cTex.PixelFormat},{cTex.Width}x{cTex.Height},len={cTex.Data?.Length ?? 0})";
                return false;
            }
            decoded = new CachedDecodedPixels(cTex.Width, cTex.Height, false, isNonDiff, cTex.Data, 0, null, IsGray8: true, IsSrgb: inputTexture.SRGB, AssetPath: inputTexture.GetPathName());
            return true;
        }

        if (cTex.PixelFormat is EPixelFormat.PF_R8G8B8A8 or EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_A8R8G8B8)
        {
            var expectedBytes = (long)cTex.Width * cTex.Height * 4L;
            if (cTex.Width <= 0 || cTex.Height <= 0 || cTex.Data is null || cTex.Data.Length < expectedBytes)
            {
                failReason = $"InvalidPixelBuffer({cTex.PixelFormat},{cTex.Width}x{cTex.Height},len={cTex.Data?.Length ?? 0})";
                return false;
            }
            decoded = new CachedDecodedPixels(cTex.Width, cTex.Height, cTex.PixelFormat != EPixelFormat.PF_R8G8B8A8, isNonDiff, cTex.Data, 0, null, IsSrgb: inputTexture.SRGB, AssetPath: inputTexture.GetPathName());
            return true;
        }

        using var bitmap = cTex.ToSkBitmap();
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            failReason = "SkBitmapNull";
            return false;
        }

        if (bitmap.ColorType is SKColorType.Gray8 or SKColorType.Alpha8)
        {
            var w = bitmap.Width;
            var h = bitmap.Height;
            var expectedGray = w * h;
            var grayCopy = new byte[expectedGray];
            var srcPtr = bitmap.GetPixels();
            var rowBytes = bitmap.RowBytes;
            if (rowBytes == w && bitmap.ByteCount >= expectedGray)
            {
                System.Runtime.InteropServices.Marshal.Copy(srcPtr, grayCopy, 0, expectedGray);
            }
            else
            {
                for (var y = 0; y < h; y++)
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(srcPtr, y * rowBytes), grayCopy, y * w, w);
            }
            decoded = new CachedDecodedPixels(w, h, false, isNonDiff, grayCopy, 0, null, IsGray8: true, IsSrgb: inputTexture.SRGB, AssetPath: inputTexture.GetPathName());
            return true;
        }

        if (bitmap.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
        {
            using var rgbaBmp = bitmap.Copy(SKColorType.Rgba8888);
            if (rgbaBmp is null || rgbaBmp.ByteCount < (long)bitmap.Width * bitmap.Height * 4L)
            {
                failReason = $"UnsupportedColorType({bitmap.ColorType})";
                return false;
            }
            var convCopy = new byte[rgbaBmp.ByteCount];
            System.Runtime.InteropServices.Marshal.Copy(rgbaBmp.GetPixels(), convCopy, 0, rgbaBmp.ByteCount);
            decoded = new CachedDecodedPixels(rgbaBmp.Width, rgbaBmp.Height, false, isNonDiff, convCopy, 0, null, IsSrgb: inputTexture.SRGB, AssetPath: inputTexture.GetPathName());
            return true;
        }

        var byteLen = bitmap.ByteCount;
        if (byteLen < (long)bitmap.Width * bitmap.Height * 4L)
        {
            failReason = $"InvalidPixelBuffer(Sk,{bitmap.ColorType},{bitmap.Width}x{bitmap.Height},len={byteLen})";
            return false;
        }
        var copy = new byte[byteLen];
        System.Runtime.InteropServices.Marshal.Copy(bitmap.GetPixels(), copy, 0, byteLen);
        decoded = new CachedDecodedPixels(bitmap.Width, bitmap.Height, bitmap.ColorType == SKColorType.Bgra8888, isNonDiff, copy, 0, null, IsSrgb: inputTexture.SRGB, AssetPath: inputTexture.GetPathName());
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
        else if (decoded.IsGray8)
        {
            texture = new Texture2D(decoded.Width, decoded.Height, decoded.Pixels!,
                internalFormat: InternalFormat.R8, format: PixelFormat.Red);
            Interlocked.Increment(ref _cpuDecodedUploads);
        }
        else
        {
            var glFormat = decoded.IsBgra ? PixelFormat.Bgra : PixelFormat.Rgba;
            texture = new Texture2D(decoded.Width, decoded.Height, decoded.Pixels!,
                internalFormat: InternalFormat.Rgba8, format: glFormat);
            Interlocked.Increment(ref _cpuDecodedUploads);
        }
        texture.IsSrgb = decoded.IsSrgb;
        texture.IsNonDiffuse = decoded.IsNonDiffuse;
        texture.AssetPath = decoded.AssetPath;
        texture.Generate();
        return texture;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _inflightPredecode = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shared max-size rule for non-diffuse maps (normals, specular, ORM/MRA/SRM/SMR, masks).
    /// Ensures worker Predecode and GL-thread Material/MaterialMappings always compute the exact same @256/@512 cache key!
    /// </summary>
    public static int? ResolveNonDiffuseMaxSize(string? paramName)
    {
        if (MaxTextureSize > 512 || string.IsNullOrEmpty(paramName))
            return null;
        if (paramName.Equals("N", StringComparison.OrdinalIgnoreCase)
            || paramName.Equals("S", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("Normal", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("Spec", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("Rough", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("ORM", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("MRO", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("MRA", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("SRM", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("SMR", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("OSSR", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("Opacity", StringComparison.OrdinalIgnoreCase)
            || paramName.Contains("Alpha", StringComparison.OrdinalIgnoreCase))
        {
            return 256;
        }
        return null;
    }

    public static int ResolveEffectiveMaxSize(string? texturePath, UTexture2D? inputTexture = null, int? maxSizeOverride = null)
    {
        var baseMax = maxSizeOverride ?? MaxTextureSize;
        if (baseMax <= 0 || baseMax >= 1024 || string.IsNullOrEmpty(texturePath))
            return baseMax;

        var isImpostorAtlas = texturePath.Contains("Impostor", StringComparison.OrdinalIgnoreCase)
                              || texturePath.Contains("Imposter", StringComparison.OrdinalIgnoreCase);
        var isVistaAsset = maxSizeOverride is null
                           && (texturePath.Contains("Vista", StringComparison.OrdinalIgnoreCase)
                               || texturePath.Contains("MegaWall", StringComparison.OrdinalIgnoreCase)
                               || texturePath.Contains("Background", StringComparison.OrdinalIgnoreCase)
                               || texturePath.Contains("Horizon", StringComparison.OrdinalIgnoreCase)
                               || texturePath.Contains("Mountain", StringComparison.OrdinalIgnoreCase));

        if (!isImpostorAtlas && !isVistaAsset)
            return baseMax;

        if (inputTexture is not null
            && inputTexture.Format is not (EPixelFormat.PF_DXT1 or EPixelFormat.PF_DXT5 or EPixelFormat.PF_BC4 or EPixelFormat.PF_BC5 or EPixelFormat.PF_BC7))
            return baseMax;

        return 1024;
    }

    /// <summary>
    /// Thread-safe CPU-only pre-extraction / pre-decoding on background worker threads (zero disk writes!).
    /// Tagged with waveId so double-buffered loading waves can immediately release leftover decoded buffers from finished waves.
    /// </summary>
    public static void Predecode(UTexture2D? inputTexture, int? maxSizeOverride = null, int waveId = 0)
    {
        if (inputTexture is null) return;
        var texPath = inputTexture.GetPathName();
        _textureIsSrgb[texPath] = inputTexture.SRGB;
        var maxSize = ResolveEffectiveMaxSize(texPath, inputTexture, maxSizeOverride);
        var cacheKey = $"{texPath}@{maxSize}";
        if (_textures.ContainsKey(cacheKey) || _predecoded.ContainsKey(cacheKey))
            return;
        if (!_inflightPredecode.TryAdd(cacheKey, 0))
            return;

        try
        {
            if (!TryDecodeToPixels(inputTexture, maxSize, out var decoded, out var failReason))
            {
                RecordTextureFailure(texPath, failReason);
                return;
            }

            _predecoded.TryAdd(cacheKey, decoded with { WaveId = waveId });
        }
        finally
        {
            _inflightPredecode.TryRemove(cacheKey, out _);
        }
    }

    public static Func<string, UTexture2D?>? PackageTextureLoader { get; set; }
    public static Func<string, UTextureCube?>? PackageCubeTextureLoader { get; set; }

    public static UTexture2D? TryLoadTextureByPath(string path)
    {
        if (string.IsNullOrEmpty(path) || PackageTextureLoader is null) return null;
        try { return PackageTextureLoader(path); }
        catch { return null; }
    }

    public static bool TryGetIsSrgb(string? texturePath, out bool isSrgb)
    {
        isSrgb = true;
        return !string.IsNullOrEmpty(texturePath) && _textureIsSrgb.TryGetValue(texturePath, out isSrgb);
    }

    public static bool IsCachedOrPredecoded(string? texturePath, int? maxSizeOverride = null)
    {
        if (string.IsNullOrEmpty(texturePath)) return false;
        var maxSize = ResolveEffectiveMaxSize(texturePath, null, maxSizeOverride);
        var cacheKey = $"{texturePath}@{maxSize}";
        return _textures.ContainsKey(cacheKey) || _predecoded.ContainsKey(cacheKey);
    }

    public static void ClearPredecodedForWave(int waveId)
    {
        foreach (var kv in _predecoded)
        {
            if (kv.Value.WaveId == waveId)
                _predecoded.TryRemove(kv.Key, out _);
        }
    }

    /// <summary>
    /// GL-thread fast path: returns GPU texture from RAM/_predecoded by path string WITHOUT loading UTexture2D a second time!
    /// </summary>
    public static bool TryGetOrCreateByPath(string? texturePath, bool rejectNonDiffuse, out Texture2D? result, int? maxSizeOverride = null)
    {
        result = null;
        if (string.IsNullOrEmpty(texturePath)) return false;
        var maxSize = ResolveEffectiveMaxSize(texturePath, null, maxSizeOverride);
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
        var texPath = inputTexture.GetPathName();
        _textureIsSrgb[texPath] = inputTexture.SRGB;
        var maxSize = ResolveEffectiveMaxSize(texPath, inputTexture, maxSizeOverride);
        var cacheKey = $"{texPath}@{maxSize}";
        if (_textures.TryGetValue(cacheKey, out var existingTexture))
            return existingTexture;

        if (!_predecoded.TryRemove(cacheKey, out var decoded))
        {
            Interlocked.Increment(ref _glSyncFallbackLoads);
            if (!TryDecodeToPixels(inputTexture, maxSize, out decoded, out var failReason))
            {
                RecordTextureFailure(texPath, failReason);
                return null;
            }
        }

        if (decoded.Width <= 64 && decoded.Height <= 64 && inputTexture.PlatformData is { SizeX: >= 512 } pd
            && Interlocked.Increment(ref _lowResMipWarnings) <= 5)
        {
            Serilog.Log.Warning("[LOW_RES_MIP] '{Name}' decoded at {W}x{H} (source {SW}x{SH}) — high-res Mip[0..4] bulk payloads missing from local archives (inline mip only; v={Ver})",
                inputTexture.Name, decoded.Width, decoded.Height, pd.SizeX, pd.SizeY, Core.FortniteVersionCompat.ActiveBranch);
        }

        var texture = UploadToGpu(decoded);
        texture.IsSrgb = inputTexture.SRGB;
        _textures[cacheKey] = texture;
        _textureNonDiffuse[cacheKey] = decoded.IsNonDiffuse;
        return texture;
    }

    public static Texture2D? GetOrCreateSynthetic(string cacheKey, Func<Texture2D?> factory)
    {
        if (_textures.TryGetValue(cacheKey, out var existing))
            return existing;
        var created = factory();
        if (created is null)
            return null;
        _textures[cacheKey] = created;
        _textureNonDiffuse[cacheKey] = false;
        return created;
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
        _textureIsSrgb.Clear();
        Interlocked.Exchange(ref _failedTextureLoads, 0);
        Interlocked.Exchange(ref _glSyncFallbackLoads, 0);
        FailedTextureReasons.Clear();
    }
}
