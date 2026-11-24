namespace FortnitePorting.Rendering.Data.Textures;

public class Texture2D : Texture
{
    public readonly record struct CompressedMip(int Width, int Height, byte[] Data);

    private byte[]? _pixels;
    private IntPtr _nativePixels;
    private CompressedMip[]? _compressedMips;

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
    }

    public override void Generate()
    {
        base.Generate();

        Bind();
        if (_compressedMips is { Length: > 0 } mips)
        {
            for (var lvl = 0; lvl < mips.Length; lvl++)
            {
                var mip = mips[lvl];
                GL.CompressedTexImage2D(Target, lvl, InternalFormat, mip.Width, mip.Height, 0, mip.Data.Length, mip.Data);
            }
            _compressedMips = null; // Free CPU mip references immediately after GPU upload!
            GL.TexParameteri(Target, TextureParameterName.TextureBaseLevel, 0);
            GL.TexParameteri(Target, TextureParameterName.TextureMaxLevel, mips.Length - 1);
        }
        else
        {
            if (_nativePixels != IntPtr.Zero)
            {
                GL.TexImage2D(Target, 0, InternalFormat, Width, Height, 0, Format, PixelType, _nativePixels);
                _nativePixels = IntPtr.Zero;
            }
            else if (_pixels is not null)
            {
                GL.TexImage2D(Target, 0, InternalFormat, Width, Height, 0, Format, PixelType, _pixels);
                _pixels = null; // Free managed CPU pixel buffer immediately after GPU upload
            }

            // Full hardware mipmap hierarchy down to 1x1 (eliminates distant water/terrain moire & saves GPU texture cache bandwidth!)
            GL.TexParameteri(Target, TextureParameterName.TextureBaseLevel, 0);
            GL.GenerateMipmap(TextureTarget.Texture2d);
        }

        GL.TexParameteri(Target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameteri(Target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameterf(Target, (TextureParameterName)0x84FE /* GL_TEXTURE_MAX_ANISOTROPY */, 8.0f);

        GL.TexParameteri(Target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameteri(Target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
    }
}
