using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Components;

namespace FortnitePorting.Rendering.Renderers;

public class GridRenderer : MeshRenderer
{
    public float GridScale1 = 0.25f;
    public float GridScale2  = 1.0f;
    public Vector3 GridColor1 =  new(67f / 255f, 67f / 255f, 67f / 255f);
    public Vector3 GridColor2 = new(0f / 255f, 0f / 255f, 0f / 255f);
    public float FadeStart = 0.0f;
    public float FadeEnd = 250.0f;
    
    private static readonly ShaderProgram _shader = new("grid");
    private static readonly ShaderProgram _skyShader = new("sky");
    private bool _useEarlyZSkyPass;
    
    public GridRenderer() : base(_shader)
    {
        Vertices = [
            -1f, -1f, 0f,
             1f, -1f, 0f,
             1f,  1f, 0f,
            -1f,  1f, 0f
        ];
        
        Indices = [0, 1, 2, 2, 3, 0];
        
        VertexAttributes = [
            new VertexAttribute("Position", 3, VertexAttribPointerType.Float)
        ];
    }

    public override void Initialize()
    {
        base.Initialize();
        if (!_skyShader.IsLinked)
        {
            _skyShader.Generate();
            _skyShader.Link();
        }
    }

    private float _skyTime;

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        _skyTime += deltaTime;
    }

    public override void Render(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        if (settings.ViewMode == ERenderViewMode.Overdraw)
            return;
        var drawSky = settings.IsWorldScene && settings.EnableSkyClouds;
        if (!settings.ShowGrid && !drawSky)
            return;

        _useEarlyZSkyPass = !settings.ShowGrid && drawSky;
        base.Render(camera);
    }

    protected override void RenderShader(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);

        if (_useEarlyZSkyPass)
        {
            // Dedicated Early-Z sky shader (NO gl_FragDepth / NO discard): hardware rejects all occluded pixels in 0 cycles!
            _skyShader.Use();
            _skyShader.SetMatrix4("u_View", ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix(), transpose: false);
            _skyShader.SetMatrix4("u_Proj", ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix(), transpose: false);
            _skyShader.SetUniform("u_CloudDensity", settings.CloudDensity);
            _skyShader.SetUniform("u_SkyTime", _skyTime);
            _skyShader.SetUniform("u_LightIntensity", settings.LightIntensity);
            _skyShader.SetUniform3("u_BgColor", settings.BackgroundColor);
            return;
        }
        
        Shader.Use();
        Shader.SetMatrix4("u_View", ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix(), transpose: false);
        Shader.SetMatrix4("u_Proj", ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix(), transpose: false);
        Shader.SetUniform("u_Near", camera.NearPlane);
        Shader.SetUniform("u_Far", camera.FarPlane);
        Shader.SetUniform3("u_CameraPos", camera.Actor.RootComponent!.WorldPosition);
        
        Shader.SetUniform("u_GridScale1", GridScale1);
        Shader.SetUniform("u_GridScale2", GridScale2);
        Shader.SetUniform3("u_GridColor1", GridColor1);
        Shader.SetUniform3("u_GridColor2", GridColor2);
        Shader.SetUniform("u_FadeStart", FadeStart);
        Shader.SetUniform("u_FadeEnd", FadeEnd);
        Shader.SetUniform("u_ShowGrid", settings.ShowGrid ? 1 : 0);
        Shader.SetUniform("u_EnableSkyClouds", settings.IsWorldScene && settings.EnableSkyClouds ? 1 : 0);
        Shader.SetUniform("u_CloudDensity", settings.CloudDensity);
        Shader.SetUniform("u_SkyTime", _skyTime);
        Shader.SetUniform("u_LightIntensity", settings.LightIntensity);
        Shader.SetUniform3("u_BgColor", settings.BackgroundColor);
    }

    protected override void RenderGeometry(CameraComponent camera)
    {
        GL.DepthMask(false);
        
        base.RenderGeometry(camera);
        
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Less);
    }
}