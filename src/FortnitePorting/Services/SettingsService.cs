using System;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using FortnitePorting.ViewModels;
using FortnitePorting.ViewModels.Settings;
using Newtonsoft.Json;
using Serilog;

namespace FortnitePorting.Services;

public partial class SettingsService : ObservableObject, IService
{
    [ObservableProperty] private ExportSettingsViewModel _exportSettings = new();
    [ObservableProperty] private InstallationSettingsViewModel _installation = new();
    [ObservableProperty] private ApplicationSettingsViewModel _application = new();
    [ObservableProperty] private AccountSettingsViewModel _account = new();
    [ObservableProperty] private PluginViewModel _plugin = new();
    [ObservableProperty] private DeveloperSettingsViewModel _developer = new();

    [JsonIgnore]
    public bool ShouldSaveOnExit = true;
    
    public static readonly DirectoryInfo DirectoryPath = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FortnitePorting"));
    public static readonly FileInfo FilePath = new(Path.Combine(DirectoryPath.FullName, "AppSettingsV4.json"));

    public SettingsService()
    {
        DirectoryPath.Create();
    }
    
    public void Load()
    {
        if (!FilePath.Exists) return;
        
        try
        {
            var settings = JsonConvert.DeserializeObject<SettingsService>(File.ReadAllText(FilePath.FullName));
            if (settings is null) return;

            foreach (var property in settings.GetType().GetProperties())
            {
                if (!property.CanWrite) continue;
                
                var value = property.GetValue(settings);
                property.SetValue(this, value);
            }
        }
        catch (Exception e)
        {
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss");
            var backupName = $"{Path.GetFileNameWithoutExtension(FilePath.Name)}.recovery-{timestamp}.json";
            var backupFile = new FileInfo(Path.Combine(FilePath.DirectoryName!, backupName));
            File.Copy(FilePath.FullName, backupFile.FullName, overwrite: true);
            
            Log.Information($"Failed to load settings, backed up to {backupFile.FullName}");
            Log.Error(e.ToString());
        }
    }

    public void Save()
    {
        try
        {
            var json = JsonConvert.SerializeObject(this, Formatting.Indented);
            var dir = FilePath.DirectoryName;
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmpPath = FilePath.FullName + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, FilePath.FullName, overwrite: true);
        }
        catch (Exception e)
        {
            Log.Error("Failed to save settings:");
            Log.Error(e.ToString());
        }
    }
    
    public void Reset()
    {
        if (File.Exists(FilePath.FullName))
            File.Delete(FilePath.FullName);
        ShouldSaveOnExit = false;
    }
}