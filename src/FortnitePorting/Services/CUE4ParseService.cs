using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.AssetRegistry;
using CUE4Parse.UE4.AssetRegistry.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Pak;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using CUE4Parse.Utils;
using EpicManifestParser;
using EpicManifestParser.UE;
using FortnitePorting.CUE4Parse.Models.Fortnite;
using FortnitePorting.CUE4Parse.Models.Fortnite.GameFeature;
using FortnitePorting.CUE4Parse.Models.Fortnite.Styles;
using FortnitePorting.Exporting;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Models.API.Responses;
using FortnitePorting.Models.CUE4Parse;
using FortnitePorting.Models.Information;
using FortnitePorting.Rendering.Preview;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.Views.Settings;
using Serilog;
using UE4Config.Parsing;
using FGuid = CUE4Parse.UE4.Objects.Core.Misc.FGuid;

namespace FortnitePorting.Services;

public partial class CUE4ParseService : ObservableObject, IService, IResettable
{
    [ObservableProperty] private string _status = "Loading Files";
    [ObservableProperty] private bool _finishedLoading;
    [ObservableProperty] private bool _isOfflineMode;
    [ObservableProperty] private float _progress = 0.0f;
    [ObservableProperty] private bool _isLoading;
    public HybridFileProvider? Provider;

    public FBuildPatchAppManifest? LiveManifest;
    
    public readonly List<FPartialAssetData> AssetRegistry = [];
    public readonly Dictionary<string, List<FPartialAssetData>> AssetRegistryByClass = new(StringComparer.OrdinalIgnoreCase);
    private long _lastVfsStatusTick;
    public readonly List<FRarityCollection> RarityColors = [];
    public readonly Dictionary<int, FColor> BeanstalkColors = [];
    public readonly Dictionary<int, FLinearColor> BeanstalkMaterialProps = [];
    public readonly Dictionary<int, FVector> BeanstalkAtlasTextureUVs = [];
    public readonly List<UAnimMontage> MaleLobbyMontages = [];
    public readonly List<UAnimMontage> FemaleLobbyMontages = [];
    public readonly Dictionary<string, string> SetNames = [];
    
    private static readonly List<DirectoryInfo> ExtraDirectories = 
    [
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "PersistentDownloadDir", "GameCustom", "InstalledBundles"))
    ];
    
    private static readonly List<string> MaleLobbyMontagePaths = 
    [
        "FortniteGame/Content/Animation/Game/MainPlayer/Menu/BR/Male_Commando_Idle_01_M",
        "FortniteGame/Content/Animation/Game/MainPlayer/Menu/BR/Male_commando_Idle_2_M",
        "FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/Animation/Game/MainPlayer/Menu/BR/Male_commando_Idle_01_M",
        "FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/Animation/Game/MainPlayer/Menu/BR/Male_commando_Idle_2_M"
    ];
    
    private static readonly List<string> FemaleLobbyMontagePaths = 
    [
        "FortniteGame/Content/Animation/Game/MainPlayer/Menu/BR/Female_Commando_Idle_02_Rebirth_Montage",
        "FortniteGame/Content/Animation/Game/MainPlayer/Menu/BR/Female_Commando_Idle_03_Montage",
        "FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/Animation/Game/MainPlayer/Menu/BR/Female_Commando_Idle_02_Rebirth_Montage"
    ];

    private const EGame LATEST_GAME_VERSION = EGame.GAME_UE6_0;

    private FortniteVersionResponse? _resolvedVersion;
    
    public DirectoryInfo CacheFolder => new(Path.Combine(App.ApplicationDataFolder.FullName, ".cache"));

    public CUE4ParseService()
    {
        CacheFolder.Create();
    }

    public async Task Initialize()
    {
        if (AppSettings.Installation.CurrentProfile?.FortniteVersion is EFortniteVersion.None)
        {
            Provider?.Dispose();
            Provider = null;
            FinishedLoading = false;
            IsOfflineMode = true;
            _loadedProfileKey = BuildActiveProfileKey();
            Progress = 0;
            UpdateStatus("Offline Mode (No Game Files) — Use Maps / Lobbies / Game to import snapshots on demand");
            return;
        }

        // Prevent leaking a previous provider if Initialize() is called directly or after a partial load.
        Provider?.Dispose();
        Provider = null;
        IsOfflineMode = false;
        if (!HasValidArchivePath())
        {
            Info.Dialog("Invalid Installation Settings", "The archive directory set in Installation Settings does not exist or is empty. Please set it to your Fortnite installation's archive directory (generally located at FortniteGame/Content/Paks).", buttons:
            [
                new DialogButton
                {
                    Text = "Open Installation Settings",
                    IsPrimary = true,
                    Action = () => TaskService.Run(async () =>
                    {
                        AppWM.OpenSettings();
                        await Task.Delay(250);
                        Navigation.Settings.Open<InstallationSettingsView>();
                    })
                },
                new DialogButton
                {
                    Text = "Cancel"
                }
            ]);
            
            return;
        }

        _resolvedVersion = null;
        
        var stages = GetType()
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<LoadingStageAttribute>()))
            .Where(x => x.Attr is not null)
            .OrderBy(x => x.Attr!.Stage)
            .Select(x => new LoadingStage(x.Method, x.Attr!))
            .ToList();
        
        var totalWeight = stages.Sum(x => x.Attr.Weight);
        var completedWeight = 0.0f;

        foreach (var stage in stages)
        {
            UpdateStatus(stage.Attr.Name);
            Progress = (completedWeight / totalWeight) * 100.0f;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            DebugSessionLogger.Log("STARTUP", $"BEGIN {stage.Attr.Name}");
            
            if (stage.Method.Invoke(this, null) is Task stageTask)
                await stageTask;

            sw.Stop();
            DebugSessionLogger.LogSnapshot($"END {stage.Attr.Name}", sw.ElapsedMilliseconds);
            completedWeight += stage.Attr.Weight;
            Progress = (completedWeight / totalWeight) * 100.0f;
        }

        UpdateStatus(string.Empty);
        FinishedLoading = true;
        _loadedProfileKey = BuildActiveProfileKey();
        Progress = 0;

        // Reclaim temporary startup parsing buffers asynchronously without stalling startup with double blocking compacting Gen2 pauses
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
    }

    private readonly SemaphoreSlim _assetRegistryLock = new(1, 1);
    private readonly SemaphoreSlim _loadSessionLock = new(1, 1);
    private bool _assetRegistryLoaded;
    private string? _loadedProfileKey;
    private int _startupHooksExecuted;

    private static string BuildActiveProfileKey()
    {
        var p = AppSettings.Installation.CurrentProfile;
        if (p is null) return "NULL";
        return $"{(int)p.FortniteVersion}|{p.ArchiveDirectory}|{(int)p.UnrealVersion}|{p.MappingsFile}|{p.UseMappingsFile}|{p.UseTextureStreaming}|{p.LoadInstalledBundles}|{p.LoadNaniteData}|{p.GameLanguage}";
    }

    public void Reset()
    {
        FinishedLoading = false;
        IsOfflineMode = false;
        _assetRegistryLoaded = false;
        _loadedProfileKey = null;
        Progress = 0;
        Status = "Loading Files";

        Provider?.Dispose();
        Provider = null;
        LiveManifest = null;

        AssetRegistry.Clear();
        AssetRegistryByClass.Clear();
        RarityColors.Clear();
        BeanstalkColors.Clear();
        BeanstalkMaterialProps.Clear();
        BeanstalkAtlasTextureUVs.Clear();
        MaleLobbyMontages.Clear();
        FemaleLobbyMontages.Clear();
        SetNames.Clear();
        _resolvedVersion = null;
    }

    public async Task LoadCoreSessionAsync(bool forceReload = false)
    {
        var skippedDuplicate = false;
        await _loadSessionLock.WaitAsync();
        try
        {
            var requestedKey = BuildActiveProfileKey();
            if (!forceReload && _loadedProfileKey == requestedKey)
            {
                if ((FinishedLoading && Provider is not null)
                    || (IsOfflineMode && AppSettings.Installation.CurrentProfile?.FortniteVersion is EFortniteVersion.None))
                {
                    skippedDuplicate = true;
                    return;
                }
            }

            IsLoading = true;
            await Initialize();
        }
        finally
        {
            IsLoading = false;
            _loadSessionLock.Release();
        }

        if (skippedDuplicate) return;
        if (!FinishedLoading && !(IsOfflineMode && SelfTestRunner.IsSelfTestRequested)) return;

        // Lazy startup: AssetRegistry, Assets, Maps, and Files tree are loaded on-demand
        // only when the user opens those tabs to keep startup fast and RAM minimal.
        if (FinishedLoading)
            App.TryFlushPendingUrlScheme();

        if (Interlocked.CompareExchange(ref _startupHooksExecuted, 1, 0) == 0)
        {
            if (SelfTestRunner.IsSelfTestRequested)
            {
                _ = TaskService.Run(SelfTestRunner.RunAsync);
            }
            else if (LocalDebugServer.IsRequested)
            {
                LocalDebugServer.StartIfRequested();
            }
        }
    }

    public void UpdateStatus(string status, bool logToSerilog = true)
    {
        Status = status;
        if (logToSerilog && !string.IsNullOrEmpty(status))
            Log.Information("[STATUS] {status}", status);
    }

    private bool HasValidArchivePath()
    {
        if (AppSettings.Installation.CurrentProfile is not { } profile)
            return false;

        return profile.FortniteVersion switch
        {
            EFortniteVersion.LatestInstalled or EFortniteVersion.Custom => Directory.Exists(profile.ArchiveDirectory),
            _ => true
        };
    }

    [LoadingStage("Initializing CUE4Parse", stage: 0, weight: 5)]
    private async Task InitializeProviderSetup()
    {
        Provider = AppSettings.Installation.CurrentProfile.FortniteVersion switch
        {
            EFortniteVersion.LatestOnDemand => new HybridFileProvider(new VersionContainer(LATEST_GAME_VERSION)),
            EFortniteVersion.LatestInstalled => new HybridFileProvider(AppSettings.Installation.CurrentProfile.ArchiveDirectory, ExtraDirectories, new VersionContainer(LATEST_GAME_VERSION)),
            _ => new HybridFileProvider(AppSettings.Installation.CurrentProfile.ArchiveDirectory, [], new VersionContainer(AppSettings.Installation.CurrentProfile.UnrealVersion)),
        };

        if (AppSettings.Installation.CurrentProfile.FortniteVersion is EFortniteVersion.LatestInstalled or EFortniteVersion.LatestOnDemand)
        {
            _resolvedVersion = await Api.FortnitePorting.FortniteVersion();
            if (_resolvedVersion is not null)
                Log.Information("Resolved Fortnite Version: {Version}", _resolvedVersion.Version);
            else
                Log.Warning("Failed to resolve latest Fortnite version keys/mappings from API");
        }
        
        Log.Information("Installation Type: {Type}", AppSettings.Installation.CurrentProfile.FortniteVersion);
        Log.Information("Archive Path: {Path}", AppSettings.Installation.CurrentProfile.FortniteVersion is EFortniteVersion.LatestOnDemand ? "On-Demand" : AppSettings.Installation.CurrentProfile.ArchiveDirectory);
        Log.Information("Unreal Version: {Version}", Provider.Versions.Game.ToString());
        Log.Information("Texture Streaming: {UseTextureStreaming}", AppSettings.Installation.CurrentProfile.UseTextureStreaming);
        
        ObjectTypeRegistry.RegisterEngine(typeof(UFortGameFeatureData).Assembly);

        var profile = AppSettings.Installation.CurrentProfile;
        var epicToken = profile.FortniteVersion is EFortniteVersion.LatestInstalled or EFortniteVersion.LatestOnDemand
            ? AppSettings.Application.EpicAuth?.Token
            : null;

        Provider.LoadOnDemandTocs = profile is { TextureStreamingEnabled: true, UseTextureStreaming: true };
        Provider.LoadExtraDirectories = profile is { LoadInstalledBundlesEnabled: true, LoadInstalledBundles: true };
        Provider.ReadNaniteData = profile.LoadNaniteData;
        Provider.OnDemandOptions = new IoStoreOnDemandOptions
        {
            ChunkHostUri = new Uri("https://egdownload.fastly-edge.com/", UriKind.Absolute),
            ChunkCacheDirectory = CacheFolder,
            Authorization = !string.IsNullOrWhiteSpace(epicToken)
                ? new AuthenticationHeaderValue("Bearer", epicToken)
                : null,
            Timeout = TimeSpan.FromSeconds(AppSettings.Developer.RequestTimeoutSeconds)
        };

        Provider.VfsMounted += (sender, _) =>
        {
            if (sender is not IAesVfsReader reader) return;

            var now = Environment.TickCount64;
            if (now - System.Threading.Interlocked.Read(ref _lastVfsStatusTick) < 150) return;
            System.Threading.Interlocked.Exchange(ref _lastVfsStatusTick, now);

            UpdateStatus(reader.Name.Equals("plugin.utoc")
                ? $"Loading GameFeature {reader.Path.SubstringBeforeLast("\\").SubstringAfterLast("\\")}"
                : $"Loading {reader.Name}", logToSerilog: false);
        };
    }

    [LoadingStage("Checking for Valid Keys", stage: 1, weight: 1)]
    private async Task CheckBlackHole()
    {
        if (AppSettings.Installation.CurrentProfile.FortniteVersion is not EFortniteVersion.LatestInstalled) return;
        
        var mainKey = _resolvedVersion?.Keys?.MainKey;
        if (mainKey is null) return;
        
        var mainPakPath = Path.Combine(AppSettings.Installation.CurrentProfile.ArchiveDirectory,
            "pakchunk0-WindowsClient.pak");
        if (!File.Exists(mainPakPath)) return;

        using var mainPakReader = new PakFileReader(mainPakPath);
        if (mainPakReader.TestAesKey(new FAesKey(mainKey.Key)))
        {
            Log.Information("Main key {Key} succeeded on pak {PakName}", mainKey.Key, mainPakPath);
            return;
        }
        
        BlackHole.Open(isMinigame: false);
    }
    
    [LoadingStage("Removing Outdated Cache Files", stage: 2, weight: 1)]
    private Task CleanupCache()
    {
        var cacheDir = CacheFolder;
        var lifetimeDays = AppSettings.Developer.ChunkCacheLifetime;
        _ = Task.Run(() =>
        {
            try
            {
                if (!cacheDir.Exists) return;
                var cutoffDate = DateTime.Now - TimeSpan.FromDays(lifetimeDays);
                foreach (var file in cacheDir.EnumerateFiles())
                {
                    if (file.LastWriteTime >= cutoffDate) continue;
                    try { file.Delete(); } catch { }
                }
            }
            catch { }
        });
        return Task.CompletedTask;
    }
    
    [LoadingStage("Initializing Provider", stage: 4, weight: 10)]
    private async Task InitializeProvider()
    {
        if (AppSettings.Installation.CurrentProfile.FortniteVersion is EFortniteVersion.LatestInstalled or EFortniteVersion.LatestOnDemand)
        {
            await Api.EpicGames.VerifyAuthAsync();
        }
        
        switch (AppSettings.Installation.CurrentProfile.FortniteVersion)
        {
            case EFortniteVersion.LatestOnDemand:
            {
                var options = new ManifestParseOptions
                {
                    ChunkBaseUrl = "https://egdownload.fastly-edge.com/Builds/Fortnite/CloudDir/",
                    ChunkCacheDirectory = CacheFolder.FullName,
                    ManifestCacheDirectory = CacheFolder.FullName,
                    Decompressor = Compression.Decompressor,
                    CacheChunksAsIs = true,
                    Client = CreateManifestClient()
                };

                var manifests = await Api.FortnitePorting.Manifests();
                if (manifests is null) break;

                if (manifests.Live is { Url: { } liveUrl })
                    LiveManifest = await DownloadAndRegisterManifestAsync(liveUrl, options);
                else
                    Log.Warning("Live manifest is unavailable");

                if (manifests.Studio is { Url: { } studioUrl })
                    await DownloadAndRegisterManifestAsync(studioUrl, options);
                else
                    Log.Warning("Studio manifest is unavailable");

                break;
            }
            default:
            {
                await Provider.InitializeAsync();
                break;
            }
        }
    }

    private async Task<FBuildPatchAppManifest?> DownloadAndRegisterManifestAsync(string url, ManifestParseOptions options)
    {
        var destination = Path.Combine(CacheFolder.FullName, url.SubstringBefore('?').SubstringAfterLast('/'));

        var manifestFile = new FileInfo(destination);
        if (manifestFile is { Exists: true, Length: > 0 })
            manifestFile.LastWriteTime = DateTime.Now;
        else if (await Api.DownloadFileAsync(url, destination) is null)
            return null;

        var manifest = FBuildPatchAppManifest.Deserialize(await File.ReadAllBytesAsync(destination), options);
        await Provider.RegisterFiles(manifest);
        return manifest;
    }

    private static readonly Lazy<HttpClient> SharedManifestClient = new(() => new HttpClient(new SocketsHttpHandler
    {
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        MaxConnectionsPerServer = 256,
        EnableMultipleHttp2Connections = true,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2)
    })
    {
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        Timeout = TimeSpan.FromSeconds(AppSettings.Developer.RequestTimeoutSeconds)
    });

    private static HttpClient CreateManifestClient() => SharedManifestClient.Value;

    [LoadingStage("Loading Texture Streaming", stage: 5, weight: 5)]
    private async Task InitializeTextureStreaming()
    {
        if (AppSettings.Installation.CurrentProfile.FortniteVersion is not (EFortniteVersion.LatestInstalled or EFortniteVersion.LatestOnDemand)) return;
        if (AppSettings.Installation.CurrentProfile.FortniteVersion is EFortniteVersion.LatestInstalled  
            && !AppSettings.Installation.CurrentProfile.UseTextureStreaming) return;

        try
        {
            var tocPath = await GetTocPath(AppSettings.Installation.CurrentProfile.FortniteVersion);
            if (string.IsNullOrEmpty(tocPath)) return;
            
            Log.Information("Found toc path: {tocPath}", tocPath);

            var tocName = tocPath.SubstringAfterLast("/");
            var onDemandFile = new FileInfo(Path.Combine(CacheFolder.FullName, tocName));
            if (!onDemandFile.Exists || onDemandFile.Length == 0)
            {
                await Api.DownloadFileAsync($"https://download.epicgames.com/{tocPath}", onDemandFile.FullName);
            }
            
            await Provider.RegisterVfsAsync(new IoChunkToc(onDemandFile.FullName, Provider.Versions));
            await Provider.MountAsync();
        }
        catch (Exception e)
        {
            Info.Message("Failed to Initialize Texture Streaming", 
                $"Please enable the \"Pre-Download Streamed Assets\" option for Fortnite in the Epic Games Launcher and disable texture streaming in installation settings to remove this popup.");
        }
    }
    
    private sealed record CachedAesKeyEntry(string Guid, string Key);
    private sealed record CachedAesKeysFile(int SchemaVersion, string MainKey, List<CachedAesKeyEntry> DynamicKeys);
    private string GetAesKeysCachePath() => Path.Combine(App.DataFolder.FullName, "aes_keys_cache.json");

    private async Task SaveAesKeysCacheAsync(string mainKey, List<CachedAesKeyEntry> dynamicKeys)
    {
        try
        {
            Directory.CreateDirectory(App.DataFolder.FullName);
            var path = GetAesKeysCachePath();
            var tmp = path + ".tmp";
            var payload = new CachedAesKeysFile(1, mainKey, dynamicKeys);
            await File.WriteAllTextAsync(tmp, Newtonsoft.Json.JsonConvert.SerializeObject(payload));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to persist AES keys cache");
        }
    }

    private async Task<CachedAesKeysFile?> TryFetchFallbackAesKeysAsync()
    {
        try
        {
            using var resp = await SharedManifestClient.Value.GetAsync("https://fortnite-api.com/v2/aes");
            if (!resp.IsSuccessStatusCode)
            {
                DebugSessionLogger.Log("AES_FALLBACK", $"fortnite-api.com HTTP {(int)resp.StatusCode}");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync();
            var root = Newtonsoft.Json.Linq.JObject.Parse(json);
            var data = root["data"];
            var mainKey = data?["mainKey"]?.ToString();
            if (string.IsNullOrWhiteSpace(mainKey))
            {
                DebugSessionLogger.Log("AES_FALLBACK", "fortnite-api.com returned empty mainKey");
                return null;
            }
            if (!mainKey.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                mainKey = "0x" + mainKey;
            var dyn = new List<CachedAesKeyEntry>();
            if (data?["dynamicKeys"] is Newtonsoft.Json.Linq.JArray arr)
            {
                foreach (var item in arr)
                {
                    var guid = item?["pakGuid"]?.ToString();
                    var key = item?["key"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(key))
                    {
                        if (!key.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                            key = "0x" + key;
                        dyn.Add(new CachedAesKeyEntry(guid, key));
                    }
                }
            }
            DebugSessionLogger.Log("AES_FALLBACK", $"Loaded mainKey + {dyn.Count} dynamic keys from fortnite-api.com (build={data?["build"]})");
            Log.Information("Loaded {Count} dynamic AES keys from fortnite-api.com fallback", dyn.Count);
            return new CachedAesKeysFile(1, mainKey, dyn);
        }
        catch (Exception ex)
        {
            DebugSessionLogger.Log("AES_FALLBACK_ERR", ex.Message);
            Log.Warning(ex, "Fallback AES fetch failed");
            return null;
        }
    }

    private async Task<CachedAesKeysFile?> TryLoadCachedAesKeysAsync()
    {
        try
        {
            var path = GetAesKeysCachePath();
            if (!File.Exists(path)) return null;
            var json = await File.ReadAllTextAsync(path);
            var cached = Newtonsoft.Json.JsonConvert.DeserializeObject<CachedAesKeysFile>(json);
            return cached is { SchemaVersion: 1 } && !string.IsNullOrWhiteSpace(cached.MainKey) ? cached : null;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read AES keys cache");
            return null;
        }
    }

    [LoadingStage("Submitting Keys", stage: 6, weight: 20)]
    private async Task LoadKeys()
    {
        switch (AppSettings.Installation.CurrentProfile.FortniteVersion)
        {
            case EFortniteVersion.LatestInstalled:
            case EFortniteVersion.LatestOnDemand:
            {
                var keys = _resolvedVersion?.Keys;
                if (keys?.MainKey is not null)
                {
                    var keysDict = new Dictionary<FGuid, FAesKey>(1 + keys.ExtraKeys.Count)
                    {
                        [Globals.ZERO_GUID] = new FAesKey(keys.MainKey.Key)
                    };
                    var dynList = new List<CachedAesKeyEntry>(keys.ExtraKeys.Count);
                    Log.Information("Submitting Main Key {Key} + {ExtraCount} Dynamic Keys in batch", keys.MainKey.Key, keys.ExtraKeys.Count);
                    foreach (var key in keys.ExtraKeys)
                    {
                        keysDict[new FGuid(key.GUID)] = new FAesKey(key.Key);
                        dynList.Add(new CachedAesKeyEntry(key.GUID, key.Key));
                    }
                    await Provider.SubmitKeysAsync(keysDict);
                    await SaveAesKeysCacheAsync(keys.MainKey.Key, dynList);
                    await LoadLocalExtraKeys();
                    break;
                }

                // Resilient fallback when api.fortniteporting.app returns 502 / is offline:
                // try public fortnite-api.com AES endpoint first, then last known cached AES keys!
                var fallback = await TryFetchFallbackAesKeysAsync();
                if (fallback is not null)
                    await SaveAesKeysCacheAsync(fallback.MainKey, fallback.DynamicKeys);
                else
                    fallback = await TryLoadCachedAesKeysAsync();

                if (fallback is not null)
                {
                    var fbDict = new Dictionary<FGuid, FAesKey>(1 + fallback.DynamicKeys.Count)
                    {
                        [Globals.ZERO_GUID] = new FAesKey(fallback.MainKey)
                    };
                    foreach (var k in fallback.DynamicKeys)
                    {
                        try { fbDict[new FGuid(k.Guid)] = new FAesKey(k.Key); } catch { }
                    }
                    Log.Information("Submitting Fallback/Cached Main Key + {ExtraCount} Dynamic Keys in batch", fallback.DynamicKeys.Count);
                    await Provider.SubmitKeysAsync(fbDict);
                    await LoadLocalExtraKeys();
                    break;
                }

                await LoadLocalKeys();
                break;
            }
            default:
            {
                await LoadLocalKeys();
                break;
            }
        }
    }
    
    private sealed record VirtualPathsCacheFile(int SchemaVersion, string Fingerprint, Dictionary<string, string> Entries);

    private string ComputeVfsFingerprint()
    {
        var sb = new System.Text.StringBuilder(2048);
        sb.Append(Provider.Files.Count).Append('|')
          .Append(Provider.MountedVfs.Count).Append('|')
          .Append((int)AppSettings.Installation.CurrentProfile.FortniteVersion).Append('\n');
        foreach (var vfs in Provider.MountedVfs.OrderBy(v => v.Path, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(vfs.Path.ToLowerInvariant()).Append(':')
              .Append(vfs.FileCount).Append(':')
              .Append(vfs.Length).Append('\n');
        }
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
        return $"{Convert.ToHexString(hash, 0, 8)}_{Provider.MountedVfs.Count}_{Provider.Files.Count}";
    }

    private string GetVirtualPathsCachePath() =>
        Path.Combine(CacheFolder.FullName, "virtual_paths_v1.json");

    [LoadingStage("Loading Virtual Paths", stage: 7, weight: 15)]
    private async Task LoadVirtualPaths()
    {
        var cachePath = GetVirtualPathsCachePath();
        var fingerprint = ComputeVfsFingerprint();
        var loadedFromCache = false;

        try
        {
            if (File.Exists(cachePath))
            {
                var json = await File.ReadAllTextAsync(cachePath);
                var cached = Newtonsoft.Json.JsonConvert.DeserializeObject<VirtualPathsCacheFile>(json);
                if (cached is { SchemaVersion: 1, Entries.Count: > 0 } && cached.Fingerprint == fingerprint)
                {
                    Provider.VirtualPaths.Clear();
                    foreach (var (k, v) in cached.Entries)
                        Provider.VirtualPaths[k] = v;
                    loadedFromCache = true;
                    DebugSessionLogger.Log("CACHE_HIT", $"VirtualPaths loaded from cache ({cached.Entries.Count} entries, fp={fingerprint})");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read VirtualPaths cache, rebuilding");
        }

        if (!loadedFromCache)
        {
            var count = Provider.LoadVirtualPaths();
            DebugSessionLogger.Log("CACHE_MISS", $"VirtualPaths rebuilt ({count} entries, fp={fingerprint})");
            try
            {
                Directory.CreateDirectory(CacheFolder.FullName);
                var payload = new VirtualPathsCacheFile(1, fingerprint, new Dictionary<string, string>(Provider.VirtualPaths, StringComparer.OrdinalIgnoreCase));
                var tmpPath = cachePath + ".tmp";
                await File.WriteAllTextAsync(tmpPath, Newtonsoft.Json.JsonConvert.SerializeObject(payload));
                File.Move(tmpPath, cachePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to write VirtualPaths cache");
            }
        }

        Provider.PostMount();
        var unloadedSamples = Provider.UnloadedVfs.Take(10).Select(v => v.Name).ToList();
        Log.Information("VFS_SUMMARY: Mounted={Mounted} Unloaded={Unloaded} Samples=[{Samples}]",
            Provider.MountedVfs.Count, Provider.UnloadedVfs.Count, string.Join(", ", unloadedSamples));
        
        if (AppSettings.Installation.CurrentProfile.GameLanguage is not ELanguage.English 
            && !Provider.TryChangeCulture(Provider.GetLanguageCode(AppSettings.Installation.CurrentProfile.GameLanguage)))
        {
            Info.Message("Internationalization", $"Failed to load language \"{AppSettings.Installation.CurrentProfile.GameLanguage.Description}\"");
        }
    }

    [LoadingStage("Loading Mappings", stage: 8, weight: 1)]
    private async Task LoadMappings()
    {
        var mappingsPath = AppSettings.Installation.CurrentProfile.FortniteVersion switch
        {
            EFortniteVersion.LatestInstalled or EFortniteVersion.LatestOnDemand => await GetEndpointMappings() ?? GetLocalMappings(),
            _ when AppSettings.Installation.CurrentProfile.UseMappingsFile && File.Exists(AppSettings.Installation.CurrentProfile.MappingsFile) => AppSettings.Installation.CurrentProfile.MappingsFile,
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(mappingsPath))
        {
            Log.Information("Failed to load mappings, path is empty");
            FortnitePorting.Rendering.Core.FortniteVersionCompat.Configure(
                AppSettings.Installation.CurrentProfile.ArchiveDirectory,
                Provider.Versions.Game,
                _resolvedVersion?.Version,
                usmapPath: null);
            return;
        }
        
        Provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mappingsPath, StringComparer.Ordinal);
        Log.Information("Loaded Mappings: {Path}", mappingsPath);
        FortnitePorting.Rendering.Core.FortniteVersionCompat.Configure(
            AppSettings.Installation.CurrentProfile.ArchiveDirectory,
            Provider.Versions.Game,
            _resolvedVersion?.Version,
            mappingsPath);
    }
    
    [LoadingStage("Loading Required Assets", stage: 9, weight: 5)]
    private async Task LoadApplicationAssets()
    {
        var rarityTask = Provider.SafeLoadPackageObjectAsync("FortniteGame/Content/Balance/RarityData");
        var beanColorTask = Provider.SafeLoadPackageObjectAsync("/BeanstalkCosmetics/Cosmetics/DataTables/DT_BeanstalkCosmetics_Colors");
        var beanMatTask = Provider.SafeLoadPackageObjectAsync("/BeanstalkCosmetics/Cosmetics/DataTables/DT_BeanstalkCosmetics_MaterialTypes");
        var beanAtlasTask = Provider.SafeLoadPackageObjectAsync("/BeanstalkCosmetics/Cosmetics/DataTables/DT_PatternAtlasTextureSlots");
        var setsTask = Provider.SafeLoadPackageObjectAsync("FortniteGame/Content/Athena/Items/Cosmetics/Metadata/CosmeticSets");
        var maleTasks = MaleLobbyMontagePaths.Select(p => Provider.SafeLoadPackageObjectAsync<UAnimMontage>(p)).ToArray();
        var femaleTasks = FemaleLobbyMontagePaths.Select(p => Provider.SafeLoadPackageObjectAsync<UAnimMontage>(p)).ToArray();

        await Task.WhenAll(
            new Task[] { rarityTask, beanColorTask, beanMatTask, beanAtlasTask, setsTask }
                .Concat(maleTasks)
                .Concat(femaleTasks));

        if (rarityTask.Result is { } rarityData)
        {
            for (var i = 0; i < rarityData.Properties.Count; i++)
                RarityColors.Add(rarityData.GetByIndex<FRarityCollection>(i));
        }

        if (beanColorTask.Result is UDataTable beanstalkColorTable)
        {
            foreach (var (name, fallback) in beanstalkColorTable.RowMap)
            {
                var index = int.Parse(name.Text);
                BeanstalkColors[index] = fallback.GetOrDefault<FColor>("Color");
            }
        }
        
        if (beanMatTask.Result is UDataTable beanstalkMaterialTypesTable)
        {
            foreach (var (name, fallback) in beanstalkMaterialTypesTable.RowMap)
            {
                var index = int.Parse(name.Text);
                var color = new FLinearColor();
                foreach (var property in fallback.Properties)
                {
                    if (property.Tag is null) continue;
                    
                    var actualName = property.Name.Text.SubstringBefore("_");
                    switch (actualName)
                    {
                        case "Metallic":
                            color.R = (float) property.Tag.GetValue<double>();
                            break;
                        case "Roughness":
                            color.G = (float) property.Tag.GetValue<double>();
                            break;
                        case "Emissive":
                            color.B = (float) property.Tag.GetValue<double>();
                            break;
                    }
                }
                
                BeanstalkMaterialProps[index] = color;
            }
        }
        
        if (beanAtlasTask.Result is UDataTable beanstalkAtlasSlotsTable)
        {
            foreach (var (name, fallback) in beanstalkAtlasSlotsTable.RowMap)
            {
                var index = int.Parse(name.Text);
                foreach (var property in fallback.Properties)
                {
                    if (property.Tag is null) continue;
                    
                    var actualName = property.Name.Text.SubstringBefore("_");
                    if (!actualName.Equals("UV")) continue;
                    
                    BeanstalkAtlasTextureUVs[index] = property.Tag.GetValue<FVector>();
                }
            }
        }

        if (setsTask.Result is UDataTable cosmeticSetsTable)
        {
            foreach (var (tagName, data) in cosmeticSetsTable.RowMap)
            {
                if (data.GetOrDefault<FText?>("DisplayName") is not { } displayName) continue;
                SetNames[tagName.Text] = displayName.Text;
            }
        }
        
        foreach (var t in maleTasks)
            MaleLobbyMontages.AddIfNotNull(t.Result);
        
        foreach (var t in femaleTasks)
            FemaleLobbyMontages.AddIfNotNull(t.Result);
    }
    
    
    public async Task EnsureAssetRegistryLoadedAsync()
    {
        if (_assetRegistryLoaded || Provider is null) return;

        await _assetRegistryLock.WaitAsync();
        try
        {
            if (_assetRegistryLoaded || Provider is null) return;
            await LoadAssetRegistries();
            _assetRegistryLoaded = true;
        }
        finally
        {
            _assetRegistryLock.Release();
        }
    }

    private async Task LoadAssetRegistries()
    {
        var assetRegistries = Provider.Files
            .Where(x => x.Key.Contains("AssetRegistry", StringComparison.OrdinalIgnoreCase)
                        && x.Key.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
                        && !x.Key.Contains("Editor", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        UpdateStatus($"Loading {assetRegistries.Length} Asset Registries");
        var results = new ConcurrentBag<FPartialAssetData[]>();

        await Parallel.ForEachAsync(assetRegistries,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 4, 16) },
            async (entry, _) =>
            {
                var (_, file) = entry;
                var assetArchive = await file.SafeCreateReaderAsync();
                if (assetArchive is null) return;

                try
                {
                    var assetRegistry = new FPartialAssetRegistryState(assetArchive);
                    results.Add(assetRegistry.PreallocatedAssetDataBuffers);
                    Log.Information("Loaded Asset Registry: {FilePath}", file.Path);
                }
                catch (Exception e)
                {
                    Log.Warning("Failed to load asset registry: {FilePath}", file.Path);
                    Log.Error(e.ToString());
                }
            });

        AssetRegistryByClass.Clear();
        foreach (var buffer in results)
        {
            AssetRegistry.AddRange(buffer);
            foreach (var entry in buffer)
            {
                var cls = entry.AssetClass.Text;
                if (string.IsNullOrEmpty(cls)) continue;
                if (!AssetRegistryByClass.TryGetValue(cls, out var list))
                {
                    list = new List<FPartialAssetData>(64);
                    AssetRegistryByClass[cls] = list;
                }
                list.Add(entry);
            }
        }
    }

    private async Task<string> GetTocPath(EFortniteVersion loadingType)
    {
        var onDemandText = string.Empty;
        switch (loadingType)
        {
            case EFortniteVersion.LatestInstalled:
            {
                var onDemandPath = Path.Combine(AppSettings.Installation.CurrentProfile.ArchiveDirectory, @"..\..\..\Cloud\IoStoreOnDemand.ini");
                if (File.Exists(onDemandPath)) onDemandText = await File.ReadAllTextAsync(onDemandPath);
                break;
            }
            case EFortniteVersion.LatestOnDemand:
            {
                var onDemandFile = LiveManifest?.Files.FirstOrDefault(x => x.FileName.Equals("Cloud/IoStoreOnDemand.ini", StringComparison.OrdinalIgnoreCase));
                if (onDemandFile is not null) onDemandText = onDemandFile.GetStream().ReadToEnd().BytesToString();
                break;
            }
        }

        if (string.IsNullOrEmpty(onDemandText)) return string.Empty;

        var onDemandIni = new ConfigIni();
        onDemandIni.Read(new StringReader(onDemandText));
        return onDemandIni
            .Sections.FirstOrDefault(section => section.Name?.Equals("Endpoint") ?? false)?
            .Tokens.OfType<InstructionToken>().FirstOrDefault(token => token.Key.Equals("TocPath"))?
            .Value.Replace("\"", string.Empty) ?? string.Empty;
    }
    
    private async Task LoadLocalKeys()
    {
        var mainKey = AppSettings.Installation.CurrentProfile.MainKey;
        if (mainKey.IsEmpty) mainKey = FileEncryptionKey.Empty;
                
        
        Log.Information("Submitting Local Main Key {Key}", mainKey.KeyString);
        await Provider.SubmitKeyAsync(Globals.ZERO_GUID, mainKey.EncryptionKey);

        await LoadLocalExtraKeys();
    }
    
    private async Task LoadLocalExtraKeys()
    {
        foreach (var vfs in Provider.UnloadedVfs.ToArray())
        {
            foreach (var extraKey in AppSettings.Installation.CurrentProfile.ExtraKeys)
            {
                if (extraKey.IsEmpty) continue;
                if (!vfs.TestAesKey(extraKey.EncryptionKey)) continue;
                        
                Log.Information("Submitting Local Extra Key {Key} with GUID {Guid} for {FileName}", extraKey.EncryptionKey, vfs.EncryptionKeyGuid, vfs.Name);
                await Provider.SubmitKeyAsync(vfs.EncryptionKeyGuid, extraKey.EncryptionKey);
            }
        }
    }
    
    private async Task<string?> GetEndpointMappings()
    {
        var mappings = _resolvedVersion?.Mappings;
        if (mappings?.Url is null) return null;

        var mappingsFilePath = Path.Combine(App.DataFolder.FullName, mappings.Url.SubstringAfterLast("/"));
        if (File.Exists(mappingsFilePath) && new FileInfo(mappingsFilePath).GetFileHashMD5().Equals(mappings.Md5Hash))
            return mappingsFilePath;
            
        var createdFile = await Api.DownloadFileAsync(mappings.Url, mappingsFilePath);
        if (createdFile is { Exists: false}) return null;
            
        File.SetCreationTime(mappingsFilePath, DateTime.Now);

        return mappingsFilePath;
    }

    private string? GetLocalMappings()
    {
        var usmapFiles = App.DataFolder.GetFiles("*.usmap");
        if (usmapFiles.Length <= 0) return null;

        var latestUsmap = usmapFiles.MaxBy(x => x.CreationTime);
        return latestUsmap?.FullName;
    }

    public async Task<(Bitmap Icon, string? DisplayName, string? ExportType)> ResolveGameFileAsync(string gameFilePath)
    {
        return await Task.Run(() =>
        {
            var fileName = gameFilePath.SubstringAfterLast("/").SubstringBefore(".");
            var fallbackIcon = ImageExtensions.AvaresBitmap("avares://FortnitePorting/Assets/Unreal/DataAsset_64x.png");

            if (!Provider.TryLoadPackage(Provider.FixPath(gameFilePath), out var package))
                return (fallbackIcon, fileName, null);

            var export = FindPrimaryExport(package, fileName);
            if (export is null)
                return (fallbackIcon, fileName, (string?) null);

            var (icon, displayName, exportType) = ResolveExportPreview(package, export);
            return (icon ?? fallbackIcon, displayName ?? fileName, exportType);
        });
    }

    private static ResolvedObject? FindPrimaryExport(IPackage package, string fileName)
    {
        ResolvedObject? namedExport = null;
        ResolvedObject? packageRootExport = null;

        for (var i = 0; i < package.ExportMapLength; i++)
        {
            var pointer = new FPackageIndex(package, i + 1).ResolvedObject;
            if (pointer?.Object is null) continue;

            var outer = pointer.Outer;
            var isPackageRoot = outer is null
                                || outer.ExportIndex < 0
                                || !ReferenceEquals(outer.Package, package);
            if (isPackageRoot)
                packageRootExport ??= pointer;

            var nameMatches = pointer.Name.Text.Equals(fileName, StringComparison.OrdinalIgnoreCase)
                              || pointer.Name.Text.Equals(fileName + "_C", StringComparison.OrdinalIgnoreCase);
            if (!nameMatches) continue;

            if (isPackageRoot)
                return pointer;

            namedExport ??= pointer;
        }

        return namedExport ?? packageRootExport;
    }

    private static (Bitmap? Icon, string? DisplayName, string? ExportType) ResolveExportPreview(
        IPackage package, ResolvedObject pointer)
    {
        var obj = ((AbstractUePackage) package).ConstructObject(pointer.Class, package);
        var exportType = obj.ExportType;
        string? displayName = null;
        Bitmap? icon = null;

        if (obj is UTexture && pointer.TryLoad(out var textureObj) &&
            textureObj is UTexture texture &&
            texture.Decode(maxMipSize: 128) is { } decodedTexture)
        {
            if (texture is UTextureCube)
                decodedTexture = decodedTexture.ToPanorama();

            return (decodedTexture.ToWriteableBitmap(), displayName, exportType);
        }

        if (obj.ExportType is "StaticMesh" or "SkeletalMesh"
            && pointer.TryLoad(out var meshObj)
            && MeshPreviewRenderer.TryRender(meshObj) is { } meshPreview)
        {
            return (meshPreview.ToWriteableBitmap(), displayName, exportType);
        }

        var assetLoader = AssetLoading.Categories
            .SelectMany(category => category.Loaders)
            .FirstOrDefault(loader => loader.ClassNames.Contains(obj.ExportType));
        if (assetLoader is not null && pointer.TryLoad(out var assetObj))
        {
            var iconPath = assetLoader.LowResIconHandler(assetObj) ?? assetLoader.HighResIconHandler(assetObj);
            if (iconPath is not null
                && package.Provider is { } provider
                && provider.TryLoadPackageObject<UTexture2D>(iconPath, out var iconTexture))
            {
                icon = iconTexture.Decode(maxMipSize: 128)?.ToWriteableBitmap();
            }
            displayName = assetLoader.DisplayNameHandler(assetObj);
            return (icon, displayName, exportType);
        }

        displayName = obj.GetAnyOrDefault<FText?>("DisplayName", "ItemName")?.Text;

        if (obj.GetEditorIconBitmap() is { } editorIcon)
            return (editorIcon, displayName, exportType);

        if (Exporter.DetermineExportType(obj) is var fnExportType and not EExportType.None
            && $"avares://FortnitePorting/Assets/FN/{fnExportType}.png" is { } exportIconPath
            && AssetLoader.Exists(new Uri(exportIconPath)))
        {
            return (ImageExtensions.AvaresBitmap(exportIconPath), displayName, exportType);
        }

        return (icon, displayName, exportType);
    }
}

public class LoadingStageAttribute : Attribute
{
    public string Name { get; }
    public int Stage { get; }
    public float Weight { get; }

    public LoadingStageAttribute(string name, int stage, float weight)
    {
        Name = name;
        Stage = stage;
        Weight = weight;
    }
}
record LoadingStage(MethodInfo Method, LoadingStageAttribute Attr);