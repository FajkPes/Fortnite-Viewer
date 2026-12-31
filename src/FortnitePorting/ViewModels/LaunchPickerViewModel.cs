using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FortnitePorting.Framework;
using FortnitePorting.Models.Installation;
using FortnitePorting.Services;
using FortnitePorting.ViewModels.Settings;
using FortnitePorting.Views;

namespace FortnitePorting.ViewModels;

public partial class LaunchPickerViewModel(
    SettingsService settings,
    CUE4ParseService ueParse,
    AppService app) : ViewModelBase
{
    private readonly SettingsService _settings = settings;
    private readonly CUE4ParseService _ueParse = ueParse;
    private readonly AppService _app = app;

    public InstallationSettingsViewModel Installation => _settings.Installation;
    public ObservableCollection<InstallationProfile> Profiles => _settings.Installation.Profiles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSelected))]
    [NotifyPropertyChangedFor(nameof(CanLaunchSelected))]
    private InstallationProfile? _selectedProfile;

    [ObservableProperty] private bool _canCancel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunchSelected))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    [ObservableProperty] private bool _isStatusError;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasSelectedProfile => SelectedProfile is not null;
    public bool CanDeleteSelected => SelectedProfile is not null && Profiles.Count > 1;
    public bool CanLaunchSelected => !IsBusy && SelectedProfile is not null && SelectedProfile.IsArchiveReady;

    public void Refresh(bool isInitialStartup)
    {
        CanCancel = !isInitialStartup;
        ClearStatus();

        Profiles.CollectionChanged -= OnProfilesCollectionChanged;
        Profiles.CollectionChanged += OnProfilesCollectionChanged;

        foreach (var profile in Profiles)
        {
            profile.RefreshBuildInfo();
            if (profile.IsCustom && string.IsNullOrWhiteSpace(profile.FetchVersion) && profile.BuildInfo.PreferredApiVersion is { } ver)
                profile.FetchVersion = ver;
        }

        SelectedProfile = Installation.CurrentProfile ?? Profiles.FirstOrDefault();
        OnPropertyChanged(nameof(Installation));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(CanLaunchSelected));
    }

    private void OnProfilesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (SelectedProfile is null || !Profiles.Contains(SelectedProfile))
            SelectedProfile = Installation.CurrentProfile ?? Profiles.FirstOrDefault();

        OnPropertyChanged(nameof(CanDeleteSelected));
    }

    partial void OnSelectedProfileChanging(InstallationProfile? oldValue, InstallationProfile? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnSelectedProfilePropertyChanged;
    }

    partial void OnSelectedProfileChanged(InstallationProfile? value)
    {
        if (value is not null)
        {
            value.RefreshBuildInfo();
            if (value.IsCustom && string.IsNullOrWhiteSpace(value.FetchVersion) && value.BuildInfo.PreferredApiVersion is { } ver)
                value.FetchVersion = ver;

            value.PropertyChanged += OnSelectedProfilePropertyChanged;
        }

        OnPropertyChanged(nameof(CanLaunchSelected));
    }

    private void OnSelectedProfilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(InstallationProfile.IsArchiveReady):
            case nameof(InstallationProfile.FortniteVersion):
            case nameof(InstallationProfile.ArchiveDirectory):
            case nameof(InstallationProfile.UseMappingsFile):
            case nameof(InstallationProfile.MappingsFile):
                OnPropertyChanged(nameof(CanLaunchSelected));
                break;
        }
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }

    private void ClearStatus()
    {
        StatusMessage = string.Empty;
        IsStatusError = false;
    }

    [RelayCommand]
    public async Task AddGameFolder()
    {
        var pickedFolder = await _app.BrowseFolderDialog();
        if (string.IsNullOrWhiteSpace(pickedFolder))
            return;

        ClearStatus();

        var detected = FortniteBuildDetector.DetectBuildInfo(pickedFolder);
        if (!detected.DirectoryExists || !detected.HasArchiveFiles)
        {
            SetStatus($"No valid Fortnite archive files (.pak/.utoc/.ucas) were found in \"{detected.NormalizedPaksPath}\".", isError: true);
            return;
        }

        var existing = Profiles.FirstOrDefault(p =>
            p.FortniteVersion is not EFortniteVersion.LatestOnDemand
            && FortniteBuildDetector.PathsEqual(p.ArchiveDirectory, detected.NormalizedPaksPath));

        if (existing is not null)
        {
            SelectedProfile = existing;
            SetStatus($"Selected existing profile \"{existing.ProfileName}\".", isError: false);
            return;
        }

        var launcherPaths = await FortniteBuildDetector.FindEpicLauncherArchiveDirectoriesAsync();
        var isActiveLauncherInstall = launcherPaths.Any(lp => FortniteBuildDetector.PathsEqual(lp, detected.NormalizedPaksPath));

        var baseName = detected.SuggestedProfileName;
        var profileName = EnsureUniqueProfileName(baseName);

        var profile = new InstallationProfile
        {
            ProfileName = profileName,
            FortniteVersion = isActiveLauncherInstall ? EFortniteVersion.LatestInstalled : EFortniteVersion.Custom,
            ArchiveDirectory = detected.NormalizedPaksPath,
            UnrealVersion = detected.SuggestedUnrealVersion,
            FetchVersion = detected.PreferredApiVersion ?? string.Empty,
            IsSelected = Profiles.Count == 0
        };

        Profiles.Add(profile);
        SelectedProfile = profile;
        AppSettings.Save();

        if (profile.IsCustom)
        {
            await ResolveKeysAndMappingsAsync(profile, detected);
        }
        else
        {
            SetStatus($"Added \"{profile.ProfileName}\" ({detected.DisplayVersionLabel}) as Latest (Installed).", isError: false);
        }
    }

    [RelayCommand]
    public async Task FetchKeysAndMappings()
    {
        if (SelectedProfile is null || !SelectedProfile.IsCustom)
            return;

        var detected = SelectedProfile.BuildInfo;
        await ResolveKeysAndMappingsAsync(SelectedProfile, detected, explicitOverride: SelectedProfile.FetchVersion);
    }

    private async Task ResolveKeysAndMappingsAsync(InstallationProfile profile, DetectedFortniteBuild detected, string? explicitOverride = null)
    {
        IsBusy = true;
        try
        {
            var candidates = new[]
                {
                    explicitOverride?.Trim(),
                    detected.CloudVersion?.Trim(),
                    detected.BuildVersion?.Trim()
                }
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var version in candidates)
            {
                var (success, message) = await profile.TryFetchVersionDataAsync(version, showNotifications: false);
                if (success)
                {
                    profile.FetchVersion = version!;
                    AppSettings.Save();
                    SetStatus(message, isError: false);
                    return;
                }
            }

            var localUsmap = FortniteBuildDetector.FindMatchingLocalMappings(
                _app.DataFolder,
                explicitOverride,
                detected.BuildVersion,
                detected.CloudVersion);

            if (!string.IsNullOrWhiteSpace(localUsmap))
            {
                profile.MappingsFile = localUsmap;
                profile.UseMappingsFile = true;
                AppSettings.Save();
                SetStatus(
                    $"API keys unavailable for this build; attached local mappings \"{Path.GetFileName(localUsmap)}\". Verify Main Key if archives are encrypted.",
                    isError: false);
            }
            else
            {
                var tried = candidates.Length > 0 ? string.Join(" / ", candidates) : "specified version";
                SetStatus(
                    $"Could not auto-fetch keys/mappings for {tried}. Select a .usmap file manually or adjust the version number and click Fetch.",
                    isError: true);
            }
        }
        finally
        {
            IsBusy = false;
            profile.RefreshBuildInfo();
            OnPropertyChanged(nameof(CanLaunchSelected));
        }
    }

    [RelayCommand]
    public async Task BrowseSelectedFolder()
    {
        if (SelectedProfile is null)
            return;

        await SelectedProfile.BrowseArchivePath();
        SelectedProfile.RefreshBuildInfo();

        if (SelectedProfile.IsCustom && SelectedProfile.BuildInfo.PreferredApiVersion is { } ver)
            SelectedProfile.FetchVersion = ver;
    }

    [RelayCommand]
    public async Task BrowseSelectedMappings()
    {
        if (SelectedProfile is null)
            return;

        await SelectedProfile.BrowseMappingsFile();
        SelectedProfile.RefreshBuildInfo();
    }

    [RelayCommand]
    public async Task DuplicateSelected()
    {
        if (SelectedProfile is null)
            return;

        await Installation.DuplicateProfile(SelectedProfile);
        if (Installation.SelectedEditProfile is { } duplicated)
            SelectedProfile = duplicated;
    }

    [RelayCommand]
    public async Task DeleteSelected()
    {
        if (SelectedProfile is null || !Installation.CanRemoveProfiles)
            return;

        var target = SelectedProfile;
        await Installation.RemoveProfile(target);
        if (!Profiles.Contains(target))
            SelectedProfile = Installation.CurrentProfile ?? Profiles.FirstOrDefault();
    }

    [RelayCommand]
    public void OpenAppSettings()
    {
        AppWM.OpenSettings();
    }

    [RelayCommand]
    public void Cancel()
    {
        if (!CanCancel)
            return;

        AppWM.CloseLaunchPicker();
    }

    [RelayCommand]
    public async Task StartOffline()
    {
        if (IsBusy) return;
        ClearStatus();

        var offlineProfile = Profiles.FirstOrDefault(p => p.FortniteVersion is EFortniteVersion.None);
        if (offlineProfile is null)
        {
            offlineProfile = new InstallationProfile
            {
                ProfileName = EnsureUniqueProfileName("Offline (.fpmap)"),
                FortniteVersion = EFortniteVersion.None,
                ArchiveDirectory = string.Empty
            };
            Profiles.Add(offlineProfile);
        }

        SelectedProfile = offlineProfile;
        Installation.SelectProfile(offlineProfile);
        AppSettings.Save();
        AppWM.CloseLaunchPicker();

        await _app.ReloadInstallationAsync();
        Navigation.App.Open<GameView>();
    }

    [RelayCommand]
    public async Task LaunchSelected()
    {
        if (SelectedProfile is not { } profile || IsBusy)
            return;

        ClearStatus();
        profile.RefreshBuildInfo();

        if (!profile.IsArchiveReady)
        {
            SetStatus($"Archive folder is missing or contains no game files: \"{profile.ArchiveDirectory}\".", isError: true);
            return;
        }

        if (profile.IsCustom && profile.UseMappingsFile && !profile.HasValidMappings)
        {
            SetStatus("Mappings file is enabled but does not exist on disk. Select a valid .usmap file or uncheck Mappings.", isError: true);
            return;
        }

        if (profile.IsOffline)
        {
            Installation.SelectProfile(profile);
            AppSettings.Save();
            AppWM.CloseLaunchPicker();
            await _app.ReloadInstallationAsync();
            Navigation.App.Open<GameView>();
            return;
        }

        Installation.SelectProfile(profile);
        AppSettings.Save();
        AppWM.CloseLaunchPicker();

        var alreadyLoadedOrActive = _ueParse.FinishedLoading || _ueParse.IsLoading || _ueParse.IsOfflineMode || _ueParse.Provider is not null;
        Navigation.App.Open<HomeView>();

        if (alreadyLoadedOrActive)
        {
            await _app.ReloadInstallationAsync();
        }
        else
        {
            _ = _ueParse.LoadCoreSessionAsync();
        }
    }

    private string EnsureUniqueProfileName(string baseName)
    {
        var candidate = baseName;
        var suffix = 2;
        while (Profiles.Any(p => string.Equals(p.ProfileName, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName} ({suffix++})";
        }
        return candidate;
    }
}
