using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using Newtonsoft.Json;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private sealed class PerfScenarioMetrics
    {
        public string Id { get; set; } = string.Empty;
        public int Frames { get; set; }
        public double AvgFps { get; set; }
        public double Low1PctFps { get; set; }
        public double FrameMsP50 { get; set; }
        public double FrameMsP95 { get; set; }
        public double FrameMsP99 { get; set; }
        public double CullMs { get; set; }
        public double BatchMs { get; set; }
        public double DrawMs { get; set; }
        public double TerrainZMs { get; set; }
        public double OpaqueZMs { get; set; }
        public double TerrainColorMs { get; set; }
        public double OpaqueMdiMs { get; set; }
        public double MaskedMdiMs { get; set; }
        public double FoliageMs { get; set; }
        public double WaterMs { get; set; }
        public double TransMs { get; set; }
        public double ShadowMs { get; set; }
        public long RenderedTris { get; set; }
        public long FoliageTris { get; set; }
        public long WaterTris { get; set; }
        public int TotalDrawCalls { get; set; }
        public int ObjectsOnScreen { get; set; }
        public int ShadowRebuilds { get; set; }
        public long WorkingSetMb { get; set; }
    }

    private sealed class PerfBenchReport
    {
        public string Timestamp { get; set; } = string.Empty;
        public string MapName { get; set; } = string.Empty;
        public string CullerEngine { get; set; } = string.Empty;
        public int ViewportWidth { get; set; }
        public int ViewportHeight { get; set; }
        public long LoadTotalMs { get; set; }
        public long PeakRamMb { get; set; }
        public double DiskWriteMb { get; set; }
        public int MeshCount { get; set; }
        public long TriangleCount { get; set; }
        public List<PerfScenarioMetrics> Scenarios { get; set; } = [];
    }

    private static async Task RunPerfBenchAsync(string? mapFilter, string? baselineArg, bool saveBaseline, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "perf_bench");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void PLog(string msg) { sb.AppendLine(msg); Log.Information("[PERF_BENCH] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(PLog);
            await MapVM.Initialize();
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);

            var wanted = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter!;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                                           || m.MapInfo.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"Map '{wanted}' not found.");
            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

            var scenarios = new[]
            {
                new TestCameraSpec { Id = "farm_wheat_close",   Map = targetMap.MapInfo.Name, X = -945.1, Y = 39.0,  Z = 9.7,    Yaw = -42.8,  Pitch = -18.0 },
                new TestCameraSpec { Id = "dense_town_fence",   Map = targetMap.MapInfo.Name, X = -336.1, Y = 8.9,   Z = 181.7,  Yaw = 111.9,  Pitch = -29.2 },
                new TestCameraSpec { Id = "waterfall_l0_water", Map = targetMap.MapInfo.Name, X = 800.1,  Y = 69.0,  Z = -119.7, Yaw = -15.6,  Pitch = -1.1  },
                new TestCameraSpec { Id = "high_overview_hlod", Map = targetMap.MapInfo.Name, X = -619.2, Y = 166.3, Z = 322.2,  Yaw = -143.1, Pitch = -30.0 },
                new TestCameraSpec { Id = "sky_only",           Map = targetMap.MapInfo.Name, X = -945.1, Y = 140.0, Z = 9.7,    Yaw = 0.0,    Pitch = 82.0  }
            };

            var startWriteMb = GetProcessWriteMb();
            var (vm, _, loadMs, peakRam) = await StreamMapCellsForTestAsync(
                targetMap, scenarios, PLog, maxCells: 165, includeHlodCompleteness: true,
                requiredCellTokens: [
                    "8P5YFZQ7K4Y8OD3TAEBSGVNP2",
                    "E6D4STG0H7DQ6TCEUGSB4JFDZ",
                    "8U9BCNABJYZMAMNIWYTVW89QU",
                    "3HTJLE1BMMPJQ8C7G4Z9NAYL3"
                ]);

            var mrs = vm.Scene?.ActorManager.GetSystem<MeshRenderSystem>()
                      ?? throw new InvalidOperationException("MeshRenderSystem missing.");
            var ctx = vm.Context ?? throw new InvalidOperationException("RenderingXContext missing.");

            await TaskService.RunDispatcherAsync(() =>
            {
                vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? vm.ViewModes[0];
                Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
                vm.UseTextures = true; Scene.CurrentRenderSettings.UseTextures = true;
                if (!vm.ShowTerrain) vm.ShowTerrain = true;
                vm.ShowWater = true; Scene.CurrentRenderSettings.ShowWater = true;
                vm.ShowGeneratedTerrainFoliage = true; Scene.CurrentRenderSettings.ShowGroundFoliage = true;
                vm.EnableShadows = true; Scene.CurrentRenderSettings.EnableShadows = true;
                vm.LimitBackgroundFps = false;
                var uncapped = vm.TargetFpsOptions.FirstOrDefault(o => o.Mode == 3);
                if (uncapped is not null)
                {
                    vm.SelectedTargetFps = uncapped;
                    Scene.CurrentRenderSettings.TargetFpsMode = uncapped.Mode;
                }
                else
                {
                    Scene.CurrentRenderSettings.TargetFpsMode = 3;
                }
            });

            await Task.Delay(250);
            var report = new PerfBenchReport
            {
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                MapName = targetMap.MapInfo.Name,
                CullerEngine = MeshRenderSystem.CullerEngine,
                ViewportWidth = ctx.ClientSize.X,
                ViewportHeight = ctx.ClientSize.Y,
                LoadTotalMs = loadMs,
                PeakRamMb = peakRam,
                DiskWriteMb = Math.Max(0.0, GetProcessWriteMb() - Math.Max(0.0, startWriteMb)),
                MeshCount = vm.MeshCount,
                TriangleCount = vm.TriangleCount
            };

            PLog($"\n=== PERF BENCHMARK | Map='{report.MapName}' | Res={report.ViewportWidth}x{report.ViewportHeight} | Load={loadMs}ms | PeakRAM={peakRam}MB | DiskW={report.DiskWriteMb:0.1}MB | Meshes={report.MeshCount:N0} | Tris={report.TriangleCount:N0} ===");
            PLog($"BENCH_STATE: IsPaused={ctx.IsPaused} Minimized={Scene.CurrentRenderSettings.IsWindowMinimized} Focused={Scene.CurrentRenderSettings.IsWindowFocused} TotalEntries={mrs.TotalMeshEntryCount} ViewMode={Scene.CurrentRenderSettings.ViewMode} TargetFps={Scene.CurrentRenderSettings.TargetFpsMode}");
            PLog($"{"Scenario",-20} {"AvgFPS",7} {"1%Low",7} {"P95ms",7} {"Cull",6} {"Draw",6} {"Fol",6} {"Water",6} {"DC",5} {"Obj",6} {"RenTris",11}");

            foreach (var sc in scenarios)
            {
                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, sc.X, sc.Y, sc.Z, sc.Yaw, sc.Pitch);
                });
                await Task.Delay(750);

                var shStart = mrs.ShadowPassCounter;
                ctx.StartFrameTimeRecording();
                await Task.Delay(900);
                var rec = ctx.StopFrameTimeRecording();
                if (rec.Frames == 0)
                    PLog($"  ZERO_FRAMES[{sc.Id}]: IsPaused={ctx.IsPaused} Min={Scene.CurrentRenderSettings.IsWindowMinimized} PauseWhenMin={Scene.CurrentRenderSettings.PauseWhenMinimized} Entries={mrs.TotalMeshEntryCount} LastVis={mrs.LastVisibleCount} LastDc={mrs.LastTotalDrawCalls} Size={ctx.ClientSize.X}x{ctx.ClientSize.Y}");
                var shDelta = mrs.ShadowPassCounter - shStart;
                var wsMb = GetRamMb();
                if (wsMb > report.PeakRamMb) report.PeakRamMb = wsMb;

                var item = new PerfScenarioMetrics
                {
                    Id = sc.Id,
                    Frames = rec.Frames,
                    AvgFps = Math.Round(rec.AvgFps, 1),
                    Low1PctFps = Math.Round(rec.OnePercentLowFps, 1),
                    FrameMsP50 = Math.Round(rec.AvgFps > 0.1 ? 1000.0 / rec.AvgFps : 0.0, 2),
                    FrameMsP95 = Math.Round(rec.P95Ms, 2),
                    FrameMsP99 = Math.Round(ctx.LiveP99FrameMs, 2),
                    CullMs = Math.Round(mrs.LastCullMs, 3),
                    BatchMs = Math.Round(mrs.LastBatchMs, 3),
                    DrawMs = Math.Round(mrs.LastDrawMs, 3),
                    TerrainZMs = Math.Round(mrs.LastTerrainZMs, 3),
                    OpaqueZMs = Math.Round(mrs.LastOpaqueZMs, 3),
                    TerrainColorMs = Math.Round(mrs.LastTerrainColorMs, 3),
                    OpaqueMdiMs = Math.Round(mrs.LastOpaqueMdiMs, 3),
                    MaskedMdiMs = Math.Round(mrs.LastMaskedMdiMs, 3),
                    FoliageMs = Math.Round(mrs.LastFoliageMs, 3),
                    WaterMs = Math.Round(mrs.LastWaterMs, 3),
                    TransMs = Math.Round(mrs.LastTransMs, 3),
                    ShadowMs = Math.Round(mrs.LastShadowMs, 3),
                    RenderedTris = mrs.LastRenderedTriangles,
                    FoliageTris = mrs.LastFoliageTriangles,
                    WaterTris = mrs.LastWaterTriangles,
                    TotalDrawCalls = mrs.LastTotalDrawCalls,
                    ObjectsOnScreen = mrs.LastObjectsOnScreen,
                    ShadowRebuilds = shDelta,
                    WorkingSetMb = wsMb
                };
                report.Scenarios.Add(item);
                PLog($"{item.Id,-20} {item.AvgFps,7:0.0} {item.Low1PctFps,7:0.0} {item.FrameMsP95,7:0.00} {item.CullMs,6:0.00} {item.DrawMs,6:0.00} {item.FoliageMs,6:0.00} {item.WaterMs,6:0.00} {item.TotalDrawCalls,5} {item.ObjectsOnScreen,6} {item.RenderedTris,11:N0}");
                if (sc.Id is "sky_only" or "farm_wheat_close")
                {
                    var dumpTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ctx.EnqueueCommand(() => dumpTcs.TrySetResult(mrs.DumpLastFrameCulprits(8)));
                    PLog(await dumpTcs.Task);
                }
                if (sc.Id is "farm_wheat_close" or "dense_town_fence" or "waterfall_l0_water" or "high_overview_hlod")
                {
                    var pLvl = sc.Id == "farm_wheat_close" ? 2 : 1;
                    await TaskService.RunDispatcherAsync(() => { vm.GpuStatsLevel = pLvl; Scene.CurrentRenderSettings.GpuStatsLevel = pLvl; Scene.CurrentRenderSettings.ShowGpuStats = true; });
                    await Task.Delay(450);
                    PLog($"  GPU_PASS_TIMINGS ({sc.Id}, L{pLvl}):\n{GpuProfiler.OverlayText}");
                    await TaskService.RunDispatcherAsync(() => { vm.GpuStatsLevel = 0; Scene.CurrentRenderSettings.GpuStatsLevel = 0; Scene.CurrentRenderSettings.ShowGpuStats = false; });
                }
            }

            // Scenario 6: 24 x 15-degree rapid camera turn sweep (settle position first so we measure pure rotation!)
            ctx.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } c)
                    ApplyCameraPose(c, -945.1, 42.0, 9.7, -42.8, -20.0);
            });
            await Task.Delay(350);

            var sweepStartSh = mrs.ShadowPassCounter;
            ctx.StartFrameTimeRecording();
            for (var fi = 0; fi < 24; fi++)
            {
                var yawTurn = -42.8 + fi * 15.0;
                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, -945.1, 42.0, 9.7, yawTurn, -20.0);
                });
                await Task.Delay(32);
            }
            var sweepRec = ctx.StopFrameTimeRecording();
            var sweepItem = new PerfScenarioMetrics
            {
                Id = "camera_turn_sweep",
                Frames = sweepRec.Frames,
                AvgFps = Math.Round(sweepRec.AvgFps, 1),
                Low1PctFps = Math.Round(sweepRec.OnePercentLowFps, 1),
                FrameMsP50 = Math.Round(sweepRec.AvgFps > 0.1 ? 1000.0 / sweepRec.AvgFps : 0.0, 2),
                FrameMsP95 = Math.Round(sweepRec.P95Ms, 2),
                FrameMsP99 = Math.Round(sweepRec.MaxMs, 2),
                CullMs = Math.Round(mrs.LastCullMs, 3),
                DrawMs = Math.Round(mrs.LastDrawMs, 3),
                FoliageMs = Math.Round(mrs.LastFoliageMs, 3),
                WaterMs = Math.Round(mrs.LastWaterMs, 3),
                RenderedTris = mrs.LastRenderedTriangles,
                TotalDrawCalls = mrs.LastTotalDrawCalls,
                ObjectsOnScreen = mrs.LastObjectsOnScreen,
                ShadowRebuilds = mrs.ShadowPassCounter - sweepStartSh,
                WorkingSetMb = GetRamMb()
            };
            report.Scenarios.Add(sweepItem);
            PLog($"{sweepItem.Id,-20} {sweepItem.AvgFps,7:0.0} {sweepItem.Low1PctFps,7:0.0} {sweepItem.FrameMsP95,7:0.00} {sweepItem.CullMs,6:0.00} {sweepItem.DrawMs,6:0.00} {sweepItem.FoliageMs,6:0.00} {sweepItem.WaterMs,6:0.00} {sweepItem.TotalDrawCalls,5} {sweepItem.ObjectsOnScreen,6} {sweepItem.RenderedTris,11:N0} (ShadowRebuilds={sweepItem.ShadowRebuilds})");

            var latestJsonPath = Path.Combine(scopeDir, "latest.json");
            var baselineJsonPath = string.IsNullOrWhiteSpace(baselineArg)
                ? Path.Combine(scopeDir, "baseline.json")
                : Path.GetFullPath(baselineArg!);

            var json = JsonConvert.SerializeObject(report, Formatting.Indented);
            AtomicWriteText(latestJsonPath, json);

            if (saveBaseline)
            {
                AtomicWriteText(baselineJsonPath, json);
                PLog($"\nBASELINE_SAVED: {baselineJsonPath}");
            }
            else if (File.Exists(baselineJsonPath))
            {
                var baseRep = JsonConvert.DeserializeObject<PerfBenchReport>(File.ReadAllText(baselineJsonPath));
                if (baseRep is not null)
                {
                    if (baseRep.ViewportWidth > 0 && baseRep.ViewportHeight > 0
                        && (baseRep.ViewportWidth != report.ViewportWidth || baseRep.ViewportHeight != report.ViewportHeight))
                    {
                        PLog($"\n[RES_MISMATCH] Current={report.ViewportWidth}x{report.ViewportHeight} vs Baseline={baseRep.ViewportWidth}x{baseRep.ViewportHeight} — frame times are NOT apples-to-apples! Re-save baseline at maximized resolution with -SaveBaseline.");
                    }
                    PLog($"\n=== BASELINE DIFF (vs {baseRep.Timestamp}) ===");
                    var anyReg = false;
                    foreach (var cur in report.Scenarios)
                    {
                        var old = baseRep.Scenarios.FirstOrDefault(s => s.Id == cur.Id);
                        if (old is null) continue;
                        var p50Delta = old.FrameMsP50 > 0.1 ? (cur.FrameMsP50 - old.FrameMsP50) / old.FrameMsP50 * 100.0 : 0.0;
                        var p50AbsMs = cur.FrameMsP50 - old.FrameMsP50;
                        var p95Delta = old.FrameMsP95 > 0.1 ? (cur.FrameMsP95 - old.FrameMsP95) / old.FrameMsP95 * 100.0 : 0.0;
                        var p95AbsMs = cur.FrameMsP95 - old.FrameMsP95;
                        var dcDelta = old.TotalDrawCalls > 0 ? (cur.TotalDrawCalls - old.TotalDrawCalls) / (double)old.TotalDrawCalls * 100.0 : 0.0;
                        var triDelta = old.RenderedTris > 0 ? (cur.RenderedTris - old.RenderedTris) / (double)old.RenderedTris * 100.0 : 0.0;
                        var ftReg = (p95Delta > 10.0 && p95AbsMs > 0.35) || (p50Delta > 10.0 && p50AbsMs > 0.25);
                        var ftWarn = (p95Delta > 5.0 && p95AbsMs > 0.15) || (p50Delta > 5.0 && p50AbsMs > 0.12);
                        var verdict = (ftReg || dcDelta > 10.0 || triDelta > 10.0) ? "REGRESSION"
                                    : (ftWarn || dcDelta > 5.0 || triDelta > 5.0) ? "WARN"
                                    : "PASS";
                        if (verdict == "REGRESSION") anyReg = true;
                        PLog($"  [{verdict,-10}] {cur.Id,-20} P50={p50Delta:+0.0;-0.0;0.0}%({p50AbsMs:+0.00;-0.00;0.00}ms) P95={p95Delta:+0.0;-0.0;0.0}%({p95AbsMs:+0.00;-0.00;0.00}ms) DC={dcDelta:+0.0;-0.0;0.0}% Tris={triDelta:+0.0;-0.0;0.0}%");
                    }
                    var ramDelta = baseRep.PeakRamMb > 0 ? (report.PeakRamMb - baseRep.PeakRamMb) / (double)baseRep.PeakRamMb * 100.0 : 0.0;
                    PLog($"  [{(ramDelta > 10.0 ? "REGRESSION" : ramDelta > 5.0 ? "WARN" : "PASS"),-10}] {"PeakRAM",-20} {report.PeakRamMb}MB vs {baseRep.PeakRamMb}MB ({ramDelta:+0.0;-0.0;0.0}%)");
                    PLog($"OVERALL_VERDICT: {(anyReg || ramDelta > 10.0 ? "REGRESSION" : "PASS")}");
                }
            }

            AtomicWriteText(Path.Combine(scopeDir, "perf_bench.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[PERF_BENCH] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "perf_bench_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }
}
