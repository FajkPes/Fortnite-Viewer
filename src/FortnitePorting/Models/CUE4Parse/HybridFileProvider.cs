using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Utils;
using EpicManifestParser.UE;

namespace FortnitePorting.Models.CUE4Parse;

public class HybridFileProvider : AbstractVfsFileProvider
{
    public bool LoadExtraDirectories;
    public bool LoadOnDemandTocs;
    private readonly DirectoryInfo WorkingDirectory;
    private readonly IEnumerable<DirectoryInfo> ExtraDirectories;
    private const SearchOption SearchOption = System.IO.SearchOption.AllDirectories;
    
    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = SearchOption == SearchOption.AllDirectories,
        IgnoreInaccessible = true,
    };

    public HybridFileProvider(VersionContainer? version = null)  : base(version, StringComparer.OrdinalIgnoreCase)
    {
        SkipReferencedTextures = true;
    }

    public HybridFileProvider(string directory, List<DirectoryInfo>? extraDirectories = null, VersionContainer? version = null) : this(version)
    {
        WorkingDirectory = new DirectoryInfo(directory);
        ExtraDirectories = extraDirectories?.Where(dir => dir.Exists) ?? [];
        SkipReferencedTextures = true;
    }

    public override void Initialize()
    {
        InitializeAsync().GetAwaiter().GetResult();
    }

    public async Task InitializeAsync()
    {
        if (!WorkingDirectory.Exists) 
            throw new DirectoryNotFoundException($"Provided installation folder does not exist: {WorkingDirectory.FullName}");
        
        await RegisterFiles(WorkingDirectory);
        
        if (LoadExtraDirectories)
        {
            foreach (var extraDirectory in ExtraDirectories)
            {
                await RegisterFiles(extraDirectory);
            }
        }
    }

    public async Task RegisterFiles(DirectoryInfo directory)
    {
        var archivePaths = new List<string>(256);
        var onDemandPaths = LoadOnDemandTocs ? new List<string>(64) : null;
        var existingUtocs = LoadOnDemandTocs ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        var existingUcas = LoadOnDemandTocs ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;

        foreach (var file in directory.EnumerateFiles("*.*", EnumerationOptions))
        {
            var extension = file.Extension.SubstringAfter('.').ToLowerInvariant();
            if (extension is "pak" or "utoc")
            {
                archivePaths.Add(file.FullName);
                if (existingUtocs is not null && extension == "utoc" && file.Length > 0)
                    existingUtocs.Add(file.FullName);
            }
            else if (existingUcas is not null && extension == "ucas")
            {
                existingUcas.Add(file.FullName);
            }
            else if (onDemandPaths is not null && extension == "uondemandtoc")
            {
                onDemandPaths.Add(file.FullName);
            }
        }

        if (archivePaths.Count > 0)
        {
            var lastStatusTick = 0L;
            var registered = 0;
            var workers = Math.Clamp(Environment.ProcessorCount, 4, 12);
            UEParse.UpdateStatus($"Registering {archivePaths.Count} archives...", logToSerilog: false);
            Parallel.ForEach(archivePaths, new ParallelOptions { MaxDegreeOfParallelism = workers }, path =>
            {
                // Uses FRandomAccessFileStreamArchive (FileShare.ReadWrite | FileShare.Delete + lock-free RandomAccess.Read)
                // instead of IsConcurrent FStreamArchive which opened & leaked a new OS file handle on EVERY chunk read!
                RegisterVfs(path);
                var done = System.Threading.Interlocked.Increment(ref registered);
                var now = Environment.TickCount64;
                if (now - System.Threading.Interlocked.Read(ref lastStatusTick) >= 150)
                {
                    System.Threading.Interlocked.Exchange(ref lastStatusTick, now);
                    UEParse.UpdateStatus($"Registering archives ({done}/{archivePaths.Count})", logToSerilog: false);
                }
            });
        }

        var skippedDuplicateOnDemand = 0;
        var loadedOnDemand = 0;
        var failedOnDemand = 0;
        if (onDemandPaths is { Count: > 0 })
        {
            // Keep downloads bounded and sequential on first cache miss so large StreamOnDemand TOCs
            // (e.g. pakchunk100ondemand-WindowsClient, ~128 MB) do not spike RAM/sockets on startup.
            for (var i = 0; i < onDemandPaths.Count; i++)
            {
                var odPath = onDemandPaths[i];
                // Skip redundant .uondemandtoc when the identical local pre-downloaded .utoc + .ucas already exist on disk
                // (prevents 1.3M+ duplicate VFS entries, saves ~1.5-2 GB startup RAM, and prevents OnDemand from shadowing local files!)
                var localUtocPath = Path.ChangeExtension(odPath, ".utoc");
                var localUcasPath = Path.ChangeExtension(odPath, ".ucas");
                if (existingUtocs!.Contains(localUtocPath) && existingUcas!.Contains(localUcasPath))
                {
                    skippedDuplicateOnDemand++;
                    continue;
                }

                try
                {
                    var odName = Path.GetFileName(odPath);
                    UEParse.UpdateStatus($"Loading StreamOnDemand {odName} ({i + 1}/{onDemandPaths.Count})", logToSerilog: false);
                    var archive = new FByteArchive(odPath, await File.ReadAllBytesAsync(odPath), Versions);
                    var ioChunkToc = new IoChunkToc(archive);
                    await RegisterVfsAsync(ioChunkToc);
                    loadedOnDemand++;
                }
                catch (Exception ex)
                {
                    failedOnDemand++;
                    Serilog.Log.Warning(ex, "Failed to register local .uondemandtoc {Path}", odPath);
                }
            }
        }

        if (skippedDuplicateOnDemand > 0 || loadedOnDemand > 0 || failedOnDemand > 0)
        {
            Serilog.Log.Information("Local .uondemandtoc summary: loaded={Loaded} failed={Failed} skippedDuplicate={Skipped}",
                loadedOnDemand, failedOnDemand, skippedDuplicateOnDemand);
        }
    }
    
    public async Task RegisterFiles(FBuildPatchAppManifest manifest)
    {
        var targetCacheDirectory = Path.Combine(UEParse.CacheFolder.FullName, "uondemandtoc", manifest.Meta.BuildVersion);
        Directory.CreateDirectory(targetCacheDirectory);

        var fileMap = new Dictionary<string, FFileManifest>(manifest.Files.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var mf in manifest.Files)
            fileMap.TryAdd(mf.FileName, mf);
        
        var lastStatusTick = 0L;
        foreach (var file in manifest.Files)
        {
            if (!file.FileName.Contains("FortniteGame/Content/Paks")) continue;
            
            var extension = file.FileName.SubstringAfter('.').ToLowerInvariant();
            if (extension is "pak" or "utoc")
            {
                var now = Environment.TickCount64;
                if (now - lastStatusTick >= 150)
                {
                    lastStatusTick = now;
                    UEParse.UpdateStatus($"Registering {file.FileName.SubstringAfterLast("/")}", logToSerilog: false);
                }
                RegisterVfs(file.FileName, (Stream[]) [file.GetStream()],
                    name => new FStreamArchive(name, fileMap[name].GetStream()));
            }
            else if (extension is "uondemandtoc" && LoadOnDemandTocs)
            {
                var targetPath = Path.Combine(targetCacheDirectory, file.FileName.SubstringAfterLast("/"));
                if (!File.Exists(targetPath))
                {
                    await using var fileStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write);
                    await file.GetStream().CopyToAsync(fileStream);
                }
                
                var archive = new FByteArchive(targetPath, await File.ReadAllBytesAsync(targetPath), Versions);
                var ioChunkToc = new IoChunkToc(archive);
                
                await RegisterVfsAsync(ioChunkToc);
            }

        }
    }
}