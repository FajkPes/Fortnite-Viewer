using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Utils;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Models.CUE4Parse;
using FortnitePorting.Services;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.Validators;
using Newtonsoft.Json;

namespace FortnitePorting.Models.Installation;

public partial class InstallationProfile : ObservableValidator
{
    [ObservableProperty] private string _profileName = "Unnammed";
    
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArchiveDirectoryEnabled))]
    [NotifyPropertyChangedFor(nameof(UnrealVersionEnabled))]
    [NotifyPropertyChangedFor(nameof(EncryptionKeyEnabled))]
    [NotifyPropertyChangedFor(nameof(MappingsFileEnabled))]
    [NotifyPropertyChangedFor(nameof(TextureStreamingEnabled))]
    [NotifyPropertyChangedFor(nameof(LoadInstalledBundlesEnabled))]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    [NotifyPropertyChangedFor(nameof(IsOffline))]
    private EFortniteVersion _fortniteVersion = EFortniteVersion.LatestInstalled;
    
    [NotifyDataErrorInfo]
    [ArchiveDirectory(canValidateProperty: nameof(ArchiveDirectoryEnabled))]
    [ObservableProperty] private string _archiveDirectory = string.Empty;
    
    [ObservableProperty] private EGame _unrealVersion = EGame.GAME_UE6_0;
    
    [NotifyDataErrorInfo]
    [EncryptionKey(canValidateProperty: nameof(EncryptionKeyEnabled))]
    [ObservableProperty] 
    private FileEncryptionKey _mainKey = FileEncryptionKey.Empty;
    
    [ObservableProperty] private ObservableCollection<FileEncryptionKey> _extraKeys = [];

    [NotifyPropertyChangedFor(nameof(CanFetchVersion))]
    [ObservableProperty] [property: JsonIgnore]
    private string _fetchVersion = string.Empty;
    
    [ObservableProperty] 
    [NotifyPropertyChangedFor(nameof(MappingsFileEnabled))]
    private bool _useMappingsFile;
    
    [ObservableProperty] private string _mappingsFile = string.Empty;
    
    [ObservableProperty] private ELanguage _gameLanguage = ELanguage.English;
    [ObservableProperty] private bool _useTextureStreaming = true;
    [ObservableProperty] private bool _loadInstalledBundles = true;
    [ObservableProperty] private bool _loadNaniteData = true;

    [ObservableProperty] private bool _isSelected;

    [JsonIgnore] public bool IsCustom => FortniteVersion is EFortniteVersion.Custom;
    [JsonIgnore] public bool IsOffline => FortniteVersion is EFortniteVersion.None;
    [JsonIgnore] public bool ArchiveDirectoryEnabled => FortniteVersion is not EFortniteVersion.LatestOnDemand and not EFortniteVersion.None;
    [JsonIgnore] public bool UnrealVersionEnabled => IsCustom;
    [JsonIgnore] public bool EncryptionKeyEnabled => IsCustom;
    [JsonIgnore] public bool MappingsFileEnabled => IsCustom;
    [JsonIgnore] public bool TextureStreamingEnabled => FortniteVersion is EFortniteVersion.LatestInstalled or EFortniteVersion.Custom;
    [JsonIgnore] public bool LoadInstalledBundlesEnabled => FortniteVersion is EFortniteVersion.LatestInstalled;
    [JsonIgnore] public bool CanFetchVersion => !string.IsNullOrWhiteSpace(FetchVersion);

    private DetectedFortniteBuild? _cachedBuildInfo;

    [JsonIgnore]
    public DetectedFortniteBuild BuildInfo => _cachedBuildInfo ??= FortniteBuildDetector.DetectBuildInfo(ArchiveDirectory);

    [JsonIgnore]
    public string DetectedVersionLabel => FortniteVersion switch
    {
        EFortniteVersion.LatestOnDemand => "On-Demand",
        EFortniteVersion.None => "Offline",
        _ => BuildInfo.DisplayVersionLabel
    };

    [JsonIgnore]
    public string BuildSummaryText => FortniteVersion switch
    {
        EFortniteVersion.LatestOnDemand => "Streams directly from Epic CDN (no local archive folder required)",
        EFortniteVersion.None => "Offline mode — no Fortnite installation required. Use Maps, Lobbies, or Game to import .fpmap / .flobby / .fdat snapshots on demand.",
        _ => BuildInfo.DisplaySummary
    };

    [JsonIgnore]
    public bool IsArchiveReady => FortniteVersion is EFortniteVersion.LatestOnDemand or EFortniteVersion.None
                                  || (BuildInfo.DirectoryExists && BuildInfo.HasArchiveFiles);

    [JsonIgnore]
    public bool HasValidMappings => !IsCustom
                                    || !UseMappingsFile
                                    || (!string.IsNullOrWhiteSpace(MappingsFile) && File.Exists(MappingsFile));

    [JsonIgnore]
    public string StatusBadgeText => FortniteVersion is EFortniteVersion.None
        ? "Offline Ready"
        : !IsArchiveReady
            ? "Missing Files"
            : IsCustom && (!UseMappingsFile || !HasValidMappings)
                ? "Needs .usmap"
                : "Ready";

    [JsonIgnore]
    public string ModeSummaryText => FortniteVersion switch
    {
        EFortniteVersion.LatestInstalled => "Latest (Installed) • Auto API",
        EFortniteVersion.LatestOnDemand => "Latest (On-Demand) • Cloud",
        EFortniteVersion.None => "None (Offline) • .fpmap snapshots only",
        EFortniteVersion.Custom when UseMappingsFile && !string.IsNullOrWhiteSpace(MappingsFile) =>
            $"Custom ({UnrealVersion}) • {Path.GetFileName(MappingsFile)}",
        EFortniteVersion.Custom => $"Custom ({UnrealVersion}) • No mappings",
        _ => FortniteVersion.ToString()
    };

    public void RefreshBuildInfo()
    {
        _cachedBuildInfo = FortniteBuildDetector.DetectBuildInfo(ArchiveDirectory);
        OnPropertyChanged(nameof(BuildInfo));
        OnPropertyChanged(nameof(DetectedVersionLabel));
        OnPropertyChanged(nameof(BuildSummaryText));
        OnPropertyChanged(nameof(IsArchiveReady));
        OnPropertyChanged(nameof(HasValidMappings));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ModeSummaryText));
    }

    public async Task BrowseArchivePath()
    {
        if (await App.BrowseFolderDialog() is { } path)
        {
            ArchiveDirectory = FortniteBuildDetector.NormalizePaksDirectory(path);
        }
    }
    
    public async Task BrowseMappingsFile()
    {
        if (await App.BrowseFileDialog(fileTypes: Globals.MappingsFileType, suggestedFileName: MappingsFile) is { } path)
        {
            MappingsFile = path;
            UseMappingsFile = true;
        }
    }

    public async Task<(bool Success, string Message)> TryFetchVersionDataAsync(string? versionOverride = null, bool showNotifications = true)
    {
        var version = (versionOverride ?? FetchVersion).Trim();
        if (string.IsNullOrWhiteSpace(version))
            return (false, "Enter a Fortnite version first (e.g. 43.11).");

        var response = await Api.FortnitePorting.FortniteVersion(version);
        if (response is null)
        {
            var errMsg = $"Failed to fetch keys/mappings for {version}.";
            if (showNotifications)
                Info.Message("Fetch Data", errMsg, InfoBarSeverity.Error);
            return (false, errMsg);
        }

        MainKey = new FileEncryptionKey(response.Keys.MainKey.Key);
        ExtraKeys.Clear();
        foreach (var extraKey in response.Keys.ExtraKeys)
        {
            ExtraKeys.Add(new FileEncryptionKey(extraKey.Key));
        }

        var mappingsFound = false;
        if (response.Mappings?.Url is not null)
        {
            var mappingsFilePath = Path.Combine(App.DataFolder.FullName, response.Mappings.Url.SubstringAfterLast("/"));
            if (!File.Exists(mappingsFilePath) ||
                !new FileInfo(mappingsFilePath).GetFileHashMD5().Equals(response.Mappings.Md5Hash))
            {
                var downloaded = await Api.DownloadFileAsync(response.Mappings.Url, mappingsFilePath);
                if (downloaded is not { Exists: true })
                {
                    var errMsg = $"Failed to download mappings for {version}.";
                    if (showNotifications)
                        Info.Message("Fetch Data", errMsg, InfoBarSeverity.Error);
                    return (false, errMsg);
                }

                File.SetCreationTime(mappingsFilePath, DateTime.Now);
            }

            MappingsFile = mappingsFilePath;
            UseMappingsFile = true;
            mappingsFound = true;
        }
        else
        {
            UseMappingsFile = false;
            MappingsFile = string.Empty;
        }

        var keyCount = response.Keys.ExtraKeys.Count + 1;
        var mappingsMessage = mappingsFound
            ? $"and downloaded {Path.GetFileName(MappingsFile)}."
            : "but mappings were not available for this version.";

        var successMsg = $"Fetched {keyCount} keys for v{response.Version} {mappingsMessage}";
        if (showNotifications)
            Info.Message("Fetch Data", successMsg, InfoBarSeverity.Success);

        RefreshBuildInfo();
        return (true, successMsg);
    }

    public async Task FetchVersionData()
    {
        if (!CanFetchVersion) return;
        await TryFetchVersionDataAsync(FetchVersion, showNotifications: true);
    }
    
    public async Task AddEncryptionKey()
    {
        ExtraKeys.Add(FileEncryptionKey.Empty);
    }
    
    public async Task RemoveEncryptionKey(FileEncryptionKey? key)
    {
        if (key is null) return;
        ExtraKeys.Remove(key);
    }

    public override string ToString()
    {
        return ProfileName;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        switch (e.PropertyName)
        {
            case nameof(FortniteVersion):
            {
                ValidateAllProperties();
                RefreshBuildInfo();
                break;
            }
            case nameof(ArchiveDirectory):
            case nameof(UnrealVersion):
            case nameof(UseMappingsFile):
            case nameof(MappingsFile):
            {
                RefreshBuildInfo();
                break;
            }
        }
    }
}
