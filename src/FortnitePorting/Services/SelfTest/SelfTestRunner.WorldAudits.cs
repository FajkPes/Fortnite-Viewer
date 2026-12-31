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
    private static async Task RunHlodScopeTestAsync(string? mapFilter, string outDir)
    {
        var scopeRoot = Path.Combine(outDir, "scope_hlod");
        Directory.CreateDirectory(scopeRoot);
        var metricsPath = Path.Combine(scopeRoot, "metrics.json");
        var allLogs = new StringBuilder();

        void LogLine(string msg)
        {
            allLogs.AppendLine(msg);
            Log.Information("[SCOPE:HLOD] {Msg}", msg);
        }

        try
        {
            var cameras = LoadTestCameras()
                .Where(c => c.Scopes.Contains("hlod", StringComparer.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrWhiteSpace(mapFilter) || c.Map.Contains(mapFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (cameras.Count == 0)
            {
                LogLine($"No cameras in test_cameras.json matched scope='hlod' map='{mapFilter ?? "*"}'.");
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
                if (targetMap.MapInfo.Name.Equals("Vega_Terrain", StringComparison.OrdinalIgnoreCase))
                {
                    camList.Add(new TestCameraSpec { Map = targetMap.MapInfo.Name, Id = "vega_banana", X = -146.5f, Y = 25.3f, Z = -460.0f });
                    camList.Add(new TestCameraSpec { Map = targetMap.MapInfo.Name, Id = "vega_busstop", X = -767.6f, Y = 24.7f, Z = 172.9f });
                }
                var (vm, loadedMap, loadMs, peakRamMb) = await StreamMapCellsForTestAsync(
                    targetMap, camList, LogLine, maxCells: 28, includeHlodCompleteness: true);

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
                    // Warm up 1 frame so MeshRenderSystem.RebuildSoA() runs and populates ProxyCells & IslandImpostorTrees before logging
                    await TaskService.RunDispatcherAsync(() => { vm.IncludeHlods = true; });
                    await Task.Delay(250);
                    await vm.Context.CaptureFramebufferAsync();
                }

                var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                LogLine($"=== PHASE 3 HLOD METRICS [{loadedMap.MapInfo.Name}] (Load={loadMs}ms, PeakRAM={peakRamMb}MB) ===");
                LogLine($"  [{(TextureCache.FailedTextureLoads == 0 ? "PASS" : "FAIL")}] FailedTex={TextureCache.FailedTextureLoads}, Meshes={vm.MeshCount}, Tris={vm.TriangleCount:N0}");
                if (ms is not null)
                {
                    LogLine($"  HLOD Cells: Total={ms.TotalHlodCellCount}, ProxyCells={ms.HlodProxyCellCount}, IslandImpostorTrees={ms.IslandImpostorTreeCount}, SuppressedDupImpostorTrees={ms.SuppressedDuplicateImpostorTreeCount}");
                }

                var largeActors = CollectAllSceneActors(vm.PreviewRoot)
                    .Select(a =>
                    {
                        var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                        var smr = mc?.Renderer as StaticMeshRenderer;
                        if (mc is null || smr is null || smr.IsLandscape) return null;
                        var bsz = smr.BoundingBox.GetSize() * 0.01f;
                        var scale = mc.Transform.Scale;
                        var wSz = new Vector3(MathF.Abs(bsz.X * scale.X), MathF.Abs(bsz.Y * scale.Y), MathF.Abs(bsz.Z * scale.Z));
                        var rad = wSz.Length * 0.5f;
                        if (rad <= 80f) return null;
                        var mat0 = smr.DebugMaterialPaths?.FirstOrDefault() ?? smr.PrimaryMaterial?.SourceName ?? "-";
                        return new { a.Name, Pos = mc.WorldMatrix.Row3.Xyz, Rad = rad, Size = wSz, mc.HlodLevel, Mat0 = mat0 };
                    })
                    .Where(x => x is not null)
                    .OrderByDescending(x => x!.Rad)
                    .Take(10)
                    .ToList();
                foreach (var la in largeActors)
                {
                    LogLine($"  LARGE_ACTOR: '{la!.Name}' Rad={la.Rad:0.0}m Size=({la.Size.X:0.0},{la.Size.Y:0.0},{la.Size.Z:0.0}) Pos=({la.Pos.X:0.0},{la.Pos.Y:0.0},{la.Pos.Z:0.0}) Hlod={la.HlodLevel} Mat0='{la.Mat0}'");
                }

                var islandSheets = CollectAllSceneActors(vm.PreviewRoot)
                    .Select(a =>
                    {
                        var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                        var smr = mc?.Renderer as StaticMeshRenderer;
                        if (mc is null || smr is null || smr.IsLandscape) return null;
                        var bsz = smr.BoundingBox.GetSize() * 0.01f;
                        var scale = mc.Transform.Scale;
                        var wSz = new Vector3(MathF.Abs(bsz.X * scale.X), MathF.Abs(bsz.Y * scale.Y), MathF.Abs(bsz.Z * scale.Z));
                        var rad = wSz.Length * 0.5f;
                        var pos = mc.WorldMatrix.Row3.Xyz;
                        var xzDist = MathF.Sqrt(pos.X * pos.X + pos.Z * pos.Z);
                        if (xzDist >= 2500f || rad <= 25f) return null;
                        if (!(smr.PrimaryMaterial?.IsTranslucent == true || pos.Y > 35f || wSz.Y < 4f)) return null;
                        var mat0 = smr.DebugMaterialPaths?.FirstOrDefault() ?? smr.PrimaryMaterial?.SourceName ?? "-";
                        return new { a.Name, Pos = pos, Rad = rad, Size = wSz, mc.HlodLevel, Trans = smr.PrimaryMaterial?.IsTranslucent ?? false, Mat0 = mat0 };
                    })
                    .Where(x => x is not null)
                    .OrderByDescending(x => x!.Rad)
                    .Take(10)
                    .ToList();
                foreach (var isa in islandSheets)
                {
                    LogLine($"  ISLAND_SHEET_ACTOR: '{isa!.Name}' Rad={isa.Rad:0.0}m Size=({isa.Size.X:0.0},{isa.Size.Y:0.0},{isa.Size.Z:0.0}) Pos=({isa.Pos.X:0.0},{isa.Pos.Y:0.0},{isa.Pos.Z:0.0}) Hlod={isa.HlodLevel} Trans={isa.Trans} Mat0='{isa.Mat0}'");
                }

                if (vm.Context is not null)
                {
                    // 1. Standard camera captures (including vega_scr4, vega_scr7, delilah_scr10, delilah_ctrl_overview)
                    foreach (var camSpec in camList)
                    {
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.UseTextures = camSpec.UseTextures;
                            vm.ShowWater = camSpec.ShowWater;
                            vm.EnableCelShading = camSpec.CelShading;
                            vm.IncludeHlods = true;
                            if (vm.TerrainShadingOptions.Length > 1)
                                vm.SelectedTerrainShading = vm.TerrainShadingOptions[1];
                        });
                        vm.Context.EnqueueCommand(() =>
                        {
                            if (vm.Scene is not null)
                                vm.Scene.RenderSettings.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
                            if (vm.Scene?.ActiveCamera is { } cam)
                                ApplyCameraPose(cam, camSpec.X, camSpec.Y, camSpec.Z, camSpec.Yaw, camSpec.Pitch);
                        });
                        await Task.Delay(380);
                        var (rgba, w, h) = await vm.Context.CaptureFramebufferAsync();
                        var imgPath = Path.Combine(mapDir, $"{camSpec.Id}.jpg");
                        SaveRgbaJpg(rgba, w, h, imgPath, 88);
                        var stats = ComputeImageStatsFromRgba(rgba, w, h);
                        mapMetrics.Cameras[camSpec.Id] = stats;
                        LogLine($"  CAM {camSpec.Id}: MeanLuma={stats.MeanLuma:0.000}, P98Luma={stats.P98Luma:0.000}, White={stats.WhitePct:0.00}%, TerrC={stats.TerrainMeanChroma:0.000} -> {imgPath}");
                    }

                    // 2. Test A — Continuous Camera Pullback LOD->HLOD Zero-Hole & Zero-Overlap Verification
                    if (ms is not null)
                    {
                        var diagCells = ms.GetDiagnosticHlodCellsWithDetailAndProxy()
                            .OrderByDescending(c => c.DetailCount)
                            .ToArray();
                        if (diagCells.Length > 0)
                        {
                            var chosen = diagCells[0];
                            ms.TrackCellVisibilityDiagnostics = true;
                            await TaskService.RunDispatcherAsync(() =>
                            {
                                vm.IncludeHlods = true;
                                vm.HlodSwitchDistance = 200f;
                                vm.EnableFrustumCulling = true;
                                vm.EnableSmallObjectCulling = true;
                                vm.UseTextures = true;
                                vm.ShowWater = true;
                                if (vm.ObjectLodModeOptions.Length > 0)
                                    vm.SelectedObjectLodMode = vm.ObjectLodModeOptions[0];
                            });

                            var targetCenter = new Vector3(chosen.Center.X, chosen.Center.Y + 6f, chosen.Center.Z);
                            var holeCount = 0;
                            var overlapCount = 0;
                            var sawTier0 = false;
                            var sawTier1 = false;
                            var stripSteps = new HashSet<int> { 10, 110, 190, 210, 250, 370 };
                            var stripCols = new List<(int Dist, SKBitmap LitBmp, SKBitmap DebugBmp, byte Tier, int Det, int Hlod)>();

                            for (var d = 10; d <= 390; d += 20)
                            {
                                var camX = chosen.Center.X;
                                var camY = chosen.Center.Y + 26f + Math.Min(d * 0.14f, 45f);
                                var camZ = chosen.Center.Z + 64f + d;

                                vm.Context.EnqueueCommand(() =>
                                {
                                    if (vm.Scene is not null)
                                        vm.Scene.RenderSettings.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
                                    if (vm.Scene?.ActiveCamera is { } cam)
                                    {
                                        cam.UseOrthographic = false;
                                        cam.OrthoUpOverride = null;
                                        cam.Transform.Position = new Vector3(camX, camY, camZ);
                                        cam.LookAt(targetCenter);
                                    }
                                });
                                await Task.Delay(140);
                                var (rgbaLit, lw, lh) = await vm.Context.CaptureFramebufferAsync();
                                var (tier, visDet, visHlod) = ms.GetLastFrameCellVisibility(chosen.CellId);
                                if (tier == 0) sawTier0 = true;
                                if (tier == 1) sawTier1 = true;
                                var hasHole = (visDet + visHlod) == 0;
                                var hasOverlap = (visDet > 0 && visHlod > 0);
                                if (hasHole) holeCount++;
                                if (hasOverlap) overlapCount++;
                                LogLine($"  PULLBACK d={d,3}m: Tier={tier}, VisDetail={visDet}, VisHlod={visHlod}{(hasHole ? " [HOLE!]" : "")}{(hasOverlap ? " [OVERLAP!]" : "")}");

                                if (stripSteps.Contains(d))
                                {
                                    var litBmp = DecodeRgbaBitmap(rgbaLit, lw, lh);
                                    vm.Context.EnqueueCommand(() =>
                                    {
                                        if (vm.Scene is not null)
                                            vm.Scene.RenderSettings.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.LodDebug;
                                    });
                                    await Task.Delay(120);
                                    var (rgbaDbg, dw, dh) = await vm.Context.CaptureFramebufferAsync();
                                    var dbgBmp = DecodeRgbaBitmap(rgbaDbg, dw, dh);
                                    stripCols.Add((d, litBmp, dbgBmp, tier, visDet, visHlod));
                                }
                            }
                            ms.TrackCellVisibilityDiagnostics = false;
                            vm.Context.EnqueueCommand(() =>
                            {
                                if (vm.Scene is not null)
                                    vm.Scene.RenderSettings.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
                            });

                            var pbPass = holeCount == 0 && overlapCount == 0 && sawTier0 && sawTier1;
                            LogLine($"  [{(pbPass ? "PASS" : "FAIL")}] Pullback Zero-Hole Test (Cell={chosen.CellId}, Detail={chosen.DetailCount}): Holes={holeCount}, Overlaps={overlapCount}, SawTier0={sawTier0}, SawTier1={sawTier1}");

                            if (stripCols.Count > 0)
                            {
                                const int tw = 320, th = 180, lhHdr = 26;
                                using var strip = new SKBitmap(tw * stripCols.Count, (th + lhHdr) * 2, SKColorType.Rgba8888, SKAlphaType.Premul);
                                using var canvas = new SKCanvas(strip);
                                canvas.Clear(new SKColor(18, 22, 28, 255));
                                using var tp = new SKPaint { Color = SKColors.White, TextSize = 12f, IsAntialias = true, FakeBoldText = true };
                                for (var ci = 0; ci < stripCols.Count; ci++)
                                {
                                    var cItem = stripCols[ci];
                                    var xOff = ci * tw;
                                    canvas.DrawBitmap(cItem.LitBmp, new SKRect(xOff, 0, xOff + tw, th));
                                    canvas.DrawText($"d={cItem.Dist}m T{cItem.Tier} D={cItem.Det} H={cItem.Hlod}", xOff + 8, th + 18, tp);
                                    canvas.DrawBitmap(cItem.DebugBmp, new SKRect(xOff, th + lhHdr, xOff + tw, th * 2 + lhHdr));
                                    canvas.DrawText($"LOD Debug ({(cItem.Tier == 0 ? "Detail" : "HLOD")})", xOff + 8, th * 2 + lhHdr + 18, tp);
                                    cItem.LitBmp.Dispose();
                                    cItem.DebugBmp.Dispose();
                                }
                                var stripPath = Path.Combine(scopeRoot, $"hlod_pullback_strip_{loadedMap.MapInfo.Name}.jpg");
                                using var sImg = SKImage.FromBitmap(strip);
                                using var sData = sImg.Encode(SKEncodedImageFormat.Jpeg, 88);
                                using (var fs = File.Create(stripPath)) sData.SaveTo(fs);
                                LogLine($"  Saved pullback contact strip: {stripPath}");
                            }
                        }
                        else
                        {
                            LogLine($"  [WARN] No diagnostic cell found with both Detail and HLOD1 proxy.");
                        }
                    }

                    // 3. Test B — LOD0 Detail Tree vs. Octahedral Impostor Brightness Parity (Orakulum #2)
                    var explicitTreeCandidates = new List<(Vector3 Pos, float Radius)>();
                    var fallbackTreeCandidates = new List<(Vector3 Pos, float Radius)>();
                    foreach (var a in CollectAllSceneActors(vm.PreviewRoot))
                    {
                        if (a.Name.Contains("Building", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Roof", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("House", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Mansion", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Door", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Stair", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                        if (mc is null || mc.HlodLevel != 0 || mc.IsImpostorOnly) continue;
                        if (mc.Renderer is not StaticMeshRenderer smr || smr.IsLandscape) continue;
                        if (smr.SharedGeometry?.ImpostorLodGeometry is not { IsInMegaBuffer: true, Sections.Count: > 0 } impG) continue;
                        if (smr.Materials.Length == 0) continue;
                        var impSlot = Math.Clamp(impG.Sections[0].MaterialIndex, 0, smr.Materials.Length - 1);
                        if (smr.Materials[impSlot] is not { IsImpostor: true } impMat
                            || impMat.ImpostorFramesXY < 2f
                            || impMat.Diffuse[0] is not { Width: >= 64, Height: >= 64 })
                            continue;
                        var cand = (mc.WorldMatrix.Row3.Xyz, smr.BoundingBox.GetSize().Size() * 0.005f);
                        var isNamedTree = a.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Oak", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Birch", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Willow", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Maple", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Cypress", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Palm", StringComparison.OrdinalIgnoreCase)
                            || a.Name.Contains("Bamboo", StringComparison.OrdinalIgnoreCase);
                        if (isNamedTree) explicitTreeCandidates.Add(cand);
                        else fallbackTreeCandidates.Add(cand);
                    }
                    var impTreeCandidates = explicitTreeCandidates.Count > 0 ? explicitTreeCandidates : fallbackTreeCandidates;
                    if (impTreeCandidates.Count > 0)
                    {
                        // Pick tree with most nearby neighbor trees within 35m
                        var bestTree = impTreeCandidates[0];
                        var bestNeighbors = -1;
                        foreach (var cand in impTreeCandidates.Take(80))
                        {
                            var nCnt = impTreeCandidates.Count(o => (o.Pos - cand.Pos).LengthSquared < 35f * 35f);
                            if (nCnt > bestNeighbors)
                            {
                                bestNeighbors = nCnt;
                                bestTree = cand;
                            }
                        }

                        var eye = new Vector3(bestTree.Pos.X, bestTree.Pos.Y + 22f, bestTree.Pos.Z + 72f);
                        var look = new Vector3(bestTree.Pos.X, bestTree.Pos.Y + 7f, bestTree.Pos.Z);
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.IncludeHlods = false;
                            if (vm.ObjectLodModeOptions.Length > 1)
                                vm.SelectedObjectLodMode = vm.ObjectLodModeOptions[1]; // Pure LOD0 detail
                            vm.HlodSwitchDistance = 420f;
                            vm.LodDistance = 500f;
                        });
                        vm.Context.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                            {
                                cam.UseOrthographic = false;
                                cam.OrthoUpOverride = null;
                                cam.Transform.Position = eye;
                                cam.LookAt(look);
                            }
                        });
                        await Task.Delay(280);
                        var (rgbaLod0, w0, h0) = await vm.Context.CaptureFramebufferAsync();
                        var stLod0 = ComputeImageStatsFromRgba(rgbaLod0, w0, h0);

                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.IncludeHlods = true;
                            if (vm.ObjectLodModeOptions.Length > 0)
                                vm.SelectedObjectLodMode = vm.ObjectLodModeOptions[0]; // Auto 3-Tier
                            vm.HlodSwitchDistance = 1f;
                            vm.LodDistance = 1f;
                        });
                        await Task.Delay(280);
                        var (rgbaImp, wi, hi) = await vm.Context.CaptureFramebufferAsync();
                        var stImp = ComputeImageStatsFromRgba(rgbaImp, wi, hi);

                        var deltaLuma = Math.Abs(stImp.MeanLuma - stLod0.MeanLuma);
                        var parityPass = deltaLuma < 0.14;
                        LogLine($"  [{(parityPass ? "PASS" : "FAIL")}] Tree LOD0 vs Impostor Parity: LOD0_Luma={stLod0.MeanLuma:0.000}, Imp_Luma={stImp.MeanLuma:0.000}, |dLuma|={deltaLuma:0.000} (< 0.14), Neighbors={bestNeighbors}");

                        using var bmp0 = DecodeRgbaBitmap(rgbaLod0, w0, h0);
                        using var bmpI = DecodeRgbaBitmap(rgbaImp, wi, hi);
                        const int pw = 640, ph = 360, hdr = 34;
                        using var sheetP = new SKBitmap(pw * 2, ph + hdr, SKColorType.Rgba8888, SKAlphaType.Premul);
                        using var pCanvas = new SKCanvas(sheetP);
                        pCanvas.Clear(new SKColor(18, 22, 28, 255));
                        using var tpP = new SKPaint { Color = SKColors.White, TextSize = 14f, IsAntialias = true, FakeBoldText = true };
                        pCanvas.DrawBitmap(bmp0, new SKRect(0, 0, pw, ph));
                        pCanvas.DrawBitmap(bmpI, new SKRect(pw, 0, pw * 2, ph));
                        pCanvas.DrawText($"LOD0 Detail (Luma={stLod0.MeanLuma:0.000}) | Octahedral Impostor (Luma={stImp.MeanLuma:0.000}, |dLuma|={deltaLuma:0.000}) [{(parityPass ? "PASS" : "FAIL")}]", 12, ph + 22, tpP);
                        var parityPath = Path.Combine(scopeRoot, $"hlod_tree_parity_{loadedMap.MapInfo.Name}.jpg");
                        using var pImg = SKImage.FromBitmap(sheetP);
                        using var pData = pImg.Encode(SKEncodedImageFormat.Jpeg, 88);
                        using (var fs = File.Create(parityPath)) pData.SaveTo(fs);
                        LogLine($"  Saved tree parity sheet: {parityPath}");

                        await TaskService.RunDispatcherAsync(() =>
                        {
                            vm.IncludeHlods = true;
                            vm.HlodSwitchDistance = 420f;
                            vm.LodDistance = 500f;
                        });
                    }

                    // 4. Test C — Full-Island HLOD Trees + MegaWall/Vista High Overview
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.IncludeHlods = true;
                        vm.HlodSwitchDistance = 260f;
                        vm.LodDistance = 500f;
                        vm.UseTextures = true;
                        vm.ShowWater = true;
                    });
                    vm.Context.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                        {
                            cam.UseOrthographic = false;
                            cam.OrthoUpOverride = null;
                            cam.Transform.Position = new Vector3(0f, 620f, 920f);
                            cam.LookAt(new Vector3(0f, 20f, 0f));
                        }
                    });
                    await Task.Delay(320);
                    var (rgbaOv, wo, ho) = await vm.Context.CaptureFramebufferAsync();
                    var ovPath = Path.Combine(scopeRoot, $"hlod_island_trees_{loadedMap.MapInfo.Name}.jpg");
                    SaveRgbaJpg(rgbaOv, wo, ho, ovPath, 88);
                    LogLine($"  Saved full-island HLOD overview: {ovPath}");

                    if (loadedMap.MapInfo.Name.Equals("Vega_Terrain", StringComparison.OrdinalIgnoreCase))
                    {
                        var allSceneActors = CollectAllSceneActors(vm.PreviewRoot);
                        Vector3? FindActorAndLog(string token, Vector3 nearPos, string tag)
                        {
                            var match = allSceneActors
                                .Select(a =>
                                {
                                    var mc = a.Components.OfType<MeshComponent>().FirstOrDefault();
                                    var wp = mc?.WorldMatrix.Row3.Xyz ?? Vector3.Zero;
                                    return (Actor: a, Mc: mc, Pos: wp, Dist: Vector3.Distance(wp, nearPos));
                                })
                                .Where(x => x.Actor.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                                .OrderBy(x => x.Dist)
                                .FirstOrDefault();
                            if (match.Actor is null)
                            {
                                LogLine($"  [{tag}] No actor matching '{token}' near {nearPos}");
                                return null;
                            }
                            var smr = match.Mc?.Renderer as FortnitePorting.Rendering.Renderers.StaticMeshRenderer;
                            var slotInfo = smr is not null
                                ? string.Join(" | ", smr.Materials.Select((m, idx) =>
                                    $"[{idx}]={m.SourceName}(Diff0={m.Diffuse[0]?.Width ?? 0}x{m.Diffuse[0]?.Height ?? 0},Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}),Mask={m.IsMasked})"))
                                : "no-smr";
                            LogLine($"  [{tag}] Found '{match.Actor.Name}' @ ({match.Pos.X:0.1},{match.Pos.Y:0.1},{match.Pos.Z:0.1}) dist={match.Dist:0.1}m | {slotInfo}");
                            return match.Pos;
                        }

                        var bananaPos = FindActorAndLog("Banana", new Vector3(-146.5f, 25.3f, -460.0f), "BANANA_CHECK");
                        var busStopPos = FindActorAndLog("ModernBusStop", new Vector3(-767.6f, 24.7f, 172.9f), "BUSSTOP_CHECK");

                        var bugViews = new (string Label, Vector3 Pos, Vector3 Look)[]
                        {
                            ("1_BananaTrunk",
                                bananaPos.HasValue ? bananaPos.Value + new Vector3(0f, 4.0f, 10.0f) : new Vector3(-146.5f, 25.3f, -460.0f),
                                bananaPos.HasValue ? bananaPos.Value + new Vector3(0f, 3.0f, 0f) : new Vector3(-146.5f, 22.0f, -450.0f)),
                            ("2_CoastalRocksPalm", new Vector3(-734.6f, 18.0f, -340.6f), new Vector3(-734.6f, 10.0f, -352.0f)),
                            ("3_BridgeCliffRiver", new Vector3(-730.1f, 36.8f, 425.5f), new Vector3(-730.1f, 16.0f, 415.0f)),
                            ("4_DirtRoadLamps", new Vector3(-733.6f, 20.6f, 368.5f), new Vector3(-733.6f, 16.0f, 354.0f)),
                            ("5_StreetLamp", new Vector3(-733.6f, 28.9f, 262.5f), new Vector3(-733.6f, 22.0f, 252.0f)),
                            ("6_BusStop",
                                busStopPos.HasValue ? busStopPos.Value + new Vector3(6.0f, 3.5f, 8.0f) : new Vector3(-767.6f, 24.7f, 172.9f),
                                busStopPos.HasValue ? busStopPos.Value + new Vector3(0f, 2.0f, 0f) : new Vector3(-765.0f, 20.0f, 168.0f)),
                            ("7_TempleRuins", new Vector3(-770.4f, 33.8f, 175.2f), new Vector3(-783.0f, 23.0f, 158.0f)),
                            ("8_FarLightsCones", new Vector3(-348.2f, 46.6f, 179.3f), new Vector3(-360.0f, 25.0f, 170.0f)),
                            ("9_MegaWallClouds", new Vector3(450.0f, 120.0f, -200.0f), new Vector3(780.0f, 140.0f, -200.0f)),
                            ("10_MegaWallFar", new Vector3(-420.5f, 452.5f, 627.1f), new Vector3(780.0f, 140.0f, -150.0f)),
                            ("11_SnowPines", new Vector3(206.4f, 152.3f, -571.4f), new Vector3(245.0f, 145.0f, -540.0f)),
                            ("12_SlurpRoadCutoff", new Vector3(515.4f, 128.0f, -724.0f), new Vector3(525.0f, 65.0f, -735.0f)),
                        };
                        const int pw = 480, ph = 270, cols = 4, rows = 3;
                        using var sheet = new SKBitmap(pw * cols, ph * rows, SKColorType.Rgba8888, SKAlphaType.Premul);
                        using var canvas = new SKCanvas(sheet);
                        canvas.Clear(new SKColor(18, 20, 26));
                        using var bgPaint = new SKPaint { Color = new SKColor(0, 0, 0, 190), Style = SKPaintStyle.Fill };
                        using var txtFont = new SKFont(SKTypeface.Default, 16);
                        using var txtPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

                        for (var bi = 0; bi < bugViews.Length; bi++)
                        {
                            var bv = bugViews[bi];
                            vm.Context.EnqueueCommand(() =>
                            {
                                if (vm.Scene?.ActiveCamera is { } cam)
                                {
                                    cam.UseOrthographic = false;
                                    cam.OrthoUpOverride = null;
                                    cam.Transform.Position = bv.Pos;
                                    cam.LookAt(bv.Look);
                                }
                            });
                            await Task.Delay(220);
                            var (bRgba, bw, bh) = await vm.Context.CaptureFramebufferAsync();
                            using var bmp = DecodeRgbaBitmap(bRgba, bw, bh);
                            var col = bi % cols;
                            var row = bi / cols;
                            var dst = new SKRect(col * pw, row * ph, (col + 1) * pw, (row + 1) * ph);
                            canvas.DrawBitmap(bmp, dst);
                            canvas.DrawRect(new SKRect(dst.Left, dst.Top, dst.Left + 210, dst.Top + 24), bgPaint);
                            canvas.DrawText(bv.Label, dst.Left + 8, dst.Top + 17, txtFont, txtPaint);
                        }
                        var bugSheetPath = Path.Combine(outDir, "user_bugs_verified_Vega.jpg");
                        Directory.CreateDirectory(outDir);
                        using (var img = SKImage.FromBitmap(sheet))
                        using (var data = img.Encode(SKEncodedImageFormat.Jpeg, 88))
                        using (var fs = File.Create(bugSheetPath))
                            data.SaveTo(fs);
                        LogLine($"  Saved 12-panel bug verification sheet: {bugSheetPath}");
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
            Log.Error(ex, "[SCOPE:HLOD] Failed");
            AtomicWriteText(Path.Combine(scopeRoot, "error.txt"), ex.ToString() + Environment.NewLine + allLogs);
            Environment.Exit(1);
        }
    }


    private static async Task RunMissingAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "missing_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[MISS_AUDIT] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;

            // 1. Find all SM_/BP_ assets with SlurpFalls / BrightCalm / SlurpMask / Mask_Face / Head in VFS
            LogLine("=== SLURPFALLS / BRIGHTCALM / SLURPMASK SM/BP ASSETS ===");
            var bfFiles = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("SlurpMask", StringComparison.OrdinalIgnoreCase)
                        || ((k.Contains("SlurpFalls", StringComparison.OrdinalIgnoreCase) || k.Contains("BrightCalm", StringComparison.OrdinalIgnoreCase))
                            && (Path.GetFileName(k).StartsWith("SM_", StringComparison.OrdinalIgnoreCase)
                                || Path.GetFileName(k).StartsWith("BP_", StringComparison.OrdinalIgnoreCase)
                                || Path.GetFileName(k).StartsWith("BSG_", StringComparison.OrdinalIgnoreCase)
                                || Path.GetFileName(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase)))))
                .OrderBy(k => k).ToList();
            LogLine($"Count={bfFiles.Count}");
            foreach (var f in bfFiles.Take(100)) LogLine($"  VFS: {f}");

            // Helper: resolve cell key by GUID in provider.Files
            string? FindCellKey(string guid) => provider.Files.Keys.FirstOrDefault(k =>
                k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                && k.Contains(guid, StringComparison.OrdinalIgnoreCase));

            // 2. Inspect exact HLOD0 static meshes & materials inside DT2HXP9MNWO5H11R0SBZ7CPZ0 & 5V3RCXAM2L3CB92WK8FOCUDYF
            //    AND check ALL actors across Vega_Map & BrightCalm cells near (120, 85, -920)
            LogLine("=== HLOD0 FACE MESH & L0 SEARCH NEAR (120, 85, -920) ===");
            foreach (var g in new[] { "DT2HXP9MNWO5H11R0SBZ7CPZ0", "5V3RCXAM2L3CB92WK8FOCUDYF", "3YOUBCNFO6G130PBO9DLF78Y5" })
            {
                var key = FindCellKey(g);
                if (key is null) continue;
                var pkg = await provider.LoadPackageAsync(key[..^5]);
                var world = pkg.GetExports().OfType<UWorld>().FirstOrDefault();
                var lvl = world?.PersistentLevel.Load<ULevel>();
                if (lvl is null) continue;
                LogLine($"--- HLOD {g} ({key}) ---");
                foreach (var lazy in lvl.Actors)
                {
                    if (lazy?.Load() is not { } actor) continue;
                    if (!actor.TryGetValue(out FPackageIndex[] ics, "InstanceComponents")) continue;
                    foreach (var icr in ics)
                    {
                        var ic = icr.Load();
                        if (ic is null) continue;
                        var sm = ic.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                        var mats = ic.TryGetValue(out FPackageIndex[] ov, "OverrideMaterials")
                            ? string.Join(",", ov.Where(x => x is not null && !x.IsNull).Select(x => x.Name))
                            : "";
                        LogLine($"  HLOD_IC '{actor.Name}' / '{ic.Name}': sm='{sm}' mats=[{mats}]");
                    }
                }
            }

            // Find EVERY actor in ALL Vega_Terrain + BrightCalm cells overlapping X=[60..180], Z=[-990..-860] (Wait: load targetMap!)
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            LogLine("=== ALL L0/L1/L2/L3 ACTORS NEAR FACE (X=[90..150], Z=[-950..-885]) ===");
            var faceCells = targetMap.Grids
                .SelectMany(g => g.Maps)
                .Where(m => m.HlodLevel == 0 && m.CellBounds.Max.X > m.CellBounds.Min.X)
                .Where(m =>
                {
                    float minX = m.CellBounds.Min.X * 0.01f, maxX = m.CellBounds.Max.X * 0.01f;
                    float minZ = m.CellBounds.Min.Y * 0.01f, maxZ = m.CellBounds.Max.Y * 0.01f;
                    return maxX >= 90f && minX <= 150f && maxZ >= -950f && minZ <= -885f;
                })
                .Select(m => Path.GetFileNameWithoutExtension(m.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            LogLine($"Matching face cells: {faceCells.Count}");
            foreach (var guid in faceCells)
            {
                var key = FindCellKey(guid);
                if (key is null) { LogLine($"  MISS_VFS: {guid}"); continue; }
                try
                {
                    var pkg = await provider.LoadPackageAsync(key[..^5]);
                    var lvl = pkg.GetExports().OfType<UWorld>().FirstOrDefault()?.PersistentLevel.Load<ULevel>();
                    if (lvl is null) continue;
                    foreach (var lazy in lvl.Actors)
                    {
                        if (lazy?.Load() is not { } actor) continue;
                        var rc = actor.GetOrDefault<FPackageIndex?>("RootComponent")?.Load();
                        var loc = rc?.GetOrDefault<FVector>("RelativeLocation") ?? FVector.ZeroVector;
                        float ax = loc.X * 0.01f, ay = loc.Z * 0.01f, az = loc.Y * 0.01f;
                        if (ax >= 85f && ax <= 155f && az >= -955f && az <= -880f && ay >= 55f)
                        {
                            var smc = actor.GetOrDefault<FPackageIndex?>("StaticMeshComponent")?.Load();
                            var smName = actor.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name
                                ?? smc?.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name
                                ?? rc?.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                            if (actor.Name.Contains("TempleRuins_Wall", StringComparison.OrdinalIgnoreCase)
                                || actor.Name.Contains("SigmaSanctum_Wall", StringComparison.OrdinalIgnoreCase)
                                || actor.Name.Contains("SigmaSanctum_Floor", StringComparison.OrdinalIgnoreCase)) continue;
                            var bHid = actor.GetOrDefault("bHidden", false);
                            var cHid = smc?.GetOrDefault("bHiddenInGame", false) ?? false;
                            var cVis = smc?.GetOrDefault("bVisible", true) ?? true;
                            var skip = FortnitePorting.Exporting.Context.ExportContext.DebugCheckViewerSkipReason(actor.Name, actor.ExportType);
                            var ov = smc is not null && smc.TryGetValue(out FPackageIndex[] ovArr, "OverrideMaterials")
                                ? string.Join(",", ovArr.Where(x => x is not null && !x.IsNull).Select(x => x.Name))
                                : "";
                            if (!string.IsNullOrEmpty(smName) || actor.Name.Contains("Mask", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("Slurp", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("Face", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("Head", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("Stat", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("BrightCalm", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase))
                                LogLine($"  [{guid[..6]}] {actor.ExportType} '{actor.Name}' sm='{smName}' ov=[{ov}] pos=({ax:0.0},{ay:0.0},{az:0.0}) hid={bHid}/{cHid} vis={cVis} skip='{skip}'");
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  ERR {guid}: {ex.Message}"); }
            }

            // 3. Broad WHOLE-MAP audit: 150 evenly sampled _Generated_ cells across entire Vega_Terrain (incl. EDL & HLODs & FastGeo)
            LogLine("=== WHOLE-MAP SKIPPED/MISSING OBJECT AUDIT (150 sampled cells) ===");
            var allCellKeys = provider.Files.Keys
                .Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                    && k.Contains("Vega_Terrain/_Generated_/", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k).ToList();
            var step = Math.Max(1, allCellKeys.Count / 150);
            var sampled = new List<string>();
            for (var i = 0; i < allCellKeys.Count && sampled.Count < 150; i += step)
                sampled.Add(allCellKeys[i]);
            LogLine($"Total _Generated_ umaps={allCellKeys.Count}, sampling={sampled.Count}");

            int totalActors = 0, skippedActors = 0, skippedWithMesh = 0, hiddenActors = 0, hiddenWithMesh = 0, skelActors = 0, splineActors = 0, fastGeoClusters = 0, fastGeoHlods = 0,ISMComps = 0, skippedComps = 0;
            var skipReasons = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var skippedMeshExamples = new List<string>();
            var hiddenExamples = new List<string>();
            var skippedCompExamples = new List<string>();
            var unknownActorTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var sk in sampled)
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(sk[..^5]);
                    var world = pkg.GetExports().OfType<UWorld>().FirstOrDefault();
                    var lvl = world?.PersistentLevel.Load<ULevel>();
                    if (lvl is null) continue;
                    if (lvl.AssetUserData is { Length: > 0 } aud)
                    {
                        foreach (var u in aud)
                        {
                            if (u?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.FastGeoStreaming.UFastGeoContainer>(out var fgc) == true && fgc is not null)
                            {
                                fastGeoClusters += fgc.ComponentClusters?.Length ?? 0;
                                fastGeoHlods += fgc.HLODs?.Length ?? 0;
                            }
                        }
                    }
                    foreach (var lazy in lvl.Actors)
                    {
                        if (lazy is null || lazy.IsNull) continue;
                        var actor = lazy.Load();
                        if (actor is null) continue;
                        totalActors++;
                        var t = actor.ExportType;
                        var n = actor.Name;
                        if (t.Contains("Skeletal", StringComparison.OrdinalIgnoreCase)) skelActors++;
                        if (t.Contains("Spline", StringComparison.OrdinalIgnoreCase)) splineActors++;
                        var rc = actor.GetOrDefault<FPackageIndex?>("RootComponent")?.Load();
                        var smcObj = actor.GetOrDefault<FPackageIndex?>("StaticMeshComponent")?.Load();
                        var hasSm = (actor.GetOrDefault<FPackageIndex?>("StaticMesh") is { IsNull: false })
                            || (smcObj?.GetOrDefault<FPackageIndex?>("StaticMesh") is { IsNull: false })
                            || (rc?.GetOrDefault<FPackageIndex?>("StaticMesh") is { IsNull: false });
                        var smName = actor.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name
                            ?? smcObj?.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name
                            ?? rc?.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                        if (actor.TryGetValue(out FPackageIndex[] ics, "InstanceComponents"))
                            ISMComps += ics.Length;
                        if (actor.GetOrDefault("bHidden", false) || (smcObj?.GetOrDefault("bHiddenInGame", false) ?? false))
                        {
                            hiddenActors++;
                            if (hasSm)
                            {
                                hiddenWithMesh++;
                                if (hiddenExamples.Count < 20) hiddenExamples.Add($"{t} '{n}' sm='{smName}'");
                            }
                        }
                        var reason = FortnitePorting.Exporting.Context.ExportContext.DebugCheckViewerSkipReason(n, t);
                        if (!string.IsNullOrEmpty(reason))
                        {
                            skippedActors++;
                            skipReasons[reason] = skipReasons.GetValueOrDefault(reason) + 1;
                            if (hasSm)
                            {
                                skippedWithMesh++;
                                if (skippedMeshExamples.Count < 25)
                                    skippedMeshExamples.Add($"{reason}: {t} '{n}' sm='{smName}'");
                            }
                        }
                        else if (!hasSm && !t.StartsWith("BP_") && !t.StartsWith("BSG_") && !t.Contains("HLOD") && !t.Contains("WorldSettings") && !t.Contains("Foliage") && !t.Contains("Water") && !t.Contains("Landscape") && !t.Contains("CompiledSection") && !t.Contains("BGA_") && !t.Contains("Apollo_") && !t.Contains("Fort"))
                        {
                            unknownActorTypes[t] = unknownActorTypes.GetValueOrDefault(t) + 1;
                        }
                        // Check BlueprintCreatedComponents skipped count
                        if (actor.TryGetValue(out FPackageIndex[] bpcs, "BlueprintCreatedComponents"))
                        {
                            foreach (var br in bpcs)
                            {
                                var cn = br?.ResolvedObject?.Name.Text ?? "";
                                if (cn.Contains("Cloud", StringComparison.OrdinalIgnoreCase) || cn.Contains("Fog", StringComparison.OrdinalIgnoreCase) || cn.Contains("VFX", StringComparison.OrdinalIgnoreCase) || cn.Contains("LightCone", StringComparison.OrdinalIgnoreCase) || cn.Contains("Mask", StringComparison.OrdinalIgnoreCase) || cn.Contains("TallPlane", StringComparison.OrdinalIgnoreCase))
                                {
                                    skippedComps++;
                                    if (skippedCompExamples.Count < 20) skippedCompExamples.Add($"{t}.{cn}");
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            LogLine($"Sampled Actors={totalActors} | Skipped={skippedActors} (withStaticMesh={skippedWithMesh}) | Hidden={hiddenActors} (withStaticMesh={hiddenWithMesh}) | Skeletal={skelActors} | Spline={splineActors} | ISMComps={ISMComps} | FastGeoClusters={fastGeoClusters} FastGeoHLODs={fastGeoHlods} | FlaggedBPC={skippedComps}");
            LogLine("=== TOP SKIP REASONS ===");
            foreach (var kv in skipReasons.OrderByDescending(k => k.Value).Take(25))
                LogLine($"  {kv.Key} = {kv.Value}");
            LogLine("=== SKIPPED ACTORS THAT CARRY A STATIC MESH (first 25) ===");
            foreach (var ex in skippedMeshExamples) LogLine($"  {ex}");
            LogLine("=== HIDDEN ACTORS WITH A STATIC MESH (first 20) ===");
            foreach (var ex in hiddenExamples) LogLine($"  {ex}");
            LogLine("=== FLAGGED BPC COMPONENTS (first 20) ===");
            foreach (var ex in skippedCompExamples) LogLine($"  {ex}");
            LogLine("=== NON-STANDARD ACTOR TYPES WITHOUT DIRECT SM ===");
            foreach (var kv in unknownActorTypes.OrderByDescending(k => k.Value).Take(20))
                LogLine($"  {kv.Key} = {kv.Value}");

            // 4. Live ExportContext test on BSG_SlurpFalls_Mask_A_C + SM_SlurpFalls_Mask_A + Mask_D + DestructibleGroup + PCG + Spline!
            LogLine("=== LIVE EXPORT CONTEXT CHECK (Mask_A, Mask_D, Destructible, PCG, Spline) ===");
            var expMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            expMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;
            var expCtx = new FortnitePorting.Exporting.Context.ExportContext(expMeta);

            async Task InspectGuidForExport(string guid, Func<UObject, bool> pred, int maxMatches)
            {
                var key = FindCellKey(guid);
                if (key is null) { LogLine($"  CELL {guid} NOT FOUND"); return; }
                var pkg = await provider.LoadPackageAsync(key[..^5]);
                var lvl = pkg.GetExports().OfType<UWorld>().FirstOrDefault()?.PersistentLevel.Load<ULevel>();
                if (lvl is null) return;
                var found = 0;
                foreach (var lazy in lvl.Actors)
                {
                    if (lazy?.Load() is not { } actor || !pred(actor)) continue;
                    found++;
                    var res = expCtx.Actor(actor);
                    LogLine($"  LIVE[{guid[..6]}] {actor.ExportType} '{actor.Name}' -> ExportCount={res.Count}");
                    foreach (var em in res.Take(3))
                        LogLine($"    OUT: name='{em.Name}' path='{em.Path}' empty={em.IsEmpty} kids={em.Children.Count} loc=({em.Location.X/100f:0.0},{em.Location.Z/100f:0.0},{em.Location.Y/100f:0.0}) sc=({em.Scale.X:0.00},{em.Scale.Z:0.00},{em.Scale.Y:0.00}) mats={em.Materials.Count} ov=[{string.Join(",", em.OverrideMaterials.Select(x => $"{x.Slot}:{x.Name}"))}] td=[{string.Join(",", em.TextureData.Select(x => $"{x.Index}:{x.Path}"))}] hlod={em.HlodLevel}");
                    if (res.Count == 0)
                    {
                        foreach (var p in actor.Properties.Take(20))
                            LogLine($"    EMPTY_PROP {p.Name.Text}: {DumpAuditValue(p.Tag?.GenericValue)}");
                        var tpl = actor.Template?.Load();
                        if (tpl is not null)
                        {
                            LogLine($"    TPL '{tpl.Name}' ({tpl.ExportType}):");
                            foreach (var p in tpl.Properties.Take(15))
                                LogLine($"      TPL_PROP {p.Name.Text}: {DumpAuditValue(p.Tag?.GenericValue)}");
                        }
                    }
                    if (found >= maxMatches) break;
                }
            }

            await InspectGuidForExport("6JO2QHW5H4E62TZHO02QDAQ0W", a => a.Name.Contains("1559448004") || a.ExportType.Contains("SlurpFalls_Mask"), 4);
            await InspectGuidForExport("5WNKF0IBY791X1XR7TKFSETYB", a => a.ExportType.Contains("SlurpFalls_Mask_D") || a.ExportType.Contains("SlurpFalls_Mask_E"), 2);

            // Dump FULL BSG_SlurpFalls_Mask_A & Mask_D Blueprint packages to see where the REAL material lives!
            foreach (var bp in new[]
            {
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_SlurpFalls/Content/Blueprints/BSG_SlurpFalls_Mask_A",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_SlurpFalls/Content/Blueprints/BSG_SlurpFalls_Mask_D"
            })
            {
                LogLine($"=== BP DUMP: {Path.GetFileName(bp)} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(bp);
                    foreach (var ex in pkg.GetExports())
                    {
                        LogLine($"  EXP: {ex.ExportType} '{ex.Name}' tpl='{ex.Template?.Name}'");
                        foreach (var p in ex.Properties)
                        {
                            var pn = p.Name.Text;
                            if (pn.Contains("Material", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("TextureData", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("StaticMesh", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Hidden", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Visible", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Color", StringComparison.OrdinalIgnoreCase)
                                || pn.Contains("Override", StringComparison.OrdinalIgnoreCase))
                            {
                                LogLine($"    [{p.ArrayIndex}] {pn}: {DumpAuditValue(p.Tag?.GenericValue)}");
                            }
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // Map-wide check: how many exported StaticMesh actors have WorldGridMaterial with NO override & NO TD?
            LogLine("=== MAP-WIDE WorldGridMaterial / MISSING OVERRIDE CHECK (50 sampled cells) ===");
            int wgTotal = 0, wgNoOvNoTd = 0, wgWithTd = 0, wgWithOv = 0, checkedMeshes = 0;
            var wgExamples = new List<string>();
            foreach (var sk in sampled.Take(50))
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(sk[..^5]);
                    var lvl = pkg.GetExports().OfType<UWorld>().FirstOrDefault()?.PersistentLevel.Load<ULevel>();
                    if (lvl is null) continue;
                    foreach (var lazy in lvl.Actors)
                    {
                        if (lazy?.Load() is not { } actor) continue;
                        if (actor.ExportType.Contains("HLOD", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var em in expCtx.Actor(actor))
                        {
                            if (em.IsEmpty || string.IsNullOrEmpty(em.Path) || em.SourceMesh is not global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh sm) continue;
                            checkedMeshes++;
                            var hasWg = sm.StaticMaterials?.Any(m => (m.MaterialInterface?.Name ?? "").Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase)) ?? false;
                            if (!hasWg) continue;
                            wgTotal++;
                            if (em.OverrideMaterials.Count > 0) wgWithOv++;
                            else if (em.TextureData.Count > 0) wgWithTd++;
                            else
                            {
                                wgNoOvNoTd++;
                                if (wgExamples.Count < 25) wgExamples.Add($"{actor.ExportType} '{actor.Name}' sm='{sm.Name}'");
                            }
                        }
                    }
                }
                catch { }
            }
            LogLine($"Checked={checkedMeshes} | HasWorldGridMat={wgTotal} | WithOverride={wgWithOv} | WithTD={wgWithTd} | NO_OV_NO_TD(HIDDEN!)={wgNoOvNoTd}");
            foreach (var ex in wgExamples) LogLine($"  WG_HIDDEN: {ex}");

            // Inspect SM_SlurpFalls_Mask_A & SM_SlurpFalls_Mask_D meshes + materials directly!
            foreach (var mp in new[]
            {
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_SlurpFalls/Content/Meshes/SM_SlurpFalls_Mask_A",
                "FortniteGame/Plugins/GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_SlurpFalls/Content/Meshes/SM_SlurpFalls_Mask_D"
            })
            {
                LogLine($"=== STATIC MESH: {Path.GetFileName(mp)} ===");
                try
                {
                    var pkg = await provider.LoadPackageAsync(mp);
                    var sm = pkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>().FirstOrDefault();
                    if (sm is null) { LogLine("  No UStaticMesh"); continue; }
                    var rd = sm.RenderData;
                    LogLine($"  LODs={rd?.LODs?.Length ?? 0} Bounds=({rd?.Bounds?.Origin.X/100f:0.0},{rd?.Bounds?.Origin.Z/100f:0.0},{rd?.Bounds?.Origin.Y/100f:0.0}) ext=({rd?.Bounds?.BoxExtent.X/100f:0.0},{rd?.Bounds?.BoxExtent.Z/100f:0.0},{rd?.Bounds?.BoxExtent.Y/100f:0.0})");
                    if (rd?.LODs is { Length: > 0 } lods)
                    {
                        for (var li = 0; li < Math.Min(lods.Length, 3); li++)
                            LogLine($"    LOD{li}: verts={lods[li].NumVertices} secs={lods[li].Sections?.Length ?? 0} uv={lods[li].VertexBuffer?.NumTexCoords ?? 0}");
                    }
                    if (sm.StaticMaterials is { Length: > 0 } mats)
                    {
                        for (var mi = 0; mi < mats.Length; mi++)
                        {
                            var matObj = mats[mi].MaterialInterface?.Load();
                            LogLine($"    MAT[{mi}] slot='{mats[mi].MaterialSlotName}' name='{matObj?.Name}' type='{matObj?.ExportType}' path='{matObj?.GetPathName()}'");
                            if (matObj is not null) DumpAuditMaterial(matObj, LogLine);
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // Also check SimpleDestructiblePropGroup across ALL sampled cells (not just first 50!)
            var testedDest2 = 0;
            foreach (var sk in sampled)
            {
                if (testedDest2 >= 2) break;
                try
                {
                    var pkg = await provider.LoadPackageAsync(sk[..^5]);
                    var lvl = pkg.GetExports().OfType<UWorld>().FirstOrDefault()?.PersistentLevel.Load<ULevel>();
                    if (lvl is null) continue;
                    foreach (var lazy in lvl.Actors)
                    {
                        if (lazy?.Load() is not { } actor || actor.ExportType != "SimpleDestructiblePropGroup") continue;
                        testedDest2++;
                        var res = expCtx.Actor(actor);
                        var ic = actor.TryGetValue(out FPackageIndex[] ics, "InstanceComponents") ? ics.Length : 0;
                        LogLine($"  DESTRUCTIBLE_FULL '{actor.Name}' ic={ic} -> ExportCount={res.Count}");
                        foreach (var p in actor.Properties.Take(8))
                            LogLine($"    PROP {p.Name.Text}: {DumpAuditValue(p.Tag?.GenericValue)}");
                        if (testedDest2 >= 2) break;
                    }
                }
                catch { }
            }

            // Find 1 cell with SimpleDestructiblePropGroup, 1 with PCGPartitionActor, 1 with SplineMeshComponent
            int testedDest = 0, testedPcg = 0, testedSpline = 0;
            foreach (var sk in sampled.Take(50))
            {
                if (testedDest >= 2 && testedPcg >= 2 && testedSpline >= 2) break;
                try
                {
                    var pkg = await provider.LoadPackageAsync(sk[..^5]);
                    var lvl = pkg.GetExports().OfType<UWorld>().FirstOrDefault()?.PersistentLevel.Load<ULevel>();
                    if (lvl is null) continue;
                    foreach (var lazy in lvl.Actors)
                    {
                        if (lazy?.Load() is not { } actor) continue;
                        if (testedDest < 2 && actor.ExportType == "SimpleDestructiblePropGroup")
                        {
                            testedDest++;
                            var res = expCtx.Actor(actor);
                            var ic = actor.TryGetValue(out FPackageIndex[] ics, "InstanceComponents") ? ics.Length : 0;
                            var bpc = actor.TryGetValue(out FPackageIndex[] bpcs, "BlueprintCreatedComponents") ? bpcs.Length : 0;
                            LogLine($"  DESTRUCTIBLE '{actor.Name}' ic={ic} bpc={bpc} -> ExportCount={res.Count}");
                            foreach (var p in actor.Properties.Take(8))
                                LogLine($"    PROP {p.Name.Text}: {DumpAuditValue(p.Tag?.GenericValue)}");
                        }
                        if (testedPcg < 2 && actor.ExportType == "PCGPartitionActor")
                        {
                            testedPcg++;
                            var res = expCtx.Actor(actor);
                            var ic = actor.TryGetValue(out FPackageIndex[] ics, "InstanceComponents") ? ics.Length : 0;
                            var bpc = actor.TryGetValue(out FPackageIndex[] bpcs, "BlueprintCreatedComponents") ? bpcs.Length : 0;
                            LogLine($"  PCG '{actor.Name}' ic={ic} bpc={bpc} -> ExportCount={res.Count}");
                            foreach (var p in actor.Properties.Take(8))
                                LogLine($"    PROP {p.Name.Text}: {DumpAuditValue(p.Tag?.GenericValue)}");
                        }
                        if (testedSpline < 2 && actor.ExportType.Contains("Spline", StringComparison.OrdinalIgnoreCase) && !actor.ExportType.Contains("Audio") && !actor.ExportType.Contains("Water"))
                        {
                            testedSpline++;
                            var res = expCtx.Actor(actor);
                            LogLine($"  SPLINE {actor.ExportType} '{actor.Name}' -> ExportCount={res.Count}");
                        }
                    }
                }
                catch { }
            }

            // 4b. Check AlwaysLoadedSublevelPaths & PersistentLevel background/Vista actors
            LogLine($"=== ALWAYS LOADED SUBLEVELS ({targetMap.AlwaysLoadedSublevelPaths.Count}) ===");
            foreach (var sl in targetMap.AlwaysLoadedSublevelPaths.Take(20))
                LogLine($"  SL: {sl}");

            AtomicWriteText(Path.Combine(scopeDir, "missing_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[MISS_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "missing_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunDeep90AuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "deep_90_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[DEEP90] {Line}", line); }

        try
        {
            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider;

            static FStructFallback? UnwrapStruct(object? v) =>
                v is FStructFallback direct ? direct : v is FScriptStruct { StructType: FStructFallback inner } ? inner : null;

            static string ExtractParamName(FStructFallback fs)
            {
                if (fs.TryGetValue(out FStructFallback pi, "ParameterInfo") && pi.TryGetValue(out FName fn, "Name"))
                    return fn.Text;
                if (fs.TryGetValue(out FName directName, "Name"))
                    return directName.Text;
                return "?";
            }

            static void DumpMatParams(UObject ex, Action<string> log, int maxPerKind = 24)
            {
                foreach (var pn in new[] { "TextureParameterValues", "ScalarParameterValues", "VectorParameterValues" })
                {
                    if (!ex.TryGetValue(out UScriptArray arr, pn) || arr.Properties.Count == 0) continue;
                    log($"    {pn} ({arr.Properties.Count}):");
                    foreach (var item in arr.Properties.Take(maxPerKind))
                    {
                        var fs = UnwrapStruct(item.GenericValue);
                        if (fs is null) { log($"      RAW={item.GenericValue?.GetType().Name}"); continue; }
                        var pName = ExtractParamName(fs);
                        if (pn == "TextureParameterValues")
                            log($"      TEX '{pName}' = {fs.GetOrDefault<FPackageIndex?>("ParameterValue")?.Name ?? "null"}");
                        else if (pn == "ScalarParameterValues")
                            log($"      SCA '{pName}' = {fs.GetOrDefault<float>("ParameterValue"):0.###}");
                        else
                            log($"      VEC '{pName}' = {DumpAuditValue(fs.GetOrDefault<FLinearColor>("ParameterValue"))}");
                    }
                }
            }

            // 1b. RVT Rock, Cliff, Mega Wall & Snow Rock real parameter dumps
            var extraMats = new[]
            {
                "/Vega/Environment/Rocks/MI_Vega_Cliff_Classic_SnowTop",
                "/Vega/Environment/Rocks/MI_Vega_Cliff_Classic_InsertMesh_A",
                "/Vega/Environment/Rocks/MI_Vega_Cliff_Classic_noRVT",
                "/Vega/Environment/Rocks/MI_Vega_Cliff_A_PARENT",
                "/Vega/Environment/Rocks/MI_Vega_Rock_PARENT",
                "/Hermes/Environment/Rocks/MI_Hermes_Cliff_Default_MASTER"
            };
            LogLine("=== RVT ROCKS & CLIFFS FULL PARAM DUMP ===");
            foreach (var mp in extraMats)
            {
                var key = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains(Path.GetFileName(mp) + ".uasset", StringComparison.OrdinalIgnoreCase));
                if (key is null) { LogLine($"  MISS: {mp}"); continue; }
                var pkg = await provider.LoadPackageAsync(key[..^7]);
                LogLine($"--- ROCK_MAT {key} ---");
                foreach (var ex in pkg.GetExports().Where(e => e is UMaterialInterface))
                {
                    DumpAuditMaterial(ex, LogLine);
                    DumpMatParams(ex, LogLine, maxPerKind: 40);
                }
            }

            // 1c. MPD_Vega_Vista & StarterIsland FULL ChannelDescs dump + Texture dimensions
            LogLine("=== MESH PARTITION CHANNEL DESCS & TEXTURES ===");
            foreach (var mpdName in new[] { "MPD_Vega_Vista.uasset", "MPD_Vega_StarterIsland.uasset" })
            {
                var mk = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(mpdName, StringComparison.OrdinalIgnoreCase));
                if (mk is null) continue;
                var pkg = await provider.LoadPackageAsync(mk[..^7]);
                var mpd = pkg.GetExports().FirstOrDefault(e => e.Name.StartsWith("MPD_", StringComparison.OrdinalIgnoreCase));
                if (mpd is not null && mpd.TryGetValue(out FStructFallback cm, "ChannelMap") && cm.TryGetValue(out UScriptArray cds, "ChannelDescs"))
                {
                    LogLine($"  {mpd.Name} ChannelDescs ({cds.Properties.Count}):");
                    for (var di = 0; di < cds.Properties.Count; di++)
                    {
                        var fs = UnwrapStruct(cds.Properties[di].GenericValue);
                        LogLine($"    [{di}] {(fs is null ? cds.Properties[di].GenericValue?.ToString() : string.Join(", ", fs.Properties.Select(p => $"{p.Name.Text}={DumpAuditValue(p.Tag?.GenericValue)}")))}");
                    }
                }
            }
            foreach (var tn in new[] { "T_Vega_BiomeMask.uasset", "T_Vega_Grasslands_Cliffs_A_D.uasset", "T_Vega_Classic_Cliffs_A_D.uasset", "T_LowCloud_Billows_Bent.uasset", "T_LowCloud_Billows_Mobile.uasset", "T_LowCloud_Billows_Mobile_Slopes.uasset" })
            {
                var tk = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(tn, StringComparison.OrdinalIgnoreCase));
                if (tk is null) { LogLine($"  TEX_MISS {tn}"); continue; }
                var tPkg = await provider.LoadPackageAsync(tk[..^7]);
                var tExp = tPkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>().FirstOrDefault();
                if (tExp is not null)
                    LogLine($"  TEX {tExp.Name}: {tExp.PlatformData?.SizeX}x{tExp.PlatformData?.SizeY} fmt={tExp.Format} srgb={tExp.SRGB} path={tk}");
            }

            // 1d. Mega Wall BSG_WallProto & M_Wall materials
            LogLine("=== MEGA WALL ASSETS ===");
            foreach (var wk in provider.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && (k.Contains("WallProto", StringComparison.OrdinalIgnoreCase) || k.Contains("MegaWall", StringComparison.OrdinalIgnoreCase))).OrderBy(k => k).Take(30))
                LogLine($"  WALL: {wk}");

            // 1. WHITE_MAT non-VFX + VFX / Waterfall / Glow / Cloud / MeshPartition material parameter dumps
            var matPaths = new[]
            {
                "/BREnv_Sets_Vega_Spa/Materials/MI_Spa_Floor_A_A_2Layer",
                "/BREnv_Sets_Vega_BananaVillage/Materials/MI_BananaVillage_Floor_A",
                "/Vega/Terrain/Landscape/LandscapeGrassTypes/DelilahGrass/MI_Delilah_Grass_Nanite",
                "/Hera/Foliage/Grass/Materials/Grasslands/MI_Hera_LeafyGrass_A_A",
                "/Vega/Terrain/Lake/MI_Vega_FrozenLake_A_A",
                "/Game/Tools/NewWaterfallGenerator/Material/MI_NewWaterfallMat_Rewrite_SlurpFalls",
                "/Game/Tools/NewWaterfallGenerator/Material/M_NewWaterfallMat_Rewrite_Inst_Inst",
                "/Game/Tools/NewWaterfallGenerator/Material/WallFallMaterial/M_SplashFlipbook_InstMask",
                "/Game/Tools/NewWaterfallGenerator/FX/Materials/M_MergedDropSmoke_Inst1",
                "/Vega/FXEnvironment/SlurpBiome/M_Env_SlurpFalls_Eyes_Glow",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudUnderFog_Vega",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudCover_Vega_V2",
                "/Vega/Environment/TechArt/ContinentalClouds_v2/MI_LowCloudCover_Vega",
                "/Vega/Assets/MeshTerrain/MeshPartition/MI_Vega_MeshPartition_Vista",
                "/Vega/Assets/MeshTerrain/MeshPartition/MI_Vega_MeshPartition",
                "/Vega/Assets/MeshTerrain/MeshPartition/MPD_Vega_Vista",
                "/Vega/Assets/MeshTerrain/MeshPartition/MPD_Vega_StarterIsland"
            };
            LogLine("=== MATERIALS FULL PARAM DUMP ===");
            foreach (var mp in matPaths)
            {
                try
                {
                    var key = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains(Path.GetFileName(mp) + ".uasset", StringComparison.OrdinalIgnoreCase));
                    if (key is null) { LogLine($"  MISS: {mp}"); continue; }
                    var pkg = await provider.LoadPackageAsync(key[..^7]);
                    LogLine($"--- MAT {key} ---");
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex.ExportType.StartsWith("MaterialExpression", StringComparison.OrdinalIgnoreCase) || ex.ExportType.Contains("EditorOnlyData")) continue;
                        if (ex is UMaterialInterface)
                        {
                            DumpAuditMaterial(ex, LogLine);
                            DumpMatParams(ex, LogLine, maxPerKind: 40);
                        }
                        else if (ex.Name.StartsWith("MPD_", StringComparison.OrdinalIgnoreCase))
                        {
                            LogLine($"  DATA {ex.ExportType} '{ex.Name}' props={ex.Properties.Count}");
                            foreach (var p in ex.Properties.Take(20))
                                LogLine($"    {p.Name.Text}: {DumpAuditValue(p.Tag?.GenericValue)}");
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  ERR {mp}: {ex.Message}"); }
            }

            // 2. MeshPartition CompiledSection FULL export dump (1 from Vista, 1 from StarterIsland)
            LogLine("=== MESH PARTITION COMPILED SECTION FULL DUMP ===");
            foreach (var g in new[] { "18O2MU4GEREYCWX98FGLQNEJY", "3QOTWURGWRA2SP0XHF2SCD81N" })
            {
                var key = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && k.Contains(g, StringComparison.OrdinalIgnoreCase));
                if (key is null) continue;
                var pkg = await provider.LoadPackageAsync(key[..^5]);
                LogLine($"--- MP {g} ({key}) exports={pkg.GetExports().Count()} ---");
                var cs = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase) && !e.ExportType.Contains("MIC"));
                if (cs is not null)
                {
                    LogLine($"  CS '{cs.Name}' ({cs.ExportType}):");
                    if (cs.TryGetValue(out UScriptArray ct, "ChannelTable"))
                        LogLine($"    ChannelTable_ALL ({ct.Properties.Count}): [{string.Join(", ", ct.Properties.Select(x => x.GenericValue?.ToString() ?? "?"))}]");
                    if (cs.TryGetValue(out FStructFallback bi, "BuildInfo"))
                    {
                        if (bi.TryGetValue(out UScriptArray bmp, "BaseModifierPaths"))
                        {
                            LogLine($"    BaseModifierPaths_ALL ({bmp.Properties.Count}):");
                            foreach (var m in bmp.Properties.Take(24))
                                LogLine($"      MOD: {DumpAuditValue(m.GenericValue)}");
                        }
                    }
                    if (cs.TryGetValue(out FPackageIndex texArrRef, "ChannelTexture") && texArrRef.TryLoad(out var texArrObj))
                    {
                        LogLine($"    ChannelTextureObj: {texArrObj.ExportType} '{texArrObj.Name}' props={texArrObj.Properties.Count}");
                        foreach (var tp in texArrObj.Properties.Take(10))
                            LogLine($"      TEXPROP {tp.Name.Text}: {DumpAuditValue(tp.Tag?.GenericValue)}");
                    }
                }
                var mic = pkg.GetExports().FirstOrDefault(e => e.Name.Contains("CompiledSectionMIC", StringComparison.OrdinalIgnoreCase));
                if (mic is not null)
                {
                    LogLine($"  MIC '{mic.Name}' ({mic.ExportType}):");
                    DumpMatParams(mic, LogLine, maxPerKind: 20);
                }
            }

            // 3. LandscapeSplineActor scan across 60 evenly spaced cells + LowCloud placement check
            LogLine("=== LANDSCAPE SPLINE & LOW CLOUD PLACEMENT ===");
            var allCellKeys = provider.Files.Keys
                .Where(x => x.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && x.Contains("Vega_Terrain/_Generated_/", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x)
                .ToList();
            var foundSplines = 0;
            var foundClouds = 0;
            for (var ci = 0; ci < allCellKeys.Count && (foundSplines < 3 || foundClouds < 5); ci += Math.Max(1, allCellKeys.Count / 180))
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(allCellKeys[ci][..^5]);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (foundSplines < 3 && ex.ExportType == "LandscapeSplineActor")
                        {
                            foundSplines++;
                            LogLine($"  SPLINE_CELL {Path.GetFileNameWithoutExtension(allCellKeys[ci])} exports={pkg.GetExports().Count()}:");
                            foreach (var se in pkg.GetExports().Where(e => e.ExportType.Contains("Spline", StringComparison.OrdinalIgnoreCase)).Take(8))
                            {
                                var sm = se.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                                LogLine($"    {se.ExportType} '{se.Name}' sm='{sm}' props={se.Properties.Count}");
                            }
                        }
                        if (foundClouds < 5 && (ex.Name.Contains("LowCloud", StringComparison.OrdinalIgnoreCase) || ex.Name.Contains("ContinentalWall_Cloud", StringComparison.OrdinalIgnoreCase)))
                        {
                            foundClouds++;
                            var sm = ex.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                            LogLine($"  CLOUD_ACTOR {Path.GetFileNameWithoutExtension(allCellKeys[ci])}: {ex.ExportType} '{ex.Name}' sm='{sm}'");
                        }
                    }
                }
                catch { }
            }
            // Check persistent Vega_Terrain.umap for ContinentalClouds & DaySequence
            var rootMapKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("/Vega_Terrain.umap", StringComparison.OrdinalIgnoreCase));
            if (rootMapKey is not null)
            {
                var rPkg = await provider.LoadPackageAsync(rootMapKey[..^5]);
                LogLine($"  ROOT_MAP {rootMapKey} exports={rPkg.GetExports().Count()}");
                foreach (var ex in rPkg.GetExports().Where(e => e.Name.Contains("LowCloud", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("Cloud", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("DaySeq", StringComparison.OrdinalIgnoreCase)).Take(12))
                    LogLine($"    ROOT_EXP: {ex.ExportType} '{ex.Name}'");
            }

            // 4. Niagara System Sprite Renderer real-data dump
            LogLine("=== NIAGARA SPRITE RENDERER DUMP ===");
            foreach (var np in new[]
            {
                "NS_Waterfalls_FX_SlurpFalls.uasset",
                "NS_Env_SlurpFalls_BubblesBelowMask.uasset",
                "NS_SlurpGeyser_Idle.uasset"
            })
            {
                var key = provider.Files.Keys.FirstOrDefault(k => k.EndsWith(np, StringComparison.OrdinalIgnoreCase));
                if (key is null) { LogLine($"  MISS: {np}"); continue; }
                try
                {
                    var pkg = await provider.LoadPackageAsync(key[..^7]);
                    LogLine($"--- NIAGARA {key} (exports={pkg.GetExports().Count()}) ---");
                    var types = pkg.GetExports().GroupBy(e => e.ExportType).Select(gr => $"{gr.Key}={gr.Count()}");
                    LogLine($"  TYPES: {string.Join(", ", types)}");
                    foreach (var ex in pkg.GetExports().Where(e => e.ExportType.Contains("RendererProperties", StringComparison.OrdinalIgnoreCase)).Take(6))
                    {
                        var mat = ex.GetOrDefault<FPackageIndex?>("Material")?.Name ?? "";
                        var subUv = ex.GetOrDefault<FVector2D>("SubImageSize");
                        LogLine($"    REND {ex.ExportType} '{ex.Name}' mat='{mat}' subUV=({subUv.X},{subUv.Y}) enabled={ex.GetOrDefault("bIsEnabled", true)}");
                    }
                }
                catch (Exception ex) { LogLine($"  ERR {np}: {ex.Message}"); }
            }

            // 5. ContinentalClouds_v2 VFS & ContinentalWall assets
            LogLine("=== CONTINENTAL CLOUDS VFS ===");
            foreach (var f in provider.Files.Keys.Where(k => k.Contains("ContinentalClouds", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k).Take(30))
                LogLine($"  CC: {f}");

            // 6. DecalActor check in Vega_Terrain
            LogLine("=== DECAL CHECK ===");
            foreach (var f in provider.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains("WaterLineDecal", StringComparison.OrdinalIgnoreCase)).Take(10))
                LogLine($"  DEC: {f}");

            // 7. Targeted root-cause check: MegaWall HLOD diffuse avg RGB, cliff diffuse avg RGB, SlurpMask MIC, and Niagara actors in Vega_Terrain cells
            LogLine("=== TEXTURE AVG RGB (MEGAWALL + CLIFFS) ===");
            foreach (var texShort in new[]
            {
                "T_Vega_Terrain_MainGrid_L0_X5_Y-2_Diffuse.uasset",
                "T_Vega_Terrain_MainGrid_L0_X6_Y-1_Diffuse.uasset",
                "T_Vega_Terrain_MainGrid_L0_X6_Y-2_Diffuse.uasset",
                "T_Vega_Terrain_MainGrid_L1_X3_Y-1_Diffuse.uasset",
                "T_Vega_Terrain_MainGrid_L2_X1_Y-1_Diffuse.uasset",
                "T_Vega_Classic_Cliffs_A_D.uasset",
                "T_Vega_Classic_Cliffs_B_D.uasset",
                "T_Vega_Rock_Classic_A_A_D.uasset",
                "T_Helios_Raft_RockBase_02_D.uasset"
            })
            {
                var tk = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("/" + texShort, StringComparison.OrdinalIgnoreCase));
                if (tk is null) { LogLine($"  AVG_MISS {texShort}"); continue; }
                try
                {
                    var tx = await provider.LoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(tk[..^7]);
                    var bmp = tx.Decode(256);
                    if (bmp is not null)
                    {
                        double sr = 0, sg = 0, sb2 = 0; int cnt = 0;
                        var bytes = bmp.Data;
                        for (var pi = 0; pi + 3 < bytes.Length; pi += 16)
                        {
                            sb2 += bytes[pi]; sg += bytes[pi + 1]; sr += bytes[pi + 2]; cnt++;
                        }
                        if (cnt > 0) LogLine($"  AVG {texShort}: {tx.PlatformData.SizeX}x{tx.PlatformData.SizeY} srgb={tx.SRGB} fmt={tx.Format} rgb=({sr / (cnt * 255.0):0.000},{sg / (cnt * 255.0):0.000},{sb2 / (cnt * 255.0):0.000})");
                    }
                }
                catch (Exception ex) { LogLine($"  AVG_ERR {texShort}: {ex.Message}"); }
            }

            LogLine("=== ALL BACKGROUND / VISTA / LANDMASS / CONTINENT / SVT ASSETS ===");
            foreach (var bk in provider.Files.Keys
                         .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                     && (k.Contains("VegaVista", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("ContinentalWall", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("Backdrop", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("Horizon", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("OuterIsland", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("SVT_Vega", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("T_LowCloud_Billows", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("T_Vega_BiomeMask", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("VistaMountain", StringComparison.OrdinalIgnoreCase)
                                         || (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) && k.Contains("Vista", StringComparison.OrdinalIgnoreCase) && !k.Contains("Billboard", StringComparison.OrdinalIgnoreCase))))
                         .OrderBy(k => k)
                         .Take(80))
            {
                LogLine($"  BG: {bk}");
            }

            LogLine("=== MI_Vega_Cliff_Baked_SlurpMask & M_Rocks_PARENT ===");
            foreach (var mk in provider.Files.Keys.Where(k =>
                         k.EndsWith("/MI_Vega_Cliff_Baked_SlurpMask.uasset", StringComparison.OrdinalIgnoreCase)
                         || k.EndsWith("/MI_Vega_Cliff_Baked_SlurpMask_NoRVT.uasset", StringComparison.OrdinalIgnoreCase)).Take(4))
            {
                try
                {
                    var mp = await provider.LoadPackageAsync(mk[..^7]);
                    foreach (var ex in mp.GetExports())
                    {
                        LogLine($"  SMAT {ex.ExportType} '{ex.Name}'");
                        if (ex.GetOrDefault<FPackageIndex?>("Parent") is { IsNull: false } pr)
                            LogLine($"    Parent={pr.ResolvedObject?.GetPathName()}");
                        foreach (var prop in ex.Properties.Where(p => p.Name.Text is "VectorParameterValues" or "ScalarParameterValues" or "TextureParameterValues"))
                        {
                            if (prop.Tag?.GenericValue is UScriptArray arr)
                            {
                                foreach (var it in arr.Properties.Take(25))
                                {
                                    var fs = it.GenericValue is FStructFallback d ? d : it.GenericValue is FScriptStruct { StructType: FStructFallback inn } ? inn : null;
                                    if (fs is null) continue;
                                    var pn = fs.TryGetValue(out FStructFallback pi, "ParameterInfo") && pi.TryGetValue(out FName fn, "Name") ? fn.Text : "?";
                                    if (prop.Name.Text == "VectorParameterValues" && fs.TryGetValue(out FLinearColor vc, "ParameterValue"))
                                        LogLine($"    VEC '{pn}' = Lin({vc.R:0.000},{vc.G:0.000},{vc.B:0.000})");
                                    else if (prop.Name.Text == "ScalarParameterValues")
                                        LogLine($"    SCA '{pn}' = {fs.GetOrDefault<float>("ParameterValue"):0.###}");
                                    else if (prop.Name.Text == "TextureParameterValues")
                                        LogLine($"    TEX '{pn}' = {fs.GetOrDefault<FPackageIndex?>("ParameterValue")?.Name}");
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { LogLine($"  SMAT_ERR {mk}: {ex.Message}"); }
            }

            LogLine("=== NIAGARA / WATERFALL / MEGAWALL LIVE CELL SCAN ===");
            var nfFound = 0;
            var mwFound = 0;
            foreach (var ck in allCellKeys.Where(k => k.Contains("BrightCalm", StringComparison.OrdinalIgnoreCase) || k.Contains("Vega_Map/Content/Maps/Vega_Terrain/_Generated_/", StringComparison.OrdinalIgnoreCase)).Take(45))
            {
                try
                {
                    var cp = await provider.LoadPackageAsync(ck[..^5]);
                    foreach (var ex in cp.GetExports())
                    {
                        if (nfFound < 25 && (ex.ExportType.Contains("Niagara", StringComparison.OrdinalIgnoreCase) || ex.Name.Contains("WaterfallGenerator", StringComparison.OrdinalIgnoreCase) || ex.Name.Contains("SlurpGeyser", StringComparison.OrdinalIgnoreCase) || ex.Name.Contains("Campfire", StringComparison.OrdinalIgnoreCase)))
                        {
                            nfFound++;
                            var ast = ex.GetOrDefault<FPackageIndex?>("Asset")?.Name ?? "";
                            var rc = ex.GetOrDefault<FPackageIndex?>("RootComponent")?.Name ?? "";
                            var ic = ex.TryGetValue(out UScriptArray ica, "InstanceComponents") ? ica.Properties.Count : -1;
                            var nc = ex.GetOrDefault<FPackageIndex?>("NiagaraComponent")?.Name ?? "";
                            var hasRl = ex.TryGetValue(out FVector rl, "RelativeLocation");
                            LogLine($"  NF {Path.GetFileNameWithoutExtension(ck)}: {ex.ExportType} '{ex.Name}' asset='{ast}' nc='{nc}' rc='{rc}' ic={ic} hasRL={hasRl}");
                        }
                        if (mwFound < 25 && ex.Name.Contains("MegaWall", StringComparison.OrdinalIgnoreCase))
                        {
                            mwFound++;
                            var sm = ex.GetOrDefault<FPackageIndex?>("StaticMesh")?.Name ?? "";
                            var td = ex.GetOrDefault<FPackageIndex?>("TextureData")?.Name ?? "";
                            LogLine($"  MW {Path.GetFileNameWithoutExtension(ck)}: {ex.ExportType} '{ex.Name}' sm='{sm}' td='{td}'");
                        }
                    }
                }
                catch { }
            }

            AtomicWriteText(Path.Combine(scopeDir, "deep_90_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DEEP90] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "deep_90_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }


    private static async Task RunV4226AuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "v4226_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[V4226_AUDIT] {Line}", line); }

        try
        {
            var curProf = AppSettings.Installation.CurrentProfile;
            LogLine($"ACTIVE_PROFILE: '{curProf?.ProfileName}' ver={curProf?.FortniteVersion} dir='{curProf?.ArchiveDirectory}'");
            var latestProf = AppSettings.Installation.Profiles.FirstOrDefault(p =>
                p.FortniteVersion == EFortniteVersion.LatestInstalled
                || (p.ArchiveDirectory?.Contains(@"\Fortnite\FortniteGame\Content\Paks", StringComparison.OrdinalIgnoreCase) == true
                    && !(p.ArchiveDirectory?.Contains("43.20", StringComparison.OrdinalIgnoreCase) == true)));
            if (latestProf is not null && !ReferenceEquals(curProf, latestProf))
            {
                LogLine($"SWITCHING_IN_MEMORY_TO_PROFILE: '{latestProf.ProfileName}' ver={latestProf.FortniteVersion} dir='{latestProf.ArchiveDirectory}'");
                foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, latestProf);
                await UEParse.Initialize();
            }

            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider!;
            LogLine($"VFS_STATE: Mounted={provider.MountedVfs.Count} Unloaded={provider.UnloadedVfs.Count} Files={provider.Files.Count} DataFolder='{App.DataFolder.FullName}'");
            foreach (var uv in provider.UnloadedVfs.Take(30))
                LogLine($"  UNLOADED_VFS: {uv.Path} guid={uv.EncryptionKeyGuid}");
            var vegaUmaps = provider.Files.Keys.Where(k => k.Contains("Vega_Terrain", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).Take(10).ToList();
            LogLine($"VEGA_UMAPS({vegaUmaps.Count}): {string.Join(", ", vegaUmaps)}");

            // 1. Pak search: farm fields (red/orange/yellow), LayerInfo, MI_Vega_*Terrain*, Winterfest HolidayTree Llama
            var farmKeys = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && (
                    k.Contains("HolidayTree/Materials/", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("HolidayTree/Impostor/", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("PepperFarm", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("Farmland", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("CropPattern", StringComparison.OrdinalIgnoreCase)
                    || (k.Contains("Vega", StringComparison.OrdinalIgnoreCase) && (
                        k.Contains("Farm", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Wheat", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Crop", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Field", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Soil", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("BiomeGrass", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("LayerInfo", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("LS_Base", StringComparison.OrdinalIgnoreCase)
                        || k.Contains("Terrain", StringComparison.OrdinalIgnoreCase) && (k.Contains("MI_", StringComparison.OrdinalIgnoreCase) || k.Contains("M_", StringComparison.OrdinalIgnoreCase) || k.Contains("T_", StringComparison.OrdinalIgnoreCase))))))
                .OrderBy(k => k).Take(140).ToList();
            LogLine($"=== V4226 PAK KEYS ({farmKeys.Count}) ===");
            foreach (var f in farmKeys) LogLine($"  {f}");

            // Dump HolidayTree impostor & Vega terrain/farm textures/materials
            var extraMatKeys = farmKeys
                .Where(k => k.Contains("MI_SM_Hermes_HolidayTree_A_Impostor", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("Farmland", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("PepperFarm/TechArt/", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("BiomeGrass", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("LS_Base", StringComparison.OrdinalIgnoreCase)
                            || k.Contains("LayerInfo", StringComparison.OrdinalIgnoreCase))
                .Take(20).ToList();
            LogLine($"=== EXTRA MAT KEYS ({extraMatKeys.Count}) ===");
            foreach (var fullKey in extraMatKeys)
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
                            DumpAuditObject(ex, LogLine, 25);
                    }
                }
                catch (Exception ex) { LogLine($"  ERR: {ex.Message}"); }
            }

            // 2. Load Vega_Terrain (wait properly until Vega_Terrain appears in MapVM.Maps!)
            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            FortnitePorting.Models.Map.WorldPartitionMap? targetMap = null;
            for (var i = 0; i < 80; i++)
            {
                targetMap = MapVM.Maps.FirstOrDefault(m =>
                    m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase)
                    || m.MapInfo.Name.Contains("Vega", StringComparison.OrdinalIgnoreCase));
                if (targetMap is not null) break;
                await Task.Delay(250);
            }
            LogLine($"AVAILABLE_MAPS({MapVM.Maps.Count}): {string.Join(", ", MapVM.Maps.Select(m => m.MapInfo.Name))}");
            if (targetMap is null)
                throw new InvalidOperationException($"Map '{wantedMap}' not found (count={MapVM.Maps.Count}).");

            await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
            await Task.Delay(250);
            for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
                await Task.Delay(250);

            // Inspect Landscape cells covering the farm (-1300..-850, Z/UE-Y: -100..500 -> UE X=x*100, Y=z*100)
            var farmOverviewCam = new TestCameraSpec { Id = "farm_over", Map = targetMap.MapInfo.Name, X = -619.2, Y = 166.3, Z = 322.2, Yaw = -143.1, Pitch = -30.0, UseTextures = true, ShowWater = true };
            var farmCloseCam    = new TestCameraSpec { Id = "farm_close", Map = targetMap.MapInfo.Name, X = -1080.0, Y = 95.0, Z = 160.0, Yaw = 180.0, Pitch = -38.0, UseTextures = true, ShowWater = true };

            // Scan map cells for BP_Winterfest_HolidayTree_A_Llama & red farm field props
            string? holidayCellPath = null;
            float holX = 0, holY = 0, holZ = 0;
            var farmProps = new List<string>();
            var landscapeMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var landscapeLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var allCells = targetMap.Grids.SelectMany(g => g.Maps).Where(c => !string.IsNullOrEmpty(c.Path))
                .DistinctBy(c => c.Path).ToList();
            LogLine($"=== SCANNING {allCells.Count} L0 CELLS FOR HolidayTree_A_Llama + FARM PROPS ===");
            var farmCellCount = 0;
            foreach (var cell in allCells)
            {
                var cb = cell.CellBounds;
                var inFarm = cb.Max.X >= -140000f && cb.Min.X <= -75000f && cb.Max.Y >= -25000f && cb.Min.Y <= 55000f;
                if (inFarm) farmCellCount++;
                if (!inFarm && holidayCellPath is not null) continue;
                try
                {
                    var pkg = await provider.LoadPackageAsync(cell.Path);
                    if (pkg is null) continue;
                    foreach (var expLazy in pkg.ExportsLazy)
                    {
                        var exp = expLazy.Value;
                        if (holidayCellPath is null && exp.Name.Contains("1790179598", StringComparison.OrdinalIgnoreCase))
                        {
                            holidayCellPath = cell.Path;
                            var loc = exp.TryGetValue(out global::CUE4Parse.UE4.Objects.Core.Math.FVector relLoc, "RelativeLocation") ? relLoc : default;
                            if (exp.TryGetValue(out FPackageIndex rc, "RootComponent") && !rc.IsNull)
                            {
                                var rco = rc.Load();
                                if (rco is not null && rco.TryGetValue(out global::CUE4Parse.UE4.Objects.Core.Math.FVector rLoc, "RelativeLocation"))
                                    loc = rLoc;
                            }
                            holX = loc.X * 0.01f; holY = loc.Z * 0.01f; holZ = loc.Y * 0.01f;
                            LogLine($"FOUND_HOLIDAY_TREE '{exp.Name}' ({exp.ExportType}) cell='{cell.Path}' pos=({holX:0.0},{holY:0.0},{holZ:0.0})");
                            DumpAuditObject(exp, LogLine, 20);
                        }
                        if (inFarm)
                        {
                            if (exp.ExportType.Contains("LandscapeComponent", StringComparison.OrdinalIgnoreCase))
                            {
                                if (exp.TryGetValue(out FPackageIndex ov, "OverrideMaterial") && !ov.IsNull)
                                    landscapeMats.Add(ov.ResolvedObject?.GetPathName() ?? ov.Name);
                                if (exp.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] allocs, "WeightmapLayerAllocations"))
                                {
                                    foreach (var al in allocs)
                                        if (al.TryGetValue(out FPackageIndex li, "LayerInfo") && !li.IsNull)
                                            landscapeLayers.Add(li.Name);
                                }
                            }
                            else if (farmProps.Count < 80 && (
                                exp.Name.Contains("Field", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Farmland", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Crop", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Pepper", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Wheat", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Furrow", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Soil", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Farm_Dirt", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Tilled", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("DirtMound", StringComparison.OrdinalIgnoreCase)
                                || exp.Name.Contains("Decal", StringComparison.OrdinalIgnoreCase)))
                            {
                                farmProps.Add($"{exp.ExportType}: {exp.Name} (tmpl={exp.Template?.Name})");
                            }
                        }
                    }
                }
                catch { }
            }
            LogLine($"FARM_CELLS={farmCellCount} | LANDSCAPE_MATS({landscapeMats.Count}):");
            foreach (var lm in landscapeMats.OrderBy(x => x)) LogLine($"  LMAT: {lm}");
            LogLine($"LANDSCAPE_LAYERS({landscapeLayers.Count}): {string.Join(", ", landscapeLayers.OrderBy(x => x))}");
            LogLine($"FARM_PROPS({farmProps.Count}):");
            foreach (var fp in farmProps) LogLine($"  FPROP: {fp}");

            // Dump all landscape proxy OverrideMaterials & LayerInfos for Vega_Terrain
            var discLayers = global::CUE4Parse_Conversion.Dto.MeshLodDto<global::CUE4Parse_Conversion.Dto.MeshVertex>.DiscoveredLandscapeLayers;
            LogLine($"DISCOVERED_LANDSCAPE_LAYERS({discLayers.Count}):");
            foreach (var kv in discLayers.OrderByDescending(k => k.Value).Take(50))
                LogLine($"  LAYER: {kv.Key} = {kv.Value}");

            // Dump HolidayTree_A_Llama in standalone material/mesh check + scene capture beside normal tree
            var userFarmCam     = new TestCameraSpec { Id = "farm_user", Map = targetMap.MapInfo.Name, X = -987.7, Y = 178.5, Z = 126.1, Yaw = 95.1, Pitch = -67.0, UseTextures = true, ShowWater = true };
            var camList = new List<TestCameraSpec> { farmOverviewCam, farmCloseCam, userFarmCam };
            if (holidayCellPath is not null)
                camList.Add(new TestCameraSpec { Id = "holiday", Map = targetMap.MapInfo.Name, X = holX + 12.0, Y = holY + 5.5, Z = holZ + 12.0, Yaw = -135.0, Pitch = -10.0, UseTextures = true, ShowWater = true });

            var (vm, _, loadMs, ramMb) = await StreamMapCellsForTestAsync(
                targetMap, camList, LogLine, maxCells: 165, includeHlodCompleteness: true,
                requiredCellTokens: [
                    "8P5YFZQ7K4Y8OD3TAEBSGVNP2",
                    "18O2MU4GEREYCWX98FGLQNEJY",
                    "E6D4STG0H7DQ6TCEUGSB4JFDZ",
                    "8U9BCNABJYZMAMNIWYTVW89QU",
                    "3HTJLE1BMMPJQ8C7G4Z9NAYL3",
                    "5X2PEKVNF9TGKCL7B3Q6YG92G",
                    "3ZM7OTRQV7EF2ST4OEV48UBDU"
                ]);
            LogLine($"=== LOAD DONE: {loadMs}ms | PeakRAM={ramMb}MB | Meshes={vm.MeshCount} ===");
            var discPost = global::CUE4Parse_Conversion.Dto.MeshLodDto<global::CUE4Parse_Conversion.Dto.MeshVertex>.DiscoveredLandscapeLayers;
            LogLine($"POST_LOAD_LANDSCAPE_LAYERS({discPost.Count}):");
            foreach (var kv in discPost.OrderByDescending(k => k.Value).Take(50))
                LogLine($"  LAYER: {kv.Key} = {kv.Value}");
            LogLine($"MAPINFO: Name={targetMap.MapInfo.Name} Scale={targetMap.MapInfo.Scale} XOff={targetMap.MapInfo.XOffset} YOff={targetMap.MapInfo.YOffset} Rotate={targetMap.MapInfo.RotateGrid} Minimap={targetMap.MapInfo.MinimapPath}");
            LogLine($"TERRAIN_COLORS: Grass={FortnitePorting.Rendering.Core.Scene.ActiveTerrainGrassColor} Gravel={FortnitePorting.Rendering.Core.Scene.ActiveTerrainGravelColor} Sand={FortnitePorting.Rendering.Core.Scene.ActiveTerrainSandColor} Mud={FortnitePorting.Rendering.Core.Scene.ActiveTerrainMudColor} Asphalt={FortnitePorting.Rendering.Core.Scene.ActiveTerrainAsphaltColor} Farmland={FortnitePorting.Rendering.Core.Scene.ActiveTerrainFarmlandColor}");
            LogLine($"RVT_PARAMS: Params={FortnitePorting.Rendering.Core.Scene.ActiveRvtParams} Rotate={FortnitePorting.Rendering.Core.Scene.ActiveRvtRotateGrid} BiomeMaskBounds={FortnitePorting.Rendering.Core.Scene.ActiveBiomeMaskBounds} HasMinimap={FortnitePorting.Rendering.Core.Scene.ActiveHasTerrainMinimap} MaskMode={FortnitePorting.Rendering.Core.Scene.ActiveBiomeMaskMode}");

            var mrs = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()
                      ?? throw new InvalidOperationException("MeshRenderSystem missing");
            var s = FortnitePorting.Rendering.Core.Scene.CurrentRenderSettings;

            // Find HolidayTree_A_Llama & nearest reference tree in loaded scene
            var dump = mrs.DumpV4226SceneAudit(holidayCellPath is not null ? "1790179598" : "HolidayTree_A_Llama");
            foreach (var ln in dump.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                LogLine(ln.TrimEnd('\r'));

            // Extract exact position of loaded HolidayTree actor if found in scene
            if (dump.Contains("HOLIDAY_POS="))
            {
                var m = System.Text.RegularExpressions.Regex.Match(dump, @"HOLIDAY_POS=\(([-\d,\.]+),([-\d,\.]+),([-\d,\.]+)\)");
                if (m.Success
                    && float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var px)
                    && float.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var py)
                    && float.TryParse(m.Groups[3].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pz))
                {
                    holX = px; holY = py; holZ = pz;
                }
            }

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

            async Task CaptureWithTerrainModeAsync(string name, TestCameraSpec cam, FortnitePorting.Rendering.Core.ERenderViewMode mode, int terrainMode)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions.FirstOrDefault(o => o.Mode == terrainMode) ?? vm.TerrainShadingOptions[0];
                    s.TerrainShadingMode = terrainMode;
                });
                await CaptureAsync(name, cam, mode);
            }

            await CaptureAsync("farm_overview_before.jpg", farmOverviewCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            await CaptureAsync("farm_close_before.jpg", farmCloseCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            await CaptureWithTerrainModeAsync("farm_user_mode1.jpg", userFarmCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("farm_user_mode3.jpg", userFarmCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 3);
            // Exact 4 user close-up cameras + whole-farm top-down matching real-game reference!
            var uCam1 = new TestCameraSpec { Id = "u1", Map = targetMap.MapInfo.Name, X = -921.6, Y = 95.4, Z = 17.1, Yaw = -35.1, Pitch = -68.7 };
            var uCam2 = new TestCameraSpec { Id = "u2", Map = targetMap.MapInfo.Name, X = -1135.1, Y = 55.9, Z = 64.2, Yaw = 158.9, Pitch = -56.4 };
            var uCam3 = new TestCameraSpec { Id = "u3", Map = targetMap.MapInfo.Name, X = -953.7, Y = 70.1, Z = 231.5, Yaw = 2.8, Pitch = -57.8 };
            var uCam4 = new TestCameraSpec { Id = "u4", Map = targetMap.MapInfo.Name, X = -628.5, Y = 98.5, Z = 41.2, Yaw = -57.7, Pitch = -57.5 };
            var topFarmCam = new TestCameraSpec { Id = "top", Map = targetMap.MapInfo.Name, X = -860.0, Y = 520.0, Z = 105.0, Yaw = 0.0, Pitch = -89.0 };
            await CaptureWithTerrainModeAsync("user_cam1_silos.jpg", uCam1, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("user_cam2_red_beds.jpg", uCam2, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("user_cam3_wheat_bridge.jpg", uCam3, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("user_cam4_east_green.jpg", uCam4, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("farm_topdown_full.jpg", topFarmCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);

            // v4.2.27 Close-up graphical detail cameras: red bed edge/holes, grazing soil normals, wheat 3D stalks, gravel pebbles, sand, under-tree leaves!
            var cuRedEdge = new TestCameraSpec { Id = "cu_red_edge", Map = targetMap.MapInfo.Name, X = -1140.0, Y = 40.0, Z = 74.0, Yaw = 160.0, Pitch = -48.0 };
            var cuRedLow  = new TestCameraSpec { Id = "cu_red_low",  Map = targetMap.MapInfo.Name, X = -1148.0, Y = 31.5, Z = 66.0, Yaw = 115.0, Pitch = -14.0 };
            var cuWheat   = new TestCameraSpec { Id = "cu_wheat",    Map = targetMap.MapInfo.Name, X = -956.0,  Y = 38.0, Z = 228.0, Yaw = 40.0, Pitch = -24.0 };
            var cuGravel  = new TestCameraSpec { Id = "cu_gravel",   Map = targetMap.MapInfo.Name, X = -978.0,  Y = 40.0, Z = 104.0, Yaw = 35.0, Pitch = -26.0 };
            var cuSand    = new TestCameraSpec { Id = "cu_sand",     Map = targetMap.MapInfo.Name, X = -720.0,  Y = 18.0, Z = -220.0, Yaw = 20.0, Pitch = -26.0 };
            var cuTree    = new TestCameraSpec { Id = "cu_tree",     Map = targetMap.MapInfo.Name, X = -924.0,  Y = 26.8, Z = 93.0, Yaw = 128.0, Pitch = -24.0 };
            var cuGravelLow = new TestCameraSpec { Id = "cu_gravel_low", Map = targetMap.MapInfo.Name, X = -976.0, Y = 29.0, Z = 104.0, Yaw = 35.0, Pitch = -18.0 };
            await CaptureWithTerrainModeAsync("v4227_cu_red_edge.jpg", cuRedEdge, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_cu_red_low.jpg",  cuRedLow,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_cu_wheat.jpg",    cuWheat,   FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_cu_gravel.jpg",   cuGravel,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_cu_gravel_low.jpg", cuGravelLow, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_cu_sand.jpg",     cuSand,    FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_cu_tree.jpg",     cuTree,    FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);

            // Macro close-ups (1-2m grazing surface detail, plowed pepper rows, wheat stalks) + God Rays / Ground Mist / Post-Process!
            var macroSoil      = new TestCameraSpec { Id = "macro_soil",   Map = targetMap.MapInfo.Name, X = -1148.5, Y = 29.2, Z = 68.5,  Yaw = 115.0, Pitch = -24.0 };
            var macroGravel    = new TestCameraSpec { Id = "macro_gravel", Map = targetMap.MapInfo.Name, X = -976.0,  Y = 23.0, Z = 104.5, Yaw = 35.0,  Pitch = -30.0 };
            var macroWheat     = new TestCameraSpec { Id = "macro_wheat",  Map = targetMap.MapInfo.Name, X = -952.0,  Y = 30.8, Z = 223.5, Yaw = 40.0,  Pitch = -16.0 };
            var macroPepperRow = new TestCameraSpec { Id = "macro_pepper", Map = targetMap.MapInfo.Name, X = -1159.0, Y = 36.5, Z = 90.0,  Yaw = -65.0, Pitch = -28.0 };
            var godRaysMist    = new TestCameraSpec { Id = "godrays_mist", Map = targetMap.MapInfo.Name, X = -1020.0, Y = 62.0, Z = -25.0, Yaw = 25.0,  Pitch = -8.0 };
            var pepperClose    = new TestCameraSpec { Id = "pepper_close", Map = targetMap.MapInfo.Name, X = -996.0,  Y = 30.5, Z = 48.0,  Yaw = 155.0, Pitch = -26.0 };
            await CaptureWithTerrainModeAsync("v4227_macro_soil.jpg",        macroSoil,      FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_macro_gravel.jpg",      macroGravel,    FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_macro_wheat.jpg",       macroWheat,     FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_macro_pepper_rows.jpg", macroPepperRow, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_godrays_mist.jpg",      godRaysMist,    FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_pepper_closeup.jpg",    pepperClose,    FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);

            // Reference-matched views from user's Chapter 8 screenshots (Battle Bus clouds+wall, silos+wheat, MegaWall loaded vs unloaded, underwater up+down)
            var refBusWall     = new TestCameraSpec { Id = "ref_bus_wall",    Map = targetMap.MapInfo.Name, X = -1080.0, Y = 300.0, Z = -260.0, Yaw = 16.0,   Pitch = -17.0 };
            var refWheatSilos  = new TestCameraSpec { Id = "ref_wheat_silos", Map = targetMap.MapInfo.Name, X = -955.0,  Y = 33.5,  Z = 248.0,  Yaw = -8.0,   Pitch = -11.0 };
            var megaWallFront  = new TestCameraSpec { Id = "megawall_front",  Map = targetMap.MapInfo.Name, X = 260.0,   Y = 190.0, Z = -140.0, Yaw = 0.0,    Pitch = -5.0 };

            // Auto-pick a REAL shallow sandy bay right next to the farm so underwater shots show crisp seabed, caustics, fog & vignette!
            var uwWaterY = s.WaterLevel;
            var bestUwX = -1190.0f;
            var bestUwZ = 95.0f;
            var bestUwBed = uwWaterY - 3.6f;
            var bestUwScore = float.MaxValue;
            for (var tx = -1280.0f; tx <= -1120.0f; tx += 12.0f)
            {
                for (var tz = -120.0f; tz <= 240.0f; tz += 12.0f)
                {
                    if (!vm.TrySampleTerrainHeight(tx, tz, out var ty)) continue;
                    var depth = uwWaterY - ty;
                    if (depth < 2.4f || depth > 5.2f) continue;
                    var score = MathF.Abs(depth - 3.6f);
                    if (score < bestUwScore)
                    {
                        bestUwScore = score;
                        bestUwX = tx;
                        bestUwZ = tz;
                        bestUwBed = ty;
                    }
                }
            }
            if (bestUwScore == float.MaxValue)
            {
                // Wider fallback coastal scan around the western/southern shores
                for (var tx = -1420.0f; tx <= -1000.0f; tx += 18.0f)
                {
                    for (var tz = -260.0f; tz <= 380.0f; tz += 18.0f)
                    {
                        if (!vm.TrySampleTerrainHeight(tx, tz, out var ty)) continue;
                        var depth = uwWaterY - ty;
                        if (depth < 2.0f || depth > 7.5f) continue;
                        var score = MathF.Abs(depth - 3.8f);
                        if (score < bestUwScore)
                        {
                            bestUwScore = score;
                            bestUwX = tx;
                            bestUwZ = tz;
                            bestUwBed = ty;
                        }
                    }
                }
            }
            LogLine($"V4228_UW_SPOT: X={bestUwX:0.0} Z={bestUwZ:0.0} WaterY={uwWaterY:0.00} SeabedY={bestUwBed:0.00} Depth={uwWaterY - bestUwBed:0.00}m Found={bestUwScore < float.MaxValue}");
            var underwaterUp   = new TestCameraSpec { Id = "uw_up",   Map = targetMap.MapInfo.Name, X = bestUwX, Y = uwWaterY - 1.6f, Z = bestUwZ, Yaw = -20.0, Pitch = 32.0 };
            var underwaterDown = new TestCameraSpec { Id = "uw_down", Map = targetMap.MapInfo.Name, X = bestUwX, Y = uwWaterY - 1.3f, Z = bestUwZ, Yaw = -20.0, Pitch = -34.0 };
            await CaptureWithTerrainModeAsync("v4227_ref_battlebus_wall.jpg", refBusWall,     FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_ref_wheat_silos.jpg",    refWheatSilos,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_megawall_compare.jpg",   megaWallFront,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_underwater_up.jpg",      underwaterUp,   FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4227_underwater_down.jpg",    underwaterDown, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);

            // v4.2.28 Verification Cameras: DirtMounds, circular wheat field, waterfall tunnel (+ pixel probes!), Overdraw Raw/Effective, & perf telemetry
            var dirtMoundsCam   = new TestCameraSpec { Id = "v4228_mounds", Map = targetMap.MapInfo.Name, X = -897.5, Y = 28.6, Z = 8.2,    Yaw = -53.9, Pitch = -18.9 };
            var circWheatCam    = new TestCameraSpec { Id = "v4228_wheat",  Map = targetMap.MapInfo.Name, X = -854.0, Y = 53.5, Z = 163.9,  Yaw = -46.4, Pitch = -44.6 };
            var tunnelCam       = new TestCameraSpec { Id = "v4228_tunnel", Map = targetMap.MapInfo.Name, X = 800.1,  Y = 69.0, Z = -119.7, Yaw = -15.6, Pitch = -1.1 };
            await CaptureWithTerrainModeAsync("v4228_dirt_mounds.jpg",      dirtMoundsCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4228_circular_wheat.jpg",   circWheatCam,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4228_waterfall_tunnel.jpg", tunnelCam,     FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4228_tunnel_albedo.jpg",    tunnelCam,     FortnitePorting.Rendering.Core.ERenderViewMode.Unlit, 1);

            // Verify live resolved materials (MI_Camper, DirtMound, DirtMound_Darker, CompiledSectionMIC_3)
            if (vm.PreviewRoot is not null)
            {
                var matChecks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                void ScanMats(FortnitePorting.Rendering.Actors.Actor a)
                {
                    foreach (var c in a.Components)
                    {
                        if (c is FortnitePorting.Rendering.Components.Mesh.MeshComponent mc && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr)
                        {
                            foreach (var m in smr.Materials)
                            {
                                if (m is null) continue;
                                var sn = m.SourceName ?? string.Empty;
                                if (sn.Equals("MI_Camper", StringComparison.OrdinalIgnoreCase)
                                    || sn.Contains("DirtMound", StringComparison.OrdinalIgnoreCase)
                                    || sn.Equals("CompiledSectionMIC_3", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!matChecks.ContainsKey(sn))
                                        matChecks[sn] = $"Diff='{m.DiffuseTexName}'({m.Diffuse[0]?.Width}x{m.Diffuse[0]?.Height}) Norm='{m.NormalTexName}' Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) Fol={m.IsTwoSidedFoliage} Rvt={m.GetRvtMode()}";
                                }
                            }
                        }
                    }
                    foreach (var ch in a.Children) ScanMats(ch);
                }
                ScanMats(vm.PreviewRoot);
                foreach (var kv in matChecks.OrderBy(k => k.Key))
                    LogLine($"V4228_MAT_CHECK[{kv.Key}]: {kv.Value}");
                if (matChecks.Count == 0) LogLine("V4228_MAT_CHECK: NONE_FOUND_IN_LOADED_CELLS");

                // Frame and capture proof shots for Car_RV_C (MI_Camper) and snowy CompiledSection_1803418197
                async Task CaptureActorTokenAsync(string token, string shotName, float distMult, float elevMult)
                {
                    FortnitePorting.Rendering.Actors.Actor? found = null;
                    FortnitePorting.Rendering.Components.Mesh.MeshComponent? foundMc = null;
                    FortnitePorting.Rendering.Renderers.StaticMeshRenderer? foundSmr = null;
                    void FindActor(FortnitePorting.Rendering.Actors.Actor a)
                    {
                        if (found is not null) return;
                        if ((a.Name ?? string.Empty).Contains(token, StringComparison.OrdinalIgnoreCase))
                        {
                            var mc = a.Components.OfType<FortnitePorting.Rendering.Components.Mesh.MeshComponent>().FirstOrDefault();
                            if (mc?.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr)
                            {
                                found = a; foundMc = mc; foundSmr = smr;
                                return;
                            }
                        }
                        foreach (var ch in a.Children) FindActor(ch);
                    }
                    FindActor(vm.PreviewRoot);
                    if (found is null || foundMc is null || foundSmr is null)
                    {
                        LogLine($"V4228_ACTOR_SHOT[{token}]: NOT_FOUND");
                        return;
                    }
                    var bsz = foundSmr.BoundingBox.GetSize() * 0.01f;
                    var sc = foundMc.Transform.Scale;
                    var rad = Math.Clamp(new Vector3(MathF.Abs(bsz.X * sc.X), MathF.Abs(bsz.Y * sc.Y), MathF.Abs(bsz.Z * sc.Z)).Length * 0.5f, 3.0f, 120.0f);
                    var centerUe = (foundSmr.BoundingBox.Min + foundSmr.BoundingBox.Max) * 0.5f * 0.01f;
                    var center = foundMc.WorldMatrix.Row3.Xyz + new Vector3(0f, MathF.Max(MathF.Abs(bsz.Z * sc.Z) * 0.2f, 0.8f), 0f);
                    if (centerUe.Size() > 1.0f && centerUe.Size() < 500f)
                    {
                        // Mesh-space center offset when pivot is at corner (e.g. CompiledSection tiles)
                        center = Vector3.TransformPosition(new Vector3(centerUe.X, centerUe.Z, centerUe.Y), foundMc.WorldMatrix);
                    }
                    var off = new Vector3(rad * distMult, rad * elevMult, rad * distMult);
                    var camPos = center + off;
                    var dir = Vector3.Normalize(center - camPos);
                    var yawDeg = MathF.Atan2(dir.X, dir.Z) * (180f / MathF.PI);
                    var pitchDeg = MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)) * (180f / MathF.PI);
                    var spec = new TestCameraSpec { Id = token, Map = targetMap.MapInfo.Name, X = camPos.X, Y = camPos.Y, Z = camPos.Z, Yaw = yawDeg, Pitch = pitchDeg };
                    LogLine($"V4228_ACTOR_SHOT[{token}]: Actor='{found.Name}' Center=({center.X:0.0},{center.Y:0.0},{center.Z:0.0}) R={rad:0.0}m Shot={shotName}");
                    await CaptureWithTerrainModeAsync(shotName, spec, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
                }
                await CaptureActorTokenAsync("1226333532", "v4228_rv_camper.jpg", 1.55f, 0.65f);
                await CaptureActorTokenAsync("1803418197", "v4228_snow_compiled_section.jpg", 1.35f, 0.85f);
            }

            // Probe waterfall tunnel arch center (0.5, 0.5) & black floor (0.5, 0.78)
            var tunnelProbeTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.Context?.EnqueueCommand(() =>
            {
                try
                {
                    var msP = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    var camP = vm.Scene?.ActiveCamera;
                    if (msP is null || camP is null) { tunnelProbeTcs.TrySetResult("NO_MS_OR_CAM"); return; }
                    ApplyCameraPose(camP, tunnelCam.X, tunnelCam.Y, tunnelCam.Z, tunnelCam.Yaw, tunnelCam.Pitch);
                    var vw = Math.Max(FortnitePorting.Rendering.Core.Scene.ActiveSceneFramebuffer?.Width ?? 1280, 1);
                    var vh = Math.Max(FortnitePorting.Rendering.Core.Scene.ActiveSceneFramebuffer?.Height ?? 720, 1);
                    var sbP = new StringBuilder();
                    foreach (var (lbl, px, py) in new[] { ("arch_center", 0.50f, 0.50f), ("floor_low", 0.50f, 0.78f), ("floor_mid", 0.50f, 0.68f), ("water_left", 0.35f, 0.85f) })
                    {
                        var info = msP.SelectAtPixel(camP, vw * px, vh * py, vw, vh);
                        var probe = msP.SelectedInspectEntryIndex >= 0 ? msP.FormatInspectProbe(msP.SelectedInspectEntryIndex, s.UseTextures) : "NO_HIT";
                        sbP.AppendLine($"  TUNNEL_PROBE[{lbl} ({px:0.00},{py:0.00})]: {info ?? "null"}");
                        if (msP.SelectedInspectEntryIndex >= 0) sbP.AppendLine(probe);
                    }
                    msP.ClearInspectSelection();
                    tunnelProbeTcs.TrySetResult(sbP.ToString());
                }
                catch (Exception exP) { tunnelProbeTcs.TrySetResult("ERR: " + exP.Message); }
            });
            LogLine(await tunnelProbeTcs.Task);

            // Wheat Overdraw Raw vs Effective (set BOTH vm.WireframeUseCulling AND s.WireframeUseCulling so SyncRenderSettingsToScene preserves it!)
            async Task<(double AvgLuma, double AvgRed)> CaptureOverdrawAsync(string name, bool useCulling)
            {
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.WireframeUseCulling = useCulling;
                    s.WireframeUseCulling = useCulling;
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Overdraw) ?? vm.ViewModes[0];
                    s.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Overdraw;
                    vm.SelectedTerrainShading = vm.TerrainShadingOptions.FirstOrDefault(o => o.Mode == 1) ?? vm.TerrainShadingOptions[0];
                    s.TerrainShadingMode = 1;
                    vm.UseTextures = true; s.UseTextures = true;
                    vm.ShowTerrain = true;
                    vm.ShowWater = true; s.ShowWater = true;
                    vm.ShowGeneratedTerrainFoliage = true; s.ShowGroundFoliage = true;
                    vm.LimitBackgroundFps = false;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                        ApplyCameraPose(c, circWheatCam.X, circWheatCam.Y, circWheatCam.Z, circWheatCam.Yaw, circWheatCam.Pitch);
                });
                await Task.Delay(700);
                var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, name), 92);
                double sumL = 0, sumR = 0;
                var pxCount = Math.Max(1, w * h);
                for (var pi = 0; pi + 3 < rgba.Length; pi += 4)
                {
                    sumR += rgba[pi];
                    sumL += rgba[pi] * 0.299 + rgba[pi + 1] * 0.587 + rgba[pi + 2] * 0.114;
                }
                LogLine($"  SHOT[{name}] {w}x{h} (WireframeUseCulling={useCulling})");
                return (sumL / pxCount, sumR / pxCount);
            }
            var (rawL, rawR) = await CaptureOverdrawAsync("v4228_overdraw_wheat_raw.jpg", false);
            var (effL, effR) = await CaptureOverdrawAsync("v4228_overdraw_wheat_eff.jpg", true);
            LogLine($"V4228_OVERDRAW_DIFF: Raw(Luma={rawL:0.00},R={rawR:0.00}) -> Eff(Luma={effL:0.00},R={effR:0.00}) DeltaR={(effR - rawR):+0.00;-0.00;0.00}");
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.WireframeUseCulling = false;
                s.WireframeUseCulling = false;
                vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == FortnitePorting.Rendering.Core.ERenderViewMode.Lit) ?? vm.ViewModes[0];
                s.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
            });

            // Perf Telemetry: Wheat SmartFoliageOverdrawReduction ON vs OFF + 12-frame camera-turn shadow-stagger sweep
            if (vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>() is { } perfMs)
            {
                foreach (var smartOn in new[] { false, true })
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        s.EnableSmartFoliageOverdrawReduction = smartOn;
                        s.ViewMode = FortnitePorting.Rendering.Core.ERenderViewMode.Lit;
                    });
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } c)
                            ApplyCameraPose(c, circWheatCam.X, circWheatCam.Y, circWheatCam.Z, circWheatCam.Yaw, circWheatCam.Pitch);
                    });
                    await Task.Delay(350);
                    LogLine($"V4228_PERF_WHEAT[Smart={smartOn}]: RenderedTris={perfMs.LastRenderedTriangles:N0} FoliageTris={perfMs.LastFoliageTriangles:N0} FoliageDC={perfMs.LastFoliageDrawCalls} TotalDC={perfMs.LastTotalDrawCalls} FoliageMs={perfMs.LastFoliageMs:0.00} CullMs={perfMs.LastCullMs:0.00} DrawMs={perfMs.LastDrawMs:0.00}");
                }

                // 12-frame camera turn sweep
                var startShadowCount = perfMs.ShadowPassCounter;
                var turnTimes = new List<double>(12);
                for (var fi = 0; fi < 12; fi++)
                {
                    var yawTurn = circWheatCam.Yaw + fi * 18.0;
                    var swT = System.Diagnostics.Stopwatch.StartNew();
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } c)
                            ApplyCameraPose(c, circWheatCam.X, circWheatCam.Y, circWheatCam.Z, yawTurn, -22.0);
                    });
                    await Task.Delay(28);
                    swT.Stop();
                    turnTimes.Add(swT.Elapsed.TotalMilliseconds);
                }
                turnTimes.Sort();
                var shadowDelta = perfMs.ShadowPassCounter - startShadowCount;
                LogLine($"V4228_CAM_TURN_SWEEP[12x18deg]: ShadowRebuilds={shadowDelta} P50={turnTimes[6]:0.0}ms P99={turnTimes[^1]:0.0}ms");
            }

            // v4.2.29 Full Regression & Visual Proof Suite (all 8 user screenshot cameras + inland river underwater + WPO visualizer + audits!)
            LogLine($"V4229_WPO_DEFAULTS: vm.EnableFoliageWpo={vm.EnableFoliageWpo} vm.EnableTreeWpo={vm.EnableTreeWpo} s.EnableFoliageWpo={s.EnableFoliageWpo} s.EnableTreeWpo={s.EnableTreeWpo} s.WpoMaxDist={s.WpoMaxDistance:0.0}");

            // Capture Waterfall Arch in BOTH HLOD-Only mode AND L0 Auto mode!
            await TaskService.RunDispatcherAsync(() => { s.ObjectLodMode = 3; });
            await CaptureWithTerrainModeAsync("v4229_waterfall_hlod.jpg", tunnelCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await TaskService.RunDispatcherAsync(() => { s.ObjectLodMode = 0; });
            await CaptureWithTerrainModeAsync("v4229_waterfall_l0.jpg", tunnelCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);

            var v4229HarvesterCam = new TestCameraSpec { Id = "v4229_harv",  Map = targetMap.MapInfo.Name, X = -945.1,  Y = 39.0, Z = 9.7,   Yaw = -42.8,  Pitch = -18.0 };
            var v4229RoadCrossCam = new TestCameraSpec { Id = "v4229_rcrs",  Map = targetMap.MapInfo.Name, X = -983.1,  Y = 34.1, Z = 118.6, Yaw = -24.0,  Pitch = -55.0 };
            var v4229RoadEndCam   = new TestCameraSpec { Id = "v4229_rend",  Map = targetMap.MapInfo.Name, X = -899.1,  Y = 25.3, Z = 14.9,  Yaw = -134.6, Pitch = -29.2 };
            var v4229WildflowCam  = new TestCameraSpec { Id = "v4229_wild",  Map = targetMap.MapInfo.Name, X = -899.9,  Y = 27.9, Z = 39.2,  Yaw = -156.1, Pitch = -24.9 };
            var v4229MoundYelCam  = new TestCameraSpec { Id = "v4229_myel",  Map = targetMap.MapInfo.Name, X = -878.8,  Y = 32.5, Z = 6.3,   Yaw = -135.8, Pitch = -25.2 };
            var v4229FenceTarpCam = new TestCameraSpec { Id = "v4229_fence", Map = targetMap.MapInfo.Name, X = -336.1,  Y = 8.9,  Z = 181.7, Yaw = 111.9,  Pitch = -29.2 };
            var v4229RedWildCam   = new TestCameraSpec { Id = "v4229_redw",  Map = targetMap.MapInfo.Name, X = -1139.9, Y = 37.1, Z = 23.0,  Yaw = 133.5,  Pitch = -38.9 };

            await CaptureWithTerrainModeAsync("v4229_wheat_harvester.jpg",     v4229HarvesterCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_dirt_road_cross.jpg",     v4229RoadCrossCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_dirt_road_end.jpg",       v4229RoadEndCam,   FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_pepper_wildflowers.jpg",  v4229WildflowCam,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_wheat_mound_yellow.jpg",  v4229MoundYelCam,  FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_fence_tarp.jpg",          v4229FenceTarpCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_wheat_red_wildflowers.jpg", v4229RedWildCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
            await CaptureWithTerrainModeAsync("v4229_wpo_visualizer.jpg",      v4229HarvesterCam, FortnitePorting.Rendering.Core.ERenderViewMode.WpoDebug, 1);

            // Universal Inland River / Elevated Lake Underwater Overlay verification!
            if (mrs.TryFindElevatedLocalWaterSpot(s.WaterLevel, out var riverPos, out var riverSurfY, out var riverSlurp))
            {
                var riverUwCam = new TestCameraSpec
                {
                    Id = "v4229_river_uw",
                    Map = targetMap.MapInfo.Name,
                    X = riverPos.X,
                    Y = riverSurfY - 1.35f,
                    Z = riverPos.Z,
                    Yaw = -45.0,
                    Pitch = -14.0
                };
                await CaptureWithTerrainModeAsync("v4229_inland_river_uw.jpg", riverUwCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit, 1);
                LogLine($"V4229_INLAND_UW: Pos=({riverPos.X:0.0},{riverSurfY - 1.35f:0.0},{riverPos.Z:0.0}) SurfY={riverSurfY:0.00} IsSlurp={riverSlurp} ActiveSurfY={FortnitePorting.Rendering.Core.Scene.ActiveWaterSurfaceY:0.00} ActiveDepth={FortnitePorting.Rendering.Core.Scene.ActiveUnderwaterDepth:0.00}m ActiveSlurp={FortnitePorting.Rendering.Core.Scene.ActiveUnderwaterIsSlurp}");
            }
            else
            {
                LogLine("V4229_INLAND_UW: NO_ELEVATED_LOCAL_WATER_FOUND");
            }

            // Full Tree Canopy WPO Audit + Fence/Tarp Material Audit across entire loaded Vega_Terrain scene!
            if (vm.PreviewRoot is not null)
            {
                var wpoEnabledMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var wpoMissedCanopy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var wpoSkippedBark = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var fenceMatDump = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                void AuditV4229Materials(FortnitePorting.Rendering.Actors.Actor a)
                {
                    var an = a.Name ?? string.Empty;
                    var isFenceActor = an.Contains("Fence", StringComparison.OrdinalIgnoreCase) && an.Contains("Tarp", StringComparison.OrdinalIgnoreCase);
                    foreach (var c in a.Components)
                    {
                        if (c is not FortnitePorting.Rendering.Components.Mesh.MeshComponent mc
                            || mc.Renderer is not FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr)
                            continue;
                        foreach (var m in smr.Materials)
                        {
                            if (m is null) continue;
                            var sn = m.SourceName ?? string.Empty;
                            var bn = m.BaseMaterialName ?? string.Empty;
                            if (m.CanUseTreeWpo)
                                wpoEnabledMats.Add($"{sn}({bn})");
                            else if (m.IsOpaqueBarkOrTrunk)
                                wpoSkippedBark.Add(sn);
                            else if (!m.IsImpostor && !m.IsShadowProxy && (m.IsMasked || m.IsTwoSidedFoliage)
                                     && (sn.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Cypress", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Bush", StringComparison.OrdinalIgnoreCase)
                                         || sn.Contains("Foliage", StringComparison.OrdinalIgnoreCase)))
                                wpoMissedCanopy.Add($"{sn}({bn})");

                            if (isFenceActor || sn.Contains("ChainLink", StringComparison.OrdinalIgnoreCase) || sn.Contains("Tarp", StringComparison.OrdinalIgnoreCase))
                            {
                                var k = $"{sn}|{m.DiffuseTexName}";
                                fenceMatDump.TryAdd(k, $"Actor={an} Base={bn} Diff='{m.DiffuseTexName}' Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) TwoSided={m.IsTwoSided} SfxTint={m.HasSfxTint} Masked={m.IsMasked} Wpo={m.CanUseTreeWpo}");
                            }
                        }
                    }
                    foreach (var ch in a.Children) AuditV4229Materials(ch);
                }
                AuditV4229Materials(vm.PreviewRoot);
                LogLine($"V4229_TREE_WPO_AUDIT: EnabledUnique={wpoEnabledMats.Count} SkippedBarkUnique={wpoSkippedBark.Count} MissedCanopyUnique={wpoMissedCanopy.Count}");
                if (wpoMissedCanopy.Count > 0)
                    LogLine($"  V4229_WPO_MISSED: {string.Join(", ", wpoMissedCanopy.Take(20))}");
                LogLine($"  V4229_WPO_SAMPLE_ENABLED: {string.Join(", ", wpoEnabledMats.OrderBy(x => x).Take(25))}");
                foreach (var kv in fenceMatDump.OrderBy(x => x.Key).Take(20))
                    LogLine($"V4229_FENCE_MAT[{kv.Key}]: {kv.Value}");
            }

            if (vm.PreviewRoot is not null)
            {
                var scTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var pepperMeshCount = 0;
                void CountScatter(FortnitePorting.Rendering.Actors.Actor a)
                {
                    if ((a.Name ?? string.Empty).Contains("ScatterPepper", StringComparison.OrdinalIgnoreCase))
                        pepperMeshCount++;
                    foreach (var c in a.Components)
                        if (c is FortnitePorting.Rendering.Components.Mesh.MeshComponent mc && mc.Renderer is FortnitePorting.Rendering.Renderers.GroundScatterRenderer gsr)
                            scTotals[gsr.Layer.Kind.ToString()] = scTotals.TryGetValue(gsr.Layer.Kind.ToString(), out var prev) ? prev + gsr.InstanceCount : gsr.InstanceCount;
                    foreach (var ch in a.Children) CountScatter(ch);
                }
                CountScatter(vm.PreviewRoot);
                LogLine($"V4227_SCATTER_COUNTS: {string.Join(", ", scTotals.Select(kv => $"{kv.Key}={kv.Value:N0}"))} | ScatterPepperActors={pepperMeshCount}");
            }
            LogLine($"V4227_TREE_DIAG: {ModelPreviewWindowModel.LastTreeLeafDiag}");
            LogLine($"V4227_VFX_DIAG: Seen={FortnitePorting.Exporting.Context.ExportContext.VfxDiagActorsSeen} Comps={FortnitePorting.Exporting.Context.ExportContext.VfxDiagCompsFound} Assets={FortnitePorting.Exporting.Context.ExportContext.VfxDiagAssetsFound} Metas={FortnitePorting.Exporting.Context.ExportContext.VfxDiagMetasResolved} Enqueued={FortnitePorting.Exporting.Context.ExportContext.VfxDiagEnqueued} StillPending={FortnitePorting.Exporting.Context.ExportContext.PendingViewerVfxEmitters.Count}");
            if (vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>() is { } auditMs)
                LogLine($"V4227_VFX_STATS: Emitters={auditMs.VfxBillboards.ActiveEmitterCount} Particles={auditMs.VfxBillboards.ActiveParticleCount} Batches={auditMs.VfxBillboards.BatchDrawCalls} Pending={auditMs.VfxBillboards.PendingEmitterCount} Dirty={auditMs.VfxBillboards.IsDirty} ShowVfx={s.ShowVfxParticles}");
            LogLine($"V4227_DEFAULTS: AO={vm.AmbientOcclusionStrength:0.00} Fog={vm.FogStrength:0.00} Mist={vm.FogHeightMistScale:0.00} GroundMist={vm.GroundMistStrength:0.00} FoliageAO={vm.EnableFoliageAmbientOcclusion} Post={vm.EnablePostProcess} Bloom={vm.BloomStrength:0.00}@{vm.BloomThreshold:0.00} Streaks={vm.GlareStreaksStrength:0.00} Rays={vm.GodRaysStrength:0.00} Vig={vm.VignetteStrength:0.00}");
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.SelectedTerrainShading = vm.TerrainShadingOptions.FirstOrDefault(o => o.Mode == 1) ?? vm.TerrainShadingOptions[0];
                s.TerrainShadingMode = 1;
            });
            if (holX != 0f || holZ != 0f)
            {
                var holCam = new TestCameraSpec { Id = "hol", Map = targetMap.MapInfo.Name, X = holX + 16.0, Y = holY + 7.0, Z = holZ + 16.0, Yaw = -135.0, Pitch = -10.0 };
                await CaptureAsync("holiday_tree_compare.jpg", holCam, FortnitePorting.Rendering.Core.ERenderViewMode.Lit);
            }

            AtomicWriteText(Path.Combine(scopeDir, "v4226_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[V4226_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "v4226_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunFarmAlignAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "farm_align");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[FARM_ALIGN] {Line}", line); }

        try
        {
            var curProf = AppSettings.Installation.CurrentProfile;
            var latestProf = AppSettings.Installation.Profiles.FirstOrDefault(p =>
                p.FortniteVersion == EFortniteVersion.LatestInstalled
                || (p.ArchiveDirectory?.Contains(@"\Fortnite\FortniteGame\Content\Paks", StringComparison.OrdinalIgnoreCase) == true
                    && !(p.ArchiveDirectory?.Contains("43.20", StringComparison.OrdinalIgnoreCase) == true)));
            if (latestProf is not null && !ReferenceEquals(curProf, latestProf))
            {
                LogLine($"SWITCHING_IN_MEMORY_TO_PROFILE: '{latestProf.ProfileName}'");
                foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, latestProf);
                await UEParse.Initialize();
            }

            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            foreach (var m in MapVM.Maps)
                LogLine($"MAP_ENTRY: Name='{m.MapInfo.Name}' Pub={m.MapInfo.IsPublished} Id='{m.MapInfo.Id}' Scale={m.MapInfo.Scale} XOff={m.MapInfo.XOffset} YOff={m.MapInfo.YOffset} Rot={m.MapInfo.RotateGrid} Minimap='{m.MapInfo.MinimapPath}'");

            var wantedMap = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m =>
                m.MapInfo.Name.Equals(wantedMap, StringComparison.OrdinalIgnoreCase)
                || m.MapInfo.Name.Contains(wantedMap, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{wantedMap}' not found.");

            var provider = UEParse.Provider!;
            var mmPath = targetMap.MapInfo.MinimapPath;
            if (!string.IsNullOrWhiteSpace(mmPath))
            {
                var mmObj = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(mmPath);
                if (mmObj?.Decode(1024) is { } mmTex)
                {
                    using var mmBmp = mmTex.ToSkBitmap();
                    using var fs = File.Create(Path.Combine(scopeDir, "vega_minimap.png"));
                    mmBmp.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
                    LogLine($"SAVED vega_minimap.png {mmBmp.Width}x{mmBmp.Height} (src {mmObj.ImportedSize.X}x{mmObj.ImportedSize.Y})");
                }
                else LogLine($"WARN: Failed to decode minimap '{mmPath}'");
            }

            // Load ALandscapeProxy tiles directly from persistent level (fast: ~5-8s, no buildings!)
            var worldPkg = await provider.LoadPackageAsync(targetMap.MapInfo.MapPath);
            var proxies = new List<global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy>();
            foreach (var ex in worldPkg.GetExports())
            {
                if (ex is global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp && lp.LandscapeComponents is { Length: > 0 })
                    proxies.Add(lp);
            }
            LogLine($"PERSISTENT_PROXIES={proxies.Count}");
            if (proxies.Count == 0)
            {
                await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
                for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
                    await Task.Delay(250);
                foreach (var grid in targetMap.Grids)
                {
                    foreach (var cell in grid.Maps)
                    {
                        if (!cell.Path.Contains("Terrain", StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            var cPkg = await provider.LoadPackageAsync(cell.Path);
                            foreach (var ex in cPkg.GetExports())
                                if (ex is global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy lp && lp.LandscapeComponents is { Length: > 0 })
                                    proxies.Add(lp);
                        }
                        catch { }
                        if (proxies.Count >= 64) break;
                    }
                    if (proxies.Count >= 64) break;
                }
                LogLine($"STREAMED_PROXIES={proxies.Count}");
            }

            // Rasterize real world-space UE (X, Y) terrain data into 1024x1024 over [-130048 .. +130048] cm!
            // R = wAsphalt (farm grey rectangles & asphalt roads)
            // G = wGravel + wMud (dirt/soil/farm beds)
            // B = landMask (worldZ > 0.0m -> above ocean water)
            const int res = 1024;
            const float halfCm = 130048f;
            var pixels = new byte[res * res * 4];
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            var minUx = float.MaxValue; var maxUx = float.MinValue;
            var minUy = float.MaxValue; var maxUy = float.MinValue;
            var asphaltPx = 0; var soilPx = 0; var landPx = 0;

            foreach (var proxy in proxies)
            {
                var xf = proxy.GetAbsoluteTransformFromRootComponent();
                var scale3 = xf.Scale3D;
                var rot = xf.Rotation;
                var trans = xf.Translation;
                var data = FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PrepareLandscapeData(proxy, mipLevel: 2);
                if (data is not { } d) continue;
                var stride = d.VertexStride;
                var verts = d.Vertices;
                var vertCount = d.BaseSurfaceVertexCount > 0 ? d.BaseSurfaceVertexCount : (verts.Length / stride);
                for (var vi = 0; vi < vertCount; vi++)
                {
                    var o = vi * stride;
                    // PrepareLandscapeData stores viewer (X=ueX*0.01, Y=ueZ*0.01, Z=ueY*0.01)
                    var localUe = new global::CUE4Parse.UE4.Objects.Core.Math.FVector(verts[o + 0] * 100f, verts[o + 2] * 100f, verts[o + 1] * 100f);
                    var worldUe = rot.RotateVector(new global::CUE4Parse.UE4.Objects.Core.Math.FVector(localUe.X * scale3.X, localUe.Y * scale3.Y, localUe.Z * scale3.Z)) + trans;
                    if (worldUe.X < minUx) minUx = worldUe.X; if (worldUe.X > maxUx) maxUx = worldUe.X;
                    if (worldUe.Y < minUy) minUy = worldUe.Y; if (worldUe.Y > maxUy) maxUy = worldUe.Y;

                    var px = (int)((worldUe.X + halfCm) / (2f * halfCm) * (res - 1));
                    var py = (int)((worldUe.Y + halfCm) / (2f * halfCm) * (res - 1));
                    if ((uint)px >= res || (uint)py >= res) continue;
                    var wGravel = verts[o + 13];
                    var wMud = verts[o + 15];
                    var wAsphalt = verts[o + 20];
                    var idx = (py * res + px) * 4;
                    var r = (byte)Math.Clamp(wAsphalt * 255f, 0f, 255f);
                    var g = (byte)Math.Clamp((wGravel + wMud) * 255f, 0f, 255f);
                    var b = (byte)(worldUe.Z > 50f ? 255 : 0);
                    if (r > pixels[idx]) pixels[idx] = r;
                    if (g > pixels[idx + 1]) pixels[idx + 1] = g;
                    if (b > pixels[idx + 2]) pixels[idx + 2] = b;
                    // Also fill 3x3 neighborhood to eliminate sub-pixel gaps from mip=2 sampling
                    for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = px + dx; var ny = py + dy;
                        if ((uint)nx >= res || (uint)ny >= res) continue;
                        var nIdx = (ny * res + nx) * 4;
                        if (r > pixels[nIdx]) pixels[nIdx] = r;
                        if (g > pixels[nIdx + 1]) pixels[nIdx + 1] = g;
                        if (b > pixels[nIdx + 2]) pixels[nIdx + 2] = b;
                    }
                }
            }

            for (var i = 0; i < res * res; i++)
            {
                if (pixels[i * 4] > 100) asphaltPx++;
                if (pixels[i * 4 + 1] > 100) soilPx++;
                if (pixels[i * 4 + 2] > 100) landPx++;
            }
            LogLine($"TERRAIN_BOUNDS_CM: X=[{minUx:0}..{maxUx:0}] Y=[{minUy:0}..{maxUy:0}] AsphaltPx={asphaltPx} SoilPx={soilPx} LandPx={landPx}");

            var info = new SkiaSharp.SKImageInfo(res, res, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
            using var wBmp = new SkiaSharp.SKBitmap(info);
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, wBmp.GetPixels(), pixels.Length);
            using (var fs = File.Create(Path.Combine(scopeDir, "vega_weights.png")))
                wBmp.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
            LogLine($"SAVED vega_weights.png {res}x{res}");

            // Save raw farm-zone sample pixels for quick inspection
            AtomicWriteText(Path.Combine(scopeDir, "farm_align.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FARM_ALIGN] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "farm_align_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunFarmPakAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "farm_pak_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[FARM_PAK] {Line}", line); }

        try
        {
            var curProf = AppSettings.Installation.CurrentProfile;
            var latestProf = AppSettings.Installation.Profiles.FirstOrDefault(p =>
                p.FortniteVersion == EFortniteVersion.LatestInstalled
                || (p.ArchiveDirectory?.Contains(@"\Fortnite\FortniteGame\Content\Paks", StringComparison.OrdinalIgnoreCase) == true
                    && !(p.ArchiveDirectory?.Contains("43.20", StringComparison.OrdinalIgnoreCase) == true)));
            if (latestProf is not null && !ReferenceEquals(curProf, latestProf))
            {
                foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, latestProf);
                await UEParse.Initialize();
            }

            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider!;

            // 1. Search ALL Vega/Terrain, Farmland, Crop, Wheat, Chili, Asphalt, LayerInfo, BiomeMask assets in pak
            var terrainHits = new List<string>();
            var farmMatHits = new List<string>();
            foreach (var kv in provider.Files)
            {
                var k = kv.Key;
                if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
                var kl = k.ToLowerInvariant();
                if (kl.Contains("vega/terrain/") || kl.Contains("vega_ls_") || kl.Contains("farmland") || kl.Contains("wheat_") || kl.Contains("biome_mask") || kl.Contains("biomemask"))
                {
                    if (!kl.Contains("meshes/") && !kl.Contains("audio")) terrainHits.Add(k);
                }
                else if ((kl.Contains("asphalt_layerinfo") || kl.Contains("crop") || kl.Contains("soil") || kl.Contains("chili") || kl.Contains("plowed") || kl.Contains("tillage"))
                         && (kl.Contains("vega") || kl.Contains("brcorematerials") || kl.Contains("landscape") || kl.Contains("terrain")))
                {
                    farmMatHits.Add(k);
                }
            }
            terrainHits.Sort(StringComparer.OrdinalIgnoreCase);
            farmMatHits.Sort(StringComparer.OrdinalIgnoreCase);
            LogLine($"=== VEGA TERRAIN / FARMLAND / BIOME ASSETS ({terrainHits.Count}) ===");
            foreach (var h in terrainHits.Take(160)) LogLine("  " + h);
            LogLine($"=== EXTRA FARM/SOIL/CROP/LAYERINFO ASSETS ({farmMatHits.Count}) ===");
            foreach (var h in farmMatHits.Take(80)) LogLine("  " + h);

            // 2. Inspect ALL ALandscapeProxy components, OverrideMaterials, and LayerInfo allocations across Vega_Terrain!
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains("Vega_Terrain", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Vega_Terrain not found");
            var worldPkg = await provider.LoadPackageAsync(targetMap.MapInfo.MapPath);
            var proxies = worldPkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy>()
                .Where(lp => lp.LandscapeComponents is { Length: > 0 }).ToList();
            LogLine($"=== PERSISTENT PROXIES: {proxies.Count} ===");

            var uniqueOverrideMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uniqueLayerInfos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var farmCompLines = new List<string>();
            var proxyIdx = 0;
            foreach (var proxy in proxies)
            {
                proxyIdx++;
                var xf = proxy.GetAbsoluteTransformFromRootComponent();
                var pMat = proxy.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex? lm, "LandscapeMaterial") && lm is not null ? lm.ResolvedObject?.GetPathName() : "";
                if (!string.IsNullOrWhiteSpace(pMat)) uniqueOverrideMats.Add(pMat!);

                foreach (var compPtr in proxy.LandscapeComponents ?? [])
                {
                    if (compPtr?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent>(out var comp) != true || comp is null) continue;
                    var ovMat = comp.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex? om, "OverrideMaterial") && om is not null ? om.ResolvedObject?.GetPathName() : "";
                    if (!string.IsNullOrWhiteSpace(ovMat)) uniqueOverrideMats.Add(ovMat!);
                    var layers = new List<string>();
                    if (comp.WeightmapLayerAllocations is { Length: > 0 })
                    {
                        foreach (var alloc in comp.WeightmapLayerAllocations)
                        {
                            var ln = alloc.LayerInfo?.Name ?? "";
                            if (!string.IsNullOrWhiteSpace(ln))
                            {
                                uniqueLayerInfos.Add(ln);
                                layers.Add($"{ln}(t{alloc.WeightmapTextureIndex}c{alloc.WeightmapTextureChannel})");
                            }
                        }
                    }
                    // Compute rough component world center in meters
                    var sx = xf.Scale3D.X; var sy = xf.Scale3D.Y;
                    var cx = (xf.Translation.X + comp.SectionBaseX * sx + comp.ComponentSizeQuads * 0.5f * sx) * 0.01f;
                    var cy = (xf.Translation.Y + comp.SectionBaseY * sy + comp.ComponentSizeQuads * 0.5f * sy) * 0.01f;
                    if (cx >= -1300 && cx <= -450 && cy >= -150 && cy <= 400)
                    {
                        farmCompLines.Add($"  COMP({cx:0.0},{cy:0.0}) p='{proxy.Name}' c='{comp.Name}' ov='{ovMat}' layers=[{string.Join(", ", layers)}]");
                    }
                }
            }
            LogLine($"=== UNIQUE LANDSCAPE / OVERRIDE MATERIALS ({uniqueOverrideMats.Count}) ===");
            foreach (var m in uniqueOverrideMats.OrderBy(x => x)) LogLine("  MAT: " + m);
            LogLine($"=== UNIQUE LAYER INFOS ({uniqueLayerInfos.Count}) ===");
            foreach (var l in uniqueLayerInfos.OrderBy(x => x)) LogLine("  LAYER: " + l);
            LogLine($"=== FARM-BOX LANDSCAPE COMPONENTS ({farmCompLines.Count}) ===");
            foreach (var line in farmCompLines) LogLine(line);

            // 3. Dump ALL parameters of every unique Landscape OverrideMaterial + MI_Vega_LS_FarmLandPaint + parent chain!
            void DumpMatParams(string path, int depth = 0)
            {
                if (depth > 4 || string.IsNullOrWhiteSpace(path)) return;
                var clean = path.Split('.')[0];
                if (clean.StartsWith("/BRCoreMaterials", StringComparison.OrdinalIgnoreCase))
                    clean = "FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content" + clean["/BRCoreMaterials".Length..];
                else if (clean.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
                    clean = "FortniteGame/Content" + clean["/Game".Length..];
                var pkg = provider.LoadPackage(clean);
                var mat = pkg.GetExports().FirstOrDefault(e => e is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface) as global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface;
                if (mat is null) { LogLine($"{new string(' ', depth * 2)}[NO MAT] {path}"); return; }
                LogLine($"{new string(' ', depth * 2)}=== MAT ({mat.ExportType}) '{mat.Name}' ({path}) ===");
                if (mat is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                {
                    if (mic.ScalarParameterValues is { Length: > 0 })
                        foreach (var s in mic.ScalarParameterValues) LogLine($"{new string(' ', depth * 2)}  SCALAR {s.ParameterInfo.Name} = {s.ParameterValue}");
                    if (mic.VectorParameterValues is { Length: > 0 })
                        foreach (var v in mic.VectorParameterValues) LogLine($"{new string(' ', depth * 2)}  VECTOR {v.ParameterInfo.Name} = ({v.ParameterValue?.R:0.###},{v.ParameterValue?.G:0.###},{v.ParameterValue?.B:0.###},{v.ParameterValue?.A:0.###})");
                    if (mic.TextureParameterValues is { Length: > 0 })
                        foreach (var t in mic.TextureParameterValues) LogLine($"{new string(' ', depth * 2)}  TEX    {t.ParameterInfo.Name} = {t.ParameterValue.ResolvedObject?.GetPathName()}");
                    if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 })
                        foreach (var sw in mic.StaticParameters.StaticSwitchParameters) LogLine($"{new string(' ', depth * 2)}  SWITCH {sw.Name} = {sw.Value}");
                    if (mic.Parent is { } par && par.ResolvedObject?.GetPathName() is { } pName) DumpMatParams(pName, depth + 1);
                }
            }

            foreach (var m in uniqueOverrideMats.OrderBy(x => x))
            {
                if (m.Contains("Farm", StringComparison.OrdinalIgnoreCase) || m.Contains("Base", StringComparison.OrdinalIgnoreCase) || m.Contains("Vega", StringComparison.OrdinalIgnoreCase))
                {
                    try { DumpMatParams(m); } catch (Exception ex) { LogLine($"  ERR dumping {m}: {ex.Message}"); }
                }
            }
            // Also dump any MI_*_LS_* found in terrainHits!
            foreach (var h in terrainHits.Where(x => x.Contains("MI_", StringComparison.OrdinalIgnoreCase) && x.Contains("LS_", StringComparison.OrdinalIgnoreCase)))
            {
                var p = "/" + h.Replace("FortniteGame/Plugins/GameFeatures/BRCoreMaterials/Content/", "BRCoreMaterials/").Replace(".uasset", "");
                if (p.StartsWith("/FortniteGame/Content/", StringComparison.OrdinalIgnoreCase))
                    p = "/Game/" + p["/FortniteGame/Content/".Length..];
                if (!uniqueOverrideMats.Any(u => u.Contains(Path.GetFileNameWithoutExtension(h), StringComparison.OrdinalIgnoreCase)))
                {
                    try { DumpMatParams(p); } catch (Exception ex) { LogLine($"  ERR dumping extra {h}: {ex.Message}"); }
                }
            }

            // 4. Decode T_Vega_BiomeMask, T_Vega_Wheat_*, FlowerColorProjection_Ch8, T_Vega_CropDetail_256, and dump ALL FlowerFields assets!
            var flowerAssets = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                            (k.Contains("FlowerColorProjection", StringComparison.OrdinalIgnoreCase) ||
                             k.Contains("FlowerFields/Blueprint", StringComparison.OrdinalIgnoreCase) ||
                             k.Contains("T_Vega_CropDetail", StringComparison.OrdinalIgnoreCase) ||
                             k.Contains("T_FarmlandTile_Seamless", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();
            LogLine($"=== FLOWERFIELD / CROPDETAIL ASSETS ({flowerAssets.Count}) ===");
            foreach (var fa in flowerAssets)
            {
                LogLine("  " + fa);
                try
                {
                    var pkg = await provider.LoadPackageAsync(fa[..^7]);
                    foreach (var ex in pkg.GetExports())
                    {
                        if (ex is global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D ft)
                        {
                            if (ft.Decode(1024) is { } bmp)
                            {
                                using var sk = bmp.ToSkBitmap();
                                var outName = ft.Name + ".png";
                                using var fs = File.Create(Path.Combine(scopeDir, outName));
                                sk.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
                                LogLine($"    SAVED_TEX {outName} {sk.Width}x{sk.Height} (src {ft.ImportedSize.X}x{ft.ImportedSize.Y}) fmt={ft.Format} srgb={ft.SRGB} addrX={ft.AddressX} addrY={ft.AddressY}");
                            }
                        }
                        else if (ex is global::CUE4Parse.UE4.Assets.Exports.UObject uo)
                        {
                            LogLine($"    EXPORT {uo.ExportType} '{uo.Name}' props={uo.Properties.Count}");
                            foreach (var prop in uo.Properties)
                                LogLine($"      PROP {prop.Name}: {prop.Tag}");
                        }
                    }
                }
                catch (Exception ex) { LogLine($"    ERR {fa}: {ex.Message}"); }
            }

            // Also check world actors referencing FlowerColorProjection or FlowerFields in Vega_Terrain!
            foreach (var ex in worldPkg.GetExports())
            {
                var s = ex.Name + " " + ex.ExportType;
                if (s.Contains("Flower", StringComparison.OrdinalIgnoreCase) || s.Contains("Farm", StringComparison.OrdinalIgnoreCase) || s.Contains("Crop", StringComparison.OrdinalIgnoreCase))
                    LogLine($"  WORLD_ACTOR {ex.ExportType} '{ex.Name}'");
            }
            // Check MF_Vega_FarmLandPaint & MF_Vega_CropPattern constants/expressions
            // Check MF_Vega_FarmLandPaint & MF_Vega_CropPattern constants/expressions
            // Also decode T_Vega_BiomeC_FieldGuide_512 and dump ALL Constant2Vector / Constant3Vector / VectorParameter / ScalarParameter in MF_Vega_BiomeC_CropPattern & MF_Vega_FieldRows_Native!
            foreach (var tk in new[] {
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Textures/T_Vega_BiomeC_FieldGuide_512",
            })
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(tk);
                    var t = pkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>().FirstOrDefault();
                    if (t?.Decode(1024) is { } bmp)
                    {
                        using var sk = bmp.ToSkBitmap();
                        using var fs = File.Create(Path.Combine(scopeDir, t.Name + ".png"));
                        sk.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
                        LogLine($"SAVED_FIELDGUIDE {t.Name}.png {sk.Width}x{sk.Height} fmt={t.Format} srgb={t.SRGB}");
                    }
                }
                catch (Exception ex) { LogLine($"  FG_ERR {tk}: {ex.Message}"); }
            }
            // Search any assets referencing FarmField or FlowerField or Ch8_Flower
            foreach (var kv in provider.Files.Keys)
            {
                if (!kv.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
                if (kv.Contains("FlowerField", StringComparison.OrdinalIgnoreCase) ||
                    kv.Contains("FieldGuide", StringComparison.OrdinalIgnoreCase) ||
                    kv.Contains("FieldRows", StringComparison.OrdinalIgnoreCase))
                    LogLine("  FF_KEY: " + kv);
            }
            // Also dump exact C2V / Constants of MF_Vega_BiomeC_CropPattern
            try
            {
                var bg = await provider.LoadPackageAsync("FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/MF_Vega_BiomeC_CropPattern");
                LogLine("=== EXACT CONSTANTS IN MF_Vega_BiomeC_CropPattern ===");
                foreach (var ex in bg.GetExports())
                {
                    if (ex.ExportType.Contains("Constant") || ex.ExportType.Contains("Subtract") || ex.ExportType.Contains("Divide"))
                    {
                        var vals = string.Join(", ", ex.Properties.Where(p => !p.Name.Text.StartsWith("MaterialExpression")).Select(p => $"{p.Name}={p.Tag}"));
                        LogLine($"  {ex.ExportType} '{ex.Name}': {vals}");
                    }
                }
            }
            catch (Exception ex) { LogLine("  BG_ERR: " + ex.Message); }
            foreach (var mfPath in new[] {
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/MF_Vega_FarmLandPaint",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/MF_Vega_CropPattern",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/MF_Vega_BiomeC_CropPattern",
                "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/Materials/Layers/MF_Vega_CropSurfaceDetail_Native",
            })
            {
                try
                {
                    var mfPkg = await provider.LoadPackageAsync(mfPath);
                    LogLine($"=== MATERIAL FUNCTION '{Path.GetFileName(mfPath)}' exports={mfPkg.GetExports().Count()} ===");
                    foreach (var ex in mfPkg.GetExports())
                    {
                        if (ex.Properties.Count == 0) continue;
                        var interesting = ex.Properties.Where(p =>
                            p.Name.Text.Contains("Parameter", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Const", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Default", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Value", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Scale", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Texture", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Color", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Vector", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Bounds", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Code", StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Text.Contains("Desc", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (interesting.Count == 0) continue;
                        LogLine($"  MF_EX {ex.ExportType} '{ex.Name}'");
                        foreach (var p in interesting) LogLine($"    {p.Name} = {p.Tag}");
                    }
                }
                catch (Exception ex) { LogLine($"  MF_ERR {mfPath}: {ex.Message}"); }
            }

            foreach (var texKey in terrainHits.Where(x => x.Contains("T_Vega_BiomeMask", StringComparison.OrdinalIgnoreCase) || x.Contains("T_Vega_Wheat", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var pkg = await provider.LoadPackageAsync(texKey[..^7]);
                    var t = pkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>().FirstOrDefault();
                    if (t?.Decode(1024) is { } bmp)
                    {
                        using var sk = bmp.ToSkBitmap();
                        var outName = t.Name + ".png";
                        using var fs = File.Create(Path.Combine(scopeDir, outName));
                        sk.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
                        LogLine($"SAVED_TEX {outName} {sk.Width}x{sk.Height} fmt={t.Format} srgb={t.SRGB}");
                    }
                }
                catch (Exception ex) { LogLine($"  TEX_ERR {texKey}: {ex.Message}"); }
            }

            // 5. FULL-RES (mipLevel=0!) farm weightmaps: [-1250..-480m, -150..400m] at 1 px per meter (770x550)!
            const float fx0 = -125000f, fx1 = -48000f, fy0 = -15000f, fy1 = 40000f;
            const int fw = 770, fh = 550;
            var pixA = new byte[fw * fh * 4]; // R=Asphalt, G=Gravel, B=Mud
            var pixB = new byte[fw * fh * 4]; // R=BiomeA, G=BiomeB, B=BiomeC
            var pixC = new byte[fw * fh * 4]; // R=BiomeD, G=Sand, B=Grass
            for (var i = 3; i < pixA.Length; i += 4) { pixA[i] = 255; pixB[i] = 255; pixC[i] = 255; }

            foreach (var proxy in proxies)
            {
                var xf = proxy.GetAbsoluteTransformFromRootComponent();
                var d = FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PrepareLandscapeData(proxy, mipLevel: 0);
                if (d is not { } data) continue;
                var stride = data.VertexStride;
                var verts = data.Vertices;
                var vc = data.BaseSurfaceVertexCount > 0 ? data.BaseSurfaceVertexCount : verts.Length / stride;
                for (var vi = 0; vi < vc; vi++)
                {
                    var o = vi * stride;
                    var localUe = new global::CUE4Parse.UE4.Objects.Core.Math.FVector(verts[o] * 100f, verts[o + 2] * 100f, verts[o + 1] * 100f);
                    var wUe = xf.Rotation.RotateVector(new global::CUE4Parse.UE4.Objects.Core.Math.FVector(localUe.X * xf.Scale3D.X, localUe.Y * xf.Scale3D.Y, localUe.Z * xf.Scale3D.Z)) + xf.Translation;
                    if (wUe.X < fx0 || wUe.X > fx1 || wUe.Y < fy0 || wUe.Y > fy1) continue;
                    var px = (int)((wUe.X - fx0) / (fx1 - fx0) * (fw - 1));
                    var py = (int)((wUe.Y - fy0) / (fy1 - fy0) * (fh - 1));
                    if ((uint)px >= fw || (uint)py >= fh) continue;
                    var idx = (py * fw + px) * 4;
                    static byte B(float v) => (byte)Math.Clamp(v * 255f, 0f, 255f);
                    // Vertex layout: 12=Grass, 13=Gravel, 14=Sand, 15=Mud, 16=BiomeA, 17=BiomeC, 18=Snow, 19=BiomeB, 20=Asphalt, 21=Slurp, 22=Farmland, 23=BlueBell
                    byte rA = B(verts[o + 20]), gA = B(verts[o + 13]), bA = B(verts[o + 15]);
                    byte rB = B(verts[o + 22]), gB = B(verts[o + 17]), bB = B(verts[o + 16]);
                    byte rC = B(verts[o + 19]), gC = B(verts[o + 14]), bC = B(verts[o + 12]);
                    if (rA > pixA[idx]) pixA[idx] = rA; if (gA > pixA[idx + 1]) pixA[idx + 1] = gA; if (bA > pixA[idx + 2]) pixA[idx + 2] = bA;
                    if (rB > pixB[idx]) pixB[idx] = rB; if (gB > pixB[idx + 1]) pixB[idx + 1] = gB; if (bB > pixB[idx + 2]) pixB[idx + 2] = bB;
                    if (rC > pixC[idx]) pixC[idx] = rC; if (gC > pixC[idx + 1]) pixC[idx + 1] = gC; if (bC > pixC[idx + 2]) pixC[idx + 2] = bC;
                }
            }
            void SaveRgba(string name, byte[] buf)
            {
                var info = new SkiaSharp.SKImageInfo(fw, fh, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
                using var bmp = new SkiaSharp.SKBitmap(info);
                System.Runtime.InteropServices.Marshal.Copy(buf, 0, bmp.GetPixels(), buf.Length);
                using var fs = File.Create(Path.Combine(scopeDir, name));
                bmp.Encode(fs, SkiaSharp.SKEncodedImageFormat.Png, 100);
                LogLine($"SAVED {name} {fw}x{fh}");
            }
            SaveRgba("farm_mip0_asph_grv_mud.png", pixA);
            SaveRgba("farm_mip0_farmland_bc_ba.png", pixB);
            SaveRgba("farm_mip0_bb_sand_grass.png", pixC);

            AtomicWriteText(Path.Combine(scopeDir, "farm_pak_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FARM_PAK] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "farm_pak_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task RunDetailAuditAsync(string? mapFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "detail_audit");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void LogLine(string line) { sb.AppendLine(line); Log.Information("[DETAIL_AUDIT] {Line}", line); }

        try
        {
            var curProf = AppSettings.Installation.CurrentProfile;
            var latestProf = AppSettings.Installation.Profiles.FirstOrDefault(p =>
                p.FortniteVersion == EFortniteVersion.LatestInstalled
                || (p.ArchiveDirectory?.Contains(@"\Fortnite\FortniteGame\Content\Paks", StringComparison.OrdinalIgnoreCase) == true
                    && !(p.ArchiveDirectory?.Contains("43.20", StringComparison.OrdinalIgnoreCase) == true)));
            if (latestProf is not null && !ReferenceEquals(curProf, latestProf))
            {
                foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, latestProf);
                await UEParse.Initialize();
            }

            await MapVM.Initialize();
            await Task.Delay(250);
            for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                await Task.Delay(250);

            var provider = UEParse.Provider!;

            // 1. ALL ULandscapeGrassType (LGT_*) assets for Vega (plus key Hera/Hermes/BRCore reference assets)
            var vegaLgts = new List<string>();
            var otherLgts = new List<string>();
            var groundScatterMeshes = new List<string>();
            var terrainTexKeys = new List<string>();
            foreach (var k in provider.Files.Keys)
            {
                if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
                var fn = Path.GetFileNameWithoutExtension(k);
                if (k.Contains("/LGT_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("LGT_", StringComparison.OrdinalIgnoreCase))
                {
                    if (k.Contains("Vega", StringComparison.OrdinalIgnoreCase)) vegaLgts.Add(k);
                    else if (k.Contains("Hera", StringComparison.OrdinalIgnoreCase) || k.Contains("Hermes", StringComparison.OrdinalIgnoreCase) || k.Contains("Delilah", StringComparison.OrdinalIgnoreCase))
                        otherLgts.Add(k);
                }
                if ((k.Contains("Vega", StringComparison.OrdinalIgnoreCase) || k.Contains("BRCoreMaterials", StringComparison.OrdinalIgnoreCase))
                    && (fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase))
                    && (fn.Contains("Pebble", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Scree", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Fallen", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Needle", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Shell", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Clover", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Wildflower", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Wheat", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Twig", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("SandGrass", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("BeachGrass", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Seaweed", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Flower", StringComparison.OrdinalIgnoreCase)))
                {
                    if (k.Contains("Foliage", StringComparison.OrdinalIgnoreCase) || k.Contains("LandscapeGrassTypes", StringComparison.OrdinalIgnoreCase) || k.Contains("Terrain", StringComparison.OrdinalIgnoreCase))
                        groundScatterMeshes.Add(k);
                }
                if ((k.Contains("Vega/Terrain/Textures/", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("BRCoreMaterials/Content/Shared/Vega/Terrain/", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("MossyGround", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("T_Hera_Scree_A_", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("T_Hera_Sand_A_", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("T_Hera_Grasslands_Cliffs_A_", StringComparison.OrdinalIgnoreCase)
                     || k.Contains("T_Hera_Desert_Cliffs_A_", StringComparison.OrdinalIgnoreCase))
                    && (fn.EndsWith("_D", StringComparison.OrdinalIgnoreCase) || fn.EndsWith("_N", StringComparison.OrdinalIgnoreCase) || fn.EndsWith("_S", StringComparison.OrdinalIgnoreCase) || fn.Contains("CropDetail", StringComparison.OrdinalIgnoreCase)))
                {
                    terrainTexKeys.Add(k);
                }
            }

            vegaLgts.Sort(StringComparer.OrdinalIgnoreCase);
            otherLgts.Sort(StringComparer.OrdinalIgnoreCase);
            groundScatterMeshes.Sort(StringComparer.OrdinalIgnoreCase);
            terrainTexKeys.Sort(StringComparer.OrdinalIgnoreCase);

            LogLine($"=== VEGA LGT_* ({vegaLgts.Count}) ===");
            foreach (var lgtKey in vegaLgts)
            {
                try
                {
                    var lgtObj = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.UObject>(lgtKey[..^7]);
                    if (lgtObj is null) { LogLine($"  [NULL] {lgtKey}"); continue; }
                    LogLine($"  LGT '{lgtObj.Name}' ({lgtKey})");
                    if (lgtObj.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] varieties, "GrassVarieties") && varieties is { Length: > 0 })
                    {
                        for (var vi = 0; vi < varieties.Length; vi++)
                        {
                            var v = varieties[vi];
                            var sm = v.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("GrassMesh")?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                            var dens = v.GetOrDefault<global::CUE4Parse.UE4.Objects.Engine.FPerPlatformFloat?>("GrassDensity");
                            var startCull = v.GetOrDefault<global::CUE4Parse.UE4.Objects.Engine.FPerPlatformInt?>("StartCullDistance");
                            var endCull = v.GetOrDefault<global::CUE4Parse.UE4.Objects.Engine.FPerPlatformInt?>("EndCullDistance");
                            var smInfo = "null";
                            if (sm is not null)
                            {
                                var tris = sm.RenderData?.LODs is { Length: > 0 } ls && ls[0]?.IndexBuffer?.Buffer is { } ib ? ib.Length / 3 : -1;
                                var lodCnt = sm.RenderData?.LODs?.Length ?? 0;
                                var matNames = new List<string>();
                                if (sm.Materials is { Length: > 0 })
                                {
                                    foreach (var mp in sm.Materials.Take(2))
                                    {
                                        if (mp?.Load<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>() is { } mic)
                                        {
                                            var texList = string.Join(",", mic.TextureParameterValues.Take(4).Select(tp =>
                                            {
                                                var tx = tp.ParameterValue?.Load<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>();
                                                return tx is not null ? $"{tp.Name}={tx.Name}({tx.PlatformData?.SizeX}x{tx.PlatformData?.SizeY},{tx.Format},srgb={tx.SRGB})" : $"{tp.Name}=null";
                                            }));
                                            var vecList = string.Join(",", mic.VectorParameterValues.Take(4).Select(vp => $"{vp.Name}=({vp.ParameterValue?.R:0.00},{vp.ParameterValue?.G:0.00},{vp.ParameterValue?.B:0.00})"));
                                            matNames.Add($"{mic.Name}[{texList}|{vecList}]");
                                        }
                                        else if (mp?.ResolvedObject is { } ro)
                                        {
                                            matNames.Add(ro.Name.Text);
                                        }
                                    }
                                }
                                var bMin = sm.RenderData?.Bounds.Origin - sm.RenderData?.Bounds.BoxExtent;
                                var bMax = sm.RenderData?.Bounds.Origin + sm.RenderData?.Bounds.BoxExtent;
                                var hCm = bMax.HasValue && bMin.HasValue ? bMax.Value.Z - bMin.Value.Z : 0f;
                                var rCm = sm.RenderData?.Bounds.SphereRadius ?? 0f;
                                smInfo = $"{sm.Name} tris={tris} lods={lodCnt} h={hCm:0.0}cm r={rCm:0.0}cm mats=[{string.Join("; ", matNames)}]";
                            }
                            LogLine($"    [{vi}] dens={dens?.Default:0.00} cull={startCull?.Default}/{endCull?.Default} mesh={smInfo}");
                        }
                    }
                    else
                    {
                        LogLine("    (no GrassVarieties)");
                    }
                }
                catch (Exception ex) { LogLine($"  LGT_ERR {lgtKey}: {ex.Message}"); }
            }

            LogLine($"=== OTHER MAP LGT_* ({otherLgts.Count}, sample 25) ===");
            foreach (var k in otherLgts.Take(25)) LogLine("  " + k);

            LogLine($"=== VEGA/BRCORE FOLIAGE/SCATTER MESHES ({groundScatterMeshes.Count}, sample 60) ===");
            foreach (var k in groundScatterMeshes.Take(60)) LogLine("  " + k);

            LogLine($"=== TERRAIN TEXTURES ({terrainTexKeys.Count}) ===");
            foreach (var tk in terrainTexKeys.Take(60))
            {
                try
                {
                    var tx = await provider.SafeLoadPackageObjectAsync<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(tk[..^7]);
                    if (tx is null) continue;
                    LogLine($"  TEX {tx.Name}: {tx.PlatformData?.SizeX}x{tx.PlatformData?.SizeY} mips={tx.PlatformData?.Mips?.Length} fmt={tx.Format} srgb={tx.SRGB} path={tk}");
                }
                catch (Exception ex) { LogLine($"  TEX_ERR {tk}: {ex.Message}"); }
            }

            // 2. Landscape proxy/component layout & weightmap textures for Vega_Terrain
            var mapName = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter;
            var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains(mapName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map '{mapName}' not found");
            var worldPkg = await provider.LoadPackageAsync(targetMap.MapInfo.MapPath);
            var proxies = worldPkg.GetExports().OfType<global::CUE4Parse.UE4.Assets.Exports.Actor.ALandscapeProxy>()
                .Where(lp => lp.LandscapeComponents is { Length: > 0 }).ToList();
            LogLine($"=== LANDSCAPE LAYOUT: {targetMap.MapInfo.Name} Proxies={proxies.Count} ===");
            int totalComps = 0;
            var seenWmSizes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var maxAllocCount = 0;
            float minWx = float.MaxValue, maxWx = float.MinValue, minWy = float.MaxValue, maxWy = float.MinValue;
            foreach (var p in proxies)
            {
                var xf = p.GetAbsoluteTransformFromRootComponent();
                var comps = p.LandscapeComponents ?? [];
                totalComps += comps.Length;
                var sq = p.GetOrDefault<int>("ComponentSizeQuads");
                foreach (var cp in comps)
                {
                    var comp = cp.Load<global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent>();
                    if (comp is null) continue;
                    var allocs = comp.GetWeightmapLayerAllocations();
                    if (allocs is not null && allocs.Length > maxAllocCount) maxAllocCount = allocs.Length;
                    var wts = comp.GetWeightmapTextures();
                    if (wts is not null)
                    {
                        foreach (var wt in wts)
                        {
                            var sig = wt is not null ? $"{wt.PlatformData?.SizeX}x{wt.PlatformData?.SizeY}({wt.Format},mips={wt.PlatformData?.Mips?.Length})" : "null";
                            seenWmSizes[sig] = seenWmSizes.TryGetValue(sig, out var cnt) ? cnt + 1 : 1;
                        }
                    }
                    var rl = comp.GetRelativeLocation();
                    var wx = xf.Translation.X + rl.X * xf.Scale3D.X;
                    var wy = xf.Translation.Y + rl.Y * xf.Scale3D.Y;
                    if (wx < minWx) minWx = wx; if (wx > maxWx) maxWx = wx;
                    if (wy < minWy) minWy = wy; if (wy > maxWy) maxWy = wy;
                }
                if (p == proxies[0])
                {
                    var c0 = comps[0].Load<global::CUE4Parse.UE4.Assets.Exports.Component.Landscape.ULandscapeComponent>();
                    LogLine($"  SAMPLE_PROXY '{p.Name}' comps={comps.Length} ComponentSizeQuads={sq} scale=({xf.Scale3D.X:0.0},{xf.Scale3D.Y:0.0},{xf.Scale3D.Z:0.0}) c0_SectionBase=({c0?.SectionBaseX},{c0?.SectionBaseY}) c0_wmCount={c0?.GetWeightmapTextures()?.Length}");
                }
            }
            LogLine($"  TOTAL_COMPS={totalComps} MAX_ALLOCS_PER_COMP={maxAllocCount} ProxyOriginRangeX=[{minWx * 0.01f:0.0}..{maxWx * 0.01f:0.0}m] Y=[{minWy * 0.01f:0.0}..{maxWy * 0.01f:0.0}m]");
            LogLine($"  WEIGHTMAP_TEX_SIZES: {string.Join(", ", seenWmSizes.Select(kv => $"{kv.Key}={kv.Value}"))}");

            // 3. Atmosphere extraction baseline
            var atm = await MapAtmosphereExtractor.ExtractAsync(targetMap.MapInfo);
            LogLine($"=== ATMOSPHERE '{targetMap.MapInfo.Name}' ===");
            LogLine($"  HasExtracted={atm.HasExtractedData} FogDensity={atm.FogDensity:0.000000} Falloff={atm.FogHeightFalloff:0.000000} HeightM={atm.FogHeightMeters:0.0} StartM={atm.FogStartDistanceMeters:0.0} MaxOpacity={atm.FogMaxOpacity:0.00} MistStrength={atm.FogHeightMistStrength:0.00} CloudCov={atm.CloudCoverage:0.00} LFVs={atm.LocalFogVolumes.Count}");

            AtomicWriteText(Path.Combine(scopeDir, "detail_audit.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DETAIL_AUDIT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "detail_audit_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

}
