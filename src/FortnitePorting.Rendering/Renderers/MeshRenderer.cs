using System.Collections.Specialized;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Buffers;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Components;
using PrimitiveType = OpenTK.Graphics.OpenGL.PrimitiveType;

namespace FortnitePorting.Rendering.Renderers;

public class MeshRenderer(ShaderProgram shaderProgram) : Renderable
{
    public ShaderProgram Shader = shaderProgram;

    public MeshComponent Component;

    public FBox BoundingBox = new();

    public float[] Vertices = [];
    public uint[] Indices = [];
    private int _uploadedIndexCount;
    public virtual int IndexCount => _uploadedIndexCount > 0 ? _uploadedIndexCount : Indices.Length;

    protected Buffer<float> VertexBuffer;
    protected Buffer<uint> IndexBuffer;
    protected VertexArray<float> VertexArray;

    private List<VertexAttribute>? _vertexAttributes;
    public List<VertexAttribute> VertexAttributes
    {
        get => _vertexAttributes ??= [];
        set => _vertexAttributes = value;
    }

    protected virtual void BuildMesh()
    {
        VertexArray = new VertexArray<float>();
        VertexArray.Generate();
        VertexArray.Bind();
        
        VertexBuffer = new Buffer<float>(BufferTarget.ArrayBuffer);
        VertexBuffer.Generate();
        VertexBuffer.Fill(Vertices);
        
        IndexBuffer = new Buffer<uint>(BufferTarget.ElementArrayBuffer);
        IndexBuffer.Generate();
        IndexBuffer.Fill(Indices);
        _uploadedIndexCount = Indices.Length;
        
        var attrs = _vertexAttributes;
        if (attrs is { Count: > 0 })
        {
            var stride = attrs.Sum(attr => attr.Size);
            for (int attributeIndex = 0, offset = 0; attributeIndex < attrs.Count; attributeIndex++)
            {
                var attribute = attrs[attributeIndex];
                VertexArray.VertexAttribPointer((uint) attributeIndex, attribute.Size, attribute.Type, stride, offset);
                offset += attribute.Size;
            }
        }
        GL.BindVertexArray(0);

        // Release CPU-side geometry arrays once uploaded to GPU buffers
        Vertices = [];
        Indices = [];
        _vertexAttributes = null;
    }

    internal unsafe bool TryReadBackBuffers(out float[] vertices, out uint[] indices)
    {
        if (Vertices.Length > 0 && Indices.Length > 0)
        {
            vertices = Vertices;
            indices = Indices;
            return true;
        }
        if (VertexBuffer is null || IndexBuffer is null || VertexBuffer.Handle == 0 || IndexBuffer.Handle == 0)
        {
            vertices = [];
            indices = [];
            return false;
        }

        Span<int> tmp = stackalloc int[1];
        VertexBuffer.Bind();
        GL.GetBufferParameteri(BufferTarget.ArrayBuffer, BufferPName.BufferSize, tmp);
        var vBytes = tmp[0];
        IndexBuffer.Bind();
        GL.GetBufferParameteri(BufferTarget.ElementArrayBuffer, BufferPName.BufferSize, tmp);
        var iBytes = tmp[0];
        if (vBytes <= 0 || iBytes <= 0)
        {
            vertices = [];
            indices = [];
            return false;
        }

        vertices = new float[vBytes / sizeof(float)];
        indices = new uint[iBytes / sizeof(uint)];
        fixed (float* vp = vertices)
            GL.GetBufferSubData(BufferTarget.ArrayBuffer, 0, vBytes, vp);
        fixed (uint* ip = indices)
            GL.GetBufferSubData(BufferTarget.ElementArrayBuffer, 0, iBytes, ip);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
        return true;
    }

    public static Matrix4 CachedViewMatrix;
    public static Matrix4 CachedProjectionMatrix;
    public static int ActiveFrameId;
    public static float ActiveWaterTime;
    private static readonly Dictionary<ShaderProgram, int> _shaderFrameStamp = [];

    protected virtual void RenderShader(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        Shader.Use();
        Shader.SetUniform("uInstanced", 0);
        Shader.SetUniform("uMirroredUsesCcw", 0);
        Shader.SetMatrix4("uTransform", Component.WorldMatrix);

        // Upload per-frame camera/lighting/shadow uniforms ONCE per shader per frame instead of 8,000x!
        if (!_shaderFrameStamp.TryGetValue(Shader, out var lastFrame) || lastFrame != ActiveFrameId || ActiveFrameId == 0)
        {
            _shaderFrameStamp[Shader] = ActiveFrameId;
            Shader.SetUniform("diffuse0", 0);
            Shader.SetUniform("diffuse1", 1);
            Shader.SetUniform("diffuse2", 2);
            Shader.SetUniform("diffuse3", 3);
            Shader.SetUniform("normal0", 4);
            Shader.SetUniform("normal1", 5);
            Shader.SetUniform("normal2", 6);
            Shader.SetUniform("normal3", 7);
            Shader.SetUniform("specular0", 8);
            Shader.SetUniform("specular1", 9);
            Shader.SetUniform("specular2", 10);
            Shader.SetUniform("specular3", 11);
            Shader.SetUniform("opacityMask", 12);
            Shader.SetUniform("emissive0", 16);
            Shader.SetUniform("matMask0", 17);
            var viewMat = ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix();
            var projMat = ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix();
            Shader.SetMatrix4("uView", viewMat);
            Shader.SetMatrix4("uProjection", projMat);
            Shader.SetMatrix4("uViewProj", viewMat * projMat);
            Shader.SetUniform3("fCameraDirection", camera.Forward);
            Shader.SetUniform3("fCameraPosition", camera.WorldPosition);
            Shader.SetUniform("uViewMode", (int) settings.ViewMode);
            Shader.SetUniform("uUseTextures", settings.UseTextures ? 1 : 0);
            Shader.SetUniform("uUseNormalMaps", settings.UseNormalMaps ? 1 : 0);
            Shader.SetUniform("uTextureAoStrength", settings.EnableTextureAo ? settings.TextureAoStrength : 0.0f);
            Shader.SetUniform("uCavityStrength", settings.CavityStrength);
            Shader.SetUniform("uSkinBoostStrength", settings.SkinBoostStrength);
            Shader.SetUniform("uSubsurfaceStrength", settings.EnableSubsurface ? settings.SubsurfaceStrength : 0.0f);
            Shader.SetUniform("uSkinSoftness", settings.SkinSoftness);
            Shader.SetUniform("uEnableCharGloss", settings.EnableCharacterGloss ? 1 : 0);
            Shader.SetUniform("uTextureMipMode", settings.TextureMipMode);
            Shader.SetUniform("uEnableSubsurface", settings.EnableSubsurface ? 1 : 0);
            Shader.SetUniform("uEnableCelShading", settings.EnableCelShading ? 1 : 0);
            Shader.SetUniform("uEnableRimLight", settings.EnableRimLight ? 1 : 0);
            Shader.SetUniform("uRimLightStrength", settings.RimLightStrength);
            Shader.SetUniform("uEnableAlphaMask", settings.EnableAlphaMask ? 1 : 0);
            Shader.SetUniform("uLightIntensity", settings.LightIntensity);
            Shader.SetUniform("uSceneSaturation", settings.SceneSaturation);
            Shader.SetUniform("uCustomEnvActive", settings.UseCustomEnvLighting ? 1 : 0);
            if (settings.UseCustomEnvLighting)
            {
                Shader.SetUniform3("uCustomEnvSkyTop", settings.CustomEnvSkyTop);
                Shader.SetUniform3("uCustomEnvSkyHorizon", settings.CustomEnvSkyHorizon);
                Shader.SetUniform3("uCustomEnvGroundBounce", settings.CustomEnvGroundBounce);
                Shader.SetUniform3("uCustomEnvKeyColor", settings.CustomEnvKeyColor);
                Shader.SetUniform3("uCustomEnvFillColor", settings.CustomEnvFillColor);
                Shader.SetUniform3("uCustomEnvRimColor", settings.CustomEnvRimColor);
                Shader.SetUniform("uCustomShadowLift", settings.CustomShadowLift);
            }
            Scene.UploadLobbyLights(Shader, settings);
        Scene.UploadEnvPanorama(Shader, settings);
            Shader.SetUniform("uFogDensity", settings.EnableFog ? settings.FogDensity : 0.0f);
            Shader.SetUniform3("uFogColor", settings.BackgroundColor);
            Shader.SetUniform("uIsWorldScene", settings.IsWorldScene ? 1 : 0);
            Shader.SetUniform("uWaterTime", ActiveWaterTime);
            Shader.SetUniform("uEnableSkyClouds", settings.EnableSkyClouds ? 1 : 0);
            Shader.SetUniform("uCloudDensity", settings.CloudDensity);
            Shader.SetUniform("uEnableSsr", settings.EnableWaterSsr ? 1 : 0);
            Shader.SetUniform2("uNearFar", new Vector2(camera.EffectiveNear, camera.EffectiveFar));

            var fbo = Scene.ActiveSceneFramebuffer;
            var hasSsr = fbo is { IsReady: true, HasValidSsrCopy: true };
            Shader.SetUniform("uHasSsr", hasSsr ? 1 : 0);
            Shader.SetUniform2("uViewportSize", hasSsr ? new Vector2(fbo!.Width, fbo.Height) : new Vector2(1280f, 720f));
            Shader.SetUniform("uSceneColorTex", Scene.SsrColorTextureUnitIndex);
            Shader.SetUniform("uSceneDepthTex", Scene.SsrDepthTextureUnitIndex);

            var hasWaterFoam = Scene.ActiveWaterFoamTexture is not null;
            Shader.SetUniform("uHasWaterFoam", hasWaterFoam ? 1 : 0);
            Shader.SetUniform("uWaterFoamTex", Scene.WaterFoamTextureUnitIndex);

            var shadowMap = Scene.ActiveShadowMap;
            var shadowsOn = settings.EnableShadows && shadowMap is { IsReady: true };
            Shader.SetUniform("uEnableShadows", shadowsOn ? 1 : 0);
            if (shadowsOn)
            {
                Shader.SetMatrix4("uLightSpaceMatrix", shadowMap!.LightSpaceMatrix);
                Shader.SetMatrix4("uLightSpaceMatrixFar", shadowMap.FarLightSpaceMatrix);
                Shader.SetUniform("uShadowMap", ShadowMap.ShadowTextureUnitIndex);
                Shader.SetUniform("uHasFarShadow", shadowMap.HasFarCascade ? 1 : 0);
                Shader.SetUniform("uShadowFarDist", shadowMap.ActiveFarShadowDistance);
            }

            var hasWaterNorm = Scene.ActiveWaterNormalTexture is not null;
            Shader.SetUniform("uHasWaterNormal", hasWaterNorm ? 1 : 0);
            if (hasWaterNorm)
                Shader.SetUniform("uWaterNormalTex", Scene.WaterNormalTextureUnitIndex);

            var hasPlanarRefl = Scene.ActivePlanarReflTex != 0;
            Shader.SetUniform("uHasPlanarRefl", hasPlanarRefl ? 1 : 0);
            Shader.SetUniform("uPlanarReflTex", Scene.PlanarReflTextureUnitIndex);
            if (hasPlanarRefl)
                Shader.SetMatrix4("uPlanarReflVP", Scene.ActivePlanarReflVP);

            var hasBakedRvt = settings.IsWorldScene && Scene.BakedRvtTextureHandle != 0 && Scene.BakedRvtBounds.Z > 0f;
            var hasRvt = hasBakedRvt || (settings.IsWorldScene && Scene.ActiveIsDelilahMap && Scene.ActiveRvtTexture is not null);
            var rvtOn = settings.EnableRvtTerrainBlend && hasRvt;
            Shader.SetUniform("uEnableRvtBlend", rvtOn ? 1 : 0);
            if (hasBakedRvt)
            {
                Shader.SetUniform("uRvtMap", Scene.RvtTextureUnitIndex);
                Shader.SetUniform4("uRvtParams", Scene.BakedRvtBounds);
                Shader.SetUniform("uRvtRotateGrid", 1); // 1 = universal Baked World-Space RVT mode!
                Shader.SetUniform("uRvtTerrainBrightness", settings.TerrainBrightness);
                Shader.SetUniform("uRvtTerrainSaturation", settings.TerrainSaturation);
                Shader.SetUniform("uRvtGrassBrightness", settings.TerrainGrassBrightness);
            }
            else if (hasRvt)
            {
                Shader.SetUniform("uRvtMap", Scene.RvtTextureUnitIndex);
                Shader.SetUniform4("uRvtParams", Vector4.Zero);
                Shader.SetUniform("uRvtRotateGrid", 0);
                Shader.SetUniform("uRvtTerrainBrightness", settings.TerrainBrightness);
                Shader.SetUniform("uRvtTerrainSaturation", settings.TerrainSaturation);
                Shader.SetUniform("uRvtGrassBrightness", settings.TerrainGrassBrightness);
            }
            else
            {
                Shader.SetUniform4("uRvtParams", Vector4.Zero);
                Shader.SetUniform("uRvtRotateGrid", 0);
            }
        }
    }

    public static void InvalidateShaderFrameCache()
    {
        _shaderFrameStamp.Clear();
    }
    
    protected virtual void RenderGeometry(CameraComponent camera)
    {
        VertexArray.Bind();
        GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
    }

    public virtual void RenderShadow(ShaderProgram shadowShader)
    {
        if (IndexCount == 0 || VertexArray is null) return;
        shadowShader.SetUniform("uInstanced", 0);
        shadowShader.SetUniform("uSkinned", 0);
        shadowShader.SetMatrix4("uTransform", Component.WorldMatrix);
        shadowShader.SetUniform("uAlphaMask", 0);
        VertexArray.Bind();
        GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
    }
    
    public override void Initialize()
    {
        base.Initialize();
        
        Shader.Generate();
        Shader.Link();
        
        BuildMesh();
    }

    public bool IsGroundFoliage { get; set; }
    public bool IsShadowProxyMesh { get; set; }

    public static bool IsMirroredMatrix(in Matrix4 m)
    {
        return Vector3.Dot(Vector3.Cross(m.Row0.Xyz, m.Row1.Xyz), m.Row2.Xyz) < 0f;
    }

    public override void Render(CameraComponent camera)
    {
        if (IsShadowProxyMesh) return;

        var settings = Scene.CurrentRenderSettings;
        if (IsGroundFoliage)
        {
            if (!settings.ShowGroundFoliage) return;
            var maxDist = settings.GroundFoliageDistance;
            if (maxDist > 0f && Component is not null)
            {
                var meshPos = Component.WorldMatrix.Row3.Xyz;
                if ((meshPos - camera.WorldPosition).LengthSquared > maxDist * maxDist)
                    return;
            }
        }

        base.Render(camera);
        if (settings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
        else
            GL.Disable(EnableCap.CullFace);

        var isMirrored = Component is not null && IsMirroredMatrix(Component.WorldMatrix);
        if (isMirrored)
            GL.FrontFace(FrontFaceDirection.Cw);

        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe && this is not GridRenderer;
        GL.PolygonMode(TriangleFace.FrontAndBack, isWireframe ? PolygonMode.Line : PolygonMode.Fill);

        RenderShader(camera);
        RenderGeometry(camera);

        if (isMirrored)
            GL.FrontFace(FrontFaceDirection.Ccw);
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        GL.Enable(EnableCap.CullFace);
    }

    public override void Destroy()
    {
        base.Destroy();
        
        VertexBuffer.Delete();
        IndexBuffer.Delete();
        VertexArray.Delete();
    }
    
    protected void RegisterAttribute(string name, int size, VertexAttribPointerType type)
    {
        VertexAttributes.Add(new VertexAttribute(name, size, type));
    }
}

public record VertexAttribute(string Name, int Size, VertexAttribPointerType Type);