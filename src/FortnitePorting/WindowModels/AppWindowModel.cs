using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Framework;
using FortnitePorting.Models.API.Responses;
using FortnitePorting.Models.Information;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Services;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.Views;
using FortnitePorting.Windows;
using Serilog;

namespace FortnitePorting.WindowModels;

public partial class AppWindowModel(
    InfoService info,
    SettingsService settings,
    SupabaseService supabase,
    CUE4ParseService ueParse,
    BlackHoleService blackHole,
    ChatService chat,
    APIService api,
    AppService app) : WindowModelBase
{
    [ObservableProperty] private InfoService _info = info;
    [ObservableProperty] private SettingsService _settings = settings;
    [ObservableProperty] private SupabaseService _supaBase = supabase;
    [ObservableProperty] private CUE4ParseService _UEParse = ueParse;
    [ObservableProperty] private BlackHoleService _blackHole = blackHole;
    [ObservableProperty] private ChatService _chat = chat;

    private readonly APIService _api = api;
    private readonly AppService _app = app;

    [ObservableProperty] private int _chatNotifications;
    [ObservableProperty] private SetupView? _setupViewContent;
    [ObservableProperty] private LaunchPickerView? _launchPickerViewContent;
    [ObservableProperty] private SettingsView? _settingsViewContent;
    [ObservableProperty] private bool _isLaunchPickerOpen;
    [ObservableProperty] private bool _isSettingsOpen;
    [ObservableProperty] private RepositoryVersion? _updateVersion;
    [ObservableProperty] private BroadcastResponse[] _broadcasts = [];

    private const string PORTLE_URL = "https://cdn.fortniteporting.app/portle/Portle.exe";

    public override async Task Initialize()
    {
        if (!_settings.Installation.FinishedSetup)
        {
            await TaskService.RunDispatcherAsync(() =>
            {
                SetupViewContent = new SetupView();
            });
        }

        var broadcastResponse = await _api.FortnitePorting.Broadcasts();
        if (broadcastResponse?.Entries is { } entries)
        {
            foreach (var broadcast in entries)
            {
                if (!broadcast.IsEnabled)
                    continue;

                var satisfiesMaxVersion = broadcast.MaxVersion is null || Globals.Version <= broadcast.MaxVersion;
                var satisfiesMinVersion = broadcast.MinVersion is null || Globals.Version >= broadcast.MinVersion;

                if (satisfiesMaxVersion && satisfiesMinVersion)
                    _info.Broadcast(broadcast);
            }
        }

        await CheckForUpdate();
    }

    [RelayCommand]
    public async Task UnloadOtherTabs()
    {
        var beforeMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        var unloaded = new List<string>();

        if (!Navigation.App.IsTabOpen<FilesView>())
        {
            Files.CancelLoading();
            FilesVM.Reset();
            Files.Reset();
            unloaded.Add("Files");
        }

        if (!Navigation.App.IsTabOpen<MapView>())
        {
            MapVM.Reset();
            unloaded.Add("Maps");
        }

        if (!Navigation.App.IsTabOpen<AssetsView>())
        {
            AssetLoading.Reset();
            unloaded.Add("Assets");
        }

        if (WindowManager.FindOpen<ModelPreviewWindow>() is null)
        {
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerBlueprintCaches();
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
            StaticMeshGeometryCache.Clear();
            TextureCache.Clear();
            MaterialCache.Clear();
        }

        await Task.Run(ModelPreviewWindowModel.TrimWorkingSet);

        var afterMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        var freedMb = Math.Max(0, beforeMb - afterMb);
        _info.Message("Memory Cleaned",
            $"Unloaded: {(unloaded.Count > 0 ? string.Join(", ", unloaded) : "caches")} • Freed ~{freedMb} MB (Now {afterMb} MB)");
    }

    [RelayCommand]
    public Task Update()
    {
        // Auto-updater / Portle overwrite is permanently disabled in custom FortniteViewer builds.
        _info.Message("Updates Disabled", "Automatic updates are disabled to protect custom FortniteViewer modifications.");
        return Task.CompletedTask;
    }

    public Task CheckForUpdate()
    {
        // Permanently disabled so stock FortnitePorting can never overwrite this custom build.
        return Task.CompletedTask;
    }

    [RelayCommand]
    public void OpenLaunchPicker(bool isInitialStartup = false)
    {
        TaskService.RunDispatcher(() =>
        {
            LaunchPickerViewContent ??= new LaunchPickerView();
            LaunchPickerViewContent.PickerViewModel.Refresh(isInitialStartup);
            IsLaunchPickerOpen = true;
        });
    }

    [RelayCommand]
    public void SwitchInstallation()
    {
        OpenLaunchPicker(isInitialStartup: false);
    }

    public void CloseLaunchPicker()
    {
        TaskService.RunDispatcher(() => IsLaunchPickerOpen = false);
    }

    [RelayCommand]
    public void OpenSettings()
    {
        TaskService.RunDispatcher(() =>
        {
            SettingsViewContent ??= new SettingsView();
            IsSettingsOpen = true;
        });
    }

    [RelayCommand]
    public void CloseSettings()
    {
        TaskService.RunDispatcher(() =>
        {
            IsSettingsOpen = false;
            if (IsLaunchPickerOpen)
                LaunchPickerViewContent?.PickerViewModel.Refresh(LaunchPickerViewContent.PickerViewModel.CanCancel == false);
        });
    }
}