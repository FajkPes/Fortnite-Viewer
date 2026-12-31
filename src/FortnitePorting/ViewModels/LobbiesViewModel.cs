using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Application;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using Serilog;

namespace FortnitePorting.ViewModels;

public sealed partial class LobbyEntryItem : ObservableObject
{
    public string Name { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty; // "LOBBY BP" or "MAP"
    public string VfsPath { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsBlueprint { get; init; }
    public bool IsSnapshot { get; init; }
    public string? SnapshotPath { get; init; }
}

public sealed partial class LobbyTextureItem : ObservableObject
{
    public string Name { get; init; } = string.Empty;
    public string VfsPath { get; init; } = string.Empty;
    [ObservableProperty] private Bitmap? _thumbnail;
}

public sealed partial class LobbyOutfitOption : ObservableObject
{
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Display => string.IsNullOrWhiteSpace(Name) ? Id : $"{Name}  ({Id})";
    public override string ToString() => Display;
}

public partial class LobbiesViewModel(
    CUE4ParseService ueParse,
    ExportService exporter,
    SettingsService settings,
    AssetLoaderService assetLoader,
    WindowManagerService windowManager) : ViewModelBase, IResettable
{
    private readonly CUE4ParseService _ueParse = ueParse;
    private readonly ExportService _exporter = exporter;
    private readonly SettingsService _settings = settings;
    private readonly AssetLoaderService _assetLoader = assetLoader;
    private readonly WindowManagerService _windowManager = windowManager;

    private CancellationTokenSource? _inspectCts;
    private int _discoverGen;
    private readonly HashSet<string> _sessionLoadedFlobbies = new(StringComparer.OrdinalIgnoreCase);

    public int SavedFlobbyCount => _settings.Application.ImportedLobbySnapshots.Count;
    public bool HasSavedFlobbies => SavedFlobbyCount > 0;
    public string LoadSavedFlobbiesLabel => SavedFlobbyCount > 0 ? $"Load Saved ({SavedFlobbyCount})" : "Load Saved";

    private void NotifySavedFlobbiesChanged()
    {
        OnPropertyChanged(nameof(SavedFlobbyCount));
        OnPropertyChanged(nameof(HasSavedFlobbies));
        OnPropertyChanged(nameof(LoadSavedFlobbiesLabel));
    }

    [ObservableProperty] private ObservableCollection<LobbyEntryItem> _lobbies = [];
    [ObservableProperty] private ObservableCollection<LobbyEntryItem> _filteredLobbies = [];
    [ObservableProperty] private string _activeFilter = "All";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedLobbySnapshot))]
    private LobbyEntryItem? _selectedLobby;
    public bool IsSelectedLobbySnapshot => SelectedLobby?.IsSnapshot == true;
    [ObservableProperty] private ObservableCollection<LobbyTextureItem> _lobbyTextures = [];
    [ObservableProperty] private ObservableCollection<string> _components = [];
    [ObservableProperty] private string _statusText = "Ready — select any real 3D Lobby level or Blueprint.";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _characterIdToAdd = "CID_527_Athena_Commando_F_StreetFashionRed";
    [ObservableProperty] private string _selectedOutfitLabel = "Ruby (CID_527_Athena_Commando_F_StreetFashionRed)";
    [ObservableProperty] private string _outfitSearch = string.Empty;
    [ObservableProperty] private ObservableCollection<LobbyOutfitOption> _outfitSuggestions = [];
    [ObservableProperty] private LobbyOutfitOption? _selectedOutfitOption;
    [ObservableProperty] private bool _includeCharacterIn3D = true;
    [ObservableProperty] private bool _includeSidekickIn3D = true;
    [ObservableProperty] private string _sidekickIdToAdd = "Companion_SitPlant";
    [ObservableProperty] private string _sidekickSearch = string.Empty;
    [ObservableProperty] private ObservableCollection<LobbyOutfitOption> _sidekickSuggestions = [];
    [ObservableProperty] private LobbyOutfitOption? _selectedSidekickOption;
    [ObservableProperty] private ObservableCollection<string> _sidekickStyles = ["Default"];
    [ObservableProperty] private string _selectedSidekickStyle = "Default";
    private List<LobbyOutfitOption> _allOutfits = [];
    private List<LobbyOutfitOption> _allSidekicks = [];

    public void Reset()
    {
        Interlocked.Increment(ref _discoverGen);
        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        _inspectCts = null;
        _sessionLoadedFlobbies.Clear();
        _allOutfits.Clear();
        _allSidekicks.Clear();
        OutfitSuggestions.Clear();
        SidekickSuggestions.Clear();
        SelectedOutfitOption = null;
        SelectedSidekickOption = null;
        SidekickStyles = ["Default"];
        SelectedSidekickStyle = "Default";
        Lobbies.Clear();
        FilteredLobbies.Clear();
        LobbyTextures.Clear();
        Components.Clear();
        SelectedLobby = null;
        IsLoading = false;
        StatusText = "Ready — select any real 3D Lobby level or Blueprint.";
        NotifySavedFlobbiesChanged();
        InvalidateInitialization();
    }

    [RelayCommand]
    public void SetFilter(string filter)
    {
        ActiveFilter = string.IsNullOrWhiteSpace(filter) ? "All" : filter;
        ApplyLobbyFilter();
    }

    private void ApplyLobbyFilter()
    {
        var prev = SelectedLobby;
        FilteredLobbies.Clear();
        foreach (var item in Lobbies)
        {
        if (ActiveFilter == "BP" && !item.IsBlueprint && !item.IsSnapshot) continue;
        if (ActiveFilter == "Map" && (item.IsBlueprint || item.IsSnapshot)) continue;
            FilteredLobbies.Add(item);
        }
        SelectedLobby = prev is not null && FilteredLobbies.Contains(prev)
            ? prev
            : FilteredLobbies.FirstOrDefault(l => !l.IsSnapshot);
    }

    public static int RankLobbyPriority(LobbyEntryItem item)
    {
        if (item.IsSnapshot) return -1;
        if (TryExtractSeasonVersion(item.Name) > 0) return 0;
        if (item.Name.Contains("CozyLodge", StringComparison.OrdinalIgnoreCase)) return 1;
        if (item.Name.Contains("Lobby_Default", StringComparison.OrdinalIgnoreCase)) return 2;
        return item.IsBlueprint ? 3 : 4;
    }

    public static int TryExtractSeasonVersion(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"Season(\d{3,5})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var ver))
            return ver < 1000 ? ver * 100 : ver;
        return 0;
    }

    public override async Task Initialize()
    {
        NotifySavedFlobbiesChanged();
        await Task.WhenAll(DiscoverLobbiesAsync(), LoadOutfitOptionsAsync());
    }

    public override async Task OnViewOpened()
    {
        NotifySavedFlobbiesChanged();
        if (_ueParse.Provider is not null && !Lobbies.Any(l => !l.IsSnapshot) && !IsLoading)
            await Initialize();
    }

    private async Task LoadOutfitOptionsAsync()
    {
        if (_ueParse.Provider is null) return;
        var (outfits, sidekicks) = await Task.Run(() =>
        {
            var o = LobbyCosmeticHelper.GetCatalogOptions("outfit", _ueParse.Provider)
                .Select(x => new LobbyOutfitOption { Id = x.Id, Name = x.Name }).ToList();
            var s = LobbyCosmeticHelper.GetCatalogOptions("sidekick", _ueParse.Provider)
                .Select(x => new LobbyOutfitOption { Id = x.Id, Name = x.Name }).ToList();
            return (o, s);
        });

        _allOutfits = outfits;
        _allSidekicks = sidekicks;
        await TaskService.RunDispatcherAsync(() =>
        {
            ApplyOutfitFilter();
            ApplySidekickFilter();
        });
    }

    partial void OnOutfitSearchChanged(string value) => ApplyOutfitFilter();
    partial void OnSidekickSearchChanged(string value) => ApplySidekickFilter();

    partial void OnSelectedOutfitOptionChanged(LobbyOutfitOption? value)
    {
        if (value is null) return;
        CharacterIdToAdd = value.Id;
        SelectedOutfitLabel = value.Display;
    }

    partial void OnSelectedSidekickOptionChanged(LobbyOutfitOption? value)
    {
        if (value is null) return;
        SidekickIdToAdd = value.Id;
        _ = LoadSidekickStylesAsync(value.Id);
    }

    private async Task LoadSidekickStylesAsync(string sidekickId)
    {
        if (_ueParse.Provider is null || string.IsNullOrWhiteSpace(sidekickId)) return;
        var names = await Task.Run(async () =>
        {
            var res = new List<string> { "Default" };
            var key = LobbyCosmeticHelper.FindAssetKey(_ueParse.Provider, sidekickId);
            if (key is null) return res;
            var pkg = await _ueParse.Provider.LoadPackageAsync(key[..^7]);
            var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase))
                      ?? pkg.GetExports().FirstOrDefault();
            if (obj is null) return res;
            foreach (var st in LobbyCosmeticHelper.GetStyleOptions(obj))
            {
                if (!res.Contains(st.Name, StringComparer.OrdinalIgnoreCase))
                    res.Add(st.Name);
            }
            return res;
        });

        await TaskService.RunDispatcherAsync(() =>
        {
            SidekickStyles = new ObservableCollection<string>(names);
            SelectedSidekickStyle = names.FirstOrDefault(n => n.Equals("Athletic Ace", StringComparison.OrdinalIgnoreCase))
                                    ?? names.FirstOrDefault() ?? "Default";
        });
    }

    private void ApplySidekickFilter()
    {
        SidekickSuggestions.Clear();
        var q = SidekickSearch?.Trim() ?? string.Empty;
        var matches = string.IsNullOrEmpty(q)
            ? _allSidekicks.Take(40)
            : _allSidekicks.Where(o => o.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                        || o.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(40);
        foreach (var m in matches) SidekickSuggestions.Add(m);
        if (SelectedSidekickOption is null && SidekickSuggestions.Count > 0)
            SelectedSidekickOption = SidekickSuggestions[0];
    }

    private void ApplyOutfitFilter()
    {
        OutfitSuggestions.Clear();
        var q = OutfitSearch?.Trim() ?? string.Empty;
        var matches = string.IsNullOrEmpty(q)
            ? _allOutfits.Take(40)
            : _allOutfits.Where(o => o.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || o.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(40);
        foreach (var m in matches) OutfitSuggestions.Add(m);
        if (SelectedOutfitOption is null && OutfitSuggestions.Count > 0)
            SelectedOutfitOption = OutfitSuggestions[0];
    }

    [RelayCommand]
    public void UseSelectedFromAssets()
    {
        var sel = _assetLoader.ActiveLoader?.SelectedAssetInfos.FirstOrDefault()?.Asset;
        if (sel is not FortnitePorting.Models.Assets.Asset.AssetItem ai || string.IsNullOrWhiteSpace(ai.CreationData.Object?.Name))
        {
            StatusText = "No outfit selected in the Assets tab — click a skin in Assets first.";
            return;
        }
        var objName = ai.CreationData.Object.Name;
        CharacterIdToAdd = objName;
        var disp = ai.CreationData.DisplayName;
        SelectedOutfitLabel = string.IsNullOrWhiteSpace(disp) ? objName : $"{disp} ({objName})";
        IncludeCharacterIn3D = true;
        StatusText = $"Using outfit from Assets tab: {SelectedOutfitLabel}";
    }

    [RelayCommand]
    public async Task RefreshLobbies()
    {
        await DiscoverLobbiesAsync();
    }

    [RelayCommand]
    public async Task LoadSavedFlobbies()
    {
        var saved = _settings.Application.ImportedLobbySnapshots.ToArray();
        if (saved.Length == 0)
        {
            StatusText = "No saved .flobby snapshots found — use 'Import .flobby' to pick one.";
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
            if (!_sessionLoadedFlobbies.Add(path))
                continue;
            if (Lobbies.Any(l => l.IsSnapshot && string.Equals(l.SnapshotPath, path, StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                var manifest = await Task.Run(() => FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(path, out _));
                Lobbies.Insert(0, new LobbyEntryItem
                {
                    Name = $"{manifest.Name} [.flobby]",
                    Kind = "FLOBBY",
                    VfsPath = path,
                    Description = $"Offline lobby • {manifest.TotalMeshes:N0} meshes • {manifest.TotalUniqueTextures:N0} tex",
                    IsSnapshot = true,
                    SnapshotPath = path
                });
                added++;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[FLOBBY] Failed to inspect saved snapshot {Path}", path);
            }
        }
        ApplyLobbyFilter();
        StatusText = added > 0
            ? $"Loaded {added} saved .flobby snapshot(s){(missing > 0 ? $" ({missing} missing)" : string.Empty)}."
            : missing > 0
                ? $"{missing} saved .flobby file(s) not found on disk."
                : "All saved .flobby snapshots are already listed.";
    }

    [RelayCommand]
    public async Task ImportFlobby()
    {
        try
        {
            var picked = await App.BrowseFileDialog(
                suggestedFileName: string.Empty,
                new Avalonia.Platform.Storage.FilePickerFileType("FortnitePorting Lobby Snapshot") { Patterns = ["*.flobby"] });
            if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked)) return;

            var manifest = await Task.Run(() => FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(picked, out _));
            _sessionLoadedFlobbies.Add(picked);
            if (!_settings.Application.ImportedLobbySnapshots.Contains(picked, StringComparer.OrdinalIgnoreCase))
            {
                _settings.Application.ImportedLobbySnapshots.Add(picked);
                AppSettings.Save();
                NotifySavedFlobbiesChanged();
            }

            var existing = Lobbies.FirstOrDefault(l => l.IsSnapshot && string.Equals(l.SnapshotPath, picked, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                SelectedLobby = existing;
                return;
            }

            var item = new LobbyEntryItem
            {
                Name = $"{manifest.Name} [.flobby]",
                Kind = "FLOBBY",
                VfsPath = picked,
                Description = $"Offline lobby • {manifest.TotalMeshes:N0} meshes • {manifest.TotalUniqueTextures:N0} tex",
                IsSnapshot = true,
                SnapshotPath = picked
            };
            Lobbies.Insert(0, item);
            ApplyLobbyFilter();
            SelectedLobby = item;
            StatusText = $"Imported offline lobby '{manifest.Name}'.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FLOBBY] Failed to import .flobby");
            StatusText = $"Import failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void RemoveFlobby()
    {
        if (SelectedLobby is not { IsSnapshot: true, SnapshotPath: { } path }) return;
        _sessionLoadedFlobbies.Remove(path);
        _settings.Application.ImportedLobbySnapshots.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_settings.Application.GameSelectedLobbyPath, path, StringComparison.OrdinalIgnoreCase))
            _settings.Application.GameSelectedLobbyPath = string.Empty;
        AppSettings.Save();
        NotifySavedFlobbiesChanged();
        Lobbies.Remove(SelectedLobby);
        ApplyLobbyFilter();
        StatusText = "Removed snapshot from list (file on disk was NOT deleted).";
        if (_ueParse.Provider is not null && !Lobbies.Any(l => !l.IsSnapshot))
            _ = Initialize();
    }

    private async Task DiscoverLobbiesAsync()
    {
        var gen = Interlocked.Increment(ref _discoverGen);
        await TaskService.RunDispatcherAsync(() =>
        {
            if (gen != Volatile.Read(ref _discoverGen)) return;
            IsLoading = true;
            Lobbies.Clear();
            NotifySavedFlobbiesChanged();
            StatusText = _ueParse.Provider is null
                ? "Offline mode — click 'Import .flobby' or 'Load Saved' to open a lobby snapshot."
                : "Scanning mounted Fortnite archives for real 3D Lobby scenes & Blueprints...";
        });

        var autoLoad = _settings.Application.AutoLoadSnapshots;
        var pathsToLoad = _settings.Application.ImportedLobbySnapshots
            .Where(p => autoLoad || _sessionLoadedFlobbies.Contains(p))
            .ToArray();

        var snapshots = await Task.Run(() =>
        {
            var sList = new System.Collections.Generic.List<LobbyEntryItem>();
            foreach (var p in pathsToLoad)
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                try
                {
                    var m = FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(p, out _);
                    sList.Add(new LobbyEntryItem
                    {
                        Name = $"{m.Name} [.flobby]",
                        Kind = "FLOBBY",
                        VfsPath = p,
                        Description = $"Offline lobby • {m.TotalMeshes:N0} meshes • {m.TotalUniqueTextures:N0} tex",
                        IsSnapshot = true,
                        SnapshotPath = p
                    });
                }
                catch { }
            }
            return sList;
        });

        if (gen != Volatile.Read(ref _discoverGen)) return;

        if (_ueParse.Provider is null)
        {
            await TaskService.RunDispatcherAsync(() =>
            {
                if (gen != Volatile.Read(ref _discoverGen)) return;
                foreach (var s in snapshots) Lobbies.Add(s);
                ApplyLobbyFilter();
                IsLoading = false;
                StatusText = snapshots.Count > 0
                    ? $"Loaded {snapshots.Count} offline .flobby snapshot(s)."
                    : SavedFlobbyCount > 0
                        ? $"Offline mode — {SavedFlobbyCount} saved .flobby available via 'Load Saved' (auto-load is OFF)."
                        : "No .flobby snapshots loaded — click 'Import .flobby' to load one offline.";
            });
            return;
        }

        var found = await Task.Run(() =>
        {
            var list = new System.Collections.Generic.List<LobbyEntryItem>();
            foreach (var k in _ueParse.Provider.Files.Keys)
            {
                var isMap = k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase);
                var isBp = !isMap && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                           && (k.Contains("_BRLobby", StringComparison.OrdinalIgnoreCase)
                               || k.Contains("FrontEnd", StringComparison.OrdinalIgnoreCase)
                               || (k.Contains("Lobby", StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(k).StartsWith("BP_Season", StringComparison.OrdinalIgnoreCase)))
                           && Path.GetFileNameWithoutExtension(k).StartsWith("BP_", StringComparison.OrdinalIgnoreCase)
                           && Path.GetFileNameWithoutExtension(k).Contains("Lobby", StringComparison.OrdinalIgnoreCase);

                var isLobbyMap = isMap
                                 && !k.Contains("_Generated_", StringComparison.OrdinalIgnoreCase)
                                 && !k.Contains("HLOD", StringComparison.OrdinalIgnoreCase)
                                 && (k.Contains("/Maps/Frontend", StringComparison.OrdinalIgnoreCase)
                                     || k.Contains("/Maps/FrontEnd/", StringComparison.OrdinalIgnoreCase)
                                     || k.Contains("/Maps/UI/Frontend", StringComparison.OrdinalIgnoreCase)
                                     || k.Contains("Pocket_ItemInspect", StringComparison.OrdinalIgnoreCase)
                                     || k.Contains("WinterfestFrontend/Content/Levels/", StringComparison.OrdinalIgnoreCase)
                                     || k.Contains("SparksLobby/Content/Map/", StringComparison.OrdinalIgnoreCase));

                if (!isBp && !isLobbyMap) continue;
                var nm = Path.GetFileNameWithoutExtension(k);
                list.Add(new LobbyEntryItem
                {
                    Name = nm,
                    Kind = isBp ? "LOBBY BP" : "MAP (.umap)",
                    VfsPath = k,
                    Description = isBp ? "3D Lobby Blueprint (SCS props + backplate)" : "3D FrontEnd / Lobby Level",
                    IsBlueprint = isBp
                });
            }

            // Rank universally: newest BP_Season* lobbies descending, then CozyLodge, Lobby_Default, other BPs, then Maps.
            return list
                .OrderBy(RankLobbyPriority)
                .ThenByDescending(x => TryExtractSeasonVersion(x.Name))
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });

        if (gen != Volatile.Read(ref _discoverGen)) return;

        await TaskService.RunDispatcherAsync(() =>
        {
            if (gen != Volatile.Read(ref _discoverGen)) return;
            foreach (var s in snapshots) Lobbies.Add(s);
            foreach (var item in found) Lobbies.Add(item);
            ApplyLobbyFilter();
            IsLoading = false;
            StatusText = snapshots.Count > 0
                ? $"Found {found.Count} real 3D Lobby scenes & {snapshots.Count} loaded .flobby snapshot(s)."
                : $"Found {found.Count} real 3D Lobby scenes.";
        });
    }

    partial void OnSelectedLobbyChanged(LobbyEntryItem? value)
    {
        if (value is not null)
        {
            _ = InspectLobbyAsync(value);
        }
        else
        {
            _inspectCts?.Cancel();
            LobbyTextures.Clear();
            Components.Clear();
        }
    }

    private async Task InspectLobbyAsync(LobbyEntryItem lobby)
    {
        if (lobby.IsSnapshot)
        {
            await TaskService.RunDispatcherAsync(() =>
            {
                LobbyTextures.Clear();
                Components.Clear();
                Components.Add($"[FLOBBY] {lobby.Name}");
                Components.Add(lobby.Description);
                Components.Add(lobby.SnapshotPath ?? string.Empty);
                StatusText = $"Offline .flobby ready — click 'Open in 3D Viewer' (no game files needed).";
            });
            return;
        }
        if (_ueParse.Provider is null) return;
        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        var cts = new CancellationTokenSource();
        _inspectCts = cts;
        var ct = cts.Token;

        await TaskService.RunDispatcherAsync(() =>
        {
            LobbyTextures.Clear();
            Components.Clear();
            StatusText = $"Inspecting '{lobby.Name}'...";
        });

        try
        {
            var pkgPath = lobby.VfsPath[..^Path.GetExtension(lobby.VfsPath).Length];
            var pkg = await _ueParse.Provider.LoadPackageAsync(pkgPath);
            var exports = pkg.GetExports().ToList();
            var compList = exports
                .Where(e => e.ExportType.Contains("Component", StringComparison.OrdinalIgnoreCase)
                            || e.ExportType.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase)
                            || e.ExportType.Equals("Level", StringComparison.OrdinalIgnoreCase))
                .Select(e => $"[{e.ExportType}] {e.Name}")
                .Take(160)
                .ToList();

            // Find real background / prop textures inside the same lobby folder!
            var dir = Path.GetDirectoryName(lobby.VfsPath)?.Replace('\\', '/') ?? string.Empty;
            var pluginRoot = dir;
            var contentIdx = dir.IndexOf("/Content", StringComparison.OrdinalIgnoreCase);
            if (contentIdx > 0) pluginRoot = dir[..(contentIdx + 8)];

            var texKeys = _ueParse.Provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && k.StartsWith(pluginRoot + "/", StringComparison.OrdinalIgnoreCase)
                            && (Path.GetFileNameWithoutExtension(k).StartsWith("T_", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("/Textures/", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Backplate", StringComparison.OrdinalIgnoreCase)))
                .Take(24)
                .ToList();

            await TaskService.RunDispatcherAsync(() =>
            {
                foreach (var c in compList) Components.Add(c);
                var cmsMatch = FortnitePorting.Rendering.Cache.FortniteCmsCache.FindBestForScene(lobby.Name);
                if (cmsMatch is not null)
                    LobbyTextures.Add(new LobbyTextureItem { Name = $"[CMS 4K] {cmsMatch.FileName}", VfsPath = cmsMatch.FilePath });
                foreach (var tk in texKeys)
                    LobbyTextures.Add(new LobbyTextureItem { Name = Path.GetFileNameWithoutExtension(tk), VfsPath = tk });
                StatusText = cmsMatch is not null
                    ? $"'{lobby.Name}': {exports.Count} exports, {texKeys.Count} .pak textures + REAL CMS 4K backplate ready!"
                    : $"'{lobby.Name}': {exports.Count} exports, {texKeys.Count} lobby textures/backplates ready.";
            });

            foreach (var ti in LobbyTextures.ToArray())
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    if (ti.Name.StartsWith("[CMS 4K]", StringComparison.Ordinal))
                    {
                        using var src = SkiaSharp.SKBitmap.Decode(ti.VfsPath);
                        if (src is null) continue;
                        var scale = 256f / Math.Max(src.Width, src.Height);
                        using var small = src.Resize(new SkiaSharp.SKImageInfo(Math.Max(1, (int)(src.Width * scale)), Math.Max(1, (int)(src.Height * scale))), SkiaSharp.SKFilterQuality.Medium);
                        if (small is null) continue;
                        using var cImg = SkiaSharp.SKImage.FromBitmap(small);
                        using var cData = cImg.Encode(SkiaSharp.SKEncodedImageFormat.Png, 88);
                        if (cData is null) continue;
                        using var cMs = new MemoryStream(cData.ToArray());
                        var cBmp = new Bitmap(cMs);
                        if (!ct.IsCancellationRequested)
                            await TaskService.RunDispatcherAsync(() => ti.Thumbnail = cBmp);
                        continue;
                    }
                    var tPkg = await _ueParse.Provider.LoadPackageAsync(ti.VfsPath[..^7]);
                    var tex = tPkg.GetExports().OfType<UTexture2D>().FirstOrDefault();
                    if (tex is null) continue;
                    var dec = tex.Decode(192, new CUE4Parse_Conversion.Options.ExportOptions());
                    if (dec is null) continue;
                    using var bmp = dec.ToSkBitmap();
                    using var img = SkiaSharp.SKImage.FromBitmap(bmp);
                    using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 85);
                    if (data is null) continue;
                    using var ms = new MemoryStream(data.ToArray());
                    var avBmp = new Bitmap(ms);
                    if (!ct.IsCancellationRequested)
                        await TaskService.RunDispatcherAsync(() => ti.Thumbnail = avBmp);
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[LobbiesViewModel] Inspect failed for {Name}", lobby.Name);
            await TaskService.RunDispatcherAsync(() => StatusText = $"Error inspecting '{lobby.Name}': {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task OpenIn3DViewer()
    {
        if (SelectedLobby is null) return;
        if (SelectedLobby.IsSnapshot && !string.IsNullOrWhiteSpace(SelectedLobby.SnapshotPath))
        {
            try
            {
                var win = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
                await win.WindowModel.LoadFlobbySnapshotAsync(SelectedLobby.SnapshotPath);
                StatusText = $"Opened offline lobby '{SelectedLobby.Name}'!";
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[FLOBBY] OpenIn3DViewer failed");
                StatusText = $"Failed to open .flobby: {ex.Message}";
            }
            return;
        }
        if (_ueParse.Provider is null) return;
        StatusText = $"Opening REAL 3D scene '{SelectedLobby.Name}' in OpenGL 4.6 Viewer...";
        try
        {
            var pkgPath = SelectedLobby.VfsPath[..^Path.GetExtension(SelectedLobby.VfsPath).Length];
            var pkg = await _ueParse.Provider.LoadPackageAsync(pkgPath);
            var exports = pkg.GetExports().ToList();
            UObject? target = SelectedLobby.IsBlueprint
                ? exports.FirstOrDefault(e => e.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase))
                  ?? exports.FirstOrDefault(e => e.ExportType.Equals("SimpleConstructionScript", StringComparison.OrdinalIgnoreCase))
                  ?? exports.FirstOrDefault()
                : exports.FirstOrDefault(e => e.ExportType.Equals("Level", StringComparison.OrdinalIgnoreCase) || e is ULevel)
                  ?? exports.FirstOrDefault();

            if (target is null)
            {
                StatusText = $"No loadable 3D scene export inside '{SelectedLobby.Name}'.";
                return;
            }

            MeshExport[]? charExports = null;
            if (IncludeCharacterIn3D && !string.IsNullOrWhiteSpace(CharacterIdToAdd))
            {
                StatusText = $"Exporting outfit '{CharacterIdToAdd}' onto '{SelectedLobby.Name}' stage...";
                var (_, cEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(_exporter, _settings, _ueParse.Provider, CharacterIdToAdd, EExportType.Outfit);
                charExports = cEx;
            }

            MeshExport[]? sidekickExports = null;
            global::CUE4Parse.UE4.Assets.Exports.Animation.UAnimationAsset? sidekickAnim = null;
            if (IncludeSidekickIn3D && !string.IsNullOrWhiteSpace(SidekickIdToAdd))
            {
                StatusText = $"Exporting sidekick '{SidekickIdToAdd}' ({SelectedSidekickStyle})...";
                var styleArg = string.Equals(SelectedSidekickStyle, "Default", StringComparison.OrdinalIgnoreCase) ? null : SelectedSidekickStyle;
                var (_, sEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(_exporter, _settings, _ueParse.Provider, SidekickIdToAdd, EExportType.SideKick, styleArg);
                sidekickExports = sEx;
                sidekickAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(_ueParse.Provider, SidekickIdToAdd);
            }

            var stageOffset = BlueprintActor.GetLobbyCharacterStageOffset(SelectedLobby.Name);
            var compOffset = BlueprintActor.GetLobbyCompanionStageOffset(SelectedLobby.Name);
            await TaskService.RunDispatcherAsync(() =>
            {
                var win = _windowManager.GetOrShowPreview(() => new ModelPreviewWindow());
                win.WindowModel.LoadScene(
                    [target],
                    extraExports: charExports,
                    extraExportsOffset: stageOffset,
                    companionExports: sidekickExports,
                    companionOffset: compOffset,
                    companionYawDeg: BlueprintActor.Winterfest4410Stage.CompanionYawDeg,
                    companionAnimation: sidekickAnim);
                win.WindowModel.SetLobbyUiContext(SelectedLobby.Name, CharacterIdToAdd, SidekickIdToAdd, SelectedSidekickStyle);
                win.BringToTop();
            });
            StatusText = $"Opened '{SelectedLobby.Name}'"
                         + (charExports is { Length: > 0 } ? $" + '{CharacterIdToAdd}'" : string.Empty)
                         + (sidekickExports is { Length: > 0 } ? $" + '{SidekickIdToAdd}'" : string.Empty)
                         + " in real OpenGL 4.6 3D Viewer!";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[LobbiesViewModel] OpenIn3DViewer failed");
            StatusText = $"Failed to open 3D scene: {ex.Message}";
        }
    }
}
