using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using DynamicData;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Extensions;
using FortnitePorting.Services;
using FortnitePorting.Shared.Extensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using ImageExtensions = FortnitePorting.Extensions.ImageExtensions;

namespace FortnitePorting.Models.Map;


public partial class WorldPartitionMap : ObservableObject
{
    [ObservableProperty] private MapInfo _mapInfo;
    [ObservableProperty] private Bitmap? _mapBitmap;
    [ObservableProperty] private Bitmap? _maskBitmap;
    [ObservableProperty] private string _worldName = string.Empty;
    [ObservableProperty] private bool _dataLoaded = false;
    [ObservableProperty] private EMapTextureExportType _textureExportType = EMapTextureExportType.Minimap;
    
    [ObservableProperty] private bool _worldFlagsActors = true;
    [ObservableProperty] private bool _worldFlagsInstancedFoliage = true;
    [ObservableProperty] private bool _worldFlagsLandscape = true;
    [ObservableProperty] private bool _worldFlagsHLODs = true;

    [ObservableProperty] private bool _includeMainLevel;
    
    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private bool _minimapIncludeHlods = true;
    [ObservableProperty] private int _minimapResolutionIndex = 1; // 0 = 1K (1024), 1 = 2K (2048), 2 = 4K (4096)
    public static string[] MinimapResolutionOptions { get; } = ["1024 (1K)", "2048 (2K)", "4096 (4K)"];
    public int SelectedMinimapRenderSize => MinimapResolutionIndex switch { 0 => 1024, 2 => 4096, _ => 2048 };
    [ObservableProperty] private bool _isGeneratingMinimap;
    [ObservableProperty] private double _minimapProgress;
    [ObservableProperty] private bool _hasCachedMinimap;
    [ObservableProperty] private string _minimapStatusText = string.Empty;
    
    [ObservableProperty] private ObservableCollection<WorldPartitionGridMap> _selectedMaps = [];
    
    [ObservableProperty] private ObservableCollection<WorldPartitionGrid> _grids = [];
    public List<string> AlwaysLoadedSublevelPaths { get; } = [];
    private readonly List<int> _snapshotHlodCellIds = [];
    
    public DirectoryInfo MapsFolder => new(Path.Combine(App.ApplicationDataFolder.FullName, "Maps"));
    private string ExportPath => Path.Combine(MapsFolder.FullName, WorldName);
    private string MinimapCacheFolder => Path.Combine(MapsFolder.FullName, "MinimapCache");
    private string SafeCacheMapKey => string.Concat((MapInfo?.Name ?? WorldName ?? "Map").Select(c => char.IsLetterOrDigit(c) ? c : '_'));
    public string CachedMinimapPath => Path.Combine(MinimapCacheFolder, $"{SafeCacheMapKey}.webp");
    
    private UWorld? _world;
    private ULevel? _level;
    private ExportDataMeta? _exportMeta;

    public void Detach()
    {
        _world = null;
        _level = null;
        MapBitmap?.Dispose();
        MaskBitmap?.Dispose();
        MapBitmap = null;
        MaskBitmap = null;
    }

    private static readonly Color HeightBaseColor = Color.FromRgb(0x79, 0x79, 0x79);
    private static readonly Color NormalBaseColor = Color.FromRgb(0x7f, 0x7f, 0xFF);

    public WorldPartitionMap(MapInfo info)
    {
        MapInfo = info;
    }

    public async Task Load(Action<int, int>? onProgress = null)
    {
        if (MapInfo.IsSnapshot)
        {
            await LoadFromSnapshotAsync(onProgress);
            return;
        }

        if (UEParse.Provider is null)
        {
            MinimapStatusText = "No Fortnite game files mounted — import a .fpmap snapshot or load a game profile.";
            DataLoaded = true;
            onProgress?.Invoke(100, 100);
            return;
        }

        Grids = [];
        AlwaysLoadedSublevelPaths.Clear();
        onProgress?.Invoke(0, 100);
        
        if (!MapInfo.IsNonDisplay)
        {
            var maskTexture = await UEParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(MapInfo.UseMask ? MapInfo.MaskPath : "FortniteGame/Content/Global/Textures/Default/Blanks/T_White");
            maskTexture ??= await UEParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>("FortniteGame/Content/Global/Textures/Default/Blanks/T_White");
            using (var rawMask = maskTexture?.Decode()?.ToSkBitmap())
            using (var opacityMask = rawMask?.ToOpacityMask())
            {
                MaskBitmap = opacityMask?.ToWriteableBitmap();
            }

            // 1. Prefer user-generated cached orthographic minimap (WebP) for this exact map name!
            if (File.Exists(CachedMinimapPath))
            {
                try
                {
                    using var skBmp = SkiaSharp.SKBitmap.Decode(CachedMinimapPath);
                    if (skBmp is not null)
                    {
                        var dpi = skBmp.Width > 0 ? 96.0 * (skBmp.Width / 2048.0) : 96.0;
                        MapBitmap = skBmp.ToWriteableBitmap(dpi: dpi);
                        HasCachedMinimap = true;
                        MinimapStatusText = $"Loaded {skBmp.Width}x{skBmp.Height} orthographic WebP cache";
                    }
                }
                catch { HasCachedMinimap = false; }
            }

            // 2. Otherwise only load game MinimapPath if it genuinely belongs to this map (never leak another island's minimap!)
            if (MapBitmap is null)
            {
                HasCachedMinimap = false;
                var mapNameToken = (MapInfo.Name ?? string.Empty).Replace("_Terrain", "", StringComparison.OrdinalIgnoreCase);
                var minimapPath = MapInfo.MinimapPath ?? string.Empty;
                var isMismatchedMinimap = false;
                if (!string.IsNullOrWhiteSpace(minimapPath))
                {
                    var mmFile = Path.GetFileNameWithoutExtension(minimapPath);
                    var mmMatch = System.Text.RegularExpressions.Regex.Match(mmFile, @"^([A-Za-z0-9]+)_Terrain_Minimap", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (mmMatch.Success)
                    {
                        var mmToken = mmMatch.Groups[1].Value;
                        var isSharedApollo = mmToken.Equals("Apollo", StringComparison.OrdinalIgnoreCase);
                        isMismatchedMinimap = !isSharedApollo
                                              && !string.IsNullOrWhiteSpace(mapNameToken)
                                              && !mapNameToken.Contains(mmToken, StringComparison.OrdinalIgnoreCase);
                    }
                }

                if (!isMismatchedMinimap && !string.IsNullOrWhiteSpace(minimapPath))
                {
                    var mapTexture = await UEParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(minimapPath);
                    MapBitmap = mapTexture?.Decode()?.ToWriteableBitmap();
                }

                if (MapBitmap is null)
                {
                    using var emptyBmp = new SkiaSharp.SKBitmap(2048, 2048, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
                    emptyBmp.Erase(new SkiaSharp.SKColor(18, 22, 30, 255));
                    MapBitmap = emptyBmp.ToWriteableBitmap();
                    MinimapStatusText = "No minimap preview cached — click Generate Minimap Preview";
                }
            }
        }
        
        WorldName = MapInfo.MapPath.SubstringAfterLast("/");
        
        var loadedWorld = await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(MapInfo.MapPath);
        var loadedLevel = loadedWorld is not null ? await loadedWorld.PersistentLevel.LoadAsync<ULevel>() : null;
        if (loadedWorld is null || loadedLevel is null)
        {
            DataLoaded = true;
            return;
        }

        if (loadedWorld.StreamingLevels is { Length: > 0 })
        {
            var seenSub = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var slLazy in loadedWorld.StreamingLevels)
            {
                if (slLazy is null || slLazy.IsNull) continue;
                try
                {
                    if (slLazy.Load() is ULevelStreaming sl
                        && sl.WorldAsset?.AssetPathName.Text is { Length: > 0 } slPath
                        && seenSub.Add(slPath))
                    {
                        AlwaysLoadedSublevelPaths.Add(slPath);
                    }
                }
                catch { }
            }
        }

        var gridByPosition = new Dictionary<(int X, int Y), WorldPartitionGrid>();
        var gridLock = new object();

        void AddGridEntry(FVector position, string assetPath, int hlodLevel = 0, string gridName = "", FBox cellBounds = default, int loadingRangeCm = 0, bool isAlwaysLoaded = false, int hierarchicalLevel = 0)
        {
            var key = ((int)MathF.Round(position.X), (int)MathF.Round(position.Y));
            lock (gridLock)
            {
                if (gridByPosition.TryGetValue(key, out var targetGrid))
                {
                    targetGrid.AddMap(assetPath, hlodLevel, gridName, cellBounds, loadingRangeCm, isAlwaysLoaded, hierarchicalLevel);
                }
                else
                {
                    var grid = new WorldPartitionGrid(position, MapInfo);
                    grid.AddMap(assetPath, hlodLevel, gridName, cellBounds, loadingRangeCm, isAlwaysLoaded, hierarchicalLevel);
                    gridByPosition[key] = grid;
                }
            }
        }

        static int DetectHlodLevel(string? name, int hierarchicalLevel = 0)
        {
            // Only true World Partition HLOD grids (HLOD0_*, HLOD1_*, HLOD2_*) are HLOD proxies!
            // MainGrid HierarchicalLevel 1..N (roads, bridges, splines, large props) are REAL detail actors, NOT HLODs!
            if (string.IsNullOrEmpty(name)) return 0;
            if (name.Contains("HLOD2", StringComparison.OrdinalIgnoreCase)) return 3;
            if (name.Contains("HLOD1", StringComparison.OrdinalIgnoreCase)) return 2;
            if (name.Contains("HLOD0", StringComparison.OrdinalIgnoreCase) || name.Contains("HLOD", StringComparison.OrdinalIgnoreCase)) return 1;
            return 0;
        }

        var workerCount = Math.Clamp(Environment.ProcessorCount, 4, 16);

        async Task RuntimeHash(UObject runtimeHash)
        {
            // Build O(1) lookup dictionary instead of O(N^2) FirstOrDefault per cell!
            Dictionary<string, FSoftObjectPath>? cellStreamingLookup = null;
            var cellToStreamingData = runtimeHash.GetOrDefault<UScriptMap?>("CellToStreamingData");
            if (cellToStreamingData is not null)
            {
                cellStreamingLookup = new Dictionary<string, FSoftObjectPath>(cellToStreamingData.Properties.Count, StringComparer.Ordinal);
                foreach (var (keyProp, valProp) in cellToStreamingData.Properties)
                {
                    var keyName = keyProp.GetValue<FName?>()?.Text;
                    if (string.IsNullOrEmpty(keyName)) continue;
                    var worldData = valProp?.GetValue<FStructFallback>();
                    if (worldData?.GetOrDefault<FSoftObjectPath>("WorldAsset") is { } wa)
                        cellStreamingLookup[keyName] = wa;
                }
            }

            // NOTE: All FPackageIndex entries in a single RuntimeHash share the same IoPackage FArchive,
            // so iterate cells sequentially within each package while parallelizing across distinct StreamingObject packages!
            foreach (var streamingData in runtimeHash.GetOrDefault("RuntimeStreamingData", Array.Empty<FStructFallback>()))
            {
                var sdName = streamingData.GetOrDefault<FName?>("Name")?.Text ?? string.Empty;
                if (sdName.Contains("Collision", StringComparison.OrdinalIgnoreCase)
                    || sdName.Contains("Navigation", StringComparison.OrdinalIgnoreCase)
                    || sdName.Contains("Audio", StringComparison.OrdinalIgnoreCase))
                    continue;
                var sdLoadingRange = streamingData.GetOrDefault("LoadingRange", 0);
                var sdHlod = DetectHlodLevel(sdName);

                var cells = new List<(FPackageIndex Cell, bool IsAlwaysLoaded)>();
                foreach (var c in streamingData.GetOrDefault("SpatiallyLoadedCells", Array.Empty<FPackageIndex>()))
                    cells.Add((c, false));
                foreach (var c in streamingData.GetOrDefault("NonSpatiallyLoadedCells", Array.Empty<FPackageIndex>()))
                    cells.Add((c, true));

                foreach (var (cell, cellAlwaysLoaded) in cells)
                {
                    var gridCell = await cell.LoadAsync();
                    if (gridCell is null) continue;
                    
                    var position = FVector.ZeroVector;
                    var cellBounds = default(FBox);
                    var runtimeCellData = gridCell.Get<UObject>("RuntimeCellData");
                    var cellGridName = runtimeCellData.GetOrDefault<FName?>("GridName")?.Text ?? sdName;
                    var hierLevel = runtimeCellData.GetOrDefault("HierarchicalLevel", 0);
                    var hlodLevel = Math.Max(sdHlod, DetectHlodLevel(cellGridName, hierLevel));
                    if (hlodLevel == 0)
                        hlodLevel = DetectHlodLevel(gridCell.Name);
                    if (hlodLevel == 0 && gridCell.GetOrDefault("bIsHLOD", false))
                        hlodLevel = 1;

                    var boundsProperty = runtimeCellData.GetOrDefault<StructProperty?>("CellBounds");
                    if (boundsProperty?.GetValue<FBox>() is not { } bounds || (bounds.Max.X <= bounds.Min.X && bounds.Max.Y <= bounds.Min.Y))
                        bounds = runtimeCellData.GetOrDefault<StructProperty?>("ContentBounds")?.GetValue<FBox>() ?? default;
                    if (bounds.Max.X > bounds.Min.X || bounds.Max.Y > bounds.Min.Y)
                    {
                        cellBounds = bounds;
                        position = bounds.GetCenter();

                        // Snap to the true center of the MinGridDistance cell bucket symmetrically for + and - coordinates.
                        // Using `%` truncated toward zero, which shifted +cells by -0.5 cell, -cells by +0.5 cell, and merged cells across 0!
                        var step = MathF.Max(MapInfo.MinGridDistance, 1f);
                        position.X = MathF.Floor(position.X / step) * step + step * 0.5f;
                        position.Y = MathF.Floor(position.Y / step) * step + step * 0.5f;
                    }

                    FSoftObjectPath? worldAssetPath = null;
                    if (gridCell.GetOrDefault<UObject?>("LevelStreaming") is { } levelStreamingObject)
                    {
                        worldAssetPath = levelStreamingObject.Get<FSoftObjectPath>("WorldAsset");
                    }

                    if (worldAssetPath is null && cellStreamingLookup is not null && cellStreamingLookup.TryGetValue(gridCell.Name, out var mappedAsset))
                    {
                        worldAssetPath = mappedAsset;
                    }
                    
                    if (worldAssetPath is not { } worldAsset) continue;
                    AddGridEntry(position, worldAsset.AssetPathName.Text, hlodLevel, cellGridName, cellBounds, sdLoadingRange, cellAlwaysLoaded, hierLevel);
                }
            }
            
            foreach (var streamingGrid in runtimeHash.GetOrDefault("StreamingGrids", Array.Empty<FStructFallback>()))
            {
                var sgName = streamingGrid.GetOrDefault<FName?>("GridName")?.Text ?? string.Empty;
                if (sgName.Contains("Collision", StringComparison.OrdinalIgnoreCase)
                    || sgName.Contains("Navigation", StringComparison.OrdinalIgnoreCase)
                    || sgName.Contains("Audio", StringComparison.OrdinalIgnoreCase))
                    continue;
                var sgLoadingRange = streamingGrid.GetOrDefault("LoadingRange", 0);
                var sgHlod = DetectHlodLevel(sgName);

                foreach (var gridLevel in streamingGrid.GetOrDefault("GridLevels", Array.Empty<FStructFallback>()))
                foreach (var layerCell in gridLevel.GetOrDefault("LayerCells", Array.Empty<FStructFallback>()))
                foreach (var gridCell in layerCell.GetOrDefault("GridCells", Array.Empty<UObject>()))
                {
                    var levelStreaming = gridCell.GetOrDefault<UObject?>("LevelStreaming");
                    if (levelStreaming is null) continue;

                    var worldAsset = levelStreaming.Get<FSoftObjectPath>("WorldAsset");

                    var runtimeCellData = gridCell.Get<UObject>("RuntimeCellData");
                    var position = runtimeCellData.GetOrDefault<FVector>("Position");
                    var extent = runtimeCellData.GetOrDefault("Extent", 0f);
                    var cellBounds = extent > 0f
                        ? new FBox(new FVector(position.X - extent, position.Y - extent, -50000f), new FVector(position.X + extent, position.Y + extent, 50000f))
                        : default;
                    var hlodLevel = Math.Max(sgHlod, DetectHlodLevel(gridCell.Name, runtimeCellData.GetOrDefault("HierarchicalLevel", 0)));

                    AddGridEntry(position, worldAsset.AssetPathName.Text, hlodLevel, sgName, cellBounds, sgLoadingRange);
                }
            }
        }


        if (loadedLevel.GetOrDefault<UObject>("WorldSettings") is { } worldSettings
            && worldSettings.GetOrDefault<UObject>("WorldPartition") is { } worldPartition
            && worldPartition.GetOrDefault<UObject>("RuntimeHash") is { } worldPartitionRuntimeHash)
        {
            await RuntimeHash(worldPartitionRuntimeHash);
        }

        var worldNameForFilter = loadedWorld.Name;
        var streamingObjectFiles = UEParse.Provider.Files
            .Where(kvp => kvp.Key.Contains($"{worldNameForFilter}/_Generated_/StreamingObject", StringComparison.OrdinalIgnoreCase))
            .Select(kvp => kvp.Value)
            .ToArray();

        if (streamingObjectFiles.Length > 0)
        {
            var soDone = 0;
            var soTotal = streamingObjectFiles.Length;
            onProgress?.Invoke(1, soTotal + 2);
            await Parallel.ForEachAsync(streamingObjectFiles, new ParallelOptions { MaxDegreeOfParallelism = workerCount }, async (streamingObjectFile, _) =>
            {
                var streamingObjectPackage = await UEParse.Provider.LoadPackageAsync(streamingObjectFile);
                var streamingObjectRuntimeHash = streamingObjectPackage.GetExportOrNull("RuntimeHashExternalStreamingObjectBase", StringComparison.OrdinalIgnoreCase);
                if (streamingObjectRuntimeHash is null)
                {
                    foreach (var exp in streamingObjectPackage.GetExports())
                    {
                        if (exp.ExportType.Contains("RuntimeHash", StringComparison.OrdinalIgnoreCase)
                            || exp.Properties.Any(p => p.Name.Text.Equals("RuntimeStreamingData", StringComparison.OrdinalIgnoreCase)
                                                    || p.Name.Text.Equals("StreamingGrids", StringComparison.OrdinalIgnoreCase)))
                        {
                            streamingObjectRuntimeHash = exp;
                            break;
                        }
                    }
                }
                if (streamingObjectRuntimeHash is not null)
                    await RuntimeHash(streamingObjectRuntimeHash);
                var done = System.Threading.Interlocked.Increment(ref soDone);
                onProgress?.Invoke(done + 1, soTotal + 2);
            });
        }
        onProgress?.Invoke(100, 100);

        Grids = new ObservableCollection<WorldPartitionGrid>(gridByPosition.Values);

        // Release heavy UWorld/ULevel package graph immediately (reloaded lazily only if ExportLandscapeMaps is invoked)
        // and compact dead LOH buffers in RAM (0 disk/pagefile writes!)
        _world = null;
        _level = null;
        loadedWorld = null;
        loadedLevel = null;
        FortnitePorting.WindowModels.ModelPreviewWindowModel.CompactLohFast();
        
        Directory.CreateDirectory(ExportPath);
        DataLoaded = true;
    }

    [RelayCommand]
    public void ClearSelectedMaps()
    {
        Grids.ForEach(grid => grid.IsSelected = false);
        SelectedMaps.Clear();
        IncludeMainLevel = false;
    }
    
    [RelayCommand]
    public void SelectAllMaps()
    {
        SelectedMaps.Clear();
        Grids.ForEach(grid => grid.IsSelected = true);
        SelectedMaps.AddRange(Grids.SelectMany(x => x.Maps));
    }
    
    [RelayCommand]
    public async Task SetTextureExportType(EMapTextureExportType type)
    {
        TextureExportType = type;
    }


    [RelayCommand]
    public void ClearMinimapCache()
    {
        try
        {
            if (File.Exists(CachedMinimapPath))
                File.Delete(CachedMinimapPath);
            HasCachedMinimap = false;
            MapBitmap?.Dispose();
            MapBitmap = null;
            MinimapStatusText = "Minimap cache cleared";
        }
        catch (Exception ex)
        {
            MinimapStatusText = $"Clear failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task GenerateMinimapPreview()
    {
        if (IsGeneratingMinimap || !DataLoaded) return;
        IsGeneratingMinimap = true;
        MinimapProgress = 5;
        MinimapStatusText = MinimapIncludeHlods
            ? "Initializing background renderer (HLODs + Terrain + Water)..."
            : "Initializing background renderer (Terrain + Water)...";

        FortnitePorting.Windows.ModelPreviewWindow? viewer = null;
        var createdHidden = false;

        try
        {
            var cellsToStream = new List<WorldPartitionGridMap>();
            var persistentAndSubPaths = new List<string>();
            var unseenTreeL0Cells = new List<WorldPartitionGridMap>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(MapInfo.MapPath))
                persistentAndSubPaths.Add(MapInfo.MapPath);
            foreach (var subPath in AlwaysLoadedSublevelPaths)
            {
                if (seen.Add(subPath))
                    persistentAndSubPaths.Add(subPath);
            }
            if (MinimapIncludeHlods)
            {
                foreach (var g in Grids)
                {
                    foreach (var m in g.Maps)
                    {
                        if ((m.IsAlwaysLoaded || m.HierarchicalLevel >= 2) && seen.Add(m.Path))
                            cellsToStream.Add(m);
                        else if (!m.IsAlwaysLoaded && m.HlodLevel == 0 && m.HierarchicalLevel == 0 && seen.Add(m.Path))
                            unseenTreeL0Cells.Add(m);
                    }
                    foreach (var hm in g.HlodMaps)
                    {
                        if (seen.Add(hm.Path))
                            cellsToStream.Add(hm);
                    }
                }
            }

            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | (MinimapIncludeHlods ? EWorldFlags.HLODs : 0);

            (viewer, createdHidden) = await FortnitePorting.Windows.ModelPreviewWindow.GetOrOpenHiddenForBackgroundRenderAsync();
            var totalMinimapWork = Math.Max(1, cellsToStream.Count + (persistentAndSubPaths.Count > 0 ? 1 : 0) + (unseenTreeL0Cells.Count > 0 ? unseenTreeL0Cells.Count : 0));
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(totalMinimapWork, MapInfo);

            Task pendingUpload = Task.CompletedTask;
            var done = 0;

            if (persistentAndSubPaths.Count > 0)
            {
                var pMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                pMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | (MinimapIncludeHlods ? EWorldFlags.HLODs : 0);
                pMeta.SkipLandscapeActors = true;
                var pLoaded = new List<UObject>();
                foreach (var pp in persistentAndSubPaths)
                {
                    if (await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(pp) is { } pw)
                        pLoaded.Add(pw);
                }
                if (pLoaded.Count > 0)
                {
                    var pExp = await Exporter.ExportWorldChunkForViewerAsync(pLoaded, pMeta);
                    done++;
                    FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                    if (pExp.Length > 0)
                        pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(pExp, done, totalMinimapWork);
                }
            }

            if (cellsToStream.Count > 0)
            {
                var batchSize = 24;
                var workers = Math.Clamp(Environment.ProcessorCount, 4, 12);
                for (var start = 0; start < cellsToStream.Count; start += batchSize)
                {
                    var cnt = Math.Min(batchSize, cellsToStream.Count - start);
                    var loaded = new UObject?[cnt];
                    await Parallel.ForEachAsync(Enumerable.Range(0, cnt), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(cnt, workers) }, async (i, _) =>
                    {
                        loaded[i] = await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(cellsToStream[start + i].Path);
                    });
                    var worlds = loaded.Where(w => w is not null).Cast<UObject>().ToList();
                    var chunkExports = worlds.Count > 0 ? await Exporter.ExportWorldChunkForViewerAsync(worlds, exportMeta) : [];
                    await pendingUpload;
                    done += cnt;
                    FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                    if (chunkExports.Length > 0)
                        pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, done, totalMinimapWork);

                    var pct = 10.0 + (done / (double)totalMinimapWork) * 35.0;
                    TaskService.PostDispatcher(() =>
                    {
                        MinimapProgress = pct;
                        MinimapStatusText = $"Streaming HLOD cells ({done}/{totalMinimapWork})...";
                    });
                }
            }
            if (MinimapIncludeHlods && unseenTreeL0Cells.Count > 0)
            {
                var treeMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                treeMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage;
                treeMeta.SkipLandscapeActors = true;
                treeMeta.OnlyTreeImpostors = true;
                var tBatch = 32;
                var tWorkers = Math.Clamp(Environment.ProcessorCount, 4, 12);
                for (var start = 0; start < unseenTreeL0Cells.Count; start += tBatch)
                {
                    var cnt = Math.Min(tBatch, unseenTreeL0Cells.Count - start);
                    var loaded = new UObject?[cnt];
                    await Parallel.ForEachAsync(Enumerable.Range(0, cnt), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(cnt, tWorkers) }, async (i, _) =>
                    {
                        loaded[i] = await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(unseenTreeL0Cells[start + i].Path);
                    });
                    var worlds = loaded.Where(w => w is not null).Cast<UObject>().ToList();
                    var chunkExports = worlds.Count > 0 ? await Exporter.ExportWorldChunkForViewerAsync(worlds, treeMeta) : [];
                    await pendingUpload;
                    done += cnt;
                    FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                    if (chunkExports.Length > 0)
                        pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, done, totalMinimapWork);
                }
            }
            await pendingUpload;
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(totalMinimapWork);

            var vm = viewer.WindowModel;
            var prevSettings = (
                vm.UseTextures, vm.ShowWater, vm.EnableFog, vm.EnableSkyClouds, vm.EnableShadows,
                vm.EnableAmbientOcclusion, vm.EnableCelShading, vm.EnableWaterSsr, vm.ShowGeneratedTerrainFoliage,
                vm.EnableSmallObjectCulling, vm.EnableFrustumCulling, vm.IncludeHlods, vm.HlodSwitchDistance);

            // Always Textures ON + 3D Terrain ON + Water ON + Fog/Cel/AO/SmallCull OFF for clean orthographic minimap
            await TaskService.RunDispatcherAsync(() =>
            {
                MinimapProgress = 50;
                MinimapStatusText = "Loading 3D terrain, water & textures...";
                vm.UseTextures = true;
                vm.ShowWater = true;
                vm.EnableWaterSsr = false;
                vm.EnableFog = false;
                vm.EnableSkyClouds = false;
                vm.EnableShadows = true;
                vm.EnableAmbientOcclusion = false;
                vm.EnableCelShading = false;
                vm.ShowGeneratedTerrainFoliage = false;
                vm.EnableSmallObjectCulling = false;
                vm.EnableFrustumCulling = false;
                vm.IncludeHlods = MinimapIncludeHlods;
                if (MinimapIncludeHlods) vm.HlodSwitchDistance = 80f;
            });
            await Task.Delay(120);
            for (var i = 0; i < 400 && vm.IsLoading; i++)
                await Task.Delay(80);

            await TaskService.RunDispatcherAsync(() =>
            {
                MinimapProgress = 65;
                vm.ShowTerrain = true;
            });
            await Task.Delay(200);
            for (var i = 0; i < 160 && vm.IsLoadingTerrain; i++)
                await Task.Delay(200);
            await Task.Delay(250);

            var renderSize = SelectedMinimapRenderSize;
            const int gridRefSize = 2048;
            await TaskService.RunDispatcherAsync(() =>
            {
                MinimapProgress = 82;
                MinimapStatusText = $"Rendering {renderSize}x{renderSize} grid-aligned orthographic minimap...";
            });

            // Switch camera to EXACT GRID-ALIGNED TRUE ORTHOGRAPHIC TOP-DOWN (1:1 mathematical match with WorldPartitionGrid!)
            var oldUseOrtho = false;
            var oldOrthoHalf = 1200f;
            OpenTK.Mathematics.Vector3 oldPos = default;
            OpenTK.Mathematics.Vector3 oldFwd = default;
            var captureReadyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            vm.Context?.EnqueueCommand(() =>
            {
                try
                {
                    var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    if (vm.Scene?.ActiveCamera is { } cam && ms is not null)
                    {
                        oldUseOrtho = cam.UseOrthographic;
                        oldOrthoHalf = cam.OrthoHalfHeight;
                        oldPos = cam.Transform.Position;
                        oldFwd = cam.Forward;

                        cam.UseOrthographic = true;
                        cam.OrthoUpOverride = MapInfo.RotateGrid
                            ? new OpenTK.Mathematics.Vector3(1f, 0f, 0f)
                            : new OpenTK.Mathematics.Vector3(0f, 0f, -1f);

                        if (MapInfo.Scale > 0.0001f)
                        {
                            // Mathematical identity matching WorldPartitionGrid.OffsetMargin & CellSize on a 2048-DIP MapImage:
                            //   px = 1024 + (rx * Scale + XOffset) / 2   =>  rx_center = -XOffset / Scale (UE cm)
                            //   py = 1024 + (ry * Scale + YOffset) / 2   =>  ry_center = -YOffset / Scale (UE cm)
                            //   halfExtent = (2048 / Scale) * 0.01f      (OpenGL meters)
                            var rxCenterCm = -MapInfo.XOffset / MapInfo.Scale;
                            var ryCenterCm = -MapInfo.YOffset / MapInfo.Scale;
                            var ueCenterX = MapInfo.RotateGrid ? -ryCenterCm : rxCenterCm;
                            var ueCenterY = MapInfo.RotateGrid ? rxCenterCm : ryCenterCm;
                            cam.OrthoHalfHeight = (gridRefSize / MapInfo.Scale) * 0.01f;
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(ueCenterX * 0.01f, 1800f, ueCenterY * 0.01f);
                        }
                        else
                        {
                            var (center, radius) = ms.GetWorldBounds();
                            cam.OrthoHalfHeight = Math.Clamp(radius * 0.92f, 350f, 1800f);
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(center.X, 1800f, center.Z);
                        }
                        cam.Forward = new OpenTK.Mathematics.Vector3(0f, -1f, 0f);
                    }
                }
                finally { captureReadyTcs.TrySetResult(); }
            });
            await captureReadyTcs.Task;

            if (vm.Context is not null)
            {
                // Render directly at native 2048x2048 2K offscreen FBO (1:1 with grid DIP space)
                var (rgba, w, h) = await vm.Context.CaptureOffscreenAsync(renderSize, renderSize);

                if (!createdHidden)
                {
                    vm.Context.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.UseOrthographic = oldUseOrtho;
                            cam.OrthoHalfHeight = oldOrthoHalf;
                            cam.OrthoUpOverride = null;
                            cam.Transform.Position = oldPos;
                            cam.Forward = oldFwd;
                        }
                    });
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.UseTextures = prevSettings.UseTextures;
                        vm.ShowWater = prevSettings.ShowWater;
                        vm.EnableFog = prevSettings.EnableFog;
                        vm.EnableSkyClouds = prevSettings.EnableSkyClouds;
                        vm.EnableShadows = prevSettings.EnableShadows;
                        vm.EnableAmbientOcclusion = prevSettings.EnableAmbientOcclusion;
                        vm.EnableCelShading = prevSettings.EnableCelShading;
                        vm.EnableWaterSsr = prevSettings.EnableWaterSsr;
                        vm.ShowGeneratedTerrainFoliage = prevSettings.ShowGeneratedTerrainFoliage;
                        vm.EnableSmallObjectCulling = prevSettings.EnableSmallObjectCulling;
                        vm.EnableFrustumCulling = prevSettings.EnableFrustumCulling;
                        vm.IncludeHlods = prevSettings.IncludeHlods;
                        vm.HlodSwitchDistance = prevSettings.HlodSwitchDistance;
                    });
                }

                await TaskService.RunDispatcherAsync(() =>
                {
                    MinimapProgress = 92;
                    MinimapStatusText = "Sharpening, boosting contrast & encoding 2K WebP...";
                });

                // Flip vertically, apply crisp unsharp-mask + subtle contrast/saturation boost, and encode 2K WebP (Q=95)
                Directory.CreateDirectory(MinimapCacheFolder);
                var stride = w * 4;
                var flipped = new byte[rgba.Length];
                for (var y = 0; y < h; y++)
                    Buffer.BlockCopy(rgba, (h - 1 - y) * stride, flipped, y * stride, stride);

                var enhanced = new byte[flipped.Length];
                await Task.Run(() =>
                {
                    const float sharp = 0.38f;
                    const float contrast = 1.11f;
                    const float sat = 1.07f;
                    Parallel.For(0, h, y =>
                    {
                        var yPrev = Math.Max(0, y - 1);
                        var yNext = Math.Min(h - 1, y + 1);
                        var row = y * stride;
                        var rowU = yPrev * stride;
                        var rowD = yNext * stride;
                        for (var x = 0; x < w; x++)
                        {
                            var xL = Math.Max(0, x - 1) * 4;
                            var xC = x * 4;
                            var xR = Math.Min(w - 1, x + 1) * 4;
                            var idx = row + xC;

                            // 4-neighbor unsharp mask (crisp roads, cliffs & rooftops)
                            var rC = (float)flipped[idx];
                            var gC = (float)flipped[idx + 1];
                            var bC = (float)flipped[idx + 2];

                            var rBlur = (flipped[rowU + xC] + flipped[rowD + xC] + flipped[row + xL] + flipped[row + xR]) * 0.25f;
                            var gBlur = (flipped[rowU + xC + 1] + flipped[rowD + xC + 1] + flipped[row + xL + 1] + flipped[row + xR + 1]) * 0.25f;
                            var bBlur = (flipped[rowU + xC + 2] + flipped[rowD + xC + 2] + flipped[row + xL + 2] + flipped[row + xR + 2]) * 0.25f;

                            var r = rC + (rC - rBlur) * sharp;
                            var g = gC + (gC - gBlur) * sharp;
                            var b = bC + (bC - bBlur) * sharp;

                            // Subtle S-curve contrast + vibrancy boost
                            r = (r - 128f) * contrast + 128f;
                            g = (g - 128f) * contrast + 128f;
                            b = (b - 128f) * contrast + 128f;

                            var luma = r * 0.299f + g * 0.587f + b * 0.114f;
                            r = luma + (r - luma) * sat;
                            g = luma + (g - luma) * sat;
                            b = luma + (b - luma) * sat;

                            enhanced[idx] = (byte)Math.Clamp((int)(r + 0.5f), 0, 255);
                            enhanced[idx + 1] = (byte)Math.Clamp((int)(g + 0.5f), 0, 255);
                            enhanced[idx + 2] = (byte)Math.Clamp((int)(b + 0.5f), 0, 255);
                            enhanced[idx + 3] = 255;
                        }
                    });
                });

                using var finalBmp = new SkiaSharp.SKBitmap(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
                System.Runtime.InteropServices.Marshal.Copy(enhanced, 0, finalBmp.GetPixels(), enhanced.Length);
                using var skImg = SkiaSharp.SKImage.FromBitmap(finalBmp);
                using var encoded = skImg.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 95);
                var tmpMinimapPath = CachedMinimapPath + ".tmp";
                await File.WriteAllBytesAsync(tmpMinimapPath, encoded.ToArray());
                File.Move(tmpMinimapPath, CachedMinimapPath, overwrite: true);

                var kb = new FileInfo(CachedMinimapPath).Length / 1024.0;
                var displayDpi = 96.0 * (w / (double)gridRefSize);
                await TaskService.RunDispatcherAsync(() =>
                {
                    MapBitmap?.Dispose();
                    MapBitmap = finalBmp.ToWriteableBitmap(dpi: displayDpi);
                    HasCachedMinimap = true;
                    MinimapProgress = 100;
                    MinimapStatusText = $"Cached {w}x{h} WebP ({kb:0} KB)";
                });
            }
        }
        catch (Exception ex)
        {
            MinimapStatusText = $"Minimap error: {ex.Message}";
        }
        finally
        {
            if (viewer?.WindowModel?.Context is { } ctx)
            {
                ctx.EnqueueCommand(() =>
                {
                    if (viewer.WindowModel.Scene?.ActiveCamera is { } cam)
                    {
                        cam.UseOrthographic = false;
                        cam.OrthoUpOverride = null;
                    }
                });
            }
            if (createdHidden && viewer is not null)
            {
                try
                {
                    await viewer.WindowModel.UnloadSceneAndFreeRamAsync();
                    await TaskService.RunDispatcherAsync(() => viewer.Close());
                    await Task.Run(FortnitePorting.WindowModels.ModelPreviewWindowModel.TrimWorkingSet);
                }
                catch
                {
                    // Ignore cleanup errors on window teardown
                }
            }
            await TaskService.RunDispatcherAsync(() =>
            {
                IsGeneratingMinimap = false;
                MinimapProgress = 0;
            });
        }
    }

    [RelayCommand]
    public async Task ExportImage()
    {
        if (TextureExportType == EMapTextureExportType.Minimap)
        {
            MapBitmap.Save(GetExportPath($"Minimap_{WorldName}"));
            MaskBitmap.Save(GetExportPath($"Minimap_Mask_{WorldName}"));
            App.Launch(ExportPath);
        }
        else
        {
            await ExportLandscapeMaps(TextureExportType);
        }
    }
    
    public async Task LoadFromSnapshotAsync(Action<int, int>? onProgress = null)
    {
        if (UEParse.Provider is null)
        {
            MinimapStatusText = "No Fortnite game files mounted — import a .fpmap snapshot or load a game profile.";
            DataLoaded = true;
            onProgress?.Invoke(100, 100);
            return;
        }

        Grids = [];
        AlwaysLoadedSublevelPaths.Clear();
        _snapshotHlodCellIds.Clear();
        onProgress?.Invoke(10, 100);

        if (string.IsNullOrWhiteSpace(MapInfo.SnapshotPath) || !File.Exists(MapInfo.SnapshotPath))
        {
            MinimapStatusText = "Snapshot file not found (moved or deleted)";
            DataLoaded = true;
            onProgress?.Invoke(100, 100);
            return;
        }

        byte[]? minimapBytes = null;
        FortnitePorting.Rendering.MapSnapshot.FpmapManifest manifest;
        try
        {
            manifest = await Task.Run(() => FortnitePorting.Rendering.MapSnapshot.FpmapReader.PeekManifest(MapInfo.SnapshotPath, out minimapBytes));
        }
        catch (Exception ex)
        {
            MinimapStatusText = $"Failed to open .fpmap: {ex.Message}";
            DataLoaded = true;
            onProgress?.Invoke(100, 100);
            return;
        }

        MapInfo.Name = manifest.Name;
        MapInfo.MapPath = manifest.SourceMapPath;
        MapInfo.Scale = manifest.MinimapScale > 0f ? manifest.MinimapScale : 0.0146f;
        MapInfo.XOffset = manifest.XOffset;
        MapInfo.YOffset = manifest.YOffset;
        MapInfo.MinGridDistance = manifest.MinGridDistance > 0 ? manifest.MinGridDistance : 12800;
        MapInfo.RotateGrid = manifest.RotateGrid;
        WorldName = manifest.Name;

        // Decode embedded minimap (or clean dark fallback)
        Bitmap? loadedMinimap = null;
        if (minimapBytes is { Length: > 0 })
        {
            try
            {
                using var skBmp = SkiaSharp.SKBitmap.Decode(minimapBytes);
                if (skBmp is not null)
                {
                    var dpi = skBmp.Width > 0 ? 96.0 * (skBmp.Width / 2048.0) : 96.0;
                    loadedMinimap = skBmp.ToWriteableBitmap(dpi: dpi);
                }
            }
            catch { }
        }
        if (loadedMinimap is null)
        {
            using var emptyBmp = new SkiaSharp.SKBitmap(2048, 2048, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
            emptyBmp.Erase(new SkiaSharp.SKColor(18, 22, 30, 255));
            loadedMinimap = emptyBmp.ToWriteableBitmap();
        }
        using var whiteMask = new SkiaSharp.SKBitmap(64, 64, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
        whiteMask.Erase(new SkiaSharp.SKColor(255, 255, 255, 255));
        var maskBmp = whiteMask.ToWriteableBitmap();

        var gridByKey = new Dictionary<(int GX, int GZ), WorldPartitionGrid>();
        var l0Cells = manifest.Cells.Where(c => c.HlodLevel == 0).ToList();
        var baseCellSizeM = l0Cells.Count > 0 && l0Cells[0].CellSizeM > 1f
            ? l0Cells[0].CellSizeM
            : (manifest.MinGridDistance > 0 ? manifest.MinGridDistance * 0.01f : 128f);
        MapInfo.MinGridDistance = (int)MathF.Round(baseCellSizeM * 100f);

        // If snapshot lacks valid minimap scale, fit the L0 grid cleanly into the 2048x2048 canvas!
        if (MapInfo.Scale <= 0.0001f && l0Cells.Count > 0)
        {
            var minGx = l0Cells.Min(c => c.GridX);
            var maxGx = l0Cells.Max(c => c.GridX);
            var minGz = l0Cells.Min(c => c.GridZ);
            var maxGz = l0Cells.Max(c => c.GridZ);
            var spanM = MathF.Max((maxGx - minGx + 1) * baseCellSizeM, (maxGz - minGz + 1) * baseCellSizeM);
            MapInfo.Scale = spanM > 1f ? 1840f / (spanM * 100f) : 0.0146f;
            var cxCm = ((minGx + maxGx + 1) * 0.5f) * baseCellSizeM * 100f;
            var cyCm = ((minGz + maxGz + 1) * 0.5f) * baseCellSizeM * 100f;
            MapInfo.XOffset = (int)MathF.Round(-cxCm * MapInfo.Scale);
            MapInfo.YOffset = (int)MathF.Round(-cyCm * MapInfo.Scale);
        }

        // Only add clickable L0 cells snapped strictly to exact regular grid centers (no object-centroid jitter,
        // no dead non-selectable HLOD-only squares blocking clicks!).
        for (var i = 0; i < manifest.Cells.Count; i++)
        {
            var c = manifest.Cells[i];
            if (c.HlodLevel > 0)
            {
                _snapshotHlodCellIds.Add(c.CellId);
                continue;
            }

            var cellSize = c.CellSizeM > 1f ? c.CellSizeM : baseCellSizeM;
            var minX = c.GridX * cellSize;
            var maxX = (c.GridX + 1) * cellSize;
            var minZ = c.GridZ * cellSize;
            var maxZ = (c.GridZ + 1) * cellSize;

            var uePos = new FVector((minX + maxX) * 50f, (minZ + maxZ) * 50f, 0f);
            var boundsCm = new FBox(new FVector(minX * 100f, minZ * 100f, -10000f), new FVector(maxX * 100f, maxZ * 100f, 10000f));
            var gKey = (c.GridX, c.GridZ);
            if (!gridByKey.TryGetValue(gKey, out var grid))
            {
                grid = new WorldPartitionGrid(uePos, MapInfo);
                gridByKey[gKey] = grid;
            }
            var gMap = new WorldPartitionGridMap($"fpmap://{manifest.Name}/{c.Name}")
            {
                HlodLevel = 0,
                IsAlwaysLoaded = c.IsAlwaysLoaded,
                GridName = c.Name,
                CellBounds = boundsCm,
                SnapshotCellId = c.CellId
            };
            gMap.StatusChanged += (_, _) => grid.NotifyGridBrushChanged();
            grid.Maps.Add(gMap);
        }

        var totalL0 = l0Cells.Count;
        var orderedGrids = gridByKey.Values.Where(g => g.Maps.Count > 0).ToList();
        await TaskService.RunDispatcherAsync(() =>
        {
            MapBitmap?.Dispose();
            MaskBitmap?.Dispose();
            MapBitmap = loadedMinimap;
            MaskBitmap = maskBmp;
            HasCachedMinimap = false;
            Grids = new ObservableCollection<WorldPartitionGrid>(orderedGrids);
            var mb = new FileInfo(MapInfo.SnapshotPath).Length / (1024.0 * 1024.0);
            MinimapStatusText = $"Offline .fpmap ({mb:0.0} MB) • {totalL0} cells • {manifest.TotalMeshes:N0} meshes • {manifest.TextureMode}";
            DataLoaded = true;
        });
        onProgress?.Invoke(100, 100);
    }

    [RelayCommand]
    public async Task Export()
    {
        if (MapInfo.IsSnapshot)
        {
            IsExporting = true;
            try
            {
                if (string.IsNullOrWhiteSpace(MapInfo.SnapshotPath) || !File.Exists(MapInfo.SnapshotPath))
                {
                    Info.Message("Snapshot Not Found", $"Could not find snapshot file:\n{MapInfo.SnapshotPath}");
                    return;
                }
                if (_snapshotHlodCellIds.Count == 0 && Grids.Count == 0)
                    await LoadFromSnapshotAsync();
                var allL0Count = Grids.Sum(g => g.Maps.Count);
                var selectedIds = new HashSet<int>();
                foreach (var sm in SelectedMaps.ToArray())
                {
                    if (sm.SnapshotCellId >= 0)
                        selectedIds.Add(sm.SnapshotCellId);
                }
                // Treat selecting every L0 cell (or zero cells) as full load; for partial loads, include HLOD IDs when checked.
                HashSet<int>? filterIds = null;
                if (selectedIds.Count > 0 && selectedIds.Count < allL0Count)
                {
                    filterIds = new HashSet<int>(selectedIds);
                    if (WorldFlagsHLODs)
                    {
                        for (var hi = 0; hi < _snapshotHlodCellIds.Count; hi++)
                            filterIds.Add(_snapshotHlodCellIds[hi]);
                    }
                }
                var viewer = await FortnitePorting.Windows.ModelPreviewWindow.GetOrOpenForStreamingAsync();
                await viewer.WindowModel.LoadFpmapSnapshotAsync(
                    MapInfo.SnapshotPath,
                    selectedCellIds: filterIds,
                    includeTerrain: WorldFlagsLandscape,
                    includeWater: true,
                    includeTextures: true,
                    includeHlods: WorldFlagsHLODs);
                ClearSelectedMaps();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[FPMAP] Failed to open snapshot {Path}", MapInfo.SnapshotPath);
                Info.Message("Snapshot Error", $"Failed to load .fpmap snapshot:\n{ex.Message}");
            }
            finally
            {
                IsExporting = false;
            }
            return;
        }

        _exportMeta = AppSettings.ExportSettings.CreateExportMeta(MapVM.ExportLocation);
        IsExporting = true;
        
        try
        {
            _exportMeta.WorldFlags = 0;
            if (WorldFlagsActors) _exportMeta.WorldFlags |= EWorldFlags.Actors;
            if (WorldFlagsInstancedFoliage) _exportMeta.WorldFlags |= EWorldFlags.InstancedFoliage;
            if (WorldFlagsLandscape) _exportMeta.WorldFlags |= EWorldFlags.Landscape;
            if (WorldFlagsHLODs) _exportMeta.WorldFlags |= EWorldFlags.HLODs;

            SelectedMaps.ForEach(map => map.Status = EWorldPartitionGridMapStatus.Waiting);
            
            var exportedProperly = true;
            if (_exportMeta.ExportLocation is EExportLocation.Viewer)
            {
                var uniqueMaps = new List<WorldPartitionGridMap>();
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var map in SelectedMaps.ToArray())
                {
                    if (!seenPaths.Add(map.Path))
                    {
                        map.Status = EWorldPartitionGridMapStatus.Finished;
                        continue;
                    }
                    map.Status = EWorldPartitionGridMapStatus.Exporting;
                    uniqueMaps.Add(map);
                }
                // Always include UE5 NonSpatiallyLoadedCells (AlwaysLoaded) + overlapping macro HierarchicalLevel >= 1 cells
                // (huge RVT cliffs, roads, bridges, landmarks) so partial-region loads never leave missing terrain cliffs!
                // Also record the exact explicitly selected L0 spatial detail bounds so unloaded HLOD cells (e.g. Turtle)
                // NEVER disappear up close just because an AlwaysLoaded/Macro prop overlapped their 128m cell!
                var explicitDetailBounds = new List<(float MinX, float MinZ, float MaxX, float MaxZ)>(uniqueMaps.Count);
                var selMinX = float.MaxValue;
                var selMinY = float.MaxValue;
                var selMaxX = float.MinValue;
                var selMaxY = float.MinValue;
                var hasSelBounds = false;
                for (var i = 0; i < uniqueMaps.Count; i++)
                {
                    var um = uniqueMaps[i];
                    var cb = um.CellBounds;
                    if (cb.Max.X > cb.Min.X || cb.Max.Y > cb.Min.Y)
                    {
                        selMinX = MathF.Min(selMinX, cb.Min.X);
                        selMinY = MathF.Min(selMinY, cb.Min.Y);
                        selMaxX = MathF.Max(selMaxX, cb.Max.X);
                        selMaxY = MathF.Max(selMaxY, cb.Max.Y);
                        hasSelBounds = true;
                        if (!um.IsAlwaysLoaded && um.HlodLevel == 0 && um.HierarchicalLevel == 0)
                            explicitDetailBounds.Add((cb.Min.X * 0.01f, cb.Min.Y * 0.01f, cb.Max.X * 0.01f, cb.Max.Y * 0.01f));
                    }
                }
                foreach (var g in Grids)
                {
                    foreach (var m in g.Maps)
                    {
                        var includeMacro = m.IsAlwaysLoaded || m.HierarchicalLevel >= 2;
                        if (!includeMacro && hasSelBounds && m.HierarchicalLevel >= 1)
                        {
                            var cb = m.CellBounds;
                            if (cb.Max.X >= selMinX && cb.Min.X <= selMaxX && cb.Max.Y >= selMinY && cb.Min.Y <= selMaxY)
                                includeMacro = true;
                        }
                        if (includeMacro && seenPaths.Add(m.Path))
                            uniqueMaps.Add(m);
                    }
                }
                var unloadedTreeL0Cells = new List<WorldPartitionGridMap>();
                if (WorldFlagsHLODs)
                {
                    // Always include ALL map HLOD0/HLOD1 cells AND harvest 2-tri Octahedral Impostor trees
                    // from all unloaded MainGrid L0 cells so forests render across 100% of the island!
                    foreach (var g in Grids)
                    {
                        foreach (var m in g.Maps)
                        {
                            if (m.IsAlwaysLoaded || m.HlodLevel != 0 || m.HierarchicalLevel > 1 || seenPaths.Contains(m.Path))
                                continue;
                            var cb = m.CellBounds;
                            if (cb.Max.X > cb.Min.X || cb.Max.Y > cb.Min.Y)
                            {
                                var cx = (cb.Min.X + cb.Max.X) * 0.005f;
                                var cz = (cb.Min.Y + cb.Max.Y) * 0.005f;
                                var inExplicit = false;
                                for (var eb = 0; eb < explicitDetailBounds.Count; eb++)
                                {
                                    var b = explicitDetailBounds[eb];
                                    if (cx >= b.MinX && cx <= b.MaxX && cz >= b.MinZ && cz <= b.MaxZ)
                                    {
                                        inExplicit = true;
                                        break;
                                    }
                                }
                                if (inExplicit) continue;
                            }
                            unloadedTreeL0Cells.Add(m);
                        }
                        foreach (var hlodMap in g.HlodMaps)
                        {
                            if (seenPaths.Add(hlodMap.Path))
                                uniqueMaps.Add(hlodMap);
                        }
                    }
                }

                // PersistentLevel + AlwaysLoaded ULevelStreaming sublevels (MegaWall, Vista, Background mountains, global landmarks)
                var persistentPaths = new List<string>();
                if (!string.IsNullOrEmpty(MapInfo.MapPath))
                    persistentPaths.Add(MapInfo.MapPath);
                foreach (var slPath in AlwaysLoadedSublevelPaths)
                {
                    if (seenPaths.Add(slPath))
                        persistentPaths.Add(slPath);
                }

                // Pipelined adaptive-batch streaming directly into the 3D Viewer:
                // - Uses all CPU cores (capped gently on <=16 GB RAM PCs to prevent pagefile swap!)
                // - Overlaps CPU cell loading/parsing (batch N+1) with GPU upload (batch N)
                // - Clears per-batch UStaticMesh cache after every batch (ZERO IoPackage accumulation!)
                // - Advances LOH compaction high-water mark so full 1,042-cell maps NEVER stall in repeated Gen2 GCs!
                var isConstrainedRam = FortnitePorting.Services.SystemStorageMonitor.IsConstrainedRamMachine;
                var batchSize = isConstrainedRam ? 16 : 48;
                var loadWorkers = isConstrainedRam
                    ? Math.Clamp(Environment.ProcessorCount - 1, 4, 8)
                    : Math.Clamp(Environment.ProcessorCount, 4, 16);
                var lohHeadroomBytes = FortnitePorting.WindowModels.ModelPreviewWindowModel.ComputeStreamingLohHeadroomBytes();
                var totalStreamCount = uniqueMaps.Count + (persistentPaths.Count > 0 ? 1 : 0) + unloadedTreeL0Cells.Count;

                var viewer = await FortnitePorting.Windows.ModelPreviewWindow.GetOrOpenForStreamingAsync();
                await viewer.WindowModel.BeginStreamingWorldLoadAsync(Math.Max(1, totalStreamCount), MapInfo);
                if (explicitDetailBounds.Count > 0)
                    viewer.WindowModel.SetLoadedDetailCellBounds(explicitDetailBounds);

                var nextLohThresholdBytes = GC.GetTotalMemory(false) + lohHeadroomBytes;
                var doneCells = 0;
                Task pendingGpuUpload = Task.CompletedTask;

                try
                {
                    if (persistentPaths.Count > 0 && !_exportMeta.CancellationToken.IsCancellationRequested)
                    {
                        var pMeta = AppSettings.ExportSettings.CreateExportMeta(MapVM.ExportLocation);
                        pMeta.WorldFlags = _exportMeta.WorldFlags;
                        pMeta.SkipLandscapeActors = true;
                        var pWorlds = new List<UObject>();
                        foreach (var pp in persistentPaths)
                        {
                            if (await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(pp) is { } pw)
                                pWorlds.Add(pw);
                        }
                        if (pWorlds.Count > 0)
                        {
                            var pExports = await Exporter.ExportWorldChunkForViewerAsync(pWorlds, pMeta);
                            doneCells++;
                            FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                            if (pExports.Length > 0)
                                pendingGpuUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(pExports, doneCells, totalStreamCount);
                        }
                    }

                    await pendingGpuUpload;
                    pendingGpuUpload = Task.CompletedTask;

                    if (uniqueMaps.Count > 0 && !_exportMeta.CancellationToken.IsCancellationRequested)
                    {
                        var cellPaths = uniqueMaps.Select(m => m.Path).ToArray();
                        await Exporter.StreamWorldCellsForViewerAsync(
                            cellPaths,
                            _exportMeta,
                            (exports, doneSnap) => viewer.WindowModel.AppendStreamingWorldChunkAsync(exports, doneSnap, totalStreamCount),
                            idx => uniqueMaps[idx].Status = EWorldPartitionGridMapStatus.Finished,
                            doneSnap => viewer.WindowModel.UpdateStreamingProgress(doneSnap, totalStreamCount),
                            startDoneCount: doneCells,
                            chunkTargetSize: batchSize,
                            workerOverride: loadWorkers);
                        doneCells += uniqueMaps.Count;
                    }
                    exportedProperly = !_exportMeta.CancellationToken.IsCancellationRequested;

                    if (unloadedTreeL0Cells.Count > 0 && !_exportMeta.CancellationToken.IsCancellationRequested)
                    {
                        var treeMeta = AppSettings.ExportSettings.CreateExportMeta(MapVM.ExportLocation);
                        treeMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage;
                        treeMeta.SkipLandscapeActors = true;
                        treeMeta.OnlyTreeImpostors = true;
                        var treePaths = unloadedTreeL0Cells.Select(m => m.Path).ToArray();
                        await Exporter.StreamWorldCellsForViewerAsync(
                            treePaths,
                            treeMeta,
                            (exports, doneSnap) => viewer.WindowModel.AppendStreamingWorldChunkAsync(exports, doneSnap, totalStreamCount),
                            _ => { },
                            doneSnap => viewer.WindowModel.UpdateStreamingProgress(doneSnap, totalStreamCount),
                            startDoneCount: doneCells,
                            chunkTargetSize: isConstrainedRam ? 48 : 64,
                            workerOverride: loadWorkers);
                        doneCells += unloadedTreeL0Cells.Count;
                    }
                }
                finally
                {
                    (UEParse.Provider as global::CUE4Parse.FileProvider.Vfs.AbstractVfsFileProvider)?.EndScopedIoPackageCache();
                }

                await viewer.WindowModel.FinishStreamingWorldLoadAsync(Math.Max(1, totalStreamCount));
            }
            else
            {
                foreach (var map in SelectedMaps.ToArray())
                {
                    map.Status = EWorldPartitionGridMapStatus.Exporting;
                    
                    var world = await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(map.Path);
                    if (world is null) continue;
                    
                    exportedProperly &= await Exporter.Export(world, EExportType.World, _exportMeta);
                    
                    if (_exportMeta.CancellationToken.IsCancellationRequested)
                    {
                        exportedProperly = false;
                        break;
                    }
                    
                    map.Status = EWorldPartitionGridMapStatus.Finished;
                }
            }
            
            if (exportedProperly && SupaBase.IsLoggedIn)
            {
                await SupaBase.PostExports(
                    SelectedMaps
                        .Select(map => map.Path)
                );
            }
            
            SelectedMaps.ForEach(map => map.Status = EWorldPartitionGridMapStatus.None);
            if (exportedProperly)
                ClearSelectedMaps();
        }
        finally
        {
            _exportMeta?.Dispose();
            _exportMeta = null;
            IsExporting = false;
        }
    }

    [RelayCommand]
    public void CancelExport()
    {
        _exportMeta?.Cancel();
    }

    [RelayCommand]
    public async Task Refresh()
    {
        Grids.Clear();
        ClearSelectedMaps();
        await Load();
    }

    private async Task ExportLandscapeMaps(EMapTextureExportType exportType)
    {
        var heightTileInfos = new List<MapTextureTileInfo>();
        var weightmapTileInfos = new Dictionary<string, List<MapTextureTileInfo>>();
        
        async Task<int> CollectTileInfos(ULevel level)
        {
            var proxyDetectedCount = 0;
            foreach (var actorLazy in level.Actors)
            {
                if (actorLazy.IsNull) continue;
                
                var actor = await actorLazy.LoadAsync();
                if (actor is null) continue;
                
                if (actor is not ALandscapeProxy && actor.ExportType != "Landscape") continue;

                proxyDetectedCount++;
                
                var landscapeComponents = actor.GetOrDefault("LandscapeComponents", Array.Empty<UObject>());
                foreach (var landscapeComponent in landscapeComponents)
                {
                    var x = landscapeComponent.GetOrDefault<int>("SectionBaseX");
                    var y = landscapeComponent.GetOrDefault<int>("SectionBaseY");
                    
                    switch (exportType)
                    {
                        case EMapTextureExportType.Height or EMapTextureExportType.Normal
                            when landscapeComponent.TryGetValue(out UTexture2D heightTexture, "HeightmapTexture"):
                        {
                            heightTileInfos.Add(new MapTextureTileInfo(heightTexture.DecodeImageSharp()!, x, y));
                            break;
                        }
                        case EMapTextureExportType.Weight 
                        when landscapeComponent.TryGetValue(out UTexture2D[] weightmapTextures, "WeightmapTextures")
                             && landscapeComponent.TryGetValue(out FWeightmapLayerAllocationInfo[] weightmapAllocations, "WeightmapLayerAllocations"):
                        {
                            var weightmapImages = weightmapTextures.Select(tex => tex.DecodeImageSharp()).ToList();
                            foreach (var weightmapLayerInfo in weightmapAllocations)
                            {
                                var layerInfo = await weightmapLayerInfo.LayerInfo.LoadAsync();
                                var layerName = layerInfo.Get<FName>("LayerName").Text;
                                weightmapTileInfos.TryAdd(layerName, []);
                                weightmapTileInfos[layerName].Add(new MapTextureTileInfo(weightmapImages[weightmapLayerInfo.WeightmapTextureIndex]!, x, y, weightmapLayerInfo.WeightmapTextureChannel));
                            }

                            break;
                        }
                    }
                }
            }

            return proxyDetectedCount;
        }

        var levelToScan = _level;
        if (levelToScan is null)
        {
            var tempWorld = await UEParse.Provider.SafeLoadPackageObjectAsync<UWorld>(MapInfo.MapPath);
            levelToScan = tempWorld is not null ? await tempWorld.PersistentLevel.LoadAsync<ULevel>() : null;
        }
        if (levelToScan is null) return;

        var proxyCount = await CollectTileInfos(levelToScan);

        if (proxyCount == 0)
        {
            var worldSettings = levelToScan.Get<UObject>("WorldSettings");
            var worldPartition = worldSettings.Get<UObject>("WorldPartition");
            var runtimeHash = worldPartition.Get<UObject>("RuntimeHash");
            foreach (var streamingGrid in runtimeHash.GetOrDefault("StreamingGrids", Array.Empty<FStructFallback>()))
            {
                foreach (var gridLevel in streamingGrid.GetOrDefault("GridLevels", Array.Empty<FStructFallback>()))
                foreach (var layerCell in gridLevel.GetOrDefault("LayerCells", Array.Empty<FStructFallback>()))
                foreach (var gridCell in layerCell.GetOrDefault("GridCells", Array.Empty<UObject>()))
                {
                    var levelStreaming = gridCell.GetOrDefault<UObject?>("LevelStreaming");
                    if (levelStreaming is null) continue;

                    var worldAsset = levelStreaming.Get<FSoftObjectPath>("WorldAsset");
                    var world = await worldAsset.LoadAsync<UWorld>();
                    var level = await world.PersistentLevel.LoadAsync<ULevel>();
                    proxyCount += await CollectTileInfos(level);
                }

                break;
            }
        }

        try
        {
        switch (exportType)
        {
            case EMapTextureExportType.Height:
            {
                async Task ExportHeightMap(string folderName = "")
                {
                    using var heightImage = new Image<L16>(2048, 2048);
                    heightImage.Mutate(ctx => ctx.Fill(MapInfo.Name.Equals("Rufus") ? Color.Black : HeightBaseColor));

                    var minX = Math.Abs(heightTileInfos.Min(x => x.X));
                    var minY = Math.Abs(heightTileInfos.Min(x => x.Y));

                    var normalizedTiles = heightTileInfos.Select(info => info with { X = info.X + minX, Y = info.Y + minY });
                    foreach (var heightTileInfo in normalizedTiles)
                    {
                        if (heightTileInfo.Image.Width > 128 || heightTileInfo.Image.Height > 128) continue;
                        PixelOperations(heightTileInfo, (color, x, y, _) =>
                        {
                            if (x < 0 || y < 0 || x >= 2048 || y >= 2048) return;
                            
                            var correctedColor = (ushort) ((color.R << 8) | color.G);
                            heightImage[x, y] = new L16(correctedColor);
                        });
                    }

                    await heightImage.SaveAsPngAsync(GetExportPath($"Height_{WorldName}", folderName));
                }
                
                if (MapInfo.Name.Equals("Rufus"))
                {
                    await ExportHeightMap("BaseMap");
                    await ExportHeightMap("SnowBiome");
                }
                else
                {
                    await ExportHeightMap();
                }
                break;
            }
            case EMapTextureExportType.Normal:
            {
                async Task ExportNormalMap(string folderName = "", Predicate<MapTextureTileInfo>? predicate = null)
                {
                    using var normalImage = new Image<Rgb24>(2048, 2048);
                    normalImage.Mutate(ctx => ctx.Fill(NormalBaseColor));
                    
                    var minX = Math.Abs(heightTileInfos.Min(x => x.X));
                    var minY = Math.Abs(heightTileInfos.Min(x => x.Y));

                    var normalizedTiles = heightTileInfos.Select(info => info with { X = info.X + minX, Y = info.Y + minY });
                    foreach (var heightTileInfo in normalizedTiles)
                    {
                        if (predicate is not null && !predicate(heightTileInfo)) continue;
                        PixelOperations(heightTileInfo, (color, x, y, _) =>
                        {
                            if (x < 0 || y < 0 || x >= 2048 || y >= 2048) return;
                            
                            normalImage[x, y] = new Rgb24(color.B, color.A, 0xFF);
                        });
                    }

                    await normalImage.SaveAsPngAsync(GetExportPath($"Normal_{WorldName}", folderName));
                }
                
                if (MapInfo.Name.Equals("Rufus"))
                {
                    await ExportNormalMap("BaseMap", info => info.Image.Width <= 128 || info.Image.Height <= 128);
                    await ExportNormalMap("SnowBiome", info => info.Image.Width > 128 || info.Image.Height > 128);
                }
                else
                {
                    await ExportNormalMap(predicate: info => info.Image is { Width: <= 128, Height: <= 128 });
                }
               
                break;
            }
            case EMapTextureExportType.Weight:
            {
                async Task ExportWeightMap(string layerName, List<MapTextureTileInfo> weightTileInfos, string folderName = "", Predicate<MapTextureTileInfo>? predicate = null)
                {
                    using var weightImage = new Image<L8>(2048, 2048);
                    
                    var minX = Math.Abs(weightTileInfos.Min(x => x.X));
                    var minY = Math.Abs(weightTileInfos.Min(x => x.Y));

                    var normalizedTiles = weightTileInfos.Select(info => info with { X = info.X + minX, Y = info.Y + minY });
                    foreach (var weightTileInfo in normalizedTiles)
                    {
                        if (predicate is not null && !predicate(weightTileInfo)) continue;
                        PixelOperations(weightTileInfo, (color, x, y, channel) =>
                        {
                            if (x < 0 || y < 0 || x >= 2048 || y >= 2048) return;
                            
                            var l8 = channel switch
                            {
                                0 => color.R,
                                1 => color.G,
                                2 => color.B,
                                3 => color.A,
                                _ => (byte)0
                            };

                            weightImage[x, y] = new L8(l8);
                        });
                    }
                    
                    await weightImage.SaveAsPngAsync(GetExportPath($"Weight_{layerName}_{WorldName}", folderName));
                }
                
                foreach (var (layerName, weightTileInfos) in weightmapTileInfos)
                {
                    if (MapInfo.Name.Equals("Rufus"))
                    {
                        await ExportWeightMap(layerName, weightTileInfos, "BaseMap", info => info.Image.Width <= 128 || info.Image.Height <= 128);
                        await ExportWeightMap(layerName, weightTileInfos, "SnowBiome", info => info.Image.Width > 128 || info.Image.Height > 128);
                    }
                    else
                    {
                        await ExportWeightMap(layerName, weightTileInfos, predicate: info => info.Image is { Width: <= 128, Height: <= 128 });
                    }
                }
                break;
            }
        }
        }
        finally
        {
            foreach (var info in heightTileInfos)
                info.Image.Dispose();
            var disposedWeightImages = new HashSet<Image<Rgba32>>(ReferenceEqualityComparer.Instance);
            foreach (var list in weightmapTileInfos.Values)
            {
                foreach (var info in list)
                {
                    if (disposedWeightImages.Add(info.Image))
                        info.Image.Dispose();
                }
            }
        }
        
        App.Launch(ExportPath);
    }

    private string GetExportPath(string name, string folderName = "")
    {
        if (!string.IsNullOrEmpty(folderName))
        {
            var folderPath = Path.Combine(ExportPath, folderName);
            Directory.CreateDirectory(folderPath);
            return Path.Combine(folderPath, name + ".png");

        }
        return Path.Combine(ExportPath, name + ".png");
    }
    
    private void PixelOperations(MapTextureTileInfo tileInfo, Action<Rgba32, int, int, int> action)
    {
        tileInfo.Image.ProcessPixelRows(accessor =>
        {
            for (var texY = 0; texY < accessor.Height; texY++)
            {
                var row = accessor.GetRowSpan(texY);
                var yOffset = texY + tileInfo.Y;
                for (var texX = 0; texX < row.Length; texX++)
                {
                    action(row[texX], texX + tileInfo.X, yOffset, tileInfo.ChannelIndex);
                }
            }
        });
    }
}


public record MapTextureTileInfo(Image<Rgba32> Image, int X, int Y, int ChannelIndex = -1);

public enum EMapTextureExportType
{
    [Description("Minimap")]
    Minimap,
    
    [Description("Heightmap")]
    Height,
    
    [Description("Normalmap")]
    Normal,
    
    [Description("Weightmaps")]
    Weight
}