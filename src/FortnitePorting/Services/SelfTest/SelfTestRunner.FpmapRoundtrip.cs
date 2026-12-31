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
using FortnitePorting.Rendering.MapSnapshot;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Windows;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task RunFpmapRoundtripAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "fpmap_roundtrip");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void FLog(string msg) { sb.AppendLine(msg); Log.Information("[FPMAP_TEST] {Msg}", msg); }

        try
        {
            var customOut = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.StartsWith("--fpmap-out=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--fpmap-out=".Length)
                .Trim();
            var targetPath = !string.IsNullOrWhiteSpace(customOut)
                ? customOut
                : !string.IsNullOrWhiteSpace(AppSettings.Application.MapSnapshotDefaultFolder)
                    ? Path.Combine(AppSettings.Application.MapSnapshotDefaultFolder, "Vega_Terrain_test.fpmap")
                    : Path.Combine(scopeDir, "Vega_Terrain_test.fpmap");

            await EnsureLatestInstalledProfileAsync(FLog);
            await MapVM.Initialize();
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);

            var wanted = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter!;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                                           || m.MapInfo.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"Map '{wanted}' not found.");
            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

            // 1. Live full load (geometry + textures + terrain + water)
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

            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await TaskService.RunDispatcherAsync(() =>
            {
                viewer.WindowState = Avalonia.Controls.WindowState.Maximized;
                viewer.Activate();
                viewer.UpdateLayout();
            });
            await Task.Delay(200);

            var totalWork = pickedCells.Count + (persistentPaths.Count > 0 ? 1 : 0);
            var liveLoadSw = Stopwatch.StartNew();
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(Math.Max(1, totalWork), targetMap.MapInfo);

            var streamed = 0;
            if (persistentPaths.Count > 0)
            {
                var pMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                pMeta.WorldFlags = exportMeta.WorldFlags;
                pMeta.SkipLandscapeActors = true;
                var pWorlds = new List<UObject>();
                foreach (var pp in persistentPaths)
                    if (await UEParse.Provider!.SafeLoadPackageObjectAsync(pp) is { } pw) pWorlds.Add(pw);
                if (pWorlds.Count > 0)
                {
                    var pExp = await Exporter.ExportWorldChunkForViewerAsync(pWorlds, pMeta);
                    streamed++;
                    FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                    if (pExp.Length > 0)
                        await viewer.WindowModel.AppendStreamingWorldChunkAsync(pExp, streamed, totalWork);
                }
            }

            var workers = Math.Clamp(Environment.ProcessorCount, 8, 12);
            await Exporter.StreamWorldCellsForViewerAsync(
                pickedCells.Select(c => c.Path).ToArray(),
                exportMeta,
                (exports, doneSnap) => viewer.WindowModel.AppendStreamingWorldChunkAsync(exports, doneSnap, totalWork),
                _ => { },
                doneSnap => viewer.WindowModel.UpdateStreamingProgress(doneSnap, totalWork),
                startDoneCount: streamed,
                chunkTargetSize: 48,
                workerOverride: workers);
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(Math.Max(1, totalWork));

            var vm = viewer.WindowModel;
            var extractedAtm = await MapAtmosphereExtractor.ExtractAsync(targetMap.MapInfo);
            vm.Context?.EnqueueCommand(() => Scene.ActiveAtmosphere = extractedAtm);

            await TaskService.RunDispatcherAsync(() =>
            {
                vm.ShowLobbyUi = false;
                vm.EnableShadows = true;
                Scene.CurrentRenderSettings.EnableShadows = true;
                vm.EnableAmbientOcclusion = true;
                Scene.CurrentRenderSettings.EnableAmbientOcclusion = true;
                vm.UseTextures = true;
                Scene.CurrentRenderSettings.UseTextures = true;
                vm.ShowTerrain = true;
                Scene.CurrentRenderSettings.ShowTerrain = true;
                vm.ShowWater = true;
                Scene.CurrentRenderSettings.ShowWater = true;
                vm.ShowOceanWater = true;
                Scene.CurrentRenderSettings.ShowOceanWater = true;
                vm.ShowInlandWaterBodies = true;
                Scene.CurrentRenderSettings.ShowInlandWaterBodies = true;
                vm.ShowGeneratedTerrainFoliage = false;
                Scene.CurrentRenderSettings.ShowGeneratedTerrainFoliage = false;
                vm.LimitBackgroundFps = false;
            });
            await Task.Delay(500);
            for (var i = 0; i < 600 && (vm.IsLoading || vm.IsLoadingTerrain); i++) await Task.Delay(250);
            await Task.Delay(600);
            liveLoadSw.Stop();

            FLog($"LIVE_READY: {liveLoadSw.ElapsedMilliseconds}ms | Meshes={vm.MeshCount:N0} | Tris={vm.TriangleCount:N0} | TexCap={TextureCache.MaxTextureSize} | RAM={GetRamMb()}MB");
            DumpTownMaterialCheck(vm, "LIVE", FLog);

            // 2. Save standalone .fpmap archive
            var saveStats = await vm.SaveMapSnapshotToPathAsync(targetPath, includeTextures: true);
            FLog($"FPMAP_SAVE: {saveStats.OutputPath} | {saveStats.FormatSummary()} | RAM_AFTER={GetRamMb()}MB");

            // 3. Test strict offline mode (NULL OUT UEParse.Provider so ANY game-file touch crashes!)
            var savedProvider = UEParse.Provider;
            try
            {
                UEParse.Provider = null;

                var peekSw = Stopwatch.StartNew();
                var peekManifest = FpmapReader.PeekManifest(targetPath, out var mmBytes);
                peekSw.Stop();
                FLog($"FPMAP_PEEK: {peekSw.ElapsedMilliseconds}ms | Cells={peekManifest.TotalCells} | Meshes={peekManifest.TotalMeshes:N0} | Geoms={peekManifest.TotalUniqueGeometries:N0} | Mats={peekManifest.TotalUniqueMaterials:N0} | Tex={peekManifest.TotalUniqueTextures:N0} | Terrain={peekManifest.TotalTerrainTiles} | Water={peekManifest.TotalWaterBodies} | Minimap={mmBytes?.Length ?? 0}B");

                // Test MapInfo + WorldPartitionMap offline loading
                var snapMapInfo = new MapInfo(peekManifest.Name, peekManifest.SourceMapPath)
                {
                    IsSnapshot = true,
                    SnapshotPath = targetPath
                };
                var snapWpm = new WorldPartitionMap(snapMapInfo);
                await snapWpm.Load();
                FLog($"FPMAP_WPM_OFFLINE: Grids={snapWpm.Grids.Count} | L0={snapWpm.Grids.Sum(g => g.Maps.Count)} | HLOD={snapWpm.Grids.Sum(g => g.HlodMaps.Count)} | MapBitmap={(snapWpm.MapBitmap is not null ? $"{snapWpm.MapBitmap.PixelSize.Width}x{snapWpm.MapBitmap.PixelSize.Height}" : "null")} | Status='{snapWpm.MinimapStatusText}'");

                // (a) Partial 4x4 center L0 cell load
                var l0Cells = peekManifest.Cells.Where(c => c.HlodLevel == 0).ToList();
                var medX = l0Cells.Select(c => c.GridX).OrderBy(x => x).ElementAtOrDefault(l0Cells.Count / 2);
                var medZ = l0Cells.Select(c => c.GridZ).OrderBy(z => z).ElementAtOrDefault(l0Cells.Count / 2);
                var partialIds = l0Cells
                    .Where(c => Math.Abs(c.GridX - medX) <= 2 && Math.Abs(c.GridZ - medZ) <= 2)
                    .Select(c => c.CellId)
                    .ToHashSet();

                var partialRes = await vm.LoadFpmapSnapshotAsync(targetPath, selectedCellIds: partialIds, includeTerrain: true, includeWater: true, includeTextures: true, includeHlods: true);
                FLog($"FPMAP_PARTIAL_LOAD: SelectedL0={partialIds.Count} | LoadedCells={partialRes.LoadedCells} | Meshes={partialRes.LoadedMeshes:N0} | Tris={partialRes.LoadedTriangles:N0} | Tex={partialRes.LoadedTextures:N0} | Time={partialRes.ElapsedMs}ms | RAM={GetRamMb()}MB");

                // (b) Full map offline load
                var fullRes = await vm.LoadFpmapSnapshotAsync(targetPath, selectedCellIds: null, includeTerrain: true, includeWater: true, includeTextures: true, includeHlods: true);
                FLog($"FPMAP_FULL_LOAD: LoadedCells={fullRes.LoadedCells} | Meshes={fullRes.LoadedMeshes:N0} | Tris={fullRes.LoadedTriangles:N0} | Geoms={fullRes.LoadedGeometries:N0} | Mats={fullRes.LoadedMaterials:N0} | Tex={fullRes.LoadedTextures:N0} | Terrain={fullRes.LoadedTerrainTiles} | Water={fullRes.LoadedWaterBodies} | Time={fullRes.ElapsedMs}ms | RAM={GetRamMb()}MB");
                DumpTownMaterialCheck(vm, "OFFLINE", FLog);

                // Capture visual parity screenshot (exact town_close pose as lit_town_v4270.jpg)
                var ctx = vm.Context ?? throw new InvalidOperationException("Context missing.");
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? vm.ViewModes[0];
                    Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
                    var fpsOpt = vm.TargetFpsOptions.FirstOrDefault(o => o.Mode == 3);
                    if (fpsOpt is not null) vm.SelectedTargetFps = fpsOpt;
                    Scene.CurrentRenderSettings.TargetFpsMode = 3;
                });
                ctx.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                        ApplyCameraPose(cam, -332.0, 20.0, 175.0, 130.0, -14.0);
                });
                await Task.Delay(700);
                ctx.ResetSmoothnessWindow();
                ctx.StartFrameTimeRecording();
                await Task.Delay(2500);
                var stats = ctx.StopFrameTimeRecording();
                var (px, w, h) = await ctx.CaptureFramebufferAsync();
                var shotPath = Path.Combine(scopeDir, "lit_town_fpmap.jpg");
                SaveRgbaJpg(px, w, h, shotPath, 88);
                FLog($"FPMAP_TOWN_RENDER: AvgFPS={stats.AvgFps:0.0} | 1%Low={stats.OnePercentLowFps:0.0} | P95={stats.P95Ms:0.00}ms | Shot={shotPath} ({w}x{h})");
                double rSum = 0, gSum = 0, bSum = 0;
                for (var i = 0; i < px.Length; i += 4) { rSum += px[i]; gSum += px[i + 1]; bSum += px[i + 2]; }
                var pCnt = Math.Max(1.0, px.Length / 4.0);
                FLog($"FPMAP_TOWN_MEAN_RGB: R={rSum / pCnt:0.0} G={gSum / pCnt:0.0} B={bSum / pCnt:0.0}");
            }
            finally
            {
                UEParse.Provider = savedProvider;
            }

            File.WriteAllText(Path.Combine(scopeDir, "fpmap_report.txt"), sb.ToString());
        }
        catch (Exception ex)
        {
            FLog($"ERROR: {ex}");
            File.WriteAllText(Path.Combine(scopeDir, "fpmap_report.txt"), sb.ToString());
            Environment.Exit(1);
        }
    }

    private static void DumpTownMaterialCheck(WindowModels.ModelPreviewWindowModel vm, string tag, Action<string> log)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = vm.PreviewRoot;
        if (root is null) return;
        void Walk(Rendering.Actors.Actor a)
        {
            for (var ci = 0; ci < a.Components.Count; ci++)
            {
                if (a.Components[ci] is Rendering.Components.Mesh.MeshComponent mc
                    && mc.Renderer is Rendering.Renderers.StaticMeshRenderer smr)
                {
                    for (var mi = 0; mi < smr.Materials.Length; mi++)
                    {
                        var m = smr.Materials[mi];
                        var sn = m.SourceName ?? string.Empty;
                        if ((sn.Contains("Tarp", StringComparison.OrdinalIgnoreCase)
                             || sn.Contains("Road_Asphalt", StringComparison.OrdinalIgnoreCase)
                             || sn.Contains("ChainLink_Fence_A", StringComparison.OrdinalIgnoreCase)
                             || sn.Contains("SplineRoad", StringComparison.OrdinalIgnoreCase))
                            && seen.Add(sn) && seen.Count <= 8)
                        {
                            var d0 = m.Diffuse[0];
                            var op = m.OpacityMask;
                            log($"MAT_{tag}: '{sn}' mask={m.IsMasked} trans={m.IsTranslucent} twoS={m.IsTwoSided} road={m.IsSplineRoad} tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) d0=({d0?.Width}x{d0?.Height} {d0?.InternalFormat} srgb={d0?.IsSrgb}) op=({op?.Width}x{op?.Height} {op?.InternalFormat})");
                        }
                    }
                }
            }
            for (var i = 0; i < a.Children.Count; i++) Walk(a.Children[i]);
        }
        Walk(root);
    }
}
