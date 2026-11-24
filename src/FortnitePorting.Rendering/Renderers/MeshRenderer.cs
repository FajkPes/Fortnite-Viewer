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
            Shader.SetMatrix4("uView", ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix());
            Shader.SetMatrix4("uProjection", ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix());
            Shader.SetUniform3("fCameraDirection", camera.Forward);
            Shader.SetUniform3("fCameraPosition", camera.WorldPosition);
            Shader.SetUniform("uViewMode", (int) settings.ViewMode);
            Shader.SetUniform("uUseTextures", settings.UseTextures ? 1 : 0);
            Shader.SetUniform("uUseNormalMaps", settings.UseNormalMaps ? 1 : 0);
            Shader.SetUniform("uTextureMipMode", settings.TextureMipMode);
            Shader.SetUniform("uEnableSubsurface", settings.EnableSubsurface ? 1 : 0);
            Shader.SetUniform("uEnableCelShading", settings.EnableCelShading ? 1 : 0);
            Shader.SetUniform("uEnableRimLight", settings.EnableRimLight ? 1 : 0);
            Shader.SetUniform("uRimLightStrength", settings.RimLightStrength);
            Shader.SetUniform("uEnableAlphaMask", settings.EnableAlphaMask ? 1 : 0);
            Shader.SetUniform("uLightIntensity", settings.LightIntensity);
            Shader.SetUniform("uSceneSaturation", settings.SceneSaturation);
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
            }

            var hasWaterNorm = Scene.ActiveWaterNormalTexture is not null;
            Shader.SetUniform("uHasWaterNormal", hasWaterNorm ? 1 : 0);
            if (hasWaterNorm)
                Shader.SetUniform("uWaterNormalTex", Scene.WaterNormalTextureUnitIndex);

            var hasRvt = settings.IsWorldScene && Scene.ActiveRvtTexture is not null;
            var rvtOn = settings.EnableRvtTerrainBlend && hasRvt;
            Shader.SetUniform("uEnableRvtBlend", rvtOn ? 1 : 0);
            if (hasRvt)
            {
                Shader.SetUniform("uRvtMap", Scene.RvtTextureUnitIndex);
                Shader.SetUniform4("uRvtParams", Scene.ActiveRvtParams);
                Shader.SetUniform("uRvtRotateGrid", Scene.ActiveRvtRotateGrid ? 1 : 0);
                Shader.SetUniform("uRvtTerrainBrightness", settings.TerrainBrightness);
                Shader.SetUniform("uRvtTerrainSaturation", settings.TerrainSaturation);
                Shader.SetUniform("uRvtGrassBrightness", settings.TerrainGrassBrightness);
            }
            else
            {
                Shader.SetUniform4("uRvtParams", Vector4.Zero);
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