using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Animation.CurveExpression;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse_Conversion.Textures;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Application;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Models.Map;
using FortnitePorting.Models.Rendering;
using FortnitePorting.Models.Viewers;
using FortnitePorting.Rendering;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Animation.Montage;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using Material.Icons;
using OpenTK.Mathematics;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.WindowModels;

public partial class ModelPreviewWindowModel
{
    [RelayCommand]
    public async Task ExportTerrainPresetAsync()
    {
        try
        {
            var win = WindowManager.FindOpen<ModelPreviewWindow>();
            if (win?.StorageProvider is null) return;

            var file = await win.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = "Export Terrain & Water Layer Settings",
                SuggestedFileName = "TerrainLayersPreset.json",
                DefaultExtension = "json",
                FileTypeChoices =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("JSON Preset") { Patterns = ["*.json"] }
                ]
            });
            if (file is null) return;

            var dto = new TerrainLayerPresetDto
            {
                TerrainShadingMode = SelectedTerrainShading?.Mode ?? 0,
                TerrainBlendSharpness = TerrainBlendSharpness,
                TerrainBrightness = TerrainBrightness,
                TerrainSaturation = TerrainSaturation,
                TerrainCliffStrength = TerrainCliffStrength,
                TerrainCliffBrightness = TerrainCliffBrightness,
                TerrainCliffSaturation = TerrainCliffSaturation,
                TerrainGrassWeight = TerrainGrassWeight,
                TerrainGrassBrightness = TerrainGrassBrightness,
                TerrainGrassSaturation = TerrainGrassSaturation,
                TerrainGravelWeight = TerrainGravelWeight,
                TerrainGravelBrightness = TerrainGravelBrightness,
                TerrainRoadBrightness = TerrainRoadBrightness,
                TerrainGravelSaturation = TerrainGravelSaturation,
                TerrainSandWeight = TerrainSandWeight,
                TerrainSandBrightness = TerrainSandBrightness,
                TerrainSandSaturation = TerrainSandSaturation,
                TerrainMudWeight = TerrainMudWeight,
                TerrainMudBrightness = TerrainMudBrightness,
                TerrainMudSaturation = TerrainMudSaturation,
                TerrainCherryWeight = TerrainCherryWeight,
                TerrainCherryBrightness = TerrainCherryBrightness,
                TerrainCherrySaturation = TerrainCherrySaturation,
                TerrainTealWeight = TerrainTealWeight,
                TerrainTealBrightness = TerrainTealBrightness,
                TerrainTealSaturation = TerrainTealSaturation,
                TerrainFoliageDensity = TerrainFoliageDensity,
                WaterLevelOffset = WaterLevel,
                WaterHueShift = WaterHueShift,
                WaterSaturation = WaterSaturation,
                WaterBrightness = WaterBrightness,
                WaterClarity = WaterClarity,
                WaterFoamStrength = WaterFoamStrength,
                EnableRvtTerrainBlend = EnableRvtTerrainBlend
            };

            var json = System.Text.Json.JsonSerializer.Serialize(dto, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new System.IO.StreamWriter(stream);
            await writer.WriteAsync(json);
            LayerPresetStatusText = $"Exported: {file.Name}";
        }
        catch (Exception ex)
        {
            LayerPresetStatusText = $"Export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ImportTerrainPresetAsync()
    {
        try
        {
            var win = WindowManager.FindOpen<ModelPreviewWindow>();
            if (win?.StorageProvider is null) return;

            var files = await win.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Import Terrain & Water Layer Settings",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("JSON Preset") { Patterns = ["*.json"] }
                ]
            });
            var file = files.FirstOrDefault();
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            var dto = await System.Text.Json.JsonSerializer.DeserializeAsync<TerrainLayerPresetDto>(stream);
            if (dto is null) return;

            _suppressRenderSettingsSync = true;
            try
            {
                SelectedTerrainShading = TerrainShadingOptions.FirstOrDefault(o => o.Mode == dto.TerrainShadingMode) ?? TerrainShadingOptions[0];
                TerrainBlendSharpness = Math.Clamp(dto.TerrainBlendSharpness, 0f, 1f);
                TerrainBrightness = Math.Clamp(dto.TerrainBrightness, 0.4f, 2.0f);
                TerrainSaturation = Math.Clamp(dto.TerrainSaturation, 0f, 1.8f);
                TerrainCliffStrength = Math.Clamp(dto.TerrainCliffStrength, 0f, 2.0f);
                TerrainCliffBrightness = Math.Clamp(dto.TerrainCliffBrightness, 0.2f, 2.0f);
                TerrainCliffSaturation = Math.Clamp(dto.TerrainCliffSaturation, 0f, 2.2f);
                TerrainGrassWeight = Math.Clamp(dto.TerrainGrassWeight, 0f, 2.0f);
                TerrainGrassBrightness = Math.Clamp(dto.TerrainGrassBrightness, 0.3f, 2.0f);
                TerrainGrassSaturation = Math.Clamp(dto.TerrainGrassSaturation, 0f, 2.2f);
                TerrainGravelWeight = Math.Clamp(dto.TerrainGravelWeight, 0f, 2.0f);
                TerrainGravelBrightness = Math.Clamp(dto.TerrainGravelBrightness, 0.3f, 2.0f);
                TerrainRoadBrightness = Math.Clamp(dto.TerrainRoadBrightness, 0.3f, 2.0f);
                TerrainGravelSaturation = Math.Clamp(dto.TerrainGravelSaturation, 0f, 2.2f);
                TerrainSandWeight = Math.Clamp(dto.TerrainSandWeight, 0f, 2.0f);
                TerrainSandBrightness = Math.Clamp(dto.TerrainSandBrightness, 0.3f, 2.0f);
                TerrainSandSaturation = Math.Clamp(dto.TerrainSandSaturation, 0f, 2.2f);
                TerrainMudWeight = Math.Clamp(dto.TerrainMudWeight, 0f, 2.0f);
                TerrainMudBrightness = Math.Clamp(dto.TerrainMudBrightness, 0.3f, 2.0f);
                TerrainMudSaturation = Math.Clamp(dto.TerrainMudSaturation, 0f, 2.2f);
                TerrainCherryWeight = Math.Clamp(dto.TerrainCherryWeight, 0f, 2.0f);
                TerrainCherryBrightness = Math.Clamp(dto.TerrainCherryBrightness, 0.2f, 2.0f);
                TerrainCherrySaturation = Math.Clamp(dto.TerrainCherrySaturation, 0f, 2.2f);
                TerrainTealWeight = Math.Clamp(dto.TerrainTealWeight, 0f, 2.0f);
                TerrainTealBrightness = Math.Clamp(dto.TerrainTealBrightness, 0.2f, 2.0f);
                TerrainTealSaturation = Math.Clamp(dto.TerrainTealSaturation, 0f, 2.2f);
                TerrainFoliageDensity = Math.Clamp(dto.TerrainFoliageDensity, 0.1f, 4.0f);
                WaterLevel = Math.Clamp(dto.WaterLevelOffset, -35f, 25f);
                WaterHueShift = Math.Clamp(dto.WaterHueShift, -0.5f, 0.5f);
                WaterSaturation = Math.Clamp(dto.WaterSaturation, 0f, 2.2f);
                WaterBrightness = Math.Clamp(dto.WaterBrightness, 0.25f, 2.2f);
                WaterClarity = Math.Clamp(dto.WaterClarity, 0.2f, 2.5f);
                WaterFoamStrength = Math.Clamp(dto.WaterFoamStrength, 0f, 2.0f);
                EnableRvtTerrainBlend = dto.EnableRvtTerrainBlend;
            }
            finally
            {
                _suppressRenderSettingsSync = false;
            }
            SyncRenderSettingsToScene();
            LayerPresetStatusText = $"Loaded: {file.Name}";
        }
        catch (Exception ex)
        {
            LayerPresetStatusText = $"Import failed: {ex.Message}";
        }
    }

    public void ApplyMapTerrainDefaults(string? mapName)
    {
        _suppressRenderSettingsSync = true;
        try
        {
            TerrainBrightness = RenderSettings.DefaultTerrainBrightness;
            TerrainSandBrightness = RenderSettings.DefaultTerrainSandBrightness;
            TerrainGravelBrightness = RenderSettings.DefaultTerrainGravelBrightness;
            TerrainRoadBrightness = RenderSettings.DefaultTerrainRoadBrightness;
        }
        finally
        {
            _suppressRenderSettingsSync = false;
        }
        SyncRenderSettingsToScene();
    }

    [RelayCommand]
    public void ResetTerrainSliders()
    {
        _suppressRenderSettingsSync = true;
        try
        {
            TerrainBlendSharpness = 0.40f;
            TerrainBrightness = RenderSettings.DefaultTerrainBrightness;
            TerrainSaturation = 1.0f;
            TerrainGrassWeight = 1.0f;
            TerrainGravelWeight = 1.0f;
            TerrainSandWeight = 1.0f;
            TerrainMudWeight = 1.0f;
            TerrainGrassBrightness = 1.0f;
            TerrainGravelBrightness = RenderSettings.DefaultTerrainGravelBrightness;
            TerrainRoadBrightness = RenderSettings.DefaultTerrainRoadBrightness;
            TerrainSandBrightness = RenderSettings.DefaultTerrainSandBrightness;
            TerrainMudBrightness = 1.0f;
            TerrainGrassSaturation = 1.0f;
            TerrainGravelSaturation = 1.0f;
            TerrainSandSaturation = 1.0f;
            TerrainMudSaturation = 1.0f;
            TerrainCliffStrength = 1.0f;
            TerrainCliffBrightness = 1.0f;
            TerrainCliffSaturation = 1.0f;
            TerrainCherryWeight = 1.0f;
            TerrainCherryBrightness = 1.0f;
            TerrainCherrySaturation = 1.0f;
            TerrainTealWeight = 1.0f;
            TerrainTealBrightness = 1.0f;
            TerrainTealSaturation = 1.0f;
            TerrainFoliageDensity = 1.5f;
            WaterLevel = 0.0f;
            WaterHueShift = 0.0f;
            WaterSaturation = 1.0f;
            WaterBrightness = 1.0f;
            WaterClarity = 1.0f;
            WaterFoamStrength = 1.0f;
            LayerPresetStatusText = "Reset to defaults";
        }
        finally
        {
            _suppressRenderSettingsSync = false;
        }
        SyncRenderSettingsToScene();
    }


    private (List<(FBox Bounds, Matrix4 World)> Items, int Skipped) SnapshotFoliageOccluders()
    {
        var items = new List<(FBox Bounds, Matrix4 World)>(8192);
        var skipped = 0;
        if (PreviewRoot is null) return (items, 0);

        void Walk(Actor a)
        {
            if (ReferenceEquals(a, _terrainRoot) || ReferenceEquals(a, _rvtFoliageRoot) || ReferenceEquals(a, _treeLeafScatterRoot))
                return;
            var actorName = a.Name ?? string.Empty;
            var isFoliageOrNatural = actorName.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Cypress", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Bush", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Shrub", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Flower", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Plant", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Weed", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Vine", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Crop", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Fern", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Fence", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Lamp", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Pole", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("PowerLine", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Harvester", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Irrigator", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Sprinkler", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Windmill", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Sign", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Arch", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Gate", StringComparison.OrdinalIgnoreCase)
                                     || actorName.Contains("Banner", StringComparison.OrdinalIgnoreCase);

            if (!isFoliageOrNatural)
            {
                for (var ci = 0; ci < a.Components.Count; ci++)
                {
                    if (a.Components[ci] is MeshComponent { HlodLevel: 0 } mc
                        && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer
                        {
                            IsLandscape: false,
                            IsGroundFoliage: false,
                            IsShadowProxyMesh: false
                        } smr)
                    {
                        var pm = smr.PrimaryMaterial;
                        var isRaisedDirtMound = actorName.Contains("DirtMound", StringComparison.OrdinalIgnoreCase)
                                                || actorName.Contains("PepperMound", StringComparison.OrdinalIgnoreCase)
                                                || actorName.Contains("PepperPuzzle_Mound", StringComparison.OrdinalIgnoreCase)
                                                || (pm?.SourceName.Contains("DirtMound", StringComparison.OrdinalIgnoreCase) ?? false);
                        if (pm is not null && (pm.IsWaterSurface || pm.IsImpostor || pm.IsShadowProxy || pm.IsBiomeGrass || pm.IsMossyCover || (pm.IsTerrainRock && !isRaisedDirtMound)))
                        {
                            skipped++;
                            continue;
                        }
                        items.Add((smr.BoundingBox, mc.WorldMatrix));
                    }
                }
            }
            for (var i = 0; i < a.Children.Count; i++)
                Walk(a.Children[i]);
        }

        Walk(PreviewRoot);
        return (items, skipped);
    }

    private FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.FoliageOcclusionGrid BuildFoliageOcclusionGridFromSnapshot(
        List<(FBox Bounds, Matrix4 World)> items,
        int skipped)
    {
        var sw = Stopwatch.StartNew();
        var grid = new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.FoliageOcclusionGrid();
        for (var i = 0; i < items.Count; i++)
            grid.AddMesh(items[i].Bounds, items[i].World);
        sw.Stop();
        Scene.GrassInteractionStats.OccBuildMs = sw.Elapsed.TotalMilliseconds;
        Scene.GrassInteractionStats.OccMeshesScanned = items.Count;
        Scene.GrassInteractionStats.OccMeshesAdded = grid.OccluderCount;
        Scene.GrassInteractionStats.OccMeshesSkipped = skipped;
        Scene.GrassInteractionStats.OccCells = grid.CellCount;
        return grid;
    }


    private async Task RebuildRvtSurfaceFoliageAsync()
    {
        if (Context is null || PreviewRoot is null) return;

        // Collect all placed world StaticMeshRenderer instances with RVT rock, mossy turtle/statue, or tree canopy materials on GL thread
        var collectTcs = new TaskCompletionSource<(
            List<(FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.RvtSurfaceTarget Target, bool Unused)>? Ignored,
            List<(FortnitePorting.Rendering.Renderers.StaticMeshRenderer Smr, Matrix4 World, string ActorName, byte HlodLevel, bool IsImpostorOnly)> MeshSnapshot,
            List<(FBox Bounds, Matrix4 World)> OccItems,
            int OccSkipped,
            Vector4 RvtParams,
            bool RvtRotate,
            bool IsDelilah,
            bool HasActiveRvtMap,
            float WaterY,
            FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TerrainHeightSampler? HeightSampler,
            FortnitePorting.Rendering.Renderers.GroundScatterLayerConfig? LeafLayer)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            var leafLayer = _activeScatterLayers.FirstOrDefault(l => l.Kind == FortnitePorting.Rendering.Renderers.EScatterLayerKind.FallenLeaves);
            var meshSnap = new List<(FortnitePorting.Rendering.Renderers.StaticMeshRenderer Smr, Matrix4 World, string ActorName, byte HlodLevel, bool IsImpostorOnly)>(4096);
            var (occItems, occSkipped) = SnapshotFoliageOccluders();
            void WalkSnap(Actor a)
            {
                if (ReferenceEquals(a, _terrainRoot) || ReferenceEquals(a, _rvtFoliageRoot) || ReferenceEquals(a, _treeLeafScatterRoot))
                    return;
                var aName = a.Name ?? string.Empty;
                for (var ci = 0; ci < a.Components.Count; ci++)
                {
                    if (a.Components[ci] is MeshComponent mc
                        && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer { IsLandscape: false, IsGroundFoliage: false, IsShadowProxyMesh: false } smr
                        && smr.SharedGeometry is not null)
                    {
                        meshSnap.Add((smr, mc.WorldMatrix, aName, mc.HlodLevel, mc.IsImpostorOnly));
                    }
                }
                for (var i = 0; i < a.Children.Count; i++)
                    WalkSnap(a.Children[i]);
            }
            if (PreviewRoot is not null)
                WalkSnap(PreviewRoot);

            collectTcs.TrySetResult((null, meshSnap, occItems, occSkipped, Scene.ActiveRvtParams, Scene.ActiveRvtRotateGrid, Scene.ActiveIsDelilahMap, Scene.ActiveRvtTexture is not null, _baseWaterLevel, _terrainHeightSampler, leafLayer));
        });

        var (_, meshSnapshot, occSnapItems, occSnapSkipped, rvtParams, rvtRotate, isDelilah, hasActiveRvtMap, baseWaterY, heightSampler, activeLeafLayer) = await collectTcs.Task;

        // Run OBB voxelization, tree/RVT scanning, and grass/leaf generation 100% off the render thread!
        var (occGrid, rvtTargets, treeSources, treeDiag) = await Task.Run(() =>
        {
            var grid = BuildFoliageOcclusionGridFromSnapshot(occSnapItems, occSnapSkipped);
            var targets = new List<FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.RvtSurfaceTarget>(256);
            var trees = new List<FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TreeDropSource>(512);
            var seenTreeCells = new HashSet<(int, int)>();
            int treeDiagNameHits = 0, treeDiagSizeHits = 0;
            string treeDiagSample = string.Empty;

            for (var si = 0; si < meshSnapshot.Count; si++)
            {
                var (smr, wm, aName, hlodLevel, isImpostorOnly) = meshSnapshot[si];
                var baseGeom = smr.SharedGeometry;
                if (baseGeom is null) continue;
                var mats = smr.Materials;

                if (activeLeafLayer is not null && hlodLevel == 0 && !isImpostorOnly)
                {
                    var isExcluded = aName.Contains("Bush", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("Hedge", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("HolidayTree", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("Log", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("Stump", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("House", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("Sign", StringComparison.OrdinalIgnoreCase)
                                     || aName.Contains("Inflatable", StringComparison.OrdinalIgnoreCase);
                    var isTreeName = !isExcluded && (aName.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Conifer", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Oak", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Cypress", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Maple", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Birch", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Redwood", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Spruce", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Alder", StringComparison.OrdinalIgnoreCase)
                                      || aName.Contains("Palm", StringComparison.OrdinalIgnoreCase));
                    if (!isTreeName && !isExcluded)
                    {
                        for (var mi = 0; mi < mats.Length; mi++)
                        {
                            var sn = mats[mi].SourceName;
                            if (sn.Contains("Tree", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Pine", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Alder", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Oak", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Conifer", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                || sn.Contains("Cypress", StringComparison.OrdinalIgnoreCase))
                            {
                                isTreeName = true;
                                break;
                            }
                        }
                    }
                    if (isTreeName)
                    {
                        treeDiagNameHits++;
                        var wp = wm.Row3.Xyz;
                        var dedupKey = ((int)MathF.Floor(wp.X * 0.5f), (int)MathF.Floor(wp.Z * 0.5f));
                        var bb = smr.BoundingBox;
                        var sx = wm.Row0.Xyz.Length;
                        var sy = wm.Row1.Xyz.Length;
                        var sz = wm.Row2.Xyz.Length;
                        var hM = MathF.Abs(bb.Max.Z - bb.Min.Z) * 0.01f * sy;
                        var rM = 0.5f * MathF.Max(MathF.Abs(bb.Max.X - bb.Min.X) * sx, MathF.Abs(bb.Max.Y - bb.Min.Y) * sz) * 0.01f;
                        if (treeDiagSample.Length == 0)
                            treeDiagSample = $"name={aName} hM={hM:0.00} rM={rM:0.00} bbZ={bb.Max.Z - bb.Min.Z:0.0} bbX={bb.Max.X - bb.Min.X:0.0} scale=({sx:0.00},{sy:0.00},{sz:0.00})";
                        if (hM >= 2.2f && rM >= 1.2f && seenTreeCells.Add(dedupKey))
                        {
                            treeDiagSizeHits++;
                            Vector3 leafTint = Vector3.One;
                            var foundTint = false;
                            var hintName = aName;
                            for (var mi = 0; mi < mats.Length; mi++)
                            {
                                var m = mats[mi];
                                if (!m.IsMasked || m.IsOpaqueBarkOrTrunk || m.IsImpostor) continue;
                                hintName = m.SourceName;
                                var bt = m.BaseColorTint;
                                if ((bt - Vector3.One).LengthSquared > 0.04f && (bt.X + bt.Y + bt.Z) > 0.25f)
                                {
                                    leafTint = new Vector3(Math.Clamp(bt.X, 0.1f, 1f), Math.Clamp(bt.Y, 0.1f, 1f), Math.Clamp(bt.Z, 0.1f, 1f));
                                    foundTint = true;
                                    break;
                                }
                            }
                            if (!foundTint)
                            {
                                if (hintName.Contains("Cherry", StringComparison.OrdinalIgnoreCase) || hintName.Contains("Sakura", StringComparison.OrdinalIgnoreCase))
                                    leafTint = new Vector3(0.90f, 0.54f, 0.72f);
                                else if (hintName.Contains("_CS", StringComparison.OrdinalIgnoreCase) || hintName.Contains("Fall", StringComparison.OrdinalIgnoreCase) || hintName.Contains("Autumn", StringComparison.OrdinalIgnoreCase))
                                    leafTint = new Vector3(0.76f, 0.42f, 0.14f);
                                else if (hintName.Contains("Pine", StringComparison.OrdinalIgnoreCase) || hintName.Contains("Conifer", StringComparison.OrdinalIgnoreCase) || hintName.Contains("Cypress", StringComparison.OrdinalIgnoreCase))
                                    leafTint = new Vector3(0.24f, 0.44f, 0.14f);
                                else
                                    leafTint = new Vector3(0.38f, 0.58f, 0.18f);
                            }
                            trees.Add(new FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TreeDropSource(wp, Math.Clamp(rM, 2.0f, 10.5f), leafTint));
                        }
                    }
                }

                var isMossy = false;
                var isRvtRock = false;
                var suppressGrass = false;
                for (var mi = 0; mi < mats.Length; mi++)
                {
                    var m = mats[mi];
                    if (m.IsMossyCover) isMossy = true;
                    if (m.IsTerrainRock) isRvtRock = true;
                    if (m.SuppressRvtGrass) suppressGrass = true;
                }
                if (!isMossy && (!isRvtRock || suppressGrass)) continue;

                var srcGeom = baseGeom.FarLodGeometry?.RvtSurfacePositions is not null ? baseGeom.FarLodGeometry
                    : baseGeom.MidLodGeometry?.RvtSurfacePositions is not null ? baseGeom.MidLodGeometry
                    : baseGeom.RvtSurfacePositions is not null ? baseGeom
                    : null;
                if (srcGeom?.RvtSurfacePositions is { Length: >= 3 } pos && srcGeom.RvtSurfaceIndices is { Length: >= 3 } inds)
                {
                    targets.Add(new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.RvtSurfaceTarget(
                        pos, inds, wm, isMossy));
                }
            }

            var diag = $"nameHits={treeDiagNameHits} sizeHits={treeDiagSizeHits} trees={trees.Count} leafLayer={activeLeafLayer is not null} sample=[{treeDiagSample}]";
            return (grid, targets, trees, diag);
        });
        LastTreeLeafDiag = treeDiag;
        Log.Information("[SCATTER] TreeLeafDiag: {Diag}", LastTreeLeafDiag);

        var buckets = rvtTargets.Count > 0
            ? await Task.Run(() => FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.GenerateRvtSurfaceFoliageBuckets(
                rvtTargets, rvtParams, rvtRotate, isDelilah, baseWaterY, hasActiveRvtMap, occGrid))
            : [];
        var leafBuckets = (activeLeafLayer is not null && heightSampler is not null && treeSources.Count > 0)
            ? await Task.Run(() => FortnitePorting.Rendering.Renderers.GroundScatterRenderer.GenerateTreeLeafScatterBuckets(
                treeSources, heightSampler, baseWaterY, occGrid))
            : [];

        var uploadTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                if (_rvtFoliageRoot is not null && PreviewRoot is not null)
                {
                    PreviewRoot.Children.Remove(_rvtFoliageRoot);
                    DestroyActorTree(_rvtFoliageRoot);
                    _rvtFoliageRoot = null;
                }
                if (_treeLeafScatterRoot is not null && PreviewRoot is not null)
                {
                    PreviewRoot.Children.Remove(_treeLeafScatterRoot);
                    DestroyActorTree(_treeLeafScatterRoot);
                    _treeLeafScatterRoot = null;
                }
                if (buckets.Count > 0 && PreviewRoot is not null)
                {
                    var rvtRoot = new Actor("RvtSurfaceFoliageRoot");
                    var totalRvtTufts = 0;
                    for (var i = 0; i < buckets.Count; i++)
                    {
                        var b = buckets[i];
                        var folActor = new Actor($"RvtFoliage_{i}");
                        folActor.Components.Add(new MeshComponent(new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer(b, isRvtSurfaceFoliage: true)));
                        rvtRoot.Children.Add(folActor);
                        totalRvtTufts += b.Instances.Length;
                    }
                    _rvtFoliageRoot = rvtRoot;
                    PreviewRoot.Children.Add(rvtRoot);
                    Log.Information("3D Viewer generated {Tufts:N0} RVT rock/turtle surface grass tufts across {Meshes} RVT meshes ({Buckets} buckets)",
                        totalRvtTufts, rvtTargets.Count, buckets.Count);
                }
                if (activeLeafLayer is not null && leafBuckets.Count > 0 && PreviewRoot is not null)
                {
                    var leafRoot = new Actor("TreeLeafScatterRoot");
                    var totalLeaves = 0;
                    for (var i = 0; i < leafBuckets.Count; i++)
                    {
                        var lb = leafBuckets[i];
                        var leafActor = new Actor($"TreeLeaves_{i}");
                        leafActor.Components.Add(new MeshComponent(new FortnitePorting.Rendering.Renderers.GroundScatterRenderer(activeLeafLayer, lb)));
                        leafRoot.Children.Add(leafActor);
                        totalLeaves += lb.Instances.Length;
                    }
                    _treeLeafScatterRoot = leafRoot;
                    PreviewRoot.Children.Add(leafRoot);
                    Log.Information("3D Viewer generated {Leaves:N0} biome-tinted fallen leaf clusters under {Trees} trees ({Buckets} buckets)",
                        totalLeaves, treeSources.Count, leafBuckets.Count);
                }
                Scene?.ActorManager.GetSystem<MeshRenderSystem>()?.MarkAuxDirty();
                uploadTcs.TrySetResult();
            }
            catch (Exception ex)
            {
                uploadTcs.TrySetException(ex);
            }
        });
        await uploadTcs.Task;
    }

    [RelayCommand]
    private void RebuildTerrainGrass()
    {
        if (HasMapTerrainSource && !IsLoadingTerrain)
            LoadMapTerrain();
    }

    partial void OnSelectedTerrainQualityChanged(TerrainQualityOption value)
    {
        if (ShowTerrain && !_suppressTerrainToggle && !IsLoadingTerrain)
            LoadMapTerrain();
    }

    partial void OnUseTerrainMinimapChanged(bool value)
    {
        if (ShowTerrain && !_suppressTerrainToggle && !IsLoadingTerrain)
            LoadMapTerrain();
    }

    partial void OnFacialAnimationsChanged(bool value)
    {
        SyncRenderSettingsToScene();
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (skel.HasAnimation)
                    skel.Seek(skel.Time);
                else if (skel.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent skComp)
                    skComp.Renderer.Pose.EvaluateIdleFacial();
            }
        });
    }

    partial void OnEnableDynamicBonesChanged(bool value)
    {
        SyncRenderSettingsToScene();
        if (!value)
        {
            Context?.EnqueueCommand(() =>
            {
                foreach (var skel in _skeletalActors)
                {
                    if (skel.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent skComp)
                        skComp.Renderer.Pose.DynamicBones.Reset();
                }
            });
        }
    }

    partial void OnDynamicBonesStrengthChanged(float value) => SyncRenderSettingsToScene();

    partial void OnEnableCharacterDragChanged(bool value)
    {
        var meshSys = Scene?.ActorManager.GetSystem<MeshRenderSystem>();
        var hasSelectedObj = meshSys is { SelectedInspectEntryIndex: >= 0 };
        // Keep selected object alive when entering Drag Mode so user can drag the inspected prop without touching the skin!
        if (value && EnableObjectInspect && !hasSelectedObj)
            EnableObjectInspect = false;
        SyncRenderSettingsToScene();
    }

    partial void OnEnableObjectInspectChanged(bool value)
    {
        if (value && EnableCharacterDrag)
            EnableCharacterDrag = false;
        if (!value)
        {
            InspectedObjectText = string.Empty;
            HasInspectedObject = false;
            Context?.EnqueueCommand(() => Scene?.ActorManager.GetSystem<MeshRenderSystem>()?.ClearInspectSelection());
        }
        SyncRenderSettingsToScene();
    }


    private void UnloadMapTerrain()
    {
        Context?.EnqueueCommand(() =>
        {
            if (_terrainRoot is not null && PreviewRoot is not null)
            {
                PreviewRoot.Children.Remove(_terrainRoot);
                DestroyActorTree(_terrainRoot);
                _terrainRoot = null;
            }
            if (_rvtFoliageRoot is not null && PreviewRoot is not null)
            {
                PreviewRoot.Children.Remove(_rvtFoliageRoot);
                DestroyActorTree(_rvtFoliageRoot);
                _rvtFoliageRoot = null;
            }
            if (_treeLeafScatterRoot is not null && PreviewRoot is not null)
            {
                PreviewRoot.Children.Remove(_treeLeafScatterRoot);
                DestroyActorTree(_treeLeafScatterRoot);
                _treeLeafScatterRoot = null;
            }
        });
    }

    private string? _cachedTerrainMapPath;
    private List<(ALandscapeProxy Proxy, FTransform Transform)>? _cachedTerrainProxies;
    private List<UObject>? _cachedMeshPartitionWorlds;
    private List<(UObject WaterBody, FTransform Transform)>? _cachedTerrainWaterBodies;
    private List<(UObject WaterBody, FTransform Transform)>? _cachedTerrainOceanBodies;
    private float? _cachedDetectedWaterY;
    private UTexture2D? _cachedMinimapAsset;
    private UTexture2D? _cachedRealGrassAsset;
    private UTexture2D? _cachedRealGravelAsset;
    private UTexture2D? _cachedRealSandAsset;
    private UTexture2D? _cachedRealMudAsset;
    private UTexture2D? _cachedRealCherryAsset;
    private UTexture2D? _cachedRealVolcanoAsset;
    private UTexture2D? _cachedRealNoiseAsset;
    private UTexture2D? _cachedRealDesertCliffAsset;
    private UTexture2D? _cachedRealCliffNormalAsset;
    private UTexture2D? _cachedBiomeMaskAsset;
    private UTexture2D? _cachedBiomeColorMapAsset;
    private UTexture2D? _cachedFarmColorProjAsset;
    private UTexture2D? _cachedFarmWheatAsset;
    private UTexture2D? _cachedFarmWheatNormAsset;
    private UTexture2D? _cachedFarmCropDetailAsset;
    private FortnitePorting.Rendering.Data.Textures.Texture2D? _cleanedFieldGuideTex;
    private FortnitePorting.Rendering.Data.Textures.Texture2D? _cleanedFarmColorProjTex;
    private UTexture2D? _cachedWaterNormalAsset;
    private UTexture2D? _cachedWaterFoamAsset;
    private UTexture2D? _cachedFoliageGrassAsset;
    private UStaticMesh? _cachedGameGrassMesh;
    private UStaticMesh? _cachedAccentGrassMesh;
    private UTexture2D? _cachedGrassAlphaTex;
    private int _cachedLgtVarietyCount;
    private Vector4 _cachedRvtWorldBounds;
    private int _cachedBiomeMaskMode;
    private Vector4 _cachedTerrainBiomeFlags;
    private Vector3 _cachedTerrainGrassColor = new(0.33f, 0.56f, 0.20f);
    private Vector3 _cachedTerrainGravelColor = new(0.47f, 0.43f, 0.35f);
    private Vector3 _cachedTerrainSandColor = new(0.68f, 0.58f, 0.40f);
    private Vector3 _cachedTerrainMudColor = new(0.38f, 0.30f, 0.22f);
    private Vector3 _cachedTerrainAsphaltColor = new(0.24f, 0.24f, 0.22f);
    private Vector3 _cachedTerrainSlurpGrassColor = new(0.11f, 0.38f, 0.30f);
    private Vector3 _cachedTerrainSlurpGlowColor = new(0.16f, 0.72f, 0.86f);
    private Vector3 _cachedTerrainFarmlandColor = new(0.68f, 0.54f, 0.22f);
    private Vector3 _cachedTerrainBlueBellColor = new(0.22f, 0.52f, 0.94f);
    private Vector3 _cachedTerrainSnowColor = new(0.84f, 0.89f, 0.96f);
    private Vector3 _cachedTerrainBiomeAColor = new(0.46f, 0.54f, 0.18f);
    private Vector3 _cachedTerrainBiomeBColor = new(0.30f, 0.44f, 0.16f);
    private Vector3 _cachedTerrainBiomeCColor = new(0.29f, 0.50f, 0.34f);
    private Vector3 _cachedTerrainAutumnColor = new(0.38f, 0.44f, 0.16f);
    private Vector3 _cachedTerrainCoastalColor = new(0.38f, 0.60f, 0.20f);
    private Vector3 _cachedTerrainBorealColor = new(0.20f, 0.35f, 0.14f);
    private Vector3 _cachedTerrainYellowColor = new(0.64f, 0.44f, 0.18f);
    private Vector3 _cachedTerrainGravelTexAvg = new(0.55f, 0.52f, 0.48f);
    private Vector3 _cachedTerrainSandTexAvg = new(0.70f, 0.66f, 0.58f);

    private void ClearTerrainMetadataCache()
    {
        _cachedTerrainMapPath = null;
        _cachedTerrainProxies = null;
        _cachedMeshPartitionWorlds = null;
        _cachedTerrainWaterBodies = null;
        _cachedTerrainOceanBodies = null;
        _cachedDetectedWaterY = null;
        _cachedMinimapAsset = null;
        _cachedRealGrassAsset = null;
        _cachedRealGravelAsset = null;
        _cachedRealSandAsset = null;
        _cachedRealMudAsset = null;
        _cachedRealCherryAsset = null;
        _cachedRealVolcanoAsset = null;
        _cachedRealNoiseAsset = null;
        _cachedRealDesertCliffAsset = null;
        _cachedRealCliffNormalAsset = null;
        _cachedBiomeMaskAsset = null;
        _cachedBiomeColorMapAsset = null;
        _cachedFarmColorProjAsset = null;
        _cachedFarmWheatAsset = null;
        _cachedFarmWheatNormAsset = null;
        _cachedFarmCropDetailAsset = null;
        _cleanedFieldGuideTex?.Delete();
        _cleanedFieldGuideTex = null;
        _cleanedFarmColorProjTex?.Delete();
        _cleanedFarmColorProjTex = null;
        _cachedWaterNormalAsset = null;
        _cachedWaterFoamAsset = null;
        _cachedFoliageGrassAsset = null;
        _cachedGameGrassMesh = null;
        _cachedAccentGrassMesh = null;
        _cachedGrassAlphaTex = null;
        _cachedLgtVarietyCount = 0;
        _cachedRvtWorldBounds = Vector4.Zero;
        _cachedBiomeMaskMode = 0;
        _cachedTerrainBiomeFlags = Vector4.Zero;
        _cachedTerrainGrassColor = new(0.33f, 0.56f, 0.20f);
        _cachedTerrainGravelColor = new(0.47f, 0.43f, 0.35f);
        _cachedTerrainSandColor = new(0.68f, 0.58f, 0.40f);
        _cachedTerrainMudColor = new(0.38f, 0.30f, 0.22f);
        _cachedTerrainAsphaltColor = new(0.24f, 0.24f, 0.22f);
        _cachedTerrainSlurpGrassColor = new(0.11f, 0.38f, 0.30f);
        _cachedTerrainSlurpGlowColor = new(0.16f, 0.72f, 0.86f);
        _cachedTerrainFarmlandColor = new(0.68f, 0.54f, 0.22f);
        _cachedTerrainBlueBellColor = new(0.22f, 0.52f, 0.94f);
        _cachedTerrainSnowColor = new(0.84f, 0.89f, 0.96f);
        _cachedTerrainBiomeAColor = new(0.46f, 0.54f, 0.18f);
        _cachedTerrainBiomeBColor = new(0.30f, 0.44f, 0.16f);
        _cachedTerrainBiomeCColor = new(0.29f, 0.50f, 0.34f);
        _cachedTerrainAutumnColor = new(0.38f, 0.44f, 0.16f);
        _cachedTerrainCoastalColor = new(0.38f, 0.60f, 0.20f);
        _cachedTerrainBorealColor = new(0.20f, 0.35f, 0.14f);
        _cachedTerrainYellowColor = new(0.64f, 0.44f, 0.18f);
        _cachedTerrainGravelTexAvg = new(0.55f, 0.52f, 0.48f);
        _cachedTerrainSandTexAvg = new(0.70f, 0.66f, 0.58f);
        CUE4Parse_Conversion.Dto.LandscapeMipCache.Clear();
    }

    private void LoadMapTerrain()
    {
        var mapInfo = _currentMapInfo;
        var mapPath = mapInfo?.MapPath;
        if (string.IsNullOrWhiteSpace(mapPath) || _ueParse.Provider is null) return;

        var mipLevel = SelectedTerrainQuality?.MipLevel ?? 3;
        var useMinimap = UseTerrainMinimap && !string.IsNullOrWhiteSpace(mapInfo?.MinimapPath) && !mapInfo!.IsNonDisplay;

        IsLoadingTerrain = true;
        TaskService.Run(async () =>
        {
            await _glHeavyLoadGate.WaitAsync();
            var terrainSw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                List<(ALandscapeProxy Proxy, FTransform Transform)> proxies;
                List<UObject> meshPartitionWorlds = [];
                List<(UObject WaterBody, FTransform Transform)> waterBodies;
                List<(UObject WaterBody, FTransform Transform)> oceanBodies;
                float? detectedWaterY;
                UTexture2D? minimapAsset;
                UTexture2D? realGrassAsset;
                UTexture2D? realGravelAsset;
                UTexture2D? realSandAsset;
                UTexture2D? realMudAsset;
                UTexture2D? realCherryAsset;
                UTexture2D? realVolcanoAsset;
                UTexture2D? realNoiseAsset;
                UTexture2D? realDesertCliffAsset;
                UTexture2D? realCliffNormalAsset;
                UTexture2D? biomeMaskAsset;
                UTexture2D? biomeColorMapAsset = null;
                UTexture2D? farmColorProjAsset = null;
                UTexture2D? masterFarmlandAsset = null;
                UTexture2D? masterFarmlandNormAsset = null;
                UTexture2D? farmCropDetailAsset = null;
                UTexture2D? waterNormalAsset;
                UTexture2D? waterFoamAsset;
                UTexture2D? foliageGrassAsset;
                UStaticMesh? gameGrassMesh;
                UStaticMesh? accentGrassMesh = null;
                UTexture2D? grassAlphaTex = null;
                int lgtVarietyCount = 0;
                Vector4 rvtWorldBounds = Vector4.Zero;
                int biomeMaskMode = 0;
                Vector4 terrainBiomeFlags = Vector4.Zero;
                Vector3 terrainGrassColor = new(0.33f, 0.56f, 0.20f);
                Vector3 terrainGravelColor = new(0.47f, 0.43f, 0.35f);
                Vector3 terrainSandColor = new(0.68f, 0.58f, 0.40f);
                Vector3 terrainMudColor = new(0.38f, 0.30f, 0.22f);
                Vector3 terrainAsphaltColor = new(0.24f, 0.24f, 0.22f);
                Vector3 terrainSlurpGrassColor = new(0.11f, 0.38f, 0.30f);
                Vector3 terrainSlurpGlowColor = new(0.16f, 0.72f, 0.86f);
                Vector3 terrainFarmlandColor = new(0.68f, 0.54f, 0.22f);
                Vector3 terrainBlueBellColor = new(0.22f, 0.52f, 0.94f);
                Vector3 terrainSnowColor = new(0.84f, 0.89f, 0.96f);
                Vector3 terrainBiomeAColor = new(0.46f, 0.54f, 0.18f);
                Vector3 terrainBiomeBColor = new(0.30f, 0.44f, 0.16f);
                Vector3 terrainBiomeCColor = new(0.29f, 0.50f, 0.34f);
                Vector3 terrainAutumnColor = new(0.38f, 0.44f, 0.16f);
                Vector3 terrainCoastalColor = new(0.38f, 0.60f, 0.20f);
                Vector3 terrainBorealColor = new(0.20f, 0.35f, 0.14f);
                Vector3 terrainYellowColor = new(0.64f, 0.44f, 0.18f);
                Vector3 terrainGravelTexAvg = new(0.55f, 0.52f, 0.48f);
                Vector3 terrainSandTexAvg = new(0.70f, 0.66f, 0.58f);

                if (string.Equals(_cachedTerrainMapPath, mapPath, StringComparison.OrdinalIgnoreCase)
                    && _cachedTerrainProxies is not null)
                {
                    proxies = _cachedTerrainProxies;
                    meshPartitionWorlds = _cachedMeshPartitionWorlds ?? [];
                    waterBodies = _cachedTerrainWaterBodies ?? [];
                    oceanBodies = _cachedTerrainOceanBodies ?? [];
                    detectedWaterY = _cachedDetectedWaterY;
                    minimapAsset = _cachedMinimapAsset;
                    realGrassAsset = _cachedRealGrassAsset;
                    realGravelAsset = _cachedRealGravelAsset;
                    realSandAsset = _cachedRealSandAsset;
                    realMudAsset = _cachedRealMudAsset;
                    realCherryAsset = _cachedRealCherryAsset;
                    realVolcanoAsset = _cachedRealVolcanoAsset;
                    realNoiseAsset = _cachedRealNoiseAsset;
                    realDesertCliffAsset = _cachedRealDesertCliffAsset;
                    realCliffNormalAsset = _cachedRealCliffNormalAsset;
                    biomeMaskAsset = _cachedBiomeMaskAsset;
                    biomeColorMapAsset = _cachedBiomeColorMapAsset;
                    farmColorProjAsset = _cachedFarmColorProjAsset;
                    masterFarmlandAsset = _cachedFarmWheatAsset;
                    masterFarmlandNormAsset = _cachedFarmWheatNormAsset;
                    farmCropDetailAsset = _cachedFarmCropDetailAsset;
                    waterNormalAsset = _cachedWaterNormalAsset;
                    waterFoamAsset = _cachedWaterFoamAsset;
                    foliageGrassAsset = _cachedFoliageGrassAsset;
                    gameGrassMesh = _cachedGameGrassMesh;
                    accentGrassMesh = _cachedAccentGrassMesh;
                    grassAlphaTex = _cachedGrassAlphaTex;
                    lgtVarietyCount = _cachedLgtVarietyCount;
                    rvtWorldBounds = _cachedRvtWorldBounds;
                    biomeMaskMode = _cachedBiomeMaskMode;
                    terrainBiomeFlags = _cachedTerrainBiomeFlags;
                    terrainGrassColor = _cachedTerrainGrassColor;
                    terrainGravelColor = _cachedTerrainGravelColor;
                    terrainSandColor = _cachedTerrainSandColor;
                    terrainMudColor = _cachedTerrainMudColor;
                    terrainAsphaltColor = _cachedTerrainAsphaltColor;
                    terrainSlurpGrassColor = _cachedTerrainSlurpGrassColor;
                    terrainSlurpGlowColor = _cachedTerrainSlurpGlowColor;
                    terrainFarmlandColor = _cachedTerrainFarmlandColor;
                    terrainBlueBellColor = _cachedTerrainBlueBellColor;
                    terrainSnowColor = _cachedTerrainSnowColor;
                    terrainBiomeAColor = _cachedTerrainBiomeAColor;
                    terrainBiomeBColor = _cachedTerrainBiomeBColor;
                    terrainBiomeCColor = _cachedTerrainBiomeCColor;
                    terrainAutumnColor = _cachedTerrainAutumnColor;
                    terrainCoastalColor = _cachedTerrainCoastalColor;
                    terrainBorealColor = _cachedTerrainBorealColor;
                    terrainYellowColor = _cachedTerrainYellowColor;
                    terrainGravelTexAvg = _cachedTerrainGravelTexAvg;
                    terrainSandTexAvg = _cachedTerrainSandTexAvg;
                }
                else
                {
                    var world = await _ueParse.Provider.SafeLoadPackageObjectAsync<UWorld>(mapPath);
                    var level = world?.PersistentLevel.Load<ULevel>();
                    if (level is null)
                    {
                        TaskService.PostDispatcher(() =>
                        {
                            IsLoadingTerrain = false;
                            _suppressTerrainToggle = true;
                            ShowTerrain = false;
                            _suppressTerrainToggle = false;
                        });
                        return;
                    }

                    // Single pass over Provider.Files.Keys for all terrain textures, BiomeMask, and external WaterBody actors
                    var mapFolder = mapPath.Contains('/') ? mapPath[..mapPath.LastIndexOf('/')] : "";
                    var mapKey = mapPath.Contains('/') ? mapPath[(mapPath.LastIndexOf('/') + 1)..] : mapPath;
                    var prefix = mapKey.Contains('_') ? mapKey[..mapKey.IndexOf('_')] : mapKey;
                    var extPrefix = $"{mapFolder}/__ExternalActors__/{mapKey}/";

                    var grassCandidates = new List<string>(8);
                    var gravelCandidates = new List<string>(8);
                    var sandCandidates = new List<string>(8);
                    var mudCandidates = new List<string>(8);
                    var cherryCandidates = new List<string>(4);
                    var volcanoCandidates = new List<string>(4);
                    var noiseCandidates = new List<string>(4);
                    var desertCliffCandidates = new List<string>(4);
                    var cliffNormalCandidates = new List<string>(4);
                    var waterNormalCandidates = new List<string>(8);
                    var waterFoamCandidates = new List<string>(4);
                    var grassMeshCandidates = new List<string>(4);
                    string? biomeFile = null;
                    string? biomeGrassKey = null;
                    var externalWaterFiles = new List<global::CUE4Parse.FileProvider.Objects.GameFile>(4);

                    var mapLandscapeMatPaths = new List<string>(12);
                    var mapLgtPaths = new List<string>(8);

                    // Single pass over Provider.Files for BiomeMask, BiomeGrass01, Cherry/Volcano, Landscape materials, LGT_* GrassTypes & external WaterBody actors
                    foreach (var (k, file) in _ueParse.Provider.Files)
                    {
                        var matchesPrefix = !string.IsNullOrWhiteSpace(prefix) && k.Contains(prefix, StringComparison.OrdinalIgnoreCase);
                        var isUasset = k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase);
                        if (matchesPrefix && isUasset)
                        {
                            if (biomeFile is null
                                && k.Contains("/T_", StringComparison.OrdinalIgnoreCase)
                                && k.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase))
                            {
                                biomeFile = k;
                            }
                            if (biomeGrassKey is null
                                && (k.EndsWith($"T_{prefix}BiomeGrass01.uasset", StringComparison.OrdinalIgnoreCase)
                                    || k.EndsWith($"T_{prefix}_BiomeGrass01.uasset", StringComparison.OrdinalIgnoreCase)))
                            {
                                biomeGrassKey = k;
                            }
                            if (cherryCandidates.Count < 2
                                && (k.Contains("CherryBlossom", StringComparison.OrdinalIgnoreCase) || k.Contains("Sakura", StringComparison.OrdinalIgnoreCase))
                                && k.EndsWith("_D.uasset", StringComparison.OrdinalIgnoreCase))
                            {
                                cherryCandidates.Add(k);
                            }
                            else if (volcanoCandidates.Count < 2
                                && (k.Contains("BlackSand", StringComparison.OrdinalIgnoreCase) || k.Contains("Volcan", StringComparison.OrdinalIgnoreCase))
                                && (k.EndsWith("_D.uasset", StringComparison.OrdinalIgnoreCase) || k.Contains("RockDiffuse", StringComparison.OrdinalIgnoreCase)))
                            {
                                volcanoCandidates.Add(k);
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(prefix)
                            && k.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                            && k.Contains("/LGT_", StringComparison.OrdinalIgnoreCase)
                            && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                        {
                            var lgtFileName = Path.GetFileNameWithoutExtension(k);
                            var isMainGrassLgt = lgtFileName.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Flower", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("ForestFloor", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Starter", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Seaweed", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Scree", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Gravel", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Pebble", StringComparison.OrdinalIgnoreCase)
                                                 && !lgtFileName.Contains("Rock", StringComparison.OrdinalIgnoreCase);
                            if (isMainGrassLgt)
                                mapLgtPaths.Insert(0, k);
                        }

                        if (mapLandscapeMatPaths.Count < 12
                            && !string.IsNullOrWhiteSpace(prefix)
                            && k.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("_LS_", StringComparison.OrdinalIgnoreCase) || k.Contains("Landscape", StringComparison.OrdinalIgnoreCase))
                            && k.Contains("/MI_", StringComparison.OrdinalIgnoreCase)
                            && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                        {
                            mapLandscapeMatPaths.Add(k);
                        }

                        if (externalWaterFiles.Count < 64
                            && k.StartsWith(extPrefix, StringComparison.OrdinalIgnoreCase)
                            && k.Contains("Water", StringComparison.OrdinalIgnoreCase))
                        {
                            externalWaterFiles.Add(file);
                        }

                        if (waterNormalCandidates.Count < 6
                            && k.Contains("/Water/", StringComparison.OrdinalIgnoreCase)
                            && (k.Contains("Water", StringComparison.OrdinalIgnoreCase) || k.Contains("Wave", StringComparison.OrdinalIgnoreCase) || k.Contains("Ocean", StringComparison.OrdinalIgnoreCase))
                            && (k.EndsWith("_N.uasset", StringComparison.OrdinalIgnoreCase) || k.EndsWith("_Normal.uasset", StringComparison.OrdinalIgnoreCase) || k.Contains("TilingNormal", StringComparison.OrdinalIgnoreCase))
                            && !k.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Splash", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Foam", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Cooler", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Bottle", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Tower", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Melon", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Gun", StringComparison.OrdinalIgnoreCase))
                        {
                            waterNormalCandidates.Add(k);
                        }

                        var isCurrentMapAsset = !string.IsNullOrWhiteSpace(prefix)
                                                && k.Contains(prefix, StringComparison.OrdinalIgnoreCase);

                        if ((k.Contains("Landscape", StringComparison.OrdinalIgnoreCase) || k.Contains("/Terrain/", StringComparison.OrdinalIgnoreCase))
                            && (k.EndsWith("_D.uasset", StringComparison.OrdinalIgnoreCase)
                                || k.EndsWith("_BC.uasset", StringComparison.OrdinalIgnoreCase)
                                || k.EndsWith("_Diffuse.uasset", StringComparison.OrdinalIgnoreCase))
                            && !k.Contains("Normal", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                            && !k.Contains("Alien", StringComparison.OrdinalIgnoreCase))
                        {
                            static void AddPrioritized(List<string> list, string path, bool prioritize)
                            {
                                if (prioritize)
                                {
                                    // Never starve current-map assets behind 10 unrelated maps
                                    if (list.Count >= 10)
                                        list.RemoveAt(list.Count - 1);
                                    list.Insert(0, path);
                                }
                                else if (list.Count < 10)
                                {
                                    list.Add(path);
                                }
                            }

                            var isCliffOrRock = k.Contains("Cliff", StringComparison.OrdinalIgnoreCase) || k.Contains("Rock", StringComparison.OrdinalIgnoreCase);
                            if (!isCliffOrRock && (k.Contains("Grass", StringComparison.OrdinalIgnoreCase) || k.Contains("Moss", StringComparison.OrdinalIgnoreCase) || k.Contains("Meadow", StringComparison.OrdinalIgnoreCase) || k.Contains("ForestFloor", StringComparison.OrdinalIgnoreCase)))
                                AddPrioritized(grassCandidates, k, isCurrentMapAsset);
                            else if (!isCliffOrRock && (k.Contains("Gravel", StringComparison.OrdinalIgnoreCase) || k.Contains("Scree", StringComparison.OrdinalIgnoreCase) || k.Contains("Path", StringComparison.OrdinalIgnoreCase) || k.Contains("Trail", StringComparison.OrdinalIgnoreCase) || k.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)))
                                AddPrioritized(gravelCandidates, k, isCurrentMapAsset);
                            else if (!isCliffOrRock && (k.Contains("Sand", StringComparison.OrdinalIgnoreCase) || k.Contains("Beach", StringComparison.OrdinalIgnoreCase) || k.Contains("Desert", StringComparison.OrdinalIgnoreCase)))
                                AddPrioritized(sandCandidates, k, isCurrentMapAsset);
                            else if (isCliffOrRock || k.Contains("Mud", StringComparison.OrdinalIgnoreCase) || k.Contains("Soil", StringComparison.OrdinalIgnoreCase))
                                AddPrioritized(mudCandidates, k, isCurrentMapAsset);
                        }
                    }

                    // Append reliable shared Fortnite fallback terrain textures AFTER map-specific candidates
                    void TryFallback(List<string> list, string assetPath)
                    {
                        if (_ueParse.Provider.Files.ContainsKey(assetPath) && !list.Contains(assetPath))
                            list.Add(assetPath);
                    }

                    TryFallback(grassCandidates, "FortniteGame/Content/Environments/GlobalTextures/T_Hermes_MossyGround_01_D.uasset");
                    TryFallback(grassCandidates, "FortniteGame/Plugins/GameFeatures/Hermes/Content/Terrain/Textures/T_Hermes_ForestFloor_A_D.uasset");
                    TryFallback(gravelCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Textures/T_Hera_Scree_A_D.uasset");
                    TryFallback(sandCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Textures/T_Hera_Sand_A_D.uasset");
                    TryFallback(sandCandidates, "FortniteGame/Content/Environments/Artemis/Sets/Terrain/Textures/T_Artemis_Desert_SandWavy_02_D.uasset");
                    TryFallback(mudCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Cliffs/Textures/T_Hera_Grasslands_Cliffs_A_D.uasset");
                    TryFallback(mudCandidates, "FortniteGame/Plugins/GameFeatures/Hermes/Content/Terrain/Textures/T_Hermes_Cliff_Default_A_D.uasset");
                    TryFallback(cliffNormalCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Cliffs/Textures/T_Hera_Grasslands_Cliffs_A_N.uasset");
                    TryFallback(cliffNormalCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Cliffs/Textures/T_Hera_Desert_Cliffs_A_N.uasset");
                    // Cherry/Volcano candidates already gathered in the single Provider.Files pass above.
                    TryFallback(noiseCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Textures/T_Hera_Scree_A_N.uasset");
                    TryFallback(noiseCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Textures/T_Hera_Sand_A_N.uasset");
                    TryFallback(noiseCandidates, "FortniteGame/Content/Environments/GlobalTextures/T_Hermes_MossyGround_01_N.uasset");
                    TryFallback(noiseCandidates, "FortniteGame/Plugins/GameFeatures/Hermes/Content/Terrain/Textures/T_Hermes_ForestFloor_A_N.uasset");
                    TryFallback(desertCliffCandidates, "FortniteGame/Plugins/GameFeatures/Hera/Content/Terrain/Cliffs/Textures/T_Hera_Desert_Cliffs_A_D.uasset");
                    TryFallback(waterNormalCandidates, "Engine/Plugins/Experimental/Water/Content/Textures/Normals/T_Water_TilingNormal_With_Height_02_Softened.uasset");
                    TryFallback(waterNormalCandidates, "Engine/Plugins/Experimental/Water/Content/Textures/Normals/T_Water_TilingNormal_Waves_02.uasset");
                    TryFallback(waterFoamCandidates, "Engine/Plugins/Experimental/Water/Content/Textures/Foam/T_WaterFlow_01_Foam_Tiled.uasset");
                    TryFallback(grassMeshCandidates, "FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Landscape/LandscapeGrassTypes/DelilahGrass/SM_Delilah_Grass.uasset");
                    TryFallback(grassMeshCandidates, "FortniteGame/Plugins/GameFeatures/Delilah/Content/TechArt/Vegetation/SM_Delilah_Grass.uasset");
                    TryFallback(grassMeshCandidates, "FortniteGame/Plugins/GameFeatures/Hermes/Content/Foliage/Grass/Mesh/SM_Hermes_Grass_LeafyGrass_A_A.uasset");

                    async Task<UTexture2D?> LoadFirstDiffuseAsync(List<string> candidates)
                    {
                        foreach (var match in candidates)
                        {
                            var tex = await _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(match[..^7]);
                            if (tex is not null && !FortnitePorting.Rendering.Materials.MaterialMappings.IsLikelyNonDiffuseTexture(tex))
                                return tex;
                        }
                        return null;
                    }

                    async Task<UTexture2D?> LoadFirstRawTexAsync(List<string> candidates)
                    {
                        foreach (var match in candidates)
                        {
                            var tex = await _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(match[..^7]);
                            if (tex is not null)
                                return tex;
                        }
                        return null;
                    }

                    var minimapTask = (!string.IsNullOrWhiteSpace(mapInfo?.MinimapPath) && !mapInfo!.IsNonDisplay)
                        ? _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(mapInfo.MinimapPath)
                        : Task.FromResult<UTexture2D?>(null);
                    var grassTask = LoadFirstDiffuseAsync(grassCandidates);
                    var gravelTask = LoadFirstDiffuseAsync(gravelCandidates);
                    var sandTask = LoadFirstDiffuseAsync(sandCandidates);
                    var mudTask = LoadFirstDiffuseAsync(mudCandidates);
                    var cherryTask = LoadFirstDiffuseAsync(cherryCandidates);
                    var volcanoTask = LoadFirstDiffuseAsync(volcanoCandidates);
                    var noiseTask = LoadFirstRawTexAsync(noiseCandidates);
                    var desertCliffTask = LoadFirstDiffuseAsync(desertCliffCandidates);
                    var cliffNormalTask = LoadFirstRawTexAsync(cliffNormalCandidates);
                    var waterNormalTask = LoadFirstRawTexAsync(waterNormalCandidates);
                    var waterFoamTask = LoadFirstRawTexAsync(waterFoamCandidates);
                    var gameGrassMeshTask = Task.Run(async () =>
                    {
                        UStaticMesh? primaryGrass = null;
                        UStaticMesh? secondaryAccent = null;
                        UTexture2D? primaryAlphaTex = null;
                        var seenVarietyMeshes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        static bool IsPrimaryGrassMeshName(string name) =>
                            (name.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Lawn", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Meadow", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Fern", StringComparison.OrdinalIgnoreCase))
                            && !name.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Pebble", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Scree", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Flower", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Wheat", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Clover", StringComparison.OrdinalIgnoreCase);

                        static bool IsAccentVarietyMeshName(string name) =>
                            name.Contains("Flower", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("BlueBell", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Wheat", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Clover", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Wildflower", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Pebble", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Scree", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Bush", StringComparison.OrdinalIgnoreCase);

                        // 1. Data-driven UE5 ULandscapeGrassType (LGT_*) discovery for the active map!
                        foreach (var lgtFile in mapLgtPaths)
                        {
                            try
                            {
                                var lgtObj = await _ueParse.Provider.SafeLoadPackageObjectAsync<UObject>(lgtFile[..^7]);
                                if (lgtObj is not null
                                    && lgtObj.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] varieties, "GrassVarieties")
                                    && varieties is { Length: > 0 })
                                {
                                    foreach (var v in varieties)
                                    {
                                        if (v.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("GrassMesh")?.Load<UStaticMesh>() is not { } lgtSm)
                                            continue;
                                        seenVarietyMeshes.Add(lgtSm.Name);
                                        if (primaryGrass is null && IsPrimaryGrassMeshName(lgtSm.Name))
                                        {
                                            primaryGrass = lgtSm;
                                            Log.Information("3D Viewer discovered real UE5 LGT primary grass mesh from {Lgt}: {Mesh}", lgtObj.Name, lgtSm.Name);
                                        }
                                        else if (secondaryAccent is null
                                                 && !string.Equals(lgtSm.Name, primaryGrass?.Name, StringComparison.OrdinalIgnoreCase)
                                                 && IsAccentVarietyMeshName(lgtSm.Name))
                                        {
                                            secondaryAccent = lgtSm;
                                            Log.Information("3D Viewer discovered real UE5 LGT accent variety from {Lgt}: {Mesh}", lgtObj.Name, lgtSm.Name);
                                        }
                                    }
                                }
                            }
                            catch { }
                            if (primaryGrass is not null && secondaryAccent is not null && seenVarietyMeshes.Count >= 4)
                                break;
                        }
                        // 2. Fallback to known Fortnite grass StaticMeshes if map has no LGT_* grass in its prefix folder
                        if (primaryGrass is null)
                        {
                            foreach (var gm in grassMeshCandidates)
                            {
                                var sm = await _ueParse.Provider.SafeLoadPackageObjectAsync<UStaticMesh>(gm[..^7]);
                                if (sm is not null)
                                {
                                    primaryGrass = sm;
                                    seenVarietyMeshes.Add(sm.Name);
                                    break;
                                }
                            }
                        }
                        if (primaryGrass?.Materials is { Length: > 0 } && primaryGrass.Materials[0]?.Load<UMaterialInstanceConstant>() is { } gMic)
                        {
                            foreach (var tp in gMic.TextureParameterValues)
                            {
                                var pn = tp.Name ?? string.Empty;
                                if (pn.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                                    || pn.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                                    || pn.Equals("D", StringComparison.OrdinalIgnoreCase)
                                    || pn.Contains("Opacity", StringComparison.OrdinalIgnoreCase)
                                    || pn.Contains("Alpha", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (tp.ParameterValue?.Load<UTexture2D>() is { } gTex
                                        && gTex.Format is global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_DXT5 or global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_BC7
                                        && gTex.CompressionSettings != global::CUE4Parse.UE4.Assets.Exports.Texture.TextureCompressionSettings.TC_Normalmap)
                                    {
                                        primaryAlphaTex = gTex;
                                        break;
                                    }
                                }
                            }
                        }
                        return (Primary: primaryGrass, Accent: secondaryAccent, AlphaTex: primaryAlphaTex, VarietyCount: seenVarietyMeshes.Count);
                    });
                    var foliageGrassTask = _ueParse.Provider.Files.ContainsKey("FortniteGame/Content/Packages/Fortress_Foliage/Textures/grass_fortnite_D.uasset")
                        ? _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>("FortniteGame/Content/Packages/Fortress_Foliage/Textures/grass_fortnite_D")
                        : Task.FromResult<UTexture2D?>(null);
                    var biomeTask = biomeFile is not null
                        ? _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(biomeFile[..^7])
                        : Task.FromResult<UTexture2D?>(null);

                    static bool IsOceanWaterActor(string exportType, string name) =>
                        exportType.Contains("WaterBodyOcean", StringComparison.OrdinalIgnoreCase)
                        || exportType.Contains("Waterbody_Ocean", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("WaterBodyOcean", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Waterbody_Ocean", StringComparison.OrdinalIgnoreCase);

                    static bool IsOceanEdgeActor(string exportType, string name) =>
                        exportType.Contains("LakeOceanEdge", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("LakeOceanEdge", StringComparison.OrdinalIgnoreCase);

                    static bool IsLocalWaterBodyActor(string exportType, string name) =>
                        (exportType.Contains("WaterBodyLake", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("Waterbody_Lake", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("WaterBodyRiver", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("Waterbody_River", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("WaterBodyCustom", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("Waterbody_SwimmingPool", StringComparison.OrdinalIgnoreCase)
                         || exportType.Contains("SwimmingPool", StringComparison.OrdinalIgnoreCase))
                        && !IsOceanEdgeActor(exportType, name);

                    proxies = new List<(ALandscapeProxy Proxy, FTransform Transform)>();
                    var seenProxyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    void TryAddLandscapeProxy(ALandscapeProxy proxy)
                    {
                        if (proxy.LandscapeComponents is not { Length: > 0 }) return;
                        var key = proxy.GetPathName() ?? proxy.Name;
                        if (seenProxyPaths.Add(key))
                            proxies.Add((proxy, proxy.GetAbsoluteTransformFromRootComponent()));
                    }
                    waterBodies = new List<(UObject WaterBody, FTransform Transform)>();
                    oceanBodies = new List<(UObject WaterBody, FTransform Transform)>();
                    var seenWaterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    static string MakeWaterKey(UObject wObj, FTransform wt) => wObj.Name;
                    detectedWaterY = null;
                    var largestRvtArea = 0f;
                    var worldEnvExports = new List<UObject>(16);
                    foreach (var actorPtr in level.Actors)
                    {
                        if (actorPtr is null || actorPtr.IsNull) continue;
                        var actor = actorPtr.Load();
                        if (actor is ALandscapeProxy proxy)
                        {
                            TryAddLandscapeProxy(proxy);
                        }
                        else if (actor is not null && (
                                 actor.ExportType.Contains("PostProcessVolume", StringComparison.OrdinalIgnoreCase)
                                 || actor.ExportType.Contains("ExponentialHeightFog", StringComparison.OrdinalIgnoreCase)
                                 || actor.ExportType.Contains("CameraActor", StringComparison.OrdinalIgnoreCase)
                                 || actor.ExportType.Contains("DirectionalLight", StringComparison.OrdinalIgnoreCase)
                                 || actor.ExportType.Contains("SkyLight", StringComparison.OrdinalIgnoreCase)))
                        {
                            worldEnvExports.Add(actor);
                            if (actor.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex? envCompRef, "Component") && envCompRef?.Load() is { } envComp)
                                worldEnvExports.Add(envComp);
                            if (actor.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex? fogCompRef, "HeightFogComponent") && fogCompRef?.Load() is { } fogComp)
                                worldEnvExports.Add(fogComp);
                            if (actor.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex? lightCompRef, "LightComponent") && lightCompRef?.Load() is { } lightComp)
                                worldEnvExports.Add(lightComp);
                            if (actor.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex? camCompRef, "CameraComponent") && camCompRef?.Load() is { } camComp)
                                worldEnvExports.Add(camComp);
                        }
                        else if (actor is not null && actor.ExportType.Contains("RuntimeVirtualTextureVolume", StringComparison.OrdinalIgnoreCase))
                        {
                            // Extract EXACT UE5 RuntimeVirtualTextureVolume world bounds (100% universal across all maps!)
                            var vtComp = actor.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("VirtualTextureComponent")?.Load()
                                         ?? actor.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RootComponent")?.Load();
                            if (vtComp is not null)
                            {
                                var vtLoc = vtComp.GetOrDefault<FVector>("RelativeLocation");
                                var vtScale = vtComp.GetOrDefault<FVector>("RelativeScale3D");
                                var sx = MathF.Abs(vtScale.X) * 0.01f;
                                var sz = MathF.Abs(vtScale.Y) * 0.01f;
                                var area = sx * sz;
                                if (sx > 100f && sz > 100f && area > largestRvtArea)
                                {
                                    largestRvtArea = area;
                                    rvtWorldBounds = new Vector4(vtLoc.X * 0.01f, vtLoc.Y * 0.01f, 1f / sx, 1f / sz);
                                }
                            }
                        }
                        else if (actor is not null
                                 && (actor.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase)
                                     || actor.Name.Contains("Water", StringComparison.OrdinalIgnoreCase)))
                        {
                            var isOcean = IsOceanWaterActor(actor.ExportType, actor.Name);
                            var isLocal = IsLocalWaterBodyActor(actor.ExportType, actor.Name);
                            if (!isOcean && !isLocal)
                                continue;

                            var wt = actor.GetAbsoluteTransformFromRootComponent();
                            var wy = wt.Translation.Z * 0.01f;
                            if (isLocal)
                            {
                                if (seenWaterKeys.Add(MakeWaterKey(actor, wt)))
                                    waterBodies.Add((actor, wt));
                            }
                            else if (isOcean)
                            {
                                if (seenWaterKeys.Add(MakeWaterKey(actor, wt)))
                                    oceanBodies.Add((actor, wt));
                                detectedWaterY ??= wy;
                            }
                        }
                    }

                    if (worldEnvExports.Count > 0)
                    {
                        try
                        {
                            var extractedWorldEnv = FortnitePorting.Rendering.Systems.SceneEnvironmentLoader.Extract(worldEnvExports, mapInfo?.Name ?? world!.Name);
                            if (extractedWorldEnv.HasPostProcess || extractedWorldEnv.HasHeightFog || extractedWorldEnv.Lights.Count > 0 || extractedWorldEnv.Cameras.Count > 0)
                            {
                                Scene.ActiveSceneEnvironment = extractedWorldEnv;
                                if (!string.IsNullOrWhiteSpace(extractedWorldEnv.ColorGradingLutPath))
                                {
                                    var worldLutPath = extractedWorldEnv.ColorGradingLutPath;
                                    Context?.EnqueueCommand(() =>
                                    {
                                        if (FortnitePorting.Rendering.Systems.SceneEnvironmentLoader.LoadColorGradingLut(worldLutPath))
                                            Scene.ActiveLutStrength = extractedWorldEnv.ColorGradingIntensity;
                                    });
                                }
                                var worldCubePath = extractedWorldEnv.AmbientCubemapPath ?? extractedWorldEnv.SkyLightCubemapPath;
                                if (!string.IsNullOrWhiteSpace(worldCubePath))
                                {
                                    var cubeInt = extractedWorldEnv.AmbientCubemapIntensity;
                                    Context?.EnqueueCommand(() =>
                                    {
                                        FortnitePorting.Rendering.Cache.TextureCache.PackageCubeTextureLoader ??= p => _ueParse.Provider?.SafeLoadPackageObject<UTextureCube>(p);
                                        FortnitePorting.Rendering.Systems.SceneEnvironmentLoader.LoadEnvironmentCubemap(worldCubePath, cubeInt);
                                    });
                                }
                            }
                        }
                        catch (Exception envEx)
                        {
                            Log.Debug(envEx, "[TERRAIN] Optional SceneEnvironmentLoader world extraction skipped for '{Map}'", mapInfo?.Name);
                        }
                    }

                    // Also scan StreamingLevels (e.g. Start Island / Lobby Island / sublevel terrain!) and WorldPartition RuntimeStreamingData
                    // for any ALandscapeProxy actors outside PersistentLevel.Actors, deduplicating by path!
                    var sublevelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (world!.StreamingLevels is { Length: > 0 })
                    {
                        foreach (var slLazy in world.StreamingLevels)
                        {
                            if (slLazy is null || slLazy.IsNull) continue;
                            try
                            {
                                if (slLazy.Load() is global::CUE4Parse.UE4.Assets.Exports.WorldPartition.UWorldPartitionRuntimeCell) continue;
                                var sl = slLazy.Load();
                                if (sl is null) continue;
                                if (sl.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath wa, "WorldAsset")
                                    && wa.AssetPathName.Text is { Length: > 0 } slp)
                                {
                                    sublevelPaths.Add(slp.Contains('.') ? slp[..slp.IndexOf('.')] : slp);
                                }
                            }
                            catch { }
                        }
                    }
                    try
                    {
                        // Helper matching WorldPartitionMap.cs:218-299 (works for BOTH main RuntimeHash AND external GameFeature StreamingObjects!)
                        async Task ScanRuntimeHashForLandscapeCells(UObject rtHashObj)
                        {
                            Dictionary<string, global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath>? cellLookup = null;
                            var c2sd = rtHashObj.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.UScriptMap?>("CellToStreamingData");
                            if (c2sd is not null)
                            {
                                cellLookup = new Dictionary<string, global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath>(c2sd.Properties.Count, StringComparer.Ordinal);
                                foreach (var (kp, vp) in c2sd.Properties)
                                {
                                    var kn = kp.GetValue<global::CUE4Parse.UE4.Objects.UObject.FName?>()?.Text;
                                    if (string.IsNullOrEmpty(kn)) continue;
                                    var wd = vp?.GetValue<global::CUE4Parse.UE4.Assets.Objects.FStructFallback>();
                                    if (wd?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath>("WorldAsset") is { } wa)
                                        cellLookup[kn] = wa;
                                }
                            }

                            foreach (var sd in rtHashObj.GetOrDefault("RuntimeStreamingData", Array.Empty<global::CUE4Parse.UE4.Assets.Objects.FStructFallback>()))
                            {
                                var sdName = sd.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FName?>("Name")?.Text ?? string.Empty;
                                if (sdName.Contains("Collision", StringComparison.OrdinalIgnoreCase)
                                    || sdName.Contains("Navigation", StringComparison.OrdinalIgnoreCase)
                                    || sdName.Contains("Audio", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                var sdCells = new List<(global::CUE4Parse.UE4.Objects.UObject.FPackageIndex Cell, bool AlwaysLoaded)>();
                                foreach (var c in sd.GetOrDefault("NonSpatiallyLoadedCells", Array.Empty<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex>()))
                                    sdCells.Add((c, true));
                                foreach (var c in sd.GetOrDefault("SpatiallyLoadedCells", Array.Empty<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex>()))
                                    sdCells.Add((c, false));

                                foreach (var (cellIdx, alwaysLoaded) in sdCells)
                                {
                                    var gridCell = await cellIdx.LoadAsync();
                                    if (gridCell is null) continue;
                                    var rcd = gridCell.GetOrDefault<UObject?>("RuntimeCellData");
                                    var cellGridName = rcd?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FName?>("GridName")?.Text ?? sdName;
                                    var cellHier = rcd?.GetOrDefault("HierarchicalLevel", 0) ?? 0;
                                    var isCandidate = alwaysLoaded
                                        || cellGridName.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                                        || cellGridName.Contains("Terrain", StringComparison.OrdinalIgnoreCase)
                                        || gridCell.Name.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
                                        || gridCell.Name.Contains("Start", StringComparison.OrdinalIgnoreCase)
                                        || gridCell.Name.Contains("Spawn", StringComparison.OrdinalIgnoreCase)
                                        || gridCell.Name.Contains("Lobby", StringComparison.OrdinalIgnoreCase)
                                        || (cellHier == 0 && rcd is not null
                                            && rcd.GetOrDefault<global::CUE4Parse.UE4.Assets.Objects.Properties.StructProperty?>("CellBounds")?.GetValue<FBox>() is { } cb
                                            && cb.GetCenter() is { } cbc
                                            && (MathF.Abs(cbc.X) > 145000f || MathF.Abs(cbc.Y) > 145000f));
                                    if (!isCandidate) continue;

                                    global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath? wa = gridCell.GetOrDefault<UObject?>("LevelStreaming")
                                        ?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath?>("WorldAsset");
                                    if (wa is null && cellLookup is not null && cellLookup.TryGetValue(gridCell.Name, out var mappedWa))
                                        wa = mappedWa;
                                    if (wa?.AssetPathName.Text is { Length: > 0 } waText)
                                    {
                                        var cleaned = waText.Contains('.') ? waText[..waText.IndexOf('.')] : waText;
                                        lock (sublevelPaths) sublevelPaths.Add(cleaned);
                                    }
                                }
                            }
                        }

                        var wpObj = level.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WorldSettings")?.Load()
                                    ?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("WorldPartition")?.Load();
                        var rtHash = wpObj?.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("RuntimeHash")?.Load();
                        if (rtHash is not null)
                            await ScanRuntimeHashForLandscapeCells(rtHash);

                        // Also scan external GameFeature StreamingObject packages (where Fortnite Ch5/6 injects Start/Lobby Island terrain!)
                        var streamingObjFiles = _ueParse.Provider.Files
                            .Where(kvp => kvp.Key.Contains($"{mapKey}/_Generated_/StreamingObject", StringComparison.OrdinalIgnoreCase))
                            .Select(kvp => kvp.Value)
                            .ToArray();
                        if (streamingObjFiles.Length > 0)
                        {
                            await Parallel.ForEachAsync(streamingObjFiles,
                                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 4, 12) },
                                async (soFile, _) =>
                                {
                                    try
                                    {
                                        var soPkg = await _ueParse.Provider.LoadPackageAsync(soFile);
                                        var soHash = soPkg.GetExportOrNull("RuntimeHashExternalStreamingObjectBase", StringComparison.OrdinalIgnoreCase);
                                        if (soHash is null)
                                        {
                                            foreach (var exp in soPkg.GetExports())
                                            {
                                                if (exp.ExportType.Contains("RuntimeHash", StringComparison.OrdinalIgnoreCase)
                                                    || exp.Properties.Any(p => p.Name.Text.Equals("RuntimeStreamingData", StringComparison.OrdinalIgnoreCase)))
                                                {
                                                    soHash = exp;
                                                    break;
                                                }
                                            }
                                        }
                                        if (soHash is not null)
                                            await ScanRuntimeHashForLandscapeCells(soHash);
                                    }
                                    catch { }
                                });
                        }
                    }
                    catch (Exception wpEx)
                    {
                        Log.Warning("LoadMapTerrain RuntimeStreamingData/StreamingObject scan failed: {Msg}", wpEx.Message);
                    }

                    meshPartitionWorlds = new List<UObject>();
                    if (sublevelPaths.Count > 0)
                    {
                        var extraProxyBag = new System.Collections.Concurrent.ConcurrentBag<ALandscapeProxy>();
                        var mpWorldBag = new System.Collections.Concurrent.ConcurrentBag<UWorld>();
                        await Parallel.ForEachAsync(sublevelPaths,
                            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 4, 12) },
                            async (slPath, _) =>
                            {
                                try
                                {
                                    var slWorld = await _ueParse.Provider.SafeLoadPackageObjectAsync<UWorld>(slPath);
                                    var slLevel = slWorld?.PersistentLevel.Load<ULevel>();
                                    if (slLevel is null) return;
                                    var hasCompiledSection = false;
                                    foreach (var slActorPtr in slLevel.Actors)
                                    {
                                        if (slActorPtr is null || slActorPtr.IsNull) continue;
                                        var slActor = slActorPtr.Load();
                                        if (slActor is ALandscapeProxy slProxy && slProxy.LandscapeComponents is { Length: > 0 })
                                            extraProxyBag.Add(slProxy);
                                        else if (!hasCompiledSection && slActor is not null
                                                 && slActor.ExportType.Equals("CompiledSection", StringComparison.OrdinalIgnoreCase))
                                            hasCompiledSection = true;
                                    }
                                    if (hasCompiledSection && slWorld is not null)
                                        mpWorldBag.Add(slWorld);
                                }
                                catch { }
                            });
                        var extraAdded = 0;
                        foreach (var slProxy in extraProxyBag)
                        {
                            var before = proxies.Count;
                            TryAddLandscapeProxy(slProxy);
                            if (proxies.Count > before) extraAdded++;
                        }
                        meshPartitionWorlds.AddRange(mpWorldBag);
                        Log.Information("3D Viewer LoadMapTerrain discovered {Count} extra ALandscapeProxy tile(s) and {MpCount} MeshPartition world(s) from StreamingLevels/WorldPartition ({Scanned} cells scanned)!", extraAdded, meshPartitionWorlds.Count, sublevelPaths.Count);
                    }

                    if (externalWaterFiles.Count > 0)
                    {
                        var waterBag = new System.Collections.Concurrent.ConcurrentBag<(UObject Obj, FTransform Transform, bool IsOcean)>();
                        await Parallel.ForEachAsync(externalWaterFiles,
                            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 4, 12) },
                            async (file, _) =>
                            {
                                try
                                {
                                    var pkg = await _ueParse.Provider.LoadPackageAsync(file);
                                    foreach (var exp in pkg.GetExports())
                                    {
                                        if (IsOceanWaterActor(exp.ExportType, exp.Name))
                                            waterBag.Add((exp, exp.GetAbsoluteTransformFromRootComponent(), true));
                                        else if (IsLocalWaterBodyActor(exp.ExportType, exp.Name))
                                            waterBag.Add((exp, exp.GetAbsoluteTransformFromRootComponent(), false));
                                    }
                                }
                                catch { }
                            });
                        var dupWaterSkipped = 0;
                        foreach (var (obj, wt, isOcean) in waterBag)
                        {
                            if (!seenWaterKeys.Add(MakeWaterKey(obj, wt)))
                            {
                                dupWaterSkipped++;
                                continue;
                            }
                            if (isOcean)
                            {
                                oceanBodies.Add((obj, wt));
                                detectedWaterY ??= wt.Translation.Z * 0.01f;
                            }
                            else
                            {
                                waterBodies.Add((obj, wt));
                            }
                        }
                        if (dupWaterSkipped > 0)
                            Log.Information("3D Viewer LoadMapTerrain deduplicated {Count} duplicate external water body actor(s)!", dupWaterSkipped);
                    }

                    await Task.WhenAll(minimapTask, grassTask, gravelTask, sandTask, mudTask, cherryTask, volcanoTask, noiseTask, desertCliffTask, cliffNormalTask, biomeTask, waterNormalTask, waterFoamTask, foliageGrassTask, gameGrassMeshTask);
                    _cachedMinimapAsset = minimapTask.Result;
                    realGrassAsset = grassTask.Result;
                    realGravelAsset = gravelTask.Result;
                    realSandAsset = sandTask.Result;
                    realMudAsset = mudTask.Result;
                    realCherryAsset = cherryTask.Result;
                    realVolcanoAsset = volcanoTask.Result;
                    realNoiseAsset = noiseTask.Result;
                    realDesertCliffAsset = desertCliffTask.Result;
                    realCliffNormalAsset = cliffNormalTask.Result;
                    biomeMaskAsset = biomeTask.Result;
                    waterNormalAsset = waterNormalTask.Result;
                    waterFoamAsset = waterFoamTask.Result;
                    foliageGrassAsset = gameGrassMeshTask.Result.AlphaTex ?? foliageGrassTask.Result ?? realGrassAsset;
                    gameGrassMesh = gameGrassMeshTask.Result.Primary;
                    accentGrassMesh = gameGrassMeshTask.Result.Accent;
                    grassAlphaTex = gameGrassMeshTask.Result.AlphaTex;
                    lgtVarietyCount = Math.Max(gameGrassMeshTask.Result.VarietyCount, (gameGrassMesh is not null ? 1 : 0) + (accentGrassMesh is not null ? 1 : 0));

                    // Universal UE5 LandscapeMaterial walker: inspects ALL proxy LandscapeMaterials, component OverrideMaterials,
                    // and map-prefix MI_*_LS_* instances to extract real diffuse/normal textures AND 100% data-driven UE5 biome flags & FLinearColor palettes!
                    var hasCherryBiome = realCherryAsset is not null;
                    var hasVolcanoBiome = realVolcanoAsset is not null;
                    var hasDesertBiome = false;
                    var hasTealBiome = false;
                    var hasModernSpecialBiomeC = false;

                    var landscapeMatsToInspect = new List<UUnrealMaterial>(24);
                    var seenMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    void TryAddLandscapeMat(UUnrealMaterial? mat)
                    {
                        if (mat is not null && seenMatNames.Add(mat.Name))
                            landscapeMatsToInspect.Add(mat);
                    }

                    foreach (var (p, _) in proxies)
                    {
                        try
                        {
                            TryAddLandscapeMat(p.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("LandscapeMaterial")?.Load<UUnrealMaterial>());
                            if (p.LandscapeComponents is { Length: > 0 } comps)
                            {
                                foreach (var compIdx in comps)
                                {
                                    if (compIdx?.Load() is { } compObj)
                                        TryAddLandscapeMat(compObj.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("OverrideMaterial")?.Load<UUnrealMaterial>());
                                    if (landscapeMatsToInspect.Count >= 24) break;
                                }
                            }
                            if (landscapeMatsToInspect.Count >= 24) break;
                        }
                        catch { }
                    }

                    foreach (var matPath in mapLandscapeMatPaths)
                    {
                        if (landscapeMatsToInspect.Count >= 32) break;
                        try
                        {
                            var loadedMat = await _ueParse.Provider.SafeLoadPackageObjectAsync<UUnrealMaterial>(matPath[..^7]);
                            TryAddLandscapeMat(loadedMat);
                        }
                        catch { }
                    }

                    static Vector3 ClampNaturalTerrainSrgb(FLinearColor c, float minS = 0.08f, float maxS = 0.94f)
                    {
                        // Convert UE5 linear RGB to sRGB while clamping out HDR/emissive spikes (> 1.0)
                        static float ToSrgb(float v, float lo, float hi) => Math.Clamp(MathF.Pow(Math.Clamp(v, 0.002f, 1.0f), 1f / 2.2f), lo, hi);
                        return new Vector3(ToSrgb(c.R, minS, maxS), ToSrgb(c.G, minS, maxS), ToSrgb(c.B, minS, maxS));
                    }

                    FLinearColor? ue5ScreeLinearColor = null;
                    FLinearColor? ue5SandLinearColor = null;

                    void ApplyUe5TerrainColorParam(string pName, FLinearColor col)
                    {
                        if (float.IsNaN(col.R) || float.IsNaN(col.G) || float.IsNaN(col.B)) return;
                        if (col.R < 0f || col.G < 0f || col.B < 0f) return;

                        if (pName.Equals("GBC_Grass_00_A", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("Mobile Grass Color 1", StringComparison.OrdinalIgnoreCase))
                            terrainGrassColor = ClampNaturalTerrainSrgb(col, 0.18f, 0.78f);
                        else if (pName.Equals("GBC_Grass_05_C", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("GBC_Grass_05_A", StringComparison.OrdinalIgnoreCase))
                        {
                            var aut = ClampNaturalTerrainSrgb(col, 0.14f, 0.75f);
                            // Keep SE Autumn grass lush warm olive-green (not pumpkin orange); red leaf scatter comes from BiomeA_LayerInfo!
                            terrainAutumnColor = Vector3.Clamp(new Vector3(aut.X * 1.02f, aut.Y * 0.98f, aut.Z * 0.86f), new Vector3(0.14f), new Vector3(0.72f));
                        }
                        else if (pName.Equals("FF_FloorColor_Autumn", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("FF_LeafColor_Autumn01", StringComparison.OrdinalIgnoreCase))
                        {
                            terrainBiomeAColor = ClampNaturalTerrainSrgb(col, 0.14f, 0.85f);
                        }
                        else if (pName.Equals("Coastal_CA", StringComparison.OrdinalIgnoreCase))
                            terrainCoastalColor = Vector3.Clamp(ClampNaturalTerrainSrgb(col, 0.10f, 0.74f) * 1.15f, new Vector3(0.12f), new Vector3(0.75f));
                        else if (pName.Equals("Boreal_CA", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("FF_FloorColor_Boreal", StringComparison.OrdinalIgnoreCase))
                        {
                            var bor = ClampNaturalTerrainSrgb(col, 0.08f, 0.65f);
                            terrainBorealColor = bor;
                            terrainBiomeBColor = bor;
                        }
                        else if (pName.Equals("FF_FloorColor_Yellow", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("FF_LeafColor_Yellow01", StringComparison.OrdinalIgnoreCase))
                            terrainYellowColor = ClampNaturalTerrainSrgb(col, 0.14f, 0.88f);
                        else if (pName.Equals("FF_FloorColor_CherryBlossom", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("FF_LeafColor_CherryBlossom02", StringComparison.OrdinalIgnoreCase))
                            terrainBiomeAColor = ClampNaturalTerrainSrgb(col, 0.16f, 0.90f);
                        else if (pName.Equals("GBC_Grass_03_A", StringComparison.OrdinalIgnoreCase))
                            terrainBiomeBColor = ClampNaturalTerrainSrgb(col, 0.10f, 0.72f);
                        else if (pName.Equals("GBC_Grass_02_B", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("GBC_Grass_04_A", StringComparison.OrdinalIgnoreCase))
                            terrainBiomeCColor = ClampNaturalTerrainSrgb(col, 0.14f, 0.82f);
                        else if (pName.Equals("ScreeColor_Grasslands", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Mobile_ScreeColor_Grasslands", StringComparison.OrdinalIgnoreCase))
                            ue5ScreeLinearColor = col; // UE5 linear multiplier applied to real Scree_D texture average below!
                        else if (pName.Equals("SandColor_Grasslands", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Mobile Sand Color", StringComparison.OrdinalIgnoreCase))
                            ue5SandLinearColor = col; // UE5 linear multiplier applied to real Sand_D texture average below!
                        else if (pName.Equals("SimpleMud_NoiseColor", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("GravelMud_LerpColor", StringComparison.OrdinalIgnoreCase))
                            terrainMudColor = ClampNaturalTerrainSrgb(col, 0.12f, 0.60f);
                        else if (pName.Equals("Mobile Asphalt Color 1", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Mobile Asphalt Color 2", StringComparison.OrdinalIgnoreCase))
                            terrainAsphaltColor = ClampNaturalTerrainSrgb(col, 0.14f, 0.34f);
                        else if (pName.Equals("Slurp_CB", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Slurp_CA", StringComparison.OrdinalIgnoreCase))
                            terrainSlurpGrassColor = ClampNaturalTerrainSrgb(col, 0.06f, 0.44f);
                        else if (pName.Equals("SlurpBleed_DefaultLayers_Color2", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("SlurpBleed_DefaultLayers_Emissive", StringComparison.OrdinalIgnoreCase))
                            terrainSlurpGlowColor = ClampNaturalTerrainSrgb(col, 0.12f, 0.85f);
                        else if (pName.Equals("FarmLand_ColorTint", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Farm_CA", StringComparison.OrdinalIgnoreCase))
                            terrainFarmlandColor = ClampNaturalTerrainSrgb(col, 0.24f, 0.86f);
                        else if (pName.Equals("BlueBell_Flower_ColorTint", StringComparison.OrdinalIgnoreCase))
                            terrainBlueBellColor = Vector3.Clamp(ClampNaturalTerrainSrgb(col, 0.10f, 0.78f), new Vector3(0.08f, 0.14f, 0.45f), new Vector3(0.36f, 0.48f, 0.82f));
                        else if (pName.Equals("EchoFrost_DefaultLayers_SnowColor", StringComparison.OrdinalIgnoreCase))
                            terrainSnowColor = ClampNaturalTerrainSrgb(col, 0.62f, 0.96f);
                    }

                    var inspectedRootMasters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    UTexture2D? masterSnowAsset = null;

                    void ApplyNamedLandscapeTexture(string pName, UTexture2D tex)
                    {
                        if (pName.Equals("Grass_D", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("Grass_Diffuse", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("BaseGrass_D", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("Hermes_Moss_Diffuse", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("ForestFloor_D", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("Ground_D", StringComparison.OrdinalIgnoreCase))
                            realGrassAsset = tex;
                        else if (pName.Equals("Cliff_01_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Cliff_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Rock_D", StringComparison.OrdinalIgnoreCase))
                            realMudAsset = tex;
                        else if (pName.Equals("Cliff_01_N", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Cliff_N", StringComparison.OrdinalIgnoreCase))
                            realCliffNormalAsset = tex;
                        else if (pName.Equals("Cliff_03_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("DesertCliff_D", StringComparison.OrdinalIgnoreCase))
                            realDesertCliffAsset = tex;
                        else if (pName.Equals("Scree_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Gravel_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Path_D", StringComparison.OrdinalIgnoreCase))
                            realGravelAsset = tex;
                        else if (pName.Equals("Scree_N", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Hermes_Moss_Normal", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Grass_N", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Sand_N", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Ground_N", StringComparison.OrdinalIgnoreCase))
                            realNoiseAsset = tex;
                        else if (pName.Equals("Sand_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Beach_D", StringComparison.OrdinalIgnoreCase))
                            realSandAsset = tex;
                        else if (pName.Equals("BlackSand_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Volcano_D", StringComparison.OrdinalIgnoreCase))
                        {
                            realVolcanoAsset = tex;
                            hasVolcanoBiome = true;
                        }
                        else if (pName.Equals("CherryBlossom_D", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Cherry_D", StringComparison.OrdinalIgnoreCase))
                        {
                            realCherryAsset = tex;
                            hasCherryBiome = true;
                        }
                        else if (pName.Equals("Farmland_Diffuse", StringComparison.OrdinalIgnoreCase))
                            masterFarmlandAsset = tex;
                        else if (pName.Equals("Farmland_Normal", StringComparison.OrdinalIgnoreCase))
                            masterFarmlandNormAsset = tex;
                        else if (pName.Equals("FarmFieldColorProjection", StringComparison.OrdinalIgnoreCase))
                            farmColorProjAsset = tex;
                        else if (pName.Equals("EchoFrost_Diffuse", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("Snow_D", StringComparison.OrdinalIgnoreCase))
                            masterSnowAsset = tex;
                        else if (pName.Equals("BiomeTexture", StringComparison.OrdinalIgnoreCase)
                                 || pName.Equals("BiomeMask", StringComparison.OrdinalIgnoreCase))
                            biomeMaskAsset = tex;
                    }

                    foreach (var rootMat in landscapeMatsToInspect)
                    {
                        try
                        {
                            UUnrealMaterial? curMat = rootMat;
                            var mDepth = 0;
                            while (curMat is UMaterialInstanceConstant lMic && mDepth++ < 8)
                            {
                                var mName = lMic.Name ?? string.Empty;
                                if (mName.Contains("Cherry", StringComparison.OrdinalIgnoreCase) || mName.Contains("Sakura", StringComparison.OrdinalIgnoreCase))
                                    hasCherryBiome = true;
                                if (mName.Contains("Volcan", StringComparison.OrdinalIgnoreCase) || mName.Contains("BlackSand", StringComparison.OrdinalIgnoreCase))
                                    hasVolcanoBiome = true;
                                if (mName.Contains("Desert", StringComparison.OrdinalIgnoreCase) || mName.Contains("Badlands", StringComparison.OrdinalIgnoreCase))
                                    hasDesertBiome = true;
                                if (mName.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("BlueBell", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("FarmLand", StringComparison.OrdinalIgnoreCase)
                                    || mName.Contains("Slurp", StringComparison.OrdinalIgnoreCase))
                                    hasModernSpecialBiomeC = true;

                                foreach (var tp in lMic.TextureParameterValues)
                                {
                                    var pName = tp.Name ?? string.Empty;
                                    if (tp.ParameterValue?.Load<UTexture2D>() is { } loadedTex)
                                        ApplyNamedLandscapeTexture(pName, loadedTex);
                                }

                                foreach (var vp in lMic.VectorParameterValues)
                                {
                                    if (vp.ParameterValue is not { } col) continue;
                                    var vpName = vp.Name ?? string.Empty;
                                    ApplyUe5TerrainColorParam(vpName, col);
                                }

                                if (!(lMic.Parent?.TryLoad<UUnrealMaterial>(out var nextLm) ?? false))
                                    break;
                                curMat = nextLm;
                            }

                            // Universal UE5 root UMaterial.CachedExpressionData extraction:
                            // pulls EVERY real map-native terrain texture (Cliffs, Sand, Scree, Moss, Snow, Farmland, BiomeMask),
                            // ALL real UE5 biome FLinearColor parameters, AND exact BiomeTextureWorldUV directly from M_*_LS_Base!
                            if (curMat is UMaterial rootMaster && inspectedRootMasters.Add(rootMaster.GetPathName()))
                            {
                                var mp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                                rootMaster.GetParams(mp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                                foreach (var (pName, val) in mp.Textures)
                                {
                                    if (val is null) continue;
                                    var uTex = val as UTexture2D ?? val.Load<UTexture2D>();
                                    if (uTex is not null)
                                        ApplyNamedLandscapeTexture(pName, uTex);
                                }
                                foreach (var (cName, cVal) in mp.Colors)
                                {
                                    ApplyUe5TerrainColorParam(cName, cVal);
                                }
                                if (mp.Colors.TryGetValue("BiomeTextureWorldUV", out var bmUvVec)
                                    && MathF.Abs(bmUvVec.A) > 1000f)
                                {
                                    var minM = bmUvVec.B * 0.01f;
                                    var invSz = 1f / (MathF.Abs(bmUvVec.A) * 0.01f);
                                    rvtWorldBounds = new Vector4(minM, minM, invSz, invSz);
                                }
                            }
                        }
                        catch { }
                    }

                    // biomeGrassKey was already captured in the single Provider.Files pass above.
                    if (biomeGrassKey is not null)
                    {
                        try
                        {
                            biomeColorMapAsset = await _ueParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(biomeGrassKey[..^7]);
                        }
                        catch (Exception ex) { DebugSessionLogger.Log("TERRAIN_BIOME_ERR", $"{biomeGrassKey}: {ex.Message}"); }
                    }

                    // Measure true average sRGB of Gravel/Scree and Sand diffuse textures at a small mip (128px) instead of full mip-0!
                    static Vector3 MeasureTextureAverageSrgb(UTexture2D? tex, Vector3 fallback)
                    {
                        if (tex is null) return fallback;
                        try
                        {
                            if (tex.Decode(128) is not { } dec) return fallback;
                            using var bmp = dec.ToSkBitmap();
                            if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0) return fallback;
                            var bytes = bmp.Bytes;
                            int w = bmp.Width, h = bmp.Height, bpp = bmp.BytesPerPixel;
                            if (bytes.Length < w * h * bpp || bpp < 3) return fallback;
                            var isBgra = bmp.ColorType == SkiaSharp.SKColorType.Bgra8888;
                            int stepX = Math.Max(1, w / 32), stepY = Math.Max(1, h / 32);
                            double sr = 0, sg = 0, sb = 0;
                            int cnt = 0;
                            for (int y = 0; y < h; y += stepY)
                            {
                                var row = y * bmp.RowBytes;
                                for (int x = 0; x < w; x += stepX)
                                {
                                    var o = row + x * bpp;
                                    sr += isBgra ? bytes[o + 2] : bytes[o];
                                    sg += bytes[o + 1];
                                    sb += isBgra ? bytes[o] : bytes[o + 2];
                                    cnt++;
                                }
                            }
                            if (cnt == 0) return fallback;
                            return Vector3.Clamp(new Vector3((float)(sr / (cnt * 255.0)), (float)(sg / (cnt * 255.0)), (float)(sb / (cnt * 255.0))),
                                new Vector3(0.20f), new Vector3(0.95f));
                        }
                        catch { return fallback; }
                    }

                    terrainGravelTexAvg = MeasureTextureAverageSrgb(realGravelAsset, new Vector3(0.56f, 0.54f, 0.50f));
                    terrainSandTexAvg   = MeasureTextureAverageSrgb(realSandAsset, new Vector3(0.72f, 0.68f, 0.60f));

                    if (ue5ScreeLinearColor is { } scLin)
                    {
                        // Exact UE5 linear-multiply: (texLinear * screeLinear)^(1/2.2) == texSrgb * screeLinear^(1/2.2)
                        var tintSrgb = ClampNaturalTerrainSrgb(scLin, 0.28f, 0.92f);
                        terrainGravelColor = Vector3.Clamp(terrainGravelTexAvg * tintSrgb, new Vector3(0.36f, 0.32f, 0.26f), new Vector3(0.72f, 0.65f, 0.54f));
                    }
                    if (ue5SandLinearColor is { } saLin)
                    {
                        var tintSrgb = ClampNaturalTerrainSrgb(saLin, 0.34f, 0.95f);
                        terrainSandColor = Vector3.Clamp(terrainSandTexAvg * tintSrgb, new Vector3(0.32f), new Vector3(0.74f));
                    }

                    // Maps with a map-native BiomeColorMap (T_HeraBiomeGrass01 / T_HermesBiomeGrass01) do not use Delilah's single-quadrant BlackSand/Volcano mask
                    if (biomeColorMapAsset is not null)
                    {
                        hasVolcanoBiome = false;
                        hasCherryBiome = false;
                    }

                    // Data-driven detection of single-quadrant BiomeMask (mode 1: Delilah with Cherry/Volcano) vs modern 2x2 Quad Atlas BiomeMask (mode 2: Vega/Hera/Hermes)
                    biomeMaskMode = 0;
                    if (biomeMaskAsset is not null)
                    {
                        biomeMaskMode = 1;
                        if (!hasCherryBiome && !hasVolcanoBiome)
                        {
                            try
                            {
                                if (biomeMaskAsset.Decode(128) is { } bmDec)
                                {
                                    using var bmBmp = bmDec.ToSkBitmap();
                                    if (bmBmp is not null && bmBmp.Width >= 8 && bmBmp.Height >= 8)
                                    {
                                        var bmBytes = bmBmp.Bytes;
                                        int hw = bmBmp.Width / 2, hh = bmBmp.Height / 2, bpp = bmBmp.BytesPerPixel;
                                        int step = Math.Max(1, hw / 32);
                                        int qbNz = 0, qbTot = 0;
                                        for (int y = 0; y < hh; y += step)
                                        {
                                            var row = y * bmBmp.RowBytes;
                                            for (int x = 0; x < hw; x += step)
                                            {
                                                var o = row + (hw + x) * bpp;
                                                qbTot++;
                                                if (bmBytes[o] > 20 || bmBytes[o + 1] > 20 || bmBytes[o + 2] > 20 || (bpp >= 4 && bmBytes[o + 3] > 20))
                                                    qbNz++;
                                            }
                                        }
                                        if (qbTot > 0 && qbNz > qbTot / 100) // >1% non-zero in QuadB -> 2x2 Quad Atlas!
                                            biomeMaskMode = 2;
                                    }
                                }
                            }
                            catch { }
                        }
                    }

                    // Repurpose unused Cherry/Volcano detail slots on maps without Cherry/Volcano for real Farmland & Snow textures!
                    if (!hasCherryBiome && masterFarmlandAsset is not null)
                        realCherryAsset = masterFarmlandAsset;
                    if (!hasVolcanoBiome && masterSnowAsset is not null)
                        realVolcanoAsset = masterSnowAsset;

                    // Teal BiomeC applies on classic biome maps that have Cherry/Volcano/Desert without Snow/Farmland/BlueBell overrides
                    hasTealBiome = (hasCherryBiome || hasVolcanoBiome) && !hasModernSpecialBiomeC;

                    terrainBiomeFlags = new Vector4(
                        hasCherryBiome ? 1f : 0f,
                        hasVolcanoBiome ? 1f : 0f,
                        hasDesertBiome ? 1f : 0f,
                        hasTealBiome ? 1f : 0f);

                    _cachedTerrainMapPath = mapPath;
                    _cachedTerrainProxies = proxies;
                    _cachedMeshPartitionWorlds = meshPartitionWorlds;
                    _cachedTerrainWaterBodies = waterBodies;
                    _cachedTerrainOceanBodies = oceanBodies;
                    _cachedDetectedWaterY = detectedWaterY;
                    _cachedRealGrassAsset = realGrassAsset;
                    _cachedRealGravelAsset = realGravelAsset;
                    _cachedRealSandAsset = realSandAsset;
                    _cachedRealMudAsset = realMudAsset;
                    _cachedRealCherryAsset = realCherryAsset;
                    _cachedRealVolcanoAsset = realVolcanoAsset;
                    _cachedRealNoiseAsset = realNoiseAsset;
                    _cachedRealDesertCliffAsset = realDesertCliffAsset;
                    _cachedRealCliffNormalAsset = realCliffNormalAsset;
                    _cachedBiomeMaskAsset = biomeMaskAsset;
                    _cachedBiomeColorMapAsset = biomeColorMapAsset;
                    _cachedFarmColorProjAsset = farmColorProjAsset;
                    _cachedFarmWheatAsset = masterFarmlandAsset;
                    _cachedFarmWheatNormAsset = masterFarmlandNormAsset;
                    _cachedFarmCropDetailAsset = farmCropDetailAsset;
                    _cachedWaterNormalAsset = waterNormalAsset;
                    _cachedWaterFoamAsset = waterFoamAsset;
                    _cachedFoliageGrassAsset = foliageGrassAsset;
                    _cachedGameGrassMesh = gameGrassMesh;
                    _cachedAccentGrassMesh = accentGrassMesh;
                    _cachedGrassAlphaTex = grassAlphaTex;
                    _cachedLgtVarietyCount = lgtVarietyCount;
                    _cachedRvtWorldBounds = rvtWorldBounds;
                    _cachedBiomeMaskMode = biomeMaskMode;
                    _cachedTerrainBiomeFlags = terrainBiomeFlags;
                    _cachedTerrainGrassColor = terrainGrassColor;
                    _cachedTerrainGravelColor = terrainGravelColor;
                    _cachedTerrainSandColor = terrainSandColor;
                    _cachedTerrainMudColor = terrainMudColor;
                    _cachedTerrainAsphaltColor = terrainAsphaltColor;
                    _cachedTerrainSlurpGrassColor = terrainSlurpGrassColor;
                    _cachedTerrainSlurpGlowColor = terrainSlurpGlowColor;
                    _cachedTerrainFarmlandColor = terrainFarmlandColor;
                    _cachedTerrainBlueBellColor = terrainBlueBellColor;
                    _cachedTerrainSnowColor = terrainSnowColor;
                    _cachedTerrainBiomeAColor = terrainBiomeAColor;
                    _cachedTerrainBiomeBColor = terrainBiomeBColor;
                    _cachedTerrainBiomeCColor = terrainBiomeCColor;
                    _cachedTerrainAutumnColor = terrainAutumnColor;
                    _cachedTerrainCoastalColor = terrainCoastalColor;
                    _cachedTerrainBorealColor = terrainBorealColor;
                    _cachedTerrainYellowColor = terrainYellowColor;
                    _cachedTerrainGravelTexAvg = terrainGravelTexAvg;
                    _cachedTerrainSandTexAvg = terrainSandTexAvg;
                    minimapAsset = _cachedMinimapAsset;
                }

                // Discover map-native crop/soil detail texture (e.g. T_Vega_CropDetail_256) if not cached yet
                if (farmCropDetailAsset is null)
                {
                    var mapPrefCd = (mapInfo?.Name ?? string.Empty).Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!string.IsNullOrEmpty(mapPrefCd))
                    {
                        var cdKey = UEParse.Provider.Files.Keys.FirstOrDefault(k =>
                            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && k.Contains($"T_{mapPrefCd}_CropDetail", StringComparison.OrdinalIgnoreCase));
                        if (cdKey is not null)
                        {
                            try { farmCropDetailAsset = await UEParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(cdKey[..^7]); }
                            catch { }
                        }
                    }
                    _cachedFarmCropDetailAsset = farmCropDetailAsset;
                }

                // Predecode all terrain & water textures in parallel on worker threads before touching the GL thread!
                // Core terrain diffuse/normal maps are native 2048x2048 BC-compressed in pak (~24 MB VRAM total at 2048 vs 6 MB at 1024).
                var terrainTexJobs = new (UTexture2D? Tex, int MaxSize)[]
                {
                    (minimapAsset, 2048),
                    (realGrassAsset, 2048),
                    (realGravelAsset, 2048),
                    (realSandAsset, 2048),
                    (realMudAsset, 2048),
                    (realCherryAsset, 1024),
                    (realVolcanoAsset, 1024),
                    (realNoiseAsset, 2048),
                    (realDesertCliffAsset, 2048),
                    (realCliffNormalAsset, 2048),
                    (biomeMaskAsset, 1024),
                    (biomeColorMapAsset, 512),
                    (farmColorProjAsset, 512),
                    (masterFarmlandAsset, 1024),
                    (masterFarmlandNormAsset, 1024),
                    (farmCropDetailAsset, 512),
                    (waterNormalAsset, 512),
                    (waterFoamAsset, 512),
                    (foliageGrassAsset, 512)
                };
                Parallel.ForEach(terrainTexJobs, job =>
                {
                    if (job.Tex is null) return;
                    try { TextureCache.Predecode(job.Tex, maxSizeOverride: job.MaxSize, waveId: 0); }
                    catch { }
                });

                var scatterDefs = await LoadGroundScatterLayerDefsAsync(mapInfo?.Name);
                var scatterTexJobs = new List<(UTexture2D Tex, int MaxSize)>();
                foreach (var sd in scatterDefs)
                {
                    if (sd.Diffuse is not null) scatterTexJobs.Add((sd.Diffuse, 512));
                    if (sd.Normal is not null) scatterTexJobs.Add((sd.Normal, 512));
                    if (sd.Mask is not null) scatterTexJobs.Add((sd.Mask, 512));
                }
                if (scatterTexJobs.Count > 0)
                {
                    Parallel.ForEach(scatterTexJobs, job =>
                    {
                        try { TextureCache.Predecode(job.Tex, maxSizeOverride: job.MaxSize, waveId: 0); }
                        catch { }
                    });
                }

                // Decode & clean FlowerColorProjection_Ch8 (256x256) ONCE on CPU and share between GL upload + unified colored 3D Wheat tinting!
                (int W, int H, byte[] Rgba)? cleanedFarmColorData = null;
                Func<float, float, Vector3?>? farmWheatColorFn = null;
                if (farmColorProjAsset is not null)
                {
                    cleanedFarmColorData = DecodeAndCleanFarmColorProj(farmColorProjAsset);
                    if (cleanedFarmColorData is { } fcData)
                    {
                        var fcW = fcData.W; var fcH = fcData.H; var fcBytes = fcData.Rgba;
                        const float fcOx = -1205.74f, fcOz = -172.99f, fcInvSx = 1f / 585.51f, fcInvSz = 1f / 563.81f;
                        // Easternmost green beds sit just outside FlowerColorProjection_Ch8's right edge inside FieldGuide SDF
                        const float fgOx = -851.2f - 684.8f * 0.5f, fgOz = 135.68f - 684.8f * 0.5f, fgInv = 1f / 684.8f;
                        byte[]? fgRBytes = null;
                        int fgRW = 0, fgRH = 0;
                        var mapPrefFg = (mapInfo?.Name ?? string.Empty).Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (!string.IsNullOrEmpty(mapPrefFg))
                        {
                            var fgMaskKey = UEParse.Provider.Files.Keys.FirstOrDefault(k =>
                                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && k.Contains($"T_{mapPrefFg}_BiomeC_FieldGuide", StringComparison.OrdinalIgnoreCase));
                            if (fgMaskKey is not null)
                            {
                                try
                                {
                                    var fgObj = await UEParse.Provider.SafeLoadPackageObjectAsync<UTexture2D>(fgMaskKey[..^7]);
                                    var fgDec = fgObj?.Decode(512);
                                    if (fgDec is not null)
                                    {
                                        using var fgSk = fgDec.ToSkBitmap();
                                        fgRW = fgSk.Width; fgRH = fgSk.Height;
                                        fgRBytes = new byte[fgRW * fgRH];
                                        for (var yy = 0; yy < fgRH; yy++)
                                            for (var xx = 0; xx < fgRW; xx++)
                                                fgRBytes[yy * fgRW + xx] = fgSk.GetPixel(xx, yy).Red;
                                    }
                                }
                                catch { }
                            }
                        }

                        farmWheatColorFn = (wx, wz) =>
                        {
                            var fgInside = true;
                            if (fgRBytes is not null)
                            {
                                var fu = (wx - fgOx) * fgInv;
                                var fv = (wz - fgOz) * fgInv;
                                if (fu < 0f || fu > 1f || fv < 0f || fv > 1f)
                                    return null;
                                var fx = Math.Clamp((int)(fu * (fgRW - 1)), 0, fgRW - 1);
                                var fy = Math.Clamp((int)(fv * (fgRH - 1)), 0, fgRH - 1);
                                fgInside = fgRBytes[fy * fgRW + fx] >= 18;
                                if (!fgInside)
                                    return null;
                            }

                            var u = (wx - fcOx) * fcInvSx;
                            var v = (wz - fcOz) * fcInvSz;
                            if (u >= 0f && u <= 1f && v >= 0f && v <= 1f)
                            {
                                var px = Math.Clamp((int)(u * (fcW - 1)), 0, fcW - 1);
                                var py = Math.Clamp((int)(v * (fcH - 1)), 0, fcH - 1);
                                var off = (py * fcW + px) * 4;
                                byte r = fcBytes[off], g = fcBytes[off + 1], b = fcBytes[off + 2];
                                if (Math.Max(r, Math.Max(g, b)) >= 24)
                                {
                                    var sR = LinearToSrgbLut[r];
                                    var sG = LinearToSrgbLut[g];
                                    var sB = LinearToSrgbLut[b];
                                    var l = 0.299f * sR + 0.587f * sG + 0.114f * sB;
                                    return new Vector3(
                                        Math.Clamp((l + (sR - l) * 1.18f) * 1.06f, 0.04f, 1.0f),
                                        Math.Clamp((l + (sG - l) * 1.18f) * 1.06f, 0.04f, 1.0f),
                                        Math.Clamp((l + (sB - l) * 1.18f) * 1.06f, 0.04f, 1.0f));
                                }
                            }

                            return fgRBytes is not null && fgInside
                                ? new Vector3(0.46f, 0.78f, 0.22f) // Easternmost green beds outside FlowerColorProjection_Ch8
                                : null;
                        };
                        Log.Information("[SCATTER] FarmWheatColor probes: P(-700,10)={P1} P(-620,40)={P2} P(-570,50)={P3} P(-520,10)={P4} fgLoaded={Fg}",
                            farmWheatColorFn(-700f, 10f)?.ToString() ?? "null",
                            farmWheatColorFn(-620f, 40f)?.ToString() ?? "null",
                            farmWheatColorFn(-570f, 50f)?.ToString() ?? "null",
                            farmWheatColorFn(-520f, 10f)?.ToString() ?? "null",
                            fgRBytes is not null);
                    }
                }

                // Step 1 on GL thread: prepare shared terrain material & remove old terrain
                var matTcs = new TaskCompletionSource<(RenderMaterial Mat, int ImgW, int ImgH, Actor Root, List<FortnitePorting.Rendering.Renderers.GroundScatterLayerConfig> ScatterLayers)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        if (_terrainRoot is not null && PreviewRoot is not null)
                        {
                            PreviewRoot.Children.Remove(_terrainRoot);
                            DestroyActorTree(_terrainRoot);
                            _terrainRoot = null;
                        }
                        if (_rvtFoliageRoot is not null && PreviewRoot is not null)
                        {
                            PreviewRoot.Children.Remove(_rvtFoliageRoot);
                            DestroyActorTree(_rvtFoliageRoot);
                            _rvtFoliageRoot = null;
                        }
                        if (_treeLeafScatterRoot is not null && PreviewRoot is not null)
                        {
                            PreviewRoot.Children.Remove(_treeLeafScatterRoot);
                            DestroyActorTree(_treeLeafScatterRoot);
                            _treeLeafScatterRoot = null;
                        }
                        foreach (var oldLayer in _activeScatterLayers) oldLayer.Dispose();
                        _activeScatterLayers.Clear();
                        FortnitePorting.Rendering.Renderers.GroundScatterRenderer.ResetSharedResources();

                        RenderMaterial sharedTerrainMat;
                        int imgW = 0, imgH = 0;
                        if (minimapAsset is not null && TextureCache.GetOrCreate(minimapAsset, 2048) is { } minimapGlTex)
                        {
                            sharedTerrainMat = new RenderMaterial(minimapGlTex);
                            imgW = minimapGlTex.Width;
                            imgH = minimapGlTex.Height;
                        }
                        else
                        {
                            sharedTerrainMat = new RenderMaterial();
                        }

                        // Use single data-driven projection lookup (overrides stale API minimap metadata without moving any 3D vertex).
                        var minimapProj = MapInfo.ResolveMinimapProjection(mapInfo);
                        var effectiveMapScale = minimapProj.Scale;
                        var effectiveXOff = minimapProj.XOffset;
                        var effectiveYOff = minimapProj.YOffset;
                        var isDelilahMap = mapInfo is not null && mapInfo.Name.Contains("Delilah", StringComparison.OrdinalIgnoreCase);
                        FortnitePorting.Rendering.Core.Scene.ActiveIsDelilahMap = isDelilahMap;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainBiomeFlags = terrainBiomeFlags;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainGrassColor = terrainGrassColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainGravelColor = terrainGravelColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainSandColor = terrainSandColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainMudColor = terrainMudColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainAsphaltColor = terrainAsphaltColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainSlurpGrassColor = terrainSlurpGrassColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainSlurpGlowColor = terrainSlurpGlowColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainFarmlandColor = terrainFarmlandColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainBlueBellColor = terrainBlueBellColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainSnowColor = terrainSnowColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainBiomeAColor = terrainBiomeAColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainBiomeBColor = terrainBiomeBColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainBiomeCColor = terrainBiomeCColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainAutumnColor = terrainAutumnColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainCoastalColor = terrainCoastalColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainBorealColor = terrainBorealColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainYellowColor = terrainYellowColor;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainGravelTexAvg = terrainGravelTexAvg;
                        FortnitePorting.Rendering.Core.Scene.ActiveTerrainSandTexAvg = terrainSandTexAvg;
                        FortnitePorting.Rendering.Core.Scene.ActiveBiomeMaskMode = biomeMaskMode;
                        FortnitePorting.Rendering.Core.Scene.ActiveHasTerrainMinimap = imgW > 0 && imgH > 0;
                        Log.Information("3D Viewer TerrainProfile: Map={Map}, Minimap={W}x{H}, Flags={Flags}, BiomeMask={Mask}(Mode={Mode}), BiomeColorMap={ColorMap}, GravelCol={GravelCol}, SandCol={SandCol}",
                            mapInfo?.Name ?? mapPath, imgW, imgH, terrainBiomeFlags, biomeMaskAsset?.Name ?? "none", biomeMaskMode, biomeColorMapAsset?.Name ?? "none", terrainGravelColor, terrainSandColor);

                        if (realGrassAsset is not null && TextureCache.GetOrCreate(realGrassAsset, 2048) is { } grassGl)
                        {
                            sharedTerrainMat.Diffuse[1] = grassGl;
                            Scene.ActiveMpGrassTexture = grassGl;
                        }
                        if (realGravelAsset is not null && TextureCache.GetOrCreate(realGravelAsset, 2048) is { } gravelGl)
                        {
                            sharedTerrainMat.Diffuse[2] = gravelGl;
                            Scene.ActiveMpSnowTexture = gravelGl;
                        }
                        if (realSandAsset is not null && TextureCache.GetOrCreate(realSandAsset, 2048) is { } sandGl)
                        {
                            sharedTerrainMat.Diffuse[3] = sandGl;
                            Scene.ActiveMpSandTexture = sandGl;
                        }
                        sharedTerrainMat.Normals[0] = (realMudAsset is not null && TextureCache.GetOrCreate(realMudAsset, 2048) is { } mudGl)
                            ? mudGl
                            : RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.Normals[1] = (realCherryAsset is not null && TextureCache.GetOrCreate(realCherryAsset, 1024) is { } cherryGl)
                            ? cherryGl
                            : sharedTerrainMat.Diffuse[1] ?? RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.Normals[2] = (realVolcanoAsset is not null && TextureCache.GetOrCreate(realVolcanoAsset, 1024) is { } volcanoGl)
                            ? volcanoGl
                            : sharedTerrainMat.Diffuse[2] ?? RenderMaterial.DefaultDiffuse.Value;
                        sharedTerrainMat.Normals[3] = (realNoiseAsset is not null && TextureCache.GetOrCreate(realNoiseAsset, 2048) is { } groundNormGl)
                            ? groundNormGl
                            : RenderMaterial.DefaultNormal.Value;
                        sharedTerrainMat.SpecularMasks[1] = (realDesertCliffAsset is not null && TextureCache.GetOrCreate(realDesertCliffAsset, 2048) is { } dCliffGl)
                            ? dCliffGl
                            : sharedTerrainMat.Normals[0];
                        // Prefer the map's own MeshPartition Cliff_01_D (e.g. T_Vega_Grasslands_Cliffs_A_D) when available!
                        FortnitePorting.Rendering.Data.Textures.Texture2D? realMpCliffGl = null;
                        var mapPrefixMp = (mapInfo?.Name ?? string.Empty).Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (!string.IsNullOrEmpty(mapPrefixMp))
                        {
                            var mpMatKey = UEParse.Provider.Files.Keys.FirstOrDefault(k =>
                                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && k.Contains($"MI_{mapPrefixMp}_MeshPartition.uasset", StringComparison.OrdinalIgnoreCase));
                            if (mpMatKey is not null)
                            {
                                try
                                {
                                    var mpMic = UEParse.Provider.LoadPackageObject<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(mpMatKey[..^7]);
                                    var cliffParam = mpMic?.TextureParameterValues?.FirstOrDefault(t =>
                                        string.Equals(t.Name, "Cliff_01_D", StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(t.Name, "Cliff_02_D", StringComparison.OrdinalIgnoreCase));
                                    if (cliffParam?.ParameterValue?.Load<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>() is { } mpCliffTex)
                                        realMpCliffGl = TextureCache.GetOrCreate(mpCliffTex, 1024);
                                }
                                catch (Exception mpEx)
                                {
                                    Log.Debug("[TERRAIN] Skipped MeshPartition cliff lookup for '{Map}': {Msg}", mapPrefixMp, mpEx.Message);
                                }
                            }
                        }
                        Scene.ActiveMpRockTexture = realMpCliffGl ?? sharedTerrainMat.SpecularMasks[1] ?? sharedTerrainMat.Diffuse[2];
                        sharedTerrainMat.SpecularMasks[2] = (realCliffNormalAsset is not null && TextureCache.GetOrCreate(realCliffNormalAsset, 2048) is { } cliffNormGl)
                            ? cliffNormGl
                            : RenderMaterial.DefaultNormal.Value;
                        if (biomeColorMapAsset is not null && TextureCache.GetOrCreate(biomeColorMapAsset, 512) is { } biomeColGl)
                        {
                            sharedTerrainMat.SpecularMasks[3] = biomeColGl;
                            FortnitePorting.Rendering.Core.Scene.ActiveHasBiomeColorMap = true;
                        }
                        else
                        {
                            sharedTerrainMat.SpecularMasks[3] = RenderMaterial.DefaultDiffuse.Value;
                            FortnitePorting.Rendering.Core.Scene.ActiveHasBiomeColorMap = false;
                        }
                        // Bind real UE5 farmland projection textures (FarmFieldColorProjection + *_BiomeC_FieldGuide_512 + Farmland_Diffuse)
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmColorProjTexture = null;
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmColorProjBounds = Vector4.Zero;
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmFieldGuideTexture = null;
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmFieldGuideBounds = Vector4.Zero;
                        _cleanedFieldGuideTex?.Delete();
                        _cleanedFieldGuideTex = null;
                        _cleanedFarmColorProjTex?.Delete();
                        _cleanedFarmColorProjTex = null;
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmWheatTexture = null;
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmWheatNormalTexture = null;
                        FortnitePorting.Rendering.Core.Scene.ActiveFarmCropDetailTexture = null;
                        if (farmColorProjAsset is not null)
                        {
                            var cleanedFc = CreateCleanedFarmColorProjTexture(farmColorProjAsset, cleanedFarmColorData);
                            if (cleanedFc is not null)
                                _cleanedFarmColorProjTex = cleanedFc;
                            var farmColorGl = cleanedFc ?? TextureCache.GetOrCreate(farmColorProjAsset, 512);
                            if (farmColorGl is not null)
                            {
                                FortnitePorting.Rendering.Core.Scene.ActiveFarmColorProjTexture = farmColorGl;
                                // Calibrated against real mip=0 Asphalt_LayerInfo beds & T_Vega_BiomeC_FieldGuide_512 (6-point LSQ, 100% coverage).
                                FortnitePorting.Rendering.Core.Scene.ActiveFarmColorProjBounds = new Vector4(-1205.74f, -172.99f, 1.0f / 585.51f, 1.0f / 563.81f);
                            }
                        }
                        if (masterFarmlandAsset is not null && TextureCache.GetOrCreate(masterFarmlandAsset, 1024) is { } farmWheatGl)
                        {
                            FortnitePorting.Rendering.Core.Scene.ActiveFarmWheatTexture = farmWheatGl;
                        }
                        if (masterFarmlandNormAsset is not null && TextureCache.GetOrCreate(masterFarmlandNormAsset, 1024) is { } farmWheatNormGl)
                        {
                            FortnitePorting.Rendering.Core.Scene.ActiveFarmWheatNormalTexture = farmWheatNormGl;
                        }
                        if (farmCropDetailAsset is not null && TextureCache.GetOrCreate(farmCropDetailAsset, 512) is { } farmCropDetGl)
                        {
                            FortnitePorting.Rendering.Core.Scene.ActiveFarmCropDetailTexture = farmCropDetGl;
                        }
                        if (!string.IsNullOrEmpty(mapPrefixMp))
                        {
                            var fgKey = UEParse.Provider.Files.Keys.FirstOrDefault(k =>
                                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && k.Contains($"T_{mapPrefixMp}_BiomeC_FieldGuide", StringComparison.OrdinalIgnoreCase));
                            if (fgKey is not null)
                            {
                                try
                                {
                                    var fgTex = UEParse.Provider.LoadPackageObject<UTexture2D>(fgKey[..^7]);
                                    if (fgTex is not null)
                                    {
                                        var cleanedFg = CreateCleanedFieldGuideTexture(fgTex);
                                        var fgGl = cleanedFg ?? TextureCache.GetOrCreate(fgTex, 512);
                                        if (cleanedFg is not null)
                                            _cleanedFieldGuideTex = cleanedFg;
                                        if (fgGl is not null)
                                        {
                                        FortnitePorting.Rendering.Core.Scene.ActiveFarmFieldGuideTexture = fgGl;
                                        // Exact UE5 defaults from MF_Vega_BiomeC_CropPattern (CenterCM=(-85120,13568), SizeCM=(68480,68480))
                                        float fgCx = -851.2f, fgCy = 135.68f, fgSx = 684.8f, fgSy = 684.8f;
                                        var mfKey = UEParse.Provider.Files.Keys.FirstOrDefault(k =>
                                            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                            && k.Contains($"MF_{mapPrefixMp}_BiomeC_CropPattern.uasset", StringComparison.OrdinalIgnoreCase));
                                        if (mfKey is not null)
                                        {
                                            var mfPkg = UEParse.Provider.LoadPackage(mfKey[..^7]);
                                            foreach (var ex in mfPkg.GetExports())
                                            {
                                                if (!ex.ExportType.Contains("Constant2Vector", StringComparison.OrdinalIgnoreCase)) continue;
                                                if (!ex.TryGetValue(out float rVal, "R") || !ex.TryGetValue(out float gVal, "G")) continue;
                                                var desc = ex.TryGetValue(out string dStr, "Desc") ? dStr : string.Empty;
                                                if (desc.Contains("full size", StringComparison.OrdinalIgnoreCase))
                                                {
                                                    fgSx = Math.Max(1.0f, rVal * 0.01f);
                                                    fgSy = Math.Max(1.0f, gVal * 0.01f);
                                                }
                                                else if (desc.Contains("center", StringComparison.OrdinalIgnoreCase))
                                                {
                                                    fgCx = rVal * 0.01f;
                                                    fgCy = gVal * 0.01f;
                                                }
                                            }
                                        }
                                        FortnitePorting.Rendering.Core.Scene.ActiveFarmFieldGuideBounds = new Vector4(
                                            fgCx - fgSx * 0.5f,
                                            fgCy - fgSy * 0.5f,
                                            1.0f / fgSx,
                                            1.0f / fgSy);
                                        Log.Information("[TERRAIN] Bound real farm assets: ColorProj={Col} FieldGuide={Fg} Wheat={Wht} FG_Bounds=({Cx:0.0},{Cy:0.0},{Sx:0.0}x{Sy:0.0}) cleaned={Cleaned}",
                                            farmColorProjAsset?.Name ?? "none", fgTex.Name, masterFarmlandAsset?.Name ?? "none", fgCx, fgCy, fgSx, fgSy, cleanedFg is not null);
                                        }
                                    }
                                }
                                catch (Exception fgEx)
                                {
                                    Log.Warning("[TERRAIN] Failed loading farm field guide '{Key}': {Msg}", fgKey, fgEx.Message);
                                }
                            }
                        }
                        FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ActiveLgtVarietyCount = lgtVarietyCount;
                        FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.HasGrassAlphaCutout = grassAlphaTex is not null;
                        if ((gameGrassMesh is not null && !string.Equals(FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ActiveGrassMeshName, gameGrassMesh.Name, StringComparison.OrdinalIgnoreCase))
                            || (accentGrassMesh is not null && !string.Equals(FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ActiveAccentMeshName, accentGrassMesh.Name, StringComparison.OrdinalIgnoreCase)))
                        {
                            FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ResetSharedResources();
                            if (gameGrassMesh is not null && FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.TrySetGameGrassMesh(gameGrassMesh))
                            {
                                Log.Information("3D Viewer loaded real UE5 Fortnite grass mesh: {Name}", gameGrassMesh.Name);
                            }
                            if (accentGrassMesh is not null && FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.TrySetAccentGrassMesh(accentGrassMesh))
                            {
                                Log.Information("3D Viewer loaded real UE5 LGT accent variety mesh: {Name}", accentGrassMesh.Name);
                            }
                        }
                        Log.Information("LGT_VARIETIES_ACTIVE={Count} Primary='{Primary}' Accent='{Accent}' HasAlphaCutout={Alpha}",
                            lgtVarietyCount, gameGrassMesh?.Name ?? "Procedural", accentGrassMesh?.Name ?? "None", grassAlphaTex is not null);
                        if (waterNormalAsset is not null && TextureCache.GetOrCreate(waterNormalAsset, 512) is { } waterNormGl)
                        {
                            Scene.ActiveWaterNormalTexture = waterNormGl;
                        }
                        if (waterFoamAsset is not null && TextureCache.GetOrCreate(waterFoamAsset, 512) is { } waterFoamGl)
                        {
                            Scene.ActiveWaterFoamTexture = waterFoamGl;
                        }
                        if (foliageGrassAsset is not null && TextureCache.GetOrCreate(foliageGrassAsset, 512) is { } folGrassGl)
                        {
                            Scene.ActiveGrassDetailTexture = folGrassGl;
                        }
                        if (biomeMaskAsset is not null && TextureCache.GetOrCreate(biomeMaskAsset, 1024) is { } biomeGl)
                        {
                            sharedTerrainMat.SpecularMasks[0] = biomeGl;
                            sharedTerrainMat.UseLayers = true;
                            Scene.ActiveRvtTexture = biomeGl;
                            Scene.ActiveBiomeMaskBounds = rvtWorldBounds;
                            Scene.ActiveBiomeMaskUvScale = 0.5f;
                            if (mapInfo is not null && imgW > 0)
                            {
                                Scene.ActiveRvtParams = new Vector4(effectiveMapScale, effectiveXOff, effectiveYOff, 1.0f / (2.0f * imgW));
                                Scene.ActiveRvtRotateGrid = mapInfo.RotateGrid;
                            }
                        }
                        else
                        {
                            Scene.ActiveBiomeMaskBounds = rvtWorldBounds;
                        }

                        var builtScatterLayers = new List<FortnitePorting.Rendering.Renderers.GroundScatterLayerConfig>(scatterDefs.Count);
                        foreach (var sd in scatterDefs)
                        {
                            var cfg = new FortnitePorting.Rendering.Renderers.GroundScatterLayerConfig
                            {
                                Kind = sd.Kind,
                                Name = sd.Name,
                                MaxDistance = sd.MaxDistance,
                                WindScale = sd.WindScale,
                                SlopeAlign = sd.SlopeAlign,
                                AlphaCutout = sd.AlphaCutout,
                                IsFoliageScatter = sd.IsFoliageScatter,
                                UseInstanceTint = sd.UseInstanceTint,
                                LayerTint = sd.LayerTint,
                                DensityScale = sd.DensityScale,
                                DiffuseTex = sd.Diffuse is not null ? TextureCache.GetOrCreate(sd.Diffuse, 512) : null,
                                NormalTex = sd.Normal is not null ? TextureCache.GetOrCreate(sd.Normal, 512) : null,
                                MaskTex = sd.Mask is not null ? TextureCache.GetOrCreate(sd.Mask, 512) : null,
                                PendingVerts = sd.Verts,
                                PendingIndices = sd.Indices,
                                PendingLod1Verts = sd.Lod1Verts,
                                PendingLod1Indices = sd.Lod1Indices
                            };
                            cfg.EnsureMeshUploaded();
                            builtScatterLayers.Add(cfg);
                            _activeScatterLayers.Add(cfg);
                        }

                        var root = new Actor("MapTerrainRoot");
                        root.Components.Add(new SpatialComponent("TerrainRoot", Transform.Identity));
                        matTcs.TrySetResult((sharedTerrainMat, imgW, imgH, root, builtScatterLayers));
                    }
                    catch (Exception ex)
                    {
                        matTcs.TrySetException(ex);
                    }
                });

                var (sharedTerrainMat, imgW, imgH, root, activeScatterLayers) = await matTcs.Task;
                var hasTexturedWildflowers = activeScatterLayers.Any(l => l.Kind == FortnitePorting.Rendering.Renderers.EScatterLayerKind.Wildflowers);
                var terrainScatterLayers = activeScatterLayers.Where(l => l.Kind != FortnitePorting.Rendering.Renderers.EScatterLayerKind.FallenLeaves).ToArray();
                var newHeightSampler = new FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TerrainHeightSampler();
                var heightSamplerLock = new Lock();
                var scatterCounts = new int[terrainScatterLayers.Length];

                // Build fast 4m OBB occlusion grid from all placed solid buildings/sidewalks/floors on GL thread
                // so 3D terrain grass never pokes through concrete plazas, patios, stairs, or building interiors!
                var useStructExcl = EnableGrassStructureExclusion;
                Scene.GrassInteractionStats = new FortnitePorting.Rendering.Core.TerrainInteractionStats
                {
                    StructureExclusionEnabled = useStructExcl
                };
                FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.LastBlockedByWaterCount = 0;
                FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.FoliageOcclusionGrid? terrainOccGrid = null;
                if (useStructExcl)
                {
                    if (Context is not null)
                    {
                        var occSnapTcs = new TaskCompletionSource<(List<(FBox Bounds, Matrix4 World)> Items, int Skipped)>(TaskCreationOptions.RunContinuationsAsynchronously);
                        Context.EnqueueCommand(() => occSnapTcs.TrySetResult(SnapshotFoliageOccluders()));
                        var (occItems, occSkipped) = await occSnapTcs.Task;
                        terrainOccGrid = await Task.Run(() => BuildFoliageOcclusionGridFromSnapshot(occItems, occSkipped));
                    }
                    else
                    {
                        terrainOccGrid = new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.FoliageOcclusionGrid();
                    }
                }
                Scene.ActiveGrassOcclusionGrid = terrainOccGrid;
                var grassGenTicks = 0L;
                var scatterGenTicks = 0L;

                // Step 2: Parallel CPU landscape mesh generation in batches to maximize multi-core speed & minimize peak RAM!
                var added = 0;
                long addedTris = 0;
                var totalFoliageTufts = 0;
                var foliageWaterY = detectedWaterY ?? -0.50f;
                var terrainMinX = float.MaxValue;
                var terrainMaxX = float.MinValue;
                var terrainMinZ = float.MaxValue;
                var terrainMaxZ = float.MinValue;
                var terrainMinY = float.MaxValue;
                var terrainMaxY = float.MinValue;
                var batchSize = Math.Clamp(Environment.ProcessorCount, 8, 16);
                var camPos = Scene?.ActiveCamera?.WorldPosition ?? Vector3.Zero;
                var terrainLohHeadroom = SystemStorageMonitor.IsConstrainedRamMachine ? 450L * 1024 * 1024 : 700L * 1024 * 1024;
                var nextTerrainLohThreshold = GC.GetTotalMemory(false) + terrainLohHeadroom;

                for (var batchStart = 0; batchStart < proxies.Count; batchStart += batchSize)
                {
                    var batchCount = Math.Min(batchSize, proxies.Count - batchStart);
                    var hasAccentMesh = !hasTexturedWildflowers && accentGrassMesh is not null && !string.Equals(FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.ActiveAccentMeshName, "None", StringComparison.OrdinalIgnoreCase);
                    var preparedBatch = new (string Name, FTransform Transform, FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PreparedLandscapeData? Data, FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage? Foliage, FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage? Accent, FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage?[]? Scatter)[batchCount];

                    Parallel.For(0, batchCount, new ParallelOptions { MaxDegreeOfParallelism = batchSize }, bi =>
                    {
                        var (proxy, fTransform) = proxies[batchStart + bi];
                        try
                        {
                            // When mipLevel < 0 (Auto LOD), PrepareLandscapeData builds a single Mip-0 VBO + 4 crack-free LOD IBOs + UE5 geomorphing deltas!
                            var effectiveMip = mipLevel;

                            Func<FVector, (float U, float V)>? uvMapper = null;
                            if (mapInfo is not null && imgW > 0 && imgH > 0)
                            {
                                var scale3D = fTransform.Scale3D;
                                var trans = fTransform.Translation;
                                var rot = fTransform.Rotation;
                                var minimapProj = mapInfo.ResolveMinimapProjection();
                                var mapScale = minimapProj.Scale;
                                var xOff = minimapProj.XOffset;
                                var yOff = minimapProj.YOffset;
                                var rotateGrid = mapInfo.RotateGrid;
                                var inv2W = 1.0f / (2.0f * imgW);
                                var inv2H = 1.0f / (2.0f * imgH);

                                uvMapper = localPos =>
                                {
                                    var scaled = new FVector(localPos.X * scale3D.X, localPos.Y * scale3D.Y, localPos.Z * scale3D.Z);
                                    var worldPos = rot.RotateVector(scaled) + trans;
                                    var rx = rotateGrid ? worldPos.Y : worldPos.X;
                                    var ry = rotateGrid ? -worldPos.X : worldPos.Y;
                                    var u = 0.5f + (rx * mapScale + xOff) * inv2W;
                                    var v = 0.5f + (ry * mapScale + yOff) * inv2H;
                                    return (u, v);
                                };
                            }

                            var data = FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PrepareLandscapeData(
                                proxy, effectiveMip, uvMapper, localScaleY: MathF.Max(MathF.Abs(fTransform.Scale3D.Z), 1f));
                            FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage? foliage = null;
                            FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage? accentFoliage = null;
                            FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage?[]? scatterBatch = null;
                            if (data is { } landscapeData)
                            {
                                var xf = new Transform(fTransform);
                                lock (heightSamplerLock)
                                    newHeightSampler.AddTile(landscapeData, xf);
                                var tGr0 = Stopwatch.GetTimestamp();
                                foliage = FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.GenerateTileInstances(
                                    landscapeData, xf, foliageWaterY, occlusionGrid: terrainOccGrid);
                                if (hasAccentMesh)
                                {
                                    accentFoliage = FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.GenerateAccentInstances(
                                        landscapeData, xf, foliageWaterY, occlusionGrid: terrainOccGrid);
                                }
                                Interlocked.Add(ref grassGenTicks, Stopwatch.GetTimestamp() - tGr0);
                                if (terrainScatterLayers.Length > 0)
                                {
                                    var tSc0 = Stopwatch.GetTimestamp();
                                    scatterBatch = new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.PreparedTileFoliage?[terrainScatterLayers.Length];
                                    for (var si = 0; si < terrainScatterLayers.Length; si++)
                                    {
                                        var kind = terrainScatterLayers[si].Kind;
                                        var colorFn = kind == FortnitePorting.Rendering.Renderers.EScatterLayerKind.Wheat ? farmWheatColorFn : null;
                                        if (kind == FortnitePorting.Rendering.Renderers.EScatterLayerKind.Wheat && colorFn is null)
                                            continue;
                                        scatterBatch[si] = FortnitePorting.Rendering.Renderers.GroundScatterRenderer.GenerateTerrainScatterForTile(
                                            kind, landscapeData, xf, foliageWaterY, terrainOccGrid, colorFn);
                                    }
                                    Interlocked.Add(ref scatterGenTicks, Stopwatch.GetTimestamp() - tSc0);
                                }
                            }
                            preparedBatch[bi] = (proxy.Name, fTransform, data, foliage, accentFoliage, scatterBatch);
                        }
                        catch (Exception ex)
                        {
                            Log.Warning("3D Viewer skipped terrain tile {Name}: {Message}", proxy.Name, ex.Message);
                        }
                    });

                    // Upload this batch immediately to GPU & release CPU vertex/index arrays!
                    var uploadTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Context?.EnqueueCommand(() =>
                    {
                        try
                        {
                            for (var bi = 0; bi < batchCount; bi++)
                            {
                                var item = preparedBatch[bi];
                                preparedBatch[bi] = default;
                                if (item.Data is not { } data) continue;

                                var meshActor = new MeshActor(item.Name, data, new Transform(item.Transform), sharedTerrainMat);
                                var b = meshActor.MeshComponent.Renderer.BoundingBox;
                                var wxMin = (b.Min.X * item.Transform.Scale3D.X + item.Transform.Translation.X) * 0.01f;
                                var wxMax = (b.Max.X * item.Transform.Scale3D.X + item.Transform.Translation.X) * 0.01f;
                                var wzMin = (b.Min.Y * item.Transform.Scale3D.Y + item.Transform.Translation.Y) * 0.01f;
                                var wzMax = (b.Max.Y * item.Transform.Scale3D.Y + item.Transform.Translation.Y) * 0.01f;
                                var wyMin = (b.Min.Z * item.Transform.Scale3D.Z + item.Transform.Translation.Z) * 0.01f;
                                var wyMax = (b.Max.Z * item.Transform.Scale3D.Z + item.Transform.Translation.Z) * 0.01f;
                                terrainMinX = MathF.Min(terrainMinX, MathF.Min(wxMin, wxMax));
                                terrainMaxX = MathF.Max(terrainMaxX, MathF.Max(wxMin, wxMax));
                                terrainMinZ = MathF.Min(terrainMinZ, MathF.Min(wzMin, wzMax));
                                terrainMaxZ = MathF.Max(terrainMaxZ, MathF.Max(wzMin, wzMax));
                                terrainMinY = MathF.Min(terrainMinY, MathF.Min(wyMin, wyMax));
                                terrainMaxY = MathF.Max(terrainMaxY, MathF.Max(wyMin, wyMax));
                                root.Children.Add(meshActor);
                                added++;
                                addedTris += meshActor.MeshComponent.Renderer.IndexCount / 3;

                                if (item.Foliage is { } tileFoliage && tileFoliage.Instances.Length > 0)
                                {
                                    var folActor = new Actor($"{item.Name}_Foliage");
                                    folActor.Components.Add(new MeshComponent(new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer(tileFoliage)));
                                    root.Children.Add(folActor);
                                    totalFoliageTufts += tileFoliage.Instances.Length;
                                }
                                if (item.Accent is { } accentTile && accentTile.Instances.Length > 0)
                                {
                                    var accActor = new Actor($"{item.Name}_FoliageAccent");
                                    accActor.Components.Add(new MeshComponent(new FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer(accentTile, isAccentVariety: true)));
                                    root.Children.Add(accActor);
                                    totalFoliageTufts += accentTile.Instances.Length;
                                }
                                if (item.Scatter is { } scatterArr)
                                {
                                    for (var si = 0; si < scatterArr.Length; si++)
                                    {
                                        if (scatterArr[si] is not { } sb || sb.Instances.Length == 0) continue;
                                        var scActor = new Actor($"{item.Name}_Scatter_{terrainScatterLayers[si].Kind}");
                                        scActor.Components.Add(new MeshComponent(new FortnitePorting.Rendering.Renderers.GroundScatterRenderer(terrainScatterLayers[si], sb)));
                                        root.Children.Add(scActor);
                                        scatterCounts[si] += sb.Instances.Length;
                                    }
                                }
                            }
                            uploadTcs.TrySetResult();
                        }
                        catch (Exception ex)
                        {
                            uploadTcs.TrySetException(ex);
                        }
                    });
                    await uploadTcs.Task;
                    var tilesDone = Math.Min(batchStart + batchCount, proxies.Count);
                    var tilePct = proxies.Count > 0 ? (int)(tilesDone * 100L / proxies.Count) : 100;
                    TaskService.PostDispatcher(() =>
                        SceneStatsText = $"Loading Terrain {tilePct}% ({tilesDone}/{proxies.Count} tiles)...");
                    if (mipLevel <= 1)
                        CompactLohAdaptive(ref nextTerrainLohThreshold, terrainLohHeadroom);
                }

                _terrainHeightSampler = newHeightSampler;
                if (terrainScatterLayers.Length > 0)
                {
                    var scSummary = string.Join(", ", terrainScatterLayers.Select((l, idx) => $"{l.Kind}={scatterCounts[idx]:N0}({l.Name})"));
                    Log.Information("[SCATTER] Loaded real LGT scatter layers: {Summary}", scSummary);
                }

                // Step 2b: Load any UE5 MeshPartition (CompiledSection) terrain worlds (e.g. Start/Lobby Island on Vega_Map)
                // directly when Show 3D Terrain is toggled, skipping tiles already streamed into PreviewRoot.
                if (meshPartitionWorlds.Count > 0)
                {
                    try
                    {
                        var mpMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                        mpMeta.WorldFlags = EWorldFlags.Actors | EWorldFlags.InstancedFoliage;
                        mpMeta.SkipLandscapeActors = true;
                        var mpExports = await Exporter.ExportWorldChunkForViewerAsync(meshPartitionWorlds, mpMeta);
                        if (mpExports.Length > 0)
                        {
                            var existingMpNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            if (PreviewRoot is not null)
                            {
                                var scanStack = new Stack<Actor>();
                                scanStack.Push(PreviewRoot);
                                while (scanStack.Count > 0)
                                {
                                    var a = scanStack.Pop();
                                    if (a.Name.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase))
                                        existingMpNames.Add(a.Name);
                                    for (var ci = 0; ci < a.Children.Count; ci++)
                                        scanStack.Push(a.Children[ci]);
                                }
                            }
                            var mpAdded = 0;
                            var mpTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            Context?.EnqueueCommand(() =>
                            {
                                try
                                {
                                    UObject? dummyFirst = null, dummySkel = null;
                                    var dummyCount = 0;
                                    long dummyTris = 0;
                                    var dummyMax = 0f;
                                    foreach (var mexp in mpExports)
                                    {
                                        foreach (var em in mexp.Meshes)
                                        {
                                            if (!em.Name.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase)) continue;
                                            if (existingMpNames.Contains(em.Name)) continue;
                                            SpawnExportMesh(em, root, null, null, 0, skipMaterials: false, isWorldScene: true,
                                                ref dummyFirst, ref dummySkel, ref dummyCount, ref dummyTris, ref dummyMax);
                                            mpAdded++;
                                        }
                                    }
                                    mpTcs.TrySetResult();
                                }
                                catch (Exception ex) { mpTcs.TrySetException(ex); }
                            });
                            await mpTcs.Task;
                            if (mpAdded > 0)
                                Log.Information("3D Viewer LoadMapTerrain spawned {Count} missing MeshPartition (CompiledSection) terrain tile(s)!", mpAdded);
                        }
                    }
                    catch (Exception mpEx)
                    {
                        Log.Warning("LoadMapTerrain MeshPartition spawn failed: {Msg}", mpEx.Message);
                    }
                }

                // Step 3: Pre-extract cooked UE5 water geometry completely off the render thread (eliminates 50+ ms cmd stall!)
                var waterYPre = detectedWaterY ?? -0.46f;
                var waterSw = Stopwatch.StartNew();
                var preparedOceans = new List<(string Name, FTransform Transform, FortnitePorting.Rendering.Renderers.WaterRenderer.PreparedWaterBodyData Data)>();
                var preparedWaterBodies = new List<(string Name, FTransform Transform, FortnitePorting.Rendering.Renderers.WaterRenderer.PreparedWaterBodyData Data)>();
                if (added > 0)
                {
                    foreach (var (ocActor, ocTransform) in oceanBodies)
                    {
                        if (FortnitePorting.Rendering.Renderers.WaterRenderer.PrepareFromWaterBodyActor(ocActor, isOceanMesh: true, baseOceanY: waterYPre) is { } ocData)
                            preparedOceans.Add((ocActor.Name, ocTransform, ocData));
                    }
                    foreach (var (wbActor, wbTransform) in waterBodies)
                    {
                        if (FortnitePorting.Rendering.Renderers.WaterRenderer.PrepareFromWaterBodyActor(wbActor, isOceanMesh: false, baseOceanY: waterYPre) is { } wbData)
                            preparedWaterBodies.Add((wbActor.Name, wbTransform, wbData));
                    }
                }
                waterSw.Stop();

                var finishTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        var waterY = waterYPre;
                        var spawnedWaterBodies = 0;
                        var spawnedOceanMeshes = 0;
                        if (added > 0)
                        {
                            _baseWaterLevel = waterY;
                            if (Scene is not null)
                                Scene.RenderSettings.WaterLevel = _baseWaterLevel + WaterLevel;
                            TaskService.PostDispatcher(() =>
                            {
                                WaterLevel = 0.0f;
                                WaterBaseElevationHint = $"0.00 m = map ocean ({waterY:0.00} m)";
                            });

                            foreach (var (ocName, ocTransform, ocData) in preparedOceans)
                            {
                                if (_streamedWaterBodyNames.Contains(ocName)) continue;
                                var ocMeshComp = FortnitePorting.Rendering.Renderers.WaterRenderer.CreateMeshComponent(ocData);
                                ocMeshComp.Transform = new Transform(ocTransform);
                                var oceanActor = new Actor(ocName);
                                oceanActor.Components.Add(ocMeshComp);
                                root.Children.Add(oceanActor);
                                spawnedOceanMeshes++;
                            }

                            if (spawnedOceanMeshes > 0)
                            {
                                var horizonActor = new Actor("OceanHorizonRing");
                                foreach (var chunk in FortnitePorting.Rendering.Renderers.WaterRenderer.CreateOuterOceanRingChunks(1340f, 8000f, waterY))
                                    horizonActor.Components.Add(chunk);
                                root.Children.Add(horizonActor);
                            }
                            else
                            {
                                var waterActor = new Actor("OceanWater");
                                waterActor.Components.Add(new FortnitePorting.Rendering.Renderers.WaterMeshComponent(-3200f, 3200f, -3200f, 3200f, waterY));
                                root.Children.Add(waterActor);
                            }

                            var dupSkippedAttach = 0;
                            foreach (var (wbName, wbTransform, wbData) in preparedWaterBodies)
                            {
                                if (_streamedWaterBodyNames.Contains(wbName))
                                {
                                    dupSkippedAttach++;
                                    continue;
                                }
                                var wbMeshComp = FortnitePorting.Rendering.Renderers.WaterRenderer.CreateMeshComponent(wbData);
                                wbMeshComp.Transform = new Transform(wbTransform);
                                var localWaterActor = new Actor(wbName);
                                localWaterActor.Components.Add(wbMeshComp);
                                root.Children.Add(localWaterActor);
                                spawnedWaterBodies++;
                            }
                            if (dupSkippedAttach > 0)
                                Log.Information("3D Viewer LoadMapTerrain skipped {Count} water body(ies) already spawned by cell streaming (zero duplicate overdraw!)", dupSkippedAttach);
                        }
                        Scene.GrassInteractionStats.WaterBuildMs = waterSw.Elapsed.TotalMilliseconds;
                        Scene.GrassInteractionStats.WaterOceanMeshes = spawnedOceanMeshes;
                        Scene.GrassInteractionStats.WaterBodiesCount = Math.Max(Scene.GrassInteractionStats.WaterBodiesCount, spawnedWaterBodies);
                        Scene.GrassInteractionStats.GrassGenMs = grassGenTicks * 1000.0 / Stopwatch.Frequency;
                        Scene.GrassInteractionStats.GrassTuftsKept = totalFoliageTufts;
                        Scene.GrassInteractionStats.GrassBlockedByWater = FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.LastBlockedByWaterCount;
                        Scene.GrassInteractionStats.ScatterGenMs = scatterGenTicks * 1000.0 / Stopwatch.Frequency;
                        Scene.GrassInteractionStats.ScatterKept = scatterCounts.Sum(c => (long)c);

                        _terrainRoot = root;
                        PreviewRoot?.Children.Add(root);

                        // Bake universal 1024x1024 world-space UE5 RVT (Albedo RGB + True Grass Mask Alpha) directly from loaded terrain!
                        var bakeBounds = rvtWorldBounds;
                        if (bakeBounds.Z <= 0f && terrainMaxX > terrainMinX + 10f && terrainMaxZ > terrainMinZ + 10f)
                        {
                            var padX = (terrainMaxX - terrainMinX) * 0.02f;
                            var padZ = (terrainMaxZ - terrainMinZ) * 0.02f;
                            bakeBounds = new Vector4(
                                terrainMinX - padX,
                                terrainMinZ - padZ,
                                1f / ((terrainMaxX - terrainMinX) + padX * 2f),
                                1f / ((terrainMaxZ - terrainMinZ) + padZ * 2f));
                            Scene.ActiveBiomeMaskBounds = bakeBounds;
                        }
                        if (added > 0 && bakeBounds.Z > 0f)
                        {
                            Scene.BakeRvtFromTerrain(root, bakeBounds, 1024);
                        }
                        Log.Information("3D Viewer loaded terrain in {Ms}ms (Mip {Mip}, Grass={Grass}, Gravel={Gravel}, Sand={Sand}, Cliff={Cliff}, WaterNorm={WN}, WaterFoam={WF}, WaterY={WaterY:0.00}m, CookedOceanMeshes={OM}, LocalWaterBodies={WB}, Gen3DFoliageTufts={Foliage:N0}, TerrainY=[{MinY:0.0}..{MaxY:0.0}]m): {Tiles} tiles, {Tris} tris",
                            terrainSw.ElapsedMilliseconds, mipLevel,
                            realGrassAsset?.Name ?? "none", realGravelAsset?.Name ?? "none", realSandAsset?.Name ?? "none", realMudAsset?.Name ?? "none",
                            waterNormalAsset?.Name ?? "none", waterFoamAsset?.Name ?? "none",
                            waterY, spawnedOceanMeshes, spawnedWaterBodies, totalFoliageTufts, terrainMinY, terrainMaxY, added, addedTris);
                        DebugSessionLogger.LogSnapshot("LoadMapTerrain", terrainSw.ElapsedMilliseconds,
                            $"Mip={mipLevel} | Tiles={added} | Tris={addedTris} | FoliageTufts={totalFoliageTufts} | Ocean={spawnedOceanMeshes} | WaterBodies={spawnedWaterBodies}");

                        finishTcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        finishTcs.TrySetException(ex);
                    }
                    finally
                    {
                        TaskService.PostDispatcher(() => IsLoadingTerrain = false);
                    }
                });
                await finishTcs.Task;

                // Generate biome-matched 3D grass on upward-facing RVT rocks & giant turtle shells!
                await RebuildRvtSurfaceFoliageAsync();

                // Free raw decoded heightmap/weightmap CPU planes immediately after GPU upload (non-blocking background GC -> zero 1-second render freeze!)
                CUE4Parse_Conversion.Dto.LandscapeMipCache.Clear();
                _ = Task.Run(TrimWorkingSetBackground);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to load map terrain");
                TaskService.PostDispatcher(() =>
                {
                    IsLoadingTerrain = false;
                    _suppressTerrainToggle = true;
                    ShowTerrain = false;
                    _suppressTerrainToggle = false;
                });
            }
            finally
            {
                _glHeavyLoadGate.Release();
            }
        });
    }

}
