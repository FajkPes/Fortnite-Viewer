using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Renderers;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace FortnitePorting.Rendering.Systems;

public partial class MeshRenderSystem
{
    private void DisposePlanarReflectionResources()
    {
        if (_planarReflFbo != 0)
        {
            try { GL.DeleteFramebuffer(_planarReflFbo); } catch { }
            _planarReflFbo = 0;
        }
        if (_planarReflTex != 0)
        {
            try { GL.DeleteTexture(_planarReflTex); } catch { }
            _planarReflTex = 0;
        }
        if (_planarReflDepthRbo != 0)
        {
            try { GL.DeleteRenderbuffer(_planarReflDepthRbo); } catch { }
            _planarReflDepthRbo = 0;
        }
        _planarReflW = 0;
        _planarReflH = 0;
        Scene.ActivePlanarReflTex = 0;
    }

    private bool EnsurePlanarReflectionFbo(int targetW, int targetH)
    {
        if (_planarReflFbo != 0 && _planarReflTex != 0 && _planarReflW == targetW && _planarReflH == targetH)
            return true;

        DisposePlanarReflectionResources();
        _planarReflW = targetW;
        _planarReflH = targetH;

        _planarReflFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _planarReflFbo);

        var useHdr = Scene.IsHdrActive;
        _planarReflTex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, _planarReflTex);
        if (useHdr)
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba16f, targetW, targetH, 0, PixelFormat.Rgba, PixelType.HalfFloat, IntPtr.Zero);
        else
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba8, targetW, targetH, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _planarReflTex, 0);

        _planarReflDepthRbo = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _planarReflDepthRbo);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, targetW, targetH);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _planarReflDepthRbo);

        var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != FramebufferStatus.FramebufferComplete && useHdr)
        {
            GL.BindTexture(TextureTarget.Texture2d, _planarReflTex);
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba8, targetW, targetH, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
            status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        }
        if (status != FramebufferStatus.FramebufferComplete)
        {
            DisposePlanarReflectionResources();
            return false;
        }
        return true;
    }

    /// <summary>
    /// Universal single-pass horizontal planar reflection for non-world Lobby scenes containing
    /// IsPlanarReflective discs (e.g. M_Lobby_Pad_Floating). Reflects the real 4K backplate,
    /// characters, sidekicks, candy canes, trees, presents and mist at half resolution (~0.25 ms).
    /// </summary>
    public void RenderPlanarReflectionPass(CameraComponent mainCam)
    {
        Scene.ActivePlanarReflTex = 0;
        var entries = _entries;
        if (entries.Length == 0) return;

        var hasAny = false;
        var planeY = float.MinValue;
        for (var i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.IsShadowProxy || IsEntryHidden(i) || !HasPlanarReflectiveMat(e.StaticRenderer)) continue;
            hasAny = true;
            if (e.BoundsMax.Y > planeY) planeY = e.BoundsMax.Y;
        }
        if (!hasAny || mainCam.WorldPosition.Y <= planeY + 0.02f) return;

        var prevFbo = Scene.ActiveSceneFramebuffer is { IsReady: true } fb ? fb.SceneFboHandle : 0;
        var srcW = Scene.ActiveSceneFramebuffer is { IsReady: true } fbW ? fbW.Width : 1280;
        var srcH = Scene.ActiveSceneFramebuffer is { IsReady: true } fbH ? fbH.Height : 720;
        var reflW = Math.Clamp(srcW / 2, 128, 960);
        var reflH = Math.Clamp(srcH / 2, 128, 540);
        if (!EnsurePlanarReflectionFbo(reflW, reflH))
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
            GL.Viewport(0, 0, srcW, srcH);
            return;
        }

        var prevCull = GL.IsEnabled(EnableCap.CullFace);
        var prevBlend = GL.IsEnabled(EnableCap.Blend);
        var prevDepth = GL.IsEnabled(EnableCap.DepthTest);
        var prevFrameId = MeshRenderer.ActiveFrameId;
        var prevCachedView = MeshRenderer.CachedViewMatrix;
        var prevCachedProj = MeshRenderer.CachedProjectionMatrix;

        var camPos = mainCam.WorldPosition;
        var camFwd = mainCam.Forward;
        if (_mirrorCam.Actor is null) _mirrorCam.Actor = _mirrorCamActor;
        _mirrorCam.Forward = Vector3.Normalize(new Vector3(camFwd.X, -camFwd.Y, camFwd.Z));
        _mirrorCam.Up = Vector3.UnitY;
        _mirrorCam.AspectRatio = mainCam.AspectRatio;
        _mirrorCam.FieldOfView = mainCam.FieldOfView;
        _mirrorCam.NearPlane = mainCam.NearPlane;
        _mirrorCam.FarPlane = mainCam.FarPlane;
        _mirrorCam.UseOrthographic = false;
        _mirrorCam.Transform.Position = new Vector3(camPos.X, 2f * planeY - camPos.Y, camPos.Z);
        var mirrorCam = _mirrorCam;
        var mirrorView = mirrorCam.ViewMatrix();
        var mirrorProj = mirrorCam.ProjectionMatrix();

        try
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _planarReflFbo);
            GL.Viewport(0, 0, reflW, reflH);
            GL.ColorMask(true, true, true, true);
            GL.DepthMask(true);
            GL.Enable(EnableCap.DepthTest);
            GL.Disable(EnableCap.Blend);
            var bg = Scene.CurrentRenderSettings.UseCustomEnvLighting
                ? Scene.CurrentRenderSettings.CustomEnvSkyHorizon
                : Scene.CurrentRenderSettings.BackgroundColor;
            if (Scene.IsHdrActive)
                GL.ClearColor(MathF.Pow(Math.Clamp(bg.X, 0f, 1f), 2.2f), MathF.Pow(Math.Clamp(bg.Y, 0f, 1f), 2.2f), MathF.Pow(Math.Clamp(bg.Z, 0f, 1f), 2.2f), 1.0f);
            else
                GL.ClearColor(bg.X, bg.Y, bg.Z, 1.0f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

            Scene.ActivePlanarReflTex = 0;
            MeshRenderer.CachedViewMatrix = mirrorView;
            MeshRenderer.CachedProjectionMatrix = mirrorProj;
            MeshRenderer.ActiveFrameId = prevFrameId + 1;
            MeshRenderer.InvalidateShaderFrameCache();

            _planarTranslucentScratch.Clear();
            for (var i = 0; i < entries.Length; i++)
            {
                ref readonly var e = ref entries[i];
                if (e.IsShadowProxy || e.Renderer is GridRenderer) continue;
                if (HasPlanarReflectiveMat(e.StaticRenderer)) continue;
                var aName = e.Component.Actor?.Name;
                if (!string.IsNullOrEmpty(aName) && aName.Contains("SM_Lobby_Floor", StringComparison.OrdinalIgnoreCase)) continue;
                if (e.StaticRenderer?.PrimaryMaterial is { IsTranslucent: true })
                {
                    _planarTranslucentScratch.Add(e.Renderer);
                    continue;
                }
                e.Renderer.Render(mirrorCam);
            }

            if (_planarTranslucentScratch.Count > 0)
            {
                GL.Enable(EnableCap.Blend);
                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
                GL.DepthMask(false);
                for (var i = 0; i < _planarTranslucentScratch.Count; i++)
                    _planarTranslucentScratch[i].Render(mirrorCam);
                GL.DepthMask(true);
            }

            Scene.ActivePlanarReflVP = mirrorView * mirrorProj;
            Scene.ActivePlanarReflTex = _planarReflTex;
        }
        finally
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
            GL.Viewport(0, 0, srcW, srcH);
            GL.ColorMask(true, true, true, true);
            if (prevCull) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
            if (prevBlend) GL.Enable(EnableCap.Blend); else GL.Disable(EnableCap.Blend);
            if (prevDepth) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);
            MeshRenderer.ActiveFrameId = prevFrameId;
            MeshRenderer.CachedViewMatrix = prevCachedView;
            MeshRenderer.CachedProjectionMatrix = prevCachedProj;
            MeshRenderer.InvalidateShaderFrameCache();

            if (Scene.ActivePlanarReflTex != 0)
            {
                GL.ActiveTexture(TextureUnit.Texture0 + Scene.PlanarReflTextureUnitIndex);
                GL.BindTexture(TextureTarget.Texture2d, Scene.ActivePlanarReflTex);
                Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0 + Scene.PlanarReflTextureUnitIndex);
            }
        }
    }
}
