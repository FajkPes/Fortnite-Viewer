using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Services;
using Material.Icons;
using OpenTK.Mathematics;

namespace FortnitePorting.WindowModels;

public sealed record LobbyShowcaseCard(string Title, string Subtitle, string Tag, string AssetId, string Category, Bitmap? Image);

public sealed record LobbyPromoDot(int Index, bool IsActive);

public sealed partial class LobbyCatalogCard(string id, string name, string categoryLabel, string pickerMode, string tierTag, int tierNumber = 0, string? iconPath = null) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string CategoryLabel { get; } = categoryLabel;
    public string PickerMode { get; } = pickerMode;
    public string TierTag { get; } = tierTag;
    public int TierNumber { get; } = tierNumber;
    public string? IconPath { get; } = iconPath;
    [ObservableProperty] private Bitmap? _icon;
}

public sealed partial class LobbyQuestItem(string title, string detail, bool isDone) : ObservableObject
{
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    [ObservableProperty] private bool _isDone = isDone;
}

public partial class ModelPreviewWindowModel
{
    private static readonly string[] LobbyGameModes =
    [
        "Build, Solo",
        "Zero Build, Solo",
        "Build, Duos",
        "Zero Build, Squads",
        "Ranked Build, Solo",
        "Reload, Squads"
    ];

    private int _gameModeIndex;
    private int _promoIndex;
    private bool _lobbyUiMediaLoaded;
    private bool _shopCatalogLoaded;
    private string _activeLobbySceneName = string.Empty;
    private Vector3? _savedPlayCamPos;
    private Vector3? _savedPlayCamFwd;
    private float _savedPlayCamFov;
    private DispatcherTimer? _toastTimer;
    private readonly List<(string FilePath, string Title)> _promoSources = [];
    private List<LobbyCatalogCard> _allShopCards = [];
    private List<string> _activeSidekickStylesList = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveLobbySnapshot), nameof(CanSaveFdatSnapshot), nameof(CanSaveAnySnapshot))]
    private bool _isLobbySceneActive;
    [ObservableProperty] private bool _showLobbyUi;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsPlayTab), nameof(IsSeasonTab), nameof(IsShopTab),
        nameof(IsLockerTab), nameof(IsPassesTab), nameof(IsCrewTab),
        nameof(IsQuestsTab), nameof(IsContentPanelTab),
        nameof(ShowStartEmoteButton), nameof(ShowStopEmoteButton))]
    private string _activeLobbyTab = "PLAY";

    public bool IsPlayTab => ActiveLobbyTab == "PLAY";
    public bool IsSeasonTab => ActiveLobbyTab == "SEASON";
    public bool IsShopTab => ActiveLobbyTab == "SHOP";
    public bool IsLockerTab => ActiveLobbyTab == "LOCKER";
    public bool IsPassesTab => ActiveLobbyTab == "PASSES";
    public bool IsCrewTab => ActiveLobbyTab == "CREW";
    public bool IsQuestsTab => ActiveLobbyTab == "QUESTS";
    public bool IsContentPanelTab => IsSeasonTab || IsShopTab || IsPassesTab || IsCrewTab || IsQuestsTab;

    [ObservableProperty] private string _selectedGameMode = "Build, Solo";
    [ObservableProperty] private bool _isReadyQueued;
    public string PlayButtonText => IsGameSessionActive ? "PLAY" : (IsReadyQueued ? "CANCEL" : "PLAY");
    public string PlayButtonSubtext => IsGameSessionActive ? "LAUNCH MAP" : (IsReadyQueued ? "LOCAL QUEUE ACTIVE" : "READY UP");
    partial void OnIsReadyQueuedChanged(bool value)
    {
        OnPropertyChanged(nameof(PlayButtonText));
        OnPropertyChanged(nameof(PlayButtonSubtext));
        if (value) MarkQuestDone("Queue Local Match");
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MusicIconKind))]
    private bool _isMusicOn = true;
    public MaterialIconKind MusicIconKind => IsMusicOn ? MaterialIconKind.MusicNote : MaterialIconKind.MusicNoteOff;

    [ObservableProperty] private bool _isChatOpen;
    [ObservableProperty] private bool _isEmoteWheelOpen;
    [ObservableProperty] private string _chatInput = string.Empty;
    [ObservableProperty] private ObservableCollection<string> _chatMessages = ["[System] Local Lobby ready - swap outfits, sidekicks, styles, poses & save loadouts."];

    [ObservableProperty] private Bitmap? _promoBitmap;
    [ObservableProperty] private Bitmap? _outfitIconBitmap;
    [ObservableProperty] private Bitmap? _sidekickIconBitmap;
    [ObservableProperty] private Bitmap? _vbucksIconBitmap;
    [ObservableProperty] private Bitmap? _backBlingIconBitmap;
    [ObservableProperty] private Bitmap? _pickaxeIconBitmap;
    [ObservableProperty] private Bitmap? _gliderIconBitmap;
    [ObservableProperty] private Bitmap? _trailIconBitmap;
    [ObservableProperty] private Bitmap? _auraIconBitmap;
    [ObservableProperty] private Bitmap? _kicksIconBitmap;

    [ObservableProperty] private string _promoTitle = "WINTERFEST 44.10";
    [ObservableProperty] private string _promoCounter = "1 / 1";
    [ObservableProperty] private ObservableCollection<LobbyPromoDot> _promoDots = [];
    [ObservableProperty] private ObservableCollection<LobbyShowcaseCard> _showcaseCards = [];

    public string LockerRightHeader => ActiveLockerCategory switch
    {
        "EMOTES" => "EMOTE",
        "SIDEKICKS" => "SIDEKICK",
        "KICKS" => "KICKS",
        "WRAPS" => "WRAP",
        "INSTRUMENTS" => "INSTRUMENT",
        "VEHICLES" => "SPORTS CAR",
        _ => "OUTFIT - FORTNITE STYLE"
    };

    public string LockerRightTitle => ActiveLockerCategory switch
    {
        "EMOTES" => (SelectedEmoteSlotIndex >= 0 && SelectedEmoteSlotIndex < LobbyEmoteSlots.Count
            ? LobbyEmoteSlots[SelectedEmoteSlotIndex].Label
            : ActiveOutfitName).ToUpperInvariant(),
        "SIDEKICKS" => ActiveSidekickName.ToUpperInvariant(),
        "KICKS" => string.Equals(ActiveKicksLabel, "KICKS", StringComparison.OrdinalIgnoreCase)
            ? "NONE SELECTED" : ActiveKicksLabel.ToUpperInvariant(),
        "WRAPS" => string.Equals(ActiveWrapLabel, "WRAP", StringComparison.OrdinalIgnoreCase)
            ? "NONE SELECTED" : ActiveWrapLabel.ToUpperInvariant(),
        "INSTRUMENTS" => string.Equals(ActiveInstrumentLabel, "INSTRUMENT", StringComparison.OrdinalIgnoreCase)
            ? "NONE SELECTED" : ActiveInstrumentLabel.ToUpperInvariant(),
        "VEHICLES" => string.Equals(ActiveCarBodyLabel, "BODY", StringComparison.OrdinalIgnoreCase)
            ? "NONE SELECTED" : ActiveCarBodyLabel.ToUpperInvariant(),
        _ => ActiveOutfitName
    };

    public string LockerRightFooter => ActiveLockerCategory switch
    {
        "EMOTES" => $"SLOT {SelectedEmoteSlotIndex + 1}",
        "SIDEKICKS" => ActiveSidekickStyle.ToUpperInvariant(),
        "KICKS" => "FOOTWEAR",
        "WRAPS" => "WEAPON & VEHICLE",
        "INSTRUMENTS" => ActiveJamTrackLabel.ToUpperInvariant(),
        "VEHICLES" => "BODY",
        _ => "OUTFIT"
    };

    [ObservableProperty] private ObservableCollection<LobbyCatalogCard> _shopCatalogCards = [];
    [ObservableProperty] private ObservableCollection<LobbyCatalogCard> _passTrackCards = [];
    [ObservableProperty] private ObservableCollection<LobbyQuestItem> _lobbyQuests = [];
    [ObservableProperty] private string _shopSearchQuery = string.Empty;
    [ObservableProperty] private string _shopCategoryFilter = "ALL";
    [ObservableProperty] private string _activeSceneLabel = "Lobby";

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsCharRail), nameof(IsEmotesRail), nameof(IsSidekickRail),
        nameof(IsKicksRail), nameof(IsWrapsRail), nameof(IsInstrumentsRail),
        nameof(IsBackgroundsRail), nameof(IsVehiclesRail),
        nameof(IsLoadoutsRail),
        nameof(LockerRightHeader), nameof(LockerRightTitle), nameof(LockerRightFooter))]
    private string _activeLockerCategory = "CHARACTER";
    public bool IsCharRail => ActiveLockerCategory == "CHARACTER";
    public bool IsEmotesRail => ActiveLockerCategory == "EMOTES";
    public bool IsSidekickRail => ActiveLockerCategory == "SIDEKICKS";
    public bool IsKicksRail => ActiveLockerCategory == "KICKS";
    public bool IsWrapsRail => ActiveLockerCategory == "WRAPS";
    public bool IsInstrumentsRail => ActiveLockerCategory == "INSTRUMENTS";
    public bool IsBackgroundsRail => ActiveLockerCategory == "BACKGROUNDS";
    public bool IsVehiclesRail => ActiveLockerCategory == "VEHICLES";
    public bool IsLoadoutsRail => ActiveLockerCategory == "LOADOUTS";

    [ObservableProperty] private string _activeOutfitId = "CID_527_Athena_Commando_F_StreetFashionRed";
    [ObservableProperty] private string _activeOutfitName = "RUBY";
    [ObservableProperty] private string _activeBackBlingId = string.Empty;
    [ObservableProperty] private string _activeBackBlingLabel = "BACK BLING";
    [ObservableProperty] private string _activePickaxeId = string.Empty;
    [ObservableProperty] private string _activePickaxeLabel = "PICKAXE";
    [ObservableProperty] private bool _hasMultipleBackBlingStyles;
    [ObservableProperty] private bool _hasMultiplePickaxeStyles;
    [ObservableProperty] private string _activeGliderLabel = "GLIDER";
    [ObservableProperty] private string _activeKicksId = string.Empty;
    [ObservableProperty] private string _activeKicksLabel = "KICKS";
    [ObservableProperty] private string _activeWrapLabel = "WRAP";
    [ObservableProperty] private string _activeAuraLabel = "AURA";
    [ObservableProperty] private string _activeInstrumentLabel = "INSTRUMENT";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LockerJamTrackDisplay))]
    private string _activeJamTrackLabel = "JAM TRACK";
    public string LockerJamTrackDisplay => string.Equals(ActiveJamTrackLabel, "JAM TRACK", StringComparison.OrdinalIgnoreCase)
        ? "Track: None selected" : $"Track: {ActiveJamTrackLabel}";
    [ObservableProperty] private Bitmap? _wrapIconBitmap;
    [ObservableProperty] private Bitmap? _instrumentIconBitmap;
    [ObservableProperty] private string _activeCarBodyLabel = "BODY";
    [ObservableProperty] private string _activeSidekickId = "Companion_SitPlant";
    [ObservableProperty] private string _activeSidekickName = "Bonesy";
    [ObservableProperty] private string _activeSidekickStyle = "Athletic Ace";
    [ObservableProperty] private bool _hasMultipleSidekickStyles;
    [ObservableProperty] private string _lobbyStatusToast = string.Empty;

    public int QuestsCompletedCount => LobbyQuests.Count(q => q.IsDone);
    public string QuestsProgressText => $"{QuestsCompletedCount} / {LobbyQuests.Count} Completed";

    public void SetLobbyUiContext(string sceneName, string? outfitId, string? sidekickId, string? sidekickStyle)
    {
        _activeLobbySceneName = string.IsNullOrWhiteSpace(sceneName) ? "Lobby" : sceneName;
        ActiveSceneLabel = _activeLobbySceneName;
        if (!string.IsNullOrWhiteSpace(outfitId))
        {
            ActiveOutfitId = outfitId;
            var hit = LobbyCosmeticHelper.GetCatalogOptions("outfit", _ueParse.Provider)
                .FirstOrDefault(o => o.Id.Equals(outfitId, StringComparison.OrdinalIgnoreCase));
            ActiveOutfitName = (hit?.Name ?? outfitId).ToUpperInvariant();
        }
        if (!string.IsNullOrWhiteSpace(sidekickId))
        {
            ActiveSidekickId = sidekickId;
            if (sidekickId.Equals("Companion_SitPlant", StringComparison.OrdinalIgnoreCase))
                ActiveSidekickName = "Bonesy";
            else
            {
                var hit = LobbyCosmeticHelper.GetCatalogOptions("sidekick", _ueParse.Provider)
                    .FirstOrDefault(o => o.Id.Equals(sidekickId, StringComparison.OrdinalIgnoreCase));
                ActiveSidekickName = hit?.Name ?? sidekickId.Replace("Companion_", "", StringComparison.OrdinalIgnoreCase);
            }
        }
        if (!string.IsNullOrWhiteSpace(sidekickStyle))
            ActiveSidekickStyle = sidekickStyle;

        EnsureDefaultQuests();
        RefreshEmoteWheel();
        LoadSavedLoadouts();
        if (_ueParse.Provider is not null)
            EnsureShopAndPassCatalog();
        if (!_lobbyUiMediaLoaded)
            _ = LoadLobbyUiMediaAsync();
        if (_ueParse.Provider is not null)
        {
            _ = RefreshSidekickStylesAsync(ActiveSidekickId);
            _ = RefreshOutfitStyleCountAsync(ActiveOutfitId);
        }
    }

    private void EnsureDefaultQuests()
    {
        if (LobbyQuests.Count > 0) return;
        LobbyQuests =
        [
            new("Load 3D Lobby", "Open Winterfest 44.10 or Infinity 44.00 in live 3D.", true),
            new("Queue Local Match", "Press PLAY on the Battle Royale card.", false),
            new("Swap Live Outfit", "Pick any mounted outfit from Locker or Shop archive.", false),
            new("Equip Sidekick", "Select a live 3D companion or cycle its style.", false),
            new("Play Lobby Pose", "Trigger any animation slot in the EMOTES wheel.", false),
            new("Save Loadout", "Persist your current Outfit + Sidekick combo locally.", false)
        ];
        OnPropertyChanged(nameof(QuestsCompletedCount));
        OnPropertyChanged(nameof(QuestsProgressText));
    }

    private void MarkQuestDone(string title)
    {
        var q = LobbyQuests.FirstOrDefault(x => x.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
        if (q is null || q.IsDone) return;
        q.IsDone = true;
        OnPropertyChanged(nameof(QuestsCompletedCount));
        OnPropertyChanged(nameof(QuestsProgressText));
    }

    private void ShowToast(string message)
    {
        LobbyStatusToast = message;
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                LobbyStatusToast = string.Empty;
            };
        }
        _toastTimer.Stop();
        if (!string.IsNullOrEmpty(message))
            _toastTimer.Start();
    }

    public void EnsureLobbyUiReady()
    {
        EnsureDefaultQuests();
        EnsureShopAndPassCatalog();
        if (!_lobbyUiMediaLoaded)
        {
            RefreshEmoteWheel();
            LoadSavedLoadouts();
            _ = LoadLobbyUiMediaAsync();
        }
    }

    partial void OnShowLobbyUiChanged(bool value)
    {
        SyncRenderSettingsToScene();
        if (!value) return;
        EnsureLobbyUiReady();
    }

    partial void OnActiveLobbyTabChanged(string value)
    {
        IsEmoteWheelOpen = false;
        if (value != "LOCKER")
        {
            IsLockerPickerOpen = false;
            IsStylePickerOpen = false;
            IsLoadoutsDrawerOpen = false;
        }
        ApplyLobbyTabCameraFraming(value);
    }

    partial void OnShopSearchQueryChanged(string value) => ApplyShopFilter();
    partial void OnShopCategoryFilterChanged(string value) => ApplyShopFilter();

    private void EnsureShopAndPassCatalog()
    {
        if (_shopCatalogLoaded) return;
        _shopCatalogLoaded = true;
        var prov = _ueParse.Provider;
        var outfits = LobbyCosmeticHelper.GetCatalogOptions("outfit", prov).Take(18)
            .Select((o, i) => new LobbyCatalogCard(o.Id, o.Name, "OUTFIT", "Outfit", o.Rarity ?? "LOCAL", i + 1, o.IconPath));
        var sidekicks = LobbyCosmeticHelper.GetCatalogOptions("sidekick", prov).Take(12)
            .Select((o, i) => new LobbyCatalogCard(o.Id, o.Name, "SIDEKICK", "Sidekick", "3D LIVE", i + 1, o.IconPath));
        var pickaxes = LobbyCosmeticHelper.GetCatalogOptions("pickaxe", prov).Take(10)
            .Select((o, i) => new LobbyCatalogCard(o.Id, o.Name, "PICKAXE", "Pickaxe", "ICON", i + 1, o.IconPath));
        var gliders = LobbyCosmeticHelper.GetCatalogOptions("glider", prov).Take(8)
            .Select((o, i) => new LobbyCatalogCard(o.Id, o.Name, "GLIDER", "Glider", "ICON", i + 1, o.IconPath));
        var kicks = LobbyCosmeticHelper.GetCatalogOptions("kicks", prov).Take(8)
            .Select((o, i) => new LobbyCatalogCard(o.Id, o.Name, "KICKS", "Kicks", "ICON", i + 1, o.IconPath));

        _allShopCards = [.. outfits, .. sidekicks, .. pickaxes, .. gliders, .. kicks];
        ApplyShopFilter();

        var track = new List<LobbyCatalogCard>();
        var oList = LobbyCosmeticHelper.GetCatalogOptions("outfit", prov).Take(6).ToList();
        var sList = LobbyCosmeticHelper.GetCatalogOptions("sidekick", prov).Take(4).ToList();
        var pList = LobbyCosmeticHelper.GetCatalogOptions("pickaxe", prov).Take(4).ToList();
        var tier = 1;
        for (var i = 0; i < Math.Max(oList.Count, sList.Count); i++)
        {
            if (i < oList.Count) track.Add(new(oList[i].Id, oList[i].Name, "OUTFIT", "Outfit", $"TIER {tier}", tier++, oList[i].IconPath));
            if (i < sList.Count) track.Add(new(sList[i].Id, sList[i].Name, "SIDEKICK", "Sidekick", $"TIER {tier}", tier++, sList[i].IconPath));
            if (i < pList.Count) track.Add(new(pList[i].Id, pList[i].Name, "PICKAXE", "Pickaxe", $"TIER {tier}", tier++, pList[i].IconPath));
        }
        PassTrackCards = new ObservableCollection<LobbyCatalogCard>(track);
        LoadCardIconsInBackground(track);
    }

    private void ApplyShopFilter()
    {
        var q = ShopSearchQuery?.Trim() ?? string.Empty;
        var cat = ShopCategoryFilter?.ToUpperInvariant() ?? "ALL";
        var filtered = _allShopCards.Where(c =>
            (cat == "ALL" || c.CategoryLabel.Equals(cat, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(q)
                || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Id.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Take(32);
        var list = filtered.ToList();
        ShopCatalogCards = new ObservableCollection<LobbyCatalogCard>(list);
        LoadCardIconsInBackground(list);
    }

    private void LoadCardIconsInBackground(IEnumerable<LobbyCatalogCard> cards)
    {
        if (_ueParse.Provider is not { } prov) return;
        foreach (var card in cards)
        {
            if (card.Icon is not null) continue;
            var target = card;
            _ = Task.Run(async () =>
            {
                var bmp = await LobbyCosmeticHelper.LoadIconByPathAsync(prov, target.IconPath, target.Id, 112).ConfigureAwait(false);
                if (bmp is not null)
                    TaskService.PostDispatcher(() => target.Icon = bmp);
            });
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _inFlightIconKeys = new(StringComparer.OrdinalIgnoreCase);

    public void EnsureOptionIconLoaded(LobbyCatalogOption opt)
    {
        if (opt.Icon is not null || opt.IsNoneOption || _ueParse.Provider is not { } prov) return;
        var key = !string.IsNullOrWhiteSpace(opt.IconPath) ? opt.IconPath : opt.Id;
        if (string.IsNullOrWhiteSpace(key) || !_inFlightIconKeys.TryAdd(key, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var bmp = await LobbyCosmeticHelper.LoadIconByPathAsync(prov, opt.IconPath, opt.Id, 96).ConfigureAwait(false);
                if (bmp is not null)
                    TaskService.PostDispatcher(() => opt.Icon = bmp);
            }
            finally
            {
                _inFlightIconKeys.TryRemove(key, out _);
            }
        });
    }

    private void LoadOptionIconsInBackground(IEnumerable<LobbyCatalogOption> options)
    {
        foreach (var opt in options)
            EnsureOptionIconLoaded(opt);
    }

    private async Task RefreshSidekickStylesAsync(string sidekickId)
    {
        _activeSidekickStylesList = [];
        HasMultipleSidekickStyles = false;
        if (_ueParse.Provider is not { } prov || string.IsNullOrWhiteSpace(sidekickId)) return;
        try
        {
            var key = LobbyCosmeticHelper.FindAssetKey(prov, sidekickId);
            if (key is null) return;
            var pkg = await prov.LoadPackageAsync(key[..^7]);
            var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase));
            if (obj is null) return;
            var styles = LobbyCosmeticHelper.GetStyleOptions(obj).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (styles.Count > 1)
            {
                _activeSidekickStylesList = styles;
                await TaskService.RunDispatcherAsync(() => HasMultipleSidekickStyles = true);
            }
        }
        catch { }
    }

    private void ApplyLobbyTabCameraFraming(string tab)
    {
        var cam = Scene?.ActiveCamera;
        if (cam is null) return;

        if (tab == "LOCKER")
        {
            if (_savedPlayCamPos is null)
            {
                _savedPlayCamPos = cam.Transform.Position;
                _savedPlayCamFwd = cam.Forward;
                _savedPlayCamFov = CameraFov;
            }
            var stage = BlueprintActor.GetLobbyCharacterStageOffset(_activeLobbySceneName);
            var target = new Vector3(stage.X - 0.62f, stage.Y + 0.80f, stage.Z);
            var pos = new Vector3(stage.X - 0.46f, stage.Y + 0.96f, stage.Z + 5.10f);
            Context?.EnqueueCommand(() =>
            {
                cam.Transform.Position = pos;
                cam.LookAt(target);
            });
            CameraFov = 25.0f;
        }
        else if (_savedPlayCamPos is { } p && _savedPlayCamFwd is { } f)
        {
            var fov = _savedPlayCamFov > 5f ? _savedPlayCamFov : BlueprintActor.Winterfest4410Stage.VerticalFovDeg;
            _savedPlayCamPos = null;
            _savedPlayCamFwd = null;
            Context?.EnqueueCommand(() =>
            {
                cam.Transform.Position = p;
                cam.Forward = f;
            });
            CameraFov = fov;
        }
    }

    private static string CleanPoseLabel(string raw)
    {
        var s = raw
            .Replace("Character Lobby — ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Male Lobby — ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Female Lobby — ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("FeFemale_", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Female_Commando_", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Male_Commando_", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Male_commando_", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Montage", "", StringComparison.OrdinalIgnoreCase)
            .Replace("_", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string CleanCmsTitle(string fileName)
    {
        var s = Path.GetFileNameWithoutExtension(fileName);
        s = Regex.Replace(s, @"-[0-9a-f]{8,}$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"-\d{3,4}x\d{3,4}", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^(mkart|cms|fn|fnbr|br)-?", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^(fnbr|br)-?", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(final|v\d+|4k|2k|lobbybg|bg)\b", "", RegexOptions.IgnoreCase);
        s = s.Replace("lobbybg", "Lobby", StringComparison.OrdinalIgnoreCase)
             .Replace('-', ' ')
             .Replace('_', ' ');
        s = Regex.Replace(s, @"\b(\d{2})\s+(\d{2})\b", "v$1.$2");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (string.IsNullOrWhiteSpace(s)) return "SEASON 44 SHOWCASE";
        return s.Length > 28 ? s[..28].TrimEnd() : s.ToUpperInvariant();
    }

    private async Task LoadLobbyUiMediaAsync()
    {
        _lobbyUiMediaLoaded = true;
        var loadedCards = await Task.Run(() =>
        {
            var bgList = FortniteCmsCache.GetLobbyBackgrounds()
                .Where(b => !b.FileName.Contains("pass", StringComparison.OrdinalIgnoreCase)
                            && !b.FileName.Contains("crew", StringComparison.OrdinalIgnoreCase)
                            && !b.FileName.Contains("shop", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (bgList.Count == 0) bgList = FortniteCmsCache.GetLobbyBackgrounds().ToList();
            var cards = new List<LobbyShowcaseCard>();
            _promoSources.Clear();
            foreach (var bg in bgList.Take(10))
            {
                var niceTitle = CleanCmsTitle(bg.FileName);
                _promoSources.Add((bg.FilePath, niceTitle));
                Bitmap? bmp = null;
                try
                {
                    using var src = SkiaSharp.SKBitmap.Decode(bg.FilePath);
                    if (src is not null)
                    {
                        var sc = 420f / Math.Max(src.Width, src.Height);
                        using var small = src.Resize(new SkiaSharp.SKImageInfo(Math.Max(1, (int)(src.Width * sc)), Math.Max(1, (int)(src.Height * sc))), SkiaSharp.SKFilterQuality.High);
                        if (small is not null)
                        {
                            using var img = SkiaSharp.SKImage.FromBitmap(small);
                            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
                            if (data is not null)
                            {
                                using var ms = new MemoryStream(data.ToArray());
                                bmp = new Bitmap(ms);
                            }
                        }
                    }
                }
                catch { }
                cards.Add(new LobbyShowcaseCard(niceTitle, Path.GetFileName(bg.FileName), "CMS 4K", bg.FilePath, "lobby", bmp));
            }
            return cards;
        });

        await TaskService.RunDispatcherAsync(() =>
        {
            ShowcaseCards = new ObservableCollection<LobbyShowcaseCard>(loadedCards);
            if (_promoSources.Count > 0)
            {
                _promoIndex = 0;
                ApplyPromoSlide();
            }
        });

        if (_ueParse.Provider is { } prov)
        {
            var outfitIconTask = LobbyCosmeticHelper.LoadItemIconBitmapAsync(prov, ActiveOutfitId, 192);
            var sidekickIconTask = LobbyCosmeticHelper.LoadItemIconBitmapAsync(prov, ActiveSidekickId, 192);
            var vbucksTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T-Reward-VBucks", "T_Icon_Currency_Mtx", "VBucks"], 96);
            var backTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Backbling", "T_Icon_Backpack", "Backpack_Default"], 128);
            var pickTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Pickaxe", "T-Icon-Pickaxe-Default", "T_Icon_Pickaxe_Default"], 128);
            var gliderTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Glider", "T-Icon-Glider-Default", "T_Icon_Glider_Default"], 128);
            var trailTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Contrail", "T_Icon_Contrail_128", "T_Icon_Contrail"], 128);
            var auraTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Aura", "T_Icon_Aura"], 128);
            var kicksTask = LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Shoe", "T_Icon_Shoe"], 128);
            await Task.WhenAll(outfitIconTask, sidekickIconTask, vbucksTask, backTask, pickTask, gliderTask, trailTask, auraTask, kicksTask);
            await TaskService.RunDispatcherAsync(() =>
            {
                OutfitIconBitmap = outfitIconTask.Result;
                SidekickIconBitmap = sidekickIconTask.Result;
                VbucksIconBitmap = vbucksTask.Result;
                BackBlingIconBitmap = backTask.Result;
                PickaxeIconBitmap = pickTask.Result;
                GliderIconBitmap = gliderTask.Result;
                TrailIconBitmap = trailTask.Result;
                AuraIconBitmap = auraTask.Result;
                KicksIconBitmap = kicksTask.Result;
            });
        }
    }

    private void ApplyPromoSlide()
    {
        if (_promoSources.Count == 0) return;
        var count = _promoSources.Count;
        var idx = ((_promoIndex % count) + count) % count;
        var (path, title) = _promoSources[idx];
        PromoTitle = title;
        PromoCounter = $"{idx + 1} / {count}";
        var dots = new ObservableCollection<LobbyPromoDot>();
        for (var i = 0; i < Math.Min(count, 6); i++)
            dots.Add(new LobbyPromoDot(i, i == (idx % Math.Min(count, 6))));
        PromoDots = dots;

        Task.Run(() =>
        {
            try
            {
                using var src = SkiaSharp.SKBitmap.Decode(path);
                if (src is null) return;
                var sc = 480f / Math.Max(src.Width, src.Height);
                using var small = src.Resize(new SkiaSharp.SKImageInfo(Math.Max(1, (int)(src.Width * sc)), Math.Max(1, (int)(src.Height * sc))), SkiaSharp.SKFilterQuality.High);
                if (small is null) return;
                using var img = SkiaSharp.SKImage.FromBitmap(small);
                using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                if (data is null) return;
                using var ms = new MemoryStream(data.ToArray());
                var bmp = new Bitmap(ms);
                TaskService.PostDispatcher(() => PromoBitmap = bmp);
            }
            catch { }
        });
    }

    [RelayCommand]
    public void SetLobbyTab(string tab)
    {
        ActiveLobbyTab = string.IsNullOrWhiteSpace(tab) ? "PLAY" : tab.ToUpperInvariant();
        IsStylePickerOpen = false;
        IsLockerPickerOpen = false;
        IsLoadoutsDrawerOpen = false;
        IsEmoteWheelOpen = false;
    }
    [RelayCommand] public void SetShopCategory(string cat) => ShopCategoryFilter = string.IsNullOrWhiteSpace(cat) ? "ALL" : cat.ToUpperInvariant();
    [RelayCommand] public void DismissLobbyUi() { ShowLobbyUi = false; IsEmoteWheelOpen = false; IsChatOpen = false; IsLockerPickerOpen = false; IsStylePickerOpen = false; IsLoadoutsDrawerOpen = false; }
    [RelayCommand] public void ToggleLobbyUi() => ShowLobbyUi = !ShowLobbyUi;
    [RelayCommand]
    public void ToggleReady()
    {
        if (IsGameSessionActive)
        {
            _ = LaunchMatchFromLobbyAsync();
            return;
        }
        IsReadyQueued = !IsReadyQueued;
    }
    [RelayCommand] public void ToggleMusic() { IsMusicOn = !IsMusicOn; ShowToast(IsMusicOn ? "Lobby audio flag: ON" : "Lobby audio flag: MUTED"); }
    [RelayCommand] public void ToggleChat() { IsLockerPickerOpen = false; IsLoadoutsDrawerOpen = false; IsEmoteWheelOpen = false; IsChatOpen = !IsChatOpen; }

    [RelayCommand]
    public void ToggleEmoteWheel()
    {
        RefreshEmoteWheel();
        IsLockerPickerOpen = false;
        IsLoadoutsDrawerOpen = false;
        IsChatOpen = false;
        IsEmoteWheelOpen = !IsEmoteWheelOpen;
    }

    [RelayCommand]
    public void ToggleLoadoutsDrawer()
    {
        LoadSavedLoadouts();
        IsLockerPickerOpen = false;
        IsEmoteWheelOpen = false;
        IsChatOpen = false;
        IsLoadoutsDrawerOpen = !IsLoadoutsDrawerOpen;
    }

    [RelayCommand]
    public void CloseTopModal()
    {
        if (IsStylePickerOpen) { IsStylePickerOpen = false; return; }
        if (IsLockerPickerOpen) { IsLockerPickerOpen = false; return; }
        if (IsLoadoutsDrawerOpen) { IsLoadoutsDrawerOpen = false; return; }
        if (IsEmoteWheelOpen) { IsEmoteWheelOpen = false; return; }
        if (IsChatOpen) { IsChatOpen = false; }
    }

    [RelayCommand]
    public void SetLockerCategory(string cat)
    {
        var next = string.IsNullOrWhiteSpace(cat) ? "CHARACTER" : cat.ToUpperInvariant();
        ActiveLockerCategory = next;
        IsStylePickerOpen = false;
        IsLockerPickerOpen = false;
        IsLoadoutsDrawerOpen = false;
        IsEmoteWheelOpen = false;
        IsChatOpen = false;
        if (next == "EMOTES")
            RefreshEmoteWheel();
        else if (next == "LOADOUTS")
            LoadSavedLoadouts();
    }

    [RelayCommand]
    public void CycleGameMode()
    {
        _gameModeIndex = (_gameModeIndex + 1) % LobbyGameModes.Length;
        SelectedGameMode = LobbyGameModes[_gameModeIndex];
    }

    [RelayCommand]
    public void NextPromo()
    {
        if (_promoSources.Count == 0) return;
        _promoIndex = (_promoIndex + 1) % _promoSources.Count;
        ApplyPromoSlide();
    }

    [RelayCommand]
    public void PrevPromo()
    {
        if (_promoSources.Count == 0) return;
        _promoIndex = (_promoIndex - 1 + _promoSources.Count) % _promoSources.Count;
        ApplyPromoSlide();
    }

    [RelayCommand]
    public void SelectPromoDot(int index)
    {
        if (_promoSources.Count == 0) return;
        _promoIndex = Math.Clamp(index, 0, _promoSources.Count - 1);
        ApplyPromoSlide();
    }

    [RelayCommand]
    public void SendChat()
    {
        var txt = ChatInput?.Trim();
        if (string.IsNullOrEmpty(txt)) return;
        ChatMessages.Add($"[You] {txt}");
        ChatInput = string.Empty;
    }
}
