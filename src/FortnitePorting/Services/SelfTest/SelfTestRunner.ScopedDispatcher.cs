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
    private sealed class TestCameraSpec
    {
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("map")] public string Map { get; set; } = string.Empty;
        [JsonProperty("profile")] public string Profile { get; set; } = "Default";
        [JsonProperty("scopes")] public List<string> Scopes { get; set; } = [];
        [JsonProperty("x")] public double X { get; set; }
        [JsonProperty("y")] public double Y { get; set; }
        [JsonProperty("z")] public double Z { get; set; }
        [JsonProperty("yaw")] public double Yaw { get; set; }
        [JsonProperty("pitch")] public double Pitch { get; set; }
        [JsonProperty("useTextures")] public bool UseTextures { get; set; } = true;
        [JsonProperty("showWater")] public bool ShowWater { get; set; } = true;
        [JsonProperty("celShading")] public bool CelShading { get; set; }
        [JsonProperty("description")] public string Description { get; set; } = string.Empty;
    }

    private sealed class ImageStats
    {
        public double MeanR { get; set; }
        public double MeanG { get; set; }
        public double MeanB { get; set; }
        public double MeanLuma { get; set; }
        public double MeanChroma { get; set; }
        public double MaxChroma { get; set; }
        public double WhitePct { get; set; }
        public double P98Luma { get; set; }
        public double TerrainMeanChroma { get; set; }
        public double TerrainMaxChroma { get; set; }
    }

    private sealed class BaselineMapMetrics
    {
        public string MapName { get; set; } = string.Empty;
        public string Profile { get; set; } = string.Empty;
        public long LoadTimeMs { get; set; }
        public long PeakRamMb { get; set; }
        public int MeshCount { get; set; }
        public long TriangleCount { get; set; }
        public int MaterialCount { get; set; }
        public int TextureCount { get; set; }
        public int FailedTextureLoads { get; set; }
        public int MissingDiffuseCount { get; set; }
        public int BiomeMarkersPassed { get; set; }
        public int BiomeMarkersTotal { get; set; }
        public double ChalkWhitePct { get; set; }
        public Dictionary<string, ImageStats> Cameras { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static string ResolveTestCamerasPath()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "test_cameras.json");
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        throw new FileNotFoundException("Could not locate test_cameras.json near executable or working directory.");
    }

    private static List<TestCameraSpec> LoadTestCameras()
    {
        var path = ResolveTestCamerasPath();
        var json = File.ReadAllText(path);
        return JsonConvert.DeserializeObject<List<TestCameraSpec>>(json) ?? [];
    }

    private static void ApplyCameraPose(CameraComponent cam, double x, double y, double z, double yawDeg, double pitchDeg)
    {
        cam.UseOrthographic = false;
        cam.OrthoUpOverride = null;
        cam.Transform.Position = new Vector3((float)x, (float)y, (float)z);
        var yawRad = MathHelper.DegreesToRadians((float)yawDeg);
        var pitchRad = MathHelper.DegreesToRadians((float)pitchDeg);
        var cosP = MathF.Cos(pitchRad);
        cam.Forward = Vector3.Normalize(new Vector3(
            MathF.Cos(yawRad) * cosP,
            MathF.Sin(pitchRad),
            MathF.Sin(yawRad) * cosP));
    }

    private static List<WorldPartitionGridMap> SelectCellsForCameras(WorldPartitionMap map, IReadOnlyList<TestCameraSpec> cams, int maxCells = 28)
    {
        var picked = new List<WorldPartitionGridMap>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nonEmptyGrids = map.Grids.Where(g => g.Maps.Count > 0 || g.HlodMaps.Count > 0).ToList();

        var allBaseMaps = nonEmptyGrids.SelectMany(g => g.Maps).ToList();

        void AddWithColocatedOverlays(WorldPartitionGridMap baseCell)
        {
            if (seen.Add(baseCell.Path))
                picked.Add(baseCell);

            // Include co-located EDL / overlay cells sharing the same CellBounds so explicitDetailBounds
            // never hides HLOD0 while missing the sibling overlay sublevel!
            var cb = baseCell.CellBounds;
            var hasValidBounds = cb.Max.X > cb.Min.X + 100f && cb.Max.Y > cb.Min.Y + 100f;
            if (!hasValidBounds) return;
            foreach (var sib in allBaseMaps)
            {
                if (seen.Contains(sib.Path)) continue;
                var scb = sib.CellBounds;
                if (MathF.Abs(scb.Min.X - cb.Min.X) < 50f && MathF.Abs(scb.Min.Y - cb.Min.Y) < 50f
                    && MathF.Abs(scb.Max.X - cb.Max.X) < 50f && MathF.Abs(scb.Max.Y - cb.Max.Y) < 50f)
                {
                    if (seen.Add(sib.Path))
                        picked.Add(sib);
                }
            }
        }

        void AddGrid(WorldPartitionGrid g, int takeMaps = 3, int takeHlod = 2)
        {
            foreach (var c in g.Maps.Where(m => !seen.Contains(m.Path)).Take(takeMaps))
                AddWithColocatedOverlays(c);
            foreach (var hc in g.HlodMaps.Where(m => !seen.Contains(m.Path)).Take(takeHlod))
            {
                if (seen.Add(hc.Path))
                    picked.Add(hc);
            }
        }

        // Pass 1: guarantee at least the closest grid per camera so late cameras never get starved by maxCells
        var perCamNearby = new List<List<WorldPartitionGrid>>(cams.Count);
        foreach (var cam in cams)
        {
            var ueX = (float)(cam.X * 100.0);
            var ueY = (float)(cam.Z * 100.0);

            var nearby = nonEmptyGrids
                .Select(g =>
                {
                    var dx = g.OriginalPosition.X - ueX;
                    var dy = g.OriginalPosition.Y - ueY;
                    return (Grid: g, DistSq: dx * dx + dy * dy);
                })
                .OrderBy(x => x.DistSq)
                .ToList();

            var withinRadius = nearby.Where(x => x.DistSq <= 30000f * 30000f).Take(3).Select(x => x.Grid).ToList();
            if (withinRadius.Count == 0)
                withinRadius = nearby.Take(2).Select(x => x.Grid).ToList();
            perCamNearby.Add(withinRadius);
            if (withinRadius.Count > 0)
                AddGrid(withinRadius[0], takeMaps: 3, takeHlod: 2);
        }

        // Pass 2: fill surrounding neighbor grids around each camera up to maxCells
        foreach (var list in perCamNearby)
        {
            foreach (var g in list.Skip(1))
                AddGrid(g, takeMaps: 3, takeHlod: 2);
        }

        if (picked.Count < 6)
        {
            foreach (var dg in nonEmptyGrids.OrderByDescending(g => g.Maps.Count).Take(4))
                AddGrid(dg, takeMaps: 3, takeHlod: 1);
        }

        return picked.Take(maxCells).ToList();
    }

    private static void SaveRgbaJpg(byte[] rgba, int width, int height, string path, int quality = 85)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul))
        {
            var stride = width * 4;
            var flipped = new byte[rgba.Length];
            for (var y = 0; y < height; y++)
                Buffer.BlockCopy(rgba, (height - 1 - y) * stride, flipped, y * stride, stride);
            System.Runtime.InteropServices.Marshal.Copy(flipped, 0, bitmap.GetPixels(), flipped.Length);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            using var fs = File.Open(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
            data.SaveTo(fs);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static ImageStats ComputeImageStatsFromRgba(byte[] rgba, int width, int height)
    {
        var total = Math.Max(1, width * height);
        var lumaSamples = new double[Math.Max(1, total / 4 + 1)];
        var sampleIdx = 0;
        double sumR = 0, sumG = 0, sumB = 0, sumL = 0, sumC = 0, maxC = 0;
        double tSumC = 0, tMaxC = 0;
        long whitePx = 0, tCount = 0;

        // OpenGL rgba buffer is bottom-up: y=0 is bottom, lower 65% of viewport = y < height * 0.65
        var terrainRowLimit = (int)(height * 0.65);

        for (var y = 0; y < height; y++)
        {
            var isTerrainHalf = y < terrainRowLimit;
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 4;
                var r = rgba[idx] / 255.0;
                var g = rgba[idx + 1] / 255.0;
                var b = rgba[idx + 2] / 255.0;
                var luma = 0.299 * r + 0.587 * g + 0.114 * b;
                var c = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));

                sumR += r; sumG += g; sumB += b;
                sumL += luma; sumC += c;
                if (c > maxC) maxC = c;
                if (luma > 0.92 && c < 0.12) whitePx++;

                if (isTerrainHalf)
                {
                    tSumC += c;
                    if (c > tMaxC) tMaxC = c;
                    tCount++;
                }

                if (((y * width + x) & 3) == 0 && sampleIdx < lumaSamples.Length)
                    lumaSamples[sampleIdx++] = luma;
            }
        }

        Array.Sort(lumaSamples, 0, sampleIdx);
        var p98 = sampleIdx > 0 ? lumaSamples[Math.Clamp((int)(sampleIdx * 0.98), 0, sampleIdx - 1)] : 0.0;

        return new ImageStats
        {
            MeanR = Math.Round(sumR / total, 4),
            MeanG = Math.Round(sumG / total, 4),
            MeanB = Math.Round(sumB / total, 4),
            MeanLuma = Math.Round(sumL / total, 4),
            MeanChroma = Math.Round(sumC / total, 4),
            MaxChroma = Math.Round(maxC, 4),
            WhitePct = Math.Round(100.0 * whitePx / total, 3),
            P98Luma = Math.Round(p98, 4),
            TerrainMeanChroma = Math.Round(tCount > 0 ? tSumC / tCount : 0.0, 4),
            TerrainMaxChroma = Math.Round(tMaxC, 4)
        };
    }

    private static ImageStats ComputeImageStatsFromBitmap(SKBitmap bmp)
    {
        var w = bmp.Width;
        var h = bmp.Height;
        var total = Math.Max(1, w * h);
        var lumaSamples = new double[Math.Max(1, total / 4 + 1)];
        var sampleIdx = 0;
        double sumR = 0, sumG = 0, sumB = 0, sumL = 0, sumC = 0, maxC = 0;
        double tSumC = 0, tMaxC = 0;
        long whitePx = 0, tCount = 0;
        var terrainTopY = (int)(h * 0.35);

        for (var y = 0; y < h; y++)
        {
            var isTerrainHalf = y >= terrainTopY;
            for (var x = 0; x < w; x++)
            {
                var px = bmp.GetPixel(x, y);
                var r = px.Red / 255.0;
                var g = px.Green / 255.0;
                var b = px.Blue / 255.0;
                var luma = 0.299 * r + 0.587 * g + 0.114 * b;
                var c = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));

                sumR += r; sumG += g; sumB += b;
                sumL += luma; sumC += c;
                if (c > maxC) maxC = c;
                if (luma > 0.92 && c < 0.12) whitePx++;

                if (isTerrainHalf)
                {
                    tSumC += c;
                    if (c > tMaxC) tMaxC = c;
                    tCount++;
                }

                if (((y * w + x) & 3) == 0 && sampleIdx < lumaSamples.Length)
                    lumaSamples[sampleIdx++] = luma;
            }
        }

        Array.Sort(lumaSamples, 0, sampleIdx);
        var p98 = sampleIdx > 0 ? lumaSamples[Math.Clamp((int)(sampleIdx * 0.98), 0, sampleIdx - 1)] : 0.0;

        return new ImageStats
        {
            MeanR = Math.Round(sumR / total, 4),
            MeanG = Math.Round(sumG / total, 4),
            MeanB = Math.Round(sumB / total, 4),
            MeanLuma = Math.Round(sumL / total, 4),
            MeanChroma = Math.Round(sumC / total, 4),
            MaxChroma = Math.Round(maxC, 4),
            WhitePct = Math.Round(100.0 * whitePx / total, 3),
            P98Luma = Math.Round(p98, 4),
            TerrainMeanChroma = Math.Round(tCount > 0 ? tSumC / tCount : 0.0, 4),
            TerrainMaxChroma = Math.Round(tMaxC, 4)
        };
    }

    private static async Task<(ModelPreviewWindowModel Vm, WorldPartitionMap Map, long LoadMs, long PeakRamMb)> StreamMapCellsForTestAsync(
        WorldPartitionMap targetMap,
        IReadOnlyList<TestCameraSpec> cameras,
        Action<string> logLine,
        int maxCells = 28,
        bool includeHlodCompleteness = false,
        IEnumerable<string>? requiredCellTokens = null)
    {
        var loadSw = Stopwatch.StartNew();
        long peakRam = GetRamMb();

        await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
        await Task.Delay(250);
        for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++)
            await Task.Delay(250);

        peakRam = Math.Max(peakRam, GetRamMb());
        var pickedCells = SelectCellsForCameras(targetMap, cameras, maxCells);
        var seenPaths = new HashSet<string>(pickedCells.Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
        if (requiredCellTokens is not null)
        {
            var reqList = requiredCellTokens.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            if (reqList.Count > 0)
            {
                var reqAdded = 0;
                foreach (var g in targetMap.Grids)
                {
                    foreach (var m in g.Maps)
                    {
                        if (string.IsNullOrEmpty(m.Path)) continue;
                        if (reqList.Any(tok => m.Path.Contains(tok, StringComparison.OrdinalIgnoreCase)) && seenPaths.Add(m.Path))
                        {
                            pickedCells.Add(m);
                            reqAdded++;
                        }
                    }
                }
                logLine($"REQUIRED_CELLS_ADDED={reqAdded} Tokens=[{string.Join(", ", reqList)}]");
            }
        }
        var explicitDetailBounds = new List<(float MinX, float MinZ, float MaxX, float MaxZ)>();
        var unloadedTreeL0Cells = new List<WorldPartitionGridMap>();
        var persistentPaths = new List<string>();

        if (includeHlodCompleteness)
        {
            foreach (var c in pickedCells)
            {
                if (!c.IsAlwaysLoaded && c.HlodLevel == 0 && c.HierarchicalLevel == 0 && c.CellBounds.Max.X > c.CellBounds.Min.X)
                {
                    explicitDetailBounds.Add((c.CellBounds.Min.X * 0.01f, c.CellBounds.Min.Y * 0.01f, c.CellBounds.Max.X * 0.01f, c.CellBounds.Max.Y * 0.01f));
                }
            }
            foreach (var g in targetMap.Grids)
            {
                foreach (var m in g.Maps)
                {
                    if ((m.IsAlwaysLoaded || m.HierarchicalLevel >= 2) && seenPaths.Add(m.Path))
                        pickedCells.Add(m);
                }
                foreach (var hm in g.HlodMaps)
                {
                    if (seenPaths.Add(hm.Path))
                        pickedCells.Add(hm);
                }
                foreach (var m in g.Maps)
                {
                    if (m.IsAlwaysLoaded || m.HlodLevel != 0 || m.HierarchicalLevel != 0 || seenPaths.Contains(m.Path))
                        continue;
                    var cb = m.CellBounds;
                    if (cb.Max.X > cb.Min.X || cb.Max.Y > cb.Min.Y)
                    {
                        var cx = (cb.Min.X + cb.Max.X) * 0.005f;
                        var cz = (cb.Min.Y + cb.Max.Y) * 0.005f;
                        var inExplicit = false;
                        for (var eb = 0; eb < explicitDetailBounds.Count; eb++)
                        {
                            var b = explicitDetailBounds[eb];
                            if (cx >= b.MinX && cx <= b.MaxX && cz >= b.MinZ && cz <= b.MaxZ)
                            {
                                inExplicit = true;
                                break;
                            }
                        }
                        if (inExplicit) continue;
                    }
                    unloadedTreeL0Cells.Add(m);
                }
            }
            if (!string.IsNullOrEmpty(targetMap.MapInfo.MapPath))
                persistentPaths.Add(targetMap.MapInfo.MapPath);
            foreach (var subPath in targetMap.AlwaysLoadedSublevelPaths)
            {
                if (seenPaths.Add(subPath))
                    persistentPaths.Add(subPath);
            }
        }

        var totalWork = pickedCells.Count + (persistentPaths.Count > 0 ? 1 : 0) + unloadedTreeL0Cells.Count;
        logLine($"Map '{targetMap.MapInfo.Name}': Grids={targetMap.Grids.Count}, SelectedCells={pickedCells.Count}, Persistent={persistentPaths.Count}, UnloadedTreeL0={unloadedTreeL0Cells.Count}, MetaRAM={GetRamMb()} MB");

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
        for (var wi = 0; wi < 12; wi++)
        {
            await Task.Delay(80);
            if (viewer.WindowModel.Context is { ClientSize.X: >= 1200 }) break;
        }
        await viewer.WindowModel.BeginStreamingWorldLoadAsync(Math.Max(1, totalWork), targetMap.MapInfo);
        if (explicitDetailBounds.Count > 0)
            viewer.WindowModel.SetLoadedDetailCellBounds(explicitDetailBounds);

        var batchSize = includeHlodCompleteness ? 20 : 14;
        var streamed = 0;
        var nextLohThresholdBytes = GC.GetTotalMemory(false) + 700L * 1024 * 1024;
        Task pendingUpload = Task.CompletedTask;

        if (persistentPaths.Count > 0)
        {
            var pMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            pMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage | EWorldFlags.HLODs;
            pMeta.SkipLandscapeActors = true;
            var pWorlds = new List<UObject>();
            foreach (var pp in persistentPaths)
            {
                if (await UEParse.Provider!.SafeLoadPackageObjectAsync(pp) is { } pw)
                    pWorlds.Add(pw);
            }
            if (pWorlds.Count > 0)
            {
                var pExports = await Exporter.ExportWorldChunkForViewerAsync(pWorlds, pMeta);
                streamed++;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                if (pExports.Length > 0)
                    pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(pExports, streamed, totalWork);
            }
        }

        var cellsSw = Stopwatch.StartNew();
        for (var start = 0; start < pickedCells.Count; start += batchSize)
        {
            var count = Math.Min(batchSize, pickedCells.Count - start);
            var loadedBatch = new UObject?[count];
            await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(count, 8)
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
                pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, streamed, totalWork);

            ModelPreviewWindowModel.CompactLohAdaptive(ref nextLohThresholdBytes, 700L * 1024 * 1024);
            peakRam = Math.Max(peakRam, GetRamMb());
        }
        cellsSw.Stop();

        var treesSw = Stopwatch.StartNew();
        if (unloadedTreeL0Cells.Count > 0)
        {
            var treeMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
            treeMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage;
            treeMeta.SkipLandscapeActors = true;
            treeMeta.OnlyTreeImpostors = true;
            const int treeBatch = 64;
            var treeWorkers = Math.Clamp(Environment.ProcessorCount, 8, 16);
            for (var start = 0; start < unloadedTreeL0Cells.Count; start += treeBatch)
            {
                var count = Math.Min(treeBatch, unloadedTreeL0Cells.Count - start);
                var loadedBatch = new UObject?[count];
                await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(count, treeWorkers)
                }, async (bi, _) =>
                {
                    loadedBatch[bi] = await UEParse.Provider!.SafeLoadPackageObjectAsync(unloadedTreeL0Cells[start + bi].Path);
                });
                var batchWorlds = loadedBatch.Where(w => w is not null).Cast<UObject>().ToList();
                MeshExport[] chunkExports = [];
                if (batchWorlds.Count > 0)
                {
                    chunkExports = await Exporter.ExportWorldChunkForViewerAsync(batchWorlds, treeMeta);
                    batchWorlds.Clear();
                }
                await pendingUpload;
                streamed += count;
                if (chunkExports.Length > 0)
                    pendingUpload = viewer.WindowModel.AppendStreamingWorldChunkAsync(chunkExports, streamed, totalWork);
                ModelPreviewWindowModel.CompactLohAdaptive(ref nextLohThresholdBytes, 700L * 1024 * 1024);
                peakRam = Math.Max(peakRam, GetRamMb());
            }
            FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
        }

        await pendingUpload;
        treesSw.Stop();
        await viewer.WindowModel.FinishStreamingWorldLoadAsync(Math.Max(1, totalWork));

        var extractedAtm = await MapAtmosphereExtractor.ExtractAsync(targetMap.MapInfo);
        viewer.WindowModel.Context?.EnqueueCommand(() => FortnitePorting.Rendering.Core.Scene.ActiveAtmosphere = extractedAtm);

        var matsSw = Stopwatch.StartNew();
        var vm = viewer.WindowModel;
        await TaskService.RunDispatcherAsync(() => vm.UseTextures = true);
        await Task.Delay(150);
        for (var i = 0; i < 1200 && vm.IsLoading; i++)
        {
            if ((i & 7) == 0) peakRam = Math.Max(peakRam, GetRamMb());
            await Task.Delay(200);
        }
        await Task.Delay(350);
        matsSw.Stop();

        var terrainSw = Stopwatch.StartNew();
        await TaskService.RunDispatcherAsync(() =>
        {
            vm.ShowTerrain = true;
            if (vm.TerrainShadingOptions.Length > 1)
                vm.SelectedTerrainShading = vm.TerrainShadingOptions[1]; // Real Game Textures (UE5 Files)
        });
        await Task.Delay(250);
        for (var i = 0; i < 600 && vm.IsLoadingTerrain; i++)
        {
            if ((i & 3) == 0) peakRam = Math.Max(peakRam, GetRamMb());
            await Task.Delay(250);
        }
        await Task.Delay(500);
        terrainSw.Stop();

        loadSw.Stop();
        peakRam = Math.Max(peakRam, GetRamMb());
        logLine($"Loaded '{targetMap.MapInfo.Name}' in {loadSw.ElapsedMilliseconds} ms (Cells={cellsSw.ElapsedMilliseconds}ms, Trees={treesSw.ElapsedMilliseconds}ms, Mats={matsSw.ElapsedMilliseconds}ms [{vm.LastDeferredMaterialsTimingSummary}], Terrain={terrainSw.ElapsedMilliseconds}ms) | PeakRAM={peakRam} MB | Meshes={vm.MeshCount} | Tris={vm.TriangleCount} | Mats={MaterialCache.Count} | Tex={TextureCache.Count} | FailedTex={TextureCache.FailedTextureLoads}");
        return (vm, targetMap, loadSw.ElapsedMilliseconds, peakRam);
    }

    private static List<Actor> CollectAllSceneActors(Actor? root)
    {
        var list = new List<Actor>();
        if (root is null) return list;
        void Walk(Actor a)
        {
            list.Add(a);
            foreach (var ch in a.Children) Walk(ch);
        }
        Walk(root);
        return list;
    }

    private static int CountMissingDiffuseMaterials(ModelPreviewWindowModel vm)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var actor in CollectAllSceneActors(vm.PreviewRoot))
        {
            var mc = actor.Components.OfType<MeshComponent>().FirstOrDefault();
            if (mc?.Renderer is not StaticMeshRenderer smr) continue;
            foreach (var mat in smr.Materials)
            {
                if (mat is null || mat.IsShadowProxy || mat.IsWaterSurface) continue;
                if (mat.Diffuse[0] is null)
                    set.Add(mat.SourceName);
            }
        }
        return set.Count;
    }

    private static void AtomicWriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private static async Task RunScopedTestDispatchAsync(string scope, string? mapFilter, string outDir)
    {
        switch (scope.ToLowerInvariant())
        {
            case "baseline":
                await RunScopedBaselineAsync(mapFilter, outDir);
                break;
            case "forensics":
                await RunScopedForensicsAsync(mapFilter, outDir);
                break;
            case "materials":
            case "vfx":
            case "atmosphere":
            case "foliage":
            case "terrain":
                await RunScopedCaptureAsync(scope.ToLowerInvariant(), mapFilter, outDir);
                break;
            case "hlod":
                await RunHlodScopeTestAsync(mapFilter, outDir);
                break;
            case "user-bugs":
                await RunUserBugsForensicsAsync(mapFilter, outDir);
                break;
            case "assets":
                await RunAssetsForensicsAsync(mapFilter, outDir);
                break;
            case "tree-gallery":
                await RunTreeGalleryAsync(mapFilter, AssetFilter, outDir);
                break;
            case "building-audit":
                await RunBuildingAuditAsync(outDir);
                break;
            case "tint-audit":
                await RunGlobalTintAuditAsync(outDir);
                break;
            case "farm-verify":
                await RunFarmVerifyAsync(mapFilter, outDir);
                break;
            case "farm-raw":
                await RunFarmRawCellDumpAsync(mapFilter, outDir);
                break;
            case "overdraw-verify":
                await RunOverdrawVerifyAsync(mapFilter, outDir);
                break;
            case "wave-verify":
                await RunWaveVerifyAsync(mapFilter, outDir);
                break;
            case "atm-audit":
                await RunAtmAuditAsync(mapFilter, outDir);
                break;
            case "atmosphere-verify":
                await RunAtmosphereVerifyAsync(mapFilter, outDir);
                break;
            case "vista-audit":
                await RunVistaAuditAsync(mapFilter, outDir);
                break;
            case "remaining-audit":
                await RunRemainingAuditAsync(mapFilter, outDir);
                break;
            case "slurp-cliff-audit":
                await RunSlurpCliffAuditAsync(mapFilter, outDir);
                break;
            case "missing-audit":
                await RunMissingAuditAsync(mapFilter, outDir);
                break;
            case "deep-90-audit":
                await RunDeep90AuditAsync(mapFilter, outDir);
                break;
            case "v4221-audit":
                await RunV4221AuditAsync(mapFilter, outDir);
                break;
            case "v4222-audit":
                await RunV4222AuditAsync(mapFilter, outDir);
                break;
            case "v4222-pak":
                await RunV4222PakDumpAsync(outDir);
                break;
            case "v4224-audit":
                await RunV4224AuditAsync(mapFilter, outDir);
                break;
            case "v4225-audit":
                await RunV4225AuditAsync(mapFilter, outDir);
                break;
            case "v4226-audit":
                await RunV4226AuditAsync(mapFilter, outDir);
                break;
            case "farm-align":
                await RunFarmAlignAsync(mapFilter, outDir);
                break;
            case "farm-pak-audit":
                await RunFarmPakAuditAsync(mapFilter, outDir);
                break;
            case "detail-audit":
                await RunDetailAuditAsync(mapFilter, outDir);
                break;
            case "asset-inspect":
                await RunAssetInspectAsync(mapFilter, AssetFilter, PosFilter, outDir);
                break;
            case "dump-props":
                await RunDumpPropsAsync(AssetFilter, OutNameFilter, outDir);
                break;
            case "pak-catalog":
                await RunPakCatalogAsync(outDir);
                break;
            case "pak-search":
                await RunPakSearchAsync(QueryFilter, PathFilter, DepthFilter, ClassFilter, PluginFilter, LimitFilter, OutNameFilter, outDir);
                break;
            case "asset-render":
                await RunAssetRenderAsync(mapFilter, AssetFilter, PosFilter, ViewsFilter, outDir);
                break;
            case "char-rig-diag":
                await RunCharRigDiagAsync(outDir);
                break;
            case "perf-bench":
                await RunPerfBenchAsync(mapFilter, BaselineFilter, IsSaveBaseline, outDir);
                break;
            case "smooth-audit":
                await RunSmoothAuditAsync(mapFilter, outDir);
                break;
            case "full-audit":
                await RunFullAuditAsync(mapFilter, outDir);
                break;
            case "watch-tour":
                await RunWatchTourAsync(mapFilter, outDir);
                break;
            case "fpmap-roundtrip":
                await RunFpmapRoundtripAsync(mapFilter, outDir);
                break;
            case "game-roundtrip":
                await RunGameRoundtripAsync(outDir);
                break;
            case "fdat-roundtrip":
                await RunFdatRoundtripAsync(outDir);
                break;
            case "snapshot-verify":
                await RunSnapshotVerifyAsync(mapFilter, AssetFilter, outDir);
                break;
            case "skins":
                await RunSkinsScopeAsync(outDir);
                break;
            case "skin-audit-100":
                await RunSkinAudit100Async(LimitFilter > 0 ? LimitFilter.ToString() : AssetFilter, outDir);
                break;
            case "vehicles":
                await RunVehiclesScopeAsync(outDir);
                break;
            default:
                Log.Warning("[SCOPED_TEST] Unknown --test-scope='{Scope}'", scope);
                Environment.Exit(2);
                break;
        }
    }

    private static SKBitmap DecodeRgbaBitmap(byte[] rgba, int w, int h)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var stride = w * 4;
        var flipped = new byte[rgba.Length];
        for (var y = 0; y < h; y++)
            Buffer.BlockCopy(rgba, (h - 1 - y) * stride, flipped, y * stride, stride);
        System.Runtime.InteropServices.Marshal.Copy(flipped, 0, bmp.GetPixels(), flipped.Length);
        return bmp;
    }


    private static string DumpAuditValue(object? val, int depth = 0)
    {
        if (val is null) return "null";
        if (depth > 3) return val.GetType().Name;
        if (val is global::CUE4Parse.UE4.Assets.Objects.FScriptStruct ss)
            return DumpAuditValue(ss.StructType, depth + 1);
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FLinearColor lc)
            return $"Lin({lc.R:0.000},{lc.G:0.000},{lc.B:0.000},{lc.A:0.000})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FColor fc)
            return $"Col({fc.R},{fc.G},{fc.B},{fc.A})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FVector fv)
            return $"Vec({fv.X:0.0},{fv.Y:0.0},{fv.Z:0.0})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FRotator fr)
            return $"Rot(P={fr.Pitch:0.0},Y={fr.Yaw:0.0},R={fr.Roll:0.0})";
        if (val is global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath sop)
            return sop.AssetPathName.Text;
        if (val is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi)
            return pi.ResolvedObject?.GetPathName() ?? pi.Name;
        if (val is global::CUE4Parse.UE4.Assets.Objects.FStructFallback fb)
        {
            var parts = fb.Properties.Take(8).Select(p => $"{p.Name.Text}={DumpAuditValue(p.Tag?.GenericValue, depth + 1)}");
            return "{" + string.Join(", ", parts) + (fb.Properties.Count > 8 ? ", ..." : "") + "}";
        }
        if (val is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
            return $"Arr[{arr.Properties.Count}]" + (arr.Properties.Count > 0 ? $" e0={DumpAuditValue(arr.Properties[0].GenericValue, depth + 1)}" : "");
        return val.ToString() ?? "";
    }

    private static void DumpAuditObject(UObject obj, Action<string> log, int maxProps = 40)
    {
        log($"  OBJ {obj.ExportType} '{obj.Name}'");
        foreach (var p in obj.Properties.Take(maxProps))
        {
            var pn = p.Name.Text;
            if (pn.Contains("Guid", StringComparison.OrdinalIgnoreCase) || pn.Contains("Lightmass", StringComparison.OrdinalIgnoreCase))
                continue;
            log($"    {pn}: {DumpAuditValue(p.Tag?.GenericValue)}");
        }
    }

    private static void DumpAuditMaterial(UObject mat, Action<string> log)
    {
        log($"MAT {mat.ExportType} '{mat.Name}' ({mat.GetPathName()})");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cur = mat;
        for (var depth = 0; depth < 8 && cur is not null; depth++)
        {
            if (!seen.Add(cur.GetPathName())) break;
            if (depth > 0) log($"  [PARENT d={depth}] {cur.ExportType} '{cur.Name}' ({cur.GetPathName()})");
            if (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mi)
            {
                if (mi.TextureParameterValues is { Length: > 0 })
                    foreach (var t in mi.TextureParameterValues)
                        log($"    [d={depth}] TEX {t.Name} = {t.ParameterValue?.ResolvedObject?.GetPathName() ?? "<null>"}");
                if (mi.VectorParameterValues is { Length: > 0 })
                    foreach (var v in mi.VectorParameterValues.Take(35))
                        log(v.ParameterValue is { } lc
                            ? $"    [d={depth}] VEC {v.Name} = ({lc.R:0.000},{lc.G:0.000},{lc.B:0.000},{lc.A:0.000})"
                            : $"    [d={depth}] VEC {v.Name} = <null>");
                if (mi.ScalarParameterValues is { Length: > 0 })
                    foreach (var s in mi.ScalarParameterValues.Take(40))
                        log($"    [d={depth}] SCL {s.Name} = {s.ParameterValue:0.000}");
                if (mi.StaticParameters?.StaticSwitchParameters is { Length: > 0 })
                    foreach (var sw in mi.StaticParameters.StaticSwitchParameters.Take(30))
                        log($"    [d={depth}] SW {sw.ParameterInfo?.Name.Text} = {sw.Value}");
                cur = mi.Parent?.Load<UObject>();
                continue;
            }
            if (cur is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial um)
            {
                log($"    [d={depth}] BlendMode={um.BlendMode} TwoSided={um.TwoSided} ShadingModel={um.ShadingModel}");
                foreach (var p in um.Properties)
                {
                    var pn = p.Name.Text;
                    if (pn is "BlendMode" or "ShadingModel" or "TwoSided" or "OpacityMaskClipValue" or "bUsedWithSplineMeshes")
                        log($"    [d={depth}] {pn}: {DumpAuditValue(p.Tag?.GenericValue)}");
                }
                var mp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                um.GetParams(mp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                foreach (var kv in mp.Textures.Take(40))
                    log($"    [d={depth}] BASE_TEX {kv.Key} = {kv.Value?.ToString() ?? "<null>"}");
                foreach (var kv in mp.Colors.Take(25))
                    log($"    [d={depth}] BASE_COL {kv.Key} = ({kv.Value.R:0.000},{kv.Value.G:0.000},{kv.Value.B:0.000},{kv.Value.A:0.000})");
                foreach (var kv in mp.Scalars.Take(25))
                    log($"    [d={depth}] BASE_SCL {kv.Key} = {kv.Value:0.000}");
                break;
            }
            break;
        }
    }

}
