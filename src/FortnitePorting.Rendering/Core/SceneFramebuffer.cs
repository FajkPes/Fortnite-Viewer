using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Data.Textures;

namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Single-sample offscreen scene framebuffer (RGBA8 color + Depth24) with a fast GPU blit copy
/// for Water Screen-Space Reflections (SSR) & Depth Shoreline Foam, followed by a 1-pass FXAA resolve.
/// </summary>
public sealed class SceneFramebuffer
{
    private int _sceneFbo;
    private int _sceneColorTex;
    private int _sceneDepthTex;

    private int _ssrCopyFbo;
    private int _ssrColorTex;
    private int _ssrDepthTex;

    private int _emptyVao;
    private ShaderProgram? _fxaaShader;
    private bool _ready;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool IsReady => _ready && _sceneFbo != 0 && Width > 0 && Height > 0;
    public bool HasValidSsrCopy { get; private set; }
    public int SsrColorTextureHandle => _ssrColorTex;
    public int SsrDepthTextureHandle => _ssrDepthTex;

    public void EnsureSize(int width, int height)
    {
        width = Math.Max(width, 1);
        height = Math.Max(height, 1);
        if (_ready && Width == width && Height == height)
            return;

        DestroyTexturesAndFbos();
        Width = width;
        Height = height;

        if (_emptyVao == 0)
            _emptyVao = GL.GenVertexArray();

        if (_fxaaShader is null)
        {
            _fxaaShader = ShaderProgram.GetOrCreate("fxaa");
            _fxaaShader.Generate();
            _fxaaShader.Link();
        }

        // 1. Primary scene FBO (color + depth)
        _sceneFbo = GL.GenFramebuffer();
        _sceneColorTex = CreateColorTexture(width, height);
        _sceneDepthTex = CreateDepthTexture(width, height);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _sceneColorTex, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2d, _sceneDepthTex, 0);
        var statusMain = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);

        // 2. Opaque snapshot FBO for Water SSR + depth foam / refraction (blitted right before water renders)
        _ssrCopyFbo = GL.GenFramebuffer();
        _ssrColorTex = CreateColorTexture(width, height);
        _ssrDepthTex = CreateDepthTexture(width, height);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _ssrCopyFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _ssrColorTex, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2d, _ssrDepthTex, 0);
        var statusSsr = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        Texture.ResetUnitBindCache();

        _ready = statusMain == FramebufferStatus.FramebufferComplete && statusSsr == FramebufferStatus.FramebufferComplete;
        if (!_ready)
            DestroyTexturesAndFbos();
    }

    private static int CreateColorTexture(int width, int height)
    {
        var tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, tex);
        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba8, width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private static int CreateDepthTexture(int width, int height)
    {
        var tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, tex);
        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.DepthComponent24, width, height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    public bool BeginScenePass(Vector3 bgColor, int width, int height)
    {
        EnsureSize(width, height);
        HasValidSsrCopy = false;

        if (!_ready)
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            GL.Viewport(0, 0, Math.Max(width, 1), Math.Max(height, 1));
            GL.ClearColor(bgColor.X, bgColor.Y, bgColor.Z, 1f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit | ClearBufferMask.StencilBufferBit);
            return false;
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneFbo);
        GL.Viewport(0, 0, Width, Height);
        GL.ClearColor(bgColor.X, bgColor.Y, bgColor.Z, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        return true;
    }

    public void CopyOpaqueToSsrTextures()
    {
        if (!_ready) return;

        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _sceneFbo);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _ssrCopyFbo);
        GL.BlitFramebuffer(0, 0, Width, Height, 0, 0, Width, Height,
            ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit,
            BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneFbo);
        HasValidSsrCopy = true;
    }

    public void BindSsrTextures(int colorUnit, int depthUnit)
    {
        if (!HasValidSsrCopy || !_ready) return;
        GL.ActiveTexture((TextureUnit)((int)TextureUnit.Texture0 + colorUnit));
        GL.BindTexture(TextureTarget.Texture2d, _ssrColorTex);
        GL.ActiveTexture((TextureUnit)((int)TextureUnit.Texture0 + depthUnit));
        GL.BindTexture(TextureTarget.Texture2d, _ssrDepthTex);
        Texture.ResetUnitBindCache();
    }

    public void EndScenePassWithFxaa(int targetWidth, int targetHeight)
    {
        if (!_ready || _fxaaShader is null) return;

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Viewport(0, 0, Math.Max(targetWidth, 1), Math.Max(targetHeight, 1));
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.DepthMask(false);

        _fxaaShader.Use();
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2d, _sceneColorTex);
        _fxaaShader.SetUniform("uSceneTex", 0);
        var rs = Scene.CurrentRenderSettings;
        var celOn = rs.EnableCelShading && rs.ViewMode == ERenderViewMode.Lit;
        _fxaaShader.SetUniform("uCelShading", celOn ? 1 : 0);
        if (celOn)
        {
            GL.ActiveTexture(TextureUnit.Texture1);
            GL.BindTexture(TextureTarget.Texture2d, _sceneDepthTex);
            _fxaaShader.SetUniform("uDepthTex", 1);
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        _fxaaShader.SetUniform2("uInvScreenSize", new Vector2(1f / Width, 1f / Height));
        _fxaaShader.SetUniform("uOverdrawMode", rs.ViewMode == ERenderViewMode.Overdraw ? 1 : 0);

        GL.BindVertexArray(_emptyVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.BindVertexArray(0);

        GL.DepthMask(true);
        GL.Enable(EnableCap.DepthTest);
        Texture.ResetUnitBindCache();
    }

    private void DestroyTexturesAndFbos()
    {
        if (_sceneColorTex != 0) { GL.DeleteTexture(_sceneColorTex); _sceneColorTex = 0; }
        if (_sceneDepthTex != 0) { GL.DeleteTexture(_sceneDepthTex); _sceneDepthTex = 0; }
        if (_sceneFbo != 0) { GL.DeleteFramebuffer(_sceneFbo); _sceneFbo = 0; }

        if (_ssrColorTex != 0) { GL.DeleteTexture(_ssrColorTex); _ssrColorTex = 0; }
        if (_ssrDepthTex != 0) { GL.DeleteTexture(_ssrDepthTex); _ssrDepthTex = 0; }
        if (_ssrCopyFbo != 0) { GL.DeleteFramebuffer(_ssrCopyFbo); _ssrCopyFbo = 0; }

        _ready = false;
        HasValidSsrCopy = false;
    }

    public void Destroy()
    {
        DestroyTexturesAndFbos();
        if (_emptyVao != 0) { GL.DeleteVertexArray(_emptyVao); _emptyVao = 0; }
    }
}
