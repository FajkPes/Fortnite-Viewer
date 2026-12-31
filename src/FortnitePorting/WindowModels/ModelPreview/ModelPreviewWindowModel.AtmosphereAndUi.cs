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

public partial class ModelPreviewWindowModel
{
    private void ApplyMonitorSnapshot(MemoryAndDiskSnapshot snap)
    {
        FortnitePorting.Rendering.Core.GpuProfiler.LastPrivateCommitMb = snap.PrivateCommitMb;
        FortnitePorting.Rendering.Core.GpuProfiler.LastSysRamTotalGb = snap.TotalSystemRamGb;
        FortnitePorting.Rendering.Core.GpuProfiler.LastSysRamUsedGb = Math.Max(0.0, snap.TotalSystemRamGb - snap.AvailableSystemRamGb);
        MemoryRamSummaryText = $"{snap.WorkingSetMb:N0} MB RAM  (Sys Free: {snap.AvailableSystemRamGb:0.0} / {snap.TotalSystemRamGb:0.0} GB)";
        MemoryCommitSummaryText = $"Commit: {snap.PrivateCommitMb:N0} MB  •  Sys Commit: {snap.SystemCommitUsedGb:0.0} / {snap.SystemCommitLimitGb:0.0} GB";
        DiskWriteSessionText = $"App Disk Written: {SystemStorageMonitor.FormatMegabytes(snap.ProcessDiskWriteMb)}  (Read: {SystemStorageMonitor.FormatMegabytes(snap.ProcessDiskReadMb)})";
        IsRamPressureWarning = snap.IsHighRamPressure;
        PagefileStatusText = snap.IsHighRamPressure
            ? $"WARNING: High RAM pressure — Windows may swap (~{snap.PagedOutEstimateMb:N0} MB) to pagefile.sys!"
            : (snap.PagedOutEstimateMb > 256
                ? $"Low swap pressure (~{snap.PagedOutEstimateMb:N0} MB paged)"
                : "Healthy — Zero pagefile swap pressure");
    }

    [RelayCommand]
    public Task RefreshStorageMonitorAsync() => RefreshStorageMonitorCoreAsync(force: true);

    private async Task RefreshStorageMonitorCoreAsync(bool force)
    {
        if (IsScanningStorage) return;
        var nowTick = Environment.TickCount64;
        if (!force && _lastStorageScanTick != 0 && nowTick - _lastStorageScanTick < 4000)
            return;
        _lastStorageScanTick = nowTick;

        TaskService.PostDispatcher(() => IsScanningStorage = true);
        try
        {
            var root = App.ApplicationDataFolder.FullName;
            var isStreamingWarning = AppSettings.Installation.CurrentProfile is
                { UseTextureStreaming: true } or { FortniteVersion: EFortniteVersion.LatestOnDemand };

            var snap = SystemStorageMonitor.CaptureSnapshot();
            var scan = await SystemStorageMonitor.ScanStorageAsync(root);
            TaskService.PostDispatcher(() =>
            {
                AppDataRootPath = root;
                IsTextureStreamingEnabledWarning = isStreamingWarning;
                ApplyMonitorSnapshot(snap);
                StorageTotalSizeText = SystemStorageMonitor.FormatBytes(scan.TotalBytes);
                ChunkCacheSizeText = SystemStorageMonitor.FormatBytes(scan.ChunkCacheBytes);
                StorageFolders = new ObservableCollection<CacheFolderInfo>(scan.Folders);
            });
        }
        catch (Exception ex)
        {
            Log.Warning("Storage scan failed: {Message}", ex.Message);
        }
        finally
        {
            TaskService.PostDispatcher(() => IsScanningStorage = false);
        }
    }

    [RelayCommand]
    public void OpenCacheFolder()
    {
        var cachePath = System.IO.Path.Combine(App.ApplicationDataFolder.FullName, ".cache");
        SystemStorageMonitor.OpenFolderInExplorer(cachePath);
    }

    [RelayCommand]
    public void OpenAppDataFolder()
    {
        SystemStorageMonitor.OpenFolderInExplorer(App.ApplicationDataFolder.FullName);
    }

    [RelayCommand]
    public void OpenSpecificFolder(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            SystemStorageMonitor.OpenFolderInExplorer(path);
    }

    [RelayCommand]
    public async Task ClearChunkCacheAsync()
    {
        try
        {
            CacheActionStatusText = "Clearing .cache...";
            var (deleted, freed) = await SystemStorageMonitor.ClearChunkCacheAsync(App.ApplicationDataFolder.FullName);
            CacheActionStatusText = deleted > 0
                ? $"Cleared {deleted:N0} files ({SystemStorageMonitor.FormatBytes(freed)} freed)"
                : "Chunk cache is already empty";
            await RefreshStorageMonitorCoreAsync(force: true);
        }
        catch (Exception ex)
        {
            CacheActionStatusText = $"Clear failed: {ex.Message}";
        }
    }


    [RelayCommand]
    public void SetTimeOfDayPreset(string presetName)
    {
        TimeOfDayPresetIndex = presetName switch
        {
            "MapDefault" => (int)ETimeOfDayPreset.MapDefault,
            "Dawn" => (int)ETimeOfDayPreset.Dawn,
            "Day" => (int)ETimeOfDayPreset.Day,
            "LateAfternoon" => (int)ETimeOfDayPreset.LateAfternoon,
            "Sunset" => (int)ETimeOfDayPreset.Sunset,
            "Dusk" => (int)ETimeOfDayPreset.Dusk,
            "Night" => (int)ETimeOfDayPreset.Night,
            _ => (int)ETimeOfDayPreset.Day
        };
    }

    [RelayCommand]
    public void ResetAtmosphere()
    {
        _suppressTimePresetSync = true;
        TimeOfDayPresetIndex = (int)ETimeOfDayPreset.Day;
        TimeOfDayHours = 12.50f;
        TimeOfDayLabel = "12:30";
        SunAzimuthDeg = 0.0f;
        AutoCycleTimeOfDay = false;
        TimeOfDayCycleSpeed = 0.65f;
        WeatherPresetIndex = (int)EWeatherPreset.PartlyCloudy;
        AtmosphereQualityIndex = (int)EAtmosphereQuality.Performance;
        CloudDensity = 1.80f;
        EnableSkyClouds = true;
        EnableFog = true;
        FogStrength = 1.80f;
        FogHeightMistScale = 1.00f;
        GroundMistStrength = 0.45f;
        FarHorizonHazeStrength = 1.00f;
        WallCloudMistStrength = 1.00f;
        FogStartDistOffset = 0.0f;
        FogMaxOpacity = 0.78f;
        FogColorPresetIndex = 0;
        EnableShadows = true;
        FarShadowDistance = 560f;
        ShadowPcfScale = 1.0f;
        ShadowBiasScale = 1.0f;
        ShadowLiftScale = 1.0f;
        EnableContactShadows = true;
        ContactShadowStrength = 0.28f;
        ContactShadowDistanceScale = 1.0f;
        _suppressTimePresetSync = false;
        SyncRenderSettingsToScene();
    }
    partial void OnShowGridChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnBackfaceCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableFrustumCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableSmallObjectCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnSmallObjectCullDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSmallObjectCullMaxRadiusChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableHlodSmallCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnHlodSmallCullDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnHlodSmallCullMaxRadiusChanged(float value) => SyncRenderSettingsToScene();
    partial void OnImpostorTreeCullDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableImpostorSmallCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnImpostorSmallCullDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnImpostorSmallCullMinPixelsChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableTerrainOcclusionCullingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnShowOceanWaterChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnShowInlandWaterBodiesChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnCullingAggressivenessChanged(int value) => SyncRenderSettingsToScene();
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
    partial void OnTerrainRoadBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainSandBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainMudBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainGrassSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainGravelSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainSandSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainMudSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCliffStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCliffBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCliffSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCherryWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCherryBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainCherrySaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainTealWeightChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainTealBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnTerrainTealSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableRvtTerrainBlendChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableCelShadingChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableWaterSsrChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnIncludeHlodsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnHlodSwitchDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableSmartFoliageOverdrawReductionChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnTerrainLodAggressivenessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnPauseWhenMinimizedChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnLimitBackgroundFpsChanged(bool value) => SyncRenderSettingsToScene();

    public void SetWindowLifecycleState(bool isMinimized, bool isFocused)
    {
        if (Scene is null) return;
        Scene.RenderSettings.IsWindowMinimized = isMinimized;
        Scene.RenderSettings.IsWindowFocused = isFocused;
    }
    partial void OnCameraNearClipChanged(float value) => SyncRenderSettingsToScene();
    partial void OnCameraFarClipChanged(float value) => SyncRenderSettingsToScene();
    partial void OnCameraFovChanged(float value) => SyncRenderSettingsToScene();
    partial void OnNormalBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnNormalContrastChanged(float value) => SyncRenderSettingsToScene();
    partial void OnNormalSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnCelBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnCelContrastChanged(float value) => SyncRenderSettingsToScene();
    partial void OnCelSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnablePostProcessChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnBloomStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnBloomThresholdChanged(float value) => SyncRenderSettingsToScene();
    partial void OnGlareStreaksStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnGodRaysStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnVignetteStrengthChanged(float value) => SyncRenderSettingsToScene();

    [RelayCommand]
    public void ResetColorAndPostProcess()
    {
        _suppressRenderSettingsSync = true;
        try
        {
            NormalBrightness = 1.0f;
            NormalContrast = 1.0f;
            NormalSaturation = 1.0f;
            CelBrightness = 1.0f;
            CelContrast = 1.0f;
            CelSaturation = 1.0f;
            EnablePostProcess = true;
            BloomStrength = 0.22f;
            BloomThreshold = 0.94f;
            GlareStreaksStrength = 0.14f;
            GodRaysStrength = 0.38f;
            VignetteStrength = 0.18f;
        }
        finally
        {
            _suppressRenderSettingsSync = false;
        }
        SyncRenderSettingsToScene();
    }
    partial void OnSelectedTextureMipModeChanged(TextureMipModeOption value) => SyncRenderSettingsToScene();
    partial void OnSelectedTextureResCapChanged(TextureResCapOption value)
    {
        if (value is null) return;
        TextureCache.MaxTextureSize = value.MaxSize > 0 ? value.MaxSize : ResolveAdaptiveTextureMaxSize(0);
    }

    private sealed class TerrainLayerPresetDto
    {
        public int TerrainShadingMode { get; set; }
        public float TerrainBlendSharpness { get; set; } = 0.40f;
        public float TerrainBrightness { get; set; } = RenderSettings.DefaultTerrainBrightness;
        public float TerrainSaturation { get; set; } = 1.0f;
        public float TerrainCliffStrength { get; set; } = 1.0f;
        public float TerrainCliffBrightness { get; set; } = 1.0f;
        public float TerrainCliffSaturation { get; set; } = 1.0f;
        public float TerrainGrassWeight { get; set; } = 1.0f;
        public float TerrainGrassBrightness { get; set; } = 1.0f;
        public float TerrainGrassSaturation { get; set; } = 1.0f;
        public float TerrainGravelWeight { get; set; } = 1.0f;
        public float TerrainGravelBrightness { get; set; } = RenderSettings.DefaultTerrainGravelBrightness;
        public float TerrainRoadBrightness { get; set; } = RenderSettings.DefaultTerrainRoadBrightness;
        public float TerrainGravelSaturation { get; set; } = 1.0f;
        public float TerrainSandWeight { get; set; } = 1.0f;
        public float TerrainSandBrightness { get; set; } = RenderSettings.DefaultTerrainSandBrightness;
        public float TerrainSandSaturation { get; set; } = 1.0f;
        public float TerrainMudWeight { get; set; } = 1.0f;
        public float TerrainMudBrightness { get; set; } = 1.0f;
        public float TerrainMudSaturation { get; set; } = 1.0f;
        public float TerrainCherryWeight { get; set; } = 1.0f;
        public float TerrainCherryBrightness { get; set; } = 1.0f;
        public float TerrainCherrySaturation { get; set; } = 1.0f;
        public float TerrainTealWeight { get; set; } = 1.0f;
        public float TerrainTealBrightness { get; set; } = 1.0f;
        public float TerrainTealSaturation { get; set; } = 1.0f;
        public float TerrainFoliageDensity { get; set; } = 1.5f;
        public float WaterLevelOffset { get; set; } = 0.0f;
        public float WaterHueShift { get; set; } = 0.0f;
        public float WaterSaturation { get; set; } = 1.0f;
        public float WaterBrightness { get; set; } = 1.0f;
        public float WaterClarity { get; set; } = 1.0f;
        public float WaterFoamStrength { get; set; } = 1.0f;
        public bool EnableRvtTerrainBlend { get; set; } = true;
    }


    private void UpdateLiveTelemetryUi(
        int fps,
        long renderedTris,
        long culledTris,
        long totalTris,
        int visMeshes,
        int totalMeshes,
        int drawCalls,
        double gpuMs,
        long ramMb,
        double diskWriteMb)
    {
        var tUi0 = (Scene?.RenderSettings.GpuStatsLevel ?? 0) > 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        var culledPct = totalTris > 0 ? (int)Math.Round(culledTris * 100.0 / totalTris) : 0;
        RenderedTrianglesText = $"{FormatTriCount(renderedTris)} / {FormatTriCount(totalTris)}";
        CulledTrianglesText = $"{FormatTriCount(culledTris)} ({culledPct}%)";
        VisibleMeshesText = $"{visMeshes:N0} / {totalMeshes:N0}";
        ObjectsOnScreenText = $"{visMeshes:N0}";
        DrawCallsText = drawCalls.ToString("N0");
        var low1Fps = Context?.LiveLow1PctFps ?? fps;
        var p99Ms = Context?.LiveP99FrameMs ?? 0.0;
        var maxMs = Context?.LiveMaxFrameMs ?? 0.0;
        Low1PctText = $"{(int)Math.Round(low1Fps)} FPS (p99 {p99Ms:0.0} / max {maxMs:0.0} ms)";

        var sysCpu = (int)Math.Round(_lastSysCpuPct);
        var procCpu = (int)Math.Round(_lastProcCpuPct);
        CpuUsageText = $"{sysCpu}% (App {procCpu}%)";

        var frameBudgetMs = fps > 0 ? (1000.0 / fps) : 16.67;
        var estGpuPct = _lastGpuPct >= 0.0
            ? _lastGpuPct
            : (gpuMs > 0.01 ? Math.Clamp(gpuMs / Math.Max(frameBudgetMs, 0.5) * 100.0, 0.0, 100.0) : 0.0);
        var gpuInt = (int)Math.Round(estGpuPct);
        GpuUsageText = gpuMs > 0.01 ? $"{gpuInt}% ({gpuMs:0.0} ms)" : $"{gpuInt}%";

        var meshSysPerf = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (meshSysPerf is not null)
        {
            var cullMs = meshSysPerf.LastCullMs;
            var batchMs = meshSysPerf.LastBatchMs;
            var drawMs = meshSysPerf.LastDrawMs;
            FrameTimingText = $"{cullMs:0.0} / {batchMs:0.0} / {drawMs:0.0} ms";

            // Log genuine render/CPU frame spikes (skip minimized/idle-throttled 15 FPS frames)
            var nowTick = Environment.TickCount64;
            var cpuDrawMs = cullMs + batchMs + drawMs;
            var isIdleThrottled = (Scene?.RenderSettings.IsWindowMinimized == true)
                || (Context?.WasJustResumed == true)
                || (Scene?.RenderSettings.IsWindowFocused == false && Scene?.RenderSettings.LimitBackgroundFps == true && fps <= 16)
                || (fps > 0 && fps <= 15 && cpuDrawMs < 5.0);
            if (!isIdleThrottled && (cpuDrawMs > 33.0 || (fps > 0 && fps < 20)) && nowTick - _lastPerfSpikeLogTick > 5000)
            {
                _lastPerfSpikeLogTick = nowTick;
                var frameMs = fps > 0 ? 1000.0 / fps : cpuDrawMs;
                var cmdMs = Context?.LastProcessCmdMs ?? 0.0;
                var fenceMs = Context?.LastFenceWaitMs ?? 0.0;
                var swapMs = Context?.LastSwapMs ?? 0.0;
                DebugSessionLogger.LogSnapshot("FrameSpike", (long)Math.Round(frameMs),
                    $"FPS={fps} | 1%={low1Fps:0} | p99={p99Ms:0.0}ms | max={maxMs:0.0}ms | DC={drawCalls} | Obj={visMeshes} | Frame={frameMs:0.0}ms | Cull={cullMs:0.0}ms | Batch={batchMs:0.0}ms | Draw={drawMs:0.0}ms | Cmd={cmdMs:0.0}ms | Fence={fenceMs:0.0}ms | Swap={swapMs:0.0}ms | TerZ={meshSysPerf.LastTerrainZMs:0.0}ms | TerC={meshSysPerf.LastTerrainColorMs:0.0}ms | Fol={meshSysPerf.LastFoliageMs:0.0}ms | Wat={meshSysPerf.LastWaterMs:0.0}ms | Tr={meshSysPerf.LastTransMs:0.0}ms | GC={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} | Tris={renderedTris}/{totalTris}");
            }
        }

        if (!IsLoadingTerrain)
        {
            var diskTag = diskWriteMb >= 0.05 ? $" • DiskW {SystemStorageMonitor.FormatMegabytes(diskWriteMb)}" : "";
            var triTag = totalTris > 0 ? $"Draw {FormatTriCount(renderedTris)} / {FormatTriCount(totalTris)} tris • Obj {visMeshes:N0} • DC {drawCalls} • " : "";
            var lowTag = low1Fps > 0.1 && low1Fps < fps * 0.92 ? $" (1% {(int)Math.Round(low1Fps)})" : "";
            SceneStatsText = $"{triTag}{fps} FPS{lowTag} • CPU {sysCpu}% (App {procCpu}%) • GPU {gpuInt}% • {ramMb:N0} MB{diskTag}";
        }
        if (tUi0 != 0L)
            FortnitePorting.Rendering.Core.GpuProfiler.LastUiApplyMs =
                (System.Diagnostics.Stopwatch.GetTimestamp() - tUi0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    private async void FlashInspectBadge(string text)
    {
        var ver = System.Threading.Interlocked.Increment(ref _inspectBadgeVersion);
        InspectStatusBadge = text;
        await Task.Delay(2000);
        if (ver == _inspectBadgeVersion)
            InspectStatusBadge = string.Empty;
    }

    [RelayCommand]
    public async Task CopyInspectRowAsync()
    {
        if (string.IsNullOrWhiteSpace(InspectedObjectText)) return;
        try
        {
            var top = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                ? d.Windows.FirstOrDefault(w => w.IsActive) ?? d.MainWindow
                : null;
            if (top?.Clipboard is null)
            {
                DebugSessionLogger.Log("INSPECT_ERR", "Clipboard unavailable for CopyInspectRow");
                FlashInspectBadge("No clipboard");
                return;
            }
            await top.Clipboard.SetTextAsync(InspectedObjectText);
            DebugSessionLogger.Log("INSPECT_ROW", InspectedObjectText);
            FlashInspectBadge("Copied!");
        }
        catch (Exception ex)
        {
            DebugSessionLogger.Log("INSPECT_ERR", $"CopyInspectRow failed: {ex.Message}");
            FlashInspectBadge("Copy failed");
        }
    }

    [RelayCommand]
    public async Task CopyInspectProbeAsync()
    {
        var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (meshSys is null) return;
        var idx = meshSys.SelectedInspectEntryIndex >= 0 ? meshSys.SelectedInspectEntryIndex : meshSys.HoveredInspectEntryIndex;
        var probe = meshSys.FormatInspectProbe(idx, Scene?.RenderSettings.UseTextures);
        DebugSessionLogger.Log("INSPECT_PROBE", "\n" + probe);
        try
        {
            var top = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                ? d.Windows.FirstOrDefault(w => w.IsActive) ?? d.MainWindow
                : null;
            if (top?.Clipboard is null)
            {
                DebugSessionLogger.Log("INSPECT_ERR", "Clipboard unavailable for CopyInspectProbe (saved to debug log)");
                FlashInspectBadge("Logged only");
                return;
            }
            await top.Clipboard.SetTextAsync(probe);
            FlashInspectBadge("Probe copied!");
        }
        catch (Exception ex)
        {
            DebugSessionLogger.Log("INSPECT_ERR", $"CopyInspectProbe failed: {ex.Message}");
            FlashInspectBadge("Logged (clip err)");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenObjects), nameof(RestoreHiddenLabel), nameof(HasModifiedObjects), nameof(ResetAllObjectsLabel))]
    private int _hiddenObjectCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModifiedObjects), nameof(ResetAllObjectsLabel))]
    private int _movedObjectCount;

    public bool HasHiddenObjects => HiddenObjectCount > 0;
    public bool HasModifiedObjects => HiddenObjectCount > 0 || MovedObjectCount > 0;
    public string RestoreHiddenLabel => HiddenObjectCount > 0 ? $"Restore ({HiddenObjectCount})" : "Restore";
    public string ResetAllObjectsLabel => (HiddenObjectCount + MovedObjectCount) > 0
        ? $"Reset Obj ({HiddenObjectCount + MovedObjectCount})"
        : "Reset Obj";

    [RelayCommand]
    public void ResetAllObjects()
    {
        var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (meshSys is null) return;
        var msg = meshSys.ResetAllObjects();
        HiddenObjectCount = meshSys.HiddenComponentCount;
        MovedObjectCount = meshSys.MovedObjectCount;
        InspectedObjectText = msg;
        HasInspectedObject = true;
        FlashInspectBadge("Reset!");
        DebugSessionLogger.Log("INSPECT_RESET_ALL", msg);
    }

    [RelayCommand]
    public void ToggleInspectHlod()
    {
        var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (meshSys is null) return;
        var idx = meshSys.SelectedInspectEntryIndex >= 0 ? meshSys.SelectedInspectEntryIndex : meshSys.HoveredInspectEntryIndex;
        var msg = meshSys.ToggleUnloadOrRevealHlod(idx);
        HiddenObjectCount = meshSys.HiddenComponentCount;
        InspectedObjectText = msg;
        HasInspectedObject = true;
        DebugSessionLogger.Log("INSPECT_HLOD", msg);
    }

    [RelayCommand]
    public void HideSelectedObject()
    {
        var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (meshSys is null) return;
        var idx = meshSys.SelectedInspectEntryIndex >= 0 ? meshSys.SelectedInspectEntryIndex : meshSys.HoveredInspectEntryIndex;
        var msg = meshSys.HideEntryObject(idx);
        HiddenObjectCount = meshSys.HiddenComponentCount;
        InspectedObjectText = msg;
        HasInspectedObject = true;
        FlashInspectBadge("Hidden!");
        DebugSessionLogger.Log("INSPECT_HIDE", msg);
    }

    [RelayCommand]
    public void RestoreHiddenObjects()
    {
        var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (meshSys is null) return;
        var msg = meshSys.RestoreAllHiddenObjects();
        HiddenObjectCount = meshSys.HiddenComponentCount;
        InspectedObjectText = msg;
        HasInspectedObject = true;
        FlashInspectBadge("Restored!");
        DebugSessionLogger.Log("INSPECT_RESTORE", msg);
    }

    private static string FormatTriCount(long tris) => tris switch
    {
        >= 1_000_000 => $"{tris / 1_000_000.0:0.00}M",
        >= 1_000 => $"{tris / 1_000.0:0.0}K",
        _ => tris.ToString("N0")
    };


    [RelayCommand]
    public void ToggleObjectInspect()
    {
        EnableObjectInspect = !EnableObjectInspect;
    }

}
