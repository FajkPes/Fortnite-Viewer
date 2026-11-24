using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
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

public static class SelfTestRunner
{
    public static bool IsSelfTestRequested =>
        Environment.GetCommandLineArgs().Any(a =>
            a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--audit-delilah", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--audit-issues", StringComparison.OrdinalIgnoreCase));

    private static bool IsAuditDelilahOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--audit-delilah", StringComparison.OrdinalIgnoreCase));

    private static bool IsAuditIssuesOnly =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--audit-issues", StringComparison.OrdinalIgnoreCase));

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
        var outDir = @"x:\_BACKUP\_KÓDOVÁNÍ\FortniteViewer\TestOutput";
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
            LogLine($"SouthTownGrids: {string.Join("; ", southTownGrids.Select(g => $"({g.OriginalPosition.X:0},{g.OriginalPosition.Y:0})={g.Maps.Count}"))}");
            LogLine($"TopDenseGrids: {string.Join("; ", map.Grids.OrderByDescending(g => g.Maps.Count).Take(12).Select(g => $"({g.OriginalPosition.X:0},{g.OriginalPosition.Y:0})={g.Maps.Count}"))}");
            LogLine($"Testing {cellPaths.Count} map cells (incl. NW + South Palace Town): {string.Join(", ", cellPaths.Select(c => c.Name))}");

            var loadSw = Stopwatch.StartNew();
            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage;

            // Exercise the exact Pipelined 16-cell Streaming World Loader (zero pagefile/disk writes!) and measure RAM + Disk Write I/O!
            TextureCache.ResetStats();
            var diskWriteBeforeLoadMb = GetProcessWriteMb();
            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(cellPaths.Count, map.MapInfo);
            const int streamBatchSize = 16;
            var baselineManaged = GC.GetTotalMemory(false);
            var lohThreshold = baselineManaged + 1_200L * 1024 * 1024;
            var streamedCells = 0;
            Task pendingGpuUpload = Task.CompletedTask;
            for (var start = 0; start < cellPaths.Count; start += streamBatchSize)
            {
                var count = Math.Min(streamBatchSize, cellPaths.Count - start);
                var loadedBatch = new UObject?[count];
                await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(count, Math.Clamp(Environment.ProcessorCount, 4, 12))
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
                if (chunkExports.Length > 0)
                    pendingGpuUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, streamedCells, cellPaths.Count);
                if (start + streamBatchSize < cellPaths.Count)
                    ModelPreviewWindowModel.CompactLohIfNeeded(lohThreshold);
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

            // Now turn Textures ON to test on-demand deferred material & texture loading
            var texSw = Stopwatch.StartNew();
            await TaskService.RunDispatcherAsync(() => vm.UseTextures = true);
            await Task.Delay(300);
            for (var i = 0; i < 240 && vm.IsLoading; i++)
                await Task.Delay(200);
            await Task.Delay(400);
            texSw.Stop();

            LogLine($"DeferredTexturesLoadTime_ms: {texSw.ElapsedMilliseconds} ms");
            LogLine($"AfterTexturesRAM_MB: {GetRamMb()} MB");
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
                });
                await Task.Delay(350);
                var (pxWf, wWf, hWf) = await vm.Context.CaptureFramebufferAsync();
                SaveRgbaPng(pxWf, wWf, hWf, Path.Combine(outDir, "selftest_wireframe_culled.png"));
                LogLine($"Saved selftest_wireframe_culled.png ({wWf}x{hWf})");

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

            // Test Clear RAM button while viewer is open, then close viewer and verify RAM cleanup
            await TaskService.RunDispatcherAsync(() => vm.UnloadSceneAndFreeRam());
            await Task.Delay(1200);
            LogLine($"AfterClearRamButton_MB: {GetRamMb()} MB (Caches: Meshes={StaticMeshGeometryCache.Count}, Materials={MaterialCache.Count}, Textures={TextureCache.Count})");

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
