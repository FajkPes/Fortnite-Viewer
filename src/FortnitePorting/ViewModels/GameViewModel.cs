using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Rendering.MapSnapshot;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using Serilog;

namespace FortnitePorting.ViewModels;

public sealed class GameSnapshotEntry
{
    public string Name { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string FileName => Path.GetFileName(FilePath);
    public string Summary { get; init; } = string.Empty;
    public string SizeLabel { get; init; } = string.Empty;
    public string GameVersion { get; init; } = string.Empty;
    public override string ToString() => $"{Name} ({SizeLabel})";
}

public partial class GameViewModel(
    SettingsService settings,
    CUE4ParseService ueParse,
    AppService app,
    InfoService info) : ViewModelBase, IResettable
{
    private readonly SettingsService _settings = settings;
    private readonly CUE4ParseService _ueParse = ueParse;
    private readonly AppService _app = app;
    private readonly InfoService _info = info;
    private readonly HashSet<string> _sessionLoadedLobbies = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sessionLoadedMaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sessionLoadedFdats = new(StringComparer.OrdinalIgnoreCase);
    private int _refreshGen;

    public bool AutoLoadSnapshots
    {
        get => _settings.Application.AutoLoadSnapshots;
        set
        {
            if (_settings.Application.AutoLoadSnapshots == value) return;
            _settings.Application.AutoLoadSnapshots = value;
            AppSettings.Save();
            OnPropertyChanged();
            if (value)
                _ = RefreshEntriesAsync();
        }
    }

    public int SavedSnapshotsTotalCount =>
        _settings.Application.ImportedLobbySnapshots.Count
        + _settings.Application.ImportedMapSnapshots.Count
        + _settings.Application.ImportedFdatSnapshots.Count;

    public bool HasSavedSnapshots => SavedSnapshotsTotalCount > 0;
    public string LoadSavedLabel => SavedSnapshotsTotalCount > 0 ? $"Load Saved ({SavedSnapshotsTotalCount})" : "Load Saved";

    private void NotifySavedCounts()
    {
        OnPropertyChanged(nameof(SavedSnapshotsTotalCount));
        OnPropertyChanged(nameof(HasSavedSnapshots));
        OnPropertyChanged(nameof(LoadSavedLabel));
    }

    public void Reset()
    {
        System.Threading.Interlocked.Increment(ref _refreshGen);
        _sessionLoadedLobbies.Clear();
        _sessionLoadedMaps.Clear();
        _sessionLoadedFdats.Clear();
        LobbyEntries.Clear();
        MapEntries.Clear();
        FdatEntries.Clear();
        SelectedLobby = null;
        SelectedMap = null;
        SelectedFdat = null;
        SelectedMapMinimap?.Dispose();
        SelectedMapMinimap = null;
        IsBusy = false;
        OnPropertyChanged(nameof(HasLiveProvider));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(CanLaunchGame));
        OnPropertyChanged(nameof(CanOpenMapDirectly));
        NotifySavedCounts();
        InvalidateInitialization();
    }

    [ObservableProperty] private ObservableCollection<GameSnapshotEntry> _lobbyEntries = [];
    [ObservableProperty] private ObservableCollection<GameSnapshotEntry> _mapEntries = [];
    [ObservableProperty] private ObservableCollection<GameSnapshotEntry> _fdatEntries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunchGame), nameof(HasSelectedLobby))]
    private GameSnapshotEntry? _selectedLobby;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunchGame), nameof(CanOpenMapDirectly), nameof(HasSelectedMap))]
    private GameSnapshotEntry? _selectedMap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFdat))]
    private GameSnapshotEntry? _selectedFdat;

    [ObservableProperty] private Bitmap? _selectedMapMinimap;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Pair a .flobby lobby, .fpmap map, and optional .fdat locker pack. Any missing item falls back to live Fortnite files when mounted.";

    public bool HasLiveProvider => _ueParse.Provider is not null;
    public string ModeBadgeText => HasLiveProvider ? "HYBRID: SNAPSHOTS + LIVE GAME" : "OFFLINE: SNAPSHOTS ONLY";
    public bool HasSelectedLobby => SelectedLobby is not null;
    public bool HasSelectedMap => SelectedMap is not null;
    public bool HasSelectedFdat => SelectedFdat is not null;
    public bool CanLaunchGame => !IsBusy;
    public bool CanOpenMapDirectly => !IsBusy && (SelectedMap is not null || HasLiveProvider);

    public override async Task Initialize()
    {
        await RefreshEntriesAsync();
    }

    public override async Task OnViewOpened()
    {
        OnPropertyChanged(nameof(HasLiveProvider));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(AutoLoadSnapshots));
        OnPropertyChanged(nameof(CanOpenMapDirectly));
        NotifySavedCounts();
        await RefreshEntriesAsync();
    }

    [RelayCommand]
    public async Task LoadSavedSnapshotsAsync()
    {
        foreach (var p in _settings.Application.ImportedLobbySnapshots)
            if (!string.IsNullOrWhiteSpace(p)) _sessionLoadedLobbies.Add(p);
        foreach (var p in _settings.Application.ImportedMapSnapshots)
            if (!string.IsNullOrWhiteSpace(p)) _sessionLoadedMaps.Add(p);
        foreach (var p in _settings.Application.ImportedFdatSnapshots)
            if (!string.IsNullOrWhiteSpace(p)) _sessionLoadedFdats.Add(p);
        await RefreshEntriesAsync();
    }

    [RelayCommand]
    public void ClearLobbySelection() => SelectedLobby = null;

    [RelayCommand]
    public void ClearFdatSelection() => SelectedFdat = null;

    [RelayCommand]
    public void ClearMapSelection() => SelectedMap = null;

    [RelayCommand]
    public async Task RefreshEntriesAsync()
    {
        var gen = System.Threading.Interlocked.Increment(ref _refreshGen);
        var autoLoad = _settings.Application.AutoLoadSnapshots;
        var lobbyPaths = _settings.Application.ImportedLobbySnapshots
            .Where(p => autoLoad || _sessionLoadedLobbies.Contains(p)).ToArray();
        var mapPaths = _settings.Application.ImportedMapSnapshots
            .Where(p => autoLoad || _sessionLoadedMaps.Contains(p)).ToArray();
        var fdatPaths = _settings.Application.ImportedFdatSnapshots
            .Where(p => autoLoad || _sessionLoadedFdats.Contains(p)).ToArray();

        var (lobbies, maps, fdats) = await Task.Run(() =>
        {
            var lList = new List<GameSnapshotEntry>();
            foreach (var path in lobbyPaths)
                if (TryInspectSnapshot(path, expectLobby: true, out var entry, out _))
                    lList.Add(entry);

            var mList = new List<GameSnapshotEntry>();
            foreach (var path in mapPaths)
                if (TryInspectSnapshot(path, expectLobby: false, out var entry, out _))
                    mList.Add(entry);

            var fList = new List<GameSnapshotEntry>();
            foreach (var path in fdatPaths)
                if (TryInspectFdat(path, out var entry, out _))
                    fList.Add(entry);

            return (lList, mList, fList);
        });

        if (gen != System.Threading.Volatile.Read(ref _refreshGen)) return;

        await TaskService.RunDispatcherAsync(() =>
        {
            if (gen != System.Threading.Volatile.Read(ref _refreshGen)) return;
            var prevLobby = SelectedLobby?.FilePath;
            var prevMap = SelectedMap?.FilePath;
            var prevFdat = SelectedFdat?.FilePath;

            LobbyEntries = new ObservableCollection<GameSnapshotEntry>(lobbies);
            MapEntries = new ObservableCollection<GameSnapshotEntry>(maps);
            FdatEntries = new ObservableCollection<GameSnapshotEntry>(fdats);

            // Only preserve an existing selection or auto-select when AutoLoadSnapshots is explicitly enabled!
            SelectedLobby = LobbyEntries.FirstOrDefault(e => string.Equals(e.FilePath, prevLobby, StringComparison.OrdinalIgnoreCase))
                            ?? (autoLoad ? LobbyEntries.FirstOrDefault(e => string.Equals(e.FilePath, _settings.Application.GameSelectedLobbyPath, StringComparison.OrdinalIgnoreCase)) : null);
            SelectedMap = MapEntries.FirstOrDefault(e => string.Equals(e.FilePath, prevMap, StringComparison.OrdinalIgnoreCase))
                          ?? (autoLoad ? MapEntries.FirstOrDefault(e => string.Equals(e.FilePath, _settings.Application.GameSelectedMapPath, StringComparison.OrdinalIgnoreCase)) : null);
            SelectedFdat = FdatEntries.FirstOrDefault(e => string.Equals(e.FilePath, prevFdat, StringComparison.OrdinalIgnoreCase))
                           ?? (autoLoad ? FdatEntries.FirstOrDefault(e => string.Equals(e.FilePath, _settings.Application.GameSelectedFdatPath, StringComparison.OrdinalIgnoreCase)) : null);

            NotifySavedCounts();
            var fdatNote = SelectedFdat is not null ? $" + '{SelectedFdat.Name}'" : (HasLiveProvider ? " + Live Locker" : " (no .fdat)");
            if (SelectedLobby is not null && SelectedMap is not null)
                StatusText = $"Ready: '{SelectedLobby.Name}'{fdatNote} → '{SelectedMap.Name}'. Press PLAY inside Lobby UI to drop onto the map.";
            else if (HasLiveProvider)
                StatusText = $"Ready (Live Fortnite): no snapshots auto-loaded{fdatNote}. Click 'Launch Game' or import snapshots anytime.";
            else if (SelectedLobby is not null)
                StatusText = $"Ready (Lobby Only): '{SelectedLobby.Name}'{fdatNote}. Import a .fpmap to enable PLAY → map.";
            else if (LobbyEntries.Count > 0 || MapEntries.Count > 0 || FdatEntries.Count > 0)
                StatusText = $"Loaded {LobbyEntries.Count} lobby, {FdatEntries.Count} locker, {MapEntries.Count} map snapshot(s) — select what you want to launch.";
            else if (SavedSnapshotsTotalCount > 0 && !autoLoad)
                StatusText = $"Auto-load is OFF — {SavedSnapshotsTotalCount} saved snapshot(s) ready via 'Load Saved', or import any file manually.";
            else
                StatusText = "No snapshots loaded — click 'Launch Game' for the offline Game Lobby UI shell, or import .flobby / .fdat / .fpmap.";
        });
    }

    partial void OnSelectedLobbyChanged(GameSnapshotEntry? value)
    {
        if (!_settings.Application.AutoLoadSnapshots && value is null) return;
        _settings.Application.GameSelectedLobbyPath = value?.FilePath ?? string.Empty;
        AppSettings.Save();
    }

    partial void OnSelectedFdatChanged(GameSnapshotEntry? value)
    {
        if (!_settings.Application.AutoLoadSnapshots && value is null) return;
        _settings.Application.GameSelectedFdatPath = value?.FilePath ?? string.Empty;
        AppSettings.Save();
    }

    partial void OnSelectedMapChanged(GameSnapshotEntry? value)
    {
        SelectedMapMinimap?.Dispose();
        SelectedMapMinimap = null;
        if (value is null)
        {
            if (_settings.Application.AutoLoadSnapshots)
            {
                _settings.Application.GameSelectedMapPath = string.Empty;
                AppSettings.Save();
            }
            return;
        }

        _settings.Application.GameSelectedMapPath = value.FilePath;
        AppSettings.Save();

        var targetPath = value.FilePath;
        Task.Run(() =>
        {
            try
            {
                FpmapReader.PeekManifest(targetPath, out var mmBytes);
                if (mmBytes is not { Length: > 0 }) return;
                using var skBmp = SkiaSharp.SKBitmap.Decode(mmBytes);
                if (skBmp is null) return;
                using var resized = skBmp.Width > 512
                    ? skBmp.Resize(new SkiaSharp.SKImageInfo(512, 512), SkiaSharp.SKFilterQuality.Medium)
                    : null;
                var bmp = (resized ?? skBmp).ToWriteableBitmap();
                TaskService.PostDispatcher(() =>
                {
                    if (SelectedMap?.FilePath == targetPath)
                        SelectedMapMinimap = bmp;
                    else
                        bmp.Dispose();
                });
            }
            catch { }
        });
    }

    [RelayCommand]
    public async Task ImportLobbyAsync()
    {
        try
        {
            var picked = await _app.BrowseFileDialog(
                suggestedFileName: string.Empty,
                new FilePickerFileType("FortnitePorting Lobby Snapshot") { Patterns = ["*.flobby"] });
            if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked)) return;

            var ok = await Task.Run(() => TryInspectSnapshot(picked, expectLobby: true, out _, out var err) ? (true, string.Empty) : (false, err));
            if (!ok.Item1)
            {
                _info.Message("Invalid .flobby", ok.Item2);
                return;
            }

            _sessionLoadedLobbies.Add(picked);
            if (!_settings.Application.ImportedLobbySnapshots.Contains(picked, StringComparer.OrdinalIgnoreCase))
                _settings.Application.ImportedLobbySnapshots.Add(picked);
            _settings.Application.GameSelectedLobbyPath = picked;
            AppSettings.Save();
            await RefreshEntriesAsync();
            SelectedLobby = LobbyEntries.FirstOrDefault(e => string.Equals(e.FilePath, picked, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GAME] Failed to import .flobby");
            _info.Message("Import Error", $"Could not import .flobby:\n{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ImportMapAsync()
    {
        try
        {
            var picked = await _app.BrowseFileDialog(
                suggestedFileName: string.Empty,
                new FilePickerFileType("FortnitePorting Map Snapshot") { Patterns = ["*.fpmap"] });
            if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked)) return;

            var ok = await Task.Run(() => TryInspectSnapshot(picked, expectLobby: false, out _, out var err) ? (true, string.Empty) : (false, err));
            if (!ok.Item1)
            {
                _info.Message("Invalid .fpmap", ok.Item2);
                return;
            }

            _sessionLoadedMaps.Add(picked);
            if (!_settings.Application.ImportedMapSnapshots.Contains(picked, StringComparer.OrdinalIgnoreCase))
                _settings.Application.ImportedMapSnapshots.Add(picked);
            _settings.Application.GameSelectedMapPath = picked;
            AppSettings.Save();
            await RefreshEntriesAsync();
            SelectedMap = MapEntries.FirstOrDefault(e => string.Equals(e.FilePath, picked, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GAME] Failed to import .fpmap");
            _info.Message("Import Error", $"Could not import .fpmap:\n{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ImportFdatAsync()
    {
        try
        {
            var picked = await _app.BrowseFileDialog(
                suggestedFileName: string.Empty,
                new FilePickerFileType("FortnitePorting Locker Snapshot") { Patterns = ["*.fdat"] });
            if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked)) return;

            var ok = await Task.Run(() => TryInspectFdat(picked, out _, out var err) ? (true, string.Empty) : (false, err));
            if (!ok.Item1)
            {
                _info.Message("Invalid .fdat", ok.Item2);
                return;
            }

            _sessionLoadedFdats.Add(picked);
            if (!_settings.Application.ImportedFdatSnapshots.Contains(picked, StringComparer.OrdinalIgnoreCase))
                _settings.Application.ImportedFdatSnapshots.Add(picked);
            _settings.Application.GameSelectedFdatPath = picked;
            AppSettings.Save();
            await RefreshEntriesAsync();
            SelectedFdat = FdatEntries.FirstOrDefault(e => string.Equals(e.FilePath, picked, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GAME] Failed to import .fdat");
            _info.Message("Import Error", $"Could not import .fdat:\n{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RemoveLobbyAsync()
    {
        if (SelectedLobby is null) return;
        var path = SelectedLobby.FilePath;
        _sessionLoadedLobbies.Remove(path);
        _settings.Application.ImportedLobbySnapshots.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_settings.Application.GameSelectedLobbyPath, path, StringComparison.OrdinalIgnoreCase))
            _settings.Application.GameSelectedLobbyPath = string.Empty;
        SelectedLobby = null;
        AppSettings.Save();
        await RefreshEntriesAsync();
    }

    [RelayCommand]
    public async Task RemoveMapAsync()
    {
        if (SelectedMap is null) return;
        var path = SelectedMap.FilePath;
        _sessionLoadedMaps.Remove(path);
        _settings.Application.ImportedMapSnapshots.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_settings.Application.GameSelectedMapPath, path, StringComparison.OrdinalIgnoreCase))
            _settings.Application.GameSelectedMapPath = string.Empty;
        SelectedMap = null;
        AppSettings.Save();
        await RefreshEntriesAsync();
    }

    [RelayCommand]
    public async Task RemoveFdatAsync()
    {
        if (SelectedFdat is null) return;
        var path = SelectedFdat.FilePath;
        _sessionLoadedFdats.Remove(path);
        _settings.Application.ImportedFdatSnapshots.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_settings.Application.GameSelectedFdatPath, path, StringComparison.OrdinalIgnoreCase))
            _settings.Application.GameSelectedFdatPath = string.Empty;
        SelectedFdat = null;
        AppSettings.Save();
        await RefreshEntriesAsync();
    }

    [RelayCommand]
    public async Task LaunchGameAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        OnPropertyChanged(nameof(CanLaunchGame));
        OnPropertyChanged(nameof(CanOpenMapDirectly));
        try
        {
            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await TaskService.RunDispatcherAsync(() =>
            {
                viewer.WindowState = Avalonia.Controls.WindowState.Maximized;
                viewer.Activate();
            });

            if (SelectedLobby is not null)
            {
                StatusText = $"Opening lobby '{SelectedLobby.Name}'...";
                await viewer.WindowModel.LoadFlobbySnapshotAsync(
                    SelectedLobby.FilePath,
                    enterGameMode: true,
                    gameMapPath: SelectedMap?.FilePath,
                    fdatPath: SelectedFdat?.FilePath);
                StatusText = SelectedMap is not null
                    ? $"Lobby active — press PLAY (Build / Zero Build) inside Lobby UI to load '{SelectedMap.Name}'."
                    : "Lobby active — import a .fpmap (or use live Fortnite) for PLAY → map.";
            }
            else if (HasLiveProvider)
            {
                StatusText = "Opening live Fortnite 3D Lobby (no .flobby selected)...";
                if (!LobbiesVM.Lobbies.Any(l => !l.IsSnapshot))
                    await LobbiesVM.Initialize();
                var liveLobby = LobbiesVM.Lobbies
                                    .Where(l => !l.IsSnapshot)
                                    .OrderBy(LobbiesViewModel.RankLobbyPriority)
                                    .ThenByDescending(l => LobbiesViewModel.TryExtractSeasonVersion(l.Name))
                                    .FirstOrDefault();
                var fdatToApply = SelectedFdat?.FilePath;
                if (liveLobby is not null)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        LobbiesVM.SelectedLobby = liveLobby;
                    });
                    await LobbiesVM.OpenIn3DViewer();
                    viewer.WindowModel.SetActiveFdat(fdatToApply);
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        viewer.WindowModel.IsGameSessionActive = true;
                        viewer.WindowModel.IsGameInMatch = false;
                        viewer.WindowModel.GameSessionLobbyPath = null;
                        viewer.WindowModel.GameSessionMapPath = SelectedMap?.FilePath;
                        viewer.WindowModel.GameSessionFdatPath = fdatToApply;
                        viewer.WindowModel.ShowLobbyUi = true;
                        viewer.WindowModel.ActiveLobbyTab = "PLAY";
                    });
                    StatusText = $"Live lobby '{liveLobby.Name}' active — press PLAY inside Lobby UI to jump to map.";
                }
                else
                {
                    await viewer.WindowModel.EnterStandaloneGameLobbyShellAsync(SelectedFdat?.FilePath);
                    StatusText = "Opened Game Lobby UI shell (no 3D lobby blueprint found).";
                }
            }
            else
            {
                StatusText = "Opening offline Game Lobby UI shell (no snapshots imported)...";
                await viewer.WindowModel.EnterStandaloneGameLobbyShellAsync(SelectedFdat?.FilePath);
                StatusText = "Game Lobby UI active — import .flobby / .fpmap / .fdat anytime in the Game tab.";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GAME] Failed to launch game session");
            StatusText = $"Launch failed: {ex.Message}";
            _info.Message("Launch Failed", $"Could not launch game:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanLaunchGame));
            OnPropertyChanged(nameof(CanOpenMapDirectly));
        }
    }

    [RelayCommand]
    public async Task OpenMapDirectlyAsync()
    {
        if (IsBusy) return;
        if (SelectedMap is null && !HasLiveProvider)
        {
            _info.Message("No Map Available", "Import a .fpmap snapshot or mount a Fortnite installation first.");
            return;
        }
        IsBusy = true;
        OnPropertyChanged(nameof(CanLaunchGame));
        OnPropertyChanged(nameof(CanOpenMapDirectly));
        try
        {
            if (SelectedMap is not null)
            {
                StatusText = $"Loading map '{SelectedMap.Name}' directly...";
                var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
                await TaskService.RunDispatcherAsync(() =>
                {
                    viewer.WindowState = Avalonia.Controls.WindowState.Maximized;
                    viewer.Activate();
                });
                await viewer.WindowModel.LoadFpmapSnapshotAsync(SelectedMap.FilePath);
                StatusText = $"Loaded '{SelectedMap.Name}' directly in 3D Viewer.";
            }
            else if (HasLiveProvider)
            {
                if (!MapVM.Maps.Any(m => !m.MapInfo.IsSnapshot))
                    await MapVM.Initialize();
                var liveMap = MapVM.Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot && m.MapInfo.Name.Contains("Terrain", StringComparison.OrdinalIgnoreCase))
                              ?? MapVM.Maps.FirstOrDefault(m => !m.MapInfo.IsSnapshot);
                if (liveMap is not null)
                {
                    StatusText = $"Opening live map '{liveMap.MapInfo.Name}'...";
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        MapVM.SelectedMap = liveMap;
                        Navigation.App.Open<Views.MapView>();
                    });
                    StatusText = $"Opened '{liveMap.MapInfo.Name}' in Maps tab.";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GAME] Failed to open map directly");
            StatusText = $"Map load failed: {ex.Message}";
            _info.Message("Map Load Failed", $"Could not open map:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanLaunchGame));
            OnPropertyChanged(nameof(CanOpenMapDirectly));
        }
    }

    private static bool TryInspectFdat(string path, out GameSnapshotEntry entry, out string error)
    {
        entry = new GameSnapshotEntry();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "File does not exist on disk.";
            return false;
        }
        try
        {
            var manifest = FdatReader.PeekManifest(path);
            var mb = new FileInfo(path).Length / (1024.0 * 1024.0);
            var summary =
                $"{manifest.CountByCategory("outfit")} outfits • {manifest.CountByCategory("sidekick")} sidekicks • " +
                $"{manifest.CountByCategory("kicks")} kicks • {manifest.CountByCategory("emote")} emotes";
            entry = new GameSnapshotEntry
            {
                Name = Path.GetFileNameWithoutExtension(path),
                FilePath = path,
                Summary = summary,
                SizeLabel = $"{mb:0.0} MB",
                GameVersion = manifest.GameVersion
            };
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryInspectSnapshot(string path, bool expectLobby, out GameSnapshotEntry entry, out string error)
    {
        entry = new GameSnapshotEntry();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "File does not exist on disk.";
            return false;
        }
        try
        {
            var manifest = FpmapReader.PeekManifest(path, out _);
            if (expectLobby && !manifest.IsLobby && !path.EndsWith(".flobby", StringComparison.OrdinalIgnoreCase))
            {
                error = "Selected file is not a .flobby lobby snapshot.";
                return false;
            }
            if (!expectLobby && manifest.IsLobby)
            {
                error = "Selected file is a .flobby lobby, not a .fpmap map.";
                return false;
            }
            var mb = new FileInfo(path).Length / (1024.0 * 1024.0);
            var summary = manifest.IsLobby
                ? $"{manifest.TotalMeshes:N0} props • {manifest.TotalUniqueTextures:N0} textures • {manifest.TextureMode}"
                : $"{manifest.TotalCells} cells • {manifest.TotalMeshes:N0} meshes • {manifest.TotalTerrainTiles} terrain • {manifest.TextureMode}";
            entry = new GameSnapshotEntry
            {
                Name = manifest.Name,
                FilePath = path,
                Summary = summary,
                SizeLabel = $"{mb:0.0} MB",
                GameVersion = manifest.GameVersion
            };
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
