using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using FortnitePorting.Application;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Services;
using Microsoft.Extensions.DependencyInjection;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.WindowModels;

public sealed record SavedLobbyLoadout(string Name, string OutfitId, string OutfitName, string SidekickId, string SidekickName, string SidekickStyle, string SavedAtUtc);

public partial class ModelPreviewWindowModel
{
    [ObservableProperty] private bool _isLockerPickerOpen;
    [ObservableProperty] private string _lockerPickerMode = "Outfit";
    [ObservableProperty] private string _lockerPickerSearch = string.Empty;
    [ObservableProperty] private bool _lockerPickerSortAlpha;
    [ObservableProperty] private string _lockerPickerCountLabel = string.Empty;
    [ObservableProperty] private ObservableCollection<LobbyCatalogOption> _lockerPickerResults = [];
    private List<LobbyCatalogOption> _lockerPickerAll = [];

    public string LockerPickerSortLabel => LockerPickerSortAlpha ? "A-Z" : "DEFAULT";
    public string LockerPickerTitle => LockerPickerMode.ToLowerInvariant() switch
    {
        "outfit" => "OUTFITS",
        "backpack" => "BACK BLING",
        "pickaxe" => "PICKAXES",
        "glider" => "GLIDERS",
        "sidekick" => "SIDEKICKS",
        "kicks" => "KICKS",
        "wrap" => "WRAPS",
        "aura" => "AURAS",
        "instrument" => "INSTRUMENTS",
        "jamtrack" => "JAM TRACKS",
        "loadingscreen" => "LOADING SCREENS",
        "car" => "CARS",
        "emote" => "EMOTES",
        _ => LockerPickerMode.ToUpperInvariant()
    };

    [ObservableProperty] private bool _isLoadoutsDrawerOpen;
    [ObservableProperty] private ObservableCollection<SavedLobbyLoadout> _savedLoadouts = [];

    private readonly Dictionary<string, (SkeletalMeshRenderer Renderer, Action<float> Handler)> _attachedSocketHandlers = [];

    [RelayCommand]
    public void OpenEquipSprite()
    {
        ActiveLobbyTab = "LOCKER";
        OpenLockerPicker("Sidekick");
    }

    [RelayCommand]
    public void OpenLockerPicker(string mode)
    {
        var normalized = string.IsNullOrWhiteSpace(mode) ? "Outfit" : mode.Trim();
        // Ensure Search / Avatar / Jam Tracks buttons always show the picker even when invoked outside LOCKER tab!
        ActiveLobbyTab = "LOCKER";
        LockerPickerMode = normalized;
        OnPropertyChanged(nameof(LockerPickerTitle));
        var cat = normalized.ToLowerInvariant() switch
        {
            "sidekick" => "sidekick",
            "backpack" => "backpack",
            "pickaxe" => "pickaxe",
            "glider" => "glider",
            "kicks" => "kicks",
            "wrap" => "wrap",
            "aura" => "aura",
            "instrument" => "instrument",
            "jamtrack" => "jamtrack",
            "loadingscreen" => "loadingscreen",
            "car" => "car",
            "emote" => "emote",
            _ => "outfit"
        };
        if (cat == "emote")
        {
            // .fdat offline emotes first (instant & zero VFS!), then live emotes if mounted
            var merged = new List<LobbyCatalogOption>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fo in GetFdatCatalogOptions("emote"))
            {
                if (seenIds.Add(fo.Id))
                    merged.Add(fo);
            }
            if (_ueParse.Provider is not null)
            {
                var realEmotes = LobbyCosmeticHelper.GetCatalogOptions("emote", _ueParse.Provider)
                    .Where(IsCleanEmoteCatalogOption)
                    .OrderByDescending(x => !string.IsNullOrWhiteSpace(x.IconPath))
                    .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var e in realEmotes)
                {
                    if (seenIds.Add(e.Id))
                        merged.Add(e);
                }
            }
            foreach (var p in LobbyPoses.Where(p => p.Montage is not null))
            {
                var clean = CleanPoseLabel(p.Label);
                merged.Add(new LobbyCatalogOption($"POSE:{clean}", $"{clean} (Lobby Pose)", "emote"));
            }
            merged.Insert(0, new LobbyCatalogOption("NONE", "None", "emote"));
            _lockerPickerAll = merged;
        }
        else
        {
            var list = new List<LobbyCatalogOption>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fo in GetFdatCatalogOptions(cat))
            {
                if (seenIds.Add(fo.Id))
                    list.Add(fo);
            }
            if (_ueParse.Provider is not null)
            {
                foreach (var live in LobbyCosmeticHelper.GetCatalogOptions(cat, _ueParse.Provider))
                {
                    if (seenIds.Add(live.Id))
                        list.Add(live);
                }
            }
            if (cat != "outfit")
                list.Insert(0, new LobbyCatalogOption("NONE", "None", cat));
            _lockerPickerAll = list;
        }
        LockerPickerSearch = string.Empty;
        ApplyLockerPickerFilter();
        IsLoadoutsDrawerOpen = false;
        IsStylePickerOpen = false;
        IsEmoteWheelOpen = false;
        IsChatOpen = false;
        IsLockerPickerOpen = true;
    }

    [RelayCommand] public void CloseLockerPicker() => IsLockerPickerOpen = false;

    [RelayCommand]
    public void ToggleLockerPickerSort()
    {
        LockerPickerSortAlpha = !LockerPickerSortAlpha;
        OnPropertyChanged(nameof(LockerPickerSortLabel));
        ApplyLockerPickerFilter();
    }

    partial void OnLockerPickerSearchChanged(string value) => ApplyLockerPickerFilter();

    private static bool IsCleanEmoteCatalogOption(LobbyCatalogOption opt)
    {
        var name = opt.Name?.Trim() ?? string.Empty;
        if (name.Length < 2) return false;
        if (!name.Any(char.IsLetterOrDigit)) return false;
        if (name.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
            || name.Contains("TBD", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DO NOT", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Test ", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Random", StringComparison.OrdinalIgnoreCase)
            || name.Equals("None", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Default", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private void ApplyLockerPickerFilter()
    {
        var q = LockerPickerSearch?.Trim() ?? string.Empty;
        IEnumerable<LobbyCatalogOption> filtered = string.IsNullOrEmpty(q)
            ? _lockerPickerAll
            : _lockerPickerAll.Where(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                           || x.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (LockerPickerSortAlpha)
            filtered = filtered.OrderBy(x => x.IsNoneOption ? 0 : 1).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase);
        // VirtualizingWrapPanel renders only visible tiles + O(1) scrollbar extent: expose ALL items with zero cap!
        var hits = filtered.ToList();
        LockerPickerCountLabel = $"({hits.Count:N0})";
        LockerPickerResults = new ObservableCollection<LobbyCatalogOption>(hits);
    }

    [RelayCommand]
    public async Task ApplyCatalogCardAsync(LobbyCatalogCard? card)
    {
        if (card is null) return;
        LockerPickerMode = card.PickerMode;
        await ApplyLockerSelectionAsync(new LobbyCatalogOption(card.Id, card.Name, card.PickerMode.ToLowerInvariant()));
        ActiveLobbyTab = "LOCKER";
    }

    [RelayCommand]
    public async Task CycleSidekickStyleAsync()
    {
        if (_activeSidekickStylesList.Count < 2)
        {
            ShowToast($"No alternate styles found for {ActiveSidekickName}");
            return;
        }
        var cur = _activeSidekickStylesList.FindIndex(s => s.Equals(ActiveSidekickStyle, StringComparison.OrdinalIgnoreCase));
        var next = _activeSidekickStylesList[(cur + 1) % _activeSidekickStylesList.Count];
        ActiveSidekickStyle = next;
        LockerPickerMode = "Sidekick";
        await ApplyLockerSelectionAsync(new LobbyCatalogOption(ActiveSidekickId, ActiveSidekickName, "sidekick"));
    }

    [RelayCommand]
    public async Task ApplyLobbyBackgroundAsync(LobbyShowcaseCard? card)
    {
        if (card is null || string.IsNullOrWhiteSpace(card.AssetId) || !File.Exists(card.AssetId)) return;
        var bp = PreviewRoot?.Children.OfType<BlueprintActor>().FirstOrDefault();
        if (bp is null)
        {
            ShowToast("No active 3D Lobby backplate to swap");
            return;
        }
        ShowToast($"Applying '{card.Title}'...");
        var tex = await Task.Run(() => FortniteCmsCache.LoadTexture2D(card.AssetId, maxDim: 2048));
        if (tex is null)
        {
            ShowToast($"Failed loading '{card.Title}'");
            return;
        }
        Context?.EnqueueCommand(() => bp.SetCustomBackplateTexture(tex, card.Title));
        ShowToast($"Background: {card.Title}");
    }

    [RelayCommand]
    public void ResetLobbyBackground()
    {
        var bp = PreviewRoot?.Children.OfType<BlueprintActor>().FirstOrDefault();
        if (bp is null) return;
        Context?.EnqueueCommand(() => bp.SetCustomBackplateTexture(null));
        ShowToast("Background reset to scene default");
    }

    [RelayCommand]
    public async Task ApplyLockerSelectionAsync(LobbyCatalogOption? opt)
    {
        if (opt is null) return;
        var mode = LockerPickerMode.ToLowerInvariant();
        if (opt.IsNoneOption)
        {
            await ClearLockerSlotAsync(mode);
            IsLockerPickerOpen = false;
            return;
        }

        // Hybrid resolution: ALWAYS prefer pre-packed .fdat item first (instant, works offline & online!),
        // then seamlessly fall back to live Fortnite game files if mounted.
        if (HasActiveFdat && mode is "outfit" or "sidekick" or "backpack" or "pickaxe" or "kicks")
        {
            var fdatCat = mode == "backpack" ? "backbling" : mode;
            if (await TrySpawnCosmeticFromFdatAsync(fdatCat, opt.Id))
            {
                ShowToast($"Loaded from .fdat: {opt.Name.Replace(" [Offline]", "", StringComparison.OrdinalIgnoreCase)}");
                IsLockerPickerOpen = false;
                return;
            }
        }
        if (HasActiveFdat && mode == "emote" && !opt.Id.StartsWith("POSE:", StringComparison.OrdinalIgnoreCase))
        {
            if (TryPlayEmoteFromFdat(opt.Id))
            {
                var idx = Math.Clamp(SelectedEmoteSlotIndex, 0, 7);
                _persistedWheelSlots[idx] = new PersistedEmoteWheelSlot(idx, opt.Id, opt.Name.Replace(" [Offline]", "", StringComparison.OrdinalIgnoreCase), opt.IconPath);
                PersistEmoteWheel();
                RefreshEmoteWheel();
                ShowToast($"Slot {idx + 1} (.fdat): {opt.Name}");
                IsLockerPickerOpen = false;
                return;
            }
        }

        if (_ueParse.Provider is null)
        {
            ShowToast($"'{opt.Name}' is not in the loaded .fdat pack (no live game mounted).");
            return;
        }
        ShowToast($"Loading {opt.Name}...");
        try
        {
            if (mode == "sidekick")
            {
                var (_, sEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                    AppServices.Services.GetRequiredService<ExportService>(), Settings, _ueParse.Provider, opt.Id, EExportType.SideKick, ActiveSidekickStyle);
                var sAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(_ueParse.Provider, opt.Id);
                if (sEx is { Length: > 0 })
                {
                    ReplaceStagedExports("LobbyCompanionRoot", sEx, BlueprintActor.GetLobbyCompanionStageOffset(_activeLobbySceneName), BlueprintActor.Winterfest4410Stage.CompanionYawDeg, sAnim, isPrimaryCharacter: false);
                    ActiveSidekickId = opt.Id;
                    ActiveSidekickName = opt.Id.Equals("Companion_SitPlant", StringComparison.OrdinalIgnoreCase) ? "Bonesy" : opt.Name;
                    _ = RefreshSidekickStylesAsync(opt.Id);
                    var sIcon = await LobbyCosmeticHelper.LoadItemIconBitmapAsync(_ueParse.Provider, opt.Id, 192);
                    if (sIcon is not null) SidekickIconBitmap = sIcon;
                    MarkQuestDone("Equip Sidekick");
                    ShowToast($"Sidekick: {ActiveSidekickName} ({ActiveSidekickStyle})");
                }
            }
            else if (mode == "outfit")
            {
                var (_, cEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                    AppServices.Services.GetRequiredService<ExportService>(), Settings, _ueParse.Provider, opt.Id, EExportType.Outfit);
                if (cEx is { Length: > 0 })
                {
                    var isMale = opt.Id.Contains("_M_", StringComparison.OrdinalIgnoreCase) || opt.Id.Contains("Male", StringComparison.OrdinalIgnoreCase);
                    var activePose = SelectedLobbyPose?.Montage
                        ?? (isMale ? _ueParse.MaleLobbyMontages.FirstOrDefault() : _ueParse.FemaleLobbyMontages.FirstOrDefault());
                    ReplaceStagedExports("LobbyCharacterRoot", cEx, BlueprintActor.GetLobbyCharacterStageOffset(_activeLobbySceneName), 0f, activePose, isPrimaryCharacter: true);
                    ActiveOutfitId = opt.Id;
                    ActiveOutfitName = opt.Name.ToUpperInvariant();
                    _ = RefreshOutfitStyleCountAsync(opt.Id);
                    var cIcon = await LobbyCosmeticHelper.LoadItemIconBitmapAsync(_ueParse.Provider, opt.Id, 192);
                    if (cIcon is not null) OutfitIconBitmap = cIcon;
                    MarkQuestDone("Swap Live Outfit");
                    ShowToast($"Outfit: {opt.Name}");
                }
            }
            else if (mode == "emote")
            {
                var idx = Math.Clamp(SelectedEmoteSlotIndex, 0, 7);
                if (opt.Id.StartsWith("POSE:", StringComparison.OrdinalIgnoreCase))
                {
                    var label = opt.Name;
                    var localMatch = LobbyPoses.FirstOrDefault(p => CleanPoseLabel(p.Label).Equals(label, StringComparison.OrdinalIgnoreCase))?.Montage;
                    _persistedWheelSlots[idx] = new PersistedEmoteWheelSlot(idx, null, label, null);
                    PersistEmoteWheel();
                    RefreshEmoteWheel();
                    if (localMatch is not null) ApplyAnimation(localMatch);
                    ShowToast($"Slot {idx + 1}: {label}");
                }
                else
                {
                    _persistedWheelSlots[idx] = new PersistedEmoteWheelSlot(idx, opt.Id, opt.Name, opt.IconPath);
                    PersistEmoteWheel();
                    RefreshEmoteWheel();
                    var isFemale = ActiveOutfitId.Contains("_F_", StringComparison.OrdinalIgnoreCase) || !ActiveOutfitId.Contains("_M_", StringComparison.OrdinalIgnoreCase);
                    var montage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(_ueParse.Provider, opt.Id, isFemale);
                    if (montage is not null)
                    {
                        ApplyAnimation(montage);
                        MarkQuestDone("Play Lobby Pose");
                    }
                    ShowToast($"Slot {idx + 1}: {opt.Name}");
                }
            }
            else if (mode == "loadingscreen")
            {
                var bp = PreviewRoot?.Children.OfType<BlueprintActor>().FirstOrDefault();
                if (bp is null)
                {
                    ShowToast("No active 3D Lobby backplate to swap");
                }
                else
                {
                    var lsTexObj = await LobbyCosmeticHelper.LoadLoadingScreenTextureAsync(_ueParse.Provider, opt.Id);
                    if (lsTexObj is null)
                    {
                        ShowToast($"No image found for {opt.Name}");
                    }
                    else
                    {
                        Context?.EnqueueCommand(() =>
                        {
                            var glTex = TextureCache.GetOrCreate(lsTexObj, 2048);
                            if (glTex is not null)
                                bp.SetCustomBackplateTexture(glTex, opt.Name);
                        });
                        ShowToast($"Loading screen: {opt.Name}");
                    }
                }
            }
            else if (mode == "car")
            {
                ActiveCarBodyLabel = opt.Name;
                ShowToast($"Selected vehicle: {opt.Name}");
            }
            else if (mode == "wrap")
            {
                ActiveWrapLabel = opt.Name;
                var wIcon = await LobbyCosmeticHelper.LoadItemIconBitmapAsync(_ueParse.Provider, opt.Id, 160);
                if (wIcon is not null) WrapIconBitmap = wIcon;
                ShowToast($"Wrap: {opt.Name}");
            }
            else if (mode == "aura")
            {
                ActiveAuraLabel = opt.Name;
                var aIcon = await LobbyCosmeticHelper.LoadItemIconBitmapAsync(_ueParse.Provider, opt.Id, 160);
                if (aIcon is not null) AuraIconBitmap = aIcon;
                ShowToast($"Aura: {opt.Name}");
            }
            else if (mode == "instrument")
            {
                ActiveInstrumentLabel = opt.Name;
                var iIcon = await LobbyCosmeticHelper.LoadItemIconBitmapAsync(_ueParse.Provider, opt.Id, 160);
                if (iIcon is not null) InstrumentIconBitmap = iIcon;
                ShowToast($"Instrument: {opt.Name}");
            }
            else if (mode == "jamtrack")
            {
                ActiveJamTrackLabel = opt.Name;
                ShowToast($"Jam Track: {opt.Name}");
            }
            else
            {
                var icon = await LobbyCosmeticHelper.LoadItemIconBitmapAsync(_ueParse.Provider, opt.Id, 160);
                switch (mode)
                {
                    case "backpack":
                        if (icon is not null) BackBlingIconBitmap = icon;
                        ActiveBackBlingId = opt.Id;
                        ActiveBackBlingLabel = opt.Name;
                        _ = RefreshSlotStyleCountAsync("backbling", opt.Id);
                        await AttachCosmeticToLobbyCharacterAsync("LobbyBackpackAttach", opt.Id, EExportType.Backpack, "backpack", GetActiveStyleSelection(opt.Id));
                        break;
                    case "pickaxe":
                        if (icon is not null) PickaxeIconBitmap = icon;
                        ActivePickaxeId = opt.Id;
                        ActivePickaxeLabel = opt.Name;
                        _ = RefreshSlotStyleCountAsync("pickaxe", opt.Id);
                        await AttachCosmeticToLobbyCharacterAsync("LobbyPickaxeAttach", opt.Id, EExportType.Pickaxe, "weapon_r", GetActiveStyleSelection(opt.Id));
                        break;
                    case "glider":
                        if (icon is not null) GliderIconBitmap = icon;
                        ActiveGliderLabel = opt.Name;
                        break;
                    case "kicks":
                        if (icon is not null) KicksIconBitmap = icon;
                        ActiveKicksId = opt.Id;
                        ActiveKicksLabel = opt.Name;
                        await AttachKicksToLobbyCharacterAsync(opt.Id);
                        break;
                }
                ShowToast(mode is "backpack" or "pickaxe" or "kicks" ? $"Equipped 3D: {opt.Name}" : $"Slot icon: {opt.Name}");
            }
            IsLockerPickerOpen = false;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Locker selection failed for {Id}", opt.Id);
            ShowToast($"Load failed: {ex.Message}");
        }
    }

    private void RemoveNamedActor(string tag)
    {
        if (_attachedSocketHandlers.TryGetValue(tag, out var prev))
        {
            prev.Renderer.AfterAnimationUpdate -= prev.Handler;
            _attachedSocketHandlers.Remove(tag);
        }
        foreach (var old in PreviewRoot.Children.Where(c => c.Name == tag || c.Components.Any(x => x.Name == tag)).ToArray())
        {
            RemoveDescendantSkeletalRefs(old);
            PreviewRoot.Children.Remove(old);
            DestroyActorTree(old);
        }
        if (_primarySkeletalActor is { } primOld)
        {
            foreach (var old in primOld.Children.Where(c => c.Name == tag || c.Components.Any(x => x.Name == tag)).ToArray())
            {
                RemoveDescendantSkeletalRefs(old);
                primOld.Children.Remove(old);
                DestroyActorTree(old);
            }
        }
    }

    private async Task ClearLockerSlotAsync(string mode)
    {
        var prov = _ueParse.Provider;
        switch (mode)
        {
            case "sidekick":
                Context?.EnqueueCommand(() => RemoveNamedActor("LobbyCompanionRoot"));
                ActiveSidekickId = string.Empty;
                ActiveSidekickName = "None";
                ActiveSidekickStyle = string.Empty;
                SidekickIconBitmap = null;
                HasMultipleSidekickStyles = false;
                _activeSidekickStylesList = [];
                ShowToast("Sidekick cleared");
                break;
            case "backpack":
                Context?.EnqueueCommand(() => RemoveNamedActor("LobbyBackpackAttach"));
                ActiveBackBlingId = string.Empty;
                ActiveBackBlingLabel = "BACK BLING";
                HasMultipleBackBlingStyles = false;
                BackBlingIconBitmap = prov is not null
                    ? await LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Backbling", "T_Icon_Backpack"], 128)
                    : null;
                ShowToast("Back Bling cleared");
                break;
            case "pickaxe":
                Context?.EnqueueCommand(() => RemoveNamedActor("LobbyPickaxeAttach"));
                ActivePickaxeId = string.Empty;
                ActivePickaxeLabel = "PICKAXE";
                HasMultiplePickaxeStyles = false;
                PickaxeIconBitmap = prov is not null
                    ? await LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Pickaxe", "T-Icon-Pickaxe-Default"], 128)
                    : null;
                ShowToast("Pickaxe cleared");
                break;
            case "kicks":
                Context?.EnqueueCommand(() => RemoveNamedActor("LobbyKicksAttach"));
                ActiveKicksId = string.Empty;
                ActiveKicksLabel = "KICKS";
                KicksIconBitmap = prov is not null
                    ? await LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Shoe", "T_Icon_Shoe"], 128)
                    : null;
                ShowToast("Kicks cleared");
                break;
            case "glider":
                ActiveGliderLabel = "GLIDER";
                GliderIconBitmap = prov is not null
                    ? await LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Glider", "T-Icon-Glider-Default"], 128)
                    : null;
                ShowToast("Glider cleared");
                break;
            case "wrap":
                ActiveWrapLabel = "WRAP";
                WrapIconBitmap = null;
                ShowToast("Wrap cleared");
                break;
            case "aura":
                ActiveAuraLabel = "AURA";
                AuraIconBitmap = prov is not null
                    ? await LobbyCosmeticHelper.LoadUiTextureBitmapAsync(prov, ["T_UI_Empty_Aura", "T_Icon_Aura"], 128)
                    : null;
                ShowToast("Aura cleared");
                break;
            case "instrument":
                ActiveInstrumentLabel = "INSTRUMENT";
                InstrumentIconBitmap = null;
                ShowToast("Instrument cleared");
                break;
            case "jamtrack":
                ActiveJamTrackLabel = "JAM TRACK";
                ShowToast("Jam Track cleared");
                break;
            case "car":
                ActiveCarBodyLabel = "BODY";
                ShowToast("Vehicle cleared");
                break;
            case "loadingscreen":
                ResetLobbyBackground();
                break;
            case "emote":
                var idx = Math.Clamp(SelectedEmoteSlotIndex, 0, 7);
                _persistedWheelSlots[idx] = new PersistedEmoteWheelSlot(idx, null, null, null);
                PersistEmoteWheel();
                RefreshEmoteWheel();
                if (IsEmotePlaying) StopEmote();
                ShowToast($"Slot {idx + 1} cleared");
                break;
        }
    }

    private async Task AttachCosmeticToLobbyCharacterAsync(
        string tag,
        string itemId,
        EExportType exportType,
        string targetBoneName,
        IReadOnlyCollection<LobbyStyleOption>? selectedStyles = null)
    {
        if (_ueParse.Provider is null || _primarySkeletalActor?.MeshComponent is not FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent bodyComp)
            return;
        try
        {
            var (_, ex) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                AppServices.Services.GetRequiredService<ExportService>(), Settings, _ueParse.Provider, itemId, exportType,
                selectedStyles: selectedStyles);
            if (ex is not { Length: > 0 }) return;
            Context?.EnqueueCommand(() =>
            {
                if (_attachedSocketHandlers.TryGetValue(tag, out var prev))
                {
                    prev.Renderer.AfterAnimationUpdate -= prev.Handler;
                    _attachedSocketHandlers.Remove(tag);
                }
                foreach (var old in PreviewRoot.Children.Where(c => c.Name == tag).ToArray())
                {
                    RemoveDescendantSkeletalRefs(old);
                    PreviewRoot.Children.Remove(old);
                    DestroyActorTree(old);
                }
                if (_primarySkeletalActor is { } primOld)
                {
                    foreach (var old in primOld.Children.Where(c => c.Name == tag).ToArray())
                    {
                        RemoveDescendantSkeletalRefs(old);
                        primOld.Children.Remove(old);
                        DestroyActorTree(old);
                    }
                }
                ExportAttachMeta? attachMeta = null;
                foreach (var me in ex)
                {
                    foreach (var em in ResolveEffectiveMeshes(me))
                    {
                        if (em is ExportPart { Meta: ExportAttachMeta am })
                        {
                            attachMeta = am;
                            break;
                        }
                    }
                    if (attachMeta is not null) break;
                }
                var holder = new Actor(tag);
                holder.Components.Add(new FortnitePorting.Rendering.Components.SpatialComponent(tag + "_Root"));
                UObject? firstObj = null;
                UObject? primSkel = null;
                UAnimationAsset? resolved = null;
                var mc = 0;
                long tc = 0;
                var beforeAttachIdx = _skeletalActors.Count;
                SpawnStagedExports(ex, tag + "_Mesh", Vector3.Zero, 0f, null, false, ref firstObj, ref primSkel, ref resolved, ref mc, ref tc, isAttachment: true);
                var attachedNodes = PreviewRoot.Children.Where(c => c.Components.Any(x => x.Name == tag + "_Mesh")).ToArray();
                foreach (var node in attachedNodes)
                {
                    PreviewRoot.Children.Remove(node);
                    holder.Children.Add(node);
                }
                // Feed body/head collider spheres into attached capes/backblings so dynamic cloth collides with torso/legs!
                Func<IReadOnlyList<(Vector3 Center, float Radius)>> colliderProvider = () =>
                {
                    _sharedBodyColliders.Clear();
                    bodyComp.Renderer.Pose.AppendBodyColliders(bodyComp.WorldMatrix, _sharedBodyColliders);
                    return _sharedBodyColliders;
                };
                for (var si = beforeAttachIdx; si < _skeletalActors.Count; si++)
                {
                    var attActor = _skeletalActors[si];
                    attActor.SnapshotAttachInfo = new SocketAttachInfo(
                        attachMeta?.Socket,
                        targetBoneName,
                        attachMeta?.AttachToSocket ?? true,
                        tag.Contains("Backpack", StringComparison.OrdinalIgnoreCase) || exportType == EExportType.Backpack,
                        false);
                    if (attActor.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent attComp)
                        attComp.Renderer.ExternalColliderProvider = colliderProvider;
                }
                var isBackpack = tag.Contains("Backpack", StringComparison.OrdinalIgnoreCase)
                                 || exportType == EExportType.Backpack;
                string? loggedSocket = null;
                void SyncSocket()
                {
                    if (!TryResolveAttachmentTransform(
                            bodyComp.Renderer.Pose,
                            attachMeta,
                            targetBoneName,
                            isBackpack,
                            isHatOrHeadAccessory: false,
                            _activeOutfitGender,
                            _activeOutfitBodyType,
                            out var usedSocket,
                            out var boneTf))
                        return;
                    if (loggedSocket is null)
                    {
                        loggedSocket = usedSocket;
                        Log.Information("[LobbyAttach] '{Item}' -> socket='{Sock}' (meta='{Meta}', attach={AttachTo}, scale=({SX:0.00},{SY:0.00},{SZ:0.00}), pos=({PX:0.0},{PY:0.0},{PZ:0.0}))",
                            itemId, usedSocket, attachMeta?.Socket ?? "null", attachMeta?.AttachToSocket ?? true,
                            boneTf.Scale3D.X, boneTf.Scale3D.Y, boneTf.Scale3D.Z,
                            boneTf.Translation.X, boneTf.Translation.Y, boneTf.Translation.Z);
                    }
                    if (holder.RootComponent is { } rc)
                        rc.Transform = new FortnitePorting.Rendering.Core.Transform(boneTf);
                }
                SyncSocket();
                Action<float> handler = _ => SyncSocket();
                _attachedSocketHandlers[tag] = (bodyComp.Renderer, handler);
                bodyComp.Renderer.AfterAnimationUpdate += handler;
                if (_primarySkeletalActor is { } primParent)
                    primParent.Children.Add(holder);
                else
                    PreviewRoot.Children.Add(holder);
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] 3D attach failed for {Id} ({Tag})", itemId, tag);
        }
    }

    private void RemoveDescendantSkeletalRefs(Actor deadActor)
    {
        if (deadActor is MeshActor deadMa)
        {
            _skeletalActors.Remove(deadMa);
            _companionSkeletalActors.Remove(deadMa);
        }
        foreach (var ch in deadActor.Children.ToArray())
            RemoveDescendantSkeletalRefs(ch);
    }

    private async Task AttachKicksToLobbyCharacterAsync(string kicksId)
    {
        if (_ueParse.Provider is null || _primarySkeletalActor?.MeshComponent is not FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent bodyComp)
            return;
        try
        {
            var (_, ex) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                AppServices.Services.GetRequiredService<ExportService>(), Settings, _ueParse.Provider, kicksId, EExportType.Kicks);
            if (ex is not { Length: > 0 })
            {
                Log.Warning("[LobbyKicks] No meshes exported for '{Id}'", kicksId);
                return;
            }
            Context?.EnqueueCommand(() =>
            {
                RemoveNamedActor("LobbyKicksAttach");
                var holder = new Actor("LobbyKicksAttach");
                holder.Components.Add(new FortnitePorting.Rendering.Components.SpatialComponent("LobbyKicksAttach_Root"));
                UObject? firstObj = null;
                UObject? primSkel = null;
                UAnimationAsset? resolved = null;
                var mc = 0;
                long tc = 0;
                var beforeIdx = _skeletalActors.Count;
                SpawnStagedExports(ex, "LobbyKicksAttach_Mesh", Vector3.Zero, 0f, null, false, ref firstObj, ref primSkel, ref resolved, ref mc, ref tc, isAttachment: true);
                var nodes = PreviewRoot.Children.Where(c => c.Components.Any(x => x.Name == "LobbyKicksAttach_Mesh")).ToArray();
                foreach (var node in nodes)
                {
                    PreviewRoot.Children.Remove(node);
                    holder.Children.Add(node);
                }

                // Kicks CharacterParts use PartAttachedToOverride=Body and share the full humanoid skeleton (foot_l/foot_r/ball_l/ball_r)
                var shoeRenderers = new List<SkeletalMeshRenderer>();
                for (var si = beforeIdx; si < _skeletalActors.Count; si++)
                {
                    _skeletalActors[si].IsSnapshotKicks = true;
                    if (_skeletalActors[si].MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent sc)
                    {
                        sc.Renderer.Pose.GroundOffsetSource = bodyComp.Renderer.Pose;
                        sc.Renderer.Pose.LockHorizontalRootMotion = bodyComp.Renderer.Pose.LockHorizontalRootMotion;
                        if (CurrentAnimation is { } curAnim && sc.Mesh is not null)
                            sc.Renderer.Play(curAnim, sc.Mesh, loop: true);
                        else if (bodyComp.Renderer.Pose.ActiveBakedClip is { } bc)
                            sc.Renderer.PlayBaked(bc, loop: true);
                        shoeRenderers.Add(sc.Renderer);
                    }
                }
                if (shoeRenderers.Count > 0)
                {
                    // Keep shoes perfectly phase-locked with the primary body animation every frame
                    Action<float> handler = _ =>
                    {
                        var bodyTime = bodyComp.Renderer.Pose.Time;
                        var playing = bodyComp.Renderer.Pose.IsPlaying;
                        foreach (var sr in shoeRenderers)
                        {
                            if (MathF.Abs(sr.Pose.Time - bodyTime) > 0.004f)
                                sr.Pose.Seek(bodyTime);
                            sr.Pose.IsPlaying = playing;
                            sr.RefreshGroundOffsetFromSource();
                        }
                    };
                    handler(0f);
                    _attachedSocketHandlers["LobbyKicksAttach"] = (bodyComp.Renderer, handler);
                    bodyComp.Renderer.AfterAnimationUpdate += handler;
                }
                if (_primarySkeletalActor is { } primParent)
                    primParent.Children.Add(holder);
                else
                    PreviewRoot.Children.Add(holder);
                Log.Information("[LobbyKicks] Equipped '{Id}' -> {Count} skeletal shoe mesh(es)", kicksId, shoeRenderers.Count);
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyKicks] Failed attaching kicks '{Id}'", kicksId);
        }
    }

    private void ReplaceStagedExports(string rootLabel, MeshExport[] exports, Vector3 stagePos, float yawDeg, UAnimationAsset? anim, bool isPrimaryCharacter)
    {
        Context?.EnqueueCommand(() =>
        {
            if (isPrimaryCharacter && _attachedSocketHandlers.Count > 0)
            {
                foreach (var entry in _attachedSocketHandlers.Values)
                    entry.Renderer.AfterAnimationUpdate -= entry.Handler;
                _attachedSocketHandlers.Clear();
            }
            foreach (var child in PreviewRoot.Children.ToArray())
            {
                if (child.Components.Any(c => c.Name == rootLabel))
                {
                    RemoveDescendantSkeletalRefs(child);
                    PreviewRoot.Children.Remove(child);
                    DestroyActorTree(child);
                }
            }
            UObject? firstObj = null;
            UObject? primSkel = null;
            UAnimationAsset? resolvedAnim = null;
            var mc = 0;
            long tc = 0;
            SpawnStagedExports(exports, rootLabel, stagePos, yawDeg, anim, isPrimaryCharacter, ref firstObj, ref primSkel, ref resolvedAnim, ref mc, ref tc);
            if (isPrimaryCharacter)
            {
                if (resolvedAnim is not null)
                    TaskService.PostDispatcher(() => { RebuildLobbyPoses(resolvedAnim); RefreshEmoteWheel(); });
                if (!string.IsNullOrWhiteSpace(ActiveBackBlingId))
                    _ = AttachCosmeticToLobbyCharacterAsync("LobbyBackpackAttach", ActiveBackBlingId, EExportType.Backpack, "backpack", GetActiveStyleSelection(ActiveBackBlingId));
                if (!string.IsNullOrWhiteSpace(ActivePickaxeId))
                    _ = AttachCosmeticToLobbyCharacterAsync("LobbyPickaxeAttach", ActivePickaxeId, EExportType.Pickaxe, "weapon_r", GetActiveStyleSelection(ActivePickaxeId));
                if (!string.IsNullOrWhiteSpace(ActiveKicksId))
                    _ = AttachKicksToLobbyCharacterAsync(ActiveKicksId);
            }
        });
    }

    private static string GetLoadoutsPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortnitePorting");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "lobby_loadouts.json");
    }

    private void LoadSavedLoadouts()
    {
        try
        {
            var path = GetLoadoutsPath();
            if (!File.Exists(path)) return;
            var json = File.ReadAllText(path);
            var list = JsonSerializer.Deserialize<List<SavedLobbyLoadout>>(json);
            if (list is not null)
                SavedLoadouts = new ObservableCollection<SavedLobbyLoadout>(list);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Failed reading saved loadouts");
        }
    }

    private void PersistLoadouts(List<SavedLobbyLoadout> list)
    {
        var path = GetLoadoutsPath();
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
        SavedLoadouts = new ObservableCollection<SavedLobbyLoadout>(list);
    }

    [RelayCommand]
    public void SaveLoadout()
    {
        try
        {
            LoadSavedLoadouts();
            var entry = new SavedLobbyLoadout(
                $"{ActiveOutfitName} + {ActiveSidekickName}",
                ActiveOutfitId, ActiveOutfitName,
                ActiveSidekickId, ActiveSidekickName, ActiveSidekickStyle,
                DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"));
            var list = SavedLoadouts.Where(x => x.Name != entry.Name).Prepend(entry).Take(20).ToList();
            PersistLoadouts(list);
            MarkQuestDone("Save Loadout");
            ShowToast($"Saved '{entry.Name}'");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Failed saving loadout");
            ShowToast($"Save error: {ex.Message}");
        }
    }

    [RelayCommand]
    public void DeleteSavedLoadout(SavedLobbyLoadout? loadout)
    {
        if (loadout is null) return;
        try
        {
            var list = SavedLoadouts.Where(x => x.Name != loadout.Name).ToList();
            PersistLoadouts(list);
            ShowToast($"Deleted '{loadout.Name}'");
        }
        catch (Exception ex)
        {
            ShowToast($"Delete error: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task LoadSavedLoadoutAsync(SavedLobbyLoadout? loadout)
    {
        if (loadout is null) return;
        IsLoadoutsDrawerOpen = false;
        LockerPickerMode = "Outfit";
        await ApplyLockerSelectionAsync(new LobbyCatalogOption(loadout.OutfitId, loadout.OutfitName, "outfit"));
        ActiveSidekickStyle = loadout.SidekickStyle;
        LockerPickerMode = "Sidekick";
        await ApplyLockerSelectionAsync(new LobbyCatalogOption(loadout.SidekickId, loadout.SidekickName, "sidekick"));
    }
}
