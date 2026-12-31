using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private sealed record SmoothCombo(
        string Name,
        bool Terrain,
        bool Water,
        bool Grass,
        bool Shadows,
        bool Ao,
        bool Ssr,
        bool Wpo,
        int FpsMode,
        string MotionKind);

    private static async Task RunSmoothAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "smooth_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void SLog(string msg) { sb.AppendLine(msg); Log.Information("[SMOOTH_AUDIT] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(SLog);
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
                new TestCameraSpec { Id = "farm_approach", Map = targetMap.MapInfo.Name, X = -945.1, Y = 42.0, Z = 9.7, Yaw = -42.8, Pitch = -18.0 },
                new TestCameraSpec { Id = "town_approach", Map = targetMap.MapInfo.Name, X = -336.1, Y = 22.0, Z = 181.7, Yaw = 111.9, Pitch = -24.0 },
                new TestCameraSpec { Id = "waterfall_approach", Map = targetMap.MapInfo.Name, X = 180.0, Y = 48.0, Z = -280.0, Yaw = -135.0, Pitch = -20.0 }
            };

            var (vm, _, loadMs, peakRam) = await StreamMapCellsForTestAsync(
                targetMap, scenarios, SLog, maxCells: 165, includeHlodCompleteness: true,
                requiredCellTokens:
                [
                    "8P5YFZQ7K4Y8OD3TAEBSGVNP2",
                    "E6D4STG0H7DQ6TCEUGSB4JFDZ",
                    "8U9BCNABJYZMAMNIWYTVW89QU",
                    "3HTJLE1BMMPJQ8C7G4Z9NAYL3"
                ]);

            var mrs = vm.Scene?.ActorManager.GetSystem<MeshRenderSystem>()
                      ?? throw new InvalidOperationException("MeshRenderSystem missing.");
            var ctx = vm.Context ?? throw new InvalidOperationException("RenderingXContext missing.");

            // Wait for initial terrain load to finish completely before baseline, then test instant toggles!
            for (var wi = 0; wi < 200 && vm.IsLoadingTerrain; wi++) await Task.Delay(100);
            await Task.Delay(800);

            var combos = new[]
            {
                new SmoothCombo("T0_W0_G0_Uncap_Fly",   false, false, false, true,  true,  true,  true,  3, "farm_fly"),
                new SmoothCombo("T0_W0_G0_NoShd_Fly",   false, false, false, false, true,  true,  true,  3, "farm_fly"),
                new SmoothCombo("T1_W0_G0_Uncap_Fly",   true,  false, false, true,  true,  true,  true,  3, "farm_fly"),
                new SmoothCombo("T1_W1_G0_Uncap_Fly",   true,  true,  false, true,  true,  true,  true,  3, "farm_fly"),
                new SmoothCombo("T1_W1_G1_Uncap_Fly",   true,  true,  true,  true,  true,  true,  true,  3, "farm_fly"),
                new SmoothCombo("T1_W1_G1_NoShd_Fly",   true,  true,  true,  false, true,  true,  true,  3, "farm_fly"),
                new SmoothCombo("T1_W1_G1_NoAO_Fly",    true,  true,  true,  true,  false, true,  true,  3, "farm_fly"),
                new SmoothCombo("T1_W1_G1_NoSSR_Fly",   true,  true,  true,  true,  true,  false, true,  3, "farm_fly"),
                new SmoothCombo("T1_W1_G1_NoWPO_Fly",   true,  true,  true,  true,  true,  true,  false, 3, "farm_fly"),
                new SmoothCombo("T1_W1_G1_120Hz_Fly",   true,  true,  true,  true,  true,  true,  true,  0, "farm_fly"),
                new SmoothCombo("T0_W0_G0_120Hz_Town",  false, false, false, true,  true,  true,  true,  0, "town_fly"),
                new SmoothCombo("T1_W1_G1_120Hz_Town",  true,  true,  true,  true,  true,  true,  true,  0, "town_fly"),
                new SmoothCombo("T1_W1_G1_Uncap_Town",  true,  true,  true,  true,  true,  true,  true,  3, "town_fly"),
                new SmoothCombo("T1_W1_G1_NoShd_Town",  true,  true,  true,  false, true,  true,  true,  3, "town_fly"),
                new SmoothCombo("T1_W1_G1_120Hz_Orbit", true,  true,  true,  true,  true,  true,  true,  0, "orbit"),
                new SmoothCombo("T1_W1_G1_120Hz_Water", true,  true,  true,  true,  true,  true,  true,  0, "water_fly"),
                new SmoothCombo("Toggle_Live_120Hz",    true,  true,  true,  true,  true,  true,  true,  0, "live_toggle")
            };

            SLog($"\n=== SMOOTHNESS & STUTTER MATRIX (PER-FRAME MOTION) | Map='{targetMap.MapInfo.Name}' | Load={loadMs}ms | PeakRAM={peakRam}MB | Meshes={vm.MeshCount:N0} ===");
            SLog($"{"Combo",-22} {"AvgFPS",6} {"1%Low",6} {"P95ms",6} {"MaxMs",6} {"EndSm",5} {"MinSm",5} {"Stut",4} {"Jit",5} {"Jmp",5} {"Shd#",4} {"DC",4} {"dGC",9} {"Spk#",4}");

            var spikeLines = new List<string>(128);
            var spikesLock = new object();
            ctx.FrameSpikeLogSink = line =>
            {
                lock (spikesLock)
                {
                    if (spikeLines.Count < 8) spikeLines.Add(line);
                }
            };

            foreach (var c in combos)
            {
                var startX = c.MotionKind switch { "town_fly" => -336.1, "water_fly" => 180.0, _ => -945.1 };
                var startY = c.MotionKind switch { "town_fly" => 36.0, "water_fly" => 48.0, _ => 48.0 };
                var startZ = c.MotionKind switch { "town_fly" => 181.7, "water_fly" => -280.0, _ => 9.7 };
                var baseYaw = c.MotionKind switch { "town_fly" => 111.9, "water_fly" => -135.0, _ => -42.8 };
                var basePitch = c.MotionKind switch { "town_fly" => -26.0, "water_fly" => -20.0, _ => -20.0 };

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? vm.ViewModes[0];
                    Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
                    vm.ShowTerrain = c.Terrain;
                    Scene.CurrentRenderSettings.ShowTerrain = c.Terrain;
                    vm.ShowWater = c.Water;
                    Scene.CurrentRenderSettings.ShowWater = c.Water;
                    vm.ShowGeneratedTerrainFoliage = c.Grass;
                    Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = c.Grass;
                    vm.ShowGroundFoliage = c.Grass;
                    Scene.CurrentRenderSettings.ShowGroundFoliage = c.Grass;
                    vm.EnableShadows = c.Shadows;
                    Scene.CurrentRenderSettings.EnableShadows = c.Shadows;
                    vm.EnableAmbientOcclusion = c.Ao;
                    Scene.CurrentRenderSettings.EnableAmbientOcclusion = c.Ao;
                    vm.EnableWaterSsr = c.Ssr;
                    Scene.CurrentRenderSettings.EnableWaterSsr = c.Ssr;
                    vm.EnableFoliageWpo = c.Wpo;
                    Scene.CurrentRenderSettings.EnableFoliageWpo = c.Wpo;
                    vm.LimitBackgroundFps = false;
                    vm.GpuStatsLevel = 2;
                    Scene.CurrentRenderSettings.GpuStatsLevel = 2;
                    Scene.CurrentRenderSettings.ShowGpuStats = true;
                    var fpsOpt = vm.TargetFpsOptions.FirstOrDefault(o => o.Mode == c.FpsMode);
                    if (fpsOpt is not null) vm.SelectedTargetFps = fpsOpt;
                    Scene.CurrentRenderSettings.TargetFpsMode = c.FpsMode;
                });

                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                        ApplyCameraPose(cam, startX, startY, startZ, baseYaw, basePitch);
                });
                await Task.Delay(350);

                lock (spikesLock) spikeLines.Clear();
                var shStart = mrs.ShadowPassCounter;
                var gc0Start = GC.CollectionCount(0);
                var gc1Start = GC.CollectionCount(1);
                var gc2Start = GC.CollectionCount(2);

                // Drive exact smooth per-frame velocity on render thread (matches real WASD + mouse flight!)
                var elapsedSec = 0.0;
                const double durationSec = 1.6;
                var dirX = Math.Cos(baseYaw * Math.PI / 180.0);
                var dirZ = Math.Sin(baseYaw * Math.PI / 180.0);
                ctx.ResetSmoothnessWindow();
                ctx.StartFrameTimeRecording();
                ctx.PreUpdateCameraAction = (cam, dt) =>
                {
                    elapsedSec += dt;
                    var frac = Math.Clamp(elapsedSec / durationSec, 0.0, 1.0);
                    var curX = c.MotionKind == "orbit" ? startX : startX + dirX * (frac * 95.0);
                    var curY = c.MotionKind == "orbit" ? startY : startY - frac * 18.0;
                    var curZ = c.MotionKind == "orbit" ? startZ : startZ + dirZ * (frac * 95.0);
                    var curYaw = c.MotionKind == "orbit" ? baseYaw + frac * 180.0 : baseYaw;
                    ApplyCameraPose(cam, curX, curY, curZ, curYaw, basePitch);
                };

                if (c.MotionKind == "live_toggle")
                {
                    await Task.Delay(400);
                    await TaskService.RunDispatcherAsync(() => { vm.ShowTerrain = false; Scene.CurrentRenderSettings.ShowTerrain = false; });
                    await Task.Delay(400);
                    await TaskService.RunDispatcherAsync(() => { vm.ShowTerrain = true; Scene.CurrentRenderSettings.ShowTerrain = true; });
                    await Task.Delay(400);
                    await TaskService.RunDispatcherAsync(() => { vm.ShowWater = false; vm.ShowGeneratedTerrainFoliage = false; });
                    await Task.Delay(400);
                    await TaskService.RunDispatcherAsync(() => { vm.ShowWater = true; vm.ShowGeneratedTerrainFoliage = true; });
                }
                else
                {
                    await Task.Delay((int)(durationSec * 1000.0));
                }

                ctx.PreUpdateCameraAction = null;
                var rec = ctx.StopFrameTimeRecording();
                var sm = ctx.ReadSmoothnessWindow();
                var shDelta = mrs.ShadowPassCounter - shStart;
                var dGcStr = $"{GC.CollectionCount(0) - gc0Start}/{GC.CollectionCount(1) - gc1Start}/{GC.CollectionCount(2) - gc2Start}";
                List<string> capSpikes;
                lock (spikesLock) capSpikes = [.. spikeLines];

                SLog($"{c.Name,-22} {rec.AvgFps,6:0.0} {rec.OnePercentLowFps,6:0.0} {rec.P95Ms,6:0.00} {rec.MaxMs,6:0.00} {sm.SmoothPct,4}% {sm.MinSmoothPct,4}% {sm.Stut3s,4} {sm.JitterMs,5:0.00} {sm.CamJump,4:0.0}x {shDelta,4} {mrs.LastTotalDrawCalls,4} {dGcStr,9} {capSpikes.Count,4}");
                foreach (var sp in capSpikes.Take(4))
                    SLog($"    {sp}");
            }

            ctx.FrameSpikeLogSink = null;
            AtomicWriteText(Path.Combine(scopeDir, "smooth_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[SMOOTH_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "smooth_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }
}
