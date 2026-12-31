using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FortnitePorting.Application;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Services;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FortnitePorting.WindowModels;

public sealed class LobbyStyleChannelGroup(string channelName, ObservableCollection<LobbyStyleOption> options)
{
    public string ChannelName { get; } = channelName;
    public ObservableCollection<LobbyStyleOption> Options { get; } = options;
}

public partial class ModelPreviewWindowModel
{
    [ObservableProperty] private bool _isStylePickerOpen;
    [ObservableProperty] private string _stylePickerTitle = string.Empty;
    [ObservableProperty] private string _stylePickerTargetMode = "outfit";
    [ObservableProperty] private string _stylePickerTargetId = string.Empty;
    [ObservableProperty] private ObservableCollection<LobbyStyleChannelGroup> _stylePickerChannels = [];
    [ObservableProperty] private bool _hasMultipleOutfitStyles;
    [ObservableProperty] private int _activeOutfitStyleCount;

    private readonly Dictionary<string, Dictionary<string, LobbyStyleOption>> _selectedStylesByItem = new(StringComparer.OrdinalIgnoreCase);

    [RelayCommand] public void CloseStylePicker() => IsStylePickerOpen = false;

    private List<LobbyStyleOption>? GetActiveStyleSelection(string itemId) =>
        !string.IsNullOrWhiteSpace(itemId) && _selectedStylesByItem.TryGetValue(itemId, out var map) && map.Count > 0
            ? map.Values.ToList()
            : null;

    [RelayCommand]
    public async Task OpenStylePickerAsync(string targetMode)
    {
        if (_ueParse.Provider is not { } prov) return;
        var mode = string.IsNullOrWhiteSpace(targetMode) ? "outfit" : targetMode.Trim().ToLowerInvariant();
        var (itemId, displayTitle) = mode switch
        {
            "sidekick" => (ActiveSidekickId, ActiveSidekickName),
            "backbling" => (ActiveBackBlingId, ActiveBackBlingLabel),
            "pickaxe" => (ActivePickaxeId, ActivePickaxeLabel),
            _ => (ActiveOutfitId, ActiveOutfitName)
        };
        if (string.IsNullOrWhiteSpace(itemId)) return;

        IsLockerPickerOpen = false;
        IsLoadoutsDrawerOpen = false;
        IsEmoteWheelOpen = false;
        IsChatOpen = false;
        StylePickerTargetMode = mode;
        StylePickerTargetId = itemId;
        StylePickerTitle = displayTitle;

        try
        {
            var key = LobbyCosmeticHelper.FindAssetKey(prov, itemId);
            if (key is null)
            {
                ShowToast($"No styles found for {displayTitle}");
                return;
            }
            var pkg = await prov.LoadPackageAsync(key[..^7]);
            var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase));
            if (obj is null)
            {
                ShowToast($"No style definition for {displayTitle}");
                return;
            }

            var rawOptions = LobbyCosmeticHelper.GetStyleOptions(obj);
            if (rawOptions.Count == 0)
            {
                ShowToast($"{displayTitle} has no alternate styles");
                return;
            }

            if (!_selectedStylesByItem.TryGetValue(itemId, out var activeByChannel))
            {
                activeByChannel = new Dictionary<string, LobbyStyleOption>(StringComparer.OrdinalIgnoreCase);
                _selectedStylesByItem[itemId] = activeByChannel;
            }

            var groups = new ObservableCollection<LobbyStyleChannelGroup>();
            foreach (var grp in rawOptions.GroupBy(o => o.Channel, StringComparer.OrdinalIgnoreCase))
            {
                var list = new ObservableCollection<LobbyStyleOption>(grp);
                var chosen = activeByChannel.TryGetValue(grp.Key, out var prev) ? prev.Name : null;
                var matchedAny = false;
                foreach (var opt in list)
                {
                    if (chosen is not null && opt.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase))
                    {
                        opt.IsSelected = true;
                        matchedAny = true;
                    }
                }
                if (!matchedAny && list.Count > 0)
                    list[0].IsSelected = true;
                groups.Add(new LobbyStyleChannelGroup(grp.Key.ToUpperInvariant(), list));
            }

            StylePickerChannels = groups;
            IsStylePickerOpen = true;
            LoadStyleOptionIconsInBackground(rawOptions);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Failed opening style picker for {Id}", itemId);
            ShowToast($"Styles error: {ex.Message}");
        }
    }

    private void LoadStyleOptionIconsInBackground(IEnumerable<LobbyStyleOption> options)
    {
        if (_ueParse.Provider is not { } prov) return;
        foreach (var opt in options)
        {
            var captured = opt;
            _ = Task.Run(async () =>
            {
                var bmp = captured.PreviewTexture is not null
                    ? LobbyCosmeticHelper.DecodeStylePreviewBitmap(captured.PreviewTexture, 112)
                    : !string.IsNullOrWhiteSpace(captured.PreviewPath)
                        ? await LobbyCosmeticHelper.LoadIconByPathAsync(prov, captured.PreviewPath, null, 112).ConfigureAwait(false)
                        : null;
                if (bmp is not null)
                    TaskService.PostDispatcher(() => captured.Icon = bmp);
            });
        }
    }

    [RelayCommand]
    public async Task SelectLobbyStyleOptionAsync(LobbyStyleOption? option)
    {
        if (option is null || _ueParse.Provider is not { } prov) return;
        var itemId = StylePickerTargetId;
        if (string.IsNullOrWhiteSpace(itemId)) return;

        foreach (var grp in StylePickerChannels)
        {
            if (!grp.ChannelName.Equals(option.Channel, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var item in grp.Options)
                item.IsSelected = ReferenceEquals(item, option);
        }

        if (!_selectedStylesByItem.TryGetValue(itemId, out var map))
        {
            map = new Dictionary<string, LobbyStyleOption>(StringComparer.OrdinalIgnoreCase);
            _selectedStylesByItem[itemId] = map;
        }
        map[option.Channel] = option;

        var activeList = map.Values.ToList();
        ShowToast($"Applying style: {option.Name}...");
        try
        {
            if (StylePickerTargetMode == "sidekick")
            {
                ActiveSidekickStyle = option.Name;
                var (_, sEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                    AppServices.Services.GetRequiredService<ExportService>(), Settings, prov, itemId, EExportType.SideKick,
                    preferredStyleName: option.Name, selectedStyles: activeList);
                var sAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(prov, itemId);
                if (sEx is { Length: > 0 })
                    ReplaceStagedExports("LobbyCompanionRoot", sEx, BlueprintActor.GetLobbyCompanionStageOffset(_activeLobbySceneName), BlueprintActor.Winterfest4410Stage.CompanionYawDeg, sAnim, isPrimaryCharacter: false);
            }
            else if (StylePickerTargetMode == "backbling")
            {
                await AttachCosmeticToLobbyCharacterAsync("LobbyBackpackAttach", itemId, EExportType.Backpack, "backpack", activeList);
            }
            else if (StylePickerTargetMode == "pickaxe")
            {
                await AttachCosmeticToLobbyCharacterAsync("LobbyPickaxeAttach", itemId, EExportType.Pickaxe, "weapon_r", activeList);
            }
            else
            {
                var (_, cEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                    AppServices.Services.GetRequiredService<ExportService>(), Settings, prov, itemId, EExportType.Outfit,
                    preferredStyleName: option.Name, selectedStyles: activeList);
                if (cEx is { Length: > 0 })
                {
                    var isMale = itemId.Contains("_M_", StringComparison.OrdinalIgnoreCase) || itemId.Contains("Male", StringComparison.OrdinalIgnoreCase);
                    var activePose = SelectedLobbyPose?.Montage
                        ?? (isMale ? _ueParse.MaleLobbyMontages.FirstOrDefault() : _ueParse.FemaleLobbyMontages.FirstOrDefault());
                    ReplaceStagedExports("LobbyCharacterRoot", cEx, BlueprintActor.GetLobbyCharacterStageOffset(_activeLobbySceneName), 0f, activePose, isPrimaryCharacter: true);
                }
            }
            ShowToast($"Style: {option.Name}");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LobbyUI] Failed applying style {Style} on {Id}", option.Name, itemId);
            ShowToast($"Style error: {ex.Message}");
        }
    }

    private Task RefreshOutfitStyleCountAsync(string outfitId) => RefreshSlotStyleCountAsync("outfit", outfitId);

    private async Task RefreshSlotStyleCountAsync(string targetMode, string itemId)
    {
        var mode = targetMode.Trim().ToLowerInvariant();
        if (mode == "outfit") { HasMultipleOutfitStyles = false; ActiveOutfitStyleCount = 0; }
        else if (mode == "backbling") HasMultipleBackBlingStyles = false;
        else if (mode == "pickaxe") HasMultiplePickaxeStyles = false;

        if (_ueParse.Provider is not { } prov || string.IsNullOrWhiteSpace(itemId)) return;
        try
        {
            var key = LobbyCosmeticHelper.FindAssetKey(prov, itemId);
            if (key is null) return;
            var pkg = await prov.LoadPackageAsync(key[..^7]);
            var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase));
            if (obj is null) return;
            var count = LobbyCosmeticHelper.GetStyleOptions(obj).Count;
            await TaskService.RunDispatcherAsync(() =>
            {
                if (mode == "outfit") { ActiveOutfitStyleCount = count; HasMultipleOutfitStyles = count > 1; }
                else if (mode == "backbling") HasMultipleBackBlingStyles = count > 1;
                else if (mode == "pickaxe") HasMultiplePickaxeStyles = count > 1;
            });
        }
        catch { }
    }
}
