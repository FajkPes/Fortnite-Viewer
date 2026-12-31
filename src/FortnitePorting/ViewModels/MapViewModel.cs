using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.UE4.IO;
using CUE4Parse.Utils;
using FortnitePorting.CUE4Parse.Models.Fortnite;
using FortnitePorting.CUE4Parse.Models.Fortnite.GameFeature;
using FortnitePorting.Framework;
using FortnitePorting.Models.Information;
using FortnitePorting.Models.Map;
using FortnitePorting.Models.Supabase.Tables;
using FortnitePorting.Services;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.Views;
using Mapster;
using Serilog;

namespace FortnitePorting.ViewModels;

public partial class MapViewModel(
    SettingsService settings,
    SupabaseService supabase,
    APIService api,
    CUE4ParseService ueParse,
    InfoService info,
    NavigationService navigation,
    DiscordService discord,
    AppService app) : ViewModelBase, IResettable
{
    [ObservableProperty] private SupabaseService _supaBase = supabase;

    private readonly SettingsService _settings = settings;
    private readonly APIService _api = api;
    private readonly CUE4ParseService _ueParse = ueParse;
    private readonly InfoService _info = info;
    private readonly NavigationService _navigation = navigation;
    private readonly DiscordService _discord = discord;
    private readonly AppService _app = app;
    
    [ObservableProperty] private ObservableCollection<WorldPartitionMap> _maps = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedMapSnapshot))]
    private WorldPartitionMap _selectedMap;
    public bool IsSelectedMapSnapshot => SelectedMap?.MapInfo?.IsSnapshot == true;
    [ObservableProperty] private EExportLocation _exportLocation = EExportLocation.Blender;

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private string? _currentlyLoadingMap;

    [ObservableProperty] private bool _useMapInfoCreator;
    
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoadingPercentageText))] private int _loadedMaps;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoadingPercentageText))] private int _totalMaps = int.MaxValue;
    public string LoadingPercentageText => $"{(LoadedMaps == 0 && TotalMaps == 0 ? 0 : LoadedMaps * 100f / TotalMaps):N0}%";
    
    [ObservableProperty] private Matrix _mapMatrix = Matrix.Identity;
    private MatrixTransform? _mapTransform;
    public MatrixTransform MapTransform => _mapTransform ??= new MatrixTransform(MapMatrix);

    partial void OnMapMatrixChanged(Matrix value)
    {
        if (_mapTransform is not null)
            _mapTransform.Matrix = value;
    }

    public ItemsControl? GridsControl;
    
    public DirectoryInfo MapsFolder => new(Path.Combine(_app.ApplicationDataFolder.FullName, "Maps"));

    private static string NormalizeMapPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var clean = path.Trim().Replace('\\', '/').TrimStart('/');
        if (clean.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^5];
        return clean;
    }

    private static string[] PluginRemoveList =
    [
        "FMJam",
        "FeralCorgi_2Bombsite_Map"
    ];

    private CancellationTokenSource? _mapsLoadCts;
    private CancellationTokenSource? _selectedMapLoadCts;
    private int _mapsLoadGen;
    private int _selectedMapLoadGen;
    private readonly HashSet<string> _sessionLoadedSnapshots = new(StringComparer.OrdinalIgnoreCase);

    public int SavedSnapshotCount => _settings.Application.ImportedMapSnapshots.Count;
    public bool HasSavedSnapshots => SavedSnapshotCount > 0;
    public string LoadSavedSnapshotsLabel => SavedSnapshotCount > 0 ? $"Load Saved ({SavedSnapshotCount})" : "Load Saved";

    private void NotifySavedSnapshotsChanged()
    {
        OnPropertyChanged(nameof(SavedSnapshotCount));
        OnPropertyChanged(nameof(HasSavedSnapshots));
        OnPropertyChanged(nameof(LoadSavedSnapshotsLabel));
    }

    public void Reset()
    {
        Interlocked.Increment(ref _mapsLoadGen);
        Interlocked.Increment(ref _selectedMapLoadGen);
        _mapsLoadCts?.Cancel();
        _mapsLoadCts?.Dispose();
        _mapsLoadCts = null;
        _selectedMapLoadCts?.Cancel();
        _selectedMapLoadCts?.Dispose();
        _selectedMapLoadCts = null;
        _sessionLoadedSnapshots.Clear();

        foreach (var map in Maps)
            map.Detach();
        Maps.Clear();
        SelectedMap = null;
        LoadedMaps = 0;
        TotalMaps = int.MaxValue;
        IsLoading = true;
        CurrentlyLoadingMap = null;
        NotifySavedSnapshotsChanged();
        InvalidateInitialization();
    }

    public override async Task Initialize()
    {
        MapsFolder.Create();
        ExportLocation = _settings.Application.DefaultExportLocation;
        NotifySavedSnapshotsChanged();
        await LoadMapsAsync();
    }

    private async Task LoadMapsAsync()
    {
        var loadGen = Interlocked.Increment(ref _mapsLoadGen);
        _mapsLoadCts?.Cancel();
        _mapsLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _mapsLoadCts = cts;
        var ct = cts.Token;

        await TaskService.RunDispatcherAsync(() =>
        {
            if (loadGen != Volatile.Read(ref _mapsLoadGen)) return;
            IsLoading = true;
            foreach (var oldMap in Maps)
                oldMap.Detach();
            Maps.Clear();
            SelectedMap = null;
            LoadedMaps = 0;
            TotalMaps = int.MaxValue;
            NotifySavedSnapshotsChanged();
        });

        // Perform API fetch, GameFeature inspection, and Provider.Files scans off the UI dispatcher thread!
        var loadedMaps = new System.Collections.Generic.List<WorldPartitionMap>();
        var removedLocalInfos = new System.Collections.Generic.List<MapInfo>();
        var removedLocalMessages = new System.Collections.Generic.List<string>();

        var hasProvider = _ueParse.Provider is not null;
        var mapResponse = hasProvider ? await Task.Run(() => _api.FortnitePorting.Maps(), ct) : null;
        var missingSnapshots = new System.Collections.Generic.List<string>();
        var autoLoad = _settings.Application.AutoLoadSnapshots;
        var snapshotPathsToLoad = _settings.Application.ImportedMapSnapshots
            .Where(p => autoLoad || _sessionLoadedSnapshots.Contains(p))
            .ToArray();

        await Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();

            // 1. Only load .fpmap snapshots when explicitly requested this session (or AutoLoadSnapshots is enabled)!
            foreach (var snapPath in snapshotPathsToLoad)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(snapPath) || !File.Exists(snapPath))
                {
                    missingSnapshots.Add(snapPath);
                    continue;
                }
                try
                {
                    var manifest = FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(snapPath, out _);
                    var snapInfo = new MapInfo(
                        name: $"{manifest.Name} [.fpmap]",
                        mapPath: manifest.SourceMapPath,
                        scale: manifest.MinimapScale > 0f ? manifest.MinimapScale : 0.0146f,
                        xOffset: manifest.XOffset,
                        yOffset: manifest.YOffset,
                        minGridDistance: manifest.MinGridDistance > 0 ? manifest.MinGridDistance : 12800,
                        rotateGrid: manifest.RotateGrid)
                    {
                        IsPublished = false,
                        IsSnapshot = true,
                        SnapshotPath = snapPath
                    };
                    loadedMaps.Add(new WorldPartitionMap(snapInfo));
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[FPMAP] Failed to inspect imported snapshot {Path}", snapPath);
                }
            }

            if (hasProvider && mapResponse?.Entries is not null)
            foreach (var map in mapResponse.Entries)
            {
                var mapInfo = map.Adapt<MapInfo>();
                if (!mapInfo.IsValid()) continue;
                mapInfo.IsPublished = true;
                loadedMaps.Add(new WorldPartitionMap(mapInfo));
            }

            if (hasProvider)
            foreach (var mapInfo in _settings.Application.LocalMapInfos.ToArray())
            {
                if (!mapInfo.IsValid())
                {
                    removedLocalInfos.Add(mapInfo);
                    removedLocalMessages.Add($"Failed to load {mapInfo.Name} due to invalid file paths, removing from local registry.");
                    continue;
                }

                mapInfo.IsPublished = false;
                loadedMaps.Add(new WorldPartitionMap(mapInfo));
            }

            if (hasProvider && SupaBase.Permissions.CanExportUEFN)
            {
                foreach (var mountedVfs in _ueParse.Provider.MountedVfs)
                {
                    if (mountedVfs is not IoStoreReader { Name: "plugin.utoc" } ioStoreReader) continue;

                    var gameFeatureDataFile = ioStoreReader.Files.FirstOrDefault(file => file.Key.EndsWith("GameFeatureData.uasset", StringComparison.OrdinalIgnoreCase));
                    if (gameFeatureDataFile.Value is null) continue;

                    var gameFeatureData = await _ueParse.Provider.SafeLoadPackageObjectAsync<UFortGameFeatureData>(gameFeatureDataFile.Value.PathWithoutExtension);
                    if (gameFeatureData?.ExperienceData?.DefaultMap is not { } defaultMapPath) continue;

                    var defaultMap = await defaultMapPath.LoadAsync();
                    if (PluginRemoveList.Any(item => defaultMap.Name.Contains(item, StringComparison.OrdinalIgnoreCase))) continue;

                    var mapInfo = MapInfo.CreateNonDisplay(defaultMap.Name, defaultMap.GetPathName().SubstringBeforeLast("."));
                    loadedMaps.Add(new WorldPartitionMap(mapInfo));
                }
            }

            var existingPaths = new HashSet<string>(
                loadedMaps.Select(m => NormalizeMapPath(m.MapInfo.MapPath)),
                StringComparer.OrdinalIgnoreCase);

            // Single pass over Provider.Files.Keys for auto-discovery & fallback minimap lookup (instead of repeated full scans!)
            if (_ueParse.Provider is not null && hasProvider)
            {
                var genCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var minimapCandidates = new System.Collections.Generic.List<string>();
                string? apolloMinimapKey = null;

                foreach (var key in _ueParse.Provider.Files.Keys)
                {
                    var genIdx = key.IndexOf("/_Generated_/", StringComparison.OrdinalIgnoreCase);
                    if (genIdx > 0)
                    {
                        var prefix = key[..genIdx];
                        genCounts[prefix] = genCounts.GetValueOrDefault(prefix) + 1;
                    }
                    else if (key.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                             && key.Contains("Minimap", StringComparison.OrdinalIgnoreCase)
                             && !key.Contains("Mask", StringComparison.OrdinalIgnoreCase))
                    {
                        if (apolloMinimapKey is null && key.Contains("Apollo_Terrain_Minimap", StringComparison.OrdinalIgnoreCase))
                            apolloMinimapKey = key;
                        var fileName = key.SubstringAfterLast("/");
                        if (!fileName.StartsWith("M_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("MI_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("MF_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("BP_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("WBP_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("FOWR_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("DT_", StringComparison.OrdinalIgnoreCase)
                            && !fileName.StartsWith("Athena", StringComparison.OrdinalIgnoreCase)
                            && !key.Contains("Discoverability", StringComparison.OrdinalIgnoreCase)
                            && !key.Contains("ViewStencil", StringComparison.OrdinalIgnoreCase))
                        {
                            minimapCandidates.Add(key);
                        }
                    }
                }

                var discovered = genCounts
                    .Where(kv => kv.Value >= 100
                                 && _ueParse.Provider.Files.ContainsKey(kv.Key + ".umap")
                                 && !existingPaths.Contains(NormalizeMapPath(kv.Key))
                                 && !kv.Key.Contains("/Test/", StringComparison.OrdinalIgnoreCase)
                                 && !kv.Key.Contains("Empty", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(kv => kv.Value)
                    .ToList();

                var insertedPrimaryBr = false;
                var insertIndex = 0;
            if (loadedMaps.Count > 0 && hasProvider)
            {
                // Keep any manually loaded snapshot entries ahead of live maps only if user loaded them explicitly.
                while (insertIndex < loadedMaps.Count && loadedMaps[insertIndex].MapInfo.IsSnapshot)
                    insertIndex++;
            }
                foreach (var (rawMapPath, genCount) in discovered)
                {
                    var mapName = rawMapPath.SubstringAfterLast("/");
                    if (PluginRemoveList.Any(item => mapName.Contains(item, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var mapToken = mapName.Replace("_Terrain", "", StringComparison.OrdinalIgnoreCase);
                    var dedicatedMinimap = minimapCandidates.FirstOrDefault(k =>
                        k.Contains(mapToken, StringComparison.OrdinalIgnoreCase));

                    var isMainTerrainIsland = mapName.Contains("Terrain", StringComparison.OrdinalIgnoreCase) && genCount >= 1000;
                    string? minimapPath = dedicatedMinimap is not null ? dedicatedMinimap[..^7] : null;
                    if (minimapPath is null && !insertedPrimaryBr && isMainTerrainIsland)
                    {
                        var sharedApiMinimap = loadedMaps
                            .Select(m => m.MapInfo.MinimapPath)
                            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)
                                                 && p.Contains("Apollo_Terrain_Minimap", StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(sharedApiMinimap))
                            minimapPath = sharedApiMinimap;
                        else if (apolloMinimapKey is not null)
                            minimapPath = apolloMinimapKey[..^7];
                    }

                    var mapInfo = new MapInfo(
                        name: mapName,
                        mapPath: rawMapPath,
                        minimapPath: minimapPath,
                        scale: 0.0146f,
                        xOffset: 0,
                        yOffset: 0,
                        minGridDistance: 12800,
                        useMask: false,
                        rotateGrid: false,
                        isNonDisplay: false)
                    {
                        IsPublished = false
                    };

                    if (isMainTerrainIsland)
                    {
                        if (!insertedPrimaryBr
                            && minimapPath?.Contains("Apollo_Terrain_Minimap", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            foreach (var olderMap in loadedMaps)
                            {
                                if (olderMap.MapInfo.MinimapPath?.Contains("Apollo_Terrain_Minimap", StringComparison.OrdinalIgnoreCase) == true)
                                    olderMap.MapInfo.MinimapPath = null;
                            }
                        }
                        insertedPrimaryBr = true;
                        loadedMaps.Insert(insertIndex++, new WorldPartitionMap(mapInfo));
                    }
                    else
                    {
                        loadedMaps.Add(new WorldPartitionMap(mapInfo));
                    }

                    existingPaths.Add(NormalizeMapPath(rawMapPath));
                }
            }
        });

        if (ct.IsCancellationRequested || loadGen != Volatile.Read(ref _mapsLoadGen))
            return;

        await TaskService.RunDispatcherAsync(() =>
        {
            if (loadGen != Volatile.Read(ref _mapsLoadGen)) return;

            for (var i = 0; i < removedLocalInfos.Count; i++)
            {
                _settings.Application.LocalMapInfos.RemoveAll(map => ReferenceEquals(map, removedLocalInfos[i]));
                _info.Message("Local Map Info", removedLocalMessages[i]);
            }

            foreach (var m in loadedMaps)
                Maps.Add(m);

            if (missingSnapshots.Count > 0)
            {
                _info.Message("Missing Snapshots", $"{missingSnapshots.Count} imported .fpmap file(s) could not be found (moved or drive disconnected). Re-import them from their new location.");
            }

            if (Maps.Count == 0 && !hasProvider)
            {
                _info.Message("Offline Mode", SavedSnapshotCount > 0
                    ? "No snapshots auto-loaded. Click 'Import .fpmap' or 'Load Saved' when you want to open one."
                    : "Click 'Import .fpmap' to open a standalone offline map snapshot.");
            }
            else if (Maps.Count == 0)
            {
                _info.Message("No Maps Loaded", "Load a Fortnite installation or click 'Import .fpmap' to open a standalone offline map snapshot.");
            }

            TotalMaps = Maps.Count;
            LoadedMaps = Maps.Count;
            IsLoading = false;
            NotifySavedSnapshotsChanged();
            // Never auto-select a snapshot unless the user explicitly requested it (e.g. via Import).
            SelectedMap = Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot);
        });
    }

    partial void OnSelectedMapChanged(WorldPartitionMap? oldValue, WorldPartitionMap? newValue)
    {
        var selGen = Interlocked.Increment(ref _selectedMapLoadGen);
        _selectedMapLoadCts?.Cancel();
        _selectedMapLoadCts?.Dispose();
        _selectedMapLoadCts = null;

        if (oldValue is not null && !ReferenceEquals(oldValue, newValue))
        {
            oldValue.Detach();
            oldValue.Grids.Clear();
            oldValue.DataLoaded = false;
        }

        if (newValue is null)
        {
            IsLoading = false;
            CurrentlyLoadingMap = null;
            return;
        }

        if (newValue.DataLoaded)
        {
            IsLoading = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _selectedMapLoadCts = cts;
        var ct = cts.Token;

        TaskService.Run(async () =>
        {
            await TaskService.RunDispatcherAsync(() =>
            {
                if (selGen != Volatile.Read(ref _selectedMapLoadGen)) return;
                IsLoading = true;
                TotalMaps = 1;
                LoadedMaps = 0;
                CurrentlyLoadingMap = newValue.MapInfo.Name;
            });

            try
            {
                var lastProgressTick = 0L;
                await newValue.Load((cur, total) =>
                {
                    if (ct.IsCancellationRequested || selGen != Volatile.Read(ref _selectedMapLoadGen)) return;
                    var now = Environment.TickCount64;
                    if (cur < total && now - lastProgressTick < 80) return;
                    lastProgressTick = now;
                    TaskService.PostDispatcher(() =>
                    {
                        if (selGen != Volatile.Read(ref _selectedMapLoadGen)) return;
                        TotalMaps = Math.Max(1, total);
                        LoadedMaps = Math.Clamp(cur, 0, TotalMaps);
                    });
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (selGen == Volatile.Read(ref _selectedMapLoadGen))
                {
                    Log.Error(e, "Failed to load map {Name}", newValue.MapInfo.Name);
                    _info.Message(newValue.MapInfo.Name, $"Failed to load {newValue.MapInfo.Name} for export.");
                }
            }
            finally
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    if (selGen != Volatile.Read(ref _selectedMapLoadGen)) return;
                    LoadedMaps = 1;
                    IsLoading = false;
                });
            }
        });
    }

    [RelayCommand]
    public async Task LoadSavedSnapshots()
    {
        var saved = _settings.Application.ImportedMapSnapshots.ToArray();
        if (saved.Length == 0)
        {
            _info.Message("Saved Snapshots", "No saved .fpmap snapshots found. Use 'Import .fpmap' to pick a file.");
            return;
        }
        var added = 0;
        var missing = 0;
        foreach (var path in saved)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                missing++;
                continue;
            }
            if (!_sessionLoadedSnapshots.Add(path))
                continue;
            try
            {
                var manifest = await Task.Run(() => FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(path, out _));
                if (Maps.Any(m => m.MapInfo.IsSnapshot && string.Equals(m.MapInfo.SnapshotPath, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var snapInfo = new MapInfo(
                    name: $"{manifest.Name} [.fpmap]",
                    mapPath: manifest.SourceMapPath,
                    scale: manifest.MinimapScale > 0f ? manifest.MinimapScale : 0.0146f,
                    xOffset: manifest.XOffset,
                    yOffset: manifest.YOffset,
                    minGridDistance: manifest.MinGridDistance > 0 ? manifest.MinGridDistance : 12800,
                    rotateGrid: manifest.RotateGrid)
                {
                    IsPublished = false,
                    IsSnapshot = true,
                    SnapshotPath = path
                };
                Maps.Insert(0, new WorldPartitionMap(snapInfo));
                added++;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[FPMAP] Failed to inspect saved snapshot {Path}", path);
            }
        }
        if (missing > 0)
            _info.Message("Missing Snapshots", $"{missing} saved .fpmap file(s) could not be found on disk.");
        if (added == 0 && missing == 0)
            _info.Message("Saved Snapshots", "All saved .fpmap snapshots are already listed.");
    }

    [RelayCommand]
    public async Task ImportSnapshot()
    {
        try
        {
            var picked = await _app.BrowseFileDialog(
                suggestedFileName: string.Empty,
                new Avalonia.Platform.Storage.FilePickerFileType("FortnitePorting Map Snapshot") { Patterns = ["*.fpmap"] });
            if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked)) return;

            var manifest = await Task.Run(() => FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(picked, out _));
            _sessionLoadedSnapshots.Add(picked);
            if (!_settings.Application.ImportedMapSnapshots.Contains(picked, StringComparer.OrdinalIgnoreCase))
            {
                _settings.Application.ImportedMapSnapshots.Add(picked);
                AppSettings.Save();
                NotifySavedSnapshotsChanged();
            }

            var existing = Maps.FirstOrDefault(m => m.MapInfo.IsSnapshot && string.Equals(m.MapInfo.SnapshotPath, picked, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                SelectedMap = existing;
                return;
            }

            var snapInfo = new MapInfo(
                name: $"{manifest.Name} [.fpmap]",
                mapPath: manifest.SourceMapPath,
                scale: manifest.MinimapScale > 0f ? manifest.MinimapScale : 0.0146f,
                xOffset: manifest.XOffset,
                yOffset: manifest.YOffset,
                minGridDistance: manifest.MinGridDistance > 0 ? manifest.MinGridDistance : 12800,
                rotateGrid: manifest.RotateGrid)
            {
                IsPublished = false,
                IsSnapshot = true,
                SnapshotPath = picked
            };
            var map = new WorldPartitionMap(snapInfo);
            Maps.Insert(0, map);
            SelectedMap = map;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FPMAP] Failed to import snapshot");
            _info.Message("Import Failed", $"Could not open .fpmap file:\n{ex.Message}");
        }
    }

    [RelayCommand]
    public void RemoveSnapshot()
    {
        if (SelectedMap?.MapInfo is not { IsSnapshot: true, SnapshotPath: { } path }) return;
        var toRemove = SelectedMap;
        _sessionLoadedSnapshots.Remove(path);
        _settings.Application.ImportedMapSnapshots.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_settings.Application.GameSelectedMapPath, path, StringComparison.OrdinalIgnoreCase))
            _settings.Application.GameSelectedMapPath = string.Empty;
        AppSettings.Save();
        NotifySavedSnapshotsChanged();
        Maps.Remove(toRemove);
        toRemove.Detach();
        toRemove.Grids.Clear();
        toRemove.DataLoaded = false;
        SelectedMap = Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot);
        if (_ueParse.Provider is not null && !Maps.Any(m => !m.MapInfo.IsSnapshot))
            _ = LoadMapsAsync();
    }

    [RelayCommand]
    public async Task ReloadMaps()
    {
        var extraStaffText = SupaBase.UserInfo?.Role >= ESupabaseRole.Staff ? "Additionally, any unsaved maps will be discarded." : string.Empty;
        _info.Dialog("Reload Maps", $"Are you sure you want to reload maps? Any in progress exports will be cancelled. {extraStaffText}",
            buttons: [
                new DialogButton
                {
                    Text = "Reload",
                    IsPrimary = true,
                    Action = async () =>
                    {
                        SelectedMap?.CancelExport();
                        await LoadMapsAsync();
                    }
                },
                new DialogButton
                {
                    Text = "Cancel"
                }
            ]);
    }
    
    [RelayCommand]
    public async Task EditorPublish()
    {
        if (SelectedMap?.MapInfo is not { } targetMapInfo) return;
        if (!targetMapInfo.IsValid())
        {
            _info.Message("Publish Map", "Map information is invalid, ensure all paths exist");
            return;
        }
        
        _info.Dialog("Publish Map", $"Are you sure you would like to publish {SelectedMap.MapInfo.Name}? This will make the map visible for all users.", buttons: [
            new DialogButton
            {
                Text = "Publish",
                IsPrimary = true,
                Action = () => TaskService.Run(async () =>
                {
                    if (SelectedMap.MapInfo.Id is null)
                        SelectedMap.MapInfo.Id = await _api.FortnitePorting.CreateMap(SelectedMap.MapInfo); 
                    else
                        await _api.FortnitePorting.UpdateMap(SelectedMap.MapInfo);
                    
                    SelectedMap.MapInfo.IsPublished = true;
                    _settings.Application.LocalMapInfos.RemoveAll(map => ReferenceEquals(map, SelectedMap.MapInfo));
                    
                    _info.Message("Publish Map", $"Successfully published {SelectedMap.MapInfo.Name}!");
                })
            },
            new DialogButton
            {
                Text = "Cancel"
            }
        ]);
    }

    [RelayCommand]
    public async Task EditorDelete()
    {
        if (SelectedMap is null) return;
        _info.Dialog("Delete Map", $"Are you sure you would like to delete {SelectedMap.MapInfo.Name}? This will remove the map for all users.", buttons: [
            new DialogButton
            {
                Text = "Delete",
                IsPrimary = true,
                Action = () =>
                {
                    var targetMapInfo = SelectedMap.MapInfo;
                    if (SelectedMap.MapInfo.IsPublished)
                    {
                        TaskService.Run(async () =>
                        {
                            await _api.FortnitePorting.DeleteMap(targetMapInfo.Id);
                        });
                    }
                        
                    Maps.Remove(SelectedMap);
                    SelectedMap = Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot);
                    _settings.Application.LocalMapInfos.RemoveAll(map => ReferenceEquals(map, targetMapInfo));
                    
                    _info.Message("Delete Map", $"Successfully deleted {targetMapInfo.Name}!");
                }
            },
            new DialogButton
            {
                Text = "Cancel"
            }
        ]);
    }
    
    [RelayCommand]
    public async Task EditorReload()
    {
        if (SelectedMap?.MapInfo is not { } targetMapInfo) return;
        if (!targetMapInfo.IsValid())
        {
            _info.Message("Refresh Map", "Map information is invalid, ensure all paths exist");
            return;
        }
        
        await SelectedMap.Refresh();
    }
    
    [RelayCommand]
    public async Task OpenSettings()
    {
        _navigation.App.Open<ExportSettingsView>();
        _navigation.ExportSettings.Open(ExportLocation);
    }
    
    [RelayCommand]
    public async Task SetExportLocation(EExportLocation location)
    {
        ExportLocation = location;
    }
    
    public override async Task OnViewOpened()
    {
        NotifySavedSnapshotsChanged();
        if (Maps.Count == 0 && _ueParse.Provider is not null && !IsLoading)
            await LoadMapsAsync();
        else if (SelectedMap is not null)
            _discord.Update($"Browsing Map: \"{SelectedMap.MapInfo.Name}\"");
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        switch (e.PropertyName)
        {
            case nameof(SelectedMap) when SelectedMap is not null:
            {
                GridsControl?.InvalidateVisual();
                
                _discord.Update($"Browsing Map: \"{SelectedMap.MapInfo.Name}\"");
                break;
            }
        }
    }
}
