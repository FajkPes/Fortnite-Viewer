using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FortnitePorting.Models.Map;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.MapSnapshot;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.WindowModels;

public partial class ModelPreviewWindowModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTerrainAndWaterToggles), nameof(CanSaveMapSnapshot), nameof(CanSaveAnySnapshot))]
    private bool _isSnapshotSceneActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReturnToGameLobby))]
    private bool _isGameSessionActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReturnToGameLobby))]
    private bool _isGameInMatch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReturnToGameLobby))]
    private string? _gameSessionLobbyPath;

    [ObservableProperty] private string? _gameSessionMapPath;

    public bool ShowTerrainAndWaterToggles => HasMapTerrainSource || IsSnapshotSceneActive;
    public bool CanSaveMapSnapshot => HasMapTerrainSource || IsSnapshotSceneActive || _isWorldSceneActive;
    public bool CanSaveLobbySnapshot => IsLobbySceneActive && !_isWorldSceneActive;
    public bool CanSaveAnySnapshot => CanSaveLobbySnapshot || CanSaveFdatSnapshot || CanSaveMapSnapshot;
    public bool CanReturnToGameLobby => IsGameInMatch && !string.IsNullOrWhiteSpace(GameSessionLobbyPath);

    private void NotifySnapshotButtonsChanged()
    {
        OnPropertyChanged(nameof(CanSaveMapSnapshot));
        OnPropertyChanged(nameof(CanSaveLobbySnapshot));
        OnPropertyChanged(nameof(CanSaveFdatSnapshot));
        OnPropertyChanged(nameof(CanSaveAnySnapshot));
    }

    [RelayCommand]
    public async Task ChooseSnapshotFolderAsync()
    {
        try
        {
            var current = AppSettings.Application.MapSnapshotDefaultFolder;
            var picked = await App.BrowseFolderDialog(Directory.Exists(current) ? current : string.Empty);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                AppSettings.Application.MapSnapshotDefaultFolder = picked;
                AppSettings.Save();
                Info.Message("Map Snapshot Folder", $"Default .fpmap folder set to:\n{picked}");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FPMAP] Failed to choose default snapshot folder");
            Info.Message("Map Snapshot Folder", $"Could not select folder: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveMapSnapshotFullAsync() => await PromptAndSaveMapSnapshotAsync(includeTextures: true);

    [RelayCommand]
    public async Task SaveMapSnapshotGeometryOnlyAsync() => await PromptAndSaveMapSnapshotAsync(includeTextures: false);

    private async Task PromptAndSaveMapSnapshotAsync(bool includeTextures)
    {
        if (!CanSaveMapSnapshot || PreviewRoot is null || Context is null)
        {
            Info.Message("Save Map Snapshot", "Open a World Partition map first before saving a .fpmap snapshot.");
            return;
        }

        try
        {
            var win = WindowManager.FindOpen<ModelPreviewWindow>();
            if (win?.StorageProvider is null) return;

            var baseName = SanitizeSnapshotFileName(_currentMapInfo?.Name ?? CustomDisplayName ?? "CustomMap");
            var suffix = includeTextures ? "" : "_GeomOnly";
            var startFolder = AppSettings.Application.MapSnapshotDefaultFolder;
            IStorageFolder? suggestedFolder = null;
            if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
                suggestedFolder = await win.StorageProvider.TryGetFolderFromPathAsync(startFolder);

            var file = await win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = includeTextures ? "Save Standalone Map Snapshot (.fpmap)" : "Save Geometry-Only Map Snapshot (.fpmap)",
                SuggestedFileName = $"{baseName}{suffix}.fpmap",
                SuggestedStartLocation = suggestedFolder,
                DefaultExtension = "fpmap",
                FileTypeChoices =
                [
                    new FilePickerFileType("FortnitePorting Map Snapshot") { Patterns = ["*.fpmap"] }
                ]
            });

            var targetPath = file?.TryGetLocalPath() ?? file?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(targetPath)) return;

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                AppSettings.Application.MapSnapshotDefaultFolder = dir;
                AppSettings.Save();
            }

            var stats = await SaveMapSnapshotToPathAsync(targetPath, includeTextures);
            if (!AppSettings.Application.ImportedMapSnapshots.Contains(stats.OutputPath, StringComparer.OrdinalIgnoreCase))
            {
                AppSettings.Application.ImportedMapSnapshots.Add(stats.OutputPath);
                AppSettings.Save();
            }

            Info.Message("Snapshot Saved",
                $"Saved {Path.GetFileName(stats.OutputPath)} ({stats.FinalFileBytes / (1024.0 * 1024.0):0.0} MB) in {stats.ElapsedMs / 1000.0:0.0}s.\nYou can import it anytime in Maps without game files.");
        }
        catch (OperationCanceledException)
        {
            Info.Message("Snapshot Cancelled", "Map snapshot export was cancelled cleanly.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FPMAP] Failed to save snapshot");
            Info.Message("Snapshot Error", $"Failed to save .fpmap snapshot:\n{ex.Message}");
        }
    }

    public async Task<FpmapWriteStats> SaveMapSnapshotToPathAsync(
        string outputPath,
        bool includeTextures,
        CancellationToken ct = default)
    {
        if (Context is null || PreviewRoot is null)
            throw new InvalidOperationException("No active 3D Viewer scene to save.");

        var mapInfo = _currentMapInfo;
        var mapName = !string.IsNullOrWhiteSpace(mapInfo?.Name) ? mapInfo.Name : SanitizeSnapshotFileName(CustomDisplayName ?? "CustomMap");
        var displayName = string.IsNullOrWhiteSpace(CustomDisplayName) ? mapName : CustomDisplayName;

        // Read embedded minimap bytes from cached orthographic WebP or live MapBitmap (zero extra disk writes!)
        byte[]? minimapBytes = null;
        var minimapMime = "image/webp";
        var minimapW = 0;
        var minimapH = 0;
        try
        {
            var selectedMap = MapVM?.SelectedMap;
            var sameMap = selectedMap is not null
                          && ((!selectedMap.MapInfo.IsSnapshot
                               && !string.IsNullOrWhiteSpace(mapInfo?.MapPath)
                               && string.Equals(selectedMap.MapInfo.MapPath, mapInfo.MapPath, StringComparison.OrdinalIgnoreCase))
                              || (selectedMap.MapInfo.IsSnapshot
                                  && !string.IsNullOrWhiteSpace(mapInfo?.SnapshotPath)
                                  && string.Equals(selectedMap.MapInfo.SnapshotPath, mapInfo.SnapshotPath, StringComparison.OrdinalIgnoreCase)));
            if (sameMap && File.Exists(selectedMap!.CachedMinimapPath))
            {
                minimapBytes = await File.ReadAllBytesAsync(selectedMap.CachedMinimapPath, ct);
                minimapMime = "image/webp";
                using var skImg = SkiaSharp.SKImage.FromEncodedData(minimapBytes);
                if (skImg is not null)
                {
                    minimapW = skImg.Width;
                    minimapH = skImg.Height;
                }
            }
            else if (sameMap && selectedMap?.MapBitmap is { } bmp)
            {
                using var ms = new MemoryStream();
                bmp.Save(ms);
                minimapBytes = ms.ToArray();
                minimapMime = "image/png";
                minimapW = bmp.PixelSize.Width;
                minimapH = bmp.PixelSize.Height;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[FPMAP] Minimap capture skipped: {Msg}", ex.Message);
        }

        var texCap = TextureCache.MaxTextureSize;
        var gameVer = _ueParse.Provider?.Versions.Game.ToString() ?? "Unknown";
        var saveOptions = new FpmapSaveOptions(
            OutputPath: outputPath,
            MapName: mapName,
            DisplayName: displayName,
            SourceMapPath: mapInfo?.MapPath ?? string.Empty,
            GameVersion: gameVer,
            TextureMode: includeTextures ? $"Current ({texCap}px)" : "GeometryOnly",
            TextureCap: includeTextures ? texCap : 0,
            IncludeTextures: includeTextures,
            IncludeTerrain: _terrainRoot is not null,
            IncludeWater: true,
            MinimapScale: mapInfo?.Scale ?? 0.0146f,
            XOffset: mapInfo?.XOffset ?? 0,
            YOffset: mapInfo?.YOffset ?? 0,
            MinGridDistance: mapInfo?.MinGridDistance > 0 ? mapInfo.MinGridDistance : 12800,
            RotateGrid: mapInfo?.RotateGrid ?? false,
            BaseWaterLevel: _baseWaterLevel,
            MinimapBytes: minimapBytes,
            MinimapMime: minimapMime,
            MinimapWidth: minimapW,
            MinimapHeight: minimapH,
            CompressionLevel: 2);

        await TaskService.RunDispatcherAsync(() =>
        {
            IsLoading = true;
            IsLoadingWorld = true;
            LoadCount = 0;
            TotalCount = 100;
            LoadName = "Saving Map Snapshot (.fpmap)...";
            LoadProgressDetail = "Preparing scene data...";
        });

        Context.Pause();
        var tcs = new TaskCompletionSource<FpmapWriteStats>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                var excludes = new HashSet<Actor>(ReferenceEqualityComparer.Instance);
                if (_rvtFoliageRoot is not null) excludes.Add(_rvtFoliageRoot);
                if (_treeLeafScatterRoot is not null) excludes.Add(_treeLeafScatterRoot);

                var lastTick = 0L;
                var stats = FpmapSerializer.SaveScene(
                    PreviewRoot,
                    _terrainRoot,
                    excludes,
                    saveOptions,
                    (msg, cur, tot) =>
                    {
                        var now = Environment.TickCount64;
                        if (cur < tot && now - lastTick < 80) return;
                        lastTick = now;
                        TaskService.PostDispatcher(() =>
                        {
                            LoadName = msg;
                            LoadCount = cur;
                            TotalCount = tot;
                            LoadProgressDetail = $"{cur}%";
                        });
                    },
                    ct);
                tcs.TrySetResult(stats);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        try
        {
            var stats = await tcs.Task;
            _ = Task.Run(() => TrimWorkingSet(aggressive: true));
            return stats;
        }
        finally
        {
            Context.Resume();
            await TaskService.RunDispatcherAsync(() =>
            {
                IsLoadingWorld = false;
                IsLoading = false;
            });
        }
    }

    public async Task<FpmapWriteStats> SaveLobbySnapshotToPathAsync(
        string outputPath,
        CancellationToken ct = default)
    {
        if (Context is null || PreviewRoot is null)
            throw new InvalidOperationException("No active 3D Lobby scene to save.");

        var sceneName = !string.IsNullOrWhiteSpace(_activeLobbySceneName)
            ? _activeLobbySceneName
            : SanitizeSnapshotFileName(PrimaryObject?.Name ?? CustomDisplayName ?? "CustomLobby");

        var camPos = _initialCamPos ?? Scene.ActiveCamera?.Transform.Position ?? new Vector3(0f, 1.5f, 8f);
        var camFwd = _initialCamFwd ?? Scene.ActiveCamera?.Forward ?? new Vector3(0f, 0f, -1f);
        var lobbyMeta = new FpmapLobbyMetadata
        {
            LobbySceneName = sceneName,
            IsCustomLobbyEnv = _isCustomLobbyEnvActive,
            IsInfinityLobbyEnv = _isInfinityLobbyEnvActive,
            IsDesertLobbyEnv = _isDesert4300LobbyEnvActive,
            BackgroundLabel = SelectedBackground?.Label ?? "Midnight Blue",
            BackgroundColor = [SelectedBackground?.Color.X ?? 0.04f, SelectedBackground?.Color.Y ?? 0.08f, SelectedBackground?.Color.Z ?? 0.16f],
            LightIntensity = LightIntensity,
            TimeOfDayPresetIndex = TimeOfDayPresetIndex,
            TimeOfDayHours = TimeOfDayHours,
            CameraPosition = [camPos.X, camPos.Y, camPos.Z],
            CameraForward = [camFwd.X, camFwd.Y, camFwd.Z],
            CameraFov = _initialCamFov > 1f ? _initialCamFov : CameraFov,
            CameraNear = _initialCamNear > 0f ? _initialCamNear : 0.08f,
            CameraFar = _initialCamFar > 10f ? _initialCamFar : 5000f,
            LobbyLights = Scene.ActiveLobbyLights.Select(l => new FpmapLobbyLightDto
            {
                Position = [l.Position.X, l.Position.Y, l.Position.Z],
                Forward = [l.Forward.X, l.Forward.Y, l.Forward.Z],
                ColorLinear = [l.ColorLinear.X, l.ColorLinear.Y, l.ColorLinear.Z],
                Intensity = l.Intensity,
                RangeMeters = l.RangeMeters,
                CosOuterCone = l.CosOuterCone,
                CosInnerCone = l.CosInnerCone,
                FalloffExp = l.FalloffExp,
                IsSpot = l.IsSpot
            }).ToList()
        };

        var texCap = TextureCache.MaxTextureSize;
        var gameVer = _ueParse.Provider?.Versions.Game.ToString() ?? "Unknown";
        var saveOptions = new FpmapSaveOptions(
            OutputPath: outputPath,
            MapName: sceneName,
            DisplayName: sceneName,
            SourceMapPath: string.Empty,
            GameVersion: gameVer,
            TextureMode: $"Lobby ({texCap}px)",
            TextureCap: texCap,
            IncludeTextures: true,
            IncludeTerrain: false,
            IncludeWater: false,
            MinimapScale: 1f,
            XOffset: 0,
            YOffset: 0,
            MinGridDistance: 12800,
            RotateGrid: false,
            BaseWaterLevel: _baseWaterLevel,
            MinimapBytes: null,
            MinimapMime: string.Empty,
            MinimapWidth: 0,
            MinimapHeight: 0,
            CompressionLevel: 2,
            IsLobby: true,
            LobbyMeta: lobbyMeta);

        await TaskService.RunDispatcherAsync(() =>
        {
            IsLoading = true;
            IsLoadingWorld = true;
            LoadCount = 0;
            TotalCount = 100;
            LoadName = "Saving Lobby Snapshot (.flobby)...";
            LoadProgressDetail = "Collecting 3D lobby environment...";
        });

        Context.Pause();
        var tcs = new TaskCompletionSource<FpmapWriteStats>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                // Keep .flobby focused on the clean 3D lobby stage (exclude character & sidekick actors).
                var excludes = new HashSet<Actor>(ReferenceEqualityComparer.Instance);
                foreach (var sa in _skeletalActors) excludes.Add(sa);
                foreach (var ca in _companionSkeletalActors) excludes.Add(ca);
                void CollectCharRoots(Actor node)
                {
                    if (node.Name is "LobbyCharacterRoot" or "LobbyCompanionRoot")
                    {
                        excludes.Add(node);
                        return;
                    }
                    for (var i = 0; i < node.Children.Count; i++)
                        CollectCharRoots(node.Children[i]);
                }
                CollectCharRoots(PreviewRoot);

                var stats = FpmapSerializer.SaveScene(
                    PreviewRoot,
                    null,
                    excludes,
                    saveOptions,
                    (msg, cur, tot) => TaskService.PostDispatcher(() =>
                    {
                        LoadName = msg;
                        LoadCount = cur;
                        TotalCount = tot;
                        LoadProgressDetail = $"{cur}%";
                    }),
                    ct);
                tcs.TrySetResult(stats);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        try
        {
            var stats = await tcs.Task;
            _ = Task.Run(() => TrimWorkingSet(aggressive: true));
            return stats;
        }
        finally
        {
            Context.Resume();
            await TaskService.RunDispatcherAsync(() =>
            {
                IsLoadingWorld = false;
                IsLoading = false;
            });
        }
    }

    [RelayCommand]
    public async Task SaveLobbySnapshotAsync()
    {
        if (!CanSaveLobbySnapshot || PreviewRoot is null || Context is null)
        {
            Info.Message("Save Lobby Snapshot", "Open a 3D Lobby scene first before saving a .flobby snapshot.");
            return;
        }

        try
        {
            var win = WindowManager.FindOpen<ModelPreviewWindow>();
            if (win?.StorageProvider is null) return;

            var baseName = SanitizeSnapshotFileName(_activeLobbySceneName);
            var startFolder = AppSettings.Application.LobbySnapshotDefaultFolder;
            if (string.IsNullOrWhiteSpace(startFolder))
                startFolder = AppSettings.Application.MapSnapshotDefaultFolder;
            IStorageFolder? suggestedFolder = null;
            if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
                suggestedFolder = await win.StorageProvider.TryGetFolderFromPathAsync(startFolder);

            var file = await win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Standalone Lobby Snapshot (.flobby)",
                SuggestedFileName = $"{baseName}.flobby",
                SuggestedStartLocation = suggestedFolder,
                DefaultExtension = "flobby",
                FileTypeChoices =
                [
                    new FilePickerFileType("FortnitePorting Lobby Snapshot") { Patterns = ["*.flobby"] }
                ]
            });

            var targetPath = file?.TryGetLocalPath() ?? file?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(targetPath)) return;

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                AppSettings.Application.LobbySnapshotDefaultFolder = dir;
                AppSettings.Save();
            }

            var stats = await SaveLobbySnapshotToPathAsync(targetPath);
            if (!AppSettings.Application.ImportedLobbySnapshots.Contains(stats.OutputPath, StringComparer.OrdinalIgnoreCase))
            {
                AppSettings.Application.ImportedLobbySnapshots.Add(stats.OutputPath);
                AppSettings.Save();
            }

            Info.Message("Lobby Snapshot Saved",
                $"Saved {Path.GetFileName(stats.OutputPath)} ({stats.FinalFileBytes / (1024.0 * 1024.0):0.0} MB) in {stats.ElapsedMs / 1000.0:0.0}s.\nReady to open offline in Lobbies or Game tab.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FLOBBY] Failed to save lobby snapshot");
            Info.Message("Lobby Snapshot Error", $"Failed to save .flobby snapshot:\n{ex.Message}");
        }
    }

    public async Task<FpmapLoadResult> LoadFlobbySnapshotAsync(
        string filePath,
        bool enterGameMode = false,
        string? gameMapPath = null,
        string? fdatPath = null,
        CancellationToken ct = default)
    {
        if (Context is null)
            throw new InvalidOperationException("3D Viewer OpenGL context is not initialized.");

        await TaskService.RunDispatcherAsync(() =>
        {
            IsLoading = true;
            IsLoadingWorld = true;
            LoadCount = 0;
            TotalCount = 100;
            LoadName = $"Loading Lobby ({Path.GetFileName(filePath)})...";
            LoadProgressDetail = "Opening standalone .flobby snapshot...";
        });

        Context.Pause();
        var tcs = new TaskCompletionSource<FpmapLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                ClearSceneAndReleaseMemory(clearCaches: true);
                ClearActiveFdatSessionCaches();

                var res = FpmapSerializer.LoadScene(
                    new FpmapLoadOptions(filePath, SelectedCellIds: null, IncludeTerrain: false, IncludeWater: false, IncludeTextures: true, IncludeHlods: true),
                    (msg, cur, tot) => TaskService.PostDispatcher(() =>
                    {
                        LoadName = msg;
                        LoadCount = cur;
                        TotalCount = tot;
                        LoadProgressDetail = $"{cur}%";
                    }),
                    ct);

                foreach (var ca in res.WorldActors)
                    PreviewRoot.Children.Add(ca);

                Scene.ActorManager.GetSystem<MeshRenderSystem>()?.FlushPendingSort();

                var lm = res.LobbyMeta;
                var camPos = lm is { CameraPosition.Length: 3 }
                    ? new Vector3(lm.CameraPosition[0], lm.CameraPosition[1], lm.CameraPosition[2])
                    : res.WorldCenter + new Vector3(0f, 1.5f, 8f);
                var camFwd = lm is { CameraForward.Length: 3 }
                    ? Vector3.Normalize(new Vector3(lm.CameraForward[0], lm.CameraForward[1], lm.CameraForward[2]))
                    : -Vector3.UnitZ;
                var camFov = lm is { CameraFov: > 1f } ? lm.CameraFov : 14f;
                var camNear = lm is { CameraNear: > 0f } ? lm.CameraNear : 0.08f;
                var camFar = lm is { CameraFar: > 10f } ? lm.CameraFar : 5000f;

                if (Scene.ActiveCamera is { } cam)
                {
                    cam.NearPlane = camNear;
                    cam.FarPlane = camFar;
                    cam.FieldOfView = camFov;
                    cam.Transform.Position = camPos;
                    cam.Forward = camFwd;
                    cam.Speed = 5f;
                }
                _initialCamPos = camPos;
                _initialCamFwd = camFwd;
                _initialCamFov = camFov;
                _initialCamNear = camNear;
                _initialCamFar = camFar;

                var sceneName = lm?.LobbySceneName ?? res.Manifest.Name;
                var ramMb = Environment.WorkingSet / (1024 * 1024);

                TaskService.PostDispatcher(() =>
                {
                    _isWorldSceneActive = false;
                    _hasDeferredMaterials = false;
                    _isCustomLobbyEnvActive = lm?.IsCustomLobbyEnv ?? false;
                    _isInfinityLobbyEnvActive = lm?.IsInfinityLobbyEnv ?? false;
                    _isDesert4300LobbyEnvActive = lm?.IsDesertLobbyEnv ?? false;
                    _activeLobbySceneName = sceneName;
                    _currentMapInfo = null;
                    HasMapTerrainSource = false;
                    IsSnapshotSceneActive = false;

                    IsGameSessionActive = enterGameMode;
                    IsGameInMatch = false;
                    GameSessionLobbyPath = enterGameMode ? filePath : null;
                    GameSessionMapPath = enterGameMode ? gameMapPath : null;
                    GameSessionFdatPath = fdatPath;

                    IsLobbySceneActive = true;
                    ShowLobbyUi = true;
                    ActiveLobbyTab = "PLAY";
                    IsReadyQueued = false;
                    ShowGrid = false;

                    _suppressUseTexturesHandler = true;
                    UseTextures = true;
                    _suppressUseTexturesHandler = false;

                    if (lm is not null)
                    {
                        LightIntensity = Math.Clamp(lm.LightIntensity, 0.1f, 4f);
                        CameraFov = camFov;
                        _suppressTimePresetSync = true;
                        TimeOfDayPresetIndex = lm.TimeOfDayPresetIndex;
                        TimeOfDayHours = lm.TimeOfDayHours;
                        var hh = ((int)MathF.Floor(lm.TimeOfDayHours)) % 24;
                        var mm = (int)MathF.Round((lm.TimeOfDayHours - MathF.Floor(lm.TimeOfDayHours)) * 60f) % 60;
                        TimeOfDayLabel = $"{hh:00}:{mm:00}";
                        _suppressTimePresetSync = false;

                        var bgPreset = BackgroundPresets.FirstOrDefault(p => string.Equals(p.Label, lm.BackgroundLabel, StringComparison.OrdinalIgnoreCase));
                        if (bgPreset is not null)
                            SelectedBackground = bgPreset;
                        else if (BackgroundPresets.Length > 5)
                            SelectedBackground = BackgroundPresets[5];
                    }

                    CustomDisplayName = enterGameMode ? $"{sceneName} (Game Lobby)" : $"{sceneName} (Offline .flobby)";
                    CustomTypeName = "Offline Lobby Snapshot";
                    PrimaryObject = null;
                    HasPreviewContent = res.LoadedMeshes > 0;
                    CurrentAnimation = null;
                    MeshCount = res.LoadedMeshes;
                    TriangleCount = res.LoadedTriangles;
                    SceneStatsText = $"{FormatStats(res.LoadedMeshes, res.LoadedTriangles)} • {ramMb:N0} MB";

                    OnPropertyChanged(nameof(PlayButtonText));
                    OnPropertyChanged(nameof(PlayButtonSubtext));
                    NotifySnapshotButtonsChanged();
                    SyncRenderSettingsToScene();
                    SyncFromPose(forceSectionRefresh: true);
                });

                tcs.TrySetResult(res);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        try
        {
            var result = await tcs.Task;
            if (!string.IsNullOrWhiteSpace(fdatPath) && File.Exists(fdatPath))
            {
                SetActiveFdat(fdatPath);
                Context.Resume();
                await ApplyFdatLoadoutOnLobbyAsync();
            }
            else
            {
                // Never resurrect a stale .fdat from a previous session when none was explicitly requested!
                SetActiveFdat(null);
            }
            _ = Task.Run(() => TrimWorkingSet(aggressive: true));
            return result;
        }
        finally
        {
            Context.Resume();
            await TaskService.RunDispatcherAsync(() =>
            {
                IsLoadingWorld = false;
                IsLoading = false;
                if (ShowLobbyUi)
                {
                    EnsureLobbyUiReady();
                    WindowManager.FindOpen<ModelPreviewWindow>()?.EnsureLobbyOverlayVisible();
                }
            });
        }
    }

    public async Task EnterStandaloneGameLobbyShellAsync(string? fdatPath = null)
    {
        if (Context is null)
            throw new InvalidOperationException("3D Viewer OpenGL context is not initialized.");

        Context.Pause();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                ClearSceneAndReleaseMemory(clearCaches: true);
                ClearActiveFdatSessionCaches();
                if (Scene.ActiveCamera is { } cam)
                {
                    cam.NearPlane = 0.08f;
                    cam.FarPlane = 5000f;
                    cam.FieldOfView = 34f;
                    cam.Transform.Position = new Vector3(0f, 1.4f, 4.2f);
                    cam.LookAt(new Vector3(0f, 1.0f, 0f));
                    cam.Speed = 5f;
                }
                _initialCamPos = new Vector3(0f, 1.4f, 4.2f);
                _initialCamFwd = Vector3.Normalize(new Vector3(0f, -0.4f, -4.2f));
                _initialCamFov = 34f;
                _initialCamNear = 0.08f;
                _initialCamFar = 5000f;

                TaskService.PostDispatcher(() =>
                {
                    _isWorldSceneActive = false;
                    _hasDeferredMaterials = false;
                    _isCustomLobbyEnvActive = false;
                    _isInfinityLobbyEnvActive = false;
                    _isDesert4300LobbyEnvActive = false;
                    _activeLobbySceneName = "Offline Lobby Shell";
                    _currentMapInfo = null;
                    HasMapTerrainSource = false;
                    IsSnapshotSceneActive = false;
                    IsGameSessionActive = true;
                    IsGameInMatch = false;
                    GameSessionLobbyPath = null;
                    GameSessionMapPath = null;
                    GameSessionFdatPath = fdatPath;
                    IsLobbySceneActive = true;
                    ShowLobbyUi = true;
                    ActiveLobbyTab = "PLAY";
                    IsReadyQueued = false;
                    ShowGrid = false;
                    CustomDisplayName = "Game Lobby (No .flobby Imported)";
                    CustomTypeName = "Offline Shell — Import .flobby/.fpmap/.fdat in Game Tab";
                    PrimaryObject = null;
                    HasPreviewContent = false;
                    CurrentAnimation = null;
                    MeshCount = 0;
                    TriangleCount = 0;
                    SceneStatsText = string.Empty;
                    if (BackgroundPresets.Length > 5) SelectedBackground = BackgroundPresets[5];
                    OnPropertyChanged(nameof(PlayButtonText));
                    OnPropertyChanged(nameof(PlayButtonSubtext));
                    NotifySnapshotButtonsChanged();
                    SyncRenderSettingsToScene();
                    SyncFromPose(forceSectionRefresh: true);
                });
                tcs.TrySetResult();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        try
        {
            await tcs.Task;
            if (!string.IsNullOrWhiteSpace(fdatPath) && File.Exists(fdatPath))
            {
                SetActiveFdat(fdatPath);
                Context.Resume();
                await ApplyFdatLoadoutOnLobbyAsync();
            }
            else
            {
                SetActiveFdat(null);
            }
        }
        finally
        {
            Context.Resume();
            await TaskService.RunDispatcherAsync(() =>
            {
                if (ShowLobbyUi)
                {
                    EnsureLobbyUiReady();
                    WindowManager.FindOpen<ModelPreviewWindow>()?.EnsureLobbyOverlayVisible();
                }
            });
        }
    }

    public async Task LaunchMatchFromLobbyAsync()
    {
        var mapPath = GameSessionMapPath;
        if (string.IsNullOrWhiteSpace(mapPath) || !File.Exists(mapPath))
        {
            if (_ueParse.Provider is not null && MapVM is { Maps.Count: > 0 } mvm)
            {
                var liveMap = mvm.Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot && m.MapInfo.Name.Contains("Terrain", StringComparison.OrdinalIgnoreCase))
                              ?? mvm.Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot);
                if (liveMap is not null)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        ShowLobbyUi = false;
                        IsLobbySceneActive = false;
                        IsReadyQueued = false;
                        IsGameInMatch = true;
                        OnPropertyChanged(nameof(CanReturnToGameLobby));
                        mvm.SelectedMap = liveMap;
                    });
                    ShowToast($"Loading live map '{liveMap.MapInfo.Name}'...");
                    return;
                }
            }
            ShowToast("Import a .fpmap snapshot in the Game tab (or mount Fortnite) to launch a map.");
            return;
        }

        await TaskService.RunDispatcherAsync(() =>
        {
            ShowLobbyUi = false;
            IsLobbySceneActive = false;
            IsReadyQueued = false;
            IsLoading = true;
            IsLoadingWorld = true;
            LoadCount = 0;
            TotalCount = 100;
            LoadName = $"Loading Match — {SelectedGameMode}...";
            LoadProgressDetail = "Loading terrain & map snapshot...";
        });

        // Give Avalonia a frame to paint the loading screen cleanly before GPU upload starts.
        await Task.Delay(120);

        try
        {
            await LoadFpmapSnapshotAsync(
                mapPath,
                selectedCellIds: null,
                includeTerrain: true,
                includeWater: true,
                includeTextures: true,
                includeHlods: true,
                keepGameSession: true);

            await TaskService.RunDispatcherAsync(() =>
            {
                IsGameSessionActive = true;
                IsGameInMatch = true;
                ShowLobbyUi = false;
                IsLobbySceneActive = false;
                OnPropertyChanged(nameof(CanReturnToGameLobby));
                OnPropertyChanged(nameof(CanSaveLobbySnapshot));
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GAME] Failed to launch match from lobby");
            Info.Message("Launch Match Failed", $"Could not load map snapshot:\n{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ReturnToGameLobbyAsync()
    {
        if (string.IsNullOrWhiteSpace(GameSessionLobbyPath) || !File.Exists(GameSessionLobbyPath))
        {
            Info.Message("Lobby Snapshot Missing", "The .flobby file for this session could not be found.");
            return;
        }
        await LoadFlobbySnapshotAsync(GameSessionLobbyPath, enterGameMode: true, gameMapPath: GameSessionMapPath, fdatPath: GameSessionFdatPath ?? ActiveFdatPath);
    }

    public async Task<FpmapLoadResult> LoadFpmapSnapshotAsync(
        string filePath,
        HashSet<int>? selectedCellIds = null,
        bool includeTerrain = true,
        bool includeWater = true,
        bool includeTextures = true,
        bool includeHlods = true,
        bool keepGameSession = false,
        CancellationToken ct = default)
    {
        if (Context is null)
            throw new InvalidOperationException("3D Viewer OpenGL context is not initialized.");

        if (!keepGameSession)
            SetActiveFdat(null);

        await TaskService.RunDispatcherAsync(() =>
        {
            IsLoading = true;
            IsLoadingWorld = true;
            LoadCount = 0;
            TotalCount = 100;
            LoadName = $"Loading {Path.GetFileName(filePath)}...";
            LoadProgressDetail = "Opening standalone .fpmap snapshot...";
        });

        Context.Pause();
        var tcs = new TaskCompletionSource<FpmapLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                Scene.DebugLights.Clear();
                Scene.DebugCameras.Clear();
                Scene.ActiveGrassOcclusionGrid = null;
                Scene.ActiveDebugBodyColliders.Clear();
                Scene.GrassInteractionStats = default;
                ClearSceneAndReleaseMemory(clearCaches: true);

                var lastTick = 0L;
                var loadOpts = new FpmapLoadOptions(
                    InputPath: filePath,
                    SelectedCellIds: selectedCellIds,
                    IncludeTerrain: includeTerrain,
                    IncludeWater: includeWater,
                    IncludeTextures: includeTextures,
                    IncludeHlods: includeHlods);

                var res = FpmapSerializer.LoadScene(
                    loadOpts,
                    (msg, cur, tot) =>
                    {
                        var now = Environment.TickCount64;
                        if (cur < tot && now - lastTick < 80) return;
                        lastTick = now;
                        TaskService.PostDispatcher(() =>
                        {
                            LoadName = msg;
                            LoadCount = cur;
                            TotalCount = tot;
                            LoadProgressDetail = $"{cur}%";
                        });
                    },
                    ct);

                // Attach terrain + water subtree
                if (res.TerrainActors.Count > 0)
                {
                    var tRoot = new Actor("FpmapTerrainRoot");
                    foreach (var ta in res.TerrainActors)
                        tRoot.Children.Add(ta);
                    PreviewRoot.Children.Add(tRoot);
                    _terrainRoot = tRoot;
                    if (res.LoadedTerrainTiles > 0 && Scene.ActiveBiomeMaskBounds.Z > 0f)
                        Scene.BakeRvtFromTerrain(tRoot, Scene.ActiveBiomeMaskBounds);
                }

                // Attach all streamed cell actors
                foreach (var ca in res.WorldActors)
                    PreviewRoot.Children.Add(ca);

                _baseWaterLevel = res.Manifest.BaseWaterLevel;

                var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
                meshSystem?.FlushPendingSort();

                var autoSpeed = res.WorldRadius > 25f ? Math.Clamp(res.WorldRadius * 0.35f, 15f, 350f) : 5f;
                if (Scene.ActiveCamera is { } cam)
                {
                    cam.FieldOfView = 70f;
                    cam.NearPlane = 0.25f;
                    cam.FarPlane = 15000f;
                    cam.UseOrthographic = false;
                    cam.OrthoUpOverride = null;
                    if (res.LoadedTerrainTiles > 0 || res.WorldRadius > 150f)
                    {
                        // Spawn cleanly INSIDE/ABOVE the playable island overlooking its center (never outside MegaWall!)
                        var r = Math.Clamp(res.WorldRadius, 120f, 1100f);
                        var target = new Vector3(res.WorldCenter.X, res.WorldCenter.Y + 25f, res.WorldCenter.Z);
                        cam.Transform.Position = new Vector3(
                            res.WorldCenter.X + r * 0.35f,
                            res.WorldCenter.Y + Math.Clamp(r * 0.28f, 130f, 380f),
                            res.WorldCenter.Z + r * 0.35f);
                        cam.LookAt(target);
                        _initialCamPos = cam.Transform.Position;
                        _initialCamFwd = cam.Forward;
                        _initialCamFov = 70f;
                        _initialCamNear = 0.25f;
                        _initialCamFar = 15000f;
                    }
                    else
                    {
                        cam.FrameBounds(res.WorldCenter, res.WorldRadius);
                        _initialCamPos = cam.Transform.Position;
                        _initialCamFwd = cam.Forward;
                        _initialCamFov = 70f;
                        _initialCamNear = cam.NearPlane;
                        _initialCamFar = cam.FarPlane;
                    }
                    cam.Speed = autoSpeed;
                }

                var snapMapInfo = new MapInfo(
                    name: res.Manifest.Name,
                    mapPath: res.Manifest.SourceMapPath,
                    scale: res.Manifest.MinimapScale,
                    xOffset: res.Manifest.XOffset,
                    yOffset: res.Manifest.YOffset,
                    minGridDistance: res.Manifest.MinGridDistance > 0 ? res.Manifest.MinGridDistance : 12800,
                    rotateGrid: res.Manifest.RotateGrid)
                {
                    IsSnapshot = true,
                    SnapshotPath = filePath
                };

                var ramMb = Environment.WorkingSet / (1024 * 1024);
                var texOn = includeTextures && res.LoadedTextures > 0;
                var hasTer = res.LoadedTerrainTiles > 0;
                var hasWat = res.LoadedWaterBodies > 0;

                TaskService.PostDispatcher(() =>
                {
                    _isWorldSceneActive = true;
                    _isCustomLobbyEnvActive = false;
                    _isInfinityLobbyEnvActive = false;
                    _isDesert4300LobbyEnvActive = false;
                    IsLobbySceneActive = false;
                    ShowLobbyUi = false;
                    ShowGrid = false;
                    IsEmotePlaying = false;
                    if (!keepGameSession)
                    {
                        IsGameSessionActive = false;
                        IsGameInMatch = false;
                        GameSessionLobbyPath = null;
                        GameSessionMapPath = null;
                        GameSessionFdatPath = null;
                    }
                    _hasDeferredMaterials = false;
                    _currentMapInfo = snapMapInfo;
                    HasMapTerrainSource = false;
                    IsSnapshotSceneActive = true;
                    NotifySnapshotButtonsChanged();

                    _suppressUseTexturesHandler = true;
                    UseTextures = texOn;
                    _suppressUseTexturesHandler = false;

                    _suppressTerrainToggle = true;
                    ShowTerrain = hasTer;
                    _suppressTerrainToggle = false;
                    ShowWater = hasWat;
                    ShowInlandWaterBodies = true;
                    ShowOceanWater = true;

                    CameraFov = 70f;
                    CameraNearClip = 0.25f;
                    CameraFarClip = 15000f;
                    LightIntensity = 1.0f;
                    Scene.ActiveLutStrength = 0f;
                    _suppressTimePresetSync = true;
                    TimeOfDayPresetIndex = (int)ETimeOfDayPreset.Day;
                    TimeOfDayHours = 12.50f;
                    TimeOfDayLabel = "12:30";
                    _suppressTimePresetSync = false;

                    if (SelectedBackground.Label is "Studio Dark" or "Midnight Blue" && BackgroundPresets.Length > 1)
                        SelectedBackground = BackgroundPresets[1];

                    CustomDisplayName = $"{res.Manifest.Name} (Offline .fpmap)";
                    CustomTypeName = $"Snapshot • {res.LoadedCells}/{res.Manifest.TotalCells} cells";
                    PrimaryObject = null;
                    HasPreviewContent = res.LoadedMeshes > 0 || hasTer;
                    CurrentAnimation = null;
                    MeshCount = res.LoadedMeshes;
                    TriangleCount = res.LoadedTriangles;
                    SceneStatsText = $"{FormatStats(res.LoadedMeshes, res.LoadedTriangles)} • {ramMb:N0} MB";
                    CameraSpeed = autoSpeed;

                    SyncRenderSettingsToScene();
                    SyncFromPose(forceSectionRefresh: true);
                });

                tcs.TrySetResult(res);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        try
        {
            var result = await tcs.Task;
            _ = Task.Run(() =>
            {
                TrimWorkingSet(aggressive: true);
                _ = RefreshStorageMonitorAsync();
            });
            return result;
        }
        finally
        {
            Context.Resume();
            await TaskService.RunDispatcherAsync(() =>
            {
                IsLoadingWorld = false;
                IsLoading = false;
            });
        }
    }

    private static string SanitizeSnapshotFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "CustomMap" : clean;
    }
}
