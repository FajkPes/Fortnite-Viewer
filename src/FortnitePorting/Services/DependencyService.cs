using System;
using System.IO;
using System.IO.Compression;
using Avalonia.Platform;
using FortnitePorting.Shared.Extensions;

namespace FortnitePorting.Services;

public class DependencyService : IService
{
    public bool FinishedEnsuring;
    
    public readonly FileInfo BinkaDecoderFile = new(Path.Combine(App.DataFolder.FullName, "binka", "binkadec.exe"));
    public readonly FileInfo RadaDecoderFile = new(Path.Combine(App.DataFolder.FullName, "rada", "radadec.exe"));
    public readonly FileInfo VgmStreamFile = new(Path.Combine(App.DataFolder.FullName, "vgmstream", "vgmstream-cli.exe"));
    
    public readonly DirectoryInfo VgmStreamFolder = new(Path.Combine(App.DataFolder.FullName, "vgmstream"));

    public void Ensure()
    {
        TaskService.Run(() =>
        {
            EnsureResource("Assets/Dependencies/binkadec.exe", BinkaDecoderFile);
            EnsureResource("Assets/Dependencies/radadec.exe", RadaDecoderFile);
            EnsureVgmStream();
            EnsureBlenderExtensions();
            EnsureUnrealPlugins();
            FinishedEnsuring = true;
        });
    }

    private void EnsureResource(string path, FileInfo targetFile)
    {
        using var assetStream = AssetLoader.Open(new Uri($"avares://FortnitePorting/{path}"));
        if (targetFile is { Exists: true, Length: > 0 } && targetFile.GetHash() == assetStream.GetHash()) return;

        targetFile.Directory?.Create();
        if (targetFile.Exists) targetFile.Delete();
        if (assetStream.CanSeek) assetStream.Position = 0;
        File.WriteAllBytes(targetFile.FullName, assetStream.ReadToEnd());
    }

    private void EnsureVgmStream()
    {
        if (VgmStreamFile is { Exists: true, Length: > 0 } ) return;
        
        VgmStreamFolder.Create();
        var file = Api.DownloadFile("https://github.com/vgmstream/vgmstream/releases/latest/download/vgmstream-win.zip", VgmStreamFolder);
        if (file is null || !file.Exists || file.Length == 0) return;
        
        using var zip = ZipFile.Open(file.FullName, ZipArchiveMode.Read);
        foreach (var zipFile in zip.Entries)
        {
            using var zipStream = zipFile.Open();
            using var fileStream = new FileStream(Path.Combine(VgmStreamFolder.FullName, zipFile.FullName), FileMode.Create, FileAccess.Write);
            zipStream.CopyTo(fileStream);
        }
    }

    public void EnsureBlenderExtensions()
    {
        EnsurePluginFolder("Blender", "avares://FortnitePorting/Blender");
    }
    
    public void EnsureUnrealPlugins()
    {
        EnsurePluginFolder("Unreal", "avares://FortnitePorting/Unreal");
    }

    private void EnsurePluginFolder(string folderName, string avaresUri)
    {
        var folder = new DirectoryInfo(Path.Combine(App.PluginsFolder.FullName, folderName));
        var sentinelFile = new FileInfo(Path.Combine(folder.FullName, ".fp_version"));
        var expectedVersion = Globals.VersionString;

        if (folder.Exists && sentinelFile.Exists)
        {
            try
            {
                if (string.Equals(File.ReadAllText(sentinelFile.FullName).Trim(), expectedVersion, StringComparison.Ordinal))
                    return;
            }
            catch { }
        }

        if (folder.Exists)
            folder.Delete(true);

        folder.Create();
        var assets = AssetLoader.GetAssets(new Uri(avaresUri), null);
        foreach (var asset in assets)
        {
            using var assetStream = AssetLoader.Open(asset);
            var targetFile = new FileInfo(Path.Combine(App.PluginsFolder.FullName, asset.AbsolutePath[1..]));
            targetFile.Directory?.Create();

            File.WriteAllBytes(targetFile.FullName, assetStream.ReadToEnd());
        }

        try
        {
            File.WriteAllText(sentinelFile.FullName, expectedVersion);
        }
        catch { }
    }
}