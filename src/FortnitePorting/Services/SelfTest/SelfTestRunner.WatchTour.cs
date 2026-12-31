using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using FortnitePorting.Models.Map;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Windows;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private sealed record WatchTourLeg(
        string Name,
        bool UseTex,
        bool Terrain,
        bool Water,
        bool Grass,
        bool HiZ,
        int FpsMode,
        string Motion,
        double X0, double Y0, double Z0,
        double X1, double Y1, double Z1,
        double Yaw0, double Pitch0,
        double Yaw1, double Pitch1,
        double DurSec,
        ERenderViewMode[]? CycleViewModes = null,
        string? CaptureFile = null);

    private static async Task RunWatchTourAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "watch_tour");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void WLog(string msg) { sb.AppendLine(msg); Log.Information("[WATCH_TOUR] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(WLog);
            await MapVM.Initialize();
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);

            var wanted = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter!;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                                           || m.MapInfo.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"Map '{wanted}' not found.");
            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

            // Stream the FULL map (Detail + HLODs) so user sees real half-loaded/half-HLOD transitions!
            var pickedCells = new List<WorldPartitionGridMap>(1024);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var persistentPaths = new List<string>();
            foreach (var g in targetMap.Grids)
            {
                foreach (var m in g.Maps) if (seenPaths.Add(m.Path)) pickedCells.Add(m);
                foreach (var hm in g.HlodMaps) if (seenPaths.Add(hm.Path)) pickedCells.Add(hm);
            }
            if (!string.IsNullOrEmpty(targetMap.MapInfo.MapPath)) persistentPaths.Add(targetMap.MapInfo.MapPath);
            foreach (var sub in targetMap.AlwaysLoadedSublevelPaths) if (seenPaths.Add(sub)) persistentPaths.Add(sub);

            var loadSw = Stopwatch.StartNew();
            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;

            TextureCache.ResetStats();
            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await TaskService.RunDispatcherAsync(() =>
            {
                viewer.WindowState = Avalonia.Controls.WindowState.Maximized;
                viewer.Activate();
                viewer.UpdateLayout();
            });
            await Task.Delay(200);

            var totalWork = pickedCells.Count + (persistentPaths.Count > 0 ? 1 : 0);
            WLog($"WATCH_TOUR_LOAD: Map='{targetMap.MapInfo.Name}' Grids={targetMap.Grids.Count} Cells={pickedCells.Count} Persistent={persistentPaths.Count}");
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(Math.Max(1, totalWork), targetMap.MapInfo);

            var streamed = 0;
            var gc0Start = GC.CollectionCount(0);
            var gc1Start = GC.CollectionCount(1);
            var gc2Start = GC.CollectionCount(2);
            var pLevelSw = Stopwatch.StartNew();
            if (persistentPaths.Count > 0)
            {
                var pMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                pMeta.WorldFlags = exportMeta.WorldFlags;
                pMeta.SkipLandscapeActors = true;
                var pWorlds = new List<UObject>();
                foreach (var pp in persistentPaths)
                {
                    if (await UEParse.Provider!.SafeLoadPackageObjectAsync(pp) is { } pw) pWorlds.Add(pw);
                }
                if (pWorlds.Count > 0)
                {
                    var pExp = await Exporter.ExportWorldChunkForViewerAsync(pWorlds, pMeta);
                    streamed++;
                    FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                    if (pExp.Length > 0)
                        await viewer.WindowModel.AppendStreamingWorldChunkAsync(pExp, streamed, totalWork);
                }
            }
            pLevelSw.Stop();

            var cellPaths = pickedCells.Select(c => c.Path).ToArray();
            var workers = Math.Clamp(Environment.ProcessorCount, 8, 12);
            var streamStats = await Exporter.StreamWorldCellsForViewerAsync(
                cellPaths,
                exportMeta,
                (exports, doneSnap) => viewer.WindowModel.AppendStreamingWorldChunkAsync(exports, doneSnap, totalWork),
                _ => { },
                doneSnap => viewer.WindowModel.UpdateStreamingProgress(doneSnap, totalWork),
                startDoneCount: streamed,
                chunkTargetSize: 48,
                workerOverride: workers);
            streamed += cellPaths.Length;
            var finSw = Stopwatch.StartNew();
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(Math.Max(1, totalWork));
            finSw.Stop();

            var packSumMs = StaticMeshGeometryCache.LoadStatPackTicks * 1000.0 / Stopwatch.Frequency;
            var dGcLoad = $"{GC.CollectionCount(0) - gc0Start}/{GC.CollectionCount(1) - gc1Start}/{GC.CollectionCount(2) - gc2Start}";
            var effCores = streamStats.WallMs > 0 ? streamStats.SumCellMs / (double)streamStats.WallMs : 0.0;
            WLog($"LOAD_PROFILE: TotalWall={loadSw.ElapsedMilliseconds}ms | PLevel={pLevelSw.ElapsedMilliseconds}ms | CellStream={streamStats.WallMs}ms(sumCell={streamStats.SumCellMs}ms maxCell={streamStats.MaxCellMs}ms effCores={effCores:0.0}) | WaitUpload={streamStats.WaitUploadMs}ms | GcCompact={streamStats.GcCompactMs}ms(gen2={streamStats.GcGen2Compactions}) | Finish={finSw.ElapsedMilliseconds}ms | dGC={dGcLoad}");
            WLog($"LOAD_STAGES: Chunks={FortnitePorting.WindowModels.ModelPreviewWindowModel.StreamChunkCount} | StageA={FortnitePorting.WindowModels.ModelPreviewWindowModel.StreamStageAMs}ms(uniq={FortnitePorting.WindowModels.ModelPreviewWindowModel.StreamStageAUniqueCount}) | StageB={FortnitePorting.WindowModels.ModelPreviewWindowModel.StreamStageBMs}ms(spawn={FortnitePorting.WindowModels.ModelPreviewWindowModel.StreamStageBSpawnMs}ms flush={FortnitePorting.WindowModels.ModelPreviewWindowModel.StreamStageBFlushMs}ms)");
            WLog($"LOAD_CACHES: GeomCount={StaticMeshGeometryCache.Count} | Packs={StaticMeshGeometryCache.LoadStatTotalPacks}(dup={StaticMeshGeometryCache.LoadStatDuplicatePacks}, recLod={StaticMeshGeometryCache.LoadStatRecursiveLodPacks}, spline={StaticMeshGeometryCache.LoadStatSplinePacks}, rvt={StaticMeshGeometryCache.LoadStatRvtCopies}, sumPackCpu={packSumMs:0}ms)");
            WLog($"LOAD_SM_CACHE: GeomSkip={FortnitePorting.Exporting.Context.ExportContext.ViewerSmCacheAlreadyGeomCached} | BatchHit={FortnitePorting.Exporting.Context.ExportContext.ViewerSmCacheHits} | BatchMiss={FortnitePorting.Exporting.Context.ExportContext.ViewerSmCacheMisses} | MegaBuf(V={StaticMeshMegaBuffer.TotalVertices}/{StaticMeshMegaBuffer.VertexCapacity}, I={StaticMeshMegaBuffer.TotalIndices}/{StaticMeshMegaBuffer.IndexCapacity}, Grows={StaticMeshMegaBuffer.GrowCount} in {StaticMeshMegaBuffer.GrowMs}ms)");
            WLog($"LOAD_EXPORT_BD: {FortnitePorting.Exporting.Context.ExportContext.FormatViewerLoadBreakdown()}");

            var vm = viewer.WindowModel;
            var extractedAtm = await MapAtmosphereExtractor.ExtractAsync(targetMap.MapInfo);
            vm.Context?.EnqueueCommand(() => Scene.ActiveAtmosphere = extractedAtm);

            await TaskService.RunDispatcherAsync(() =>
            {
                vm.ShowLobbyUi = false;
                vm.UseTextures = false;
                Scene.CurrentRenderSettings.UseTextures = false;
                vm.ShowTerrain = false;
                Scene.CurrentRenderSettings.ShowTerrain = false;
                vm.ShowWater = false;
                Scene.CurrentRenderSettings.ShowWater = false;
                vm.ShowGeneratedTerrainFoliage = false;
                Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = false;
                vm.EnableShadows = true;
                Scene.CurrentRenderSettings.EnableShadows = true;
                vm.EnableAmbientOcclusion = true;
                Scene.CurrentRenderSettings.EnableAmbientOcclusion = true;
                vm.GpuStatsLevel = 2;
                Scene.CurrentRenderSettings.GpuStatsLevel = 2;
                Scene.CurrentRenderSettings.ShowGpuStats = true;
                vm.LimitBackgroundFps = false;
            });
            for (var i = 0; i < 400 && vm.IsLoadingTerrain; i++) await Task.Delay(200);
            await Task.Delay(600);
            loadSw.Stop();

            var ctx = vm.Context ?? throw new InvalidOperationException("Context missing.");
            var mrs = vm.Scene?.ActorManager.GetSystem<MeshRenderSystem>() ?? throw new InvalidOperationException("MeshRenderSystem missing.");
            WLog($"FULL_LOADED in {loadSw.ElapsedMilliseconds}ms | Res={ctx.ClientSize.X}x{ctx.ClientSize.Y} | ActualHz={ctx.ActualRefreshHz:0.0000} | Meshes={vm.MeshCount:N0} | Tris={vm.TriangleCount:N0} | RAM={GetRamMb()}MB");

            var legs = new WatchTourLeg[]
            {
                // 1) No textures, no terrain, no water (uncapped baseline at dam waterfall wall)
                new("01_WF_T0_Ter0_W0_H0", false, false, false, false, false, 3, "glide_look", 710.0, 132.0, -197.0, 745.0, 118.0, -185.0,  17.5,  -8.5,   4.0, -12.0, 4.0),
                new("02_WF_T0_Ter0_W0_H1", false, false, false, false, true,  3, "glide_look", 710.0, 132.0, -197.0, 745.0, 118.0, -185.0,  17.5,  -8.5,   4.0, -12.0, 4.0),
                // 2) No textures, Terrain+Grass ON, Water OFF (verifies waterfall hidden + terrain occlusion!)
                new("03_WF_T0_Ter1_W0_H0", false, true,  false, true,  false, 3, "glide_look", 640.0, 128.0, -220.0, 745.0, 115.0, -185.0,  17.5,  -8.5,   4.0, -12.0, 4.0, CaptureFile: "01_waterfall_no_water_tex0.jpg"),
                // 3) Full-map flyover straight to the giant wall: Tex=ON, Ter=ON, Wat=ON, Grass=ON (uncapped & 120Hz)
                new("04_Map_T1_HiZ_OFF_U", true,  true,  true,  true,  false, 3, "glide_look",-1150.0, 95.0,  80.0,  720.0, 115.0, -190.0, -18.0, -15.0,  12.0, -10.0, 6.0),
                new("05_Map_T1_HiZ_OFF_VS",true,  true,  true,  true,  false, 0, "glide_look",-1150.0, 95.0,  80.0,  720.0, 115.0, -190.0, -18.0, -15.0,  12.0, -10.0, 7.0),
                // 4) Dense town close-up (uncapped)
                new("06_Town_T1_Uncap",    true,  true,  true,  true,  false, 3, "mouse_sweep",-336.0, 22.0, 182.0, -328.0, 19.0, 168.0, 111.9, -18.0, 165.0, -10.0, 4.0),
            };

            WLog($"\n{"Leg",-22} {"AvgFPS",6} {"1%Low",6} {"P95ms",6} {"MaxMs",6} {"GPUms",6} {"RenTris",9} {"HiZCut",9} {"HiZI",7} {"Shd#",4} {"DC",4} {"dGC",7}");

            var spikeLines = new List<string>(64);
            var spikesLock = new object();
            ctx.FrameSpikeLogSink = line =>
            {
                var shExtra = mrs.LastShadowMs > 20.0 ? $" | SH_DETAIL=({mrs.LastShadowBreakdown})" : string.Empty;
                lock (spikesLock) { if (spikeLines.Count < 6) spikeLines.Add(line + shExtra); }
            };

            var texturesLoaded = false;
            var terrainEverEnabled = false;
            foreach (var leg in legs)
            {
                if (leg.UseTex && !texturesLoaded)
                {
                    texturesLoaded = true;
                    WLog("  [STREAMING TEXTURES ON...]");
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.UseTextures = true;
                        Scene.CurrentRenderSettings.UseTextures = true;
                    });
                    await Task.Delay(300);
                    for (var i = 0; i < 600 && vm.IsLoading; i++) await Task.Delay(250);
                    await Task.Delay(900);
                    WLog($"  [TEXTURES READY] {vm.LastDeferredMaterialsTimingSummary} | RAM={GetRamMb()}MB");
                }

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? vm.ViewModes[0];
                    Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
                    vm.ShowTerrain = leg.Terrain; Scene.CurrentRenderSettings.ShowTerrain = leg.Terrain;
                    vm.ShowWater = leg.Water; Scene.CurrentRenderSettings.ShowWater = leg.Water;
                    vm.ShowOceanWater = leg.Water; Scene.CurrentRenderSettings.ShowOceanWater = leg.Water;
                    vm.ShowInlandWaterBodies = leg.Water; Scene.CurrentRenderSettings.ShowInlandWaterBodies = leg.Water;
                    vm.ShowGeneratedTerrainFoliage = leg.Grass; Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = leg.Grass;
                    Scene.CurrentRenderSettings.EnableGpuHiZCulling = leg.HiZ;
                    var fpsOpt = vm.TargetFpsOptions.FirstOrDefault(o => o.Mode == leg.FpsMode);
                    if (fpsOpt is not null) vm.SelectedTargetFps = fpsOpt;
                    Scene.CurrentRenderSettings.TargetFpsMode = leg.FpsMode;
                });
                if (leg.Terrain && !terrainEverEnabled)
                {
                    terrainEverEnabled = true;
                    var terSw = Stopwatch.StartNew();
                    await Task.Delay(250);
                    for (var i = 0; i < 400 && vm.IsLoadingTerrain; i++) await Task.Delay(200);
                    terSw.Stop();
                    WLog($"  [TERRAIN READY in {terSw.ElapsedMilliseconds}ms] RAM={GetRamMb()}MB");
                }
                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                        ApplyCameraPose(cam, leg.X0, leg.Y0, leg.Z0, leg.Yaw0, leg.Pitch0);
                });
                await Task.Delay(500);

                lock (spikesLock) spikeLines.Clear();
                var shStart = mrs.ShadowPassCounter;
                var gc0 = GC.CollectionCount(0);
                var gc1 = GC.CollectionCount(1);
                var gc2 = GC.CollectionCount(2);
                var elapsedSec = 0.0;
                var lastVmIdx = -1;
                double gpuSum = 0.0; long renTrisSum = 0; long hizTrisSum = 0; long hizInstSum = 0; int sampleFrames = 0;

                ctx.ResetSmoothnessWindow();
                ctx.StartFrameTimeRecording();
                ctx.PreUpdateCameraAction = (cam, dt) =>
                {
                    elapsedSec += dt;
                    if (elapsedSec > 0.3)
                    {
                        gpuSum += ctx.LastGpuFrameMs;
                        renTrisSum += mrs.LastRenderedTriangles;
                        hizTrisSum += mrs.LastHiZCulledTris;
                        hizInstSum += mrs.LastHiZCulledInstances;
                        sampleFrames++;
                    }

                    var frac = Math.Clamp(elapsedSec / leg.DurSec, 0.0, 1.0);
                    if (leg.Motion == "mouse_sweep")
                    {
                        var swayYaw = leg.Yaw0 + (leg.Yaw1 - leg.Yaw0) * (0.5 - 0.5 * Math.Cos(frac * Math.PI * 2.0));
                        var swayPitch = leg.Pitch0 + Math.Sin(frac * Math.PI * 4.0) * 6.0;
                        var px = leg.X0 + (leg.X1 - leg.X0) * frac;
                        var py = leg.Y0 + (leg.Y1 - leg.Y0) * frac;
                        var pz = leg.Z0 + (leg.Z1 - leg.Z0) * frac;
                        ApplyCameraPose(cam, px, py, pz, swayYaw, swayPitch);
                    }
                    else
                    {
                        var px = leg.X0 + (leg.X1 - leg.X0) * frac;
                        var py = leg.Y0 + (leg.Y1 - leg.Y0) * frac;
                        var pz = leg.Z0 + (leg.Z1 - leg.Z0) * frac;
                        var yaw = leg.Yaw0 + (leg.Yaw1 - leg.Yaw0) * frac + Math.Sin(frac * Math.PI * 2.0) * 3.5;
                        var pitch = leg.Pitch0 + (leg.Pitch1 - leg.Pitch0) * frac + Math.Sin(frac * Math.PI * 3.0) * 1.5;
                        ApplyCameraPose(cam, px, py, pz, yaw, pitch);
                    }

                    if (leg.CycleViewModes is { Length: > 0 } modes)
                    {
                        var vIdx = Math.Clamp((int)(frac * modes.Length), 0, modes.Length - 1);
                        if (vIdx != lastVmIdx)
                        {
                            lastVmIdx = vIdx;
                            var targetMode = modes[vIdx];
                            Scene.CurrentRenderSettings.ViewMode = targetMode;
                            TaskService.PostDispatcher(() =>
                            {
                                vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == targetMode) ?? vm.ViewModes[0];
                            });
                        }
                    }
                };

                await Task.Delay((int)(leg.DurSec * 1000.0));
                ctx.PreUpdateCameraAction = null;

                var rec = ctx.StopFrameTimeRecording();
                var sm = ctx.ReadSmoothnessWindow();
                var shDelta = mrs.ShadowPassCounter - shStart;
                var dGcStr = $"{GC.CollectionCount(0) - gc0}/{GC.CollectionCount(1) - gc1}/{GC.CollectionCount(2) - gc2}";
                var avgGpu = sampleFrames > 0 ? gpuSum / sampleFrames : ctx.LastGpuFrameMs;
                var avgRenK = sampleFrames > 0 ? (renTrisSum / (double)sampleFrames) / 1000.0 : mrs.LastRenderedTriangles / 1000.0;
                var avgHizCutK = sampleFrames > 0 ? (hizTrisSum / (double)sampleFrames) / 1000.0 : mrs.LastHiZCulledTris / 1000.0;
                var avgHizInst = sampleFrames > 0 ? (hizInstSum / (double)sampleFrames) : mrs.LastHiZCulledInstances;
                WLog($"{leg.Name,-22} {rec.AvgFps,6:0.0} {rec.OnePercentLowFps,6:0.0} {rec.P95Ms,6:0.00} {rec.MaxMs,6:0.00} {avgGpu,6:0.00} {avgRenK,8:0.0}K {avgHizCutK,8:0.0}K {avgHizInst,7:0} {shDelta,4} {mrs.LastTotalDrawCalls,4} {dGcStr,7}");

                List<string> capSpikes;
                lock (spikesLock) capSpikes = [.. spikeLines];
                foreach (var sp in capSpikes.Take(4))
                    WLog($"    {sp}");

                if (!string.IsNullOrEmpty(leg.CaptureFile))
                {
                    var (r, w, h) = await ctx.CaptureFramebufferAsync();
                    SaveRgbaJpg(r, w, h, Path.Combine(scopeDir, leg.CaptureFile), 85);
                }
                if (leg.Name is "04_Map_T1_HiZ_OFF_U" or "06_Town_T1_Uncap")
                {
                    WLog($"    PASS_MS: Shd={GpuProfiler.GetSmoothedPassMs(EGpuPass.Shadows):0.00} TZ={GpuProfiler.GetSmoothedPassMs(EGpuPass.TerrainZPrepass):0.00} Z={GpuProfiler.GetSmoothedPassMs(EGpuPass.ZPrepass):0.00} Ter={GpuProfiler.GetSmoothedPassMs(EGpuPass.Terrain):0.00} Opq={GpuProfiler.GetSmoothedPassMs(EGpuPass.OpaqueMdi):0.00} Msk={GpuProfiler.GetSmoothedPassMs(EGpuPass.MaskedAndLegacy):0.00} Grs={GpuProfiler.GetSmoothedPassMs(EGpuPass.FoliageGrass):0.00} Sct={GpuProfiler.GetSmoothedPassMs(EGpuPass.GroundScatter):0.00} Ssr={GpuProfiler.GetSmoothedPassMs(EGpuPass.SsrBlit):0.00} Wat={GpuProfiler.GetSmoothedPassMs(EGpuPass.Water):0.00} Tr={GpuProfiler.GetSmoothedPassMs(EGpuPass.TranslucentAndVfx):0.00} AO={GpuProfiler.GetSmoothedPassMs(EGpuPass.Ssao):0.00} Blm={GpuProfiler.GetSmoothedPassMs(EGpuPass.Bloom):0.00} Post={GpuProfiler.GetSmoothedPassMs(EGpuPass.PostProcess):0.00}");
                    WLog($"    TRIS_BRK: {mrs.GetLodTriangleBreakdown()}");
                }
                if (leg.Name == "03_WF_T0_Ter1_W0_H0")
                {
                    WLog(mrs.DumpLastFrameCulprits(8));
                }
            }

            // Pinpoint the giant yellow octagonal overdraw blobs in town_close & waterfall!
            WLog("\n--- OVERDRAW OCTAGON ISOLATION (town_close) ---");
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Overdraw) ?? vm.ViewModes[0];
                Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Overdraw;
                vm.WireframeUseCulling = true; Scene.CurrentRenderSettings.WireframeUseCulling = true;
                Scene.CurrentRenderSettings.EnableGpuHiZCulling = false;
            });
            ctx.EnqueueCommand(() => { if (vm.Scene?.ActiveCamera is { } cam) ApplyCameraPose(cam, -332.0, 20.0, 175.0, 130.0, -14.0); });

            var odBuckets = new (string Label, int Mask)[]
            {
                ("od_b_mditrans", 16),
                ("od_b_all",      63),
            };
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.ShowWater = false; Scene.CurrentRenderSettings.ShowWater = false;
                vm.ShowGeneratedTerrainFoliage = false; Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = false;
                vm.EnableTranslucentWindows = true; Scene.CurrentRenderSettings.EnableTranslucentWindows = true;
                vm.ShowTerrain = true; Scene.CurrentRenderSettings.ShowTerrain = true;
            });
            foreach (var ob in odBuckets)
            {
                MeshRenderSystem.DebugOverdrawBucketMask = ob.Mask;
                await Task.Delay(120);
                var (px, w, h) = await ctx.CaptureFramebufferAsync();
                long g = 0, y = 0, o = 0, r = 0;
                for (var i = 0; i < px.Length; i += 4)
                {
                    int cr = px[i], cg = px[i + 1], cb = px[i + 2];
                    if (cr < 20 && cg < 20 && cb < 20) continue;
                    if (cr > 200 && cg < 110) r++;
                    else if (cr > 200 && cg < 185) o++;
                    else if (cr > 180 && cg > 180) y++;
                    else if (cg > 120) g++;
                }
                double tot = Math.Max(1, (long)w * h);
                WLog($"  {ob.Label,-14} green={g * 100 / tot:0.0}% yellow={y * 100 / tot:0.0}% orange={o * 100 / tot:0.0}% red={r * 100 / tot:0.0}%");
                SaveRgbaJpg(px, w, h, Path.Combine(scopeDir, $"{ob.Label}_v4270.jpg"), 85);
            }
            MeshRenderSystem.DebugOverdrawBucketMask = 0x3F;
            // Final Lit sanity shots confirming windows, lamps, and terrain look clean after FarLights & BoundsTranslucent fix!
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.ShowWater = true; Scene.CurrentRenderSettings.ShowWater = true;
                vm.ShowOceanWater = true; Scene.CurrentRenderSettings.ShowOceanWater = true;
                vm.ShowInlandWaterBodies = true; Scene.CurrentRenderSettings.ShowInlandWaterBodies = true;
                vm.ShowGeneratedTerrainFoliage = true; Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = true;
                vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? vm.ViewModes[0];
                Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
            });
            await Task.Delay(180);
            var (litTown, ltw, lth) = await ctx.CaptureFramebufferAsync();
            SaveRgbaJpg(litTown, ltw, lth, Path.Combine(scopeDir, "lit_town_v4270.jpg"), 85);
            WLog(mrs.DumpLastFrameCulprits(8));

            ctx.FrameSpikeLogSink = null;
            AtomicWriteText(Path.Combine(scopeDir, "watch_tour.txt"), sb.ToString());
            WLog($"WATCH_TOUR_DONE -> {Path.Combine(scopeDir, "watch_tour.txt")}");
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[WATCH_TOUR] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "watch_tour_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }
}
