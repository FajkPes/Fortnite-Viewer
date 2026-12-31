using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Models.Map;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.WindowModels;
using FortnitePorting.Windows;
using Newtonsoft.Json;
using OpenTK.Mathematics;
using Serilog;
using SkiaSharp;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task RunScopedBaselineAsync(string? mapFilter, string outDir)
    {
        var baselineRoot = Path.Combine(outDir, "baseline_v4.1.0");
        Directory.CreateDirectory(baselineRoot);
        var metricsPath = Path.Combine(baselineRoot, "metrics.json");
        var allLogs = new StringBuilder();

        void LogLine(string msg)
        {
            allLogs.AppendLine(msg);
            Log.Information("[BASELINE] {Msg}", msg);
        }

        try
        {
            var cameras = LoadTestCameras()
                .Where(c => c.Scopes.Contains("baseline", StringComparer.OrdinalIgnoreCase))
                .ToList();

            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(200);

            var activeProfile = AppSettings.Installation.CurrentProfile?.ProfileName ?? "Default";
            LogLine($"Baseline run started | Profile='{activeProfile}' | MapFilter='{mapFilter ?? "*"}'");

            var existingMetrics = File.Exists(metricsPath)
                ? JsonConvert.DeserializeObject<Dictionary<string, BaselineMapMetrics>>(File.ReadAllText(metricsPath))
                  ?? new Dictionary<string, BaselineMapMetrics>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, BaselineMapMetrics>(StringComparer.OrdinalIgnoreCase);

            var mapGroups = cameras
                .GroupBy(c => c.Map, StringComparer.OrdinalIgnoreCase)
                .Where(g => string.IsNullOrWhiteSpace(mapFilter) || g.Key.Contains(mapFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var grp in mapGroups)
            {
                var targetMap = MapVM.Maps.FirstOrDefault(m =>
                    m.MapInfo.Name.Equals(grp.Key, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.Name.Contains(grp.Key, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.MapPath.Contains(grp.Key, StringComparison.OrdinalIgnoreCase));

                if (targetMap is null)
                {
                    LogLine($"SKIP map '{grp.Key}': not available in active profile '{activeProfile}'.");
                    continue;
                }

                var mapDir = Path.Combine(baselineRoot, targetMap.MapInfo.Name);
                Directory.CreateDirectory(mapDir);

                var camList = grp.ToList();
                var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(targetMap, camList, LogLine, maxCells: 28);

                var markersPassed = 0;
                var markersTotal = 0;
                var chalkWhite = 0.0;
                await RunBiomeColorTruthAuditAsync(
                    loadedMap,
                    mapDir,
                    (cat, desc, ok, info) =>
                    {
                        if (cat == "BIOME_TRUTH")
                        {
                            markersTotal++;
                            if (ok) markersPassed++;
                        }
                        else if (cat == "CHALK_WHITE_TERRAIN")
                        {
                            var m = Regex.Match(info, @"ChalkWhite=([0-9]+(?:[\.,][0-9]+)?)%");
                            if (m.Success)
                                double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out chalkWhite);
                        }
                    },
                    LogLine);

                var mapMetrics = new BaselineMapMetrics
                {
                    MapName = loadedMap.MapInfo.Name,
                    Profile = activeProfile,
                    LoadTimeMs = loadMs,
                    PeakRamMb = peakRamMb,
                    MeshCount = vm.MeshCount,
                    TriangleCount = vm.TriangleCount,
                    MaterialCount = MaterialCache.Count,
                    TextureCount = TextureCache.Count,
                    FailedTextureLoads = TextureCache.FailedTextureLoads,
                    MissingDiffuseCount = CountMissingDiffuseMaterials(vm),
                    BiomeMarkersPassed = markersPassed,
                    BiomeMarkersTotal = markersTotal,
                    ChalkWhitePct = chalkWhite
                };

                if (vm.Context is not null)
                {
                    foreach (var camSpec in camList)
                    {
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.UseTextures = camSpec.UseTextures;
                            vm.ShowWater = camSpec.ShowWater;
                            vm.EnableCelShading = camSpec.CelShading;
                            if (vm.TerrainShadingOptions.Length > 1)
                                vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
                        });
                        vm.Context.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                                ApplyCameraPose(cam, camSpec.X, camSpec.Y, camSpec.Z, camSpec.Yaw, camSpec.Pitch);
                        });
                        await Task.Delay(380);
                        var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                        var imgPath = Path.Combine(mapDir, $"{camSpec.Id}.jpg");
                        SaveRgbaJpg(rgba, w, h, imgPath, 85);
                        var stats = ComputeImageStatsFromRgba(rgba, w, h);
                        mapMetrics.Cameras[camSpec.Id] = stats;
                        LogLine($"  CAM {camSpec.Id}: MeanLuma={stats.MeanLuma:0.000}, MeanChroma={stats.MeanChroma:0.000}, TerrainChroma={stats.TerrainMeanChroma:0.000}, White={stats.WhitePct:0.00}% -> {imgPath}");
                    }
                }

                existingMetrics[loadedMap.MapInfo.Name] = mapMetrics;
                AtomicWriteText(metricsPath, JsonConvert.SerializeObject(existingMetrics, Formatting.Indented));
                LogLine($"Updated baseline metrics at {metricsPath}");
            }

            AtomicWriteText(Path.Combine(baselineRoot, $"baseline_log_{(string.IsNullOrWhiteSpace(mapFilter) ? "all" : mapFilter)}.txt"), allLogs.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[BASELINE] Failed");
            AtomicWriteText(Path.Combine(baselineRoot, "baseline_error.txt"), ex.ToString() + Environment.NewLine + allLogs);
            Environment.Exit(1);
        }
    }

    private static async Task RunScopedCaptureAsync(string scope, string? mapFilter, string outDir)
    {
        var scopeRoot = Path.Combine(outDir, $"scope_{scope}");
        Directory.CreateDirectory(scopeRoot);
        var metricsPath = Path.Combine(scopeRoot, "metrics.json");
        var allLogs = new StringBuilder();

        void LogLine(string msg)
        {
            allLogs.AppendLine(msg);
            Log.Information("[SCOPE:{Scope}] {Msg}", scope.ToUpperInvariant(), msg);
        }

        try
        {
            var cameras = LoadTestCameras()
                .Where(c => c.Scopes.Contains(scope, StringComparer.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrWhiteSpace(mapFilter) || c.Map.Contains(mapFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (cameras.Count == 0)
            {
                LogLine($"No cameras in test_cameras.json matched scope='{scope}' map='{mapFilter ?? "*"}'.");
                Environment.Exit(1);
                return;
            }

            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(200);

            var activeProfile = AppSettings.Installation.CurrentProfile?.ProfileName ?? "Default";
            var existingMetrics = File.Exists(metricsPath)
                ? JsonConvert.DeserializeObject<Dictionary<string, BaselineMapMetrics>>(File.ReadAllText(metricsPath))
                  ?? new Dictionary<string, BaselineMapMetrics>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, BaselineMapMetrics>(StringComparer.OrdinalIgnoreCase);

            foreach (var grp in cameras.GroupBy(c => c.Map, StringComparer.OrdinalIgnoreCase))
            {
                var targetMap = MapVM.Maps.FirstOrDefault(m =>
                    m.MapInfo.Name.Equals(grp.Key, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.Name.Contains(grp.Key, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.MapPath.Contains(grp.Key, StringComparison.OrdinalIgnoreCase));
                if (targetMap is null)
                {
                    LogLine($"SKIP map '{grp.Key}': not available in active profile '{activeProfile}'.");
                    continue;
                }

                var mapDir = Path.Combine(scopeRoot, targetMap.MapInfo.Name);
                Directory.CreateDirectory(mapDir);

                var camList = grp.ToList();
                var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(targetMap, camList, LogLine, maxCells: 36);

                var uniqueMats = new HashSet<Rendering.Materials.Material>();
                foreach (var a in CollectAllSceneActors(vm.PreviewRoot))
                {
                    var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                    if (mc?.Renderer is not StaticMeshRenderer smr) continue;
                    foreach (var rm in smr.Materials)
                    {
                        if (rm is not null) uniqueMats.Add(rm);
                    }
                }

                var mdVolumeOpaque = uniqueMats.Where(m => m.IsVolumetricOverlay && !m.IsTranslucent).ToList();
                var volCount = uniqueMats.Count(m => m.IsVolumetricOverlay);
                var roadCount = uniqueMats.Count(m => m.IsSplineRoad);
                var twoSidedFolCount = uniqueMats.Count(m => m.IsTwoSidedFoliage);
                var unlitCount = uniqueMats.Count(m => m.IsUnlit);
                var megaVertMb = StaticMeshMegaBuffer.TotalVertices * (double)StaticMeshMegaBuffer.BytesPerVertex / (1024.0 * 1024.0);
                var megaIdxMb = StaticMeshMegaBuffer.TotalIndices * 4.0 / (1024.0 * 1024.0);

                LogLine($"=== PHASE 2 METRICS [{loadedMap.MapInfo.Name}] (Load={loadMs}ms, PeakRAM={peakRamMb}MB) ===");
                LogLine($"  [{(StaticMeshMegaBuffer.BytesPerVertex == 36 ? "PASS" : "FAIL")}] StaticMeshMegaBuffer.BytesPerVertex = {StaticMeshMegaBuffer.BytesPerVertex} (TotalVerts={StaticMeshMegaBuffer.TotalVertices:N0}, VBO={megaVertMb:0.0}MB, IBO={megaIdxMb:0.0}MB)");
                LogLine($"  [{(TextureCache.FailedTextureLoads == 0 ? "PASS" : "FAIL")}] TextureCache.FailedTextureLoads = {TextureCache.FailedTextureLoads} (UniqueReasons={TextureCache.FailedTextureReasons.Count})");
                foreach (var kv in TextureCache.FailedTextureReasons.Take(20))
                    LogLine($"    FAIL_TEX: {kv.Key} -> {kv.Value}");
                LogLine($"  [{(mdVolumeOpaque.Count == 0 ? "PASS" : "FAIL")}] MD_VOLUME_IN_OPAQUE_PASS = {mdVolumeOpaque.Count}");
                LogLine($"  Material Flags: TotalUnique={uniqueMats.Count}, MissingDiffuse={CountMissingDiffuseMaterials(vm)}, IsVolumetricOverlay={volCount}, IsSplineRoad={roadCount}, IsTwoSidedFoliage={twoSidedFolCount}, IsUnlit={unlitCount}");
                var atm = FortnitePorting.Rendering.Core.Scene.ActiveAtmosphere;
                LogLine($"  Atmosphere: Extracted={atm.HasExtractedData}, Sun=({atm.SunDirection.X:0.00},{atm.SunDirection.Y:0.00},{atm.SunDirection.Z:0.00}), FogDens={atm.FogDensity:0.00000}, Falloff={atm.FogHeightFalloff:0.000}, Start={atm.FogStartDistanceMeters:0.0}m, LFV={atm.LocalFogVolumes.Count}, IsToon={atm.IsToonMap}, Sources=[{atm.SourceSummary}]");

                var mapMetrics = new BaselineMapMetrics
                {
                    MapName = loadedMap.MapInfo.Name,
                    Profile = activeProfile,
                    LoadTimeMs = loadMs,
                    PeakRamMb = peakRamMb,
                    MeshCount = vm.MeshCount,
                    TriangleCount = vm.TriangleCount,
                    MaterialCount = MaterialCache.Count,
                    TextureCount = TextureCache.Count,
                    FailedTextureLoads = TextureCache.FailedTextureLoads,
                    MissingDiffuseCount = CountMissingDiffuseMaterials(vm)
                };

                if (vm.Context is not null)
                {
                    foreach (var camSpec in camList)
                    {
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.UseTextures = camSpec.UseTextures;
                            vm.ShowWater = camSpec.ShowWater;
                            vm.EnableCelShading = camSpec.CelShading;
                            if (vm.TerrainShadingOptions.Length > 1)
                                vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
                        });
                        vm.Context.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                                ApplyCameraPose(cam, camSpec.X, camSpec.Y, camSpec.Z, camSpec.Yaw, camSpec.Pitch);
                        });
                        await Task.Delay(380);
                        var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                        var imgPath = Path.Combine(mapDir, $"{camSpec.Id}.jpg");
                        SaveRgbaJpg(rgba, w, h, imgPath, 88);
                        var stats = ComputeImageStatsFromRgba(rgba, w, h);
                        mapMetrics.Cameras[camSpec.Id] = stats;
                        LogLine($"  CAM {camSpec.Id}: MeanLuma={stats.MeanLuma:0.000}, P98Luma={stats.P98Luma:0.000}, White={stats.WhitePct:0.00}%, MeanChroma={stats.MeanChroma:0.000}, TerrChroma={stats.TerrainMeanChroma:0.000} -> {imgPath}");
                        if (camSpec.Id.Equals("delilah_scr10_biome_trees", StringComparison.OrdinalIgnoreCase))
                        {
                            var camPos = new Vector3((float)camSpec.X, (float)camSpec.Y, (float)camSpec.Z);
                            var yawR = MathHelper.DegreesToRadians((float)camSpec.Yaw);
                            var pitchR = MathHelper.DegreesToRadians((float)camSpec.Pitch);
                            var cp = MathF.Cos(pitchR);
                            var camFwd = Vector3.Normalize(new Vector3(MathF.Cos(yawR) * cp, MathF.Sin(pitchR), MathF.Sin(yawR) * cp));
                            var nearTrees = CollectAllSceneActors(vm.PreviewRoot)
                                .Select(a =>
                                {
                                    var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                                    var smr = mc?.Renderer as StaticMeshRenderer;
                                    var pos = mc?.WorldMatrix.Row3.Xyz ?? Vector3.Zero;
                                    var dVec = pos - camPos;
                                    var dist = dVec.Length;
                                    var dot = dist > 0.1f ? Vector3.Dot(dVec / dist, camFwd) : 1f;
                                    return (a.Name, mc, smr, dist, dot);
                                })
                                .Where(x => x.smr is not null && !x.mc!.IsImpostorOnly && x.dot > 0.35f && x.dist < 220f
                                            && (x.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                                                || x.Name.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
                                                || x.Name.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                                || x.Name.Contains("Oak", StringComparison.OrdinalIgnoreCase)
                                                || x.Name.Contains("Katsura", StringComparison.OrdinalIgnoreCase)
                                                || x.Name.Contains("Beech", StringComparison.OrdinalIgnoreCase)))
                                .OrderBy(x => x.dist)
                                .Take(5);
                            foreach (var t in nearTrees)
                            {
                                var matInfo = string.Join(" | ", t.smr!.Materials.Select((m, idx) =>
                                    $"[{idx}]{m.SourceName}(Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}),ExpLeaf={m.HasExplicitMaterialLeafColor},Cpd={m.AcceptsCustomPrimitiveColor})"));
                                LogLine($"    TREE_SCR10 d={t.dist:0.0}m '{t.Name}' -> {matInfo}");
                            }
                        }
                        if (camSpec.Id.Equals("wild_scr11_tire_yard_cube", StringComparison.OrdinalIgnoreCase))
                        {
                            var passWhite = stats.WhitePct < 2.0;
                            var passP98 = stats.P98Luma < 0.90;
                            LogLine($"  [{(passWhite ? "PASS" : "FAIL")}] TireYard WhitePct = {stats.WhitePct:0.000}% (< 2.0%)");
                            LogLine($"  [{(passP98 ? "PASS" : "FAIL")}] TireYard P98Luma = {stats.P98Luma:0.000} (< 0.90)");
                            if (!passWhite)
                            {
                                var camPos = new Vector3((float)camSpec.X, (float)camSpec.Y, (float)camSpec.Z);
                                var yawR = MathHelper.DegreesToRadians((float)camSpec.Yaw);
                                var pitchR = MathHelper.DegreesToRadians((float)camSpec.Pitch);
                                var cp = MathF.Cos(pitchR);
                                var camFwd = Vector3.Normalize(new Vector3(MathF.Cos(yawR) * cp, MathF.Sin(pitchR), MathF.Sin(yawR) * cp));
                                var inFrustum = new List<(string Name, Vector3 Pos, float Dist, float Radius, StaticMeshRenderer Smr)>();
                                foreach (var a in CollectAllSceneActors(vm.PreviewRoot))
                                {
                                    var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                                    if (mc?.Renderer is not StaticMeshRenderer smr || smr.IsLandscape) continue;
                                    var pos = mc.WorldMatrix.Row3.Xyz;
                                    var dVec = pos - camPos;
                                    var dist = dVec.Length;
                                    if (dist >= 120f || dist < 0.1f) continue;
                                    var dot = Vector3.Dot(dVec / dist, camFwd);
                                    if (dot <= 0.35f) continue;
                                    var bb = smr.SharedGeometry?.BoundingBox;
                                    var extentLen = bb is { } box ? (box.Max - box.Min).Size() * 0.005f : 1f;
                                    var maxScale = MathF.Max(mc.WorldMatrix.Row0.Xyz.Length, MathF.Max(mc.WorldMatrix.Row1.Xyz.Length, mc.WorldMatrix.Row2.Xyz.Length));
                                    inFrustum.Add((a.Name, pos, dist, extentLen * maxScale, smr));
                                }
                                LogLine($"  DIAG TireYard top 10 largest in-frustum meshes ({inFrustum.Count} total):");
                                foreach (var item in inFrustum.OrderByDescending(x => x.Radius).Take(10))
                                {
                                    LogLine($"    MESH '{item.Name}' Pos=({item.Pos.X:0.0},{item.Pos.Y:0.0},{item.Pos.Z:0.0}) Dist={item.Dist:0.0}m Radius={item.Radius:0.0}m Mats={item.Smr.Materials.Length}");
                                    for (var mi = 0; mi < item.Smr.Materials.Length; mi++)
                                    {
                                        var rm = item.Smr.Materials[mi];
                                        if (rm is null) continue;
                                        LogLine($"      Mat[{mi}] '{rm.SourceName}' Trans={rm.IsTranslucent} Vol={rm.IsVolumetricOverlay} Add={rm.IsAdditive} Mask={rm.IsMasked} Unlit={rm.IsUnlit} Diff0={rm.Diffuse[0] is not null} Tint=({rm.BaseColorTint.X:0.00},{rm.BaseColorTint.Y:0.00},{rm.BaseColorTint.Z:0.00})");
                                    }
                                }
                            }
                        }
                    }
                }

                existingMetrics[loadedMap.MapInfo.Name] = mapMetrics;
                AtomicWriteText(metricsPath, JsonConvert.SerializeObject(existingMetrics, Formatting.Indented));
            }

            AtomicWriteText(Path.Combine(scopeRoot, $"log_{(string.IsNullOrWhiteSpace(mapFilter) ? "all" : mapFilter)}.txt"), allLogs.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[SCOPE:{Scope}] Failed", scope);
            AtomicWriteText(Path.Combine(scopeRoot, "error.txt"), ex.ToString() + Environment.NewLine + allLogs);
            Environment.Exit(1);
        }
    }

    private static async Task RunCompareBaselineAsync(string scope, string? mapFilter, string outDir)
    {
        var baselineRoot = Path.Combine(outDir, "baseline_v4.1.0");
        var scopeRoot = Path.Combine(outDir, $"scope_{scope}");
        var reportSb = new StringBuilder();
        void LogLine(string msg)
        {
            reportSb.AppendLine(msg);
            Log.Information("[COMPARE] {Msg}", msg);
        }

        try
        {
            var cameras = LoadTestCameras()
                .Where(c => c.Scopes.Contains(scope, StringComparer.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrWhiteSpace(mapFilter) || c.Map.Contains(mapFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (cameras.Count == 0)
            {
                LogLine($"No cameras in test_cameras.json matched scope='{scope}' map='{mapFilter ?? "*"}'.");
                Environment.Exit(1);
                return;
            }

            var hasRegression = false;
            var mapVMInitialized = false;

            foreach (var grp in cameras.GroupBy(c => c.Map, StringComparer.OrdinalIgnoreCase))
            {
                var camList = grp.ToList();
                var mapNameGuess = grp.Key;
                var cachedScopeDir = Directory.Exists(scopeRoot)
                    ? Directory.GetDirectories(scopeRoot).FirstOrDefault(d => Path.GetFileName(d).Contains(mapNameGuess, StringComparison.OrdinalIgnoreCase))
                    : null;
                var allCachedPresent = cachedScopeDir is not null && camList.All(c => File.Exists(Path.Combine(cachedScopeDir, $"{c.Id}.jpg")));

                string resolvedMapName;
                ModelPreviewWindowModel? vm = null;
                if (allCachedPresent && cachedScopeDir is not null)
                {
                    resolvedMapName = Path.GetFileName(cachedScopeDir);
                    LogLine($"Using saved scope captures in {cachedScopeDir} for zero-reload baseline comparison.");
                }
                else
                {
                    if (!mapVMInitialized)
                    {
                        await MapVM.Initialize();
                        await Task.Delay(400);
                        for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                            await Task.Delay(200);
                        mapVMInitialized = true;
                    }
                    var targetMap = MapVM.Maps.FirstOrDefault(m =>
                        m.MapInfo.Name.Contains(grp.Key, StringComparison.OrdinalIgnoreCase)
                        || m.MapInfo.MapPath.Contains(grp.Key, StringComparison.OrdinalIgnoreCase));
                    if (targetMap is null) continue;

                    var streamed = await StreamMapCellsForTestAsync(targetMap, camList, LogLine, maxCells: 36);
                    vm = streamed.Vm;
                    resolvedMapName = streamed.Map.MapInfo.Name;
                    if (vm.Context is null) continue;
                }

                const int tileW = 640;
                const int tileH = 360;
                const int labelH = 38;
                using var sheet = new SKBitmap(tileW * 2, (tileH + labelH) * camList.Count, SKColorType.Rgba8888, SKAlphaType.Premul);
                using var canvas = new SKCanvas(sheet);
                canvas.Clear(new SKColor(18, 22, 28, 255));
                using var textPaint = new SKPaint { Color = SKColors.White, TextSize = 14f, IsAntialias = true, FakeBoldText = true };
                using var okPaint = new SKPaint { Color = new SKColor(110, 245, 140, 255), TextSize = 14f, IsAntialias = true, FakeBoldText = true };
                using var warnPaint = new SKPaint { Color = new SKColor(255, 115, 115, 255), TextSize = 14f, IsAntialias = true, FakeBoldText = true };

                var rowIdx = 0;
                foreach (var camSpec in camList)
                {
                    SKBitmap? afterBmp = null;
                    ImageStats afterStats;
                    if (allCachedPresent && cachedScopeDir is not null)
                    {
                        var afterImgPath = Path.Combine(cachedScopeDir, $"{camSpec.Id}.jpg");
                        afterBmp = SKBitmap.Decode(afterImgPath);
                        afterStats = ComputeImageStatsFromBitmap(afterBmp!);
                    }
                    else
                    {
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm!.UseTextures = camSpec.UseTextures;
                            vm.ShowWater = camSpec.ShowWater;
                            vm.EnableCelShading = camSpec.CelShading;
                            if (vm.TerrainShadingOptions.Length > 1)
                                vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
                        });
                        vm!.Context!.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                                ApplyCameraPose(cam, camSpec.X, camSpec.Y, camSpec.Z, camSpec.Yaw, camSpec.Pitch);
                        });
                        await Task.Delay(380);
                        var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                        afterStats = ComputeImageStatsFromRgba(rgba, w, h);

                        afterBmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                        var flipped = new byte[rgba.Length];
                        var stride = w * 4;
                        for (var y = 0; y < h; y++)
                            Buffer.BlockCopy(rgba, (h - 1 - y) * stride, flipped, y * stride, stride);
                        System.Runtime.InteropServices.Marshal.Copy(flipped, 0, afterBmp.GetPixels(), flipped.Length);
                    }

                    using var ownedAfterBmp = afterBmp;
                    var baseImgPath = Path.Combine(baselineRoot, resolvedMapName, $"{camSpec.Id}.jpg");
                    using var beforeBmp = File.Exists(baseImgPath) ? SKBitmap.Decode(baseImgPath) : null;
                    var beforeStats = beforeBmp is not null ? ComputeImageStatsFromBitmap(beforeBmp) : null;

                    var yOff = rowIdx * (tileH + labelH);
                    if (beforeBmp is not null)
                        canvas.DrawBitmap(beforeBmp, new SKRect(0, yOff, tileW, yOff + tileH));
                    if (ownedAfterBmp is not null)
                        canvas.DrawBitmap(ownedAfterBmp, new SKRect(tileW, yOff, tileW * 2, yOff + tileH));

                    var dLuma = beforeStats is not null ? afterStats.MeanLuma - beforeStats.MeanLuma : 0.0;
                    var dChroma = beforeStats is not null ? afterStats.TerrainMeanChroma - beforeStats.TerrainMeanChroma : 0.0;
                    var dWhite = beforeStats is not null ? afterStats.WhitePct - beforeStats.WhitePct : 0.0;
                    var rowRegressed = dWhite > 3.0;
                    if (rowRegressed) hasRegression = true;

                    var header = $"{camSpec.Id} | BEFORE L={beforeStats?.MeanLuma:0.000} TerrC={beforeStats?.TerrainMeanChroma:0.000} -> AFTER L={afterStats.MeanLuma:0.000} ({dLuma:+0.000;-0.000;0.000}) TerrC={afterStats.TerrainMeanChroma:0.000} ({dChroma:+0.000;-0.000;0.000}) White={afterStats.WhitePct:0.00}% P98={afterStats.P98Luma:0.000}";
                    canvas.DrawText(header, 12, yOff + tileH + 24, rowRegressed ? warnPaint : (!camSpec.UseTextures && afterStats.TerrainMeanChroma < 0.02 ? okPaint : textPaint));
                    LogLine(header);
                    rowIdx++;
                }

                var sheetPath = Path.Combine(outDir, $"compare_{scope}_{resolvedMapName}.jpg");
                using var img = SKImage.FromBitmap(sheet);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 88);
                var tmp = sheetPath + ".tmp";
                using (var fs = File.Open(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    data.SaveTo(fs);
                File.Move(tmp, sheetPath, overwrite: true);
                LogLine($"Saved comparison sheet: {sheetPath}");
            }

            AtomicWriteText(Path.Combine(outDir, $"compare_{scope}_{(string.IsNullOrWhiteSpace(mapFilter) ? "all" : mapFilter)}_report.txt"), reportSb.ToString());
            Environment.Exit(hasRegression ? 1 : 0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[COMPARE] Failed");
            Environment.Exit(1);
        }
    }

    private sealed class ForensicsMapSummary
    {
        public string MapName { get; set; } = string.Empty;
        public string Profile { get; set; } = string.Empty;
        public bool H1ExpressionsPresent { get; set; }
        public int H1MastersWithExpressions { get; set; }
        public int H1MastersChecked { get; set; }
        public bool H1CachedDataPresent { get; set; }
        public int H1MastersWithCachedData { get; set; }
        public bool H2SourceCellGuidPresent { get; set; }
        public bool H2HlodBoundsPresent { get; set; }
        public int H2StreamingLevelsCount { get; set; }
        public int H2LevelInstancesCount { get; set; }
        public int H2MegaWallFilesCount { get; set; }
        public int H2VistaFilesCount { get; set; }
        public bool H3GrassOutputPresent { get; set; }
        public int H3LgtCount { get; set; }
        public double H4NoTexWaterOffTerrainMeanChroma { get; set; }
        public double H4NoTexWaterOffTerrainMaxChroma { get; set; }
        public int H4FailedTextureLoads { get; set; }
        public int H4NoDiffuseMaterialCount { get; set; }
    }

    private static async Task RunScopedForensicsAsync(string? mapFilter, string outDir)
    {
        var summaryPath = Path.Combine(outDir, "forensics_summary.json");
        try
        {
            var cameras = LoadTestCameras()
                .Where(c => c.Scopes.Contains("forensics", StringComparer.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrWhiteSpace(mapFilter) || c.Map.Contains(mapFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();

            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(200);

            var activeProfile = AppSettings.Installation.CurrentProfile?.ProfileName ?? "Default";
            var existingSummaries = File.Exists(summaryPath)
                ? JsonConvert.DeserializeObject<Dictionary<string, ForensicsMapSummary>>(File.ReadAllText(summaryPath))
                  ?? new Dictionary<string, ForensicsMapSummary>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ForensicsMapSummary>(StringComparer.OrdinalIgnoreCase);

            var provider = UEParse.Provider!;

            foreach (var grp in cameras.GroupBy(c => c.Map, StringComparer.OrdinalIgnoreCase))
            {
                var targetMap = MapVM.Maps.FirstOrDefault(m =>
                    m.MapInfo.Name.Equals(grp.Key, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.Name.Contains(grp.Key, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.MapPath.Contains(grp.Key, StringComparison.OrdinalIgnoreCase));
                if (targetMap is null) continue;

                var sb = new StringBuilder();
                void FLog(string msg)
                {
                    sb.AppendLine(msg);
                    Log.Information("[FORENSICS:{Map}] {Msg}", targetMap.MapInfo.Name, msg);
                }

                FLog($"=== UE5 SCOPED FORENSICS: {targetMap.MapInfo.Name} (Profile={activeProfile}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
                var camList = grp.ToList();
                var (vm, loadedMap, _, _) = await StreamMapCellsForTestAsync(targetMap, camList, FLog, maxCells: 28);
                var actors = CollectAllSceneActors(vm.PreviewRoot);

                var summary = new ForensicsMapSummary
                {
                    MapName = loadedMap.MapInfo.Name,
                    Profile = activeProfile
                };

                var discoveredMasterPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // --- SECTION 1: Local actor & material inspection around every forensics camera ---
                FLog("");
                FLog("=== SECTION 1: ACTORS & MATERIALS NEAR SCREENSHOT COORDINATES ===");
                foreach (var camSpec in camList)
                {
                    var camPos = new Vector3((float)camSpec.X, (float)camSpec.Y, (float)camSpec.Z);
                    var yawRad = MathHelper.DegreesToRadians((float)camSpec.Yaw);
                    var pitchRad = MathHelper.DegreesToRadians((float)camSpec.Pitch);
                    var cosP = MathF.Cos(pitchRad);
                    var camFwd = Vector3.Normalize(new Vector3(MathF.Cos(yawRad) * cosP, MathF.Sin(pitchRad), MathF.Sin(yawRad) * cosP));

                    var candidates = new List<(Actor Act, StaticMeshRenderer Smr, Vector3 Pos, float Dist, float RayAlign)>();
                    foreach (var a in actors)
                    {
                        var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                        if (mc?.Renderer is not StaticMeshRenderer smr) continue;
                        var pos = mc.WorldMatrix.Row3.Xyz;
                        var delta = pos - camPos;
                        var distXZ = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
                        var dist = delta.Length;
                        var dot = dist > 0.1f ? Vector3.Dot(delta / dist, camFwd) : 1f;
                        if (distXZ <= 45f || (dist <= 120f && dot >= 0.72f))
                            candidates.Add((a, smr, pos, dist, dot));
                    }

                    FLog($"--- CAM {camSpec.Id} @ ({camSpec.X:0.0},{camSpec.Y:0.0},{camSpec.Z:0.0}) [{camSpec.Description}] -> {candidates.Count} nearby/in-view actors ---");
                    var seenMeshMat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in candidates.OrderBy(c => c.Dist).Take(80))
                    {
                        var matPaths = item.Smr.DebugMaterialPaths ?? [];
                        var sig = $"{item.Act.Name.Split("_UAID_")[0]}|{string.Join(",", matPaths)}";
                        if (!seenMeshMat.Add(sig)) continue;
                        if (seenMeshMat.Count > 15) break;

                        FLog($"  ACTOR '{item.Act.Name}' dist={item.Dist:0.0}m dot={item.RayAlign:0.00} pos=({item.Pos.X:0.0},{item.Pos.Y:0.0},{item.Pos.Z:0.0}) HasMid={item.Smr.SharedGeometry?.MidLodGeometry is not null} HasFar={item.Smr.SharedGeometry?.FarLodGeometry is not null} HasImp={item.Smr.SharedGeometry?.ImpostorLodGeometry is not null} HasCPD={item.Smr.DeferredCustomPrimitiveColor.HasValue}");
                        for (var si = 0; si < Math.Max(matPaths.Length, item.Smr.Materials.Length); si++)
                        {
                            var mp = si < matPaths.Length ? matPaths[si] : null;
                            var rm = si < item.Smr.Materials.Length ? item.Smr.Materials[si] : null;
                            FLog($"    Slot[{si}]: Path='{mp ?? "null"}' | Resolved(Diff={rm?.Diffuse[0] is not null}, Mask={rm?.IsMasked}, Trans={rm?.IsTranslucent}, Add={rm?.IsAdditive}, Impostor={rm?.IsImpostor}, ShadowProxy={rm?.IsShadowProxy}, Tint=({rm?.BaseColorTint.X:0.00},{rm?.BaseColorTint.Y:0.00},{rm?.BaseColorTint.Z:0.00}))");

                            if (!string.IsNullOrEmpty(mp))
                                await InspectMaterialChainForForensicsAsync(mp!, discoveredMasterPaths, FLog);
                        }
                    }
                }

                // --- SECTION 2: Hypothesis H1 (UMaterial expression graph vs CachedExpressionData) ---
                FLog("");
                FLog("=== SECTION 2: HYPOTHESIS H1 (UMaterial Expressions vs CachedExpressionData) ===");
                foreach (var kw in new[] { "Vega_LS_Base", "Delilah_LS_Base", "WildEstate_LS_Base", "DirtPath", "Impostor", "FoliageMaster", "Volume" })
                {
                    var match = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains(kw, StringComparison.OrdinalIgnoreCase) && (k.Contains("/M_", StringComparison.OrdinalIgnoreCase) || k.Contains($"M_{kw}", StringComparison.OrdinalIgnoreCase)));
                    if (match is not null) discoveredMasterPaths.Add(match[..^7]);
                }

                var h1Checked = 0;
                var h1ExprCount = 0;
                var h1CachedCount = 0;
                foreach (var masterPath in discoveredMasterPaths.Take(12))
                {
                    var master = await provider.SafeLoadPackageObjectAsync<UMaterial>(masterPath);
                    if (master is null) continue;
                    h1Checked++;
                    var propNames = master.Properties.Select(p => p.Name.Text).ToList();
                    var hasExpr = propNames.Any(n => n.Equals("Expressions", StringComparison.OrdinalIgnoreCase));
                    var exprCount = master.GetOrDefault<FPackageIndex[]>("Expressions", []).Length;
                    if (exprCount > 0 || hasExpr) h1ExprCount++;

                    var pins = new[] { "BaseColor", "OpacityMask", "EmissiveColor", "SubsurfaceColor", "Normal", "Roughness" }
                        .Where(pin => propNames.Any(p => p.Equals(pin, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                    var hasCached = propNames.Any(p => p.Equals("CachedExpressionData", StringComparison.OrdinalIgnoreCase));
                    if (hasCached) h1CachedCount++;
                    var hasTexStreaming = propNames.Any(p => p.Equals("TextureStreamingData", StringComparison.OrdinalIgnoreCase));
                    var domain = master.GetOrDefault<FName?>("MaterialDomain")?.Text ?? ReadEnumText(master, "MaterialDomain");
                    var blend = ReadEnumText(master, "BlendMode");
                    var shading = ReadEnumText(master, "ShadingModel");
                    var shadingModels = ReadPropSummary(master, "ShadingModels");
                    var twoSided = master.GetOrDefault("TwoSided", false);
                    var clip = master.GetOrDefault("OpacityMaskClipValue", 0.333f);

                    FLog($"  MASTER '{master.Name}' ({masterPath}): Domain={domain}, Blend={blend}, Shading={shading}, ShadingModels={shadingModels}, TwoSided={twoSided}, Clip={clip:0.000}");
                    FLog($"    Expressions={exprCount} (prop={hasExpr}), Pins=[{string.Join(",", pins)}], CachedExpressionData={hasCached}, TextureStreamingData={hasTexStreaming}");
                    FLog($"    AllProps({propNames.Count}): {string.Join(", ", propNames.Take(35))}");
                    if (hasCached && master.GetOrDefault<FStructFallback?>("CachedExpressionData") is { } ced)
                    {
                        var cedProps = ced.Properties.Select(p => p.Name.Text).ToList();
                        FLog($"    CachedExpressionData.Props: {string.Join(", ", cedProps)}");
                        var funcs = ced.GetOrDefault<FStructFallback[]>("FunctionInfos", []);
                        FLog($"    CachedExpressionData.FunctionInfos({funcs.Length}): {string.Join(", ", funcs.Take(8).Select(f => f.GetOrDefault<FSoftObjectPath>("Function").AssetPathName.Text.Split('/').LastOrDefault()))}");
                    }
                }
                summary.H1MastersChecked = h1Checked;
                summary.H1MastersWithExpressions = h1ExprCount;
                summary.H1ExpressionsPresent = h1ExprCount > 0;
                summary.H1MastersWithCachedData = h1CachedCount;
                summary.H1CachedDataPresent = h1CachedCount > 0;
                FLog($"VERDICT H1: EXPRESSIONS_PRESENT={summary.H1ExpressionsPresent} ({h1ExprCount}/{h1Checked}), CACHED_DATA_PRESENT={summary.H1CachedDataPresent} ({h1CachedCount}/{h1Checked})");

                // --- SECTION 3: Hypothesis H2 (UWorld, StreamingLevels, LevelInstance, RuntimeHash, HLODs, MegaWall/Vista) ---
                FLog("");
                FLog("=== SECTION 3: HYPOTHESIS H2 (HLODs, SourceCellGuid, MegaWall, Vista, StreamingLevels) ===");
                var worldObj = await provider.SafeLoadPackageObjectAsync<UWorld>(loadedMap.MapInfo.MapPath);
                if (worldObj is not null)
                {
                    var streamingLevels = worldObj.GetOrDefault<FPackageIndex[]>("StreamingLevels", []);
                    summary.H2StreamingLevelsCount = streamingLevels.Length;
                    FLog($"  World.StreamingLevels: Count={streamingLevels.Length}");
                    foreach (var slIdx in streamingLevels.Take(20))
                    {
                        var sl = slIdx?.Load();
                        var wa = sl?.GetOrDefault<FSoftObjectPath>("WorldAsset").AssetPathName.Text ?? "-";
                        FLog($"    SL: {sl?.Name ?? "null"} ({sl?.ExportType ?? "null"}) WorldAsset={wa}");
                    }

                    var pLevel = worldObj.PersistentLevel.Load<ULevel>();
                    if (pLevel is not null)
                    {
                        var levelInstances = new List<string>();
                        int niagaraCount = 0, localFogCount = 0, expFogCount = 0, todmCount = 0, landscapeCount = 0;
                        foreach (var aIdx in pLevel.Actors)
                        {
                            var act = aIdx?.Load();
                            if (act is null) continue;
                            var et = act.ExportType;
                            var an = act.Name;
                            if (et.Contains("LevelInstance", StringComparison.OrdinalIgnoreCase) || et.Contains("PackedLevel", StringComparison.OrdinalIgnoreCase))
                            {
                                var wa = act.GetOrDefault<FSoftObjectPath>("WorldAsset").AssetPathName.Text;
                                levelInstances.Add($"{an} ({et}) -> {wa}");
                            }
                            if (et.Contains("Landscape", StringComparison.OrdinalIgnoreCase)) landscapeCount++;
                            if (et.Contains("Niagara", StringComparison.OrdinalIgnoreCase) || an.Contains("Niagara", StringComparison.OrdinalIgnoreCase)) niagaraCount++;
                            if (et.Contains("LocalFog", StringComparison.OrdinalIgnoreCase)) localFogCount++;
                            if (et.Contains("ExponentialHeightFog", StringComparison.OrdinalIgnoreCase)) expFogCount++;
                            if (an.Contains("TODM", StringComparison.OrdinalIgnoreCase) || et.Contains("TODM", StringComparison.OrdinalIgnoreCase)) todmCount++;
                        }
                        summary.H2LevelInstancesCount = levelInstances.Count;
                        FLog($"  PersistentLevel Actors={pLevel.Actors.Length}: Landscapes={landscapeCount}, LevelInstances={levelInstances.Count}, Niagara={niagaraCount}, LocalFog={localFogCount}, ExpHeightFog={expFogCount}, TODM={todmCount}");
                        foreach (var li in levelInstances.Take(10))
                            FLog($"    LevelInstance: {li}");
                    }

                    if (worldObj.PersistentLevel.Load<ULevel>()?.GetOrDefault<UObject>("WorldSettings")?.GetOrDefault<UObject>("WorldPartition")?.GetOrDefault<UObject>("RuntimeHash") is { } rh)
                    {
                        FLog($"  RuntimeHash Type={rh.ExportType} Props=[{string.Join(", ", rh.Properties.Select(p => p.Name.Text))}]");
                        foreach (var sd in rh.GetOrDefault("RuntimeStreamingData", Array.Empty<FStructFallback>()))
                        {
                            var sdName = sd.GetOrDefault<FName?>("Name")?.Text ?? "?";
                            var lr = sd.GetOrDefault("LoadingRange", 0);
                            var sp = sd.GetOrDefault("SpatiallyLoadedCells", Array.Empty<FPackageIndex>()).Length;
                            var nsp = sd.GetOrDefault("NonSpatiallyLoadedCells", Array.Empty<FPackageIndex>()).Length;
                            FLog($"    RuntimeStreamingData: Name='{sdName}', LoadingRange={lr}, SpatiallyLoaded={sp}, NonSpatiallyLoaded={nsp}");
                        }
                        foreach (var sg in rh.GetOrDefault("StreamingGrids", Array.Empty<FStructFallback>()))
                        {
                            var sgName = sg.GetOrDefault<FName?>("GridName")?.Text ?? "?";
                            var cs = sg.GetOrDefault("CellSize", 0);
                            var lr = sg.GetOrDefault("LoadingRange", 0f);
                            var gls = sg.GetOrDefault("GridLevels", Array.Empty<FStructFallback>());
                            FLog($"    StreamingGrid: Name='{sgName}', CellSize={cs}, LoadingRange={lr}, GridLevels={gls.Length}");
                        }
                    }
                }

                // Provider search for MegaWall / Vista / Background / StreamingObject
                var mapPrefix = loadedMap.MapInfo.Name.Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? loadedMap.MapInfo.Name;
                var worldName = Path.GetFileNameWithoutExtension(loadedMap.MapInfo.MapPath);
                var megaFiles = provider.Files.Keys.Where(k => (k.Contains(mapPrefix, StringComparison.OrdinalIgnoreCase) || k.Contains(worldName, StringComparison.OrdinalIgnoreCase)) && k.Contains("MegaWall", StringComparison.OrdinalIgnoreCase)).ToList();
                var vistaFiles = provider.Files.Keys.Where(k => (k.Contains(mapPrefix, StringComparison.OrdinalIgnoreCase) || k.Contains(worldName, StringComparison.OrdinalIgnoreCase)) && (k.Contains("Vista", StringComparison.OrdinalIgnoreCase) || k.Contains("Background", StringComparison.OrdinalIgnoreCase))).ToList();
                var soFiles = provider.Files.Keys.Where(k => k.Contains($"{worldName}/_Generated_/StreamingObject", StringComparison.OrdinalIgnoreCase)).ToList();
                summary.H2MegaWallFilesCount = megaFiles.Count;
                summary.H2VistaFilesCount = vistaFiles.Count;
                FLog($"  ProviderMatches('{mapPrefix}'/'{worldName}'): MegaWall={megaFiles.Count}, Vista/Background={vistaFiles.Count}, StreamingObjects={soFiles.Count}");
                foreach (var f in megaFiles.Take(12)) FLog($"    MegaWallFile: {f}");
                foreach (var f in vistaFiles.Take(12)) FLog($"    VistaFile: {f}");
                foreach (var f in soFiles.Take(12))
                {
                    FLog($"    StreamingObjectFile: {f}");
                    try
                    {
                        var pkg = await provider.LoadPackageAsync(f);
                        var exps = pkg.GetExports().ToList();
                        FLog($"      Exports({exps.Count}): {string.Join(", ", exps.Take(6).Select(e => $"{e.Name}({e.ExportType})"))}");
                    }
                    catch { }
                }

                // Inspect HLOD cells AND HierarchicalLevel >= 1 grids
                var hlodCellsSample = loadedMap.Grids.SelectMany(g => g.HlodMaps).Take(5).ToList();
                var hierCellsSample = loadedMap.Grids.SelectMany(g => g.Maps).Where(m => m.HierarchicalLevel >= 1).Take(5).ToList();
                FLog($"  Grid Summary: TotalHlodMaps={loadedMap.Grids.Sum(g => g.HlodMaps.Count)}, HierarchicalLevel>=1 in Maps={loadedMap.Grids.Sum(g => g.Maps.Count(m => m.HierarchicalLevel >= 1))}");
                foreach (var hc in hlodCellsSample.Concat(hierCellsSample))
                {
                    try
                    {
                        var cellPkg = await provider.LoadPackageAsync(hc.Path);
                        var cellWorld = cellPkg?.GetExports().OfType<UWorld>().FirstOrDefault();
                        var cellLevel = cellWorld?.PersistentLevel.Load<ULevel>();
                        if (cellLevel is null) continue;
                        foreach (var aIdx in cellLevel.Actors)
                        {
                            var a = aIdx?.Load();
                            if (a is null) continue;
                            if (a.ExportType.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || a.ExportType.Contains("FastGeo", StringComparison.OrdinalIgnoreCase) || hc.HlodLevel > 0)
                            {
                                var propNames = a.Properties.Select(p => p.Name.Text).ToList();
                                var hasSrcGuid = propNames.Any(p => p.Equals("SourceCellGuid", StringComparison.OrdinalIgnoreCase));
                                var hasBounds = propNames.Any(p => p.Equals("HLODBounds", StringComparison.OrdinalIgnoreCase));
                                if (hasSrcGuid) summary.H2SourceCellGuidPresent = true;
                                if (hasBounds) summary.H2HlodBoundsPresent = true;
                                var srcGuidVal = ReadPropSummary(a, "SourceCellGuid");
                                var boundsVal = ReadPropSummary(a, "HLODBounds");
                                var minVis = a.GetOrDefault("MinVisibleDistance", -1.0);
                                var hlodLayer = a.GetOrDefault<FPackageIndex?>("HLODLayer")?.ResolvedObject?.GetPathName() ?? "-";
                                FLog($"    HLOD_ACTOR cell='{hc.Name}' (HlodLvl={hc.HlodLevel}, HierLvl={hc.HierarchicalLevel}, Grid='{hc.GridName}') Actor='{a.Name}' ({a.ExportType}):");
                                FLog($"      SourceCellGuid={hasSrcGuid} ({srcGuidVal}), HLODBounds={hasBounds} ({boundsVal}), MinVisibleDist={minVis}, HLODLayer={hlodLayer}");
                                FLog($"      Props: {string.Join(", ", propNames)}");
                                break;
                            }
                        }
                    }
                    catch { }
                }
                FLog($"VERDICT H2: SOURCE_CELL_GUID={summary.H2SourceCellGuidPresent}, HLOD_BOUNDS={summary.H2HlodBoundsPresent}, STREAMING_LEVELS={summary.H2StreamingLevelsCount}, MEGAWALL={summary.H2MegaWallFilesCount}");

                // --- SECTION 4: Hypothesis H3 (LandscapeGrassOutput & LGT_*) ---
                FLog("");
                FLog("=== SECTION 4: HYPOTHESIS H3 (LandscapeGrassOutput & LGT_*) ===");
                string? activeLandscapeMatPath = null;
                if (worldObj?.PersistentLevel.Load<ULevel>() is { } pl3)
                {
                    foreach (var aIdx in pl3.Actors)
                    {
                        var act = aIdx?.Load();
                        if (act is global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp)
                        {
                            var lm = lp.GetOrDefault<FPackageIndex?>("LandscapeMaterial")?.ResolvedObject?.GetPathName();
                            if (!string.IsNullOrEmpty(lm))
                            {
                                activeLandscapeMatPath = lm;
                                break;
                            }
                        }
                    }
                }
                if (string.IsNullOrEmpty(activeLandscapeMatPath))
                {
                    var lsKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains(mapPrefix, StringComparison.OrdinalIgnoreCase) && (k.Contains("_LS_Base", StringComparison.OrdinalIgnoreCase) || k.Contains("_LS_Master", StringComparison.OrdinalIgnoreCase)));
                    activeLandscapeMatPath = lsKey?[..^7];
                }
                FLog($"  ActiveLandscapeMaterial: {activeLandscapeMatPath ?? "null"}");
                if (!string.IsNullOrEmpty(activeLandscapeMatPath))
                {
                    var lmObj = await provider.SafeLoadPackageObjectAsync<UObject>(activeLandscapeMatPath);
                    if (lmObj is not null)
                    {
                        var lProps = lmObj.Properties.Select(p => p.Name.Text).ToList();
                        FLog($"  LandscapeMat Props({lProps.Count}): {string.Join(", ", lProps)}");
                        var pkg = await provider.LoadPackageAsync(provider.Files[provider.FixPath(activeLandscapeMatPath.Split('.')[0] + ".uasset")]);
                        var grassOut = pkg.GetExports().Where(e => e.ExportType.Contains("LandscapeGrassOutput", StringComparison.OrdinalIgnoreCase)).ToList();
                        summary.H3GrassOutputPresent = grassOut.Count > 0;
                        FLog($"  LandscapeGrassOutput exports in package: {grassOut.Count}");
                        foreach (var go in grassOut)
                        {
                            var gtArr = go.GetOrDefault<FStructFallback[]>("GrassTypes", []);
                            FLog($"    GrassOutput '{go.Name}' GrassTypes({gtArr.Length}):");
                            foreach (var gt in gtArr.Take(16))
                            {
                                var gName = gt.GetOrDefault<FName?>("Name")?.Text ?? "?";
                                var gAsset = gt.GetOrDefault<FPackageIndex?>("GrassType")?.ResolvedObject?.GetPathName() ?? "-";
                                FLog($"      Layer='{gName}' -> GrassType={gAsset}");
                            }
                        }
                    }
                }

                var lgtFiles = provider.Files.Keys
                    .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && (k.Contains("/LGT_", StringComparison.OrdinalIgnoreCase) || k.Contains("GrassType", StringComparison.OrdinalIgnoreCase))
                                && k.Contains(mapPrefix, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(k => k)
                    .ToList();
                summary.H3LgtCount = lgtFiles.Count;
                FLog($"  LGT_* assets for '{mapPrefix}': {lgtFiles.Count}");
                foreach (var lf in lgtFiles.Take(8))
                {
                    try
                    {
                        var lgt = await provider.SafeLoadPackageObjectAsync<UObject>(lf[..^7]);
                        if (lgt is null) continue;
                        var varieties = lgt.GetOrDefault<FStructFallback[]>("GrassVarieties", []);
                        FLog($"    LGT '{lgt.Name}' Varieties={varieties.Length}:");
                        foreach (var v in varieties.Take(4))
                        {
                            var gmPath = v.GetOrDefault<FPackageIndex?>("GrassMesh")?.ResolvedObject?.GetPathName() ?? "-";
                            var dens = ReadPropSummary(v, "GrassDensity");
                            var startCull = ReadPropSummary(v, "StartCullDistance");
                            var endCull = ReadPropSummary(v, "EndCullDistance");
                            var align = v.GetOrDefault("AlignToSurface", false);
                            var randRot = v.GetOrDefault("RandomRotation", true);
                            var sm = !string.IsNullOrEmpty(gmPath) && gmPath != "-" ? await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(gmPath.Split('.')[0]) : null;
                            var lodCnt = sm?.RenderData?.LODs?.Length ?? 0;
                            var mat0 = sm?.Materials?.FirstOrDefault()?.ResolvedObject?.GetPathName() ?? "-";
                            FLog($"      Variety Mesh={Path.GetFileNameWithoutExtension(gmPath)} LODs={lodCnt} Density={dens} Cull={startCull}..{endCull} Align={align} RandRot={randRot} Mat0={mat0}");
                        }
                    }
                    catch (Exception lex) { FLog($"    LGT ERR {lf}: {lex.Message}"); }
                }
                FLog($"VERDICT H3: GRASS_OUTPUT_PRESENT={summary.H3GrassOutputPresent}, LGT_COUNT={summary.H3LgtCount}");

                // --- SECTION 5: Hypothesis H4 (Show Textures = OFF Check & White Texture Inventory) ---
                FLog("");
                FLog("=== SECTION 5: HYPOTHESIS H4 (No-Textures Chroma Check & White Texture Inventory) ===");
                if (vm.Context is not null && loadedMap.MapInfo.Name.Contains("Vega", StringComparison.OrdinalIgnoreCase))
                {
                    var noTexCam = camList.FirstOrDefault(c => c.Id == "vega_scr1_notex_slurp");
                    if (noTexCam is not null)
                    {
                        foreach (var waterOn in new[] { false, true })
                        {
                            await TaskService.RunDispatcherAsync(() =>
                            {
                                vm.UseTextures = false;
                                vm.ShowWater = waterOn;
                                vm.EnableCelShading = false;
                                if (vm.TerrainShadingOptions.Length > 1)
                                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
                            });
                            vm.Context.EnqueueCommand(() =>
                            {
                                if (vm.Scene?.ActiveCamera is { } cam)
                                    ApplyCameraPose(cam, noTexCam.X, noTexCam.Y, noTexCam.Z, noTexCam.Yaw, noTexCam.Pitch);
                            });
                            await Task.Delay(380);
                            var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                            var fname = waterOn ? "forensics_vega_notex_water.jpg" : "forensics_vega_notex_nowater.jpg";
                            SaveRgbaJpg(rgba, w, h, Path.Combine(outDir, fname), 88);
                            var st = ComputeImageStatsFromRgba(rgba, w, h);
                            if (!waterOn)
                            {
                                summary.H4NoTexWaterOffTerrainMeanChroma = st.TerrainMeanChroma;
                                summary.H4NoTexWaterOffTerrainMaxChroma = st.TerrainMaxChroma;
                            }
                            FLog($"  NoTexCheck(Water={waterOn}): TerrainMeanChroma={st.TerrainMeanChroma:0.0000}, TerrainMaxChroma={st.TerrainMaxChroma:0.0000}, MeanLuma={st.MeanLuma:0.000} -> {fname}");
                        }
                        await TaskService.RunDispatcherAsync(() => { vm.UseTextures = true; vm.ShowWater = true; });
                    }
                }

                // White texture / failed texture inventory
                summary.H4FailedTextureLoads = TextureCache.FailedTextureLoads;
                var noDiffList = new Dictionary<string, (int Cnt, string SampleMesh)>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in actors)
                {
                    var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                    if (mc?.Renderer is not StaticMeshRenderer smr) continue;
                    foreach (var m in smr.Materials)
                    {
                        if (m is null || m.IsShadowProxy || m.IsWaterSurface || m.Diffuse[0] is not null) continue;
                        if (noDiffList.TryGetValue(m.SourceName, out var prev))
                            noDiffList[m.SourceName] = (prev.Cnt + 1, prev.SampleMesh);
                        else
                            noDiffList[m.SourceName] = (1, a.Name);
                    }
                }
                summary.H4NoDiffuseMaterialCount = noDiffList.Count;
                FLog($"  FailedTextureLoads={TextureCache.FailedTextureLoads} (unique reasons={TextureCache.FailedTextureReasons.Count}):");
                foreach (var kv in TextureCache.FailedTextureReasons.Take(30))
                    FLog($"    FAIL_TEX: {kv.Key} -> {kv.Value}");
                FLog($"  Materials with Diffuse[0]==null ({noDiffList.Count}):");
                foreach (var kv in noDiffList.OrderByDescending(k => k.Value.Cnt).Take(30))
                    FLog($"    NO_DIFFUSE [{kv.Value.Cnt}x] {kv.Key} | SampleMesh={kv.Value.SampleMesh}");

                var reportPath = Path.Combine(outDir, $"forensics_{loadedMap.MapInfo.Name}.txt");
                AtomicWriteText(reportPath, sb.ToString());
                existingSummaries[loadedMap.MapInfo.Name] = summary;
                AtomicWriteText(summaryPath, JsonConvert.SerializeObject(existingSummaries, Formatting.Indented));
                FLog($"Wrote {reportPath} and updated {summaryPath}");
            }

            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FORENSICS] Failed");
            Environment.Exit(1);
        }
    }

    private static async Task InspectMaterialChainForForensicsAsync(string matPath, HashSet<string> discoveredMasterPaths, Action<string> log)
    {
        try
        {
            var provider = UEParse.Provider!;
            var cleanPath = matPath.Split('.')[0];
            var obj = await provider.SafeLoadPackageObjectAsync<UUnrealMaterial>(cleanPath);
            if (obj is null) return;

            var depth = 0;
            UUnrealMaterial? cur = obj;
            while (cur is UMaterialInstanceConstant mic && depth++ < 8)
            {
                var texParams = mic.TextureParameterValues
                    .Select(tp =>
                    {
                        var tn = tp.ParameterValue?.Load<UTexture2D>();
                        return $"{tp.ParameterInfo?.Name.Text}={(tn is not null ? $"{tn.Name}({tn.PlatformData?.SizeX}x{tn.PlatformData?.SizeY},SRGB={tn.SRGB},{tn.CompressionSettings},{tn.Format})" : "null")}";
                    })
                    .ToList();
                var vecParams = mic.VectorParameterValues.Select(vp => $"{vp.ParameterInfo?.Name.Text}=({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})").ToList();
                var sclParams = mic.ScalarParameterValues.Select(sp => $"{sp.ParameterInfo?.Name.Text}={sp.ParameterValue:0.000}").ToList();
                if (texParams.Count > 0 || vecParams.Count > 0 || sclParams.Count > 0)
                {
                    log($"      MIC '{mic.Name}': Tex=[{string.Join("; ", texParams.Take(8))}]");
                    if (vecParams.Count > 0) log($"        Vec=[{string.Join("; ", vecParams.Take(6))}]");
                    if (sclParams.Count > 0) log($"        Scl=[{string.Join("; ", sclParams.Take(8))}]");
                }
                cur = mic.Parent?.Load<UUnrealMaterial>();
            }
            if (cur is UMaterial rootMat)
                discoveredMasterPaths.Add(rootMat.GetPathName().Split('.')[0]);
        }
        catch { }
    }

    private static string ReadEnumText(UObject obj, string propName)
    {
        var p = obj.Properties.FirstOrDefault(x => x.Name.Text.Equals(propName, StringComparison.OrdinalIgnoreCase));
        return p?.Tag?.GenericValue?.ToString() ?? "default";
    }

    private static string ReadPropSummary(UObject obj, string propName)
    {
        var p = obj.Properties.FirstOrDefault(x => x.Name.Text.Equals(propName, StringComparison.OrdinalIgnoreCase));
        return p?.Tag?.GenericValue?.ToString() ?? "-";
    }

    private static string ReadPropSummary(FStructFallback fb, string propName)
    {
        var p = fb.Properties.FirstOrDefault(x => x.Name.Text.Equals(propName, StringComparison.OrdinalIgnoreCase));
        return p?.Tag?.GenericValue?.ToString() ?? "-";
    }

    private static async Task RunUserBugsForensicsAsync(string? mapFilter, string outDir)
    {
        var sb = new StringBuilder();
        void FLog(string msg)
        {
            sb.AppendLine(msg);
            Log.Information("[USER_BUGS_FORENSICS] {Msg}", msg);
        }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(200);

            var targetName = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(targetName, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null)
            {
                FLog($"Map '{targetName}' not found.");
                Environment.Exit(1);
                return;
            }

            var probeCams = new List<TestCameraSpec>
            {
                new() { Id = "1_banana_trunk", Map = targetMap.MapInfo.Name, X = -146.5, Y = 25.3, Z = -460.0 },
                new() { Id = "2_coastal_rocks_palm", Map = targetMap.MapInfo.Name, X = -734.6, Y = 8.2, Z = -340.6 },
                new() { Id = "2b_coastal_ruins", Map = targetMap.MapInfo.Name, X = -740.1, Y = 28.0, Z = -333.5 },
                new() { Id = "3_bridge_cliff_tree", Map = targetMap.MapInfo.Name, X = -730.1, Y = 36.8, Z = 425.5 },
                new() { Id = "4_road_spots", Map = targetMap.MapInfo.Name, X = -733.6, Y = 20.6, Z = 368.5 },
                new() { Id = "4b_lamp_post", Map = targetMap.MapInfo.Name, X = -733.6, Y = 28.9, Z = 262.5 },
                new() { Id = "5_bus_stop", Map = targetMap.MapInfo.Name, X = -767.6, Y = 24.7, Z = 172.9 },
                new() { Id = "6_temple_ruins", Map = targetMap.MapInfo.Name, X = -770.4, Y = 33.8, Z = 175.2 },
                new() { Id = "7_lamp_light_cone", Map = targetMap.MapInfo.Name, X = -348.2, Y = 46.6, Z = 179.3 },
                new() { Id = "8_megawall_waterfall", Map = targetMap.MapInfo.Name, X = 318.6, Y = 276.2, Z = 563.4 },
                new() { Id = "9_vista_mountain_a", Map = targetMap.MapInfo.Name, X = 1034.1, Y = 333.1, Z = -361.9 },
                new() { Id = "9b_vista_mountain_b", Map = targetMap.MapInfo.Name, X = 727.5, Y = 331.4, Z = 644.1 },
                new() { Id = "10_snow_biome_pines", Map = targetMap.MapInfo.Name, X = 206.4, Y = 152.3, Z = -571.4 },
                new() { Id = "11_slurp_road_cutoff", Map = targetMap.MapInfo.Name, X = 515.4, Y = 128.0, Z = -724.0 },
                new() { Id = "12_liquid_helmet", Map = targetMap.MapInfo.Name, X = -560.6, Y = 16.6, Z = 30.2 }
            };

            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(targetMap, probeCams, FLog, maxCells: 24, includeHlodCompleteness: true);
            FLog($"Loaded {loadedMap.MapInfo.Name} in {loadMs}ms | PeakRAM={peakRamMb}MB | Meshes={vm.MeshCount}");

            var allActors = CollectAllSceneActors(vm.PreviewRoot);
            var discoveredMasters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            async Task DumpNearbyAsync(string label, Vector3 pos, float radiusM, int maxActors, Func<Actor, MeshComponent, StaticMeshRenderer, bool>? filter = null)
            {
                FLog($"\n=== {label} @ ({pos.X:0.1}, {pos.Y:0.1}, {pos.Z:0.1}) R={radiusM:0}m ===");
                var hits = new List<(float Dist, Actor A, MeshComponent Mc, StaticMeshRenderer Smr, Vector3 APos)>();
                foreach (var a in allActors)
                {
                    foreach (var mc in a.Components.OfType<MeshComponent>())
                    {
                        if (mc.Renderer is not StaticMeshRenderer smr || smr.IsLandscape) continue;
                        var ap = mc.WorldMatrix.Row3.Xyz;
                        var d = (ap - pos).Length;
                        if (d <= radiusM && (filter is null || filter(a, mc, smr)))
                            hits.Add((d, a, mc, smr, ap));
                    }
                }
                FLog($"Matched {hits.Count} components (showing up to {maxActors}):");
                foreach (var h in hits.OrderBy(x => x.Dist).Take(maxActors))
                {
                    var smr = h.Smr;
                    var mc = h.Mc;
                    FLog($"  ACTOR '{h.A.Name}' dist={h.Dist:0.1}m pos=({h.APos.X:0.1},{h.APos.Y:0.1},{h.APos.Z:0.1}) Hlod={mc.HlodLevel} ImpOnly={mc.IsImpostorOnly} Grid=({mc.HlodGridX},{mc.HlodGridZ},{mc.HlodGridSizeMeters:0}) CellId={mc.HlodCellId} NeverCull={mc.NeverDistanceCull} CPD={smr.DeferredCustomPrimitiveColor} InstCPD={smr.DeferredCustomPrimitiveColorIsInstance}");
                    var maxMats = Math.Max(smr.Materials.Length, smr.DebugMaterialPaths?.Length ?? 0);
                    for (var mi = 0; mi < maxMats; mi++)
                    {
                        var mp = (smr.DebugMaterialPaths is not null && mi < smr.DebugMaterialPaths.Length) ? smr.DebugMaterialPaths[mi] : null;
                        var rm = mi < smr.Materials.Length ? smr.Materials[mi] : null;
                        FLog($"    Slot[{mi}]: Path='{mp ?? "-"}' | Src='{rm?.SourceName}' DiffTex='{rm?.DiffuseTexName}' Diff0={rm?.Diffuse[0]?.Width}x{rm?.Diffuse[0]?.Height} Diff1={rm?.Diffuse[1]?.Width}x{rm?.Diffuse[1]?.Height} OpMask={rm?.OpacityMask?.Width}x{rm?.OpacityMask?.Height} SpecTex='{rm?.SpecularTexName}' Spec0={rm?.SpecularMasks[0]?.Width}x{rm?.SpecularMasks[0]?.Height} SpecLayout={rm?.SpecularMaskLayout} Mask={rm?.IsMasked} Trans={rm?.IsTranslucent} Add={rm?.IsAdditive} Vol={rm?.IsVolumetricOverlay} Road={rm?.IsSplineRoad} Moss={rm?.IsMossyCover} TerrRock={rm?.IsTerrainRock} PropRock={rm?.IsPropRock} Rvt={ (rm?.IsWaterSurface == true ? 3 : rm?.IsMossyCover == true ? 5 : rm?.IsBiomeGrass == true ? 2 : rm?.IsTerrainRock == true ? 1 : rm?.IsPropRock == true ? 4 : 0) } UseLayers={rm?.UseLayers}/{rm?.MaxLayer} SfxL2={rm?.SfxLayer2MaskChannel} SfxEm={rm?.SfxEmissiveChannel} Tint=({rm?.BaseColorTint.X:0.00},{rm?.BaseColorTint.Y:0.00},{rm?.BaseColorTint.Z:0.00}) Imp={rm?.IsImpostor} Proxy={rm?.IsShadowProxy}");
                        if (mi == 0 && smr.DebugTextureDataPaths is { Count: > 0 } tdDbg)
                        {
                            foreach (var (tdPath, tdIdx) in tdDbg)
                            {
                                var tdObj = await UEParse.Provider!.SafeLoadPackageObjectAsync<global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData>(tdPath.Split('.')[0]);
                                var tdDiff = tdObj?.Diffuse.Load<UTexture2D>()?.Name ?? "null";
                                var tdNorm = tdObj?.Normal.Load<UTexture2D>()?.Name ?? "null";
                                var tdSpec = tdObj?.Specular.Load<UTexture2D>()?.Name ?? "null";
                                var tdOv = tdObj?.OverrideMaterial.IsNull == false ? tdObj.OverrideMaterial.Load<UUnrealMaterial>()?.Name ?? "unresolved" : "null";
                                var tdTint = tdObj?.TintColor;
                                FLog($"      TD[{tdIdx}]: '{tdPath}' | Diff={tdDiff} | Norm={tdNorm} | Spec={tdSpec} | Tint=({tdTint?.R},{tdTint?.G},{tdTint?.B},{tdTint?.A}) | OvMat={tdOv}");
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(mp) && !mp.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase))
                            await InspectMaterialChainForForensicsAsync(mp, discoveredMasters, FLog);
                    }
                }
            }

            await DumpNearbyAsync("1_BANANA_TRUNK", new Vector3(-146.5f, 25.3f, -460.0f), 40f, 12,
                (a, mc, smr) => a.Name.Contains("Banana", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Palm", StringComparison.OrdinalIgnoreCase));

            await DumpNearbyAsync("2_COASTAL_ROCKS_PALM_FLOOR", new Vector3(-734.6f, 8.2f, -340.6f), 55f, 20,
                (a, mc, smr) => a.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Palm", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Ruin", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Road", StringComparison.OrdinalIgnoreCase));

            await DumpNearbyAsync("3_BRIDGE_CLIFF_TREE", new Vector3(-730.1f, 36.8f, 425.5f), 65f, 18,
                (a, mc, smr) => a.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Bridge", StringComparison.OrdinalIgnoreCase));

            await DumpNearbyAsync("4_ROAD_AND_LAMP", new Vector3(-733.6f, 20.6f, 368.5f), 55f, 16,
                (a, mc, smr) => a.Name.Contains("Road", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Path", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Spline", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Lamp", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Light", StringComparison.OrdinalIgnoreCase) || (smr.PrimaryMaterial?.IsSplineRoad ?? false));

            await DumpNearbyAsync("4b_LAMP_POST", new Vector3(-733.6f, 28.9f, 262.5f), 45f, 16,
                (a, mc, smr) => a.Name.Contains("Lamp", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Light", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Road", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Spline", StringComparison.OrdinalIgnoreCase));

            await DumpNearbyAsync("5_BUS_STOP", new Vector3(-767.6f, 24.7f, 172.9f), 25f, 12, null);

            await DumpNearbyAsync("6_TEMPLE_RUINS", new Vector3(-770.4f, 33.8f, 175.2f), 35f, 16,
                (a, mc, smr) => a.Name.Contains("Temple", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Stair", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Arch", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Column", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Ruin", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase));

            await DumpNearbyAsync("7_LAMP_LIGHT_CONES", new Vector3(-348.2f, 46.6f, 179.3f), 80f, 18,
                (a, mc, smr) => a.Name.Contains("Light", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Lamp", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Cone", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Road", StringComparison.OrdinalIgnoreCase) || (smr.PrimaryMaterial?.IsTranslucent ?? false));

            await DumpNearbyAsync("8_MEGAWALL_WATERFALL_FOG", new Vector3(318.6f, 276.2f, 563.4f), 650f, 25,
                (a, mc, smr) => a.Name.Contains("MegaWall", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Waterfall", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Fog", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Cloud", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Mist", StringComparison.OrdinalIgnoreCase) || (smr.BoundingBox.GetSize().Size() * 0.01f > 40f));

            await DumpNearbyAsync("9_VISTA_MOUNTAINS", new Vector3(900f, 330f, 140f), 1400f, 15,
                (a, mc, smr) => a.Name.Contains("Vista", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Mountain", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Peak", StringComparison.OrdinalIgnoreCase) || (smr.BoundingBox.GetSize().Size() * 0.01f > 100f));

            await DumpNearbyAsync("10_SNOW_BIOME_PINES", new Vector3(206.4f, 152.3f, -571.4f), 90f, 16,
                (a, mc, smr) => a.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Pine", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase));

            await DumpNearbyAsync("11_SLURP_ROAD_CUTOFF", new Vector3(515.4f, 128.0f, -724.0f), 120f, 20,
                (a, mc, smr) => a.Name.Contains("Road", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Spline", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Asphalt", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Light", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Lamp", StringComparison.OrdinalIgnoreCase) || (smr.PrimaryMaterial?.IsSplineRoad ?? false) || mc.IsImpostorOnly);

            await DumpNearbyAsync("12_LIQUID_HELMET_BUILDINGS", new Vector3(-560.6f, 16.6f, 30.2f), 85f, 22,
                (a, mc, smr) => mc.HlodLevel == 0 && (a.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Roof", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Deck", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Stage", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Barn", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Pepper", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Chili", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Liquid", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Farm", StringComparison.OrdinalIgnoreCase) || (smr.DebugTextureDataPaths?.Count > 0)));

            await DumpNearbyAsync("13_BANANA_TREE_C_AND_BLACKPINE", new Vector3(0f, 0f, 0f), 9000f, 12,
                (a, mc, smr) => mc.HlodLevel == 0 && (a.Name.Contains("Banana_Tree_C", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("BlackPine_Classic", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Vega_Rock_Classic_Large", StringComparison.OrdinalIgnoreCase)));

            // 10. Check overlapping non-impostor trees vs IsImpostorOnly trees in unloaded cells
            FLog("\n=== 10_OVERLAPPING_UNLOADED_TREES ===");
            var nonImpTrees = new List<(Vector3 Pos, Actor A, MeshComponent Mc, StaticMeshRenderer Smr)>();
            var impTrees = new List<(Vector3 Pos, Actor A, MeshComponent Mc, StaticMeshRenderer Smr)>();
            foreach (var a in allActors)
            {
                foreach (var mc in a.Components.OfType<MeshComponent>())
                {
                    if (mc.Renderer is not StaticMeshRenderer smr || smr.IsLandscape) continue;
                    if (mc.IsImpostorOnly)
                        impTrees.Add((mc.WorldMatrix.Row3.Xyz, a, mc, smr));
                    else if (a.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Pine", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Alder", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Oak", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Fig", StringComparison.OrdinalIgnoreCase) || (smr.PrimaryMaterial?.IsMasked == true && smr.SharedGeometry?.ImpostorLodGeometry is not null))
                        nonImpTrees.Add((mc.WorldMatrix.Row3.Xyz, a, mc, smr));
                }
            }
            var gridNonImp = new Dictionary<(int, int), List<int>>();
            for (var i = 0; i < nonImpTrees.Count; i++)
            {
                var p = nonImpTrees[i].Pos;
                var k = ((int)MathF.Floor(p.X / 8f), (int)MathF.Floor(p.Z / 8f));
                if (!gridNonImp.TryGetValue(k, out var lst)) { lst = []; gridNonImp[k] = lst; }
                lst.Add(i);
            }
            var overlapPrinted = 0;
            var overlapTotal = 0;
            foreach (var imp in impTrees)
            {
                var kx = (int)MathF.Floor(imp.Pos.X / 8f);
                var kz = (int)MathF.Floor(imp.Pos.Z / 8f);
                for (var ox = -1; ox <= 1; ox++)
                for (var oz = -1; oz <= 1; oz++)
                {
                    if (!gridNonImp.TryGetValue((kx + ox, kz + oz), out var lst)) continue;
                    foreach (var idx in lst)
                    {
                        var ni = nonImpTrees[idx];
                        var dx = imp.Pos.X - ni.Pos.X;
                        var dz = imp.Pos.Z - ni.Pos.Z;
                        var d2 = dx * dx + dz * dz;
                        if (d2 < 36f)
                        {
                            overlapTotal++;
                            if (overlapPrinted < 20)
                            {
                                overlapPrinted++;
                                FLog($"  OVERLAP distXZ={MathF.Sqrt(d2):0.1}m: NON_IMP='{ni.A.Name}' (Hlod={ni.Mc.HlodLevel}, Src='{ni.Smr.PrimaryMaterial?.SourceName}', Tint=({ni.Smr.PrimaryMaterial?.BaseColorTint.X:0.00},{ni.Smr.PrimaryMaterial?.BaseColorTint.Y:0.00},{ni.Smr.PrimaryMaterial?.BaseColorTint.Z:0.00}), CPD={ni.Smr.DeferredCustomPrimitiveColor}) <-> IMP='{imp.A.Name}' (Hlod={imp.Mc.HlodLevel}, Src='{imp.Smr.PrimaryMaterial?.SourceName}', Tint=({imp.Smr.PrimaryMaterial?.BaseColorTint.X:0.00},{imp.Smr.PrimaryMaterial?.BaseColorTint.Y:0.00},{imp.Smr.PrimaryMaterial?.BaseColorTint.Z:0.00}), CPD={imp.Smr.DeferredCustomPrimitiveColor})");
                            }
                            break;
                        }
                    }
                }
            }
            FLog($"Total NonImpTrees={nonImpTrees.Count}, ImpOnlyTrees={impTrees.Count}, Overlaps(<6m XZ)={overlapTotal}");

            var reportPath = Path.Combine(outDir, "user_bugs_forensics_Vega.txt");
            AtomicWriteText(reportPath, sb.ToString());
            FLog($"Wrote {reportPath}");
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[USER_BUGS_FORENSICS] Failed");
            AtomicWriteText(Path.Combine(outDir, "user_bugs_forensics_Vega_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunAssetsForensicsAsync(string? mapFilter, string outDir)
    {
        var sb = new StringBuilder();
        void ALog(string msg) { sb.AppendLine(msg); Log.Information("[ASSET_FORENSICS] {Msg}", msg); }
        try
        {
            var provider = UEParse.Provider!;
            var isDelilah = mapFilter?.Contains("Delilah", StringComparison.OrdinalIgnoreCase) == true;
            await MapVM.Initialize();
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(100);

            if (isDelilah)
            {
                ALog("=== DELILAH_TERRAIN PARITY FORENSICS ===");
                var delilahMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase));
                if (delilahMap is not null)
                {
                    await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = delilahMap);
                    for (var i = 0; i < 160 && (MapVM.IsLoading || !delilahMap.DataLoaded); i++)
                        await Task.Delay(100);
                }

                // 1. Delilah tree materials (Balsa, Katsura, Sakura, Wisteria, Cherry, Pine, OpaqueCanopy, Bonsai)
                ALog("\n--- 1. DELILAH TREE MATERIALS ---");
                var treeMatKeys = provider.Files.Keys
                    .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && (k.Contains("Balsa", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Katsura", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Bonsai", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("OpaqueCanopy", StringComparison.OrdinalIgnoreCase))
                                && (k.Contains("/MI_", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("/M_", StringComparison.OrdinalIgnoreCase)))
                    .Take(28)
                    .ToList();
                var dummySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var tk in treeMatKeys)
                    await InspectMaterialChainForForensicsAsync(tk[..^7], dummySet, ALog);

                // 2. Scan Delilah cells for Turtle Head actors & Small/Glitch trees & Impostors
                ALog("\n--- 2. DELILAH TURTLE HEAD & SMALL/CORE TREE SCAN ---");
                if (delilahMap is not null)
                {
                    var turtleHits = new List<string>();
                    var smallTreeHits = new List<string>();
                    var cells = new List<(string Grid, string Path, bool IsHlod)>();
                    if (!string.IsNullOrEmpty(delilahMap.MapInfo.MapPath))
                        cells.Add(("Persistent", delilahMap.MapInfo.MapPath, false));
                    foreach (var g in delilahMap.Grids)
                    {
                        foreach (var m in g.Maps.Take(2)) cells.Add((m.Name ?? "Main", m.Path, false));
                        foreach (var h in g.HlodMaps) cells.Add((h.Name ?? "HLOD", h.Path, true));
                    }
                    foreach (var (grid, cellPath, isHlod) in cells.Take(220))
                    {
                        var pkg = await provider.LoadPackageAsync(cellPath);
                        if (pkg is null) continue;
                        foreach (var expLazy in pkg.ExportsLazy)
                        {
                            var actor = expLazy.Value;
                            if (actor is null) continue;
                            var an = actor.Name;
                            if (an.Contains("Turtle", StringComparison.OrdinalIgnoreCase))
                            {
                                var smc = actor.GetOrDefault<UObject?>("StaticMeshComponent") ?? actor.GetOrDefault<UObject?>("SkeletalMeshComponent") ?? actor.GetOrDefault<UObject?>("RootComponent");
                                var loc = smc?.GetOrDefault("RelativeLocation", FVector.ZeroVector) ?? FVector.ZeroVector;
                                var smObj = smc?.GetOrDefault<UObject?>("StaticMesh") ?? smc?.GetOrDefault<UObject?>("SkeletalMesh") ?? smc?.GetOrDefault<UObject?>("SkinnedAsset");
                                var bHid = actor.GetOrDefault("bHidden", false) || (smc?.GetOrDefault("bHiddenInGame", false) ?? false);
                                turtleHits.Add($"  [{grid}|H={isHlod}] {an} ({actor.ExportType}) Mesh={smObj?.Name} pos=({loc.X*0.01f:0.1},{loc.Z*0.01f:0.1},{loc.Y*0.01f:0.1}) hidden={bHid} cell={Path.GetFileName(cellPath)}");
                            }
                            if (!isHlod && smallTreeHits.Count < 16 && (an.Contains("Cherry", StringComparison.OrdinalIgnoreCase) || an.Contains("Sakura", StringComparison.OrdinalIgnoreCase) || an.Contains("Katsura", StringComparison.OrdinalIgnoreCase) || an.Contains("Balsa", StringComparison.OrdinalIgnoreCase)))
                            {
                                var smc = actor.GetOrDefault<UObject?>("StaticMeshComponent") ?? actor.GetOrDefault<UObject?>("RootComponent");
                                var smObj = smc?.GetOrDefault<UObject?>("StaticMesh") as global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh;
                                if (smObj?.Materials is not null)
                                {
                                    var mats = string.Join(" | ", smObj.Materials.Select((m, idx) => $"[{idx}]={m?.ResolvedObject?.Name.Text}"));
                                    smallTreeHits.Add($"  {an} SM={smObj.Name} Mats: {mats}");
                                }
                            }
                        }
                    }
                    ALog($"  TURTLE HITS ({turtleHits.Count}):");
                    foreach (var l in turtleHits.Take(30)) ALog(l);
                    ALog($"  DELILAH TREE MESH SLOTS ({smallTreeHits.Count}):");
                    foreach (var l in smallTreeHits.Distinct()) ALog(l);
                }

                // 3. Delilah Landscape Gravel/Road color
                ALog("\n--- 3. DELILAH LANDSCAPE GRAVEL / SCREE COLORS ---");
                var delilahLsKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_Delilah_LS_Base.uasset", StringComparison.OrdinalIgnoreCase) || k.EndsWith("M_Delilah_LS_Base.uasset", StringComparison.OrdinalIgnoreCase));
                if (delilahLsKey is not null)
                    await InspectMaterialChainForForensicsAsync(delilahLsKey[..^7], new HashSet<string>(StringComparer.OrdinalIgnoreCase), ALog);

                AtomicWriteText(Path.Combine(outDir, "delilah_parity_forensics.txt"), sb.ToString());
                Environment.Exit(0);
                return;
            }

            // 1. Octahedral Impostor BaseColor Atlas Pixel Forensics + M_ImposterBump01_SimpleGrid
            ALog("=== 1. OCTAHEDRAL IMPOSTOR BASECOLOR ATLAS PIXEL FORENSICS ===");
            var impAtlasKeys = new[]
            {
                "T_SM_Hera_LargeOak_Tree_A_A_Impostor_BaseColor.uasset",
                "T_SM_Hera_MediumAlder_Tree_A_A_Impostor_BaseColor.uasset",
                "T_SM_Hera_Umbrella_Tree_A_A_Impostor_BaseColor.uasset",
                "T_SM_Pine1_Impostor_BaseColor.uasset",
                "T_SM_Hera_BlackPine_B_Impostor_BaseColor.uasset",
                "T_SM_Hera_Pine_Small_A_A_Impostor_BaseColor.uasset"
            };
            foreach (var keySuffix in impAtlasKeys)
            {
                var fullKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(keySuffix, StringComparison.OrdinalIgnoreCase));
                if (fullKey is null) continue;
                var tex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(fullKey[..^7]);
                if (tex is null) continue;
                var dec = tex.Decode();
                using var bmp = dec?.ToSkBitmap();
                if (bmp is null) continue;
                var canopyR = new List<float>();
                var canopyG = new List<float>();
                var canopyB = new List<float>();
                var canopyL = new List<float>();
                var canopyC = new List<float>();
                int opaque = 0, trunk = 0, canopy = 0;
                int step = Math.Max(1, bmp.Width / 256);
                for (var y = 0; y < bmp.Height; y += step)
                for (var x = 0; x < bmp.Width; x += step)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.Alpha <= 128) continue;
                    opaque++;
                    float r = px.Red / 255f, g = px.Green / 255f, b = px.Blue / 255f;
                    var maxC = MathF.Max(r, MathF.Max(g, b));
                    var minC = MathF.Min(r, MathF.Min(g, b));
                    if (r > g * 1.12f && r > b * 1.35f && maxC < 0.55f)
                    {
                        trunk++;
                        continue;
                    }
                    canopy++;
                    canopyR.Add(r); canopyG.Add(g); canopyB.Add(b);
                    canopyL.Add(0.299f * r + 0.587f * g + 0.114f * b);
                    canopyC.Add(maxC - minC);
                }
                static float Pct(List<float> list, float q)
                {
                    if (list.Count == 0) return 0f;
                    list.Sort();
                    return list[Math.Clamp((int)(q * (list.Count - 1)), 0, list.Count - 1)];
                }
                ALog($"  ATLAS {tex.Name}: {bmp.Width}x{bmp.Height} SRGB={tex.SRGB} Comp={tex.CompressionSettings} Fmt={tex.Format} | Opaque={opaque} Trunk={trunk} Canopy={canopy}");
                ALog($"    Canopy P10/P50/P90: R=({Pct(canopyR,0.1f):0.00},{Pct(canopyR,0.5f):0.00},{Pct(canopyR,0.9f):0.00}) G=({Pct(canopyG,0.1f):0.00},{Pct(canopyG,0.5f):0.00},{Pct(canopyG,0.9f):0.00}) B=({Pct(canopyB,0.1f):0.00},{Pct(canopyB,0.5f):0.00},{Pct(canopyB,0.9f):0.00}) Luma=({Pct(canopyL,0.1f):0.00},{Pct(canopyL,0.5f):0.00},{Pct(canopyL,0.9f):0.00}) Chroma=({Pct(canopyC,0.1f):0.00},{Pct(canopyC,0.5f):0.00},{Pct(canopyC,0.9f):0.00})");
            }
            var oakLeafKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("T_Hera_Oak_Tree_Leaf_FB_A_basecolor_grey.uasset", StringComparison.OrdinalIgnoreCase));
            if (oakLeafKey is not null)
            {
                var tex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(oakLeafKey[..^7]);
                if (tex is not null)
                {
                    var dec = tex.Decode();
                    using var bmp = dec?.ToSkBitmap();
                    if (bmp is not null)
                    {
                        var lums = new List<float>();
                        var chs = new List<float>();
                        int step = Math.Max(1, bmp.Width / 256);
                        for (var y = 0; y < bmp.Height; y += step)
                        for (var x = 0; x < bmp.Width; x += step)
                        {
                            var px = bmp.GetPixel(x, y);
                            float r = px.Red / 255f, g = px.Green / 255f, b = px.Blue / 255f;
                            var maxC = MathF.Max(r, MathF.Max(g, b));
                            if (maxC < 0.05f) continue;
                            lums.Add(0.299f * r + 0.587f * g + 0.114f * b);
                            chs.Add(maxC - MathF.Min(r, MathF.Min(g, b)));
                        }
                        lums.Sort(); chs.Sort();
                        ALog($"  LEAF_LOD0 {tex.Name}: SRGB={tex.SRGB} Luma(P10/P50/P90)=({lums[(int)(lums.Count*0.1)]:0.00},{lums[(int)(lums.Count*0.5)]:0.00},{lums[(int)(lums.Count*0.9)]:0.00}) ChromaP90={chs[(int)(chs.Count*0.9)]:0.00}");
                    }
                }
            }

            // 2. Terrain Biome Functions & T_Vega_BiomeMask Quadrant Analysis
            ALog("\n=== 2. TERRAIN BIOME FUNCTIONS & T_Vega_BiomeMask ===");
            var bmKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("T_Vega_BiomeMask.uasset", StringComparison.OrdinalIgnoreCase));
            if (bmKey is not null)
            {
                var bmTex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(bmKey[..^7]);
                if (bmTex is not null)
                {
                    var dec = bmTex.Decode();
                    using var bmp = dec?.ToSkBitmap();
                    if (bmp is not null)
                    {
                        int hw = bmp.Width / 2, hh = bmp.Height / 2;
                        var quads = new[] { ("QuadA_TL", 0, 0), ("QuadB_TR", hw, 0), ("QuadC_BL", 0, hh), ("QuadD_BR", hw, hh) };
                        foreach (var (qName, ox, oy) in quads)
                        {
                            int tot = 0, rN = 0, gN = 0, bN = 0, aN = 0;
                            for (var y = 0; y < hh; y += 2)
                            for (var x = 0; x < hw; x += 2)
                            {
                                var c = bmp.GetPixel(ox + x, oy + y);
                                tot++;
                                if (c.Red > 15) rN++;
                                if (c.Green > 15) gN++;
                                if (c.Blue > 15) bN++;
                                if (c.Alpha > 15) aN++;
                            }
                            ALog($"  {qName}: R={100.0*rN/tot:0.1}% G={100.0*gN/tot:0.1}% B={100.0*bN/tot:0.1}% A={100.0*aN/tot:0.1}%");
                        }
                    }
                }
            }
            foreach (var mfName in new[] { "MF_Vega_Grass_BiomeColor.uasset", "MF_Vega_ForestFloor.uasset", "MF_Vega_BiomeMasks.uasset" })
            {
                var mfKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(mfName, StringComparison.OrdinalIgnoreCase));
                if (mfKey is null) continue;
                var pkg = await provider.LoadPackageAsync(mfKey[..^7]);
                if (pkg is null) continue;
                var vecs = new List<string>();
                foreach (var expLazy in pkg.ExportsLazy)
                {
                    var exp = expLazy.Value;
                    if (exp is null) continue;
                    var pNameProp = exp.GetOrDefault<FName>("ParameterName");
                    var defVal = exp.GetOrDefault<FLinearColor>("DefaultValue");
                    if (!pNameProp.IsNone && exp.ExportType.Contains("VectorParameter", StringComparison.OrdinalIgnoreCase))
                        vecs.Add($"{pNameProp.Text}=({defVal.R:0.00},{defVal.G:0.00},{defVal.B:0.00},{defVal.A:0.00})");
                }
                ALog($"  MF {mfName}: Vectors({vecs.Count}) = " + string.Join("; ", vecs.Take(24)));
            }

            // 3. Scan Vega_Terrain Grids & Cells for Biome Trees, MegaWall, Clouds, Floating Cubes
            ALog("\n=== 3. VEGA_TERRAIN CELL SCAN (TREES / MEGAWALL / CLOUDS / CUBES) ===");
            var vegaMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains("Vega_Terrain", StringComparison.OrdinalIgnoreCase));
            if (vegaMap is not null)
            {
                await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = vegaMap);
                for (var i = 0; i < 160 && (MapVM.IsLoading || !vegaMap.DataLoaded); i++)
                    await Task.Delay(100);
                ALog($"  Grids={vegaMap.Grids.Count}");
                var gridSummary = new Dictionary<string, (int Maps, int Hlods)>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in vegaMap.Grids)
                {
                    foreach (var m in g.Maps)
                    {
                        var gName = m.Name ?? "MainGrid";
                        gridSummary.TryGetValue(gName, out var cur);
                        gridSummary[gName] = (cur.Maps + 1, cur.Hlods);
                    }
                    foreach (var h in g.HlodMaps)
                    {
                        var gName = h.Name ?? "HLOD";
                        gridSummary.TryGetValue(gName, out var cur);
                        gridSummary[gName] = (cur.Maps, cur.Hlods + 1);
                    }
                }
                foreach (var kv in gridSummary) ALog($"    Grid '{kv.Key}': Maps={kv.Value.Maps}, Hlods={kv.Value.Hlods}");

                var treeDumps = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["SLURP"] = [],
                    ["GOLDEN"] = [],
                    ["RED_AUTUMN"] = [],
                    ["SNOW_PINE"] = []
                };
                var megaWallHits = new List<string>();
                var cloudHits = new List<string>();
                var behindWallCubes = new List<string>();

                var cellsToScan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var cellList = new List<(string GridName, string Path, bool IsHlod, float GxM, float GzM)>();
                if (!string.IsNullOrEmpty(vegaMap.MapInfo.MapPath))
                    cellList.Add(("Persistent", vegaMap.MapInfo.MapPath, false, 0f, 0f));

                foreach (var g in vegaMap.Grids)
                {
                    var gxM = g.OriginalPosition.X * 0.01f;
                    var gzM = g.OriginalPosition.Y * 0.01f;
                    var inSlurp = gxM is >= -250 and <= 450 && gzM is >= -950 and <= -350;
                    var inGold = gxM is >= -50 and <= 350 && gzM is >= -250 and <= 150;
                    var inRed = gxM is >= 100 and <= 650 && gzM is >= 200 and <= 750;
                    var inSnow = gxM is >= -350 and <= 350 && gzM is >= -1150 and <= -650;
                    var inEast = gxM >= 250;
                    if (!inSlurp && !inGold && !inRed && !inSnow && !inEast) continue;
                    foreach (var m in g.Maps.Take(2))
                        if (cellsToScan.Add(m.Path)) cellList.Add((m.Name ?? "MainGrid", m.Path, false, gxM, gzM));
                    foreach (var h in g.HlodMaps)
                        if (cellsToScan.Add(h.Path)) cellList.Add((h.Name ?? "HLOD", h.Path, true, gxM, gzM));
                }

                ALog($"  Scanning {cellList.Count} targeted cells...");
                foreach (var (gridName, cellPath, isHlod, gxM, gzM) in cellList)
                {
                    var pkg = await provider.LoadPackageAsync(cellPath);
                    if (pkg is null) continue;
                    foreach (var expLazy in pkg.ExportsLazy)
                    {
                        var actor = expLazy.Value;
                        if (actor is null) continue;
                        var aName = actor.Name;
                        var aType = actor.ExportType;

                        if (aName.Contains("MegaWall", StringComparison.OrdinalIgnoreCase)
                            || (isHlod && gridName.Contains("L1", StringComparison.OrdinalIgnoreCase) && gxM > 300)
                            || (aName.Contains("Asteria_HLOD", StringComparison.OrdinalIgnoreCase) && gxM > 350))
                        {
                            if (megaWallHits.Count < 45)
                                megaWallHits.Add($"  [{gridName}|H={isHlod}] {aName} ({aType}) gridPos=({gxM:0},{gzM:0}) cell={Path.GetFileName(cellPath)}");
                        }

                        if (aName.Contains("Cloud", StringComparison.OrdinalIgnoreCase)
                            || aName.Contains("Mist", StringComparison.OrdinalIgnoreCase)
                            || aName.Contains("DropSmoke", StringComparison.OrdinalIgnoreCase))
                        {
                            if (cloudHits.Count < 25)
                            {
                                var comp = actor.GetOrDefault<UObject?>("StaticMeshComponent") ?? actor.GetOrDefault<UObject?>("RootComponent");
                                var loc = comp?.GetOrDefault("RelativeLocation", FVector.ZeroVector) ?? FVector.ZeroVector;
                                var hidden = actor.GetOrDefault("bHidden", false) || (comp?.GetOrDefault("bHiddenInGame", false) ?? false);
                                cloudHits.Add($"  [{gridName}] {aName} ({aType}) pos=({loc.X*0.01f:0},{loc.Z*0.01f:0},{loc.Y*0.01f:0}) hidden={hidden}");
                            }
                        }

                        UObject? smComp = null;
                        if (actor.TryGetValue(out FPackageIndex smIdx, "StaticMeshComponent") && !smIdx.IsNull)
                            smComp = smIdx.Load();
                        else if (actor.ExportType.Contains("StaticMeshActor", StringComparison.OrdinalIgnoreCase) && actor.TryGetValue(out FPackageIndex rcIdx, "RootComponent") && !rcIdx.IsNull)
                            smComp = rcIdx.Load();

                        if (smComp is null) continue;
                        var relLoc = smComp.GetOrDefault("RelativeLocation", FVector.ZeroVector);
                        float wx = relLoc.X * 0.01f, wy = relLoc.Z * 0.01f, wz = relLoc.Y * 0.01f;

                        var smObj = smComp.GetOrDefault<UObject?>("StaticMesh");
                        var smName = smObj?.Name ?? "null";

                        if (wx > 850f && MathF.Abs(wz) < 650f && !smName.Contains("Mountain", StringComparison.OrdinalIgnoreCase) && !smName.Contains("Cliff", StringComparison.OrdinalIgnoreCase) && !smName.Contains("MegaWall", StringComparison.OrdinalIgnoreCase))
                        {
                            if (behindWallCubes.Count < 20)
                            {
                                var bHid = actor.GetOrDefault("bHidden", false) || smComp.GetOrDefault("bHiddenInGame", false) || actor.GetOrDefault("bIsEditorOnlyActor", false);
                                behindWallCubes.Add($"  [{gridName}] {aName} ({aType}) SM={smName} pos=({wx:0.1},{wy:0.1},{wz:0.1}) hiddenOrEditor={bHid}");
                            }
                        }

                        if (!isHlod && (aName.Contains("Tree", StringComparison.OrdinalIgnoreCase) || aName.Contains("Pine", StringComparison.OrdinalIgnoreCase)))
                        {
                            string? bucket = null;
                            if (aName.Contains("Pine", StringComparison.OrdinalIgnoreCase) && wz < -550f && treeDumps["SNOW_PINE"].Count < 3)
                                bucket = "SNOW_PINE";
                            else if (wx is >= -250 and <= 450 && wz is >= -950 and <= -350 && !aName.Contains("Pine", StringComparison.OrdinalIgnoreCase) && treeDumps["SLURP"].Count < 3)
                                bucket = "SLURP";
                            else if (wx is >= 100 and <= 650 && wz is >= 200 and <= 750 && treeDumps["RED_AUTUMN"].Count < 3)
                                bucket = "RED_AUTUMN";
                            else if (wx is >= -50 and <= 350 && wz is >= -250 and <= 150 && treeDumps["GOLDEN"].Count < 3)
                                bucket = "GOLDEN";

                            if (bucket is not null)
                            {
                                var actC1 = actor.TryGetValue(out FLinearColor ac1, "Color") ? ac1 : (FLinearColor?)null;
                                var actC2 = actor.TryGetValue(out FLinearColor ac2, "Color_2") ? ac2 : (FLinearColor?)null;
                                var tpl = actor.Template?.Load();
                                var tplC1 = tpl?.TryGetValue(out FLinearColor tc1, "Color") == true ? tc1 : (FLinearColor?)null;
                                var tplC2 = tpl?.TryGetValue(out FLinearColor tc2, "Color_2") == true ? tc2 : (FLinearColor?)null;
                                float[]? cpdArr = null;
                                if (smComp.TryGetValue(out FStructFallback cpdFb, "CustomPrimitiveData") && cpdFb.TryGetValue(out float[] tmpCpd, "Data"))
                                    cpdArr = tmpCpd;
                                var cpdStr = cpdArr is not null ? string.Join(",", cpdArr.Take(8).Select(f => f.ToString("0.00"))) : "none";

                                var line = $"  [{bucket}] {aName} @ ({wx:0.1},{wy:0.1},{wz:0.1}) SM={smName} | CompCPD=[{cpdStr}] | ActCol={actC1} ActCol2={actC2} | TplCol={tplC1} TplCol2={tplC2}";
                                if (smObj is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh uSm && uSm.Materials is not null)
                                {
                                    var mats = string.Join(" | ", uSm.Materials.Select((m, i) => $"[{i}]={m?.ResolvedObject?.Name.Text}"));
                                    line += $" | Mats: {mats}";
                                }
                                treeDumps[bucket].Add(line);
                            }
                        }
                    }
                }

                foreach (var kv in treeDumps)
                {
                    ALog($"--- TREE_BUCKET {kv.Key} ({kv.Value.Count}) ---");
                    foreach (var l in kv.Value) ALog(l);
                }
                ALog($"--- MEGAWALL HITS ({megaWallHits.Count}) ---");
                foreach (var l in megaWallHits) ALog(l);
                ALog($"--- CLOUD / MIST HITS ({cloudHits.Count}) ---");
                foreach (var l in cloudHits) ALog(l);
                ALog($"--- BEHIND-WALL CUBES ({behindWallCubes.Count}) ---");
                foreach (var l in behindWallCubes) ALog(l);
            }

            // 4. Snow Mountain & Vista Mountain Materials
            ALog("\n=== 4. SNOW MOUNTAIN & VISTA MOUNTAIN ASSETS ===");
            foreach (var mSuffix in new[]
            {
                "MI_Vega_Cliff_Classic_SnowTop.uasset",
                "MI_Vega_Rock_Snow.uasset",
                "M_LandmassCliffEdge_01_Inst_New_East_Lighter.uasset",
                "S_Mountain_Far_Scale.uasset"
            })
            {
                var k = provider.Files.Keys.FirstOrDefault(x => x.EndsWith(mSuffix, StringComparison.OrdinalIgnoreCase));
                if (k is null) continue;
                var dummy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await InspectMaterialChainForForensicsAsync(k[..^7], dummy, ALog);
            }

            AtomicWriteText(Path.Combine(outDir, "vega_parity_forensics.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[ASSET_FORENSICS] Failed");
            AtomicWriteText(Path.Combine(outDir, "vega_parity_forensics_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static (bool LowSat, float Luma) MeasureTexSatAndLuma(global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D tex)
    {
        try
        {
            var ct = tex.Decode(128, FortnitePorting.Shared.Options.SharedExportOptions.Default);
            if (ct is null) return (false, 0.5f);
            using var bmp = ct.ToSkBitmap();
            if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0) return (false, 0.5f);
            var step = Math.Max(1, (bmp.Width * bmp.Height) / 512);
            var satSum = 0f;
            var lumaSum = 0f;
            var n = 0;
            for (var i = 0; i < bmp.Width * bmp.Height; i += step)
            {
                var c = bmp.GetPixel(i % bmp.Width, i / bmp.Width);
                var max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                if (max < 20) continue;
                var min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                satSum += (max - min) / (float)max;
                lumaSum += (0.299f * c.Red + 0.587f * c.Green + 0.114f * c.Blue) / 255f;
                n++;
            }
            return n < 4 ? (false, 0.5f) : (satSum / n < 0.34f, lumaSum / n);
        }
        catch { return (false, 0.5f); }
    }

    private static async Task RunFarmRawCellDumpAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "farm_verify");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void RLog(string msg) { sb.AppendLine(msg); Log.Information("[FARM_RAW] {Msg}", msg); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null) { RLog($"Map '{wantedMap}' not found."); Environment.Exit(1); return; }

            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            await Task.Delay(250);
            for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
                await Task.Delay(250);

            var farmCam = new TestCameraSpec { Id = "farm", Map = targetMap.MapInfo.Name, X = -978.1, Y = 48.3, Z = 86.8, Yaw = 173.7, Pitch = -22.3 };
            var pickedCells = SelectCellsForCameras(targetMap, [farmCam], 12);
            RLog($"Inspecting {pickedCells.Count} cells around Liquid Regret Pepper Farm on '{targetMap.MapInfo.Name}'");

            var needles = new[]
            {
                "1903413075", "1903200994", "1903189990", "1903491103",
                "1938843280", "1939163399", "1171291320", "1930297599",
                "2036624014", "1096819636", "1198553689", "1171986594",
                "1902693771", "1903030926"
            };
            var hits = 0;
            var midCount = 0;
            var provider = UEParse.Provider!;

            foreach (var cell in pickedCells)
            {
                var pkg = await provider.LoadPackageAsync(cell.Path);
                if (pkg is null) continue;
                foreach (var expLazy in pkg.ExportsLazy)
                {
                    var exp = expLazy.Value;
                    var isMatch = needles.Any(n => exp.Name.Contains(n, StringComparison.OrdinalIgnoreCase));
                    if (!isMatch) continue;
                    hits++;
                    RLog($"\n=== ACTOR '{exp.Name}' ({exp.ExportType}) Template={exp.Template?.Name} Cell={Path.GetFileNameWithoutExtension(cell.Path)} ===");
                    DumpObjectProps(exp, "  ");
                    if (exp.TryGetValue(out FPackageIndex smcIdx, "StaticMeshComponent") && !smcIdx.IsNull && smcIdx.Load() is { } smc)
                    {
                        RLog($"  -- StaticMeshComponent '{smc.Name}' ({smc.ExportType}) Template={smc.Template?.Name} --");
                        DumpObjectProps(smc, "    ");
                    }
                    // Also check all sub-exports belonging to this actor
                    var actorPrefix = exp.Name + ".";
                    foreach (var subLazy in pkg.ExportsLazy)
                    {
                        var sub = subLazy.Value;
                        var outerName = sub.Outer?.Name.Text ?? "";
                        if (!string.Equals(outerName, exp.Name, StringComparison.Ordinal) && !sub.Name.StartsWith(actorPrefix, StringComparison.Ordinal))
                            continue;
                        if (sub is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceDynamic mid)
                        {
                            midCount++;
                            RLog($"    ** MID '{mid.Name}' Parent={mid.Parent?.Name} Props={mid.Properties.Count} **");
                            foreach (var mp in mid.Properties)
                                RLog($"      MID {mp.Name.Text} = {mp.Tag?.GenericValue}");
                        }
                        else if (sub.ExportType.Contains("MeshComponent", StringComparison.OrdinalIgnoreCase))
                        {
                            RLog($"  -- SubComp '{sub.Name}' ({sub.ExportType}) --");
                            DumpObjectProps(sub, "    ");
                        }
                    }
                }
            }

            // Also count ALL UMaterialInstanceDynamic exports across these cells!
            var totalMidsInCells = 0;
            var sampleMids = new List<string>();
            foreach (var cell in pickedCells)
            {
                var pkg = await provider.LoadPackageAsync(cell.Path);
                if (pkg is null) continue;
                foreach (var expLazy in pkg.ExportsLazy)
                {
                    if (expLazy.Value is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceDynamic mid)
                    {
                        totalMidsInCells++;
                        if (sampleMids.Count < 15)
                            sampleMids.Add($"{mid.Outer?.Name}:{mid.Name}(P={mid.Parent?.Name},Props={mid.Properties.Count})");
                    }
                }
            }
            RLog($"\nSUMMARY: MatchedActors={hits}, MatchedMIDs={midCount}, TotalMIDsInCells={totalMidsInCells}");
            foreach (var s in sampleMids) RLog($"  SAMPLE_MID: {s}");

            AtomicWriteText(Path.Combine(scopeDir, "farm_raw.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FARM_RAW] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "farm_raw_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }

        void DumpObjectProps(UObject obj, string indent)
        {
            foreach (var p in obj.Properties)
            {
                var pn = p.Name.Text;
                if (pn.Contains("AttachParent", StringComparison.Ordinal)
                    || pn.Contains("CreationMethod", StringComparison.Ordinal)
                    || pn.Contains("Guid", StringComparison.Ordinal)
                    || pn.Contains("RelativeLocation", StringComparison.Ordinal)
                    || pn.Contains("RelativeRotation", StringComparison.Ordinal)
                    || pn.Contains("BodyInstance", StringComparison.Ordinal)
                    || pn.Contains("ComponentTags", StringComparison.Ordinal)
                    || pn.Contains("UCSModified", StringComparison.Ordinal)
                    || pn.Contains("Streaming", StringComparison.Ordinal)
                    || pn.Contains("SavedActor", StringComparison.Ordinal)
                    || pn.Contains("Health", StringComparison.Ordinal)
                    || pn.Contains("Net", StringComparison.Ordinal)
                    || pn.Contains("Collision", StringComparison.Ordinal)
                    || pn.Contains("Bounds", StringComparison.Ordinal)
                    || pn.Contains("Lightmap", StringComparison.Ordinal)
                    || pn.Contains("Navigation", StringComparison.Ordinal)
                    || pn.Contains("bAllow", StringComparison.Ordinal)
                    || pn.Contains("bCan", StringComparison.Ordinal))
                    continue;
                if (pn.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is UScriptArray arr)
                {
                    RLog($"{indent}OverrideMaterials ({arr.Properties.Count}):");
                    for (var i = 0; i < arr.Properties.Count; i++)
                    {
                        var item = arr.Properties[i]?.GenericValue as FPackageIndex;
                        var resolved = item?.ResolvedObject;
                        RLog($"{indent}  [{i}] {resolved?.GetPathName()} ({resolved?.Class?.Name})");
                        if (item is { IsNull: false } && item.Load() is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceDynamic dmid)
                        {
                            RLog($"{indent}    -> MID Parent={dmid.Parent?.Name} Props={dmid.Properties.Count}");
                            foreach (var mp in dmid.Properties)
                            {
                                if (mp.Tag?.GenericValue is UScriptArray marr)
                                {
                                    RLog($"{indent}       {mp.Name.Text} ({marr.Properties.Count}):");
                                    foreach (var el in marr.Properties.Take(20))
                                    {
                                        if (el?.GenericValue is FStructFallback fb)
                                        {
                                            var pName = fb.TryGetValue(out FStructFallback pi, "ParameterInfo") && pi.TryGetValue(out FName fn, "Name") ? fn.Text : "?";
                                            if (fb.TryGetValue(out FLinearColor fvc, "ParameterValue"))
                                                RLog($"{indent}         Vec[{pName}] = ({fvc.R:0.000},{fvc.G:0.000},{fvc.B:0.000},{fvc.A:0.000})");
                                            else if (fb.TryGetValue(out float fsc, "ParameterValue"))
                                                RLog($"{indent}         Scl[{pName}] = {fsc:0.000}");
                                            else if (fb.TryGetValue(out FPackageIndex ftx, "ParameterValue"))
                                                RLog($"{indent}         Tex[{pName}] = {ftx.ResolvedObject?.GetPathName()}");
                                            else
                                                RLog($"{indent}         [{pName}] = {string.Join(", ", fb.Properties.Select(x => $"{x.Name.Text}={x.Tag?.GenericValue}"))}");
                                        }
                                        else RLog($"{indent}         {el?.GenericValue}");
                                    }
                                }
                                else RLog($"{indent}       {mp.Name.Text} = {mp.Tag?.GenericValue}");
                            }
                        }
                    }
                }
                else if (pn.Equals("TextureData", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is FPackageIndex tdIdx)
                {
                    RLog($"{indent}TextureData[{p.ArrayIndex}] = {tdIdx.ResolvedObject?.GetPathName()}");
                }
                else if (pn.Equals("CustomPrimitiveData", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is FStructFallback cpd
                         && cpd.TryGetValue(out float[] cpdData, "Data"))
                {
                    RLog($"{indent}CustomPrimitiveData ({cpdData.Length}): [{string.Join(", ", cpdData.Take(24).Select(f => f.ToString("0.000")))}]");
                }
                else if (pn.Contains("Color", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Material", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Texture", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("StaticMesh", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Data", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Variant", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Theme", StringComparison.OrdinalIgnoreCase)
                         || pn.Contains("Snow", StringComparison.OrdinalIgnoreCase))
                {
                    RLog($"{indent}{pn}[{p.ArrayIndex}] = {p.Tag?.GenericValue}");
                }
            }
        }
    }

    private static async Task RunFarmVerifyAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "farm_verify");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void FLog(string msg) { sb.AppendLine(msg); Log.Information("[FARM_VERIFY] {Msg}", msg); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(wantedMap, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null)
            {
                FLog($"Map '{wantedMap}' not found. Available: {string.Join(", ", MapVM.Maps.Select(m => m.MapInfo.Name))}");
                AtomicWriteText(Path.Combine(scopeDir, "farm_report.txt"), sb.ToString());
                Environment.Exit(1);
                return;
            }

            // Exact user screenshot camera: Liquid Regret Pepper Farm (XYZ: -978.1, 48.3, 86.8 | YPR: 173.7, -22.3, 0)
            var farmCam = new TestCameraSpec
            {
                Id = "liquid_regret_farm",
                Map = targetMap.MapInfo.Name,
                X = -978.1,
                Y = 48.3,
                Z = 86.8,
                Yaw = 173.7,
                Pitch = -22.3,
                UseTextures = true,
                ShowWater = true,
                CelShading = false
            };

            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                targetMap, [farmCam], FLog, maxCells: 48, includeHlodCompleteness: false);
            FLog($"Loaded '{loadedMap.MapInfo.Name}' in {loadMs}ms, PeakRAM={peakRamMb}MB, Meshes={vm.MeshCount}, Tris={vm.TriangleCount:N0}");

            // Apply camera pose & wait for a few rendered frames
            vm.Context?.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam)
                    ApplyCameraPose(cam, farmCam.X, farmCam.Y, farmCam.Z, farmCam.Yaw, farmCam.Pitch);
            });
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.UseTextures = true;
                vm.ShowWater = true;
                vm.EnableCelShading = false;
                if (vm.TerrainShadingOptions.Length > 1)
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
            });
            await Task.Delay(700);

            if (vm.Context is not null)
            {
                var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                var jpgPath = Path.Combine(scopeDir, "farm_view.jpg");
                SaveRgbaJpg(rgba, w, h, jpgPath, 92);
                var stats = ComputeImageStatsFromRgba(rgba, w, h);
                FLog($"SCREENSHOT saved: {jpgPath} ({w}x{h}) MeanLuma={stats.MeanLuma:0.000} White={stats.WhitePct:0.00}% MeanChroma={stats.MeanChroma:0.000}");
            }

            // Dump all interesting actors near Liquid Regret Pepper Farm (within 180m of camera)
            var camPos = new Vector3((float)farmCam.X, (float)farmCam.Y, (float)farmCam.Z);
            var actors = CollectAllSceneActors(vm.PreviewRoot)
                .Select(a =>
                {
                    var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                    var smr = mc?.Renderer as StaticMeshRenderer;
                    var pos = mc?.WorldMatrix.Row3.Xyz ?? Vector3.Zero;
                    var dist = (pos - camPos).Length;
                    return (Actor: a, Mc: mc, Smr: smr, Pos: pos, Dist: dist);
                })
                .Where(x => x.Smr is not null && !x.Smr.IsLandscape && x.Dist < 190f)
                .OrderBy(x => x.Dist)
                .ToList();

            FLog($"Nearby non-landscape actors (<190m): {actors.Count}");

            var seenMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dumpedActors = 0;
            var dumpedRawMics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Summarize white/low-tint buildings & suspicious pine trees + stage props
            foreach (var item in actors)
            {
                var name = item.Actor.Name;
                var isInteresting =
                    name.Contains("Barn", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Farm", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("BaseKit", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Roof", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Pepper", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Stage", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Conifer", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Temple", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Blockout", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Sigma", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Spa", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("BananaVillage", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Floor", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Concrete", StringComparison.OrdinalIgnoreCase)
                    || item.Smr!.Materials.Any(m => m is not null && (m.SnowAmount > 0.05f || m.HasTopSnow || m.HasSfxTint || m.UseLayers));

                if (!isInteresting) continue;

                // Avoid flooding identical actor classes more than 3 times unless it's snow-tinted or has unique materials
                var hasNewMat = item.Smr!.Materials.Any(m => m is not null && seenMatNames.Add(m.SourceName));
                var isPineOrSnow = name.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                                   || name.Contains("Conifer", StringComparison.OrdinalIgnoreCase)
                                   || item.Smr.Materials.Any(m => m is not null && (m.SnowAmount > 0.05f || m.HasTopSnow));
                if (!hasNewMat && !isPineOrSnow && dumpedActors >= 35) continue;
                if (dumpedActors >= 140) break;
                dumpedActors++;

                var tdInfo = item.Smr.DeferredTextureDataPaths is { Count: > 0 } tds
                    ? string.Join(", ", tds.Select(t => $"[{t.Index}]{t.Path}"))
                    : "";
                FLog($"ACTOR d={item.Dist:0.0}m HLOD={item.Mc!.HlodLevel} ImpOnly={item.Mc.IsImpostorOnly} Pos=({item.Pos.X:0.0},{item.Pos.Y:0.0},{item.Pos.Z:0.0}) '{name}'" +
                     (tdInfo.Length > 0 ? $" TD=[{tdInfo}]" : ""));

                for (var mi = 0; mi < item.Smr.Materials.Length; mi++)
                {
                    var m = item.Smr.Materials[mi];
                    if (m is null) continue;
                    var d0 = m.Diffuse[0];
                    var d1 = m.Diffuse[1];
                    var d2 = m.Diffuse[2];
                    var d3 = m.Diffuse[3];
                    var d0s = d0 is null ? "NULL" : $"'{d0.DebugName}' {d0.Width}x{d0.Height} srgb={d0.IsSrgb} lowSat={d0.IsLowSaturation} luma={d0.AverageSrgbLuma:0.00} fmt={d0.InternalFormat}";
                    var extraLayers = (d1 is not null ? $" D1='{d1.DebugName}'({d1.Width}x{d1.Height},lowSat={d1.IsLowSaturation})" : "")
                                    + (d2 is not null ? $" D2='{d2.DebugName}'({d2.Width}x{d2.Height},lowSat={d2.IsLowSaturation})" : "")
                                    + (d3 is not null ? $" D3='{d3.DebugName}'({d3.Width}x{d3.Height},lowSat={d3.IsLowSaturation})" : "");
                    FLog($"  [M{mi}] '{m.SourceName}' Base='{m.BaseMaterialName}' Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) " +
                         $"Layers={m.UseLayers} SfxTint={m.HasSfxTint} Snow={m.SnowAmount:0.00} TopSnow={m.HasTopSnow} Masked={m.IsMasked} Trans={m.IsTranslucent} Unlit={m.IsUnlit} " +
                         $"EmCol=({m.EmissiveColor.X:0.00},{m.EmissiveColor.Y:0.00},{m.EmissiveColor.Z:0.00}) Cpd={m.AcceptsCustomPrimitiveColor} ExpLeaf={m.HasExplicitMaterialLeafColor} D0={d0s}{extraLayers}");
                }

                // Also dump raw UE5 MIC parameters for Barn/BaseKit/Stage/Floor/Wall/Pine materials we haven't seen yet (capped to keep report fast)
                if (dumpedRawMics.Count < 35)
                {
                    foreach (var m in item.Smr.Materials)
                    {
                        if (m is null || string.IsNullOrEmpty(m.SourceName)) continue;
                        if (!(m.SourceName.Contains("Barn", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Farm", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("BaseKit", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("4Layer", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Stage", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Conifer", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Concrete", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Roof", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("Spa_Floor", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("BananaVillage_Floor", StringComparison.OrdinalIgnoreCase)
                              || m.SourceName.Contains("DirtMound", StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if (!dumpedRawMics.Add(m.SourceName)) continue;

                        try
                        {
                            var matPath = providerFindMaterialPath(m.SourceName);
                            if (matPath is not null && await UEParse.Provider!.LoadPackageAsync(matPath) is { } mPkg)
                            {
                                var mic = mPkg.ExportsLazy.Select(e => e.Value).OfType<UMaterialInstanceConstant>().FirstOrDefault();
                                UMaterialInstanceConstant? cur = mic;
                                for (var lvl = 0; cur is not null && lvl < 4; lvl++)
                                {
                                    FLog($"    [RAW L{lvl}] {cur.Name} Parent={cur.Parent?.Name} ({matPath})");
                                    foreach (var vp in cur.VectorParameterValues)
                                    {
                                        if (vp.ParameterValue is not { } v) continue;
                                        FLog($"      Vec {vp.Name} = ({v.R:0.000},{v.G:0.000},{v.B:0.000},{v.A:0.000})");
                                    }
                                    foreach (var sp in cur.ScalarParameterValues)
                                        FLog($"      Scl {sp.Name} = {sp.ParameterValue:0.000}");
                                    foreach (var tp in cur.TextureParameterValues)
                                        FLog($"      Tex {tp.Name} = {tp.ParameterValue?.ResolvedObject?.Name.Text}");
                                    if (cur.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sws)
                                    {
                                        var trueSw = sws.Where(s => s.Value).Select(s => s.Name).ToList();
                                        if (trueSw.Count > 0)
                                            FLog($"      SwTRUE: {string.Join(", ", trueSw)}");
                                    }
                                    cur = cur.Parent?.TryLoad<UMaterialInstanceConstant>(out var pMic) == true ? pMic : null;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            FLog($"    [RAW ERR] {m.SourceName}: {ex.Message}");
                        }
                    }
                }
            }

            // Also scan ALL loaded materials in the farm area for 1x1 fallbacks and print the exact 3 reported ones
            var allMats = new HashSet<Rendering.Materials.Material>();
            foreach (var a in CollectAllSceneActors(vm.PreviewRoot))
            {
                var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                if (mc?.Renderer is StaticMeshRenderer smr)
                    foreach (var m in smr.Materials)
                        if (m is not null) allMats.Add(m);
            }
            var oneByOne = allMats.Where(m => m.Diffuse[0] is { Width: <= 1, Height: <= 1 } || m.Diffuse[0] is null).ToList();
            FLog($"Scene unique materials: {allMats.Count}, null/1x1 Diffuse[0]: {oneByOne.Count}");
            foreach (var m in oneByOne.Take(40))
                FLog($"  [1x1] '{m.SourceName}' Base='{m.BaseMaterialName}' Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) Unlit={m.IsUnlit} Trans={m.IsTranslucent} Vol={m.IsVolumetricOverlay}");

            var reportPath = Path.Combine(scopeDir, "farm_report.txt");
            AtomicWriteText(reportPath, sb.ToString());
            FLog($"Report written: {reportPath}");
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FARM_VERIFY] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "farm_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }

        static string? providerFindMaterialPath(string matName)
        {
            var needle = "/" + matName + ".uasset";
            var hit = UEParse.Provider?.Files.Keys.FirstOrDefault(k => k.EndsWith(needle, StringComparison.OrdinalIgnoreCase));
            return hit is not null ? hit[..^7] : null;
        }
    }

    private static async Task RunGlobalTintAuditAsync(string outDir)
    {
        var sb = new StringBuilder();
        void TLog(string msg) { sb.AppendLine(msg); Log.Information("[TINT_AUDIT] {Msg}", msg); }
        try
        {
            var provider = UEParse.Provider!;
            var tdKeys = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("/TD_", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("/TextureData/", StringComparison.OrdinalIgnoreCase))
                            && (k.Contains("Hera", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Vega", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Asteria", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("BREnv_Sets", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("BrightCalm", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Delilah", StringComparison.OrdinalIgnoreCase)))
                .Take(400)
                .ToList();

            int totalTd = 0, withTint = 0, withDiff = 0, droppedBc7 = 0, droppedSat = 0, appliedSat = 0, appliedNoDiff = 0, nullDiffWithOv = 0;
            var samplesDropped = new List<string>();
            var samplesApplied = new List<string>();

            foreach (var key in tdKeys)
            {
                var pkg = await provider.LoadPackageAsync(key[..^7]);
                if (pkg is null) continue;
                foreach (var expLazy in pkg.ExportsLazy)
                {
                    if (expLazy.Value is not global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData td) continue;
                    totalTd++;
                    var hasTint = td.TintColor is { } tc
                                  && (tc.R < 252 || tc.G < 252 || tc.B < 252)
                                  && (tc.R > 4 || tc.G > 4 || tc.B > 4);
                    if (!hasTint) continue;
                    withTint++;
                    var tint = td.TintColor!.Value;
                    var diffName = td.Diffuse.ResolvedObject?.Name.Text ?? string.Empty;
                    if (string.IsNullOrEmpty(diffName))
                    {
                        appliedNoDiff++;
                        if (!td.OverrideMaterial.IsNull) nullDiffWithOv++;
                        continue;
                    }
                    withDiff++;
                    if (td.Diffuse.TryLoad(out global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D dTex))
                    {
                        var isBc7 = dTex.Format == global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_BC7;
                        var (lowSat, luma) = MeasureTexSatAndLuma(dTex);
                        var nameNeutral = diffName.Contains("Swatch", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Midgrey", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Grayscale", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Greyscale", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("FlatWhite", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("SolidWhite", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Umbrella", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Awning", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Cloth", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Fabric", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Chair", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Couch", StringComparison.OrdinalIgnoreCase)
                                          || diffName.Contains("Sofa", StringComparison.OrdinalIgnoreCase);
                        if (isBc7 && !nameNeutral)
                        {
                            droppedBc7++;
                            if (samplesDropped.Count < 40)
                                samplesDropped.Add($"[BC7_DROP] {td.Name} Tint=({tint.R},{tint.G},{tint.B}) Diff={diffName} realLowSat={lowSat} realLuma={luma:0.000} Ov={td.OverrideMaterial.ResolvedObject?.Name.Text}");
                        }
                        else if (!lowSat && !nameNeutral)
                        {
                            droppedSat++;
                            if (samplesDropped.Count < 40)
                                samplesDropped.Add($"[SAT_DROP] {td.Name} Tint=({tint.R},{tint.G},{tint.B}) Diff={diffName} fmt={dTex.Format} realLuma={luma:0.000} Ov={td.OverrideMaterial.ResolvedObject?.Name.Text}");
                        }
                        else
                        {
                            appliedSat++;
                            if (samplesApplied.Count < 15)
                                samplesApplied.Add($"[APPLIED]  {td.Name} Tint=({tint.R},{tint.G},{tint.B}) Diff={diffName} fmt={dTex.Format} lowSat={lowSat} luma={luma:0.000}");
                        }
                    }
                }
            }

            TLog($"=== GLOBAL BUILDING TEXTUREDATA TINT AUDIT ===");
            TLog($"Scanned={tdKeys.Count} files | TotalTD={totalTd} | WithNonWhiteTint={withTint}");
            TLog($"  TintOnly(noDiff)={appliedNoDiff} (withOvMat={nullDiffWithOv})");
            TLog($"  WithDiff={withDiff}: Applied(lowSat/name)={appliedSat} | DROPPED_BC7={droppedBc7} | DROPPED_SAT={droppedSat}");
            TLog($"\n--- DROPPED SAMPLES ({samplesDropped.Count}) ---");
            foreach (var s in samplesDropped) TLog("  " + s);
            TLog($"\n--- APPLIED SAMPLES ({samplesApplied.Count}) ---");
            foreach (var s in samplesApplied) TLog("  " + s);

            // Also scan 250 building MICs for SFX Layers (Tint) / Cover Tint Color / TintColor
            var micKeys = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && k.Contains("/MI_", StringComparison.OrdinalIgnoreCase)
                            && k.Contains("BREnv_Sets", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("Brick", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Stucco", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Plaster", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("WoodPanels", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("Farm_Barn", StringComparison.OrdinalIgnoreCase)
                                || k.Contains("TempleRuins", StringComparison.OrdinalIgnoreCase))
                            && !k.Contains("Impostor", StringComparison.OrdinalIgnoreCase))
                .Take(35)
                .ToList();
            int micScanned = 0, sfxTintCount = 0, coverTintCount = 0, genericTintCount = 0, baseColorMultCount = 0;
            var micSamples = new List<string>();
            foreach (var key in micKeys)
            {
                var pkg = await provider.LoadPackageAsync(key[..^7]);
                if (pkg is null) continue;
                foreach (var expLazy in pkg.ExportsLazy)
                {
                    if (expLazy.Value is not global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic) continue;
                    micScanned++;
                    var hasSfxTint = mic.StaticParameters?.StaticSwitchParameters?.Any(s => s.Value && s.Name.Contains("SFX Layers (Tint)", StringComparison.OrdinalIgnoreCase)) == true;
                    var hasCoverTint = mic.VectorParameterValues.Any(v => v.Name.Contains("Cover Tint", StringComparison.OrdinalIgnoreCase));
                    var hasTintVec = mic.VectorParameterValues.Any(v => v.Name.Contains("Tint", StringComparison.OrdinalIgnoreCase) && !v.Name.Contains("Emissive", StringComparison.OrdinalIgnoreCase) && !v.Name.Contains("Cover", StringComparison.OrdinalIgnoreCase) && !v.Name.Contains("_Ch", StringComparison.OrdinalIgnoreCase));
                    var hasMultVec = mic.VectorParameterValues.Any(v => v.Name.Contains("Base Color Mult", StringComparison.OrdinalIgnoreCase) || v.Name.Contains("BaseColorMultiplier", StringComparison.OrdinalIgnoreCase) || v.Name.Contains("BaseColor_Mult", StringComparison.OrdinalIgnoreCase));
                    if (hasSfxTint) sfxTintCount++;
                    if (hasCoverTint) coverTintCount++;
                    if (hasTintVec) genericTintCount++;
                    if (hasMultVec) baseColorMultCount++;
                    if ((hasSfxTint || hasCoverTint || hasTintVec || hasMultVec) && micSamples.Count < 25)
                    {
                        var vecSummary = string.Join(", ", mic.VectorParameterValues
                            .Where(v => v.Name.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                                        || v.Name.Contains("Color", StringComparison.OrdinalIgnoreCase))
                            .Select(v => $"{v.Name}=({v.ParameterValue?.R:0.00},{v.ParameterValue?.G:0.00},{v.ParameterValue?.B:0.00})"));
                        var texSummary = string.Join(", ", mic.TextureParameterValues
                            .Where(t => t.Name.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                                        || t.Name.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                                        || t.Name.Contains("BaseColor", StringComparison.OrdinalIgnoreCase))
                            .Select(t => $"{t.Name}={t.ParameterValue?.ResolvedObject?.Name.Text}"));
                        micSamples.Add($"  [MIC] {mic.Name} (Parent={mic.Parent?.Name}) | VEC=[{vecSummary}] | TEX=[{texSummary}]");
                    }
                }
            }
            TLog($"\n=== BUILDING MIC TINT PARAM AUDIT ===");
            TLog($"MICs scanned={micScanned} | SFX_Layers_Tint={sfxTintCount} | CoverTint={coverTintCount} | OtherTintVec={genericTintCount} | BaseColorMult={baseColorMultCount}");
            foreach (var s in micSamples) TLog(s);
        }
        catch (Exception ex) { TLog($"ERROR: {ex}"); }
        finally
        {
            Directory.CreateDirectory(outDir);
            var outPath = Path.Combine(outDir, "tint_audit.txt");
            AtomicWriteText(outPath, sb.ToString());
            Log.Information("[TINT_AUDIT] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        }
    }

    private static async Task RunBuildingAuditAsync(string outDir)
    {
        var sb = new StringBuilder();
        void BLog(string msg) { sb.AppendLine(msg); Log.Information("[BUILDING_AUDIT] {Msg}", msg); }
        try
        {
            var provider = UEParse.Provider!;
            var targets = new[]
            {
                "TD_BaseKit_Farm_BarnWall_B_A",
                "TD_BaseKit_Farm_BarnWall_C_A",
                "TD_BaseKit_Farm_BarnWall_A_A",
                "TD_BaseKit_Farm_BarnWall_A_B",
                "TD_BaseKit_Farm_BarnWall_B_B",
                "TD_BaseKit_Farm_MetalRoof_A_A_Green",
                "TD_BaseKit_Farm_MetalRoof_A_B_A_Green",
                "TD_BaseKit_Farm_WoodFloor_A_A"
            };

            foreach (var needle in targets)
            {
                var matches = provider.Files.Keys
                    .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && Path.GetFileNameWithoutExtension(k).Contains(needle, StringComparison.OrdinalIgnoreCase))
                    .Take(needle.Contains("BorealConifer") ? 6 : 2)
                    .ToList();
                BLog($"\n=== TARGET: {needle} ({matches.Count} matches) ===");
                foreach (var key in matches)
                {
                    var pkgPath = key[..^7];
                    var pkg = await provider.LoadPackageAsync(pkgPath);
                    if (pkg is null) continue;
                    foreach (var expLazy in pkg.ExportsLazy)
                    {
                        var exp = expLazy.Value;
                        if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                        {
                            BLog($"  [MIC] {mic.Name} | Parent={mic.Parent?.Name} | Path={pkgPath}");
                            if (mic.BasePropertyOverrides is { } bpo)
                                BLog($"    BPO: Blend={bpo.BlendMode} Shade={bpo.ShadingModel} TwoSided={bpo.TwoSided} Clip={bpo.OpacityMaskClipValue}");
                            foreach (var tp in mic.TextureParameterValues)
                            {
                                var tx = tp.ParameterValue?.ResolvedObject;
                                BLog($"    Tex[{tp.Name}] = {tx?.Name.Text} ({tx?.GetPathName()})");
                                if (tp.ParameterValue?.Load<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>() is { } t2d)
                                    BLog($"      -> fmt={t2d.Format} SRGB={t2d.SRGB} {t2d.PlatformData?.SizeX}x{t2d.PlatformData?.SizeY} comp={t2d.CompressionSettings}");
                            }
                            foreach (var vp in mic.VectorParameterValues)
                                BLog($"    Vec[{vp.Name}] = ({vp.ParameterValue?.R:0.000}, {vp.ParameterValue?.G:0.000}, {vp.ParameterValue?.B:0.000}, {vp.ParameterValue?.A:0.000})");
                            foreach (var sp in mic.ScalarParameterValues)
                                BLog($"    Scl[{sp.Name}] = {sp.ParameterValue:0.000}");
                            if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sws)
                                BLog($"    Switches: {string.Join(", ", sws.Where(s => s.Value).Select(s => s.Name))}");
                            // Also walk up to 2 parents to show inherited tints/switches
                            var pCur = mic.Parent?.TryLoad<UMaterialInstanceConstant>(out var pMic) == true ? pMic : null;
                            for (var pl = 1; pCur is not null && pl <= 3; pl++)
                            {
                                BLog($"    [PARENT L{pl}] {pCur.Name} | Parent={pCur.Parent?.Name}");
                                foreach (var vp in pCur.VectorParameterValues)
                                    if (vp.Name.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                                        || vp.Name.Contains("Color", StringComparison.OrdinalIgnoreCase)
                                        || vp.Name.Contains("Snow", StringComparison.OrdinalIgnoreCase))
                                        BLog($"      PVec[{vp.Name}] = ({vp.ParameterValue?.R:0.000}, {vp.ParameterValue?.G:0.000}, {vp.ParameterValue?.B:0.000}, {vp.ParameterValue?.A:0.000})");
                                foreach (var sp in pCur.ScalarParameterValues)
                                    if (sp.Name.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                                        || sp.Name.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                                        || sp.Name.Contains("Mask", StringComparison.OrdinalIgnoreCase))
                                        BLog($"      PScl[{sp.Name}] = {sp.ParameterValue:0.000}");
                                if (pCur.StaticParameters?.StaticSwitchParameters is { Length: > 0 } pSws)
                                    BLog($"      PSwitches: {string.Join(", ", pSws.Where(s => s.Value).Select(s => s.Name))}");
                                pCur = pCur.Parent?.TryLoad<UMaterialInstanceConstant>(out var ppMic) == true ? ppMic : null;
                            }
                        }
                        else if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial mat)
                        {
                            var prof = FortnitePorting.Rendering.Materials.Ue5MaterialAnalyzer.GetProfile(mat);
                            BLog($"  [MAT] {mat.Name} | Blend={prof.BlendMode} | Shade={prof.ShadingModel} | TwoSided={prof.TwoSided} | Unlit={prof.IsUnlit} | TwoSidedFol={prof.IsTwoSidedFoliage} | Clip={prof.OpacityMaskClipValue} | Path={pkgPath}");
                            try
                            {
                                var matInfo = FortnitePorting.Rendering.Materials.Material.ExtractBaseMaterialInfo(mat, predecodeTextures: false);
                                BLog($"    BaseInfo: Diff={matInfo.BestDiffusePath} | FbDiff={matInfo.FallbackDiffusePath} | Norm={matInfo.BestNormalPath} | Spec={matInfo.BestSpecPath} | Color={matInfo.FallbackColor}");
                            }
                            catch (Exception exM) { BLog($"    BaseInfoErr: {exM.Message}"); }
                        }
                        else if (exp is global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData btd)
                        {
                            BLog($"  [TD] {btd.Name} | Path={pkgPath} | Tint=({btd.TintColor?.R},{btd.TintColor?.G},{btd.TintColor?.B},{btd.TintColor?.A})");
                            BLog($"    Diff={btd.Diffuse?.ResolvedObject?.GetPathName()}");
                            BLog($"    Norm={btd.Normal?.ResolvedObject?.GetPathName()}");
                            BLog($"    Spec={btd.Specular?.ResolvedObject?.GetPathName()}");
                            BLog($"    OvMat={btd.OverrideMaterial?.ResolvedObject?.GetPathName()}");
                            foreach (var pr in btd.Properties)
                            {
                                var valStr = pr.Tag?.GenericValue is FColor fc
                                    ? $"FColor(R={fc.R},G={fc.G},B={fc.B},A={fc.A})"
                                    : pr.Tag?.GenericValue is FLinearColor flc
                                        ? $"FLinearColor(R={flc.R:0.000},G={flc.G:0.000},B={flc.B:0.000},A={flc.A:0.000})"
                                        : pr.Tag?.GenericValue?.ToString();
                                BLog($"    Prop[{pr.Name.Text}] = {valStr}");
                            }
                            if (btd.Diffuse is not null && btd.Diffuse.TryLoad(out global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D btdDiff))
                            {
                                var (ls, luma) = MeasureTexSatAndLuma(btdDiff);
                                BLog($"    DiffMeta: fmt={btdDiff.Format} SRGB={btdDiff.SRGB} {btdDiff.PlatformData?.SizeX}x{btdDiff.PlatformData?.SizeY} lowSat={ls} luma={luma:0.000}");
                            }
                        }
                        else if (exp.Name.StartsWith("Default__", StringComparison.OrdinalIgnoreCase))
                        {
                            BLog($"  [CDO] {exp.Name} | Template={exp.Template?.Name} | Path={pkgPath}");
                            UObject? cur = exp;
                            var d = 0;
                            while (cur is not null && d++ < 6)
                            {
                                if (cur.TryGetValue(out FLinearColor c1, "Color")) BLog($"    d{d - 1} {cur.Name}.Color = ({c1.R:0.000},{c1.G:0.000},{c1.B:0.000},{c1.A:0.000})");
                                if (cur.TryGetValue(out FLinearColor c2, "Color_2")) BLog($"    d{d - 1} {cur.Name}.Color_2 = ({c2.R:0.000},{c2.G:0.000},{c2.B:0.000},{c2.A:0.000})");
                                foreach (var prop in cur.Properties)
                                {
                                    if (prop.Name.Text.Equals("TextureData", StringComparison.Ordinal))
                                    {
                                        if (prop.Tag?.GenericValue is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi && !pi.IsNull)
                                        {
                                            BLog($"    d{d - 1} {cur.Name}.TextureData[{prop.ArrayIndex}] = {pi.ResolvedObject?.GetPathName()}");
                                            if (pi.Load() is global::CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets.UBuildingTextureData td)
                                            {
                                                BLog($"      TD Tint=({td.TintColor?.R},{td.TintColor?.G},{td.TintColor?.B},{td.TintColor?.A}) Diff={td.Diffuse.ResolvedObject?.Name.Text} OvMat={td.OverrideMaterial.ResolvedObject?.Name.Text}");
                                                if (td.Diffuse.TryLoad(out global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D tdDiff))
                                                {
                                                    var (ls, luma) = MeasureTexSatAndLuma(tdDiff);
                                                    BLog($"        TD Diff fmt={tdDiff.Format} SRGB={tdDiff.SRGB} {tdDiff.PlatformData?.SizeX}x{tdDiff.PlatformData?.SizeY} lowSat={ls} luma={luma:0.000}");
                                                }
                                            }
                                        }
                                        else
                                        {
                                            BLog($"    d{d - 1} {cur.Name}.TextureData[{prop.ArrayIndex}] = NULL");
                                        }
                                    }
                                }
                                cur = cur.Template?.Load();
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            BLog($"ERROR: {ex}");
        }
        finally
        {
            Directory.CreateDirectory(outDir);
            var outPath = Path.Combine(outDir, "building_audit.txt");
            AtomicWriteText(outPath, sb.ToString());
            Log.Information("[BUILDING_AUDIT] Wrote {Path} ({Len} chars)", outPath, sb.Length);
        }
    }

    private static async Task RunTreeGalleryAsync(string? mapFilter, string? assetFilter, string outDir)
    {
        var sb = new StringBuilder();
        void GLog(string msg) { sb.AppendLine(msg); Log.Information("[TREE_GALLERY] {Msg}", msg); }
        try
        {
            var provider = UEParse.Provider!;
            var isDelilah = mapFilter?.Contains("Delilah", StringComparison.OrdinalIgnoreCase) == true;
            var mapTag = string.IsNullOrWhiteSpace(mapFilter) ? (isDelilah ? "Delilah_Terrain" : "Vega_Terrain") : mapFilter.Replace(" ", "_");
            GLog($"=== TREE & IMPOSTOR GALLERY ({mapTag}, assetFilter='{assetFilter ?? "*"}') ===");

            var allKeys = provider.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)).ToList();

            var bugPresets = new[]
            {
                "BP_Hera_Tree_BlackPine_Classic_A_A",
                "BP_Hera_Pine_Large_A_A_Boreal",
                "SM_Hera_BanyanTree_FB",
                "BP_Hera_CoconutPalm_Tree_A_A",
                "BP_Hera_CoconutPalm_Tree_C_A",
                "BP_Hera_Banana_Tree_D_A"
            };
            var candidatePatterns = !string.IsNullOrWhiteSpace(assetFilter)
                ? (assetFilter.Equals("bugs", StringComparison.OrdinalIgnoreCase)
                    ? bugPresets
                    : assetFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                : isDelilah
                    ? new[]
                    {
                        "BP_Delilah_Balsa",
                        "BP_Delilah_Katsura",
                        "BP_Delilah_CherryBlossom",
                        "BP_CherryBlossom",
                        "BP_Delilah_Wisteria",
                        "BP_Juno_TCET_BonsaiTree_A",
                        "BP_Juno_TCET_DeadBonsaiTree",
                        "BP_Delilah_Bamboo",
                        "SM_Delilah_Balsa",
                        "SM_Delilah_Katsura",
                        "SM_CherryBlossom",
                        "SM_Hermes_CherryBlossom"
                    }
                    : new[]
                    {
                        "BP_Hera_BlackPine_B",
                        "BP_Hera_Tree_Willow_SlurpForest_A_A",
                        "BP_Hera_Pine_Large_A_A_Boreal",
                        "BP_Hera_LargeOak_Tree_A_A",
                        "BP_Hera_MediumAlder_Tree_A_A",
                        "BP_Hera_Umbrella_Tree_A_A",
                        "BP_Hera_Tree_Alder_Autumn_A_A",
                        "BP_Hera_Pine_Small_A_A",
                        "SM_Hera_BlackPine_B",
                        "SM_Hera_LargeOak_Tree_A_A",
                        "SM_Hera_MediumAlder_Tree_A_A",
                        "SM_Hera_Umbrella_Tree_A_A",
                        "SM_Pine1"
                    };

            var pickedAssets = new List<string>();
            var seenBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pat in candidatePatterns)
            {
                var matches = allKeys
                    .Where(k => k.Contains(pat, StringComparison.OrdinalIgnoreCase)
                                && !k.Contains("_Impostor", StringComparison.OrdinalIgnoreCase)
                                && !k.Contains("/Textures/", StringComparison.OrdinalIgnoreCase)
                                && !k.Contains("/Materials/", StringComparison.OrdinalIgnoreCase)
                                && (k.Contains("/BP_", StringComparison.OrdinalIgnoreCase) || k.Contains("/SM_", StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(k => k.Contains("/BP_", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(k => k.Length)
                    .Take(string.IsNullOrWhiteSpace(assetFilter) ? 2 : 8);
                foreach (var m in matches)
                {
                    var fn = Path.GetFileNameWithoutExtension(m);
                    var norm = fn.StartsWith("BP_", StringComparison.OrdinalIgnoreCase) ? fn[3..]
                             : fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase) ? fn[3..] : fn;
                    if (seenBases.Add(norm))
                    {
                        pickedAssets.Add(m[..^7]);
                        if (pickedAssets.Count >= 14) break;
                    }
                }
                if (pickedAssets.Count >= 14) break;
            }

            GLog($"Picked {pickedAssets.Count} tree/asset entries.");

            var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            exportMeta.WorldFlags = EWorldFlags.Actors;
            var galleryExport = new MeshExport($"TreeGallery_{mapTag}", new UObject(), [], EExportType.World, exportMeta, null);

            const int cols = 4;
            const float colSpacingCm = 2400f; // 24m between columns
            const float rowSpacingCm = 2600f; // 26m between rows
            const float impOffsetCm = 950f;   // 9.5m between LOD0 (left) and Impostor (right)

            var placedCount = 0;
            foreach (var assetPath in pickedAssets)
            {
                var pkg = await provider.LoadPackageAsync(assetPath);
                if (pkg is null) continue;
                global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh? smObj = null;
                FLinearColor? cdoColor1 = null;
                FLinearColor? cdoColor2 = null;
                var overrideMats = new List<ExportMaterial>();

                // Direct StaticMesh or Blueprint CDO
                smObj = pkg.ExportsLazy.Select(e => e.Value).OfType<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>().FirstOrDefault();
                if (smObj is null)
                {
                    var bpCdo = pkg.ExportsLazy.Select(e => e.Value)
                        .FirstOrDefault(v => v.Name.StartsWith("Default__", StringComparison.OrdinalIgnoreCase));
                    if (bpCdo is not null)
                    {
                        UObject? curCdo = bpCdo;
                        var cdoDepth = 0;
                        while (curCdo is not null && cdoDepth++ < 8 && (cdoColor1 is null || cdoColor2 is null))
                        {
                            if (cdoColor1 is null && curCdo.TryGetValue(out FLinearColor c1, "Color")) cdoColor1 = c1;
                            if (cdoColor2 is null && curCdo.TryGetValue(out FLinearColor c2, "Color_2")) cdoColor2 = c2;
                            curCdo = curCdo.Template?.Load();
                        }
                        var smc = bpCdo.GetOrDefault<UObject?>("StaticMeshComponent")
                                  ?? pkg.ExportsLazy.Select(e => e.Value).FirstOrDefault(v => v.ExportType.Contains("StaticMeshComponent", StringComparison.OrdinalIgnoreCase));
                        if (smc is not null)
                        {
                            var smRef = smc.GetOrDefault<FPackageIndex?>("StaticMesh");
                            if (smRef is { IsNull: false })
                                smObj = smRef.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                            if (smc.TryGetValue(out FPackageIndex[] ovMats, "OverrideMaterials"))
                            {
                                for (var oi = 0; oi < ovMats.Length; oi++)
                                {
                                    if (ovMats[oi] is { IsNull: false } om && om.Load() is UMaterialInterface umi)
                                        overrideMats.Add(new ExportMaterial { Name = umi.Name, Slot = oi, Path = umi.GetPathName(), SourceMaterial = umi });
                                }
                            }
                        }
                    }
                }

                if (smObj is null)
                {
                    GLog($"  [SKIP] {Path.GetFileName(assetPath)}: no UStaticMesh resolved");
                    continue;
                }

                var col = placedCount % cols;
                var row = placedCount / cols;
                var basePos = new FVector(col * colSpacingCm, row * rowSpacingCm, 0f);

                var slotMats = smObj.Materials?.Select((m, idx) => $"[{idx}]={m?.ResolvedObject?.Name.Text}").ToArray() ?? [];
                var ovStr = overrideMats.Count > 0 ? string.Join(", ", overrideMats.Select(o => $"[{o.Slot}]={o.Name}")) : "none";
                GLog($"  [{placedCount}] {Path.GetFileName(assetPath)} -> SM={smObj.Name} | CDO_Col={cdoColor1} CDO_Col2={cdoColor2} | Slots=[{string.Join(", ", slotMats)}] | Ov=[{ovStr}]");

                if (smObj.Materials is not null)
                {
                    var dummyMasters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (var mi = 0; mi < smObj.Materials.Length; mi++)
                    {
                        var mPath = overrideMats.FirstOrDefault(o => o.Slot == mi)?.Path ?? smObj.Materials[mi]?.ResolvedObject?.GetPathName();
                        if (string.IsNullOrWhiteSpace(mPath)) continue;
                        await InspectMaterialChainForForensicsAsync(mPath, dummyMasters, GLog);
                        if (await provider.SafeLoadPackageObjectAsync<UMaterialInterface>(mPath.Split('.')[0]) is UMaterialInstanceConstant uMic)
                        {
                            var isLeafOrImp = mPath.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                                              || mPath.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                                              || mPath.Contains("Impostor", StringComparison.OrdinalIgnoreCase)
                                              || mPath.Contains("Banyan", StringComparison.OrdinalIgnoreCase)
                                              || mPath.Contains("Palm", StringComparison.OrdinalIgnoreCase)
                                              || mPath.Contains("Banana", StringComparison.OrdinalIgnoreCase)
                                              || mPath.Contains("Pine", StringComparison.OrdinalIgnoreCase);
                            if (isLeafOrImp)
                            {
                                var tp = uMic.TextureParameterValues.FirstOrDefault(t =>
                                    (t.ParameterInfo?.Name.Text?.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) == true)
                                    || (t.ParameterInfo?.Name.Text?.Contains("BaseColor", StringComparison.OrdinalIgnoreCase) == true));
                                if (tp?.ParameterValue?.Load<UTexture2D>() is { } dTex)
                                {
                                    var decD = dTex.Decode();
                                    using var bmpD = decD?.ToSkBitmap();
                                    if (bmpD is not null)
                                    {
                                        var rs = new List<float>(); var gs = new List<float>(); var bs = new List<float>();
                                        var stepP = Math.Max(1, bmpD.Width / 128);
                                        for (var py = 0; py < bmpD.Height; py += stepP)
                                        for (var px = 0; px < bmpD.Width; px += stepP)
                                        {
                                            var cpx = bmpD.GetPixel(px, py);
                                            if (cpx.Alpha < 96) continue;
                                            var mr = cpx.Red / 255f; var mg = cpx.Green / 255f; var mb = cpx.Blue / 255f;
                                            if (mr + mg + mb < 0.06f) continue;
                                            rs.Add(mr); gs.Add(mg); bs.Add(mb);
                                        }
                                        if (rs.Count > 0)
                                        {
                                            rs.Sort(); gs.Sort(); bs.Sort();
                                            var mid = rs.Count / 2;
                                            var p90 = (int)(rs.Count * 0.9f);
                                            GLog($"      TexPixels '{dTex.Name}' (SRGB={dTex.SRGB}): N={rs.Count} P50=({rs[mid]:0.00},{gs[mid]:0.00},{bs[mid]:0.00}) P90=({rs[p90]:0.00},{gs[p90]:0.00},{bs[p90]:0.00})");
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                var smPath = smObj.GetPathName();

                // Left: LOD0 Detail
                var lod0Mesh = new ExportMesh
                {
                    Name = $"TG_{placedCount}_{smObj.Name}_LOD0",
                    Path = smPath,
                    SourceMesh = smObj,
                    Location = basePos,
                    Rotation = FRotator.ZeroRotator,
                    Scale = FVector.OneVector,
                    CustomPrimitiveColor = cdoColor1,
                    CustomPrimitiveColor2 = cdoColor2,
                    IsImpostorOnlyProxy = false
                };
                if (overrideMats.Count > 0) lod0Mesh.OverrideMaterials.AddRange(overrideMats);
                galleryExport.Meshes.Add(lod0Mesh);

                // Right: Octahedral Impostor
                var impMesh = new ExportMesh
                {
                    Name = $"TG_{placedCount}_{smObj.Name}_IMP",
                    Path = smPath,
                    SourceMesh = smObj,
                    Location = new FVector(basePos.X + impOffsetCm, basePos.Y, basePos.Z),
                    Rotation = FRotator.ZeroRotator,
                    Scale = FVector.OneVector,
                    CustomPrimitiveColor = cdoColor1,
                    CustomPrimitiveColor2 = cdoColor2,
                    IsImpostorOnlyProxy = true
                };
                if (overrideMats.Count > 0) impMesh.OverrideMaterials.AddRange(overrideMats);
                galleryExport.Meshes.Add(impMesh);

                placedCount++;
            }

            if (isDelilah)
            {
                GLog("\n--- DELILAH TURTLE & PROBLEM TREE ASSET CHECK ---");
                foreach (var kw in new[] { "BP_FirePetal_TurtleHead", "BP_TurtleHead_HlodProxy", "SM_Turtle", "OpaqueCanopy" })
                {
                    var hit = allKeys.FirstOrDefault(k => k.Contains(kw, StringComparison.OrdinalIgnoreCase));
                    if (hit is null) { GLog($"  {kw}: not found in Files"); continue; }
                    var pkg = await provider.LoadPackageAsync(hit[..^7]);
                    if (pkg is null) continue;
                    GLog($"  {kw}: {hit}");
                    foreach (var expLazy in pkg.ExportsLazy.Take(24))
                    {
                        var v = expLazy.Value;
                        if (v is null) continue;
                        var smRef = v.GetOrDefault<FPackageIndex?>("StaticMesh") ?? v.GetOrDefault<FPackageIndex?>("SkeletalMesh") ?? v.GetOrDefault<FPackageIndex?>("SkinnedAsset");
                        if (smRef is { IsNull: false })
                            GLog($"    Export {v.Name} ({v.ExportType}) -> Mesh={smRef.ResolvedObject?.GetPathName()}");
                    }
                }
            }

            if (!isDelilah && string.Equals(assetFilter, "bugs", StringComparison.OrdinalIgnoreCase))
            {
                GLog("\n--- VEGA MEGAWALL HLOD CELL FORENSICS ---");
                await MapVM.Initialize();
                for (var wi = 0; wi < 60 && (MapVM.IsLoading || MapVM.Maps.Count == 0); wi++) await Task.Delay(150);
                var vMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains("Vega_Terrain", StringComparison.OrdinalIgnoreCase));
                if (vMap is not null)
                {
                    await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = vMap);
                    for (var wi = 0; wi < 120 && (MapVM.IsLoading || !vMap.DataLoaded); wi++) await Task.Delay(100);
                    var cellCands = new List<WorldPartitionGridMap>();
                    var seenHlodPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var g in vMap.Grids)
                    {
                        foreach (var hm in g.HlodMaps)
                        {
                            if (!seenHlodPaths.Add(hm.Path)) continue;
                            var bMinX = hm.CellBounds.Min.X * 0.01f;
                            var bMaxX = hm.CellBounds.Max.X * 0.01f;
                            var bMinY = hm.CellBounds.Min.Y * 0.01f;
                            var bMaxY = hm.CellBounds.Max.Y * 0.01f;
                            var inMegaWallArea = bMaxX >= 500f && bMinX <= 1150f && bMaxY >= -650f && bMinY <= -100f;
                            var inSnowArea = bMaxX >= 100f && bMinX <= 320f && bMaxY >= -680f && bMinY <= -480f;
                            if (inMegaWallArea || inSnowArea)
                                cellCands.Add(hm);
                        }
                        foreach (var dm in g.Maps)
                        {
                            if (!seenHlodPaths.Add(dm.Path)) continue;
                            var bMinX = dm.CellBounds.Min.X * 0.01f;
                            var bMaxX = dm.CellBounds.Max.X * 0.01f;
                            var bMinY = dm.CellBounds.Min.Y * 0.01f;
                            var bMaxY = dm.CellBounds.Max.Y * 0.01f;
                            var inSnowPine = dm.HierarchicalLevel == 0 && bMaxX >= 150f && bMinX <= 260f && bMaxY >= -640f && bMinY <= -520f;
                            if (inSnowPine)
                                cellCands.Add(dm);
                        }
                    }
                    // Prioritize HLOD L1 and MainGrid L0 first so HlodLvl=2 doesn't crowd them out
                    var orderedCands = cellCands
                        .OrderBy(c => c.HlodLevel)
                        .ThenBy(c => c.HierarchicalLevel)
                        .Take(64)
                        .ToList();
                    GLog($"  Scanning {orderedCands.Count}/{cellCands.Count} Vega MegaWall/Snow cells...");
                    foreach (var hm in orderedCands)
                    {
                        var cPkg = await provider.LoadPackageAsync(hm.Path);
                        if (cPkg is null) continue;
                        var cellMatched = false;
                        foreach (var expLazy in cPkg.ExportsLazy)
                        {
                            var exp = expLazy.Value;
                            if (exp is null) continue;
                            var outerName = exp.Outer?.Name.Text ?? "-";
                            var isSnowPine = outerName.Contains("Boreal", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Boreal", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Pine", StringComparison.OrdinalIgnoreCase);
                            var smComp = exp.GetOrDefault<UObject?>("StaticMeshComponent")
                                ?? (exp.ExportType.Contains("StaticMeshComponent", StringComparison.OrdinalIgnoreCase) ? exp : null);
                            if (smComp is null)
                            {
                                if (isSnowPine && (exp.TryGetValue(out FPackageIndex[] bpOv, "OverrideMaterials") || exp.ExportType.Contains("Pine", StringComparison.OrdinalIgnoreCase)))
                                {
                                    var ovStr = bpOv != null ? string.Join(",", bpOv.Select((o, oi) => $"[{oi}]={o?.ResolvedObject?.Name.Text}")) : "-";
                                    GLog($"  [Cell HlodLvl={hm.HlodLevel}] BP={exp.Name} ({exp.ExportType}) Ov=[{ovStr}]");
                                }
                                continue;
                            }
                            var sm = smComp.GetOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh?>("StaticMesh");
                            var sn = sm?.Name ?? "-";
                            var m0 = sm?.Materials?.FirstOrDefault()?.ResolvedObject?.Name.Text ?? "-";
                            var isMegaWall = sn.Contains("LargeIndestructible", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("MegaWall", StringComparison.OrdinalIgnoreCase)
                                || m0.Contains("MegaWall", StringComparison.OrdinalIgnoreCase);
                            if (isMegaWall || isSnowPine)
                            {
                                if (!cellMatched)
                                {
                                    cellMatched = true;
                                    GLog($"  CELL '{hm.Name}' HlodLvl={hm.HlodLevel} HierLvl={hm.HierarchicalLevel} Bounds=({hm.CellBounds.Min.X*0.01f:0},{hm.CellBounds.Min.Y*0.01f:0})..({hm.CellBounds.Max.X*0.01f:0},{hm.CellBounds.Max.Y*0.01f:0})");
                                }
                                var box = sm?.RenderData?.Bounds is { } rb ? rb.BoxExtent * 0.01f : FVector.ZeroVector;
                                var loc = smComp.GetOrDefault("RelativeLocation", FVector.ZeroVector) * 0.01f;
                                var sc = smComp.GetOrDefault("RelativeScale3D", FVector.OneVector);
                                var ov = smComp.TryGetValue(out FPackageIndex[] ovArr, "OverrideMaterials")
                                    ? string.Join(",", ovArr.Select((o, oi) => $"[{oi}]={o?.ResolvedObject?.Name.Text}"))
                                    : "-";
                                var cpdD = smComp.TryGetValue(out FStructFallback cFb, "CustomPrimitiveData") && cFb.TryGetValue(out float[] cAr, "Data")
                                    ? string.Join(",", cAr.Take(6).Select(f => f.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))
                                    : "-";
                                var inv = System.Globalization.CultureInfo.InvariantCulture;
                                GLog($"    Outer={outerName} Actor={exp.Name} SM={sn} Mat0={m0} Ov=[{ov}] CPD=[{cpdD}] Pos=({loc.X.ToString("0.0", inv)},{loc.Z.ToString("0.0", inv)},{loc.Y.ToString("0.0", inv)}) Ext=({box.X.ToString("0.0", inv)},{box.Z.ToString("0.0", inv)},{box.Y.ToString("0.0", inv)})");
                            }
                        }
                    }
                }
            }

            TextureCache.ResetStats();
            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await viewer.WindowModel.BeginStreamingWorldLoadAsync(1, null);
            await viewer.WindowModel.AppendStreamingWorldChunkAsync([galleryExport], 1, 1);
            await viewer.WindowModel.FinishStreamingWorldLoadAsync(1);

            var vm = viewer.WindowModel;
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.UseTextures = true;
                vm.IncludeHlods = true;
                vm.EnableAlphaMask = true;
                vm.EnableSubsurface = true;
                vm.EnableShadows = true;
                vm.EnableFog = false;
            });
            for (var i = 0; i < 400 && vm.IsLoading; i++)
                await Task.Delay(100);
            await Task.Delay(350);

            var rows = Math.Max(1, (placedCount + cols - 1) / cols);
            var centerX = (Math.Min(placedCount, cols) - 1) * (colSpacingCm * 0.01f) * 0.5f + 4.75f;
            var centerZ = (rows - 1) * (rowSpacingCm * 0.01f) * 0.5f;
            var camX = centerX;
            var camY = 38f + rows * 10f;
            var camZ = centerZ - 48f - rows * 14f;

            if (vm.Context is not null)
            {
                // Render Normal PBR
                await TaskService.RunDispatcherAsync(() => vm.EnableCelShading = false);
                vm.Context.EnqueueCommand(() =>
                {
                    if (vm.Scene is not null)
                        vm.Scene.RenderSettings.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
                    if (vm.Scene?.ActiveCamera is { } cam)
                        ApplyCameraPose(cam, camX, camY, camZ, 90f, -28f);
                });
                await Task.Delay(300);
                var (normalRgba, nw, nh) = await vm.Context.CaptureFramebufferAsync();
                var normalPath = Path.Combine(outDir, $"tree_gallery_{mapTag}_normal.jpg");
                SaveRgbaJpg(normalRgba, nw, nh, normalPath, 90);

                // Render Cel-Shaded
                await TaskService.RunDispatcherAsync(() => vm.EnableCelShading = true);
                vm.Context.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                        ApplyCameraPose(cam, camX, camY, camZ, 90f, -28f);
                });
                await Task.Delay(300);
                var (celRgba, cw, ch) = await vm.Context.CaptureFramebufferAsync();
                var celPath = Path.Combine(outDir, $"tree_gallery_{mapTag}_cel.jpg");
                SaveRgbaJpg(celRgba, cw, ch, celPath, 90);
            }

            if (vm.PreviewRoot is not null)
            {
                GLog("\n--- LOADED LIVE TREE RENDER MATERIALS ---");
                foreach (var act in CollectAllSceneActors(vm.PreviewRoot))
                {
                    foreach (var mc in act.Components.OfType<MeshComponent>())
                    {
                        if (mc.Renderer is not StaticMeshRenderer smr) continue;
                        GLog($"  {act.Name} (ImpOnly={mc.IsImpostorOnly}):");
                        for (var mi = 0; mi < smr.Materials.Length; mi++)
                        {
                            var rm = smr.Materials[mi];
                            GLog($"    Mat[{mi}]: Src={rm.SourceName} Masked={rm.IsMasked} Imp={rm.IsImpostor} ImpSrgb={rm.ImpostorBaseColorIsSrgb} AcceptsCPD={rm.AcceptsCustomPrimitiveColor} PreCol={!(rm.Diffuse[0]?.IsLowSaturation ?? true)} DiffTex='{rm.DiffuseTexName}' Diff0=({rm.Diffuse[0]?.Width}x{rm.Diffuse[0]?.Height}) Tint=({rm.BaseColorTint.X:0.00},{rm.BaseColorTint.Y:0.00},{rm.BaseColorTint.Z:0.00}) Explicit={rm.HasExplicitMaterialLeafColor}");
                        }
                    }
                }
            }

            GLog($"Gallery rendered: Placed={placedCount} | FailedTex={TextureCache.FailedTextureLoads} | PeakRAM={GetRamMb()} MB");
            AtomicWriteText(Path.Combine(outDir, $"tree_gallery_{mapTag}_report.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[TREE_GALLERY] Failed");
            AtomicWriteText(Path.Combine(outDir, "tree_gallery_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunSkinsScopeAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        void SLog(string line)
        {
            sb.AppendLine(line);
            Log.Information("[SKINS_TEST] {Line}", line);
        }

        try
        {
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized");
            var allCharPaths = provider.Files.Keys
                .Where(k => k.Contains("/Athena/Items/Cosmetics/Characters/", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("/CID_", StringComparison.OrdinalIgnoreCase) || k.Contains("/Character_", StringComparison.OrdinalIgnoreCase))
                            && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();

            SLog($"Discovered {allCharPaths.Count} character cosmetic assets");

            var picked = new List<(string Label, string Path, UObject Asset, FortnitePorting.Exporting.Styles.ExportStyleBase[] Styles)>();
            var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            async Task TryPickByKeywords(string label, string[] keywords, bool requireVariantStyle = false, bool requireHat = false)
            {
                var scanned = 0;
                foreach (var p in allCharPaths)
                {
                    if (usedPaths.Contains(p)) continue;
                    var fname = Path.GetFileNameWithoutExtension(p);
                    if (keywords.Length > 0 && !keywords.Any(kw => fname.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (scanned++ > 80) break;

                    try
                    {
                        var pkgPath = p[..^".uasset".Length];
                        var obj = await provider.SafeLoadPackageObjectAsync(pkgPath);
                        if (obj is null) continue;
                        var parts = obj.GetOrDefault("BaseCharacterParts", Array.Empty<UObject>());
                        if (parts.Length == 0 && obj.TryGetValue(out UObject heroDef, "HeroDefinition")
                            && heroDef.TryGetValue(out UObject[] specs, "Specializations") && specs.Length > 0)
                        {
                            parts = specs[0].GetOrDefault("CharacterParts", Array.Empty<UObject>());
                        }
                        if (parts.Length < 2) continue;

                        if (requireHat && !parts.Any(pt => pt.Name.Contains("Hat", StringComparison.OrdinalIgnoreCase)
                                                          || pt.GetOrDefault<FName>("CharacterPartType").Text.Contains("Hat", StringComparison.OrdinalIgnoreCase)))
                            continue;

                        FortnitePorting.Exporting.Styles.ExportStyleBase[] styles = [];
                        if (requireVariantStyle)
                        {
                            var variants = obj.GetOrDefault("ItemVariants", Array.Empty<UObject>());
                            foreach (var v in variants)
                            {
                                var opts = v.GetOrDefault("PartOptions", Array.Empty<FStructFallback>());
                                if (opts.Length < 2)
                                    opts = v.GetOrDefault("MaterialOptions", Array.Empty<FStructFallback>());
                                if (opts.Length < 2)
                                    opts = v.GetOrDefault("GenericTagOptions", Array.Empty<FStructFallback>());
                                if (opts.Length >= 2)
                                {
                                    styles = [new FortnitePorting.Exporting.Styles.ExportStructStyle { StyleData = opts[1] }];
                                    break;
                                }
                            }
                            if (styles.Length == 0) continue;
                        }

                        usedPaths.Add(p);
                        picked.Add((label, fname, obj, styles));
                        return;
                    }
                    catch { }
                }
            }

            await TryPickByKeywords("1_Ruby", ["StreetFashionRed"]);
            if (picked.Count == 0)
                await TryPickByKeywords("1_Ruby", ["Ruby"]);
            await TryPickByKeywords("2_HairModern", ["Jules", "Aura", "Headhunter", "Rio", "Evelynn", "Haze", "Skye"]);
            await TryPickByKeywords("3_Glasses", ["Maven", "Summer", "Shade", "Lynx", "Brite", "Sun", "Vix", "Midas"]);
            await TryPickByKeywords("4_AnimeCel", ["Lexa", "Erisa", "Mae", "Cel", "Anime", "Toon", "Goku", "Naruto"]);
            await TryPickByKeywords("5_TechSRM", ["Omega", "Drift", "Cyber", "Robot", "Knight", "Neon"]);
            await TryPickByKeywords("6_VariantHat", [], requireVariantStyle: true);

            if (picked.Count == 0)
                throw new InvalidOperationException("No AthenaCharacter assets could be loaded from active profile");

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            var vm = viewer.WindowModel;
            var viewerMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);

            var panelFiles = new List<(string Label, string File)>();
            foreach (var (label, fname, cidObj, styles) in picked)
            {
                TextureCache.ResetStats();
                var sw = Stopwatch.StartNew();
                var session = new FortnitePorting.Exporting.ExportSession(viewerMeta);
                var baseExp = session.CreateExport(fname, cidObj, EExportType.Outfit, styles, null);
                if (baseExp is not MeshExport meshExp)
                {
                    SLog($"[SKIP] {label} ({fname}): CreateExport returned {baseExp?.GetType().Name ?? "null"}");
                    continue;
                }
                var partsCount = meshExp.Meshes.Count;

                await TaskService.RunDispatcherAsync(() => vm.LoadExports([meshExp]));
                await Task.Delay(250);
                for (var w = 0; w < 240 && vm.IsLoading; w++)
                    await Task.Delay(100);
                await Task.Delay(2000);

                // Place camera in a crisp 3/4 front portrait view around the character center
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                    {
                        var (center, rad) = vm.Scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()?.GetWorldBounds() ?? (new Vector3(0, 0.9f, 0), 1.0f);
                        var dist = MathF.Max(rad * 2.15f, 2.0f);
                        var yawRad = MathHelper.DegreesToRadians(22f);
                        var camPos = new Vector3(
                            center.X + MathF.Sin(yawRad) * dist,
                            center.Y + rad * 0.12f,
                            center.Z + MathF.Cos(yawRad) * dist);
                        var dir = Vector3.Normalize(center - camPos);
                        var yawDeg = MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X));
                        var pitchDeg = MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)));
                        ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z, yawDeg, pitchDeg);
                    }
                });
                await Task.Delay(400);
                sw.Stop();

                var (rgba, wPx, hPx) = await vm.Context!.CaptureFramebufferAsync();
                var imgPath = Path.Combine(outDir, $"{label}_{fname}.jpg");
                SaveRgbaJpg(rgba, wPx, hPx, imgPath, 90);
                var stats = ComputeImageStatsFromRgba(rgba, wPx, hPx);
                var oStats = vm.LastOutfitStats;

                var facialPosesCount = 0;
                var dynBonesCount = 0;
                foreach (var act in CollectAllSceneActors(vm.PreviewRoot))
                {
                    foreach (var mc in act.Components.OfType<MeshComponent>())
                    {
                        if (mc.Renderer is FortnitePorting.Rendering.Renderers.SkeletalMeshRenderer skRenderer)
                        {
                            facialPosesCount += skRenderer.Pose.FacialEvaluator?.PoseCount ?? 0;
                            dynBonesCount += skRenderer.Pose.DynamicBones.DynamicBoneCount;
                        }
                    }
                }

                SLog($"[{(TextureCache.FailedTextureLoads == 0 && vm.TriangleCount > 0 ? "PASS" : "FAIL")}] {label} ({fname}) | Parts={partsCount} | Tris={vm.TriangleCount:N0} | LoadMs={sw.ElapsedMilliseconds} | FailedTex={TextureCache.FailedTextureLoads} | OvParams={oStats.OverrideParamCount} | Morphs={oStats.MorphsApplied} | Sockets={oStats.SocketAttachments} | FacialPoses={facialPosesCount} | DynBones={dynBonesCount} | MeanLuma={stats.MeanLuma:0.000} | White={stats.WhitePct:0.00}%");
                foreach (var act in CollectAllSceneActors(vm.PreviewRoot))
                {
                    foreach (var mc in act.Components.OfType<MeshComponent>())
                    {
                        if (mc.Renderer is FortnitePorting.Rendering.Renderers.SkeletalMeshRenderer skRenderer)
                        {
                            for (var mi = 0; mi < skRenderer.Materials.Length; mi++)
                            {
                                var m = skRenderer.Materials[mi];
                                var hasDiff = m.Diffuse[0] is not null && !ReferenceEquals(m.Diffuse[0], FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value);
                                var hasNorm = m.Normals[0] is not null && !ReferenceEquals(m.Normals[0], FortnitePorting.Rendering.Materials.Material.DefaultNormal.Value);
                                var hasSpec = m.SpecularMasks[0] is not null && !ReferenceEquals(m.SpecularMasks[0], FortnitePorting.Rendering.Materials.Material.DefaultSpecular.Value);
                                var hasEm = m.Emissive is not null;
                                var diffRes = m.Diffuse[0] is { } dt ? $"{dt.Width}x{dt.Height}" : "0x0";
                                SLog($"    [{act.Name}#{mi}] Mat='{m.SourceName}' Base='{m.BaseMaterialName}' Diff='{m.DiffuseTexName}'({diffRes}) M='{m.MaterialMaskTexName}' Skin=({m.SkinColor.X:0.00},{m.SkinColor.Y:0.00},{m.SkinColor.Z:0.00},{m.SkinColor.W:0.00}) Layout={m.SpecularMaskLayout} SRM={m.SwizzleRoughnessToGreen} Rough=({m.RoughnessMin:0.00},{m.RoughnessMax:0.00}) Mask={m.IsMasked} Trans={m.IsTranslucent} 2S={m.IsTwoSided} Proxy={m.IsShadowProxy} Unlit={m.IsUnlit} D={hasDiff} N={hasNorm} S={hasSpec} E={hasEm} Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00})");
                            }
                        }
                    }
                }
                if (label.StartsWith("1_Ruby", StringComparison.OrdinalIgnoreCase))
                {
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            var (center, rad) = vm.Scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()?.GetWorldBounds() ?? (new Vector3(0, 0.9f, 0), 1.0f);
                            var headTarget = new Vector3(center.X, center.Y + rad * 0.62f, center.Z);
                            var camPos = new Vector3(headTarget.X + 0.14f, headTarget.Y + 0.03f, headTarget.Z + 0.56f);
                            var dir = Vector3.Normalize(headTarget - camPos);
                            var yawDeg = MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X));
                            var pitchDeg = MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)));
                            ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z, yawDeg, pitchDeg);
                        }
                    });
                    await Task.Delay(400);
                    var (fRgba, fw, fh) = await vm.Context!.CaptureFramebufferAsync();
                    var facePath = Path.Combine(outDir, "1_Ruby_FaceClose.jpg");
                    SaveRgbaJpg(fRgba, fw, fh, facePath, 92);
                    SLog($"  Saved Ruby face close-up: {facePath}");

                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            var (center, rad) = vm.Scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()?.GetWorldBounds() ?? (new Vector3(0, 0.9f, 0), 1.0f);
                            var midTarget = new Vector3(center.X, center.Y + rad * 0.25f, center.Z);
                            var camPos = new Vector3(midTarget.X + 0.35f, midTarget.Y + 0.08f, midTarget.Z + 1.15f);
                            var dir = Vector3.Normalize(midTarget - camPos);
                            var yawDeg = MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X));
                            var pitchDeg = MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)));
                            ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z, yawDeg, pitchDeg);
                        }
                    });
                    await Task.Delay(400);
                    var (mRgba, mw, mh) = await vm.Context!.CaptureFramebufferAsync();
                    var midPath = Path.Combine(outDir, "1_Ruby_MidClose.jpg");
                    SaveRgbaJpg(mRgba, mw, mh, midPath, 92);
                    SLog($"  Saved Ruby mid close-up: {midPath}");
                }
                panelFiles.Add(($"{label}: {fname}", imgPath));
            }

            if (panelFiles.Count > 0)
            {
                var cols = Math.Min(3, panelFiles.Count);
                var rows = (panelFiles.Count + cols - 1) / cols;
                const int pw = 800;
                const int ph = 450;
                using var sheet = new SKBitmap(cols * pw, rows * ph);
                using var canvas = new SKCanvas(sheet);
                canvas.Clear(new SKColor(18, 18, 22));
                using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                using var font = new SKFont(SKTypeface.Default, 18);
                using var bgPaint = new SKPaint { Color = new SKColor(0, 0, 0, 185) };

                for (var idx = 0; idx < panelFiles.Count; idx++)
                {
                    var (title, file) = panelFiles[idx];
                    using var src = SKBitmap.Decode(file);
                    if (src is null) continue;
                    var cx = (idx % cols) * pw;
                    var cy = (idx / cols) * ph;
                    canvas.DrawBitmap(src, new SKRect(cx, cy, cx + pw, cy + ph));
                    canvas.DrawRect(cx, cy, pw, 28, bgPaint);
                    canvas.DrawText(title, cx + 10, cy + 20, font, paint);
                }
                var sheetPath = Path.Combine(outDir, "skins_contact_sheet.jpg");
                using var skImg = SKImage.FromBitmap(sheet);
                using var enc = skImg.Encode(SKEncodedImageFormat.Jpeg, 93);
                File.WriteAllBytes(sheetPath, enc.ToArray());
                SLog($"Saved contact sheet: {sheetPath}");
            }

            AtomicWriteText(Path.Combine(outDir, "log_skins.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[SKINS_TEST] Failed");
            AtomicWriteText(Path.Combine(outDir, "log_skins_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunVehiclesScopeAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        void VLog(string line)
        {
            sb.AppendLine(line);
            Log.Information("[VEHICLES_TEST] {Line}", line);
        }

        try
        {
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized");
            var allKeys = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .ToList();

            string? PickVehicleAsset(string[] keywords)
            {
                bool IsVehicleDefPath(string k) =>
                    (k.Contains("VehicleCosmetics", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("DelMar", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("VPID_", StringComparison.OrdinalIgnoreCase))
                    && !k.Contains("/Characters/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Textures/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Materials/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Audio/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/VFX/", StringComparison.OrdinalIgnoreCase);

                foreach (var kw in keywords)
                {
                    var hit = allKeys.FirstOrDefault(k =>
                        IsVehicleDefPath(k)
                        && k.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("Body", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("CarBody", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("VCID_", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("VPID_", StringComparison.OrdinalIgnoreCase)));
                    if (hit is not null) return hit;
                }
                return null;
            }

            var valhallaPath = PickVehicleAsset(["Valhalla", "AstonMartin", "Aston"]);
            if (valhallaPath is null)
            {
                var bodyCandidates = allKeys.Where(k =>
                    (k.Contains("VehicleCosmetics", StringComparison.OrdinalIgnoreCase) || k.Contains("DelMar", StringComparison.OrdinalIgnoreCase))
                    && !k.Contains("/Characters/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Textures/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Materials/", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("/VCID_Body_", StringComparison.OrdinalIgnoreCase) || k.Contains("/CarBody_", StringComparison.OrdinalIgnoreCase) || k.Contains("/VPID_", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                string? astonFallback = null;
                foreach (var cand in bodyCandidates)
                {
                    try
                    {
                        var o = await provider.SafeLoadPackageObjectAsync(cand[..^".uasset".Length]);
                        if (o is null) continue;
                        var itemName = o.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.i18N.FText?>("ItemName")?.Text
                                       ?? o.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.i18N.FText?>("DisplayName")?.Text
                                       ?? string.Empty;
                        if (itemName.Contains("Valhalla", StringComparison.OrdinalIgnoreCase))
                        {
                            valhallaPath = cand;
                            VLog($"Matched by DisplayName '{itemName}': {cand}");
                            break;
                        }
                        if (astonFallback is null && (itemName.Contains("Aston", StringComparison.OrdinalIgnoreCase) || itemName.Contains("007", StringComparison.OrdinalIgnoreCase)))
                        {
                            astonFallback = cand;
                            VLog($"Aston/007 candidate '{itemName}': {cand}");
                        }
                    }
                    catch { }
                }
                valhallaPath ??= astonFallback ?? bodyCandidates.FirstOrDefault();
            }
            if (valhallaPath is null)
                throw new InvalidOperationException("Could not find Aston Martin Valhalla or VehicleCosmetics body asset");
            VLog($"Selected vehicle asset: {valhallaPath}");

            var pkgPath = valhallaPath[..^".uasset".Length];
            var assetObj = await provider.SafeLoadPackageObjectAsync(pkgPath)
                ?? throw new InvalidOperationException($"Failed to load vehicle asset {pkgPath}");
            var fname = Path.GetFileNameWithoutExtension(valhallaPath);

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            var vm = viewer.WindowModel;
            var viewerMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);

            TextureCache.ResetStats();
            var sw = Stopwatch.StartNew();
            var session = new FortnitePorting.Exporting.ExportSession(viewerMeta);
            var baseExp = session.CreateExport(fname, assetObj, EExportType.Vehicle, [], null);
            if (baseExp is not MeshExport meshExp)
                throw new InvalidOperationException($"CreateExport returned {baseExp?.GetType().Name ?? "null"}");

            await TaskService.RunDispatcherAsync(() => vm.LoadExports([meshExp]));
            await Task.Delay(250);
            for (var w = 0; w < 240 && vm.IsLoading; w++)
                await Task.Delay(100);
            await Task.Delay(2000);

            Vector3 boundsCenter = Vector3.Zero;
            float boundsRad = 2.5f;
            vm.Context?.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam)
                {
                    (boundsCenter, boundsRad) = vm.Scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()?.GetWorldBounds() ?? (new Vector3(0, 0.7f, 0), 2.5f);
                    var dist = MathF.Max(boundsRad * 1.95f, 3.6f);
                    var yawRad = MathHelper.DegreesToRadians(38f);
                    var camPos = new Vector3(
                        boundsCenter.X + MathF.Sin(yawRad) * dist,
                        boundsCenter.Y + boundsRad * 0.42f,
                        boundsCenter.Z + MathF.Cos(yawRad) * dist);
                    var dir = Vector3.Normalize(boundsCenter - camPos);
                    ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z,
                        MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X)),
                        MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f))));
                }
            });
            await Task.Delay(450);
            sw.Stop();

            var (extRgba, ew, eh) = await vm.Context!.CaptureFramebufferAsync();
            var extPath = Path.Combine(outDir, "1_Valhalla_Exterior.jpg");
            SaveRgbaJpg(extRgba, ew, eh, extPath, 92);
            var extStats = ComputeImageStatsFromRgba(extRgba, ew, eh);
            VLog($"[EXTERIOR] {fname} | Tris={vm.TriangleCount:N0} | LoadMs={sw.ElapsedMilliseconds} | FailedTex={TextureCache.FailedTextureLoads} | MeanLuma={extStats.MeanLuma:0.000} | White={extStats.WhitePct:0.00}% | Bounds=({boundsCenter.X:0.00},{boundsCenter.Y:0.00},{boundsCenter.Z:0.00}) R={boundsRad:0.00}");

            // Rear taillights close-up (car faces +X, rear is -X)
            vm.Context?.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam)
                {
                    var target = new Vector3(boundsCenter.X - boundsRad * 0.65f, boundsCenter.Y + 0.12f, boundsCenter.Z);
                    var camPos = new Vector3(boundsCenter.X - boundsRad * 1.45f, boundsCenter.Y + 0.35f, boundsCenter.Z + 0.65f);
                    var dir = Vector3.Normalize(target - camPos);
                    ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z,
                        MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X)),
                        MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f))));
                }
            });
            await Task.Delay(450);
            var (rearRgba, rw, rh) = await vm.Context!.CaptureFramebufferAsync();
            SaveRgbaJpg(rearRgba, rw, rh, Path.Combine(outDir, "2_Valhalla_RearLights.jpg"), 92);

            // Interior cabin close-up (looking forward +X toward steering wheel & dash)
            vm.Context?.EnqueueCommand(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam)
                {
                    var camPos = new Vector3(boundsCenter.X + 0.02f, boundsCenter.Y + 0.24f, boundsCenter.Z - 0.30f);
                    var target = new Vector3(boundsCenter.X + 1.10f, boundsCenter.Y + 0.08f, boundsCenter.Z - 0.18f);
                    var dir = Vector3.Normalize(target - camPos);
                    ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z,
                        MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X)),
                        MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f))));
                }
            });
            await Task.Delay(450);
            var (intRgba, iw, ih) = await vm.Context!.CaptureFramebufferAsync();
            SaveRgbaJpg(intRgba, iw, ih, Path.Combine(outDir, "3_Valhalla_Interior.jpg"), 92);

            var dumpedRaw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var act in CollectAllSceneActors(vm.PreviewRoot))
            {
                foreach (var mc in act.Components.OfType<MeshComponent>())
                {
                    FortnitePorting.Rendering.Materials.Material[] mats = mc.Renderer switch
                    {
                        FortnitePorting.Rendering.Renderers.SkeletalMeshRenderer sk => sk.Materials,
                        FortnitePorting.Rendering.Renderers.StaticMeshRenderer sm => sm.Materials,
                        _ => []
                    };
                    for (var mi = 0; mi < mats.Length; mi++)
                    {
                        var m = mats[mi];
                        VLog($"  [{act.Name}#{mi}] Mat='{m.SourceName}' Base='{m.BaseMaterialName}' Diff='{m.DiffuseTexName}' Spec='{m.SpecularTexName}' Layout={m.SpecularMaskLayout} RealSpec={m.HasRealSpecularMap} Unlit={m.IsUnlit} ScMetal={m.ScalarMetallic:0.00} ScRough={m.ScalarRoughness:0.00} CC=({m.ClearCoatWeight:0.00},{m.ClearCoatRoughness:0.00}) Trans={m.IsTranslucent} Em={(m.Emissive is not null)} EmCol=({m.EmissiveColor.X:0.00},{m.EmissiveColor.Y:0.00},{m.EmissiveColor.Z:0.00}) Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00})");
                    }
                }
            }

            foreach (var em in meshExp.Meshes)
            {
                if (em.Name.Contains("Wheel", StringComparison.OrdinalIgnoreCase) || em.Name.Contains("_fr_", StringComparison.OrdinalIgnoreCase) || em.Name.Contains("_bk_", StringComparison.OrdinalIgnoreCase))
                {
                    VLog($"  [WHEEL] {em.Name} Loc=({em.Location.X:0.0},{em.Location.Y:0.0},{em.Location.Z:0.0}) Scale=({em.Scale.X:0.00},{em.Scale.Y:0.00},{em.Scale.Z:0.00})");
                }
            }

            // Dump raw UE5 parameters on ALL vehicle materials (up to 3 parent MIC levels) for forensic verification
            foreach (var em in meshExp.Meshes)
            {
                if (em.SourceMesh is global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh skMesh)
                {
                    foreach (var matRef in skMesh.Materials)
                    {
                        if (matRef?.TryLoad<UMaterialInstanceConstant>(out var mic) != true || mic is null) continue;
                        if (!dumpedRaw.Add(mic.Name)) continue;
                        UMaterialInstanceConstant? cur = mic;
                        for (var lvl = 0; cur is not null && lvl < 3; lvl++)
                        {
                            VLog($"  [RAW MIC L{lvl}] {cur.Name} (Parent={cur.Parent?.Name})");
                            foreach (var tp in cur.TextureParameterValues)
                                VLog($"    Tex {tp.Name} = {tp.ParameterValue?.ResolvedObject?.Name.Text}");
                            foreach (var vp in cur.VectorParameterValues)
                                VLog($"    Vec {vp.Name} = ({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00},{vp.ParameterValue?.A:0.00})");
                            foreach (var sp in cur.ScalarParameterValues)
                                VLog($"    Scl {sp.Name} = {sp.ParameterValue:0.000}");
                            if (cur.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sws)
                            {
                                foreach (var swParam in sws)
                                    VLog($"    Sw  {swParam.Name} = {swParam.Value}");
                            }
                            cur = cur.Parent?.TryLoad<UMaterialInstanceConstant>(out var pMic) == true ? pMic : null;
                        }
                    }
                }
            }

            AtomicWriteText(Path.Combine(outDir, "log_vehicles.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[VEHICLES_TEST] Failed");
            AtomicWriteText(Path.Combine(outDir, "log_vehicles_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static (double GreenPct, double YellowPct, double OrangePct, double RedWhitePct, double SkyPct, double EstAvgHits) ComputeOverdrawBreakdown(byte[] rgba, int w, int h)
    {
        long total = (long)w * h;
        long green = 0, yellow = 0, orange = 0, redWhite = 0, sky = 0;
        double hitSum = 0.0;
        long hitCount = 0;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var r = rgba[i];
            var g = rgba[i + 1];
            var b = rgba[i + 2];
            // Matches fxaa.frag ViewMode 7 palette:
            // 0 hits: (13, 15, 23)
            // 1 hit:  (25, 184, 61)   green
            // 2 hits: (235, 219, 36)  yellow
            // 3 hits: (250, 117, 20)  orange
            // 4+:     (242, 31, 26) -> (255, 217, 217) red->pink->white
            if (r < 45 && g < 45 && b < 55)
            {
                sky++;
            }
            else if (g > r + 40 && g > b + 40)
            {
                green++;
                hitSum += 1.0;
                hitCount++;
            }
            else if (r > 180 && g > 175 && b < 100)
            {
                yellow++;
                hitSum += 2.0;
                hitCount++;
            }
            else if (r > 190 && g > 75 && g <= 175 && b < 90)
            {
                orange++;
                hitSum += 3.0;
                hitCount++;
            }
            else
            {
                redWhite++;
                var pinkness = Math.Clamp((b - 26) / 191.0, 0.0, 1.0);
                hitSum += 4.0 + pinkness * 6.0;
                hitCount++;
            }
        }
        return (
            green * 100.0 / total,
            yellow * 100.0 / total,
            orange * 100.0 / total,
            redWhite * 100.0 / total,
            sky * 100.0 / total,
            hitCount > 0 ? hitSum / hitCount : 0.0);
    }

    private static async Task RunOverdrawVerifyAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "overdraw_verify");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void OLog(string msg) { sb.AppendLine(msg); Log.Information("[OVERDRAW_VERIFY] {Msg}", msg); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(wantedMap, StringComparison.OrdinalIgnoreCase));
            if (targetMap is null)
            {
                OLog($"Map '{wantedMap}' not found. Available: {string.Join(", ", MapVM.Maps.Select(m => m.MapInfo.Name))}");
                AtomicWriteText(Path.Combine(scopeDir, "overdraw_report.txt"), sb.ToString());
                Environment.Exit(1);
                return;
            }

            // Cameras matching the user's exact Overdraw & Liquid Regret screenshots!
            var cams = new TestCameraSpec[]
            {
                new()
                {
                    Id = "city_overdraw_1",
                    Map = targetMap.MapInfo.Name,
                    X = -575.4, Y = 78.9, Z = 218.5,
                    Yaw = 16.2, Pitch = -15.7,
                    UseTextures = true, ShowWater = true, CelShading = false
                },
                new()
                {
                    Id = "valley_overdraw_2",
                    Map = targetMap.MapInfo.Name,
                    X = -332.6, Y = 145.4, Z = -8.5,
                    Yaw = -59.1, Pitch = -4.8,
                    UseTextures = true, ShowWater = true, CelShading = false
                },
                new()
                {
                    Id = "liquid_regret_farm",
                    Map = targetMap.MapInfo.Name,
                    X = -978.1, Y = 48.3, Z = 86.8,
                    Yaw = 173.7, Pitch = -22.3,
                    UseTextures = true, ShowWater = true, CelShading = false
                }
            };

            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                targetMap, cams, OLog, maxCells: 72, includeHlodCompleteness: false);
            OLog($"Loaded '{loadedMap.MapInfo.Name}' in {loadMs}ms, PeakRAM={peakRamMb}MB, Meshes={vm.MeshCount}, Tris={vm.TriangleCount:N0}");

            var overdrawModeOpt = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Overdraw);
            var litModeOpt = vm.ViewModes.First(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            var meshSys = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();

            foreach (var camSpec in cams)
            {
                OLog($"--- Camera: {camSpec.Id} XYZ=({camSpec.X:0.0},{camSpec.Y:0.0},{camSpec.Z:0.0}) YPR=({camSpec.Yaw:0.0},{camSpec.Pitch:0.0},0) ---");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.UseTextures = true;
                    vm.ShowWater = true;
                    vm.EnableCelShading = false;
                    vm.EnableSmartFoliageOverdrawReduction = true;
                    vm.WireframeUseCulling = true;
                    vm.SelectedViewMode = litModeOpt;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, camSpec.X, camSpec.Y, camSpec.Z, camSpec.Yaw, camSpec.Pitch);
                });
                await Task.Delay(500);

                if (vm.Context is not null)
                {
                    var (litRgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                    var litPath = Path.Combine(scopeDir, $"{camSpec.Id}_lit.jpg");
                    SaveRgbaJpg(litRgba, w, h, litPath, 90);
                    OLog($"  [LIT]       Vis={meshSys?.LastVisibleCount} Occ={meshSys?.LastOccluderCount} SwOcc={meshSys?.LastSoftwareOccludedCount} Small={meshSys?.LastSmallCulledCount} DrawTris={meshSys?.LastRenderedTriangles:N0} DC={meshSys?.LastDrawCallCount} Cull={meshSys?.LastCullMs:0.00}ms Batch={meshSys?.LastBatchMs:0.00}ms Draw={meshSys?.LastDrawMs:0.00}ms");
                }

                // Effective Overdraw (with Z-Prepass + front-to-back + frustum + software occlusion + smart foliage)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.WireframeUseCulling = true;
                    vm.EnableSmartFoliageOverdrawReduction = true;
                    vm.SelectedViewMode = overdrawModeOpt;
                });
                await Task.Delay(450);

                if (vm.Context is not null)
                {
                    var (effRgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                    var effPath = Path.Combine(scopeDir, $"{camSpec.Id}_overdraw_effective.jpg");
                    SaveRgbaJpg(effRgba, w, h, effPath, 90);
                    var bd = ComputeOverdrawBreakdown(effRgba, w, h);
                    OLog($"  [EFF_OD]    1x(G)={bd.GreenPct:0.0}% 2x(Y)={bd.YellowPct:0.0}% 3x(O)={bd.OrangePct:0.0}% 4+(RW)={bd.RedWhitePct:0.0}% Sky={bd.SkyPct:0.0}% AvgHits={bd.EstAvgHits:0.00} | Vis={meshSys?.LastVisibleCount} SwOcc={meshSys?.LastSoftwareOccludedCount} Small={meshSys?.LastSmallCulledCount} DrawTris={meshSys?.LastRenderedTriangles:N0} DC={meshSys?.LastDrawCallCount} Cull={meshSys?.LastCullMs:0.00}ms Batch={meshSys?.LastBatchMs:0.00}ms Draw={meshSys?.LastDrawMs:0.00}ms");
                }

                // Raw Overdraw (unfiltered: no Z-prepass, no culling, DepthFunc.Always)
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.WireframeUseCulling = false;
                    vm.SelectedViewMode = overdrawModeOpt;
                });
                await Task.Delay(450);

                if (vm.Context is not null)
                {
                    var (rawRgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                    var rawPath = Path.Combine(scopeDir, $"{camSpec.Id}_overdraw_raw.jpg");
                    SaveRgbaJpg(rawRgba, w, h, rawPath, 90);
                    var bd = ComputeOverdrawBreakdown(rawRgba, w, h);
                    OLog($"  [RAW_OD]    1x(G)={bd.GreenPct:0.0}% 2x(Y)={bd.YellowPct:0.0}% 3x(O)={bd.OrangePct:0.0}% 4+(RW)={bd.RedWhitePct:0.0}% Sky={bd.SkyPct:0.0}% AvgHits={bd.EstAvgHits:0.00} | Vis={meshSys?.LastVisibleCount} DrawTris={meshSys?.LastRenderedTriangles:N0} DC={meshSys?.LastDrawCallCount} Cull={meshSys?.LastCullMs:0.00}ms Batch={meshSys?.LastBatchMs:0.00}ms Draw={meshSys?.LastDrawMs:0.00}ms");
                }
            }

            AtomicWriteText(Path.Combine(scopeDir, "overdraw_report.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[OVERDRAW_VERIFY] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "overdraw_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunWaveVerifyAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "wave_verify");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void WLog(string line) { sb.AppendLine(line); Log.Information("[WAVE_VERIFY] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(400);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.MapPath.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            // 1. Audit Start Island terrain locations in real game files
            var provider = UEParse.Provider;
            var world = await provider.SafeLoadPackageObjectAsync<UWorld>(targetMap.MapInfo.MapPath);
            var level = world?.PersistentLevel.Load<ULevel>();
            WLog($"Map='{targetMap.MapInfo.Name}' Path='{targetMap.MapInfo.MapPath}' StreamingLevels={world?.StreamingLevels?.Length ?? 0}");
            var landscapeFiles = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("Start", StringComparison.OrdinalIgnoreCase) || k.Contains("Spawn", StringComparison.OrdinalIgnoreCase) || k.Contains("Lobby", StringComparison.OrdinalIgnoreCase))
                    && (k.Contains("Landscape", StringComparison.OrdinalIgnoreCase) || k.Contains("Starter", StringComparison.OrdinalIgnoreCase) || k.Contains("SpawnIsland", StringComparison.OrdinalIgnoreCase) || k.Contains("LobbyIsland", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k).Take(40).ToList();
            WLog($"Provider matching files ({landscapeFiles.Count}):");
            foreach (var f in landscapeFiles) WLog($"  FILE: {f}");

            if (world?.StreamingLevels is { Length: > 0 } sls)
            {
                WLog($"world.StreamingLevels ({sls.Length}):");
                foreach (var sl in sls.Take(20))
                {
                    try
                    {
                        var o = sl?.Load();
                        var wa = o is not null && o.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath wpSoft, "WorldAsset") ? wpSoft.AssetPathName.Text : "<none>";
                        WLog($"  SL: {o?.ExportType} Name='{o?.Name}' WorldAsset='{wa}'");
                    }
                    catch (Exception ex) { WLog($"  SL ERR: {ex.Message}"); }
                }
            }

            if (level is not null)
            {
                var wpObj = level.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WorldSettings")?.Load()
                            ?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WorldPartition")?.Load();
                var rtHash = wpObj?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RuntimeHash")?.Load();
                WLog($"RuntimeHash: {rtHash?.ExportType ?? "<null>"} Name='{rtHash?.Name ?? ""}'");
                if (rtHash is not null)
                {
                    foreach (var prop in rtHash.Properties)
                        WLog($"  RT_PROP: {prop.Name.Text} ({prop.Tag?.GetType().Name})");
                    if (rtHash.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.UScriptArray rsdArr, "RuntimeStreamingData"))
                    {
                        WLog($"  RuntimeStreamingData ({rsdArr.Properties.Count}):");
                        foreach (var rs in rsdArr.Properties.Take(5))
                        {
                            if (rs.GenericValue is not global::CUE4Parse.UE4.Assets.Objects.FStructFallback rsfb) continue;
                            WLog($"    RSD_PROPS: {string.Join(", ", rsfb.Properties.Select(p => p.Name.Text))}");
                            foreach (var lname in new[] { "NonSpatiallyLoadedCells", "SpatiallyLoadedCells" })
                            {
                                if (!rsfb.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.UScriptArray cl, lname)) continue;
                                WLog($"      {lname}: {cl.Properties.Count}");
                                foreach (var ce in cl.Properties.Take(5))
                                {
                                    var co = (ce.GenericValue as global::CUE4Parse.UE4.Objects.UObject.FPackageIndex)?.Load();
                                    if (co is null) continue;
                                    WLog($"        SAMPLE: {co.ExportType} '{co.Name}' props=[{string.Join(", ", co.Properties.Select(p => p.Name.Text))}]");
                                }
                            }
                        }
                    }
                    // Also list any Vega_Map umaps (could Start Island be its own .umap / Terrain map?)
                    var vegaMaps = provider.Files.Keys
                        .Where(k => k.Contains("Vega_Map/Content/Maps/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(k => k).Take(30).ToList();
                    WLog($"  Vega_Map .umap files ({vegaMaps.Count}):");
                    foreach (var vmFile in vegaMaps) WLog($"    UMAP: {vmFile}");
                    if (provider.Files.Keys.Any(k => k.Contains("Vega_Terrain/_Generated_", StringComparison.OrdinalIgnoreCase)))
                        WLog($"  Has Vega_Terrain/_Generated_ entries: {provider.Files.Keys.Count(k => k.Contains("Vega_Terrain/_Generated_", StringComparison.OrdinalIgnoreCase))}");
                    var extSample = provider.Files.Keys
                        .Where(k => k.Contains("__ExternalActors__/Vega_Terrain/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                        .Count();
                    WLog($"  __ExternalActors__/Vega_Terrain count: {extSample}");
                }
            }

            // Restore normal wave-verify flow WITH includeHlodCompleteness=true so AlwaysLoaded TerrainGrid (MeshPartition) loads!
            var cams = new TestCameraSpec[]
            {
                new() { Id = "city", Map = targetMap.MapInfo.Name, X = -575.4, Y = 78.9, Z = 218.5, Yaw = 16.2, Pitch = -15.7, UseTextures = true, ShowWater = true },
                new() { Id = "valley", Map = targetMap.MapInfo.Name, X = -332.6, Y = 145.4, Z = -8.5, Yaw = -59.1, Pitch = -4.8, UseTextures = true, ShowWater = true },
                new() { Id = "start_island", Map = targetMap.MapInfo.Name, X = -2112.2, Y = 155.3, Z = 1987.4, Yaw = -65.1, Pitch = -20.9, UseTextures = true, ShowWater = true }
            };
            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                targetMap, cams, WLog, maxCells: 72, includeHlodCompleteness: true);
            var meshSys = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            WLog($"Loaded '{loadedMap.MapInfo.Name}' in {loadMs}ms | PeakRAM={peakRamMb}MB | Meshes={vm.MeshCount} | TotalTris={meshSys?.TotalSceneTriangles:N0}");

            // Summarize CompiledSection / MeshPartition terrain actors in scene
            if (vm.Scene?.ActorManager.RootActor is { } rootAct)
            {
                var mpCount = 0;
                var stack = new Stack<FortnitePorting.Rendering.Actors.Actor>();
                stack.Push(rootAct);
                while (stack.Count > 0)
                {
                    var act = stack.Pop();
                    foreach (var ch in act.Children) stack.Push(ch);
                    if (act.Name.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase)
                        || act.Name.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase))
                        mpCount++;
                }
                WLog($"CompiledSection/MeshPartition actors in scene: {mpCount}");
            }

            // Dump Start Island cell contents near UE (-211200, +198700) to find its exact terrain class/package!
            var startGrids = loadedMap.Grids
                .Where(g => MathF.Abs(g.Position.X - (-211200f)) < 45000f && MathF.Abs(g.Position.Y - 198700f) < 45000f)
                .OrderBy(g => (g.Position.X + 211200f) * (g.Position.X + 211200f) + (g.Position.Y - 198700f) * (g.Position.Y - 198700f))
                .Take(6)
                .ToList();
            WLog($"StartIsland nearby Grids={startGrids.Count}:");
            foreach (var sg in startGrids)
            {
                WLog($"  GRID pos=({sg.Position.X * 0.01f:0},{sg.Position.Y * 0.01f:0})m Maps={sg.Maps.Count}");
                foreach (var sm in sg.Maps.Take(4))
                {
                    var pkgWorld = await provider.SafeLoadPackageObjectAsync<UWorld>(sm.Path);
                    var pLvl = pkgWorld?.PersistentLevel.Load<ULevel>();
                    WLog($"    MAP '{sm.Path}' Grid='{sm.GridName}' HLOD={sm.HlodLevel} Actors={pLvl?.Actors?.Length ?? 0}");
                    if (pLvl?.Actors is { Length: > 0 } acts)
                    {
                        var types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        var hits = new List<string>();
                        foreach (var ap in acts)
                        {
                            var a = ap?.Load();
                            if (a is null) continue;
                            types[a.ExportType] = types.TryGetValue(a.ExportType, out var c) ? c + 1 : 1;
                            if (a.ExportType.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                                || a.Name.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                                || a.Name.Contains("Terrain", StringComparison.OrdinalIgnoreCase)
                                || a.Name.Contains("SpawnIsland", StringComparison.OrdinalIgnoreCase)
                                || a.Name.Contains("Lobby", StringComparison.OrdinalIgnoreCase))
                            {
                                hits.Add($"{a.ExportType}:{a.Name}");
                            }
                        }
                        WLog($"      TYPES: {string.Join(", ", types.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key}={kv.Value}"))}");
                        if (hits.Count > 0)
                            WLog($"      HITS: {string.Join(" | ", hits.Take(10))}");
                    }
                }
            }

            async Task CaptureMode(string fileName, FortnitePorting.Rendering.Core.ERenderViewMode mode, double x, double y, double z, double yaw, double pitch)
            {
                var opt = vm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? vm.ViewModes[0];
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.UseTextures = true;
                    vm.ShowWater = true;
                    vm.WireframeUseCulling = true;
                    vm.SelectedViewMode = opt;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, x, y, z, yaw, pitch);
                });
                await Task.Delay(500);
                if (vm.Context is not null)
                {
                    var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                    SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, fileName), 90);
                    WLog($"  [{fileName}] Mode={mode} | DrawTris={meshSys?.LastRenderedTriangles:N0} WaterTris={meshSys?.LastWaterTriangles:N0} TransTris={meshSys?.LastTranslucentTriangles:N0} | Obj={meshSys?.LastObjectsOnScreen} DC={meshSys?.LastDrawCallCount}/Total={meshSys?.LastTotalDrawCalls} | Cull={meshSys?.LastCullMs:0.00}ms Batch={meshSys?.LastBatchMs:0.00}ms Draw={meshSys?.LastDrawMs:0.00}ms");
                }
            }

            await CaptureMode("sky_up_lit.jpg", FortnitePorting.Rendering.Core.ERenderViewMode.Lit, -575.4, 120.0, 218.5, 0.0, 85.0);
            await CaptureMode("terrain_lod_debug.jpg", FortnitePorting.Rendering.Core.ERenderViewMode.TerrainLodDebug, -332.6, 145.4, -8.5, -59.1, -4.8);
            await CaptureMode("ocean_lod_debug.jpg", FortnitePorting.Rendering.Core.ERenderViewMode.OceanLodDebug, -978.1, 88.3, 286.8, 173.7, -22.3);
            await CaptureMode("fog_cloud_debug.jpg", FortnitePorting.Rendering.Core.ERenderViewMode.FogCloudDebug, -332.6, 145.4, -8.5, -59.1, -4.8);
            await CaptureMode("density_debug.jpg", FortnitePorting.Rendering.Core.ERenderViewMode.DensityDebug, -575.4, 78.9, 218.5, 16.2, -15.7);
            await CaptureMode("start_island_lit.jpg", FortnitePorting.Rendering.Core.ERenderViewMode.Lit, -2112.2, 155.3, 1987.4, -65.1, -20.9);

            AtomicWriteText(Path.Combine(scopeDir, "wave_report.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[WAVE_VERIFY] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "wave_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }


    private static async Task RunAtmAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "atm_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[ATM_AUDIT] {Line}", line); }

        string DumpValue(object? val, int depth = 0) => DumpAuditValue(val, depth);
        void DumpObject(UObject obj, Action<string> log, int maxProps = 40) => DumpAuditObject(obj, log, maxProps);
        void DumpMaterial(UObject mat, Action<string> log) => DumpAuditMaterial(mat, log);

        try
        {
            await MapVM.Initialize();
            await Task.Delay(300);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse.Provider is null.");
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            LogLine($"=== ATM AUDIT: {targetMap.MapInfo.Name} ({targetMap.MapInfo.MapPath}) ===");

            // 1. Find TODM / TimeOfDay / Atmosphere / Cloud / Weather / Water files
            var todmFiles = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase))
                    && (k.Contains("TODM", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("TimeOfDay", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Lighting", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Atmosphere", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Fog", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Cloud", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Weather", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Sky", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Water_", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k)
                .ToList();
            LogLine($"Matched Vega/Cloud/Water/TODM files ({todmFiles.Count}):");
            foreach (var f in todmFiles.Take(80)) LogLine($"  FILE: {f}");

            // 2. Inspect PersistentLevel atmosphere/TODM/cloud/water actors
            var worldObj = await provider.SafeLoadPackageObjectAsync<UWorld>(targetMap.MapInfo.MapPath.Split('.')[0]);
            var pLevel = worldObj?.PersistentLevel.Load<ULevel>();
            if (pLevel?.Owner is { } pPkg)
            {
                var atmExports = pPkg.GetExports()
                    .Where(e =>
                        e.ExportType.Contains("DirectionalLight", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("SkyAtmosphere", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("SkyLight", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("ExponentialHeightFog", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("LocalFogVolume", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("VolumetricCloud", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("TimeOfDay", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("TODM", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("PostProcess", StringComparison.OrdinalIgnoreCase)
                        || e.Name.Contains("Cloud", StringComparison.OrdinalIgnoreCase)
                        || e.Name.Contains("LowCloud", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                LogLine($"PersistentLevel atmosphere/cloud exports ({atmExports.Count}):");
                foreach (var ex in atmExports.Take(35))
                    DumpObject(ex, LogLine, 28);

                // Inspect WorldSettings TODM
                if (pLevel.GetOrDefault<UObject>("WorldSettings") is { } ws)
                {
                    LogLine("WorldSettings TODM/Lighting props:");
                    foreach (var p in ws.Properties.Where(p =>
                        p.Name.Text.Contains("TimeOfDay", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Text.Contains("TODM", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Text.Contains("Light", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Text.Contains("Atmosphere", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Text.Contains("Fog", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Text.Contains("Day", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Text.Contains("Weather", StringComparison.OrdinalIgnoreCase)))
                        LogLine($"  WS.{p.Name.Text} = {DumpValue(p.Tag?.GenericValue)}");
                }
            }

            // 3. Inspect exact WorldTimeOfDayManager (DaySequenceActor: DSA_BR_Ch8S1) and its DaySequence assets!
            var dsaFiles = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("DaySequence", StringComparison.OrdinalIgnoreCase) || k.Contains("BR_Ch8", StringComparison.OrdinalIgnoreCase) || k.Contains("DSA_BR_Ch8", StringComparison.OrdinalIgnoreCase))
                    && (k.Contains("Ch8", StringComparison.OrdinalIgnoreCase) || k.Contains("Vega", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k).Take(30).ToList();
            LogLine($"DaySequence Ch8/Vega files ({dsaFiles.Count}):");
            foreach (var df in dsaFiles) LogLine($"  DSA: {df}");

            var dsaMain = "/Game/TimeOfDay/DaySequence/DaySequenceActors/BR_Ch8/DSA_BR_Ch8S1";
            LogLine($"--- INSPECT {dsaMain} ---");
            try
            {
                var dsaPkg = await provider.LoadPackageAsync(dsaMain);
                foreach (var ex in dsaPkg.GetExports())
                    DumpObject(ex, LogLine, 45);
            }
            catch (Exception ex) { LogLine($"  DSA ERR: {ex.Message}"); }

            // Also inspect up to 4 referenced Ch8 DaySequence packages (properties & curve keys!)
            foreach (var df in dsaFiles.Where(f => f.Contains("DS_", StringComparison.OrdinalIgnoreCase) || f.Contains("Ch8S1", StringComparison.OrdinalIgnoreCase) || f.Contains("BR_Ch8", StringComparison.OrdinalIgnoreCase)).Take(8))
            {
                if (df.EndsWith("DSA_BR_Ch8S1.uasset", StringComparison.OrdinalIgnoreCase)) continue;
                LogLine($"--- DSA SUB: {df} ---");
                try
                {
                    var pkg = await provider.LoadPackageAsync(df[..^7]);
                    foreach (var ex in pkg.GetExports().Where(e =>
                        e.ExportType.Contains("DirectionalLight", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("ExponentialHeightFog", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("SkyAtmosphere", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("SkyLight", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("VolumetricCloud", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("MovieScene", StringComparison.OrdinalIgnoreCase)
                        || e.ExportType.Contains("DaySequence", StringComparison.OrdinalIgnoreCase)).Take(12))
                        DumpObject(ex, LogLine, 20);
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 4. Inspect ContinentalClouds_v2 / LowCloud / Fog parent chains + Vega Water & Slurp Water
            var matPaths = new[]
            {
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudCover_Vega_V2",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudCover_Vega",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/M_LowCloudCover",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudUnderFog_Vega",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/M_LowCloudUnderFog",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_ContinentalWall_CloudSheet_SeaLit",
                "/Game/Athena/Helios/Environments/Fog/MI_DistantFog_Vega_SphereMask",
                "/FortWater/Materials/WaterSurface/Vega/Ocean/M_Water_Ocean_Vega",
                "/FortWater/Materials/WaterSurface/Vega/SlrupWater/M_SlurpWater_River_Vega",
                "/FortWater/Materials/WaterSurface/Vega/SlrupWater/Instances/M_Water_River_01_Slurp",
                "/FortWater/Materials/WaterSurface/Vega/Coastal/M_Water_River_Coastal_Vega",
                "/Game/Environments/TechArt/FogSheet_Simple/MI_FogPepper",
            };
            foreach (var mp in matPaths)
            {
                LogLine($"--- MATERIAL: {mp} ---");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mp);
                    foreach (var ex in pkg.GetExports().Where(e => !e.ExportType.Contains("EditorOnlyData")))
                        DumpMaterial(ex, LogLine);
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 5. Find Vega non-VT grass/sand/rock/snow textures (including Landscape/Textures)
            var detTex = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("Apollo/Environments/Landscape/Textures", StringComparison.OrdinalIgnoreCase) || k.Contains("Athena/Environments/Landscape/Textures", StringComparison.OrdinalIgnoreCase))
                    && (k.Contains("_D.", StringComparison.OrdinalIgnoreCase) || k.Contains("_Diffuse", StringComparison.OrdinalIgnoreCase) || k.Contains("_BaseColor", StringComparison.OrdinalIgnoreCase))
                    && !k.Contains("SVT_", StringComparison.OrdinalIgnoreCase)
                    && !k.Contains("RVT_", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("Grass", StringComparison.OrdinalIgnoreCase) || k.Contains("Sand", StringComparison.OrdinalIgnoreCase) || k.Contains("Cliff", StringComparison.OrdinalIgnoreCase) || k.Contains("Rock", StringComparison.OrdinalIgnoreCase) || k.Contains("Snow", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k).Take(30).ToList();
            LogLine($"Real non-VT terrain detail textures ({detTex.Count}):");
            foreach (var dt in detTex) LogLine($"  DT: {dt}");

            AtomicWriteText(Path.Combine(scopeDir, "atm_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[ATM_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "atm_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunAtmosphereVerifyAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "atmosphere_verify");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[ATM_VERIFY] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(350);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            var cams = new TestCameraSpec[]
            {
                new() { Id = "valley", Map = targetMap.MapInfo.Name, X = -332.6, Y = 145.4, Z = -8.5, Yaw = -59.1, Pitch = -4.8, UseTextures = true, ShowWater = true },
                new() { Id = "city", Map = targetMap.MapInfo.Name, X = -575.4, Y = 78.9, Z = 218.5, Yaw = 16.2, Pitch = -15.7, UseTextures = true, ShowWater = true },
                new() { Id = "start_island", Map = targetMap.MapInfo.Name, X = -2112.2, Y = 155.3, Z = 1987.4, Yaw = -65.1, Pitch = -20.9, UseTextures = true, ShowWater = true },
                new() { Id = "slurp_river", Map = targetMap.MapInfo.Name, X = 195.0, Y = 68.0, Z = -745.0, Yaw = -114.8, Pitch = -16.0, UseTextures = true, ShowWater = true },
                new() { Id = "megawall_gate", Map = targetMap.MapInfo.Name, X = 620.0, Y = 110.0, Z = -25.0, Yaw = -23.0, Pitch = -5.0, UseTextures = true, ShowWater = true }
            };
            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                targetMap, cams, LogLine, maxCells: 88, includeHlodCompleteness: true);

            // Give MapAtmosphereExtractor background task a moment to complete
            for (var w = 0; w < 20 && !FortnitePorting.Rendering.Core.Scene.ActiveAtmosphere.HasExtractedData; w++)
                await Task.Delay(200);

            var atmBase = FortnitePorting.Rendering.Core.Scene.ActiveAtmosphere;
            LogLine($"Loaded '{loadedMap.MapInfo.Name}' in {loadMs}ms | PeakRAM={peakRamMb}MB | Meshes={vm.MeshCount}");
            LogLine($"Atmosphere Extracted={atmBase.HasExtractedData} InitTOD={atmBase.InitialMapTimeOfDayHours:0.00}h Sources=[{atmBase.SourceSummary}] LFV={atmBase.LocalFogVolumes.Count}");
            LogLine($"MP DetailTex: Grass={FortnitePorting.Rendering.Core.Scene.ActiveMpGrassTexture is not null} Sand={FortnitePorting.Rendering.Core.Scene.ActiveMpSandTexture is not null} Rock={FortnitePorting.Rendering.Core.Scene.ActiveMpRockTexture is not null}");

            var meshSys = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();

            if (meshSys is not null)
            {
                var snap = meshSys.GetSceneExportSnapshot();
                LogLine($"VFX_BILLBOARDS: emitters={meshSys.LastVfxEmitterCount} particles={meshSys.LastVfxParticleCount} totalSnap={snap.Count}");
                var wallRows = new HashSet<string>(StringComparer.Ordinal);
                var peakRows = new HashSet<string>(StringComparer.Ordinal);
                var rockRows = new HashSet<string>(StringComparer.Ordinal);
                var cloudCount = 0;
                foreach (var item in snap)
                {
                    var pos = item.WorldMatrix.Row3.Xyz;
                    var mats = item.Renderer.Materials;
                    var mat0 = mats is { Length: > 0 } ? mats[0] : null;
                    var matName = mat0?.SourceName ?? "<null>";
                    var baseName = mat0?.BaseMaterialName ?? "";
                    if (matName.Contains("LowCloud", StringComparison.OrdinalIgnoreCase) || item.Name.Contains("LowCloud", StringComparison.OrdinalIgnoreCase))
                        cloudCount++;
                    if (pos.X is > 450f and < 1200f && pos.Z is > -550f and < 250f && pos.Y is > 20f and < 400f
                        && (item.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) || matName.Contains("Wall", StringComparison.OrdinalIgnoreCase) || matName.Contains("Dam", StringComparison.OrdinalIgnoreCase) || item.Name.Contains("HLOD", StringComparison.OrdinalIgnoreCase)))
                    {
                        var td = item.Renderer.DeferredTextureDataPaths is { Count: > 0 } tdl ? string.Join(",", tdl.Select(t => Path.GetFileNameWithoutExtension(t.Path))) : "";
                        var key = $"WALL H={item.HlodLevel} '{item.Name}' mat='{matName}' base='{baseName}' diff='{mat0?.DiffuseTexName}' tint=({mat0?.BaseColorTint.X:0.00},{mat0?.BaseColorTint.Y:0.00},{mat0?.BaseColorTint.Z:0.00}) td='{td}' pos=({pos.X:0},{pos.Y:0},{pos.Z:0})";
                        if (wallRows.Count < 40 && wallRows.Add(key)) LogLine("  " + key);
                    }
                    var distValley = (pos - new OpenTK.Mathematics.Vector3(-332.6f, 145.4f, -8.5f)).Length;
                    if (distValley is > 400f and < 3200f && (pos.Y > 90f || item.Renderer.BoundingBox.Max.Y * MathF.Max(item.WorldMatrix.Row1.Length, 0.01f) + pos.Y > 120f)
                        && (item.Name.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase) || item.Name.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || matName.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase) || matName.Contains("Vista", StringComparison.OrdinalIgnoreCase) || matName.Contains("Mountain", StringComparison.OrdinalIgnoreCase)))
                    {
                        var isMp = matName.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase) || baseName.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase) || (mat0?.DiffuseTexName.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase) ?? false);
                        var key = $"PEAK H={item.HlodLevel} '{item.Name}' mat='{matName}' base='{baseName}' mp={isMp} diff='{mat0?.DiffuseTexName}' pos=({pos.X:0},{pos.Y:0},{pos.Z:0})";
                        if (peakRows.Count < 30 && peakRows.Add(key)) LogLine("  " + key);
                    }
                    if (matName.Contains("MI_Vega_Cliff_Baked_SlurpMask", StringComparison.OrdinalIgnoreCase)
                        || matName.Contains("MI_Vega_Cliff_A_PARENT", StringComparison.OrdinalIgnoreCase)
                        || matName.Contains("MI_Vega_Rock_PARENT", StringComparison.OrdinalIgnoreCase)
                        || matName.Contains("MI_Vega_Cliff_Classic_SnowTop", StringComparison.OrdinalIgnoreCase))
                    {
                        var key = $"ROCK '{matName}' base='{baseName}' diff='{mat0?.DiffuseTexName}' tint=({mat0?.BaseColorTint.X:0.00},{mat0?.BaseColorTint.Y:0.00},{mat0?.BaseColorTint.Z:0.00}) rvt={mat0?.GetRvtMode()} sfxCh={mat0?.SfxLayer2MaskChannel}";
                        if (rockRows.Add(key)) LogLine("  " + key);
                    }
                    if (item.Name.Contains("SM_Cone_Wide", StringComparison.OrdinalIgnoreCase) || matName.Contains("SlurpFalls_Eyes_Glow", StringComparison.OrdinalIgnoreCase))
                    {
                        var bb = item.Renderer.BoundingBox;
                        LogLine($"  CONE '{item.Name}' mat='{matName}' add={mat0?.IsAdditive} trans={mat0?.IsTranslucent} unlit={mat0?.IsUnlit} em=({mat0?.EmissiveColor.X:0.00},{mat0?.EmissiveColor.Y:0.00},{mat0?.EmissiveColor.Z:0.00}) tint=({mat0?.BaseColorTint.X:0.00},{mat0?.BaseColorTint.Y:0.00},{mat0?.BaseColorTint.Z:0.00}) diff={mat0?.Diffuse[0] is not null} op={mat0?.OpacityMask is not null} bb=({bb.Min.X:0.0},{bb.Min.Y:0.0},{bb.Min.Z:0.0})..({bb.Max.X:0.0},{bb.Max.Y:0.0},{bb.Max.Z:0.0})");
                    }
                }
                LogLine($"  LOWCLOUD_MESHES_IN_SNAP={cloudCount}");
            }

            async Task Shot(
                string fileName,
                FortnitePorting.Rendering.Core.ETimeOfDayPreset tod,
                float sunAz,
                FortnitePorting.Rendering.Core.EWeatherPreset weather,
                FortnitePorting.Rendering.Core.EAtmosphereQuality quality,
                double x, double y, double z, double yaw, double pitch,
                FortnitePorting.Rendering.Core.ERenderViewMode mode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit)
            {
                var opt = vm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? vm.ViewModes[0];
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.UseTextures = true;
                    vm.ShowWater = true;
                    vm.ShowGrid = false;
                    vm.EnableSkyClouds = true;
                    vm.EnableFog = true;
                    vm.SelectedViewMode = opt;
                    vm.TimeOfDayPresetIndex = (int)tod;
                    vm.SunAzimuthDeg = sunAz;
                    vm.WeatherPresetIndex = (int)weather;
                    vm.AtmosphereQualityIndex = (int)quality;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, x, y, z, yaw, pitch);
                });
                await Task.Delay(650);
                if (vm.Context is not null)
                {
                    var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                    SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, fileName), 92);
                    var eff = FortnitePorting.Rendering.Core.Scene.EffectiveAtmosphere;
                    LogLine($"  [{fileName}] TOD={tod}({eff.TimeOfDayHours:0.0}h) W={weather} Q={quality} Night={eff.NightFactor:0.00} | DrawTris={meshSys?.LastRenderedTriangles:N0} WaterTris={meshSys?.LastWaterTriangles:N0} Draw={meshSys?.LastDrawMs:0.00}ms DC={meshSys?.LastDrawCallCount}/{meshSys?.LastTotalDrawCalls}");
                }
            }

            await Shot("01_day_valley_wall.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -332.6, 145.4, -8.5, -59.1, -4.8);
            await Shot("02_day_start_island.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -2112.2, 155.3, 1987.4, -65.1, -20.9);
            await Shot("03_day_sky_up.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -575.4, 120.0, 218.5, 0.0, 85.0);
            await Shot("04_sunset_golden.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Sunset, 240f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -332.6, 145.4, -8.5, -59.1, -4.8);
            await Shot("05_dawn_morning_aerial.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Dawn, 150f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -200.0, 620.0, 1480.0, -90.0, -24.0);
            await Shot("06_night_royal_blue.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Night, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -200.0, 620.0, 1480.0, -90.0, -24.0);
            await Shot("07_volumetric_sunset.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Sunset, 240f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Volumetric, -332.6, 145.4, -8.5, -59.1, -4.8);
            await Shot("08_rain_storm.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.LateAfternoon, 120f, FortnitePorting.Rendering.Core.EWeatherPreset.RainStorm, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -575.4, 78.9, 218.5, 16.2, -15.7);
            await Shot("09_fog_cloud_debug.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, -332.6, 145.4, -8.5, -59.1, -4.8, FortnitePorting.Rendering.Core.ERenderViewMode.FogCloudDebug);
            await Shot("10_day_volumetric_valley.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Volumetric, -332.6, 145.4, -8.5, -59.1, -4.8);
            await Shot("11_slurp_river_day.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, 195.0, 68.0, -745.0, -114.8, -16.0);
            await Shot("12_slurp_river_night.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Night, 0f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, 195.0, 68.0, -745.0, -114.8, -16.0);
            await Shot("13_megawall_gate_dusk.jpg", FortnitePorting.Rendering.Core.ETimeOfDayPreset.Dusk, 180f, FortnitePorting.Rendering.Core.EWeatherPreset.PartlyCloudy, FortnitePorting.Rendering.Core.EAtmosphereQuality.Performance, 620.0, 110.0, -25.0, -23.0, -5.0);
            // Verify AutoCycleTimeOfDay updates TimeOfDayLabel live!
            var labelBefore = string.Empty;
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.TimeOfDayPresetIndex = (int)FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day;
                labelBefore = vm.TimeOfDayLabel;
                vm.TimeOfDayCycleSpeed = 4.0f;
                vm.AutoCycleTimeOfDay = true;
            });
            await Task.Delay(1300);
            var labelAfter = string.Empty;
            await TaskService.RunDispatcherAsync(() =>
            {
                labelAfter = vm.TimeOfDayLabel;
                vm.AutoCycleTimeOfDay = false;
            });
            LogLine($"AUTOCYCLE_LABEL: before='{labelBefore}' after='{labelAfter}' changed={(labelBefore != labelAfter)}");
            // Verify standalone Show 3D Terrain toggle off & on
            await TaskService.RunDispatcherAsync(() => vm.ShowTerrain = false);
            await Task.Delay(500);
            await TaskService.RunDispatcherAsync(() => vm.ShowTerrain = true);
            for (var tw = 0; tw < 50 && vm.IsLoadingTerrain; tw++)
                await Task.Delay(300);
            await Task.Delay(500);
            LogLine($"TERRAIN_TOGGLE_OK: ShowTerrain={vm.ShowTerrain} IsLoading={vm.IsLoadingTerrain} Meshes={vm.MeshCount}");
            LogLine($"SKY_DIAG: {FortnitePorting.Rendering.Renderers.GridRenderer.LastSkyDiag}");

            AtomicWriteText(Path.Combine(scopeDir, "atm_verify_report.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[ATM_VERIFY] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "atm_verify_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunVistaAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "vista_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[VISTA_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(350);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            // 1. Find all Vista / Background / FarField / Backdrop / Mountain / Cliff / ContinentalCloud assets in Vega
            var vistaFiles = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("ContinentalClouds", StringComparison.OrdinalIgnoreCase))
                    && (k.Contains("Vista", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("FarField", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Backdrop", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Background", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Mountain", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("SkyDome", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Horizon", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Continental", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k)
                .ToList();
            LogLine($"Matched Vista/Background/MeshPartition files ({vistaFiles.Count}):");
            foreach (var f in vistaFiles.Take(90)) LogLine($"  FILE: {f}");

            // 2. Inspect MPD_Vega_Vista, MI_Vega_MeshPartition_Vista, MI_Vega_MeshPartition_StarterIsland, MI_Vega_MeshPartition, M_Vega_MeshPartition
            var matPaths = new[]
            {
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MPD_Vega_Vista",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MPD_Vega_StarterIsland",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MPD_Vega",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MI_Vega_MeshPartition_Vista",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MI_Vega_MeshPartition_StarterIsland",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MI_Vega_MeshPartition",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MI_Vega_MeshPartition_CenoteGlow",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/M_Vega_MeshPartition",
            };
            foreach (var mp in matPaths)
            {
                LogLine($"=== ASSET: {mp} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mp);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("EditorOnlyData", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("Material", StringComparison.OrdinalIgnoreCase))
                            DumpAuditMaterial(ex, LogLine);
                        else
                            DumpAuditObject(ex, LogLine, 24);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 3. Inspect real generated MeshPartition Vista sublevels: compare MeshPartitionStaticMesh_0 vs FarFieldStaticMesh_0 + Texture2DArray
            var mpMaps = new[]
            {
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Maps/Vega_Terrain/_Generated_/18O2MU4GEREYCWX98FGLQNEJY",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Maps/Vega_Terrain/_Generated_/3QOTWURGWRA2SP0XHF2SCD81N",
            };
            foreach (var mm in mpMaps)
            {
                LogLine($"=== MP_GENERATED_MAP: {mm} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mm);
                    var exps = pkg.GetExports().ToList();
                    LogLine($"  TotalExports={exps.Count}");
                    foreach (var grp in exps.GroupBy(e => e.ExportType).OrderByDescending(g => g.Count()))
                        LogLine($"    TYPE: {grp.Key} = {grp.Count()}");

                    foreach (var sm in exps.OfType<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>().Take(6))
                    {
                        var rData = sm.RenderData;
                        var lodCount = rData?.LODs?.Length ?? 0;
                        var l0 = lodCount > 0 ? rData!.LODs[0] : null;
                        var verts = l0?.NumVertices ?? 0;
                        var tris = (l0?.IndexBuffer?.Length ?? 0) / 3;
                        var uvSets = l0?.VertexBuffer?.NumTexCoords ?? 0;
                        var hasVCol = l0?.ColorVertexBuffer is { Data.Length: > 0 };
                        var mats = string.Join(", ", sm.StaticMaterials.Select(m => m.MaterialInterface?.Name ?? "null"));
                        LogLine($"  STATIC_MESH: '{sm.Name}' LODs={lodCount} L0Verts={verts} L0Tris={tris} UVSets={uvSets} HasVCol={hasVCol} Mats=[{mats}] Bounds=({sm.RenderData?.Bounds?.Origin.X / 100f:0.0},{sm.RenderData?.Bounds?.Origin.Z / 100f:0.0},{sm.RenderData?.Bounds?.Origin.Y / 100f:0.0})m R={sm.RenderData?.Bounds?.SphereRadius / 100f:0.0}m");
                    }

                    foreach (var mic in exps.Where(e => e.ExportType.Contains("CompiledSectionMaterialInstance", StringComparison.OrdinalIgnoreCase)).Take(3))
                    {
                        LogLine($"  SECTION_MIC: '{mic.Name}'");
                        DumpAuditMaterial(mic, LogLine);
                    }

                    foreach (var t2a in exps.Where(e => e.ExportType.Contains("Texture2DArray", StringComparison.OrdinalIgnoreCase)).Take(6))
                    {
                        LogLine($"  TEX2DARRAY: '{t2a.Name}' type={t2a.ExportType}");
                        DumpAuditObject(t2a, LogLine, 20);
                    }

                    foreach (var comp in exps.Where(e => e.ExportType.Equals("MeshPartitionStaticMeshComponent", StringComparison.OrdinalIgnoreCase)).Take(6))
                    {
                        LogLine($"  MP_COMP: '{comp.Name}' outer='{comp.Outer?.Name}'");
                        DumpAuditObject(comp, LogLine, 20);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 4. Inspect Slurp river / lake waterbodies in PersistentLevel for exact camera coords + material name
            var worldObj = await provider.SafeLoadPackageObjectAsync<UWorld>(targetMap.MapInfo.MapPath.Split('.')[0]);
            var pLevel = worldObj?.PersistentLevel.Load<ULevel>();
            if (pLevel?.Owner is { } pPkg)
            {
                var waterExps = pPkg.GetExports()
                    .Where(e => e.ExportType.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                        || e.Name.Contains("Waterbody", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                LogLine($"PersistentLevel Waterbody actors ({waterExps.Count}):");
                foreach (var we in waterExps)
                {
                    var rc = we.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RootComponent")?.Load();
                    var wbc = we.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WaterBodyComponent")?.Load() ?? rc;
                    var wMat = wbc?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WaterMaterial")?.Name ?? "";
                    var loc = rc?.GetOrDefault<FVector>("RelativeLocation") ?? FVector.ZeroVector;
                    if (wMat.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                        || wMat.Contains("Slrup", StringComparison.OrdinalIgnoreCase)
                        || we.Name.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                        || we.Name.Contains("River", StringComparison.OrdinalIgnoreCase))
                    {
                        LogLine($"  WATER: '{we.Name}' mat='{wMat}' pos=({loc.X / 100f:0.0}, {loc.Z / 100f:0.0}, {loc.Y / 100f:0.0})m");
                    }
                }
            }

            AtomicWriteText(Path.Combine(scopeDir, "vista_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[VISTA_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "vista_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunRemainingAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "remaining_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[REM_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(300);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;

            // 1. Inspect MPD_Vega_Vista & MPD_Vega_StarterIsland full ChannelDescs!
            var mpds = new[]
            {
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MPD_Vega_Vista",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MPD_Vega_StarterIsland",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Assets/MeshTerrain/MeshPartition/MPD_Vega"
            };
            foreach (var mpdPath in mpds)
            {
                LogLine($"=== MPD_CHANNELS: {Path.GetFileName(mpdPath)} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mpdPath);
                    var mpd = pkg.GetExports().FirstOrDefault();
                    if (mpd is null) continue;
                    if (mpd.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback cm, "ChannelMap")
                        && cm.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.UScriptArray descs, "ChannelDescs"))
                    {
                        for (var ci = 0; ci < descs.Properties.Count; ci++)
                        {
                            if (descs.Properties[ci].GenericValue is global::CUE4Parse.UE4.Assets.Objects.FStructFallback d)
                                LogLine($"  CH[{ci}]: {DumpAuditValue(d)}");
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 2. Test REAL UTexture2DArray decoding from Vista & StarterIsland CompiledSections!
            var testMaps = new[]
            {
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Maps/Vega_Terrain/_Generated_/18O2MU4GEREYCWX98FGLQNEJY",
                "FortniteGame/Plugins/GameFeatures/Vega_Map/Content/Maps/Vega_Terrain/_Generated_/3QOTWURGWRA2SP0XHF2SCD81N"
            };
            foreach (var mp in testMaps)
            {
                LogLine($"=== TEX2DARRAY_DECODE: {Path.GetFileName(mp)} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mp);
                    foreach (var t2a in pkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray>().Take(3))
                    {
                        var pd = t2a.GetFirstMip();
                        LogLine($"  ARR '{t2a.Name}' outer='{t2a.Outer?.Name}' SizeX={t2a.PlatformData?.SizeX} SizeY={t2a.PlatformData?.SizeY} Slices={(t2a.PlatformData?.PackedData ?? 0) & 0x3FFFFFFFu} Fmt={t2a.Format} Mips={t2a.PlatformData?.Mips?.Length} FirstMip=({pd?.SizeX}x{pd?.SizeY}x{pd?.SizeZ})");
                        try
                        {
                            var slices = global::CUE4Parse_Conversion.Textures.TextureDecoder.DecodeTextureArray(t2a, 0, new global::CUE4Parse_Conversion.Options.ExportOptions());
                            if (slices is { Length: > 0 })
                            {
                                LogLine($"    DECODED {slices.Length} slice(s) ({slices[0]?.Width}x{slices[0]?.Height} {slices[0]?.PixelFormat}):");
                                for (var si = 0; si < Math.Min(slices.Length, 12); si++)
                                {
                                    if (slices[si] is null) { LogLine($"      slice[{si}]: null"); continue; }
                                    var px = slices[si].Data;
                                    int minV = 255, maxV = 0;
                                    long sumV = 0;
                                    var step = Math.Max(4, (px.Length / 4 / 2000) * 4);
                                    var samples = 0;
                                    for (var k = 0; k + 3 < px.Length; k += step)
                                    {
                                        var v = px[k + 3]; // Alpha / weight channel
                                        if (v < minV) minV = v;
                                        if (v > maxV) maxV = v;
                                        sumV += v;
                                        samples++;
                                    }
                                    var avgV = samples > 0 ? (double)sumV / samples : 0;
                                    int rMin = 255, rMax = 0;
                                    long rSum = 0;
                                    for (var k = 0; k + 3 < px.Length; k += step)
                                    {
                                        var rv = px[k];
                                        if (rv < rMin) rMin = rv;
                                        if (rv > rMax) rMax = rv;
                                        rSum += rv;
                                    }
                                    var rAvg = samples > 0 ? (double)rSum / samples : 0;
                                    LogLine($"      slice[{si}]: R=({rMin}..{rMax} avg={rAvg:0.0}) A=({minV}..{maxV} avg={avgV:0.0})");
                                }
                            }
                            else LogLine("    DECODED = null/empty");
                        }
                        catch (Exception decEx) { LogLine($"    DECODE_ERR: {decEx.Message}"); }
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 3. Inspect Waterfall & Mega Wall materials
            var matPaths = new[]
            {
                "/Game/Tools/NewWaterfallGenerator/Material/M_NewWaterfallMat_Rewrite_Inst_Inst",
                "/Game/Tools/NewWaterfallGenerator/Material/M_NewWaterfallMat_Rewrite",
                "/Game/Tools/NewWaterfallGenerator/Material/WallFallMaterial/M_SplashFlipbook_InstMask",
                "/Game/Tools/NewWaterfallGenerator/Material/WallFallMaterial/M_SplashFlipbook_InstMask_Horizon",
                "/Game/Tools/NewWaterfallGenerator/FX/Materials/M_MergedDropSmoke_Inst1",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudCover_Vega_V2",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudUnderFog_Vega",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_ContinentalWall_CloudSheet_SeaLit",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudMistCard"
            };
            foreach (var mp in matPaths)
            {
                LogLine($"=== MATERIAL: {mp} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mp);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase) || ex.ExportType.Contains("EditorOnlyData")) continue;
                        DumpAuditMaterial(ex, LogLine);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 4. Find placed ContinentalClouds_v2 & Waterfall actors in Vega_Terrain PersistentLevel & _Generated_ sample
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");
            var worldObj = await provider.SafeLoadPackageObjectAsync<UWorld>(targetMap.MapInfo.MapPath.Split('.')[0]);
            var pLevel = worldObj?.PersistentLevel.Load<ULevel>();
            if (pLevel?.Owner is { } pPkg)
            {
                LogLine("=== PLACED CLOUD / FOG / WATERFALL IN PERSISTENT LEVEL ===");
                foreach (var ex in pPkg.GetExports())
                {
                    var n = ex.Name;
                    var t = ex.ExportType;
                    if (n.Contains("LowCloud", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("Continental", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("CloudSheet", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
                        || t.Contains("Waterfall", StringComparison.OrdinalIgnoreCase))
                    {
                        var rc = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RootComponent")?.Load();
                        var loc = rc?.GetOrDefault<FVector>("RelativeLocation") ?? FVector.ZeroVector;
                        var sc = rc?.GetOrDefault<FVector>("RelativeScale3D") ?? new FVector(1, 1, 1);
                        var sm = ex.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.Name
                              ?? rc?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("StaticMesh")?.Name ?? "";
                        if (!t.Contains("Blocker", StringComparison.OrdinalIgnoreCase) && !t.Contains("Component", StringComparison.OrdinalIgnoreCase))
                            LogLine($"  PL: {t} '{n}' mesh='{sm}' pos=({loc.X/100f:0.0},{loc.Z/100f:0.0},{loc.Y/100f:0.0})m scale=({sc.X:0.0},{sc.Z:0.0},{sc.Y:0.0})");
                    }
                }
            }

            // 5. Real Vega_Map file & asset-type inventory (for honest % coverage table!)
            var vegaKeys = provider.Files.Keys.Where(k =>
                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                && (k.Contains("/Vega_Map/", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("/Vega/", StringComparison.OrdinalIgnoreCase))).ToList();
            LogLine($"=== VEGA ASSET INVENTORY (total .uasset={vegaKeys.Count}) ===");
            int cTex = 0, cMat = 0, cSm = 0, cSk = 0, cBp = 0, cFx = 0, cAnim = 0, cAudio = 0, cTd = 0, cOther = 0;
            foreach (var k in vegaKeys)
            {
                var fn = Path.GetFileNameWithoutExtension(k);
                if (k.Contains("/FX", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("NS_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("NE_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("P_", StringComparison.OrdinalIgnoreCase)) cFx++;
                else if (fn.StartsWith("T_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("SVT_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("RVT_", StringComparison.OrdinalIgnoreCase)) cTex++;
                else if (fn.StartsWith("MI_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("M_", StringComparison.OrdinalIgnoreCase)) cMat++;
                else if (fn.StartsWith("TD_", StringComparison.OrdinalIgnoreCase)) cTd++;
                else if (fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("HLOD", StringComparison.OrdinalIgnoreCase)) cSm++;
                else if (fn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("SKM_", StringComparison.OrdinalIgnoreCase)) cSk++;
                else if (fn.StartsWith("BP_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("BGA_", StringComparison.OrdinalIgnoreCase)) cBp++;
                else if (fn.StartsWith("AS_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("AM_", StringComparison.OrdinalIgnoreCase) || k.Contains("/Anim", StringComparison.OrdinalIgnoreCase)) cAnim++;
                else if (k.Contains("/Audio", StringComparison.OrdinalIgnoreCase) || k.Contains("/Sound", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("MSS_", StringComparison.OrdinalIgnoreCase)) cAudio++;
                else cOther++;
            }
            LogLine($"  StaticMeshes(SM_/HLOD)={cSm} | Blueprints(BP_/BGA_)={cBp} | Textures(T_/SVT_/RVT_)={cTex} | Materials(M_/MI_)={cMat} | TextureData(TD_)={cTd} | VFX(NS_/NE_/FX)={cFx} | Skeletal={cSk} | Anim={cAnim} | Audio={cAudio} | Other={cOther}");

            // Count ALL .uasset across PersistentLevel exports to see placed actor type distribution
            if (pLevel?.Owner is { } pPkg2)
            {
                LogLine("=== PERSISTENT LEVEL TOP EXPORT TYPES ===");
                foreach (var g in pPkg2.GetExports().GroupBy(e => e.ExportType).OrderByDescending(g => g.Count()).Take(30))
                    LogLine($"  EXP_TYPE: {g.Key} = {g.Count()}");
            }

            // Count VT vs non-VT textures in Vega
            var vtCount = vegaKeys.Count(k => k.Contains("SVT_", StringComparison.OrdinalIgnoreCase) || k.Contains("RVT_", StringComparison.OrdinalIgnoreCase));
            var nonVtTexCount = vegaKeys.Count(k => Path.GetFileNameWithoutExtension(k).StartsWith("T_", StringComparison.OrdinalIgnoreCase));
            LogLine($"  Textures breakdown: T_={nonVtTexCount}, SVT_/RVT_={vtCount}");

            // Check ContinentalClouds in _Generated_ umap filenames? Just check WorldPartition RuntimeStreamingData counts
            var genUmaps = provider.Files.Keys.Count(k => k.Contains("Vega_Terrain/_Generated_/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase));
            LogLine($"  Generated sublevels (.umap)={genUmaps}");

            // Also check how many LowCloud meshes exist in _Generated_? Quick scan of 200 not needed; check PersistentLevel cloud/fog!
            AtomicWriteText(Path.Combine(scopeDir, "remaining_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[REM_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "remaining_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunSlurpCliffAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "slurp_cliff_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[SLURP_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(300);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            // Exact camera from 11_slurp_river_day.jpg / 12_slurp_river_night.jpg
            const double cx = 195.0, cy = 68.0, cz = -745.0, yaw = -114.8, pitch = -16.0;
            var cams = new TestCameraSpec[]
            {
                new() { Id = "slurp_river", Map = targetMap.MapInfo.Name, X = cx, Y = cy, Z = cz, Yaw = yaw, Pitch = pitch, UseTextures = true, ShowWater = true },
                new() { Id = "slurp_mid", Map = targetMap.MapInfo.Name, X = cx - 90.0, Y = cy + 20.0, Z = cz - 200.0, Yaw = yaw, Pitch = -10.0, UseTextures = true, ShowWater = true }
            };
            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                targetMap, cams, LogLine, maxCells: 96, includeHlodCompleteness: true);

            LogLine($"Loaded '{loadedMap.MapInfo.Name}' in {loadMs}ms | PeakRAM={peakRamMb}MB | Meshes={vm.MeshCount}");

            var meshSys = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            async Task Shot(
                string fileName,
                double x, double y, double z, double yw, double pt,
                float terrainAggr = 3.0f,
                bool includeHlods = true,
                int objLodMode = 0,
                bool frustum = true,
                bool smallCull = true,
                FortnitePorting.Rendering.Core.ERenderViewMode mode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit)
            {
                var opt = vm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? vm.ViewModes[0];
                var lodOpt = vm.ObjectLodModeOptions.FirstOrDefault(o => o.Mode == objLodMode) ?? vm.ObjectLodModeOptions[0];
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.UseTextures = true;
                    vm.ShowWater = true;
                    vm.ShowGrid = false;
                    vm.EnableSkyClouds = true;
                    vm.EnableFog = false;
                    vm.TimeOfDayPresetIndex = (int)FortnitePorting.Rendering.Core.ETimeOfDayPreset.Day;
                    vm.WeatherPresetIndex = (int)FortnitePorting.Rendering.Core.EWeatherPreset.Clear;
                    vm.TerrainLodAggressiveness = terrainAggr;
                    vm.IncludeHlods = includeHlods;
                    vm.SelectedObjectLodMode = lodOpt;
                    vm.EnableFrustumCulling = frustum;
                    vm.EnableHlodSmallCulling = smallCull;
                    vm.SelectedViewMode = opt;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, x, y, z, yw, pt);
                });
                await Task.Delay(700);
                if (vm.Context is not null)
                {
                    var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                    SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, fileName), 92);
                    LogLine($"  [{fileName}] aggr={terrainAggr:0.0} hlods={includeHlods} lodMode={objLodMode} mode={mode} DrawTris={meshSys?.LastRenderedTriangles:N0}");
                }
            }

            await Shot("01_default_lod_lit.jpg", cx, cy, cz, yaw, pitch, terrainAggr: 3.0f);
            await Shot("02_lod0_aggr05_lit.jpg", cx, cy, cz, yaw, pitch, terrainAggr: 0.5f);
            await Shot("03_terrain_lod_debug.jpg", cx, cy, cz, yaw, pitch, terrainAggr: 3.0f, mode: FortnitePorting.Rendering.Core.ERenderViewMode.TerrainLodDebug);
            await Shot("04_no_hlods_lit.jpg", cx, cy, cz, yaw, pitch, terrainAggr: 3.0f, includeHlods: false);
            await Shot("05_only_hlods_lit.jpg", cx, cy, cz, yaw, pitch, terrainAggr: 3.0f, objLodMode: 3);
            await Shot("06_no_culling_lit.jpg", cx, cy, cz, yaw, pitch, terrainAggr: 0.5f, frustum: false, smallCull: false);

            // Compute exact horizontal camera direction from active camera
            Vector3 fwd = new(-0.42f, 0f, -0.91f);
            await TaskService.RunDispatcherAsync(() =>
            {
                if (vm.Scene?.ActiveCamera is { } cam)
                {
                    ApplyCameraPose(cam, cx, cy, cz, yaw, pitch);
                    fwd = cam.Forward;
                }
            });
            var fwdFlat = new Vector3(fwd.X, 0f, fwd.Z);
            if (fwdFlat.LengthSquared > 1e-4f) fwdFlat = Vector3.Normalize(fwdFlat);
            LogLine($"Camera fwd={fwd} fwdFlat={fwdFlat}");

            var targetPt = new Vector3((float)cx, (float)cy, (float)cz) + fwdFlat * 250f;
            await Shot("07_closer_front_lit.jpg", cx + fwdFlat.X * 150.0, cy + 25.0, cz + fwdFlat.Z * 150.0, yaw, -5.0, terrainAggr: 0.5f);
            await Shot("08_overhead_arch.jpg", targetPt.X, 260.0, targetPt.Z, yaw, -72.0, terrainAggr: 0.5f);
            await Shot("09_behind_arch_lit.jpg", targetPt.X + fwdFlat.X * 150.0, 120.0, targetPt.Z + fwdFlat.Z * 150.0, yaw + 180.0, -12.0, terrainAggr: 0.5f);

            // 1. Check ALL terrain tiles for holes (missing triangles vs full 63x63 or 127x127 grid!)
            LogLine("=== TERRAIN TILES WITH HOLES (OR NON-FULL INDEX COUNT) ===");
            var snap = meshSys?.GetSceneExportSnapshot() ?? [];
            {
                var holeTiles = 0;
                var totalTiles = 0;
                foreach (var item in snap)
                {
                    if (!item.IsLandscape) continue;
                    var smr = item.Renderer;
                    totalTiles++;
                    var b = smr.BoundingBox;
                    var wm = item.WorldMatrix;
                    var wMin = Vector3.TransformPosition(new Vector3(b.Min.X, b.Min.Y, b.Min.Z), wm);
                    var wMax = Vector3.TransformPosition(new Vector3(b.Max.X, b.Max.Y, b.Max.Z), wm);
                    var minX = MathF.Min(wMin.X, wMax.X); var maxX = MathF.Max(wMin.X, wMax.X);
                    var minZ = MathF.Min(wMin.Z, wMax.Z); var maxZ = MathF.Max(wMin.Z, wMax.Z);
                    var minY = MathF.Min(wMin.Y, wMax.Y); var maxY = MathF.Max(wMin.Y, wMax.Y);
                    var triCount = smr.IndexCount / 3;
                    var isStandardFull = triCount is 7938 or 31752 or 32258 or 127008 or 131072 or 8192 or 32768;
                    var distToTarget = MathF.Sqrt(MathF.Pow((minX + maxX) * 0.5f - targetPt.X, 2) + MathF.Pow((minZ + maxZ) * 0.5f - targetPt.Z, 2));
                    if (!isStandardFull || distToTarget < 260f)
                    {
                        if (!isStandardFull) holeTiles++;
                        LogLine($"  TILE '{item.Name}' tris={triCount} full={isStandardFull} dynLod={smr.HasDynamicTerrainLod} lastLod={smr.LastTerrainLodLevel} X=[{minX:0.0}..{maxX:0.0}] Y=[{minY:0.0}..{maxY:0.0}] Z=[{minZ:0.0}..{maxZ:0.0}] dist={distToTarget:0.0}m");
                    }
                }
                LogLine($"Total ALandscapeProxy tiles={totalTiles}, tiles with holes/non-standard tris={holeTiles}");
            }

            // 2. Check ALL loaded cells vs ALL WorldPartition cells overlapping targetPt (radius 260m)
            LogLine("=== WORLD PARTITION CELLS NEAR TARGET (r=260m) ===");
            var wpCount = 0;
            foreach (var g in targetMap.Grids)
            {
                foreach (var m in g.Maps.Concat(g.HlodMaps))
                {
                    var cb = m.CellBounds;
                    if (cb.Max.X <= cb.Min.X) continue;
                    var minX = cb.Min.X * 0.01f; var maxX = cb.Max.X * 0.01f;
                    var minZ = cb.Min.Y * 0.01f; var maxZ = cb.Max.Y * 0.01f;
                    var dx = targetPt.X < minX ? minX - targetPt.X : (targetPt.X > maxX ? targetPt.X - maxX : 0f);
                    var dz = targetPt.Z < minZ ? minZ - targetPt.Z : (targetPt.Z > maxZ ? targetPt.Z - maxZ : 0f);
                    if (dx * dx + dz * dz < 260f * 260f)
                    {
                        wpCount++;
                        LogLine($"  CELL '{Path.GetFileNameWithoutExtension(m.Path)}' grid='{m.GridName}' L={m.HierarchicalLevel} H={m.HlodLevel} Always={m.IsAlwaysLoaded} X=[{minX:0}..{maxX:0}] Z=[{minZ:0}..{maxZ:0}] path={m.Path}");
                    }
                }
            }
            LogLine($"Cells overlapping target: {wpCount}");

            // 3. Direct PAK scan of the nearest L0 non-HLOD cell(s) around targetPt to see EVERY actor including skipped ones!
            LogLine("=== DIRECT PAK ACTOR SCAN AROUND TARGET (r=160m) ===");
            var provider = UEParse.Provider;
            var nearL0 = targetMap.Grids
                .SelectMany(g => g.Maps)
                .Where(m => m.HlodLevel == 0 && m.CellBounds.Max.X > m.CellBounds.Min.X)
                .Where(m =>
                {
                    var minX = m.CellBounds.Min.X * 0.01f; var maxX = m.CellBounds.Max.X * 0.01f;
                    var minZ = m.CellBounds.Min.Y * 0.01f; var maxZ = m.CellBounds.Max.Y * 0.01f;
                    var dx = targetPt.X < minX ? minX - targetPt.X : (targetPt.X > maxX ? targetPt.X - maxX : 0f);
                    var dz = targetPt.Z < minZ ? minZ - targetPt.Z : (targetPt.Z > maxZ ? targetPt.Z - maxZ : 0f);
                    return dx * dx + dz * dz < 140f * 140f;
                })
                .Take(12)
                .ToList();

            var skippedSummary = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in nearL0)
            {
                try
                {
                    var p = cell.Path.Split('.')[0];
                    var w = await provider.SafeLoadPackageObjectAsync<UWorld>(p);
                    var lvl = w?.PersistentLevel.Load<ULevel>();
                    if (lvl is null) continue;
                    foreach (var lazy in lvl.Actors)
                    {
                        if (lazy.TryLoad<UObject>(out var actor) is false || actor is null) continue;
                        var rc = actor.GetOrDefault<FPackageIndex?>("RootComponent")?.Load();
                        var loc = rc?.GetOrDefault<FVector>("RelativeLocation") ?? FVector.ZeroVector;
                        float ax = loc.X * 0.01f, ay = loc.Z * 0.01f, az = loc.Y * 0.01f;
                        var d = MathF.Sqrt((ax - targetPt.X) * (ax - targetPt.X) + (az - targetPt.Z) * (az - targetPt.Z));
                        var t = actor.ExportType;
                        var n = actor.Name;
                        var sm = actor.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name
                              ?? rc?.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                        var isSkippedType = t.Contains("Volume", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Niagara", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Particle", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Audio", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Barrier", StringComparison.OrdinalIgnoreCase);
                        if (isSkippedType)
                        {
                            skippedSummary[t] = skippedSummary.GetValueOrDefault(t) + 1;
                        }
                        if (d < 120f && (t.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Cave", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                            || sm.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                            || sm.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            || sm.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                            || sm.Contains("Cave", StringComparison.OrdinalIgnoreCase)
                            || sm.Contains("Falls", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("Cave", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)))
                        {
                            LogLine($"  PAK[{Path.GetFileNameWithoutExtension(p)}]: {t} '{n}' sm='{sm}' pos=({ax:0.0},{ay:0.0},{az:0.0})m d={d:0.0}m");
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  CELL_ERR '{cell.Path}': {ex.Message}"); }
            }
            LogLine("=== SKIPPED ACTOR TYPES IN NEARBY CELLS ===");
            foreach (var kv in skippedSummary.OrderByDescending(k => k.Value))
                LogLine($"  {kv.Key} = {kv.Value}");

            // 4. Check ALL scene StaticMeshRenderers overlapping targetPt radius 120m (cliffs/rocks/waterfalls/arch/terrain)
            LogLine("=== LOADED SCENE ACTORS NEAR TARGET (d<120m, rock/cliff/arch/cave/falls/terrain) ===");
            foreach (var item in snap)
            {
                if (item.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("Cave", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("Falls", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase))
                {
                    var pos = item.WorldMatrix.ExtractTranslation();
                    var d = MathF.Sqrt((pos.X - targetPt.X) * (pos.X - targetPt.X) + (pos.Z - targetPt.Z) * (pos.Z - targetPt.Z));
                    if (d < 120f)
                        LogLine($"  SCENE: '{item.Name}' H={item.HlodLevel} mat='{item.Renderer.PrimaryMaterial?.SourceName ?? "-"}' pos=({pos.X:0.0},{pos.Y:0.0},{pos.Z:0.0})m d={d:0.0}m");
                }
            }

            AtomicWriteText(Path.Combine(scopeDir, "slurp_cliff_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[SLURP_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "slurp_cliff_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }


    private static async Task RunV4221AuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "v4221_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[V4221_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(300);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            // Exact user screenshot camera poses (media_1797866263702 & media_1797866490137)
            var cam1 = new TestCameraSpec { Id = "cam1_snow_peak_pillar", Map = targetMap.MapInfo.Name, X = 558.1, Y = 252.5, Z = -482.1, Yaw = -83.4, Pitch = -17.4, UseTextures = true, ShowWater = true };
            var cam2 = new TestCameraSpec { Id = "cam2_snow_roads_wall", Map = targetMap.MapInfo.Name, X = 263.9, Y = 342.1, Z = 348.4, Yaw = 12.5, Pitch = -24.6, UseTextures = true, ShowWater = true };
            // Also include a central city view facing dense buildings for Terrain+City perf benchmark
            var camCity = new TestCameraSpec { Id = "cam_city_dense", Map = targetMap.MapInfo.Name, X = 250.0, Y = 110.0, Z = -120.0, Yaw = -135.0, Pitch = -14.0, UseTextures = true, ShowWater = true };

            var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                targetMap, [cam1, cam2, camCity], LogLine, maxCells: 140, includeHlodCompleteness: true);

            LogLine($"Loaded '{loadedMap.MapInfo.Name}' in {loadMs}ms | PeakRAM={peakRamMb}MB | Meshes={vm.MeshCount}");
            var meshSys = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()
                          ?? throw new InvalidOperationException("MeshRenderSystem missing");

            async Task SetState(bool terrain, bool grass, bool shadows, bool includeHlods, int objLodMode, FortnitePorting.Rendering.Core.ERenderViewMode mode, int targetFpsMode = 3)
            {
                var vmOpt = vm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? vm.ViewModes[0];
                var lodOpt = vm.ObjectLodModeOptions.FirstOrDefault(o => o.Mode == objLodMode) ?? vm.ObjectLodModeOptions[0];
                var fpsOpt = vm.TargetFpsOptions.FirstOrDefault(f => f.Mode == targetFpsMode) ?? vm.TargetFpsOptions[^1];
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.UseTextures = true;
                    vm.ShowWater = true;
                    vm.ShowGrid = false;
                    vm.EnableSkyClouds = true;
                    vm.EnableFog = true;
                    vm.TerrainLodAggressiveness = 3.0f;
                    vm.TerrainFoliageDensity = 1.50f;
                    vm.ShowGeneratedTerrainFoliage = grass;
                    vm.EnableShadows = shadows;
                    vm.IncludeHlods = includeHlods;
                    vm.SelectedObjectLodMode = lodOpt;
                    vm.SelectedViewMode = vmOpt;
                    vm.SelectedTargetFps = fpsOpt;
                    vm.LimitBackgroundFps = false;
                    if (vm.ShowTerrain != terrain) vm.ShowTerrain = terrain;
                });
                await Task.Delay(terrain ? 650 : 350);
            }

            async Task Shot(string fileName, TestCameraSpec cam, bool includeHlods = true, int objLodMode = 0, bool terrain = true, FortnitePorting.Rendering.Core.ERenderViewMode mode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit)
            {
                await SetState(terrain, grass: true, shadows: true, includeHlods, objLodMode, mode, targetFpsMode: 0);
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, cam.X, cam.Y, cam.Z, cam.Yaw, cam.Pitch);
                });
                await Task.Delay(600);
                var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, fileName), 90);
                LogLine($"  SHOT[{fileName}] DC={meshSys.LastDrawCallCount}/{meshSys.LastTotalDrawCalls} Obj={meshSys.LastObjectsOnScreen} Vis={meshSys.LastVisibleCount} Tris={meshSys.LastRenderedTriangles:N0} FolTiles={meshSys.LastVisibleFoliageTiles} FolDC={meshSys.LastFoliageDrawCalls} FolTris={meshSys.LastFoliageTriangles:N0}");
            }

            await Shot("cam1_lit.jpg", cam1);
            await Shot("cam1_only_hlods.jpg", cam1, objLodMode: 3);
            await Shot("cam1_no_hlods.jpg", cam1, includeHlods: false);
            await Shot("cam1_lod_debug.jpg", cam1, mode: FortnitePorting.Rendering.Core.ERenderViewMode.LodDebug);

            await Shot("cam2_lit.jpg", cam2);
            await Shot("cam2_only_hlods.jpg", cam2, objLodMode: 3);
            await Shot("cam2_no_hlods.jpg", cam2, includeHlods: false);
            await Shot("cam2_lod_debug.jpg", cam2, mode: FortnitePorting.Rendering.Core.ERenderViewMode.LodDebug);

            // Dump HLOD cells + geometry for Cam 1 and Cam 2
            foreach (var (lbl, cam) in new[] { ("CAM1", cam1), ("CAM2", cam2) })
            {
                Vector3 cPos = new((float)cam.X, (float)cam.Y, (float)cam.Z), cFwd = Vector3.UnitZ;
                await SetState(true, true, true, true, 0, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 0);
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.Context!.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                    {
                        ApplyCameraPose(c, cam.X, cam.Y, cam.Z, cam.Yaw, cam.Pitch);
                        cPos = c.WorldPosition;
                        cFwd = c.Forward;
                    }
                    tcs.TrySetResult();
                });
                await tcs.Task;
                await Task.Delay(350);
                LogLine($"=== {lbl} DIAGNOSTICS pos={cPos} fwd={cFwd} ===");
                LogLine(meshSys.DumpAreaAndHlodDiagnostics(cPos, cFwd, 1200f, 85));
            }

            // Capture NoTerrain comparison shots (also warms cached terrain proxies)
            await Shot("cam1_no_terrain.jpg", cam1, terrain: false);
            await Shot("cam2_no_terrain.jpg", cam2, terrain: false);

            // Re-enable terrain for full matrix benchmark (all Terrain=ON runs first, then Terrain=OFF runs)
            await SetState(true, true, true, true, 0, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 3);
            for (var w = 0; w < 20 && vm.IsLoadingTerrain; w++) await Task.Delay(250);
            await Task.Delay(1000);

            async Task Bench(string label, TestCameraSpec baseCam, bool terrain, bool grass, bool shadows, int objLodMode, bool flySweep)
            {
                await SetState(terrain, grass, shadows, includeHlods: true, objLodMode, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, targetFpsMode: 3);
                if (terrain)
                    for (var w = 0; w < 20 && vm.IsLoadingTerrain; w++) await Task.Delay(250);

                vm.Context!.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, baseCam.X, baseCam.Y, baseCam.Z, baseCam.Yaw, baseCam.Pitch);
                });
                await Task.Delay(450);

                vm.Context.StartFrameTimeRecording();
                meshSys.ShadowPassCounter = 0;
                meshSys.ShadowMsAccumulator = 0.0;
                double sumCull = 0, sumBatch = 0, sumDraw = 0, sumTz = 0, sumOz = 0, sumTc = 0, sumOc = 0, sumMc = 0, sumFol = 0, sumWat = 0, sumTr = 0, sumGpu = 0;
                int samples = 0;
                var steps = flySweep ? 55 : 40;
                for (var s = 0; s < steps; s++)
                {
                    if (flySweep)
                    {
                        var phase = s * 0.08;
                        var px = baseCam.X + Math.Sin(phase) * 180.0;
                        var pz = baseCam.Z + Math.Cos(phase) * 180.0;
                        var pyaw = baseCam.Yaw + s * 2.1;
                        vm.Context.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } c)
                                ApplyCameraPose(c, px, baseCam.Y, pz, pyaw, baseCam.Pitch);
                        });
                    }
                    await Task.Delay(28);
                    sumCull += meshSys.LastCullMs;
                    sumBatch += meshSys.LastBatchMs;
                    sumDraw += meshSys.LastDrawMs;
                    sumTz += meshSys.LastTerrainZMs;
                    sumOz += meshSys.LastOpaqueZMs;
                    sumTc += meshSys.LastTerrainColorMs;
                    sumOc += meshSys.LastOpaqueMdiMs;
                    sumMc += meshSys.LastMaskedMdiMs;
                    sumFol += meshSys.LastFoliageMs;
                    sumWat += meshSys.LastWaterMs;
                    sumTr += meshSys.LastTransMs;
                    sumGpu += vm.Context.LastGpuFrameMs;
                    samples++;
                }
                var (frames, avgFps, low1Fps, p95Ms, maxMs) = vm.Context.StopFrameTimeRecording();
                var shRuns = meshSys.ShadowPassCounter;
                var sumSh = meshSys.ShadowMsAccumulator;
                var n = Math.Max(1, samples);
                LogLine($"  BENCH[{label}] frames={frames} avgFPS={avgFps:0.0} 1%={low1Fps:0.0} p95={p95Ms:0.00}ms max={maxMs:0.00}ms GPU={sumGpu/n:0.00}ms | Cull={sumCull/n:0.00} Batch={sumBatch/n:0.00} Draw={sumDraw/n:0.00} | TZ={sumTz/n:0.00} OZ={sumOz/n:0.00} TC={sumTc/n:0.00} OC={sumOc/n:0.00} MC={sumMc/n:0.00} Fol={sumFol/n:0.00}({meshSys.LastVisibleFoliageTiles}t/{meshSys.LastFoliageDrawCalls}dc/{meshSys.LastFoliageTriangles/1000}k) Wat={sumWat/n:0.00} Tr={sumTr/n:0.00} Sh={(shRuns > 0 ? sumSh/shRuns : 0):0.00}(x{shRuns}) | DC={meshSys.LastDrawCallCount}/{meshSys.LastTotalDrawCalls} Obj={meshSys.LastObjectsOnScreen}");
            }

            LogLine("=== PERF MATRIX (Uncapped TargetFpsMode=3, LimitBackgroundFps=false) ===");
            // Ground-level dense city view where 3D grass is actually visible!
            var camGroundCity = new TestCameraSpec { Id = "cam_ground_city", Map = targetMap.MapInfo.Name, X = 420.0, Y = 58.0, Z = -460.0, Yaw = -120.0, Pitch = -8.0, UseTextures = true, ShowWater = true };
            await Bench("0_GroundCity_Terr_Grass_Shad", camGroundCity, true, true, true, 0, false);
            await Bench("1_Cam1_Terr_Grass_Shad", cam1, true, true, true, 0, false);
            await Bench("2_Cam1_Terr_NoGrass_Shad", cam1, true, false, true, 0, false);
            await Bench("3_Cam1_Terr_Grass_NoShad", cam1, true, true, false, 0, false);
            await Bench("4_Cam1_OnlyHLOD_Terr_Grass_Shad", cam1, true, true, true, 3, false);
            await Bench("5_Fly_Terr_Grass_Shad", camCity, true, true, true, 0, true);
            await Bench("6_Fly_Terr_NoGrass_Shad", camCity, true, false, true, 0, true);
            await Bench("7_Fly_Terr_Grass_NoShad", camCity, true, true, false, 0, true);
            await Bench("8_Cam1_NoTerr_Shad", cam1, false, false, true, 0, false);
            await Bench("9_Cam1_NoTerr_NoShad", cam1, false, false, false, 0, false);
            await Bench("10_Fly_NoTerr_Shad", camCity, false, false, true, 0, true);
            await Bench("11_Fly_NoTerr_NoShad", camCity, false, false, false, 0, true);
            await Bench("12_GroundCity_NoTerr_Shad", camGroundCity, false, false, true, 0, false);

            AtomicWriteText(Path.Combine(scopeDir, "v4221_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[V4221_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "v4221_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunV4222AuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "v4222_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[V4222_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(300);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;

            // 1. VFS search for Vega road textures & target materials
            var keyMatches = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && (
                    k.Contains("MI_Vega_Roads_TwoLane_Straight", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("M_Vega_Roads_Base", StringComparison.OrdinalIgnoreCase)
                    || (k.Contains("Vega_Roads", StringComparison.OrdinalIgnoreCase) && k.Contains("Texture", StringComparison.OrdinalIgnoreCase))
                    || k.Contains("MI_MegaWall_Master_3Layer", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("M_4Layer_Vega_MegaWall", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("BSG_MegaWall_Wall_Btm_A_A", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("SM_MegaWall_Wall_Top_A_A", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("tripo_mat_3fa69eda", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("tripo_mat_44cbcc23", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("M_LandmassCliffEdge_01_Inst_New_East_Lighter", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("M_VegaVistaMountain_Prop2", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("T_MegaWall_Trim", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("T_Vega_Road", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k)
                .ToList();

            LogLine($"=== VFS MATCHES ({keyMatches.Count}) ===");
            foreach (var f in keyMatches)
                LogLine($"  FILE: {f}");

            // Dump full material / blueprint properties for every matched key (limit 35)
            var toInspect = keyMatches.Where(k =>
                k.Contains("MI_Vega_Roads_TwoLane_Straight", StringComparison.OrdinalIgnoreCase)
                || k.Contains("M_Vega_Roads_Base", StringComparison.OrdinalIgnoreCase)
                || k.Contains("MI_MegaWall_Master_3Layer", StringComparison.OrdinalIgnoreCase)
                || k.Contains("M_4Layer_Vega_MegaWall", StringComparison.OrdinalIgnoreCase)
                || k.Contains("BSG_MegaWall_Wall_Btm_A_A", StringComparison.OrdinalIgnoreCase)
                || k.Contains("tripo_mat_3fa69eda", StringComparison.OrdinalIgnoreCase)
                || k.Contains("tripo_mat_44cbcc23", StringComparison.OrdinalIgnoreCase)
                || k.Contains("M_LandmassCliffEdge_01_Inst_New_East_Lighter", StringComparison.OrdinalIgnoreCase)
                || k.Contains("M_VegaVistaMountain_Prop2", StringComparison.OrdinalIgnoreCase))
                .Take(25)
                .ToList();

            foreach (var fullKey in toInspect)
            {
                var pkgPath = fullKey[..^7];
                LogLine($"=== PAK DUMP: {pkgPath} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(pkgPath);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("EditorOnlyData", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("Material", StringComparison.OrdinalIgnoreCase))
                            DumpAuditMaterial(ex, LogLine);
                        else
                            DumpAuditObject(ex, LogLine, 45);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 2. Also dump Vega_Roads folder textures (find ALL asphalt/road textures)
            var roadTex = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("Road", StringComparison.OrdinalIgnoreCase))
                    && k.Contains("TwoLane", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k).Take(40).ToList();
            LogLine($"=== TWOLANE ASSETS ({roadTex.Count}) ===");
            foreach (var f in roadTex) LogLine($"  {f}");

            // 3. Load Vega_Terrain (1st load) -> audit translucent/roads/MegaWall/Vista + capture Lit + NoTex
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            var camRoad = new TestCameraSpec { Id = "cam_road", Map = targetMap.MapInfo.Name, X = 263.9, Y = 342.1, Z = 348.4, Yaw = 12.5, Pitch = -24.6, UseTextures = true, ShowWater = true };
            var camRoadClose = new TestCameraSpec { Id = "cam_road_close", Map = targetMap.MapInfo.Name, X = 640.0, Y = 85.0, Z = -325.0, Yaw = -10.0, Pitch = -52.0, UseTextures = true, ShowWater = true };
            var camGrassSlope = new TestCameraSpec { Id = "cam_grass_slope", Map = targetMap.MapInfo.Name, X = -314.3, Y = 42.0, Z = -931.3, Yaw = 81.6, Pitch = 0.9, UseTextures = true, ShowWater = true };
            var camWall = new TestCameraSpec { Id = "cam_wall", Map = targetMap.MapInfo.Name, X = 700.0, Y = 210.0, Z = -280.0, Yaw = 45.0, Pitch = -10.0, UseTextures = true, ShowWater = true };
            var camCity = new TestCameraSpec { Id = "cam_city", Map = targetMap.MapInfo.Name, X = 560.0, Y = 85.0, Z = -520.0, Yaw = 125.0, Pitch = -18.0, UseTextures = true, ShowWater = true };

            var (vm, _, loadMs1, ram1) = await StreamMapCellsForTestAsync(
                targetMap, [camRoad, camRoadClose, camGrassSlope, camWall, camCity], LogLine, maxCells: 96, includeHlodCompleteness: true);
            LogLine($"=== LOAD #1 DONE: {loadMs1}ms | PeakRAM={ram1}MB | Meshes={vm.MeshCount} ===");
            var meshSys = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()
                          ?? throw new InvalidOperationException("MeshRenderSystem missing");
            LogLine(meshSys.DumpV4222SceneAudit());

            async Task Capture(string file, TestCameraSpec cam, bool useTex, bool terrain, bool windows = true)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.UseTextures = useTex;
                    vm.ShowWater = true;
                    vm.ShowGrid = false;
                    vm.EnableSkyClouds = true;
                    vm.EnableFog = true;
                    vm.EnableTranslucentWindows = windows;
                    vm.LimitBackgroundFps = false;
                    if (vm.ShowTerrain != terrain) vm.ShowTerrain = terrain;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, cam.X, cam.Y, cam.Z, cam.Yaw, cam.Pitch);
                });
                await Task.Delay(700);
                var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, file), 90);
                var mid = ((h / 2) * w + (w / 2)) * 4;
                LogLine($"  SHOT[{file}] centerRGBA=({rgba[mid]},{rgba[mid+1]},{rgba[mid+2]},{rgba[mid+3]}) DC={meshSys.LastDrawCallCount}/{meshSys.LastTotalDrawCalls} Obj={meshSys.LastObjectsOnScreen} Vis={meshSys.LastVisibleCount} TransTris={meshSys.LastTranslucentTriangles} TransMs={meshSys.LastTransMs:0.00}");
            }

            await Capture("load1_road_lit.jpg", camRoad, true, true);
            await Capture("load1_road_close.jpg", camRoadClose, true, true);
            await Capture("load1_grass_slope.jpg", camGrassSlope, true, true);
            await Capture("load1_wall_lit.jpg", camWall, true, true);
            await Capture("load1_city_win_on.jpg", camCity, true, true, windows: true);
            await Capture("load1_city_win_off.jpg", camCity, true, true, windows: false);
            await Capture("load1_notex_noterr.jpg", camRoad, false, false);

            // 4. Repro 2nd load inside SAME viewer window (user reports yellow/white centered rect on 2nd+ load!)
            LogLine("=== STARTING LOAD #2 (SAME WINDOW) ===");
            var (_, _, loadMs2, ram2) = await StreamMapCellsForTestAsync(
                targetMap, [camRoad, camWall, camCity], LogLine, maxCells: 64, includeHlodCompleteness: true);
            LogLine($"=== LOAD #2 DONE: {loadMs2}ms | PeakRAM={ram2}MB | Meshes={vm.MeshCount} ===");
            await Capture("load2_notex_noterr.jpg", camRoad, false, false);
            await Capture("load2_lit.jpg", camWall, true, true);

            AtomicWriteText(Path.Combine(scopeDir, "v4222_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[V4222_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "v4222_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunV4222PakDumpAsync(string outDir)
    {
        var scopeDir = Path.Combine(outDir, "v4222_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[V4222_PAK] {Line}", line); }
        try
        {
            await MapVM.Initialize();
            var provider = UEParse.Provider;
            var targets = new[]
            {
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Roads/Material/TwoLane/MI_Vega_Roads_TwoLane_Straight",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Roads/Material/TwoLane/MI_Vega_Roads_TwoLane_Parent",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Roads/Material/M_Vega_Roads_Base",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/Materials/MI_MegaWall_Master_3Layer",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/TextureData/TD_MegaWall_Trim_A_B_Bottom",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/TextureData/TD_MegaWall_Trim_A_B",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/TextureData/TD_MegaWall_Trim_A_C",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/TextureData/TD_MegaWall_Trim_Metal_A_B",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/Mesh/SM_MegaWall_Wall_Top_A_A",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/M_VegaVistaMountain_Prop2",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/TwinPeak/tripo_mat_3fa69eda",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/TwinPeak/tripo_mat_3fa69eda_Inst_Darker",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/SinglePeak/tripo_mat_44cbcc23",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/CliffEdge/M_LandmassCliffEdge_01_Inst_New_East_Lighter",
            };
            foreach (var p in targets)
            {
                LogLine($"=== {p} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(p);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("EditorOnlyData", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("Material", StringComparison.OrdinalIgnoreCase))
                            DumpAuditMaterial(ex, LogLine);
                        else
                            DumpAuditObject(ex, LogLine, 45);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // Dump all textures under Vega/Content/Terrain/Roads/
            var roadFiles = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains("Vega/Content/Terrain/Roads/", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k).ToList();
            LogLine($"=== ALL VEGA ROAD FILES ({roadFiles.Count}) ===");
            foreach (var rf in roadFiles) LogLine($"  {rf}");

            // Check any Material on HLOD for MegaWall!
            var mwHlod = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains("MegaWall", StringComparison.OrdinalIgnoreCase) && (k.Contains("HLOD", StringComparison.OrdinalIgnoreCase) || k.Contains("TextureData", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k).Take(40).ToList();
            LogLine($"=== MEGAWALL TD/HLOD FILES ({mwHlod.Count}) ===");
            foreach (var f in mwHlod) LogLine($"  {f}");

            // Check AsphaltRoad1_rgb pixel layout across horizontal scanline (edge -> lane -> center -> lane -> edge)!
            LogLine("=== ASPHALTROAD1_RGB + MEGAWALL DIFFUSE PIXEL STATS ===");
            foreach (var texPath in new[]
            {
                "FortniteGame/Content/Athena/Apollo/Environments/Landscape/Textures/Roads/AsphaltRoad1_rgb",
                "FortniteGame/Content/Athena/Apollo/Environments/Landscape/Textures/Roads/AsphaltRoad1_normal",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/Textures/T_MegaWall_Trim_A_A_D",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/Textures/T_MegaWall_Trim_A_B_D",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/Content/Textures/T_MegaWall_Trim_A_C_D",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/TwinPeak/tripo_image_3fa69eda_0",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista/VegaVista/CliffEdge/texture_0",
            })
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(texPath);
                    var tex = pkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>().FirstOrDefault();
                    if (tex is null) { LogLine($"  TEX {texPath}: <not found>"); continue; }
                    var bmp = tex.Decode(256, FortnitePorting.Shared.Options.SharedExportOptions.Default);
                    if (bmp is null) { LogLine($"  TEX {tex.Name}: {tex.PlatformData?.SizeX ?? 0}x{tex.PlatformData?.SizeY ?? 0} srgb={tex.SRGB} fmt={tex.Format} decode=<null>"); continue; }
                    var bytes = bmp.Data;
                    int w = bmp.Width, h = bmp.Height;
                    long sr = 0, sg = 0, sb2 = 0, sa = 0, n = w * h;
                    for (var pi = 0; pi < bytes.Length - 3; pi += 4)
                    {
                        sb2 += bytes[pi]; sg += bytes[pi + 1]; sr += bytes[pi + 2]; sa += bytes[pi + 3];
                    }
                    LogLine($"  TEX {tex.Name}: raw={tex.PlatformData?.SizeX ?? 0}x{tex.PlatformData?.SizeY ?? 0} dec={w}x{h} srgb={tex.SRGB} fmt={tex.Format} avgRGBA=({sr/(double)n:0.0},{sg/(double)n:0.0},{sb2/(double)n:0.0},{sa/(double)n:0.0})");
                    if (tex.Name.Contains("AsphaltRoad1_rgb", StringComparison.OrdinalIgnoreCase))
                    {
                        var bmpHi = tex.Decode(512, FortnitePorting.Shared.Options.SharedExportOptions.Default);
                        if (bmpHi is not null)
                        {
                            int hw = bmpHi.Width, hh = bmpHi.Height;
                            var hb = bmpHi.Data;
                            var rgba = new byte[hw * hh * 4];
                            var chR = new byte[hw * hh * 4];
                            var chG = new byte[hw * hh * 4];
                            var chB = new byte[hw * hh * 4];
                            for (var p = 0; p < hw * hh * 4; p += 4)
                            {
                                byte cb = hb[p], cg = hb[p + 1], cr = hb[p + 2];
                                rgba[p] = cr; rgba[p + 1] = cg; rgba[p + 2] = cb; rgba[p + 3] = 255;
                                chR[p] = cr; chR[p + 1] = cr; chR[p + 2] = cr; chR[p + 3] = 255;
                                chG[p] = cg; chG[p + 1] = cg; chG[p + 2] = cg; chG[p + 3] = 255;
                                chB[p] = cb; chB[p + 1] = cb; chB[p + 2] = cb; chB[p + 3] = 255;
                            }
                            SaveRgbaJpg(rgba, hw, hh, Path.Combine(scopeDir, "AsphaltRoad1_rgb.jpg"), 92);
                            SaveRgbaJpg(chR, hw, hh, Path.Combine(scopeDir, "AsphaltRoad1_R.jpg"), 92);
                            SaveRgbaJpg(chG, hw, hh, Path.Combine(scopeDir, "AsphaltRoad1_G.jpg"), 92);
                            SaveRgbaJpg(chB, hw, hh, Path.Combine(scopeDir, "AsphaltRoad1_B.jpg"), 92);
                            var hrow = hh / 2;
                            var rRanges = new StringBuilder("    R_ACTIVE(x/512): ");
                            var gRanges = new StringBuilder("    G_ACTIVE(x/512): ");
                            var bRanges = new StringBuilder("    B_PAV(x/512): ");
                            for (var x = 0; x < hw; x++)
                            {
                                var off = (hrow * hw + x) * 4;
                                byte cb = hb[off], cg = hb[off + 1], cr = hb[off + 2];
                                if (cr > 20) rRanges.Append($"{x}:{cr} ");
                                if (cg > 20) gRanges.Append($"{x}:{cg} ");
                                if (cb > 30 && (x == 0 || hb[off - 4] <= 30 || x == hw - 1 || (x + 1 < hw && hb[off + 4] <= 30)))
                                    bRanges.Append($"{x}:{cb} ");
                            }
                            LogLine($"    AsphaltRoad1_rgb hi={hw}x{hh}");
                            LogLine(rRanges.ToString());
                            LogLine(gRanges.ToString());
                            LogLine(bRanges.ToString());
                        }
                    }
                    else if (tex.Name.Contains("AsphaltRoad1_normal", StringComparison.OrdinalIgnoreCase))
                    {
                        var bmpN = tex.Decode(512, FortnitePorting.Shared.Options.SharedExportOptions.Default);
                        if (bmpN is not null)
                        {
                            var nb = bmpN.Data;
                            var nrgba = new byte[bmpN.Width * bmpN.Height * 4];
                            for (var p = 0; p < nrgba.Length; p += 4)
                            {
                                nrgba[p] = nb[p + 2]; nrgba[p + 1] = nb[p + 1]; nrgba[p + 2] = nb[p]; nrgba[p + 3] = 255;
                            }
                            SaveRgbaJpg(nrgba, bmpN.Width, bmpN.Height, Path.Combine(scopeDir, "AsphaltRoad1_normal.jpg"), 92);
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  TEX {texPath}: ERR {ex.Message}"); }
            }

            AtomicWriteText(Path.Combine(scopeDir, "v4222_pak.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[V4222_PAK] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "v4222_pak_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunV4224AuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "v4224_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[V4224_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(300);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;

            // 1. Pak dump of M_DirtPath*, Road Fade/Transition, MegaWall TD & HLOD_19
            var dirtKeys = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && (
                    k.Contains("M_DirtPath", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("DirtPath_End", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("TwoLane_Fade", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("MI_Vega_Roads_TwoLane_End", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("RoadTypeEdgeFalloff", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("LargeIndestructible_HLOD_19", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("LowCloudUnderFog", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("LowCloudCover_Vega", StringComparison.OrdinalIgnoreCase)
                    || (k.Contains("MegaWall", StringComparison.OrdinalIgnoreCase) && k.Contains("Wall_Top_A_A", StringComparison.OrdinalIgnoreCase))))
                .OrderBy(k => k).Take(35).ToList();
            LogLine($"=== V4224 PAK KEYS ({dirtKeys.Count}) ===");
            foreach (var f in dirtKeys) LogLine($"  {f}");

            foreach (var fullKey in dirtKeys.Where(k =>
                k.Contains("M_DirtPath", StringComparison.OrdinalIgnoreCase)
                || k.Contains("TwoLane_Fade", StringComparison.OrdinalIgnoreCase)
                || k.Contains("LowCloudUnderFog", StringComparison.OrdinalIgnoreCase)
                || k.Contains("LowCloudCover_Vega", StringComparison.OrdinalIgnoreCase)
                || k.Contains("Wall_Top_A_A", StringComparison.OrdinalIgnoreCase)).Take(12))
            {
                var pkgPath = fullKey[..^7];
                LogLine($"=== PAK DUMP: {pkgPath} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(pkgPath);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("EditorOnlyData", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("Material", StringComparison.OrdinalIgnoreCase))
                            DumpAuditMaterial(ex, LogLine);
                        else
                            DumpAuditObject(ex, LogLine, 35);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 2. Load Vega_Terrain covering cloud poses, MegaWall, city, water, roads
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            var camCloudA = new TestCameraSpec { Id = "cloud_a", Map = targetMap.MapInfo.Name, X = -1464.9, Y = 1187.6, Z = 641.3, Yaw = -26.8, Pitch = -16.9, UseTextures = true, ShowWater = true };
            var camCloudB = new TestCameraSpec { Id = "cloud_b", Map = targetMap.MapInfo.Name, X = -1111.5, Y = 1196.8, Z = 39.5, Yaw = -15.4, Pitch = -22.9, UseTextures = true, ShowWater = true };
            var camWall   = new TestCameraSpec { Id = "wall",    Map = targetMap.MapInfo.Name, X = 700.0, Y = 210.0, Z = -280.0, Yaw = 45.0, Pitch = -10.0, UseTextures = true, ShowWater = true };
            var camCity   = new TestCameraSpec { Id = "city",    Map = targetMap.MapInfo.Name, X = 560.0, Y = 100.0, Z = -520.0, Yaw = 125.0, Pitch = -18.0, UseTextures = true, ShowWater = true };
            var camRoad   = new TestCameraSpec { Id = "road_ov", Map = targetMap.MapInfo.Name, X = 560.0, Y = 160.0, Z = -420.0, Yaw = 100.0, Pitch = -35.0, UseTextures = true, ShowWater = true };
            var camOcean  = new TestCameraSpec { Id = "ocean",   Map = targetMap.MapInfo.Name, X = 1200.0, Y = 95.0, Z = -900.0, Yaw = -135.0, Pitch = -18.0, UseTextures = true, ShowWater = true };

            var (vm, _, loadMs, ramMb) = await StreamMapCellsForTestAsync(
                targetMap, [camCloudA, camCloudB, camWall, camCity, camRoad, camOcean],
                LogLine, maxCells: 140, includeHlodCompleteness: true);
            LogLine($"=== LOAD DONE: {loadMs}ms | PeakRAM={ramMb}MB | Meshes={vm.MeshCount} ===");

            var mrs = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()
                      ?? throw new InvalidOperationException("MeshRenderSystem missing");
            var s = FortnitePorting.Rendering.Core.Scene.CurrentRenderSettings;

            // Dump full scene audit!
            foreach (var ln in mrs.DumpV4224SceneAudit(vm.Scene?.ActiveCamera?.WorldPosition ?? default).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                LogLine(ln.TrimEnd('\r'));

            // Helper to apply camera and capture
            async Task CaptureAsync(string name, TestCameraSpec cam, FortnitePorting.Rendering.Core.ERenderViewMode viewMode, bool showWater, bool showGrass, bool showShadows, bool enableSsr)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    var vmOpt = vm.ViewModes.FirstOrDefault(v => v.Mode == viewMode) ?? vm.ViewModes[0];
                    vm.SelectedViewMode = vmOpt;
                    s.ViewMode = viewMode;
                    vm.UseTextures = true;
                    s.UseTextures = true;
                    if (!vm.ShowTerrain) vm.ShowTerrain = true;
                    vm.ShowWater = showWater;
                    s.ShowWater = showWater;
                    vm.ShowGeneratedTerrainFoliage = showGrass;
                    s.ShowGroundFoliage = showGrass;
                    vm.EnableShadows = showShadows;
                    s.EnableShadows = showShadows;
                    vm.EnableWaterSsr = enableSsr;
                    s.EnableWaterSsr = enableSsr;
                    vm.EnableTranslucentWindows = true;
                    s.EnableTranslucentWindows = true;
                    vm.LimitBackgroundFps = false;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, cam.X, cam.Y, cam.Z, cam.Yaw, cam.Pitch);
                });
                await Task.Delay(750);
                var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, name), 90);
                var mid = ((h / 2) * w + (w / 2)) * 4;
                LogLine($"  SHOT[{name}] DC={mrs.LastDrawCallCount}/{mrs.LastTotalDrawCalls} Obj={mrs.LastObjectsOnScreen} Vis={mrs.LastVisibleCount} WatTris={mrs.LastWaterTriangles} WatMs={mrs.LastWaterMs:0.00} FolTris={mrs.LastFoliageTriangles} FolDC={mrs.LastFoliageDrawCalls} FolMs={mrs.LastFoliageMs:0.00} TransTris={mrs.LastTranslucentTriangles} TransMs={mrs.LastTransMs:0.00} DrawMs={mrs.LastDrawMs:0.00} GpuMs={vm.Context.LastGpuFrameMs:0.00} center=({rgba[mid]},{rgba[mid+1]},{rgba[mid+2]},{rgba[mid+3]})");
            }

            await CaptureAsync("cloud_a_vfx.jpg", camCloudA, FortnitePorting.Rendering.Core.ERenderViewMode.VfxDebug, true, true, false, false);
            await CaptureAsync("cloud_b_vfx.jpg", camCloudB, FortnitePorting.Rendering.Core.ERenderViewMode.VfxDebug, true, true, false, false);
            await CaptureAsync("cloud_a_lit.jpg", camCloudA, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, true, true, true, true);
            await CaptureAsync("cloud_b_lit.jpg", camCloudB, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, true, true, true, true);
            await CaptureAsync("wall_lit.jpg",    camWall,   FortnitePorting.Rendering.Core.ERenderViewMode.Lit, true, true, true, true);
            await CaptureAsync("road_ov_lit.jpg", camRoad,   FortnitePorting.Rendering.Core.ERenderViewMode.Lit, true, true, true, true);
            await CaptureAsync("ocean_lit.jpg",   camOcean,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, true, true, true, true);

            // Water / SSR / Grass / Shadow micro-benchmark at camOcean AND camCity!
            LogLine("=== PERF MATRIX (UNCAPPED TargetFpsMode=3, 700ms window) ===");
            async Task BenchAsync(string label, TestCameraSpec cam, bool wat, bool ssr, bool grass, bool shad)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Lit) ?? vm.ViewModes[0];
                    s.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
                    vm.SelectedTargetFps = vm.TargetFpsOptions.FirstOrDefault(f => f.Mode == 3) ?? vm.TargetFpsOptions[^1];
                    vm.ShowWater = wat; s.ShowWater = wat;
                    vm.EnableWaterSsr = ssr; s.EnableWaterSsr = ssr;
                    vm.ShowGeneratedTerrainFoliage = grass; s.ShowGroundFoliage = grass;
                    vm.EnableShadows = shad; s.EnableShadows = shad;
                    vm.LimitBackgroundFps = false;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, cam.X, cam.Y, cam.Z, cam.Yaw, cam.Pitch);
                });
                await Task.Delay(500);
                mrs.ShadowPassCounter = 0;
                mrs.ShadowMsAccumulator = 0;
                vm.Context!.StartFrameTimeRecording();
                double sumWat = 0, sumFol = 0, sumDraw = 0, sumGpu = 0, sumTr = 0;
                int n = 0;
                var end = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(0.7 * System.Diagnostics.Stopwatch.Frequency);
                while (System.Diagnostics.Stopwatch.GetTimestamp() < end)
                {
                    await Task.Delay(35);
                    sumWat += mrs.LastWaterMs;
                    sumFol += mrs.LastFoliageMs;
                    sumDraw += mrs.LastDrawMs;
                    sumGpu += vm.Context.LastGpuFrameMs;
                    sumTr += mrs.LastTransMs;
                    n++;
                }
                var (frames, avgFps, low1Fps, p95Ms, maxMs) = vm.Context.StopFrameTimeRecording();
                var d = Math.Max(1, n);
                var shRuns = mrs.ShadowPassCounter;
                var shMs = shRuns > 0 ? mrs.ShadowMsAccumulator / shRuns : 0;
                LogLine($"  BENCH {label,-30} | frames={frames,3} avgFPS={avgFps,6:0.0} 1%={low1Fps,5:0.0} p95={p95Ms,5:0.2}ms | GPU={sumGpu/d,5:0.2}ms Draw={sumDraw/d,4:0.2}ms Wat={sumWat/d,4:0.2}ms({mrs.LastWaterTriangles}t) Fol={sumFol/d,4:0.2}ms({mrs.LastFoliageTriangles/1000}k,{mrs.LastFoliageDrawCalls}dc) Tr={sumTr/d,4:0.2}ms Sh={shMs,4:0.2}ms(x{shRuns}) | DC={mrs.LastTotalDrawCalls}");
            }

            await BenchAsync("Ocean_OFF_Grass_OFF_Shad_OFF", camOcean, false, false, false, false);
            await BenchAsync("Ocean_ON_SSR_OFF_Grass_OFF",   camOcean, true,  false, false, false);
            await BenchAsync("Ocean_ON_SSR_ON_Grass_OFF",    camOcean, true,  true,  false, false);
            await BenchAsync("Ocean_ON_SSR_ON_Grass_ON",     camOcean, true,  true,  true,  false);
            await BenchAsync("Ocean_ON_SSR_ON_Grass_Shad",   camOcean, true,  true,  true,  true);
            await BenchAsync("City_OFF_Grass_OFF_Shad_ON",   camCity,  false, false, false, true);
            await BenchAsync("City_ON_SSR_OFF_Grass_OFF",    camCity,  true,  false, false, true);
            await BenchAsync("City_ON_SSR_ON_Grass_ON_Shad", camCity,  true,  true,  true,  true);

            AtomicWriteText(Path.Combine(scopeDir, "v4224_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[V4224_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "v4224_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunV4225AuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "v4225_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[V4225_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;

            // 1. Pak search & dump for BreakableGlass_XLCity, CypressTree, Farmland / PepperFarm terrain layers, and MegaWall
            var keys = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && (
                    k.Contains("MI_BreakableGlass_XLCity", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("M_BreakableGlass_InteriorGlow_Master", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("CypressTree_D_A", StringComparison.OrdinalIgnoreCase)
                    || (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) && k.Contains("Cypress", StringComparison.OrdinalIgnoreCase) && k.Contains("Mat", StringComparison.OrdinalIgnoreCase))
                    || (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) && k.Contains("LayerInfo", StringComparison.OrdinalIgnoreCase))
                    || (k.Contains("BrightCalm", StringComparison.OrdinalIgnoreCase) && (k.Contains("Farm", StringComparison.OrdinalIgnoreCase) || k.Contains("Field", StringComparison.OrdinalIgnoreCase) || k.Contains("Soil", StringComparison.OrdinalIgnoreCase)))
                    || (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) && (k.Contains("Farmland", StringComparison.OrdinalIgnoreCase) || k.Contains("FarmField", StringComparison.OrdinalIgnoreCase) || k.Contains("Plow", StringComparison.OrdinalIgnoreCase) || k.Contains("Pepper", StringComparison.OrdinalIgnoreCase) && k.Contains("Terrain", StringComparison.OrdinalIgnoreCase)))
                    || (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) && k.Contains("MI_Vega_Terrain", StringComparison.OrdinalIgnoreCase))))
                .OrderBy(k => k).Take(45).ToList();
            LogLine($"=== V4225 PAK KEYS ({keys.Count}) ===");
            foreach (var f in keys) LogLine($"  {f}");

            foreach (var fullKey in keys.Where(k =>
                k.Contains("MI_BreakableGlass_XLCity", StringComparison.OrdinalIgnoreCase)
                || k.Contains("M_BreakableGlass_InteriorGlow_Master", StringComparison.OrdinalIgnoreCase)
                || k.Contains("CypressTree_D_A", StringComparison.OrdinalIgnoreCase)
                || k.Contains("Farmland", StringComparison.OrdinalIgnoreCase)
                || k.Contains("MI_Vega_Terrain", StringComparison.OrdinalIgnoreCase)
                || k.Contains("LayerInfo", StringComparison.OrdinalIgnoreCase)).Take(18))
            {
                var pkgPath = fullKey[..^7];
                LogLine($"=== PAK: {pkgPath} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(pkgPath);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("EditorOnlyData", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ex.ExportType.Contains("Material", StringComparison.OrdinalIgnoreCase))
                            DumpAuditMaterial(ex, LogLine);
                        else
                            DumpAuditObject(ex, LogLine, 35);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 2. Load Vega_Terrain around user's exact 2 screenshots + MegaWall
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            var camFarmRoad = new TestCameraSpec { Id = "farm_road", Map = targetMap.MapInfo.Name, X = -979.0, Y = 30.3, Z = 183.4, Yaw = 35.9, Pitch = -28.9, UseTextures = true, ShowWater = true };
            var camSnowDirt = new TestCameraSpec { Id = "snow_dirt", Map = targetMap.MapInfo.Name, X = -19.7, Y = 6.6, Z = 265.3, Yaw = 60.2, Pitch = -32.9, UseTextures = true, ShowWater = true };
            var camWall     = new TestCameraSpec { Id = "wall",      Map = targetMap.MapInfo.Name, X = 700.0, Y = 210.0, Z = -280.0, Yaw = 45.0, Pitch = -10.0, UseTextures = true, ShowWater = true };
            var camCypress  = new TestCameraSpec { Id = "cypress",   Map = targetMap.MapInfo.Name, X = -805.0, Y = 28.0, Z = 290.0, Yaw = 43.0, Pitch = -10.0, UseTextures = true, ShowWater = true };

            var (vm, _, loadMs, ramMb) = await StreamMapCellsForTestAsync(
                targetMap, [camFarmRoad, camSnowDirt, camWall],
                LogLine, maxCells: 140, includeHlodCompleteness: true);
            LogLine($"=== LOAD DONE: {loadMs}ms | PeakRAM={ramMb}MB | Meshes={vm.MeshCount} ===");

            // Standalone verification of MI_BreakableGlass_XLCity resolved Material values
            try
            {
                var glassMatObj = await UEParse.Provider.LoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(
                    "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_XLCity/Content/Materials/Glass/MI_BreakableGlass_XLCity");
                if (glassMatObj is not null)
                {
                    var gMat = new FortnitePorting.Rendering.Materials.Material(glassMatObj);
                    LogLine($"STANDALONE_GLASS 'MI_BreakableGlass_XLCity': archGlass={gMat.IsArchWindowGlass} trans={gMat.IsTranslucent} unlit={gMat.IsUnlit} tint=({gMat.BaseColorTint.X:0.000},{gMat.BaseColorTint.Y:0.000},{gMat.BaseColorTint.Z:0.000}) cut={gMat.AlphaCutoff:0.00} diff0='{gMat.Diffuse[0]?.DebugName}'");
                }
            }
            catch (Exception gex) { LogLine($"STANDALONE_GLASS_ERR: {gex.Message}"); }

            var mrs = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()
                      ?? throw new InvalidOperationException("MeshRenderSystem missing");
            var s = FortnitePorting.Rendering.Core.Scene.CurrentRenderSettings;

            // Dump CypressTree + Oak/Umbrella comparison + BreakableGlass_XLCity + roads near (-979,30,183)
            var dump = mrs.DumpV4225SceneAudit();
            foreach (var ln in dump.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                LogLine(ln.TrimEnd('\r'));

            async Task CaptureAsync(string name, TestCameraSpec cam, FortnitePorting.Rendering.Core.ERenderViewMode mode)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? vm.ViewModes[0];
                    s.ViewMode = mode;
                    vm.UseTextures = true; s.UseTextures = true;
                    if (!vm.ShowTerrain) vm.ShowTerrain = true;
                    vm.ShowWater = true; s.ShowWater = true;
                    vm.ShowGeneratedTerrainFoliage = true; s.ShowGroundFoliage = true;
                    vm.EnableShadows = true; s.EnableShadows = true;
                    vm.EnableTranslucentWindows = true; s.EnableTranslucentWindows = true;
                    vm.LimitBackgroundFps = false;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, cam.X, cam.Y, cam.Z, cam.Yaw, cam.Pitch);
                });
                await Task.Delay(700);
                var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, name), 92);
                LogLine($"  SHOT[{name}] {w}x{h}");
            }

            await CaptureAsync("farm_road_lit.jpg", camFarmRoad, FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            await CaptureAsync("snow_dirt_lit.jpg", camSnowDirt, FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            await CaptureAsync("wall_lit.jpg",      camWall,     FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            await CaptureAsync("wall_unlit.jpg",    camWall,     FortnitePorting.Rendering.Core.ERenderViewMode.Unlit);
            await CaptureAsync("cypress_lit.jpg",   camCypress,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit);

            AtomicWriteText(Path.Combine(scopeDir, "v4225_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[V4225_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "v4225_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

}
