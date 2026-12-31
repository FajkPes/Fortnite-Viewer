using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
    private static readonly Lock _scatterLoadLogLock = new();

    private readonly record struct ScatterLayerDef(
        FortnitePorting.Rendering.Renderers.EScatterLayerKind Kind,
        string Name,
        float[] Verts,
        uint[] Indices,
        float[]? Lod1Verts,
        uint[]? Lod1Indices,
        UTexture2D? Diffuse,
        UTexture2D? Normal,
        UTexture2D? Mask,
        float MaxDistance,
        float WindScale,
        float SlopeAlign,
        bool AlphaCutout,
        bool UseInstanceTint,
        Vector3 LayerTint,
        float DensityScale,
        bool IsFoliageScatter = true);

    private async Task<List<ScatterLayerDef>> LoadGroundScatterLayerDefsAsync(string? mapName)
    {
        var defs = new List<ScatterLayerDef>(5);
        var provider = UEParse.Provider;
        if (provider is null) return defs;

        var prefix = (mapName ?? string.Empty).Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        var mapLgts = new List<string>();
        var sharedLgts = new List<string>();
        foreach (var k in provider.Files.Keys)
        {
            if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || !k.Contains("/LGT_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrEmpty(prefix) && k.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                mapLgts.Add(k);
            else if (k.Contains("Hermes/", StringComparison.OrdinalIgnoreCase) || k.Contains("Hera/", StringComparison.OrdinalIgnoreCase))
                sharedLgts.Add(k);
        }

        string? FindLgt(params string[] tokens)
        {
            foreach (var tok in tokens)
            {
                var hit = mapLgts.FirstOrDefault(k => Path.GetFileNameWithoutExtension(k).Contains(tok, StringComparison.OrdinalIgnoreCase));
                if (hit is not null) return hit;
            }
            foreach (var tok in tokens)
            {
                var hit = sharedLgts.FirstOrDefault(k => Path.GetFileNameWithoutExtension(k).Contains(tok, StringComparison.OrdinalIgnoreCase));
                if (hit is not null) return hit;
            }
            return null;
        }

        static (UTexture2D? Diff, UTexture2D? Norm, UTexture2D? Mask) ExtractMeshTextures(UStaticMesh sm)
        {
            UTexture2D? diff = null, norm = null, mask = null;
            if (sm.Materials is not { Length: > 0 }) return (null, null, null);
            foreach (var mp in sm.Materials)
            {
                if (mp?.Load<UMaterialInstanceConstant>() is not { } mic) continue;
                foreach (var tp in mic.TextureParameterValues)
                {
                    var pn = tp.Name ?? string.Empty;
                    var tex = tp.ParameterValue?.Load<UTexture2D>();
                    if (tex is null) continue;
                    if (diff is null && (pn.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) || pn.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)))
                        diff = tex;
                    else if (norm is null && pn.Contains("Normal", StringComparison.OrdinalIgnoreCase))
                        norm = tex;
                    else if (mask is null && (pn.Contains("Mask2D", StringComparison.OrdinalIgnoreCase) || pn.Contains("OpacityMask", StringComparison.OrdinalIgnoreCase) || tex.Name.EndsWith("_OBR", StringComparison.OrdinalIgnoreCase)))
                        mask = tex;
                }
                if (diff is not null) break;
            }
            return (diff, norm, mask);
        }

        async Task<UStaticMesh?> PickMeshFromLgtAsync(string? lgtKey, Func<string, bool>? nameFilter = null)
        {
            if (lgtKey is null) return null;
            try
            {
                var obj = await provider.SafeLoadPackageObjectAsync<UObject>(lgtKey[..^7]);
                if (obj is null || !obj.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] varieties, "GrassVarieties") || varieties is not { Length: > 0 })
                    return null;
                UStaticMesh? fallback = null;
                foreach (var v in varieties)
                {
                    if (v.GetOrDefault<global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?>("GrassMesh")?.Load<UStaticMesh>() is not { } sm)
                        continue;
                    if (sm.Name.Contains("Motes", StringComparison.OrdinalIgnoreCase)) continue;
                    fallback ??= sm;
                    if (nameFilter is null || nameFilter(sm.Name))
                        return sm;
                }
                return nameFilter is null ? fallback : null;
            }
            catch (Exception ex)
            {
                lock (_scatterLoadLogLock)
                    Log.Warning("[SCATTER] Failed loading LGT '{Key}': {Msg}", lgtKey, ex.Message);
                return null;
            }
        }

        // 1. Gravel / Scree Pebbles (real cooked UE5 L1=268t -> L2=134t)
        var gravelMesh = await PickMeshFromLgtAsync(FindLgt("Gravel01", "Gravel", "Scree01"), n => n.Contains("Gravel", StringComparison.OrdinalIgnoreCase));
        if (gravelMesh is not null && FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TryExtractScatterMeshPair(gravelMesh, 280, 140, 0.24f, 0.65f, out var gv, out var gi, out var gv1, out var gi1))
        {
            var (gd, gn, _) = ExtractMeshTextures(gravelMesh);
            if (gd is not null)
            {
                defs.Add(new ScatterLayerDef(FortnitePorting.Rendering.Renderers.EScatterLayerKind.GravelPebbles, gravelMesh.Name, gv, gi, gv1, gi1, gd, gn, null,
                    MaxDistance: 52f, WindScale: 0f, SlopeAlign: 0.92f, AlphaCutout: false, UseInstanceTint: false,
                    LayerTint: new Vector3(0.76f, 0.71f, 0.64f), DensityScale: 1.0f, IsFoliageScatter: false));
                defs.Add(new ScatterLayerDef(FortnitePorting.Rendering.Renderers.EScatterLayerKind.SandPebbles, $"{gravelMesh.Name}_Sand", gv, gi, gv1, gi1, gd, gn, null,
                    MaxDistance: 56f, WindScale: 0f, SlopeAlign: 0.94f, AlphaCutout: false, UseInstanceTint: false,
                    LayerTint: new Vector3(0.92f, 0.80f, 0.58f), DensityScale: 0.85f, IsFoliageScatter: false));
            }
        }

        // 2. Wildflowers (real cooked UE5 SM_Hermes_Wildflower_A_A L1=173t -> L2=51t with exact V=[0.01..0.50] atlas UVs!)
        var flowerMesh = await PickMeshFromLgtAsync(FindLgt("FlowerGroup01", "FlowerGroup", "Flower"), n => n.Contains("Flower", StringComparison.OrdinalIgnoreCase));
        if (flowerMesh is not null && FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TryExtractScatterMeshPair(flowerMesh, 180, 60, 0.56f, 0.85f, out var fv, out var fi, out var fv1, out var fi1))
        {
            var (fd, fn, fm) = ExtractMeshTextures(flowerMesh);
            if (fd is not null)
            {
                var useMask = fm is not null || fd.Format == global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_DXT5;
                defs.Add(new ScatterLayerDef(FortnitePorting.Rendering.Renderers.EScatterLayerKind.Wildflowers, flowerMesh.Name, fv, fi, fv1, fi1, fd, fn, fm,
                    MaxDistance: 65f, WindScale: 0.08f, SlopeAlign: 0.35f, AlphaCutout: useMask, UseInstanceTint: false,
                    LayerTint: new Vector3(1.0f, 0.98f, 1.0f), DensityScale: 1.0f));
            }
        }

        // 3. Unified Colored 3D Wheat (real cooked UE5 SM_Vega_Grass_Wheat_A_A L1=177t -> L2=84t, identical UVs & color across all field beds!)
        var wheatMesh = await PickMeshFromLgtAsync(FindLgt("LGT_Wheat", "Wheat"), n => n.Contains("Wheat", StringComparison.OrdinalIgnoreCase));
        if (wheatMesh is not null && FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TryExtractScatterMeshPair(wheatMesh, 190, 95, 1.15f, 1.05f, out var wv, out var wi, out var wv1, out var wi1))
        {
            var (wd, wn, wm) = ExtractMeshTextures(wheatMesh);
            if (wd is not null)
            {
                var useMask = wm is not null || wd.Format == global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_DXT5;
                defs.Add(new ScatterLayerDef(FortnitePorting.Rendering.Renderers.EScatterLayerKind.Wheat, wheatMesh.Name, wv, wi, wv1, wi1, wd, wn, wm,
                    MaxDistance: 145f, WindScale: 0.12f, SlopeAlign: 0.25f, AlphaCutout: useMask, UseInstanceTint: true,
                    LayerTint: new Vector3(1.06f, 1.02f, 0.96f), DensityScale: 1.0f, IsFoliageScatter: true));
            }
        }

        // 4. Biome-tinted Fallen Leaves under placed trees (real cooked UE5 SM_Hermes_LeavesScatter_A_A L0=115t -> L1=63t!)
        var leafMesh = await PickMeshFromLgtAsync(FindLgt("ForestFloor"), n => n.Contains("Leaves", StringComparison.OrdinalIgnoreCase) || n.Contains("Leaf", StringComparison.OrdinalIgnoreCase));
        if (leafMesh is not null && FortnitePorting.Rendering.Renderers.GroundScatterRenderer.TryExtractScatterMeshPair(leafMesh, 120, 70, 0.18f, 1.15f, out var lv, out var li, out var lv1, out var li1))
        {
            var (ld, ln, lm) = ExtractMeshTextures(leafMesh);
            if (ld is not null)
            {
                var useMask = lm is not null || ld.Format == global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_DXT5;
                defs.Add(new ScatterLayerDef(FortnitePorting.Rendering.Renderers.EScatterLayerKind.FallenLeaves, leafMesh.Name, lv, li, lv1, li1, ld, ln, lm,
                    MaxDistance: 68f, WindScale: 0f, SlopeAlign: 0.96f, AlphaCutout: useMask, UseInstanceTint: true,
                    LayerTint: Vector3.One, DensityScale: 1.0f));
            }
        }

        return defs;
    }

}
