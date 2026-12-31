using System.Linq;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Extensions;
using Serilog;

namespace FortnitePorting.Rendering.Actors;

/// <summary>
/// Universal Unreal Engine 5 Blueprint 3D scene loader.
/// Walks SimpleConstructionScript (SCS_Node hierarchy), component templates (StaticMesh,
/// InstancedStaticMesh, SkeletalMesh, ChildActor) and OverrideMaterials directly from real
/// cooked .uasset data (e.g. BP_Season4410Lobby, BP_Season4400Lobby, or any prop/stage BP).
/// </summary>
public sealed class BlueprintActor : Actor
{
    /// <summary>
    /// Optional host-provided static mesh loader so BlueprintActor can pull real shared lobby props
    /// (e.g. SM_LobbyLightDisc_Floating squad floor pads from PedestalGroup_Primary3).
    /// </summary>
    public static Func<string, UStaticMesh?>? StaticMeshLoader { get; set; }

    /// <summary>
    /// Exact Winterfest 44.10 scene transforms extracted directly from cooked UE5 assets:
    /// - Frontend_Lobby_Background.umap (BP_Season4410Lobby_C_0, PedestalGroup_Primary3, SkyLight4_Mobile, ExponentialHeightFog3)
    /// - LS_Camera_Lobby_NewBR_Creative_Activation_44.uasset (rest frame t=204000)
    /// - BP_Season4410Lobby.uasset (Key_PC, SM_FrontendBackPlate, bVisible flags)
    /// - MI_FE_4410_GroundSmoke.uasset (T_GroundFog_Ambient_SubUV_8x8)
    /// Converted via Transform.cs convention: GL = (UE.X, UE.Z, UE.Y) * 0.01m relative to BP_Season4410Lobby_C_0.DefaultSceneRoot.
    /// </summary>
    public static class Winterfest4410Stage
    {
        // BP_Season4410Lobby_C_0.DefaultSceneRoot in Frontend_Lobby_Background.umap (UE cm)
        public static readonly FVector BpWorldOriginCm = new(238.0f, 125234.0f, 0.0f);

        // PedestalGroup_Primary3.Root in Frontend_Lobby_Background.umap (UE cm)
        public static readonly FVector PedestalGroupWorldOriginCm = new(73.65889f, 125403.62f, 2.939422f);

        // LS_Camera_Lobby_NewBR_Creative_Activation_44.uasset resting keyframe t=204000
        public static readonly FVector CameraWorldLocationCm = new(36.007656f, 126327.170465f, 75.21576f);
        public const float CameraPitchDeg = 1.749643f;
        public const float CameraYawDeg = -88.071945f;
        public const float CameraHorizontalFovDeg = 24.377663f;

        // Exact 16:9 vertical FOV matching UE horizontal FOV (2 * atan(tan(hFov/2) / (16/9)))
        public static float VerticalFovDeg { get; } =
            2f * MathF.Atan(MathF.Tan(CameraHorizontalFovDeg * (MathF.PI / 360f)) / (16f / 9f)) * (180f / MathF.PI);

        // Camera position in Blueprint-local OpenGL meters: (UE.X, UE.Z, UE.Y) * 0.01
        public static readonly OpenTK.Mathematics.Vector3 CameraPosGl = new(
            (CameraWorldLocationCm.X - BpWorldOriginCm.X) * 0.01f,
            (CameraWorldLocationCm.Z - BpWorldOriginCm.Z) * 0.01f,
            (CameraWorldLocationCm.Y - BpWorldOriginCm.Y) * 0.01f);

        public static readonly OpenTK.Mathematics.Vector3 CameraForwardGl = OpenTK.Mathematics.Vector3.Normalize(new(
            MathF.Cos(CameraPitchDeg * (MathF.PI / 180f)) * MathF.Cos(CameraYawDeg * (MathF.PI / 180f)),
            MathF.Sin(CameraPitchDeg * (MathF.PI / 180f)),
            MathF.Cos(CameraPitchDeg * (MathF.PI / 180f)) * MathF.Sin(CameraYawDeg * (MathF.PI / 180f))));

        // M_FrontendBackplate_Master1 scalar parameter cameraOffset = -500 cm pushes the backplate plane
        // behind the farthest 3D props (e.g. SM_S4410_L_CandyCane_D at UE Y = -710.333 cm = GL Z = -7.10 m!).
        public const float BackplateCameraOffsetCm = -500.0f;

        // Frontend_Lobby_Default.umap SM_Lobby_Floor2 transform (UE cm, world)
        public static readonly FVector LobbyFloorWorldCm = new(88.0f, 125411.3f, 1.955f);
        public const float LobbyFloorYawDeg = -3.89f;

        // SM_FrontendBackPlate in BP_Season4410Lobby.uasset (UE cm, Blueprint-local)
        public static readonly FVector BackplateLocalCm = new(-176.572f, -670.586f, 191.574f);

        // PedestalGroup_Primary3 CAC_Pedestal0..3 relative to PedestalGroup_Primary3.Root (UE cm)
        public static readonly (string Label, FVector GroupLocalCm, float YawDeg, float Scale)[] Pedestals =
        [
            ("LobbyPad_Leader",    new(-6.0f,   54.0f,     0.0f),  90.0f, 1.08f),
            ("LobbyPad_Right",     new(63.0f,  -78.89844f, 1.0f), 100.0f, 1.08f),
            ("LobbyPad_Left",      new(-74.0f, -69.203125f,1.0f),  85.0f, 1.08f),
            ("LobbyPad_RightBack", new(145.0f,-149.35938f, 1.0f), 105.0f, 1.08f)
        ];

        // Exact leader character foot position (CAC_Pedestal0) in Blueprint-local OpenGL meters
        public static OpenTK.Mathematics.Vector3 LeaderCharOffsetGl { get; } = new(
            (PedestalGroupWorldOriginCm.X + Pedestals[0].GroupLocalCm.X - BpWorldOriginCm.X) * 0.01f,
            (PedestalGroupWorldOriginCm.Z + Pedestals[0].GroupLocalCm.Z - BpWorldOriginCm.Z) * 0.01f,
            (PedestalGroupWorldOriginCm.Y + Pedestals[0].GroupLocalCm.Y - BpWorldOriginCm.Y) * 0.01f);

        // Sidekick companion spot resting on the snow just left of Leader (matching in-game lobby staging)
        public static OpenTK.Mathematics.Vector3 CompanionOffsetGl { get; } = new(
            LeaderCharOffsetGl.X - 0.72f,
            LeaderCharOffsetGl.Y - 0.005f,
            LeaderCharOffsetGl.Z - 0.08f);
        public const float CompanionYawDeg = 20.0f;

        // Balanced icy-lavender moonlight matching Key_PC (#C7D7FF), SkyLight (#D7FAFF) and 41390.png:
        // R >= G with strong B keeps snow icy blue, leggings vivid magenta-crimson (B > R), and skin rosy-peach (no green cast!).
        // Front-left Winterfest lobby key angle (gentle ~22deg elevation keeps cap visor shadow on upper forehead, matching 41390.png!)
        public static readonly OpenTK.Mathematics.Vector3 KeyLightDirGl =
            OpenTK.Mathematics.Vector3.Normalize(new(-0.30f, 0.38f, 0.87f));
        public static readonly OpenTK.Mathematics.Vector3 KeyLightTint = new(199f / 255f, 215f / 255f, 1.0f);
        public static readonly OpenTK.Mathematics.Vector3 SkyLightTint = new(215f / 255f, 250f / 255f, 1.0f);
        public static readonly OpenTK.Mathematics.Vector3 EnvSkyTop = new(0.12f, 0.36f, 0.84f);
        public static readonly OpenTK.Mathematics.Vector3 EnvSkyHorizon = new(0.20f, 0.56f, 0.94f);
        public static readonly OpenTK.Mathematics.Vector3 EnvGroundBounce = new(0.12f, 0.30f, 0.56f);
        public static readonly OpenTK.Mathematics.Vector3 EnvKeyColor = new(1.26f, 1.09f, 1.62f);
        public static readonly OpenTK.Mathematics.Vector3 EnvFillColor = new(0.28f, 0.46f, 0.86f);
        public static readonly OpenTK.Mathematics.Vector3 EnvRimColor = new(0.50f, 0.92f, 1.60f);
        public const float EnvShadowLift = 0.19f;
        public const float EnvExposureGain = 1.02f;
        public const float EnvContrast = 1.11f;
        public const float EnvSaturation = 1.03f;
    }

    /// <summary>
    /// Exact Season 43.00 / 43.12 daytime tropical beach lobby constants derived from cooked UE5 assets:
    /// - BP_Season4300Lobby.uasset (Key_GEN_VARIABLE Col(250,233,219))
    /// - Frontend_Lobby_Background.umap (DirectionalLight_2 Col(255,247,232), SkyLight3 Cubemap_S8_Day,
    ///   Camera_Lobby_16PlayerLobby_New FieldOfView=30deg)
    /// </summary>
    public static class Season4300Stage
    {
        public const string SkyCubemapPath = "FortniteGame/Content/Packages/Fortress_Sky/SkyDome/MaterialInstances/SkyDome_S8/Cubemap_S8_Day";
        // Seat discs flush in the beach sand (~4.5cm silver bevel & full cyan rim exposed, skirt buried!)
        public const float PadLiftCm = 4.5f;
        public const float VerticalFovDeg = 30.0f;
        public static readonly OpenTK.Mathematics.Vector3 LeaderCharOffsetGl = new(0f, PadLiftCm * 0.01f, 0f);
        // Frames leader head-to-shoes + active pedestal + Bonesy + all 3 side squad pads cleanly at both 16:9 and 3:2.
        public static readonly OpenTK.Mathematics.Vector3 CameraPosGl = new(-0.08f, PadLiftCm * 0.01f + 1.02f, 4.45f);
        public static readonly OpenTK.Mathematics.Vector3 CameraForwardGl = OpenTK.Mathematics.Vector3.Normalize(
            new OpenTK.Mathematics.Vector3(0.08f, 0.88f, -0.35f) - new OpenTK.Mathematics.Vector3(-0.08f, 1.02f, 4.45f));

        // Tropical sunlit beach daylight matching Key_GEN_VARIABLE RGB(250,233,219) + DirectionalLight_2 RGB(255,247,232) + Cubemap_S8_Day
        public static readonly OpenTK.Mathematics.Vector3 EnvSkyTop = new(0.22f, 0.54f, 0.92f);
        public static readonly OpenTK.Mathematics.Vector3 EnvSkyHorizon = new(0.58f, 0.80f, 0.96f);
        // Restrained ground bounce so contact shadows under paws, shoes & pads read crisp cool slate-blue on golden sand
        public static readonly OpenTK.Mathematics.Vector3 EnvGroundBounce = new(0.28f, 0.30f, 0.34f);
        public static readonly OpenTK.Mathematics.Vector3 EnvKeyColor = new(1.92f, 1.76f, 1.56f);
        public static readonly OpenTK.Mathematics.Vector3 EnvFillColor = new(0.38f, 0.56f, 0.82f);
        public static readonly OpenTK.Mathematics.Vector3 EnvRimColor = new(0.84f, 0.90f, 0.98f);
        public const float EnvShadowLift = 0.08f;
        public const float EnvExposureGain = 1.03f;
        public const float EnvContrast = 1.05f;
        public const float EnvSaturation = 1.05f;
    }

    public static OpenTK.Mathematics.Vector3 GetLobbyCharacterStageOffset(string sceneName)
    {
        if (sceneName.Contains("4410", StringComparison.OrdinalIgnoreCase)
            || sceneName.Contains("Winterfest", StringComparison.OrdinalIgnoreCase))
        {
            return Winterfest4410Stage.LeaderCharOffsetGl;
        }
        if (sceneName.Contains("4300", StringComparison.OrdinalIgnoreCase))
        {
            return Season4300Stage.LeaderCharOffsetGl;
        }
        return OpenTK.Mathematics.Vector3.Zero;
    }

    public static OpenTK.Mathematics.Vector3 GetLobbyCompanionStageOffset(string sceneName)
    {
        var leader = GetLobbyCharacterStageOffset(sceneName);
        return new OpenTK.Mathematics.Vector3(leader.X - 0.72f, leader.Y - 0.005f, leader.Z - 0.08f);
    }

    public int LoadedMeshCount { get; private set; }
    public List<string> SummaryLines { get; } = [];
    public string? AppliedCmsBackplateName { get; private set; }
    private readonly HashSet<string> _visitedBps = new(StringComparer.OrdinalIgnoreCase);
    private FortnitePorting.Rendering.Data.Textures.Texture2D? _cmsBackplateTex;
    private FortnitePorting.Rendering.Data.Textures.Texture2D? _defaultBackplateTex;
    private MeshActor? _backplateQuadActor;
    private readonly List<Core.ActiveLobbyLight> _rawCookedLights = [];
    private readonly bool _isWinterfestTheme;
    private readonly bool _isLobbyStage;

    public BlueprintActor(UObject blueprintAsset, Transform? transform = null) : base(blueprintAsset.Name)
    {
        Components.Add(new SpatialComponent("BlueprintRoot", transform));
        _isLobbyStage = blueprintAsset.Name.Contains("Lobby", StringComparison.OrdinalIgnoreCase);
        if (_isLobbyStage)
        {
            Core.Scene.ActiveLobbyLights.Clear();
            Core.Scene.ActiveSceneEnvironment = null;
        }
        string? extractedLutPath = null;
        try
        {
            var pkgExports = blueprintAsset.Owner?.GetExports();
            if (pkgExports is not null)
            {
                var extracted = Systems.SceneEnvironmentLoader.Extract(pkgExports, blueprintAsset.Name);
                if (extracted.HasPostProcess || extracted.HasHeightFog || extracted.Lights.Count > 0 || extracted.Cameras.Count > 0)
                {
                    Core.Scene.ActiveSceneEnvironment = extracted;
                    extractedLutPath = extracted.ColorGradingLutPath;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[BlueprintActor] Optional SceneEnvironmentLoader scan skipped for '{Name}'", blueprintAsset.Name);
        }
        if (_isLobbyStage)
            Systems.SceneEnvironmentLoader.LoadColorGradingLut(extractedLutPath, fallbackToDefaultLobbyLut: true);
        var hasBpSkyCube = false;
        if (Core.Scene.ActiveSceneEnvironment is { } bpEnv)
        {
            var cubePath = bpEnv.AmbientCubemapPath ?? bpEnv.SkyLightCubemapPath;
            if (!string.IsNullOrWhiteSpace(cubePath))
                hasBpSkyCube = Systems.SceneEnvironmentLoader.LoadEnvironmentCubemap(cubePath, bpEnv.AmbientCubemapIntensity);
        }
        var bestCms = FortniteCmsCache.FindBestForScene(blueprintAsset.Name);
        if (bestCms is not null)
        {
            _cmsBackplateTex = FortniteCmsCache.LoadTexture2D(bestCms.FilePath, maxDim: 2048);
            _defaultBackplateTex = _cmsBackplateTex;
            if (_cmsBackplateTex is not null)
            {
                AppliedCmsBackplateName = bestCms.FileName;
                SummaryLines.Add($"  [CMS_BACKPLATE] '{bestCms.FileName}' ({_cmsBackplateTex.Width}x{_cmsBackplateTex.Height})");
            }
        }
        _isWinterfestTheme = blueprintAsset.Name.Contains("4410", StringComparison.OrdinalIgnoreCase)
                             || blueprintAsset.Name.Contains("Winterfest", StringComparison.OrdinalIgnoreCase)
                             || (AppliedCmsBackplateName?.Contains("winterfest", StringComparison.OrdinalIgnoreCase) ?? false);
        // Daytime season lobbies (e.g. BP_Season4300Lobby) inherit SkyLight3.Cubemap from Frontend_Lobby_Background.umap
        // which is NOT inside the BP_*Lobby.uasset itself.
        if (_isLobbyStage && !hasBpSkyCube && !_isWinterfestTheme
            && !blueprintAsset.Name.Contains("4400", StringComparison.OrdinalIgnoreCase))
        {
            if (Systems.SceneEnvironmentLoader.LoadEnvironmentCubemap(Season4300Stage.SkyCubemapPath, 1.15f))
                SummaryLines.Add("  [SKY_IBL] Frontend_Lobby_Background SkyLight3 -> Cubemap_S8_Day");
        }
        LoadBlueprintPackage(blueprintAsset, this, depth: 0);
        if (_isLobbyStage)
        {
            PublishCookedLobbyLights();
            if (_isWinterfestTheme && _cmsBackplateTex is not null)
                AddWinterfestGroundMistQuad(this);
            else if (_cmsBackplateTex is null && !Name.Contains("4400", StringComparison.OrdinalIgnoreCase))
            {
                SummaryLines.Add($"  [CMS_BACKPLATE] Missing external CMS background for '{Name}'; rendering real .pak stage + sky.");
                Log.Information("[CMS_BACKPLATE] Missing external CMS background for '{Name}'; falling back to real .pak stage + sky.", Name);
            }
            // Universal squad pads & floor for ALL BP_Season*Lobby scenes (v44.10, v44.00, v43.10, etc.)!
            AddRealSquadLobbyPads(this, useWinterfestStageCoords: _isWinterfestTheme);
        }
    }

    public void SetCustomBackplateTexture(FortnitePorting.Rendering.Data.Textures.Texture2D? tex, string? label = null)
    {
        var chosen = tex ?? _defaultBackplateTex;
        if (_backplateQuadActor?.MeshComponent.Renderer is StaticMeshRenderer qSmr && qSmr.Materials.Length > 0 && qSmr.Materials[0] is { } qMat && chosen is not null)
        {
            qMat.Diffuse[0] = chosen;
            qMat.DiffuseTexName = label ?? chosen.DebugName;
            return;
        }
        // Fallback: if this Blueprint had no CMS quad (e.g. BP_Season4400Lobby / v43.10), tint/swap any SM_FrontendBackPlate mesh!
        if (chosen is null) return;
        foreach (var ch in Children.OfType<MeshActor>())
        {
            if (!ch.Name.Contains("BackPlate", StringComparison.OrdinalIgnoreCase)) continue;
            if (ch.MeshComponent.Renderer is StaticMeshRenderer smr && smr.Materials.Length > 0 && smr.Materials[0] is { } mat)
            {
                mat.Diffuse[0] = chosen;
                mat.DiffuseTexName = label ?? chosen.DebugName;
                mat.IsUnlit = true;
                mat.BaseColorTint = OpenTK.Mathematics.Vector3.One;
            }
        }
    }

    private void PublishCookedLobbyLights()
    {
        if (_rawCookedLights.Count == 0) return;
        // Prefer strongest 4 PC/non-mobile lights normalized cleanly for our PBR shader scale
        var picked = _rawCookedLights
            .OrderByDescending(l => l.Intensity)
            .Take(4)
            .ToList();
        foreach (var l in picked)
        {
            // Normalize UE5 cd/unit intensity into balanced linear PBR lobby accent range (never blows out skin/snow!)
            var normInt = Math.Clamp(l.Intensity * 0.28f, 0.12f, 1.35f);
            Core.Scene.ActiveLobbyLights.Add(l with { Intensity = normInt });
        }
        SummaryLines.Add($"  [LOBBY_LIGHTS] published {picked.Count} cooked local light(s) to PBR shaders");
    }

    /// <summary>
    /// Spawns Fortnite's real 3D circular metallic squad pads (SM_LobbyLightDisc_Floating) at the EXACT
    /// cooked PedestalGroup_Primary3 coordinates for Winterfest 44.10, or origin-relative squad layout
    /// for all other seasons (BP_Season4400Lobby, v43.10 BP_Season4300Lobby, etc.).
    /// </summary>
    private void AddRealSquadLobbyPads(Actor parent, bool useWinterfestStageCoords)
    {
        if (StaticMeshLoader is null) return;
        const string padPath = "FortniteGame/Content/UI/Foundation/Lobby/Meshes/SM_LobbyLightDisc_Floating.SM_LobbyLightDisc_Floating";
        var padMesh = StaticMeshLoader(padPath);
        if (padMesh is null) return;

        var isDesert4300Theme = Name.Contains("4300", StringComparison.OrdinalIgnoreCase);
        var isInfinityLobby = Name.Contains("4400", StringComparison.OrdinalIgnoreCase);
        var groupRel = useWinterfestStageCoords
            ? (Winterfest4410Stage.PedestalGroupWorldOriginCm - Winterfest4410Stage.BpWorldOriginCm)
            : new FVector(6f, -54f, isDesert4300Theme ? Season4300Stage.PadLiftCm : 0f);
        var padEmissiveObj = !isInfinityLobby
            ? TextureCache.TryLoadTextureByPath("FortniteGame/Content/UI/Foundation/Lobby/Textures/T_LobbyLightDisc_Floating_E.T_LobbyLightDisc_Floating_E")
            : null;
        var padEmissiveTex = padEmissiveObj is not null ? TextureCache.GetOrCreate(padEmissiveObj, 512) : null;
        foreach (var (lbl, localCm, yawDeg, scl) in Winterfest4410Stage.Pedestals)
        {
            // TeamMemberPedestal.SM_Lobby_Character_Pad sits at Z=-3.0cm and Yaw=-90° so disc top aligns flush at Z=0!
            // On BP_Season4300Lobby, seat pads flush into the sand (~4.5cm chrome bevel rim exposed, skirt buried!).
            var posCm = new FVector(
                groupRel.X + localCm.X,
                groupRel.Y + localCm.Y,
                groupRel.Z + localCm.Z - 3.0f);
            var tf = new FTransform(new FRotator(0f, yawDeg - 90f, 0f), posCm, new FVector(scl, scl, scl));
            var padActor = new MeshActor(padMesh, tf) { Name = lbl };
            if (padActor.MeshComponent.Renderer is StaticMeshRenderer pSmr)
            {
                var isLeaderPad = lbl.Equals("LobbyPad_Leader", StringComparison.OrdinalIgnoreCase);
                for (var mi = 0; mi < pSmr.Materials.Length; mi++)
                {
                    if (pSmr.Materials[mi] is not { } srcMat) continue;
                    var padMat = srcMat.Clone();
                    if (!isInfinityLobby)
                    {
                        // Match shaded metallic gunmetal-blue bevels + crisp cyan top lip (41390.png) or bright silver-blue beach discs (s4300)
                        padMat.BaseColorTint = useWinterfestStageCoords
                            ? (isLeaderPad ? new OpenTK.Mathematics.Vector3(0.30f, 0.50f, 0.68f) : new OpenTK.Mathematics.Vector3(0.24f, 0.34f, 0.46f))
                            : (isLeaderPad ? new OpenTK.Mathematics.Vector3(0.58f, 0.68f, 0.78f) : new OpenTK.Mathematics.Vector3(0.48f, 0.56f, 0.66f));
                        if (padEmissiveTex is not null)
                        {
                            padMat.Emissive = padEmissiveTex;
                            padMat.EmissiveColor = isLeaderPad
                                ? new OpenTK.Mathematics.Vector3(0.08f, 0.92f, 1.00f) * (useWinterfestStageCoords ? 2.35f : 1.35f)
                                : new OpenTK.Mathematics.Vector3(0.00f, 0.44f, 0.70f) * (useWinterfestStageCoords ? 0.08f : 0.14f);
                        }
                    }
                    pSmr.Materials[mi] = padMat;
                }
            }
            parent.Children.Add(padActor);
            LoadedMeshCount++;
        }
        SummaryLines.Add($"  [LOBBY_PADS] spawned {Winterfest4410Stage.Pedestals.Length} SM_LobbyLightDisc_Floating pads (winterfestCoords={useWinterfestStageCoords}, desert4300={isDesert4300Theme}, emissiveRing={padEmissiveTex is not null})");

        // Universal lobby floor: spawn real SM_Lobby_Floor for EVERY BP_Season*Lobby (Winterfest, Infinity 4400, 4300 Desert, etc.)
        // so floating squad discs & characters never hang in empty space!
        var floorMesh = StaticMeshLoader("FortniteGame/Content/UI/Foundation/Lobby/meshes/SM_Lobby_Floor.SM_Lobby_Floor");
        if (floorMesh is not null)
        {
            var isInfinityTheme = Name.Contains("4400", StringComparison.OrdinalIgnoreCase);
            var floorRelCm = useWinterfestStageCoords
                ? (Winterfest4410Stage.LobbyFloorWorldCm - Winterfest4410Stage.BpWorldOriginCm)
                : new FVector(0f, 0f, isDesert4300Theme ? -2.5f : -1.5f);
            var floorYaw = useWinterfestStageCoords ? Winterfest4410Stage.LobbyFloorYawDeg : 0f;
            var floorScl = useWinterfestStageCoords ? FVector.OneVector : new FVector(2.2f, 2.2f, 1.0f);
            var floorTf = new FTransform(new FRotator(0f, floorYaw, 0f), floorRelCm, floorScl);
            var floorActor = new MeshActor(floorMesh, floorTf) { Name = "SM_Lobby_Floor" };
            if (floorActor.MeshComponent.Renderer is StaticMeshRenderer fSmr)
            {
                var floorDiffObj = useWinterfestStageCoords
                    ? TextureCache.TryLoadTextureByPath("FortniteGame/Content/UI/Foundation/Lobby/textures/T_Lobby_Floor_C.T_Lobby_Floor_C")
                    : isDesert4300Theme
                        ? TextureCache.TryLoadTextureByPath("FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_D_s4300.T_Hera_Sand_A_D_s4300")
                        : null;
                var floorDiffTex = floorDiffObj is not null ? TextureCache.GetOrCreate(floorDiffObj) : null;
                var floorNormObj = useWinterfestStageCoords
                    ? TextureCache.TryLoadTextureByPath("FortniteGame/Content/Athena/Environments/Landscape/Textures/T_Athena_Snow_01_N.T_Athena_Snow_01_N")
                    : isDesert4300Theme
                        ? TextureCache.TryLoadTextureByPath("FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_N_s4300.T_Hera_Sand_A_N_s4300")
                        : null;
                var floorNormTex = floorNormObj is not null ? TextureCache.GetOrCreate(floorNormObj, 512) : null;
                var key = Winterfest4410Stage.KeyLightTint;
                var sky = Winterfest4410Stage.SkyLightTint;
                var floorTint = useWinterfestStageCoords
                    ? new OpenTK.Mathematics.Vector3(key.X * sky.X, key.Y * sky.Y, key.Z * sky.Z)
                    : isInfinityTheme
                        ? new OpenTK.Mathematics.Vector3(0.055f, 0.068f, 0.21f)
                        : isDesert4300Theme
                            ? new OpenTK.Mathematics.Vector3(1.04f, 0.84f, 0.56f)
                            : new OpenTK.Mathematics.Vector3(0.58f, 0.62f, 0.68f);
                foreach (var mat in fSmr.Materials)
                {
                    if (mat is null) continue;
                    if (floorDiffTex is not null)
                    {
                        mat.Diffuse[0] = floorDiffTex;
                        mat.DiffuseTexName = isDesert4300Theme ? "T_Hera_Sand_A_D_s4300" : "T_Lobby_Floor_C";
                    }
                    else if (!useWinterfestStageCoords)
                    {
                        mat.Diffuse[0] = FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value;
                        mat.DiffuseTexName = isInfinityTheme ? "InfinityStageFloor" : "NeutralStageFloor";
                        mat.ScalarRoughness = isInfinityTheme ? 0.44f : 0.78f;
                        mat.ScalarMetallic = isInfinityTheme ? 0.12f : 0.0f;
                    }
                    if (floorNormTex is not null)
                    {
                        mat.Normals[0] = floorNormTex;
                        mat.NormalTexName = isDesert4300Theme ? "T_Hera_Sand_A_N_s4300" : "T_Athena_Snow_01_N";
                    }
                    mat.IsMatteNaturalSurface = useWinterfestStageCoords || !isInfinityTheme;
                    mat.BaseColorTint = floorTint;
                    mat.TintAllLayers = true;
                }
            }
            parent.Children.Add(floorActor);
            LoadedMeshCount++;
            SummaryLines.Add($"  [LOBBY_FLOOR] real SM_Lobby_Floor (winterfest={useWinterfestStageCoords}, infinity={isInfinityTheme}) at rel=({floorRelCm.X:F1},{floorRelCm.Y:F1},{floorRelCm.Z:F2})cm");
        }

        // Replace base M_BackPlate_Floor (ov=0 sand mounds/fake floor) on BP_Season4300Lobby with real Season 43.00 sand textures
        // so zero Winterfest snow patches leak through desert dunes!
        if (isDesert4300Theme)
        {
            var sandDiffObj = TextureCache.TryLoadTextureByPath("FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_D_s4300.T_Hera_Sand_A_D_s4300");
            var sandNormObj = TextureCache.TryLoadTextureByPath("FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_N_s4300.T_Hera_Sand_A_N_s4300");
            var sandSpecObj = TextureCache.TryLoadTextureByPath("FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_S_s4300.T_Hera_Sand_A_S_s4300");
            var sandDiff = sandDiffObj is not null ? TextureCache.GetOrCreate(sandDiffObj) : null;
            var sandNorm = sandNormObj is not null ? TextureCache.GetOrCreate(sandNormObj, 512) : null;
            var sandSpec = sandSpecObj is not null ? TextureCache.GetOrCreate(sandSpecObj, 512) : null;
            if (sandDiff is not null)
            {
                var sandTint = new OpenTK.Mathematics.Vector3(1.04f, 0.84f, 0.56f);
                var patched = 0;
                static IEnumerable<MeshActor> WalkMeshActors(Actor root)
                {
                    if (root is MeshActor m) yield return m;
                    foreach (var ch in root.Children)
                    {
                        foreach (var sub in WalkMeshActors(ch))
                            yield return sub;
                    }
                }
                foreach (var ma in WalkMeshActors(parent))
                {
                    if (ma.MeshComponent.Renderer is not StaticMeshRenderer smr) continue;
                    foreach (var mat in smr.Materials)
                    {
                        if (mat is null) continue;
                        if (!mat.BaseMaterialName.Contains("M_BackPlate_Floor", StringComparison.OrdinalIgnoreCase)
                            && !mat.SourceName.Contains("M_BackPlate_Floor", StringComparison.OrdinalIgnoreCase))
                            continue;
                        mat.Diffuse[0] = sandDiff;
                        mat.DiffuseTexName = "T_Hera_Sand_A_D_s4300";
                        if (sandNorm is not null) { mat.Normals[0] = sandNorm; mat.NormalTexName = "T_Hera_Sand_A_N_s4300"; }
                        if (sandSpec is not null) { mat.SpecularMasks[0] = sandSpec; mat.SpecularTexName = "T_Hera_Sand_A_S_s4300"; mat.HasRealSpecularMap = true; }
                        mat.IsMatteNaturalSurface = true;
                        mat.ScalarRoughness = 0.88f;
                        mat.ScalarMetallic = 0.0f;
                        mat.BaseColorTint = sandTint;
                        mat.TintAllLayers = true;
                        patched++;
                    }
                }
                if (patched > 0)
                    SummaryLines.Add($"  [DESERT_SAND_FIX] rebound {patched} base M_BackPlate_Floor slot(s) to real T_Hera_Sand_A_*_s4300");
            }
        }
    }

    /// <summary>
    /// Low-lying icy ground smoke quad using the real game texture from MI_FE_4410_GroundSmoke
    /// (T_GroundFog_Ambient_SubUV_8x8) tinted by ExponentialHeightFog3 DirectionalInscatteringLuminance (#82C8FF).
    /// </summary>
    private void AddWinterfestGroundMistQuad(Actor parent)
    {
        FortnitePorting.Rendering.Data.Textures.Texture2D? mistTex = null;
        string mistSource = "T_GroundFog_Ambient_SubUV_8x8";
        var realSmoke = TextureCache.PackageTextureLoader?.Invoke(
            "FortniteGame/Content/Effects/Fort_Effects/Textures/Smoke/T_GroundFog_Ambient_SubUV_8x8");
        if (realSmoke is not null)
        {
            // Extract one real tile from the 8x8 SubUV smoke atlas using true RGBA order with smooth vertical & horizontal fade
            var dec = realSmoke.Decode(512, Shared.Options.SharedExportOptions.Default);
            if (dec is not null && dec.Width >= 8 && dec.Height >= 8 && dec.Data.Length >= dec.Width * dec.Height * 4)
            {
                var sw = dec.Width;
                var sh = dec.Height;
                var src = dec.Data;
                var tw = Math.Max(1, sw / 8);
                var th = Math.Max(1, sh / 8);
                var ox = tw * 2;
                var oy = th * 2;
                var rgba = new byte[tw * th * 4];
                for (var y = 0; y < th; y++)
                {
                    var v = y / (float)Math.Max(1, th - 1);
                    var vertFade = MathF.Sin(Math.Clamp(v, 0f, 1f) * MathF.PI);
                    vertFade *= vertFade;
                    var sy = Math.Clamp(oy + y, 0, sh - 1);
                    for (var x = 0; x < tw; x++)
                    {
                        var u = x / (float)Math.Max(1, tw - 1);
                        var horizFade = MathF.Sin(Math.Clamp(u, 0f, 1f) * MathF.PI);
                        var sx = Math.Clamp(ox + x, 0, sw - 1);
                        var sIdx = (sy * sw + sx) * 4;
                        var pxR = src[sIdx];
                        var pxG = src[sIdx + 1];
                        var pxB = src[sIdx + 2];
                        var pxA = src[sIdx + 3];
                        var mask = MathF.Max(pxA / 255f, (pxR + pxG + pxB) / (3f * 255f));
                        var a = Math.Clamp((mask * 0.65f + 0.35f) * vertFade * horizFade * 0.24f, 0f, 0.28f);
                        var idx = (y * tw + x) * 4;
                        // Store neutral white RGB so each bank's BaseColorTint sets the exact icy cyan-blue color without squaring!
                        rgba[idx] = 255;
                        rgba[idx + 1] = 255;
                        rgba[idx + 2] = 255;
                        rgba[idx + 3] = (byte)(a * 255f);
                    }
                }
                mistTex = new FortnitePorting.Rendering.Data.Textures.Texture2D(
                    tw, th, rgba,
                    OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
                    OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
                    OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
                {
                    IsSrgb = true,
                    DebugName = mistSource
                };
                mistTex.Generate();
                OpenTK.Graphics.OpenGL.GL.BindTexture(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, mistTex.TextureHandle);
                OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureWrapS, (int)OpenTK.Graphics.OpenGL.TextureWrapMode.ClampToEdge);
                OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureWrapT, (int)OpenTK.Graphics.OpenGL.TextureWrapMode.ClampToEdge);
                OpenTK.Graphics.OpenGL.GL.BindTexture(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, 0);
                FortnitePorting.Rendering.Data.Textures.Texture.ResetUnitBindCache();
            }
        }
        if (mistTex is null)
        {
            SummaryLines.Add("  [CMS_MIST] skipped (T_GroundFog_Ambient_SubUV_8x8 unavailable)");
            return;
        }

        // Subtle low-lying icy ground mist matching real MI_FE_4410_GroundSmoke + 41390.png (does NOT wash out presents/candy canes!)
        (float glZ, float heightFrac, float yOffsetFrac, float alphaGain, byte r, byte g, byte b, string tag)[] mistBanks =
        [
            (-3.60f, 0.18f, -0.26f, 0.32f, 36, 148, 218, "CMS_LobbyGroundMist_Near"),
            (-7.20f, 0.24f, -0.22f, 0.36f, 48, 162, 228, "CMS_LobbyGroundMist_Mid")
        ];
        var camPos = Winterfest4410Stage.CameraPosGl;
        var camFwd = Winterfest4410Stage.CameraForwardGl;
        var n = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(0f, 0f, 1f, 1);
        var t = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(1f, 0f, 0f, 1);
        var w = StaticMeshMegaBuffer.DefaultWhiteColorFloat;
        foreach (var (glZ, heightFrac, yOffsetFrac, alphaGain, r, g, b, tag) in mistBanks)
        {
            var mistRayT = (glZ - camPos.Z) / MathF.Min(camFwd.Z, -0.01f);
            if (mistRayT <= 1.0f) continue;
            var mistHitGl = camPos + camFwd * mistRayT;
            var mistVisH = 2f * mistRayT * MathF.Tan(Winterfest4410Stage.VerticalFovDeg * (MathF.PI / 360f));
            var hh = mistVisH * heightFrac;
            var hw = mistVisH * 1.45f;
            float[] verts =
            [
                -hw, -hh, 0f, n, t, 0f, 1f, 0f, w,
                 hw, -hh, 0f, n, t, 1f, 1f, 0f, w,
                 hw,  hh, 0f, n, t, 1f, 0f, 0f, w,
                -hw,  hh, 0f, n, t, 0f, 0f, 0f, w
            ];
            uint[] idxArr = [0, 1, 2, 2, 3, 0];
            var boxCm = new FBox(new FVector(-hw * 100f, -10f, -hh * 100f), new FVector(hw * 100f, 10f, hh * 100f));
            var mistGeo = new SharedStaticMeshGeometry(boxCm, verts, idxArr, [new Section(0, 6, 0)]);
            var mistTf = new FTransform(
                new FRotator(0f, Winterfest4410Stage.CameraYawDeg + 90f, 0f),
                new FVector(mistHitGl.X * 100f, mistHitGl.Z * 100f, (mistHitGl.Y + mistVisH * yOffsetFrac) * 100f),
                FVector.OneVector);
            var mistActor = new MeshActor(tag, mistGeo, mistTf);
            if (mistActor.MeshComponent.Renderer is StaticMeshRenderer mSmr)
            {
                var mMat = new FortnitePorting.Rendering.Materials.Material(mistTex)
                {
                    SourceName = "MI_FE_4410_GroundSmoke",
                    BaseMaterialName = "M_FX_Generic_SwirlSmoke_Lit_01",
                    DiffuseTexName = mistSource,
                    IsUnlit = true,
                    IsTwoSided = true,
                    IsTranslucent = true,
                    IsAdditive = false,
                    IsShadowProxy = false,
                    AlphaCutoff = 0.01f,
                    BaseColorTint = new OpenTK.Mathematics.Vector3(r / 255f, g / 255f, b / 255f) * (alphaGain / 0.36f)
                };
                mSmr.Materials = [mMat];
            }
            parent.Children.Add(mistActor);
            LoadedMeshCount++;
        }
        SummaryLines.Add($"  [FE_GROUND_SMOKE] real '{mistSource}' x2 layered icy banks (#4AC8FF near Z=-2.35m, #5ED2FF mid Z=-6.50m)");
    }

    private void LoadBlueprintPackage(UObject bpAsset, Actor parent, int depth)
    {
        if (depth > 3) return;
        var ownerPkg = bpAsset.Owner;
        if (ownerPkg is null || !_visitedBps.Add(ownerPkg.Name)) return;

        var exports = ownerPkg.GetExports().ToList();
        var scs = exports.FirstOrDefault(e => e.ExportType.Equals("SimpleConstructionScript", StringComparison.OrdinalIgnoreCase));
        var handledComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (scs is not null && scs.TryGetValue(out FPackageIndex[] rootNodes, "RootNodes") && rootNodes is { Length: > 0 })
        {
            foreach (var nodePtr in rootNodes)
            {
                if (nodePtr is null || nodePtr.IsNull) continue;
                var nodeObj = nodePtr.Load();
                if (nodeObj is not null)
                    WalkScsNode(nodeObj, parent, handledComponents, depth);
            }
        }
        else if (scs is not null && scs.TryGetValue(out FPackageIndex[] allNodes, "AllNodes") && allNodes is { Length: > 0 })
        {
            foreach (var nodePtr in allNodes)
            {
                if (nodePtr is null || nodePtr.IsNull) continue;
                var nodeObj = nodePtr.Load();
                if (nodeObj is not null)
                    WalkScsNode(nodeObj, parent, handledComponents, depth);
            }
        }

        // Also catch any component templates directly inside the Blueprint package that weren't reached via RootNodes!
        foreach (var exp in exports)
        {
            if (handledComponents.Contains(exp.Name)) continue;
            if (exp is UStaticMeshComponent smc)
            {
                AddStaticMeshComponent(smc, parent, handledComponents, exp.Name);
            }
            else if (exp.ExportType.Equals("SkeletalMeshComponent", StringComparison.OrdinalIgnoreCase))
            {
                AddSkeletalMeshComponent(exp, parent, handledComponents, exp.Name);
            }
        }

        Log.Information("[BlueprintActor] Loaded '{Name}' -> {Count} meshes ({Lines} components)",
            bpAsset.Name, LoadedMeshCount, SummaryLines.Count);
    }

    private void WalkScsNode(UObject nodeObj, Actor parent, HashSet<string> handled, int depth)
    {
        if (!nodeObj.TryGetValue(out FPackageIndex compPtr, "ComponentTemplate") || compPtr is null || compPtr.IsNull)
            return;
        var comp = compPtr.Load();
        if (comp is null) return;
        if (!handled.Add(comp.Name)) return;

        Actor nextParent = parent;
        if (comp is UStaticMeshComponent smc)
        {
            var created = AddStaticMeshComponent(smc, parent, handled, comp.Name);
            if (created is not null) nextParent = created;
        }
        else if (comp.ExportType.Equals("SkeletalMeshComponent", StringComparison.OrdinalIgnoreCase))
        {
            var created = AddSkeletalMeshComponent(comp, parent, handled, comp.Name);
            if (created is not null) nextParent = created;
        }
        else if (comp.ExportType.Equals("ChildActorComponent", StringComparison.OrdinalIgnoreCase))
        {
            var childTf = ReadComponentTransform(comp);
            var nodeActor = new Actor(comp.Name);
            nodeActor.Components.Add(new SpatialComponent(comp.Name + "_Root", childTf));
            parent.Children.Add(nodeActor);
            nextParent = nodeActor;

            if (comp.TryGetValue(out FPackageIndex clsPtr, "ChildActorClass") && clsPtr is not null && !clsPtr.IsNull
                && clsPtr.Load() is { } childCls)
            {
                LoadBlueprintPackage(childCls, nodeActor, depth + 1);
            }
        }
        else if (comp.ExportType.Contains("LightComponent", StringComparison.OrdinalIgnoreCase))
        {
            var tf = ReadComponentTransform(comp);
            var p = new OpenTK.Mathematics.Vector3(tf.Translation.X * 0.01f, tf.Translation.Z * 0.01f, tf.Translation.Y * 0.01f);
            var q = new OpenTK.Mathematics.Quaternion(tf.Rotation.X, tf.Rotation.Z, tf.Rotation.Y, -tf.Rotation.W);
            var fwd = OpenTK.Mathematics.Vector3.Transform(new OpenTK.Mathematics.Vector3(1f, 0f, 0f), q);
            var kind = comp.ExportType.Contains("Spot", StringComparison.OrdinalIgnoreCase) ? "Spot"
                     : comp.ExportType.Contains("Rect", StringComparison.OrdinalIgnoreCase) ? "Area"
                     : comp.ExportType.Contains("Directional", StringComparison.OrdinalIgnoreCase) ? "Directional"
                     : "Point";
            var col = new OpenTK.Mathematics.Vector3(1f, 0.72f, 0.25f);
            if (comp.TryGetValue(out FColor lc, "LightColor"))
                col = new OpenTK.Mathematics.Vector3(lc.R / 255f, lc.G / 255f, lc.B / 255f);
            var range = Math.Clamp(comp.GetOrDefault("AttenuationRadius", 600f) * 0.01f, 0.6f, 30f);
            var outerCone = comp.GetOrDefault("OuterConeAngle", 44f);
            var srcW = Math.Clamp(comp.GetOrDefault("SourceWidth", 100f) * 0.01f, 0.3f, 8f);
            var srcH = Math.Clamp(comp.GetOrDefault("SourceHeight", 100f) * 0.01f, 0.3f, 8f);
            Core.Scene.DebugLights.Add(new Core.DebugLightGizmo(comp.Name, kind, p, OpenTK.Mathematics.Vector3.Normalize(fwd), col, range, outerCone, srcW, srcH));
            // Collect real cooked non-mobile Spot/Point lights so shaders react physically to EVERY Lobby's own light rig!
            var isVisible = comp.GetOrDefault("bVisible", true);
            var isMobileDup = comp.Name.Contains("Mobile", StringComparison.OrdinalIgnoreCase);
            var intensity = comp.GetOrDefault("Intensity", 1.0f);
            if (_isLobbyStage && isVisible && !isMobileDup && kind is "Spot" or "Point" && intensity > 0.05f)
            {
                var linCol = new OpenTK.Mathematics.Vector3(MathF.Pow(col.X, 2.2f), MathF.Pow(col.Y, 2.2f), MathF.Pow(col.Z, 2.2f));
                var innerDeg = comp.GetOrDefault("InnerConeAngle", outerCone * 0.45f);
                var cosOuter = MathF.Cos(Math.Clamp(outerCone, 5f, 89f) * (MathF.PI / 180f));
                var cosInner = MathF.Cos(Math.Clamp(innerDeg, 1f, outerCone) * (MathF.PI / 180f));
                var falloffExp = Math.Clamp(comp.GetOrDefault("LightFalloffExponent", 1.6f), 0.8f, 4.0f);
                var effRange = Math.Clamp(range, 3.0f, 35.0f);
                _rawCookedLights.Add(new Core.ActiveLobbyLight(p, OpenTK.Mathematics.Vector3.Normalize(fwd), linCol, intensity, effRange, cosOuter, cosInner, falloffExp, kind == "Spot" ? 1 : 0));
            }
            SummaryLines.Add($"  [LIGHT:{kind}] {comp.Name} pos=({p.X:F2},{p.Y:F2},{p.Z:F2})m range={range:F1}m int={intensity:F1}");
        }
        else if (comp.ExportType.Contains("CameraComponent", StringComparison.OrdinalIgnoreCase))
        {
            var tf = ReadComponentTransform(comp);
            var p = new OpenTK.Mathematics.Vector3(tf.Translation.X * 0.01f, tf.Translation.Z * 0.01f, tf.Translation.Y * 0.01f);
            var q = new OpenTK.Mathematics.Quaternion(tf.Rotation.X, tf.Rotation.Z, tf.Rotation.Y, -tf.Rotation.W);
            var fwd = OpenTK.Mathematics.Vector3.Transform(new OpenTK.Mathematics.Vector3(1f, 0f, 0f), q);
            var fov = comp.GetOrDefault("FieldOfView", 45f);
            Core.Scene.DebugCameras.Add(new Core.DebugCameraGizmo(comp.Name, p, OpenTK.Mathematics.Vector3.Normalize(fwd), fov));
            SummaryLines.Add($"  [CAMERA] {comp.Name} pos=({p.X:F2},{p.Y:F2},{p.Z:F2})m fov={fov:F1}°");
        }
        else if (comp is USceneComponent sceneComp)
        {
            var tf = ReadComponentTransform(sceneComp);
            var nodeActor = new Actor(comp.Name);
            nodeActor.Components.Add(new SpatialComponent(comp.Name + "_Root", tf));
            parent.Children.Add(nodeActor);
            nextParent = nodeActor;
        }

        if (nodeObj.TryGetValue(out FPackageIndex[] children, "ChildNodes") && children is { Length: > 0 })
        {
            foreach (var chPtr in children)
            {
                if (chPtr is null || chPtr.IsNull) continue;
                var chObj = chPtr.Load();
                if (chObj is not null)
                    WalkScsNode(chObj, nextParent, handled, depth);
            }
        }
    }

    private Actor? AddStaticMeshComponent(UStaticMeshComponent smc, Actor parent, HashSet<string> handled, string label)
    {
        handled.Add(smc.Name);
        // Honor real UE5 bVisible=false flags (e.g. hidden PilesofPresents_A/D, CP_SnowPile_4, Rock_Medium_B_A in BP_Season4410Lobby)
        if (!smc.GetOrDefault("bVisible", true))
        {
            SummaryLines.Add($"  [HIDDEN] {label} (bVisible=False)");
            return null;
        }
        if (!smc.GetStaticMesh().TryLoad(out UStaticMesh staticMesh) || staticMesh is null)
            return null;

        var tf = ReadComponentTransform(smc);
        var overrides = ReadOverrideMaterials(smc);

        if (smc is UInstancedStaticMeshComponent ismc && ismc.PerInstanceSMData is { Length: > 0 } instances)
        {
            var group = new Actor($"{label}_ISM[{instances.Length}]");
            group.Components.Add(new SpatialComponent(label + "_GroupRoot", tf));
            var count = Math.Min(instances.Length, 512);
            for (var i = 0; i < count; i++)
            {
                var instTf = instances[i].TransformData;
                var meshActor = new MeshActor(staticMesh, instTf, overrideMaterials: overrides)
                {
                    Name = $"{label}_{i}"
                };
                group.Children.Add(meshActor);
                LoadedMeshCount++;
            }
            parent.Children.Add(group);
            SummaryLines.Add($"  [ISM x{count}] {label} -> {staticMesh.Name} (ov={overrides.Count})");
            return group;
        }

        // Replace curved SM_FrontendBackPlate (whose UE UVs are transformed via ScaleX=1.142/ScaleY=0.604 + RT_Frontend_Backplate_Blur)
        // with a clean UV=[0..1] plane aligned perpendicular to the exact LS_Camera_Lobby_NewBR_Creative_Activation_44 ray
        // pushed back by M_FrontendBackplate_Master1.cameraOffset (-500cm -> GL Z=-11.706m) so CandyCane_D (-7.10m) renders in front!
        if (_cmsBackplateTex is not null
            && staticMesh.Name.Contains("FrontendBackPlate", StringComparison.OrdinalIgnoreCase))
        {
            var aspect = Math.Max(0.5f, _cmsBackplateTex.Width / (float)Math.Max(1, _cmsBackplateTex.Height));
            var planeY = (Winterfest4410Stage.BackplateLocalCm.Y + Winterfest4410Stage.BackplateCameraOffsetCm) * 0.01f; // -11.70586 m (GL Z)
            var camPos = Winterfest4410Stage.CameraPosGl;
            var camFwd = Winterfest4410Stage.CameraForwardGl;
            var rayT = (planeY - camPos.Z) / MathF.Min(camFwd.Z, -0.01f);
            var rayHitGl = camPos + camFwd * rayT;
            // Visible height at SM_FrontendBackPlate plane for exact UE vFOV (13.91°)
            var visibleH = 2f * rayT * MathF.Tan(Winterfest4410Stage.VerticalFovDeg * (MathF.PI / 360f));
            var quadH = visibleH * 1.015f;
            var quadW = quadH * aspect;
            var hw = quadW * 0.5f;
            var hh = quadH * 0.5f;
            var n = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(0f, 0f, 1f, 1);
            var t = StaticMeshMegaBuffer.PackInt2101010RevAsFloat(1f, 0f, 0f, 1);
            var w = StaticMeshMegaBuffer.DefaultWhiteColorFloat;
            float[] quadVerts =
            [
                // Bottom-Left (UV 0, 1)
                -hw, -hh, 0f, n, t, 0f, 1f, 0f, w,
                // Bottom-Right (UV 1, 1)
                 hw, -hh, 0f, n, t, 1f, 1f, 0f, w,
                // Top-Right (UV 1, 0)
                 hw,  hh, 0f, n, t, 1f, 0f, 0f, w,
                // Top-Left (UV 0, 0)
                -hw,  hh, 0f, n, t, 0f, 0f, 0f, w
            ];
            uint[] quadIdx = [0, 1, 2, 2, 3, 0];
            var boxCm = new FBox(new FVector(-hw * 100f, -10f, -hh * 100f), new FVector(hw * 100f, 10f, hh * 100f));
            var quadGeo = new SharedStaticMeshGeometry(boxCm, quadVerts, quadIdx, [new Section(0, 6, 0)]);
            // Orient facing the exact camera yaw (UE Yaw = -88.07° -> plane normal faces +Z/camera => Yaw = -88.07° + 90° = +1.93°)
            var quadLocCm = new FVector(rayHitGl.X * 100f, rayHitGl.Z * 100f, rayHitGl.Y * 100f);
            var quadTf = new FTransform(new FRotator(0f, Winterfest4410Stage.CameraYawDeg + 90f, 0f), quadLocCm, FVector.OneVector);
            var quadActor = new MeshActor("CMS_LobbyBackplate", quadGeo, quadTf);
            if (quadActor.MeshComponent.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer qSmr)
            {
                var qMat = new FortnitePorting.Rendering.Materials.Material(_cmsBackplateTex)
                {
                    SourceName = "CMS_LobbyBackplate_Mat",
                    BaseMaterialName = "M_FrontendBackplate_Master1",
                    DiffuseTexName = AppliedCmsBackplateName ?? _cmsBackplateTex.DebugName,
                    IsUnlit = true,
                    IsTwoSided = true,
                    IsTranslucent = false,
                    IsShadowProxy = false,
                    BaseColorTint = OpenTK.Mathematics.Vector3.One
                };
                qSmr.Materials = [qMat];
            }
            parent.Children.Add(quadActor);
            _backplateQuadActor = quadActor;
            LoadedMeshCount++;
            SummaryLines.Add($"  [CMS_QUAD] {quadW:F2}x{quadH:F2}m rayT={rayT:F2}m at GL=({rayHitGl.X:F2},{rayHitGl.Y:F2},{rayHitGl.Z:F2}) -> '{AppliedCmsBackplateName}'");
            return quadActor;
        }

        var single = new MeshActor(staticMesh, tf, overrideMaterials: overrides)
        {
            Name = label
        };
        if (_isWinterfestTheme && single.MeshComponent.Renderer is StaticMeshRenderer wfSmr)
            ApplyWinterfestNightColorGrade(wfSmr, staticMesh.Name);
        parent.Children.Add(single);
        LoadedMeshCount++;
        SummaryLines.Add($"  [SM] {label} -> {staticMesh.Name} pos=({tf.Translation.X * 0.01f:F1},{tf.Translation.Y * 0.01f:F1},{tf.Translation.Z * 0.01f:F1}) scale=({tf.Scale3D.X:F1},{tf.Scale3D.Y:F1},{tf.Scale3D.Z:F1}) ov={overrides.Count}");
        return single;
    }

    private Actor? AddSkeletalMeshComponent(UObject comp, Actor parent, HashSet<string> handled, string label)
    {
        handled.Add(comp.Name);
        USkeletalMesh? skMesh = null;
        if (comp.TryGetValue(out FPackageIndex skPtr, "SkeletalMesh") && skPtr is not null && !skPtr.IsNull)
            skPtr.TryLoad(out skMesh);
        if (skMesh is null && comp.TryGetValue(out FPackageIndex skaPtr, "SkinnedAsset") && skaPtr is not null && !skaPtr.IsNull)
            skaPtr.TryLoad(out skMesh);
        if (skMesh is null) return null;

        var tf = ReadComponentTransform(comp);
        var overrides = ReadOverrideMaterials(comp);
        var actor = new MeshActor(skMesh, tf, overrideMaterials: overrides) { Name = label };
        parent.Children.Add(actor);
        LoadedMeshCount++;
        SummaryLines.Add($"  [SK] {label} -> {skMesh.Name} ov={overrides.Count}");
        return actor;
    }

    private static FTransform ReadComponentTransform(UObject comp)
    {
        if (comp is USceneComponent sc)
            return new FTransform(sc.GetRelativeRotation(), sc.GetRelativeLocation(), sc.GetRelativeScale3D());

        var loc = comp.GetOrDefault("RelativeLocation", FVector.ZeroVector);
        var rot = comp.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
        var scl = comp.GetOrDefault("RelativeScale3D", FVector.OneVector);
        return new FTransform(rot, loc, scl);
    }

    private static Dictionary<int, UMaterialInterface> ReadOverrideMaterials(UObject comp)
    {
        var dict = new Dictionary<int, UMaterialInterface>();
        if (comp.TryGetValue(out FPackageIndex[] ovs, "OverrideMaterials") && ovs is { Length: > 0 })
        {
            for (var i = 0; i < ovs.Length; i++)
            {
                if (ovs[i] is not null && !ovs[i].IsNull && ovs[i].TryLoad<UMaterialInterface>(out var mi) && mi is not null)
                    dict[i] = mi;
            }
        }
        return dict;
    }

    /// <summary>
    /// Color-corrects Winterfest 44.10 3D snow/props to match the cool icy cyan-blue moonlight palette
    /// of mkart-fnbr-44-10-winterfest-lobbybg-final-4k-v2 (never touches the player character!).
    /// </summary>
    private static void ApplyWinterfestNightColorGrade(StaticMeshRenderer smr, string meshName)
    {
        var isSnowGround = meshName.Contains("TempSandMesh", StringComparison.OrdinalIgnoreCase)
                           || meshName.Contains("SnowPile", StringComparison.OrdinalIgnoreCase);
        var isRock = meshName.Contains("Rock", StringComparison.OrdinalIgnoreCase);
        var isFoliage = meshName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                        || meshName.Contains("Bush", StringComparison.OrdinalIgnoreCase);

        foreach (var mat in smr.Materials)
        {
            if (mat is null) continue;
            // Tints derived directly from cooked UE5 lighting assets:
            // BP_Season4410Lobby.Key_PC = RGB(199,215,255) & Frontend_Lobby_Background.SkyLight4_Mobile = #D7FAFF (215,250,255)
            var key = Winterfest4410Stage.KeyLightTint;
            var sky = Winterfest4410Stage.SkyLightTint;
            if (isSnowGround || mat.SourceName.Contains("BackPlate_Floor", StringComparison.OrdinalIgnoreCase)
                             || mat.SourceName.Contains("SnowPile", StringComparison.OrdinalIgnoreCase))
            {
                mat.BaseColorTint = new OpenTK.Mathematics.Vector3(key.X * sky.X, key.Y * sky.Y, key.Z * sky.Z);
                mat.TintAllLayers = true;
            }
            else if (isFoliage)
            {
                if (mat.SourceName.Contains("Trunk", StringComparison.OrdinalIgnoreCase))
                    mat.BaseColorTint = key;
                else
                    mat.BaseColorTint = new OpenTK.Mathematics.Vector3(key.X * sky.X, key.Y * sky.Y, 1.0f);
            }
            else if (isRock)
            {
                mat.BaseColorTint = key;
            }
            else
            {
                // Candy canes & presents lit by Key_PC RGB(199, 215, 255)
                mat.BaseColorTint = new OpenTK.Mathematics.Vector3(0.88f, 0.93f, 1.00f);
            }
        }
    }
}
