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
    private sealed record FullAuditCase(
        string Name,
        bool UseTex,
        bool Terrain,
        bool Ocean,
        bool Inland,
        bool Grass,
        bool Shadows,
        bool Ao,
        bool Ssr,
        bool Trans,
        int FpsMode,
        string Motion,
        double X,
        double Y,
        double Z,
        double Yaw,
        double Pitch,
        double DurSec = 1.6);

    private static async Task RunFullAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "full_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void FLog(string msg) { sb.AppendLine(msg); Log.Information("[FULL_AUDIT] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(FLog);
            await MapVM.Initialize();
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);

            var wanted = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter!;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                                           || m.MapInfo.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"Map '{wanted}' not found.");
            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

            // Load ENTIRE map (matches real user "Open 3D Map" -> ~53K+ meshes, ~86M tris!)
            var pickedCells = new List<WorldPartitionGridMap>(1024);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var persistentPaths = new List<string>();
            var unloadedTreeL0 = new List<WorldPartitionGridMap>();
            foreach (var g in targetMap.Grids)
            {
                foreach (var m in g.Maps)
                {
                    if (seenPaths.Add(m.Path))
                        pickedCells.Add(m);
                }
                foreach (var hm in g.HlodMaps)
                {
                    if (seenPaths.Add(hm.Path))
                        pickedCells.Add(hm);
                }
            }
            if (!string.IsNullOrEmpty(targetMap.MapInfo.MapPath))
                persistentPaths.Add(targetMap.MapInfo.MapPath);
            foreach (var sub in targetMap.AlwaysLoadedSublevelPaths)
            {
                if (seenPaths.Add(sub))
                    persistentPaths.Add(sub);
            }

            var loadSw = Stopwatch.StartNew();
            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;

            TextureCache.ResetStats();
            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await TaskService.RunDispatcherAsync(() =>
            {
                // Resize to exact 2560x1440 window so GL viewport matches user's 2204x1268!
                viewer.WindowState = Avalonia.Controls.WindowState.Normal;
                viewer.Width = 2560;
                viewer.Height = 1400;
                viewer.UpdateLayout();
            });
            await Task.Delay(200);

            var totalWork = pickedCells.Count + (persistentPaths.Count > 0 ? 1 : 0);
            FLog($"FULL_MAP_PLAN: Map='{targetMap.MapInfo.Name}' Grids={targetMap.Grids.Count} Cells={pickedCells.Count} Persistent={persistentPaths.Count} UnloadedTreeL0={unloadedTreeL0.Count}");
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(Math.Max(1, totalWork), targetMap.MapInfo);

            var streamed = 0;
            var nextLoh = GC.GetTotalMemory(false) + 900L * 1024 * 1024;
            Task pendingUpload = Task.CompletedTask;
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
                        pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(pExp, streamed, totalWork);
                }
            }

            const int batchSize = 24;
            var workers = Math.Clamp(Environment.ProcessorCount, 8, 12);
            for (var start = 0; start < pickedCells.Count; start += batchSize)
            {
                var count = Math.Min(batchSize, pickedCells.Count - start);
                var loaded = new UObject?[count];
                await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(count, workers) }, async (bi, _) =>
                {
                    loaded[bi] = await UEParse.Provider!.SafeLoadPackageObjectAsync(pickedCells[start + bi].Path);
                });
                var worlds = loaded.Where(w => w is not null).Cast<UObject>().ToList();
                var chunkExports = worlds.Count > 0 ? await Exporter.ExportWorldChunkForViewerAsync(worlds, exportMeta) : [];
                await pendingUpload;
                streamed += count;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                if (chunkExports.Length > 0)
                    pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, streamed, totalWork);
                FortnitePorting.WindowModels.ModelPreviewWindowModel.CompactLohAdaptive(ref nextLoh, 900L * 1024 * 1024);
            }
            await pendingUpload;
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(Math.Max(1, totalWork));

            var vm = viewer.WindowModel;
            var extractedAtm = await MapAtmosphereExtractor.ExtractAsync(targetMap.MapInfo);
            vm.Context?.EnqueueCommand(() => Scene.ActiveAtmosphere = extractedAtm);

            await TaskService.RunDispatcherAsync(() =>
            {
                vm.ShowTerrain = true;
                if (vm.TerrainShadingOptions.Length > 1)
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
                vm.UseTextures = false; // Match user's exact Tex=OFF screenshot first!
                Scene.CurrentRenderSettings.UseTextures = false;
                vm.EnableTranslucentWindows = false;
                Scene.CurrentRenderSettings.EnableTranslucentWindows = false;
            });
            for (var i = 0; i < 400 && vm.IsLoadingTerrain; i++) await Task.Delay(200);
            await Task.Delay(800);
            loadSw.Stop();

            var ctx = vm.Context ?? throw new InvalidOperationException("Context missing.");
            var mrs = vm.Scene?.ActorManager.GetSystem<MeshRenderSystem>() ?? throw new InvalidOperationException("MeshRenderSystem missing.");

            FLog($"FULL_LOADED in {loadSw.ElapsedMilliseconds}ms | Res={ctx.ClientSize.X}x{ctx.ClientSize.Y} | Meshes={vm.MeshCount:N0} | Tris={vm.TriangleCount:N0} | RAM={GetRamMb()}MB");

            const double ux = -1150.1, uy = 55.0, uz = 48.1, uyaw = -30.7, upitch = -19.1;

            // Capture user's exact Tex=OFF view and culprit breakdown BEFORE enabling textures!
            ctx.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam) ApplyCameraPose(cam, ux, uy, uz, uyaw, upitch);
            });
            await Task.Delay(700);
            var (texOffRgba, texOffW, texOffH) = await ctx.CaptureFramebufferAsync();
            SaveRgbaJpg(texOffRgba, texOffW, texOffH, Path.Combine(scopeDir, "full_user_spot_texoff.jpg"), 85);

            var dumpTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            ctx.EnqueueCommand(() => dumpTcs.TrySetResult(mrs.DumpLastFrameCulprits(20) + Environment.NewLine + mrs.DumpFullAuditBreakdown()));
            FLog("\n=== CULPRIT DUMP AT USER SPOT (-1150.1, 55.0, 48.1) ===");
            FLog(await dumpTcs.Task);

            var cases = new List<FullAuditCase>
            {
                new("U_TexOFF_Dwm_Still",    false, true, true,  true,  true, true,  true,  true,  false, 0, "still",    ux, uy, uz, uyaw, upitch, 1.8),
                new("U_TexOFF_Dwm_Fly",      false, true, true,  true,  true, true,  true,  true,  false, 0, "fly",      ux, uy, uz, uyaw, upitch, 2.5),
                new("U_TexOFF_P120_Fly",     false, true, true,  true,  true, true,  true,  true,  false, 1, "fly",      ux, uy, uz, uyaw, upitch, 2.5),
                new("U_TexOFF_Uncap_Still",  false, true, true,  true,  true, true,  true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.5),
                new("U_TexOFF_NoOcean",      false, true, false, true,  true, true,  true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoInland",     false, true, true,  false, true, true,  true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoWater",      false, true, false, false, true, true,  true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoTer",        false, false,true,  true,  true, true,  true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoGrs",        false, true, true,  true,  false,true,  true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoShd",        false, true, true,  true,  true, false, true,  true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoAO",         false, true, true,  true,  true, true,  false, true,  false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("U_TexOFF_NoSSR",        false, true, true,  true,  true, true,  true,  false, false, 3, "still",    ux, uy, uz, uyaw, upitch, 1.2),
                new("Lake_All_Uncap",        false, true, true,  true,  true, true,  true,  true,  false, 3, "still",    -1025.0, 22.0, 12.0, -25.0, -22.0, 1.2),
                new("Lake_NoInland_Uncap",   false, true, true,  false, true, true,  true,  true,  false, 3, "still",    -1025.0, 22.0, 12.0, -25.0, -22.0, 1.2),
                new("Lake_NoSSR_Uncap",      false, true, true,  true,  true, true,  true,  false, false, 3, "still",    -1025.0, 22.0, 12.0, -25.0, -22.0, 1.2),
                new("U_TexOFF_Uncap_Fly",    false, true, true,  true,  true, true,  true,  true,  false, 3, "fly",      ux, uy, uz, uyaw, upitch, 2.5)
            };

            FLog($"\n=== FULL MAP AUDIT MATRIX | Res={texOffW}x{texOffH} ===");
            FLog($"{"Case",-22} {"AvgFPS",6} {"1%Low",6} {"P95ms",6} {"MaxMs",6} {"GpuMs",6} {"EndSm",5} {"MinSm",5} {"Stut",4} {"Jit",5} {"Shd#",4} {"DC",4} {"Opq",5} {"OZ",5} {"Ter",5} {"Wat",5} {"Spk#",4}");

            var spikeLines = new List<string>(64);
            var spikesLock = new object();
            ctx.FrameSpikeLogSink = line =>
            {
                lock (spikesLock)
                {
                    if (spikeLines.Count < 8) spikeLines.Add(line);
                }
            };

            foreach (var c in cases)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? vm.ViewModes[0];
                    Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
                    vm.UseTextures = c.UseTex;
                    Scene.CurrentRenderSettings.UseTextures = c.UseTex;
                    vm.ShowTerrain = c.Terrain; Scene.CurrentRenderSettings.ShowTerrain = c.Terrain;
                    vm.ShowWater = true; Scene.CurrentRenderSettings.ShowWater = true;
                    vm.ShowOceanWater = c.Ocean; Scene.CurrentRenderSettings.ShowOceanWater = c.Ocean;
                    vm.ShowInlandWaterBodies = c.Inland; Scene.CurrentRenderSettings.ShowInlandWaterBodies = c.Inland;
                    vm.ShowGeneratedTerrainFoliage = c.Grass; Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = c.Grass;
                    vm.EnableShadows = c.Shadows; Scene.CurrentRenderSettings.EnableShadows = c.Shadows;
                    vm.EnableAmbientOcclusion = c.Ao; Scene.CurrentRenderSettings.EnableAmbientOcclusion = c.Ao;
                    vm.EnableWaterSsr = c.Ssr; Scene.CurrentRenderSettings.EnableWaterSsr = c.Ssr;
                    vm.EnableTranslucentWindows = c.Trans; Scene.CurrentRenderSettings.EnableTranslucentWindows = c.Trans;
                    vm.LimitBackgroundFps = false;
                    vm.GpuStatsLevel = 2; Scene.CurrentRenderSettings.GpuStatsLevel = 2; Scene.CurrentRenderSettings.ShowGpuStats = true;
                    var fpsOpt = vm.TargetFpsOptions.FirstOrDefault(o => o.Mode == c.FpsMode);
                    if (fpsOpt is not null) vm.SelectedTargetFps = fpsOpt;
                    Scene.CurrentRenderSettings.TargetFpsMode = c.FpsMode;
                });
                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam) ApplyCameraPose(cam, c.X, c.Y, c.Z, c.Yaw, c.Pitch);
                });
                await Task.Delay(500);
                lock (spikesLock) spikeLines.Clear();
                var shStart = mrs.ShadowPassCounter;
                var elapsedSec = 0.0;
                var dirX = Math.Cos(c.Yaw * Math.PI / 180.0);
                var dirZ = Math.Sin(c.Yaw * Math.PI / 180.0);
                ctx.ResetSmoothnessWindow();
                ctx.StartFrameTimeRecording();
                if (c.Motion == "fly")
                {
                    ctx.PreUpdateCameraAction = (cam, dt) =>
                    {
                        elapsedSec += dt;
                        var frac = Math.Clamp(elapsedSec / c.DurSec, 0.0, 1.0);
                        ApplyCameraPose(cam, c.X + dirX * (frac * 350.0), c.Y - frac * 12.0, c.Z + dirZ * (frac * 350.0), c.Yaw, c.Pitch);
                    };
                }
                await Task.Delay((int)(c.DurSec * 1000.0));
                ctx.PreUpdateCameraAction = null;

                var rec = ctx.StopFrameTimeRecording();
                var sm = ctx.ReadSmoothnessWindow();
                var shDelta = mrs.ShadowPassCounter - shStart;
                var opqMs = GpuProfiler.GetPassMs(EGpuPass.OpaqueMdi);
                var ozMs = GpuProfiler.GetPassMs(EGpuPass.ZPrepass);
                var terMs = GpuProfiler.GetPassMs(EGpuPass.Terrain);
                var watMs = GpuProfiler.GetPassMs(EGpuPass.Water);
                List<string> capSpikes;
                lock (spikesLock) capSpikes = [.. spikeLines];
                FLog($"{c.Name,-22} {rec.AvgFps,6:0.0} {rec.OnePercentLowFps,6:0.0} {rec.P95Ms,6:0.00} {rec.MaxMs,6:0.00} {ctx.LastGpuFrameMs,6:0.00} {sm.SmoothPct,4}% {sm.MinSmoothPct,4}% {sm.Stut3s,4} {sm.JitterMs,5:0.00} {shDelta,4} {mrs.LastTotalDrawCalls,4} {opqMs,5:0.00} {ozMs,5:0.00} {terMs,5:0.00} {watMs,5:0.00} {capSpikes.Count,4}");
                if (c.Name is "U_TexON_Dwm_Still" or "U_TexON_Dwm_Fly" or "U_TexON_P120_Fly")
                    FLog($"    DIAG hz={ctx.DetectedMonitorHz} mode={Scene.CurrentRenderSettings.TargetFpsMode} fnc={ctx.LastFenceWaitMs:0.00} cmd={ctx.LastProcessCmdMs:0.00} upd={ctx.LastSceneUpdateMs:0.00} cull={mrs.LastCullMs:0.00} batch={mrs.LastBatchMs:0.00} draw={mrs.LastDrawMs:0.00} fxaa={ctx.LastPostProcessMs:0.00} prof={ctx.LastProfilerMs:0.00} swp={ctx.LastSwapMs:0.00} pce={ctx.LastPaceWaitMs:0.00}");
                foreach (var sp in capSpikes.Take(4))
                    FLog($"    {sp}");
            }

            // Re-dump water count check
            var wDumpTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            ctx.EnqueueCommand(() => wDumpTcs.TrySetResult(mrs.DumpFullAuditBreakdown()));
            FLog("\n=== POST-TEX WATER/CULPRIT CHECK ===");
            FLog(await wDumpTcs.Task);

            // Now stream real textures and test Tex=ON at exact same user spot + flying!
            await TaskService.RunDispatcherAsync(() => { vm.UseTextures = true; Scene.CurrentRenderSettings.UseTextures = true; });
            await Task.Delay(250);
            for (var i = 0; i < 600 && vm.IsLoading; i++) await Task.Delay(250);
            await Task.Delay(700);
            ctx.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam) ApplyCameraPose(cam, ux, uy, uz, uyaw, upitch);
            });
            await Task.Delay(500);
            var (litRgba, litW, litH) = await ctx.CaptureFramebufferAsync();
            SaveRgbaJpg(litRgba, litW, litH, Path.Combine(scopeDir, "full_user_spot_lit.jpg"), 85);

            var texOnCases = new[]
            {
                new FullAuditCase("U_TexON_Dwm_Still",   true, true, true,  true,  true, true,  true,  true,  true, 0, "still", ux, uy, uz, uyaw, upitch, 1.8),
                new FullAuditCase("U_TexON_Dwm_Fly",     true, true, true,  true,  true, true,  true,  true,  true, 0, "fly",   ux, uy, uz, uyaw, upitch, 2.5),
                new FullAuditCase("U_TexON_P120_Fly",    true, true, true,  true,  true, true,  true,  true,  true, 1, "fly",   ux, uy, uz, uyaw, upitch, 2.5),
                new FullAuditCase("U_TexON_Uncap_Still", true, true, true,  true,  true, true,  true,  true,  true, 3, "still", ux, uy, uz, uyaw, upitch, 1.5),
                new FullAuditCase("U_TexON_NoOcean",     true, true, false, true,  true, true,  true,  true,  true, 3, "still", ux, uy, uz, uyaw, upitch, 1.2),
                new FullAuditCase("U_TexON_NoInland",    true, true, true,  false, true, true,  true,  true,  true, 3, "still", ux, uy, uz, uyaw, upitch, 1.2),
                new FullAuditCase("U_TexON_NoWater",     true, true, false, false, true, true,  true,  true,  true, 3, "still", ux, uy, uz, uyaw, upitch, 1.2),
                new FullAuditCase("U_TexON_NoShd",       true, true, true,  true,  true, false, true,  true,  true, 3, "still", ux, uy, uz, uyaw, upitch, 1.2),
                new FullAuditCase("U_TexON_NoTrans",     true, true, true,  true,  true, true,  true,  true,  false,3, "still", ux, uy, uz, uyaw, upitch, 1.2),
                new FullAuditCase("U_TexON_Uncap_Fly",   true, true, true,  true,  true, true,  true,  true,  true, 3, "fly",   ux, uy, uz, uyaw, upitch, 2.5),
            };
            FLog("\n=== FULL MAP AUDIT (TEXTURES ON) ===");
            foreach (var c in texOnCases)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.ShowTerrain = c.Terrain; Scene.CurrentRenderSettings.ShowTerrain = c.Terrain;
                    vm.ShowWater = true; Scene.CurrentRenderSettings.ShowWater = true;
                    vm.ShowOceanWater = c.Ocean; Scene.CurrentRenderSettings.ShowOceanWater = c.Ocean;
                    vm.ShowInlandWaterBodies = c.Inland; Scene.CurrentRenderSettings.ShowInlandWaterBodies = c.Inland;
                    vm.ShowGeneratedTerrainFoliage = c.Grass; Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = c.Grass;
                    vm.EnableShadows = c.Shadows; Scene.CurrentRenderSettings.EnableShadows = c.Shadows;
                    vm.EnableAmbientOcclusion = c.Ao; Scene.CurrentRenderSettings.EnableAmbientOcclusion = c.Ao;
                    vm.EnableWaterSsr = c.Ssr; Scene.CurrentRenderSettings.EnableWaterSsr = c.Ssr;
                    vm.EnableTranslucentWindows = c.Trans; Scene.CurrentRenderSettings.EnableTranslucentWindows = c.Trans;
                    var fpsOpt = vm.TargetFpsOptions.FirstOrDefault(o => o.Mode == c.FpsMode);
                    if (fpsOpt is not null) vm.SelectedTargetFps = fpsOpt;
                    Scene.CurrentRenderSettings.TargetFpsMode = c.FpsMode;
                });
                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam) ApplyCameraPose(cam, c.X, c.Y, c.Z, c.Yaw, c.Pitch);
                });
                await Task.Delay(500);
                lock (spikesLock) spikeLines.Clear();
                var shStart = mrs.ShadowPassCounter;
                var elapsedSec = 0.0;
                var dirX = Math.Cos(c.Yaw * Math.PI / 180.0);
                var dirZ = Math.Sin(c.Yaw * Math.PI / 180.0);
                ctx.ResetSmoothnessWindow();
                ctx.StartFrameTimeRecording();
                if (c.Motion == "fly")
                {
                    ctx.PreUpdateCameraAction = (cam, dt) =>
                    {
                        elapsedSec += dt;
                        var frac = Math.Clamp(elapsedSec / c.DurSec, 0.0, 1.0);
                        ApplyCameraPose(cam, c.X + dirX * (frac * 350.0), c.Y - frac * 12.0, c.Z + dirZ * (frac * 350.0), c.Yaw, c.Pitch);
                    };
                }
                await Task.Delay((int)(c.DurSec * 1000.0));
                ctx.PreUpdateCameraAction = null;

                var rec = ctx.StopFrameTimeRecording();
                var sm = ctx.ReadSmoothnessWindow();
                var shDelta = mrs.ShadowPassCounter - shStart;
                var opqMs = GpuProfiler.GetPassMs(EGpuPass.OpaqueMdi);
                var ozMs = GpuProfiler.GetPassMs(EGpuPass.ZPrepass);
                var terMs = GpuProfiler.GetPassMs(EGpuPass.Terrain);
                var watMs = GpuProfiler.GetPassMs(EGpuPass.Water);
                List<string> capSpikes;
                lock (spikesLock) capSpikes = [.. spikeLines];
                FLog($"{c.Name,-22} {rec.AvgFps,6:0.0} {rec.OnePercentLowFps,6:0.0} {rec.P95Ms,6:0.00} {rec.MaxMs,6:0.00} {ctx.LastGpuFrameMs,6:0.00} {sm.SmoothPct,4}% {sm.MinSmoothPct,4}% {sm.Stut3s,4} {sm.JitterMs,5:0.00} {shDelta,4} {mrs.LastTotalDrawCalls,4} {opqMs,5:0.00} {ozMs,5:0.00} {terMs,5:0.00} {watMs,5:0.00} {capSpikes.Count,4}");
                if (c.Name is "U_TexON_Dwm_Still" or "U_TexON_Dwm_Fly" or "U_TexON_P120_Fly")
                    FLog($"    DIAG hz={ctx.DetectedMonitorHz} mode={Scene.CurrentRenderSettings.TargetFpsMode} fnc={ctx.LastFenceWaitMs:0.00} cmd={ctx.LastProcessCmdMs:0.00} upd={ctx.LastSceneUpdateMs:0.00} cull={mrs.LastCullMs:0.00} batch={mrs.LastBatchMs:0.00} draw={mrs.LastDrawMs:0.00} fxaa={ctx.LastPostProcessMs:0.00} prof={ctx.LastProfilerMs:0.00} swp={ctx.LastSwapMs:0.00} pce={ctx.LastPaceWaitMs:0.00}");
                foreach (var sp in capSpikes.Take(4))
                    FLog($"    {sp}");
            }

            // Re-dump water count check
            var wDumpTcs2 = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            ctx.EnqueueCommand(() => wDumpTcs2.TrySetResult(mrs.DumpFullAuditBreakdown()));
            FLog("\n=== POST-TEX WATER/CULPRIT CHECK ===");
            FLog(await wDumpTcs2.Task);

            ctx.FrameSpikeLogSink = null;
            AtomicWriteText(Path.Combine(scopeDir, "full_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FULL_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "full_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }
}
