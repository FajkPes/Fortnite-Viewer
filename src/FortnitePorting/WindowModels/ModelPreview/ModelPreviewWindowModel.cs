using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Animation.CurveExpression;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse_Conversion.Textures;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Application;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Models.Map;
using FortnitePorting.Models.Rendering;
using FortnitePorting.Models.Viewers;
using FortnitePorting.Rendering;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Animation.Montage;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using Material.Icons;
using OpenTK.Mathematics;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.WindowModels;

public record ViewModeOption(ERenderViewMode Mode, string Label, MaterialIconKind Icon);

public record BackgroundPresetOption(string Label, Vector3 Color);

public record LobbyPoseOption(string Label, UAnimMontage? Montage);

public record TerrainQualityOption(int MipLevel, string Label);

public record TerrainShadingOption(int Mode, string Label);

public record ObjectLodModeOption(int Mode, string Label);

public record TargetFpsOption(int Mode, string Label);

public record TextureMipModeOption(int Mode, string Label);

public record TextureResCapOption(int MaxSize, string Label);

[Transient]
public partial class ModelPreviewWindowModel(SettingsService settings, CUE4ParseService ueParse) : WindowModelBase
{
    [ObservableProperty] private SettingsService _settings = settings;
    private readonly CUE4ParseService _ueParse = ueParse;

    [ObservableProperty] private RenderingXControl? _control;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private int _loadCount;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private string _loadName = string.Empty;
    [ObservableProperty] private bool _isLoadingWorld;

    [ObservableProperty] private static RenderingXContext? _context;
    [ObservableProperty] private static Scene _scene = null!;
    [ObservableProperty] private static Actor _previewRoot = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ObjectDisplayName), nameof(ObjectTypeName), nameof(ObjectIcon))]
    private UObject? _primaryObject;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ObjectDisplayName))]
    private string? _customDisplayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ObjectTypeName))]
    private string? _customTypeName;

    public string ObjectDisplayName => !string.IsNullOrWhiteSpace(CustomDisplayName)
        ? CustomDisplayName
        : PrimaryObject?.Name ?? "No Object";

    public string ObjectTypeName => !string.IsNullOrWhiteSpace(CustomTypeName)
        ? CustomTypeName
        : PrimaryObject?.ExportType ?? string.Empty;

    public Bitmap? ObjectIcon => PrimaryObject?.GetEditorIconBitmap();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnimationDisplayName), nameof(AnimationTypeName), nameof(AnimationIcon))]
    private UAnimationAsset? _currentAnimation;

    public string AnimationDisplayName => CurrentAnimation?.Name ?? string.Empty;
    public string AnimationTypeName => CurrentAnimation?.ExportType ?? string.Empty;
    public Bitmap? AnimationIcon => CurrentAnimation?.GetEditorIconBitmap();

    [ObservableProperty] private bool _hasPreviewContent;
    [ObservableProperty] private bool _isInspectorOpen = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSceneEnvironmentControls), nameof(ShowTerrainAndWaterToggles), nameof(CanSaveMapSnapshot), nameof(CanSaveAnySnapshot))]
    private bool _hasMapTerrainSource;
    public bool ShowSceneEnvironmentControls => HasMapTerrainSource || IsLobbySceneActive;
    [ObservableProperty] private bool _showTerrain;
    [ObservableProperty] private bool _isLoadingTerrain;
    [ObservableProperty] private bool _useTerrainMinimap = true;

    public TerrainQualityOption[] TerrainQualityOptions { get; } =
    [
        new(-1, "Auto LOD (Ultra Near)"),
        new(4, "Ultra Fast (Mip 4)"),
        new(3, "Fast (Mip 3)"),
        new(2, "Medium (Mip 2)"),
        new(1, "High (Mip 1)"),
        new(0, "Ultra (Mip 0)")
    ];

    [ObservableProperty] private TerrainQualityOption _selectedTerrainQuality;
    [ObservableProperty] private float _terrainLodAggressiveness = 3.0f;

    public TerrainShadingOption[] TerrainShadingOptions { get; } =
    [
        new(0, "Procedural UE5 (Weightmaps + Slope)"),
        new(1, "Real Game Textures (UE5 Files)"),
        new(2, "Weightmaps + Minimap Match"),
        new(3, "Minimap Projection")
    ];

    [ObservableProperty] private TerrainShadingOption _selectedTerrainShading;
    [ObservableProperty] private float _terrainBlendSharpness = 0.40f;
    [ObservableProperty] private float _terrainBrightness = RenderSettings.DefaultTerrainBrightness;
    [ObservableProperty] private float _terrainSaturation = 1.0f;
    [ObservableProperty] private float _terrainGrassWeight = 1.0f;
    [ObservableProperty] private float _terrainGravelWeight = 1.0f;
    [ObservableProperty] private float _terrainSandWeight = 1.0f;
    [ObservableProperty] private float _terrainMudWeight = 1.0f;
    [ObservableProperty] private float _terrainGrassBrightness = 1.0f;
    [ObservableProperty] private float _terrainGravelBrightness = RenderSettings.DefaultTerrainGravelBrightness;
    [ObservableProperty] private float _terrainRoadBrightness = RenderSettings.DefaultTerrainRoadBrightness;
    [ObservableProperty] private float _terrainSandBrightness = RenderSettings.DefaultTerrainSandBrightness;
    [ObservableProperty] private float _terrainMudBrightness = 1.0f;
    [ObservableProperty] private float _terrainGrassSaturation = 1.0f;
    [ObservableProperty] private float _terrainGravelSaturation = 1.0f;
    [ObservableProperty] private float _terrainSandSaturation = 1.0f;
    [ObservableProperty] private float _terrainMudSaturation = 1.0f;
    [ObservableProperty] private float _terrainCliffStrength = 1.0f;
    [ObservableProperty] private float _terrainCliffBrightness = 1.0f;
    [ObservableProperty] private float _terrainCliffSaturation = 1.0f;
    [ObservableProperty] private float _terrainCherryWeight = 1.0f;
    [ObservableProperty] private float _terrainCherryBrightness = 1.0f;
    [ObservableProperty] private float _terrainCherrySaturation = 1.0f;
    [ObservableProperty] private float _terrainTealWeight = 1.0f;
    [ObservableProperty] private float _terrainTealBrightness = 1.0f;
    [ObservableProperty] private float _terrainTealSaturation = 1.0f;
    [ObservableProperty] private bool _enableRvtTerrainBlend = true;
    [ObservableProperty] private bool _enableCelShading;
    [ObservableProperty] private string _layerPresetStatusText = string.Empty;

    private Actor? _terrainRoot;
    private Actor? _rvtFoliageRoot;
    private Actor? _treeLeafScatterRoot;
    private readonly List<FortnitePorting.Rendering.Renderers.GroundScatterLayerConfig> _activeScatterLayers = [];
    private FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TerrainHeightSampler? _terrainHeightSampler;
    public bool TrySampleTerrainHeight(float wx, float wz, out float y)
    {
        if (_terrainHeightSampler is { } sampler && sampler.TrySample(wx, wz, out y, out _, out _, out _))
            return true;
        y = 0f;
        return false;
    }
    private float _baseWaterLevel = -0.46f;
    private readonly HashSet<string> _streamedWaterBodyNames = new(StringComparer.OrdinalIgnoreCase);
    private MapInfo? _currentMapInfo;
    private bool _suppressTerrainToggle;
    private bool _suppressUseTexturesHandler;
    private bool _hasDeferredMaterials;
    private bool _isWorldSceneActive;
    private bool _isCustomLobbyEnvActive;
    private bool _isInfinityLobbyEnvActive;
    private bool _isDesert4300LobbyEnvActive;
    public string LastDeferredMaterialsTimingSummary { get; private set; } = string.Empty;
    public (int OverrideParamCount, int MorphsApplied, int SocketAttachments) LastOutfitStats { get; private set; }
    private readonly HashSet<MeshActor> _companionSkeletalActors = [];
    private static Action<Vector3, float>? _activeDragHandler;
    private Vector3 _characterDragOffset = Vector3.Zero;
    private float _characterDragYaw;
    private float _shakeRemaining;
    private readonly List<(Vector3 Center, float Radius)> _sharedBodyColliders = new(8);
    private static UCurveExpressionsDataAsset? _cachedLegacyTo3L;
    private static UCurveExpressionsDataAsset? _cachedThreeLToLegacy;
    private static bool _curveMappingsLoaded;

    private static (UCurveExpressionsDataAsset? LegacyTo3L, UCurveExpressionsDataAsset? ThreeLToLegacy) GetFacialCurveMappings()
    {
        if (!_curveMappingsLoaded && UEParse.Provider is { } provider)
        {
            _curveMappingsLoaded = true;
            provider.TryLoadPackageObject(
                "FortniteGame/Content/Characters/Player/Common/Fortnite_Base_Head/Facials/CurveMappings/FN_LegacyTo3L_Main_Mapping",
                out _cachedLegacyTo3L);
            provider.TryLoadPackageObject(
                "FortniteGame/Content/Characters/Player/Common/Fortnite_Base_Head/Facials/CurveMappings/FN_3LToLegacy_Main_Mapping",
                out _cachedThreeLToLegacy);
        }
        return (_cachedLegacyTo3L, _cachedThreeLToLegacy);
    }

    private sealed class OutfitSpawnContext
    {
        public List<MaterialOverrideParamSet> ParamOverrides { get; } = [];
        public Dictionary<string, float> OverrideMorphs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ECustomHatType? ActiveHatType { get; set; }
        public FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomGender BodyGender { get; set; } = FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomGender.Male;
        public FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomBodyType BodyType { get; set; } = FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomBodyType.Medium;
        public FLinearColor? HeadSkinColor { get; set; }
        public MeshActor? PrimaryBodyActor { get; set; }
        public MeshActor? PrimaryHeadActor { get; set; }
        public Dictionary<string, (string BoneName, FTransform Relative)> BodySockets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(MeshActor Actor, string SocketName, FortnitePorting.Exporting.Models.ExportAttachMeta? Meta)> PendingAttachments { get; } = [];
        public int MorphsApplied { get; set; }
        public int SocketAttachments { get; set; }
    }

    private FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomGender _activeOutfitGender = FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomGender.Female;
    private FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomBodyType _activeOutfitBodyType = FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomBodyType.Medium;

    private static bool TryResolveAttachmentTransform(
        FortnitePorting.Rendering.Animation.Pose.SkeletalPoseEvaluator pose,
        FortnitePorting.Exporting.Models.ExportAttachMeta? attachMeta,
        string fallbackSocket,
        bool isBackpack,
        bool isHatOrHeadAccessory,
        FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomGender bodyGender,
        FortnitePorting.CUE4Parse.Models.Fortnite.Enums.EFortCustomBodyType bodyType,
        out string resolvedSource,
        out FTransform resultTransform,
        FortnitePorting.Rendering.Animation.Pose.SkeletalPoseEvaluator? secondaryPose = null)
    {
        if (attachMeta is { AttachToSocket: false })
        {
            resolvedSource = "BindSpace(Identity)";
            resultTransform = FTransform.Identity;
            return true;
        }

        var candidates = new List<string>(6);
        static void AddUnique(List<string> list, string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!list.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                list.Add(name);
        }

        AddUnique(candidates, attachMeta?.Socket);
        AddUnique(candidates, fallbackSocket);
        if (isBackpack)
        {
            var requestedCape = attachMeta?.Socket?.Contains("cape", StringComparison.OrdinalIgnoreCase) == true;
            if (requestedCape)
            {
                AddUnique(candidates, "cape");
                AddUnique(candidates, "attach_cape");
            }
            AddUnique(candidates, "Backpack_BR");
            AddUnique(candidates, "backpack");
            AddUnique(candidates, "attach_backpack");
            AddUnique(candidates, "spine_05");
            AddUnique(candidates, "spine_03");
            AddUnique(candidates, "pelvis");
        }
        else if (isHatOrHeadAccessory)
        {
            AddUnique(candidates, "head");
        }
        else
        {
            AddUnique(candidates, "spine_03");
            AddUnique(candidates, "pelvis");
        }

        // Pass 1: Search REAL named sockets across primary + secondary poses (e.g. "Hat" lives on Head's skeleton,
        // while "Backpack_BR"/"cape" live on Body's skeleton!). NEVER fall back to raw "head" bone before checking Head's sockets!
        var primarySearch = (isHatOrHeadAccessory && secondaryPose is not null) ? secondaryPose : pose;
        var otherSearch = ReferenceEquals(primarySearch, pose) ? secondaryPose : pose;
        foreach (var cand in candidates)
        {
            var matchedPose = primarySearch.HasSocket(cand) ? primarySearch
                            : (otherSearch is not null && otherSearch.HasSocket(cand)) ? otherSearch
                            : null;
            if (matchedPose is not null && matchedPose.TryGetSocketTransform(cand, out var tf))
            {
                if (!tf.Rotation.IsNormalized) tf.Rotation.Normalize();
                if (attachMeta is not null)
                {
                    var relScale = attachMeta.ResolveRelativeScale(bodyGender, bodyType);
                    tf.Scale3D = new FVector(
                        tf.Scale3D.X * relScale.X,
                        tf.Scale3D.Y * relScale.Y,
                        tf.Scale3D.Z * relScale.Z);
                }
                resolvedSource = cand;
                resultTransform = tf;
                return true;
            }
        }
        // Pass 2: Fall back to matching raw bone transforms only when no named socket exists on either skeleton.
        foreach (var cand in candidates)
        {
            if (primarySearch.TryGetBoneTransform(cand, out var tf)
                || (otherSearch is not null && otherSearch.TryGetBoneTransform(cand, out tf)))
            {
                if (!tf.Rotation.IsNormalized) tf.Rotation.Normalize();
                if (attachMeta is not null)
                {
                    var relScale = attachMeta.ResolveRelativeScale(bodyGender, bodyType);
                    tf.Scale3D = new FVector(
                        tf.Scale3D.X * relScale.X,
                        tf.Scale3D.Y * relScale.Y,
                        tf.Scale3D.Z * relScale.Z);
                }
                resolvedSource = cand;
                resultTransform = tf;
                return true;
            }
        }

        resolvedSource = "none";
        resultTransform = FTransform.Identity;
        return false;
    }

    [ObservableProperty] private string _loadProgressDetail = string.Empty;

    [ObservableProperty] private int _meshCount;
    [ObservableProperty] private long _triangleCount;
    [ObservableProperty] private string _sceneStatsText = string.Empty;
    [ObservableProperty] private string _renderedTrianglesText = "0 tris";
    [ObservableProperty] private string _culledTrianglesText = "0 tris (0%)";
    [ObservableProperty] private string _visibleMeshesText = "0 / 0";
    [ObservableProperty] private string _objectsOnScreenText = "0";
    [ObservableProperty] private string _low1PctText = "0 FPS (p99 0.0 ms)";
    [ObservableProperty] private string _cpuUsageText = "0%";
    [ObservableProperty] private string _gpuUsageText = "0%";
    [ObservableProperty] private string _drawCallsText = "0";
    [ObservableProperty] private string _frameTimingText = "0.0 / 0.0 / 0.0 ms";
    [ObservableProperty] private string _inspectStatusBadge = string.Empty;
    private long _lastPerfSpikeLogTick;
    private int _inspectBadgeVersion;
    [ObservableProperty] private bool _autoCollapsePanels = false;
    [ObservableProperty] private string _cameraCoordsText = "XYZ: 0.0, 0.0, 0.0 m  |  YPR: 0.0°, 0.0°, 0.0°";

    // Viewport & Shading Settings
    public ViewModeOption[] ViewModes { get; } =
    [
        new(ERenderViewMode.Lit, "Lit (Studio / SSS)", MaterialIconKind.LightbulbOnOutline),
        new(ERenderViewMode.Unlit, "Unlit (Albedo)", MaterialIconKind.Brightness6),
        new(ERenderViewMode.Solid, "Solid (Clay)", MaterialIconKind.CircleSlice8),
        new(ERenderViewMode.Wireframe, "Wireframe", MaterialIconKind.VectorTriangle),
        new(ERenderViewMode.Normals, "Normals", MaterialIconKind.AxisArrow),
        new(ERenderViewMode.UV, "UV Checker", MaterialIconKind.Checkerboard),
        new(ERenderViewMode.Specular, "Specular / PBR", MaterialIconKind.Shimmer),
        new(ERenderViewMode.Overdraw, "Overdraw Heatmap", MaterialIconKind.Fire),
        new(ERenderViewMode.LodDebug, "LOD Levels (G/O/R + HLOD B/P)", MaterialIconKind.LayersTripleOutline),
        new(ERenderViewMode.MipmapDebug, "Mipmaps (G/O/R)", MaterialIconKind.TextureBox),
        new(ERenderViewMode.VfxDebug, "VFX Debug (Green + BBox / Red)", MaterialIconKind.AutoFix),
        new(ERenderViewMode.TerrainLodDebug, "Terrain LODs (G/L/Y/O/R)", MaterialIconKind.Terrain),
        new(ERenderViewMode.OceanLodDebug, "Ocean / Water LODs", MaterialIconKind.Waves),
        new(ERenderViewMode.FogCloudDebug, "Fog & Clouds", MaterialIconKind.WeatherFog),
        new(ERenderViewMode.DensityDebug, "Poly / Vertex Density", MaterialIconKind.GridLarge),
        new(ERenderViewMode.WpoDebug, "WPO Distance (Green / Red)", MaterialIconKind.WeatherWindy),
        new(ERenderViewMode.LightsCameras, "Lights & Cameras (Gizmos)", MaterialIconKind.LightbulbGroupOutline),
        new(ERenderViewMode.Collisions, "Collisions & Grass Exclusions", MaterialIconKind.VectorSquare)
    ];

    public BackgroundPresetOption[] BackgroundPresets { get; } =
    [
        new("Studio Dark", new Vector3(24f / 255f, 24f / 255f, 28f / 255f)),
        new("Fortnite Daylight Sky", new Vector3(135f / 255f, 192f / 255f, 245f / 255f)),
        new("Golden Sunset Sky", new Vector3(235f / 255f, 168f / 255f, 128f / 255f)),
        new("Obsidian", new Vector3(12f / 255f, 12f / 255f, 14f / 255f)),
        new("Neutral Slate", new Vector3(46f / 255f, 50f / 255f, 58f / 255f)),
        new("Midnight Blue", new Vector3(16f / 255f, 22f / 255f, 36f / 255f)),
        new("Light Studio", new Vector3(185f / 255f, 190f / 255f, 198f / 255f))
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWireframeActive))]
    private ViewModeOption _selectedViewMode;

    [ObservableProperty] private BackgroundPresetOption _selectedBackground;
    [ObservableProperty] private bool _useTextures = true;
    [ObservableProperty] private bool _useNormalMaps = true;
    [ObservableProperty] private bool _enableTextureAo = true;
    [ObservableProperty] private float _textureAoStrength = 0.55f;
    [ObservableProperty] private float _cavityStrength = 0.22f;
    [ObservableProperty] private float _skinBoostStrength = 1.0f;
    [ObservableProperty] private float _subsurfaceStrength = 1.0f;
    [ObservableProperty] private float _skinSoftness = 0.50f;
    partial void OnSkinSoftnessChanged(float value) => SyncRenderSettingsToScene();
    [ObservableProperty] private bool _enableCharacterGloss = true;
    partial void OnEnableCharacterGlossChanged(bool value) => SyncRenderSettingsToScene();
    [ObservableProperty] private float _toonOutlineThickness = 1.0f;
    partial void OnToonOutlineThicknessChanged(float value) => SyncRenderSettingsToScene();
    [ObservableProperty] private float _toonShadowContrast = 1.0f;
    partial void OnToonShadowContrastChanged(float value) => SyncRenderSettingsToScene();
    [ObservableProperty] private bool _enableSubsurface = true;
    [ObservableProperty] private bool _enableRimLight = true;
    [ObservableProperty] private float _rimLightStrength = 0.55f;
    [ObservableProperty] private bool _enableSkyClouds = true;
    [ObservableProperty] private float _cloudDensity = 1.80f;

    public ObjectLodModeOption[] ObjectLodModeOptions { get; } =
    [
        new(0, "Auto 3-Tier (Best / Mid / Lowest)"),
        new(1, "High Detail (Near LOD Only)"),
        new(2, "Ultra Performance 80M+ (Lowest LOD)"),
        new(3, "Only HLODs (Debug)")
    ];

    [ObservableProperty] private ObjectLodModeOption _selectedObjectLodMode;
    [ObservableProperty] private float _lodDistance = 500f;
    [ObservableProperty] private bool _includeHlods = true;
    [ObservableProperty] private float _hlodSwitchDistance = 505f;
    [ObservableProperty] private bool _enableSmartFoliageOverdrawReduction = true;

    public TextureMipModeOption[] TextureMipModeOptions { get; } =
    [
        new(0, "Auto Distance Mips (Base -> 1/4x)"),
        new(1, "Force 1/2x Mip (Test)"),
        new(2, "Force 1/4x Mip (Fast Test)"),
        new(3, "Full Base Res (Mip 0)")
    ];

    [ObservableProperty] private TextureMipModeOption _selectedTextureMipMode;

    public TextureResCapOption[] TextureResCapOptions { get; } =
    [
        new(0, "Auto (Smart RAM Cap)"),
        new(128, "128 px (Ultra Low-RAM)"),
        new(256, "256 px (Balanced)"),
        new(512, "512 px (High Detail)"),
        new(1024, "1024 px (Ultra)")
    ];

    [ObservableProperty] private TextureResCapOption _selectedTextureResCap;

    // Live RAM, Pagefile & Disk Write Monitor + Retroactive Cache Manager
    [ObservableProperty] private string _memoryRamSummaryText = "Sampling...";
    [ObservableProperty] private string _memoryCommitSummaryText = string.Empty;
    [ObservableProperty] private string _diskWriteSessionText = "0.0 MB written";
    [ObservableProperty] private string _pagefileStatusText = "Healthy (No swap pressure)";
    [ObservableProperty] private bool _isRamPressureWarning;
    [ObservableProperty] private string _storageTotalSizeText = "Scanning...";
    [ObservableProperty] private string _chunkCacheSizeText = "0 B";
    [ObservableProperty] private string _appDataRootPath = string.Empty;
    [ObservableProperty] private string _cacheActionStatusText = string.Empty;
    [ObservableProperty] private bool _isScanningStorage;
    [ObservableProperty] private ObservableCollection<CacheFolderInfo> _storageFolders = [];
    [ObservableProperty] private bool _isTextureStreamingEnabledWarning;

    public TargetFpsOption[] TargetFpsOptions { get; } =
    [
        new(0, "Native Monitor VSync (Zero Judder)"),
        new(5, "30 FPS (Power Saver)"),
        new(4, "60 FPS (Manual Cap)"),
        new(1, "120 FPS (Manual Cap)"),
        new(6, "144 FPS (Manual Cap)"),
        new(2, "240 FPS (Manual Cap)"),
        new(3, "Unlimited FPS (Max GPU)")
    ];

    [ObservableProperty] private bool _pauseWhenMinimized = true;
    [ObservableProperty] private bool _limitBackgroundFps = true;

    [ObservableProperty] private TargetFpsOption _selectedTargetFps;
    [ObservableProperty] private string _currentFpsText = "120 FPS";
    [ObservableProperty] private bool _enableAlphaMask = true;
    [ObservableProperty] private bool _enableShadows = true;
    [ObservableProperty] private float _farShadowDistance = 560f;
    [ObservableProperty] private float _shadowPcfScale = 1.0f;
    [ObservableProperty] private float _shadowBiasScale = 1.0f;
    [ObservableProperty] private float _shadowLiftScale = 1.0f;
    [ObservableProperty] private bool _enableContactShadows = true;
    [ObservableProperty] private float _contactShadowStrength = 0.28f;
    [ObservableProperty] private float _contactShadowDistanceScale = 1.0f;
    [ObservableProperty] private bool _enableAmbientOcclusion = true;
    [ObservableProperty] private bool _enableFoliageAmbientOcclusion = true;
    [ObservableProperty] private bool _enableGrassAmbientOcclusion = false;
    [ObservableProperty] private bool _enableCropAmbientOcclusion = false;
    [ObservableProperty] private float _ambientOcclusionStrength = 1.0f;
    [ObservableProperty] private bool _showGroundFoliage = false;
    [ObservableProperty] private bool _showGeneratedTerrainFoliage = true;
    [ObservableProperty] private bool _enableGrassStructureExclusion = true;
    [ObservableProperty] private float _terrainFoliageDensity = 1.50f;
    [ObservableProperty] private float _groundFoliageDistance = 120f;
    [ObservableProperty] private bool _enableFoliageWpo = true;
    [ObservableProperty] private bool _enableTreeWpo = false;
    [ObservableProperty] private float _wpoMaxDistance = 90f;
    [ObservableProperty] private bool _showWater = true;
    [ObservableProperty] private bool _showOceanWater = true;
    [ObservableProperty] private bool _showInlandWaterBodies = true;
    [ObservableProperty] private bool _enableWaterSsr = true;
    [ObservableProperty] private bool _enableTranslucentWindows = true;
    [ObservableProperty] private bool _showVfxParticles = false;
    // Relative offset from auto-detected map ocean level (0.00 m = calibrated default, e.g. -0.46 m on Delilah)
    [ObservableProperty] private float _waterLevel = 0.0f;
    [ObservableProperty] private string _waterBaseElevationHint = "0.00 m = map default (-0.46 m)";
    [ObservableProperty] private float _waterSaturation = 1.0f;
    [ObservableProperty] private float _waterBrightness = 1.0f;
    [ObservableProperty] private float _waterHueShift = 0.0f;
    [ObservableProperty] private float _waterClarity = 1.0f;
    [ObservableProperty] private float _waterFoamStrength = 1.0f;
    public static string[] TimeOfDayPresetOptions { get; } =
    [
        "Map Default (TODM)",
        "Dawn (06:45)",
        "Day (12:30)",
        "Late Afternoon (17:30)",
        "Sunset (19:00)",
        "Dusk (20:30)",
        "Night (00:00)",
        "Custom"
    ];

    public static string[] WeatherPresetOptions { get; } =
    [
        "Clear",
        "Partly Cloudy",
        "Overcast / Misty",
        "Foggy / Heavy Haze",
        "Rain / Storm"
    ];

    public static string[] AtmosphereQualityOptions { get; } =
    [
        "Performance (Default)",
        "Volumetric (Clouds + God Rays)"
    ];

    public static string[] FogColorPresetOptions { get; } =
    [
        "Auto (Sky / TODM)",
        "Cool Blue",
        "Golden Peach",
        "Lavender Dusk",
        "Midnight Blue",
        "Dense White Mist"
    ];

    [ObservableProperty] private int _timeOfDayPresetIndex = (int)ETimeOfDayPreset.Day;
    [ObservableProperty] private float _timeOfDayHours = 12.50f;
    [ObservableProperty] private string _timeOfDayLabel = "12:30";
    [ObservableProperty] private float _sunAzimuthDeg = 0.0f;
    [ObservableProperty] private bool _autoCycleTimeOfDay = false;
    [ObservableProperty] private float _timeOfDayCycleSpeed = 0.65f;
    [ObservableProperty] private int _weatherPresetIndex = (int)EWeatherPreset.PartlyCloudy;
    [ObservableProperty] private int _atmosphereQualityIndex = (int)EAtmosphereQuality.Performance;
    [ObservableProperty] private float _fogHeightMistScale = 1.00f;
    [ObservableProperty] private float _groundMistStrength = 0.45f;
    [ObservableProperty] private float _farHorizonHazeStrength = 1.00f;
    [ObservableProperty] private float _wallCloudMistStrength = 1.00f;
    [ObservableProperty] private float _fogStartDistOffset = 0.0f;
    [ObservableProperty] private float _fogMaxOpacity = 0.78f;
    [ObservableProperty] private int _fogColorPresetIndex = 0;

    [ObservableProperty] private bool _enableFog = true;
    [ObservableProperty] private float _fogStrength = 1.80f;
    [ObservableProperty] private bool _facialAnimations = true;
    [ObservableProperty] private bool _enableDynamicBones = true;
    [ObservableProperty] private float _dynamicBonesStrength = 1.0f;
    [ObservableProperty] private bool _enableCharacterDrag = false;
    [ObservableProperty] private bool _enableObjectInspect = false;
    [ObservableProperty] private string _inspectedObjectText = string.Empty;
    [ObservableProperty] private bool _hasInspectedObject = false;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _backfaceCulling = true;
    [ObservableProperty] private bool _enableFrustumCulling = true;
    [ObservableProperty] private bool _enableSmallObjectCulling = true;
    [ObservableProperty] private float _smallObjectCullDistance = 140f;
    [ObservableProperty] private float _smallObjectCullMaxRadius = 1.35f;
    [ObservableProperty] private bool _enableHlodSmallCulling = true;
    [ObservableProperty] private float _hlodSmallCullDistance = 1100f;
    [ObservableProperty] private float _hlodSmallCullMaxRadius = 15.0f;
    [ObservableProperty] private float _impostorTreeCullDistance = 1750f;
    [ObservableProperty] private bool _enableImpostorSmallCulling = true;
    [ObservableProperty] private float _impostorSmallCullDistance = 1200f;
    [ObservableProperty] private float _impostorSmallCullMinPixels = 3.5f;
    [ObservableProperty] private bool _enableTerrainOcclusionCulling = true;
    [ObservableProperty] private int _cullingAggressiveness = 0;
    public static string[] CullingAggressivenessOptions { get; } = ["Balanced (Safe)", "Aggressive (More FPS)", "Ultra Performance"];
    [ObservableProperty] private bool _wireframeUseCulling = true;
    [ObservableProperty] private float _lightIntensity = 1.0f;
    [ObservableProperty] private float _sceneSaturation = 1.0f;
    [ObservableProperty] private float _cameraSpeed = 5.0f;
    [ObservableProperty] private float _cameraNearClip = 0.08f;
    [ObservableProperty] private float _cameraFarClip = 24000f;
    [ObservableProperty] private float _cameraFov = 70f;

    // Separate Color Grading for Normal Lit vs Cel-Shaded modes (all neutral 1.0 by default)
    [ObservableProperty] private float _normalBrightness = 1.0f;
    [ObservableProperty] private float _normalContrast = 1.0f;
    [ObservableProperty] private float _normalSaturation = 1.0f;
    [ObservableProperty] private float _celBrightness = 1.0f;
    [ObservableProperty] private float _celContrast = 1.0f;
    [ObservableProperty] private float _celSaturation = 1.0f;

    // Post-Process Effects (quarter-res Bloom/Streaks + radial God Rays + 2-line Vignette)
    [ObservableProperty] private bool _enablePostProcess = true;
    [ObservableProperty] private float _bloomStrength = 0.22f;
    [ObservableProperty] private float _bloomThreshold = 0.94f;
    [ObservableProperty] private float _glareStreaksStrength = 0.14f;
    [ObservableProperty] private float _godRaysStrength = 0.38f;
    [ObservableProperty] private float _vignetteStrength = 0.18f;

    // Classic / Legacy Style per-element toggles (preserves current beloved look alongside future game-file modes)
    [ObservableProperty] private bool _legacySky = true;
    [ObservableProperty] private bool _legacyAtmosphere = true;
    [ObservableProperty] private bool _legacyClouds = true;
    [ObservableProperty] private bool _legacyFog = true;
    [ObservableProperty] private bool _legacyWater = true;
    [ObservableProperty] private bool _legacyLightingAndPostProcess = true;
    partial void OnLegacySkyChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLegacyAtmosphereChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLegacyCloudsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLegacyFogChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLegacyWaterChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLegacyLightingAndPostProcessChanged(bool value) => SyncRenderSettingsToScene();

    public bool IsWireframeActive => SelectedViewMode.Mode == ERenderViewMode.Wireframe;

    private ERenderViewMode _lastNonWireframeMode = ERenderViewMode.Lit;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PlayIconKind))]
    private bool _isPlaying;

    public MaterialIconKind PlayIconKind => IsPlaying ? MaterialIconKind.Pause : MaterialIconKind.Play;

    [ObservableProperty] private float _time;
    [ObservableProperty] private float _duration = 1f;

    [ObservableProperty] private ObservableCollection<AnimSectionItem> _sections = [];
    [ObservableProperty] private AnimSectionItem? _selectedSection;

    [ObservableProperty] private ObservableCollection<LobbyPoseOption> _lobbyPoses = [];
    [ObservableProperty] private LobbyPoseOption? _selectedLobbyPose;

    [ObservableProperty] private bool _hasSkeletalMesh;
    [ObservableProperty] private bool _hasAnimation;

    private UAnimMontage? _characterSignatureMontage;
    private bool _syncingPosePicker;

    private MeshActor? _primarySkeletalActor;
    private readonly List<MeshActor> _skeletalActors = [];
    private bool _isScrubbing;
    private bool _wasPlayingBeforeScrub;
    private bool _syncingUi;
    private bool _suppressRenderSettingsSync;
    private int _ramSampleInFlight;
    private long _lastStorageScanTick;
    private CancellationTokenSource? _deferredMaterialsCts;
    private CancellationTokenSource? _terrainLoadCts;

    private int _lastDisplayedFps = -1;
    private long _lastDisplayedRamMb = -1;
    private double _lastDisplayedDiskWriteMb = -1.0;
    private double _lastSysCpuPct;
    private double _lastProcCpuPct;
    private double _lastGpuPct = -1.0;
    private long _lastRamSampleTick;
    private readonly DispatcherTimer _animationUiTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(33)
    };
    private readonly DispatcherTimer _gpuStatsUiTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(200)
    };

    private static Action<float>? _activeSpeedHandler;
    private static Action<Vector3, float, float, float>? _activePoseHandler;
    private static Action<float>? _activeFpsHandler;
    private static Action<string?>? _activeInspectHandler;


    public void InitializeContext()
    {
        SelectedViewMode = ViewModes[0];
        SelectedBackground = BackgroundPresets[0];
        SelectedTerrainQuality = TerrainQualityOptions[0]; // Auto LOD (Ultra Near) — realtime UE5-style 4-LOD geomorphing (Mip 0 near -> Mip 3 far)!
        SelectedTerrainShading = TerrainShadingOptions[1]; // Real Game Textures (UE5 Files) default!
        SelectedObjectLodMode = ObjectLodModeOptions[0]; // Auto 3-Tier (Best / Mid / Far)
        SelectedTextureMipMode = TextureMipModeOptions[0]; // Auto Distance Mips (Base -> 1/4x)
        SelectedTextureResCap = TextureResCapOptions[0]; // Auto (Smart RAM Cap)
        SelectedTargetFps = TargetFpsOptions[0]; // Native Monitor VSync (Zero telecine judder on 60/120/144/165/240Hz!)

        if (Context is null)
        {
            Scene = new Scene();
            Context = new RenderingXContext(Scene);

            var root = new Actor("Root");
            Scene.AddActor(root);

            var cameraActor = new CameraActor("MainCamera");
            cameraActor.Camera.Transform.Position = new Vector3(5, 5, 5);
            cameraActor.Camera.LookAt(Vector3.Zero);
            root.Children.Add(cameraActor);

            Scene.ActiveCamera = cameraActor.Camera;

            var grid = new Actor("Grid");
            grid.Components.Add(new GridMeshComponent());
            root.Children.Add(grid);

            PreviewRoot = new Actor("PreviewRoot");
            root.Children.Add(PreviewRoot);
        }

        // Always re-bind Context events to the currently active ModelPreviewWindowModel instance
        // (Context is static while ModelPreviewWindowModel is Transient, so reopening the viewer must rewire events!)
        if (_activeSpeedHandler is not null) Context.CameraSpeedChanged -= _activeSpeedHandler;
        if (_activePoseHandler is not null) Context.CameraPoseUpdated -= _activePoseHandler;
        if (_activeFpsHandler is not null) Context.FpsUpdated -= _activeFpsHandler;
        if (_activeDragHandler is not null) Context.CharacterDragged -= _activeDragHandler;
        if (_activeInspectHandler is not null) Context.ObjectInspected -= _activeInspectHandler;

        _activeInspectHandler = info =>
        {
            TaskService.PostDispatcher(() =>
            {
                InspectedObjectText = info ?? string.Empty;
                HasInspectedObject = !string.IsNullOrEmpty(info);
            });
        };

        _activeDragHandler = (deltaWorld, deltaYaw) =>
        {
            var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            if (meshSys is { SelectedInspectEntryIndex: >= 0 } && meshSys.TryDragSelectedObject(deltaWorld, deltaYaw))
            {
                var movedNow = meshSys.MovedObjectCount;
                if (movedNow != MovedObjectCount)
                    TaskService.PostDispatcher(() => MovedObjectCount = movedNow);
                return;
            }
            if (!HasSkeletalMesh || HasMapTerrainSource) return;
            _characterDragOffset += deltaWorld;
            _characterDragOffset.X = Math.Clamp(_characterDragOffset.X, -12f, 12f);
            _characterDragOffset.Y = Math.Clamp(_characterDragOffset.Y, -4f, 8f);
            _characterDragOffset.Z = Math.Clamp(_characterDragOffset.Z, -12f, 12f);
            _characterDragYaw = (_characterDragYaw + deltaYaw) % 360f;
            ApplyCharacterDragTransform();
        };

        _activeSpeedHandler = speed =>
            TaskService.PostDispatcher(() => CameraSpeed = speed);
        _activePoseHandler = (pos, yaw, pitch, roll) =>
        {
            var txt = $"XYZ: {pos.X:F1}, {pos.Y:F1}, {pos.Z:F1} m  |  YPR: {yaw:F1}°, {pitch:F1}°, {roll:F1}°";
            if (txt != CameraCoordsText)
                TaskService.PostDispatcher(() => CameraCoordsText = txt);
        };
        _activeFpsHandler = fps =>
        {
            var rounded = (int)MathF.Round(fps);
            var nowTick = Environment.TickCount64;
            var ramMb = _lastDisplayedRamMb;
            var diskWriteMb = _lastDisplayedDiskWriteMb;

            // Sample live rendered/culled triangles + GPU frame time directly from MeshRenderSystem & RenderingXContext (zero alloc!)
            var meshSys = Scene?.ActorManager.GetSystem<MeshRenderSystem>();
            var renderedTris = meshSys?.LastRenderedTriangles ?? 0;
            var totalTris = Math.Max(meshSys?.TotalSceneTriangles ?? TriangleCount, renderedTris);
            var culledTris = Math.Max(0, totalTris - renderedTris);
            var visMeshes = meshSys?.LastObjectsOnScreen ?? meshSys?.LastVisibleCount ?? 0;
            var totalMeshes = Math.Max(meshSys?.TotalMeshEntryCount ?? MeshCount, visMeshes);
            var drawCalls = meshSys?.LastTotalDrawCalls ?? meshSys?.LastDrawCallCount ?? 0;
            var gpuMs = Context?.LastGpuFrameMs ?? 0.0;

            if ((nowTick - _lastRamSampleTick >= 1500 || ramMb < 0)
                && System.Threading.Interlocked.CompareExchange(ref _ramSampleInFlight, 1, 0) == 0)
            {
                _lastRamSampleTick = nowTick;
                _ = Task.Run(() =>
                {
                    try
                    {
                        var tPoll0 = System.Diagnostics.Stopwatch.GetTimestamp();
                        var snap = SystemStorageMonitor.CaptureSnapshot();
                        FortnitePorting.Rendering.Core.GpuProfiler.LastStatsPollMs =
                            (System.Diagnostics.Stopwatch.GetTimestamp() - tPoll0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        _lastDisplayedRamMb = snap.WorkingSetMb;
                        _lastDisplayedDiskWriteMb = snap.ProcessDiskWriteMb;
                        _lastSysCpuPct = snap.SystemCpuPercent;
                        _lastProcCpuPct = snap.ProcessCpuPercent;
                        _lastGpuPct = snap.GpuPercent;
                        var curFps = _lastDisplayedFps < 0 ? rounded : _lastDisplayedFps;
                        TaskService.PostDispatcher(() =>
                        {
                            ApplyMonitorSnapshot(snap);
                            UpdateLiveTelemetryUi(curFps, renderedTris, culledTris, totalTris, visMeshes, totalMeshes, drawCalls, gpuMs, snap.WorkingSetMb, snap.ProcessDiskWriteMb);
                        });
                    }
                    finally
                    {
                        System.Threading.Interlocked.Exchange(ref _ramSampleInFlight, 0);
                    }
                });
            }

            _lastDisplayedFps = rounded;
            var cachedRam = Math.Max(0, ramMb);
            var cachedDisk = Math.Max(0.0, diskWriteMb);
            var autoCycle = AutoCycleTimeOfDay;
            var effHrs = FortnitePorting.Rendering.Core.Scene.EffectiveAtmosphere.TimeOfDayHours;
            TaskService.PostDispatcher(() =>
            {
                CurrentFpsText = $"{rounded} FPS";
                if (autoCycle && MathF.Abs(effHrs - TimeOfDayHours) > 0.015f)
                {
                    _suppressTimePresetSync = true;
                    TimeOfDayHours = effHrs;
                    TimeOfDayLabel = AtmosphereController.FormatHours(effHrs);
                    _suppressTimePresetSync = false;
                }
                UpdateLiveTelemetryUi(rounded, renderedTris, culledTris, totalTris, visMeshes, totalMeshes, drawCalls, gpuMs, cachedRam, cachedDisk);
                if (ShowGpuStats)
                {
                    GpuStatsOverlayText = GpuProfiler.OverlayText;
                }
            });
        };

        // Immediately sample memory/disk & retroactively scan cache folders when opening the viewer
        ApplyMonitorSnapshot(SystemStorageMonitor.CaptureSnapshot());
        _ = RefreshStorageMonitorAsync();

        Context.CameraSpeedChanged += _activeSpeedHandler;
        Context.CameraPoseUpdated += _activePoseHandler;
        Context.FpsUpdated += _activeFpsHandler;
        Context.CharacterDragged += _activeDragHandler;
        Context.ObjectInspected += _activeInspectHandler;

        if (Scene.ActiveCamera is { } initCam)
        {
            var p = initCam.WorldPosition;
            CameraCoordsText = $"XYZ: {p.X:F1}, {p.Y:F1}, {p.Z:F1} m  |  YPR: {initCam.YawDegrees:F1}°, {initCam.PitchDegrees:F1}°, {initCam.RollDegrees:F1}°";
        }

        SyncRenderSettingsToScene();
        Control = new RenderingXControl(Context);

        _animationUiTimer.Tick -= OnAnimationUiTick;
        _animationUiTimer.Tick += OnAnimationUiTick;
        // Do NOT start _animationUiTimer on static scenes — SyncFromPose starts it only when a skeletal animation is playing!
        if (_animationUiTimer.IsEnabled)
            _animationUiTimer.Stop();
    }

    partial void OnSelectedViewModeChanged(ViewModeOption value)
    {
        if (value.Mode != ERenderViewMode.Wireframe)
            _lastNonWireframeMode = value.Mode;

        SyncRenderSettingsToScene();
    }

    partial void OnSelectedLobbyPoseChanged(LobbyPoseOption? value)
    {
        if (_syncingPosePicker || value is null || _skeletalActors.Count == 0)
            return;

        if (value.Montage is null)
            ClearAnimation();
        else
            ApplyAnimation(value.Montage);
    }


    partial void OnShowTerrainChanged(bool value)
    {
        if (Scene is not null)
            Scene.RenderSettings.ShowTerrain = value;
        if (_suppressTerrainToggle) return;
        if (value && _terrainRoot is null && !IsLoadingTerrain && HasMapTerrainSource)
            LoadMapTerrain();
    }


    private static readonly MapAtmosphereProfile _lobbyTodScratch = new();

    private void SyncRenderSettingsToScene()
    {
        if (_suppressRenderSettingsSync || Scene is null || SelectedViewMode is null || SelectedBackground is null) return;

        var rs = Scene.RenderSettings;
        rs.ViewMode = SelectedViewMode.Mode;
        rs.UseTextures = UseTextures;
        rs.UseNormalMaps = UseNormalMaps;
        rs.EnableTextureAo = EnableTextureAo;
        rs.TextureAoStrength = TextureAoStrength;
        rs.CavityStrength = CavityStrength;
        rs.SkinBoostStrength = SkinBoostStrength;
        rs.SubsurfaceStrength = SubsurfaceStrength;
        rs.SkinSoftness = SkinSoftness;
        rs.EnableCharacterGloss = EnableCharacterGloss;
        rs.ToonOutlineThickness = ToonOutlineThickness;
        rs.ToonShadowContrast = ToonShadowContrast;
        rs.EnableSubsurface = EnableSubsurface;
        rs.EnableRimLight = EnableRimLight;
        rs.RimLightStrength = RimLightStrength;
        rs.EnableSkyClouds = EnableSkyClouds;
        rs.CloudDensity = CloudDensity;
        rs.ObjectLodMode = SelectedObjectLodMode?.Mode ?? 0;
        rs.LodDistance = LodDistance;
        rs.IncludeHlods = IncludeHlods;
        rs.HlodSwitchDistance = HlodSwitchDistance;
        rs.EnableSmartFoliageOverdrawReduction = EnableSmartFoliageOverdrawReduction;
        rs.CameraNearClip = CameraNearClip;
        rs.CameraFarClip = CameraFarClip;
        rs.CameraFov = CameraFov;
        rs.NormalBrightness = NormalBrightness;
        rs.NormalContrast = NormalContrast;
        rs.NormalSaturation = NormalSaturation;
        rs.CelBrightness = CelBrightness;
        rs.CelContrast = CelContrast;
        rs.CelSaturation = CelSaturation;
        rs.EnablePostProcess = EnablePostProcess;
        rs.BloomStrength = BloomStrength;
        rs.BloomThreshold = BloomThreshold;
        rs.GlareStreaksStrength = GlareStreaksStrength;
        rs.GodRaysStrength = GodRaysStrength;
        rs.VignetteStrength = VignetteStrength;
        rs.TextureMipMode = SelectedTextureMipMode?.Mode ?? 0;
        rs.TargetFpsMode = SelectedTargetFps?.Mode ?? 1;
        rs.PauseWhenMinimized = PauseWhenMinimized;
        rs.LimitBackgroundFps = LimitBackgroundFps;
        rs.EnableAlphaMask = EnableAlphaMask;
        rs.EnableShadows = EnableShadows;
        rs.FarShadowDistance = FarShadowDistance;
        rs.ShadowPcfScale = ShadowPcfScale;
        rs.ShadowBiasScale = ShadowBiasScale;
        rs.ShadowLiftScale = ShadowLiftScale;
        rs.EnableContactShadows = EnableContactShadows;
        rs.ContactShadowStrength = ContactShadowStrength;
        rs.ContactShadowDistanceScale = ContactShadowDistanceScale;
        rs.ShowTerrain = ShowTerrain;
        rs.ShowGroundFoliage = ShowGroundFoliage;
        rs.ShowGeneratedTerrainFoliage = ShowGeneratedTerrainFoliage;
        rs.EnableGrassStructureExclusion = EnableGrassStructureExclusion;
        rs.TerrainFoliageDensity = TerrainFoliageDensity;
        rs.GroundFoliageDistance = GroundFoliageDistance;
        rs.EnableFoliageWpo = EnableFoliageWpo;
        rs.EnableTreeWpo = EnableTreeWpo;
        rs.WpoMaxDistance = WpoMaxDistance;
        rs.ShowWater = ShowWater;
        rs.ShowOceanWater = ShowOceanWater;
        rs.ShowInlandWaterBodies = ShowInlandWaterBodies;
        rs.EnableWaterSsr = EnableWaterSsr;
        rs.EnableTranslucentWindows = EnableTranslucentWindows;
        rs.ShowVfxParticles = ShowVfxParticles;
        rs.WaterLevel = _baseWaterLevel + WaterLevel;
        rs.WaterSaturation = WaterSaturation;
        rs.WaterBrightness = WaterBrightness;
        rs.WaterHueShift = WaterHueShift;
        rs.WaterClarity = WaterClarity;
        rs.WaterFoamStrength = WaterFoamStrength;
        rs.EnableFog = EnableFog;
        rs.FogStrength = FogStrength;
        rs.FogHeightMistScale = FogHeightMistScale;
        rs.GroundMistStrength = GroundMistStrength;
        rs.FarHorizonHazeStrength = FarHorizonHazeStrength;
        rs.WallCloudMistStrength = WallCloudMistStrength;
        rs.FogStartDistOffset = FogStartDistOffset;
        rs.FogMaxOpacity = FogMaxOpacity;
        rs.FogColorPreset = Math.Clamp(FogColorPresetIndex, 0, FogColorPresetOptions.Length - 1);
        rs.TimeOfDayPreset = (ETimeOfDayPreset)Math.Clamp(TimeOfDayPresetIndex, 0, (int)ETimeOfDayPreset.Custom);
        rs.TimeOfDayHours = TimeOfDayHours;
        rs.SunAzimuthDeg = SunAzimuthDeg;
        rs.AutoCycleTimeOfDay = AutoCycleTimeOfDay;
        rs.TimeOfDayCycleSpeed = TimeOfDayCycleSpeed;
        rs.WeatherPreset = (EWeatherPreset)Math.Clamp(WeatherPresetIndex, 0, (int)EWeatherPreset.RainStorm);
        rs.AtmosphereQuality = (EAtmosphereQuality)Math.Clamp(AtmosphereQualityIndex, 0, (int)EAtmosphereQuality.Volumetric);
        rs.IsWorldScene = _isWorldSceneActive;
        rs.IsLobbyScene = IsLobbySceneActive && !_isWorldSceneActive;
        rs.IsLobbyUiVisible = ShowLobbyUi;
        rs.LegacySky = LegacySky;
        rs.LegacyAtmosphere = LegacyAtmosphere;
        rs.LegacyClouds = LegacyClouds;
        rs.LegacyFog = LegacyFog;
        rs.LegacyWater = LegacyWater;
        rs.LegacyLightingAndPostProcess = LegacyLightingAndPostProcess;
        rs.FogDensity = _isWorldSceneActive ? 0.00035f * Math.Clamp(FogStrength, 0f, 3.5f) : 0.0f;
        rs.UseCustomEnvLighting = _isCustomLobbyEnvActive && !_isWorldSceneActive;
        if (rs.UseCustomEnvLighting && _isInfinityLobbyEnvActive)
        {
            // Deep indigo/violet/gold Infinity Lobby stage lighting matching BP_Season4400Lobby ribbon
            rs.CustomEnvSkyTop = new Vector3(0.14f, 0.18f, 0.56f);
            rs.CustomEnvSkyHorizon = new Vector3(0.32f, 0.34f, 0.78f);
            rs.CustomEnvGroundBounce = new Vector3(0.18f, 0.22f, 0.52f);
            rs.CustomEnvKeyColor = new Vector3(1.56f, 1.50f, 1.46f);
            rs.CustomEnvFillColor = new Vector3(0.42f, 0.46f, 0.78f);
            rs.CustomEnvRimColor = new Vector3(0.76f, 0.62f, 0.96f);
            rs.CustomShadowLift = 0.24f;
            rs.CustomExposureGain = 1.04f;
            rs.CustomContrast = 1.06f;
            rs.CustomSaturation = 1.04f;
        }
        else if (rs.UseCustomEnvLighting && _isDesert4300LobbyEnvActive)
        {
            // Cooked Season 43.00/43.12 warm tropical beach daylight (BP_Season4300Lobby Key_GEN_VARIABLE + Frontend SkyLight3 Cubemap_S8_Day)
            var evalAtm = _lobbyTodScratch;
            AtmosphereController.Evaluate(Scene.ActiveAtmosphere, rs, evalAtm);
            var nightBlend = Math.Clamp(evalAtm.NightFactor, 0f, 1f);
            rs.CustomEnvSkyTop = Vector3.Lerp(BlueprintActor.Season4300Stage.EnvSkyTop, evalAtm.SkyZenithColor * 1.05f, nightBlend * 0.85f);
            rs.CustomEnvSkyHorizon = Vector3.Lerp(BlueprintActor.Season4300Stage.EnvSkyHorizon, evalAtm.SkyHorizonColor * 1.05f, nightBlend * 0.85f);
            rs.CustomEnvGroundBounce = Vector3.Lerp(BlueprintActor.Season4300Stage.EnvGroundBounce, evalAtm.GroundAmbientColor * 2.1f, nightBlend * 0.72f);
            rs.CustomEnvKeyColor = Vector3.Lerp(BlueprintActor.Season4300Stage.EnvKeyColor, evalAtm.SunColor * 1.35f, nightBlend * 0.70f);
            rs.CustomEnvFillColor = Vector3.Lerp(BlueprintActor.Season4300Stage.EnvFillColor, evalAtm.SkyHorizonColor * 0.60f, nightBlend * 0.75f);
            rs.CustomEnvRimColor = Vector3.Lerp(BlueprintActor.Season4300Stage.EnvRimColor, evalAtm.SunColor * 0.90f, nightBlend * 0.70f);
            rs.CustomShadowLift = BlueprintActor.Season4300Stage.EnvShadowLift;
            rs.CustomExposureGain = BlueprintActor.Season4300Stage.EnvExposureGain;
            rs.CustomContrast = BlueprintActor.Season4300Stage.EnvContrast;
            rs.CustomSaturation = BlueprintActor.Season4300Stage.EnvSaturation;
        }
        else if (rs.UseCustomEnvLighting)
        {
            // Keep Winterfest Night authentic at default Night (00:00-02:30), while smoothly adapting
            // sky/key/fill/rim/bounce when the user changes Time-of-Day presets or drags the slider!
            var evalAtm = _lobbyTodScratch;
            AtmosphereController.Evaluate(Scene.ActiveAtmosphere, rs, evalAtm);
            var todDayBlend = Math.Clamp(1.0f - evalAtm.NightFactor, 0f, 1f);
            var nightKey = BlueprintActor.Winterfest4410Stage.EnvKeyColor;
            var dayKey = evalAtm.SunColor * (1.85f * Math.Clamp(evalAtm.SunIntensity, 0.55f, 1.35f));
            rs.CustomEnvSkyTop = Vector3.Lerp(BlueprintActor.Winterfest4410Stage.EnvSkyTop, evalAtm.SkyZenithColor * 1.15f, todDayBlend * 0.85f);
            rs.CustomEnvSkyHorizon = Vector3.Lerp(BlueprintActor.Winterfest4410Stage.EnvSkyHorizon, evalAtm.SkyHorizonColor * 1.15f, todDayBlend * 0.85f);
            rs.CustomEnvGroundBounce = Vector3.Lerp(BlueprintActor.Winterfest4410Stage.EnvGroundBounce, evalAtm.GroundAmbientColor * 2.8f, todDayBlend * 0.70f);
            rs.CustomEnvKeyColor = Vector3.Lerp(nightKey, dayKey, todDayBlend * 0.82f);
            rs.CustomEnvFillColor = Vector3.Lerp(BlueprintActor.Winterfest4410Stage.EnvFillColor, evalAtm.SkyHorizonColor * 0.70f, todDayBlend * 0.75f);
            rs.CustomEnvRimColor = Vector3.Lerp(BlueprintActor.Winterfest4410Stage.EnvRimColor, evalAtm.SunColor * 1.05f, todDayBlend * 0.75f);
            rs.CustomShadowLift = BlueprintActor.Winterfest4410Stage.EnvShadowLift;
            rs.CustomExposureGain = BlueprintActor.Winterfest4410Stage.EnvExposureGain;
            rs.CustomContrast = BlueprintActor.Winterfest4410Stage.EnvContrast;
            rs.CustomSaturation = BlueprintActor.Winterfest4410Stage.EnvSaturation;
        }
        else
        {
            rs.CustomExposureGain = 1.0f;
            rs.CustomContrast = 1.0f;
            rs.CustomSaturation = 1.0f;
        }
        rs.TerrainShadingMode = SelectedTerrainShading?.Mode ?? 0;
        rs.TerrainBlendSharpness = TerrainBlendSharpness;
        rs.TerrainBrightness = TerrainBrightness;
        rs.TerrainSaturation = TerrainSaturation;
        rs.TerrainGrassWeight = TerrainGrassWeight;
        rs.TerrainGravelWeight = TerrainGravelWeight;
        rs.TerrainSandWeight = TerrainSandWeight;
        rs.TerrainMudWeight = TerrainMudWeight;
        rs.TerrainGrassBrightness = TerrainGrassBrightness;
        rs.TerrainGravelBrightness = TerrainGravelBrightness;
        rs.TerrainRoadBrightness = TerrainRoadBrightness;
        rs.TerrainSandBrightness = TerrainSandBrightness;
        rs.TerrainMudBrightness = TerrainMudBrightness;
        rs.TerrainGrassSaturation = TerrainGrassSaturation;
        rs.TerrainGravelSaturation = TerrainGravelSaturation;
        rs.TerrainSandSaturation = TerrainSandSaturation;
        rs.TerrainMudSaturation = TerrainMudSaturation;
        rs.TerrainCliffStrength = TerrainCliffStrength;
        rs.TerrainCliffBrightness = TerrainCliffBrightness;
        rs.TerrainCliffSaturation = TerrainCliffSaturation;
        rs.TerrainCherryWeight = TerrainCherryWeight;
        rs.TerrainCherryBrightness = TerrainCherryBrightness;
        rs.TerrainCherrySaturation = TerrainCherrySaturation;
        rs.TerrainTealWeight = TerrainTealWeight;
        rs.TerrainTealBrightness = TerrainTealBrightness;
        rs.TerrainTealSaturation = TerrainTealSaturation;
        rs.EnableRvtTerrainBlend = EnableRvtTerrainBlend;
        rs.EnableCelShading = EnableCelShading;
        rs.EnableAmbientOcclusion = EnableAmbientOcclusion;
        rs.EnableFoliageAmbientOcclusion = EnableFoliageAmbientOcclusion;
        rs.EnableGrassAmbientOcclusion = EnableGrassAmbientOcclusion;
        rs.EnableCropAmbientOcclusion = EnableCropAmbientOcclusion;
        rs.AmbientOcclusionStrength = AmbientOcclusionStrength;
        rs.FacialAnimations = FacialAnimations;
        rs.EnableDynamicBones = EnableDynamicBones;
        rs.DynamicBonesStrength = DynamicBonesStrength;
        var meshSysDrag = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        var canDragObject = meshSysDrag is { SelectedInspectEntryIndex: >= 0 };
        rs.CharacterDragMode = EnableCharacterDrag && ((HasSkeletalMesh && !HasMapTerrainSource) || canDragObject);
        rs.ObjectInspectMode = EnableObjectInspect;
        rs.ShowGrid = ShowGrid;
        rs.ShowGpuStats = ShowGpuStats;
        rs.GpuStatsLevel = GpuStatsLevel;
        rs.BackfaceCulling = BackfaceCulling;
        rs.EnableFrustumCulling = EnableFrustumCulling;
        rs.EnableSmallObjectCulling = EnableSmallObjectCulling;
        rs.SmallObjectCullDistance = SmallObjectCullDistance;
        rs.SmallObjectCullMaxRadius = SmallObjectCullMaxRadius;
        rs.EnableHlodSmallCulling = EnableHlodSmallCulling;
        rs.HlodSmallCullDistance = HlodSmallCullDistance;
        rs.HlodSmallCullMaxRadius = HlodSmallCullMaxRadius;
        rs.ImpostorTreeCullDistance = ImpostorTreeCullDistance;
        rs.EnableImpostorSmallCulling = EnableImpostorSmallCulling;
        rs.ImpostorSmallCullDistance = ImpostorSmallCullDistance;
        rs.ImpostorSmallCullMinPixels = ImpostorSmallCullMinPixels;
        rs.EnableTerrainOcclusionCulling = EnableTerrainOcclusionCulling;
        rs.CullingAggressiveness = CullingAggressiveness;
        rs.TerrainLodAggressiveness = TerrainLodAggressiveness;
        rs.WireframeUseCulling = WireframeUseCulling;
        rs.LightIntensity = LightIntensity;
        rs.SceneSaturation = SceneSaturation;
        rs.BackgroundColor = SelectedBackground.Color;
    }

    [RelayCommand]
    public void ToggleTextures() => UseTextures = !UseTextures;

    [RelayCommand]
    public void NudgeWaterDown() => WaterLevel = MathF.Round(WaterLevel - 0.1f, 2);

    [RelayCommand]
    public void NudgeWaterUp() => WaterLevel = MathF.Round(WaterLevel + 0.1f, 2);

    [RelayCommand]
    public void ToggleGrid() => ShowGrid = !ShowGrid;

    [ObservableProperty] private bool _showGpuStats;
    [ObservableProperty] private int _gpuStatsLevel;
    [ObservableProperty] private string _gpuStatsButtonLabel = "stat gpu";
    [ObservableProperty] private string _gpuStatsOverlayText = string.Empty;

    partial void OnShowGpuStatsChanged(bool value)
    {
        if (Scene is not null) Scene.RenderSettings.ShowGpuStats = value;
        if (!value && GpuStatsLevel != 0) GpuStatsLevel = 0;
        if (value && GpuStatsLevel == 0) GpuStatsLevel = 1;
        SyncGpuStatsUiTimer();
    }

    partial void OnGpuStatsLevelChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 2);
        if (clamped != value)
        {
            GpuStatsLevel = clamped;
            return;
        }
        if (Scene is not null)
        {
            Scene.RenderSettings.GpuStatsLevel = clamped;
            Scene.RenderSettings.ShowGpuStats = clamped > 0;
        }
        ShowGpuStats = clamped > 0;
        GpuStatsButtonLabel = clamped switch
        {
            1 => "STAT: BASIC",
            2 => "STAT: ADV",
            _ => "stat gpu"
        };
        if (clamped > 0 && string.IsNullOrEmpty(GpuStatsOverlayText))
            GpuStatsOverlayText = clamped == 2 ? "STAT GPU [ADV] | warming up timers..." : "STAT GPU | warming up timers...";
        SyncGpuStatsUiTimer();
    }

    private void OnGpuStatsUiTick(object? sender, EventArgs e)
    {
        if (GpuStatsLevel > 0)
        {
            var txt = GpuProfiler.OverlayText;
            if (!string.IsNullOrEmpty(txt))
                GpuStatsOverlayText = txt;
        }
    }

    private void SyncGpuStatsUiTimer()
    {
        if (GpuStatsLevel > 0)
        {
            _gpuStatsUiTimer.Tick -= OnGpuStatsUiTick;
            _gpuStatsUiTimer.Tick += OnGpuStatsUiTick;
            if (!_gpuStatsUiTimer.IsEnabled) _gpuStatsUiTimer.Start();
            var txt = GpuProfiler.OverlayText;
            if (!string.IsNullOrEmpty(txt))
                GpuStatsOverlayText = txt;
        }
        else if (_gpuStatsUiTimer.IsEnabled)
        {
            _gpuStatsUiTimer.Stop();
            _gpuStatsUiTimer.Tick -= OnGpuStatsUiTick;
        }
    }

    [RelayCommand]
    public void ToggleGpuStats() => GpuStatsLevel = (GpuStatsLevel + 1) % 3;

    [RelayCommand]
    public void ToggleAdvancedGpuStats() => GpuStatsLevel = GpuStatsLevel == 2 ? 0 : 2;

    [RelayCommand]
    public void ReloadShaders()
    {
        if (Context is null) return;
        Context.EnqueueCommand(() =>
        {
            var msg = FortnitePorting.Rendering.Data.Programs.ShaderProgram.ReloadAllProgramsFromDisk(out var ok, out var failed);
            FortnitePorting.Rendering.Renderers.MeshRenderer.InvalidateShaderFrameCache();
            FortnitePorting.Rendering.Renderers.StaticMeshRenderer.InvalidateLandscapeUniformCache();
            if (failed > 0) Log.Warning("SHADER_HOT_RELOAD: {Msg}", msg);
            else Log.Information("SHADER_HOT_RELOAD: {Msg}", msg);
            TaskService.PostDispatcher(() =>
            {
                ShowToast(msg);
            });
        });
    }

    [RelayCommand]
    public void ToggleInspector() => IsInspectorOpen = !IsInspectorOpen;

    [RelayCommand]
    public void ToggleWireframe()
    {
        if (SelectedViewMode.Mode == ERenderViewMode.Wireframe)
        {
            SelectedViewMode = ViewModes.FirstOrDefault(v => v.Mode == _lastNonWireframeMode) ?? ViewModes[0];
        }
        else
        {
            SelectedViewMode = ViewModes.First(v => v.Mode == ERenderViewMode.Wireframe);
        }
    }

    private Vector3? _initialCamPos;
    private Vector3? _initialCamFwd;
    private float _initialCamFov = 70f;
    private float _initialCamNear = 0.08f;
    private float _initialCamFar = 24000f;

    [RelayCommand]
    public void ResetInitialCamera()
    {
        if (_initialCamPos is not { } p || _initialCamFwd is not { } f)
        {
            ResetCamera();
            return;
        }
        var fov = _initialCamFov > 5f ? _initialCamFov : 70f;
        var near = _initialCamNear;
        var far = _initialCamFar;
        Context?.EnqueueCommand(() =>
        {
            if (Scene.ActiveCamera is { } cam)
            {
                cam.Transform.Position = p;
                cam.Forward = f;
                cam.NearPlane = near;
                cam.FarPlane = far;
            }
        });
        CameraFov = fov;
    }

    [RelayCommand]
    public void ResetCamera()
    {
        Context?.EnqueueCommand(() =>
        {
            var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
            if (meshSystem is not null)
            {
                var (center, radius) = meshSystem.GetWorldBounds();
                Scene.ActiveCamera?.FrameBounds(center, radius);
            }
        });
    }

    public override async Task OnViewExited()
    {
        _animationUiTimer.Stop();
        _animationUiTimer.Tick -= OnAnimationUiTick;
        _gpuStatsUiTimer.Stop();
        _gpuStatsUiTimer.Tick -= OnGpuStatsUiTick;

        _deferredMaterialsCts?.Cancel();
        _terrainLoadCts?.Cancel();

        if (Context is not null)
        {
            if (_activeSpeedHandler is not null) { Context.CameraSpeedChanged -= _activeSpeedHandler; _activeSpeedHandler = null; }
            if (_activePoseHandler is not null) { Context.CameraPoseUpdated -= _activePoseHandler; _activePoseHandler = null; }
            if (_activeFpsHandler is not null) { Context.FpsUpdated -= _activeFpsHandler; _activeFpsHandler = null; }
            if (_activeDragHandler is not null) { Context.CharacterDragged -= _activeDragHandler; _activeDragHandler = null; }
            if (_activeInspectHandler is not null) { Context.ObjectInspected -= _activeInspectHandler; _activeInspectHandler = null; }

            var clearTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Context.EnqueueCommand(() =>
            {
                try
                {
                    ClearSceneAndReleaseMemory(clearCaches: true);
                }
                finally
                {
                    clearTcs.TrySetResult();
                }
            });
            await Task.WhenAny(clearTcs.Task, Task.Delay(2500));
        }

        await base.OnViewExited();
    }

    public static void CompactLohFast()
    {
        lock (_gcCompactLock)
        {
            var now = Environment.TickCount64;
            if (now - _lastCompactingGcTick < 2_500) return;
            _lastCompactingGcTick = now;
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            catch { }
        }
    }

    public static long ComputeStreamingLohHeadroomBytes() =>
        SystemStorageMonitor.IsConstrainedRamMachine
            ? 550L * 1024 * 1024
            : 2_560L * 1024 * 1024;

    public static bool CompactLohAdaptive(ref long nextThresholdBytes, long headroomBytes)
    {
        try
        {
            if (GC.GetTotalMemory(forceFullCollection: false) <= nextThresholdBytes)
                return false;

            // Keep mid-stream WorkingSet lean on all PCs (16 GB stays tight; 32-64 GB caps at 6.4 GB
            // instead of letting dead Gen2/LOH garbage balloon past 8.5-10 GB before compacting).
            var softCeilingBytes = Math.Min(6_400L * 1024 * 1024, (long)(SystemStorageMonitor.TotalSystemRamBytes * 0.38));
            if (!SystemStorageMonitor.IsConstrainedRamMachine && Environment.WorkingSet < softCeilingBytes)
            {
                nextThresholdBytes = GC.GetTotalMemory(forceFullCollection: false) + headroomBytes;
                return false;
            }

            CompactLohFast();
            nextThresholdBytes = GC.GetTotalMemory(forceFullCollection: false) + headroomBytes;
            return true;
        }
        catch { return false; }
    }

    public static void CompactLohIfNeeded(long thresholdBytes = 1_100L * 1024 * 1024)
    {
        try
        {
            // Only compact LOH when managed heap actually grows above threshold (avoids unnecessary GC stalls on small loads
            // while keeping full 420-cell maps flat-RAM with ZERO disk/pagefile writes!)
            if (GC.GetTotalMemory(forceFullCollection: false) > thresholdBytes)
            {
                CompactLohFast();
            }
        }
        catch { }
    }

    public static void TrimWorkingSet() => TrimWorkingSet(aggressive: false);

    public static void TrimWorkingSet(bool aggressive)
    {
        // NOTE: NEVER call Win32 SetProcessWorkingSetSize(-1, -1)!
        // That Win32 API flushes live CUE4Parse memory to Windows pagefile.sys on SSD, causing GBs of disk writes
        // and massive hard page-fault stalls! Compacting .NET LOH genuinely frees dead memory via VirtualFree with 0 disk I/O.
        lock (_gcCompactLock)
        {
            _lastCompactingGcTick = Environment.TickCount64;
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, aggressive ? GCCollectionMode.Aggressive : GCCollectionMode.Optimized, blocking: true, compacting: true);
            }
            catch { }
        }
    }

    public static void TrimWorkingSetBackground()
    {
        // Non-blocking Gen2 GC for background cleanup right after terrain/chunk loads
        // so the live render thread never suffers a 500-1000+ ms stop-the-world pause!
        lock (_gcCompactLock)
        {
            var now = Environment.TickCount64;
            if (now - _lastCompactingGcTick < 5_000) return;
            _lastCompactingGcTick = now;
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            }
            catch { }
        }
    }

    [RelayCommand]
    public void UnloadSceneAndFreeRam()
    {
        _ = UnloadSceneAndFreeRamAsync();
    }

    public Task UnloadSceneAndFreeRamAsync()
    {
        if (Context is null)
            return Task.CompletedTask;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                ClearSceneAndReleaseMemory(clearCaches: true);
                TaskService.PostDispatcher(() =>
                {
                    PrimaryObject = null;
                    CurrentAnimation = null;
                    HasPreviewContent = false;
                    HasSkeletalMesh = false;
                    HasAnimation = false;
                    HasMapTerrainSource = false;
                    HasInspectedObject = false;
                    InspectedObjectText = string.Empty;
                    SceneStatsText = string.Empty;
                    RenderedTrianglesText = string.Empty;
                    CulledTrianglesText = string.Empty;
                    VisibleMeshesText = string.Empty;
                    DrawCallsText = string.Empty;
                    EnableCharacterDrag = false;
                    HiddenObjectCount = 0;
                    MovedObjectCount = 0;
                    _isWorldSceneActive = false;
                    _isCustomLobbyEnvActive = false;
                    _isInfinityLobbyEnvActive = false;
                    _isDesert4300LobbyEnvActive = false;
                    IsLobbySceneActive = false;
                    ShowLobbyUi = false;
                    IsGameSessionActive = false;
                    IsGameInMatch = false;
                    GameSessionLobbyPath = null;
                    GameSessionMapPath = null;
                    GameSessionFdatPath = null;
                    IsEmotePlaying = false;
                    SetActiveFdat(null);
                    NotifySnapshotButtonsChanged();
                    Scene.ActiveLutStrength = 0f;
                    Scene.ActiveLobbyLights.Clear();
                    Scene.ActiveSceneEnvironment = null;
                    _hasDeferredMaterials = false;
                    _currentMapInfo = null;
                    _streamMapInfo = null;
                    MeshCount = 0;
                    TriangleCount = 0;
                    CustomDisplayName = null;
                    CustomTypeName = null;
                    _suppressTerrainToggle = true;
                    ShowTerrain = false;
                    _suppressTerrainToggle = false;
                    _ = RefreshStorageMonitorCoreAsync(force: true);
                });
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        return tcs.Task;
    }

    private void ClearSceneAndReleaseMemory(bool clearCaches)
    {
        if (_attachedSocketHandlers.Count > 0)
        {
            foreach (var entry in _attachedSocketHandlers.Values)
                entry.Renderer.AfterAnimationUpdate -= entry.Handler;
            _attachedSocketHandlers.Clear();
        }
        _activeLobbyIdleMontage = null;
        _activeFdatOutfitIdleClip = null;
        _activeFdatSidekickIdleClip = null;
        _characterSignatureMontage = null;

        var hadContent = _skeletalActors.Count > 0 || _terrainRoot is not null || (PreviewRoot?.Children.Count > 0);
        if (PreviewRoot is not null)
        {
            foreach (var existingChild in PreviewRoot.Children.ToArray())
            {
                PreviewRoot.Children.Remove(existingChild);
                DestroyActorTree(existingChild);
            }
        }

        _primarySkeletalActor = null;
        _skeletalActors.Clear();
        _companionSkeletalActors.Clear();
        _terrainRoot = null;
        _rvtFoliageRoot = null;
        _treeLeafScatterRoot = null;
        _terrainHeightSampler = null;
        IsSnapshotSceneActive = false;
        _streamedWaterBodyNames.Clear();
        foreach (var oldLayer in _activeScatterLayers) oldLayer.Dispose();
        _activeScatterLayers.Clear();
        _characterSignatureMontage = null;
        if (Scene?.ActiveCamera is { } resetCam)
        {
            resetCam.UseOrthographic = false;
            resetCam.OrthoUpOverride = null;
        }

        if (clearCaches)
        {
            FortnitePorting.Exporting.Context.ExportContext.ViewerIsStaticMeshCached = null;
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerBlueprintCaches();
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerNiagaraCache();
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerDecalCache();
            (_ueParse.Provider as global::CUE4Parse.FileProvider.Vfs.AbstractVfsFileProvider)?.EndScopedIoPackageCache();
            FortnitePorting.Rendering.Materials.Material.DiagnosticDump.Clear();
            Scene.ActiveRvtTexture = null;
        Scene.DestroyBakedRvt();
            Scene.ActiveWaterNormalTexture = null;
            Scene.ActiveWaterFoamTexture = null;
            Scene.ActiveGrassDetailTexture = null;
            Scene.ActiveMpGrassTexture = null;
            Scene.ActiveMpSandTexture = null;
            Scene.ActiveMpRockTexture = null;
            Scene.ActiveMpSnowTexture = null;
            Scene.ActiveAtmosphere = MapAtmosphereProfile.CreateDefault();
            Scene.ActiveSceneEnvironment = null;
            FortnitePorting.Rendering.Systems.SceneEnvironmentLoader.ResetLutCache(disposeTexture: true);
            FortnitePorting.Rendering.Systems.SceneEnvironmentLoader.ResetEnvCubeCache(disposeTexture: true);
            Scene?.ShadowMap.Destroy();
            var clearMs = Scene?.ActorManager.GetSystem<MeshRenderSystem>();
            clearMs?.VfxBillboards.Clear();
            clearMs?.Decals.Clear();
            clearMs?.ResetHlodCells();
            clearMs?.ClearLoadedDetailCellBounds();
            clearMs?.ReleaseMemory();
            FortnitePorting.Rendering.Renderers.StaticMeshRenderer.ResetFrameBindCache();
            FortnitePorting.Rendering.Renderers.MeshRenderer.InvalidateShaderFrameCache();
            ClearTerrainMetadataCache();
            StaticMeshGeometryCache.Clear();
            TextureCache.Clear();
            MaterialCache.Clear();
        }

        if (hadContent)
        {
            _ = Task.Run(TrimWorkingSet);
        }
    }
}
