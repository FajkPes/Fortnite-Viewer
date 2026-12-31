namespace FortnitePorting.Rendering.Data.Textures;


public class Texture(int width, int height, TextureTarget target, InternalFormat internalFormat, PixelFormat format, PixelType pixelType) : HandleContainer
{
    private static readonly int[] _boundTextureHandles = new int[32];

    public static void ResetUnitBindCache()
    {
        Array.Clear(_boundTextureHandles, 0, _boundTextureHandles.Length);
    }

    public static void InvalidateUnit(TextureUnit unit)
    {
        var idx = (int)unit - (int)TextureUnit.Texture0;
        if ((uint)idx < (uint)_boundTextureHandles.Length)
            _boundTextureHandles[idx] = -1;
    }

    public int Width = width;
    public int Height = height;
    public TextureTarget Target = target;
    public InternalFormat InternalFormat = internalFormat;
    public PixelFormat Format = format;
    public PixelType PixelType = pixelType;
    public ulong BindlessHandle;
    public int TextureHandle => _handle;
    
    public override void Generate()
    {
        _handle = GL.GenTexture();
    }

    public override void Delete()
    {
        if (_handle == 0) return;
        Cache.BindlessTextureManager.ReleaseTextureHandle(this);
        ResetUnitBindCache();
        GL.DeleteTexture(_handle);
        _handle = 0;
    }

    public void Bind(TextureUnit unit)
    {
        var idx = (int)unit - (int)TextureUnit.Texture0;
        if ((uint)idx < (uint)_boundTextureHandles.Length)
        {
            if (_boundTextureHandles[idx] == _handle)
                return;
            _boundTextureHandles[idx] = _handle;
        }
        GL.ActiveTexture(unit);
        GL.BindTexture(Target, _handle);
    }

    public void Bind()
    {
        ResetUnitBindCache();
        GL.BindTexture(Target, _handle);
    }
}