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
    public static readonly Vector3 SunDirection = Vector3.Normalize(new Vector3(0.55f, 0.78f, 0.45f));

    private int _fboNear;
    private int _fboFar;
    private int _depthTexArray;
    private bool _initialized;

    public ShaderProgram ShadowShader { get; private set; } = null!;
    public Matrix4 LightSpaceMatrix { get; private set; } = Matrix4.Identity;
    public Matrix4 FarLightSpaceMatrix { get; private set; } = Matrix4.Identity;
    private Vector3 _nearCenter;
    private Vector3 _farCenter;
    private float _nearHalfExtent = 28f;
    private float _farHalfExtent = 280f;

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

        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2dArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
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
        var up = Vector3.UnitY;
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

    public void UpdateNearCascade(CameraComponent camera, bool isWorldScene)
    {
        if (!isWorldScene)
        {
            _nearHalfExtent = 10f;
            _nearCenter = Vector3.Zero;
            LightSpaceMatrix = BuildSnappedOrtho(_nearCenter, _nearHalfExtent, 35f, 90f);
            return;
        }

        // Scale near cascade gently with camera altitude so ground-level view is razor-sharp (+-28m = 2.7cm texels!)
        var camHeight = MathF.Max(camera.WorldPosition.Y, 0f);
        _nearHalfExtent = Math.Clamp(28f + camHeight * 0.14f, 28f, 65f);
        var fwd = camera.Forward;
        var horizFwd = new Vector3(fwd.X, 0f, fwd.Z);
        if (horizFwd.LengthSquared > 0.001f)
            horizFwd.Normalize();
        _nearCenter = camera.WorldPosition + horizFwd * (_nearHalfExtent * 0.45f);
        LightSpaceMatrix = BuildSnappedOrtho(_nearCenter, _nearHalfExtent, 260f, 620f);
    }

    public void UpdateFarCascade(CameraComponent camera, bool isWorldScene)
    {
        if (!isWorldScene)
        {
            _farHalfExtent = 10f;
            _farCenter = Vector3.Zero;
            FarLightSpaceMatrix = LightSpaceMatrix;
            return;
        }

        var camHeight = MathF.Max(camera.WorldPosition.Y, 0f);
        _farHalfExtent = Math.Clamp(260f + camHeight * 0.45f, 260f, 420f);
        _farCenter = camera.WorldPosition;
        FarLightSpaceMatrix = BuildSnappedOrtho(_farCenter, _farHalfExtent, 420f, 1100f);
    }

    private int _prevFbo;

    public void BeginPass(int cascadeIndex, out int[] prevViewport)
    {
        EnsureInitialized();
        prevViewport = new int[4];
        GL.GetInteger(GetPName.Viewport, prevViewport);
        _prevFbo = GL.GetInteger(GetPName.DrawFramebufferBinding);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, cascadeIndex == 0 ? _fboNear : _fboFar);
        GL.Viewport(0, 0, Resolution, Resolution);
        GL.Clear(ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.PolygonOffsetFill);
        // Tighter polygon offset on Near Cascade 0 (eliminates peter-panning) & slightly stronger on Far Cascade 1
        if (cascadeIndex == 0)
            GL.PolygonOffset(1.1f, 1.8f);
        else
            GL.PolygonOffset(1.8f, 3.0f);

        ShadowShader.Use();
        ShadowShader.SetMatrix4("uLightSpaceMatrix", cascadeIndex == 0 ? LightSpaceMatrix : FarLightSpaceMatrix);
    }

    public void EndPass(int[] prevViewport)
    {
        GL.Disable(EnableCap.PolygonOffsetFill);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _prevFbo);
        GL.Viewport(prevViewport[0], prevViewport[1], prevViewport[2], prevViewport[3]);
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
