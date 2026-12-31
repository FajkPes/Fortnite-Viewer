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
    
    private ShaderProgram _skyShader => ShaderProgram.GetOrCreate("sky");
    private bool _useEarlyZSkyPass;
    
    public GridRenderer() : base(ShaderProgram.GetOrCreate("grid"))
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
    public static int TotalSkyDrawCalls;
    public static string LastSkyDiag = "never called";

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        _skyTime += deltaTime;
    }

    public override void Render(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        if (settings.ViewMode == ERenderViewMode.Overdraw)
        {
            LastSkyDiag = $"SKIP_OVERDRAW grid={settings.ShowGrid} world={settings.IsWorldScene} sky={settings.EnableSkyClouds}";
            return;
        }
        var drawSky = (settings.IsWorldScene || settings.IsLobbyScene) && settings.EnableSkyClouds;
        if (!settings.ShowGrid && !drawSky)
        {
            LastSkyDiag = $"SKIP_OFF grid={settings.ShowGrid} world={settings.IsWorldScene} lobby={settings.IsLobbyScene} sky={settings.EnableSkyClouds}";
            return;
        }

        _useEarlyZSkyPass = !settings.ShowGrid && drawSky;
        if (_useEarlyZSkyPass)
            TotalSkyDrawCalls++;
        base.Render(camera);
    }

    protected override void RenderShader(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        GL.Disable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);

        if (_useEarlyZSkyPass)
        {
            var v = ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix();
            var p = ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix();
            // Dedicated Early-Z sky shader (NO gl_FragDepth / NO discard): hardware rejects all occluded pixels in 0 cycles!
            _skyShader.Use();
            _skyShader.SetMatrix4("u_View", v, transpose: false);
            _skyShader.SetMatrix4("u_Proj", p, transpose: false);
            _skyShader.SetUniform("u_CloudDensity", settings.CloudDensity);
            _skyShader.SetUniform("u_SkyTime", _skyTime);
            _skyShader.SetUniform("u_LightIntensity", settings.LightIntensity);
            _skyShader.SetUniform3("u_BgColor", settings.BackgroundColor);
            if (TotalSkyDrawCalls <= 3 || TotalSkyDrawCalls % 30 == 0)
            {
                var err = GL.GetError();
                var d = GL.IsEnabled(EnableCap.DepthTest);
                var c = GL.IsEnabled(EnableCap.CullFace);
                LastSkyDiag = $"calls={TotalSkyDrawCalls} linked={_skyShader.IsLinked} frame={ActiveFrameId} depth={d} cull={c} cam=({camera.WorldPosition.X:0},{camera.WorldPosition.Y:0},{camera.WorldPosition.Z:0}) fwd=({camera.Forward.X:0.00},{camera.Forward.Y:0.00},{camera.Forward.Z:0.00}) p11={p.M11:0.00} cd={settings.CloudDensity:0.00} err={err}";
            }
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
        Shader.SetUniform("u_EnableSkyClouds", (settings.IsWorldScene || settings.IsLobbyScene) && settings.EnableSkyClouds ? 1 : 0);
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
        if (Scene.CurrentRenderSettings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
    }
}