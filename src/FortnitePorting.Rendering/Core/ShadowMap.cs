using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Data.Programs;

namespace FortnitePorting.Rendering.Core;

/// <summary>
/// High-performance 2-Cascade Shadow Map (CSM) using a single GL_TEXTURE_2D_ARRAY (2048x2048x2):
/// - Cascade 0 (Layer 0): Ultra-sharp Near Cascade (+-28m, ~2.7cm texels) centered ahead of the camera.
/// - Cascade 1 (Layer 1): Ultra-fast Long-Distance Cascade (+-280m, 560m diameter) for buildings, cliffs &amp; trees.
/// </summary>
public sealed class ShadowMap
{
    public const int Resolution = 2048;
    public const int ShadowTextureUnitIndex = 15;
    public static Vector3 SunDirection { get; set; } = Vector3.Normalize(new Vector3(0.55f, 0.78f, 0.45f));

    private int _fboNear;
    private int _fboFar;
    private int _depthTexArray;
    private bool _initialized;

    public ShaderProgram ShadowShader { get; private set; } = null!;
    public Matrix4 LightSpaceMatrix { get; private set; } = Matrix4.Identity;
    public Matrix4 FarLightSpaceMatrix { get; private set; } = Matrix4.Identity;
    private Vector3 _nearCenter;
    private Vector3 _farCenter;
    private bool _isWorldScene;
    private float _nearHalfExtent = 28f;
    private float _farHalfExtent = 280f;
    public bool HasFarCascade { get; private set; } = true;
    public float ActiveFarShadowDistance => HasFarCascade ? _farHalfExtent : _nearHalfExtent;

    public bool IsReady => _initialized && _depthTexArray != 0;

    public float GetCascadeHalfExtent(int cascadeIndex, bool isWorldScene) =>
        !isWorldScene ? 10f : (cascadeIndex == 0 ? _nearHalfExtent : _farHalfExtent);

    public Vector3 GetCascadeCenter(int cascadeIndex) =>
        cascadeIndex == 0 ? _nearCenter : _farCenter;

    public void EnsureInitialized()
    {
        if (_initialized) return;

        ShadowShader = ShaderProgram.GetOrCreate("shadow");
        ShadowShader.Generate();
        ShadowShader.Link();

        _depthTexArray = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2dArray, _depthTexArray);
        GL.TexImage3D(TextureTarget.Texture2dArray, 0, InternalFormat.DepthComponent24,
            Resolution, Resolution, 2, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);

        // Hardware 2x2 bilinear PCF comparison (sampler2DArrayShadow): 2x-4x faster & smoother penumbras!
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureCompareMode, (int)TextureCompareMode.CompareRefToTexture);
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureCompareFunc, (int)DepthFunction.Lequal);
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToBorder);
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToBorder);
        unsafe
        {
            float* border = stackalloc float[4] { 1.0f, 1.0f, 1.0f, 1.0f };
            GL.TexParameterfv(TextureTarget.Texture2dArray, TextureParameterName.TextureBorderColor, border);
        }

        _fboNear = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fboNear);
        GL.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, _depthTexArray, 0, 0);
        GL.DrawBuffer(DrawBufferMode.None);
        GL.ReadBuffer(ReadBufferMode.None);

        _fboFar = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fboFar);
        GL.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, _depthTexArray, 0, 1);
        GL.DrawBuffer(DrawBufferMode.None);
        GL.ReadBuffer(ReadBufferMode.None);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2dArray, 0);

        _initialized = true;
    }

    private static Matrix4 BuildSnappedOrtho(Vector3 target, float halfExtent, float lightDist, float zFar)
    {
        var up = MathF.Abs(Vector3.Dot(SunDirection, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var tempView = Matrix4.LookAt(target + SunDirection * lightDist, target, up);

        // Texel-snap target in light space so shadows never crawl or swim while moving!
        var texelSize = (halfExtent * 2f) / Resolution;
        var targetLs = new Vector4(target, 1f) * tempView;
        targetLs.X = MathF.Floor(targetLs.X / texelSize) * texelSize;
        targetLs.Y = MathF.Floor(targetLs.Y / texelSize) * texelSize;
        var invView = tempView.Inverted();
        var snappedTarget = (targetLs * invView).Xyz;

        var lightView = Matrix4.LookAt(snappedTarget + SunDirection * lightDist, snappedTarget, up);
        var lightProj = Matrix4.CreateOrthographicOffCenter(-halfExtent, halfExtent, -halfExtent, halfExtent, 1f, zFar);
        return lightView * lightProj;
    }

    public void UpdateNearCascade(CameraComponent camera, bool isWorldScene, Vector3? sceneCenter = null, float sceneRadius = 0f)
    {
        _isWorldScene = isWorldScene;
        if (!isWorldScene)
        {
            _nearHalfExtent = sceneRadius > 0.1f ? Math.Clamp(sceneRadius * 1.45f, 1.8f, 12f) : 5f;
            _nearCenter = sceneCenter ?? Vector3.Zero;
            var studioLightDist = MathF.Max(_nearHalfExtent * 3.5f, 12f);
            var studioZFar = studioLightDist * 2.5f;
            LightSpaceMatrix = BuildSnappedOrtho(_nearCenter, _nearHalfExtent, studioLightDist, studioZFar);
            return;
        }

        // Symmetric 360-degree camera-centered cascade: pure camera rotation triggers 0 shadow rebuilds!
        var camHeight = MathF.Max(camera.WorldPosition.Y, 0f);
        _nearHalfExtent = Math.Clamp(44f + camHeight * 0.14f, 44f, 84f);
        _nearCenter = camera.WorldPosition;
        LightSpaceMatrix = BuildSnappedOrtho(_nearCenter, _nearHalfExtent, 280f, 680f);
    }

    public void UpdateFarCascade(CameraComponent camera, bool isWorldScene, float farShadowDistance = 560f)
    {
        if (!isWorldScene || farShadowDistance <= 1f)
        {
            HasFarCascade = false;
            _farHalfExtent = _nearHalfExtent;
            _farCenter = _nearCenter;
            FarLightSpaceMatrix = LightSpaceMatrix;
            return;
        }

        HasFarCascade = true;
        var camHeight = MathF.Max(camera.WorldPosition.Y, 0f);
        _farHalfExtent = Math.Clamp(farShadowDistance + camHeight * 0.20f, 60f, 1600f);
        // Symmetric 360-degree camera-centered far cascade: zero rebuild hitches on rapid camera turns!
        _farCenter = camera.WorldPosition;
        var lightDist = MathF.Max(380f, _farHalfExtent * 1.15f);
        var zFar = lightDist * 2.4f;
        FarLightSpaceMatrix = BuildSnappedOrtho(_farCenter, _farHalfExtent, lightDist, zFar);
    }

    private int _prevFbo;
    private int _prevW;
    private int _prevH;

    public void BeginPass(int cascadeIndex, int prevFbo, int prevWidth, int prevHeight)
    {
        EnsureInitialized();
        _prevFbo = prevFbo;
        _prevW = Math.Max(prevWidth, 1);
        _prevH = Math.Max(prevHeight, 1);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, cascadeIndex == 0 ? _fboNear : _fboFar);
        GL.Viewport(0, 0, Resolution, Resolution);
        GL.Clear(ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.PolygonOffsetFill);
        // Slightly stronger offset for non-world lobbies/studios prevents diagonal shadow-acne striping on flat floors/pads.
        if (cascadeIndex == 0)
        {
            if (_isWorldScene) GL.PolygonOffset(1.1f, 1.8f);
            else GL.PolygonOffset(1.85f, 2.85f);
        }
        else
            GL.PolygonOffset(1.8f, 3.0f);
    }

    public void EndPass()
    {
        GL.Disable(EnableCap.PolygonOffsetFill);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _prevFbo);
        GL.Viewport(0, 0, _prevW, _prevH);
    }

    public void BindShadowTexture()
    {
        if (!_initialized || _depthTexArray == 0) return;
        GL.ActiveTexture(TextureUnit.Texture0 + ShadowTextureUnitIndex);
        GL.BindTexture(TextureTarget.Texture2dArray, _depthTexArray);
    }

    public void Destroy()
    {
        if (!_initialized) return;
        if (_depthTexArray != 0) GL.DeleteTexture(_depthTexArray);
        if (_fboNear != 0) GL.DeleteFramebuffer(_fboNear);
        if (_fboFar != 0) GL.DeleteFramebuffer(_fboFar);
        _depthTexArray = 0;
        _fboNear = 0;
        _fboFar = 0;
        _initialized = false;
    }
}
