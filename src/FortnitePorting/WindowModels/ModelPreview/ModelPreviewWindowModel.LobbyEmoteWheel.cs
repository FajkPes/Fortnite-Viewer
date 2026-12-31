using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.UE4.Assets.Exports.Animation;
using FortnitePorting.Services;
using Serilog;

namespace FortnitePorting.WindowModels;

public sealed partial class LobbyEmoteWheelSlot(
    int index,
    string label,
    string shortLabel,
    string outerLabel,
    string? emoteId,
    string? iconPath,
    UAnimMontage? montage,
    double wheelX,
    double wheelY,
    Geometry wedgeGeometry,
    Geometry ringSegmentGeometry,
    double iconLeft,
    double iconTop,
    double labelLeft,
    double labelTop,
    double labelWidth,
    TextAlignment labelAlignment,
    bool isSelected = false) : ObservableObject
{
    public int Index { get; } = index;
    public string SlotNumber { get; } = (index + 1).ToString();
    public string Label { get; } = label;
    public string ShortLabel { get; } = shortLabel;
    public string OuterLabel { get; } = outerLabel;
    public string? EmoteId { get; } = emoteId;
    public string? IconPath { get; } = iconPath;
    public UAnimMontage? Montage { get; } = montage;
    public double WheelX { get; } = wheelX;
    public double WheelY { get; } = wheelY;
    public Geometry WedgeGeometry { get; } = wedgeGeometry;
    public Geometry RingSegmentGeometry { get; } = ringSegmentGeometry;
    public double IconLeft { get; } = iconLeft;
    public double IconTop { get; } = iconTop;
    public double LabelLeft { get; } = labelLeft;
    public double LabelTop { get; } = labelTop;
    public double LabelWidth { get; } = labelWidth;
    public TextAlignment LabelAlignment { get; } = labelAlignment;
    [ObservableProperty] private bool _isSelected = isSelected;
    [ObservableProperty] private Bitmap? _icon;
    public bool HasAssignment => Montage is not null || !string.IsNullOrWhiteSpace(EmoteId);
    public bool ShowFallbackIcon => Icon is null && HasAssignment;
    public bool ShowEmptyDot => !HasAssignment;
}

public sealed record PersistedEmoteWheelSlot(int Index, string? EmoteId, string? Label, string? IconPath);

public sealed record EmotePickerEntry(string Id, string Label, string SourceTag, string? IconPath, UAnimMontage? LocalMontage);

public partial class ModelPreviewWindowModel
{
    [ObservableProperty] private ObservableCollection<LobbyEmoteWheelSlot> _lobbyEmoteSlots = [];
    [ObservableProperty] private ObservableCollection<EmotePickerEntry> _emoteCatalogResults = [];
    [ObservableProperty] private string _emoteSearchQuery = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedEmoteSlotLabel), nameof(SelectedEmoteSlotNumber), nameof(LockerRightHeader), nameof(LockerRightTitle), nameof(LockerRightFooter))]
    private int _selectedEmoteSlotIndex;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWheelEmotesMode), nameof(IsWheelJamMode))]
    private string _activeEmoteWheelMode = "EMOTES";
    public bool IsWheelEmotesMode => ActiveEmoteWheelMode == "EMOTES";
    public bool IsWheelJamMode => ActiveEmoteWheelMode == "JAM";
    [ObservableProperty] private int _emoteCollectionCount;
    public string EmoteCollectionButtonText => EmoteCollectionCount > 0 ? $"VIEW COLLECTION ({EmoteCollectionCount:N0})" : "VIEW COLLECTION";

    public string SelectedEmoteSlotLabel => $"Slot {SelectedEmoteSlotIndex + 1}";
    public string SelectedEmoteSlotNumber => (SelectedEmoteSlotIndex + 1).ToString();

    partial void OnEmoteCollectionCountChanged(int value) => OnPropertyChanged(nameof(EmoteCollectionButtonText));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartEmoteButton), nameof(ShowStopEmoteButton))]
    private bool _isEmotePlaying;
    public bool ShowStartEmoteButton => !IsLockerTab && !IsEmotePlaying;
    public bool ShowStopEmoteButton => !IsLockerTab && IsEmotePlaying;
    private UAnimationAsset? _activeLobbyIdleMontage;

    private static bool IsLobbyIdleMontageName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && (name.Contains("Idle_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_Idle", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Frontend_Idle", StringComparison.OrdinalIgnoreCase));

    private void OnAnimationStateChangedForLobby(UAnimationAsset? anim)
    {
        if (anim is null || ReferenceEquals(anim, _activeLobbyIdleMontage) || IsLobbyIdleMontageName(anim.Name))
        {
            if (anim is not null && IsLobbyIdleMontageName(anim.Name))
                _activeLobbyIdleMontage = anim;
            IsEmotePlaying = false;
        }
        else
        {
            IsEmotePlaying = true;
        }
    }

    [RelayCommand]
    public void StopEmote()
    {
        var idle = _activeLobbyIdleMontage
                   ?? _characterSignatureMontage
                   ?? LobbyPoses.FirstOrDefault(p => p.Montage is not null)?.Montage;
        if (_activeFdatOutfitIdleClip is { } fdatIdle && _skeletalActors.Count > 0 && (_ueParse.Provider is null || _activeLobbyIdleMontage is null))
        {
            Context?.EnqueueCommand(() =>
            {
                foreach (var sk in _skeletalActors)
                {
                    if (_companionSkeletalActors.Contains(sk)) continue;
                    if (sk.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent smc)
                        smc.Renderer.Pose.OnPlaybackFinished = null;
                    sk.PlayBaked(fdatIdle, loop: true);
                }
                TaskService.PostDispatcher(() =>
                {
                    CurrentAnimation = null;
                    IsEmotePlaying = false;
                    SyncFromPose(forceSectionRefresh: true);
                });
            });
        }
        else if (idle is not null && _ueParse.Provider is not null)
        {
            ApplyAnimation(idle);
        }
        else
        {
            ClearAnimation();
        }
        IsEmotePlaying = false;
        ShowToast("Emote stopped");
    }

    private readonly PersistedEmoteWheelSlot?[] _persistedWheelSlots = new PersistedEmoteWheelSlot?[8];
    private bool _emoteWheelLoadedFromDisk;
    private List<EmotePickerEntry> _allEmoteEntries = [];

    private static (double Left, double Top, double Width, TextAlignment Align) GetOuterLabelPlacement(int slotIndex) => slotIndex switch
    {
        0 => (56.0, -26.0, 140.0, TextAlignment.Center),
        1 => (226.0, 14.0, 124.0, TextAlignment.Left),
        2 => (264.0, 118.0, 124.0, TextAlignment.Left),
        3 => (226.0, 218.0, 124.0, TextAlignment.Left),
        4 => (56.0, 258.0, 140.0, TextAlignment.Center),
        5 => (-98.0, 218.0, 124.0, TextAlignment.Right),
        6 => (-136.0, 118.0, 124.0, TextAlignment.Right),
        _ => (-98.0, 14.0, 124.0, TextAlignment.Right)
    };

    private static Geometry BuildAnnularWedge(double cx, double cy, double outerR, double innerR, double midDeg, double gapDeg)
    {
        const double halfSpan = 22.5;
        var a0 = (midDeg - halfSpan + gapDeg * 0.5) * (Math.PI / 180.0);
        var a1 = (midDeg + halfSpan - gapDeg * 0.5) * (Math.PI / 180.0);
        var x1 = cx + Math.Cos(a0) * outerR;
        var y1 = cy + Math.Sin(a0) * outerR;
        var x2 = cx + Math.Cos(a1) * outerR;
        var y2 = cy + Math.Sin(a1) * outerR;
        var x3 = cx + Math.Cos(a1) * innerR;
        var y3 = cy + Math.Sin(a1) * innerR;
        var x4 = cx + Math.Cos(a0) * innerR;
        var y4 = cy + Math.Sin(a0) * innerR;
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        var data = string.Format(ic,
            "M {0:F2},{1:F2} A {2:F2},{2:F2} 0 0 1 {3:F2},{4:F2} L {5:F2},{6:F2} A {7:F2},{7:F2} 0 0 0 {8:F2},{9:F2} Z",
            x1, y1, outerR, x2, y2, x3, y3, innerR, x4, y4);
        return Geometry.Parse(data);
    }

    private void RefreshEmoteWheel()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshEmoteWheel);
            return;
        }
        if (!_emoteWheelLoadedFromDisk)
        {
            _emoteWheelLoadedFromDisk = true;
            LoadEmoteWheelFromDisk();
        }

        var poseList = LobbyPoses.Where(p => p.Montage is not null).ToList();
        var slots = new ObservableCollection<LobbyEmoteWheelSlot>();
        const double cx = 126.0;
        const double cy = 126.0;
        const double outerR = 122.0;
        const double innerR = 54.0;
        const double iconR = 88.0;
        const double iconHalf = 16.0;
        for (var i = 0; i < 8; i++)
        {
            var midDeg = -90.0 + i * 45.0;
            var angle = midDeg * (Math.PI / 180.0);
            var wx = Math.Round(Math.Cos(angle) * 78.0, 1);
            var wy = Math.Round(Math.Sin(angle) * 78.0, 1);
            var iconLeft = Math.Round(cx + Math.Cos(angle) * iconR - iconHalf, 1);
            var iconTop = Math.Round(cy + Math.Sin(angle) * iconR - iconHalf, 1);
            var wedge = BuildAnnularWedge(cx, cy, outerR, innerR, midDeg, gapDeg: 2.8);
            var ringSeg = BuildAnnularWedge(cx, cy, 42.0, 31.0, midDeg, gapDeg: 4.0);
            var (lblLeft, lblTop, lblWidth, lblAlign) = GetOuterLabelPlacement(i);
            var saved = _persistedWheelSlots[i];
            var fdatWheel = ActiveFdatManifest?.EmoteWheelSlots.FirstOrDefault(w => w.Index == i);
            var effEmoteId = !string.IsNullOrWhiteSpace(saved?.EmoteId) ? saved.EmoteId : fdatWheel?.EmoteId;
            var effLabel = !string.IsNullOrWhiteSpace(saved?.Label) ? saved.Label : fdatWheel?.Label;
            if (!string.IsNullOrWhiteSpace(effLabel))
            {
                var localMatch = poseList.FirstOrDefault(p => CleanPoseLabel(p.Label).Equals(effLabel, StringComparison.OrdinalIgnoreCase))?.Montage;
                var shortLbl = effLabel.Length > 10 ? effLabel[..10].TrimEnd() : effLabel;
                var slot = new LobbyEmoteWheelSlot(i, effLabel, shortLbl, effLabel, effEmoteId, saved?.IconPath, localMatch, wx, wy, wedge, ringSeg, iconLeft, iconTop, lblLeft, lblTop, lblWidth, lblAlign, i == SelectedEmoteSlotIndex);
                slots.Add(slot);
                if (fdatWheel is { IconId: >= 0 })
                {
                    var fBmp = TryLoadFdatIconBitmap(fdatWheel.IconId);
                    if (fBmp is not null)
                        slot.Icon = fBmp;
                }
                if (slot.Icon is null && !string.IsNullOrWhiteSpace(saved?.IconPath) && _ueParse.Provider is { } iconProv)
                {
                    var captured = slot;
                    _ = Task.Run(async () =>
                    {
                        var bmp = await LobbyCosmeticHelper.LoadIconByPathAsync(iconProv, saved.IconPath, effEmoteId, 72).ConfigureAwait(false);
                        if (bmp is not null)
                            TaskService.PostDispatcher(() => captured.Icon = bmp);
                    });
                }
            }
            else if (saved is null && i < poseList.Count && i < 4)
            {
                var p = poseList[i];
                var clean = CleanPoseLabel(p.Label);
                var shortLbl = clean.Length > 10 ? clean[..10].TrimEnd() : clean;
                slots.Add(new LobbyEmoteWheelSlot(i, clean, shortLbl, clean, null, null, p.Montage, wx, wy, wedge, ringSeg, iconLeft, iconTop, lblLeft, lblTop, lblWidth, lblAlign, i == SelectedEmoteSlotIndex));
            }
            else
            {
                slots.Add(new LobbyEmoteWheelSlot(i, $"Empty Slot {i + 1}", $"{i + 1}", $"Slot {i + 1}", null, null, null, wx, wy, wedge, ringSeg, iconLeft, iconTop, lblLeft, lblTop, lblWidth, lblAlign, i == SelectedEmoteSlotIndex));
            }
        }
        LobbyEmoteSlots = slots;
        OnPropertyChanged(nameof(LockerRightTitle));
        RebuildEmoteCatalogEntries();
    }

    partial void OnEmoteSearchQueryChanged(string value) => FilterEmoteCatalog();

    partial void OnSelectedEmoteSlotIndexChanged(int value)
    {
        for (var i = 0; i < LobbyEmoteSlots.Count; i++)
            LobbyEmoteSlots[i].IsSelected = i == value;
    }

    private void RebuildEmoteCatalogEntries()
    {
        var entries = new List<EmotePickerEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ActiveFdatManifest is { } fm)
        {
            foreach (var fe in fm.Items.Where(i => i.Category.Equals("emote", StringComparison.OrdinalIgnoreCase)))
            {
                if (seen.Add(fe.Id))
                    entries.Add(new EmotePickerEntry(fe.Id, $"{fe.Name} [Offline]", ".FDAT", null, null));
            }
        }
        if (_ueParse.Provider is not null)
        {
            foreach (var e in LobbyCosmeticHelper.GetCatalogOptions("emote", _ueParse.Provider)
                         .Where(IsCleanEmoteCatalogOption)
                         .OrderByDescending(x => !string.IsNullOrWhiteSpace(x.IconPath))
                         .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (seen.Add(e.Id))
                    entries.Add(new EmotePickerEntry(e.Id, e.Name, "EMOTE", e.IconPath, null));
            }
        }
        foreach (var p in LobbyPoses.Where(p => p.Montage is not null))
        {
            var clean = CleanPoseLabel(p.Label);
            entries.Add(new EmotePickerEntry($"POSE:{clean}", clean, "LOBBY POSE", null, p.Montage));
        }
        _allEmoteEntries = entries;
        EmoteCollectionCount = entries.Count;
        FilterEmoteCatalog();
    }

    private void FilterEmoteCatalog()
    {
        var q = EmoteSearchQuery?.Trim() ?? string.Empty;
        var hits = string.IsNullOrEmpty(q)
            ? _allEmoteEntries.Take(80).ToList()
            : _allEmoteEntries.Where(x => x.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                                           || x.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(80).ToList();
        EmoteCatalogResults = new ObservableCollection<EmotePickerEntry>(hits);
    }

    private static string GetEmoteWheelPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortnitePorting");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "lobby_emote_wheel.json");
    }

    private void LoadEmoteWheelFromDisk()
    {
        try
        {
            var path = GetEmoteWheelPath();
            if (!File.Exists(path)) return;
            var list = JsonSerializer.Deserialize<List<PersistedEmoteWheelSlot>>(File.ReadAllText(path));
            if (list is null) return;
            Array.Clear(_persistedWheelSlots);
            foreach (var item in list)
            {
                if (item.Index is >= 0 and < 8)
                    _persistedWheelSlots[item.Index] = item;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Failed reading saved emote wheel");
        }
    }

    private void PersistEmoteWheel()
    {
        try
        {
            var path = GetEmoteWheelPath();
            var tmp = path + ".tmp";
            var list = new List<PersistedEmoteWheelSlot>();
            for (var i = 0; i < 8; i++)
            {
                if (_persistedWheelSlots[i] is { } s)
                    list.Add(s);
            }
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Failed saving emote wheel");
        }
    }

    [RelayCommand]
    public void SetEmoteWheelMode(string mode)
    {
        ActiveEmoteWheelMode = string.Equals(mode, "JAM", StringComparison.OrdinalIgnoreCase) ? "JAM" : "EMOTES";
        if (IsWheelJamMode)
        {
            IsEmoteWheelOpen = false;
            OpenLockerPicker("JamTrack");
        }
    }

    [RelayCommand]
    public void OpenEmoteCollectionFromWheel()
    {
        IsEmoteWheelOpen = false;
        ActiveLobbyTab = "LOCKER";
        SetLockerCategory("EMOTES");
        OpenLockerPicker("Emote");
    }

    [RelayCommand]
    public async Task TriggerEmoteSlotByIndexAsync(int index)
    {
        if (index < 0 || index >= LobbyEmoteSlots.Count) return;
        await TriggerEmoteSlotAsync(LobbyEmoteSlots[index]);
    }

    [RelayCommand]
    public async Task AssignEmoteToSelectedSlotAsync(EmotePickerEntry? entry)
    {
        if (entry is null) return;
        var idx = Math.Clamp(SelectedEmoteSlotIndex, 0, 7);
        _persistedWheelSlots[idx] = new PersistedEmoteWheelSlot(idx, entry.LocalMontage is null ? entry.Id : null, entry.Label, entry.IconPath);
        PersistEmoteWheel();
        RefreshEmoteWheel();
        ShowToast($"Slot {idx + 1}: {entry.Label}");

        if (entry.LocalMontage is not null)
        {
            ApplyAnimation(entry.LocalMontage);
            MarkQuestDone("Play Lobby Pose");
        }
        else if (_ueParse.Provider is { } prov)
        {
            var isFemale = ActiveOutfitId.Contains("_F_", StringComparison.OrdinalIgnoreCase) || !ActiveOutfitId.Contains("_M_", StringComparison.OrdinalIgnoreCase);
            var montage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(prov, entry.Id, isFemale);
            if (montage is not null)
            {
                ApplyAnimation(montage);
                MarkQuestDone("Play Lobby Pose");
            }
            else
            {
                ShowToast($"Saved '{entry.Label}' (no montage preview)");
            }
        }
    }

    [RelayCommand]
    public void ClearSelectedEmoteSlot()
    {
        var idx = Math.Clamp(SelectedEmoteSlotIndex, 0, 7);
        _persistedWheelSlots[idx] = new PersistedEmoteWheelSlot(idx, null, null, null);
        PersistEmoteWheel();
        RefreshEmoteWheel();
        ShowToast($"Cleared Slot {idx + 1}");
    }

    [RelayCommand]
    public void EditEmoteSlot(LobbyEmoteWheelSlot? slot)
    {
        if (slot is null) return;
        SelectedEmoteSlotIndex = slot.Index;
        if (!IsLockerTab || !IsEmotesRail)
        {
            IsEmoteWheelOpen = false;
            ActiveLobbyTab = "LOCKER";
            SetLockerCategory("EMOTES");
        }
        OpenLockerPicker("Emote");
    }

    [RelayCommand]
    public async Task TriggerEmoteSlotAsync(LobbyEmoteWheelSlot? slot)
    {
        if (slot is null) return;
        SelectedEmoteSlotIndex = slot.Index;
        if (!slot.HasAssignment)
        {
            // Clicking an empty slot immediately opens the Emote Picker screen for that slot!
            EditEmoteSlot(slot);
            return;
        }
        if (slot.Montage is not null)
        {
            ApplyAnimation(slot.Montage);
            MarkQuestDone("Play Lobby Pose");
            ShowToast($"Slot {slot.Index + 1}: {slot.Label}");
            if (!IsEmotesRail) IsEmoteWheelOpen = false;
            return;
        }
        if (!string.IsNullOrWhiteSpace(slot.EmoteId) && HasActiveFdat)
        {
            var fw = ActiveFdatManifest?.EmoteWheelSlots.FirstOrDefault(w => w.Index == slot.Index);
            if (TryPlayEmoteFromFdat(slot.EmoteId, fw?.ClipId ?? -1))
            {
                MarkQuestDone("Play Lobby Pose");
                ShowToast($"Slot {slot.Index + 1} (.fdat): {slot.Label}");
                if (!IsEmotesRail) IsEmoteWheelOpen = false;
                return;
            }
        }
        if (!string.IsNullOrWhiteSpace(slot.EmoteId) && _ueParse.Provider is { } prov)
        {
            var isFemale = ActiveOutfitId.Contains("_F_", StringComparison.OrdinalIgnoreCase) || !ActiveOutfitId.Contains("_M_", StringComparison.OrdinalIgnoreCase);
            var montage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(prov, slot.EmoteId, isFemale);
            if (montage is not null)
            {
                ApplyAnimation(montage);
                MarkQuestDone("Play Lobby Pose");
                ShowToast($"Slot {slot.Index + 1}: {slot.Label}");
                if (!IsEmotesRail) IsEmoteWheelOpen = false;
                return;
            }
        }
        EditEmoteSlot(slot);
    }
}
