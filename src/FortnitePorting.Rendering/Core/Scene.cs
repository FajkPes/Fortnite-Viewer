using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Managers;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Systems;

namespace FortnitePorting.Rendering.Core;

public class Scene
{
    public static RenderSettings CurrentRenderSettings { get; private set; } = new();
    public static ShadowMap? ActiveShadowMap { get; private set; }
    public static SceneFramebuffer? ActiveSceneFramebuffer { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveRvtTexture { get; set; }
    public static Vector4 ActiveRvtParams { get; set; } // (mapScale, xOff, yOff, inv2W)
    public static bool ActiveRvtRotateGrid { get; set; }
    public const int RvtTextureUnitIndex = 14;
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveWaterNormalTexture { get; set; }
    public const int WaterNormalTextureUnitIndex = 13;
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveWaterFoamTexture { get; set; }
    public const int WaterFoamTextureUnitIndex = 12;
    public const int SsrColorTextureUnitIndex = 10;
    public const int SsrDepthTextureUnitIndex = 11;

    public RenderSettings RenderSettings { get; } = new();
    public ShadowMap ShadowMap { get; } = new();

    public CameraComponent? ActiveCamera { get; set; }

    public ActorManager ActorManager = new();

    private Vector3 _lastNearShadowCamPos = new(float.NaN);
    private Vector3 _lastNearShadowFwd = new(float.NaN);
    private Vector3 _lastFarShadowCamPos = new(float.NaN);
    private int _lastShadowSceneVersion = -1;
    private bool _lastShadowWorldMode;
    private bool _lastShadowAlphaMask;
    private bool _lastShadowUseTex;
    private int _nearShadowCooldownFrames;
    private int _farShadowCooldownFrames;
    
    public void Update(float deltaTime)
    {
        ActorManager.Update(deltaTime);
    }

    public void Render()
    {
        if (ActiveCamera is null)
        {
            throw new RenderingXException("There is no active camera set to render with.");
        }

        CurrentRenderSettings = RenderSettings;

        if (RenderSettings.EnableShadows && RenderSettings.ViewMode == ERenderViewMode.Lit)
        {
            var meshSystem = ActorManager.GetSystem<MeshRenderSystem>();
            if (meshSystem is not null)
            {
                var camPos = ActiveCamera.WorldPosition;
                var camFwd = ActiveCamera.Forward;
                if (_nearShadowCooldownFrames > 0) _nearShadowCooldownFrames--;
                if (_farShadowCooldownFrames > 0) _farShadowCooldownFrames--;

                var sceneChanged = !ShadowMap.IsReady
                    || !RenderSettings.IsWorldScene
                    || _lastShadowSceneVersion != meshSystem.SceneVersion
                    || _lastShadowWorldMode != RenderSettings.IsWorldScene
                    || _lastShadowAlphaMask != RenderSettings.EnableAlphaMask
                    || _lastShadowUseTex != RenderSettings.UseTextures
                    || float.IsNaN(_lastNearShadowCamPos.X);

                // Near Cascade 0 (+-28m, ~2.7cm texels): updates smoothly when camera moves > 6m or turns > 38 deg (~0.2ms!)
                var nearMoved = _nearShadowCooldownFrames == 0
                    && ((camPos - _lastNearShadowCamPos).LengthSquared > 36.0f
                        || Vector3.Dot(camFwd, _lastNearShadowFwd) < 0.79f);

                // Far Long-Distance Cascade 1 (+-280m, 560m diameter): updates only when moving > 45m (zero flight stutter!)
                var farMoved = RenderSettings.IsWorldScene && _farShadowCooldownFrames == 0
                    && (float.IsNaN(_lastFarShadowCamPos.X) || (camPos - _lastFarShadowCamPos).LengthSquared > 2025.0f);

                if (sceneChanged || nearMoved)
                {
                    ShadowMap.UpdateNearCascade(ActiveCamera, RenderSettings.IsWorldScene);
                    ShadowMap.BeginPass(0, out var prevViewport);
                    meshSystem.RenderShadows(ActiveCamera, ShadowMap, cascadeIndex: 0);
                    ShadowMap.EndPass(prevViewport);
                    _lastNearShadowCamPos = camPos;
                    _lastNearShadowFwd = camFwd;
                    _nearShadowCooldownFrames = RenderSettings.IsWorldScene ? 3 : 0;
                }

                // Never redraw both cascades on the same flight frame unless scene changed -> keeps frame times locked flat!
                if (sceneChanged || (farMoved && !nearMoved))
                {
                    ShadowMap.UpdateFarCascade(ActiveCamera, RenderSettings.IsWorldScene);
                    if (RenderSettings.IsWorldScene)
                    {
                        ShadowMap.BeginPass(1, out var prevViewport);
                        meshSystem.RenderShadows(ActiveCamera, ShadowMap, cascadeIndex: 1);
                        ShadowMap.EndPass(prevViewport);
                    }
                    _lastFarShadowCamPos = camPos;
                    _farShadowCooldownFrames = 8;
                }

                if (sceneChanged)
                {
                    _lastShadowSceneVersion = meshSystem.SceneVersion;
                    _lastShadowWorldMode = RenderSettings.IsWorldScene;
                    _lastShadowAlphaMask = RenderSettings.EnableAlphaMask;
                    _lastShadowUseTex = RenderSettings.UseTextures;
                }

                ActiveShadowMap = ShadowMap;
                ShadowMap.BindShadowTexture();
            }
            else
            {
                ActiveShadowMap = null;
            }
        }
        else
        {
            ActiveShadowMap = null;
        }

        if (ActiveRvtTexture is not null)
        {
            ActiveRvtTexture.Bind(TextureUnit.Texture0 + RvtTextureUnitIndex);
        }
        if (ActiveWaterNormalTexture is not null)
        {
            ActiveWaterNormalTexture.Bind(TextureUnit.Texture0 + WaterNormalTextureUnitIndex);
        }

        ActorManager.Render(ActiveCamera);
    }

    public void Destroy()
    {
        ShadowMap.Destroy();
        ActorManager.Destroy();
    }

    public void AddActor(Actor actor)
    {
        if (ActorManager.RootActor is null)
        {
            ActorManager.RootActor = actor;
        }
        else
        {
            ActorManager.RootActor.Children.Add(actor);
        }
    }
}