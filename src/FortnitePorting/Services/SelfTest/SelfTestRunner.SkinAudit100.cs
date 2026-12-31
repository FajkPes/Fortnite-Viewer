using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Windows;
using OpenTK.Mathematics;
using Serilog;
using SkiaSharp;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task RunSkinAudit100Async(string? countFilter, string outDir)
    {
        var auditDir = Path.Combine(outDir, "skin_audit_100");
        Directory.CreateDirectory(auditDir);

        var targetCount = 100;
        if (int.TryParse(countFilter, out var parsed) && parsed >= 1 && parsed <= 250)
            targetCount = parsed;

        var startOffset = 0;
        var offsetArg = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--offset=", StringComparison.OrdinalIgnoreCase));
        if (offsetArg is not null && int.TryParse(offsetArg["--offset=".Length..].Trim(), out var parsedOffset) && parsedOffset >= 0)
            startOffset = parsedOffset;

        var sb = new StringBuilder();
        void SLog(string line)
        {
            sb.AppendLine(line);
            Log.Information("[SKIN_AUDIT_100] {Line}", line);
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

            SLog($"Discovered {allCharPaths.Count} character cosmetic assets (seed=20261229, offset={startOffset}, target={targetCount})");

            // Deterministic shuffle across all eras (CID_ + Character_) so the sample covers classic & modern master materials
            var rng = new Random(20261229);
            var shuffled = allCharPaths.OrderBy(_ => rng.Next()).ToList();

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            var vm = viewer.WindowModel;
            var viewerMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);

            var results = new List<(int Index, string Name, bool Ok, List<string> Issues, string ThumbPath, double LoadMs, long Tris)>();
            var issueCountsByMaster = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            var issueExamplesByMaster = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var globalIssueCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            void RecordMasterIssue(string masterName, string issueKey, string detail)
            {
                var key = string.IsNullOrWhiteSpace(masterName) ? "<empty>" : masterName;
                if (!issueCountsByMaster.TryGetValue(key, out var map))
                {
                    map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    issueCountsByMaster[key] = map;
                }
                map[issueKey] = map.TryGetValue(issueKey, out var c) ? c + 1 : 1;
                globalIssueCounts[issueKey] = globalIssueCounts.TryGetValue(issueKey, out var gc) ? gc + 1 : 1;

                if (!issueExamplesByMaster.TryGetValue(key, out var exList))
                {
                    exList = [];
                    issueExamplesByMaster[key] = exList;
                }
                if (exList.Count < 4)
                    exList.Add(detail);
            }

            static (double HeadLuma, double BodyMeanLuma, double WhitePct) MeasurePortraitStats(byte[] rgba, int w, int h)
            {
                if (w <= 0 || h <= 0 || rgba.Length < w * h * 4) return (0, 0, 0);
                // Framebuffer RGBA is bottom-up: y=0 is bottom, y=h-1 is top
                var x0 = (int)(w * 0.34);
                var x1 = (int)(w * 0.66);
                var bodyY0 = (int)(h * 0.12);
                var bodyY1 = (int)(h * 0.88);
                var headY0 = (int)(h * 0.64);
                var headY1 = (int)(h * 0.86);

                double bodySum = 0;
                long bodyCnt = 0;
                long whiteCnt = 0;
                double headSum = 0;
                long headCnt = 0;

                for (var y = bodyY0; y < bodyY1; y += 2)
                {
                    var row = y * w * 4;
                    for (var x = x0; x < x1; x += 2)
                    {
                        var idx = row + x * 4;
                        var rCh = rgba[idx];
                        var gCh = rgba[idx + 1];
                        var bCh = rgba[idx + 2];
                        var maxCh = Math.Max(rCh, Math.Max(gCh, bCh));
                        // Skip dark studio grid background pixels so HeadDark/BodyLuma measure the actual character silhouette!
                        if (maxCh <= 44) continue;
                        var l = (0.299 * rCh + 0.587 * gCh + 0.114 * bCh) / 255.0;
                        bodySum += l;
                        bodyCnt++;
                        if (l > 0.96) whiteCnt++;
                        if (y >= headY0 && y < headY1)
                        {
                            headSum += l;
                            headCnt++;
                        }
                    }
                }

                return (
                    headCnt > 0 ? headSum / headCnt : 0,
                    bodyCnt > 0 ? bodySum / bodyCnt : 0,
                    bodyCnt > 0 ? (whiteCnt * 100.0 / bodyCnt) : 0);
            }

            var totalSw = Stopwatch.StartNew();
            var skippedForOffset = 0;
            var tested = 0;
            var totalSlots = 0;
            var cleanSkins = 0;

            foreach (var assetPath in shuffled)
            {
                if (tested >= targetCount) break;
                var fname = Path.GetFileNameWithoutExtension(assetPath);
                var pkgPath = assetPath[..^".uasset".Length];

                UObject? cidObj;
                MeshExport? meshExp;
                try
                {
                    cidObj = await provider.SafeLoadPackageObjectAsync(pkgPath);
                    if (cidObj is null) continue;
                    var parts = cidObj.GetOrDefault("BaseCharacterParts", Array.Empty<UObject>());
                    if (parts.Length == 0 && cidObj.TryGetValue(out UObject heroDef, "HeroDefinition")
                        && heroDef.TryGetValue(out UObject[] specs, "Specializations") && specs.Length > 0)
                    {
                        parts = specs[0].GetOrDefault("CharacterParts", Array.Empty<UObject>());
                    }
                    if (parts.Length < 1) continue;

                    var session = new ExportSession(viewerMeta);
                    var baseExp = session.CreateExport(fname, cidObj, EExportType.Outfit, [], null);
                    meshExp = baseExp as MeshExport;
                    if (meshExp is null || meshExp.Meshes.Count == 0) continue;
                }
                catch (Exception ex)
                {
                    SLog($"[SKIP_ERR] {fname}: {ex.GetType().Name}: {ex.Message}");
                    continue;
                }

                if (skippedForOffset < startOffset)
                {
                    skippedForOffset++;
                    continue;
                }

                tested++;

                // Periodically flush TextureCache/MaterialCache/GC via the viewer's real cleanup path so 100 skins stay within RAM limits
                if (tested > 1 && (tested - 1) % 10 == 0)
                {
                    await vm.UnloadSceneAndFreeRamAsync();
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                }

                TextureCache.ResetStats();
                var sw = Stopwatch.StartNew();
                await TaskService.RunDispatcherAsync(() => vm.LoadExports([meshExp]));
                await Task.Delay(120);
                for (var w = 0; w < 180 && vm.IsLoading; w++)
                    await Task.Delay(60);
                await Task.Delay(260);

                // Frame crisp 3/4 portrait camera
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } cam)
                    {
                        var (center, rad) = vm.Scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()?.GetWorldBounds() ?? (new Vector3(0, 0.9f, 0), 1.0f);
                        var dist = MathF.Max(rad * 2.15f, 1.95f);
                        var yawRad = MathHelper.DegreesToRadians(20f);
                        var camPos = new Vector3(
                            center.X + MathF.Sin(yawRad) * dist,
                            center.Y + rad * 0.14f,
                            center.Z + MathF.Cos(yawRad) * dist);
                        var dir = Vector3.Normalize(center - camPos);
                        var yawDeg = MathHelper.RadiansToDegrees(MathF.Atan2(dir.Z, dir.X));
                        var pitchDeg = MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)));
                        ApplyCameraPose(cam, camPos.X, camPos.Y, camPos.Z, yawDeg, pitchDeg);
                    }
                });
                await Task.Delay(180);
                sw.Stop();

                var (rgba, wPx, hPx) = await vm.Context!.CaptureFramebufferAsync();
                var (headLuma, bodyLuma, whitePct) = MeasurePortraitStats(rgba, wPx, hPx);

                var thumbPath = Path.Combine(auditDir, $"_t_{tested:000}.jpg");
                using (var fullBmp = DecodeRgbaBitmap(rgba, wPx, hPx))
                {
                    const int tw = 384;
                    const int th = 384;
                    using var thumbBmp = new SKBitmap(tw, th);
                    using var canvas = new SKCanvas(thumbBmp);
                    canvas.Clear(new SKColor(18, 20, 26));
                    var side = Math.Min(fullBmp.Width, fullBmp.Height);
                    var sx = (fullBmp.Width - side) / 2;
                    var sy = (fullBmp.Height - side) / 2;
                    canvas.DrawBitmap(fullBmp, new SKRect(sx, sy, sx + side, sy + side), new SKRect(0, 0, tw, th));
                    using var img = SKImage.FromBitmap(thumbBmp);
                    using var data = img.Encode(SKEncodedImageFormat.Jpeg, 82);
                    await File.WriteAllBytesAsync(thumbPath, data.ToArray());
                }

                var issues = new List<string>();
                if (TextureCache.FailedTextureLoads > 0)
                {
                    issues.Add($"FailedTex={TextureCache.FailedTextureLoads}");
                    RecordMasterIssue("<TextureCache>", "FailedTex", $"{fname} ({TextureCache.FailedTextureLoads})");
                }
                if (vm.TriangleCount <= 0)
                {
                    issues.Add("ZeroTris");
                    RecordMasterIssue("<Geometry>", "ZeroTris", fname);
                }
                if (bodyLuma < 0.08)
                {
                    issues.Add($"DarkFrame={bodyLuma:0.00}");
                    RecordMasterIssue("<Frame>", "DarkFrame", $"{fname} luma={bodyLuma:0.00}");
                }
                if (headLuma < 0.14)
                {
                    issues.Add($"HeadDark={headLuma:0.00}");
                    RecordMasterIssue("<Frame>", "HeadDark", $"{fname} head={headLuma:0.00}");
                }
                if (whitePct > 65.0)
                {
                    issues.Add($"BlownWhite={whitePct:0.0}%");
                    RecordMasterIssue("<Frame>", "BlownWhite", $"{fname} w={whitePct:0.0}%");
                }

                var slotCount = 0;
                var proxyHiddenCount = 0;
                foreach (var act in CollectAllSceneActors(vm.PreviewRoot))
                {
                    foreach (var mc in act.Components.OfType<MeshComponent>())
                    {
                        if (mc.Renderer is not SkeletalMeshRenderer skRenderer) continue;
                        for (var mi = 0; mi < skRenderer.Materials.Length; mi++)
                        {
                            var m = skRenderer.Materials[mi];
                            slotCount++;
                            totalSlots++;

                            var hasDiff = m.Diffuse[0] is not null && !ReferenceEquals(m.Diffuse[0], RenderMaterial.DefaultDiffuse.Value);
                            var hasSpec = m.SpecularMasks[0] is not null && !ReferenceEquals(m.SpecularMasks[0], RenderMaterial.DefaultSpecular.Value);
                            var master = string.IsNullOrEmpty(m.BaseMaterialName) ? m.SourceName : m.BaseMaterialName;
                            var slotTag = $"{fname}:{m.SourceName} (base={master})";

                            if (m.IsShadowProxy)
                            {
                                proxyHiddenCount++;
                                if (!m.SourceName.Contains("ShadowProxy", StringComparison.OrdinalIgnoreCase)
                                    && !m.SourceName.Contains("Outline", StringComparison.OrdinalIgnoreCase)
                                    && !m.SourceName.Contains("VertexCrunch", StringComparison.OrdinalIgnoreCase)
                                    && !m.SourceName.Equals("Transparent", StringComparison.OrdinalIgnoreCase)
                                    && !m.SourceName.Contains("Eyeshell", StringComparison.OrdinalIgnoreCase))
                                {
                                    issues.Add($"Proxy:{m.SourceName}");
                                    RecordMasterIssue(master, "ShadowProxyLeak", slotTag);
                                }
                                continue;
                            }

                            if (!hasDiff && !m.IsUnlit && !m.IsTranslucent
                                && !string.IsNullOrEmpty(m.SourceName)
                                && !m.SourceName.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Eye", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Innards", StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add($"DefaultDiff:{m.SourceName}");
                                RecordMasterIssue(master, "DefaultDiffuse", slotTag);
                            }

                            if (!hasSpec && m.SpecularMaskLayout != 0)
                            {
                                issues.Add($"DefSpecLayout{m.SpecularMaskLayout}:{m.SourceName}");
                                RecordMasterIssue(master, "DefaultSpecNonZeroLayout", $"{slotTag} L={m.SpecularMaskLayout}");
                            }

                            if (m.ShadingModelId != 4 && !m.IsTranslucent && !m.SourceName.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Visor", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Eye", StringComparison.OrdinalIgnoreCase))
                            {
                                if ((m.HasRealSpecularMap && m.RoughnessMax < 0.14f && m.ScalarMetallic < 0.5f)
                                    || (!m.HasRealSpecularMap && m.ScalarRoughness >= 0f && m.ScalarRoughness < 0.14f && m.ScalarMetallic < 0.5f))
                                {
                                    issues.Add($"Mirror:{m.SourceName}");
                                    RecordMasterIssue(master, "MirrorRough", $"{slotTag} rMax={m.RoughnessMax:0.00} sR={m.ScalarRoughness:0.00}");
                                }
                            }

                            if (m.ShadingModelId is 1 or 2 or 3 && m.ScalarMetallic > 0.75f && !m.HasRealSpecularMap)
                            {
                                issues.Add($"MetalSM{m.ShadingModelId}:{m.SourceName}");
                                RecordMasterIssue(master, "MetalOnSkinHairCloth", $"{slotTag} sm={m.ShadingModelId} met={m.ScalarMetallic:0.00}");
                            }

                            if (m.IsUnlit
                                && (m.SourceName.Contains("Body", StringComparison.OrdinalIgnoreCase)
                                    || m.SourceName.Contains("Head", StringComparison.OrdinalIgnoreCase)
                                    || m.SourceName.Contains("Hair", StringComparison.OrdinalIgnoreCase))
                                && !master.Contains("Toon", StringComparison.OrdinalIgnoreCase)
                                && !master.Contains("Cel", StringComparison.OrdinalIgnoreCase)
                                && !master.Contains("Anime", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Glow", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)
                                && !m.SourceName.Contains("Innards", StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add($"Unlit:{m.SourceName}");
                                RecordMasterIssue(master, "UnlitLeak", slotTag);
                            }

                            if (m.ShadingModelId == 3 && m.ClearCoatWeight > 0.2f)
                            {
                                issues.Add($"CoatCloth:{m.SourceName}");
                                RecordMasterIssue(master, "ClearCoatOnCloth", $"{slotTag} cc={m.ClearCoatWeight:0.00}");
                            }
                        }
                    }
                }

                if (slotCount > 0 && proxyHiddenCount * 2 > slotCount)
                {
                    issues.Add($"Over50%Proxy({proxyHiddenCount}/{slotCount})");
                    RecordMasterIssue("<Outfit>", "Over50PctProxy", $"{fname} ({proxyHiddenCount}/{slotCount})");
                }

                var isOk = issues.Count == 0;
                if (isOk) cleanSkins++;
                results.Add((startOffset + tested, fname, isOk, issues, thumbPath, sw.Elapsed.TotalMilliseconds, vm.TriangleCount));
                SLog($"[{(isOk ? "OK" : "FLAG")}] {startOffset + tested:000} ({tested:00}/{targetCount}) {fname} | Tris={vm.TriangleCount:N0} | Slots={slotCount} | Load={sw.ElapsedMilliseconds}ms | Head={headLuma:0.00} | Body={bodyLuma:0.00} | Issues={issues.Count}{(issues.Count > 0 ? " [" + string.Join(", ", issues.Take(4)) + "]" : "")}");
            }

            // Build 5x5 contact sheets (25 skins per sheet -> skins_100_p1.jpg .. skins_100_p4.jpg)
            const int cols = 5;
            const int rows = 5;
            const int perSheet = cols * rows;
            const int cellW = 384;
            const int cellH = 384;
            var sheetCount = (results.Count + perSheet - 1) / perSheet;

            using var whitePaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var okPaint = new SKPaint { Color = new SKColor(60, 220, 110), IsAntialias = true };
            using var flagPaint = new SKPaint { Color = new SKColor(255, 85, 85), IsAntialias = true };
            using var bgBar = new SKPaint { Color = new SKColor(0, 0, 0, 195) };
            using var borderOk = new SKPaint { Color = new SKColor(40, 160, 80, 120), Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
            using var borderFlag = new SKPaint { Color = new SKColor(255, 70, 70, 230), Style = SKPaintStyle.Stroke, StrokeWidth = 4 };
            using var titleFont = new SKFont(SKTypeface.Default, 13);
            using var subFont = new SKFont(SKTypeface.Default, 11);

            for (var s = 0; s < sheetCount; s++)
            {
                var slice = results.Skip(s * perSheet).Take(perSheet).ToList();
                using var sheet = new SKBitmap(cols * cellW, rows * cellH);
                using var canvas = new SKCanvas(sheet);
                canvas.Clear(new SKColor(14, 16, 20));

                for (var i = 0; i < slice.Count; i++)
                {
                    var r = slice[i];
                    var cx = (i % cols) * cellW;
                    var cy = (i / cols) * cellH;
                    using var thumb = SKBitmap.Decode(r.ThumbPath);
                    if (thumb is not null)
                        canvas.DrawBitmap(thumb, new SKRect(cx, cy, cx + cellW, cy + cellH));

                    canvas.DrawRect(cx, cy + cellH - 36, cellW, 36, bgBar);
                    var shortName = r.Name.Length > 34 ? r.Name[..34] : r.Name;
                    canvas.DrawText($"#{r.Index:000} {shortName}", cx + 6, cy + cellH - 20, titleFont, r.Ok ? okPaint : flagPaint);
                    var sub = r.Ok ? $"OK  {r.Tris:N0}t  {r.LoadMs:0}ms" : string.Join(", ", r.Issues.Take(2));
                    if (sub.Length > 48) sub = sub[..48];
                    canvas.DrawText(sub, cx + 6, cy + cellH - 6, subFont, whitePaint);
                    canvas.DrawRect(cx + 1, cy + 1, cellW - 2, cellH - 2, r.Ok ? borderOk : borderFlag);
                }

                var sheetPath = Path.Combine(auditDir, $"skins_100_p{s + 1}.jpg");
                using var img = SKImage.FromBitmap(sheet);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 88);
                await File.WriteAllBytesAsync(sheetPath, data.ToArray());
                SLog($"Saved contact sheet: {sheetPath} ({slice.Count} skins)");
            }

            // Clean up temp thumbnails so disk stays clean
            foreach (var r in results)
            {
                try { if (File.Exists(r.ThumbPath)) File.Delete(r.ThumbPath); } catch { }
            }

            totalSw.Stop();
            var ramMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
            SLog("");
            SLog("=== SUMMARY ===");
            SLog($"Tested={results.Count} | Clean={cleanSkins} | Flagged={results.Count - cleanSkins} | TotalSlots={totalSlots} | Elapsed={totalSw.Elapsed.TotalSeconds:0.0}s | FinalRAM={ramMb} MB");
            SLog("Global Issue Counts:");
            foreach (var kv in globalIssueCounts.OrderByDescending(k => k.Value))
                SLog($"  {kv.Key}: {kv.Value}");

            SLog("Top Flagged Master Materials:");
            foreach (var kv in issueCountsByMaster.OrderByDescending(m => m.Value.Values.Sum()).Take(30))
            {
                var breakdown = string.Join(", ", kv.Value.OrderByDescending(x => x.Value).Select(x => $"{x.Key}={x.Value}"));
                SLog($"  [{kv.Value.Values.Sum():000}] {kv.Key} -> {breakdown}");
                if (issueExamplesByMaster.TryGetValue(kv.Key, out var exs))
                {
                    foreach (var ex in exs)
                        SLog($"        e.g. {ex}");
                }
            }

            var reportPath = Path.Combine(auditDir, "skins_100_report.txt");
            await File.WriteAllTextAsync(reportPath, sb.ToString());
            SLog($"Saved report: {reportPath}");
        }
        catch (Exception ex)
        {
            SLog($"FATAL: {ex}");
            var reportPath = Path.Combine(auditDir, "skins_100_report.txt");
            await File.WriteAllTextAsync(reportPath, sb.ToString());
        }
    }
}
