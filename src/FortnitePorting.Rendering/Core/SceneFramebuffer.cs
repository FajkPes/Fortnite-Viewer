using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Data.Textures;

namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Offscreen scene framebuffer (RGBA16F linear HDR with RGBA8 fallback + Depth32F) with a fast GPU blit copy
/// for Water Screen-Space Reflections (SSR) & Depth Shoreline Foam, followed by deferred HDR Bloom, Contact Shadows,
/// single-pass ACES filmic tonemapping, and FXAA resolve.
/// </summary>
public sealed class SceneFramebuffer
{
    private int _sceneFbo;
    private int _sceneColorTex;
    private int _sceneDepthTex;
    private bool _isHdrFormat;

    private int _ssrCopyFbo;
    private int _ssrColorTex;
    private int _ssrDepthTex;

    // Lazy quarter-res Bloom & Anamorphic Glare Streak FBOs (0 VRAM & 0.00ms GPU cost when Post-Process is OFF!)
    private int _bloomFboA;
    private int _bloomTexA;
    private int _bloomFboB;
    private int _bloomTexB;
    private int _bloomMip1Fbo;
    private int _bloomMip1Tex;
    private int _bloomMip1W;
    private int _bloomMip1H;
    private int _bloomMip2Fbo;
    private int _bloomMip2Tex;
    private int _bloomMip2W;
    private int _bloomMip2H;
    private int _bloomMip3Fbo;
    private int _bloomMip3Tex;
    private int _bloomMip3W;
    private int _bloomMip3H;
    private int _streakFbo;
    private int _streakTex;
    private int _bloomW;
    private int _bloomH;
    private ShaderProgram? _bloomExtractShader;
    private ShaderProgram? _bloomBlurShader;

    // Lazy half-res bilateral-blurred SSAO FBOs (0 VRAM & 0.00ms GPU cost when AO is OFF!)
    private int _aoFboA;
    private int _aoTexA;
    private int _aoFboB;
    private int _aoTexB;
    private int _aoW;
    private int _aoH;
    private ShaderProgram? _ssaoShader;
    private ShaderProgram? _ssaoBlurShader;

    private int _emptyVao;
    private ShaderProgram? _fxaaShader;
    private bool _ready;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int SsrWidth { get; private set; }
    public int SsrHeight { get; private set; }
    public int SceneFboHandle => _sceneFbo;
    public bool IsReady => _ready && _sceneFbo != 0 && Width > 0 && Height > 0;
    public bool IsHdrReady => IsReady && _isHdrFormat;
    public bool HasValidSsrCopy { get; private set; }
    public int SceneDepthTextureHandle => _sceneDepthTex;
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

        // 1. Primary scene FBO (RGBA16F linear HDR + 32-bit float depth; auto-fallback to RGBA8 if driver rejects HalfFloat RT)
        _sceneFbo = GL.GenFramebuffer();
        _isHdrFormat = true;
        _sceneColorTex = CreateColorTexture(width, height, hdr: true);
        _sceneDepthTex = CreateDepthTexture(width, height);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _sceneColorTex, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2d, _sceneDepthTex, 0);
        var statusMain = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (statusMain != FramebufferStatus.FramebufferComplete)
        {
            GL.DeleteTexture(_sceneColorTex);
            _isHdrFormat = false;
            _sceneColorTex = CreateColorTexture(width, height, hdr: false);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _sceneColorTex, 0);
            statusMain = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        }

        // 2. SSR copy FBO is lazily allocated at HALF resolution on first CopyOpaqueToSsrTextures() call:
        //    4x less blit bandwidth, 4x less VRAM, and 4x better L2 cache hit rate during water SSR raymarch!
        SsrWidth = Math.Max(1, width / 2);
        SsrHeight = Math.Max(1, height / 2);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        Texture.ResetUnitBindCache();

        _ready = statusMain == FramebufferStatus.FramebufferComplete;
        if (!_ready)
            DestroyTexturesAndFbos();
    }

    private bool EnsureSsrTargets()
    {
        if (!_ready) return false;
        if (_ssrCopyFbo != 0 && _ssrColorTex != 0 && _ssrDepthTex != 0)
            return true;

        SsrWidth = Math.Max(1, Width / 2);
        SsrHeight = Math.Max(1, Height / 2);
        _ssrCopyFbo = GL.GenFramebuffer();
        _ssrColorTex = CreateColorTexture(SsrWidth, SsrHeight, hdr: _isHdrFormat);
        _ssrDepthTex = CreateDepthTexture(SsrWidth, SsrHeight);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _ssrCopyFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _ssrColorTex, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2d, _ssrDepthTex, 0);
        var statusSsr = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneFbo);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        Texture.ResetUnitBindCache();
        if (statusSsr != FramebufferStatus.FramebufferComplete)
        {
            if (_ssrColorTex != 0) { GL.DeleteTexture(_ssrColorTex); _ssrColorTex = 0; }
            if (_ssrDepthTex != 0) { GL.DeleteTexture(_ssrDepthTex); _ssrDepthTex = 0; }
            if (_ssrCopyFbo != 0) { GL.DeleteFramebuffer(_ssrCopyFbo); _ssrCopyFbo = 0; }
            return false;
        }
        return true;
    }

    private static int CreateColorTexture(int width, int height, bool hdr)
    {
        var tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, tex);
        if (hdr)
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba16f, width, height, 0, PixelFormat.Rgba, PixelType.HalfFloat, IntPtr.Zero);
        else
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
        // 32-bit float depth gives huge precision for 0.02m-0.08m near clip planes on 12km islands with ZERO Z-fighting!
        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.DepthComponent32f, width, height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private static int CreateBloomTexture(int width, int height)
    {
        var tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, tex);
        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba16f, width, height, 0, PixelFormat.Rgba, PixelType.HalfFloat, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private bool EnsureBloomTargets()
    {
        var bw = Math.Max(Width / 4, 2);
        var bh = Math.Max(Height / 4, 2);
        if (_bloomFboA != 0 && _bloomW == bw && _bloomH == bh)
            return true;

        DestroyBloomTargets();
        _bloomW = bw;
        _bloomH = bh;

        if (_bloomExtractShader is null)
        {
            _bloomExtractShader = ShaderProgram.GetOrCreate("fxaa", "bloom_extract");
            _bloomExtractShader.Generate();
            _bloomExtractShader.Link();
        }
        if (_bloomBlurShader is null)
        {
            _bloomBlurShader = ShaderProgram.GetOrCreate("fxaa", "bloom_blur");
            _bloomBlurShader.Generate();
            _bloomBlurShader.Link();
        }

        static (int Fbo, int Tex) MakeTarget(int w, int h)
        {
            var fbo = GL.GenFramebuffer();
            var tex = CreateBloomTexture(w, h);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, tex, 0);
            return (fbo, tex);
        }

        (_bloomFboA, _bloomTexA) = MakeTarget(bw, bh);
        (_bloomFboB, _bloomTexB) = MakeTarget(bw, bh);
        _bloomMip1W = Math.Max(bw / 2, 2);
        _bloomMip1H = Math.Max(bh / 2, 2);
        _bloomMip2W = Math.Max(_bloomMip1W / 2, 2);
        _bloomMip2H = Math.Max(_bloomMip1H / 2, 2);
        _bloomMip3W = Math.Max(_bloomMip2W / 2, 2);
        _bloomMip3H = Math.Max(_bloomMip2H / 2, 2);
        (_bloomMip1Fbo, _bloomMip1Tex) = MakeTarget(_bloomMip1W, _bloomMip1H);
        (_bloomMip2Fbo, _bloomMip2Tex) = MakeTarget(_bloomMip2W, _bloomMip2H);
        (_bloomMip3Fbo, _bloomMip3Tex) = MakeTarget(_bloomMip3W, _bloomMip3H);
        (_streakFbo, _streakTex) = MakeTarget(bw, bh);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        return true;
    }

    private void DestroyBloomTargets()
    {
        if (_bloomTexA != 0) { GL.DeleteTexture(_bloomTexA); _bloomTexA = 0; }
        if (_bloomFboA != 0) { GL.DeleteFramebuffer(_bloomFboA); _bloomFboA = 0; }
        if (_bloomTexB != 0) { GL.DeleteTexture(_bloomTexB); _bloomTexB = 0; }
        if (_bloomFboB != 0) { GL.DeleteFramebuffer(_bloomFboB); _bloomFboB = 0; }
        if (_bloomMip1Tex != 0) { GL.DeleteTexture(_bloomMip1Tex); _bloomMip1Tex = 0; }
        if (_bloomMip1Fbo != 0) { GL.DeleteFramebuffer(_bloomMip1Fbo); _bloomMip1Fbo = 0; }
        if (_bloomMip2Tex != 0) { GL.DeleteTexture(_bloomMip2Tex); _bloomMip2Tex = 0; }
        if (_bloomMip2Fbo != 0) { GL.DeleteFramebuffer(_bloomMip2Fbo); _bloomMip2Fbo = 0; }
        if (_bloomMip3Tex != 0) { GL.DeleteTexture(_bloomMip3Tex); _bloomMip3Tex = 0; }
        if (_bloomMip3Fbo != 0) { GL.DeleteFramebuffer(_bloomMip3Fbo); _bloomMip3Fbo = 0; }
        if (_streakTex != 0) { GL.DeleteTexture(_streakTex); _streakTex = 0; }
        if (_streakFbo != 0) { GL.DeleteFramebuffer(_streakFbo); _streakFbo = 0; }
        _bloomW = 0;
        _bloomH = 0;
    }

    private bool EnsureAoTargets()
    {
        var aw = Math.Max(Width / 2, 2);
        var ah = Math.Max(Height / 2, 2);
        if (_aoFboA != 0 && _aoW == aw && _aoH == ah)
            return true;

        DestroyAoTargets();
        _aoW = aw;
        _aoH = ah;

        if (_ssaoShader is null)
        {
            _ssaoShader = ShaderProgram.GetOrCreate("fxaa", "ssao");
            _ssaoShader.Generate();
            _ssaoShader.Link();
        }
        if (_ssaoBlurShader is null)
        {
            _ssaoBlurShader = ShaderProgram.GetOrCreate("fxaa", "ssao_blur");
            _ssaoBlurShader.Generate();
            _ssaoBlurShader.Link();
        }

        static (int Fbo, int Tex) MakeR8Target(int w, int h)
        {
            var fbo = GL.GenFramebuffer();
            var tex = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2d, tex);
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.R8, w, h, 0, PixelFormat.Red, PixelType.UnsignedByte, IntPtr.Zero);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, tex, 0);
            return (fbo, tex);
        }

        (_aoFboA, _aoTexA) = MakeR8Target(aw, ah);
        (_aoFboB, _aoTexB) = MakeR8Target(aw, ah);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        return true;
    }

    private void DestroyAoTargets()
    {
        if (_aoTexA != 0) { GL.DeleteTexture(_aoTexA); _aoTexA = 0; }
        if (_aoFboA != 0) { GL.DeleteFramebuffer(_aoFboA); _aoFboA = 0; }
        if (_aoTexB != 0) { GL.DeleteTexture(_aoTexB); _aoTexB = 0; }
        if (_aoFboB != 0) { GL.DeleteFramebuffer(_aoFboB); _aoFboB = 0; }
        _aoW = 0;
        _aoH = 0;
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
        GL.Disable(EnableCap.ScissorTest);
        GL.DepthMask(true);
        GL.Viewport(0, 0, Width, Height);
        if (_isHdrFormat && Scene.CurrentRenderSettings.ViewMode == ERenderViewMode.Lit)
        {
            GL.ClearColor(
                MathF.Pow(Math.Clamp(bgColor.X, 0f, 1f), 2.2f),
                MathF.Pow(Math.Clamp(bgColor.Y, 0f, 1f), 2.2f),
                MathF.Pow(Math.Clamp(bgColor.Z, 0f, 1f), 2.2f),
                1f);
        }
        else
        {
            GL.ClearColor(bgColor.X, bgColor.Y, bgColor.Z, 1f);
        }
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        return true;
    }

    public void CopyOpaqueToSsrTextures()
    {
        if (!_ready || !EnsureSsrTargets()) return;

        GpuProfiler.MarkPassStart(EGpuPass.SsrBlit);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _sceneFbo);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _ssrCopyFbo);
        GL.BlitFramebuffer(0, 0, Width, Height, 0, 0, SsrWidth, SsrHeight,
            ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit,
            BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _sceneFbo);
        HasValidSsrCopy = true;
        GpuProfiler.MarkPassEnd(EGpuPass.SsrBlit);
    }

    public void BindSsrTextures(int colorUnit, int depthUnit)
    {
        if (!HasValidSsrCopy || !_ready) return;
        GL.ActiveTexture((TextureUnit)((int)TextureUnit.Texture0 + colorUnit));
        GL.BindTexture(TextureTarget.Texture2d, _ssrColorTex);
        Texture.InvalidateUnit((TextureUnit)((int)TextureUnit.Texture0 + colorUnit));
        GL.ActiveTexture((TextureUnit)((int)TextureUnit.Texture0 + depthUnit));
        GL.BindTexture(TextureTarget.Texture2d, _ssrDepthTex);
        Texture.InvalidateUnit((TextureUnit)((int)TextureUnit.Texture0 + depthUnit));
    }

    public void EndScenePassWithFxaa(int targetWidth, int targetHeight, int destFbo = 0)
    {
        if (!_ready || _fxaaShader is null) return;

        var rs = Scene.CurrentRenderSettings;
        var dstW = Math.Max(targetWidth, 1);
        var dstH = Math.Max(targetHeight, 1);
        // Fast zero-shader direct blit in Wireframe mode: keeps wireframe lines razor-sharp and skips FXAA+AO!
        if (rs.ViewMode == ERenderViewMode.Wireframe)
        {
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _sceneFbo);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, destFbo);
            GL.BlitFramebuffer(0, 0, Width, Height, 0, 0, dstW, dstH,
                ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, destFbo);
            return;
        }

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.DepthMask(false);

        var atm = Scene.EffectiveAtmosphere;
        var hdrActive = _isHdrFormat && rs.ViewMode == ERenderViewMode.Lit;
        var ppv = (!rs.LegacyLightingAndPostProcess && Scene.ActiveSceneEnvironment is { HasPostProcess: true } extractedEnv) ? extractedEnv : null;
        var autoSunBloom = rs.EnablePostProcess && rs.ViewMode == ERenderViewMode.Lit && (
            (rs.IsWorldScene && (atm.SunBloomBoost > 0.25f || rs.AtmosphereQuality == EAtmosphereQuality.Volumetric))
            || (hdrActive && rs.IsLobbyScene));
        var effBloomStrength = !rs.EnablePostProcess ? 0f : (ppv is not null
            ? Math.Clamp(ppv.BloomIntensity * (hdrActive ? 0.48f : 0.55f), 0f, 1.25f)
            : rs.BloomStrength);
        var effBloomThresh = ppv is not null
            ? (hdrActive ? (rs.IsLobbyScene ? MathF.Max(ppv.BloomThreshold, 0.96f) : MathF.Max(ppv.BloomThreshold, 1.05f)) : ppv.BloomThreshold)
            : rs.BloomThreshold;
        var effStreaks = rs.EnablePostProcess ? rs.GlareStreaksStrength : 0f;
        var runPost = rs.EnablePostProcess
                      && rs.ViewMode == ERenderViewMode.Lit
                      && (effBloomStrength > 0.001f || effStreaks > 0.001f || autoSunBloom);
        var bloomReady = false;
        var runBloom = runPost && effBloomStrength > 0.001f;
        var runStreaks = runPost && effStreaks > 0.001f;
        if ((runBloom || runStreaks) && EnsureBloomTargets() && _bloomExtractShader is not null && _bloomBlurShader is not null)
        {
            GpuProfiler.MarkPassStart(EGpuPass.Bloom);
            GL.BindVertexArray(_emptyVao);
            GL.Viewport(0, 0, _bloomW, _bloomH);

            // 1. Bright-pass extract into _bloomFboA
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFboA);
            _bloomExtractShader.Use();
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2d, _sceneColorTex);
            _bloomExtractShader.SetUniform("uSceneTex", 0);
            _bloomExtractShader.SetUniform2("uInvSrcSize", new Vector2(1f / Width, 1f / Height));
            _bloomExtractShader.SetUniform("uThreshold", Math.Clamp(effBloomThresh, 0.25f, 2.0f));
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

            // 2. Anamorphic horizontal glare streaks from raw bright-pass into _streakFbo
            if (runStreaks)
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _streakFbo);
                _bloomBlurShader.Use();
                GL.BindTexture(TextureTarget.Texture2d, _bloomTexA);
                _bloomBlurShader.SetUniform("uSrcTex", 0);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1f / _bloomW, 0f));
                _bloomBlurShader.SetUniform("uMode", 1);
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
            }

            // 3. UE5-style 4-level Dual-Kawase pyramid bloom (1/4 -> 1/8 -> 1/16 -> 1/32 -> additive tent upsample)
            //    Creates wide, silky luminous wrap around sunlit curves, clothing edges, snow crests & glowing lips!
            if (runBloom)
            {
                _bloomBlurShader.Use();
                _bloomBlurShader.SetUniform("uSrcTex", 0);

                // Downsample chain (uMode = 2)
                _bloomBlurShader.SetUniform("uMode", 2);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomMip1Fbo);
                GL.Viewport(0, 0, _bloomMip1W, _bloomMip1H);
                GL.BindTexture(TextureTarget.Texture2d, _bloomTexA);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1.0f / _bloomW, 1.0f / _bloomH));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomMip2Fbo);
                GL.Viewport(0, 0, _bloomMip2W, _bloomMip2H);
                GL.BindTexture(TextureTarget.Texture2d, _bloomMip1Tex);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1.0f / _bloomMip1W, 1.0f / _bloomMip1H));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomMip3Fbo);
                GL.Viewport(0, 0, _bloomMip3W, _bloomMip3H);
                GL.BindTexture(TextureTarget.Texture2d, _bloomMip2Tex);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1.0f / _bloomMip2W, 1.0f / _bloomMip2H));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

                // Additive 9-tap tent upsample chain (uMode = 3, weighted 0.55 per level inside shader)
                GL.Enable(EnableCap.Blend);
                GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
                _bloomBlurShader.SetUniform("uMode", 3);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomMip2Fbo);
                GL.Viewport(0, 0, _bloomMip2W, _bloomMip2H);
                GL.BindTexture(TextureTarget.Texture2d, _bloomMip3Tex);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1.0f / _bloomMip3W, 1.0f / _bloomMip3H));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomMip1Fbo);
                GL.Viewport(0, 0, _bloomMip1W, _bloomMip1H);
                GL.BindTexture(TextureTarget.Texture2d, _bloomMip2Tex);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1.0f / _bloomMip2W, 1.0f / _bloomMip2H));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFboA);
                GL.Viewport(0, 0, _bloomW, _bloomH);
                GL.BindTexture(TextureTarget.Texture2d, _bloomMip1Tex);
                _bloomBlurShader.SetUniform2("uStep", new Vector2(1.0f / _bloomMip1W, 1.0f / _bloomMip1H));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

                GL.Disable(EnableCap.Blend);
            }

            bloomReady = true;
            GpuProfiler.MarkPassEnd(EGpuPass.Bloom);
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, destFbo);
        GL.Viewport(0, 0, dstW, dstH);

        _fxaaShader.Use();
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2d, _sceneColorTex);
        _fxaaShader.SetUniform("uSceneTex", 0);
        var celOn = rs.EnableCelShading && rs.ViewMode == ERenderViewMode.Lit;
        var aoOn = rs.EnableAmbientOcclusion && rs.ViewMode is ERenderViewMode.Lit or ERenderViewMode.Solid;
        var underwaterDepth = (rs.IsWorldScene && rs.ShowWater && rs.ViewMode == ERenderViewMode.Lit)
            ? MathF.Max(Scene.ActiveUnderwaterDepth, (Scene.LastActiveCamera is { } uwCam ? MathF.Max(0f, rs.WaterLevel - uwCam.WorldPosition.Y) : 0f))
            : 0f;
        var activeWaterSurfaceY = Scene.ActiveUnderwaterDepth > 0.02f ? Scene.ActiveWaterSurfaceY : rs.WaterLevel;
        var underwaterIsSlurp = Scene.ActiveUnderwaterDepth > 0.02f && Scene.ActiveUnderwaterIsSlurp;
        var raysStrength = (rs.IsWorldScene && rs.ViewMode == ERenderViewMode.Lit && atm.NightFactor < 0.72f)
            ? (rs.EnablePostProcess ? rs.GodRaysStrength : (rs.AtmosphereQuality == EAtmosphereQuality.Volumetric ? 0.45f : 0f))
            : 0f;
        var raysOn = raysStrength > 0.005f;
        var vigStrength = ppv is not null
            ? (rs.ViewMode == ERenderViewMode.Lit ? Math.Clamp(ppv.VignetteIntensity, 0f, 1f) : 0f)
            : ((rs.EnablePostProcess && rs.ViewMode == ERenderViewMode.Lit) ? Math.Clamp(rs.VignetteStrength, 0f, 1f) : 0f);
        var projYScale = 1.428f; // fallback ~70° vFOV
        if (Scene.LastActiveCamera is { } aoCam && !aoCam.UseOrthographic)
        {
            var fovDeg = Math.Clamp(rs.CameraFov, 10f, 120f);
            projYScale = 1f / MathF.Max(MathF.Tan(MathHelper.DegreesToRadians(fovDeg) * 0.5f), 0.05f);
        }

        // Half-res edge-preserving bilateral-blurred SSAO pass (melts IGN speckling into silky soft contact shadows!)
        var aoReady = false;
        if (aoOn && rs.AmbientOcclusionStrength > 0.01f && EnsureAoTargets() && _ssaoShader is not null && _ssaoBlurShader is not null)
        {
            GpuProfiler.MarkPassStart(EGpuPass.Ssao);
            GL.BindVertexArray(_emptyVao);
            GL.Viewport(0, 0, _aoW, _aoH);

            // 1. Half-res slope-invariant 1/z Horizon AO -> _aoFboA
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _aoFboA);
            _ssaoShader.Use();
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2d, _sceneColorTex);
            _ssaoShader.SetUniform("uSceneTex", 0);
            GL.ActiveTexture(TextureUnit.Texture1);
            GL.BindTexture(TextureTarget.Texture2d, _sceneDepthTex);
            _ssaoShader.SetUniform("uDepthTex", 1);
            _ssaoShader.SetUniform2("uInvScreenSize", new Vector2(1f / Width, 1f / Height));
            _ssaoShader.SetUniform2("uNearFar", Scene.ActiveNearFar);
            _ssaoShader.SetUniform("uProjYScale", projYScale);
            _ssaoShader.SetUniform("uIsWorldScene", rs.IsWorldScene ? 1 : 0);
            _ssaoShader.SetUniform("uEnableFoliageAo", rs.EnableFoliageAmbientOcclusion ? 1 : 0);
            _ssaoShader.SetUniform("uEnableGrassAo", rs.EnableGrassAmbientOcclusion ? 1 : 0);
            _ssaoShader.SetUniform("uEnableCropAo", rs.EnableCropAmbientOcclusion ? 1 : 0);
            _ssaoShader.SetUniform("uAoStrength", rs.AmbientOcclusionStrength);
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

            // 2. Separable bilateral H blur (_aoTexA -> _aoFboB)
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _aoFboB);
            _ssaoBlurShader.Use();
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2d, _aoTexA);
            _ssaoBlurShader.SetUniform("uAoTex", 0);
            GL.ActiveTexture(TextureUnit.Texture1);
            GL.BindTexture(TextureTarget.Texture2d, _sceneDepthTex);
            _ssaoBlurShader.SetUniform("uDepthTex", 1);
            _ssaoBlurShader.SetUniform2("uStepUv", new Vector2(1f / _aoW, 0f));
            _ssaoBlurShader.SetUniform2("uNearFar", Scene.ActiveNearFar);
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

            // 3. Separable bilateral V blur (_aoTexB -> _aoFboA)
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _aoFboA);
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2d, _aoTexB);
            _ssaoBlurShader.SetUniform2("uStepUv", new Vector2(0f, 1f / _aoH));
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, destFbo);
            GL.Viewport(0, 0, dstW, dstH);
            _fxaaShader.Use();
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2d, _sceneColorTex);
            aoReady = true;
            GpuProfiler.MarkPassEnd(EGpuPass.Ssao);
        }

        _fxaaShader.SetUniform("uHdrActive", hdrActive ? 1 : 0);
        var contactShadowsOn = hdrActive && rs.EnableShadows && rs.EnableContactShadows && rs.ContactShadowStrength > 0.005f && Scene.LastActiveCamera is not null;
        _fxaaShader.SetUniform("uEnableContactShadows", contactShadowsOn ? 1 : 0);
        _fxaaShader.SetUniform("uContactShadowStrength", Math.Clamp(rs.ContactShadowStrength, 0f, 0.90f));
        _fxaaShader.SetUniform("uContactShadowDistScale", Math.Clamp(rs.ContactShadowDistanceScale, 0.25f, 2.5f));
        _fxaaShader.SetUniform("uCelShading", celOn ? 1 : 0);
        _fxaaShader.SetUniform("uEnableAo", aoReady ? 1 : 0);
        _fxaaShader.SetUniform("uEnableFoliageAo", rs.EnableFoliageAmbientOcclusion ? 1 : 0);
        _fxaaShader.SetUniform("uEnableGrassAo", rs.EnableGrassAmbientOcclusion ? 1 : 0);
        _fxaaShader.SetUniform("uEnableCropAo", rs.EnableCropAmbientOcclusion ? 1 : 0);
        _fxaaShader.SetUniform("uAoStrength", rs.AmbientOcclusionStrength);
        if (aoReady)
        {
            GL.ActiveTexture(TextureUnit.Texture4);
            GL.BindTexture(TextureTarget.Texture2d, _aoTexA);
            _fxaaShader.SetUniform("uAoTex", 4);
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        _fxaaShader.SetUniform("uProjYScale", projYScale);
        _fxaaShader.SetUniform("uIsWorldScene", rs.IsWorldScene ? 1 : 0);
        _fxaaShader.SetUniform("uIsLobbyScene", rs.IsLobbyScene ? 1 : 0);
        var hasLut = rs.ViewMode == ERenderViewMode.Lit && Scene.ActiveColorGradingLut is not null && Scene.ActiveLutStrength > 0.005f;
        _fxaaShader.SetUniform("uHasColorLut", hasLut ? 1 : 0);
        _fxaaShader.SetUniform("uLutStrength", hasLut ? Scene.ActiveLutStrength : 0f);
        if (hasLut)
        {
            var lutUnit = TextureUnit.Texture0 + Scene.ColorGradingLutUnitIndex;
            GL.ActiveTexture(lutUnit);
            GL.BindTexture(TextureTarget.Texture2d, Scene.ActiveColorGradingLut!.TextureHandle);
            FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(lutUnit);
            _fxaaShader.SetUniform("uColorLutTex", Scene.ColorGradingLutUnitIndex);
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        _fxaaShader.SetUniform("uUnderwaterDepth", underwaterDepth);
        _fxaaShader.SetUniform("uUnderwaterIsSlurp", underwaterIsSlurp ? 1 : 0);
        _fxaaShader.SetUniform("uNightFactor", atm.NightFactor);
        _fxaaShader.SetUniform2("uNearFar", Scene.ActiveNearFar);
        if ((underwaterDepth > 0.03f || contactShadowsOn) && Scene.LastActiveCamera is { } matCam)
        {
            var vp = matCam.ViewMatrix() * matCam.ProjectionMatrix();
            if (MathF.Abs(vp.Determinant) > 1e-8f)
            {
                var invVp = Matrix4.Invert(vp);
                _fxaaShader.SetMatrix4("uViewProj", vp);
                _fxaaShader.SetMatrix4("uInvViewProj", invVp);
            }
            if (contactShadowsOn)
            {
                var keyDir = rs.IsWorldScene && atm.SunDirection.LengthSquared > 0.001f
                    ? Vector3.Normalize(atm.SunDirection)
                    : Vector3.Normalize(ShadowMap.SunDirection);
                _fxaaShader.SetUniform3("uKeyLightDir", keyDir);
            }
            _fxaaShader.SetUniform("uWaterLevel", activeWaterSurfaceY);
        }
        if (celOn || aoOn || raysOn || contactShadowsOn || underwaterDepth > 0.03f)
        {
            GL.ActiveTexture(TextureUnit.Texture1);
            GL.BindTexture(TextureTarget.Texture2d, _sceneDepthTex);
            _fxaaShader.SetUniform("uDepthTex", 1);
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        _fxaaShader.SetUniform("uEnablePostProcess", bloomReady ? 1 : 0);
        _fxaaShader.SetUniform("uBloomStrength", (bloomReady && runBloom) ? effBloomStrength : 0f);
        _fxaaShader.SetUniform("uGlareStreaksStrength", (bloomReady && runStreaks) ? effStreaks : 0f);
        _fxaaShader.SetUniform("uGodRaysStrength", raysStrength);
        _fxaaShader.SetUniform("uVignetteStrength", vigStrength);
        _fxaaShader.SetUniform("uVolumetricMode", raysOn ? 1 : 0);
        if (raysOn && Scene.LastActiveCamera is { } cam)
        {
            var sunDir = atm.SunDirection.LengthSquared > 0.001f ? Vector3.Normalize(atm.SunDirection) : Vector3.UnitY;
            var facing = Vector3.Dot(cam.Forward, sunDir);
            if (facing > 0.05f)
            {
                var farWorld = cam.WorldPosition + sunDir * 8000f;
                var clip = new Vector4(farWorld, 1f) * cam.ViewMatrix() * cam.ProjectionMatrix();
                if (clip.W > 0.01f)
                {
                    var uv = (clip.Xy / clip.W) * 0.5f + new Vector2(0.5f);
                    _fxaaShader.SetUniform3("uSunScreenPos", new Vector3(uv.X, uv.Y, Math.Clamp((facing - 0.05f) * 1.4f, 0f, 1f)));
                }
                else
                {
                    _fxaaShader.SetUniform3("uSunScreenPos", Vector3.Zero);
                }
            }
            else
            {
                _fxaaShader.SetUniform3("uSunScreenPos", Vector3.Zero);
            }
            _fxaaShader.SetUniform3("uSunTint", atm.SunColor);
        }
        else
        {
            _fxaaShader.SetUniform3("uSunScreenPos", Vector3.Zero);
        }
        _fxaaShader.SetUniform("uRainStrength", rs.IsWorldScene && rs.ViewMode == ERenderViewMode.Lit ? atm.RainStrength : 0f);
        _fxaaShader.SetUniform("uClockSec", rs.AtmosphereClockSec);
        if (bloomReady)
        {
            GL.ActiveTexture(TextureUnit.Texture2);
            GL.BindTexture(TextureTarget.Texture2d, _bloomTexA);
            _fxaaShader.SetUniform("uBloomTex", 2);
            GL.ActiveTexture(TextureUnit.Texture3);
            GL.BindTexture(TextureTarget.Texture2d, _streakTex);
            _fxaaShader.SetUniform("uStreakTex", 3);
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        var activeColorGrade = rs.ViewMode == ERenderViewMode.Lit
            ? (celOn
                ? new Vector3(rs.CelBrightness, rs.CelContrast, rs.CelSaturation)
                : new Vector3(
                    rs.NormalBrightness * (rs.UseCustomEnvLighting ? rs.CustomExposureGain : 1f) * (ppv is not null ? Math.Clamp(MathF.Pow(2f, ppv.AutoExposureBias * 0.4f), 0.72f, 1.45f) : 1f),
                    rs.NormalContrast * (rs.UseCustomEnvLighting ? rs.CustomContrast : 1f),
                    rs.NormalSaturation * (rs.UseCustomEnvLighting ? rs.CustomSaturation : 1f)))
            : Vector3.One;
        _fxaaShader.SetUniform3("uColorGrade", activeColorGrade);
        var useScenePpv = ppv is not null && rs.ViewMode == ERenderViewMode.Lit && !celOn;
        _fxaaShader.SetUniform("uUseScenePpv", useScenePpv ? 1 : 0);
        if (useScenePpv && ppv is not null)
        {
            _fxaaShader.SetUniform3("uPpvGain", ppv.ColorGain);
            _fxaaShader.SetUniform3("uPpvGamma", ppv.ColorGamma);
            _fxaaShader.SetUniform3("uPpvContrast", ppv.ColorContrast);
            _fxaaShader.SetUniform3("uPpvSaturation", ppv.ColorSaturation);
            _fxaaShader.SetUniform3("uPpvOffset", ppv.ColorOffset);
            _fxaaShader.SetUniform4("uPpvFilm", new Vector4(ppv.FilmSlope, ppv.FilmToe, ppv.FilmShoulder, ppv.FilmWhiteClip));
        }
        _fxaaShader.SetUniform2("uInvScreenSize", new Vector2(1f / Width, 1f / Height));
        _fxaaShader.SetUniform("uOverdrawMode", rs.ViewMode == ERenderViewMode.Overdraw ? 1 : 0);

        GL.BindVertexArray(_emptyVao);
        GpuProfiler.MarkPassStart(EGpuPass.PostProcess);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.BindVertexArray(0);
        GpuProfiler.MarkPassEnd(EGpuPass.PostProcess);

        GL.DepthMask(true);
        GL.Enable(EnableCap.DepthTest);
        Texture.InvalidateUnit(TextureUnit.Texture0);
        Texture.InvalidateUnit(TextureUnit.Texture1);
        Texture.InvalidateUnit(TextureUnit.Texture2);
        Texture.InvalidateUnit(TextureUnit.Texture3);
        Texture.InvalidateUnit(TextureUnit.Texture4);
    }

    private void DestroyTexturesAndFbos()
    {
        DestroyBloomTargets();
        DestroyAoTargets();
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
