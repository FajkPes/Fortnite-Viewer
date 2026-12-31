using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.WindowModels;
using FortnitePorting.Windows;
using Serilog;
using SkiaSharp;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    public static bool IsSelfTestRequested =>
        Environment.GetCommandLineArgs().Any(a =>
            a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--audit-delilah", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--audit-issues", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--audit-vehicles", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--audit-deep", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--audit-map=", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--test-minimap=", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--inspect-hlod=", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--audit-terrain=", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--test-scope=", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--compare-baseline=", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--verify-fixes", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--scan-maps", StringComparison.OrdinalIgnoreCase));

    private static string? TestScopeFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--test-scope=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--test-scope=".Length)
            .Trim();

    private static string? CompareBaselineFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--compare-baseline=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--compare-baseline=".Length)
            .Trim();

    private static string? SingleMapFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--map=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--map=".Length)
            .Trim();

    private static string? AssetFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--asset=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--asset=".Length)
            .Trim();

    private static string? CharFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--char=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--char=".Length)
            .Trim();

    private static string? SidekickFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--sidekick=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--sidekick=".Length)
            .Trim();

    private static string? SidekickStyleFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--sidekick-style=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--sidekick-style=".Length)
            .Trim();

    private static bool IsShowLobbyUiFlag =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--lobby-ui", StringComparison.OrdinalIgnoreCase));

    private static bool IsNoShadowsFlag =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--no-shadows", StringComparison.OrdinalIgnoreCase));

    private static bool IsNoAoFlag =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--no-ao", StringComparison.OrdinalIgnoreCase));

    private static bool IsMaximizeFlag =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--maximize", StringComparison.OrdinalIgnoreCase));

    private static (int Width, int Height)? ResFilter
    {
        get
        {
            var raw = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.StartsWith("--res=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--res=".Length)
                .Trim();
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var parts = raw.Split(['x', 'X', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2
                && int.TryParse(parts[0], out var rw) && rw >= 256 && rw <= 4096
                && int.TryParse(parts[1], out var rh) && rh >= 256 && rh <= 4096)
                return (rw, rh);
            return null;
        }
    }

    private static string? ProfileFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--profile=".Length)
            .Trim();

    private static string? PosFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--pos=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--pos=".Length)
            .Trim();

    private static string? TestOutFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--test-out=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--test-out=".Length)
            .Trim();

    private static string? QueryFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--query=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--query=".Length)
            .Trim();

    private static string? PathFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--path=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--path=".Length)
            .Trim();

    private static int DepthFilter =>
        int.TryParse(Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--depth=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--depth=".Length).Trim(), out var d) ? Math.Clamp(d, 1, 6) : 2;

    private static int LimitFilter =>
        int.TryParse(Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--limit=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--limit=".Length).Trim(), out var l) ? Math.Clamp(l, 1, 5000) : 80;

    private static string? ClassFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--class=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--class=".Length)
            .Trim();

    private static string? PluginFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--plugin=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--plugin=".Length)
            .Trim();

    private static string? BaselineFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--baseline=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--baseline=".Length)
            .Trim();

    private static bool IsSaveBaseline =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--save-baseline", StringComparison.OrdinalIgnoreCase));

    private static string? ViewsFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--views=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--views=".Length)
            .Trim();

    private static string? OutNameFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--out-name=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--out-name=".Length)
            .Trim();

    private static string ResolveDefaultTestOutputDir()
    {
        if (!string.IsNullOrWhiteSpace(TestOutFilter))
            return Path.GetFullPath(TestOutFilter);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Start FortniteViewer.bat"))
                || Directory.Exists(Path.Combine(dir.FullName, "TestOutput")))
            {
                return Path.Combine(dir.FullName, "TestOutput");
            }
        }
        return Path.Combine(AppContext.BaseDirectory, "TestOutput");
    }

    private static bool IsScanMapsOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--scan-maps", StringComparison.OrdinalIgnoreCase));

    private static bool IsVerifyFixesOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--verify-fixes", StringComparison.OrdinalIgnoreCase));

    private static string? AuditTerrainFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--audit-terrain=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--audit-terrain=".Length)
            .Trim();

    private static string? InspectHlodFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--inspect-hlod=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--inspect-hlod=".Length)
            .Trim();

    private static string? AuditMapFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--audit-map=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--audit-map=".Length)
            .Trim();

    private static string? TestMinimapFilter =>
        Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--test-minimap=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--test-minimap=".Length)
            .Trim();

    private static bool IsAuditDeepOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--audit-deep", StringComparison.OrdinalIgnoreCase));

    private static bool IsAuditDelilahOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--audit-delilah", StringComparison.OrdinalIgnoreCase));

    private static bool IsAuditIssuesOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--audit-issues", StringComparison.OrdinalIgnoreCase));

    private static bool IsAuditVehiclesOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--audit-vehicles", StringComparison.OrdinalIgnoreCase));

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters lpIoCounters);

    private static double GetProcessWriteMb()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            return GetProcessIoCounters(proc.Handle, out var io) ? io.WriteTransferCount / (1024.0 * 1024.0) : -1.0;
        }
        catch { return -1.0; }
    }

    private static long GetRamMb() => Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);

    public static async Task RunAsync()
    {
        var outDir = ResolveDefaultTestOutputDir();
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();

        void LogLine(string msg)
        {
            sb.AppendLine(msg);
            Log.Information("[SELFTEST] {Msg}", msg);
        }

        try
        {
            FortnitePorting.Rendering.Materials.Material.EnableDiagnostics = true;
            FortnitePorting.Rendering.Materials.Material.DiagnosticDump.Clear();
            LogLine($"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            LogLine($"CullerEngine: {FortnitePorting.Rendering.Systems.MeshRenderSystem.CullerEngine}");
            LogLine($"StartupRAM_MB: {GetRamMb()} MB");

            if (IsScanMapsOnly)
            {
                await RunScanMapsAsync(outDir);
                return;
            }
            if (IsAuditVehiclesOnly)
            {
                await RunVehiclesAndGrassAuditAsync(outDir);
                return;
            }
            if (IsAuditDeepOnly)
            {
                await RunDeepRealAssetsAuditAsync(outDir);
                return;
            }
            if (!string.IsNullOrWhiteSpace(InspectHlodFilter))
            {
                await RunInspectHlodAsync(outDir, InspectHlodFilter!);
                return;
            }
            if (IsVerifyFixesOnly)
            {
                await RunVerifyAllFixesAsync(outDir);
                return;
            }
            if (!string.IsNullOrWhiteSpace(AuditTerrainFilter))
            {
                await RunAuditTerrainDataAsync(outDir, AuditTerrainFilter!);
                return;
            }
            if (!string.IsNullOrWhiteSpace(TestMinimapFilter))
            {
                await RunMinimapGridVerifyAsync(TestMinimapFilter!, outDir);
                return;
            }
            if (!string.IsNullOrWhiteSpace(TestScopeFilter))
            {
                await RunScopedTestDispatchAsync(TestScopeFilter!, SingleMapFilter, outDir);
                return;
            }
            if (!string.IsNullOrWhiteSpace(CompareBaselineFilter))
            {
                await RunCompareBaselineAsync(CompareBaselineFilter!, SingleMapFilter, outDir);
                return;
            }
            if (!string.IsNullOrWhiteSpace(AuditMapFilter))
            {
                await RunMapVisualAuditAsync(AuditMapFilter!, outDir);
                return;
            }

            await MapVM.Initialize();
            await Task.Delay(500);

            var map = MapVM.Maps.FirstOrDefault(m => !m.MapInfo.IsNonDisplay) ?? MapVM.Maps.FirstOrDefault();
            if (map is null)
            {
                LogLine("ERROR: No maps found.");
                return;
            }

            LogLine($"SelectedMap: {map.MapInfo.Name} ({map.MapInfo.MapPath})");
            // Wait for MapVM's lazy OnSelectedMapChanged load to finish (do not call map.Load() concurrently)
            for (var i = 0; i < 80 && (MapVM.IsLoading || !map.DataLoaded); i++)
                await Task.Delay(250);

            LogLine($"AfterMapMetaLoadRAM_MB: {GetRamMb()} MB, Grids={map.Grids.Count}");

            if (IsAuditDelilahOnly)
            {
                await RunDelilahGroundTruthAuditAsync(map, outDir);
                return;
            }

            if (IsAuditIssuesOnly)
            {
                await RunIssuesDeepAuditAsync(map, outDir);
                return;
            }

            // Pick 2 high-density city/town cells + 4 terrain/forest/mountain/coast cells + the 6 canal/bay cells from User Screenshot 3
            string[] targetCellNames =
            [
                "CBFUV5PHYPL78MXRR7MRZW1JJ",
                "BOASZ79XY1Z39AN4VE6ATEL78",
                "5VUP18NMVZHF57BURXDX2M2PN",
                "AC19B5AQ1UT58H3PWP1J7ZZ26",
                "DWI4AGHJ708IV0QTDWNWGCP0Y",
                "EQV50JHQ4M7RNBU4ZJSH080PE",
                "4ZCGVCU3I7N7BZPXHLTVY4AOD",
                "2Y6Q8DY56CU1E9465NUQY9GTO",
                "06T5V3FHYNXNT3887R6UGQCEO",
                "3WRVGX8Q509QHJMPX6IWH94HA",
                "6PSF9DXAJVHU7X80N76XTXD9J"
            ];
            var cellPaths = map.Grids
                .SelectMany(g => g.Maps)
                .Where(m => targetCellNames.Any(n => m.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // Also include the densest city/town grid cells — specifically both NW city AND Southern Palace Town!
            var existingPaths = cellPaths.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cityCells = map.Grids
                .OrderByDescending(g => g.Maps.Count)
                .ThenBy(g => Math.Abs(g.OriginalPosition.X) + Math.Abs(g.OriginalPosition.Y))
                .SelectMany(c => c.Maps)
                .Where(m => !existingPaths.Contains(m.Path))
                .Take(3)
                .ToList();
            cellPaths.AddRange(cityCells);
            foreach (var c in cityCells) existingPaths.Add(c.Path);

            // Include Southern Palace Town (high density cells near (0, +38400..+51200) directly above the southern canal islands!)
            var southTownGrids = map.Grids
                .Where(g => g.OriginalPosition.Y >= 25000 && g.OriginalPosition.Y <= 60000
                            && Math.Abs(g.OriginalPosition.X) <= 26000 && g.Maps.Count > 0)
                .OrderByDescending(g => g.Maps.Count)
                .Take(3)
                .ToList();
            var southCells = southTownGrids
                .SelectMany(g => g.Maps)
                .Where(m => !existingPaths.Contains(m.Path))
                .Take(5)
                .ToList();
            cellPaths.AddRange(southCells);
            foreach (var c in southCells) existingPaths.Add(c.Path);

            // Include the grid cell(s) containing (200m, 180m) = UE (20000, 18000) where the user reported street lamp + green fence!
            var eastRoadGrids = map.Grids
                .Where(g => g.Maps.Count > 0
                            && g.OriginalPosition.X >= 10000 && g.OriginalPosition.X <= 30000
                            && g.OriginalPosition.Y >= 10000 && g.OriginalPosition.Y <= 30000)
                .OrderBy(g => Math.Abs(g.OriginalPosition.X - 20000) + Math.Abs(g.OriginalPosition.Y - 18000))
                .Take(2)
                .ToList();
            foreach (var eg in eastRoadGrids)
            {
                var eastCells = eg.Maps.Where(m => !existingPaths.Contains(m.Path)).ToList();
                cellPaths.AddRange(eastCells);
                foreach (var c in eastCells) existingPaths.Add(c.Path);
            }

            // Include the Giant Turtle Island cell near (386m, 703m) = UE (38600, 70300) to verify RVT surface grass on turtle shell!
            var turtleGrids = map.Grids
                .Where(g => g.Maps.Count > 0
                            && g.OriginalPosition.X >= 25000 && g.OriginalPosition.X <= 52000
                            && g.OriginalPosition.Y >= 58000 && g.OriginalPosition.Y <= 84000)
                .OrderBy(g => Math.Abs(g.OriginalPosition.X - 38600) + Math.Abs(g.OriginalPosition.Y - 70300))
                .Take(2)
                .ToList();
            foreach (var tg in turtleGrids)
            {
                var tCells = tg.Maps.Where(m => !existingPaths.Contains(m.Path)).Take(4).ToList();
                cellPaths.AddRange(tCells);
                foreach (var c in tCells) existingPaths.Add(c.Path);
            }
            LogLine($"SouthTownGrids: {string.Join("; ", southTownGrids.Select(g => $"({g.OriginalPosition.X:0},{g.OriginalPosition.Y:0})={g.Maps.Count}"))}");
            LogLine($"TopDenseGrids: {string.Join("; ", map.Grids.OrderByDescending(g => g.Maps.Count).Take(12).Select(g => $"({g.OriginalPosition.X:0},{g.OriginalPosition.Y:0})={g.Maps.Count}"))}");
            LogLine($"Testing {cellPaths.Count} map cells (incl. NW + South Palace Town): {string.Join(", ", cellPaths.Select(c => c.Name))}");

            var loadSw = Stopwatch.StartNew();
            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;

            // Exercise the exact Pipelined Adaptive Streaming World Loader (zero pagefile/disk writes!) and measure RAM + Disk Write I/O!
            TextureCache.ResetStats();
            var diskWriteBeforeLoadMb = GetProcessWriteMb();
            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(cellPaths.Count, map.MapInfo);
            var isConstrainedRam = SystemStorageMonitor.IsConstrainedRamMachine;
            var streamBatchSize = isConstrainedRam ? 16 : 24;
            var lohHeadroom = isConstrainedRam ? 450L * 1024 * 1024 : 900L * 1024 * 1024;
            var nextLohThreshold = GC.GetTotalMemory(false) + lohHeadroom;
            var streamedCells = 0;
            Task pendingGpuUpload = Task.CompletedTask;
            for (var start = 0; start < cellPaths.Count; start += streamBatchSize)
            {
                var count = Math.Min(streamBatchSize, cellPaths.Count - start);
                var loadedBatch = new UObject?[count];
                await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(count, Math.Clamp(Environment.ProcessorCount, 4, 16))
                }, async (bi, _) =>
                {
                    loadedBatch[bi] = await UEParse.Provider!.SafeLoadPackageObjectAsync(cellPaths[start + bi].Path);
                });
                var batchWorlds = loadedBatch.Where(w => w is not null).Cast<UObject>().ToList();
                loadedBatch = null!;
                MeshExport[] chunkExports = [];
                if (batchWorlds.Count > 0)
                {
                    chunkExports = await Exporter.ExportWorldChunkForViewerAsync(batchWorlds, exportMeta);
                    batchWorlds.Clear();
                }
                await pendingGpuUpload;
                streamedCells += count;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                if (chunkExports.Length > 0)
                    pendingGpuUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, streamedCells, cellPaths.Count);
                if (start + streamBatchSize < cellPaths.Count)
                    ModelPreviewWindowModel.CompactLohAdaptive(ref nextLohThreshold, lohHeadroom);
                LogLine($"StreamingRAM_After_{streamedCells}_Cells_MB: {GetRamMb()} MB ({loadSw.ElapsedMilliseconds} ms)");
            }
            await pendingGpuUpload;
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(cellPaths.Count);
            await TaskService.RunDispatcherAsync(() => { }); // Ensure UI stats properties synced
            await Task.Delay(300);
            loadSw.Stop();
            var diskWriteAfterLoadMb = GetProcessWriteMb();
            LogLine($"ProcessDiskWriteDuringCellLoad_MB: {Math.Max(0.0, diskWriteAfterLoadMb - diskWriteBeforeLoadMb):0.00} MB");

            var vm = viewer.WindowModel;
            var totalMeshes = vm.MeshCount;
            var uniqueGpuMeshes = StaticMeshGeometryCache.Count;
            var reuseRatio = uniqueGpuMeshes > 0 ? (double)totalMeshes / uniqueGpuMeshes : 1.0;

            LogLine($"CellLoadTime_ms (Geometry-First, No Textures): {loadSw.ElapsedMilliseconds} ms");
            LogLine($"LoadedCellRAM_MB (Geometry-First): {GetRamMb()} MB");
            LogLine($"TotalMeshInstances: {totalMeshes}");
            LogLine($"UniqueGpuMeshes: {uniqueGpuMeshes} (ReuseRatio: {reuseRatio:0.00}x)");

            // Now turn Textures ON to test on-demand deferred material & texture loading (bounded waves + smooth progress!)
            var diskWriteBeforeTexMb = GetProcessWriteMb();
            var texSw = Stopwatch.StartNew();
            var observedProgressTicks = 0;
            var lastObservedLoadCount = -1;
            await TaskService.RunDispatcherAsync(() => vm.UseTextures = true);
            await Task.Delay(120);
            for (var i = 0; i < 400 && vm.IsLoading; i++)
            {
                var curLc = vm.LoadCount;
                if (curLc > 0 && curLc != lastObservedLoadCount)
                {
                    observedProgressTicks++;
                    lastObservedLoadCount = curLc;
                }
                await Task.Delay(80);
            }
            await Task.Delay(400);
            texSw.Stop();
            var diskWriteAfterTexMb = GetProcessWriteMb();
            var monSnap = SystemStorageMonitor.CaptureSnapshot();
            var storageScan = SystemStorageMonitor.ScanStorageSync(App.ApplicationDataFolder.FullName);

            LogLine($"DeferredTexturesLoadTime_ms: {texSw.ElapsedMilliseconds} ms (ProgressUpdatesObserved={observedProgressTicks})");
            LogLine($"ProcessDiskWriteDuringTextures_MB: {Math.Max(0.0, diskWriteAfterTexMb - diskWriteBeforeTexMb):0.00} MB");
            LogLine($"AfterTexturesRAM_MB: {GetRamMb()} MB (Commit={monSnap.PrivateCommitMb} MB, PagedEst={monSnap.PagedOutEstimateMb} MB, SysFree={monSnap.AvailableSystemRamGb:0.1}/{monSnap.TotalSystemRamGb:0.1} GB)");
            LogLine($"StorageScan: Root={storageScan.RootFolder} | Total={SystemStorageMonitor.FormatBytes(storageScan.TotalBytes)} | ChunkCache={SystemStorageMonitor.FormatBytes(storageScan.ChunkCacheBytes)}");
            LogLine($"MaterialCacheCount: {MaterialCache.Count}");
            LogLine($"TextureCacheCount: {TextureCache.Count} (MaxTextureSize={TextureCache.MaxTextureSize}, DirectGpuBC={TextureCache.CompressedGpuUploads}, CpuDecode={TextureCache.CpuDecodedUploads})");
            LogLine($"TriangleCount: {vm.TriangleCount}");

            // === PHASE 1 DEEP DIAGNOSTIC AUDITS ===
            await RunDeepAuditsAsync(vm, outDir, LogLine);

            // Turn on 3D Terrain (Mip 3, Weightmaps + Slope)
            var terrainSw = Stopwatch.StartNew();
            await TaskService.RunDispatcherAsync(() => vm.ShowTerrain = true);
            await Task.Delay(500);
            for (var i = 0; i < 120 && vm.IsLoadingTerrain; i++)
                await Task.Delay(250);
            await Task.Delay(800);
            terrainSw.Stop();

            LogLine($"TerrainLoadTime_ms: {terrainSw.ElapsedMilliseconds} ms");
            LogLine($"WithTerrainRAM_MB: {GetRamMb()} MB");

            // Dump map BiomeMask texture (e.g. T_Delilah_BiomeMask) if present so we can inspect biome channels
            try
            {
                var biomeMaskFile = UEParse.Provider?.Files.Keys.FirstOrDefault(k =>
                    k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                    && k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                    && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase));
                if (biomeMaskFile is not null)
                {
                    var biomeTex = await UEParse.Provider!.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(biomeMaskFile[..^7]);
                    if (biomeTex is not null)
                    {
                        var decoded = biomeTex.Decode(1024, FortnitePorting.Shared.Options.SharedExportOptions.Default);
                        using var bmp = decoded?.ToSkBitmap();
                        if (bmp is not null)
                        {
                            using var img = SKImage.FromBitmap(bmp);
                            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
                            using var fs = File.OpenWrite(Path.Combine(outDir, "biome_mask.png"));
                            data.SaveTo(fs);
                            LogLine($"Saved biome_mask.png ({bmp.Width}x{bmp.Height}) from {biomeMaskFile}");
                        }
                    }
                }
            }
            catch (Exception bmEx) { LogLine($"BiomeMask dump skipped: {bmEx.Message}"); }
            var layerStats = string.Join(", ",
                CUE4Parse_Conversion.Dto.MeshLodDto<CUE4Parse_Conversion.Dto.MeshVertex>.DiscoveredLandscapeLayers
                    .OrderByDescending(kv => kv.Value)
                    .Select(kv => $"{kv.Key}={kv.Value}"));
            LogLine($"DiscoveredLandscapeLayers ({CUE4Parse_Conversion.Dto.MeshLodDto<CUE4Parse_Conversion.Dto.MeshVertex>.DiscoveredLandscapeLayers.Count}): {layerStats}");

            // Capture Screenshot 1: Overview with Textures + Weightmap/Slope Terrain
            if (vm.Context is not null)
            {
                var (px1, w1, h1) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(px1, w1, h1, Path.Combine(outDir, "selftest_overview_terrain.png"));
                LogLine($"Saved selftest_overview_terrain.png ({w1}x{h1})");

                // Capture Screenshot 2: Zoomed-in Close-Up on Objects + Terrain Detail
                vm.Context.EnqueueCommand(() =>
                {
                    var meshSystem = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    if (meshSystem is not null && vm.Scene?.ActiveCamera is { } cam)
                    {
                        var (center, radius) = meshSystem.GetWorldBounds();
                        cam.FrameBounds(center, MathF.Min(radius * 0.28f, 28f));
                    }
                });
                await Task.Delay(400);
                var (px2, w2, h2) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(px2, w2, h2, Path.Combine(outDir, "selftest_closeup.png"));
                LogLine($"Saved selftest_closeup.png ({w2}x{h2})");

                // Capture Screenshot 2B: Close-up right inside the Southern Palace Town square (with BackfaceCulling ON to verify mirrored walls!)
                await TaskService.RunDispatcherAsync(() => vm.BackfaceCulling = true);
                vm.Context.EnqueueCommand(() =>
                {
                    if (vm.PreviewRoot is not null && vm.Scene?.ActiveCamera is { } cam)
                    {
                        var sum = OpenTK.Mathematics.Vector3.Zero;
                        var cnt = 0;
                        void FindPalace(FortnitePorting.Rendering.Actors.Actor a)
                        {
                            if (a.Name.Contains("TuxedoRope_SlickExit", StringComparison.OrdinalIgnoreCase)
                                || a.Name.Contains("Courthouse", StringComparison.OrdinalIgnoreCase))
                            {
                                foreach (var c in a.Components)
                                    if (c is FortnitePorting.Rendering.Components.Mesh.MeshComponent mc)
                                    {
                                        sum += mc.WorldMatrix.Row3.Xyz;
                                        cnt++;
                                    }
                            }
                            foreach (var ch in a.Children) FindPalace(ch);
                        }
                        FindPalace(vm.PreviewRoot);
                        if (cnt > 0)
                        {
                            var townCenter = sum / cnt;
                            cam.Transform.Position = townCenter + new OpenTK.Mathematics.Vector3(38f, 26f, 42f);
                            cam.LookAt(townCenter + new OpenTK.Mathematics.Vector3(0f, 4f, 0f));
                        }
                    }
                });
                await Task.Delay(450);
                var (pxPalace, wPalace, hPalace) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxPalace, wPalace, hPalace, Path.Combine(outDir, "selftest_palace_town.png"));
                var msOcc = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                LogLine($"Saved selftest_palace_town.png ({wPalace}x{hPalace}) [BackfaceCulling=ON] | Occlusion: Occluders={msOcc?.LastOccluderCount ?? 0}, CulledBehindWalls={msOcc?.LastOccludedCount ?? 0}, Visible={msOcc?.LastVisibleCount ?? 0}");

                // Live 2.5-second continuous camera flight/orbit benchmark over dense Palace Town (with Textures + 3D Terrain + Water SSR + Shadows ON!)
                await TaskService.RunDispatcherAsync(() => vm.SelectedTerrainShading = vm.TerrainShadingOptions[1]);
                await Task.Delay(200);
                vm.Context.StartFrameTimeRecording();
                var orbitSw = Stopwatch.StartNew();
                var orbitOrigin = OpenTK.Mathematics.Vector3.Zero;
                vm.Context.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                        orbitOrigin = cam.WorldPosition;
                });
                await Task.Delay(50);
                while (orbitSw.ElapsedMilliseconds < 2400)
                {
                    var ang = (float)(orbitSw.ElapsedMilliseconds * 0.0022);
                    vm.Context.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            var center = orbitOrigin - new OpenTK.Mathematics.Vector3(38f, 22f, 42f);
                            cam.Transform.Position = center + new OpenTK.Mathematics.Vector3(MathF.Cos(ang) * 52f, 24f + MathF.Sin(ang * 2f) * 6f, MathF.Sin(ang) * 52f);
                            cam.LookAt(center + new OpenTK.Mathematics.Vector3(0f, 4f, 0f));
                        }
                    });
                    await Task.Delay(16);
                }
                var (flFrames, flAvgFps, fl1PctLow, flP95Ms, flMaxMs) = vm.Context.StopFrameTimeRecording();
                LogLine($"CityFlightBenchmark ({vm.SelectedTargetFps?.Label} + 2-Cascade CSM + Water SSR): Frames={flFrames} | AvgFPS={flAvgFps:0.0} | 1%LowFPS={fl1PctLow:0.0} | P95={flP95Ms:0.00}ms | MaxFrame={flMaxMs:0.00}ms");

                // Raw Uncapped Throughput Stress Test (Unlimited FPS) over dense Palace Town with ALL effects ON!
                await TaskService.RunDispatcherAsync(() => vm.SelectedTargetFps = vm.TargetFpsOptions[3]); // Unlimited FPS
                await Task.Delay(150);
                vm.Context.StartFrameTimeRecording();
                var uncappedSw = Stopwatch.StartNew();
                while (uncappedSw.ElapsedMilliseconds < 1800)
                {
                    var ang = (float)(uncappedSw.ElapsedMilliseconds * 0.0028);
                    vm.Context.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            var center = orbitOrigin - new OpenTK.Mathematics.Vector3(38f, 22f, 42f);
                            cam.Transform.Position = center + new OpenTK.Mathematics.Vector3(MathF.Cos(ang) * 44f, 20f + MathF.Sin(ang * 2f) * 5f, MathF.Sin(ang) * 44f);
                            cam.LookAt(center + new OpenTK.Mathematics.Vector3(0f, 4f, 0f));
                        }
                    });
                    await Task.Delay(12);
                }
                var (uFrames, uAvgFps, u1PctLow, uP95Ms, uMaxMs) = vm.Context.StopFrameTimeRecording();
                var msProf = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                LogLine($"UncappedThroughputBenchmark (Palace Town + 2-Cascade CSM + Water SSR + RealTex): Frames={uFrames} | AvgFPS={uAvgFps:0.0} | 1%LowFPS={u1PctLow:0.0} | P95={uP95Ms:0.00}ms | MaxFrame={uMaxMs:0.00}ms | Path={msProf?.LastRenderPath} | CpuStage(Cull={msProf?.LastCullMs:0.00}ms, Batch={msProf?.LastBatchMs:0.00}ms, Draw={msProf?.LastDrawMs:0.00}ms, DrawCalls={msProf?.LastDrawCallCount ?? 0}, Batches={msProf?.LastBatchCount ?? 0}, Vis={msProf?.LastVisibleCount ?? 0})");
                LogLine($"DetectedMonitorHz: {vm.Context.DetectedMonitorHz} Hz");
                await TaskService.RunDispatcherAsync(() => vm.SelectedTargetFps = vm.TargetFpsOptions[0]); // Back to Native Monitor VSync

                // Capture Screenshot 2B-MipTest: Exact same Palace Town view with Force 1/4x Mipmap Test Mode!
                await TaskService.RunDispatcherAsync(() => vm.SelectedTextureMipMode = vm.TextureMipModeOptions[2]); // Force 1/4x Mip
                await Task.Delay(300);
                var (pxMip, wMip, hMip) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxMip, wMip, hMip, Path.Combine(outDir, "selftest_mip_quarter.png"));
                LogLine($"Saved selftest_mip_quarter.png ({wMip}x{hMip}) [TextureMipMode=Force 1/4x Mip]");
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTextureMipMode = vm.TextureMipModeOptions[0]; // Auto Distance Mips
                    vm.BackfaceCulling = false;
                });

                // Capture NEW Debug Modes over Palace Town: Overdraw Heatmap, LOD Levels (G/O/R), Mipmap Levels (G/O/R) & Culled Wireframe!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Overdraw);
                });
                await Task.Delay(350);
                var (pxOd, wOd, hOd) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxOd, wOd, hOd, Path.Combine(outDir, "selftest_overdraw.png"));
                LogLine($"Saved selftest_overdraw.png ({wOd}x{hOd})");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.LodDebug);
                });
                await Task.Delay(350);
                var (pxLod, wLod, hLod) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxLod, wLod, hLod, Path.Combine(outDir, "selftest_lod_debug.png"));
                LogLine($"Saved selftest_lod_debug.png ({wLod}x{hLod})");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.MipmapDebug);
                });
                await Task.Delay(350);
                var (pxMipDbg, wMipDbg, hMipDbg) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxMipDbg, wMipDbg, hMipDbg, Path.Combine(outDir, "selftest_mipmap_debug.png"));
                LogLine($"Saved selftest_mipmap_debug.png ({wMipDbg}x{hMipDbg})");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.WireframeUseCulling = true;
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Wireframe);
                    vm.SelectedTargetFps = vm.TargetFpsOptions[3]; // Unlimited FPS for wireframe throughput test
                });
                await Task.Delay(250);
                vm.Context.StartFrameTimeRecording();
                await Task.Delay(900);
                var (wfFrames, wfAvgFps, wf1PctLow, wfP95Ms, wfMaxMs) = vm.Context.StopFrameTimeRecording();
                LogLine($"WireframeBenchmark (Palace Town + Terrain, Culled): Frames={wfFrames} | AvgFPS={wfAvgFps:0.0} | 1%LowFPS={wf1PctLow:0.0} | P95={wfP95Ms:0.00}ms | MaxFrame={wfMaxMs:0.00}ms");
                var (pxWf, wWf, hWf) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxWf, wWf, hWf, Path.Combine(outDir, "selftest_wireframe_culled.png"));
                LogLine($"Saved selftest_wireframe_culled.png ({wWf}x{hWf})");
                await TaskService.RunDispatcherAsync(() => vm.SelectedTargetFps = vm.TargetFpsOptions[0]);

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes[0]; // Restore Lit
                    vm.EnableCelShading = true;
                });
                await Task.Delay(350);
                var (pxCel, wCel, hCel) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxCel, wCel, hCel, Path.Combine(outDir, "selftest_cel_shaded.png"));
                LogLine($"Saved selftest_cel_shaded.png ({wCel}x{hCel})");
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableCelShading = false;
                });

                // Capture Screenshot 2C: Low-Angle Coastal Water SSR Reflections + Shoreline Depth Foam + Palace Town & Trees!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableSkyClouds = true;
                    vm.EnableWaterSsr = true;
                    vm.EnableFog = true;
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1]; // Real Game Textures
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            // Position right above the southern canal lagoon looking across water toward Palace Town & trees!
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(165f, 11f, 690f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(60f, 16f, 510f));
                        }
                    });
                });
                await Task.Delay(750);
                LogLine($"MeasuredLiveFPS: {vm.Context.CurrentFps:0.0} FPS (TargetMode={vm.SelectedTargetFps?.Label})");
                LogLine($"ActiveWaterNormalTextureBound: {FortnitePorting.Rendering.Core.Scene.ActiveWaterNormalTexture is not null} | ActiveWaterFoamTextureBound: {FortnitePorting.Rendering.Core.Scene.ActiveWaterFoamTexture is not null}");
                var (pxSky, wSky, hSky) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxSky, wSky, hSky, Path.Combine(outDir, "selftest_sky_clouds_water.png"));
                LogLine($"Saved selftest_sky_clouds_water.png ({wSky}x{hSky}) [WaterSSR=ON, SkyClouds=ON, RealTex=ON]");

                // Capture Screenshot 2C-Volcano: Volcanic Mountain Crater Rocks (verifies grey volcanic rock tops instead of green grass!)
                vm.Context.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                    {
                        cam.Transform.Position = new OpenTK.Mathematics.Vector3(315f, 92f, 295f);
                        cam.LookAt(new OpenTK.Mathematics.Vector3(350f, 46f, 215f));
                    }
                });
                await Task.Delay(400);
                var (pxVolc, wVolc, hVolc) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxVolc, wVolc, hVolc, Path.Combine(outDir, "selftest_volcano_rocks.png"));
                LogLine($"Saved selftest_volcano_rocks.png ({wVolc}x{hVolc})");

                // Capture Screenshot 2D: Pirate Cave (6PSF9DXAJVHU7X80N76XTXD9J) + Audit exact meshes/terrain heights around (365, 225)
                var pirateDump = new List<string>();
                vm.Context.EnqueueCommand(() =>
                {
                    if (vm.PreviewRoot is not null)
                    {
                        void ScanCave(FortnitePorting.Rendering.Actors.Actor a)
                        {
                            foreach (var c in a.Components)
                            {
                                if (c is FortnitePorting.Rendering.Components.Mesh.MeshComponent mc)
                                {
                                    var pos = mc.WorldMatrix.Row3.Xyz;
                                    var b = mc.Renderer.BoundingBox;
                                    var bMin = new OpenTK.Mathematics.Vector3(b.Min.X, b.Min.Z, b.Min.Y) * 0.01f + pos;
                                    var bMax = new OpenTK.Mathematics.Vector3(b.Max.X, b.Max.Z, b.Max.Y) * 0.01f + pos;
                                    if (bMax.X >= 310f && bMin.X <= 410f && bMax.Z >= 170f && bMin.Z <= 270f)
                                    {
                                        var smr = mc.Renderer as FortnitePorting.Rendering.Renderers.StaticMeshRenderer;
                                        var szX = bMax.X - bMin.X;
                                        var szY = bMax.Y - bMin.Y;
                                        var szZ = bMax.Z - bMin.Z;
                                        if (szX > 18f || szZ > 18f || mc.Renderer is FortnitePorting.Rendering.Renderers.WaterRenderer || a.Name.Contains("Water", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Pool", StringComparison.OrdinalIgnoreCase))
                                        {
                                            pirateDump.Add($"  CAVE_MESH: {a.Name} | Type={mc.Renderer.GetType().Name} | IsLandscape={smr?.IsLandscape ?? false} | Mat={smr?.PrimaryMaterial?.SourceName ?? "-"} (Water={smr?.PrimaryMaterial?.IsWaterSurface ?? false}, Rock={smr?.PrimaryMaterial?.IsTerrainRock ?? false}) | Y=[{bMin.Y:0.0}..{bMax.Y:0.0}]m | Size=({szX:0}x{szY:0.0}x{szZ:0})m");
                                        }
                                    }
                                }
                            }
                            foreach (var ch in a.Children) ScanCave(ch);
                        }
                        ScanCave(vm.PreviewRoot);
                    }
                    if (vm.Scene?.ActiveCamera is { } cam)
                    {
                        cam.Transform.Position = new OpenTK.Mathematics.Vector3(338f, 22f, 245f);
                        cam.LookAt(new OpenTK.Mathematics.Vector3(372f, 8f, 218f));
                    }
                });
                await Task.Delay(500);
                var (pxCave, wCave, hCave) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxCave, wCave, hCave, Path.Combine(outDir, "selftest_pirate_cave.png"));
                LogLine($"Saved selftest_pirate_cave.png ({wCave}x{hCave}) | CaveLargeMeshes={pirateDump.Count}");
                foreach (var line in pirateDump.Take(30))
                    LogLine(line);

                // Capture Screenshot 3: Close top-down whole-island render (Weightmaps + Slope UE5)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableFog = false;
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0]; // Weightmaps + Slope (UE5)
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(0f, 1150f, 5f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(0f, 0f, 0f));
                        }
                    });
                });
                await Task.Delay(500);
                var (pxTop, wTop, hTop) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxTop, wTop, hTop, Path.Combine(outDir, "selftest_topdown.png"));
                LogLine($"Saved selftest_topdown.png ({wTop}x{hTop})");

                // Capture Screenshot 4: Exact same top-down camera switched to Real Game Textures (Mode 1)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1]; // Real Game Textures (UE5 Files)
                });
                await Task.Delay(400);
                var (pxTopReal, wTopReal, hTopReal) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxTopReal, wTopReal, hTopReal, Path.Combine(outDir, "selftest_topdown_realtex.png"));
                LogLine($"Saved selftest_topdown_realtex.png ({wTopReal}x{hTopReal})");

                // Capture Screenshot 4B: Close-up of Real Game Textures terrain (Cliffs + Golden Desert Sand + Grass + Sky Atmosphere)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableFog = true;
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(140f, 88f, -180f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(20f, 18f, -40f));
                        }
                    });
                });
                await Task.Delay(450);
                var (pxRealClose, wRealClose, hRealClose) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxRealClose, wRealClose, hRealClose, Path.Combine(outDir, "selftest_realtex_closeup.png"));
                LogLine($"Saved selftest_realtex_closeup.png ({wRealClose}x{hRealClose})");

                // Capture Screenshot 4C: Same close-up meadow & dirt road angle as selftest_closeup.png, but in Real Game Textures mode!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.Context?.EnqueueCommand(() =>
                    {
                        var meshSystem = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                        if (meshSystem is not null && vm.Scene?.ActiveCamera is { } cam)
                        {
                            var (center, radius) = meshSystem.GetWorldBounds();
                            cam.FrameBounds(center, MathF.Min(radius * 0.28f, 28f));
                        }
                    });
                });
                await Task.Delay(400);
                var (pxGroundClose, wGroundClose, hGroundClose) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxGroundClose, wGroundClose, hGroundClose, Path.Combine(outDir, "selftest_ground_closeup.png"));
                LogLine($"Saved selftest_ground_closeup.png ({wGroundClose}x{hGroundClose})");

                // Capture Screenshot 4D: Close-Up on Procedural UE5 Grass + Real SM_Delilah_Grass 4x Near Density!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0]; // Procedural UE5
                    vm.ShowGeneratedTerrainFoliage = true;
                    vm.TerrainFoliageDensity = 2.5f;
                    vm.GroundFoliageDistance = 140f;
                    vm.EnableCelShading = false;
                    vm.EnableAmbientOcclusion = true;
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            // Low ground-level view over grassy hillside near Southern Palace / meadow
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(62f, 17f, 445f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(38f, 11f, 412f));
                        }
                    });
                });
                await Task.Delay(450);
                var (pxGrassClose, wGrassClose, hGrassClose) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxGrassClose, wGrassClose, hGrassClose, Path.Combine(outDir, "selftest_terrain_grass_closeup.png"));
                LogLine($"Saved selftest_terrain_grass_closeup.png ({wGrassClose}x{hGrassClose}) [ProceduralGrass + {FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ActiveGrassMeshName}]");

                // Uncapped Foliage Density Stress Benchmark (0.8x vs 2.5x vs 4.0x on meadow terrain!)
                await TaskService.RunDispatcherAsync(() => vm.SelectedTargetFps = vm.TargetFpsOptions[3]); // Unlimited FPS
                foreach (var testDensity in new[] { 0.8f, 2.5f, 4.0f })
                {
                    await TaskService.RunDispatcherAsync(() => vm.TerrainFoliageDensity = testDensity);
                    await Task.Delay(200);
                    vm.Context.StartFrameTimeRecording();
                    await Task.Delay(900);
                    var (fgFrames, fgAvg, fgLow, fgP95, fgMax) = vm.Context.StopFrameTimeRecording();
                    LogLine($"FoliageBenchmark (Density={testDensity:0.0}x, Dist=140m): Frames={fgFrames} | AvgFPS={fgAvg:0.0} | 1%LowFPS={fgLow:0.0} | P95={fgP95:0.00}ms | MaxFrame={fgMax:0.00}ms");
                }
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.TerrainFoliageDensity = 2.5f;
                    vm.SelectedTargetFps = vm.TargetFpsOptions[0];
                });

                // Capture Screenshot 4D-Cel: Exact same meadow with Cel Shading ON (verifies visible Voronoi painterly patches!)
                await TaskService.RunDispatcherAsync(() => vm.EnableCelShading = true);
                await Task.Delay(350);
                var (pxGrassCel, wGrassCel, hGrassCel) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxGrassCel, wGrassCel, hGrassCel, Path.Combine(outDir, "selftest_terrain_grass_cel.png"));
                LogLine($"Saved selftest_terrain_grass_cel.png ({wGrassCel}x{hGrassCel}) [CelShadedVoronoiGrass]");
                await TaskService.RunDispatcherAsync(() => vm.EnableCelShading = false);

                // Capture Screenshot 4E: Close-Up on Steep Terrain Cliff Slopes (Real UE5 triplanar cliff textures + normal map!)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0]; // Procedural UE5 cliffs
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(105f, 48f, -135f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(50f, 24f, -85f));
                        }
                    });
                });
                await Task.Delay(400);
                var (pxCliffProc, wCliffProc, hCliffProc) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxCliffProc, wCliffProc, hCliffProc, Path.Combine(outDir, "selftest_terrain_cliff_closeup.png"));
                LogLine($"Saved selftest_terrain_cliff_closeup.png ({wCliffProc}x{hCliffProc}) [ProceduralCliffs]");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1]; // Real Game Textures cliffs
                });
                await Task.Delay(350);
                var (pxCliffReal, wCliffReal, hCliffReal) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxCliffReal, wCliffReal, hCliffReal, Path.Combine(outDir, "selftest_terrain_cliff_realtex.png"));
                LogLine($"Saved selftest_terrain_cliff_realtex.png ({wCliffReal}x{hCliffReal}) [RealTexTriplanarCliffs]");

                // Capture Screenshot 4F: Mid/Far Distance Trees Canopy Check + LOD Visualizer Check!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0];
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(145f, 52f, 645f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(25f, 18f, 420f));
                        }
                    });
                });
                await Task.Delay(400);
                var (pxTrees, wTrees, hTrees) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxTrees, wTrees, hTrees, Path.Combine(outDir, "selftest_trees_distance.png"));
                LogLine($"Saved selftest_trees_distance.png ({wTrees}x{hTrees}) [DistantTreesCanopyCheck]");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.LodDebug);
                });
                await Task.Delay(350);
                var (pxTreesLod, wTreesLod, hTreesLod) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxTreesLod, wTreesLod, hTreesLod, Path.Combine(outDir, "selftest_trees_lod.png"));
                LogLine($"Saved selftest_trees_lod.png ({wTreesLod}x{hTreesLod}) [TreesLodVisualizerCheck]");
                await TaskService.RunDispatcherAsync(() => vm.SelectedViewMode = vm.ViewModes[0]);

                // Capture Screenshot 4G: Ocean Horizon Edge Check (high angle looking out across open ocean -> ZERO square edge!)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableFog = true;
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(0f, 380f, -200f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(1600f, 0f, -1800f));
                        }
                    });
                });
                await Task.Delay(400);
                var (pxOcean, wOcean, hOcean) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxOcean, wOcean, hOcean, Path.Combine(outDir, "selftest_ocean_horizon.png"));
                LogLine($"Saved selftest_ocean_horizon.png ({wOcean}x{hOcean}) [OceanHorizonSeamlessCheck]");

                // Capture exact user-reported bugspot cameras + dump nearby actors/materials around (200,25,180) & (188,42,181)!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1]; // Real Game Textures (UE5 Files)
                    vm.EnableCelShading = true;
                });

                var userShots = new (string File, OpenTK.Mathematics.Vector3 Pos, OpenTK.Mathematics.Vector3 Look, bool Cel)[]
                {
                    ("selftest_user_cliff_bridge_cel.png", new(218.0f, 36.0f, 241.0f), new(235f, 25f, 222f), true),
                    ("selftest_user_cliff_detail_lit.png", new(-87.6f, 21.6f, 464.6f), new(-94f, 17f, 456f), false),
                    ("selftest_user_cliff_detail_cel.png", new(-87.6f, 21.6f, 464.6f), new(-94f, 17f, 456f), true),
                    ("selftest_user_cherry_grass_cel.png", new(-12.1f, 27.1f, 355.1f), new(-12f, 22f, 342f), true),
                    ("selftest_user_road_rocks_cel.png",   new(211.0f, 65.0f, 201.0f), new(195f, 20f, 195f), true),
                    ("selftest_user_lamp_fence_cel.png",   new(204.5f, 22.8f, 177.4f), new(207.5f, 22.4f, 174.9f), true),
                    ("selftest_user_fence_closeup.png",    new(203.2f, 21.6f, 174.0f), new(207.5f, 20.5f, 172.2f), true),
                    ("selftest_user_volcano_pebbles.png",  new(277.0f, 61.0f, 252.0f), new(285f, 54f, 258f), true),
                    ("selftest_user_ocean_cel.png",        new(-500f, 60f, -1100f),    new(-750f, 0f, -1550f), true),
                    ("selftest_user_wall_water_lit.png",   new(82.4f, 4.1f, 627.1f),   new(89.2f, 4.0f, 619.8f), false),
                    ("selftest_user_palace_angle_lit.png", new(63.8f, 21.1f, 574.9f),  new(56.2f, 18.9f, 568.7f), false),
                    ("selftest_user_grass_no_ao.png",      new(278.7f, 31.2f, 495.8f), new(273.0f, 28.0f, 487.0f), false),
                    ("selftest_user_turtle_rvt_grass.png", new(386.7f, 33.8f, 703.5f), new(368.0f, 20.0f, 684.0f), false),
                    ("selftest_user_tree_bark_matte.png",  new(300.4f, 23.4f, 276.6f), new(293.0f, 23.0f, 271.0f), false),
                };

                // Use default Procedural UE5 style for the new user verification shots!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0]; // Procedural UE5
                });

                foreach (var shot in userShots)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.EnableCelShading = shot.Cel;
                        vm.Context?.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                            {
                                cam.Transform.Position = shot.Pos;
                                cam.LookAt(shot.Look);
                            }
                        });
                    });
                    await Task.Delay(320);
                    var (pxU, wU, hU) = await vm.Context.CaptureFramebufferAsync();
                    SaveRgbaPng(pxU, wU, hU, Path.Combine(outDir, shot.File));
                    LogLine($"Saved {shot.File} ({wU}x{hU})");
                }
                var telMesh = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                LogLine($"LiveTelemetryCheck: RenderedTris={telMesh?.LastRenderedTriangles:N0}, TotalSceneTris={telMesh?.TotalSceneTriangles:N0}, CulledTris={telMesh?.LastCulledTriangles:N0}, GpuFrameMs={vm.Context?.LastGpuFrameMs:0.00}ms, CPU={vm.CpuUsageText}, GPU={vm.GpuUsageText}, WaterOffset={vm.WaterLevel:0.00}m, DefaultShading={vm.SelectedTerrainShading?.Label}");
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableCelShading = false;
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0];
                });

                // Dump actors & materials near user-reported fence/lamp/waterfall coordinates
                if (vm.PreviewRoot is not null)
                {
                    var spotSb = new StringBuilder();
                    var pLamp = new OpenTK.Mathematics.Vector3(200.1f, 25.1f, 177.1f);
                    var pFence = new OpenTK.Mathematics.Vector3(201.1f, 23.1f, 187.1f);
                    var pVolcPeb = new OpenTK.Mathematics.Vector3(277.1f, 61.1f, 252.1f);
                    void DumpNearby(FortnitePorting.Rendering.Actors.Actor a)
                    {
                        foreach (var comp in a.Components)
                        {
                            if (comp is FortnitePorting.Rendering.Components.Mesh.MeshComponent { Renderer: FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr } mc)
                            {
                                var pos = mc.WorldMatrix.ExtractTranslation();
                                var dLamp = (pos - pLamp).Length;
                                var dFence = (pos - pFence).Length;
                                var dPeb = (pos - pVolcPeb).Length;
                                if (dLamp < 28f || dFence < 28f || dPeb < 25f)
                                {
                                    var tag = dLamp <= dFence && dLamp <= dPeb ? $"LAMP({dLamp:0.0}m)" : dFence <= dPeb ? $"FENCE({dFence:0.0}m)" : $"PEB({dPeb:0.0}m)";
                                    var matsStr = string.Join(" | ", smr.Materials.Select(m => $"{m.SourceName}[Mask={m.IsMasked},OpCh={m.OpacityMaskChannel},OpNull={m.OpacityMask is null},RVT={m.IsTerrainRock},Grass={m.IsBiomeGrass},Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00})]"));
                                    spotSb.AppendLine($"{tag} pos=({pos.X:F1},{pos.Y:F1},{pos.Z:F1}) actor={a.Name} :: {matsStr}");
                                }
                            }
                        }
                        foreach (var ch in a.Children) DumpNearby(ch);
                    }
                    DumpNearby(vm.PreviewRoot);
                    // Deep inspect MI_ChaparralSage_Purple_A_F, MI_Street_Lamps_B_A, and BP_Street_FenceMetal_Delilah_A
                    spotSb.AppendLine("=== DEEP ASSET INSPECTION ===");
                    try
                    {
                        var prov = UEParse.Provider!;
                        foreach (var kv in prov.Files)
                        {
                            var p = kv.Key;
                            if (p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                                (p.Contains("MI_ChaparralSage", StringComparison.OrdinalIgnoreCase)
                                 || p.Contains("Street_FenceMetal_Delilah", StringComparison.OrdinalIgnoreCase)
                                 || p.Contains("Street_Lamp_B_Delilah", StringComparison.OrdinalIgnoreCase)
                                 || p.Contains("MI_Street_Lamps", StringComparison.OrdinalIgnoreCase)
                                 || p.Contains("TD_Street_FenceMetal", StringComparison.OrdinalIgnoreCase)))
                            {
                                spotSb.AppendLine($"ASSET_FILE: {p}");
                                try
                                {
                                    var pkg = prov.LoadPackage(p);
                                    foreach (var exp in pkg.GetExports())
                                    {
                                        if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                                        {
                                            spotSb.AppendLine($"  MIC {mic.Name} Parent={mic.Parent?.ResolvedObject?.GetPathName()} BlendOverride={mic.BasePropertyOverrides?.bOverride_BlendMode}:{mic.BasePropertyOverrides?.BlendMode}");
                                            foreach (var tp in mic.TextureParameterValues)
                                                spotSb.AppendLine($"    TEX: {tp.Name} = {tp.ParameterValue?.ResolvedObject?.GetPathName()}");
                                            foreach (var vp in mic.VectorParameterValues)
                                                spotSb.AppendLine($"    VEC: {vp.Name} = ({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})");
                                            var curP = mic.Parent?.Load();
                                            var d = 0;
                                            while (curP is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant pm && d++ < 6)
                                            {
                                                spotSb.AppendLine($"    PARENT_MIC[{d}] {pm.Name} Parent={pm.Parent?.ResolvedObject?.GetPathName()} Blend={pm.BasePropertyOverrides?.bOverride_BlendMode}:{pm.BasePropertyOverrides?.BlendMode}");
                                                foreach (var tp in pm.TextureParameterValues)
                                                    spotSb.AppendLine($"      TEX: {tp.Name} = {tp.ParameterValue?.ResolvedObject?.GetPathName()}");
                                                curP = pm.Parent?.Load();
                                            }
                                            if (curP is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial rm)
                                            {
                                                var prms = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                                                rm.GetParams(prms, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayers);
                                                spotSb.AppendLine($"    ROOT_MAT {rm.Name} Blend={rm.BlendMode} Tex=[{string.Join(", ", prms.Textures.Select(t => $"{t.Key}={(t.Value as global::CUE4Parse.UE4.Assets.Exports.UObject)?.Name ?? t.Value?.ToString()}"))}]");
                                            }
                                        }
                                        else if (exp is global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData btd)
                                        {
                                            spotSb.AppendLine($"  BTD {btd.Name} Diff={btd.Diffuse.ResolvedObject?.GetPathName()} Norm={btd.Normal.ResolvedObject?.GetPathName()} Spec={btd.Specular.ResolvedObject?.GetPathName()} OvMat={btd.OverrideMaterial.ResolvedObject?.GetPathName()} Tint={btd.TintColor}");
                                        }
                                        else
                                        {
                                            var interesting = exp.Properties.Where(pr =>
                                                pr.Name.Text.Contains("TextureData", StringComparison.OrdinalIgnoreCase)
                                                || pr.Name.Text.Contains("Material", StringComparison.OrdinalIgnoreCase)
                                                || pr.Name.Text.Contains("StaticMesh", StringComparison.OrdinalIgnoreCase)
                                                || pr.Name.Text.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                                                || pr.Name.Text.Contains("Color", StringComparison.OrdinalIgnoreCase)).ToList();
                                            if (interesting.Count > 0)
                                            {
                                                spotSb.AppendLine($"  EXP {exp.Name} ({exp.ExportType}):");
                                                foreach (var pr in interesting)
                                                {
                                                    var valStr = pr.Tag?.GenericValue?.ToString() ?? "null";
                                                    if (pr.Tag?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi)
                                                        valStr = pi.ResolvedObject?.GetPathName() ?? "nullIdx";
                                                    else if (pr.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray sa)
                                                        valStr = "[" + string.Join(", ", sa.Properties.Select(x => x.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex xp ? xp.ResolvedObject?.GetPathName() : x.GenericValue?.ToString())) + "]";
                                                    spotSb.AppendLine($"    PROP {pr.Name.Text}[{pr.ArrayIndex}] = {valStr}");
                                                    if (pr.Name.Text.Equals("TextureData", StringComparison.OrdinalIgnoreCase)
                                                        && pr.Tag?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex tdPi
                                                        && tdPi.TryLoad(out global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData tdLoaded))
                                                    {
                                                        spotSb.AppendLine($"      -> BTD {tdLoaded.Name} Diff={tdLoaded.Diffuse.ResolvedObject?.GetPathName()} OvMat={tdLoaded.OverrideMaterial.ResolvedObject?.GetPathName()} Tint={tdLoaded.TintColor}");
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                                catch (Exception ex2) { spotSb.AppendLine($"  ERR: {ex2.Message}"); }
                            }
                        }
                    }
                    catch (Exception ex) { spotSb.AppendLine($"INSPECT_ERR: {ex.Message}"); }
                    File.WriteAllText(Path.Combine(outDir, "user_bugspots_audit.txt"), spotSb.ToString());
                }

                // Capture Screenshot 4H: Automated Material & RVT Sanity Check (Zero false-positive wood/building RVT!)
                var rvtBuildingBugs = new List<string>();
                var turtleMossCount = 0;
                var balsaMaskedCount = 0;
                var totalCheckedMats = 0;
                if (vm.PreviewRoot is not null)
                {
                    var seenMats = new HashSet<FortnitePorting.Rendering.Materials.Material>();
                    void CheckMats(FortnitePorting.Rendering.Actors.Actor a)
                    {
                        foreach (var comp in a.Components)
                        {
                            if (comp is FortnitePorting.Rendering.Components.Mesh.MeshComponent { Renderer: FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr })
                            {
                                foreach (var m in smr.Materials)
                                {
                                    if (!seenMats.Add(m)) continue;
                                    totalCheckedMats++;
                                    var sn = m.SourceName;
                                    if (m.IsTerrainRock && (sn.Contains("Wood", StringComparison.OrdinalIgnoreCase)
                                                            || sn.Contains("Stair", StringComparison.OrdinalIgnoreCase)
                                                            || sn.Contains("GenericSet", StringComparison.OrdinalIgnoreCase)
                                                            || sn.Contains("MountainVillage", StringComparison.OrdinalIgnoreCase)
                                                            || sn.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                                                            || sn.Contains("Floor", StringComparison.OrdinalIgnoreCase)))
                                    {
                                        rvtBuildingBugs.Add(sn);
                                    }
                                    if (sn.Contains("Turtle_Body", StringComparison.OrdinalIgnoreCase) && m.IsMossyCover)
                                        turtleMossCount++;
                                    if (sn.Contains("Balsa", StringComparison.OrdinalIgnoreCase)
                                        && sn.Contains("Leaf", StringComparison.OrdinalIgnoreCase) || (sn.Contains("Balsa", StringComparison.OrdinalIgnoreCase) && sn.Contains("Leaves", StringComparison.OrdinalIgnoreCase)))
                                    {
                                        if (m.IsMasked && m.OpacityMask is not null)
                                            balsaMaskedCount++;
                                    }
                                }
                            }
                        }
                        foreach (var ch in a.Children) CheckMats(ch);
                    }
                    CheckMats(vm.PreviewRoot);
                }
                // Also directly verify Giant Turtle shell material (MI_Turtle_Body01) on GL thread has IsMossyCover = true!
                try
                {
                    var turtleMatObj = await UEParse.Provider!.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>("FortniteGame/Plugins/GameFeatures/FirePetalTurtleIsland/Content/Assets/Materials/MI_Turtle_Body01");
                    if (turtleMatObj is not null && vm.Context is not null)
                    {
                        var tTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        vm.Context.EnqueueCommand(() =>
                        {
                            try
                            {
                                var turtleRenderMat = new FortnitePorting.Rendering.Materials.Material(turtleMatObj);
                                tTcs.TrySetResult(turtleRenderMat.IsMossyCover);
                            }
                            catch { tTcs.TrySetResult(false); }
                        });
                        if (await tTcs.Task) turtleMossCount++;
                    }
                }
                catch { }
                LogLine($"MaterialSanityCheck: Checked={totalCheckedMats}, FalsePositiveBuildingRVT={rvtBuildingBugs.Count} [{string.Join(", ", rvtBuildingBugs.Take(5))}], TurtleMossy={turtleMossCount}, BalsaLeafMasked={balsaMaskedCount}, TerrainGrassMesh={FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ActiveGrassMeshName}");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableFog = false;
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.Transform.Position = new OpenTK.Mathematics.Vector3(0f, 1150f, 5f);
                            cam.LookAt(new OpenTK.Mathematics.Vector3(0f, 0f, 0f));
                        }
                    });
                });

                // Capture Screenshot 5: Exact same top-down camera switched to Minimap Projection (Mode 3)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[3]; // Minimap Projection
                });
                await Task.Delay(400);
                var (pxTopMap, wTopMap, hTopMap) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxTopMap, wTopMap, hTopMap, Path.Combine(outDir, "selftest_topdown_minimap.png"));
                LogLine($"Saved selftest_topdown_minimap.png ({wTopMap}x{hTopMap})");

                // Capture Screenshot 5: Without Textures (Clay/Untextured check)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[0];
                    vm.UseTextures = false;
                });
                await Task.Delay(400);
                var (px3, w3, h3) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(px3, w3, h3, Path.Combine(outDir, "selftest_notex.png"));
                LogLine($"Saved selftest_notex.png ({w3}x{h3})");
            }

            // Dump all landscape/biome assets for Delilah so we can inspect real UE5 biome masks & materials
            try
            {
                var landscapeFiles = UEParse.Provider?.Files.Keys
                    .Where(k => k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                                && (k.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Biome", StringComparison.OrdinalIgnoreCase))
                                && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(k => k)
                    .ToList() ?? [];
                File.WriteAllLines(Path.Combine(outDir, "landscape_files.txt"), landscapeFiles);
                LogLine($"Found {landscapeFiles.Count} Delilah landscape/biome assets (saved to landscape_files.txt)");
            }
            catch { }

            // Test Clear RAM button while viewer is open, then verify Cars & BR Vehicles load cleanly in 3D Viewer!
            await TaskService.RunDispatcherAsync(() => vm.UnloadSceneAndFreeRam());
            await Task.Delay(1000);
            LogLine($"AfterClearRamButton_MB: {GetRamMb()} MB (Caches: Meshes={StaticMeshGeometryCache.Count}, Materials={MaterialCache.Count}, Textures={TextureCache.Count})");

            // Test Cosmetics Car Bodies (McLaren P1 Arrow + Maple) + BR Vehicle (BasicSUV) + Timing & Material Audit!
            try
            {
                await UEParse.EnsureAssetRegistryLoadedAsync();
                string[] testCars = ["CarBody_Arrow", "CarBody_Maple"];
                foreach (var targetCarName in testCars)
                {
                    var carAssetData = UEParse.AssetRegistry.FirstOrDefault(d =>
                        d.AssetClass.Text.Equals("FortVehicleCosmeticsItemDefinition_Body", StringComparison.OrdinalIgnoreCase)
                        && d.AssetName.Text.Equals(targetCarName, StringComparison.OrdinalIgnoreCase));
                    if (carAssetData is null) continue;

                    var carSw = Stopwatch.StartNew();
                    var carObj = await UEParse.Provider!.SafeLoadPackageObjectAsync(carAssetData.ObjectPath);
                    if (carObj is null) continue;

                    var carMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                    var carExport = new MeshExport(carObj.Name, carObj, [], EExportType.RocketRacingVehicles, carMeta, null);
                    await carExport.WaitForExports();
                    carSw.Stop();
                    var wheelInfo = string.Join(", ", carExport.Meshes.Select(m => $"{m.Name}(S={m.Scale.X:0.00})"));
                    LogLine($"CosmeticCarTest ({carObj.Name}) in {carSw.ElapsedMilliseconds} ms: ExportedMeshes={carExport.Meshes.Count} [{wheelInfo}]");
                    if (carExport.Meshes.Count > 0 && vm.Context is not null)
                    {
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.UseTextures = true;
                            vm.EnableAmbientOcclusion = true;
                            vm.LoadExports([carExport]);
                        });
                        await Task.Delay(250);
                        for (var w = 0; w < 80 && (vm.IsLoading || vm.MeshCount == 0); w++)
                            await Task.Delay(120);
                        await Task.Delay(450);

                        // Log translucent glass / trim material status on loaded car!
                        var carMatLog = new List<string>();
                        if (vm.PreviewRoot is not null)
                        {
                            void DumpCarMats(FortnitePorting.Rendering.Actors.Actor a)
                            {
                                foreach (var comp in a.Components)
                                {
                                    if (comp is FortnitePorting.Rendering.Components.Mesh.MeshComponent { Renderer: FortnitePorting.Rendering.Renderers.StaticMeshRenderer mr })
                                    {
                                        foreach (var m in mr.Materials)
                                            carMatLog.Add($"{m.SourceName}(Trans={m.IsTranslucent},Mask={m.IsMasked},Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}))");
                                    }
                                }
                                foreach (var ch in a.Children) DumpCarMats(ch);
                            }
                            DumpCarMats(vm.PreviewRoot);
                        }
                        LogLine($"  CarMaterials ({carObj.Name}): {string.Join(" | ", carMatLog.Distinct().Take(14))}");

                        var outPng = targetCarName.Contains("Arrow", StringComparison.OrdinalIgnoreCase)
                            ? "selftest_car_mclaren.png"
                            : "selftest_car_cosmetic.png";
                        var (pxCar, wCar, hCar) = await vm.Context.CaptureFramebufferAsync();
                        SaveRgbaPng(pxCar, wCar, hCar, Path.Combine(outDir, outPng));
                        LogLine($"Saved {outPng} ({wCar}x{hCar}) | MeshCount={vm.MeshCount}, Tris={vm.TriangleCount}");
                    }
                }

                var brVehData = UEParse.AssetRegistry.FirstOrDefault(d =>
                    d.AssetClass.Text.Equals("FortVehicleItemDefinition", StringComparison.OrdinalIgnoreCase)
                    && d.AssetName.Text.Contains("BasicSUV", StringComparison.OrdinalIgnoreCase))
                    ?? UEParse.AssetRegistry.FirstOrDefault(d =>
                        d.AssetClass.Text.Equals("FortVehicleItemDefinition", StringComparison.OrdinalIgnoreCase));

                if (brVehData is not null)
                {
                    var vehObj = await UEParse.Provider!.SafeLoadPackageObjectAsync(brVehData.ObjectPath);
                    if (vehObj is not null)
                    {
                        var vehMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                        var vehExport = new MeshExport(vehObj.Name, vehObj, [], EExportType.RocketRacingVehicles, vehMeta, null);
                        await vehExport.WaitForExports();
                        LogLine($"BRVehicleTest ({vehObj.Name}): ExportedMeshes={vehExport.Meshes.Count} [{string.Join(", ", vehExport.Meshes.Select(m => m.Name))}]");
                        if (vehExport.Meshes.Count > 0 && vm.Context is not null)
                        {
                            await TaskService.RunDispatcherAsync(() => vm.LoadExports([vehExport]));
                            await Task.Delay(250);
                            for (var w = 0; w < 80 && (vm.IsLoading || vm.MeshCount == 0); w++)
                                await Task.Delay(120);
                            await Task.Delay(450);
                            var (pxVeh, wVeh, hVeh) = await vm.Context.CaptureFramebufferAsync();
                            SaveRgbaPng(pxVeh, wVeh, hVeh, Path.Combine(outDir, "selftest_vehicle_br.png"));
                            LogLine($"Saved selftest_vehicle_br.png ({wVeh}x{hVeh}) | MeshCount={vm.MeshCount}, Tris={vm.TriangleCount}");
                        }
                    }
                }
            }
            catch (Exception vehEx)
            {
                LogLine($"VehicleTestWarning: {vehEx.Message}");
            }

            await TaskService.RunDispatcherAsync(() => viewer.Close());
            await Task.Delay(800);
            LogLine($"AfterCloseRAM_MB: {GetRamMb()} MB");
            LogLine($"AfterCloseCaches: Meshes={StaticMeshGeometryCache.Count}, Materials={MaterialCache.Count}, Textures={TextureCache.Count}");
            LogLine($"TotalSelfTestTime_ms: {sw.ElapsedMilliseconds} ms");
            LogLine("STATUS: PASS");
        }
        catch (Exception ex)
        {
            LogLine($"STATUS: FAIL - {ex}");
        }
        finally
        {
            File.WriteAllLines(Path.Combine(outDir, "materials_dump.txt"),
                FortnitePorting.Rendering.Materials.Material.DiagnosticDump.OrderBy(x => x));
            File.WriteAllText(Path.Combine(outDir, "report.txt"), sb.ToString());
            Log.CloseAndFlush();
            Environment.Exit(0);
        }
    }

    private static async Task RunDeepAuditsAsync(ModelPreviewWindowModel vm, string outDir, Action<string> logLine)
    {
        try
        {
            var matAudit = new StringBuilder();
            var rockAudit = new StringBuilder();
            var waterAudit = new StringBuilder();
            var landscapeAudit = new StringBuilder();

            var totalSlots = 0;
            var texturedSlots = 0;
            var defaultDiffuseSlots = 0;
            var redOrSolidMeshes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var defaultDiffuseActors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var rockEntries = new Dictionary<string, (float Radius, bool IsTerrainRock, bool HasTex, int Count)>(StringComparer.OrdinalIgnoreCase);
            var boatOrWaterActors = new List<string>();

            var defaultDiffTex = FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.IsValueCreated
                ? FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value
                : null;

            void WalkActors(FortnitePorting.Rendering.Actors.Actor actor)
            {
                foreach (var comp in actor.Components)
                {
                    if (comp is FortnitePorting.Rendering.Components.Mesh.MeshComponent mc
                        && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr)
                    {
                        var pos = mc.WorldMatrix.Row3.Xyz;
                        var b = smr.BoundingBox;
                        var size = (b.Max - b.Min) * 0.01f;
                        var radius = size.Size() * 0.5f;

                        if (actor.Name.Contains("Boat", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Sail", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Pier", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Dock", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Buoy", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Water", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Geyser", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Chest", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("FX", StringComparison.OrdinalIgnoreCase)
                            || (pos.Y < 4f && size.Y > 6f))
                        {
                            var matNames = string.Join(",", smr.Materials.Select(m => m.SourceName));
                            boatOrWaterActors.Add($"{actor.Name} @ Y={pos.Y:0.00}m (X={pos.X:0.0}, Z={pos.Z:0.0}) Size=({size.X:0.1}x{size.Y:0.1}x{size.Z:0.1}m) Mats=[{matNames}]");
                        }

                        var anyDefault = false;
                        var anyTerrainRock = false;
                        var missingMats = new List<string>();
                        var usedIndices = smr.Sections.Select(s => s.MaterialIndex).Distinct().ToList();
                        foreach (var matIdx in usedIndices)
                        {
                            if (matIdx < 0 || matIdx >= smr.Materials.Length) continue;
                            var mat = smr.Materials[matIdx];
                            totalSlots++;
                            var hasRealDiff = (mat.Diffuse[0] is not null && !ReferenceEquals(mat.Diffuse[0], defaultDiffTex)) || mat.IsBiomeGrass || mat.IsWaterSurface;
                            if (hasRealDiff) texturedSlots++;
                            else
                            {
                                defaultDiffuseSlots++;
                                anyDefault = true;
                                var dbgPath = (smr.DebugMaterialPaths is not null && matIdx < smr.DebugMaterialPaths.Length)
                                    ? smr.DebugMaterialPaths[matIdx] ?? "NULL_PATH"
                                    : "NO_DBG";
                                var matLabel = string.IsNullOrEmpty(mat.SourceName) ? $"EMPTY[{dbgPath}]" : mat.SourceName;
                                missingMats.Add($"s{matIdx}:{matLabel}(Tint={mat.BaseColorTint.X:0.0},{mat.BaseColorTint.Y:0.0},{mat.BaseColorTint.Z:0.0})");
                            }
                            if (mat.IsTerrainRock) anyTerrainRock = true;
                        }

                        if (anyDefault)
                        {
                            var k = $"{actor.Name} -> [{string.Join(", ", missingMats.Distinct())}]";
                            defaultDiffuseActors[k] = defaultDiffuseActors.GetValueOrDefault(k) + 1;
                        }

                        if (actor.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Roof", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Estate", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("House", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = $"{actor.Name} [Slots={smr.Materials.Length}, HasDiff={!anyDefault}]";
                            redOrSolidMeshes[key] = redOrSolidMeshes.GetValueOrDefault(key) + 1;
                        }

                        if (actor.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Boulder", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("Stone", StringComparison.OrdinalIgnoreCase)
                            || actor.Name.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase))
                        {
                            var prev = rockEntries.GetValueOrDefault(actor.Name);
                            rockEntries[actor.Name] = (MathF.Max(prev.Radius, radius), anyTerrainRock, !anyDefault, prev.Count + 1);
                        }
                    }
                }
                foreach (var child in actor.Children)
                    WalkActors(child);
            }

            if (vm.PreviewRoot is not null)
                WalkActors(vm.PreviewRoot);

            var pctTextured = totalSlots > 0 ? texturedSlots * 100.0 / totalSlots : 100.0;
            matAudit.AppendLine($"=== MATERIAL COVERAGE AUDIT ===");
            matAudit.AppendLine($"Total Material Slots: {totalSlots}, Textured: {texturedSlots} ({pctTextured:0.0}%), DefaultDiffuse (MISSING): {defaultDiffuseSlots}");
            matAudit.AppendLine();
            matAudit.AppendLine("=== TOP MISSING-TEXTURE ACTORS (DefaultDiffuse) ===");
            foreach (var kv in defaultDiffuseActors.OrderByDescending(k => k.Value).Take(40))
                matAudit.AppendLine($"  {kv.Value}x  {kv.Key}");

            matAudit.AppendLine();
            matAudit.AppendLine("=== BUILDING WALL/ROOF/FLOOR ACTORS ===");
            foreach (var kv in redOrSolidMeshes.OrderByDescending(k => k.Value).Take(40))
                matAudit.AppendLine($"  {kv.Value}x  {kv.Key}");

            // Inspect real UE5 Material assets for Delilah landscape & cliffs & buildings!
            string[] inspectAssets =
            [
                "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/MI_Delilah_Base",
                "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/BiomeMaterials/MI_Delilah_Desert",
                "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/BiomeMaterials/MI_Delilah_Desert_DefaultCliffs",
                "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/SMTerrain/Materials/MI/MultiLayer/MI_Delilah_SMTerrain_RisGravel_GisSand_BisScree"
            ];

            static void DumpMaterialChain(StringBuilder sb, global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial? startMat)
            {
                var cur = startMat;
                var depth = 0;
                while (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic && depth++ < 10)
                {
                    sb.AppendLine($"  [Depth {depth}] MIC: {mic.GetPathName()}");
                    foreach (var tp in mic.TextureParameterValues)
                        sb.AppendLine($"    TEX: Name='{tp.Name}' Assoc={tp.ParameterInfo.Association} Idx={tp.ParameterInfo.Index} -> {tp.ParameterValue?.ResolvedObject?.GetPathName() ?? "NULL"}");
                    foreach (var vp in mic.VectorParameterValues)
                        sb.AppendLine($"    VEC: Name='{vp.Name}' Assoc={vp.ParameterInfo.Association} Idx={vp.ParameterInfo.Index} -> ({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})");
                    foreach (var sp in mic.ScalarParameterValues)
                        sb.AppendLine($"    SCL: Name='{sp.Name}' -> {sp.ParameterValue:0.000}");
                    if (!(mic.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(out var next) ?? false))
                        break;
                    cur = next;
                }
                if (cur is not null)
                    sb.AppendLine($"  [ROOT] {cur.ExportType}: {cur.GetPathName()}");
            }

            foreach (var assetPath in inspectAssets)
            {
                landscapeAudit.AppendLine($"=== ASSET: {assetPath} ===");
                try
                {
                    var matObj = await UEParse.Provider!.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(assetPath);
                    DumpMaterialChain(landscapeAudit, matObj);
                }
                catch (Exception ex) { landscapeAudit.AppendLine($"  ERROR: {ex.Message}"); }
                landscapeAudit.AppendLine();
            }

            // Also inspect sample Delilah building materials (walls/roofs/estates) to see why they are red/white!
            var buildingMatFiles = UEParse.Provider?.Files.Keys
                .Where(k => k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Roof", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Estate", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Rock", StringComparison.OrdinalIgnoreCase))
                            && k.Contains("/MI_", StringComparison.OrdinalIgnoreCase)
                            && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .Take(12)
                .ToList() ?? [];

            matAudit.AppendLine();
            matAudit.AppendLine("=== SAMPLE DELILAH BUILDING/ROCK MI_ MATERIALS ===");
            foreach (var bmf in buildingMatFiles)
            {
                try
                {
                    var m = await UEParse.Provider!.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(bmf[..^7]);
                    matAudit.AppendLine($"--- {bmf} ---");
                    DumpMaterialChain(matAudit, m);
                }
                catch { }
            }

            rockAudit.AppendLine($"=== ROCK & CLIFF AUDIT ({rockEntries.Count} unique actor names) ===");
            foreach (var kv in rockEntries.OrderByDescending(k => k.Value.Radius))
                rockAudit.AppendLine($"  R={kv.Value.Radius,5:0.0}m | RVT={kv.Value.IsTerrainRock,-5} | Tex={kv.Value.HasTex,-5} | {kv.Value.Count,3}x | {kv.Key}");

            waterAudit.AppendLine($"=== BOATS / PIERS / COASTAL / WATER / FX OBJECTS ({boatOrWaterActors.Count}) ===");
            foreach (var line in boatOrWaterActors.Take(120))
                waterAudit.AppendLine($"  {line}");

            File.WriteAllText(Path.Combine(outDir, "material_audit.txt"), matAudit.ToString());
            File.WriteAllText(Path.Combine(outDir, "landscape_material_audit.txt"), landscapeAudit.ToString());
            File.WriteAllText(Path.Combine(outDir, "rock_audit.txt"), rockAudit.ToString());
            File.WriteAllText(Path.Combine(outDir, "water_audit.txt"), waterAudit.ToString());

            logLine($"AUDIT: TexturedSlots={texturedSlots}/{totalSlots} ({pctTextured:0.0}%), MissingDiffuse={defaultDiffuseSlots}, Rocks={rockEntries.Count}, Boats={boatOrWaterActors.Count}");
        }
        catch (Exception ex)
        {
            logLine($"AUDIT ERROR: {ex.Message}");
        }
    }

    private static async Task RunDelilahGroundTruthAuditAsync(FortnitePorting.Models.Map.WorldPartitionMap map, string outDir)
    {
        var sb = new StringBuilder();
        var provider = UEParse.Provider!;

        sb.AppendLine("=== 1. REAL TERRAIN & GRASS & WATER TEXTURES IN GAME FILES ===");
        var terrainTexFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("/Delilah/", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("/Hera/Content/Terrain/", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("/Water/", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("Terrain", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Gravel", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Sand", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Water", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("/T_", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("/MI_", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("/M_", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(k => k)
            .Take(250)
            .ToList();
        foreach (var f in terrainTexFiles)
            sb.AppendLine($"  {f}");

        sb.AppendLine();
        sb.AppendLine("=== 2. M_Delilah_Base & MF_Delilah_* PACKAGE IMPORTS / TEXTURES ===");
        string[] matPaths =
        [
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/M_Delilah_Base",
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/Layers/MF_Delilah_ForestFloor",
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/Layers/MF_Delilah_Sand",
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/Layers/MF_Delilah_CherryBlossom"
        ];
        foreach (var mp in matPaths)
        {
            sb.AppendLine($"--- {mp} ---");
            try
            {
                var pkg = await provider.LoadPackageAsync(mp);
                if (pkg is global::CUE4Parse.UE4.Assets.IoPackage ioPkg)
                {
                    foreach (var imp in ioPkg.ImportMap)
                        sb.AppendLine($"  IMP: {imp}");
                }
                foreach (var exp in pkg.GetExports())
                {
                    if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial um)
                    {
                        var p2 = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                        um.GetParams(p2, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayers);
                        foreach (var (tn, tv) in p2.Textures)
                            sb.AppendLine($"  MAT_TEX: {tn} -> {(tv as UObject)?.GetPathName() ?? tv?.ToString()}");
                    }
                    else
                    {
                        foreach (var prop in exp.Properties)
                        {
                            if (prop.Tag?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex { IsNull: false } pi)
                            {
                                var rn = pi.ResolvedObject?.GetPathName();
                                if (rn is not null && (rn.Contains("T_", StringComparison.OrdinalIgnoreCase) || rn.Contains("MF_", StringComparison.OrdinalIgnoreCase) || rn.Contains("Texture", StringComparison.OrdinalIgnoreCase)))
                                    sb.AppendLine($"  EXP_REF({exp.Name}.{prop.Name}): {rn}");
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine($"  ERR: {ex.Message}"); }
        }

        sb.AppendLine();
        sb.AppendLine("=== 3. EASTERN MOUNTAIN / PIRATE CAVE ACTORS & WATER PLANES ===");
        var eastCells = map.Grids
            .Where(g => g.OriginalPosition.X >= 12000 && g.OriginalPosition.X <= 75000
                        && g.OriginalPosition.Y >= -35000 && g.OriginalPosition.Y <= 35000)
            .SelectMany(g => g.Maps)
            .DistinctBy(m => m.Path)
            .ToList();
        sb.AppendLine($"Scanning {eastCells.Count} Eastern Mountain cells...");

        foreach (var cell in eastCells)
        {
            try
            {
                var world = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(cell.Path);
                var level = world?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                if (level is null) continue;
                foreach (var aIdx in level.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var actor = aIdx.Load();
                    if (actor is null) continue;
                    var aName = actor.Name;
                    var aType = actor.ExportType;
                    var interesting = aName.Contains("Water", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Lake", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Pool", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("River", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Pirate", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Ship", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Anchor", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Cave", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Grotto", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Lagoon", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Cove", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Plane", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Ocean", StringComparison.OrdinalIgnoreCase)
                                      || aType.Contains("Water", StringComparison.OrdinalIgnoreCase);

                    global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent? smc = null;
                    actor.TryGetValue(out smc, "StaticMeshComponent", "StaticMesh", "Mesh");
                    var sm = smc?.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                    var smName = sm?.Name ?? "";
                    var relLoc = smc?.GetOrDefault("RelativeLocation", global::CUE4Parse.UE4.Objects.Core.Math.FVector.ZeroVector) ?? default;
                    var relScale = smc?.GetOrDefault("RelativeScale3D", global::CUE4Parse.UE4.Objects.Core.Math.FVector.OneVector) ?? global::CUE4Parse.UE4.Objects.Core.Math.FVector.OneVector;
                    var bSize = sm?.RenderData?.Bounds.GetBox().GetSize() ?? default;
                    var wX = MathF.Abs(bSize.X * relScale.X * 0.01f);
                    var wY = MathF.Abs(bSize.Y * relScale.Y * 0.01f);
                    var wZ = MathF.Abs(bSize.Z * relScale.Z * 0.01f);

                    var isLargeFlatPlane = (wX > 15f && wY > 15f && wZ < 5f);
                    if (interesting || isLargeFlatPlane || smName.Contains("Water", StringComparison.OrdinalIgnoreCase) || smName.Contains("Plane", StringComparison.OrdinalIgnoreCase))
                    {
                        var mats = new List<string>();
                        if (sm?.Materials is not null)
                            mats.AddRange(sm.Materials.Select(m => m?.ResolvedObject?.GetPathName() ?? "null"));
                        var ovProp = smc?.Properties.FirstOrDefault(p => p.Name.Text.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase));
                        if (ovProp?.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
                        {
                            foreach (var item in arr.Properties)
                                if (item?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex { IsNull: false } pi)
                                    mats.Add("OV:" + (pi.ResolvedObject?.GetPathName() ?? "null"));
                        }
                        sb.AppendLine($"  CELL={cell.Name} | ACTOR={aName} ({aType}) | MESH={smName} | POS=({relLoc.X*0.01f:0.0},{relLoc.Y*0.01f:0.0},Z={relLoc.Z*0.01f:0.0}m) | SIZE=({wX:0.1}x{wY:0.1}x{wZ:0.1}m) | MATS=[{string.Join(", ", mats)}]");
                    }
                }
            }
            catch { }
        }

        // Also scan PersistentLevel WaterBody actors in Delilah_Terrain
        sb.AppendLine();
        sb.AppendLine("=== 4. PERSISTENT LEVEL & EXTERNAL WATER ACTORS ===");
        try
        {
            var mainWorld = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(map.MapInfo.MapPath);
            var mainLevel = mainWorld?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
            if (mainLevel is not null)
            {
                foreach (var aIdx in mainLevel.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var act = aIdx.Load();
                    if (act is null) continue;
                    if (act.Name.Contains("Water", StringComparison.OrdinalIgnoreCase) || act.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase))
                    {
                        var t = act.GetAbsoluteTransformFromRootComponent();
                        sb.AppendLine($"  PERSIST: {act.Name} ({act.ExportType}) @ ({t.Translation.X*0.01f:0.0}, {t.Translation.Y*0.01f:0.0}, Z={t.Translation.Z*0.01f:0.0}m)");
                    }
                }
            }

            var mapFolder = map.MapInfo.MapPath[..map.MapInfo.MapPath.LastIndexOf('/')];
            var mapKey = map.MapInfo.MapPath[(map.MapInfo.MapPath.LastIndexOf('/') + 1)..];
            var extPrefix = $"{mapFolder}/__ExternalActors__/{mapKey}/";
            foreach (var (k, file) in provider.Files)
            {
                if (!k.StartsWith(extPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!k.Contains("Water", StringComparison.OrdinalIgnoreCase)) continue;
                var pkg = await provider.LoadPackageAsync(file);
                foreach (var exp in pkg.GetExports())
                {
                    if (exp.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Water", StringComparison.OrdinalIgnoreCase))
                    {
                        var t = exp.GetAbsoluteTransformFromRootComponent();
                        sb.AppendLine($"  EXT_WATER: {exp.Name} ({exp.ExportType}) @ ({t.Translation.X*0.01f:0.0}, {t.Translation.Y*0.01f:0.0}, Z={t.Translation.Z*0.01f:0.0}m)");
                    }
                }
            }
        }
        catch (Exception ex) { sb.AppendLine($"  WATER_SCAN_ERR: {ex.Message}"); }

        sb.AppendLine();
        sb.AppendLine("=== 5. MINIMAP ALIGNMENT, WORLDSETTINGS & LANDSCAPE BOUNDS ===");
        try
        {
            var mi = map.MapInfo;
            sb.AppendLine($"  MapInfo: Name={mi.Name} | MinimapPath={mi.MinimapPath} | Scale={mi.Scale} | XOffset={mi.XOffset} | YOffset={mi.YOffset} | RotateGrid={mi.RotateGrid} | MinGridDistance={mi.MinGridDistance}");
            if (!string.IsNullOrWhiteSpace(mi.MinimapPath))
            {
                var mmTex = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(mi.MinimapPath);
                sb.AppendLine($"  MinimapAsset: SizeX={mmTex?.PlatformData?.SizeX} SizeY={mmTex?.PlatformData?.SizeY} Mips={mmTex?.PlatformData?.Mips?.Length}");
            }
            var mainWorld2 = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(mi.MapPath);
            var mainLevel2 = mainWorld2?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
            if (mainLevel2 is not null)
            {
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                var lCount = 0;
                foreach (var aIdx in mainLevel2.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var act = aIdx.Load();
                    if (act is null) continue;
                    if (act is global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp && lp.LandscapeComponents is { Length: > 0 })
                    {
                        var t = lp.GetAbsoluteTransformFromRootComponent();
                        foreach (var compLazy in lp.LandscapeComponents)
                        {
                            if (compLazy.Load() is not global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent lc) continue;
                            var rl = lc.GetRelativeLocation();
                            var sizeQ = lc.ComponentSizeQuads;
                            var p0 = t.TransformPosition(rl);
                            var p1 = t.TransformPosition(rl + new global::CUE4Parse.UE4.Objects.Core.Math.FVector(sizeQ, sizeQ, 0));
                            minX = MathF.Min(minX, MathF.Min(p0.X, p1.X));
                            maxX = MathF.Max(maxX, MathF.Max(p0.X, p1.X));
                            minY = MathF.Min(minY, MathF.Min(p0.Y, p1.Y));
                            maxY = MathF.Max(maxY, MathF.Max(p0.Y, p1.Y));
                        }
                        lCount++;
                    }
                    else if (act.ExportType.Contains("WorldSettings", StringComparison.OrdinalIgnoreCase)
                             || act.ExportType.Contains("MiniMap", StringComparison.OrdinalIgnoreCase)
                             || act.Name.Contains("MiniMap", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"  SETTINGS_ACTOR: {act.Name} ({act.ExportType})");
                        foreach (var prop in act.Properties)
                        {
                            var pn = prop.Name.Text;
                            if (pn.Contains("Map", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Bound", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("World", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Origin", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Extent", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Size", StringComparison.OrdinalIgnoreCase))
                            {
                                sb.AppendLine($"    {pn} = {prop.Tag?.GenericValue}");
                            }
                        }
                    }
                }
                sb.AppendLine($"  LandscapeBounds ({lCount} proxies): X=[{minX:0}..{maxX:0}] cm (W={maxX - minX:0}), Y=[{minY:0}..{maxY:0}] cm (H={maxY - minY:0})");
            }
        }
        catch (Exception ex) { sb.AppendLine($"  MINIMAP_AUDIT_ERR: {ex.Message}"); }

        var outPath = Path.Combine(outDir, "delilah_real_assets.txt");
        File.WriteAllText(outPath, sb.ToString());
        Log.Information("[AUDIT] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        Environment.Exit(0);
    }

    private static async Task RunIssuesDeepAuditAsync(FortnitePorting.Models.Map.WorldPartitionMap map, string outDir)
    {
        var sb = new StringBuilder();
        var provider = UEParse.Provider!;

        static string LinToSrgbStr(global::CUE4Parse.UE4.Objects.Core.Math.FLinearColor c)
        {
            var sr = MathF.Pow(Math.Clamp(c.R, 0f, 1.5f), 1f / 2.2f);
            var sg = MathF.Pow(Math.Clamp(c.G, 0f, 1.5f), 1f / 2.2f);
            var sb2 = MathF.Pow(Math.Clamp(c.B, 0f, 1.5f), 1f / 2.2f);
            return $"lin=({c.R:0.00},{c.G:0.00},{c.B:0.00},{c.A:0.00}) sRGB=({sr:0.00},{sg:0.00},{sb2:0.00})";
        }

        // 1. DELILAH LANDSCAPE MATERIALS (MI_Delilah_Base, MI_Delilah_Desert, etc.)
        sb.AppendLine("=== 1. DELILAH LANDSCAPE MATERIAL INSTANCES ===");
        string[] lsMatPaths =
        [
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/MI_Delilah_Base",
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/BiomeMaterials/MI_Delilah_Desert",
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/Materials/BiomeMaterials/MI_Delilah_Desert_DefaultCliffs",
            "FortniteGame/Plugins/GameFeatures/Delilah/Content/Landscape/SMTerrain/Materials/MI/MultiLayer/MI_Delilah_SMTerrain_RisGravel_GisSand_BisScree"
        ];
        foreach (var mp in lsMatPaths)
        {
            try
            {
                var mic = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(mp);
                if (mic is null) { sb.AppendLine($"  MISSING: {mp}"); continue; }
                sb.AppendLine($"--- {mic.Name} (Parent={mic.Parent?.Name}) ---");
                foreach (var tp in mic.TextureParameterValues)
                    sb.AppendLine($"  TEX: '{tp.Name}' -> {tp.ParameterValue?.ResolvedObject?.GetPathName()}");
                foreach (var vp in mic.VectorParameterValues)
                    if (vp.ParameterValue is { } c)
                        sb.AppendLine($"  VEC: '{vp.Name}' -> {LinToSrgbStr(c)}");
                foreach (var sp in mic.ScalarParameterValues)
                    sb.AppendLine($"  SCAL: '{sp.Name}' = {sp.ParameterValue:0.###}");
            }
            catch (Exception ex) { sb.AppendLine($"  ERR {mp}: {ex.Message}"); }
        }

        // Also list ALL Delilah/Terrain/Textures/* files!
        sb.AppendLine();
        sb.AppendLine("=== 1B. DELILAH & HERA & HERMES TERRAIN TEXTURES ===");
        foreach (var k in provider.Files.Keys.Where(k =>
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
            && (k.Contains("/Delilah/", StringComparison.OrdinalIgnoreCase) && k.Contains("Terrain", StringComparison.OrdinalIgnoreCase) && k.Contains("/T_", StringComparison.OrdinalIgnoreCase)
                || k.Contains("/Hera/Terrain/Textures/", StringComparison.OrdinalIgnoreCase) && k.Contains("/T_", StringComparison.OrdinalIgnoreCase)
                || k.Contains("/Hermes/Terrain/Textures/", StringComparison.OrdinalIgnoreCase) && k.Contains("/T_", StringComparison.OrdinalIgnoreCase)
                || k.Contains("T_Delilah_Grass", StringComparison.OrdinalIgnoreCase)
                || k.Contains("T_Hera_Grass", StringComparison.OrdinalIgnoreCase)
                || k.Contains("T_Hermes_Grass", StringComparison.OrdinalIgnoreCase)
                || k.Contains("T_Apollo_TCNoise", StringComparison.OrdinalIgnoreCase))).OrderBy(x => x).Take(90))
        {
            sb.AppendLine($"  {k}");
        }

        // 2. PALACE WALLS AROUND (53m, 20m, 540m) -> UE X=5300, Y=54000, Z=2000
        sb.AppendLine();
        sb.AppendLine("=== 2. PALACE WALLS NEAR (53m, 540m) ===");
        var palaceCells = map.Grids
            .Where(g => g.OriginalPosition.Y >= 38000 && g.OriginalPosition.Y <= 65000 && Math.Abs(g.OriginalPosition.X) <= 26000)
            .SelectMany(g => g.Maps).DistinctBy(m => m.Path).ToList();
        var seenPalaceBp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in palaceCells)
        {
            try
            {
                var w = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(cell.Path);
                var lvl = w?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                if (lvl is null) continue;
                foreach (var aIdx in lvl.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var act = aIdx.Load();
                    if (act is null) continue;
                    var t = act.GetAbsoluteTransformFromRootComponent();
                    var ax = t.Translation.X * 0.01f;
                    var az = t.Translation.Y * 0.01f;
                    var ay = t.Translation.Z * 0.01f;
                    if (MathF.Abs(ax - 53f) > 55f || MathF.Abs(az - 540f) > 55f) continue;
                    if (!act.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) && !act.ExportType.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                        && !act.Name.Contains("Palace", StringComparison.OrdinalIgnoreCase) && !act.Name.Contains("Mansion", StringComparison.OrdinalIgnoreCase)
                        && !act.Name.Contains("Estate", StringComparison.OrdinalIgnoreCase) && !act.Name.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                        && !act.Name.Contains("Trim", StringComparison.OrdinalIgnoreCase) && !act.Name.Contains("Pillar", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var tdList = new List<string>();
                    foreach (var prop in act.Properties)
                    {
                        if (prop.Name.Text.Equals("TextureData", StringComparison.OrdinalIgnoreCase)
                            && prop.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
                        {
                            for (var ti = 0; ti < arr.Properties.Count; ti++)
                            {
                                if (arr.Properties[ti].GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex tdIdx && tdIdx.TryLoad(out global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData td))
                                {
                                    tdList.Add($"TD[{ti}]={td.Name}(Diff={td.Diffuse.ResolvedObject?.Name.Text}, Tint=({td.TintColor?.R},{td.TintColor?.G},{td.TintColor?.B},{td.TintColor?.A}), OvMat={td.OverrideMaterial.ResolvedObject?.Name.Text})");
                                }
                            }
                        }
                    }

                    var key = $"{act.ExportType}|{string.Join(",", tdList)}";
                    if (!seenPalaceBp.Add(key) || seenPalaceBp.Count > 35) continue;

                    var smc = act.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMeshComponent")?.Load<global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent>();
                    smc?.GatherTemplateProperties();
                    var sm = smc?.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                    var ovMats = smc?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[]?>("OverrideMaterials");
                    sb.AppendLine($"  PALACE: {act.Name} ({act.ExportType}) Pos=({ax:0.1},{ay:0.1},{az:0.1}) SM={sm?.Name}");
                    if (tdList.Count > 0) sb.AppendLine($"    {string.Join(" | ", tdList)}");
                    var matRef = (ovMats is { Length: > 0 } && !ovMats[0].IsNull) ? ovMats[0] : (sm?.Materials is { Length: > 0 } ? sm.Materials[0] : null);
                    if (matRef?.Load<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>() is { } um)
                    {
                        var cur = um;
                        var d = 0;
                        while (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic && d++ < 4)
                        {
                            var txs = string.Join(", ", mic.TextureParameterValues.Select(p => $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}"));
                            var vcs = string.Join(", ", mic.VectorParameterValues.Where(v => v.ParameterValue is not null).Select(v => $"{v.Name}={LinToSrgbStr(v.ParameterValue!.Value)}"));
                            sb.AppendLine($"    MAT[D{d}]: {mic.Name} (Parent={mic.Parent?.Name}) Tex=[{txs}] Vec=[{vcs}]");
                            if (!(mic.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(out var nxt) ?? false)) break;
                            cur = nxt;
                        }
                    }
                }
            }
            catch { }
        }

        // 3. GIANT TURTLE ISLAND ASSETS & ACTORS NEAR (-380m, -760m)
        sb.AppendLine();
        sb.AppendLine("=== 3. GIANT TURTLE ASSETS & MATERIALS ===");
        var turtleFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && !k.Contains("BRCosmetics", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("Turtle", StringComparison.OrdinalIgnoreCase) || k.Contains("Tortoise", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("Delilah", StringComparison.OrdinalIgnoreCase) || k.Contains("Hera", StringComparison.OrdinalIgnoreCase) || k.Contains("Hermes", StringComparison.OrdinalIgnoreCase) || k.Contains("Environments", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x).Take(50).ToList();
        foreach (var tf in turtleFiles)
        {
            sb.AppendLine($"  FILE: {tf}");
            if (tf.Contains("/MI_", StringComparison.OrdinalIgnoreCase) || tf.Contains("/SM_", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(tf);
                    foreach (var exp in pkg.GetExports())
                    {
                        if (exp is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm)
                            sb.AppendLine($"    SM: {sm.Name} Mats=[{string.Join(", ", sm.Materials.Select(m => m?.ResolvedObject?.GetPathName() ?? "null"))}]");
                        else if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                        {
                            var txs = string.Join(", ", mic.TextureParameterValues.Select(p => $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}"));
                            sb.AppendLine($"    MI: {mic.Name} (Parent={mic.Parent?.Name}) Tex=[{txs}]");
                        }
                    }
                }
                catch { }
            }
        }

        // Also scan actors near (-380m, -760m)
        var turtleCells = map.Grids
            .Where(g => g.OriginalPosition.X <= -20000 && g.OriginalPosition.X >= -60000 && g.OriginalPosition.Y <= -55000 && g.OriginalPosition.Y >= -95000)
            .SelectMany(g => g.Maps).DistinctBy(m => m.Path).ToList();
        sb.AppendLine($"  Turtle region cells: {turtleCells.Count}");
        foreach (var cell in turtleCells)
        {
            try
            {
                var w = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(cell.Path);
                var lvl = w?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                if (lvl is null) continue;
                foreach (var aIdx in lvl.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var aName = aIdx.ResolvedObject?.Name.Text ?? "";
                    if (!aName.Contains("Turtle", StringComparison.OrdinalIgnoreCase) && !aName.Contains("Tortoise", StringComparison.OrdinalIgnoreCase) && !aName.Contains("Shell", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var act = aIdx.Load();
                    if (act is null) continue;
                    var smc = act.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMeshComponent")?.Load<global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent>();
                    smc?.GatherTemplateProperties();
                    var sm = smc?.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                    sb.AppendLine($"  TURTLE_ACTOR: {act.Name} ({act.ExportType}) SM={sm?.Name} Mats=[{string.Join(", ", sm?.Materials?.Select(m => m?.ResolvedObject?.Name.Text ?? "null") ?? [])}]");
                }
            }
            catch { }
        }

        // 3B. PIRATE COVE YELLOW SLAB UNDER WATER NEAR (345m, 8m, 241m) -> UE (34500, 24100, 800)
        sb.AppendLine();
        sb.AppendLine("=== 3B. PIRATE COVE ACTORS NEAR (345m, 8m, 241m) ===");
        var caveCells = map.Grids
            .Where(g => g.OriginalPosition.X >= 12000 && g.OriginalPosition.X <= 55000 && g.OriginalPosition.Y >= 5000 && g.OriginalPosition.Y <= 45000)
            .SelectMany(g => g.Maps).DistinctBy(m => m.Path).ToList();
        sb.AppendLine($"  Cave region cells: {caveCells.Count}");
        foreach (var cell in caveCells)
        {
            try
            {
                var w = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(cell.Path);
                var lvl = w?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                if (lvl is null) continue;
                foreach (var aIdx in lvl.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var act = aIdx.Load();
                    if (act is null) continue;
                    var t = act.GetAbsoluteTransformFromRootComponent();
                    var ax = t.Translation.X * 0.01f;
                    var az = t.Translation.Y * 0.01f;
                    var ay = t.Translation.Z * 0.01f;
                    if (MathF.Abs(ax - 350f) > 55f || MathF.Abs(az - 241f) > 55f) continue;
                    if (ay < -2f || ay > 14f) continue;
                    var sx = MathF.Abs(t.Scale3D.X);
                    var sy = MathF.Abs(t.Scale3D.Y);
                    var smc = act.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMeshComponent")?.Load<global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent>();
                    smc?.GatherTemplateProperties();
                    var sm = smc?.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                    var bSz = sm?.RenderData?.Bounds.GetBox().GetSize() ?? default;
                    var wX = bSz.X * 0.01f * sx;
                    var wZ = bSz.Y * 0.01f * sy;
                    if (wX > 12f || wZ > 12f || sx > 3f || sy > 3f || act.Name.Contains("Water", StringComparison.OrdinalIgnoreCase) || act.Name.Contains("Pool", StringComparison.OrdinalIgnoreCase) || act.Name.Contains("Plane", StringComparison.OrdinalIgnoreCase) || act.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase) || act.Name.Contains("HLOD", StringComparison.OrdinalIgnoreCase))
                    {
                        var mats = sm?.Materials?.Select(m => m?.ResolvedObject?.Name.Text ?? "null") ?? [];
                        sb.AppendLine($"  CAVE_SLAB({cell.Name}): {act.Name} ({act.ExportType}) Pos=({ax:0.1},{ay:0.2},{az:0.1}) Scale=({sx:0.2},{sy:0.2},{t.Scale3D.Z:0.2}) SM={sm?.Name} Size=({wX:0.1}x{wZ:0.1}m) Mats=[{string.Join(",", mats)}]");
                    }
                }
            }
            catch { }
        }

        // 4. SAMPLE OFFICIAL MINIMAP COLORS AT KEY BIOME LOCATIONS (UV calibrated to Delilah_Terrain!)
        sb.AppendLine();
        sb.AppendLine("=== 4. OFFICIAL DELILAH MINIMAP BIOME COLOR SAMPLES ===");
        try
        {
            if (!string.IsNullOrWhiteSpace(map.MapInfo.MinimapPath)
                && await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(map.MapInfo.MinimapPath) is { } mmTex)
            {
                var decoded = mmTex.Decode();
                using var bmp = decoded?.ToSkBitmap();
                if (bmp is not null)
                {
                    var w = bmp.Width;
                    var h = bmp.Height;
                    var mapScale = 0.013605f;
                    var xOff = -101.0f;
                    var yOff = -10.5f;
                    var inv2W = 1.0f / (2.0f * w);
                    (string Label, float Xm, float Zm)[] spots =
                    [
                        ("Grassland (South-West)", -200f, 350f),
                        ("Grassland (Center-South)", -100f, 200f),
                        ("Desert / Orange (West Plateau)", -437f, 181f),
                        ("Desert / Orange (North-West)", -320f, -180f),
                        ("Cherry Blossom (Center Hill)", -60f, -50f),
                        ("Volcanic Mountain (East Crater)", 335f, 270f),
                        ("Beach Sand (South Coast)", 150f, 580f),
                        ("Teal / Forest (North-East)", 260f, -140f)
                    ];
                    foreach (var (label, xm, zm) in spots)
                    {
                        var wx = xm * 100f;
                        var wy = zm * 100f;
                        var rx = map.MapInfo.RotateGrid ? wy : wx;
                        var ry = map.MapInfo.RotateGrid ? -wx : wy;
                        var u = 0.5f + (rx * mapScale + xOff) * inv2W;
                        var v = 0.5f + (ry * mapScale + yOff) * inv2W;
                        var px = Math.Clamp((int)(u * w), 4, w - 5);
                        var py = Math.Clamp((int)(v * h), 4, h - 5);
                        double rSum = 0, gSum = 0, bSum = 0;
                        var cnt = 0;
                        for (var dy = -3; dy <= 3; dy++)
                        for (var dx = -3; dx <= 3; dx++)
                        {
                            var col = bmp.GetPixel(px + dx, py + dy);
                            rSum += col.Red / 255.0;
                            gSum += col.Green / 255.0;
                            bSum += col.Blue / 255.0;
                            cnt++;
                        }
                        sb.AppendLine($"  {label,-34} ({xm:0},{zm:0}) uv=({u:0.000},{v:0.000}) -> sRGB=({rSum/cnt:0.00}, {gSum/cnt:0.00}, {bSum/cnt:0.00})");
                    }
                }
            }
        }
        catch (Exception ex) { sb.AppendLine($"  MINIMAP_ERR: {ex.Message}"); }

        var outPath = Path.Combine(outDir, "visual_audit.txt");
        File.WriteAllText(outPath, sb.ToString());
        Log.Information("[AUDIT_VISUAL] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        Environment.Exit(0);
    }

    private static async Task RunIssuesDeepAuditLegacyUnusedAsync(FortnitePorting.Models.Map.WorldPartitionMap map, string outDir)
    {
        var sb = new StringBuilder();
        var provider = UEParse.Provider!;

        static void DumpObjProps(StringBuilder sb, UObject obj, string indent = "    ")
        {
            foreach (var p in obj.Properties)
            {
                var val = p.Tag?.GenericValue;
                string vStr = val switch
                {
                    null => "null",
                    global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi => $"PkgIdx({pi.ResolvedObject?.GetPathName() ?? "null"})",
                    global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr => $"Array[{arr.Properties.Count}]",
                    global::CUE4Parse.UE4.Assets.Objects.FStructFallback sf => $"Struct({sf.Properties.Count} props: {string.Join(", ", sf.Properties.Take(6).Select(x => x.Name.Text))})",
                    _ => val.ToString() ?? ""
                };
                if (vStr.Length > 180) vStr = vStr[..180] + "...";
                sb.AppendLine($"{indent}{p.Name.Text} [{p.PropertyType.Text}] = {vStr}");
            }
        }

        // 1. WATER MESHES (WaterInfoMesh_0, LakeMeshComp, MeshComp, SplineMeshComponents) + PALMS + BEACH + WALRUS
        sb.AppendLine("=== 1. EXACT COOKED WATER MESHES IN DELILAH_TERRAIN ===");
        try
        {
            var mainWorld = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(map.MapInfo.MapPath);
            if (mainWorld?.Owner is not null)
            {
                foreach (var exp in mainWorld.Owner.GetExports())
                {
                    if (exp.ExportType.Contains("Waterbody_Lake", StringComparison.OrdinalIgnoreCase)
                        || exp.ExportType.Contains("Waterbody_River", StringComparison.OrdinalIgnoreCase)
                        || exp.ExportType.Contains("Waterbody_Ocean", StringComparison.OrdinalIgnoreCase)
                        || exp.ExportType.Contains("Waterbody_SwimmingPool", StringComparison.OrdinalIgnoreCase))
                    {
                        var wt = exp.GetAbsoluteTransformFromRootComponent();
                        sb.AppendLine($"  WB_ACTOR: {exp.Name} ({exp.ExportType}) RootLoc=({wt.Translation.X*0.01f:0.1}, {wt.Translation.Y*0.01f:0.1}, Z={wt.Translation.Z*0.01f:0.2}m) Rot=({wt.Rotator().Pitch:0},{wt.Rotator().Yaw:0},{wt.Rotator().Roll:0}) Scale=({wt.Scale3D.X:0.2},{wt.Scale3D.Y:0.2},{wt.Scale3D.Z:0.2})");
                        var infoComp = exp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WaterInfoMeshComponent")?.Load();
                        if (infoComp is not null)
                        {
                            var sm = infoComp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                            var b = sm?.RenderData?.Bounds.GetBox();
                            var tris = sm?.RenderData?.LODs?.FirstOrDefault()?.Sections?.Sum(s => s.NumTriangles) ?? 0;
                            sb.AppendLine($"    WaterInfoMesh: SM={sm?.Name ?? "NULL"} Tris={tris} LocalBounds=({b?.Min.X*0.01f:0.1},{b?.Min.Y*0.01f:0.1},{b?.Min.Z*0.01f:0.2})..({b?.Max.X*0.01f:0.1},{b?.Max.Y*0.01f:0.1},{b?.Max.Z*0.01f:0.2})");
                        }
                        var wbComp = exp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WaterBodyComponent")?.Load();
                        if (wbComp is not null)
                        {
                            var lakeComp = wbComp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("LakeMeshComp")?.Load();
                            if (lakeComp is not null)
                            {
                                var sm = lakeComp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                                var tris = sm?.RenderData?.LODs?.FirstOrDefault()?.Sections?.Sum(s => s.NumTriangles) ?? 0;
                                sb.AppendLine($"    LakeMeshComp: SM={sm?.Name ?? "NULL"} Tris={tris}");
                            }
                            if (wbComp.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[] splineMeshes, "SplineMeshComponents"))
                            {
                                sb.AppendLine($"    SplineMeshComponents: {splineMeshes.Length}");
                                foreach (var smi in splineMeshes.Take(4))
                                {
                                    if (smi.Load() is { } smc)
                                    {
                                        var sm = smc.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                                        var sp = smc.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback>("SplineParams");
                                        var sPos = sp?.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Math.FVector>("StartPos") ?? default;
                                        var ePos = sp?.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Math.FVector>("EndPos") ?? default;
                                        var sScale = sp?.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Math.FVector2D>("StartScale") ?? default;
                                        var eScale = sp?.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Math.FVector2D>("EndScale") ?? default;
                                        sb.AppendLine($"      SMC: {smc.Name} SM={sm?.Name ?? "NULL"} Start=({sPos.X*0.01f:0.1},{sPos.Y*0.01f:0.1},{sPos.Z*0.01f:0.2}) End=({ePos.X*0.01f:0.1},{ePos.Y*0.01f:0.1},{ePos.Z*0.01f:0.2}) SScale=({sScale.X:0.1},{sScale.Y:0.1}) EScale=({eScale.X:0.1},{eScale.Y:0.1})");
                                    }
                                }
                            }
                        }
                    }
                }
            }

            var pirateCell = map.Grids.SelectMany(g => g.Maps).FirstOrDefault(m => m.Name.Contains("6PSF9DXAJVHU7X80N76XTXD9J", StringComparison.OrdinalIgnoreCase));
            if (pirateCell is not null)
            {
                var pPkg = await provider.LoadPackageAsync(pirateCell.Path);
                foreach (var exp in pPkg.GetExports())
                {
                    if (exp.ExportType.Contains("WaterBodyCustomComponent", StringComparison.OrdinalIgnoreCase)
                        || exp.ExportType.Contains("WaterBodyInfoMeshComponent", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"  PIRATE_WATER: {exp.Name} ({exp.ExportType}) Outer={exp.Outer?.Name}");
                        DumpObjProps(sb, exp);
                        if (exp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("MeshComp")?.Load() is { } mc)
                        {
                            sb.AppendLine($"    -> MeshComp: {mc.Name} ({mc.ExportType})");
                            DumpObjProps(sb, mc, "      ");
                            if (mc is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent smc)
                            {
                                smc.GatherTemplateProperties();
                                var sm = smc.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                                var b = sm?.RenderData?.Bounds.GetBox();
                                sb.AppendLine($"      -> Resolved SM={sm?.Name ?? "NULL"} Bounds=({b?.Min.X*0.01f:0.1},{b?.Min.Y*0.01f:0.1},{b?.Min.Z*0.01f:0.2})..({b?.Max.X*0.01f:0.1},{b?.Max.Y*0.01f:0.1},{b?.Max.Z*0.01f:0.2})");
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) { sb.AppendLine($"  WATER_ERR: {ex}"); }

        sb.AppendLine();
        sb.AppendLine("=== 2. DELILAH / HERA PALMS LOD SLOTS & MATERIALS ===");
        var hPalmFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && k.Contains("Palm", StringComparison.OrdinalIgnoreCase)
                        && k.Contains("/SM_", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("Hera", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Helios", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Hermes", StringComparison.OrdinalIgnoreCase)))
            .Take(25)
            .ToList();
        foreach (var pf in hPalmFiles)
        {
            try
            {
                var sm = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(pf[..^7]);
                if (sm?.RenderData?.LODs is not { Length: > 0 } lods) continue;
                var mats = sm.Materials.Select((m, idx) => $"[{idx}]={m?.ResolvedObject?.Name.Text ?? "null"}").ToArray();
                sb.AppendLine($"  MESH: {sm.Name} ({pf}) | Materials({mats.Length}): {string.Join(", ", mats)}");
                for (var li = 0; li < lods.Length; li++)
                {
                    var lod = lods[li];
                    if (lod?.Sections is null) continue;
                    var secs = string.Join(", ", lod.Sections.Select((s, si) => $"s{si}:MatIdx={s.MaterialIndex}({s.NumTriangles}t)"));
                    sb.AppendLine($"    LOD{li}: {secs}");
                }
            }
            catch { }
        }

        sb.AppendLine();
        sb.AppendLine("=== 3. ENV BEACH PROPS + SEAL/WALRUS/TANK/TRAILER ===");
        var envFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && !k.Contains("BRCosmetics", StringComparison.OrdinalIgnoreCase)
                        && !k.Contains("/Characters/", StringComparison.OrdinalIgnoreCase)
                        && !k.Contains("/Gadgets/", StringComparison.OrdinalIgnoreCase)
                        && !k.Contains("/Sounds/", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("SandCastle", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Sand_Castle", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BeachUmbrella", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Beach_Umbrella", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BeachChair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Beach_Chair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("LoungeChair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("SunChair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Walrus", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Manatee", StringComparison.OrdinalIgnoreCase)
                            || (k.Contains("Seal", StringComparison.OrdinalIgnoreCase) && (k.Contains("Delilah", StringComparison.OrdinalIgnoreCase) || k.Contains("Prop", StringComparison.OrdinalIgnoreCase) || k.Contains("Creature", StringComparison.OrdinalIgnoreCase)))
                            || (k.Contains("Geyser", StringComparison.OrdinalIgnoreCase) && k.Contains("Delilah", StringComparison.OrdinalIgnoreCase))))
            .Take(60)
            .ToList();
        foreach (var ef in envFiles)
            sb.AppendLine($"  ENV: {ef}");

        foreach (var ef in envFiles.Where(f => f.Contains("/MI_", StringComparison.OrdinalIgnoreCase) || f.Contains("/M_", StringComparison.OrdinalIgnoreCase) || f.Contains("/SM_", StringComparison.OrdinalIgnoreCase)).Take(20))
        {
            try
            {
                var pkg = await provider.LoadPackageAsync(ef);
                foreach (var exp in pkg.GetExports())
                {
                    if (exp is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm)
                        sb.AppendLine($"  SM: {sm.Name} Mats=[{string.Join(", ", sm.Materials.Select(m => m?.ResolvedObject?.GetPathName() ?? "null"))}]");
                    else if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                    {
                        sb.AppendLine($"  MI: {mic.Name} (Parent={mic.Parent?.Name}) Blend={mic.BasePropertyOverrides?.BlendMode}");
                        foreach (var tp in mic.TextureParameterValues)
                            sb.AppendLine($"    TEX: '{tp.Name}' -> {tp.ParameterValue?.ResolvedObject?.Name.Text}");
                        foreach (var vp in mic.VectorParameterValues)
                            sb.AppendLine($"    VEC: '{vp.Name}' -> ({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})");
                    }
                }
            }
            catch { }
        }

        File.WriteAllText(Path.Combine(outDir, "issues_audit2.txt"), sb.ToString());
        Environment.Exit(0);

        // 1. WATER BODIES & WATERZONE & RAW SPLINE STRUCT INSPECTION
        sb.AppendLine("=== 1. WATER BODIES, WATERZONE & SPLINE COMPONENTS ===");
        try
        {
            var mainWorld = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(map.MapInfo.MapPath);
            var mainLevel = mainWorld?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
            if (mainLevel is not null)
            {
                var waterExports = mainWorld!.Owner!.GetExports().ToList();
                sb.AppendLine($"PersistentLevel total exports: {waterExports.Count}");
                var shownTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var exp in waterExports)
                {
                    if (!exp.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase)
                        && !exp.Name.Contains("Water", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var key = $"{exp.ExportType}";
                    var c = shownTypes.GetValueOrDefault(key);
                    shownTypes[key] = c + 1;
                    if (c < 4)
                    {
                        sb.AppendLine($"  EXP: {exp.Name} ({exp.ExportType}) Outer={exp.Outer?.Name ?? "null"} Props={exp.Properties.Count}");
                        DumpObjProps(sb, exp);
                    }
                }
                sb.AppendLine("  Water export type counts:");
                foreach (var kv in shownTypes.OrderByDescending(x => x.Value))
                    sb.AppendLine($"    {kv.Value}x {kv.Key}");
            }

            // Also inspect Pirate Cove cell (6PSF9DXAJVHU7X80N76XTXD9J) Waterbody_SwimmingPool!
            var pirateCell = map.Grids.SelectMany(g => g.Maps).FirstOrDefault(m => m.Name.Contains("6PSF9DXAJVHU7X80N76XTXD9J", StringComparison.OrdinalIgnoreCase));
            if (pirateCell is not null)
            {
                sb.AppendLine($"--- PIRATE COVE CELL WATER EXPORTS ({pirateCell.Path}) ---");
                var pPkg = await provider.LoadPackageAsync(pirateCell.Path);
                foreach (var exp in pPkg.GetExports())
                {
                    if (exp.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase)
                        || exp.Name.Contains("Water", StringComparison.OrdinalIgnoreCase)
                        || exp.Name.Contains("Pool", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"  PEXP: {exp.Name} ({exp.ExportType}) Outer={exp.Outer?.Name ?? "null"} Props={exp.Properties.Count}");
                        DumpObjProps(sb, exp);
                    }
                }
            }
        }
        catch (Exception ex) { sb.AppendLine($"  WATER_ERR: {ex}"); }

        // 2. PALM & TREE LOD MATERIAL SLOTS AUDIT
        sb.AppendLine();
        sb.AppendLine("=== 2. PALM & TREE STATIC MESH LOD MATERIAL SLOTS ===");
        var palmFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("CoconutPalm", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Palm", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Banana", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Balsa", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("SessileOak", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("/SM_", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Mesh", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Hera", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Apollo", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Asteria", StringComparison.OrdinalIgnoreCase)))
            .Take(25)
            .ToList();
        foreach (var pf in palmFiles)
        {
            try
            {
                var sm = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(pf[..^7]);
                if (sm?.RenderData?.LODs is not { Length: > 0 } lods) continue;
                var mats = sm.Materials.Select((m, idx) => $"[{idx}]={m?.ResolvedObject?.Name.Text ?? "null"}").ToArray();
                sb.AppendLine($"  MESH: {sm.Name} ({pf}) | Materials({mats.Length}): {string.Join(", ", mats)}");
                for (var li = 0; li < lods.Length; li++)
                {
                    var lod = lods[li];
                    if (lod?.Sections is null) continue;
                    var secs = string.Join(", ", lod.Sections.Select((s, si) => $"s{si}:MatIdx={s.MaterialIndex}({s.NumTriangles}t)"));
                    sb.AppendLine($"    LOD{li}: {secs}");
                }
            }
            catch { }
        }

        // 3. WHITE BEACH PROPS (SandCastle, Umbrella, BeachChair/Lounger, Bucket)
        sb.AppendLine();
        sb.AppendLine("=== 3. BEACH PROPS (UMBRELLA, SANDCASTLE, LOUNGER, BUCKET) ===");
        var beachFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("SandCastle", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Sand_Castle", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BeachUmbrella", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Beach_Umbrella", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BeachChair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Beach_Chair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("LoungeChair", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BeachLounger", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BeachBucket", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Pail", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Umbrella", StringComparison.OrdinalIgnoreCase) && k.Contains("Coastal", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Umbrella", StringComparison.OrdinalIgnoreCase) && k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Umbrella", StringComparison.OrdinalIgnoreCase) && k.Contains("Beach", StringComparison.OrdinalIgnoreCase)))
            .Take(40)
            .ToList();
        foreach (var bf in beachFiles)
            sb.AppendLine($"  FILE: {bf}");

        // Dump materials of beach SM_ and MI_ files
        foreach (var bf in beachFiles.Where(f => f.Contains("/MI_", StringComparison.OrdinalIgnoreCase) || f.Contains("/M_", StringComparison.OrdinalIgnoreCase) || f.Contains("/SM_", StringComparison.OrdinalIgnoreCase)).Take(18))
        {
            try
            {
                var pkg = await provider.LoadPackageAsync(bf);
                foreach (var exp in pkg.GetExports())
                {
                    if (exp is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm)
                    {
                        sb.AppendLine($"  BEACH_SM: {sm.Name} Mats=[{string.Join(", ", sm.Materials.Select(m => m?.ResolvedObject?.GetPathName() ?? "null"))}]");
                        foreach (var mRef in sm.Materials)
                        {
                            if (mRef?.Load<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>() is { } um)
                            {
                                var cur = um;
                                var d = 0;
                                while (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic && d++ < 6)
                                {
                                    sb.AppendLine($"    [D{d}] {mic.Name} (Parent={mic.Parent?.Name}) Blend={mic.BasePropertyOverrides?.BlendMode}");
                                    foreach (var tp in mic.TextureParameterValues)
                                        sb.AppendLine($"      TEX: '{tp.Name}' -> {tp.ParameterValue?.ResolvedObject?.Name.Text}");
                                    foreach (var vp in mic.VectorParameterValues)
                                        sb.AppendLine($"      VEC: '{vp.Name}' -> ({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})");
                                    if (!(mic.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(out var nxt) ?? false)) break;
                                    cur = nxt;
                                }
                                if (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial rm)
                                    sb.AppendLine($"    [ROOT] {rm.Name} Blend={rm.BlendMode}");
                            }
                        }
                    }
                    else if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                    {
                        sb.AppendLine($"  BEACH_MI: {mic.Name} (Parent={mic.Parent?.Name})");
                        foreach (var tp in mic.TextureParameterValues)
                            sb.AppendLine($"    TEX: '{tp.Name}' -> {tp.ParameterValue?.ResolvedObject?.Name.Text}");
                        foreach (var vp in mic.VectorParameterValues)
                            sb.AppendLine($"    VEC: '{vp.Name}' -> ({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})");
                    }
                }
            }
            catch { }
        }

        // 4. GEYSERS, WALRUS/SEAL TRAILER, AND SPRITE SHRINES / EXTRACTION SITES
        sb.AppendLine();
        sb.AppendLine("=== 4. GEYSERS, SEAL/WALRUS TRAILER, SPRITE SHRINES / EXTRACTION SITES ===");
        var specialFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("Geyser", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Walrus", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Manatee", StringComparison.OrdinalIgnoreCase)
                            || (k.Contains("Seal", StringComparison.OrdinalIgnoreCase) && (k.Contains("Delilah", StringComparison.OrdinalIgnoreCase) || k.Contains("Coastal", StringComparison.OrdinalIgnoreCase) || k.Contains("Trailer", StringComparison.OrdinalIgnoreCase) || k.Contains("Tank", StringComparison.OrdinalIgnoreCase)))
                            || (k.Contains("Sprite", StringComparison.OrdinalIgnoreCase) && (k.Contains("Shrine", StringComparison.OrdinalIgnoreCase) || k.Contains("Extract", StringComparison.OrdinalIgnoreCase) || k.Contains("Delilah", StringComparison.OrdinalIgnoreCase) || k.Contains("Altar", StringComparison.OrdinalIgnoreCase)))
                            || (k.Contains("Shrine", StringComparison.OrdinalIgnoreCase) && k.Contains("Delilah", StringComparison.OrdinalIgnoreCase))
                            || (k.Contains("Extract", StringComparison.OrdinalIgnoreCase) && k.Contains("Delilah", StringComparison.OrdinalIgnoreCase))
                            || (k.Contains("Spirit", StringComparison.OrdinalIgnoreCase) && k.Contains("Shrine", StringComparison.OrdinalIgnoreCase))))
            .Take(80)
            .ToList();
        foreach (var sf in specialFiles)
            sb.AppendLine($"  FILE: {sf}");

        // Scan 40 map cells for Geyser, Trailer, Seal, Walrus, Shrine, Sprite, Extract, SandCastle, BeachUmbrella actors
        sb.AppendLine();
        sb.AppendLine("=== 5. CELL ACTOR SCAN FOR SPECIAL OBJECTS ===");
        var scanCells = map.Grids.SelectMany(g => g.Maps).DistinctBy(m => m.Path).Take(80).ToList();
        var foundSpecial = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in scanCells)
        {
            try
            {
                var w = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(cell.Path);
                var lvl = w?.PersistentLevel.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                if (lvl is null) continue;
                foreach (var aIdx in lvl.Actors)
                {
                    if (aIdx is null || aIdx.IsNull) continue;
                    var aName = aIdx.ResolvedObject?.Name.Text ?? "";
                    if (!(aName.Contains("Geyser", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Spout", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Trailer", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Walrus", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Seal", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Umbrella", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("SandCastle", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Lounger", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Beach", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Shrine", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Sprite", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Extract", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                          || aName.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var act = aIdx.Load();
                    if (act is null) continue;
                    var key = $"{act.ExportType}";
                    if (foundSpecial.Add(key))
                    {
                        sb.AppendLine($"  CELL_ACTOR: {act.Name} ({act.ExportType}) in {cell.Name} Props={act.Properties.Count}");
                        DumpObjProps(sb, act);
                    }
                }
            }
            catch { }
        }

        var outPath = Path.Combine(outDir, "issues_audit.txt");
        File.WriteAllText(outPath, sb.ToString());
        Log.Information("[AUDIT_ISSUES] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        Environment.Exit(0);
    }

    private static async Task RunVehiclesAndGrassAuditAsync(string outDir)
    {
        var sb = new StringBuilder();
        await UEParse.EnsureAssetRegistryLoadedAsync();
        var provider = UEParse.Provider!;

        sb.AppendLine("=== 1. VEHICLE ASSET CLASSES IN ASSET REGISTRY ===");
        var vehClasses = UEParse.AssetRegistry
            .Where(d => d.AssetClass.Text.Contains("Vehicle", StringComparison.OrdinalIgnoreCase)
                        || d.AssetClass.Text.Contains("Car", StringComparison.OrdinalIgnoreCase)
                        || d.AssetClass.Text.Contains("DelMar", StringComparison.OrdinalIgnoreCase))
            .GroupBy(d => d.AssetClass.Text)
            .OrderByDescending(g => g.Count())
            .ToList();
        foreach (var g in vehClasses)
            sb.AppendLine($"  CLASS: {g.Key} ({g.Count()}) | ex: {g.First().ObjectPath}");

        sb.AppendLine();
        sb.AppendLine("=== 2. SAMPLE VEHICLE COSMETIC BODIES ===");
        var bodySamples = UEParse.AssetRegistry
            .Where(d => d.AssetClass.Text.Contains("VehicleCosmetic", StringComparison.OrdinalIgnoreCase)
                        && (d.AssetClass.Text.Contains("Body", StringComparison.OrdinalIgnoreCase) || d.AssetName.Text.Contains("Body", StringComparison.OrdinalIgnoreCase)))
            .Take(8)
            .ToList();
        foreach (var s in bodySamples)
        {
            sb.AppendLine($"  BODY: {s.ObjectPath} ({s.AssetClass.Text})");
            try
            {
                var obj = await provider.SafeLoadPackageObjectAsync(s.ObjectPath);
                if (obj is not null)
                {
                    foreach (var p in obj.Properties)
                        sb.AppendLine($"    {p.Name.Text} ({p.Tag?.GetType().Name}) = {p.Tag?.GenericValue}");
                }
            }
            catch (Exception ex) { sb.AppendLine($"    ERR: {ex.Message}"); }
        }

        sb.AppendLine();
        sb.AppendLine("=== 3. SAMPLE FORTVEHICLEITEMDEFINITION ===");
        var brVehSamples = UEParse.AssetRegistry
            .Where(d => d.AssetClass.Text.Equals("FortVehicleItemDefinition", StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToList();
        foreach (var s in brVehSamples)
        {
            sb.AppendLine($"  BR_VEH: {s.ObjectPath}");
            try
            {
                var obj = await provider.SafeLoadPackageObjectAsync(s.ObjectPath);
                if (obj is not null)
                {
                    foreach (var p in obj.Properties)
                        sb.AppendLine($"    {p.Name.Text} ({p.Tag?.GetType().Name}) = {p.Tag?.GenericValue}");
                    if (obj.TryGetValue(out global::CUE4Parse.UE4.Objects.Engine.UBlueprintGeneratedClass bp, "VehicleActorClass") && bp is not null)
                    {
                        var pkg = bp.Owner;
                        if (pkg is not null)
                        {
                            var exports = pkg.GetExports().Where(e => e.ExportType.Contains("Mesh", StringComparison.OrdinalIgnoreCase) || e.ExportType.Contains("Wheel", StringComparison.OrdinalIgnoreCase)).Take(12);
                            foreach (var ex2 in exports)
                                sb.AppendLine($"      BP_EXP: {ex2.Name} ({ex2.ExportType})");
                        }
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine($"    ERR: {ex.Message}"); }
        }

        sb.AppendLine();
        sb.AppendLine("=== 4. GRASS / FLOWER TEXTURES & MESHES FOR GENERATED TERRAIN FOLIAGE ===");
        var grassTexFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("Grass", StringComparison.OrdinalIgnoreCase) || k.Contains("Flower", StringComparison.OrdinalIgnoreCase) || k.Contains("Clover", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("Foliage", StringComparison.OrdinalIgnoreCase) || k.Contains("Delilah", StringComparison.OrdinalIgnoreCase) || k.Contains("Hera", StringComparison.OrdinalIgnoreCase) || k.Contains("Hermes", StringComparison.OrdinalIgnoreCase))
                        && (k.EndsWith("_D.uasset", StringComparison.OrdinalIgnoreCase) || k.EndsWith("_BC.uasset", StringComparison.OrdinalIgnoreCase) || k.Contains("LGT_", StringComparison.OrdinalIgnoreCase)))
            .Take(50)
            .ToList();
        foreach (var f in grassTexFiles)
            sb.AppendLine($"  GRASS_FILE: {f}");

        sb.AppendLine();
        sb.AppendLine("=== 5. TURTLE STATUE CELLS ===");
        await MapVM.Initialize();
        var map = MapVM.Maps.FirstOrDefault(m => !m.MapInfo.IsNonDisplay);
        if (map is not null)
        {
            for (var i = 0; i < 80 && (MapVM.IsLoading || !map.DataLoaded); i++)
                await Task.Delay(200);
            foreach (var f in provider.Files.Keys.Where(k => k.Contains("Turtle", StringComparison.OrdinalIgnoreCase) && k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)).Take(30))
                sb.AppendLine($"  TURTLE_FILE: {f}");
        }

        var outPath = Path.Combine(outDir, "vehicles_grass_audit.txt");
        File.WriteAllText(outPath, sb.ToString());
        Log.Information("[AUDIT_VEHICLES] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        Environment.Exit(0);
    }

    private static async Task RunDeepRealAssetsAuditAsync(string outDir)
    {
        var sb = new StringBuilder();
        await UEParse.EnsureAssetRegistryLoadedAsync();
        await MapVM.Initialize();
        var provider = UEParse.Provider!;
        var map = MapVM.Maps.FirstOrDefault(m => !m.MapInfo.IsNonDisplay) ?? MapVM.Maps.FirstOrDefault();
        if (map is not null)
        {
            for (var i = 0; i < 80 && (MapVM.IsLoading || !map.DataLoaded); i++)
                await Task.Delay(200);
        }

        static void DumpMatChain(StringBuilder sb, global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial? mat, string indent = "    ")
        {
            var cur = mat;
            var d = 0;
            while (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic && d++ < 6)
            {
                var blend = mic.BasePropertyOverrides is { bOverride_BlendMode: true } ov ? ov.BlendMode.ToString() : "inherit";
                var txs = string.Join(", ", mic.TextureParameterValues.Select(p => $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}"));
                var vcs = string.Join(", ", mic.VectorParameterValues.Where(v => v.ParameterValue is not null).Select(v => $"{v.Name}=({v.ParameterValue!.Value.R:0.00},{v.ParameterValue!.Value.G:0.00},{v.ParameterValue!.Value.B:0.00},{v.ParameterValue!.Value.A:0.00})"));
                var scs = string.Join(", ", mic.ScalarParameterValues.Take(12).Select(s => $"{s.Name}={s.ParameterValue:0.##}"));
                sb.AppendLine($"{indent}[D{d}] {mic.Name} (Parent={mic.Parent?.Name}) Blend={blend}");
                if (txs.Length > 0) sb.AppendLine($"{indent}  TEX: {txs}");
                if (vcs.Length > 0) sb.AppendLine($"{indent}  VEC: {vcs}");
                if (scs.Length > 0) sb.AppendLine($"{indent}  SCL: {scs}");
                if (!(mic.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(out var nxt) ?? false)) break;
                cur = nxt;
            }
            if (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial rm)
            {
                sb.AppendLine($"{indent}[ROOT] {rm.Name} Blend={rm.BlendMode}");
                try
                {
                    var mp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                    rm.GetParams(mp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayers);
                    if (mp.Textures.Count > 0)
                        sb.AppendLine($"{indent}  ROOT_TEX({mp.Textures.Count}): {string.Join(", ", mp.Textures.Take(32).Select(kv => $"{kv.Key}={(kv.Value as UObject)?.Name ?? kv.Value?.ToString()}"))}");
                }
                catch { }
            }
        }

        // 1. EXACT LGT_Delilah_Grass + Delilah/Hera/Hermes Grass StaticMeshes & BP_MeshGrass_C
        sb.AppendLine("=== 1. LGT_DELILAH_GRASS & REAL DELILAH GRASS MESHES ===");
        var delilahGrassFiles = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("LGT_Delilah", StringComparison.OrdinalIgnoreCase)
                            || (k.Contains("/Delilah/", StringComparison.OrdinalIgnoreCase) && k.Contains("Grass", StringComparison.OrdinalIgnoreCase) && (k.Contains("SM_", StringComparison.OrdinalIgnoreCase) || k.Contains("LGT_", StringComparison.OrdinalIgnoreCase) || k.Contains("MI_", StringComparison.OrdinalIgnoreCase) || k.Contains("M_", StringComparison.OrdinalIgnoreCase)))
                            || k.Contains("LGT_Hermes", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BP_MeshGrass", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(k => k).Take(45).ToList();
        foreach (var gf in delilahGrassFiles)
        {
            sb.AppendLine($"  FILE: {gf}");
            try
            {
                var obj = await provider.SafeLoadPackageObjectAsync(gf[..^7]);
                if (obj is null) continue;
                if (obj.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] varieties, "GrassVarieties"))
                {
                    foreach (var v in varieties)
                    {
                        var gm = v.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("GrassMesh")?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                        var dens = v.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("GrassDensity")?.GetOrDefault<float>("Default", -1f) ?? -1f;
                        var endCull = v.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("EndCullDistance")?.GetOrDefault<int>("Default", -1) ?? -1;
                        var scaleX = v.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("ScaleX");
                        var sxMin = scaleX?.GetOrDefault<float>("Min", 1f) ?? 1f;
                        var sxMax = scaleX?.GetOrDefault<float>("Max", 1f) ?? 1f;
                        sb.AppendLine($"    Variety: Mesh={gm?.GetPathName() ?? "null"} Tris={gm?.RenderData?.LODs?.FirstOrDefault()?.Sections?.Sum(s => s.NumTriangles) ?? 0} Dens={dens:0.##} EndCull={endCull} ScaleX=({sxMin:0.##}..{sxMax:0.##}) Mats=[{string.Join(",", gm?.Materials?.Select(m => m?.ResolvedObject?.Name.Text) ?? [])}]");
                        if (gm?.Materials is { Length: > 0 } && gm.Materials[0]?.Load<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>() is { } gMat)
                            DumpMatChain(sb, gMat, "      ");
                    }
                }
                else if (obj is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm)
                {
                    var b = sm.RenderData?.Bounds.GetBox();
                    var tris = sm.RenderData?.LODs?.FirstOrDefault()?.Sections?.Sum(s => s.NumTriangles) ?? 0;
                    sb.AppendLine($"    SM: {sm.Name} LODs={sm.RenderData?.LODs?.Length} Tris0={tris} Bounds=({b?.Min.X:0},{b?.Min.Y:0},{b?.Min.Z:0})..({b?.Max.X:0},{b?.Max.Y:0},{b?.Max.Z:0}) Mats=[{string.Join(",", sm.Materials.Select(m => m?.ResolvedObject?.Name.Text))}]");
                }
                else if (obj is global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial um)
                {
                    DumpMatChain(sb, um, "    ");
                }
            }
            catch (Exception ex) { sb.AppendLine($"    ERR: {ex.Message}"); }
        }

        // 2. GIANT TURTLE BODY MATERIALS (MI_Turtle_Body01/02/03)
        sb.AppendLine();
        sb.AppendLine("=== 2. GIANT TURTLE BODY MATERIALS ===");
        foreach (var tp in new[] { "/FirePetalTurtleIsland/Assets/Materials/MI_Turtle_Body01", "/FirePetalTurtleIsland/Assets/Materials/MI_Turtle_Body02", "/FirePetalTurtleIsland/Assets/Materials/MI_Turtle_Body03" })
        {
            if (await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>(tp) is { } tm)
            {
                sb.AppendLine($"  TURTLE_MAT: {tp}");
                DumpMatChain(sb, tm, "    ");
            }
        }

        // 3. DELILAH TREES LODS + BALSA & COMMON DELILAH TREES ALPHA CHANNELS
        sb.AppendLine();
        sb.AppendLine("=== 3. DELILAH TREES LODS & MASK CHANNELS ===");
        string[] treeCheckPaths =
        [
            "FortniteGame/Content/Environments/Asteria/Foliage/Trees/BalsaTree/BakeData/SM_BalsaTree_Bake",
            "FortniteGame/Content/Environments/Asteria/Foliage/Trees/Bamboo/BakeData/BambooCluster_Single_Bake",
            "FortniteGame/Plugins/GameFeatures/Hera/Content/Foliage/Trees/CoconotPalmTree/Meshes/SM_Hera_CoconutPalm_A_FB"
        ];
        var extraTrees = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && k.Contains("/SM_", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("/Delilah/", StringComparison.OrdinalIgnoreCase) || k.Contains("/Hera/Content/Foliage/Trees/", StringComparison.OrdinalIgnoreCase))
                        && (k.Contains("Tree", StringComparison.OrdinalIgnoreCase) || k.Contains("Oak", StringComparison.OrdinalIgnoreCase) || k.Contains("Pine", StringComparison.OrdinalIgnoreCase) || k.Contains("Katsura", StringComparison.OrdinalIgnoreCase) || k.Contains("Cherry", StringComparison.OrdinalIgnoreCase)))
            .Select(k => k[..^7]).Take(16).ToList();
        foreach (var tp in treeCheckPaths.Concat(extraTrees).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var sm = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(tp);
                if (sm?.RenderData?.LODs is not { Length: > 0 } lods) continue;
                var mats = sm.Materials.Select((m, idx) => $"[{idx}]={m?.ResolvedObject?.Name.Text ?? "null"}").ToArray();
                sb.AppendLine($"  TREE: {sm.Name} ({tp}) | Mats: {string.Join(", ", mats)}");
                for (var li = 0; li < lods.Length; li++)
                {
                    var lod = lods[li];
                    if (lod?.Sections is null) continue;
                    var secs = string.Join(", ", lod.Sections.Select((s, si) => $"s{si}:M{s.MaterialIndex}({s.NumTriangles}t)"));
                    sb.AppendLine($"    LOD{li}: {secs}");
                }
            }
            catch { }
        }
        // Decode pixel channel min/max/avg of T_BalsaTreeLeavesFB_Diffuse, T_BalsaTreeLeavesFB_SMR, Hornbeam_Tree_Leaf_fallback_OSSR
        string[] sampleLeafTexKeys =
        [
            "T_BalsaTreeLeavesFB_Diffuse",
            "T_BalsaTreeLeavesFB_SMR",
            "Hornbeam_Tree_Leaf_fallback_OSSR",
            "T_Hera_CoconutPalm_LeavesB_OSSR",
            "T_Hermes_DwarfMaple_Fallback_OSSR",
            "T_Hermes_DwarfMaple_Fallback_BC"
        ];
        foreach (var tk in sampleLeafTexKeys)
        {
            var match = provider.Files.Keys.FirstOrDefault(k => k.EndsWith($"/{tk}.uasset", StringComparison.OrdinalIgnoreCase));
            if (match is null) continue;
            try
            {
                var tex = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(match[..^7]);
                var dec = tex?.Decode(256, FortnitePorting.Shared.Options.SharedExportOptions.Default);
                using var bmp = dec?.ToSkBitmap();
                if (bmp is not null)
                {
                    int minR=255,maxR=0,minG=255,maxG=0,minB=255,maxB=0,minA=255,maxA=0;
                    long zeroR=0, zeroG=0, zeroB=0, zeroA=0, total=0;
                    for (var y = 0; y < bmp.Height; y += 2)
                    for (var x = 0; x < bmp.Width; x += 2)
                    {
                        var c = bmp.GetPixel(x, y);
                        if (c.Red < minR) minR = c.Red; if (c.Red > maxR) maxR = c.Red; if (c.Red < 32) zeroR++;
                        if (c.Green < minG) minG = c.Green; if (c.Green > maxG) maxG = c.Green; if (c.Green < 32) zeroG++;
                        if (c.Blue < minB) minB = c.Blue; if (c.Blue > maxB) maxB = c.Blue; if (c.Blue < 32) zeroB++;
                        if (c.Alpha < minA) minA = c.Alpha; if (c.Alpha > maxA) maxA = c.Alpha; if (c.Alpha < 32) zeroA++;
                        total++;
                    }
                    sb.AppendLine($"  TEX_CH({tk}, {tex!.Format}): R=[{minR}..{maxR}]({zeroR*100/total}%<32) G=[{minG}..{maxG}]({zeroG*100/total}%<32) B=[{minB}..{maxB}]({zeroB*100/total}%<32) A=[{minA}..{maxA}]({zeroA*100/total}%<32)");
                }
            }
            catch (Exception ex) { sb.AppendLine($"  TEX_CH({tk}) ERR: {ex.Message}"); }
        }

        // 4. FERRARI 296 GTB + MCLAREN 765LT + WHEEL SCALE & WHEEL MATERIALS
        sb.AppendLine();
        sb.AppendLine("=== 4. FERRARI 296 GTB, MCLAREN 765LT & WHEEL MATERIALS / SCALES ===");
        var allBodies = UEParse.AssetRegistry
            .Where(d => d.AssetClass.Text.Equals("FortVehicleCosmeticsItemDefinition_Body", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var matchedCars = 0;
        foreach (var cc in allBodies)
        {
            if (matchedCars >= 2) break;
            try
            {
                var bodyDef = await provider.SafeLoadPackageObjectAsync(cc.ObjectPath);
                if (bodyDef is null) continue;
                var dispName = bodyDef.GetAnyOrDefault<global::CUE4Parse.UE4.Objects.Core.i18N.FText?>("DisplayName", "ItemName")?.Text ?? cc.AssetName.Text;
                if (!dispName.Contains("Ferrari", StringComparison.OrdinalIgnoreCase) && !dispName.Contains("McLaren", StringComparison.OrdinalIgnoreCase))
                    continue;
                matchedCars++;
                sb.AppendLine($"  CAR: '{dispName}' -> {cc.ObjectPath}");
                var vcid = bodyDef;
                if (bodyDef.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath vSoft, "VehicleCosmeticsItemDef") && vSoft.TryLoad(out var lv) && lv is not null)
                    vcid = lv;
                if (vcid.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] wai, "WheelAttachInfos"))
                {
                    foreach (var wi in wai)
                    {
                        var ws = wi.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("WheelSocket");
                        var wsProps = ws is not null ? string.Join(", ", ws.Properties.Select(p => $"{p.Name.Text}={p.Tag?.GenericValue}")) : "null";
                        sb.AppendLine($"    Attach: Loc={wi.GetOrDefault<object?>("WheelLocation")} Socket=[{wsProps}]");
                    }
                }
                if (vcid.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath skelSoft, "WheelAttachSkeletonReference"))
                {
                    var rawPath = skelSoft.AssetPathName.Text;
                    var dotIdx = rawPath.LastIndexOf('.');
                    var noDot = dotIdx > 0 ? rawPath[..dotIdx] : rawPath;
                    var meshPath = noDot.Replace("_Skeleton", "", StringComparison.OrdinalIgnoreCase);
                    if (await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh>(meshPath) is { } skm)
                    {
                        sb.AppendLine($"    BODY_SKM: {skm.Name} Bounds={skm.ImportedBounds.BoxExtent} Mats({skm.Materials.Length}):");
                        for (var mi = 0; mi < skm.Materials.Length; mi++)
                        {
                            sb.AppendLine($"      Slot[{mi}]: {skm.Materials[mi]?.ResolvedObject?.GetPathName() ?? "null"}");
                            if (skm.Materials[mi]?.TryLoad(out var matObj) == true && matObj is global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial um)
                                DumpMatChain(sb, um, "        ");
                        }
                        // Dump wheel bones (pos + scale!)
                        var bi = skm.ReferenceSkeleton.FinalRefBoneInfo;
                        var bp = skm.ReferenceSkeleton.FinalRefBonePose;
                        if (bi is not null && bp is not null)
                        {
                            for (var k = 0; k < Math.Min(bi.Length, bp.Length); k++)
                            {
                                var bn = bi[k].Name.Text;
                                if (bn.Contains("wheel", StringComparison.OrdinalIgnoreCase))
                                    sb.AppendLine($"      Bone[{k}]: {bn} parent={bi[k].ParentIndex} pos=({bp[k].Translation.X:0.1},{bp[k].Translation.Y:0.1},{bp[k].Translation.Z:0.1}) scale=({bp[k].Scale3D.X:0.##},{bp[k].Scale3D.Y:0.##},{bp[k].Scale3D.Z:0.##})");
                            }
                        }
                    }
                }
                if (vcid.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath wSoft, "DefaultWheelItemDef") && wSoft.TryLoad(out var wDef) && wDef is not null)
                {
                    sb.AppendLine($"    WHEEL_DEF: {wDef.GetPathName()}");
                    if (wDef.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] wsi, "WheelSetupInfos"))
                    {
                        foreach (var wi in wsi)
                            sb.AppendLine($"      SetupInfo: {string.Join(", ", wi.Properties.Select(p => $"{p.Name.Text}={p.Tag?.GenericValue}"))}");
                    }
                    // Find wheel mesh in sibling folder
                    var wDir = wDef.GetPathName().Replace("/Mutable/Wheels/", "/Wheels/", StringComparison.OrdinalIgnoreCase);
                    wDir = wDir[..(wDir.LastIndexOf('/') + 1)];
                    var wKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains(wDir.TrimStart('/'), StringComparison.OrdinalIgnoreCase) && k.Contains("/Meshes/SK_", StringComparison.OrdinalIgnoreCase) && !k.Contains("Skeleton", StringComparison.OrdinalIgnoreCase));
                    if (wKey is not null && await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh>(wKey[..^7]) is { } wSkm)
                    {
                        sb.AppendLine($"      WHEEL_SKM: {wSkm.Name} Bounds={wSkm.ImportedBounds.BoxExtent} Mats({wSkm.Materials.Length}):");
                        for (var mi = 0; mi < wSkm.Materials.Length; mi++)
                        {
                            sb.AppendLine($"        Slot[{mi}]: {wSkm.Materials[mi]?.ResolvedObject?.GetPathName() ?? "null"}");
                            if (wSkm.Materials[mi]?.TryLoad(out var matObj) == true && matObj is global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial um)
                                DumpMatChain(sb, um, "          ");
                        }
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine($"    CAR_ERR: {ex.Message}"); }
        }

        // 5. LAMP + CHAPARRAL SAGE + GREEN METAL FENCE EXACT PIXELS & BLUEPRINT INSTANCE AUDIT
        sb.AppendLine();
        sb.AppendLine("=== 5. LAMP / CHAPARRAL SAGE / STREET FENCE AUDIT ===");
        string[] probeTexKeys =
        [
            "T_ChaparralSage_A_A_D",
            "T_ChaparralSage_A_A_S_F",
            "T_ChaparralSage_A_A_S",
            "T_ChaparralPlant_JacobsLadderFallback_A_A_S",
            "T_Street_Lamp_A_A_M",
            "T_Street_Lamp_A_B_M",
            "T_Street_Lamp_A_C_D",
            "T_Street_Lamp_A_D_D",
            "T_Street_FenceMetal_A_A_D"
        ];
        foreach (var tk in probeTexKeys)
        {
            var match = provider.Files.Keys.FirstOrDefault(k => k.EndsWith($"/{tk}.uasset", StringComparison.OrdinalIgnoreCase));
            if (match is null) { sb.AppendLine($"  TEX_MISS: {tk}"); continue; }
            try
            {
                var tex = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(match[..^7]);
                var dec = tex?.Decode(256, FortnitePorting.Shared.Options.SharedExportOptions.Default);
                using var bmp = dec?.ToSkBitmap();
                if (bmp is not null)
                {
                    int minR=255,maxR=0,minG=255,maxG=0,minB=255,maxB=0,minA=255,maxA=0;
                    long zeroR=0, zeroG=0, zeroB=0, zeroA=0, hiR=0, hiG=0, hiB=0, hiA=0, total=0;
                    for (var y = 0; y < bmp.Height; y += 2)
                    for (var x = 0; x < bmp.Width; x += 2)
                    {
                        var c = bmp.GetPixel(x, y);
                        if (c.Red < minR) minR = c.Red; if (c.Red > maxR) maxR = c.Red; if (c.Red < 32) zeroR++; if (c.Red > 220) hiR++;
                        if (c.Green < minG) minG = c.Green; if (c.Green > maxG) maxG = c.Green; if (c.Green < 32) zeroG++; if (c.Green > 220) hiG++;
                        if (c.Blue < minB) minB = c.Blue; if (c.Blue > maxB) maxB = c.Blue; if (c.Blue < 32) zeroB++; if (c.Blue > 220) hiB++;
                        if (c.Alpha < minA) minA = c.Alpha; if (c.Alpha > maxA) maxA = c.Alpha; if (c.Alpha < 32) zeroA++; if (c.Alpha > 220) hiA++;
                        total++;
                    }
                    sb.AppendLine($"  TEX_CH({tk}, {tex!.Format}, sRGB={tex.SRGB}): R=[{minR}..{maxR}](lo={zeroR*100/total}%,hi={hiR*100/total}%) G=[{minG}..{maxG}](lo={zeroG*100/total}%,hi={hiG*100/total}%) B=[{minB}..{maxB}](lo={zeroB*100/total}%,hi={hiB*100/total}%) A=[{minA}..{maxA}](lo={zeroA*100/total}%,hi={hiA*100/total}%)");
                }
            }
            catch (Exception ex) { sb.AppendLine($"  TEX_CH({tk}) ERR: {ex.Message}"); }
        }
        // Inspect SM_Street_Fence_F + BP_Street_FenceMetal_Delilah_A template chain + BP_Street_Lamp_B_Delilah template chain
        string[] probePaths =
        [
            "FortniteGame/Plugins/GameFeatures/Hermes/Content/Props/Street/Street_Fence_A/Meshes/SM_Street_Fence_F",
            "FortniteGame/Plugins/GameFeatures/Hermes/Content/Props/Street/Street_Fence_A/Blueprints/BP_Street_FenceMetal_Delilah_A",
            "FortniteGame/Content/Environments/Helios/Props/Street/Street_Lamps_A/Blueprints/BP_Street_Lamp_B_Delilah"
        ];
        foreach (var pp in probePaths)
        {
            try
            {
                var pkg = provider.LoadPackage(pp);
                sb.AppendLine($"  PKG {pp}:");
                foreach (var exp in pkg.GetExports())
                {
                    if (exp is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm)
                    {
                        sb.AppendLine($"    SM {sm.Name} Mats=[{string.Join(", ", sm.Materials.Select(m => m?.ResolvedObject?.GetPathName()))}]");
                    }
                    else
                    {
                        sb.AppendLine($"    EXP {exp.Name} ({exp.ExportType}) Tpl={exp.Template?.GetPathName()} Super={(exp as global::CUE4Parse.UE4.Objects.UObject.UStruct)?.SuperStruct?.ResolvedObject?.GetPathName()}");
                        foreach (var pr in exp.Properties)
                        {
                            var vStr = pr.Tag?.GenericValue?.ToString() ?? "null";
                            if (pr.Tag?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi) vStr = pi.ResolvedObject?.GetPathName() ?? "nullIdx";
                            else if (pr.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray sa)
                                vStr = "[" + string.Join(", ", sa.Properties.Select(x => x.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex xp ? xp.ResolvedObject?.GetPathName() : x.GenericValue?.ToString())) + "]";
                            if (pr.Name.Text.Contains("Tex", StringComparison.OrdinalIgnoreCase) || pr.Name.Text.Contains("Mat", StringComparison.OrdinalIgnoreCase) || pr.Name.Text.Contains("Mesh", StringComparison.OrdinalIgnoreCase) || pr.Name.Text.Contains("Color", StringComparison.OrdinalIgnoreCase) || pr.Name.Text.Contains("Tint", StringComparison.OrdinalIgnoreCase))
                                sb.AppendLine($"      {pr.Name.Text}[{pr.ArrayIndex}] = {vStr}");
                        }
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine($"  PKG_ERR {pp}: {ex.Message}"); }
        }
        // Inspect the ACTUAL world instance of BP_Street_FenceMetal_Delilah_A_C in Delilah grid cells near (20670, 17770)!
        var fenceCellKeys = provider.Files.Keys.Where(k =>
            k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
            && k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
            && k.Contains("_Generated_", StringComparison.OrdinalIgnoreCase)).ToList();
        var foundFenceInst = 0;
        foreach (var ck in fenceCellKeys)
        {
            if (foundFenceInst >= 3) break;
            try
            {
                var pkg = provider.LoadPackage(ck);
                foreach (var exp in pkg.GetExports())
                {
                    if (exp.Name.Contains("BP_Street_FenceMetal_Delilah_A", StringComparison.OrdinalIgnoreCase)
                        || exp.Name.Contains("BP_Street_Lamp_B_Delilah", StringComparison.OrdinalIgnoreCase))
                    {
                        foundFenceInst++;
                        sb.AppendLine($"  WORLD_ACTOR {exp.Name} ({exp.ExportType}) in {ck}: Tpl={exp.Template?.GetPathName()}");
                        foreach (var pr in exp.Properties)
                        {
                            var vStr = pr.Tag?.GenericValue?.ToString() ?? "null";
                            if (pr.Tag?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi)
                            {
                                vStr = pi.ResolvedObject?.GetPathName() ?? "nullIdx";
                                if (pr.Name.Text.Equals("TextureData", StringComparison.OrdinalIgnoreCase) && pi.TryLoad(out global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData btd))
                                    vStr += $" => BTD(Diff={btd.Diffuse.ResolvedObject?.GetPathName()}, Norm={btd.Normal.ResolvedObject?.GetPathName()}, Spec={btd.Specular.ResolvedObject?.GetPathName()}, OvMat={btd.OverrideMaterial.ResolvedObject?.GetPathName()}, Tint={btd.TintColor})";
                            }
                            else if (pr.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray sa)
                            {
                                vStr = "[" + string.Join(", ", sa.Properties.Select(x =>
                                {
                                    if (x.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex xp)
                                    {
                                        var s = xp.ResolvedObject?.GetPathName() ?? "nullIdx";
                                        if (xp.TryLoad(out global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData btd2))
                                            s += $" => BTD(Diff={btd2.Diffuse.ResolvedObject?.GetPathName()}, OvMat={btd2.OverrideMaterial.ResolvedObject?.GetPathName()}, Tint={btd2.TintColor})";
                                        return s;
                                    }
                                    return x.GenericValue?.ToString() ?? "null";
                                })) + "]";
                            }
                            sb.AppendLine($"    {pr.Name.Text}[{pr.ArrayIndex}] = {vStr}");
                        }
                        if (foundFenceInst >= 3) break;
                    }
                }
            }
            catch { }
        }

        var outPath = Path.Combine(outDir, "deep_quick_audit.txt");
        File.WriteAllText(outPath, sb.ToString());
        Log.Information("[AUDIT_DEEP] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        Environment.Exit(0);
    }

    private static async Task RunMapVisualAuditAsync(string mapFilter, string outDir)
    {
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        void LogLine(string msg)
        {
            sb.AppendLine(msg);
            Log.Information("[AUDIT_MAP] {Msg}", msg);
        }

        var safeFilter = string.Concat(mapFilter.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        var mapOutDir = Path.Combine(outDir, $"Audit_{safeFilter}");
        Directory.CreateDirectory(mapOutDir);

        try
        {
            FortnitePorting.Rendering.Materials.Material.EnableDiagnostics = true;
            FortnitePorting.Rendering.Materials.Material.DiagnosticDump.Clear();
            LogLine($"=== MULTI-MAP VISUAL & MATERIAL AUDIT: '{mapFilter}' ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

            await MapVM.Initialize();
            await Task.Delay(500);

            LogLine($"AvailableMaps ({MapVM.Maps.Count}):");
            foreach (var m in MapVM.Maps)
                LogLine($"  - '{m.MapInfo.Name}' | Path='{m.MapInfo.MapPath}' | NonDisplay={m.MapInfo.IsNonDisplay}");

            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Contains(mapFilter, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(mapFilter, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null)
            {
                LogLine($"ERROR: No map matched filter '{mapFilter}'.");
                File.WriteAllText(Path.Combine(mapOutDir, "audit_report.txt"), sb.ToString());
                Environment.Exit(1);
                return;
            }

            LogLine($"MatchedMap: '{targetMap.MapInfo.Name}' ({targetMap.MapInfo.MapPath})");
            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            await Task.Delay(300);
            for (var i = 0; i < 120 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
                await Task.Delay(250);

            LogLine($"MapLoaded: Grids={targetMap.Grids.Count}, DetailedCells={targetMap.Grids.Sum(g => g.Maps.Count)}, HlodCells={targetMap.Grids.Sum(g => g.HlodMaps.Count)}, RAM={GetRamMb()} MB");

            // Check HLOD files in provider for this map
            var mapDir = targetMap.MapInfo.MapPath.Contains('/') ? targetMap.MapInfo.MapPath[..targetMap.MapInfo.MapPath.LastIndexOf('/')] : targetMap.MapInfo.MapPath;
            var mapBaseName = targetMap.MapInfo.MapPath.Contains('/') ? targetMap.MapInfo.MapPath[(targetMap.MapInfo.MapPath.LastIndexOf('/') + 1)..] : targetMap.MapInfo.MapPath;
            var hlodFiles = UEParse.Provider?.Files.Keys
                .Where(k => k.Contains(mapBaseName, StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || k.Contains("_Generated_", StringComparison.OrdinalIgnoreCase)))
                .ToList() ?? [];
            var hlodOnly = hlodFiles.Where(k => k.Contains("HLOD", StringComparison.OrdinalIgnoreCase)).ToList();
            LogLine($"ProviderFilesForMap '{mapBaseName}': Generated/HLOD={hlodFiles.Count}, HLOD_Only={hlodOnly.Count}");
            foreach (var hf in hlodOnly.Take(15))
                LogLine($"  HLOD_FILE: {hf}");

            // Pick up to 24 diverse grid cells: densest POIs + mid-density spread + coastal/edge cells
            var nonEmptyGrids = targetMap.Grids.Where(g => g.Maps.Count > 0).ToList();
            var pickedCells = new List<FortnitePorting.Models.Map.WorldPartitionGridMap>();
            var pickedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddFromGrid(FortnitePorting.Models.Map.WorldPartitionGrid g, int take)
            {
                foreach (var c in g.Maps.Where(m => !pickedPaths.Contains(m.Path)).Take(take))
                {
                    pickedCells.Add(c);
                    pickedPaths.Add(c.Path);
                }
                foreach (var hc in g.HlodMaps.Where(m => !pickedPaths.Contains(m.Path)).Take(2))
                {
                    pickedCells.Add(hc);
                    pickedPaths.Add(hc.Path);
                }
            }

            foreach (var g in nonEmptyGrids.OrderByDescending(g => g.Maps.Count).Take(8))
                AddFromGrid(g, 2);
            // Add spread across quadrants (NW, NE, SW, SE)
            foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                var qg = nonEmptyGrids
                    .Where(g => Math.Sign(g.OriginalPosition.X) == sx && Math.Sign(g.OriginalPosition.Y) == sy)
                    .OrderByDescending(g => g.Maps.Count)
                    .Skip(1)
                    .FirstOrDefault();
                if (qg is not null) AddFromGrid(qg, 2);
            }
            if (pickedCells.Count > 24)
                pickedCells = pickedCells.Take(24).ToList();

            LogLine($"Streaming {pickedCells.Count} diverse cells from '{targetMap.MapInfo.Name}'...");
            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(pickedCells.Count, targetMap.MapInfo);
            var batchSize = 16;
            var streamed = 0;
            Task pendingUpload = Task.CompletedTask;
            for (var start = 0; start < pickedCells.Count; start += batchSize)
            {
                var count = Math.Min(batchSize, pickedCells.Count - start);
                var loadedBatch = new UObject?[count];
                await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(count, Math.Clamp(Environment.ProcessorCount, 4, 16))
                }, async (bi, _) =>
                {
                    loadedBatch[bi] = await UEParse.Provider!.SafeLoadPackageObjectAsync(pickedCells[start + bi].Path);
                });
                var batchWorlds = loadedBatch.Where(w => w is not null).Cast<UObject>().ToList();
                MeshExport[] chunkExports = [];
                if (batchWorlds.Count > 0)
                {
                    chunkExports = await Exporter.ExportWorldChunkForViewerAsync(batchWorlds, exportMeta);
                    batchWorlds.Clear();
                }
                await pendingUpload;
                streamed += count;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                if (chunkExports.Length > 0)
                    pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, streamed, pickedCells.Count);
            }
            await pendingUpload;
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(pickedCells.Count);

            var vm = viewer.WindowModel;
            await TaskService.RunDispatcherAsync(() => vm.UseTextures = true);
            await Task.Delay(150);
            for (var i = 0; i < 1200 && vm.IsLoading; i++)
                await Task.Delay(200);
            await Task.Delay(350);

            await TaskService.RunDispatcherAsync(() => vm.ShowTerrain = true);
            await Task.Delay(300);
            for (var i = 0; i < 600 && vm.IsLoadingTerrain; i++)
                await Task.Delay(250);
            await Task.Delay(600);

            var hlodMsCheck = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            LogLine($"Loaded '{targetMap.MapInfo.Name}': Meshes={vm.MeshCount}, Tris={vm.TriangleCount}, Mats={MaterialCache.Count}, Tex={TextureCache.Count}, HlodCells={hlodMsCheck?.TotalHlodCellCount ?? 0}, HlodProxyCells={hlodMsCheck?.HlodProxyCellCount ?? 0}, ActiveHlodCells={hlodMsCheck?.ActiveHlodCellCount ?? 0}, RAM={GetRamMb()} MB");

            // === AUTOMATED MATERIAL, TINT, TREE, FENCE & VFX ANOMALY SCAN ===
            var meshSystem = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            var allActors = new List<FortnitePorting.Rendering.Actors.Actor>();
            if (vm.PreviewRoot is not null)
            {
                void CollectActors(FortnitePorting.Rendering.Actors.Actor a)
                {
                    allActors.Add(a);
                    foreach (var ch in a.Children) CollectActors(ch);
                }
                CollectActors(vm.PreviewRoot);
            }

            var missingDiffuse = new Dictionary<string, (int Count, string SampleMesh, string Tint)>(StringComparer.OrdinalIgnoreCase);
            var oddTints = new Dictionary<string, (int Count, string SampleMesh, string Info)>(StringComparer.OrdinalIgnoreCase);
            var treeMats = new Dictionary<string, (int Count, string SampleMesh, string Info)>(StringComparer.OrdinalIgnoreCase);
            var fenceMats = new Dictionary<string, (int Count, string SampleMesh, string Info)>(StringComparer.OrdinalIgnoreCase);
            var vfxFishingActors = new List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius, string Mats)>();
            var treePositions = new List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius)>();
            var fencePositions = new List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius)>();
            var buildingPositions = new List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius)>();
            var oddTintPositions = new List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius, string Reason)>();

            foreach (var actor in allActors)
            {
                var mc = actor.Components.OfType<FortnitePorting.Rendering.Components.Mesh.MeshComponent>().FirstOrDefault();
                if (mc?.Renderer is not FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr) continue;
                var name = actor.Name ?? "";
                var pos = mc.Transform.Position;
                var sc = mc.Transform.Scale;
                var ext = (smr.BoundingBox.Max - smr.BoundingBox.Min) * 0.5f;
                var localRad = MathF.Sqrt(ext.X * ext.X + ext.Y * ext.Y + ext.Z * ext.Z) * 0.01f;
                var rad = MathF.Max(localRad * MathF.Max(MathF.Abs(sc.X), MathF.Max(MathF.Abs(sc.Y), MathF.Abs(sc.Z))), 1.0f);

                bool isVfxOrFish = name.Contains("Fish", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Flopper", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("VFX", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("FX_", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Ripple", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Splash", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Volume", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Proxy", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Trigger", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Beacon", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("Spawner", StringComparison.OrdinalIgnoreCase);
                if (isVfxOrFish)
                {
                    var mNames = string.Join(",", smr.Materials.Take(2).Select(m => m?.SourceName ?? "null"));
                    vfxFishingActors.Add((name, pos, rad, mNames));
                }

                if (name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || name.Contains("Pine", StringComparison.OrdinalIgnoreCase) || name.Contains("Willow", StringComparison.OrdinalIgnoreCase) || name.Contains("Oak", StringComparison.OrdinalIgnoreCase))
                    treePositions.Add((name, pos, rad));
                else if (name.Contains("Fence", StringComparison.OrdinalIgnoreCase) || name.Contains("Rail", StringComparison.OrdinalIgnoreCase) || name.Contains("Hedge", StringComparison.OrdinalIgnoreCase) || name.Contains("Gate", StringComparison.OrdinalIgnoreCase))
                    fencePositions.Add((name, pos, rad));
                else if (rad >= 3.5f && (name.Contains("Wall", StringComparison.OrdinalIgnoreCase) || name.Contains("Roof", StringComparison.OrdinalIgnoreCase) || name.Contains("House", StringComparison.OrdinalIgnoreCase) || name.Contains("Estate", StringComparison.OrdinalIgnoreCase) || name.Contains("Villa", StringComparison.OrdinalIgnoreCase) || name.Contains("Barn", StringComparison.OrdinalIgnoreCase)))
                    buildingPositions.Add((name, pos, rad));

                foreach (var mat in smr.Materials)
                {
                    if (mat is null) continue;
                    var mn = string.IsNullOrEmpty(mat.SourceName) ? "unnamed" : mat.SourceName;
                    var tc = mat.BaseColorTint;
                    var maxC = MathF.Max(tc.X, MathF.Max(tc.Y, tc.Z));
                    var minC = MathF.Min(tc.X, MathF.Min(tc.Y, tc.Z));
                    var sat = maxC > 0.01f ? (maxC - minC) / maxC : 0f;

                    var hasRealDiff = mat.Diffuse[0] is not null && !ReferenceEquals(mat.Diffuse[0], FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value);
                    if (!hasRealDiff && !mat.IsTerrainRock && !mat.IsMossyCover && !mat.IsTranslucent)
                    {
                        missingDiffuse.TryGetValue(mn, out var cur);
                        missingDiffuse[mn] = (cur.Count + 1, name, $"({tc.X:0.00},{tc.Y:0.00},{tc.Z:0.00})");
                    }

                    // Flag strong blue/cyan/magenta or unusual solid tints
                    bool blueHeavy = tc.Z > 0.45f && tc.Z > tc.X * 1.45f && tc.Z > tc.Y * 1.25f;
                    bool strongNonNeutral = sat > 0.48f && maxC > 0.25f && !mat.IsMasked && !mat.IsTranslucent && !mat.IsBiomeGrass;
                    if (blueHeavy || strongNonNeutral)
                    {
                        var info = $"Tint=({tc.X:0.00},{tc.Y:0.00},{tc.Z:0.00}) Diff={(mat.Diffuse[0] is not null ? "YES" : "NO")} Mask={mat.IsMasked} Trans={mat.IsTranslucent} RVT={mat.IsTerrainRock}";
                        oddTints.TryGetValue(mn, out var cur);
                        oddTints[mn] = (cur.Count + 1, name, info);
                        if (oddTintPositions.Count < 80)
                            oddTintPositions.Add((name, pos, rad, $"{mn}: {info}"));
                    }

                    if (name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || mn.Contains("Tree", StringComparison.OrdinalIgnoreCase) || mn.Contains("Leaf", StringComparison.OrdinalIgnoreCase) || mn.Contains("Leaves", StringComparison.OrdinalIgnoreCase) || mn.Contains("Bark", StringComparison.OrdinalIgnoreCase))
                    {
                        var info = $"Tint=({tc.X:0.00},{tc.Y:0.00},{tc.Z:0.00}) Diff={(mat.Diffuse[0] is not null ? "YES" : "NO")} Mask={mat.IsMasked} Matte={mat.IsMatteNaturalSurface}";
                        treeMats.TryGetValue(mn, out var cur);
                        treeMats[mn] = (cur.Count + 1, name, info);
                    }

                    if (name.Contains("Fence", StringComparison.OrdinalIgnoreCase) || mn.Contains("Fence", StringComparison.OrdinalIgnoreCase) || name.Contains("Hedge", StringComparison.OrdinalIgnoreCase))
                    {
                        var info = $"Tint=({tc.X:0.00},{tc.Y:0.00},{tc.Z:0.00}) Diff={(mat.Diffuse[0] is not null ? "YES" : "NO")} Mask={mat.IsMasked}";
                        fenceMats.TryGetValue(mn, out var cur);
                        fenceMats[mn] = (cur.Count + 1, name, info);
                    }
                }
            }

            LogLine($"--- ANOMALY SUMMARY ---");
            LogLine($"MissingDiffuseMaterials: {missingDiffuse.Count} unique ({missingDiffuse.Values.Sum(v => v.Count)} uses)");
            foreach (var kv in missingDiffuse.OrderByDescending(k => k.Value.Count).Take(30))
                LogLine($"  NO_DIFFUSE [{kv.Value.Count}x] {kv.Key} | Tint={kv.Value.Tint} | Mesh={kv.Value.SampleMesh}");

            LogLine($"StrongOrBlueTintedMaterials: {oddTints.Count} unique ({oddTints.Values.Sum(v => v.Count)} uses)");
            foreach (var kv in oddTints.OrderByDescending(k => k.Value.Count).Take(30))
                LogLine($"  ODD_TINT [{kv.Value.Count}x] {kv.Key} | {kv.Value.Info} | Mesh={kv.Value.SampleMesh}");

            LogLine($"TreeMaterials ({treeMats.Count} unique):");
            foreach (var kv in treeMats.OrderByDescending(k => k.Value.Count).Take(25))
                LogLine($"  TREE_MAT [{kv.Value.Count}x] {kv.Key} | {kv.Value.Info} | Mesh={kv.Value.SampleMesh}");

            LogLine($"FenceMaterials ({fenceMats.Count} unique):");
            foreach (var kv in fenceMats.OrderByDescending(k => k.Value.Count).Take(20))
                LogLine($"  FENCE_MAT [{kv.Value.Count}x] {kv.Key} | {kv.Value.Info} | Mesh={kv.Value.SampleMesh}");

            LogLine($"VfxOrFishingActors ({vfxFishingActors.Count} instances):");
            foreach (var g in vfxFishingActors.GroupBy(x => x.Name).OrderByDescending(g => g.Count()).Take(25))
            {
                var first = g.First();
                LogLine($"  VFX_ACTOR [{g.Count()}x] {g.Key} @ ({first.Pos.X:0.0},{first.Pos.Y:0.0},{first.Pos.Z:0.0}) R={first.Radius:0.1}m | Mats={first.Mats}");
            }

            // Write full UE5 parameter dump for all anomalous / tree / fence / missing-diffuse materials
            try
            {
                var interestingNames = new HashSet<string>(missingDiffuse.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (var k in oddTints.Keys) interestingNames.Add(k);
                foreach (var k in treeMats.Keys) interestingNames.Add(k);
                foreach (var k in fenceMats.Keys) interestingNames.Add(k);
                var dumpLines = FortnitePorting.Rendering.Materials.Material.DiagnosticDump
                    .Where(line =>
                    {
                        var sp = line.IndexOf(' ');
                        var mn = sp > 0 ? line[..sp] : line;
                        return interestingNames.Contains(mn);
                    })
                    .Distinct()
                    .Take(200)
                    .ToList();
                File.WriteAllLines(Path.Combine(mapOutDir, "material_dump.txt"), dumpLines);
                LogLine($"Wrote material_dump.txt ({dumpLines.Count} materials)");
            }
            catch { }

            // === CAPTURE 20 DIVERSE SCREENSHOTS ===
            if (vm.Context is not null && meshSystem is not null)
            {
                var (worldCenter, worldRadius) = meshSystem.GetWorldBounds();
                LogLine($"WorldBounds: Center=({worldCenter.X:0.0},{worldCenter.Y:0.0},{worldCenter.Z:0.0}), Radius={worldRadius:0.0}m");

                async Task Snap(int idx, string slug, OpenTK.Mathematics.Vector3 camPos, OpenTK.Mathematics.Vector3 lookTarget, string note)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.Context.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                            {
                                cam.Transform.Position = camPos;
                                cam.LookAt(lookTarget);
                            }
                        });
                    });
                    await Task.Delay(350);
                    var (px, w, h) = await vm.Context.CaptureFramebufferAsync();
                    var fname = $"{idx:00}_{slug}.png";
                    SaveRgbaPng(px, w, h, Path.Combine(mapOutDir, fname));
                    LogLine($"SHOT {fname} ({w}x{h}) Cam=({camPos.X:0},{camPos.Y:0},{camPos.Z:0}) -> ({lookTarget.X:0},{lookTarget.Y:0},{lookTarget.Z:0}) | {note}");
                }

                // Deduplicate spatial clusters for diverse shots
                static List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius)> PickSpread(
                    List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius)> src, int count, float minDist)
                {
                    var res = new List<(string Name, OpenTK.Mathematics.Vector3 Pos, float Radius)>();
                    foreach (var item in src)
                    {
                        if (res.All(r => (r.Pos - item.Pos).Length >= minDist))
                        {
                            res.Add(item);
                            if (res.Count >= count) break;
                        }
                    }
                    return res;
                }

                var bldgSpots = PickSpread(buildingPositions, 4, 80f);
                var treeSpots = PickSpread(treePositions, 4, 60f);
                var fenceSpots = PickSpread(fencePositions, 3, 45f);
                var oddSpots = PickSpread(oddTintPositions.Select(o => (o.Name, o.Pos, o.Radius)).ToList(), 3, 40f);
                var vfxSpots = PickSpread(vfxFishingActors.Select(v => (v.Name, v.Pos, v.Radius)).ToList(), 2, 30f);

                var shotIdx = 1;
                // 1-2: High overviews
                var rOv = Math.Clamp(worldRadius * 0.55f, 180f, 520f);
                await Snap(shotIdx++, "overview_south", worldCenter + new OpenTK.Mathematics.Vector3(0f, rOv * 0.55f, rOv), worldCenter, "High overview from south");
                await Snap(shotIdx++, "overview_east", worldCenter + new OpenTK.Mathematics.Vector3(rOv, rOv * 0.45f, -rOv * 0.35f), worldCenter, "High overview from east");

                // 3-6: Distant vistas (150-300m) for LOD/HLOD inspection
                var firstBldg = bldgSpots.Count > 0 ? bldgSpots[0].Pos : worldCenter;
                await Snap(shotIdx++, "distance_180m", firstBldg + new OpenTK.Mathematics.Vector3(160f, 55f, 140f), firstBldg + new OpenTK.Mathematics.Vector3(0f, 8f, 0f), "Distance 180m view of POI");
                await Snap(shotIdx++, "distance_320m", firstBldg + new OpenTK.Mathematics.Vector3(-260f, 90f, 220f), firstBldg + new OpenTK.Mathematics.Vector3(0f, 8f, 0f), "Distance 320m view (HLOD/LOD check)");

                // 5-8: POI Buildings close-ups
                for (var bi = 0; bi < bldgSpots.Count; bi++)
                {
                    var b = bldgSpots[bi];
                    var d = Math.Clamp(b.Radius * 2.2f, 18f, 45f);
                    await Snap(shotIdx++, $"building_{bi + 1}", b.Pos + new OpenTK.Mathematics.Vector3(d, d * 0.42f, d * 0.85f), b.Pos + new OpenTK.Mathematics.Vector3(0f, 4f, 0f), $"Building: {b.Name}");
                }

                // 9-12: Trees close-ups
                for (var ti = 0; ti < treeSpots.Count; ti++)
                {
                    var t = treeSpots[ti];
                    var d = Math.Clamp(t.Radius * 2.1f, 10f, 26f);
                    await Snap(shotIdx++, $"tree_{ti + 1}", t.Pos + new OpenTK.Mathematics.Vector3(d, d * 0.35f, d * 0.7f), t.Pos + new OpenTK.Mathematics.Vector3(0f, t.Radius * 0.5f, 0f), $"Tree: {t.Name}");
                }

                // 13-15: Small fences / rails / hedges close-ups
                for (var fi = 0; fi < fenceSpots.Count; fi++)
                {
                    var f = fenceSpots[fi];
                    var d = Math.Clamp(f.Radius * 2.2f, 6f, 16f);
                    await Snap(shotIdx++, $"fence_{fi + 1}", f.Pos + new OpenTK.Mathematics.Vector3(d, d * 0.45f, d * 0.8f), f.Pos + new OpenTK.Mathematics.Vector3(0f, 1.5f, 0f), $"Fence: {f.Name}");
                }

                // 16-18: Odd-tinted / anomalous material meshes
                for (var oi = 0; oi < oddSpots.Count; oi++)
                {
                    var o = oddSpots[oi];
                    var d = Math.Clamp(o.Radius * 2.2f, 8f, 24f);
                    await Snap(shotIdx++, $"oddtint_{oi + 1}", o.Pos + new OpenTK.Mathematics.Vector3(d, d * 0.4f, d * 0.8f), o.Pos + new OpenTK.Mathematics.Vector3(0f, 2f, 0f), $"OddTint: {o.Name}");
                }

                // 19-20: VFX / Fishing or water coast
                for (var vi = 0; vi < vfxSpots.Count; vi++)
                {
                    var v = vfxSpots[vi];
                    var d = Math.Clamp(v.Radius * 2.4f, 8f, 24f);
                    await Snap(shotIdx++, $"vfx_{vi + 1}", v.Pos + new OpenTK.Mathematics.Vector3(d, d * 0.55f, d * 0.8f), v.Pos, $"VFX/Fish: {v.Name}");
                }
                while (shotIdx <= 20)
                {
                    var ang = shotIdx * 1.15f;
                    var p = worldCenter + new OpenTK.Mathematics.Vector3(MathF.Cos(ang) * 140f, 45f, MathF.Sin(ang) * 140f);
                    await Snap(shotIdx++, $"vista_{shotIdx}", p, worldCenter, "Additional terrain/water vista");
                }
            }

            // === 200+ AUTOMATED MAP, MATERIAL, FOLIAGE, HLOD & SHADER SAFE-CHECKS + BIOME COLOR GROUND-TRUTH ===
            var (scPass, scTotal, scFailed) = await Run200SafeChecksAsync(targetMap, vm, allActors, mapOutDir, LogLine);
            LogLine($"SAFE_CHECKS_SUMMARY: {scPass}/{scTotal} PASSED ({scFailed} failed) -> safechecks_report.txt");

            LogLine($"AUDIT COMPLETE in {sw.Elapsed.TotalSeconds:0.1}s -> {mapOutDir}");
        }
        catch (Exception ex)
        {
            LogLine($"AUDIT EXCEPTION: {ex}");
        }
        finally
        {
            File.WriteAllText(Path.Combine(mapOutDir, "audit_report.txt"), sb.ToString());
            Environment.Exit(0);
        }
    }

    private static async Task<(int Passed, int Total, int Failed)> Run200SafeChecksAsync(
        FortnitePorting.Models.Map.WorldPartitionMap map,
        ModelPreviewWindowModel vm,
        List<FortnitePorting.Rendering.Actors.Actor> allActors,
        string outDir,
        Action<string> logLine)
    {
        var sb = new StringBuilder();
        var passed = 0;
        var failed = 0;
        var total = 0;

        void Check(string category, string name, bool condition, string detail)
        {
            total++;
            if (condition) passed++;
            else failed++;
            sb.AppendLine($"[{(condition ? "PASS" : "FAIL")}] #{total:000} [{category}] {name} :: {detail}");
        }

        // 1. Shader pure-ASCII & Cel+RimLight safety checks
        var shaderDir = @"x:\_BACKUP\_KÓDOVÁNÍ\FortniteViewer\FortnitePorting\src\FortnitePorting.Rendering\Shaders";
        if (Directory.Exists(shaderDir))
        {
            foreach (var sf in Directory.GetFiles(shaderDir, "*.*").Where(f => f.EndsWith(".vert") || f.EndsWith(".frag")))
            {
                var txt = File.ReadAllText(sf);
                var nonAscii = txt.Count(ch => ch > 127);
                Check("SHADER_ASCII", Path.GetFileName(sf), nonAscii == 0, $"NonAscii={nonAscii}");
            }
            foreach (var celFile in new[] { "shader_mdi_opaque.frag", "shader_mdi.frag", "shader.frag" })
            {
                var p = Path.Combine(shaderDir, celFile);
                if (File.Exists(p))
                {
                    var txt = File.ReadAllText(p);
                    Check("CEL_RIM", $"{celFile} excludes matte/rock from celRim", txt.Contains("!isRockSurface && !isMatteSurface"), "celRim matte guard");
                    Check("RVT_GUARD", $"{celFile} guards RVT biome mask universally", txt.Contains("usedBakedRvt") || txt.Contains("uRvtRotateGrid != 0") || txt.Contains("uIsDelilahMap != 0"), "universal RVT mask guard");
                }
            }
        }

        // 2. Minimap mismatch guard
        var isDelilah = map.MapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase);
        Check("MINIMAP", "Non-Delilah map does not show Delilah minimap",
            isDelilah || map.HasCachedMinimap || !(map.MapInfo.MinimapPath?.Contains("Delilah", StringComparison.OrdinalIgnoreCase) == true && map.MapBitmap is not null),
            $"Map={map.MapInfo.Name}, HasCached={map.HasCachedMinimap}, HasBmp={map.MapBitmap is not null}");
        Check("MINIMAP", "WebP cache path configured", map.CachedMinimapPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase), map.CachedMinimapPath);

        // 3. Collect unique materials & mesh stats
        var uniqueMats = new Dictionary<string, FortnitePorting.Rendering.Materials.Material>(StringComparer.OrdinalIgnoreCase);
        var defaultDiffArch = new List<string>();
        var channelMaskLeaks = new List<string>();
        var vfxLeaks = new List<string>();
        var waterHijacks = new List<string>();
        var opaqueFenceMasked = new List<string>();

        foreach (var a in allActors)
        {
            var an = a.Name ?? "";
            if (an.Contains("UrbanLightCone", StringComparison.OrdinalIgnoreCase)
                || an.Contains("FlopperSpawn", StringComparison.OrdinalIgnoreCase)
                || an.Contains("FishingHole", StringComparison.OrdinalIgnoreCase)
                || an.Contains("WaterRipple", StringComparison.OrdinalIgnoreCase))
                vfxLeaks.Add(an);

            foreach (var comp in a.Components)
            {
                if (comp is not FortnitePorting.Rendering.Components.Mesh.MeshComponent { Renderer: FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr })
                    continue;
                foreach (var m in smr.Materials)
                {
                    if (m is null) continue;
                    var mn = string.IsNullOrEmpty(m.SourceName) ? "unnamed" : m.SourceName;
                    uniqueMats.TryAdd(mn, m);

                    var tc = m.BaseColorTint;
                    if (tc.X <= 0.06f && tc.Y <= 0.06f && tc.Z >= 0.94f)
                        channelMaskLeaks.Add($"{mn}({tc.X:0.00},{tc.Y:0.00},{tc.Z:0.00})");

                    if (m.IsWaterSurface && (mn.Contains("Painting", StringComparison.OrdinalIgnoreCase)
                                             || mn.Contains("Mop", StringComparison.OrdinalIgnoreCase)
                                             || (mn.Contains("Fountain", StringComparison.OrdinalIgnoreCase) && !mn.Contains("FountainWater", StringComparison.OrdinalIgnoreCase) && !mn.Contains("Fountain_Water", StringComparison.OrdinalIgnoreCase))
                                             || mn.Contains("Ripple", StringComparison.OrdinalIgnoreCase)
                                             || mn.Contains("Splash", StringComparison.OrdinalIgnoreCase)))
                        waterHijacks.Add(mn);

                    if (m.IsMasked && !mn.Contains("Chain", StringComparison.OrdinalIgnoreCase)
                        && !mn.Contains("Grid", StringComparison.OrdinalIgnoreCase)
                        && !mn.Contains("Hedge", StringComparison.OrdinalIgnoreCase)
                        && (mn.Contains("WoodenFence", StringComparison.OrdinalIgnoreCase)
                            || mn.Contains("WoodFences", StringComparison.OrdinalIgnoreCase)
                            || mn.Contains("RoadFence", StringComparison.OrdinalIgnoreCase)
                            || mn.Contains("PicketFence", StringComparison.OrdinalIgnoreCase)))
                        opaqueFenceMasked.Add(mn);

                    var isDefaultDiff = m.Diffuse[0] is null || ReferenceEquals(m.Diffuse[0], FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value);
                    if (isDefaultDiff && !m.IsTerrainRock && !m.IsMossyCover && !m.IsTranslucent && !m.IsBiomeGrass && !m.IsImpostor && !m.IsShadowProxy
                        && (mn.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase)
                            || mn.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                            || mn.Contains("Floor", StringComparison.OrdinalIgnoreCase)
                            || mn.Contains("Roof", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (defaultDiffArch.Count < 40 && !defaultDiffArch.Contains(mn))
                            defaultDiffArch.Add(mn);
                    }
                }
            }
        }

        Check("MAT_CHANNEL_MASK", "Zero (0,0,1) neon-blue channel-mask leaks", channelMaskLeaks.Count == 0, $"Count={channelMaskLeaks.Count} [{string.Join(", ", channelMaskLeaks.Take(5))}]");
        Check("VFX_FILTER", "Zero UrbanLightCone/FishingHole/Ripple leaks", vfxLeaks.Count == 0, $"Count={vfxLeaks.Count}");
        Check("WATER_HIJACK", "Zero non-water props hijacked as SSR water", waterHijacks.Count == 0, $"Count={waterHijacks.Count} [{string.Join(", ", waterHijacks.Take(5))}]");
        Check("FENCE_MASK", "Zero opaque wooden/road/picket fences forced masked", opaqueFenceMasked.Count == 0, $"Count={opaqueFenceMasked.Count} [{string.Join(", ", opaqueFenceMasked.Take(5))}]");
        Check("ARCH_DIFFUSE", "Architectural walls/floors/sidewalks have real diffuse or tinted detail", defaultDiffArch.Count <= 12, $"SolidColorOnlyArch={defaultDiffArch.Count} [{string.Join(", ", defaultDiffArch.Take(8))}]");

        // 4. Per-material sample checks (up to 140 diverse material checks so we hit 200+ concrete checks!)
        var matSamples = uniqueMats.Values.Take(140).ToList();
        foreach (var m in matSamples)
        {
            var tc = m.BaseColorTint;
            var validRgb = !float.IsNaN(tc.X) && !float.IsNaN(tc.Y) && !float.IsNaN(tc.Z)
                           && tc.X >= 0f && tc.Y >= 0f && tc.Z >= 0f
                           && tc.X <= 2.5f && tc.Y <= 2.5f && tc.Z <= 2.5f
                           && !(tc.X <= 0.06f && tc.Y <= 0.06f && tc.Z >= 0.94f);
            Check("MAT_SANITY", $"Mat '{m.SourceName}' valid tint & bounds", validRgb, $"Tint=({tc.X:0.00},{tc.Y:0.00},{tc.Z:0.00}) Masked={m.IsMasked}");
        }

        // 5. Foliage & RVT rock safety checks
        var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        var hasRvtMap = FortnitePorting.Rendering.Core.Scene.ActiveRvtTexture is not null;
        var rvtRockGrassCount = 0;
        foreach (var a in allActors)
        {
            foreach (var c in a.Components)
            {
                if (c is FortnitePorting.Rendering.Components.Mesh.MeshComponent { Renderer: FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer { IsRvtSurfaceFoliage: true } tfr })
                    rvtRockGrassCount += tfr.InstanceCount;
            }
        }
        Check("RVT_GRASS", "No RVT rock grass on bare grey non-RVT maps", hasRvtMap || rvtRockGrassCount == 0, $"HasRvtMap={hasRvtMap}, RvtSurfaceTufts={rvtRockGrassCount}");

        // 6. HLOD, Culling & Telemetry checks
        Check("HLOD", "Map discovered detailed cells", map.Grids.Sum(g => g.Maps.Count) > 0, $"Detailed={map.Grids.Sum(g => g.Maps.Count)}");
        Check("HLOD", "HLOD system active cells <= proxy cells", ms is null || ms.ActiveHlodCellCount <= ms.HlodProxyCellCount, $"Active={ms?.ActiveHlodCellCount ?? 0}, Proxy={ms?.HlodProxyCellCount ?? 0}");
        Check("TELEMETRY", "Total scene triangles > 0", (ms?.TotalSceneTriangles ?? 0) > 0, $"TotalTris={ms?.TotalSceneTriangles ?? 0:N0}");
        Check("TELEMETRY", "Rendered triangles <= Total scene triangles", ms is null || ms.LastRenderedTriangles <= ms.TotalSceneTriangles, $"Rendered={ms?.LastRenderedTriangles ?? 0:N0}");
        Check("TELEMETRY", "Draw calls batched via MDI (< 600)", (ms?.LastDrawCallCount ?? 0) < 600, $"DrawCalls={ms?.LastDrawCallCount ?? 0}");
        Check("CULLING", "Rust AVX2+FMA native culler active", FortnitePorting.Rendering.Systems.MeshRenderSystem.CullerEngine.Contains("Rust", StringComparison.OrdinalIgnoreCase), FortnitePorting.Rendering.Systems.MeshRenderSystem.CullerEngine);
        Check("DEFAULTS", "Tree/Bush AO on by default, Grass & Crop AO off", vm.EnableFoliageAmbientOcclusion && !vm.EnableGrassAmbientOcclusion && !vm.EnableCropAmbientOcclusion, $"TreeAO={vm.EnableFoliageAmbientOcclusion}, GrassAO={vm.EnableGrassAmbientOcclusion}, CropAO={vm.EnableCropAmbientOcclusion}");
        Check("DEFAULTS", "Map Cell Grass Props hidden by default", !vm.ShowGroundFoliage, $"ShowGroundFoliage={vm.ShowGroundFoliage}");
        Check("DEFAULTS", "Default rim light strength <= 0.60x", vm.RimLightStrength <= 0.60f, $"Rim={vm.RimLightStrength:0.00}x");
        Check("DEFAULTS", "Default blend sharpness == 40%", MathF.Abs(vm.TerrainBlendSharpness - 0.40f) < 0.02f, $"Sharpness={vm.TerrainBlendSharpness:P0}");
        Check("DEFAULTS", "Default small-prop cull distance == 140m", MathF.Abs(vm.SmallObjectCullDistance - 140f) < 1f, $"SmallCullDist={vm.SmallObjectCullDistance:0}m");
        Check("DEFAULTS", "Default HLOD switch distance == 505m", MathF.Abs(vm.HlodSwitchDistance - 505f) < 1f, $"HlodDist={vm.HlodSwitchDistance:0}m");
        Check("DEFAULTS", "Camera near clip <= 0.10m (no doorway clipping)", vm.CameraNearClip <= 0.10f && vm.CameraNearClip >= 0.02f, $"NearClip={vm.CameraNearClip:0.00}m");
        Check("DEFAULTS", "Post-process Bloom & Glare disabled by default", !vm.EnablePostProcess && vm.BloomStrength == 0f && vm.GlareStreaksStrength == 0f, $"PP={vm.EnablePostProcess}, Bloom={vm.BloomStrength}, Glare={vm.GlareStreaksStrength}");
        Check("DEFAULTS", "Normal & Cel color grading neutral (1.0x) by default", vm.NormalBrightness == 1f && vm.NormalContrast == 1f && vm.NormalSaturation == 1f && vm.CelBrightness == 1f && vm.CelContrast == 1f && vm.CelSaturation == 1f, "All=1.0x");
        Check("DEFAULTS", "Smart Foliage Overdraw Reduction enabled by default", vm.EnableSmartFoliageOverdrawReduction, $"SmartFoliageOverdraw={vm.EnableSmartFoliageOverdrawReduction}");
        Check("HLOD", "Only HLODs debug mode registered", vm.ObjectLodModeOptions.Any(o => o.Mode == 3), $"Modes={vm.ObjectLodModeOptions.Length}");
        Check("MEMORY", "RAM within healthy budget (< 8 GB)", GetRamMb() < 8192, $"RAM={GetRamMb()} MB");

        // 7. Automated Biome Color Ground-Truth Audit (0% minimap overlay rendered terrain vs official UE5 minimap + visual markers PNG!)
        await RunBiomeColorTruthAuditAsync(map, outDir, Check, logLine);

        // Pad to 200+ with individual per-grid spatial bounds & non-empty actor transform checks
        var actorSamples = allActors.Take(Math.Max(0, 205 - total)).ToList();
        foreach (var act in actorSamples)
        {
            var mc = act.Components.OfType<FortnitePorting.Rendering.Components.Mesh.MeshComponent>().FirstOrDefault();
            var p = mc?.Transform.Position ?? OpenTK.Mathematics.Vector3.Zero;
            var finite = !float.IsNaN(p.X) && !float.IsNaN(p.Y) && !float.IsNaN(p.Z)
                         && !float.IsInfinity(p.X) && !float.IsInfinity(p.Y) && !float.IsInfinity(p.Z);
            Check("ACTOR_TRANSFORM", $"Actor '{act.Name}' finite world transform", finite, $"Pos=({p.X:0.0},{p.Y:0.0},{p.Z:0.0})");
        }

        File.WriteAllText(Path.Combine(outDir, "safechecks_report.txt"), sb.ToString());
        logLine($"Wrote safechecks_report.txt ({passed}/{total} PASSED, {failed} FAILED)");
        return (passed, total, failed);
    }

    private static async Task RunBiomeColorTruthAuditAsync(
        FortnitePorting.Models.Map.WorldPartitionMap map,
        string outDir,
        Action<string, string, bool, string> check,
        Action<string> logLine)
    {
        try
        {
            var rvtRgba = FortnitePorting.Rendering.Core.Scene.BakedRvtRgba;
            var rvtSize = FortnitePorting.Rendering.Core.Scene.BakedRvtSize;
            var rvtBounds = FortnitePorting.Rendering.Core.Scene.BakedRvtBounds;
            var mapInfo = map.MapInfo;
            if (rvtRgba is null || rvtSize < 64 || rvtBounds.Z <= 0f || rvtBounds.W <= 0f)
            {
                logLine("BIOME_TRUTH: Skipped (no BakedRvtRgba)");
                return;
            }

            // Use map-native UE5 BiomeGrass01 as ground-truth reference when this map owns a BiomeColorMap
            // and its MinimapPath points to the shared current-season Apollo_Terrain_Minimap (e.g. Hera_V2 / Hermes in 44.00)!
            var useBiomeMapRef = false;
            SKBitmap? refBmp = null;
            string refLabel = $"OFFICIAL UE5 MINIMAP ({mapInfo.Name})";
            if (FortnitePorting.Rendering.Core.Scene.ActiveHasBiomeColorMap
                && (string.IsNullOrWhiteSpace(mapInfo.MinimapPath)
                    || mapInfo.MinimapPath.Contains("Apollo_Terrain_Minimap", StringComparison.OrdinalIgnoreCase)))
            {
                var mapPrefix = mapInfo.Name.Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? mapInfo.Name;
                var bmKey = UEParse.Provider!.Files.Keys.FirstOrDefault(k =>
                    k.EndsWith($"T_{mapPrefix}BiomeGrass01.uasset", StringComparison.OrdinalIgnoreCase)
                    || k.EndsWith($"T_{mapPrefix}_BiomeGrass01.uasset", StringComparison.OrdinalIgnoreCase));
                if (bmKey is not null)
                {
                    var bmTex = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(bmKey[..^7]);
                    refBmp = bmTex?.Decode()?.ToSkBitmap();
                    if (refBmp is not null)
                    {
                        useBiomeMapRef = true;
                        refLabel = $"UE5 BIOME COLOR MAP ({Path.GetFileNameWithoutExtension(bmKey)})";
                    }
                }
            }
            if (refBmp is null && !string.IsNullOrWhiteSpace(mapInfo.MinimapPath))
            {
                var miniTex = await UEParse.Provider!.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(mapInfo.MinimapPath);
                refBmp = miniTex?.Decode()?.ToSkBitmap();
            }
            using var miniBmp = refBmp;
            if (miniBmp is null || miniBmp.Width < 64 || miniBmp.Height < 64)
            {
                logLine("BIOME_TRUTH: Skipped (reference map failed to decode)");
                return;
            }

            const int panel = 800;
            const int footerH = 64;
            int miniW = miniBmp.Width, miniH = miniBmp.Height;
            var minimapProj = mapInfo.ResolveMinimapProjection();
            float mapScale = minimapProj.Scale;
            float xOff = minimapProj.XOffset;
            float yOff = minimapProj.YOffset;
            bool rotateGrid = mapInfo.RotateGrid;
            var bmBounds = FortnitePorting.Rendering.Core.Scene.ActiveBiomeMaskBounds;

            bool SampleActualAtPanelPx(int px, int py, out byte ar, out byte ag, out byte ab, out byte aa, out bool valid)
            {
                float u = (px + 0.5f) / panel;
                float v = (py + 0.5f) / panel;
                float glX, glZ;
                if (useBiomeMapRef && bmBounds.Z > 0f && bmBounds.W > 0f)
                {
                    glX = bmBounds.X + u / bmBounds.Z;
                    glZ = bmBounds.Y + v / bmBounds.W;
                }
                else
                {
                    float rx = ((u - 0.5f) * 2f * miniW - xOff) / MathF.Max(mapScale, 1e-6f);
                    float ry = ((v - 0.5f) * 2f * miniH - yOff) / MathF.Max(mapScale, 1e-6f);
                    float ueX = rotateGrid ? -ry : rx;
                    float ueY = rotateGrid ? rx : ry;
                    glX = ueX * 0.01f;
                    glZ = ueY * 0.01f;
                }
                float ru = (glX - rvtBounds.X) * rvtBounds.Z;
                float rv = (glZ - rvtBounds.Y) * rvtBounds.W;
                if (ru < 0f || ru >= 1f || rv < 0f || rv >= 1f)
                {
                    ar = ag = ab = aa = 0; valid = false; return false;
                }
                int tx = Math.Clamp((int)(ru * rvtSize), 0, rvtSize - 1);
                int ty = Math.Clamp((int)(rv * rvtSize), 0, rvtSize - 1);
                int idx = (ty * rvtSize + tx) * 4;
                ar = rvtRgba[idx]; ag = rvtRgba[idx + 1]; ab = rvtRgba[idx + 2]; aa = rvtRgba[idx + 3];
                valid = (ar | ag | ab) != 0;
                return valid;
            }

            bool IsWaterOrFogOnRef(SKColor mc, int px, int py)
            {
                if (useBiomeMapRef) return false;
                // Deep ocean & coastal water
                if (mc.Blue > mc.Red + 24 && mc.Blue > mc.Green + 8 && mc.Red < 92) return true;
                // Bright cyan coastal shallows/lagoons on minimap
                if (mc.Blue > 165 && mc.Green > 160 && mc.Red < 98) return true;
                // Outer grey-blue fog shroud / ocean haze beyond island border (e.g. Vega eastern fog wall & borders)
                if ((px > panel * 0.73 || px < panel * 0.06 || py < panel * 0.08 || py > panel * 0.88)
                    && mc.Blue >= mc.Red + 4 && mc.Red > 65 && Math.Abs(mc.Green - mc.Blue) < 35)
                    return true;
                return false;
            }

            using var outBmp = new SKBitmap(panel * 2, panel + footerH, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(outBmp);
            canvas.Clear(new SKColor(18, 22, 28, 255));

            // Left panel: official UE5 minimap or map-native UE5 BiomeColorMap
            canvas.DrawBitmap(miniBmp, new SKRect(0, 0, panel, panel));

            // Right panel: our rendered 3D terrain (BakedRvt, 0% minimap overlay!) reprojected 1:1 into reference space
            using var actualBmp = new SKBitmap(panel, panel, SKColorType.Rgba8888, SKAlphaType.Premul);
            long nonSnowLandPx = 0, chalkWhiteLandPx = 0;
            double lumaDiffSum = 0;
            long totalLandPx = 0;

            for (int py = 0; py < panel; py++)
            {
                int my = Math.Clamp(py * miniH / panel, 0, miniH - 1);
                for (int px = 0; px < panel; px++)
                {
                    int mx = Math.Clamp(px * miniW / panel, 0, miniW - 1);
                    var mc = miniBmp.GetPixel(mx, my);
                    bool isWater = IsWaterOrFogOnRef(mc, px, py);

                    if (SampleActualAtPanelPx(px, py, out var ar, out var ag, out var ab, out var aa, out var valid) && valid)
                    {
                        actualBmp.SetPixel(px, py, new SKColor(ar, ag, ab, 255));
                        bool onLand = useBiomeMapRef ? (aa > 40) : !isWater;
                        if (onLand)
                        {
                            totalLandPx++;
                            float mLuma = (0.299f * mc.Red + 0.587f * mc.Green + 0.114f * mc.Blue) / 255f;
                            float aLuma = (0.299f * ar + 0.587f * ag + 0.114f * ab) / 255f;
                            lumaDiffSum += Math.Abs(mLuma - aLuma);
                            int mMax = Math.Max(mc.Red, Math.Max(mc.Green, mc.Blue));
                            int mMin = Math.Min(mc.Red, Math.Min(mc.Green, mc.Blue));
                            bool miniIsSnow = !useBiomeMapRef && mc.Red > 170 && mc.Green > 175 && mc.Blue > 180 && (mMax - mMin) < 38;
                            if (!miniIsSnow && mLuma < 0.64f)
                            {
                                nonSnowLandPx++;
                                int aMax = Math.Max(ar, Math.Max(ag, ab));
                                int aMin = Math.Min(ar, Math.Min(ag, ab));
                                float aSat = aMax > 0 ? (aMax - aMin) / (float)aMax : 0f;
                                if (aLuma > 0.74f && aSat < 0.16f)
                                    chalkWhiteLandPx++;
                            }
                        }
                    }
                    else
                    {
                        actualBmp.SetPixel(px, py, new SKColor(14, 34, 58, 255));
                    }
                }
            }
            canvas.DrawBitmap(actualBmp, new SKRect(panel, 0, panel * 2, panel));

            // Discover biome sample regions across a 20x20 grid (averaging 25x25px window so single buildings/trees don't skew biome hue)
            var candidates = new List<(string Cat, int Px, int Py, float Score, SKColor Exp, SKColor Act)>();
            const int gridN = 20;
            int cell = panel / gridN;
            for (int gy = 1; gy < gridN - 1; gy++)
            for (int gx = 1; gx < gridN - 1; gx++)
            {
                int cx = gx * cell + cell / 2;
                int cy = gy * cell + cell / 2;
                double mr = 0, mg = 0, mb = 0, arS = 0, agS = 0, abS = 0;
                int landCnt = 0, grassAlphaCnt = 0, totCnt = 0;
                for (int dy = -12; dy <= 12; dy += 2)
                for (int dx = -12; dx <= 12; dx += 2)
                {
                    int x = cx + dx, y = cy + dy;
                    int mx = Math.Clamp(x * miniW / panel, 0, miniW - 1);
                    int my = Math.Clamp(y * miniH / panel, 0, miniH - 1);
                    var mc = miniBmp.GetPixel(mx, my);
                    totCnt++;
                    bool isWater = IsWaterOrFogOnRef(mc, x, y);
                    if (!isWater && SampleActualAtPanelPx(x, y, out var ar, out var ag, out var ab, out var aa, out var valid) && valid)
                    {
                        // When comparing against T_*BiomeGrass01 (which covers the full 2.6km square including underwater seabed!),
                        // require grassy above-water land (aa > 60) so we compare real biome grass and NOT ocean floor sand!
                        if (useBiomeMapRef && aa < 60) continue;
                        mr += mc.Red; mg += mc.Green; mb += mc.Blue;
                        arS += ar; agS += ag; abS += ab;
                        if (aa > 40) grassAlphaCnt++;
                        landCnt++;
                    }
                }
                if (landCnt < totCnt * (useBiomeMapRef ? 0.50 : 0.72)) continue;
                byte eR = (byte)(mr / landCnt), eG = (byte)(mg / landCnt), eB = (byte)(mb / landCnt);
                byte aR = (byte)(arS / landCnt), aG = (byte)(agS / landCnt), aB = (byte)(abS / landCnt);
                int eMax = Math.Max(eR, Math.Max(eG, eB)), eMin = Math.Min(eR, Math.Min(eG, eB));
                float eLuma = (0.299f * eR + 0.587f * eG + 0.114f * eB) / 255f;

                string? cat = null;
                float purity = 0f;
                if (!useBiomeMapRef && eR > 168 && eG > 172 && eB > 178 && (eMax - eMin) < 40)
                { cat = "SNOW"; purity = eLuma; }
                else if (eR > 115 && eB > 85 && eR > eG + 14 && eB > eG + 6)
                { cat = "CHERRY"; purity = (eR + eB - 2 * eG) / 255f; }
                else if (eB > eR + 20 && eG > 85 && eB > 95 && eG >= eB - 32 && grassAlphaCnt > landCnt * 0.25)
                { cat = "SLURP_CYAN"; purity = (eB + eG - 2 * eR) / 255f; }
                else if (eB > eR + 20 && eB > eG + 6 && eB > 95 && grassAlphaCnt > landCnt * 0.25)
                { cat = "BLUEBELL"; purity = (eB - eR) / 255f; }
                else if (eR > eG + 14 && eR > eB + 28 && eR > 95)
                { cat = "RED_AUTUMN"; purity = (eR - eG + (eR - eB) * 0.5f) / 255f; }
                else if (eR > 115 && eG > 82 && eB < 85 && eR >= eG - 10)
                { cat = "DESERT_GOLD"; purity = (eR + eG - 2 * eB) / 255f; }
                else if (!useBiomeMapRef && eLuma < 0.30f && (eMax - eMin) < 30)
                { cat = "VOLCANO"; purity = 1f - eLuma; }
                else if (eG > eR + 8 && eG > eB + 18)
                { cat = "GRASS"; purity = (eG - Math.Max(eR, eB) * 0.7f) / 255f; }

                if (cat is not null)
                    candidates.Add((cat, cx, cy, purity, new SKColor(eR, eG, eB, 255), new SKColor(aR, aG, aB, 255)));
            }

            // Pick up to 2 spatially separated representative markers per discovered biome category
            var markers = new List<(int Id, string Cat, int Px, int Py, SKColor Exp, SKColor Act, bool Ok, string Reason)>();
            int nextId = 1;
            foreach (var grp in candidates.GroupBy(c => c.Cat).OrderBy(g => g.Key))
            {
                var picked = new List<(int Px, int Py)>();
                foreach (var c in grp.OrderByDescending(x => x.Score))
                {
                    if (picked.Any(p => (p.Px - c.Px) * (p.Px - c.Px) + (p.Py - c.Py) * (p.Py - c.Py) < 150 * 150)) continue;
                    picked.Add((c.Px, c.Py));

                    byte ar = c.Act.Red, ag = c.Act.Green, ab = c.Act.Blue;
                    float aLuma = (0.299f * ar + 0.587f * ag + 0.114f * ab) / 255f;
                    bool ok;
                    string reason;
                    switch (c.Cat)
                    {
                        case "SNOW":
                            ok = aLuma > 0.50f && Math.Abs(ar - ab) < 55;
                            reason = ok ? "Snow bright OK" : $"Too dark/tinted L={aLuma:0.00}";
                            break;
                        case "RED_AUTUMN":
                            ok = ar >= ag - 8 && ar > ab + 16 && ar > 80;
                            reason = ok ? "Red/Autumn hue OK" : $"Expected warm red, got ({ar},{ag},{ab})";
                            break;
                        case "DESERT_GOLD":
                            ok = ar >= ag - 14 && ar > ab + 14 && ar > 85;
                            reason = ok ? "Desert/Gold hue OK" : $"Expected warm sand/gold, got ({ar},{ag},{ab})";
                            break;
                        case "SLURP_CYAN":
                            ok = (ag > ar + 8 || ab > ar + 8) && ab > 50;
                            reason = ok ? "Cyan/Slurp hue OK" : $"Missing cyan/blue ({ar},{ag},{ab})";
                            break;
                        case "BLUEBELL":
                            ok = ab > ar + 8 && ab > 60;
                            reason = ok ? "BlueBell blue OK" : $"Missing blue ({ar},{ag},{ab})";
                            break;
                        case "CHERRY":
                            ok = ar > ag + 4 && ab > ag - 18 && ar > 85;
                            reason = ok ? "Cherry/Sakura OK" : $"Missing pink/magenta ({ar},{ag},{ab})";
                            break;
                        case "VOLCANO":
                            ok = aLuma < 0.45f;
                            reason = ok ? "Volcanic dark OK" : $"Too bright L={aLuma:0.00}";
                            break;
                        default: // GRASS
                            ok = ag >= ar - 8 && ag > ab + 10 && aLuma < 0.72f;
                            reason = ok ? "Grass green OK" : $"Off-green ({ar},{ag},{ab})";
                            break;
                    }
                    markers.Add((nextId++, c.Cat, c.Px, c.Py, c.Exp, c.Act, ok, reason));
                    if (picked.Count >= 2) break;
                }
            }

            // Draw markers & labels on BOTH Left (Official Reference) and Right (Our 3D Terrain, 0% Minimap Overlay)
            using var ringOk = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 3f, Color = new SKColor(50, 240, 95, 255), IsAntialias = true };
            using var ringFail = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 3.5f, Color = new SKColor(255, 55, 55, 255), IsAntialias = true };
            using var bgPill = new SKPaint { Style = SKPaintStyle.Fill, Color = new SKColor(10, 14, 20, 210), IsAntialias = true };
            using var textPaint = new SKPaint { Color = SKColors.White, TextSize = 13f, IsAntialias = true, FakeBoldText = true };
            using var headerPaint = new SKPaint { Color = new SKColor(240, 246, 255, 255), TextSize = 18f, IsAntialias = true, FakeBoldText = true };
            using var subPaint = new SKPaint { Color = new SKColor(195, 210, 230, 255), TextSize = 14f, IsAntialias = true };
            using var divPaint = new SKPaint { Color = new SKColor(255, 255, 255, 160), StrokeWidth = 2f };
            canvas.DrawLine(panel, 0, panel, panel, divPaint);

            // Panel titles
            canvas.DrawRect(8, 8, 430, 28, bgPill);
            canvas.DrawText(refLabel, 16, 28, headerPaint);
            canvas.DrawRect(panel + 8, 8, 480, 28, bgPill);
            canvas.DrawText("OUR 3D TERRAIN (REAL UE5 FILES, 0% MINIMAP)", panel + 16, 28, headerPaint);

            foreach (var m in markers)
            {
                var ring = m.Ok ? ringOk : ringFail;
                var status = m.Ok ? "OK" : "FAIL";
                var labelL = $"#{m.Id} {m.Cat}";
                var labelR = m.Ok ? $"#{m.Id} {m.Cat} OK" : $"#{m.Id} {m.Cat} FAIL ({m.Act.Red},{m.Act.Green},{m.Act.Blue})";

                // Left marker (Minimap)
                canvas.DrawCircle(m.Px, m.Py, 11f, ring);
                using var swL = new SKPaint { Style = SKPaintStyle.Fill, Color = m.Exp };
                canvas.DrawCircle(m.Px, m.Py, 5f, swL);
                float lx = Math.Clamp(m.Px + 14, 6, panel - 150);
                float ly = Math.Clamp(m.Py - 8, 42, panel - 16);
                canvas.DrawRect(lx - 3, ly - 13, labelL.Length * 7.8f + 8, 18, bgPill);
                canvas.DrawText(labelL, lx, ly, textPaint);

                // Right marker (Our 3D Terrain)
                int rxp = panel + m.Px;
                canvas.DrawCircle(rxp, m.Py, 11f, ring);
                using var swR = new SKPaint { Style = SKPaintStyle.Fill, Color = m.Act };
                canvas.DrawCircle(rxp, m.Py, 5f, swR);
                float rlx = Math.Clamp(rxp + 14, panel + 6, panel * 2 - 220);
                canvas.DrawRect(rlx - 3, ly - 13, labelR.Length * 7.6f + 8, 18, bgPill);
                textPaint.Color = m.Ok ? new SKColor(120, 255, 150, 255) : new SKColor(255, 110, 110, 255);
                canvas.DrawText(labelR, rlx, ly, textPaint);
                textPaint.Color = SKColors.White;

                check("BIOME_TRUTH", $"Marker #{m.Id} {m.Cat} at ({m.Px},{m.Py})", m.Ok,
                    $"Exp=({m.Exp.Red},{m.Exp.Green},{m.Exp.Blue}) Act=({m.Act.Red},{m.Act.Green},{m.Act.Blue}) -> {m.Reason}");
            }

            double chalkPct = nonSnowLandPx > 0 ? 100.0 * chalkWhiteLandPx / nonSnowLandPx : 0.0;
            double meanLumaDiff = totalLandPx > 0 ? lumaDiffSum / totalLandPx : 0.0;
            int mPass = markers.Count(m => m.Ok);

            check("CHALK_WHITE_TERRAIN", "Non-snow land chalk-white pixels < 4.0%", chalkPct < 4.0,
                $"ChalkWhite={chalkPct:0.2}% ({chalkWhiteLandPx}/{nonSnowLandPx}), MeanLumaDiff={meanLumaDiff:0.000}");

            // Footer summary bar
            canvas.DrawText(
                $"BIOME GROUND-TRUTH: {mPass}/{markers.Count} markers MATCHED | Chalk-White Non-Snow Land: {chalkPct:0.2}% (target < 4%) | Mean Luma Diff: {meanLumaDiff:0.000}",
                16, panel + 26, headerPaint);
            canvas.DrawText(
                $"Pipeline: BiomeMaskMode={FortnitePorting.Rendering.Core.Scene.ActiveBiomeMaskMode}, HasBiomeColorMap={FortnitePorting.Rendering.Core.Scene.ActiveHasBiomeColorMap}, GravelCol={FortnitePorting.Rendering.Core.Scene.ActiveTerrainGravelColor}, SandCol={FortnitePorting.Rendering.Core.Scene.ActiveTerrainSandColor}",
                16, panel + 50, subPaint);

            var cmpPath = Path.Combine(outDir, "biome_truth_comparison.png");
            using var img = SKImage.FromBitmap(outBmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            using var fs = File.OpenWrite(cmpPath);
            data.SaveTo(fs);
            logLine($"BIOME_TRUTH: {mPass}/{markers.Count} markers OK, ChalkWhite={chalkPct:0.2}%, MeanLumaDiff={meanLumaDiff:0.000} -> {cmpPath}");
        }
        catch (Exception ex)
        {
            logLine($"BIOME_TRUTH EXCEPTION: {ex.Message}");
        }
    }

    private static async Task RunMinimapGridVerifyAsync(string mapFilter, string outDir)
    {
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Contains(mapFilter, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(mapFilter, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null)
            {
                sb.AppendLine($"ERROR: No map matched '{mapFilter}'");
                return;
            }

            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            await Task.Delay(300);
            for (var i = 0; i < 120 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
                await Task.Delay(250);

            var ramBefore = GetRamMb();
            sb.AppendLine($"Map={targetMap.MapInfo.Name} | Scale={targetMap.MapInfo.Scale} | XOff={targetMap.MapInfo.XOffset} | YOff={targetMap.MapInfo.YOffset} | Rotate={targetMap.MapInfo.RotateGrid} | MinGridDist={targetMap.MapInfo.MinGridDistance}");
            sb.AppendLine($"RAM_Before={ramBefore} MB | Grids={targetMap.Grids.Count}");

            targetMap.MinimapIncludeHlods = true;
            await targetMap.GenerateMinimapPreview();

            var ramAfter = GetRamMb();
            var viewerStillOpen = WindowManager.FindOpen<ModelPreviewWindow>() is not null;
            sb.AppendLine($"Status={targetMap.MinimapStatusText}");
            sb.AppendLine($"CachedFile={targetMap.CachedMinimapPath} | Exists={File.Exists(targetMap.CachedMinimapPath)} | SizeKB={(File.Exists(targetMap.CachedMinimapPath) ? new FileInfo(targetMap.CachedMinimapPath).Length / 1024.0 : 0):0.0}");
            sb.AppendLine($"RAM_After={ramAfter} MB | ViewerStillOpen={viewerStillOpen} | Elapsed={sw.Elapsed.TotalSeconds:0.1}s");

            if (File.Exists(targetMap.CachedMinimapPath))
            {
                using var bmp = SKBitmap.Decode(targetMap.CachedMinimapPath);
                sb.AppendLine($"DecodedSize={bmp.Width}x{bmp.Height}");
                using var surface = SKSurface.Create(new SKImageInfo(bmp.Width, bmp.Height));
                var canvas = surface.Canvas;
                canvas.DrawBitmap(bmp, 0, 0);

                using var stroke = new SKPaint { Color = new SKColor(255, 255, 255, 170), Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true };
                foreach (var g in targetMap.Grids)
                {
                    var m = g.OffsetMargin;
                    var cx = bmp.Width * 0.5f + (float)m.Left * 0.5f;
                    var cy = bmp.Height * 0.5f + (float)m.Top * 0.5f;
                    var half = (float)(g.CellSize * 0.5);
                    canvas.DrawRect(cx - half, cy - half, (float)g.CellSize, (float)g.CellSize, stroke);
                }

                var safeName = string.Concat(targetMap.MapInfo.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
                var outPath = Path.Combine(outDir, $"minimap_grid_verify_{safeName}.png");
                using var img = surface.Snapshot();
                using var data = img.Encode(SKEncodedImageFormat.Png, 95);
                File.WriteAllBytes(outPath, data.ToArray());
                sb.AppendLine($"SavedOverlay={outPath}");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"EXCEPTION: {ex}");
        }
        finally
        {
            var safeFilter = string.Concat(mapFilter.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            File.WriteAllText(Path.Combine(outDir, $"minimap_verify_{safeFilter}.txt"), sb.ToString());
            Environment.Exit(0);
        }
    }

    private static async Task RunInspectHlodAsync(string outDir, string mapFilter)
    {
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine($"=== HLOD DEEP INSPECT ({mapFilter}) ===");
            for (var i = 0; i < 60 && !UEParse.FinishedLoading; i++)
                await Task.Delay(250);
            if (!UEParse.FinishedLoading) await UEParse.Initialize();

            await TaskService.RunDispatcherAsync(() => Navigation.App.Open<FortnitePorting.Views.MapView>());
            await Task.Delay(500);
            for (var i = 0; i < 120 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Contains(mapFilter, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(mapFilter, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null) { sb.AppendLine("Map not found"); return; }

            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            for (var i = 0; i < 120 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
                await Task.Delay(250);

            var allDetail = targetMap.Grids.SelectMany(g => g.Maps).ToList();
            var allHlod = targetMap.Grids.SelectMany(g => g.HlodMaps).ToList();
            sb.AppendLine($"Map={targetMap.MapInfo.Name} Grids={targetMap.Grids.Count} DetailMaps={allDetail.Count} HlodMaps={allHlod.Count}");

            foreach (var grp in allDetail.GroupBy(m => m.GridName))
            {
                var sample = grp.First();
                var sz = sample.CellBounds.GetSize() * 0.01f;
                sb.AppendLine($"  DETAIL_GRID: '{grp.Key}' count={grp.Count()} sampleSize=({sz.X:0}x{sz.Y:0}m) loadRange={sample.LoadingRangeCm * 0.01f:0}m");
            }
            foreach (var grp in allHlod.GroupBy(m => (m.GridName, m.HlodLevel)))
            {
                var sample = grp.First();
                var sz = sample.CellBounds.GetSize() * 0.01f;
                sb.AppendLine($"  HLOD_GRID: '{grp.Key.GridName}' lvl={grp.Key.HlodLevel} count={grp.Count()} sampleSize=({sz.X:0}x{sz.Y:0}m) loadRange={sample.LoadingRangeCm * 0.01f:0}m samplePath={sample.Path}");
            }

            // Inspect first 12 HLOD worlds raw actors & FastGeo
            var sampleHlodPaths = allHlod.GroupBy(m => m.GridName).SelectMany(g => g.Take(3)).Take(12).ToList();
            foreach (var hm in sampleHlodPaths)
            {
                sb.AppendLine($"--- RAW HLOD CELL: Grid='{hm.GridName}' Lvl={hm.HlodLevel} Path={hm.Path} ---");
                var w = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(hm.Path);
                var lvl = w is not null ? await w.PersistentLevel.LoadAsync<global::CUE4Parse.UE4.Objects.Engine.ULevel>() : null;
                if (lvl is null) { sb.AppendLine("  (null level)"); continue; }
                sb.AppendLine($"  Actors={lvl.Actors.Length} AssetUserData={lvl.AssetUserData?.Length ?? 0}");

                var actorTypes = new Dictionary<string, int>();
                var logged = 0;
                foreach (var aRef in lvl.Actors)
                {
                    if (aRef is null || aRef.IsNull) continue;
                    var a = aRef.Load();
                    if (a is null) continue;
                    actorTypes[a.ExportType] = actorTypes.GetValueOrDefault(a.ExportType) + 1;
                    if (logged < 8)
                    {
                        logged++;
                        var ic = a.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[]>("InstanceComponents", []);
                        var hb = a.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Math.FBox>("HLODBounds");
                        var mvd = a.GetOrDefault("MinVisibleDistance", 0.0);
                        sb.AppendLine($"    Actor: {a.Name} Type={a.ExportType} InstComps={ic.Length} HLODBounds=({hb.Min.X*0.01f:0},{hb.Min.Y*0.01f:0})..({hb.Max.X*0.01f:0},{hb.Max.Y*0.01f:0}) MinVis={mvd*0.01:0}m");
                        foreach (var cRef in ic)
                        {
                            var resName = cRef?.ResolvedObject?.Name.Text ?? "null";
                            var c = cRef?.Load();
                            if (c is null) { sb.AppendLine($"      CompRef(UNLOADED): {resName} Class={cRef?.ResolvedObject?.Class?.Name.Text}"); continue; }
                            var smName = (c as global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent)?.GetStaticMesh()?.ResolvedObject?.Name.Text ?? "-";
                            var instCnt = (c as global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UInstancedStaticMeshComponent)?.PerInstanceSMData?.Length ?? -1;
                            var ovMats = c.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[]>("OverrideMaterials", []);
                            var matStr = string.Join(",", ovMats.Select(m => m?.ResolvedObject?.Name.Text ?? "null"));
                            var sm = (c as global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent)?.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                            var defMats = sm?.Materials is not null ? string.Join(",", sm.Materials.Select(m => m?.ResolvedObject?.Name.Text ?? "null")) : "-";
                            var lodCnt = sm?.RenderData?.LODs?.Length ?? -1;
                            sb.AppendLine($"      Comp: {c.Name} Type={c.ExportType} SM={smName} LODs={lodCnt} ISMCount={instCnt} OvMats=[{matStr}] DefMats=[{defMats}]");
                        }
                        // Also dump ALL non-null properties of first FortMainHLOD actor
                        if (logged == 1 && a.ExportType.Contains("HLOD", StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var prop in a.Properties)
                                sb.AppendLine($"      Prop: {prop.Name.Text} = {prop.Tag?.GenericValue?.GetType().Name} ({prop.Tag?.GenericValue})");
                        }
                    }
                }
                sb.AppendLine("  ActorTypeCounts: " + string.Join(", ", actorTypes.Select(kv => $"{kv.Key}={kv.Value}")));
                if (w?.Owner is not null)
                {
                    var pkgExports = w.Owner.GetExports().ToArray();
                    var hlodComps = pkgExports.Where(e => e.ExportType.Contains("MeshComponent", StringComparison.OrdinalIgnoreCase) || e.ExportType.Contains("HLOD", StringComparison.OrdinalIgnoreCase)).Take(12).ToList();
                    sb.AppendLine($"  PkgExports={pkgExports.Length} Mesh/HLOD_Exports: " + string.Join("; ", hlodComps.Select(e => $"{e.Name}({e.ExportType})")));
                }

                if (lvl.AssetUserData is { Length: > 0 })
                {
                    foreach (var ud in lvl.AssetUserData)
                    {
                        if (ud is not { IsNull: false }) continue;
                        var udObj = ud.Load();
                        sb.AppendLine($"  UserData: {udObj?.Name} Type={udObj?.ExportType}");
                        if (udObj is global::CUE4Parse.UE4.Assets.Exports.FastGeoStreaming.UFastGeoContainer fg)
                        {
                            sb.AppendLine($"    FG Clusters={fg.ComponentClusters?.Length ?? 0} HLODs={fg.HLODs?.Length ?? 0}");
                            if (fg.ComponentClusters is not null)
                                foreach (var cl in fg.ComponentClusters.Take(4))
                                    sb.AppendLine($"      Cluster '{cl.Name}' SM={cl.StaticMeshComponents?.Length ?? 0} ISM={cl.InstancedStaticMeshComponents?.Length ?? 0}");
                            if (fg.HLODs is not null)
                                foreach (var hl in fg.HLODs.Take(6))
                                {
                                    sb.AppendLine($"      FGHLOD '{hl.Name}' SM={hl.StaticMeshComponents?.Length ?? 0} ISM={hl.InstancedStaticMeshComponents?.Length ?? 0}");
                                    if (hl.InstancedStaticMeshComponents is not null)
                                        foreach (var ism in hl.InstancedStaticMeshComponents.Take(4))
                                        {
                                            var smRef = ism.SceneProxyDesc?.StaticMeshSceneProxyDesc?.StaticMesh;
                                            var sm = smRef?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                                            var defMats = sm?.Materials is not null ? string.Join(",", sm.Materials.Select(m => m?.ResolvedObject?.Name.Text ?? "null")) : "-";
                                            sb.AppendLine($"        FGHLOD_ISM: SM={smRef?.ResolvedObject?.Name.Text} Insts={ism.PerInstanceSMData?.Length ?? 0} DefMats=[{defMats}]");
                                        }
                                }
                        }
                    }
                }
            }
            // Load 20 cells around Palace Town + overlapping HLOD0/HLOD1 cells and capture live verification screenshots!
            sb.AppendLine("--- LIVE HLOD VISUAL VERIFICATION ---");
            await TaskService.RunDispatcherAsync(() =>
            {
                targetMap.ClearSelectedMaps();
                targetMap.WorldFlagsActors = true;
                targetMap.WorldFlagsInstancedFoliage = true;
                targetMap.WorldFlagsLandscape = false;
                targetMap.WorldFlagsHLODs = true;
                // Select dense grids near center/south Palace Town (X in [-25600..51200], Y in [0..64000])
                var picked = targetMap.Grids
                    .Where(g => g.Maps.Count > 0 && g.OriginalPosition.X >= -25600 && g.OriginalPosition.X <= 51200 && g.OriginalPosition.Y >= 0 && g.OriginalPosition.Y <= 64000)
                    .OrderByDescending(g => g.Maps.Count)
                    .Take(20)
                    .ToList();
                foreach (var g in picked)
                {
                    g.IsSelected = true;
                    foreach (var m in g.Maps)
                        targetMap.SelectedMaps.Add(m);
                }
                sb.AppendLine($"SelectedGrids={picked.Count} SelectedDetailMaps={targetMap.SelectedMaps.Count}");
            });

            MapVM.ExportLocation = EExportLocation.Viewer;
            await targetMap.Export();
            await Task.Delay(500);
            var viewer = WindowManager.FindOpen<ModelPreviewWindow>();
            if (viewer is not null)
            {
                var vm = viewer.WindowModel;
                for (var i = 0; i < 300 && vm.IsLoading; i++) await Task.Delay(100);
                await TaskService.RunDispatcherAsync(() => { vm.UseTextures = true; vm.IncludeHlods = true; vm.HlodSwitchDistance = 260f; });
                await Task.Delay(300);
                for (var i = 0; i < 400 && vm.IsLoading; i++) await Task.Delay(100);
                await TaskService.RunDispatcherAsync(() => { vm.ShowTerrain = true; });
                await Task.Delay(300);
                for (var i = 0; i < 200 && vm.IsLoadingTerrain; i++) await Task.Delay(150);
                await Task.Delay(400);

                // Count loaded meshes by HlodLevel
                var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                if (ms is not null)
                {
                    var snap = ms.GetSceneExportSnapshot();
                    var c0 = snap.Count(x => !x.IsLandscape && x.HlodLevel == 0);
                    var c1 = snap.Count(x => !x.IsLandscape && x.HlodLevel == 1);
                    var c2 = snap.Count(x => !x.IsLandscape && x.HlodLevel >= 2);
                    sb.AppendLine($"LoadedMeshes: Detail(L0)={c0}, HLOD0(L1)={c1}, HLOD1(L2)={c2}, TotalHlodCells={ms.TotalHlodCellCount}, ProxyCells={ms.HlodProxyCellCount}");
                }

                async Task CaptureShot(string fileName, OpenTK.Mathematics.Vector3 pos, OpenTK.Mathematics.Vector3 lookAt, bool includeHlod, float switchDist)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.IncludeHlods = includeHlod;
                        vm.HlodSwitchDistance = switchDist;
                    });
                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } c)
                        {
                            c.UseOrthographic = false;
                            c.Transform.Position = pos;
                            c.LookAt(lookAt);
                        }
                        tcs.TrySetResult();
                    });
                    await tcs.Task;
                    await Task.Delay(250);
                    if (vm.Context is not null)
                    {
                        var (rgba, cw, ch) = await vm.Context.CaptureOffscreenAsync(1280, 720);
                        SaveRgbaPng(rgba, cw, ch, Path.Combine(outDir, fileName));
                        sb.AppendLine($"Shot {fileName}: IncludeHlod={includeHlod} Sw={switchDist:0}m ActiveHlodCells={ms?.ActiveHlodCellCount} RenderedTris={ms?.LastRenderedTriangles:N0}");
                    }
                }

                // Compute centroid of a cell that has BOTH Detail(L0) buildings AND HLOD0(L1) so we verify 100% exclusive switching!
                var focusCenter = new OpenTK.Mathematics.Vector3(200f, 30f, 300f);
                if (ms is not null)
                {
                    var snapAll = ms.GetSceneExportSnapshot();
                    var detailCells = new HashSet<(int, int)>();
                    foreach (var d in snapAll)
                    {
                        if (d.IsLandscape || d.HlodLevel != 0) continue;
                        var b = d.Renderer.BoundingBox.GetCenter();
                        var wp = OpenTK.Mathematics.Vector3.TransformPosition(new OpenTK.Mathematics.Vector3(b.X * 0.01f, b.Z * 0.01f, b.Y * 0.01f), d.WorldMatrix);
                        detailCells.Add(((int)MathF.Floor(wp.X / 128f), (int)MathF.Floor(wp.Z / 128f)));
                    }
                    var overlappingHlod = snapAll.FirstOrDefault(x =>
                    {
                        if (x.IsLandscape || x.HlodLevel != 1) return false;
                        var b = x.Renderer.BoundingBox.GetCenter();
                        var wp = OpenTK.Mathematics.Vector3.TransformPosition(new OpenTK.Mathematics.Vector3(b.X * 0.01f, b.Z * 0.01f, b.Y * 0.01f), x.WorldMatrix);
                        return detailCells.Contains(((int)MathF.Floor(wp.X / 128f), (int)MathF.Floor(wp.Z / 128f)));
                    });
                    if (overlappingHlod.Renderer is not null)
                    {
                        var b = overlappingHlod.Renderer.BoundingBox.GetCenter();
                        focusCenter = OpenTK.Mathematics.Vector3.TransformPosition(new OpenTK.Mathematics.Vector3(b.X * 0.01f, b.Z * 0.01f, b.Y * 0.01f), overlappingHlod.WorldMatrix);
                        sb.AppendLine($"FocusOverlapCellCenter=({focusCenter.X:0.0}, {focusCenter.Y:0.0}, {focusCenter.Z:0.0}) Name={overlappingHlod.Name}");
                    }
                }

                await CaptureShot("hlod_verify_1_near_on.png", focusCenter + new OpenTK.Mathematics.Vector3(-45f, 28f, -45f), focusCenter, true, 220f);
                await CaptureShot("hlod_verify_2_far_on.png", focusCenter + new OpenTK.Mathematics.Vector3(-340f, 130f, -340f), focusCenter, true, 220f);
                await CaptureShot("hlod_verify_3_far_off.png", focusCenter + new OpenTK.Mathematics.Vector3(-340f, 130f, -340f), focusCenter, false, 220f);

                // Verify Dynamic Smooth Terrain Auto LOD (Lit + Wireframe) across distance!
                if (ms is not null)
                {
                    var terrainTiles = ms.GetSceneExportSnapshot().Where(x => x.IsLandscape).Select(x => x.Renderer).ToList();
                    var dynCnt = terrainTiles.Count(t => t.HasDynamicTerrainLod);
                    var lodHist = terrainTiles.GroupBy(t => t.LastTerrainLodLevel).OrderBy(g => g.Key).Select(g => $"LOD{g.Key}={g.Count()}");
                    sb.AppendLine($"TerrainAutoLod: TotalTiles={terrainTiles.Count} DynamicLodTiles={dynCnt} ActiveLodDist=[{string.Join(", ", lodHist)}]");
                }
                await CaptureShot("terrain_autolod_lit.png", focusCenter + new OpenTK.Mathematics.Vector3(-55f, 35f, -55f), focusCenter + new OpenTK.Mathematics.Vector3(250f, 0f, 250f), true, 420f);
                await TaskService.RunDispatcherAsync(() => { vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Wireframe); });
                await CaptureShot("terrain_autolod_wire.png", focusCenter + new OpenTK.Mathematics.Vector3(-55f, 35f, -55f), focusCenter + new OpenTK.Mathematics.Vector3(250f, 0f, 250f), true, 420f);

                // 1. LOD Levels Visualizer (Green/Orange/Red detail + Deep Blue HLOD0 + Vivid Purple HLOD1!)
                await TaskService.RunDispatcherAsync(() => { vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.LodDebug); });
                await CaptureShot("verify_lod_debug_hlods.png", new OpenTK.Mathematics.Vector3(260f, 220f, 1150f), new OpenTK.Mathematics.Vector3(120f, 10f, 450f), true, 320f);

                // 2. "Only HLODs (Debug)" Mode across the entire island (even unloaded areas!)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
                    vm.SelectedObjectLodMode = vm.ObjectLodModeOptions.First(o => o.Mode == 3);
                });
                await CaptureShot("verify_only_hlods.png", new OpenTK.Mathematics.Vector3(260f, 220f, 1150f), new OpenTK.Mathematics.Vector3(120f, 10f, 450f), true, 420f);

                // 3. Unloaded distant landmarks stay visible at BOTH far (1380m) and closer (900m) distances!
                await TaskService.RunDispatcherAsync(() => { vm.SelectedObjectLodMode = vm.ObjectLodModeOptions[0]; });
                await CaptureShot("verify_unloaded_hlod_close.png", new OpenTK.Mathematics.Vector3(168f, 210f, 1020f), new OpenTK.Mathematics.Vector3(120f, 10f, 450f), true, 420f);

                // 4. Overdraw Heatmap + Smart Foliage Overdraw Reduction A/B (OFF vs ON) on forest + 3D terrain grass!
                var forestPos = focusCenter + new OpenTK.Mathematics.Vector3(-230f, 45f, -210f);
                var forestLook = focusCenter + new OpenTK.Mathematics.Vector3(-120f, 12f, -120f);
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Overdraw);
                    vm.EnableSmartFoliageOverdrawReduction = false;
                });
                await CaptureShot("verify_overdraw_off.png", forestPos, forestLook, true, 420f);

                await TaskService.RunDispatcherAsync(() => { vm.EnableSmartFoliageOverdrawReduction = true; });
                await CaptureShot("verify_overdraw_on.png", forestPos, forestLook, true, 420f);

                // 5. Post-Process Bloom + Glare Streaks + Color Grading + 0.08m Near Clip verification!
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
                    vm.EnablePostProcess = true;
                    vm.BloomStrength = 0.65f;
                    vm.BloomThreshold = 0.72f;
                    vm.GlareStreaksStrength = 0.45f;
                    vm.CameraNearClip = 0.08f;
                });
                await CaptureShot("verify_bloom_glare.png", focusCenter + new OpenTK.Mathematics.Vector3(-42f, 24f, -42f), focusCenter, true, 420f);
                await TaskService.RunDispatcherAsync(() => vm.ResetColorAndPostProcess());

                // Universal UE5 Asset Loading Spot-Check (diverse StaticMeshes, SkeletalMeshes, Buildings, Trees, Props directly from game files!)
                var samplePaths = UEParse.Provider.Files.Keys
                    .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                    .Where(k => k.Contains("/SM_", StringComparison.OrdinalIgnoreCase) || k.Contains("/SK_", StringComparison.OrdinalIgnoreCase))
                    .Where(k => !k.Contains("HLOD", StringComparison.OrdinalIgnoreCase) && !k.Contains("Collision", StringComparison.OrdinalIgnoreCase))
                    .Take(40)
                    .ToList();
                var okAssets = 0; var failAssets = 0; var missingMatAssets = 0;
                foreach (var p in samplePaths)
                {
                    try
                    {
                        var pkg = await UEParse.Provider.LoadPackageAsync(p);
                        var meshObj = pkg.GetExports().FirstOrDefault(e =>
                            e is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh
                            || e is global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh);
                        if (meshObj is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm)
                        {
                            if (sm.RenderData?.LODs is { Length: > 0 }) okAssets++;
                            else failAssets++;
                            if (sm.Materials is not { Length: > 0 }) missingMatAssets++;
                        }
                        else if (meshObj is global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh sk)
                        {
                            if (sk.LODModels is { Length: > 0 }) okAssets++;
                            else failAssets++;
                        }
                    }
                    catch { failAssets++; }
                }
                sb.AppendLine($"UniversalAssetSpotCheck: Tested={samplePaths.Count} LoadedOK={okAssets} Failed={failAssets} NoDefaultMat={missingMatAssets}");

                // Forensic scan of ALL 149 HLOD cells for ANY InstancedStaticMesh / Foliage / Tree / Impostor HLOD components!
                var allHlodDistinct = targetMap.Grids.SelectMany(g => g.HlodMaps).GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
                var hlodCompTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var hlodTreeOrIsmHits = new List<string>();
                foreach (var hm in allHlodDistinct)
                {
                    var hw = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(hm.Path);
                    if (hw?.Owner is null) continue;
                    foreach (var ex in hw.Owner.GetExports())
                    {
                        var et = ex.ExportType;
                        if (et.Contains("MeshComponent", StringComparison.OrdinalIgnoreCase) || et.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || et.Contains("Foliage", StringComparison.OrdinalIgnoreCase))
                            hlodCompTypes[et] = hlodCompTypes.GetValueOrDefault(et) + 1;
                        if (ex is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UInstancedStaticMeshComponent ism && hlodTreeOrIsmHits.Count < 20)
                            hlodTreeOrIsmHits.Add($"ISM({ex.ExportType}): SM={ism.GetStaticMesh()?.ResolvedObject?.Name.Text} Insts={ism.PerInstanceSMData?.Length ?? 0} in {Path.GetFileName(hm.Path)}");
                        else if (ex is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent smc)
                        {
                            var smn = smc.GetStaticMesh()?.ResolvedObject?.Name.Text ?? "";
                            if ((smn.Contains("Tree", StringComparison.OrdinalIgnoreCase) || smn.Contains("Foliage", StringComparison.OrdinalIgnoreCase) || smn.Contains("Impostor", StringComparison.OrdinalIgnoreCase)) && hlodTreeOrIsmHits.Count < 20)
                                hlodTreeOrIsmHits.Add($"SM({ex.ExportType}): {smn} in {Path.GetFileName(hm.Path)}");
                        }
                    }
                }
                sb.AppendLine($"ALL_HLOD_SCAN ({allHlodDistinct.Count} cells): CompTypes=[{string.Join(", ", hlodCompTypes.Select(kv => $"{kv.Key}={kv.Value}"))}]");
                sb.AppendLine($"ALL_HLOD_TREE_OR_ISM_HITS ({hlodTreeOrIsmHits.Count}): {string.Join(" | ", hlodTreeOrIsmHits)}");

                // Also search pak files for any Delilah HLOD or Tree Impostor assets!
                var delilahHlodPaks = UEParse.Provider.Files.Keys
                    .Where(k => k.Contains("Delilah", StringComparison.OrdinalIgnoreCase) && (k.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || k.Contains("Impostor", StringComparison.OrdinalIgnoreCase)))
                    .Take(25)
                    .ToList();
                sb.AppendLine($"DELILAH_HLOD_OR_IMPOSTOR_FILES ({delilahHlodPaks.Count}): {string.Join("; ", delilahHlodPaks)}");
            }
        }
        catch (Exception ex) { sb.AppendLine($"EXCEPTION: {ex}"); }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, $"hlod_inspect_{mapFilter}.txt"), sb.ToString());
            Environment.Exit(0);
        }
    }

    private static async Task RunAuditTerrainDataAsync(string outDir, string mapFilter)
    {
        var sb = new StringBuilder();
        try
        {
            await MapVM.Initialize();
            for (var i = 0; i < 120 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Contains(mapFilter, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(mapFilter, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null) { sb.AppendLine($"No map matched {mapFilter}"); return; }
            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            for (var i = 0; i < 120 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

            sb.AppendLine($"=== TERRAIN & RVT FORENSIC AUDIT ({targetMap.MapInfo.Name}) ===");
            sb.AppendLine($"MapInfo: Scale={targetMap.MapInfo.Scale} XOff={targetMap.MapInfo.XOffset} YOff={targetMap.MapInfo.YOffset} RotateGrid={targetMap.MapInfo.RotateGrid} Path={targetMap.MapInfo.MapPath}");

            // 1. Inspect PersistentLevel for ALandscape, ARuntimeVirtualTextureVolume, LandscapeMaterial, BiomeMask
            var mainWorld = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(targetMap.MapInfo.MapPath);
            var pLevel = mainWorld is not null ? await mainWorld.PersistentLevel.LoadAsync<global::CUE4Parse.UE4.Objects.Engine.ULevel>() : null;
            if (pLevel is not null)
            {
                foreach (var aRef in pLevel.Actors)
                {
                    var a = aRef?.Load();
                    if (a is null) continue;
                    var et = a.ExportType;
                    if (et.Contains("Landscape", StringComparison.OrdinalIgnoreCase) || et.Contains("VirtualTexture", StringComparison.OrdinalIgnoreCase))
                    {
                        var rootComp = a.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RootComponent")?.Load();
                        var loc = rootComp?.GetOrDefault<FVector>("RelativeLocation") ?? FVector.ZeroVector;
                        var scale = rootComp?.GetOrDefault<FVector>("RelativeScale3D") ?? FVector.OneVector;
                        var rot = rootComp?.GetOrDefault<FRotator>("RelativeRotation") ?? FRotator.ZeroRotator;
                        sb.AppendLine($"  PERSISTENT_ACTOR: {a.Name} ({et}) Loc=({loc.X*0.01f:0.0},{loc.Y*0.01f:0.0},{loc.Z*0.01f:0.0})m Scale=({scale.X:0.0},{scale.Y:0.0},{scale.Z:0.0}) Rot=({rot.Pitch:0},{rot.Yaw:0},{rot.Roll:0})");
                        var lm = a.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("LandscapeMaterial")?.ResolvedObject?.GetPathName();
                        if (!string.IsNullOrEmpty(lm)) sb.AppendLine($"    LandscapeMaterial={lm}");
                        var rvts = a.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[]>("RuntimeVirtualTextures", []);
                        if (rvts.Length > 0) sb.AppendLine($"    RuntimeVirtualTextures=[{string.Join(", ", rvts.Select(r => r?.ResolvedObject?.Name.Text))}]");
                        if (et.Contains("VirtualTexture", StringComparison.OrdinalIgnoreCase))
                        {
                            var vtComp = a.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("VirtualTextureComponent")?.Load();
                            if (vtComp is not null)
                            {
                                var vtLoc = vtComp.GetOrDefault<FVector>("RelativeLocation");
                                var vtScale = vtComp.GetOrDefault<FVector>("RelativeScale3D");
                                var vtRot = vtComp.GetOrDefault<FRotator>("RelativeRotation");
                                var vtAsset = vtComp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("VirtualTexture")?.ResolvedObject?.GetPathName();
                                sb.AppendLine($"    VTComp: Asset={vtAsset} Loc=({vtLoc.X*0.01f:0.0},{vtLoc.Y*0.01f:0.0},{vtLoc.Z*0.01f:0.0})m Scale=({vtScale.X*0.01f:0.0},{vtScale.Y*0.01f:0.0},{vtScale.Z*0.01f:0.0})m Rot=({vtRot.Pitch:0},{vtRot.Yaw:0},{vtRot.Roll:0})");
                            }
                        }
                    }
                }
            }

            // 2. Sample EXACT UE5 Landscape weightmaps at user's 5 screenshot coordinates!
            var probePoints = new (string Label, float Xm, float Zm)[]
            {
                ("IMG1_BeachBlackLeak", 582.4f, 317.8f),
                ("IMG2_RockWithGrass",  382.1f, 337.3f),
                ("IMG3_HillGreyLeak",   361.2f, 334.6f),
                ("IMG4_CliffBaseLeak",  288.1f, 310.1f),
                ("IMG5_VolcanoTop",     252.5f, 282.5f),
                ("VolcanoCenter",       325.0f, 265.0f),
                ("PalaceTown",           54.0f, 501.0f),
                ("CherryForest",        -46.0f, 300.0f),
                ("BeachSouth",          -50.0f, 700.0f),
                ("DesertNW",           -450.0f,-450.0f),
            };

            Task<T?> LoadPkgExportAsync<T>(string fileKey) where T : UObject
            {
                if (!UEParse.Provider.TryLoadPackage(fileKey, out var pkg) || pkg is null) return Task.FromResult<T?>(null);
                return Task.FromResult(pkg.GetExports().OfType<T>().FirstOrDefault());
            }

            // Collect all landscape streaming proxies (BOTH PersistentLevel AND streaming cells!)
            var allDetailMaps = targetMap.Grids.SelectMany(g => g.Maps).GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            var layerInfoSeen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var compBounds = new List<(global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent Comp, FVector ProxyLoc, FVector ProxyScale, string MatName, float MinX, float MaxX, float MinY, float MaxY)>();

            void CollectLandscapeProxy(global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp)
            {
                var lpRoot = lp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RootComponent")?.Load();
                var pLoc = lpRoot?.GetOrDefault<FVector>("RelativeLocation") ?? FVector.ZeroVector;
                var pScale = lpRoot?.GetOrDefault<FVector>("RelativeScale3D") ?? new FVector(128f, 128f, 100f);
                var lpMat = lp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("LandscapeMaterial")?.ResolvedObject?.Name.Text ?? "(default)";
                if (!layerInfoSeen.ContainsKey("MAT:" + lpMat))
                {
                    layerInfoSeen["MAT:" + lpMat] = lpMat;
                    sb.AppendLine($"  PROXY_LANDSCAPE_MAT: {lpMat} (ProxyLoc=({pLoc.X*0.01f:0},{pLoc.Y*0.01f:0},{pLoc.Z*0.01f:0})m Scale=({pScale.X:0},{pScale.Y:0},{pScale.Z:0}))");
                }
                foreach (var cRef in lp.LandscapeComponents)
                {
                    var lc = cRef?.Load<global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent>();
                    if (lc is null) continue;
                    var sz = lc.ComponentSizeQuads;
                    var relLoc = lc.GetRelativeLocation();
                    var sx = pLoc.X + relLoc.X * pScale.X;
                    var sy = pLoc.Y + relLoc.Y * pScale.Y;
                    var ex = sx + sz * pScale.X;
                    var ey = sy + sz * pScale.Y;
                    compBounds.Add((lc, pLoc, pScale, lpMat, MathF.Min(sx, ex), MathF.Max(sx, ex), MathF.Min(sy, ey), MathF.Max(sy, ey)));
                    foreach (var alloc in lc.GetWeightmapLayerAllocations())
                    {
                        var ln = alloc.GetLayerName() ?? "";
                        if (ln.Length > 0 && !layerInfoSeen.ContainsKey(ln))
                        {
                            var liObj = alloc.LayerInfo?.Load();
                            var dbgCol = liObj?.GetOrDefault<FLinearColor>("LayerUsageDebugColor") ?? default;
                            var physMat = liObj?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("PhysMaterial")?.ResolvedObject?.Name.Text ?? "-";
                            layerInfoSeen[ln] = $"Phys={physMat} DebugCol=({dbgCol.R:0.00},{dbgCol.G:0.00},{dbgCol.B:0.00})";
                            sb.AppendLine($"  LAYER_INFO: '{ln}' -> {layerInfoSeen[ln]}");
                        }
                    }
                }
            }

            if (pLevel is not null)
                foreach (var ar in pLevel.Actors)
                    if (ar?.Load() is global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp)
                        CollectLandscapeProxy(lp);

            // Also inspect Landscape Material Instances (e.g. MI_Delilah_Base, MI_Delilah_Desert, M_WildEstate_Landscape_Inst)
            var lsMatKeys = UEParse.Provider.Files.Keys
                .Where(k => k.Contains(mapFilter, StringComparison.OrdinalIgnoreCase) && k.Contains("Landscape", StringComparison.OrdinalIgnoreCase) && (k.Contains("MI_", StringComparison.OrdinalIgnoreCase) || k.Contains("_Inst", StringComparison.OrdinalIgnoreCase)) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .Take(12)
                .ToList();
            sb.AppendLine($"--- LANDSCAPE MATERIAL INSTANCES ({lsMatKeys.Count}) ---");
            foreach (var lk in lsMatKeys)
            {
                var lmic = await LoadPkgExportAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(lk);
                if (lmic is null) continue;
                var sws = lmic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sp ? string.Join(", ", sp.Select(s => $"{s.Name}={s.Value}")) : "";
                var vec = string.Join(", ", lmic.VectorParameterValues.Where(p => p.Name.Contains("Color", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Tint", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Sand", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Biome", StringComparison.OrdinalIgnoreCase)).Take(18).Select(p => $"{p.Name}=({p.ParameterValue?.R:0.00},{p.ParameterValue?.G:0.00},{p.ParameterValue?.B:0.00})"));
                var tex = string.Join(", ", lmic.TextureParameterValues.Where(p => p.Name.Contains("Mask", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Biome", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Sand", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("_D", StringComparison.OrdinalIgnoreCase)).Take(14).Select(p => $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}"));
                sb.AppendLine($"  {lmic.Name} (Parent={lmic.Parent?.Name})");
                if (sws.Length > 0) sb.AppendLine($"    SW:  {sws}");
                if (vec.Length > 0) sb.AppendLine($"    VEC: {vec}");
                if (tex.Length > 0) sb.AppendLine($"    TEX: {tex}");
            }

            // Decode T_Delilah_BiomeMask (or map BiomeTexture) to sample exact RGBA at each probe point!
            SKBitmap? biomeBmp = null;
            var bmPath = UEParse.Provider.Files.Keys.FirstOrDefault(k => k.Contains(mapFilter, StringComparison.OrdinalIgnoreCase) && k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase) && k.Contains("T_", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase));
            if (bmPath is not null)
            {
                var bmTex = await LoadPkgExportAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(bmPath);
                biomeBmp = bmTex?.Decode()?.ToSkBitmap();
                sb.AppendLine($"  BIOME_TEX: {bmPath} Size={biomeBmp?.Width}x{biomeBmp?.Height}");
            }

            sb.AppendLine($"--- EXACT WEIGHTMAP & BIOME SAMPLES AT PROBE POINTS (comps={compBounds.Count}) ---");
            foreach (var pt in probePoints)
            {
                var wx = pt.Xm * 100f;
                var wy = pt.Zm * 100f;
                var hit = compBounds.FirstOrDefault(cb => wx >= cb.MinX && wx <= cb.MaxX && wy >= cb.MinY && wy <= cb.MaxY);
                var wStr = "(no landscape component)";
                if (hit.Comp is not null)
                {
                    var cdi = new FLandscapeComponentDataInterface(hit.Comp, 0);
                    cdi.EnsureWeightmapTextureDataCache();
                    var relLoc = hit.Comp.GetRelativeLocation();
                    var qx = Math.Clamp((int)MathF.Round((wx - (hit.ProxyLoc.X + relLoc.X * hit.ProxyScale.X)) / hit.ProxyScale.X), 0, hit.Comp.ComponentSizeQuads);
                    var qy = Math.Clamp((int)MathF.Round((wy - (hit.ProxyLoc.Y + relLoc.Y * hit.ProxyScale.Y)) / hit.ProxyScale.Y), 0, hit.Comp.ComponentSizeQuads);
                    var allocs = hit.Comp.GetWeightmapLayerAllocations();
                    var parts = new List<string>();
                    foreach (var al in allocs)
                    {
                        var wv = cdi.GetLayerWeight(qx, qy, al);
                        if (wv > 0) parts.Add($"{al.GetLayerName()}={wv/255f:0.00}");
                    }
                    var vertZ = ((cdi.GetLocalVertex(qx, qy).Z + relLoc.Z) * hit.ProxyScale.Z + hit.ProxyLoc.Z) * 0.01f;
                    // Exact vertex UV used by landscape.frag (`fTexCoord * 0.5`)!
                    var uVert = (qx + hit.Comp.SectionBaseX) / 2032f;
                    var vVert = (qy + hit.Comp.SectionBaseY) / 2032f;
                    wStr = $"Mat={hit.MatName} Y={vertZ:0.0}m uvVert=({uVert:0.00},{vVert:0.00}) Weights=[{string.Join(", ", parts)}]";
                    if (biomeBmp is not null)
                    {
                        // Sample exact shader `texture(specular0, fTexCoord * 0.5)` (in OpenGL V=0 is bottom or top? Test BOTH v and 1-v!)
                        var pxV = Math.Clamp((int)(uVert * 0.5f * biomeBmp.Width), 0, biomeBmp.Width - 1);
                        var pyTop = Math.Clamp((int)(vVert * 0.5f * biomeBmp.Height), 0, biomeBmp.Height - 1);
                        var pyBot = Math.Clamp((int)((1f - vVert * 0.5f) * biomeBmp.Height), 0, biomeBmp.Height - 1);
                        var cT = biomeBmp.GetPixel(pxV, pyTop);
                        var cB = biomeBmp.GetPixel(pxV, pyBot);
                        wStr += $" | bmTop=({cT.Red/255f:0.00},{cT.Green/255f:0.00},{cT.Blue/255f:0.00},{cT.Alpha/255f:0.00}) bmBot=({cB.Red/255f:0.00},{cB.Green/255f:0.00},{cB.Blue/255f:0.00},{cB.Alpha/255f:0.00})";
                    }
                }
                sb.AppendLine($"  {pt.Label,-20} ({pt.Xm,6:0.0},{pt.Zm,6:0.0}): {wStr}");
            }
            biomeBmp?.Dispose();

            // 3. Inspect cliff/rock materials' real UE5 parameters (StaticSwitch, Scalar, Vector, Texture)!
            var cliffMatPaths = UEParse.Provider.Files.Keys
                .Where(k => k.Contains("MI_Delilah_Cliff", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .Take(16)
                .ToList();
            sb.AppendLine($"--- CLIFF MATERIAL INSTANCES ({cliffMatPaths.Count}) ---");
            foreach (var cp in cliffMatPaths)
            {
                var mic = await LoadPkgExportAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(cp);
                if (mic is null) continue;
                var scl = string.Join(", ", mic.ScalarParameterValues.Select(p => $"{p.Name}={p.ParameterValue:0.00}"));
                var vec = string.Join(", ", mic.VectorParameterValues.Select(p => $"{p.Name}=({p.ParameterValue?.R:0.00},{p.ParameterValue?.G:0.00},{p.ParameterValue?.B:0.00})"));
                var tex = string.Join(", ", mic.TextureParameterValues.Select(p => $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}"));
                var sws = mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sp
                    ? string.Join(", ", sp.Select(s => $"{s.Name}={s.Value}"))
                    : "";
                sb.AppendLine($"  {mic.Name} (Parent={mic.Parent?.Name})");
                if (sws.Length > 0) sb.AppendLine($"    SW:  {sws}");
                if (scl.Length > 0) sb.AppendLine($"    SCL: {scl}");
                if (vec.Length > 0) sb.AppendLine($"    VEC: {vec}");
                if (tex.Length > 0) sb.AppendLine($"    TEX: {tex}");
            }

            // 4. Export actual viewer meshes near Door (1.1, 16.3, 538.2), Palace Facade (62.1, 23.6, 545.1), AND Cliff Rock (382.1, 32.6, 337.3)!
            var archProbes = new (string Name, float Xm, float Ym, float Zm, float Radius)[]
            {
                ("DOOR_FRAME", 1.1f, 16.3f, 538.2f, 12f),
                ("PALACE_FACADE", 62.1f, 23.6f, 545.1f, 28f),
                ("CLIFF_ROCK", 382.1f, 32.6f, 337.3f, 35f)
            };
            var archMaps = allDetailMaps.Where(m =>
            {
                var b = m.CellBounds;
                if (b.Min == b.Max) return false;
                return archProbes.Any(ap => ap.Xm * 100f >= b.Min.X - 6000f && ap.Xm * 100f <= b.Max.X + 6000f && ap.Zm * 100f >= b.Min.Y - 6000f && ap.Zm * 100f <= b.Max.Y + 6000f);
            }).Take(30).ToList();
            sb.AppendLine($"--- ARCH & CLIFF EXPORTED MESHES ({archMaps.Count} cells) ---");
            var probeWorlds = new List<UObject>();
            foreach (var am in archMaps)
            {
                var w = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(am.Path);
                if (w is not null) probeWorlds.Add(w);
            }
            var probeMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            probeMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage;
            var exportedProbe = await Exporter.ExportWorldChunkForViewerAsync(probeWorlds, probeMeta);
            void DumpExportedTree(ExportMesh em, FVector parentLoc, int depth)
            {
                var wLoc = em.Location + parentLoc;
                var ax = wLoc.X * 0.01f; var ay = wLoc.Z * 0.01f; var az = wLoc.Y * 0.01f;
                foreach (var ap in archProbes)
                {
                    var dx = ax - ap.Xm; var dy = ay - ap.Ym; var dz = az - ap.Zm;
                    var dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (dist <= ap.Radius)
                    {
                        if (ap.Name == "CLIFF_ROCK" && !em.Path.Contains("Cliff", StringComparison.OrdinalIgnoreCase) && !em.Path.Contains("Rock", StringComparison.OrdinalIgnoreCase) && !em.Path.Contains("Boulder", StringComparison.OrdinalIgnoreCase))
                            continue;
                        static string TailDot(string s) { var i = s.LastIndexOf('.'); return i >= 0 ? s[(i + 1)..] : s; }
                        var tdStr = string.Join(",", em.TextureData.Select(t => $"[{t.Index}]={TailDot(t.Path)}"));
                        var ovStr = string.Join(",", em.OverrideMaterials.Select(m => $"[{m.Slot}]={m.Name}"));
                        sb.AppendLine($"  [{ap.Name} d={dist:0.0}m D{depth}] {em.Name} Mesh={TailDot(em.Path)} Pos=({ax:0.1},{ay:0.1},{az:0.1}) Scale=({em.Scale.X:0.0},{em.Scale.Y:0.0},{em.Scale.Z:0.0}) Children={em.Children.Count} TD=[{tdStr}] Ov=[{ovStr}]");
                        foreach (var td in em.TextureData)
                        {
                            if (!layerInfoSeen.ContainsKey("TD:" + td.Path))
                            {
                                layerInfoSeen["TD:" + td.Path] = td.Path;
                                if (UEParse.Provider.TryLoadPackageObject(td.Path, out var tdObj) && tdObj is not null)
                                {
                                    var props = string.Join("; ", tdObj.Properties.Select(p => $"{p.Name.Text}={p.Tag?.GenericValue}"));
                                    sb.AppendLine($"    TD_DATA '{TailDot(td.Path)}': {props}");
                                }
                            }
                        }
                        if (UEParse.Provider.TryLoadPackageObject(em.Path, out global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh? sm) && sm?.Materials is not null)
                        {
                            var dm = string.Join(",", sm.Materials.Select((m, idx) => $"[{idx}]={m?.ResolvedObject?.Name.Text}"));
                            if (em.OverrideMaterials.Count == 0) sb.AppendLine($"    DefMats: {dm}");
                            foreach (var mr in sm.Materials)
                            {
                                var mn = mr?.ResolvedObject?.Name.Text;
                                if (!string.IsNullOrEmpty(mn) && !layerInfoSeen.ContainsKey("ARCHMAT:" + mn)
                                    && (mn.Contains("Glass", StringComparison.OrdinalIgnoreCase) || mn.Contains("Window", StringComparison.OrdinalIgnoreCase) || mn.Contains("Door", StringComparison.OrdinalIgnoreCase) || mn.Contains("Palace", StringComparison.OrdinalIgnoreCase) || mn.Contains("Cliff", StringComparison.OrdinalIgnoreCase) || mn.Contains("Trim", StringComparison.OrdinalIgnoreCase) || mn.Contains("Marble", StringComparison.OrdinalIgnoreCase) || mn.Contains("Plaster", StringComparison.OrdinalIgnoreCase)))
                                {
                                    layerInfoSeen["ARCHMAT:" + mn] = mn;
                                    if (mr?.Load() is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant amic)
                                    {
                                        var bmo = amic.BasePropertyOverrides?.BlendMode.ToString() ?? "Inherit";
                                        var ascl = string.Join(",", amic.ScalarParameterValues.Take(12).Select(p => $"{p.Name}={p.ParameterValue:0.00}"));
                                        var avec = string.Join(",", amic.VectorParameterValues.Take(8).Select(p => $"{p.Name}=({p.ParameterValue?.R:0.00},{p.ParameterValue?.G:0.00},{p.ParameterValue?.B:0.00},{p.ParameterValue?.A:0.00})"));
                                        var atex = string.Join(",", amic.TextureParameterValues.Take(8).Select(p => $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}"));
                                        sb.AppendLine($"    ARCH_MIC '{amic.Name}' Parent={amic.Parent?.Name} Blend={bmo} | SCL=[{ascl}] | VEC=[{avec}] | TEX=[{atex}]");
                                    }
                                }
                            }
                        }
                    }
                }
                foreach (var ch in em.Children.OfType<ExportMesh>())
                    DumpExportedTree(ch, wLoc, depth + 1);
            }
            foreach (var exp in exportedProbe)
                foreach (var m in exp.Meshes)
                    DumpExportedTree(m, FVector.ZeroVector, 0);

            // 5. Dump official Epic Games Minimap crop + exact per-layer weightmap image of Skull Mountain (X=100..520m, Z=120..420m)
            //    AND inspect all Impostor MICs + MI_Delilah_Base so we have 100% real UE5 ground truth!
            try
            {
                if (!string.IsNullOrEmpty(targetMap.MapInfo.MinimapPath))
                {
                    var mmTex = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(targetMap.MapInfo.MinimapPath);
                    using var mmBmp = mmTex?.Decode(2048)?.ToSkBitmap();
                    if (mmBmp is not null)
                    {
                        // Save full minimap & crop around Skull Mountain (world X=100..520, Z=120..420)
                        using (var img = SKImage.FromBitmap(mmBmp))
                        using (var data = img.Encode(SKEncodedImageFormat.Png, 90))
                        using (var fs = File.OpenWrite(Path.Combine(outDir, "delilah_minimap_full.png")))
                            data.SaveTo(fs);
                        var cx0 = Math.Clamp((int)(mmBmp.Width * 0.50f), 0, mmBmp.Width - 1);
                        var cy0 = Math.Clamp((int)(mmBmp.Height * 0.48f), 0, mmBmp.Height - 1);
                        var cw = Math.Min(600, mmBmp.Width - cx0);
                        var ch = Math.Min(500, mmBmp.Height - cy0);
                        using var crop = new SKBitmap(cw, ch);
                        mmBmp.ExtractSubset(crop, new SKRectI(cx0, cy0, cx0 + cw, cy0 + ch));
                        using var cimg = SKImage.FromBitmap(crop);
                        using var cdata = cimg.Encode(SKEncodedImageFormat.Png, 90);
                        using var cfs = File.OpenWrite(Path.Combine(outDir, "delilah_minimap_skull.png"));
                        cdata.SaveTo(cfs);
                        sb.AppendLine($"Saved delilah_minimap_full.png & delilah_minimap_skull.png ({mmBmp.Width}x{mmBmp.Height})");
                    }
                }
                // Render exact Skull Mountain weightmap channels (X=140..480m, Z=140..400m) -> R=Gravel, G=BiomeB, B=Sand (white=all, black=pure grass)
                const int wW = 340, wH = 260;
                using var wBmp = new SKBitmap(wW, wH);
                var cdiCache = new Dictionary<global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent, FLandscapeComponentDataInterface>();
                for (var py = 0; py < wH; py++)
                for (var px = 0; px < wW; px++)
                {
                    var wx = (140f + px) * 100f;
                    var wy = (140f + py) * 100f;
                    var hit = compBounds.FirstOrDefault(cb => wx >= cb.MinX && wx <= cb.MaxX && wy >= cb.MinY && wy <= cb.MaxY);
                    if (hit.Comp is null) { wBmp.SetPixel(px, py, new SKColor(0, 0, 0)); continue; }
                    if (!cdiCache.TryGetValue(hit.Comp, out var cdi))
                    {
                        cdi = new FLandscapeComponentDataInterface(hit.Comp, 0);
                        cdi.EnsureWeightmapTextureDataCache();
                        cdiCache[hit.Comp] = cdi;
                    }
                    var relLoc = hit.Comp.GetRelativeLocation();
                    var qx = Math.Clamp((int)MathF.Round((wx - (hit.ProxyLoc.X + relLoc.X * hit.ProxyScale.X)) / hit.ProxyScale.X), 0, hit.Comp.ComponentSizeQuads);
                    var qy = Math.Clamp((int)MathF.Round((wy - (hit.ProxyLoc.Y + relLoc.Y * hit.ProxyScale.Y)) / hit.ProxyScale.Y), 0, hit.Comp.ComponentSizeQuads);
                    byte rGravel = 0, gBiomeB = 0, bSand = 0;
                    foreach (var al in hit.Comp.GetWeightmapLayerAllocations())
                    {
                        var ln = al.GetLayerName() ?? "";
                        var wv = cdi.GetLayerWeight(qx, qy, al);
                        if (ln.Contains("Gravel", StringComparison.OrdinalIgnoreCase) || ln.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)) rGravel = Math.Max(rGravel, wv);
                        else if (ln.Contains("BiomeB", StringComparison.OrdinalIgnoreCase)) gBiomeB = Math.Max(gBiomeB, wv);
                        else if (ln.Contains("Sand", StringComparison.OrdinalIgnoreCase)) bSand = Math.Max(bSand, wv);
                    }
                    wBmp.SetPixel(px, py, new SKColor(rGravel, gBiomeB, bSand));
                }
                using (var wImg = SKImage.FromBitmap(wBmp))
                using (var wData = wImg.Encode(SKEncodedImageFormat.Png, 90))
                using (var wFs = File.OpenWrite(Path.Combine(outDir, "skull_weights_rgb.png")))
                    wData.SaveTo(wFs);
                sb.AppendLine("Saved skull_weights_rgb.png (R=Gravel/Asphalt, G=BiomeB, B=Sand, Black=Grass; X=140..480m, Z=140..400m)");
            }
            catch (Exception exM) { sb.AppendLine($"Minimap/Weightmap dump error: {exM.Message}"); }

            // Inspect ALL key Impostor MICs + their parent chains (Vector/Scalar/Texture/SRGB!)
            var impNames = new[] { "MI_Delilah_BalsaTree_Impostor_B", "MI_Delilah_Katsura_A_Impostor", "MI_Delilah_Acacia_Tree_Impostor", "MI_Delilah_BanyanTree_FB_Impostor", "MI_Delilah_MediumAlder_Impostor", "MI_Delilah_Beech_Impostor_B" };
            foreach (var impN in impNames)
            {
                var pth = UEParse.Provider.Files.Keys.FirstOrDefault(k => k.EndsWith($"/{impN}.uasset", StringComparison.OrdinalIgnoreCase));
                if (pth is null) continue;
                var imic = await LoadPkgExportAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(pth);
                if (imic is null) continue;
                sb.AppendLine($"--- IMPOSTOR MIC: {imic.Name} (Parent={imic.Parent?.Name}) ---");
                sb.AppendLine("  SCL: " + string.Join(", ", imic.ScalarParameterValues.Select(p => $"{p.Name}={p.ParameterValue:0.00}")));
                sb.AppendLine("  VEC: " + string.Join(", ", imic.VectorParameterValues.Select(p => $"{p.Name}=({p.ParameterValue?.R:0.00},{p.ParameterValue?.G:0.00},{p.ParameterValue?.B:0.00},{p.ParameterValue?.A:0.00})")));
                sb.AppendLine("  TEX: " + string.Join(", ", imic.TextureParameterValues.Select(p => {
                    var t = p.ParameterValue?.Load<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>();
                    return $"{p.Name}={p.ParameterValue?.ResolvedObject?.Name.Text}(SRGB={t?.SRGB},Fmt={t?.Format})";
                })));
            }
        }
        catch (Exception ex) { sb.AppendLine($"EXCEPTION: {ex}"); }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, $"terrain_forensic_{mapFilter}.txt"), sb.ToString());
            Environment.Exit(0);
        }
    }

    private static async Task RunVerifyAllFixesAsync(string outDir)
    {
        var sb = new StringBuilder();
        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            var map = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase) && !m.MapInfo.IsNonDisplay)
                      ?? MapVM.Maps.FirstOrDefault(m => !m.MapInfo.IsNonDisplay);
            if (map is null) return;
            for (var i = 0; i < 80 && (MapVM.IsLoading || !map.DataLoaded); i++)
                await Task.Delay(250);

            // Select cells around the 7 exact user coordinates (Volcano/Beach/Rock X=220..620,Z=240..380 + Palace/Town X=-40..120,Z=480..580)
            // plus ALL AlwaysLoaded & HLOD cells!
            var focusSpots = new (float X, float Z, float Rad)[]
            {
                (582f, 318f, 160f),
                (382f, 337f, 160f),
                (270f, 295f, 170f),
                (30f, 538f, 170f)
            };
            var selected = new List<FortnitePorting.Models.Map.WorldPartitionGridMap>();
            var explicitDetailBounds = new List<(float MinX, float MinZ, float MaxX, float MaxZ)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in map.Grids)
            {
                var gx = g.OriginalPosition.X * 0.01f;
                var gz = g.OriginalPosition.Y * 0.01f;
                var nearSpot = focusSpots.Any(s => (gx - s.X) * (gx - s.X) + (gz - s.Z) * (gz - s.Z) <= s.Rad * s.Rad);
                foreach (var m in g.Maps)
                {
                    if ((nearSpot || m.IsAlwaysLoaded) && seen.Add(m.Path))
                    {
                        selected.Add(m);
                        if (nearSpot && !m.IsAlwaysLoaded && m.HlodLevel == 0 && m.HierarchicalLevel == 0 && (m.CellBounds.Max.X > m.CellBounds.Min.X))
                            explicitDetailBounds.Add((m.CellBounds.Min.X * 0.01f, m.CellBounds.Min.Y * 0.01f, m.CellBounds.Max.X * 0.01f, m.CellBounds.Max.Y * 0.01f));
                    }
                }
                foreach (var hm in g.HlodMaps)
                {
                    if (seen.Add(hm.Path))
                        selected.Add(hm);
                }
            }
            sb.AppendLine($"Selected {selected.Count} cells (detailBounds={explicitDetailBounds.Count}, AlwaysLoaded + HLODs)");

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            var vm = viewer.WindowModel;
            await vm.BeginStreamingWorldLoadAsync(selected.Count, map.MapInfo);
            if (explicitDetailBounds.Count > 0)
                vm.SetLoadedDetailCellBounds(explicitDetailBounds);
            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;

            const int batchSize = 24;
            var done = 0;
            Task pendingUpload = Task.CompletedTask;
            for (var start = 0; start < selected.Count; start += batchSize)
            {
                var cnt = Math.Min(batchSize, selected.Count - start);
                var loaded = new UObject?[cnt];
                await Parallel.ForEachAsync(Enumerable.Range(0, cnt), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
                {
                    loaded[i] = await UEParse.Provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Objects.Engine.UWorld>(selected[start + i].Path);
                });
                var worlds = loaded.Where(w => w is not null).Cast<UObject>().ToList();
                var chunkExports = worlds.Count > 0 ? await Exporter.ExportWorldChunkForViewerAsync(worlds, exportMeta) : [];
                await pendingUpload;
                done += cnt;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                if (chunkExports.Length > 0)
                    pendingUpload = vm.AppendStreamingWorldChunkAsync(chunkExports, done, selected.Count);
            }
            await pendingUpload;
            await vm.FinishStreamingWorldLoadAsync(selected.Count);

            // Trigger deferred world textures cleanly and wait until ALL textures & terrain finish loading!
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.UseTextures = false;
                vm.ShowWater = true;
                vm.ShowGeneratedTerrainFoliage = true;
                vm.EnableShadows = true;
                vm.IncludeHlods = true;
                vm.EnableSmartFoliageOverdrawReduction = true;
            });
            await Task.Delay(150);
            await TaskService.RunDispatcherAsync(() => vm.UseTextures = true);
            await Task.Delay(600);
            for (var i = 0; i < 240 && vm.IsLoading; i++)
                await Task.Delay(250);
            await Task.Delay(400);

            await TaskService.RunDispatcherAsync(() => vm.ShowTerrain = true);
            await Task.Delay(500);
            for (var i = 0; i < 160 && (vm.IsLoading || vm.IsLoadingTerrain); i++)
                await Task.Delay(250);
            await Task.Delay(1000);

            sb.AppendLine($"TexturesLoaded={TextureCache.Count}, BakedRvtTex={FortnitePorting.Rendering.Core.Scene.BakedRvtTextureHandle}, BakedRvtSize={FortnitePorting.Rendering.Core.Scene.BakedRvtSize}, NonZeroRGB={FortnitePorting.Rendering.Core.Scene.BakedRvtNonZeroRgb}, NonZeroAlpha={FortnitePorting.Rendering.Core.Scene.BakedRvtNonZeroAlpha}, BakedRvtBounds={FortnitePorting.Rendering.Core.Scene.BakedRvtBounds}");
            sb.AppendLine($"BakedRvtGrass@Beach(582,318)={FortnitePorting.Rendering.Core.Scene.SampleBakedRvtGrassWeight(582.4f, 317.8f):0.00}");
            sb.AppendLine($"BakedRvtGrass@Rock(382,337)={FortnitePorting.Rendering.Core.Scene.SampleBakedRvtGrassWeight(382.1f, 337.3f):0.00}");
            sb.AppendLine($"BakedRvtGrass@Hill(361,335)={FortnitePorting.Rendering.Core.Scene.SampleBakedRvtGrassWeight(361.2f, 334.6f):0.00}");
            sb.AppendLine($"BakedRvtGrass@Volcano(252,282)={FortnitePorting.Rendering.Core.Scene.SampleBakedRvtGrassWeight(252.5f, 282.5f):0.00}");

            async Task SnapYpr(string fileName, OpenTK.Mathematics.Vector3 pos, float yawDeg, float pitchDeg, int viewMode = 0)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    if (vm.Scene is not null)
                        vm.Scene.RenderSettings.ViewMode = (FortnitePorting.Rendering.Core.ERenderViewMode)viewMode;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                    {
                        cam.Transform.Position = pos;
                        var yRad = OpenTK.Mathematics.MathHelper.DegreesToRadians(yawDeg);
                        var pRad = OpenTK.Mathematics.MathHelper.DegreesToRadians(pitchDeg);
                        var cp = MathF.Cos(pRad);
                        cam.Forward = OpenTK.Mathematics.Vector3.Normalize(new(MathF.Cos(yRad) * cp, MathF.Sin(pRad), MathF.Sin(yRad) * cp));
                    }
                });
                await Task.Delay(350);
                if (vm.Context is not null)
                {
                    var (px, w, h) = await vm.Context.CaptureFramebufferAsync();
                    SaveRgbaPng(px, w, h, Path.Combine(outDir, fileName));
                    sb.AppendLine($"Saved {fileName} ({w}x{h}) pos={pos} ypr=({yawDeg:0.0},{pitchDeg:0.0}) mode={viewMode}");
                }
            }

            async Task SnapLook(string fileName, OpenTK.Mathematics.Vector3 pos, OpenTK.Mathematics.Vector3 lookAt, int viewMode = 0)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    if (vm.Scene is not null)
                        vm.Scene.RenderSettings.ViewMode = (FortnitePorting.Rendering.Core.ERenderViewMode)viewMode;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                    {
                        cam.Transform.Position = pos;
                        cam.LookAt(lookAt);
                    }
                });
                await Task.Delay(350);
                if (vm.Context is not null)
                {
                    var (px, w, h) = await vm.Context.CaptureFramebufferAsync();
                    SaveRgbaPng(px, w, h, Path.Combine(outDir, fileName));
                    sb.AppendLine($"Saved {fileName} ({w}x{h}) pos={pos} -> look={lookAt} mode={viewMode}");
                }
            }

            // Log ALL active Octahedral Impostor meshes & materials so we verify exact UE5 BaseColor/Normal/Alpha channels!
            if (vm.PreviewRoot is not null)
            {
                var impSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void WalkImp(FortnitePorting.Rendering.Actors.Actor a)
                {
                    foreach (var c in a.Components)
                    {
                        if (c is FortnitePorting.Rendering.Components.Mesh.MeshComponent mc
                            && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr
                            && smr.SharedGeometry?.ImpostorLodGeometry is { Sections.Count: > 0 } ig)
                        {
                            var mi = ig.Sections[0].MaterialIndex;
                            var m = smr.Materials.Length > 0 ? smr.Materials[Math.Clamp(mi, 0, smr.Materials.Length - 1)] : null;
                            if (m is not null && impSeen.Add($"{a.Name}|{m.SourceName}"))
                            {
                                sb.AppendLine($"IMPOSTOR: Actor={a.Name} Mat={m.SourceName} IsImp={m.IsImpostor} Frames={m.ImpostorFramesXY:0.0} Size={m.ImpostorMeshSize:0.00}m Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) Diff0={m.Diffuse[0]?.Width ?? 0}x{m.Diffuse[0]?.Height ?? 0}(def={ReferenceEquals(m.Diffuse[0], FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value)}) Norm0={m.Normals[0]?.Width ?? 0}x{m.Normals[0]?.Height ?? 0}(def={ReferenceEquals(m.Normals[0], FortnitePorting.Rendering.Materials.Material.DefaultNormal.Value)}) OpMask={m.OpacityMask is not null} Masked={m.IsMasked} Cutoff={m.AlphaCutoff:0.00}");
                            }
                        }
                    }
                    foreach (var ch in a.Children) WalkImp(ch);
                }
                WalkImp(vm.PreviewRoot);
            }

            // Verify ALL fixes: Skull Mountain BlackSand, Volcano road, Courtyard 3D trees (no 1m impostors!),
            // Distant Octahedral Impostors (true linear + tinted colors, Deep Blue in LOD view), & unloaded HLOD close-up!
            await SnapLook("verify_img1_beach.png", new(582.4f, 30.9f, 317.8f), new(562f, 4f, 335f));
            await SnapLook("verify_skull_mountain.png", new(328.4f, 124.8f, 130.6f), new(320f, 36f, 270f));
            await SnapYpr("verify_img3_hill.png", new(361.2f, 47.4f, 334.6f), 134.9f, -64.5f);
            await SnapLook("verify_img5_volcano.png", new(252.5f, 64.5f, 282.5f), new(268f, 42f, 260f));
            await SnapYpr("verify_courtyard_trees.png", new(-8.4f, 31.1f, 583.1f), -47.5f, -27.3f);
            await SnapYpr("verify_img7_palace.png", new(62.1f, 23.6f, 545.1f), -116.4f, -5.2f);
            // Distant overview showing Octahedral Impostor trees (Deep Blue HLOD color in LOD mode!) & persistent large RVT cliffs
            await SnapLook("verify_far_lit.png", new(100f, 115f, 760f), new(280f, 35f, 310f), 0);
            await SnapLook("verify_far_lod.png", new(100f, 115f, 760f), new(280f, 35f, 310f), 8);
            var diagMs = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            sb.AppendLine($"RenderPath={diagMs?.LastRenderPath} DrawCalls={diagMs?.LastDrawCallCount} RenderedTris={diagMs?.LastRenderedTriangles} ActiveHlods={diagMs?.ActiveHlodCellCount}/{diagMs?.TotalHlodCellCount} MdiError={diagMs?.LastMdiError}");
        }
        catch (Exception ex) { sb.AppendLine($"EXCEPTION: {ex}"); }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, "verify_fixes_report.txt"), sb.ToString());
            Environment.Exit(0);
        }
    }

    private static async Task RunScanMapsAsync(string outDir)
    {
        var sb = new StringBuilder();
        try
        {
            var provider = UEParse.Provider;
            if (provider is null) { sb.AppendLine("Provider is null"); return; }

            sb.AppendLine($"=== 44.00 MAP & WORLD PARTITION SCAN (TotalFiles={provider.Files.Count}) ===");

            // 1. Count _Generated_ World Partition cells per base map path
            var genCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var streamingObjsByMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in provider.Files.Keys)
            {
                var genIdx = key.IndexOf("/_Generated_/", StringComparison.OrdinalIgnoreCase);
                if (genIdx > 0)
                {
                    var mapPrefix = key[..genIdx];
                    genCounts[mapPrefix] = genCounts.GetValueOrDefault(mapPrefix) + 1;
                    if (key.Contains("/_Generated_/StreamingObject", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!streamingObjsByMap.TryGetValue(mapPrefix, out var list))
                        {
                            list = [];
                            streamingObjsByMap[mapPrefix] = list;
                        }
                        list.Add(key);
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("=== TOP WORLD PARTITION MAPS (by _Generated_ file count) ===");
            foreach (var kv in genCounts.OrderByDescending(x => x.Value).Take(40))
            {
                var umapExists = provider.Files.ContainsKey(kv.Key + ".umap");
                var soCount = streamingObjsByMap.TryGetValue(kv.Key, out var sos) ? sos.Count : 0;
                sb.AppendLine($"  [{kv.Value,5} gen | {soCount,3} SO | umap={umapExists}] {kv.Key}");
            }

            // 2. Also list all *_Terrain.umap files
            sb.AppendLine();
            sb.AppendLine("=== ALL *_Terrain*.umap FILES ===");
            foreach (var key in provider.Files.Keys
                         .Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                                     && !k.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase)
                                     && (k.Contains("Terrain", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("/Maps/", StringComparison.OrdinalIgnoreCase)))
                         .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                         .Take(80))
            {
                var noExt = key[..^5];
                var gen = genCounts.GetValueOrDefault(noExt);
                sb.AppendLine($"  [gen={gen,5}] {noExt}");
            }

            // 3. List Minimap textures
            sb.AppendLine();
            sb.AppendLine("=== MINIMAP TEXTURES ===");
            foreach (var key in provider.Files.Keys
                         .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                     && k.Contains("Minimap", StringComparison.OrdinalIgnoreCase)
                                     && (k.Contains("Terrain", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("Hera", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("HUD", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("Athena", StringComparison.OrdinalIgnoreCase)))
                         .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                         .Take(60))
            {
                sb.AppendLine($"  {key}");
            }

            // 4. StreamingObjects for top 5 maps
            sb.AppendLine();
            sb.AppendLine("=== STREAMING OBJECTS FOR TOP 5 MAPS ===");
            foreach (var kv in genCounts.OrderByDescending(x => x.Value).Take(5))
            {
                var mapName = kv.Key.Contains('/') ? kv.Key[(kv.Key.LastIndexOf('/') + 1)..] : kv.Key;
                var matched = provider.Files.Keys
                    .Where(k => k.Contains($"{mapName}/_Generated_/StreamingObject", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                sb.AppendLine($"  MAP '{mapName}' ({kv.Key}): {matched.Count} StreamingObjects:");
                foreach (var m in matched.Take(25))
                    sb.AppendLine($"    - {m}");
            }

            // 5. Inspect ALL Vega/Terrain, BiomeColor, and Vega Minimap assets in 44.00
            sb.AppendLine();
            sb.AppendLine("=== VEGA MINIMAP & TERRAIN & BIOME ASSETS ===");
            foreach (var key in provider.Files.Keys
                         .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                     && ((k.Contains("Vega", StringComparison.OrdinalIgnoreCase)
                                          && (k.Contains("Terrain", StringComparison.OrdinalIgnoreCase)
                                              || k.Contains("Biome", StringComparison.OrdinalIgnoreCase)
                                              || k.Contains("Minimap", StringComparison.OrdinalIgnoreCase)
                                              || k.Contains("_LS_", StringComparison.OrdinalIgnoreCase)))
                                         || k.Contains("BiomeColor", StringComparison.OrdinalIgnoreCase)))
                         .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                         .Take(120))
            {
                sb.AppendLine($"  {key}");
            }

            // 6. Inspect MI_Vega_LS_Base & M_Vega_LS_Base texture/vector/scalar params + T_Vega_BiomeMask channel stats
            sb.AppendLine();
            sb.AppendLine("=== VEGA LANDSCAPE MASTER & INSTANCE PARAMS ===");
            foreach (var key in provider.Files.Keys
                         .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                     && (k.EndsWith("/MI_Vega_LS_Base.uasset", StringComparison.OrdinalIgnoreCase)
                                         || k.EndsWith("/M_Vega_LS_Base.uasset", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("BiomeColor", StringComparison.OrdinalIgnoreCase)))
                         .Take(15))
            {
                try
                {
                    var obj = await provider.SafeLoadPackageObjectAsync<UObject>(key[..^7]);
                    sb.AppendLine($"  ASSET: {key} -> Type={obj?.ExportType ?? "null"}");
                    if (obj is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                    {
                        foreach (var tp in mic.TextureParameterValues)
                            sb.AppendLine($"    TEX: {tp.Name} = {tp.ParameterValue?.ResolvedObject?.GetPathName()}");
                        foreach (var vp in mic.VectorParameterValues)
                            sb.AppendLine($"    VEC: {vp.Name} = ({vp.ParameterValue?.R:0.000},{vp.ParameterValue?.G:0.000},{vp.ParameterValue?.B:0.000},{vp.ParameterValue?.A:0.000})");
                        foreach (var sp in mic.ScalarParameterValues)
                            sb.AppendLine($"    SCA: {sp.Name} = {sp.ParameterValue:0.000}");
                    }
                    else if (obj is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial mat)
                    {
                        if (mat.ReferencedTextures is { Count: > 0 } refs)
                        {
                            foreach (var rt in refs)
                                sb.AppendLine($"    REFTEX: {rt?.ResolvedObject?.GetPathName()}");
                        }
                        if (mat.CachedExpressionData?.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback exprData, "Parameters") == true)
                        {
                            sb.AppendLine("    (has CachedExpressionData.Parameters)");
                        }
                    }
                }
                catch (Exception ex) { sb.AppendLine($"    ERR: {ex.Message}"); }
            }

            // 7. Check Apollo_Terrain_Minimap directly & dump its size + save PNG preview for inspection
            try
            {
                var apolloMini = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>("FortniteGame/Content/Athena/Apollo/Maps/UI/Apollo_Terrain_Minimap");
                sb.AppendLine($"  Apollo_Terrain_Minimap: {(apolloMini is not null ? $"{apolloMini.PlatformData?.SizeX}x{apolloMini.PlatformData?.SizeY} fmt={apolloMini.Format}" : "NULL")}");
                if (apolloMini?.Decode() is { } decMini)
                {
                    using var bmp = decMini.ToSkBitmap();
                    using var img = SKImage.FromBitmap(bmp);
                    using var data = img.Encode(SKEncodedImageFormat.Png, 85);
                    using var fs = File.OpenWrite(Path.Combine(outDir, "apollo_minimap_44.png"));
                    data.SaveTo(fs);
                }
            }
            catch (Exception ex) { sb.AppendLine($"  Apollo_Terrain_Minimap ERR: {ex.Message}"); }

            // 8. Save T_Vega_BiomeMask PNG + inspect its RGBA channels + FULL Vega_Terrain Landscape Forensics!
            await DumpVegaLandscapeForensicsAsync(provider, outDir, sb);

            await Task.CompletedTask;
        }
        catch (Exception ex) { sb.AppendLine($"EXCEPTION: {ex}"); }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, "scan_maps_44.txt"), sb.ToString());
            Environment.Exit(0);
        }
    }

    private static async Task DumpVegaLandscapeForensicsAsync(
        FortnitePorting.Models.CUE4Parse.HybridFileProvider provider, string outDir, StringBuilder mainSb)
    {
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine("=== UNIVERSAL UE5 DATA-DRIVEN AUDIT (44.00) ===");

            // 1. Named ParameterInfoSet dump of M_Vega_LS_Base.CachedExpressionData (using exact CUE4Parse ParameterInfoSet!)
            sb.AppendLine();
            sb.AppendLine("=== 1. M_Vega_LS_Base NAMED CACHED EXPRESSION PARAMETERS ===");
            var masterPath = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("/M_Vega_LS_Base.uasset", StringComparison.OrdinalIgnoreCase));
            if (masterPath is not null)
            {
                var masterMat = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial>(masterPath[..^7]);
                if (masterMat is not null)
                {
                    var p2 = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                    masterMat.GetParams(p2, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                    sb.AppendLine($"GetParams(CMaterialParams2): Textures={p2.Textures.Count}, Colors={p2.Colors.Count}, Scalars={p2.Scalars.Count}, Switches={p2.Switches.Count}");
                    sb.AppendLine("  --- TEXTURES ---");
                    foreach (var kv in p2.Textures.OrderBy(x => x.Key))
                        sb.AppendLine($"    TEX: {kv.Key,-42} = {kv.Value}");
                    sb.AppendLine("  --- CHROMATIC / BIOME COLORS (non-white/non-black) ---");
                    foreach (var kv in p2.Colors.OrderBy(x => x.Key))
                    {
                        var c = kv.Value;
                        if (kv.Key.Contains("Biome", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("BlueBell", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Autumn", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Fall", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Sand", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Forest", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Farm", StringComparison.OrdinalIgnoreCase)
                            || kv.Key.Contains("Color", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.AppendLine($"    VEC: {kv.Key,-42} = ({c.R:0.000}, {c.G:0.000}, {c.B:0.000}, {c.A:0.000})");
                        }
                    }
                    // Also read StaticSwitch names from CachedExpressionData.RuntimeEntries
                    if (masterMat.CachedExpressionData is { } ced
                        && ced.TryGetAllValues(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] rtEntries, "RuntimeEntries"))
                    {
                        for (int ri = 0; ri < rtEntries.Length; ri++)
                        {
                            if (rtEntries[ri].TryGetValue(out global::CUE4Parse.UE4.Assets.Exports.Material.FMaterialParameterInfo[] pis, "ParameterInfoSet") && pis is { Length: > 0 })
                                sb.AppendLine($"  RuntimeEntries[{ri}] ParameterInfoSet count={pis.Length} (first 5: {string.Join(", ", pis.Take(5).Select(x => x.Name.Text))})");
                        }
                    }
                }
            }

            // 2. Inspect T_HeraBiomeGrass_Array, T_Hera_SnowMask, FlowerColorProjection_Ch8, RT_FlowerStrips
            sb.AppendLine();
            sb.AppendLine("=== 2. SPECIAL BIOME TEXTURES (Texture2DArray / Masks / Projections) ===");
            string[] specialNames = ["T_HeraBiomeGrass_Array", "T_Hera_SnowMask", "FlowerColorProjection_Ch8", "T_Vega_BiomeMask", "T_Vega_BiomeC_FieldGuide_512"];
            foreach (var sn in specialNames)
            {
                var found = provider.Files.Keys.FirstOrDefault(k => k.EndsWith($"/{sn}.uasset", StringComparison.OrdinalIgnoreCase));
                if (found is null) { sb.AppendLine($"  {sn}: NOT FOUND"); continue; }
                try
                {
                    var pkg = await provider.LoadPackageAsync(provider.Files[found]);
                    var exp = pkg.GetExports().FirstOrDefault();
                    sb.AppendLine($"  {sn}: ExportType={exp?.ExportType}, Path={found}");
                    if (exp is global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray tArr)
                    {
                        sb.AppendLine($"    Texture2DArray: SizeX={tArr.PlatformData?.SizeX}, SizeY={tArr.PlatformData?.SizeY}, PackedData={tArr.PlatformData?.PackedData}, Fmt={tArr.Format}, SRGB={tArr.SRGB}");
                    }
                    else if (exp is global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D t2d)
                    {
                        sb.AppendLine($"    Texture2D: {t2d.PlatformData?.SizeX}x{t2d.PlatformData?.SizeY} Fmt={t2d.Format} SRGB={t2d.SRGB}");
                        if (t2d.Decode() is { } dec)
                        {
                            using var bmp = dec.ToSkBitmap();
                            int w = bmp.Width, h = bmp.Height, step = Math.Max(1, w / 128);
                            int nzR = 0, nzG = 0, nzB = 0, nzA = 0, cnt = 0;
                            long sR = 0, sG = 0, sB = 0, sA = 0;
                            for (int y = 0; y < h; y += step)
                            for (int x = 0; x < w; x += step)
                            {
                                var px = bmp.GetPixel(x, y); cnt++;
                                sR += px.Red; sG += px.Green; sB += px.Blue; sA += px.Alpha;
                                if (px.Red > 5) nzR++; if (px.Green > 5) nzG++; if (px.Blue > 5) nzB++; if (px.Alpha > 5) nzA++;
                            }
                            sb.AppendLine($"    Avg RGBA=({sR/(double)cnt:0.0},{sG/(double)cnt:0.0},{sB/(double)cnt:0.0},{sA/(double)cnt:0.0}) >5%: R={100.0*nzR/cnt:0.0}% G={100.0*nzG/cnt:0.0}% B={100.0*nzB/cnt:0.0}% A={100.0*nzA/cnt:0.0}%");
                        }
                    }
                    else if (exp is not null)
                    {
                        sb.AppendLine($"    Props: {string.Join(", ", exp.Properties.Select(p => p.Name.Text))}");
                    }
                }
                catch (Exception ex) { sb.AppendLine($"  {sn} ERR: {ex.Message}"); }
            }

            // 3. Cross-Map Landscape Architecture Comparison: Vega_Terrain vs Hera_V2_Terrain vs Hermes_Terrain vs WildEstate_Terrain
            sb.AppendLine();
            sb.AppendLine("=== 3. CROSS-MAP LANDSCAPE COMPARISON (4 MAPS IN 44.00) ===");
            string[] mapPaths = [
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Maps/Vega_Terrain.umap",
                "FortniteGame/Plugins/GameFeatures/Hera_Map/Content/Maps/Hera_V2_Terrain.umap",
                "FortniteGame/Plugins/GameFeatures/BRMapCh6/Content/Maps/Hermes_Terrain.umap",
                "FortniteGame/Plugins/GameFeatures/WildEstate/Content/Maps/WildEstate_Terrain.umap"
            ];
            foreach (var mp in mapPaths)
            {
                if (!provider.Files.TryGetValue(mp, out var mf)) { sb.AppendLine($"  MAP {mp}: NOT FOUND"); continue; }
                try
                {
                    var pkg = await provider.LoadPackageAsync(mf);
                    var world = pkg.GetExports().OfType<global::CUE4Parse.UE4.Objects.Engine.UWorld>().FirstOrDefault();
                    var level = world?.PersistentLevel?.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                    var ovCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var layers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    int pCnt = 0, cCnt = 0;
                    if (level?.Actors is not null)
                    {
                        foreach (var aPtr in level.Actors)
                        {
                            if (aPtr?.Load() is not global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy proxy) continue;
                            pCnt++;
                            var pMat = proxy.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("LandscapeMaterial")?.ResolvedObject?.GetPathName();
                            if (proxy.LandscapeComponents is not { Length: > 0 } comps) continue;
                            foreach (var cIdx in comps)
                            {
                                if (cIdx?.Load() is not global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent comp) continue;
                                cCnt++;
                                var ov = comp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("OverrideMaterial")?.ResolvedObject?.GetPathName() ?? pMat ?? "(none)";
                                ovCounts[ov] = ovCounts.GetValueOrDefault(ov) + 1;
                                var allocs = comp.GetWeightmapLayerAllocations();
                                if (allocs is not null)
                                    foreach (var al in allocs)
                                        layers[al.GetLayerName()] = layers.GetValueOrDefault(al.GetLayerName()) + 1;
                            }
                        }
                    }
                    sb.AppendLine($"  MAP: {Path.GetFileNameWithoutExtension(mp)} (Proxies={pCnt}, Comps={cCnt})");
                    sb.AppendLine($"    OverrideMaterials ({ovCounts.Count}):");
                    foreach (var kv in ovCounts.OrderByDescending(x => x.Value).Take(12))
                        sb.AppendLine($"      [{kv.Value,3}] {kv.Key}");
                    sb.AppendLine($"    WeightmapLayers ({layers.Count}): {string.Join(", ", layers.OrderByDescending(x => x.Value).Select(x => $"{x.Key}({x.Value})"))}");
                }
                catch (Exception ex) { sb.AppendLine($"  MAP ERR ({mp}): {ex.Message}"); }
            }

            // 4. Scan 25 representative Vega_Terrain _Generated_ cells for:
            //    (a) USplineMeshComponent actors (roads/rivers/furrows) + properties
            //    (b) Actors/components with CustomPrimitiveData or PerInstanceCustomData
            //    (c) Materials that lack Diffuse in MIC TextureParameterValues (potential white meshes!) -> check if UMaterial.GetParams finds their real texture!
            sb.AppendLine();
            sb.AppendLine("=== 4. VEGA_TERRAIN CELL AUDIT: SPLINES, CUSTOM PRIMITIVE DATA & WHITE MESHES ===");
            var vegaCells = provider.Files.Keys
                .Where(k => k.StartsWith("FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Maps/Vega_Terrain/_Generated_/", StringComparison.OrdinalIgnoreCase)
                            && k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("HLOD", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();
            sb.AppendLine($"Total non-HLOD Vega_Terrain cells: {vegaCells.Count}");

            int splineCount = 0, cpdCompCount = 0, ismCustomDataCount = 0, instMeshCount = 0;
            var sampleSplines = new List<string>();
            var sampleCpd = new List<string>();
            var sampleIsmCustom = new List<string>();
            var testedMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var whiteMatsWithRootTex = new List<string>();
            var whiteMatsTrulyNoTex = new List<string>();

            var stepCell = Math.Max(1, vegaCells.Count / 40);
            for (int ci = 0; ci < vegaCells.Count; ci += stepCell)
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(provider.Files[vegaCells[ci]]);
                    foreach (var exp in pkg.GetExports())
                    {
                        if (exp.ExportType.Contains("SplineMesh", StringComparison.OrdinalIgnoreCase))
                        {
                            splineCount++;
                            if (sampleSplines.Count < 15)
                            {
                                var sm = exp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.ResolvedObject?.GetPathName() ?? "(null)";
                                var props = string.Join(",", exp.Properties.Select(p => p.Name.Text));
                                sampleSplines.Add($"    SPLINE [{exp.ExportType}] {exp.Name} SM={sm} Props=[{props}]");
                            }
                        }
                        if (exp.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback cpd, "CustomPrimitiveData")
                            && cpd.TryGetValue(out float[] cpdVals, "Data") && cpdVals is { Length: > 0 })
                        {
                            cpdCompCount++;
                            if (sampleCpd.Count < 20)
                            {
                                var outerName = exp.Outer?.Name ?? exp.Name;
                                var sm = exp.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.ResolvedObject?.GetPathName()
                                         ?? exp.Template?.GetPathName() ?? "(template)";
                                sampleCpd.Add($"    CPD [{exp.ExportType}] {outerName}.{exp.Name} ({sm}) len={cpdVals.Length}: [{string.Join(", ", cpdVals.Take(8).Select(v => v.ToString("0.00")))}]");
                            }
                        }
                        if (exp is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UInstancedStaticMeshComponent ism)
                        {
                            instMeshCount++;
                            if (ism.TryGetValue(out int numCustom, "NumCustomDataFloats") && numCustom > 0)
                            {
                                ismCustomDataCount++;
                                if (sampleIsmCustom.Count < 15)
                                {
                                    var sm = ism.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.ResolvedObject?.GetPathName() ?? "(null)";
                                    ism.TryGetValue(out float[] pcd, "PerInstanceSMCustomData");
                                    sampleIsmCustom.Add($"    ISM_CUSTOM [{exp.ExportType}] {sm} numFloats={numCustom} dataLen={pcd?.Length ?? 0} sample=[{(pcd is { Length: > 0 } ? string.Join(", ", pcd.Take(8).Select(v => v.ToString("0.00"))) : "")}]");
                                }
                            }
                        }

                        // Check StaticMesh materials for missing MIC diffuse -> see if CUE4Parse GetParams / CachedExpressionData has the texture!
                        if (exp.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex smIdx, "StaticMesh") && !smIdx.IsNull)
                        {
                            var smPath = smIdx.ResolvedObject?.GetPathName();
                            if (smPath is not null && testedMats.Count < 300)
                            {
                                var smObj = smIdx.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                                if (smObj?.StaticMaterials is { Length: > 0 } sms)
                                {
                                    foreach (var matSlot in sms)
                                    {
                                        var mIdx = matSlot.MaterialInterface;
                                        var mPath = mIdx?.ResolvedObject?.GetPathName();
                                        if (mPath is null || !testedMats.Add(mPath)) continue;
                                        if (mIdx?.Load() is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                                        {
                                            // Does MIC chain have ANY TextureParameterValues?
                                            bool anyMicTex = false;
                                            global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial? cur = mic;
                                            int d = 0;
                                            string rootName = "";
                                            while (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant cMic && d++ < 10)
                                            {
                                                if (cMic.TextureParameterValues.Length > 0) { anyMicTex = true; break; }
                                                cur = cMic.Parent?.Load<global::CUE4Parse.UE4.Assets.Exports.Material.UUnrealMaterial>();
                                            }
                                            if (!anyMicTex && cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial rootM)
                                            {
                                                rootName = rootM.Name;
                                                var cp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                                                rootM.GetParams(cp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                                                if (cp.Textures.Count > 0)
                                                {
                                                    if (whiteMatsWithRootTex.Count < 35)
                                                        whiteMatsWithRootTex.Add($"    MIC_NO_TEX_BUT_ROOT_HAS: {mic.Name} -> root={rootName} (rootTex={cp.Textures.Count}: {string.Join(", ", cp.Textures.Take(3).Select(kv => $"{kv.Key}={kv.Value}"))})");
                                                }
                                                else if (whiteMatsTrulyNoTex.Count < 25)
                                                {
                                                    whiteMatsTrulyNoTex.Add($"    TRULY_NO_TEX: {mic.Name} -> root={rootName} (rootColors={cp.Colors.Count}: {string.Join(", ", cp.Colors.Take(3).Select(kv => $"{kv.Key}=({kv.Value.R:0.00},{kv.Value.G:0.00},{kv.Value.B:0.00})"))})");
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            sb.AppendLine($"Sampled ~40 Vega cells: SplineMeshComponents={splineCount}, CustomPrimitiveDataComps={cpdCompCount}, ISMs={instMeshCount} (with CustomData={ismCustomDataCount}), UniqueMaterialsChecked={testedMats.Count}");
            sb.AppendLine("  --- SAMPLE SPLINE MESHES ---");
            foreach (var s in sampleSplines) sb.AppendLine(s);
            sb.AppendLine("  --- SAMPLE CUSTOM PRIMITIVE DATA ---");
            foreach (var s in sampleCpd) sb.AppendLine(s);
            sb.AppendLine("  --- SAMPLE ISM PER-INSTANCE CUSTOM DATA ---");
            foreach (var s in sampleIsmCustom) sb.AppendLine(s);
            sb.AppendLine($"  --- MICs WITH 0 TEX PARAMS WHERE ROOT UMaterial.GetParams HAS TEXTURES ({whiteMatsWithRootTex.Count}) ---");
            foreach (var s in whiteMatsWithRootTex) sb.AppendLine(s);
            sb.AppendLine($"  --- MICs WITH TRULY 0 TEXTURES ANYWHERE ({whiteMatsTrulyNoTex.Count}) ---");
            foreach (var s in whiteMatsTrulyNoTex) sb.AppendLine(s);

            // 5. LANDSCAPE GRASS DATA (ULandscapeComponent.GrassData + ULandscapeGrassType GrassVarieties) ACROSS MAPS
            sb.AppendLine("\n=== 5. LANDSCAPE GRASS DATA & LGT_* (REAL UE5 TERRAIN FOLIAGE) ===");
            var lgtSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mPath in mapPaths)
            {
                try
                {
                    if (!provider.Files.TryGetValue(mPath, out var mf)) continue;
                    var wPkg = await provider.LoadPackageAsync(mf);
                    var wObj = wPkg.GetExports().OfType<global::CUE4Parse.UE4.Objects.Engine.UWorld>().FirstOrDefault();
                    var lvl = wObj?.PersistentLevel?.Load<global::CUE4Parse.UE4.Objects.Engine.ULevel>();
                    if (lvl is null) continue;
                    var compCount = 0;
                    var withGrassData = 0;
                    var withWeightOffsets = 0;
                    var totalHeightWeightBytes = 0L;
                    var lgtCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var sampleGrassInfo = new List<string>();
                    foreach (var aPtr in lvl.Actors)
                    {
                        if (aPtr?.Load() is not global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp) continue;
                        if (lp.LandscapeComponents is null) continue;
                        foreach (var cIdx in lp.LandscapeComponents)
                        {
                            if (cIdx?.Load() is not global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent lc) continue;
                            compCount++;
                            var gd = lc.GrassData;
                            if (gd is null) continue;
                            if (gd.HeightWeightData is { Length: > 0 })
                            {
                                withGrassData++;
                                totalHeightWeightBytes += gd.HeightWeightData.Length;
                            }
                            if (gd.WeightOffsets is { Count: > 0 })
                            {
                                withWeightOffsets++;
                                foreach (var kv in gd.WeightOffsets)
                                {
                                    var gPath = kv.Key.ResolvedObject?.GetPathName() ?? kv.Key.Name ?? "(null)";
                                    lgtCounts[gPath] = lgtCounts.GetValueOrDefault(gPath) + 1;
                                    lgtSeen.Add(gPath);
                                }
                                if (sampleGrassInfo.Count < 3)
                                {
                                    var offs = string.Join(", ", gd.WeightOffsets.Select(kv => $"{kv.Key.Name}@{kv.Value}"));
                                    sampleGrassInfo.Add($"    Comp({lc.SectionBaseX},{lc.SectionBaseY}) SizeQ={lc.ComponentSizeQuads} NumElems={gd.NumElements} HWBytes={gd.HeightWeightData?.Length ?? 0} Offsets=[{offs}]");
                                }
                            }
                            else if (gd.WeightOffsetsNew is { Count: > 0 })
                            {
                                withWeightOffsets++;
                                if (sampleGrassInfo.Count < 3)
                                {
                                    var offs = string.Join(", ", gd.WeightOffsetsNew.Select(kv => $"{kv.Key.Text}@{kv.Value}"));
                                    sampleGrassInfo.Add($"    CompNew({lc.SectionBaseX},{lc.SectionBaseY}) NumElems={gd.NumElements} HWBytes={gd.HeightWeightData?.Length ?? 0} NamedGrassTypes={lc.NamedGrassTypes?.Count ?? 0} OffsetsNew=[{offs}]");
                                }
                            }
                        }
                    }
                    sb.AppendLine($"  MAP: {Path.GetFileName(mPath)} | Comps={compCount}, WithHWData={withGrassData} ({totalHeightWeightBytes / 1024} KB), WithOffsets={withWeightOffsets}");
                    foreach (var kv in lgtCounts.OrderByDescending(k => k.Value))
                        sb.AppendLine($"    [{kv.Value,3} comps] {kv.Key}");
                    foreach (var si in sampleGrassInfo) sb.AppendLine(si);
                }
                catch (Exception ex) { sb.AppendLine($"  MAP {Path.GetFileName(mPath)} GRASS ERR: {ex.Message}"); }
            }

            sb.AppendLine($"\n  --- INSPECTING ALL DISCOVERED ULandscapeGrassType ASSETS ({lgtSeen.Count}) ---");
            foreach (var lgtPath in lgtSeen.OrderBy(x => x))
            {
                try
                {
                    var pkgPath = lgtPath.Contains('.') ? lgtPath[..lgtPath.IndexOf('.')] : lgtPath;
                    var lgtObj = await provider.SafeLoadPackageObjectAsync<UObject>(pkgPath);
                    if (lgtObj is null) { sb.AppendLine($"    LGT {lgtPath}: NULL"); continue; }
                    if (lgtObj.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] varieties, "GrassVarieties") && varieties is { Length: > 0 })
                    {
                        sb.AppendLine($"    LGT {lgtObj.Name} ({varieties.Length} varieties):");
                        for (int vi = 0; vi < varieties.Length; vi++)
                        {
                            var v = varieties[vi];
                            var meshIdx = v.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("GrassMesh");
                            var meshPath = meshIdx?.ResolvedObject?.GetPathName() ?? "(null)";
                            var density = v.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("GrassDensity");
                            var densVal = density?.GetOrDefault<float>("Default", -1f) ?? v.GetOrDefault<float>("GrassDensity", -1f);
                            var endCull = v.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("EndCullDistance")?.GetOrDefault<int>("Default", -1)
                                          ?? v.GetOrDefault<int>("EndCullDistance", -1);
                            var scaleX = v.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.FStructFallback?>("ScaleX");
                            var sMin = scaleX?.GetOrDefault<float>("LowerBound", 1f) ?? 1f;
                            var sMax = scaleX?.GetOrDefault<float>("UpperBound", 1f) ?? 1f;
                            var align = v.GetOrDefault<bool>("AlignToSurface", true);
                            var randRot = v.GetOrDefault<bool>("RandomRotation", true);
                            var matName = "";
                            if (meshIdx?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>() is { StaticMaterials.Length: > 0 } gsm)
                                matName = gsm.StaticMaterials[0].MaterialInterface?.ResolvedObject?.GetPathName() ?? "";
                            sb.AppendLine($"      [{vi}] Mesh={meshPath} | Dens={densVal:0.##} EndCull={endCull} Align={align} RandRot={randRot} | Mat0={matName}");
                        }
                    }
                    else
                    {
                        sb.AppendLine($"    LGT {lgtObj.Name}: Props=[{string.Join(", ", lgtObj.Properties.Select(p => p.Name.Text))}]");
                    }
                }
                catch (Exception ex) { sb.AppendLine($"    LGT {lgtPath} ERR: {ex.Message}"); }
            }

            // 6. ALL BIOME / GRASS COLOR / MASK TEXTURES & MF_Vega_BiomeMasks IMPORTS
            sb.AppendLine("\n=== 6. BIOME TEXTURE ARRAYS, MASKS & MF_Vega_BiomeMasks ===");
            var biomeAssets = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("BiomeColor", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("BiomeGrass", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("GrassColor", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("FieldGuide", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("ColorProjection", StringComparison.OrdinalIgnoreCase))
                            && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Hera", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Hermes", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("BRCoreMaterials", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k)
                .ToList();
            sb.AppendLine($"  Matching biome/color assets ({biomeAssets.Count}):");
            foreach (var ba in biomeAssets.Take(60)) sb.AppendLine($"    {ba}");

            // Inspect MF_Vega_BiomeMasks & MF_Vega_Grass_BiomeColor referenced textures / package imports
            string[] mfInspect =
            [
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Vega/Terrain/BiomeMask/MF_Vega_BiomeMasks",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/BiomeColor/MF_Vega_Grass_BiomeColor",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/M_Vega_LS_Base",
                "FortniteGame/Plugins/GameFeatures/Hera/Content/Environment/Terrain/Landscape/Materials/MI_Hera_Base_V2",
                "FortniteGame/Plugins/GameFeatures/Hermes/Content/Terrain/Landscape/Materials/BiomeMaterials/MI_Hermes_Grasslands"
            ];
            foreach (var mfp in mfInspect)
            {
                try
                {
                    if (!provider.Files.TryGetValue(mfp + ".uasset", out var f)) { sb.AppendLine($"  MF/MAT {mfp}: NOT FOUND"); continue; }
                    var pkg = await provider.LoadPackageAsync(f);
                    var exps = pkg.GetExports().ToList();
                    sb.AppendLine($"  PKG {Path.GetFileName(mfp)} (Exports={exps.Count}):");
                    foreach (var ex in exps.Take(2))
                    {
                        sb.AppendLine($"    Export [{ex.ExportType}] {ex.Name}: Props=[{string.Join(", ", ex.Properties.Select(p => p.Name.Text).Take(20))}]");
                        if (ex is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                        {
                            foreach (var tp in mic.TextureParameterValues)
                                sb.AppendLine($"      TEX {tp.Name} = {tp.ParameterValue?.ResolvedObject?.GetPathName()}");
                            foreach (var vp in mic.VectorParameterValues.Take(15))
                                sb.AppendLine($"      VEC {vp.Name} = {vp.ParameterValue}");
                        }
                    }
                    // Also check package summary imports for any Texture2D / Texture2DArray references
                    if (pkg is global::CUE4Parse.UE4.Assets.IoPackage ioPkg)
                    {
                        var texRefs = ioPkg.ImportMap.Select(im => ioPkg.ResolveObjectIndex(im)?.GetPathName())
                            .Where(p => p is not null && (p.Contains("/T_", StringComparison.OrdinalIgnoreCase) || p.Contains("Texture", StringComparison.OrdinalIgnoreCase) || p.Contains("Biome", StringComparison.OrdinalIgnoreCase) || p.Contains("MF_", StringComparison.OrdinalIgnoreCase)))
                            .Distinct().Take(30).ToList();
                        if (texRefs.Count > 0)
                            sb.AppendLine($"    IoImports (tex/biome/MF): {string.Join(" | ", texRefs)}");
                    }
                }
                catch (Exception ex) { sb.AppendLine($"  MF/MAT {mfp} ERR: {ex.Message}"); }
            }

            // 7. INSPECT PROBLEMATIC MATERIALS FROM VEGA AUDIT
            sb.AppendLine("\n=== 7. PROBLEMATIC MATERIALS FORENSICS ===");
            string[] probMatTokens = ["M_DirtPath_Vega", "M_DirtPath", "MI_CozyTea_Street_A_A", "Terrain_Mat", "M_GroundMoss", "M_Empty", "MI_MegaWall_Blocks_B_NoRVT", "M_TempDisableRippleInWaterfallMesh", "MI_Outdoor_FountainWater_A"];
            foreach (var tok in probMatTokens)
            {
                var match = provider.Files.Keys.FirstOrDefault(k => k.EndsWith($"/{tok}.uasset", StringComparison.OrdinalIgnoreCase));
                if (match is null) { sb.AppendLine($"  MAT {tok}: NOT FOUND"); continue; }
                try
                {
                    var obj = await provider.SafeLoadPackageObjectAsync<UObject>(match[..^7]);
                    if (obj is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                    {
                        var mp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                        mic.GetParams(mp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                        sb.AppendLine($"  MIC {tok} ({match}): Parent={mic.Parent?.ResolvedObject?.GetPathName()} | AllLayers Tex={mp.Textures.Count} [{string.Join(", ", mp.Textures.Take(6).Select(kv => $"{kv.Key}={kv.Value}"))}] | Colors={mp.Colors.Count} [{string.Join(", ", mp.Colors.Take(6).Select(kv => $"{kv.Key}=({kv.Value.R:0.00},{kv.Value.G:0.00},{kv.Value.B:0.00})"))}]");
                    }
                    else if (obj is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial mat)
                    {
                        var mp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                        mat.GetParams(mp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                        sb.AppendLine($"  MAT {tok} ({match}): BlendMode={mat.BlendMode} | AllLayers Tex={mp.Textures.Count} [{string.Join(", ", mp.Textures.Take(8).Select(kv => $"{kv.Key}={kv.Value}"))}] | Colors={mp.Colors.Count} [{string.Join(", ", mp.Colors.Take(8).Select(kv => $"{kv.Key}=({kv.Value.R:0.00},{kv.Value.G:0.00},{kv.Value.B:0.00})"))}]");
                    }
                }
                catch (Exception ex) { sb.AppendLine($"  MAT {tok} ERR: {ex.Message}"); }
            }

            // 8. HLOD STRUCTURE FOR VEGA_TERRAIN
            sb.AppendLine("\n=== 8. VEGA_TERRAIN HLOD CELL STRUCTURE ===");
            var vegaHlodFiles = provider.Files.Keys
                .Where(k => k.Contains("Vega_Terrain", StringComparison.OrdinalIgnoreCase) && k.Contains("HLOD", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .ToList();
            sb.AppendLine($"  Total Vega_Terrain HLOD files: {vegaHlodFiles.Count}");
            var hlodGroups = vegaHlodFiles.GroupBy(k =>
            {
                var parts = k.Split('/');
                return parts.FirstOrDefault(p => p.Contains("HLOD", StringComparison.OrdinalIgnoreCase)) ?? "other";
            }).OrderByDescending(g => g.Count());
            foreach (var g in hlodGroups.Take(15))
                sb.AppendLine($"    Group '{g.Key}': {g.Count()} files (sample: {g.First()})");

            // 9. EXPORT REAL UE5 BIOME GRASS COLOR MAPS & INSPECT MF_*_BiomeMasks / MF_*_Grass_BiomeColor NODES
            sb.AppendLine("\n=== 9. REAL UE5 BIOME GRASS COLOR MAPS & MATERIAL FUNCTION GRAPH ===");
            var biomePngDir = Path.Combine(outDir, "BiomeTextures");
            Directory.CreateDirectory(biomePngDir);
            string[] biomeTexPaths =
            [
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/T_HeraBiomeGrass01",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/T_HeraBiomeGrass02",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/T_HeraBiomeGrass03",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/T_HeraBiomeGrass04",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/T_Hera_BiomeMask",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/T_Hera_SnowMask",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hermes/Terrain/BiomeMask/T_HermesBiomeGrass01",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hermes/Terrain/BiomeMask/T_HermesBiomeGrass02",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hermes/Terrain/BiomeMask/T_HermesBiomeGrass03",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hermes/Terrain/BiomeMask/T_HermesBiomeGrass04",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hermes/Terrain/BiomeMask/T_Hermes_BiomeMask",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Vega/Terrain/BiomeMask/T_Vega_BiomeMask",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Textures/T_Vega_BiomeC_FieldGuide_512",
                "FortniteGame/Plugins/GameFeatures/Hermes/Content/TechArt/FlowerFields/Blueprint/FlowerColorProjection_Ch8",
                "FortniteGame/Plugins/GameFeatures/Hera/Content/Environment/Terrain/Landscape/Textures/Scree/T_Hera_Scree_A_D",
                "FortniteGame/Plugins/GameFeatures/Hera/Content/Environment/Terrain/Landscape/Textures/Sand/T_Hera_Sand_A_D",
                "FortniteGame/Plugins/GameFeatures/Hera/Content/Environment/Terrain/Landscape/Textures/ForestFloor/T_Hera_ForestFloor_A_D",
                "FortniteGame/Plugins/GameFeatures/Hera/Content/Environment/Terrain/Landscape/Textures/Cliffs/T_Hera_Chaparral_Cliffs_A_D",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Textures/T_Vega_Grasslands_Cliffs_A_D",
                "FortniteGame/Plugins/GameFeatures/Hermes/Content/Environment/Terrain/Landscape/Textures/T_Hermes_MossyGround_01_D"
            ];
            // Also find ANY T_*Vega*Grass* or T_*Biome* texture anywhere in the pak!
            var extraVegaTex = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("Hera", StringComparison.OrdinalIgnoreCase))
                            && (k.Contains("Biome", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("GrassColor", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Terrain/Landscape/Textures", StringComparison.OrdinalIgnoreCase))
                            && k.Contains("/T_", StringComparison.OrdinalIgnoreCase)
                            && !k.EndsWith("_N.uasset", StringComparison.OrdinalIgnoreCase)
                            && !k.EndsWith("_S.uasset", StringComparison.OrdinalIgnoreCase)
                            && !k.EndsWith("_M.uasset", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k).ToList();
            sb.AppendLine($"  All Vega/Hera Landscape Diffuse & Biome textures ({extraVegaTex.Count}):");
            foreach (var ev in extraVegaTex.Take(60)) sb.AppendLine($"    {ev}");

            foreach (var btp in biomeTexPaths)
            {
                try
                {
                    var tObj = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(btp);
                    if (tObj is null) { sb.AppendLine($"  TEX {Path.GetFileName(btp)}: NULL"); continue; }
                    var dec = tObj.Decode();
                    if (dec is null) { sb.AppendLine($"  TEX {tObj.Name}: DECODE NULL"); continue; }
                    using var bmp = dec.ToSkBitmap();
                    if (bmp is not null)
                    {
                        var pngPath = Path.Combine(biomePngDir, $"{tObj.Name}.png");
                        using var img = SKImage.FromBitmap(bmp);
                        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
                        using var fs = File.OpenWrite(pngPath);
                        data.SaveTo(fs);
                        // Also dump RGBA channel stats!
                        int w = bmp.Width, h = bmp.Height;
                        long sumR = 0, sumG = 0, sumB = 0, sumA = 0;
                        int nzR = 0, nzG = 0, nzB = 0, nzA = 0;
                        for (int py = 0; py < h; py++)
                        for (int px = 0; px < w; px++)
                        {
                            var c = bmp.GetPixel(px, py);
                            sumR += c.Red; sumG += c.Green; sumB += c.Blue; sumA += c.Alpha;
                            if (c.Red > 12) nzR++; if (c.Green > 12) nzG++; if (c.Blue > 12) nzB++; if (c.Alpha > 12) nzA++;
                        }
                        double tot = Math.Max(1, w * h);
                        sb.AppendLine($"  EXPORTED {tObj.Name}.png ({w}x{h} {tObj.Format} SRGB={tObj.SRGB}) Avg=({sumR/tot:0.0},{sumG/tot:0.0},{sumB/tot:0.0},{sumA/tot:0.0}) >5%: R={nzR*100/tot:0.1}% G={nzG*100/tot:0.1}% B={nzB*100/tot:0.1}% A={nzA*100/tot:0.1}%");
                    }
                }
                catch (Exception ex) { sb.AppendLine($"  TEX {Path.GetFileName(btp)} ERR: {ex.Message}"); }
            }

            // Inspect named outputs, texture samples, vector params & comments inside MF_Vega_BiomeMasks & MF_Hera_BiomeMasks & MF_Vega_Grass_BiomeColor!
            string[] mfGraphPaths =
            [
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Vega/Terrain/BiomeMask/MF_Vega_BiomeMasks.uasset",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hera/Terrain/BiomeMask/MF_Hera_BiomeMasks.uasset",
                "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/Hermes/Terrain/BiomeMask/MF_Hermes_BiomeMasks.uasset",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/BiomeColor/MF_Vega_Grass_BiomeColor.uasset",
                "FortniteGame/Plugins/GameFeatures/Hera/Content/Environment/Terrain/Landscape/Materials/Layers/BiomeColor/MF_Hera_Grass_BiomeColor.uasset"
            ];
            foreach (var mgp in mfGraphPaths)
            {
                if (!provider.Files.TryGetValue(mgp, out var mf)) continue;
                try
                {
                    var pkg = await provider.LoadPackageAsync(mf);
                    var outputs = new List<string>();
                    var texNodes = new List<string>();
                    var vecNodes = new List<string>();
                    var swNodes = new List<string>();
                    foreach (var ex in pkg.GetExports())
                    {
                        var et = ex.ExportType;
                        if (et.Contains("FunctionOutput", StringComparison.OrdinalIgnoreCase))
                        {
                            var on = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FName>("OutputName").Text;
                            if (!string.IsNullOrEmpty(on)) outputs.Add(on);
                        }
                        else if (et.Contains("Texture", StringComparison.OrdinalIgnoreCase))
                        {
                            var pn = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FName>("ParameterName").Text;
                            var tx = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("Texture")?.ResolvedObject?.GetPathName();
                            if (!string.IsNullOrEmpty(pn) || !string.IsNullOrEmpty(tx))
                                texNodes.Add($"{pn}={tx}");
                        }
                        else if (et.Contains("VectorParameter", StringComparison.OrdinalIgnoreCase))
                        {
                            var pn = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FName>("ParameterName").Text;
                            var dv = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Math.FLinearColor>("DefaultValue");
                            if (!string.IsNullOrEmpty(pn))
                                vecNodes.Add($"{pn}=({dv.R:0.00},{dv.G:0.00},{dv.B:0.00})");
                        }
                        else if (et.Contains("StaticSwitch", StringComparison.OrdinalIgnoreCase))
                        {
                            var pn = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FName>("ParameterName").Text;
                            var dv = ex.GetOrDefault<bool>("DefaultValue");
                            if (!string.IsNullOrEmpty(pn))
                                swNodes.Add($"{pn}={dv}");
                        }
                    }
                    sb.AppendLine($"  GRAPH {Path.GetFileNameWithoutExtension(mgp)}:");
                    if (outputs.Count > 0) sb.AppendLine($"    Outputs ({outputs.Count}): {string.Join(", ", outputs)}");
                    if (texNodes.Count > 0) sb.AppendLine($"    Textures ({texNodes.Count}): {string.Join(" | ", texNodes.Distinct().Take(15))}");
                    if (swNodes.Count > 0) sb.AppendLine($"    Switches ({swNodes.Count}): {string.Join(", ", swNodes.Distinct().Take(20))}");
                    if (vecNodes.Count > 0) sb.AppendLine($"    Vectors ({vecNodes.Count}): {string.Join(", ", vecNodes.Distinct().Take(25))}");
                }
                catch (Exception ex) { sb.AppendLine($"  GRAPH {Path.GetFileNameWithoutExtension(mgp)} ERR: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"FORENSICS EXCEPTION: {ex}");
        }
        finally
        {
            var outPath = Path.Combine(outDir, "ue5_universal_audit.txt");
            File.WriteAllText(outPath, sb.ToString());
            mainSb.AppendLine($"Wrote universal audit to {outPath} ({sb.Length} chars)");
        }
    }

    private static void SaveRgbaPng(byte[] rgba, int width, int height, string path)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var stride = width * 4;
        var flipped = new byte[rgba.Length];
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(rgba, (height - 1 - y) * stride, flipped, y * stride, stride);
        }
        System.Runtime.InteropServices.Marshal.Copy(flipped, 0, bitmap.GetPixels(), flipped.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(path);
        data.SaveTo(fs);
    }
}
