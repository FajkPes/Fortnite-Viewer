namespace FortnitePorting.Rendering.Data.Textures;

public class Texture2D : Texture
{
    public readonly record struct CompressedMip(int Width, int Height, byte[] Data);

    private static float? _maxSupportedAnisotropy;
    private static float MaxSupportedAnisotropy
    {
        get
        {
            if (_maxSupportedAnisotropy.HasValue) return _maxSupportedAnisotropy.Value;
            try
            {
                var max = 1.0f;
                GL.GetFloat((GetPName)0x84FF /* GL_MAX_TEXTURE_MAX_ANISOTROPY */, out max);
                _maxSupportedAnisotropy = Math.Clamp(max, 1.0f, 16.0f);
            }
            catch
            {
                _maxSupportedAnisotropy = 1.0f;
            }
            return _maxSupportedAnisotropy.Value;
        }
    }

    private byte[]? _pixels;
    private IntPtr _nativePixels;
    private CompressedMip[]? _compressedMips;
    public bool IsLowSaturation { get; private set; }
    public float AverageSrgbLuma { get; private set; } = 0.5f;
    public int MipCount { get; private set; } = 1;
    public bool IsSrgb { get; set; }
    public bool IsNonDiffuse { get; set; }
    public string AssetPath { get; set; } = string.Empty;
    public string DebugName
    {
        get => !string.IsNullOrEmpty(_debugName) ? _debugName : ShortNameFromPath(AssetPath);
        set => _debugName = value ?? string.Empty;
    }
    private string _debugName = string.Empty;

    private static string ShortNameFromPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        var name = slash >= 0 ? path[(slash + 1)..] : path;
        var dot = name.IndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    public Texture2D(
        int width,
        int height,
        byte[] pixels,
        InternalFormat internalFormat = InternalFormat.Rgba,
        PixelFormat format = PixelFormat.Rgba,
        PixelType pixelType = PixelType.UnsignedByte
    ) : base(width, height, TextureTarget.Texture2d, internalFormat, format, pixelType)
    {
        _pixels = pixels;
        if (format == PixelFormat.Red)
        {
            IsLowSaturation = true;
            AverageSrgbLuma = 0.5f;
        }
        else
        {
            (IsLowSaturation, AverageSrgbLuma) = AnalyzeRgbaChromaAndLuma(pixels, format);
        }
    }

    private static (bool IsLowSat, float AvgLuma) AnalyzeRgbaChromaAndLuma(byte[]? pixels, PixelFormat format)
    {
        if (pixels is null || pixels.Length < 16) return (false, 0.5f);
        var isBgra = format == PixelFormat.Bgra;
        var pixelCount = pixels.Length / 4;
        var step = Math.Max(1, pixelCount / 512);
        var relSatSum = 0f;
        var lumaSum = 0f;
        var samples = 0;
        for (var i = 0; i < pixelCount; i += step)
        {
            var o = i * 4;
            if (pixels[o + 3] < 40) continue;
            int r = isBgra ? pixels[o + 2] : pixels[o];
            int g = pixels[o + 1];
            int b = isBgra ? pixels[o] : pixels[o + 2];
            var max = Math.Max(r, Math.Max(g, b));
            if (max < 20) continue;
            var min = Math.Min(r, Math.Min(g, b));
            relSatSum += (max - min) / (float)max;
            lumaSum += (0.299f * r + 0.587f * g + 0.114f * b) / 255f;
            samples++;
        }
        if (samples < 4) return (false, 0.5f);
        return (relSatSum / samples < 0.34f, lumaSum / samples);
    }

    private static ulong ReadBits128(ulong lo, ulong hi, int bitOffset, int bitCount)
    {
        if (bitCount <= 0) return 0;
        var mask = bitCount >= 64 ? ulong.MaxValue : ((1UL << bitCount) - 1UL);
        if (bitOffset >= 64)
            return (hi >> (bitOffset - 64)) & mask;
        if (bitOffset + bitCount <= 64)
            return (lo >> bitOffset) & mask;
        var loBits = 64 - bitOffset;
        return ((lo >> bitOffset) | (hi << loBits)) & mask;
    }

    private static (bool IsLowSat, float AvgLuma) AnalyzeCompressedChromaAndLuma(InternalFormat fmt, CompressedMip[]? mips)
    {
        if (fmt == (InternalFormat)0x8DBB) return (true, 0.5f); // BC4 single-channel grayscale
        if (mips is null || mips.Length == 0) return (false, 0.5f);
        // BC1 (0x83F0/0x83F1/0x8C4C/0x8C4D) = 8 bytes/block (color endpoints at +0..+3)
        // BC3 (0x83F3/0x8C4F) = 16 bytes/block (alpha at +0..+7, color endpoints at +8..+11)
        // BC7 (0x8E8C/0x8E8D) = 16 bytes/block (modes 0..7)
        var rawFmt = (int)fmt;
        var data = mips[0].Data;
        var relSatSum = 0f;
        var lumaSum = 0f;
        var samples = 0;

        if (rawFmt is 0x8E8C or 0x8E8D)
        {
            var blockCount = data.Length / 16;
            if (blockCount == 0) return (false, 0.5f);
            var step = Math.Max(1, blockCount / 512);
            Span<int> rEp = stackalloc int[6];
            Span<int> gEp = stackalloc int[6];
            Span<int> bEp = stackalloc int[6];
            Span<int> aEp = stackalloc int[4];
            for (var b = 0; b < blockCount; b += step)
            {
                var off = b * 16;
                var lo = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(off, 8));
                var hi = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(off + 8, 8));
                var modeByte = (int)(lo & 0xFF);
                if (modeByte == 0) continue; // invalid/reserved BC7 block
                var mode = System.Numerics.BitOperations.TrailingZeroCount((uint)modeByte);
                int epCount = 0, rgbBits = 0, alphaBits = 0, pBits = 0, bitPos = mode + 1;
                var sharedP = false;
                switch (mode)
                {
                    case 0: bitPos += 4; epCount = 6; rgbBits = 4; pBits = 6; break;
                    case 1: bitPos += 6; epCount = 4; rgbBits = 6; pBits = 2; sharedP = true; break;
                    case 2: bitPos += 6; epCount = 6; rgbBits = 5; break;
                    case 3: bitPos += 6; epCount = 4; rgbBits = 7; pBits = 4; break;
                    case 4: bitPos += 3; epCount = 2; rgbBits = 5; alphaBits = 6; break;
                    case 5: bitPos += 2; epCount = 2; rgbBits = 7; alphaBits = 8; break;
                    case 6: epCount = 2; rgbBits = 7; alphaBits = 7; pBits = 2; break;
                    case 7: bitPos += 6; epCount = 4; rgbBits = 5; alphaBits = 5; pBits = 4; break;
                    default: continue;
                }
                for (var i = 0; i < epCount; i++) { rEp[i] = (int)ReadBits128(lo, hi, bitPos, rgbBits); bitPos += rgbBits; }
                for (var i = 0; i < epCount; i++) { gEp[i] = (int)ReadBits128(lo, hi, bitPos, rgbBits); bitPos += rgbBits; }
                for (var i = 0; i < epCount; i++) { bEp[i] = (int)ReadBits128(lo, hi, bitPos, rgbBits); bitPos += rgbBits; }
                if (alphaBits > 0)
                {
                    for (var i = 0; i < epCount; i++) { aEp[i] = (int)ReadBits128(lo, hi, bitPos, alphaBits); bitPos += alphaBits; }
                }
                var rgbShift = 8 - rgbBits - (pBits > 0 ? 1 : 0);
                var alphaShift = alphaBits > 0 ? 8 - alphaBits - (pBits > 0 && mode is 6 or 7 ? 1 : 0) : 0;
                for (var i = 0; i < epCount; i++)
                {
                    int p = 0;
                    if (pBits > 0)
                    {
                        var pIdx = sharedP ? (i >> 1) : i;
                        p = (int)ReadBits128(lo, hi, bitPos + pIdx, 1);
                    }
                    int r, g, bl, a = 255;
                    if (pBits > 0)
                    {
                        var totalBits = rgbBits + 1;
                        r = ((rEp[i] << 1) | p) << (8 - totalBits);
                        g = ((gEp[i] << 1) | p) << (8 - totalBits);
                        bl = ((bEp[i] << 1) | p) << (8 - totalBits);
                        r |= r >> totalBits;
                        g |= g >> totalBits;
                        bl |= bl >> totalBits;
                        if (alphaBits > 0)
                        {
                            var aTotal = alphaBits + 1;
                            a = ((aEp[i] << 1) | p) << (8 - aTotal);
                            a |= a >> aTotal;
                        }
                    }
                    else
                    {
                        r = (rEp[i] << rgbShift) | (rEp[i] >> (rgbBits - rgbShift));
                        g = (gEp[i] << rgbShift) | (gEp[i] >> (rgbBits - rgbShift));
                        bl = (bEp[i] << rgbShift) | (bEp[i] >> (rgbBits - rgbShift));
                        if (alphaBits > 0)
                            a = (aEp[i] << alphaShift) | (aEp[i] >> (alphaBits - alphaShift));
                    }
                    if (a < 40) continue;
                    var max = Math.Max(r, Math.Max(g, bl));
                    if (max < 20) continue;
                    var min = Math.Min(r, Math.Min(g, bl));
                    relSatSum += (max - min) / (float)max;
                    lumaSum += (0.299f * r + 0.587f * g + 0.114f * bl) / 255f;
                    samples++;
                }
            }
            if (samples < 8) return (false, 0.5f);
            return (relSatSum / samples < 0.34f, lumaSum / samples);
        }

        int blockBytes, colorOff;
        var isBc3 = false;
        if (rawFmt is 0x83F0 or 0x83F1 or 0x8C4C or 0x8C4D) { blockBytes = 8; colorOff = 0; }
        else if (rawFmt is 0x83F3 or 0x8C4F) { blockBytes = 16; colorOff = 8; isBc3 = true; }
        else return (false, 0.5f);

        var dxtBlockCount = data.Length / blockBytes;
        if (dxtBlockCount == 0) return (false, 0.5f);
        var dxtStep = Math.Max(1, dxtBlockCount / 1024);
        for (var b = 0; b < dxtBlockCount; b += dxtStep)
        {
            var blockStart = b * blockBytes;
            if (isBc3 && blockStart + 1 < data.Length && data[blockStart] < 40 && data[blockStart + 1] < 40)
                continue; // skip fully transparent alpha blocks
            var off = blockStart + colorOff;
            if (off + 3 >= data.Length) break;
            for (var ep = 0; ep < 2; ep++)
            {
                var c = data[off + ep * 2] | (data[off + ep * 2 + 1] << 8);
                var r5 = ((c >> 11) & 31) * 255 / 31;
                var g6 = ((c >> 5) & 63) * 255 / 63;
                var b5 = (c & 31) * 255 / 31;
                var max = Math.Max(r5, Math.Max(g6, b5));
                if (max < 20) continue;
                var min = Math.Min(r5, Math.Min(g6, b5));
                relSatSum += (max - min) / (float)max;
                lumaSum += (0.299f * r5 + 0.587f * g6 + 0.114f * b5) / 255f;
                samples++;
            }
        }
        if (samples < 8) return (false, 0.5f);
        return (relSatSum / samples < 0.34f, lumaSum / samples);
    }

    public Texture2D(
        int width,
        int height,
        IntPtr nativePixels,
        InternalFormat internalFormat = InternalFormat.Rgba,
        PixelFormat format = PixelFormat.Rgba,
        PixelType pixelType = PixelType.UnsignedByte
    ) : base(width, height, TextureTarget.Texture2d, internalFormat, format, pixelType)
    {
        _nativePixels = nativePixels;
    }

    public Texture2D(
        int width,
        int height,
        InternalFormat compressedInternalFormat,
        CompressedMip[] compressedMips
    ) : base(width, height, TextureTarget.Texture2d, compressedInternalFormat, PixelFormat.Rgba, PixelType.UnsignedByte)
    {
        _compressedMips = compressedMips;
        (IsLowSaturation, AverageSrgbLuma) = AnalyzeCompressedChromaAndLuma(compressedInternalFormat, compressedMips);
    }

    public override unsafe void Generate()
    {
        base.Generate();

        Bind();
        if (_compressedMips is { Length: > 0 } mips)
        {
            var uploadedMips = 0;
            for (var lvl = 0; lvl < mips.Length; lvl++)
            {
                var mip = mips[lvl];
                if (mip.Width < 4 || mip.Height < 4 || mip.Data is not { Length: > 0 })
                    break;
                fixed (byte* ptr = mip.Data)
                    GL.CompressedTexImage2D(Target, lvl, InternalFormat, mip.Width, mip.Height, 0, mip.Data.Length, (IntPtr)ptr);
                uploadedMips++;
            }
            _compressedMips = null; // Free CPU mip references immediately after GPU upload!
            if (uploadedMips == 0)
            {
                var fallback = stackalloc byte[4] { 255, 255, 255, 255 };
                GL.TexImage2D(Target, 0, InternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, (IntPtr)fallback);
                GL.TexParameteri(Target, TextureParameterName.TextureBaseLevel, 0);
                GL.TexParameteri(Target, TextureParameterName.TextureMaxLevel, 0);
            }
            else
            {
                MipCount = uploadedMips;
                GL.TexParameteri(Target, TextureParameterName.TextureBaseLevel, 0);
                GL.TexParameteri(Target, TextureParameterName.TextureMaxLevel, uploadedMips - 1);
            }
            // Single-channel BC4 (GL_COMPRESSED_RED_RGTC1 = 0x8DBB): swizzle R -> (R, R, R, R) so grayscale & opacity masks sample identically to RGBA8!
            if (InternalFormat == (InternalFormat)0x8DBB)
            {
                const int glRed = 0x1903;
                GL.TexParameteri(Target, TextureParameterName.TextureSwizzleR, glRed);
                GL.TexParameteri(Target, TextureParameterName.TextureSwizzleG, glRed);
                GL.TexParameteri(Target, TextureParameterName.TextureSwizzleB, glRed);
                GL.TexParameteri(Target, TextureParameterName.TextureSwizzleA, glRed);
            }
        }
        else
        {
            var uploaded = false;
            var bytesPerPixel = Format == PixelFormat.Red ? 1L : 4L;
            if (_nativePixels != IntPtr.Zero && Width > 0 && Height > 0)
            {
                if (Format == PixelFormat.Red)
                    GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 1);
                GL.TexImage2D(Target, 0, InternalFormat, Width, Height, 0, Format, PixelType, _nativePixels);
                if (Format == PixelFormat.Red)
                {
                    GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 4);
                    const int glRed = 0x1903;
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleR, glRed);
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleG, glRed);
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleB, glRed);
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleA, glRed);
                }
                _nativePixels = IntPtr.Zero;
                uploaded = true;
            }
            else if (_pixels is not null && Width > 0 && Height > 0 && _pixels.Length >= (long)Width * Height * bytesPerPixel)
            {
                if (Format == PixelFormat.Red)
                    GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 1);
                fixed (byte* ptr = _pixels)
                    GL.TexImage2D(Target, 0, InternalFormat, Width, Height, 0, Format, PixelType, (IntPtr)ptr);
                if (Format == PixelFormat.Red)
                {
                    GL.PixelStorei(PixelStoreParameter.UnpackAlignment, 4);
                    const int glRed = 0x1903;
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleR, glRed);
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleG, glRed);
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleB, glRed);
                    GL.TexParameteri(Target, TextureParameterName.TextureSwizzleA, glRed);
                }
                _pixels = null; // Free managed CPU pixel buffer immediately after GPU upload
                uploaded = true;
            }
            else
            {
                _pixels = null;
                var fallback = stackalloc byte[4] { 255, 255, 255, 255 };
                GL.TexImage2D(Target, 0, InternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, (IntPtr)fallback);
            }

            // Full hardware mipmap hierarchy down to 1x1 (eliminates distant water/terrain moire & saves GPU texture cache bandwidth!)
            GL.TexParameteri(Target, TextureParameterName.TextureBaseLevel, 0);
            if (uploaded)
            {
                GL.GenerateMipmap(TextureTarget.Texture2d);
                MipCount = Math.Max(1, 1 + (int)MathF.Floor(MathF.Log2(Math.Max(Width, Height))));
            }
            else
            {
                GL.TexParameteri(Target, TextureParameterName.TextureMaxLevel, 0);
                MipCount = 1;
            }
        }

        GL.TexParameteri(Target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameteri(Target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        // Smart anisotropic filtering: 8x on large diffuse/character maps (>=512px),
        // 2x on non-diffuse maps (normals/spec/ORM/masks) & smaller world textures to cut GPU texture bandwidth.
        if (Width > 32 && Height > 32)
        {
            var desiredAniso = (!IsNonDiffuse && Width >= 512 && Height >= 512) ? 8.0f : 2.0f;
            GL.TexParameterf(Target, (TextureParameterName)0x84FE /* GL_TEXTURE_MAX_ANISOTROPY */, Math.Min(desiredAniso, MaxSupportedAnisotropy));
        }

        GL.TexParameteri(Target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameteri(Target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
    }

    public unsafe byte[]? ReadRgba8Pixels()
    {
        if (TextureHandle == 0 || Width <= 0 || Height <= 0) return null;
        var buf = new byte[Width * Height * 4];
        GL.BindTexture(TextureTarget.Texture2d, TextureHandle);
        fixed (byte* ptr = buf)
            GL.GetTexImage(TextureTarget.Texture2d, 0, PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
        return buf;
    }

    public readonly record struct SnapshotTextureData(
        int Width,
        int Height,
        InternalFormat InternalFormat,
        PixelFormat Format,
        PixelType PixelType,
        bool IsCompressed,
        bool IsSrgb,
        bool IsNonDiffuse,
        string AssetPath,
        string DebugName,
        CompressedMip[]? CompressedMips,
        byte[]? RawPixels);

    public static bool IsCompressedInternalFormat(InternalFormat fmt)
    {
        var raw = (int)fmt;
        return raw is 0x83F0 or 0x83F1 or 0x83F2 or 0x83F3 // DXT1/3/5
                   or 0x8C4C or 0x8C4D or 0x8C4E or 0x8C4F // SRGB DXT1/3/5
                   or 0x8DBB or 0x8DBC or 0x8DBD or 0x8DBE // BC4 / BC5
                   or 0x8E8C or 0x8E8D or 0x8E8E or 0x8E8F; // BC7 / BC6H
    }

    public unsafe bool TryCaptureForSnapshot(out SnapshotTextureData data)
    {
        data = default;
        if (TextureHandle == 0 || Width <= 0 || Height <= 0)
            return false;

        GL.BindTexture(TextureTarget.Texture2d, TextureHandle);
        var isComp = IsCompressedInternalFormat(InternalFormat);
        if (isComp)
        {
            var mipCount = Math.Max(1, MipCount);
            var list = new List<CompressedMip>(mipCount);
            Span<int> tmp = stackalloc int[1];
            for (var lvl = 0; lvl < mipCount; lvl++)
            {
                GL.GetTexLevelParameteri(TextureTarget.Texture2d, lvl, GetTextureParameter.TextureWidth, tmp);
                var mw = tmp[0];
                GL.GetTexLevelParameteri(TextureTarget.Texture2d, lvl, GetTextureParameter.TextureHeight, tmp);
                var mh = tmp[0];
                if (mw < 4 || mh < 4) break;
                GL.GetTexLevelParameteri(TextureTarget.Texture2d, lvl, (GetTextureParameter)0x86A0 /* GL_TEXTURE_COMPRESSED_IMAGE_SIZE */, tmp);
                var sizeBytes = tmp[0];
                if (sizeBytes <= 0) break;
                var mipBuf = new byte[sizeBytes];
                fixed (byte* ptr = mipBuf)
                    GL.GetCompressedTexImage(TextureTarget.Texture2d, lvl, (IntPtr)ptr);
                list.Add(new CompressedMip(mw, mh, mipBuf));
            }
            if (list.Count == 0)
                return false;

            data = new SnapshotTextureData(
                Width, Height, InternalFormat, Format, PixelType,
                IsCompressed: true, IsSrgb, IsNonDiffuse,
                AssetPath ?? string.Empty, _debugName ?? string.Empty,
                list.ToArray(), null);
            return true;
        }

        // Uncompressed texture: preserve single-channel Red (1 B/px) or linear-stored RGBA8 (4 B/px)
        // Matching TextureCache.cs: shaders perform sRGB->linear manually, so NEVER promote Rgba8 to Srgb8Alpha8!
        var saveFormat = Format == PixelFormat.Red ? PixelFormat.Red : PixelFormat.Rgba;
        var saveInternal = Format == PixelFormat.Red ? InternalFormat.R8 : InternalFormat.Rgba8;
        var bpp = saveFormat == PixelFormat.Red ? 1 : 4;
        var pxBuf = new byte[checked(Width * Height * bpp)];
        if (saveFormat == PixelFormat.Red)
            GL.PixelStorei(PixelStoreParameter.PackAlignment, 1);
        fixed (byte* ptr = pxBuf)
            GL.GetTexImage(TextureTarget.Texture2d, 0, saveFormat, PixelType.UnsignedByte, ptr);
        if (saveFormat == PixelFormat.Red)
            GL.PixelStorei(PixelStoreParameter.PackAlignment, 4);

        data = new SnapshotTextureData(
            Width, Height, saveInternal, saveFormat, PixelType.UnsignedByte,
            IsCompressed: false, IsSrgb, IsNonDiffuse,
            AssetPath ?? string.Empty, _debugName ?? string.Empty,
            null, pxBuf);
        return true;
    }

    public static Texture2D CreateFromSnapshot(in SnapshotTextureData data)
    {
        Texture2D tex;
        if (data.IsCompressed && data.CompressedMips is { Length: > 0 })
        {
            tex = new Texture2D(data.Width, data.Height, data.InternalFormat, data.CompressedMips);
        }
        else
        {
            tex = new Texture2D(data.Width, data.Height, data.RawPixels ?? [], data.InternalFormat, data.Format, data.PixelType);
        }
        tex.IsSrgb = data.IsSrgb;
        tex.IsNonDiffuse = data.IsNonDiffuse;
        tex.AssetPath = data.AssetPath;
        tex.DebugName = data.DebugName;
        return tex;
    }
}
