using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FortnitePorting.Framework;
using FortnitePorting.Models.Installation;
using FortnitePorting.Services;
using FortnitePorting.Views.Setup;
using Newtonsoft.Json;
using Serilog;

namespace FortnitePorting.ViewModels.Setup;

public partial class InstallationSetupViewModel : ViewModelBase
{
    [ObservableProperty] private InstallationProfile _profile = new()
    {
        ProfileName = "Default",
        ArchiveDirectory = string.Empty,
        IsSelected = true
    };
    
    public override async Task Initialize()
    {
        AppSettings.Installation.Profiles.Clear();
        
        await CheckForInstallation();
    }

    private async Task CheckForInstallation()
    {
        var archiveDirectories = await FortniteBuildDetector.FindEpicLauncherArchiveDirectoriesAsync();
        var archiveDirectory = archiveDirectories.FirstOrDefault();
        if (archiveDirectory is null) return;

        Profile.ArchiveDirectory = archiveDirectory;
        OnPropertyChanged(nameof(Profile));
        Log.Information("Found Fortnite Installation at {ArchivePath}", Profile.ArchiveDirectory);
    }

    [RelayCommand]
    public async Task Continue()
    {
        AppSettings.Installation.Profiles.Add(Profile);
        
        Navigation.Setup.Open<OnlineSetupView>();
    }
}