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
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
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
    [ObservableProperty] private bool _hasMapTerrainSource;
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

    public TerrainShadingOption[] TerrainShadingOptions { get; } =
    [
        new(0, "Procedural UE5 (Weightmaps + Slope)"),
        new(1, "Real Game Textures (UE5 Files)"),
        new(2, "Weightmaps + Minimap Match"),
        new(3, "Minimap Projection")
    ];

    [ObservableProperty] private TerrainShadingOption _selectedTerrainShading;
    [ObservableProperty] private float _terrainBlendSharpness = 0.25f;
    [ObservableProperty] private float _terrainBrightness = 1.0f;
    [ObservableProperty] private float _terrainSaturation = 1.0f;
    [ObservableProperty] private float _terrainGrassWeight = 1.0f;
    [ObservableProperty] private float _terrainGravelWeight = 1.0f;
    [ObservableProperty] private float _terrainSandWeight = 1.0f;
    [ObservableProperty] private float _terrainMudWeight = 1.0f;
    [ObservableProperty] private float _terrainGrassBrightness = 1.0f;
    [ObservableProperty] private float _terrainGravelBrightness = 1.0f;
    [ObservableProperty] private float _terrainSandBrightness = 1.0f;
    [ObservableProperty] private float _terrainSandSaturation = 1.0f;
    [ObservableProperty] private float _terrainMudBrightness = 1.0f;
    [ObservableProperty] private float _terrainCliffStrength = 1.0f;
    [ObservableProperty] private float _terrainCherryWeight = 1.0f;
    [ObservableProperty] private float _terrainCherryBrightness = 1.0f;
    [ObservableProperty] private float _terrainTealWeight = 1.0f;
    [ObservableProperty] private bool _enableRvtTerrainBlend = true;
    [ObservableProperty] private bool _enableCelShading;

    private Actor? _terrainRoot;
    private MapInfo? _currentMapInfo;
    private bool _suppressTerrainToggle;
    private bool _suppressUseTexturesHandler;
    private bool _hasDeferredMaterials;
    private bool _isWorldSceneActive;

    [ObservableProperty] private string _loadProgressDetail = string.Empty;

    [ObservableProperty] private int _meshCount;
    [ObservableProperty] private long _triangleCount;
    [ObservableProperty] private string _sceneStatsText = string.Empty;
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
        new(ERenderViewMode.LodDebug, "LOD Levels (G/O/R)", MaterialIconKind.LayersTripleOutline),
        new(ERenderViewMode.MipmapDebug, "Mipmaps (G/O/R)", MaterialIconKind.TextureBox)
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
    [ObservableProperty] private bool _enableSubsurface = true;
    [ObservableProperty] private bool _enableRimLight = true;
    [ObservableProperty] private float _rimLightStrength = 0.75f;
    [ObservableProperty] private bool _enableSkyClouds = true;
    [ObservableProperty] private float _cloudDensity = 1.80f;

    public ObjectLodModeOption[] ObjectLodModeOptions { get; } =
    [
        new(0, "Auto 3-Tier (Best / Mid / Lowest)"),
        new(1, "High Detail (Near LOD Only)"),
        new(2, "Ultra Performance 80M+ (Lowest LOD)")
    ];

    [ObservableProperty] private ObjectLodModeOption _selectedObjectLodMode;
    [ObservableProperty] private float _lodDistance = 500f;

    public TextureMipModeOption[] TextureMipModeOptions { get; } =
    [
        new(0, "Auto Distance Mips (Base -> 1/4x)"),
        new(1, "Force 1/2x Mip (Test)"),
        new(2, "Force 1/4x Mip (Fast Test)"),
        new(3, "Full Base Res (Mip 0)")
    ];

    [ObservableProperty] private TextureMipModeOption _selectedTextureMipMode;

    public TargetFpsOption[] TargetFpsOptions { get; } =
    [
        new(0, "Native Monitor VSync (Zero Judder)"),
        new(1, "120 FPS (Manual Cap)"),
        new(2, "240 FPS (Manual Cap)"),
        new(3, "Unlimited FPS (Max GPU)"),
        new(4, "60 FPS (Manual Cap)")
    ];

    [ObservableProperty] private TargetFpsOption _selectedTargetFps;
    [ObservableProperty] private string _currentFpsText = "120 FPS";
    [ObservableProperty] private bool _enableAlphaMask = true;
    [ObservableProperty] private bool _enableShadows = true;
    [ObservableProperty] private bool _showGroundFoliage = true;
    [ObservableProperty] private float _groundFoliageDistance = 120f;
    [ObservableProperty] private bool _showWater = true;
    [ObservableProperty] private bool _enableWaterSsr = true;
    [ObservableProperty] private float _waterLevel = -0.50f;
    [ObservableProperty] private bool _enableFog = true;
    [ObservableProperty] private float _fogStrength = 2.00f;
    [ObservableProperty] private bool _facialAnimations = false;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _backfaceCulling = false;
    [ObservableProperty] private bool _enableFrustumCulling = true;
    [ObservableProperty] private bool _enableSmallObjectCulling = true;
    [ObservableProperty] private bool _wireframeUseCulling = true;
    [ObservableProperty] private float _lightIntensity = 1.0f;
    [ObservableProperty] private float _sceneSaturation = 1.0f;
    [ObservableProperty] private float _cameraSpeed = 5.0f;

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

    private int _lastDisplayedFps = -1;
    private long _lastDisplayedRamMb = -1;
    private long _lastRamSampleTick;
    private readonly DispatcherTimer _animationUiTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(33)
    };

    private static Action<float>? _activeSpeedHandler;
    private static Action<Vector3, float, float, float>? _activePoseHandler;
    private static Action<float>? _activeFpsHandler;

    public void InitializeContext()
    {
        SelectedViewMode = ViewModes[0];
        SelectedBackground = BackgroundPresets[0];
        SelectedTerrainQuality = TerrainQualityOptions[3]; // Medium (Mip 2) — crisp roads & smooth terrain curves without coarse Mip-3 zigzags!
        SelectedTerrainShading = TerrainShadingOptions[0]; // Weightmaps + Slope (UE5)
        SelectedObjectLodMode = ObjectLodModeOptions[0]; // Auto 3-Tier (Best / Mid / Far)
        SelectedTextureMipMode = TextureMipModeOptions[0]; // Auto Distance Mips (Base -> 1/4x)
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

        _activeSpeedHandler = speed =>
            TaskService.PostDispatcher(() => CameraSpeed = speed);
        _activePoseHandler = (pos, yaw, pitch, roll) =>
        {
            var txt = $"XYZ: {pos.X:0.1}, {pos.Y:0.1}, {pos.Z:0.1} m  |  YPR: {yaw:0.1}°, {pitch:0.1}°, {roll:0.1}°";
            if (txt != CameraCoordsText)
                TaskService.PostDispatcher(() => CameraCoordsText = txt);
        };
        _activeFpsHandler = fps =>
        {
            var rounded = (int)MathF.Round(fps);
            var nowTick = Environment.TickCount64;
            var ramMb = _lastDisplayedRamMb;
            if (nowTick - _lastRamSampleTick >= 1500 || ramMb < 0)
            {
                _lastRamSampleTick = nowTick;
                ramMb = Environment.WorkingSet / (1024 * 1024);
            }

            if (rounded == _lastDisplayedFps && ramMb == _lastDisplayedRamMb) return;
            _lastDisplayedFps = rounded;
            _lastDisplayedRamMb = ramMb;
            TaskService.PostDispatcher(() =>
            {
                CurrentFpsText = $"{rounded} FPS";
                SceneStatsText = MeshCount > 0
                    ? $"{FormatStats(MeshCount, TriangleCount)} • {rounded} FPS • {ramMb:N0} MB"
                    : $"{rounded} FPS • {ramMb:N0} MB";
            });
        };

        Context.CameraSpeedChanged += _activeSpeedHandler;
        Context.CameraPoseUpdated += _activePoseHandler;
        Context.FpsUpdated += _activeFpsHandler;

        if (Scene.ActiveCamera is { } initCam)
        {
            var p = initCam.WorldPosition;
            CameraCoordsText = $"XYZ: {p.X:0.1}, {p.Y:0.1}, {p.Z:0.1} m  |  YPR: {initCam.YawDegrees:0.1}°, {initCam.PitchDegrees:0.1}°, {initCam.RollDegrees:0.1}°";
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

    private void RebuildLobbyPoses(UAnimationAsset? activeAnimation)
    {
        _syncingPosePicker = true;
        try
        {
            var list = new List<LobbyPoseOption>
            {
                new("T-Pose (Bind Pose)", null)
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_characterSignatureMontage is not null && seen.Add(_characterSignatureMontage.Name))
            {
                list.Add(new LobbyPoseOption($"Character Lobby — {_characterSignatureMontage.Name}", _characterSignatureMontage));
            }

            foreach (var montage in _ueParse.MaleLobbyMontages)
            {
                if (seen.Add(montage.Name))
                    list.Add(new LobbyPoseOption($"Male Lobby — {montage.Name}", montage));
            }

            foreach (var montage in _ueParse.FemaleLobbyMontages)
            {
                if (seen.Add(montage.Name))
                    list.Add(new LobbyPoseOption($"Female Lobby — {montage.Name}", montage));
            }

            LobbyPoses = new ObservableCollection<LobbyPoseOption>(list);

            if (activeAnimation is UAnimMontage activeMontage)
            {
                SelectedLobbyPose = LobbyPoses.FirstOrDefault(p =>
                    p.Montage is not null && string.Equals(p.Montage.Name, activeMontage.Name, StringComparison.OrdinalIgnoreCase));
            }
            else if (activeAnimation is null)
            {
                SelectedLobbyPose = LobbyPoses.FirstOrDefault();
            }
            else
            {
                SelectedLobbyPose = null;
            }
        }
        finally
        {
            _syncingPosePicker = false;
        }
    }

    partial void OnSelectedBackgroundChanged(BackgroundPresetOption value) => SyncRenderSettingsToScene();
    partial void OnUseTexturesChanged(bool value)
    {
        SyncRenderSettingsToScene();
        if (value && _hasDeferredMaterials && !_suppressUseTexturesHandler && !IsLoading)
        {
            LoadDeferredWorldMaterialsAsync();
        }
    }

    private void LoadDeferredWorldMaterialsAsync()
    {
        if (PreviewRoot is null || _ueParse.Provider is null) return;

        var renderers = new List<FortnitePorting.Rendering.Renderers.StaticMeshRenderer>();
        void CollectRenderers(Actor actor)
        {
            foreach (var comp in actor.Components)
            {
                if (comp is MeshComponent { Renderer: FortnitePorting.Rendering.Renderers.StaticMeshRenderer { HasDeferredMaterials: true } smr })
                    renderers.Add(smr);
            }
            foreach (var child in actor.Children)
                CollectRenderers(child);
        }
        CollectRenderers(PreviewRoot);

        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueTdPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tdReferencedMatPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in renderers)
        {
            var hasTd = r.DeferredTextureDataPaths is { Count: > 0 };
            if (r.DeferredMaterialPaths is not null)
            {
                foreach (var p in r.DeferredMaterialPaths)
                {
                    if (!string.IsNullOrWhiteSpace(p))
                    {
                        uniquePaths.Add(p);
                        if (hasTd) tdReferencedMatPaths.Add(p);
                    }
                }
            }
            if (hasTd)
            {
                foreach (var (tdPath, _) in r.DeferredTextureDataPaths!)
                {
                    if (!string.IsNullOrWhiteSpace(tdPath))
                        uniqueTdPaths.Add(tdPath);
                }
            }
        }

        if (uniquePaths.Count == 0)
        {
            _hasDeferredMaterials = false;
            return;
        }

        var pathList = uniquePaths.ToList();
        var total = pathList.Count;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        IsLoading = true;
        IsLoadingWorld = true;
        LoadCount = 0;
        TotalCount = total;
        LoadName = "Loading Textures...";
        LoadProgressDetail = $"0% • 0 / {total} • 0:00";

        Context?.Pause();

        TaskService.Run(async () =>
        {
            try
            {
                var loadedByPath = new Dictionary<string, RenderMaterial>(StringComparer.OrdinalIgnoreCase);
                var loadedMatInterfaces = new System.Collections.Concurrent.ConcurrentDictionary<string, UMaterialInterface>(StringComparer.OrdinalIgnoreCase);
                var loadedTdByPath = new System.Collections.Concurrent.ConcurrentDictionary<string, UBuildingTextureData>(StringComparer.OrdinalIgnoreCase);
                var pendingBatch = new System.Collections.Concurrent.ConcurrentQueue<(string Path, UMaterialInterface Mat)>();

                var workerThreads = Math.Clamp(Environment.ProcessorCount - 1, 4, 12);

                // Adaptive texture cap for huge worlds so RAM/VRAM stays low
                TextureCache.MaxTextureSize = total > 300 ? 256 : 512;

                static bool ShouldSkipPredecodeParam(string? paramName)
                {
                    if (string.IsNullOrEmpty(paramName)) return false;
                    return paramName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Macro", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Detail", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Curvature", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Ambient", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Wind", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Wave", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Flow", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("LUT", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Ramp", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Gradient", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Grunge", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Scratch", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Breakup", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Height", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Bump", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Displacement", StringComparison.OrdinalIgnoreCase);
                }

                var visitedTextures = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

                void PredecodeMaterialInstanceTextures(UMaterialInterface matInterface)
                {
                    if (matInterface is not UMaterialInstanceConstant startMic) return;
                    UUnrealMaterial? cur = startMic;
                    var depth = 0;
                    while (cur is UMaterialInstanceConstant mic && depth++ < 6)
                    {
                        foreach (var tp in mic.TextureParameterValues)
                        {
                            if (ShouldSkipPredecodeParam(tp.Name)) continue;
                            var resolvedName = tp.ParameterValue?.ResolvedObject?.GetPathName();
                            if (!string.IsNullOrEmpty(resolvedName) && !visitedTextures.TryAdd(resolvedName, 0))
                                continue;
                            try
                            {
                                if (tp.ParameterValue?.Load<UTexture2D>() is { } tex)
                                    TextureCache.Predecode(tex);
                            }
                            catch { }
                        }
                        if (!(mic.Parent?.TryLoad<UUnrealMaterial>(out var parentMat) ?? false))
                            break;
                        cur = parentMat;
                    }
                }

                // Load & CPU-predecode unique UBuildingTextureData packages in parallel (for building walls/roofs/facades!)
                if (uniqueTdPaths.Count > 0)
                {
                    await Parallel.ForEachAsync(uniqueTdPaths, new ParallelOptions { MaxDegreeOfParallelism = workerThreads }, async (tdPath, _) =>
                    {
                        try
                        {
                            var tdObj = await _ueParse.Provider.SafeLoadPackageObjectAsync<UBuildingTextureData>(tdPath);
                            if (tdObj is not null)
                            {
                                loadedTdByPath[tdPath] = tdObj;
                                if (tdObj.Diffuse.TryLoad(out UTexture2D dTex)) TextureCache.Predecode(dTex);
                                if (tdObj.Normal.TryLoad(out UTexture2D nTex)) TextureCache.Predecode(nTex);
                                if (tdObj.Specular.TryLoad(out UTexture2D sTex)) TextureCache.Predecode(sTex);
                                if (!tdObj.OverrideMaterial.IsNull && tdObj.OverrideMaterial.TryLoad(out UMaterialInterface ovMat))
                                    PredecodeMaterialInstanceTextures(ovMat);
                            }
                        }
                        catch { }
                    });
                }

                var processed = 0;
                var uploadLock = new System.Threading.SemaphoreSlim(1, 1);
                var texLohThreshold = GC.GetTotalMemory(false) + 950L * 1024 * 1024;

                async Task FlushBatchAsync(bool force)
                {
                    if (!force && pendingBatch.Count < 80) return;
                    if (!await uploadLock.WaitAsync(force ? -1 : 0)) return;
                    try
                    {
                        var items = new List<(string Path, UMaterialInterface Mat)>(128);
                        while (pendingBatch.TryDequeue(out var item))
                            items.Add(item);
                        if (items.Count == 0) return;

                        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        Context?.EnqueueCommand(() =>
                        {
                            try
                            {
                                foreach (var (p, matInterface) in items)
                                {
                                    try
                                    {
                                        loadedByPath[p] = MaterialCache.GetOrCreate(matInterface);
                                    }
                                    catch { }
                                }
                                OpenTK.Graphics.OpenGL.GL.Flush();
                            }
                            finally
                            {
                                tcs.TrySetResult();
                            }
                        });
                        await tcs.Task;

                        // Release dead LOH buffers ONLY when heap genuinely grew by +950 MB, then advance high-water mark!
                        if (GC.GetTotalMemory(false) > texLohThreshold)
                        {
                            CompactLohFast();
                            texLohThreshold = GC.GetTotalMemory(false) + 950L * 1024 * 1024;
                        }

                        var done = System.Threading.Volatile.Read(ref processed);
                        var pct = total > 0 ? (int)(done * 100L / total) : 100;
                        var elapsed = sw.Elapsed.ToString(@"m\:ss");
                        TaskService.PostDispatcher(() =>
                        {
                            LoadCount = done;
                            LoadName = $"Loading Textures ({done} / {total} unique materials)";
                            LoadProgressDetail = $"{pct}% • {done} / {total} • {elapsed}";
                        });
                    }
                    finally
                    {
                        uploadLock.Release();
                    }
                }

                await Parallel.ForEachAsync(pathList, new ParallelOptions { MaxDegreeOfParallelism = workerThreads }, async (path, _) =>
                {
                    try
                    {
                        var matObj = await _ueParse.Provider.SafeLoadPackageObjectAsync<UMaterialInterface>(path);
                        if (matObj is not null)
                        {
                            PredecodeMaterialInstanceTextures(matObj);
                            // Only retain UMaterialInterface in RAM if a building wall actually uses TextureData on it (~90% less retained RAM!)
                            if (tdReferencedMatPaths.Contains(path))
                                loadedMatInterfaces[path] = matObj;
                            pendingBatch.Enqueue((path, matObj));
                        }
                    }
                    catch { }

                    var cur = System.Threading.Interlocked.Increment(ref processed);
                    if (cur % 80 == 0 || pendingBatch.Count >= 120)
                        await FlushBatchAsync(force: false);
                });

                await uploadLock.WaitAsync();
                uploadLock.Release();
                await FlushBatchAsync(force: true);

                var applyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        RenderMaterial? ResolveWithTextureData(string matPath, int slotIndex, List<(string Path, int Index)> tdPaths)
                        {
                            if (!loadedMatInterfaces.TryGetValue(matPath, out var matInterface))
                                return null;

                            var tdList = new List<KeyValuePair<UBuildingTextureData, int>>(tdPaths.Count);
                            foreach (var (tdPath, tdIdx) in tdPaths)
                            {
                                if (loadedTdByPath.TryGetValue(tdPath, out var tdObj))
                                    tdList.Add(new KeyValuePair<UBuildingTextureData, int>(tdObj, tdIdx));
                            }
                            if (tdList.Count == 0)
                                return null;

                            return MaterialCache.GetOrCreateWithTextureData(matInterface, tdList, allowOverrideMaterial: slotIndex == 0);
                        }

                        foreach (var r in renderers)
                            r.ApplyLoadedMaterials(loadedByPath, uniqueTdPaths.Count > 0 ? ResolveWithTextureData : null);
                        Scene?.ActorManager.GetSystem<MeshRenderSystem>()?.MarkDirty();
                        OpenTK.Graphics.OpenGL.GL.Flush();
                    }
                    finally
                    {
                        TextureCache.ClearPredecoded();
                        loadedMatInterfaces.Clear();
                        loadedTdByPath.Clear();
                        applyTcs.TrySetResult();
                    }
                });
                await applyTcs.Task;

                _hasDeferredMaterials = false;
                Log.Information("3D Viewer loaded {Unique} unique materials for {Instances} meshes in {Ms} ms",
                    loadedByPath.Count, renderers.Count, sw.ElapsedMilliseconds);
                _ = Task.Run(TrimWorkingSet);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to load deferred world materials");
            }
            finally
            {
                Context?.Resume();
                TaskService.PostDispatcher(() =>
                {
                    IsLoading = false;
                    IsLoadingWorld = false;
                });
            }
        });
    }
    partial void OnUseNormalMapsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableSubsurfaceChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableRimLightChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnRimLightStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableSkyCloudsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnCloudDensityChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSelectedObjectLodModeChanged(ObjectLodModeOption value) => SyncRenderSettingsToScene();
    partial void OnLodDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSelectedTargetFpsChanged(TargetFpsOption value) => SyncRenderSettingsToScene();
    partial void OnEnableAlphaMaskChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableShadowsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnShowGroundFoliageChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnGroundFoliageDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShowWaterChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnWaterLevelChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableFogChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnFogStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShowGridChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnBackfaceCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableFrustumCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableSmallObjectCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnWireframeUseCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLightIntensityChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSceneSaturationChanged(float value) => SyncRenderSettingsToScene();

    partial void OnSelectedTerrainShadingChanged(TerrainShadingOption value)
    {
        SyncRenderSettingsToScene();
    }

    partial void OnTerrainBlendSharpnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainGrassWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainGravelWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainSandWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainMudWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainGrassBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainGravelBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainSandBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainSandSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainMudBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCliffStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCherryWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCherryBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainTealWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableRvtTerrainBlendChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableCelShadingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableWaterSsrChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnSelectedTextureMipModeChanged(TextureMipModeOption value) => SyncRenderSettingsToScene();

    [RelayCommand]
    public void ResetTerrainSliders()
    {
        TerrainBlendSharpness = 0.25f;
        TerrainBrightness = 1.0f;
        TerrainSaturation = 1.0f;
        TerrainGrassWeight = 1.0f;
        TerrainGravelWeight = 1.0f;
        TerrainSandWeight = 1.0f;
        TerrainMudWeight = 1.0f;
        TerrainGrassBrightness = 1.0f;
        TerrainGravelBrightness = 1.0f;
        TerrainSandBrightness = 1.0f;
        TerrainSandSaturation = 1.0f;
        TerrainMudBrightness = 1.0f;
        TerrainCliffStrength = 1.0f;
        TerrainCherryWeight = 1.0f;
        TerrainCherryBrightness = 1.0f;
        TerrainTealWeight = 1.0f;
    }

    partial void OnSelectedTerrainQualityChanged(TerrainQualityOption value)
    {
        if (ShowTerrain && !_suppressTerrainToggle && !IsLoadingTerrain)
            LoadMapTerrain();
    }

    partial void OnUseTerrainMinimapChanged(bool value)
    {
        if (ShowTerrain && !_suppressTerrainToggle && !IsLoadingTerrain)
            LoadMapTerrain();
    }

    partial void OnFacialAnimationsChanged(bool value)
    {
        SyncRenderSettingsToScene();
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (skel.HasAnimation)
                    skel.Seek(skel.Time);
            }
        });
    }

    partial void OnCameraSpeedChanged(float value)
    {
        if (Scene?.ActiveCamera is not null)
            Scene.ActiveCamera.Speed = Math.Clamp(value, 1f, 2000f);
    }

    partial void OnShowTerrainChanged(bool value)
    {
        if (_suppressTerrainToggle) return;
        if (value)
            LoadMapTerrain();
        else
            UnloadMapTerrain();
    }

    private void UnloadMapTerrain()
    {
        Context?.EnqueueCommand(() =>
        {
            if (_terrainRoot is not null && PreviewRoot is not null)
            {
                PreviewRoot.Children.Remove(_terrainRoot);
                DestroyActorTree(_terrainRoot);
                _terrainRoot = null;
            }
        });
    }

    private string? _cachedTerrainMapPath;
    private List<(ALandscapeProxy Proxy, FTransform Transform)>? _cachedTerrainProxies;
    private List<(UObject WaterBody, FTransform Transform)>? _cachedTerrainWaterBodies;
    private List<(UObject WaterBody, FTransform Transform)>? _cachedTerrainOceanBodies;
    private float? _cachedDetectedWaterY;
    private UTexture2D? _cachedMinimapAsset;
    private UTexture2D? _cachedRealGrassAsset;
    private UTexture2D? _cachedRealGravelAsset;
    private UTexture2D? _cachedRealSandAsset;
    private UTexture2D? _cachedRealMudAsset;
    private UTexture2D? _cachedRealCherryAsset;
    private UTexture2D? _cachedRealVolcanoAsset;
    private UTexture2D? _cachedRealNoiseAsset;
    private UTexture2D? _cachedRealDesertCliffAsset;
    private UTexture2D? _cachedBiomeMaskAsset;
    private UTexture2D? _cachedWaterNormalAsset;
    private UTexture2D? _cachedWaterFoamAsset;

    private void ClearTerrainMetadataCache()
    {
        _cachedTerrainMapPath = null;
        _cachedTerrainProxies = null;
        _cachedTerrainWaterBodies = null;
        _cachedTerrainOceanBodies = null;
        _cachedDetectedWaterY = null;
        _cachedMinimapAsset = null;
        _cachedRealGrassAsset = null;
        _cachedRealGravelAsset = null;
        _cachedRealSandAsset = null;
        _cachedRealMudAsset = null;
        _cachedRealCherryAsset = null;
        _cachedRealVolcanoAsset = null;
        _cachedRealNoiseAsset = null;
        _cachedRealDesertCliffAsset = null;
        _cachedBiomeMaskAsset = null;
        _cachedWaterNormalAsset = null;
        _cachedWaterFoamAsset = null;
        CUE4Parse_Conversion.Dto.LandscapeMipCache.Clear();
    }

    private void LoadMapTerrain()
    {
        var mapInfo = _currentMapInfo;
        var mapPath = mapInfo?.MapPath;
        if (string.IsNullOrWhiteSpace(mapPath) || _ueParse.Provider is null) return;

        var mipLevel = SelectedTerrainQuality?.MipLevel ?? 3;
        var useMinimap = UseTerrainMinimap && !string.IsNullOrWhiteSpace(mapInfo?.MinimapPath) && !mapInfo!.IsNonDisplay;

        IsLoadingTerrain = true;
        TaskService.Run(async () =>
        {
            var terrainSw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                List<(ALandscapeProxy Proxy, FTransform Transform)> proxies;
                List<(UObject WaterBody, FTransform Transform)> waterBodies;
                List<(UObject WaterBody, FTransform Transform)> oceanBodies;
                float? detectedWaterY;
                UTexture2D? minimapAsset;
                UTexture2D? realGrassAsset;
                UTexture2D? realGravelAsset;
                UTexture2D? realSandAsset;
                UTexture2D? realMudAsset;
                UTexture2D? realCherryAsset;
                UTexture2D? realVolcanoAsset;
                UTexture2D? realNoiseAsset;
                UTexture2D? realDesertCliffAsset;
                UTexture2D? biomeMaskAsset;
                UTexture2D? waterNormalAsset;
                UTexture2D? waterFoamAsset;

                if (string.Equals(_cachedTerrainMapPath, mapPath, StringComparison.OrdinalIgnoreCase)
                    && _cachedTerrainProxies is not null)
                {
                    proxies = _cachedTerrainProxies;
                    waterBodies = _cachedTerrainWaterBodies ?? [];
                    oceanBodies = _cachedTerrainOceanBodies ?? [];
                    detectedWaterY = _cachedDetectedWaterY;
                    minimapAsset = useMinimap ? _cachedMinimapAsset : null;
                    realGrassAsset = _cachedRealGrassAsset;
                    realGravelAsset = _cachedRealGravelAsset;
                    realSandAsset = _cachedRealSandAsset;
                    realMudAsset = _cachedRealMudAsset;
                    realCherryAsset = _cachedRealCherryAsset;
                    realVolcanoAsset = _cachedRealVolcanoAsset;
                    realNoiseAsset = _cachedRealNoiseAsset;
                    realDesertCliffAsset = _cachedRealDesertCliffAsset;
                    biomeMaskAsset = _cachedBiomeMaskAsset;
                    waterNormalAsset = _cachedWaterNormalAsset;
                    waterFoamAsset = _cachedWaterFoamAsset;
                }
                else
                {
                    var world = await _ueParse.Provider.SafeLoadPackageObjectAsync<UWorld>(mapPath);
                    var level = world?.PersistentLevel.Load<ULevel>();
                    if (level is null)
                    {
                        TaskService.PostDispatcher(() =>
                        {
                            IsLoadingTerrain = false;
                            _suppressTerrainToggle = true;
                            ShowTerrain = false;
                            _suppressTerrainToggle = false;
                        });
                        return;
                    }

                    // Single pass over Provider.Files.Keys for all terrain textures, BiomeMask, and external WaterBody actors
                    var mapFolder = mapPath.Contains('/') ? mapPath[..mapPath.LastIndexOf('/')] : "";
                    var mapKey = mapPath.Contains('/') ? mapPath[(mapPath.LastIndexOf('/') + 1)..] : mapPath;
                    var prefix = mapKey.Contains('_') ? mapKey[..mapKey.IndexOf('_')] : mapKey;
                    var extPrefix = $"{mapFolder}/__ExternalActors__/{mapKey}/";

                    var grassCandidates = new List<string>(8);
                    var gravelCandidates = new List<string>(8);
                    var sandCandidates = new List<string>(8);
                    var mudCandidates = new List<string>(8);
                    var cherryCandidates = new List<string>(4);
                    var volcanoCandidates = new List<string>(4);
                    var noiseCandidates = new List<string>(4);
                    var desertCliffCandidates = new List<string>(4);
                    var waterNormalCandidates = new List<string>(8);
                    var waterFoamCandidates = new List<string>(4);
                    string? biomeFile = null;
                    var externalWaterFiles = new List<global::CUE4Parse.FileProvider.Objects.GameFile>(4);

                    // Prioritize the EXACT ground-truth UE5 M_Delilah_Base & MI_Delilah_Desert terrain & UE5 Water Plugin textures!
                    void TryPrioritize(List<string> list, string assetPath)
                    {
                        if (_ueParse.Provider.Files.ContainsKey(assetPath))
                            list.Add(assetPath);
                    }

                    TryPrioritize(grassCandidates, "FortniteGame/Content/Environments/GlobalTextures/T_Hermes_MossyGround_01_D.uasset");
                    TryPrioritize(grassCandidates, "FortniteGame/Plugins/GameFeatures/Hermes/Content/Terrain/Textures/T_Hermes_ForestFloor_A_D.uasset");
                    TryPrioritize(gravelCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Textures/T_Hera_Scree_A_D.uasset");
                    TryPrioritize(sandCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Textures/T_Hera_Sand_A_D.uasset");
                    TryPrioritize(sandCandidates, "FortniteGame/Content/Environments/Artemis/Sets/Terrain/Textures/T_Artemis_Desert_SandWavy_02_D.uasset");
                    TryPrioritize(mudCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Cliffs/Textures/T_Hera_Grasslands_Cliffs_A_D.uasset");
                    TryPrioritize(mudCandidates, "FortniteGame/Plugins/GameFeatures/Hermes/Content/Terrain/Textures/T_Hermes_Cliff_Default_A_D.uasset");
                    TryPrioritize(cherryCandidates, "FortniteGame/Plugins/GameFeatures/Delilah/Content/Terrain/Textures/T_Delilah_Forest_CherryBlossoms_D.uasset");
                    TryPrioritize(volcanoCandidates, "FortniteGame/Plugins/GameFeatures/Delilah/Content/TechArt/Textures/BlackSandRocks/RockDiffuse_v01.uasset");
                    TryPrioritize(noiseCandidates, "FortniteGame/Content/Global/Textures/Default/Noise/T_Apollo_TCNoise.uasset");
                    TryPrioritize(desertCliffCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Cliffs/Textures/T_Hera_Desert_Cliffs_A_D.uasset");
                    TryPrioritize(waterNormalCandidates, "Engine/Plugins/Experimental/Water/Content/Textures/Normals/T_Water_TilingNormal_With_Height_02_Softened.uasset");
                    TryPrioritize(waterNormalCandidates, "Engine/Plugins/Experimental/Water/Content/Textures/Normals/T_Water_TilingNormal_Waves_02.uasset");
                    TryPrioritize(waterFoamCandidates, "Engine/Plugins/Experimental/Water/Content/Textures/Foam/T_WaterFlow_01_Foam_Tiled.uasset");

                    foreach (var (k, file) in _ueParse.Provider.Files)
                    {
                        if (biomeFile is null
                            && k.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                            && k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                            && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                        {
                            biomeFile = k;
                        }

                        if (externalWaterFiles.Count < 64
                            && k.StartsWith(extPrefix, StringComparison.OrdinalIgnoreCase)
                            && k.Contains("Water", StringComparison.OrdinalIgnoreCase))
                        {
                            externalWaterFiles.Add(file);
                        }

                        if (waterNormalCandidates.Count == 0 && k.EndsWith("T_Water_TilingNormal_With_Height_02_Softened.uasset", StringComparison.OrdinalIgnoreCase))
                            waterNormalCandidates.Insert(0, k);
                        if (waterFoamCandidates.Count == 0 && k.EndsWith("T_WaterFlow_01_Foam_Tiled.uasset", StringComparison.OrdinalIgnoreCase))
                            waterFoamCandidates.Insert(0, k);
                        if (grassCandidates.Count == 0 && k.EndsWith("T_Hermes_MossyGround_01_D.uasset", StringComparison.OrdinalIgnoreCase))
                            grassCandidates.Insert(0, k);
                        if (gravelCandidates.Count == 0 && k.EndsWith("T_Hera_Scree_A_D.uasset", StringComparison.OrdinalIgnoreCase))
                            gravelCandidates.Insert(0, k);
                        if (sandCandidates.Count == 0 && k.EndsWith("T_Hera_Sand_A_D.uasset", StringComparison.OrdinalIgnoreCase))
                            sandCandidates.Insert(0, k);
                        if (mudCandidates.Count == 0 && k.EndsWith("T_Hera_Grasslands_Cliffs_A_D.uasset", StringComparison.OrdinalIgnoreCase))
                            mudCandidates.Insert(0, k);

                        if (waterNormalCandidates.Count < 6
                            && (k.Contains("Water", StringComparison.OrdinalIgnoreCase) || k.Contains("Wave", StringComparison.OrdinalIgnoreCase) || k.Contains("Ocean", StringComparison.OrdinalIgnoreCase))
                            && (k.EndsWith("_N.uasset", StringComparison.OrdinalIgnoreCase) || k.EndsWith("_Normal.uasset", StringComparison.OrdinalIgnoreCase))
                            && !k.Contains("Cooler", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Bottle", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Tower", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Melon", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Gun", StringComparison.OrdinalIgnoreCase))
                        {
                            waterNormalCandidates.Add(k);
                        }

                        if ((k.Contains("Landscape", StringComparison.OrdinalIgnoreCase) || k.Contains("/Terrain/Textures/", StringComparison.OrdinalIgnoreCase))
                            && (k.EndsWith("_D.uasset", StringComparison.OrdinalIgnoreCase)
                                || k.EndsWith("_BC.uasset", StringComparison.OrdinalIgnoreCase)
                                || k.EndsWith("_Diffuse.uasset", StringComparison.OrdinalIgnoreCase))
                            && !k.Contains("Normal", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Autumn", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Yellow", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Alien", StringComparison.OrdinalIgnoreCase))
                        {
                            if (grassCandidates.Count < 8 && (k.Contains("Grass", StringComparison.OrdinalIgnoreCase) || k.Contains("Moss", StringComparison.OrdinalIgnoreCase) || k.Contains("Meadow", StringComparison.OrdinalIgnoreCase) || k.Contains("ForestFloor", StringComparison.OrdinalIgnoreCase)))
                                grassCandidates.Add(k);
                            else if (gravelCandidates.Count < 8 && (k.Contains("Gravel", StringComparison.OrdinalIgnoreCase) || k.Contains("Scree", StringComparison.OrdinalIgnoreCase) || k.Contains("Path", StringComparison.OrdinalIgnoreCase) || k.Contains("Trail", StringComparison.OrdinalIgnoreCase)))
                                gravelCandidates.Add(k);
                            else if (sandCandidates.Count < 8 && (k.Contains("Sand", StringComparison.OrdinalIgnoreCase) || k.Contains("Beach", StringComparison.OrdinalIgnoreCase) || k.Contains("Desert", StringComparison.OrdinalIgnoreCase)))
                                sandCandidates.Add(k);
                            else if (mudCandidates.Count < 8 && (k.Contains("Cliff", StringComparison.OrdinalIgnoreCase) || k.Contains("Rock", StringComparison.OrdinalIgnoreCase) || k.Contains("Mud", StringComparison.OrdinalIgnoreCase) || k.Contains("Soil", StringComparison.OrdinalIgnoreCase)))
                                mudCandidates.Add(k);
                        }
                    }

                    async Task<UTexture2D?> LoadFirstDiffuseAsync(List<string> candidates)
                    {
                        foreach (var match in candidates)
                        {
                            var tex = await _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(match[..^7]);
                            if (tex is not null && !FortnitePorting.Rendering.Materials.MaterialMappings.IsLikelyNonDiffuseTexture(tex))
                                return tex;
                        }
                        return null;
                    }

                    async Task<UTexture2D?> LoadFirstRawTexAsync(List<string> candidates)
                    {
                        foreach (var match in candidates)
                        {
                            var tex = await _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(match[..^7]);
                            if (tex is not null)
                                return tex;
                        }
                        return null;
                    }

                    var minimapTask = (!string.IsNullOrWhiteSpace(mapInfo?.MinimapPath) && !mapInfo!.IsNonDisplay)
                        ? _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(mapInfo.MinimapPath)
                        : Task.FromResult<UTexture2D?>(null);
                    var grassTask = LoadFirstDiffuseAsync(grassCandidates);
                    var gravelTask = LoadFirstDiffuseAsync(gravelCandidates);
                    var sandTask = LoadFirstDiffuseAsync(sandCandidates);
                    var mudTask = LoadFirstDiffuseAsync(mudCandidates);
                    var cherryTask = LoadFirstDiffuseAsync(cherryCandidates);
                    var volcanoTask = LoadFirstDiffuseAsync(volcanoCandidates);
                    var noiseTask = LoadFirstRawTexAsync(noiseCandidates);
                    var desertCliffTask = LoadFirstDiffuseAsync(desertCliffCandidates);
                    var waterNormalTask = LoadFirstRawTexAsync(waterNormalCandidates);
                    var waterFoamTask = LoadFirstRawTexAsync(waterFoamCandidates);
                    var biomeTask = biomeFile is not null
                        ? _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(biomeFile[..^7])
                        : Task.FromResult<UTexture2D?>(null);

                    static bool IsOceanWaterActor(string exportType, string name) =>
                        exportType.Contains("WaterBodyOcean", StringComparison.OrdinalIgnoreCase)
                        || exportType.Contains("Waterbody_Ocean", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("WaterBodyOcean", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Waterbody_Ocean", StringComparison.OrdinalIgnoreCase);

                    static bool IsOceanEdgeActor(string exportType, string name) =>
                        exportType.Contains("LakeOceanEdge", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("LakeOceanEdge", StringComparison.OrdinalIgnoreCase);

                    static bool IsLocalWaterBodyActor(string exportType, string name) =>
                        (exportType.Contains("WaterBodyLake", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("Waterbody_Lake", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("WaterBodyRiver", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("Waterbody_River", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("WaterBodyCustom", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("Waterbody_SwimmingPool", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("SwimmingPool", StringComparison.OrdinalIgnoreCase))
                        && !IsOceanEdgeActor(exportType, name);

                    proxies = new List<(ALandscapeProxy Proxy, FTransform Transform)>();
                    waterBodies = new List<(UObject WaterBody, FTransform Transform)>();
                    oceanBodies = new List<(UObject WaterBody, FTransform Transform)>();
                    detectedWaterY = null;
                    foreach (var actorPtr in level.Actors)
                    {
                        if (actorPtr is null || actorPtr.IsNull) continue;
                        var actor = actorPtr.Load();
                        if (actor is ALandscapeProxy proxy && proxy.LandscapeComponents is { Length: > 0 })
                        {
                            proxies.Add((proxy, proxy.GetAbsoluteTransformFromRootComponent()));
                        }
                        else if (actor is not null
                                 && (actor.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase)
                                     || actor.Name.Contains("Water", StringComparison.OrdinalIgnoreCase)))
                        {
                            var isOcean = IsOceanWaterActor(actor.ExportType, actor.Name);
                            var isLocal = IsLocalWaterBodyActor(actor.ExportType, actor.Name);
                            if (!isOcean && !isLocal)
                                continue;

                            var wt = actor.GetAbsoluteTransformFromRootComponent();
                            var wy = wt.Translation.Z * 0.01f;
                            if (isLocal)
                            {
                                waterBodies.Add((actor, wt));
                            }
                            else if (isOcean)
                            {
                                oceanBodies.Add((actor, wt));
                                detectedWaterY ??= wy;
                            }
                        }
                    }

                    foreach (var file in externalWaterFiles)
                    {
                        try
                        {
                            var pkg = await _ueParse.Provider.LoadPackageAsync(file);
                            foreach (var exp in pkg.GetExports())
                            {
                                if (IsOceanWaterActor(exp.ExportType, exp.Name))
                                {
                                    var wt = exp.GetAbsoluteTransformFromRootComponent();
                                    oceanBodies.Add((exp, wt));
                                    detectedWaterY ??= wt.Translation.Z * 0.01f;
                                }
                                else if (IsLocalWaterBodyActor(exp.ExportType, exp.Name))
                                {
                                    var wt = exp.GetAbsoluteTransformFromRootComponent();
                                    waterBodies.Add((exp, wt));
                                }
                            }
                        }
                        catch { }
                    }

                    await Task.WhenAll(minimapTask, grassTask, gravelTask, sandTask, mudTask, cherryTask, volcanoTask, noiseTask, desertCliffTask, biomeTask, waterNormalTask, waterFoamTask);
                    _cachedMinimapAsset = minimapTask.Result;
                    realGrassAsset = grassTask.Result;
                    realGravelAsset = gravelTask.Result;
                    realSandAsset = sandTask.Result;
                    realMudAsset = mudTask.Result;
                    realCherryAsset = cherryTask.Result;
                    realVolcanoAsset = volcanoTask.Result;
                    realNoiseAsset = noiseTask.Result;
                    realDesertCliffAsset = desertCliffTask.Result;
                    biomeMaskAsset = biomeTask.Result;
                    waterNormalAsset = waterNormalTask.Result;
                    waterFoamAsset = waterFoamTask.Result;

                    _cachedTerrainMapPath = mapPath;
                    _cachedTerrainProxies = proxies;
                    _cachedTerrainWaterBodies = waterBodies;
                    _cachedTerrainOceanBodies = oceanBodies;
                    _cachedDetectedWaterY = detectedWaterY;
                    _cachedRealGrassAsset = realGrassAsset;
                    _cachedRealGravelAsset = realGravelAsset;
                    _cachedRealSandAsset = realSandAsset;
                    _cachedRealMudAsset = realMudAsset;
                    _cachedRealCherryAsset = realCherryAsset;
                    _cachedRealVolcanoAsset = realVolcanoAsset;
                    _cachedRealNoiseAsset = realNoiseAsset;
                    _cachedRealDesertCliffAsset = realDesertCliffAsset;
                    _cachedBiomeMaskAsset = biomeMaskAsset;
                    _cachedWaterNormalAsset = waterNormalAsset;
                    _cachedWaterFoamAsset = waterFoamAsset;
                    minimapAsset = useMinimap ? _cachedMinimapAsset : null;
                }

                // Step 1 on GL thread: prepare shared terrain material & remove old terrain
                var matTcs = new TaskCompletionSource<(RenderMaterial Mat, int ImgW, int ImgH, Actor Root)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        if (_terrainRoot is not null && PreviewRoot is not null)
                        {
                            PreviewRoot.Children.Remove(_terrainRoot);
                            DestroyActorTree(_terrainRoot);
                            _terrainRoot = null;
                        }

                        RenderMaterial sharedTerrainMat;
                        int imgW = 0, imgH = 0;
                        if (minimapAsset is not null && TextureCache.GetOrCreate(minimapAsset, 2048) is { } minimapGlTex)
                        {
                            sharedTerrainMat = new RenderMaterial(minimapGlTex);
                            imgW = minimapGlTex.Width;
                            imgH = minimapGlTex.Height;
                        }
                        else
                        {
                            sharedTerrainMat = new RenderMaterial();
                        }

                        // Calibrate minimap/RVT UV projection for Delilah_Terrain (true UE5 24x128m = 307,200cm capture square)
                        // without moving any 3D building or terrain vertex!
                        var effectiveMapScale = mapInfo?.Scale ?? 0.015f;
                        var effectiveXOff = (float)(mapInfo?.XOffset ?? 0);
                        var effectiveYOff = (float)(mapInfo?.YOffset ?? 0);
                        if (mapInfo is not null && mapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase))
                        {
                            effectiveMapScale = 0.013605f; // Mathematically calibrated via Green(3D) vs Red(Minimap) minimum-red optimization!
                            effectiveXOff = -101.0f;
                            effectiveYOff = -10.5f;
                        }

                        if (realGrassAsset is not null && TextureCache.GetOrCreate(realGrassAsset, 1024) is { } grassGl)
                            sharedTerrainMat.Diffuse[1] = grassGl;
                        if (realGravelAsset is not null && TextureCache.GetOrCreate(realGravelAsset, 1024) is { } gravelGl)
                            sharedTerrainMat.Diffuse[2] = gravelGl;
                        if (realSandAsset is not null && TextureCache.GetOrCreate(realSandAsset, 1024) is { } sandGl)
                            sharedTerrainMat.Diffuse[3] = sandGl;
                        sharedTerrainMat.Normals[0] = (realMudAsset is not null && TextureCache.GetOrCreate(realMudAsset, 1024) is { } mudGl)
                            ? mudGl
                            : RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.Normals[1] = (realCherryAsset is not null && TextureCache.GetOrCreate(realCherryAsset, 1024) is { } cherryGl)
                            ? cherryGl
                            : sharedTerrainMat.Diffuse[1] ?? RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.Normals[2] = (realVolcanoAsset is not null && TextureCache.GetOrCreate(realVolcanoAsset, 1024) is { } volcanoGl)
                            ? volcanoGl
                            : sharedTerrainMat.Diffuse[2] ?? RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.Normals[3] = (realNoiseAsset is not null && TextureCache.GetOrCreate(realNoiseAsset, 512) is { } noiseGl)
                            ? noiseGl
                            : RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.SpecularMasks[1] = (realDesertCliffAsset is not null && TextureCache.GetOrCreate(realDesertCliffAsset, 1024) is { } dCliffGl)
                            ? dCliffGl
                            : sharedTerrainMat.Normals[0];
                        if (waterNormalAsset is not null && TextureCache.GetOrCreate(waterNormalAsset, 512) is { } waterNormGl)
                        {
                            Scene.ActiveWaterNormalTexture = waterNormGl;
                        }
                        if (waterFoamAsset is not null && TextureCache.GetOrCreate(waterFoamAsset, 512) is { } waterFoamGl)
                        {
                            Scene.ActiveWaterFoamTexture = waterFoamGl;
                        }
                        if (biomeMaskAsset is not null && TextureCache.GetOrCreate(biomeMaskAsset, 1024) is { } biomeGl)
                        {
                            sharedTerrainMat.SpecularMasks[0] = biomeGl;
                            sharedTerrainMat.UseLayers = true;
                            if (mapInfo is not null && imgW > 0)
                            {
                                Scene.ActiveRvtTexture = biomeGl;
                                Scene.ActiveRvtParams = new Vector4(effectiveMapScale, effectiveXOff, effectiveYOff, 1.0f / (2.0f * imgW));
                                Scene.ActiveRvtRotateGrid = mapInfo.RotateGrid;
                            }
                        }

                        var root = new Actor("MapTerrainRoot");
                        root.Components.Add(new SpatialComponent("TerrainRoot", Transform.Identity));
                        matTcs.TrySetResult((sharedTerrainMat, imgW, imgH, root));
                    }
                    catch (Exception ex)
                    {
                        matTcs.TrySetException(ex);
                    }
                });

                var (sharedTerrainMat, imgW, imgH, root) = await matTcs.Task;

                // Step 2: Parallel CPU landscape mesh generation in batches to maximize multi-core speed & minimize peak RAM!
                var added = 0;
                long addedTris = 0;
                var terrainMinY = float.MaxValue;
                var terrainMaxY = float.MinValue;
                var batchSize = Math.Clamp(Environment.ProcessorCount, 8, 16);
                var camPos = Scene?.ActiveCamera?.WorldPosition ?? Vector3.Zero;

                for (var batchStart = 0; batchStart < proxies.Count; batchStart += batchSize)
                {
                    var batchCount = Math.Min(batchSize, proxies.Count - batchStart);
                    var preparedBatch = new (string Name, FTransform Transform, FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PreparedLandscapeData? Data)[batchCount];

                    Parallel.For(0, batchCount, new ParallelOptions { MaxDegreeOfParallelism = batchSize }, bi =>
                    {
                        var (proxy, fTransform) = proxies[batchStart + bi];
                        try
                        {
                            var effectiveMip = mipLevel;
                            if (effectiveMip < 0)
                            {
                                // Auto LOD: Ultra (Mip 0) near camera, High (Mip 1) mid-range, Medium (Mip 2) far (avoids coarse Mip-3 zigzags!)
                                var tilePos = new Vector3(fTransform.Translation.X, fTransform.Translation.Z, fTransform.Translation.Y) * 0.01f;
                                var dist = (tilePos - camPos).Length;
                                effectiveMip = dist < 550f ? 0 : dist < 1150f ? 1 : 2;
                            }

                            Func<FVector, (float U, float V)>? uvMapper = null;
                            if (mapInfo is not null && imgW > 0 && imgH > 0)
                            {
                                var scale3D = fTransform.Scale3D;
                                var trans = fTransform.Translation;
                                var rot = fTransform.Rotation;
                                var mapScale = mapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                                    ? 0.013605f
                                    : mapInfo.Scale;
                                var xOff = mapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                                    ? -101.0f
                                    : mapInfo.XOffset;
                                var yOff = mapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                                    ? -10.5f
                                    : mapInfo.YOffset;
                                var rotateGrid = mapInfo.RotateGrid;
                                var inv2W = 1.0f / (2.0f * imgW);
                                var inv2H = 1.0f / (2.0f * imgH);

                                uvMapper = localPos =>
                                {
                                    var scaled = new FVector(localPos.X * scale3D.X, localPos.Y * scale3D.Y, localPos.Z * scale3D.Z);
                                    var worldPos = rot.RotateVector(scaled) + trans;
                                    var rx = rotateGrid ? worldPos.Y : worldPos.X;
                                    var ry = rotateGrid ? -worldPos.X : worldPos.Y;
                                    var u = 0.5f + (rx * mapScale + xOff) * inv2W;
                                    var v = 0.5f + (ry * mapScale + yOff) * inv2H;
                                    return (u, v);
                                };
                            }

                            var data = FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PrepareLandscapeData(proxy, effectiveMip, uvMapper);
                            preparedBatch[bi] = (proxy.Name, fTransform, data);
                        }
                        catch (Exception ex)
                        {
                            Log.Warning("3D Viewer skipped terrain tile {Name}: {Message}", proxy.Name, ex.Message);
                        }
                    });

                    // Upload this batch immediately to GPU & release CPU vertex/index arrays!
                    var uploadTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Context?.EnqueueCommand(() =>
                    {
                        try
                        {
                            for (var bi = 0; bi < batchCount; bi++)
                            {
                                var item = preparedBatch[bi];
                                preparedBatch[bi] = default;
                                if (item.Data is not { } data) continue;

                                var meshActor = new MeshActor(item.Name, data, new Transform(item.Transform), sharedTerrainMat);
                                var b = meshActor.MeshComponent.Renderer.BoundingBox;
                                var wyMin = (b.Min.Z * item.Transform.Scale3D.Z + item.Transform.Translation.Z) * 0.01f;
                                var wyMax = (b.Max.Z * item.Transform.Scale3D.Z + item.Transform.Translation.Z) * 0.01f;
                                terrainMinY = MathF.Min(terrainMinY, MathF.Min(wyMin, wyMax));
                                terrainMaxY = MathF.Max(terrainMaxY, MathF.Max(wyMin, wyMax));
                                root.Children.Add(meshActor);
                                added++;
                                addedTris += meshActor.MeshComponent.Renderer.IndexCount / 3;
                            }
                            uploadTcs.TrySetResult();
                        }
                        catch (Exception ex)
                        {
                            uploadTcs.TrySetException(ex);
                        }
                    });
                    await uploadTcs.Task;
                    if (mipLevel <= 1)
                        CompactLohFast();
                }

                // Step 3: Attach terrain root + ocean water plane & trim working set in background
                var finishTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        var waterY = detectedWaterY ?? -0.50f;
                        var spawnedWaterBodies = 0;
                        var spawnedOceanMeshes = 0;
                        if (added > 0)
                        {
                            if (Scene is not null)
                                Scene.RenderSettings.WaterLevel = waterY;
                            TaskService.PostDispatcher(() => WaterLevel = waterY);

                            // Spawn EXACT UE5 cooked Ocean mesh (WaterInfoMesh_3 with all 19 islands + Pirate Cove exclusion cutouts!)
                            // IMPORTANT: Set Transform directly on MeshComponent (which inherits SpatialComponent) so WorldMatrix uses exact UE5 position/rotation/scale!
                            foreach (var (ocActor, ocTransform) in oceanBodies)
                            {
                                var ocMeshComp = FortnitePorting.Rendering.Renderers.WaterRenderer.TryCreateFromWaterBodyActor(ocActor, isOceanMesh: true, baseOceanY: waterY);
                                if (ocMeshComp is null) continue;
                                ocMeshComp.Transform = new Transform(ocTransform);
                                var oceanActor = new Actor(ocActor.Name);
                                oceanActor.Components.Add(ocMeshComp);
                                root.Children.Add(oceanActor);
                                spawnedOceanMeshes++;
                            }

                            if (spawnedOceanMeshes > 0)
                            {
                                // Seamless 360-degree outer horizon ring outside the cooked 2688m ocean box (zero corner gaps, zero island overlap!)
                                var horizonActor = new Actor("OceanHorizonRing");
                                horizonActor.Components.Add(FortnitePorting.Rendering.Renderers.WaterRenderer.CreateOuterOceanRing(1340f, 4800f, waterY));
                                root.Children.Add(horizonActor);
                            }
                            else
                            {
                                // Fallback to generic flat ocean plane ONLY for legacy maps without cooked UE5 WaterBodyOcean meshes!
                                var waterActor = new Actor("OceanWater");
                                waterActor.Components.Add(new FortnitePorting.Rendering.Renderers.WaterMeshComponent(-3200f, 3200f, -3200f, 3200f, waterY));
                                root.Children.Add(waterActor);
                            }

                            // Spawn elevated inland lakes, sloping rivers & pools at their EXACT UE5 cooked geometry, rotation & elevations!
                            foreach (var (wbActor, wbTransform) in waterBodies)
                            {
                                var wbMeshComp = FortnitePorting.Rendering.Renderers.WaterRenderer.TryCreateFromWaterBodyActor(wbActor, isOceanMesh: false, baseOceanY: waterY);
                                if (wbMeshComp is null) continue;
                                wbMeshComp.Transform = new Transform(wbTransform);
                                var localWaterActor = new Actor(wbActor.Name);
                                localWaterActor.Components.Add(wbMeshComp);
                                root.Children.Add(localWaterActor);
                                spawnedWaterBodies++;
                            }
                        }

                        _terrainRoot = root;
                        PreviewRoot?.Children.Add(root);
                        Log.Information("3D Viewer loaded terrain in {Ms}ms (Mip {Mip}, Grass={Grass}, Gravel={Gravel}, Sand={Sand}, Cliff={Cliff}, WaterNorm={WN}, WaterFoam={WF}, WaterY={WaterY:0.00}m, CookedOceanMeshes={OM}, LocalWaterBodies={WB}, TerrainY=[{MinY:0.0}..{MaxY:0.0}]m): {Tiles} tiles, {Tris} tris",
                            terrainSw.ElapsedMilliseconds, mipLevel,
                            realGrassAsset?.Name ?? "none", realGravelAsset?.Name ?? "none", realSandAsset?.Name ?? "none", realMudAsset?.Name ?? "none",
                            waterNormalAsset?.Name ?? "none", waterFoamAsset?.Name ?? "none",
                            waterY, spawnedOceanMeshes, spawnedWaterBodies, terrainMinY, terrainMaxY, added, addedTris);

                        finishTcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        finishTcs.TrySetException(ex);
                    }
                    finally
                    {
                        TaskService.PostDispatcher(() => IsLoadingTerrain = false);
                    }
                });
                await finishTcs.Task;

                // Free raw decoded heightmap/weightmap CPU planes immediately after GPU upload (saves ~1+ GB RAM!)
                CUE4Parse_Conversion.Dto.LandscapeMipCache.Clear();
                _ = Task.Run(TrimWorkingSet);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to load map terrain");
                TaskService.PostDispatcher(() =>
                {
                    IsLoadingTerrain = false;
                    _suppressTerrainToggle = true;
                    ShowTerrain = false;
                    _suppressTerrainToggle = false;
                });
            }
        });
    }

    private void SyncRenderSettingsToScene()
    {
        if (Scene is null || SelectedViewMode is null || SelectedBackground is null) return;

        var rs = Scene.RenderSettings;
        rs.ViewMode = SelectedViewMode.Mode;
        rs.UseTextures = UseTextures;
        rs.UseNormalMaps = UseNormalMaps;
        rs.EnableSubsurface = EnableSubsurface;
        rs.EnableRimLight = EnableRimLight;
        rs.RimLightStrength = RimLightStrength;
        rs.EnableSkyClouds = EnableSkyClouds;
        rs.CloudDensity = CloudDensity;
        rs.ObjectLodMode = SelectedObjectLodMode?.Mode ?? 0;
        rs.LodDistance = LodDistance;
        rs.TextureMipMode = SelectedTextureMipMode?.Mode ?? 0;
        rs.TargetFpsMode = SelectedTargetFps?.Mode ?? 1;
        rs.EnableAlphaMask = EnableAlphaMask;
        rs.EnableShadows = EnableShadows;
        rs.ShowGroundFoliage = ShowGroundFoliage;
        rs.GroundFoliageDistance = GroundFoliageDistance;
        rs.ShowWater = ShowWater;
        rs.EnableWaterSsr = EnableWaterSsr;
        rs.WaterLevel = WaterLevel;
        rs.EnableFog = EnableFog;
        rs.FogStrength = FogStrength;
        rs.IsWorldScene = _isWorldSceneActive;
        rs.FogDensity = _isWorldSceneActive ? 0.00035f * Math.Clamp(FogStrength, 0f, 3.5f) : 0.0f;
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
        rs.TerrainSandBrightness = TerrainSandBrightness;
        rs.TerrainSandSaturation = TerrainSandSaturation;
        rs.TerrainMudBrightness = TerrainMudBrightness;
        rs.TerrainCliffStrength = TerrainCliffStrength;
        rs.TerrainCherryWeight = TerrainCherryWeight;
        rs.TerrainCherryBrightness = TerrainCherryBrightness;
        rs.TerrainTealWeight = TerrainTealWeight;
        rs.EnableRvtTerrainBlend = EnableRvtTerrainBlend;
        rs.EnableCelShading = EnableCelShading;
        rs.FacialAnimations = FacialAnimations;
        rs.ShowGrid = ShowGrid;
        rs.BackfaceCulling = BackfaceCulling;
        rs.EnableFrustumCulling = EnableFrustumCulling;
        rs.EnableSmallObjectCulling = EnableSmallObjectCulling;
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

        if (Context is not null)
        {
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
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch { }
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

    public static void TrimWorkingSet()
    {
        // NOTE: NEVER call Win32 SetProcessWorkingSetSize(-1, -1)!
        // That Win32 API flushes live CUE4Parse memory to Windows pagefile.sys on SSD, causing GBs of disk writes
        // and massive hard page-fault stalls! Compacting .NET LOH genuinely frees dead memory via VirtualFree with 0 disk I/O.
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch { }
    }

    [RelayCommand]
    public void UnloadSceneAndFreeRam()
    {
        Context?.EnqueueCommand(() =>
        {
            ClearSceneAndReleaseMemory(clearCaches: true);
            TaskService.PostDispatcher(() =>
            {
                PrimaryObject = null;
                CurrentAnimation = null;
                HasPreviewContent = false;
                HasSkeletalMesh = false;
                HasAnimation = false;
                MeshCount = 0;
                TriangleCount = 0;
                CustomDisplayName = null;
                CustomTypeName = null;
                _suppressTerrainToggle = true;
                ShowTerrain = false;
                _suppressTerrainToggle = false;
            });
        });
    }

    private void ClearSceneAndReleaseMemory(bool clearCaches)
    {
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
        _terrainRoot = null;
        _characterSignatureMontage = null;

        if (clearCaches)
        {
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerBlueprintCaches();
            Scene.ActiveRvtTexture = null;
            Scene.ActiveWaterNormalTexture = null;
            Scene.ActiveWaterFoamTexture = null;
            Scene?.ShadowMap.Destroy();
            Scene?.ActorManager.GetSystem<MeshRenderSystem>()?.ReleaseMemory();
            FortnitePorting.Rendering.Renderers.StaticMeshRenderer.ResetFrameBindCache();
            FortnitePorting.Rendering.Renderers.MeshRenderer.InvalidateShaderFrameCache();
            ClearTerrainMetadataCache();
            StaticMeshGeometryCache.Clear();
            TextureCache.Clear();
            MaterialCache.Clear();
        }

        TrimWorkingSet();
    }

    private int _streamMeshCount;
    private long _streamTriCount;
    private UObject? _streamFirstPreviewObj;
    private MapInfo? _streamMapInfo;
    private System.Diagnostics.Stopwatch? _streamSw;

    public Task BeginStreamingWorldLoadAsync(int totalCells, MapInfo? mapInfo)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context?.EnqueueCommand(() =>
        {
            try
            {
                Context?.Pause();
                ClearSceneAndReleaseMemory(clearCaches: true);
                _hasDeferredMaterials = true;
                TextureCache.MaxTextureSize = 256;
                _streamMeshCount = 0;
                _streamTriCount = 0;
                _streamFirstPreviewObj = null;
                _streamMapInfo = mapInfo;
                _streamSw = System.Diagnostics.Stopwatch.StartNew();

                TaskService.PostDispatcher(() =>
                {
                    IsLoading = true;
                    IsLoadingWorld = true;
                    LoadCount = 0;
                    TotalCount = Math.Max(1, totalCells);
                    LoadName = "Streaming Map Cells (Low-RAM Mode)...";
                    LoadProgressDetail = $"0% • 0 / {totalCells} cells • 0:00";
                    _suppressUseTexturesHandler = true;
                    UseTextures = false;
                    _suppressUseTexturesHandler = false;
                });
                tcs.TrySetResult();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public Task AppendStreamingWorldChunkAsync(MeshExport[] chunkExports, int doneCells, int totalCells)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context?.EnqueueCommand(() =>
        {
            try
            {
                const int worldLodLevel = 1;
                var uniqueMeshes = new Dictionary<string, (UStaticMesh Mesh, int Lod)>(StringComparer.OrdinalIgnoreCase);
                void CollectUnique(ExportMesh em)
                {
                    if (!em.IsEmpty && em.SourceMesh is UStaticMesh sm && !ShouldSkipWorldMesh(em.Name, sm.Name))
                    {
                        var meshPath = sm.GetPathName();
                        if (!StaticMeshGeometryCache.Contains(meshPath, worldLodLevel))
                            uniqueMeshes.TryAdd(meshPath, (sm, worldLodLevel));
                    }
                    foreach (var ch in em.Children)
                        CollectUnique(ch);
                }
                foreach (var me in chunkExports)
                {
                    foreach (var em in ResolveEffectiveMeshes(me))
                        CollectUnique(em);
                }

                if (uniqueMeshes.Count > 1)
                {
                    var workers = Math.Clamp(Environment.ProcessorCount - 1, 2, 12);
                    Parallel.ForEach(uniqueMeshes.Values, new ParallelOptions { MaxDegreeOfParallelism = workers }, item =>
                    {
                        try { StaticMeshGeometryCache.GetOrCreate(item.Mesh, item.Lod); } catch { }
                    });
                }

                UObject? dummySkel = null;
                foreach (var meshExport in chunkExports)
                {
                    _streamFirstPreviewObj ??= meshExport.SourceAsset;
                    var swapMaterials = new Dictionary<string, UMaterialInterface>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ov in meshExport.OverrideMaterials)
                    {
                        if (ov.Material?.SourceMaterial is not null && !string.IsNullOrWhiteSpace(ov.MaterialNameToSwap))
                            swapMaterials[ov.MaterialNameToSwap] = ov.Material.SourceMaterial;
                    }

                    var exportRoot = new Actor(meshExport.Name);
                    exportRoot.Components.Add(new SpatialComponent("ExportRoot", new Transform { Position = Vector3.Zero }));
                    var maxExtentX = 0f;

                    foreach (var exportMesh in ResolveEffectiveMeshes(meshExport))
                    {
                        SpawnExportMesh(
                            exportMesh,
                            exportRoot,
                            swapMaterials,
                            null,
                            worldLodLevel,
                            skipMaterials: true,
                            isWorldScene: true,
                            ref _streamFirstPreviewObj,
                            ref dummySkel,
                            ref _streamMeshCount,
                            ref _streamTriCount,
                            ref maxExtentX);
                    }

                    // Release managed CUE4Parse references from this cell immediately so GC keeps RAM flat!
                    meshExport.Meshes.Clear();
                    meshExport.OverrideMaterials.Clear();
                    meshExport.SourceAsset = null;

                    PreviewRoot.Children.Add(exportRoot);
                }

                OpenTK.Graphics.OpenGL.GL.Flush();

                var pct = totalCells > 0 ? (int)(doneCells * 100L / totalCells) : 100;
                var elapsed = _streamSw?.Elapsed.ToString(@"m\:ss") ?? "0:00";
                var mc = _streamMeshCount;
                TaskService.PostDispatcher(() =>
                {
                    LoadCount = doneCells;
                    LoadName = $"Streaming Map Cells ({mc:N0} meshes)...";
                    LoadProgressDetail = $"{pct}% • {doneCells} / {totalCells} cells • {elapsed}";
                });

                tcs.TrySetResult();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public Task FinishStreamingWorldLoadAsync(int totalCells)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context?.EnqueueCommand(() =>
        {
            try
            {
                var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
                var (worldCenter, worldRadius) = meshSystem?.GetWorldBounds() ?? (Vector3.Zero, 1f);
                Log.Information("3D Viewer streamed {Cells} cells: center={Center}, radius={Radius:0.0}m, meshes={Meshes}, tris={Tris}",
                    totalCells, worldCenter, worldRadius, _streamMeshCount, _streamTriCount);
                Scene.ActiveCamera?.FrameBounds(worldCenter, worldRadius);

                var autoCameraSpeed = worldRadius > 25f ? Math.Clamp(worldRadius * 0.35f, 15f, 350f) : 5f;
                if (Scene.ActiveCamera is not null)
                    Scene.ActiveCamera.Speed = autoCameraSpeed;

                var capturedMeshCount = _streamMeshCount;
                var capturedTriCount = _streamTriCount;
                var capturedFirstObj = _streamFirstPreviewObj;
                var mapInfoForTerrain = _streamMapInfo ?? MapVM?.SelectedMap?.MapInfo;
                var ramNowMb = Environment.WorkingSet / (1024 * 1024);

                FortnitePorting.Exporting.Context.ExportContext.ClearViewerBlueprintCaches();
                Context?.Resume();
                _ = Task.Run(TrimWorkingSet);

                TaskService.PostDispatcher(() =>
                {
                    try
                    {
                        _isWorldSceneActive = true;
                        ShowGrid = false;
                        if (SelectedBackground.Label == "Studio Dark" && BackgroundPresets.Length > 1)
                            SelectedBackground = BackgroundPresets[1];
                        _currentMapInfo = mapInfoForTerrain;
                        HasMapTerrainSource = !string.IsNullOrWhiteSpace(mapInfoForTerrain?.MapPath);
                        _suppressTerrainToggle = true;
                        ShowTerrain = false;
                        _suppressTerrainToggle = false;
                        SyncRenderSettingsToScene();
                        _characterSignatureMontage = null;
                        CustomDisplayName = $"Map ({totalCells} cells)";
                        CustomTypeName = "World Partition Map";
                        PrimaryObject = capturedFirstObj;
                        HasPreviewContent = capturedMeshCount > 0;
                        CurrentAnimation = null;
                        MeshCount = capturedMeshCount;
                        TriangleCount = capturedTriCount;
                        SceneStatsText = $"{FormatStats(capturedMeshCount, capturedTriCount)} • {ramNowMb:N0} MB";
                        CameraSpeed = autoCameraSpeed;
                        RebuildLobbyPoses(null);
                        SyncFromPose(forceSectionRefresh: true);
                        IsLoadingWorld = false;
                        IsLoading = false;
                    }
                    finally
                    {
                        tcs.TrySetResult();
                    }
                });
            }
            catch (Exception ex)
            {
                Context?.Resume();
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public void LoadExports(IEnumerable<MeshExport> exports)
    {
        var exportList = exports.ToArray();
        Context?.EnqueueCommand(() =>
        {
            var isWorldScene = exportList.Length > 0 && exportList.All(e => e.Type is EExportType.World);
            var showWorldProgress = isWorldScene || exportList.Any(e => e.Meshes.Count > 25);
            var totalItems = exportList.Sum(e => Math.Max(1, e.Meshes.Count));
            var loadSw = System.Diagnostics.Stopwatch.StartNew();

            Context?.Pause();

            TaskService.PostDispatcher(() =>
            {
                IsLoading = true;
                IsLoadingWorld = showWorldProgress;
                LoadCount = 0;
                TotalCount = totalItems;
                LoadName = isWorldScene ? "Loading Map Geometry (No Textures)..." : "Loading 3D Model...";
                LoadProgressDetail = $"0% • 0 / {totalItems} • 0:00";
                if (isWorldScene)
                {
                    _suppressUseTexturesHandler = true;
                    UseTextures = false;
                    _suppressUseTexturesHandler = false;
                }
            });

            try
            {
                ClearSceneAndReleaseMemory(clearCaches: true);
                _hasDeferredMaterials = isWorldScene;
                TextureCache.MaxTextureSize = isWorldScene
                    ? (totalItems > 1000 ? 256 : 512)
                    : 1024;

                UObject? primarySkeletalObject = null;
                UObject? firstPreviewObject = null;
                UAnimationAsset? firstAnimation = null;

                var meshCount = 0;
                long triangleCount = 0;
                var placementOffset = Vector3.Zero;

                var currentItem = 0;
                var worldLodLevel = isWorldScene ? 1 : 0;
                // World scenes ALWAYS load geometry-first without decoding textures for max speed & min RAM!
                var skipMaterials = isWorldScene;

                // Pre-decode all unique static mesh LOD geometries in parallel across all CPU cores!
                if (isWorldScene && totalItems > 30)
                {
                    var uniqueMeshes = new Dictionary<string, (UStaticMesh Mesh, int Lod)>(StringComparer.OrdinalIgnoreCase);
                    void CollectUniqueMeshes(ExportMesh em)
                    {
                        if (!em.IsEmpty && em.SourceMesh is UStaticMesh sm && !ShouldSkipWorldMesh(em.Name, sm.Name))
                        {
                            var effLod = worldLodLevel >= 2 && IsTreeMesh(em.Name, sm.Name) ? 1 : worldLodLevel;
                            var k = $"{sm.GetPathName()}@LOD{effLod}";
                            uniqueMeshes.TryAdd(k, (sm, effLod));
                        }
                        foreach (var ch in em.Children)
                            CollectUniqueMeshes(ch);
                    }
                    foreach (var me in exportList)
                    {
                        foreach (var em in ResolveEffectiveMeshes(me))
                            CollectUniqueMeshes(em);
                    }

                    if (uniqueMeshes.Count > 1)
                    {
                        var workers = Math.Clamp(Environment.ProcessorCount - 1, 2, 12);
                        Parallel.ForEach(uniqueMeshes.Values, new ParallelOptions { MaxDegreeOfParallelism = workers }, item =>
                        {
                            try
                            {
                                StaticMeshGeometryCache.GetOrCreate(item.Mesh, item.Lod);
                            }
                            catch { }
                        });
                    }
                }

                foreach (var meshExport in exportList)
                {
                    firstPreviewObject ??= meshExport.SourceAsset;
                    var exportAnimation = meshExport.Animation?.SourceAnimation;
                    firstAnimation ??= exportAnimation;

                    var swapMaterials = new Dictionary<string, UMaterialInterface>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ov in meshExport.OverrideMaterials)
                    {
                        if (ov.Material?.SourceMaterial is not null && !string.IsNullOrWhiteSpace(ov.MaterialNameToSwap))
                            swapMaterials[ov.MaterialNameToSwap] = ov.Material.SourceMaterial;
                    }

                    var effectiveMeshes = ResolveEffectiveMeshes(meshExport);

                    var exportRoot = new Actor(meshExport.Name);
                    exportRoot.Components.Add(new SpatialComponent("ExportRoot", new Transform { Position = isWorldScene ? Vector3.Zero : placementOffset }));

                    var maxExtentX = 0f;
                    var isCharacterStyle = meshExport.Type is EExportType.Outfit or EExportType.Backpack
                        or EExportType.CharacterPart or EExportType.FallGuysOutfit or EExportType.SideKick
                        or EExportType.Kicks or EExportType.Pet;

                    foreach (var exportMesh in effectiveMeshes)
                    {
                        currentItem++;
                        if (showWorldProgress && (currentItem == 1 || currentItem % 25 == 0 || currentItem == totalItems))
                        {
                            var c = currentItem;
                            var n = exportMesh.Name;
                            var pct = totalItems > 0 ? (int)(c * 100L / totalItems) : 100;
                            var elapsed = loadSw.Elapsed.ToString(@"m\:ss");
                            TaskService.PostDispatcher(() =>
                            {
                                LoadCount = c;
                                LoadName = $"Loading Geometry: {n}";
                                LoadProgressDetail = $"{pct}% • {c} / {totalItems} • {elapsed}";
                            });
                        }

                        if (currentItem % 250 == 0)
                        {
                            OpenTK.Graphics.OpenGL.GL.Flush();
                        }

                        SpawnExportMesh(
                            exportMesh,
                            exportRoot,
                            swapMaterials,
                            isCharacterStyle ? exportAnimation : null,
                            worldLodLevel,
                            skipMaterials,
                            isWorldScene,
                            ref firstPreviewObject,
                            ref primarySkeletalObject,
                            ref meshCount,
                            ref triangleCount,
                            ref maxExtentX);
                    }

                    // Immediately release managed CUE4Parse references from this cell/export so GC can reclaim them
                    meshExport.Meshes.Clear();
                    meshExport.OverrideMaterials.Clear();
                    meshExport.SourceAsset = null;

                    PreviewRoot.Children.Add(exportRoot);

                    if (!isWorldScene && exportList.Length > 1)
                    {
                        placementOffset.X += MathF.Max(maxExtentX, 1.5f) + 1.0f;
                    }
                }

                var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
                var (worldCenter, worldRadius) = meshSystem?.GetWorldBounds() ?? (Vector3.Zero, 1f);
                Log.Information("3D Viewer framed bounds: center={Center}, radius={Radius:0.0}m, meshes={Meshes}, tris={Tris}",
                    worldCenter, worldRadius, meshCount, triangleCount);
                Scene.ActiveCamera?.FrameBounds(worldCenter, worldRadius);

                var autoCameraSpeed = worldRadius > 25f
                    ? Math.Clamp(worldRadius * 0.35f, 15f, 350f)
                    : 5f;
                if (Scene.ActiveCamera is not null)
                    Scene.ActiveCamera.Speed = autoCameraSpeed;

                var displayName = exportList.Length == 1
                    ? exportList[0].Name
                    : isWorldScene
                        ? $"Map ({exportList.Length} cells)"
                        : $"{exportList.Length} Exported Assets";
                var typeName = exportList.Length == 1
                    ? exportList[0].Type.Description
                    : isWorldScene
                        ? "World Partition Map"
                        : "Combined Scene";

                var primaryObject = primarySkeletalObject ?? firstPreviewObject;
                var hasPreviewContent = meshCount > 0 || firstPreviewObject is not null;
                var capturedMeshCount = meshCount;
                var capturedTriCount = triangleCount;
                var capturedSpeed = autoCameraSpeed;
                var mapInfoForTerrain = isWorldScene ? MapVM?.SelectedMap?.MapInfo : null;

                TaskService.PostDispatcher(() =>
                {
                    _isWorldSceneActive = isWorldScene;
                    if (isWorldScene)
                    {
                        ShowGrid = false; // Hide studio floor grid on World Maps so it never shows through underwater rocks!
                        if (SelectedBackground.Label == "Studio Dark" && BackgroundPresets.Length > 1)
                            SelectedBackground = BackgroundPresets[1]; // Auto-switch world maps to Fortnite Daylight Sky atmosphere!
                    }
                    _currentMapInfo = mapInfoForTerrain;
                    HasMapTerrainSource = !string.IsNullOrWhiteSpace(mapInfoForTerrain?.MapPath);
                    _suppressTerrainToggle = true;
                    ShowTerrain = false;
                    _suppressTerrainToggle = false;
                    SyncRenderSettingsToScene();
                    _characterSignatureMontage = firstAnimation as UAnimMontage;
                    CustomDisplayName = displayName;
                    CustomTypeName = typeName;
                    PrimaryObject = primaryObject;
                    HasPreviewContent = hasPreviewContent;
                    CurrentAnimation = firstAnimation;
                    MeshCount = capturedMeshCount;
                    TriangleCount = capturedTriCount;
                    SceneStatsText = FormatStats(capturedMeshCount, capturedTriCount);
                    CameraSpeed = capturedSpeed;
                    RebuildLobbyPoses(firstAnimation);
                    SyncFromPose(forceSectionRefresh: true);
                });

                // Reclaim temporary export DTOs in background AFTER the 3D scene is already rendered and interactive (zero 95-100% freeze!)
                _ = Task.Run(TrimWorkingSet);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "3D Viewer failed while loading exported scene");
            }
            finally
            {
                Context?.Resume();
                TaskService.PostDispatcher(() =>
                {
                    IsLoadingWorld = false;
                    IsLoading = false;
                });
            }
        });
    }

    private static List<ExportMesh> ResolveEffectiveMeshes(MeshExport meshExport)
    {
        var result = new List<ExportMesh>(meshExport.Meshes);
        if (meshExport.OverrideMeshes.Count == 0)
            return result;

        foreach (var overrideMesh in meshExport.OverrideMeshes)
        {
            if (overrideMesh is ExportPart overridePart)
            {
                var existingIndex = result.FindIndex(m => m is ExportPart p && p.Type == overridePart.Type);
                if (existingIndex >= 0)
                    result[existingIndex] = overridePart;
                else
                    result.Add(overridePart);
            }
            else
            {
                result.Add(overrideMesh);
            }
        }

        return result;
    }

    private static readonly string[] IgnoredWorldActorKeywords =
    [
        "BlockingVolume",
        "TriggerVolume",
        "KillZVolume",
        "PainCausingVolume",
        "NavMeshBoundsVolume",
        "PostProcessVolume",
        "RVTVolume",
        "WaterBodyExclusionVolume",
        "WaterDisplacementMask",
        "AnalyticNoiseFog",
        "ExponentialHeightFog",
        "FogSheet",
        "SkyAtmosphere",
        "SkySphere",
        "LevelBounds",
        "CullDistanceVolume",
        "LightmassImportanceVolume",
        "S_Chest_FX",
        "SmokeSheet",
        "SM_Motes_",
        "SimpleCollision",
        "JumpCollision",
        "Ambient_Cone",
        "Lightshaft",
        "LightShaft",
        "Geyser_FX",
        "WaterSpout",
        "Whirlpool",
        "Vortex_Mesh",
        "Updraft_Mesh",
        "S_Elevation_Ground"
    ];

    private static bool ShouldSkipWorldMesh(string? actorName, string? meshName)
    {
        foreach (var kw in IgnoredWorldActorKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] TreeMeshKeywords =
    [
        "Tree", "Pine", "Oak", "Birch", "Palm", "Cherry", "Maple", "Willow", "Spruce", "Cedar", "Bamboo", "Cypress",
        "Alder", "Banyan", "Bush", "Hedge", "Shrub"
    ];

    private static readonly string[] ShadowProxyMeshKeywords =
    [
        "ShadowProxy", "Shadow_Proxy", "ShadowVolume", "ShadowCaster", "ShadowOnly"
    ];

    private static bool IsShadowProxyMeshName(string? actorName, string? meshName)
    {
        foreach (var kw in ShadowProxyMeshKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] GroundFoliageKeywords =
    [
        "MeshGrass", "Grass", "Weed", "Flower", "Clover", "Fern", "Reed", "Cattail",
        "GroundCover", "MossPatch", "Dandelion", "Wildflower", "GrassBlade", "TallGrass"
    ];

    private static bool IsTreeMesh(string? actorName, string? meshName)
    {
        foreach (var kw in TreeMeshKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsGroundFoliageMesh(string? actorName, string? meshName)
    {
        if (IsTreeMesh(actorName, meshName)) return false;
        foreach (var kw in GroundFoliageKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void SpawnExportMesh(
        ExportMesh exportMesh,
        Actor parent,
        Dictionary<string, UMaterialInterface> swapMaterials,
        UAnimationAsset? animation,
        int lodLevel,
        bool skipMaterials,
        bool isWorldScene,
        ref UObject? firstPreviewObject,
        ref UObject? primarySkeletalObject,
        ref int meshCount,
        ref long triangleCount,
        ref float maxExtentX)
    {
        if (isWorldScene && ShouldSkipWorldMesh(exportMesh.Name, exportMesh.SourceMesh?.Name))
            return;
        var fTransform = new FTransform(exportMesh.Rotation, exportMesh.Location, exportMesh.Scale);
        var localTransform = new Transform(fTransform);

        var overrideMaterials = skipMaterials ? null : BuildSlotOverrides(exportMesh);
        var overrideMaterialPaths = skipMaterials ? BuildSlotOverridePaths(exportMesh) : null;
        var textureData = skipMaterials ? null : BuildTextureData(exportMesh);
        var deferredTextureDataPaths = skipMaterials ? BuildTextureDataPaths(exportMesh) : null;

        Actor nodeActor;

        if (!exportMesh.IsEmpty && exportMesh.SourceMesh is ALandscapeProxy landscapeProxy)
        {
            firstPreviewObject ??= landscapeProxy;
            try
            {
                var actor = new MeshActor(landscapeProxy, localTransform, mipLevel: 3)
                {
                    Name = exportMesh.Name
                };
                var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                meshCount++;
                triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                nodeActor = actor;
            }
            catch (Exception ex)
            {
                Log.Warning("3D Viewer skipped landscape {Name}: {Message}", landscapeProxy.Name, ex.Message);
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is UStaticMesh staticMesh)
        {
            firstPreviewObject ??= staticMesh;
            // Use LOD 1 for trees so Fortnite doesn't swap them to octahedral billboard impostors at LOD 2
            var effectiveLod = isWorldScene && lodLevel >= 2 && IsTreeMesh(exportMesh.Name, staticMesh.Name)
                ? 1
                : lodLevel;
            var isGroundFoliage = isWorldScene && IsGroundFoliageMesh(exportMesh.Name, staticMesh.Name);
            var isShadowProxy = IsShadowProxyMeshName(exportMesh.Name, staticMesh.Name);

            if (exportMesh.Instances.Count > 0)
            {
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("InstancedRoot", localTransform));
                foreach (var inst in exportMesh.Instances)
                {
                    try
                    {
                        var instTransform = new Transform(new FTransform(inst.Rotation, inst.Location, inst.Scale));
                        var instActor = new MeshActor(staticMesh, instTransform, textureData, overrideMaterials, swapMaterials, effectiveLod, skipMaterials, overrideMaterialPaths, deferredTextureDataPaths)
                        {
                            Name = exportMesh.Name
                        };
                        instActor.MeshComponent.Renderer.IsGroundFoliage = isGroundFoliage;
                        instActor.MeshComponent.Renderer.IsShadowProxyMesh = isShadowProxy;
                        nodeActor.Children.Add(instActor);
                        meshCount++;
                        triangleCount += instActor.MeshComponent.Renderer.IndexCount / 3;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning("3D Viewer skipped static mesh instance {Name}: {Message}", staticMesh.Name, ex.Message);
                    }
                }
            }
            else
            {
                try
                {
                    var actor = new MeshActor(staticMesh, localTransform, textureData, overrideMaterials, swapMaterials, effectiveLod, skipMaterials, overrideMaterialPaths, deferredTextureDataPaths)
                    {
                        Name = exportMesh.Name
                    };
                    actor.MeshComponent.Renderer.IsGroundFoliage = isGroundFoliage;
                    actor.MeshComponent.Renderer.IsShadowProxyMesh = isShadowProxy;
                    var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                    maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                    meshCount++;
                    triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                    nodeActor = actor;
                }
                catch (Exception ex)
                {
                    Log.Warning("3D Viewer skipped static mesh {Name}: {Message}", staticMesh.Name, ex.Message);
                    nodeActor = new Actor(exportMesh.Name);
                    nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
                }
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is USkeletalMesh skeletalMesh)
        {
            firstPreviewObject ??= skeletalMesh;
            primarySkeletalObject ??= skeletalMesh;
            try
            {
                var actor = new MeshActor(skeletalMesh, localTransform, null, overrideMaterials, swapMaterials)
                {
                    Name = exportMesh.Name
                };
                var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                meshCount++;
                triangleCount += actor.MeshComponent.Renderer.Indices.Length / 3;
                _skeletalActors.Add(actor);
                _primarySkeletalActor ??= actor;
                nodeActor = actor;

                if (animation is not null)
                {
                    try
                    {
                        actor.Play(animation);
                    }
                    catch (Exception animEx)
                    {
                        Log.Warning("3D Viewer could not apply animation to {Name}: {Message}", skeletalMesh.Name, animEx.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("3D Viewer skipped skeletal mesh {Name}: {Message}", skeletalMesh.Name, ex.Message);
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is UObject waterBodyObj
                 && (waterBodyObj.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)
                     || waterBodyObj.ExportType.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                     || waterBodyObj.ExportType.Contains("SwimmingPool", StringComparison.OrdinalIgnoreCase)))
        {
            nodeActor = new Actor(exportMesh.Name);
            if (FortnitePorting.Rendering.Renderers.WaterRenderer.TryCreateFromWaterBodyActor(waterBodyObj) is { } wbComp)
            {
                wbComp.Transform = localTransform;
                nodeActor.Components.Add(wbComp);
            }
            else
            {
                nodeActor.Components.Add(new SpatialComponent(exportMesh.Name, localTransform));
            }
        }
        else
        {
            nodeActor = new Actor(exportMesh.Name);
            nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
        }

        parent.Children.Add(nodeActor);

        exportMesh.SourceMesh = null;
        exportMesh.Materials.Clear();
        exportMesh.OverrideMaterials.Clear();
        exportMesh.TextureData.Clear();
        exportMesh.Instances.Clear();

        foreach (var child in exportMesh.Children)
        {
            SpawnExportMesh(
                child,
                nodeActor,
                swapMaterials,
                animation,
                lodLevel,
                skipMaterials,
                isWorldScene,
                ref firstPreviewObject,
                ref primarySkeletalObject,
                ref meshCount,
                ref triangleCount,
                ref maxExtentX);
        }
        exportMesh.Children.Clear();
    }

    private static Dictionary<int, string>? BuildSlotOverridePaths(ExportMesh exportMesh)
    {
        if (exportMesh.OverrideMaterials.Count == 0 && exportMesh.Materials.Count == 0)
            return null;

        Dictionary<int, string>? dict = null;
        foreach (var mat in exportMesh.Materials)
        {
            if (string.IsNullOrWhiteSpace(mat.Path)) continue;
            dict ??= new Dictionary<int, string>();
            dict[mat.Slot] = mat.Path;
        }
        foreach (var mat in exportMesh.OverrideMaterials)
        {
            if (string.IsNullOrWhiteSpace(mat.Path)) continue;
            dict ??= new Dictionary<int, string>();
            dict[mat.Slot] = mat.Path;
        }
        return dict;
    }

    private static Dictionary<int, UMaterialInterface>? BuildSlotOverrides(ExportMesh exportMesh)
    {
        if (exportMesh.OverrideMaterials.Count == 0 && exportMesh.Materials.Count == 0)
            return null;

        Dictionary<int, UMaterialInterface>? dict = null;

        foreach (var mat in exportMesh.Materials)
        {
            if (mat.SourceMaterial is null) continue;
            dict ??= new Dictionary<int, UMaterialInterface>();
            dict[mat.Slot] = mat.SourceMaterial;
        }

        foreach (var mat in exportMesh.OverrideMaterials)
        {
            if (mat.SourceMaterial is null) continue;
            dict ??= new Dictionary<int, UMaterialInterface>();
            dict[mat.Slot] = mat.SourceMaterial;
        }

        return dict;
    }

    private static List<(string Path, int Index)>? BuildTextureDataPaths(ExportMesh exportMesh)
    {
        if (exportMesh.TextureData.Count == 0)
            return null;

        List<(string Path, int Index)>? list = null;
        foreach (var td in exportMesh.TextureData)
        {
            if (string.IsNullOrWhiteSpace(td.Path)) continue;
            list ??= new List<(string Path, int Index)>(exportMesh.TextureData.Count);
            list.Add((td.Path, td.Index));
        }

        return list;
    }

    private static List<KeyValuePair<UBuildingTextureData, int>>? BuildTextureData(ExportMesh exportMesh)
    {
        if (exportMesh.TextureData.Count == 0)
            return null;

        var list = new List<KeyValuePair<UBuildingTextureData, int>>();
        foreach (var td in exportMesh.TextureData)
        {
            if (td.SourceTextureData is not null)
                list.Add(new KeyValuePair<UBuildingTextureData, int>(td.SourceTextureData, td.Index));
        }

        return list.Count > 0 ? list : null;
    }

    private static void DestroyActorTree(Actor actor)
    {
        foreach (var child in actor.Children)
            DestroyActorTree(child);

        foreach (var component in actor.Components)
        {
            if (component is MeshComponent meshComponent)
                meshComponent.Renderer.Destroy();
        }
    }

    private static string FormatStats(int meshes, long triangles)
    {
        var triStr = triangles switch
        {
            >= 1_000_000 => $"{triangles / 1_000_000.0:0.0}M tris",
            >= 1_000 => $"{triangles / 1_000.0:0.0}K tris",
            _ => $"{triangles} tris"
        };
        return $"{meshes} {(meshes == 1 ? "mesh" : "meshes")} • {triStr}";
    }

    public void LoadScene(IEnumerable<UObject> objects, UAnimationAsset? animation = null)
    {
        Context?.EnqueueCommand(() =>
        {
            IsLoading = true;

            ClearSceneAndReleaseMemory(clearCaches: true);

            UObject? primarySkeletalObject = null;
            UObject? firstPreviewObject = null;
            var placementOffset = Vector3.Zero;
            var meshCount = 0;
            long triangleCount = 0;

            foreach (var obj in objects)
            {
                switch (obj)
                {
                    case UStaticMesh staticMesh:
                    {
                        firstPreviewObject ??= staticMesh;
                        var actor = new MeshActor(staticMesh, new Transform { Position = placementOffset });
                        var boundingBoxSize = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                        placementOffset.X += boundingBoxSize.X * 0.01f + 1;
                        PreviewRoot.Children.Add(actor);
                        meshCount++;
                        triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                        break;
                    }
                    case USkeletalMesh skeletalMesh:
                    {
                        firstPreviewObject ??= skeletalMesh;
                        primarySkeletalObject ??= skeletalMesh;
                        var actor = new MeshActor(skeletalMesh, new Transform { Position = placementOffset },
                            animation);
                        var boundingBoxSize = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                        placementOffset.X += boundingBoxSize.X * 0.01f + 1;
                        PreviewRoot.Children.Add(actor);
                        _skeletalActors.Add(actor);
                        _primarySkeletalActor ??= actor;
                        meshCount++;
                        triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                        break;
                    }
                    case ULevel level:
                    {
                        firstPreviewObject ??= level;
                        IsLoadingWorld = true;
                        var worldActor = new WorldActor(level, progressHandler: progress =>
                        {
                            LoadCount = progress.Current;
                            TotalCount = progress.Total;
                            LoadName = progress.Name;
                        });
                        PreviewRoot.Children.Add(worldActor);
                        IsLoadingWorld = false;
                        break;
                    }
                }
            }

            var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
            var (worldCenter, worldRadius) = meshSystem?.GetWorldBounds() ?? (Vector3.Zero, 1f);
            Scene.ActiveCamera?.FrameBounds(worldCenter, worldRadius);

            IsLoading = false;

            var primaryObject = primarySkeletalObject ?? firstPreviewObject;
            var hasPreviewContent = firstPreviewObject is not null;
            var capturedMeshCount = meshCount;
            var capturedTriCount = triangleCount;

            TaskService.PostDispatcher(() =>
            {
                _isWorldSceneActive = false;
                _currentMapInfo = null;
                HasMapTerrainSource = false;
                SyncRenderSettingsToScene();
                _characterSignatureMontage = animation as UAnimMontage;
                CustomDisplayName = null;
                CustomTypeName = null;
                PrimaryObject = primaryObject;
                HasPreviewContent = hasPreviewContent;
                CurrentAnimation = animation;
                MeshCount = capturedMeshCount;
                TriangleCount = capturedTriCount;
                SceneStatsText = capturedMeshCount > 0 ? FormatStats(capturedMeshCount, capturedTriCount) : string.Empty;
                RebuildLobbyPoses(animation);
                SyncFromPose(forceSectionRefresh: true);
            });
        });
    }

    private void OnAnimationUiTick(object? sender, EventArgs e)
    {
        if (_isScrubbing) return;
        SyncFromPose();
    }

    private void SyncFromPose(bool forceSectionRefresh = false)
    {
        _syncingUi = true;
        try
        {
            var actor = _primarySkeletalActor;
            if (actor is null)
            {
                if (_animationUiTimer.IsEnabled)
                    _animationUiTimer.Stop();
                HasSkeletalMesh = false;
                HasAnimation = false;
                IsPlaying = false;
                Time = 0f;
                Duration = 1f;
                SelectedSection = null;
                if (Sections.Count > 0)
                    Sections = [];
                return;
            }

            HasSkeletalMesh = true;
            HasAnimation = actor.HasAnimation;
            IsPlaying = actor.IsPlaying;
            Time = actor.Time;
            Duration = Math.Max(actor.Duration, 0.001f);

            var shouldTick = actor.HasAnimation && actor.IsPlaying;
            if (shouldTick && !_animationUiTimer.IsEnabled)
                _animationUiTimer.Start();
            else if (!shouldTick && _animationUiTimer.IsEnabled)
                _animationUiTimer.Stop();

            RefreshSections(actor, forceSectionRefresh);
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void RefreshSections(MeshActor actor, bool force)
    {
        var sectionItems = actor.Sections.Select(CreateSectionItem).ToList();
        var namesChanged = force
                           || Sections.Count != sectionItems.Count
                           || !Sections.Select(s => s.Name).SequenceEqual(sectionItems.Select(s => s.Name));

        if (namesChanged)
        {
            SelectedSection = null;
            Sections = new ObservableCollection<AnimSectionItem>(sectionItems);
        }

        var sectionName = actor.CurrentSectionName;
        SelectedSection = Sections.FirstOrDefault(section =>
            string.Equals(section.Name, sectionName, StringComparison.OrdinalIgnoreCase));
    }

    private static AnimSectionItem CreateSectionItem(AnimMontageSection section)
    {
        var span = Math.Max(section.AnimEndTime - section.AnimStartTime, 0f);
        var rate = Math.Abs(section.PlayRate) < 1e-6f ? 1f : Math.Abs(section.PlayRate);
        var duration = span / rate;

        return new AnimSectionItem(section.Name, $"{duration:0.00}s");
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        var actor = _primarySkeletalActor;
        if (actor is null || !actor.HasAnimation) return;

        var shouldPause = actor.IsPlaying;
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (!skel.HasAnimation) continue;
                if (shouldPause) skel.Pause();
                else skel.Resume();
            }

            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    [RelayCommand]
    public void ClearAnimation()
    {
        if (_skeletalActors.Count == 0) return;

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                skel.Stop();

            TaskService.PostDispatcher(() =>
            {
                CurrentAnimation = null;
                SelectedSection = null;
                Sections = [];
                _syncingPosePicker = true;
                SelectedLobbyPose = LobbyPoses.FirstOrDefault();
                _syncingPosePicker = false;
                SyncFromPose(forceSectionRefresh: true);
            });
        });
    }

    private string? GetDefaultAnimationStartPath()
    {
        var path = CurrentAnimation?.Owner?.Name
                   ?? _characterSignatureMontage?.Owner?.Name
                   ?? _ueParse.MaleLobbyMontages.FirstOrDefault()?.Owner?.Name
                   ?? _ueParse.FemaleLobbyMontages.FirstOrDefault()?.Owner?.Name;

        if (!string.IsNullOrWhiteSpace(path))
            return path.TrimStart('/');

        return "FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/Animation/Game/MainPlayer/Menu/BR/Male_commando_Idle_01_M";
    }

    [RelayCommand]
    public async Task SelectAnimationAsync()
    {
        if (_primarySkeletalActor is null) return;

        var startPath = GetDefaultAnimationStartPath();
        if (await FilePickerWindow.OpenBrowserAsync("Select Animation", startPath) is not { Length: > 0 } paths)
            return;

        var animPath = Exporter.FixPath(paths[0]);
        var animation = await _ueParse.Provider.SafeLoadPackageObjectAsync<UAnimationAsset>(animPath);
        animation ??= await _ueParse.Provider.SafeLoadPackageObjectAsync(animPath) as UAnimationAsset;
        if (animation is null)
        {
            Info.Message("3D Viewer", "Selected file is not a valid animation asset.",
                severity: InfoBarSeverity.Warning);
            return;
        }

        ApplyAnimation(animation);
    }

    public void ApplyAnimation(UAnimationAsset animation)
    {
        if (_skeletalActors.Count == 0) return;

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                try
                {
                    skel.Play(animation);
                }
                catch (Exception ex)
                {
                    Log.Warning("Could not apply animation to {Name}: {Message}", skel.Name, ex.Message);
                }
            }

            TaskService.PostDispatcher(() =>
            {
                CurrentAnimation = animation;
                SyncFromPose(forceSectionRefresh: true);
            });
        });
    }

    public void JumpToSection(string? sectionName)
    {
        if (_syncingUi) return;

        if (_skeletalActors.Count == 0 || string.IsNullOrWhiteSpace(sectionName)) return;

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (skel.HasAnimation)
                    skel.JumpToSection(sectionName);
            }
            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    public void BeginScrub()
    {
        if (_isScrubbing) return;
        _isScrubbing = true;

        var actor = _primarySkeletalActor;
        if (actor is null || !actor.HasAnimation) return;

        _wasPlayingBeforeScrub = actor.IsPlaying;
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                if (skel.HasAnimation) skel.Pause();
            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    public void EndScrub()
    {
        if (!_isScrubbing) return;
        _isScrubbing = false;

        var shouldResume = _wasPlayingBeforeScrub;
        _wasPlayingBeforeScrub = false;

        if (_skeletalActors.Count == 0 || !shouldResume)
        {
            SyncFromPose();
            return;
        }

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                if (skel.HasAnimation) skel.Resume();
            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    public void ScrubTo(float time)
    {
        if (_syncingUi || !_isScrubbing) return;

        if (_skeletalActors.Count == 0) return;

        Time = time;
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                if (skel.HasAnimation) skel.Seek(time);
        });
    }
}
