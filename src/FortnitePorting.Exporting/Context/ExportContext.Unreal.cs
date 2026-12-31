using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.FastGeoStreaming;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using FortnitePorting.CUE4Parse.Extensions;
using FortnitePorting.CUE4Parse.Models.Unreal.Lights;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Shared.Extensions;
using Serilog;

namespace FortnitePorting.Exporting.Context;

public partial class ExportContext
{
    // Lightweight, lock-free, ZERO-UObject caches for 3D Viewer world streaming:
    // Niagara VFX extraction lives in ExportContext.Niagara.cs.
    private sealed record CachedComponentTemplate(
        string? StaticMeshPath,
        (int Slot, string Path)[]? OverrideMaterials,
        FVector? RelativeLocation,
        FRotator? RelativeRotation,
        FVector? RelativeScale3D,
        bool HiddenInGame = false,
        FLinearColor? CustomColor = null,
        FLinearColor? CustomColor2 = null);

    private sealed record CachedDoorInfo(
        string DoorMeshPath,
        FVector Offset,
        FRotator Rotation,
        bool IsDoubleDoor,
        string? DoubleDoorMeshPath);

    private sealed record CachedBpChild(
        string Name,
        string MeshPath,
        FVector Location,
        FRotator Rotation,
        FVector Scale,
        (int Slot, string Path)[]? OverrideMaterials,
        ExportTransform[]? Instances);

    private sealed record CachedActorTemplate(
        (int Index, string Path)[]? TextureData,
        CachedDoorInfo? Door,
        CachedBpChild[]? BlueprintChildren,
        FLinearColor? ActorColor = null,
        FLinearColor? ActorColor2 = null);

    private static bool IsEditorOnlyMeshPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return path.Contains("/Engine/EditorLandscapeResources/", StringComparison.OrdinalIgnoreCase)
               || path.Contains("SplineEditorMesh", StringComparison.OrdinalIgnoreCase)
               || path.Contains("/Engine/EditorMeshes/", StringComparison.OrdinalIgnoreCase)
               || path.Contains("/Engine/EngineMeshes/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidCustomColor(FLinearColor c, bool requirePositiveAlpha = false)
    {
        if (!float.IsFinite(c.R) || !float.IsFinite(c.G) || !float.IsFinite(c.B)) return false;
        if (requirePositiveAlpha && (!float.IsFinite(c.A) || c.A <= 0.05f)) return false;
        if (c.R < 0f || c.G < 0f || c.B < 0f || c.R > 4f || c.G > 4f || c.B > 4f) return false;
        var maxC = MathF.Max(c.R, MathF.Max(c.G, c.B));
        var minC = MathF.Min(c.R, MathF.Min(c.G, c.B));
        if (maxC <= 0.015f) return false;
        // Skip achromatic near-white CPD ONLY on non-snow actors (e.g. non-snow trees carrying neutral ~(0.85, 0.90, 0.88))
        if (c.A <= 0.05f && minC > 0.60f && (maxC - minC) < 0.18f) return false;
        // Skip default pure white (1,1,1) unless alpha > 0.05 (snow tint) and skip pure axis masks (1,0,0)/(0,1,0)/(0,0,1)
        if (c.A <= 0.05f && MathF.Abs(c.R - 1f) < 0.02f && MathF.Abs(c.G - 1f) < 0.02f && MathF.Abs(c.B - 1f) < 0.02f) return false;
        var isAxisMask = (c.R >= 0.96f && c.G <= 0.01f && c.B <= 0.01f)
                         || (c.G >= 0.96f && c.R <= 0.01f && c.B <= 0.01f)
                         || (c.B >= 0.96f && c.R <= 0.01f && c.G <= 0.01f);
        return !isAxisMask;
    }

    private int _levelInstanceDepth;
    private HashSet<string>? _visitedLevelInstances;

    private static readonly Regex Ue5MainGridHlodRegex = new(
        @"_MainGrid_L(\d+)_X(-?\d+)_Y(-?\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Ue5HlodGridRegex = new(
        @"_HLOD(\d+)_(?:(\d+)m_\d+m_)?L(\d+)_X(-?\d+)_Y(-?\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static bool TryParseUe5HlodGridCoord(string? text, out int gx, out int gz, out float sizeMeters)
    {
        gx = 0;
        gz = 0;
        sizeMeters = 0f;
        if (string.IsNullOrEmpty(text)) return false;

        var mMain = Ue5MainGridHlodRegex.Match(text);
        if (mMain.Success
            && int.TryParse(mMain.Groups[1].Value, out var lvl)
            && int.TryParse(mMain.Groups[2].Value, out gx)
            && int.TryParse(mMain.Groups[3].Value, out gz))
        {
            sizeMeters = 128f * (1 << Math.Clamp(lvl, 0, 5));
            return true;
        }

        var mHlod = Ue5HlodGridRegex.Match(text);
        if (mHlod.Success
            && int.TryParse(mHlod.Groups[1].Value, out var hlodIdx)
            && int.TryParse(mHlod.Groups[3].Value, out var hLvl)
            && int.TryParse(mHlod.Groups[4].Value, out gx)
            && int.TryParse(mHlod.Groups[5].Value, out gz))
        {
            var baseSize = mHlod.Groups[2].Success && float.TryParse(mHlod.Groups[2].Value, out var parsedBase)
                ? parsedBase
                : (hlodIdx >= 1 ? 512f : 256f);
            sizeMeters = baseSize * (1 << Math.Clamp(hLvl, 0, 4));
            return true;
        }

        return false;
    }

    private static readonly string[] TreeAssetKeywords =
    [
        "Tree", "Pine", "Palm", "Oak", "Birch", "Maple", "Cypress", "Willow", "Sakura",
        "Wisteria", "Katsura", "Balsa", "Acacia", "Banyan", "Alder", "Beech", "Plumeria",
        "Bamboo", "StranglerFig", "Poplar", "Spruce", "Cedar", "Redwood", "Juniper",
        "Fir", "Aspen", "Sequoia", "Mangrove", "Eucalyptus"
    ];

    private static bool IsLikelyTreeAssetName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (var kw in TreeAssetKeywords)
        {
            if (kw.Length <= 4)
            {
                var idx = 0;
                while ((idx = name.IndexOf(kw, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    var leftOk = idx == 0 || !char.IsLetter(name[idx - 1]);
                    var rightIdx = idx + kw.Length;
                    var rightOk = rightIdx >= name.Length || !char.IsLetter(name[rightIdx]);
                    if (leftOk && rightOk)
                        return true;
                    idx += kw.Length;
                }
            }
            else if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static void TagHlodMetadataRecursive(ExportMesh m, int tier, bool hasGrid, int gx, int gz, float sizeMeters, bool isImpostorOnly = false)
    {
        m.HlodLevel = tier;
        m.HlodGridLayer = (hasGrid && sizeMeters >= 255f) ? (byte)1 : (byte)(tier >= 2 ? 2 : 0);
        if (hasGrid)
        {
            m.HasExplicitHlodGrid = true;
            m.HlodGridX = gx;
            m.HlodGridZ = gz;
            m.HlodGridSizeMeters = sizeMeters;
        }
        if (isImpostorOnly)
            m.IsImpostorOnlyProxy = true;
        foreach (var ch in m.Children)
            TagHlodMetadataRecursive(ch, tier, hasGrid, gx, gz, sizeMeters, isImpostorOnly);
    }

    internal static (FLinearColor? Color1, FLinearColor? Color2) ExtractCustomPrimitiveColors(UObject obj)
    {
        FLinearColor? c1 = null;
        FLinearColor? c2 = null;
        if (obj.TryGetValue(out FStructFallback cpd, "CustomPrimitiveData")
            && cpd.TryGetValue(out float[] data, "Data")
            && data is { Length: >= 3 })
        {
            var cand1 = new FLinearColor(data[0], data[1], data[2], data.Length >= 4 ? Math.Clamp(data[3], 0f, 1f) : 0f);
            if (IsValidCustomColor(cand1, requirePositiveAlpha: false))
            {
                c1 = cand1;
                if (data.Length >= 20)
                {
                    var cand2 = new FLinearColor(data[17], data[18], data[19], data.Length >= 21 ? Math.Clamp(data[20], 0f, 1f) : 0f);
                    if (IsValidCustomColor(cand2, requirePositiveAlpha: false))
                        c2 = cand2;
                }
            }
        }
        return (c1, c2);
    }

    private static void SplitAndAddIsmWithCustomData<T>(
        ICollection<T> target,
        ExportMesh template,
        List<ExportTransform> transforms,
        float[]? compCpd,
        float[]? perInstCpd,
        int numCustomDataFloats) where T : ExportObject
    {
        if (transforms.Count == 0) return;
        // MeshComponent(ismComp) already populates template.Instances from GetInstances()/PerInstanceSMData;
        // clear first so SplitAndAddIsmWithCustomData never duplicates every HLOD instance 2x!
        template.Instances.Clear();

        FLinearColor? fallbackCpd = template.CustomPrimitiveColor;
        if (fallbackCpd is null && compCpd is { Length: >= 3 })
        {
            var cand = new FLinearColor(compCpd[0], compCpd[1], compCpd[2], compCpd.Length >= 4 ? Math.Clamp(compCpd[3], 0f, 1f) : 0f);
            if (IsValidCustomColor(cand, requirePositiveAlpha: false))
                fallbackCpd = cand;
        }

        if (perInstCpd is { Length: >= 3 })
        {
            var stride = numCustomDataFloats > 0 ? numCustomDataFloats : Math.Max(perInstCpd.Length / Math.Max(transforms.Count, 1), 3);
            if (stride >= 3)
            {
                var buckets = new Dictionary<(int R, int G, int B, int S), (FLinearColor? Color, List<ExportTransform> List)>();
                for (var ii = 0; ii < transforms.Count; ii++)
                {
                    var off = ii * stride;
                    FLinearColor? col = fallbackCpd;
                    var key = (-1, -1, -1, -1);
                    if (off + 2 < perInstCpd.Length)
                    {
                        var snow = (stride >= 4 && off + 3 < perInstCpd.Length) ? Math.Clamp(perInstCpd[off + 3], 0f, 1f) : 0f;
                        var cand = new FLinearColor(perInstCpd[off], perInstCpd[off + 1], perInstCpd[off + 2], snow);
                        if (IsValidCustomColor(cand, requirePositiveAlpha: false))
                        {
                            col = cand;
                            key = ((int)MathF.Round(cand.R * 32f), (int)MathF.Round(cand.G * 32f), (int)MathF.Round(cand.B * 32f), (int)MathF.Round(snow * 16f));
                        }
                    }
                    if (!buckets.TryGetValue(key, out var bucket))
                    {
                        bucket = (col, new List<ExportTransform>());
                        buckets[key] = bucket;
                    }
                    bucket.List.Add(transforms[ii]);
                }

                if (buckets.Count == 1)
                {
                    var only = buckets.Values.First();
                    template.Instances.AddRange(only.List);
                    if (only.Color is { } c)
                    {
                        template.CustomPrimitiveColor = c;
                        template.CustomPrimitiveColorIsInstance = true;
                    }
                    target.Add((T)(ExportObject)template);
                    return;
                }

                var bIdx = 0;
                foreach (var (_, (col, list)) in buckets)
                {
                    var mesh = bIdx == 0 ? template : template with { Name = $"{template.Name}_c{bIdx}", Instances = [] };
                    mesh.Instances.AddRange(list);
                    if (col is { } c)
                    {
                        mesh.CustomPrimitiveColor = c;
                        mesh.CustomPrimitiveColorIsInstance = true;
                    }
                    target.Add((T)(ExportObject)mesh);
                    bIdx++;
                }
                return;
            }
        }

        template.Instances.AddRange(transforms);
        if (fallbackCpd is { } fc)
        {
            template.CustomPrimitiveColor = fc;
            template.CustomPrimitiveColorIsInstance = true;
        }
        target.Add((T)(ExportObject)template);
    }

    public static Func<string, bool>? ViewerIsStaticMeshCached;
    public static long ViewerSmCacheHits;
    public static long ViewerSmCacheMisses;
    public static long ViewerSmCacheAlreadyGeomCached;
    public static long StatActorTotal;
    public static long StatActorSkippedPre;
    public static long StatActorLoaded;
    public static long StatActorLoadTicks;
    public static long StatActorTplMiss;
    public static long StatActorTplTicks;
    public static long StatCompTplMiss;
    public static long StatCompTplTicks;
    public static long StatSmLoadTicks;
    public static long StatUnwrapMatCalls;
    public static long StatUnwrapMatTicks;
    public static long StatFastGeoCount;
    public static long StatFastGeoTicks;
    public static long StatHlodCount;
    public static long StatHlodTicks;
    public static long StatBpCreatedCount;
    public static long StatBpCreatedTicks;
    public static long StatLevelInstCount;
    public static long StatLevelInstTicks;
    public static long StatExportActorTicks;

    public static void ResetViewerLoadStats()
    {
        ViewerSmCacheHits = 0;
        ViewerSmCacheMisses = 0;
        ViewerSmCacheAlreadyGeomCached = 0;
        StatActorTotal = 0;
        StatActorSkippedPre = 0;
        StatActorLoaded = 0;
        StatActorLoadTicks = 0;
        StatActorTplMiss = 0;
        StatActorTplTicks = 0;
        StatCompTplMiss = 0;
        StatCompTplTicks = 0;
        StatSmLoadTicks = 0;
        StatUnwrapMatCalls = 0;
        StatUnwrapMatTicks = 0;
        StatFastGeoCount = 0;
        StatFastGeoTicks = 0;
        StatHlodCount = 0;
        StatHlodTicks = 0;
        StatBpCreatedCount = 0;
        StatBpCreatedTicks = 0;
        StatLevelInstCount = 0;
        StatLevelInstTicks = 0;
        StatExportActorTicks = 0;
    }

    public static string FormatViewerLoadBreakdown()
    {
        static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return $"Actors(tot={StatActorTotal}, skipPre={StatActorSkippedPre}, loaded={StatActorLoaded}) | "
             + $"SumThreadMs: ActorLoad={Ms(StatActorLoadTicks):0}ms, ActorBody={Ms(StatExportActorTicks):0}ms, "
             + $"ActorTpl={Ms(StatActorTplTicks):0}ms(miss={StatActorTplMiss}), CompTpl={Ms(StatCompTplTicks):0}ms(miss={StatCompTplMiss}), "
             + $"SmLoad={Ms(StatSmLoadTicks):0}ms(miss={ViewerSmCacheMisses}), UnwrapMat={Ms(StatUnwrapMatTicks):0}ms(calls={StatUnwrapMatCalls}), "
             + $"FastGeo={Ms(StatFastGeoTicks):0}ms(n={StatFastGeoCount}), Hlod={Ms(StatHlodTicks):0}ms(n={StatHlodCount}), "
             + $"BpCreated={Ms(StatBpCreatedTicks):0}ms(n={StatBpCreatedCount}), LevelInst={Ms(StatLevelInstTicks):0}ms(n={StatLevelInstCount})";
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedComponentTemplate> ViewerComponentTemplateCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedActorTemplate> ViewerActorTemplateCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh?> ViewerStaticMeshBatchCache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearViewerStaticMeshBatchCache()
    {
        ViewerStaticMeshBatchCache.Clear();
    }

    public static void ClearViewerBlueprintCaches()
    {
        ViewerComponentTemplateCache.Clear();
        ViewerActorTemplateCache.Clear();
        ViewerStaticMeshBatchCache.Clear();
    }

    internal global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh? LoadStaticMeshFast(FPackageIndex? meshIdx, string? fallbackPath = null)
    {
        var path = meshIdx?.ResolvedObject?.GetPathName() ?? fallbackPath;
        if (!Meta.ExportLocation.IsViewer)
            return meshIdx is { IsNull: false } ? meshIdx.LoadOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>() : null;

        if (string.IsNullOrEmpty(path))
            return meshIdx is { IsNull: false } ? meshIdx.LoadOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>() : null;

        if (ViewerStaticMeshBatchCache.TryGetValue(path, out var cached))
        {
            System.Threading.Interlocked.Increment(ref ViewerSmCacheHits);
            return cached;
        }
        System.Threading.Interlocked.Increment(ref ViewerSmCacheMisses);

        global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh? loaded = null;
        var smT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (meshIdx is { IsNull: false })
            loaded = meshIdx.LoadOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
        if (loaded is null)
            FileProvider.TryLoadPackageObject(path, out loaded);
        System.Threading.Interlocked.Add(ref StatSmLoadTicks, System.Diagnostics.Stopwatch.GetTimestamp() - smT0);

        if (ViewerStaticMeshBatchCache.Count < 2500)
            ViewerStaticMeshBatchCache.TryAdd(path, loaded);
        return loaded;
    }

    internal ExportMesh? CreateViewerStaticMeshExport(FPackageIndex? meshIdx, string? fallbackPath = null)
    {
        var path = meshIdx?.ResolvedObject?.GetPathName() ?? fallbackPath;
        if (!string.IsNullOrEmpty(path) && ViewerIsStaticMeshCached?.Invoke(path) == true)
        {
            System.Threading.Interlocked.Increment(ref ViewerSmCacheAlreadyGeomCached);
            return new ExportMesh
            {
                Name = path.SubstringAfterLast('.'),
                Path = path,
                NumLods = 1,
                SourceMesh = null
            };
        }

        var loaded = LoadStaticMeshFast(meshIdx, path);
        return loaded is not null ? Mesh(loaded) : null;
    }

    private static (int Slot, string Path)[]? ExtractOverrideMaterialSlots(UObject obj)
    {
        var prop = obj.Properties.FirstOrDefault(p =>
            p.Name.Text.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase));
        if (prop?.Tag?.GenericValue is not global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr || arr.Properties.Count == 0)
            return null;

        List<(int Slot, string Path)>? list = null;
        for (var idx = 0; idx < arr.Properties.Count; idx++)
        {
            if (arr.Properties[idx]?.GenericValue is FPackageIndex { IsNull: false } pkgIdx)
            {
                var matPath = UnwrapOverrideMaterialPath(pkgIdx);
                if (!string.IsNullOrWhiteSpace(matPath))
                {
                    list ??= new List<(int, string)>(arr.Properties.Count);
                    list.Add((idx, matPath));
                }
            }
        }
        return list?.ToArray();
    }

    private CachedComponentTemplate GetOrBuildComponentTemplate(UObject meshComponent)
    {
        var templatePath = meshComponent.Template?.GetPathName();
        if (string.IsNullOrEmpty(templatePath))
            return new CachedComponentTemplate(null, null, null, null, null);

        if (ViewerComponentTemplateCache.TryGetValue(templatePath, out var cached))
            return cached;

        var tplT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        System.Threading.Interlocked.Increment(ref StatCompTplMiss);
        string? meshPath = null;
        Dictionary<int, string?>? ovMap = null;
        FVector? relLoc = null;
        FRotator? relRot = null;
        FVector? relScale = null;
        bool? hiddenInGame = null;
        bool? visible = null;
        FLinearColor? customColor = null;
        FLinearColor? customColor2 = null;

        try
        {
            var cur = meshComponent.Template?.Load();
            var depth = 0;
            while (cur is not null && depth++ < 8)
            {
                if (customColor is null)
                {
                    var (tc1, tc2) = ExtractCustomPrimitiveColors(cur);
                    if (tc1.HasValue) customColor = tc1;
                    if (tc2.HasValue && customColor2 is null) customColor2 = tc2;
                }
                for (var i = 0; i < cur.Properties.Count; i++)
                {
                    var p = cur.Properties[i];
                    var name = p.Name.Text;
                    if (meshPath is null && name.Equals("StaticMesh", StringComparison.Ordinal))
                    {
                        if (p.Tag?.GenericValue is FPackageIndex { IsNull: false } smIdx)
                            meshPath = smIdx.ResolvedObject?.GetPathName();
                    }
                    else if (!hiddenInGame.HasValue && name.Equals("bHiddenInGame", StringComparison.Ordinal) && p.Tag?.GenericValue is bool bh)
                    {
                        hiddenInGame = bh;
                    }
                    else if (!visible.HasValue && name.Equals("bVisible", StringComparison.Ordinal) && p.Tag?.GenericValue is bool bv)
                    {
                        visible = bv;
                    }
                    else if (name.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase)
                             && p.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
                    {
                        for (var idx = 0; idx < arr.Properties.Count; idx++)
                        {
                            if (ovMap is not null && ovMap.ContainsKey(idx)) continue;
                            if (arr.Properties[idx]?.GenericValue is FPackageIndex pkgIdx)
                            {
                                ovMap ??= new Dictionary<int, string?>();
                                if (!pkgIdx.IsNull)
                                {
                                    var mp = UnwrapOverrideMaterialPath(pkgIdx);
                                    ovMap[idx] = !string.IsNullOrWhiteSpace(mp) ? mp : null;
                                }
                                else
                                {
                                    // Explicit null clears parent OverrideMaterials[idx] in UE inheritance!
                                    ovMap[idx] = null;
                                }
                            }
                        }
                    }
                    else if (!relLoc.HasValue && name.Equals("RelativeLocation", StringComparison.Ordinal))
                    {
                        relLoc = cur.GetOrDefault("RelativeLocation", FVector.ZeroVector);
                    }
                    else if (!relRot.HasValue && name.Equals("RelativeRotation", StringComparison.Ordinal))
                    {
                        relRot = cur.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
                    }
                    else if (!relScale.HasValue && name.Equals("RelativeScale3D", StringComparison.Ordinal))
                    {
                        relScale = cur.GetOrDefault("RelativeScale3D", FVector.OneVector);
                    }
                }
                cur = cur.Template?.Load();
            }
        }
        catch { }

        var nonNullOvs = ovMap?.Where(kv => kv.Value is not null).Select(kv => (kv.Key, kv.Value!)).ToArray();
        var result = new CachedComponentTemplate(
            meshPath,
            nonNullOvs is { Length: > 0 } ? nonNullOvs : null,
            relLoc,
            relRot,
            relScale,
            HiddenInGame: hiddenInGame == true || visible == false,
            CustomColor: customColor,
            CustomColor2: customColor2);

        ViewerComponentTemplateCache.TryAdd(templatePath, result);
        System.Threading.Interlocked.Add(ref StatCompTplTicks, System.Diagnostics.Stopwatch.GetTimestamp() - tplT0);
        return result;
    }

    private CachedActorTemplate GetOrBuildActorTemplate(UObject actor)
    {
        var templatePath = actor.Template?.GetPathName();
        if (string.IsNullOrEmpty(templatePath))
            return new CachedActorTemplate(null, null, null);

        if (ViewerActorTemplateCache.TryGetValue(templatePath, out var cached))
            return cached;

        var aTplT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        System.Threading.Interlocked.Increment(ref StatActorTplMiss);

        Dictionary<int, string?>? tdMap = null;
        string? doorMeshPath = null;
        FVector doorOffset = FVector.ZeroVector;
        FRotator doorRot = FRotator.ZeroRotator;
        bool isDoubleDoor = false;
        bool hasDoorOffset = false;
        bool hasDoorRot = false;
        bool hasDoubleDoor = false;
        string? doubleDoorMeshPath = null;
        List<CachedBpChild>? bpChildren = null;
        FLinearColor? actorColor = null;
        FLinearColor? actorColor2 = null;

        try
        {
            var firstTemplate = actor.Template?.Load();
            var cur = firstTemplate;
            var depth = 0;
            while (cur is not null && depth++ < 8)
            {
                if (actorColor is null && cur.TryGetValue(out FLinearColor c1, "Color") && IsValidCustomColor(c1))
                    actorColor = c1;
                if (actorColor2 is null && cur.TryGetValue(out FLinearColor c2, "Color_2") && IsValidCustomColor(c2))
                    actorColor2 = c2;
                for (var i = 0; i < cur.Properties.Count; i++)
                {
                    var p = cur.Properties[i];
                    var pName = p.Name.Text;
                    if (pName.Equals("TextureData", StringComparison.Ordinal))
                    {
                        if (tdMap is null || !tdMap.ContainsKey(p.ArrayIndex))
                        {
                            if (p.Tag?.GenericValue is FPackageIndex pkgIdx)
                            {
                                tdMap ??= new Dictionary<int, string?>();
                                if (!pkgIdx.IsNull)
                                {
                                    var tdPath = pkgIdx.ResolvedObject?.GetPathName();
                                    tdMap[p.ArrayIndex] = !string.IsNullOrWhiteSpace(tdPath) ? tdPath : null;
                                }
                                else
                                {
                                    // Explicit null TextureData[i] (e.g. BP_Street_FenceMetal_Delilah_A clearing BP_Blockout_Railing_B_A's green blockout TD)
                                    // MUST block inheriting the parent template's TextureData[i]!
                                    tdMap[p.ArrayIndex] = null;
                                }
                            }
                        }
                    }
                    else if (doorMeshPath is null && pName.Equals("DoorMesh", StringComparison.Ordinal))
                    {
                        if (p.Tag?.GenericValue is FPackageIndex { IsNull: false } dmIdx)
                            doorMeshPath = dmIdx.ResolvedObject?.GetPathName();
                    }
                    else if (!hasDoorOffset && pName.Equals("DoorOffset", StringComparison.Ordinal))
                    {
                        doorOffset = cur.GetOrDefault<TIntVector3<float>>("DoorOffset").ToFVector();
                        hasDoorOffset = true;
                    }
                    else if (!hasDoorRot && pName.Equals("DoorRotationOffset", StringComparison.Ordinal))
                    {
                        doorRot = cur.GetOrDefault("DoorRotationOffset", FRotator.ZeroRotator);
                        doorRot.Pitch *= -1;
                        hasDoorRot = true;
                    }
                    else if (!hasDoubleDoor && pName.Equals("bDoubleDoor", StringComparison.Ordinal))
                    {
                        isDoubleDoor = cur.GetOrDefault("bDoubleDoor", false);
                        hasDoubleDoor = true;
                    }
                    else if (doubleDoorMeshPath is null && pName.Equals("DoubleDoorMesh", StringComparison.Ordinal))
                    {
                        if (p.Tag?.GenericValue is FPackageIndex { IsNull: false } ddmIdx)
                            doubleDoorMeshPath = ddmIdx.ResolvedObject?.GetPathName();
                    }
                }
                cur = cur.Template?.Load();
            }

            if (firstTemplate is not null)
            {
                var basePath = firstTemplate.GetPathName().SubstringBeforeLast(".");
                var blueprintPath = $"{basePath}.{basePath.SubstringAfterLast("/")}_C";
                if (FileProvider.TryLoadPackageObject(blueprintPath, out var bpClass))
                {
                    var cs = ConstructionScript(bpClass);
                    var ich = InheritableComponentHandler(bpClass);
                    if (cs.Count > 0 || ich.Count > 0)
                    {
                        bpChildren = new List<CachedBpChild>(cs.Count + ich.Count);
                        void AddBpExports(List<ExportObject> list)
                        {
                            foreach (var obj in list)
                            {
                                if (obj is not ExportMesh em || em.IsEmpty || string.IsNullOrEmpty(em.Path)) continue;
                                var ovs = em.OverrideMaterials.Count > 0
                                    ? em.OverrideMaterials.Select(m => (m.Slot, m.Path)).ToArray()
                                    : null;
                                var insts = em.Instances.Count > 0 ? em.Instances.ToArray() : null;
                                bpChildren.Add(new CachedBpChild(em.Name, em.Path, em.Location, em.Rotation, em.Scale, ovs, insts));
                            }
                        }
                        AddBpExports(cs);
                        AddBpExports(ich);
                    }
                }
            }
        }
        catch { }

        var doorInfo = !string.IsNullOrEmpty(doorMeshPath)
            ? new CachedDoorInfo(doorMeshPath, doorOffset, doorRot, isDoubleDoor, doubleDoorMeshPath)
            : null;

        var nonNullTds = tdMap?.Where(kv => kv.Value is not null).Select(kv => (kv.Key, kv.Value!)).ToArray();
        var result = new CachedActorTemplate(
            nonNullTds is { Length: > 0 } ? nonNullTds : null,
            doorInfo,
            bpChildren is { Count: > 0 } ? bpChildren.ToArray() : null,
            ActorColor: actorColor,
            ActorColor2: actorColor2);

        ViewerActorTemplateCache.TryAdd(templatePath, result);
        System.Threading.Interlocked.Add(ref StatActorTplTicks, System.Diagnostics.Stopwatch.GetTimestamp() - aTplT0);
        return result;
    }

    private void AppendCachedBlueprintChildren(ExportMesh exportMesh, UObject actor, CachedActorTemplate? preloadedTemplate = null)
    {
        if (Meta.ExportLocation.IsViewer)
        {
            var actorTpl = preloadedTemplate ?? GetOrBuildActorTemplate(actor);
            if (actorTpl.BlueprintChildren is not { Length: > 0 } children)
                return;

            for (var i = 0; i < children.Length; i++)
            {
                var ch = children[i];
                var em = CreateViewerStaticMeshExport(null, ch.MeshPath);
                if (em is null) continue;
                em.Name = ch.Name;
                em.Location = ch.Location;
                em.Rotation = ch.Rotation;
                em.Scale = ch.Scale;
                var skipByMat = false;
                if (ch.OverrideMaterials is { Length: > 0 } ovs)
                {
                    foreach (var (slot, mp) in ovs)
                    {
                        if (IsViewerSkippedMaterialPath(mp))
                        {
                            skipByMat = true;
                            break;
                        }
                        em.OverrideMaterials.Add(new ExportMaterial { Path = mp, Name = mp.SubstringAfterLast('.'), Slot = slot });
                    }
                }
                if (skipByMat) continue;
                if (ch.Instances is { Length: > 0 } insts)
                    em.Instances.AddRange(insts);
                exportMesh.Children.Add(em);
            }
            return;
        }

        if (actor.Template?.Load() is not { } template) return;
        var basePath = template.GetPathName().SubstringBeforeLast(".");
        var blueprintPath = $"{basePath}.{basePath.SubstringAfterLast("/")}_C";

        if (FileProvider.TryLoadPackageObject(blueprintPath, out var templateBlueprintGeneratedClass))
        {
            exportMesh.AddChildren(ConstructionScript(templateBlueprintGeneratedClass));
            exportMesh.AddChildren(InheritableComponentHandler(templateBlueprintGeneratedClass));
        }
    }

   public List<ExportMesh> World(UWorld world)
    {
        if (world.PersistentLevel.Load() is not ULevel level) return [];

        var actors = new List<ExportMesh>();
        
        actors.AddRangeIfNotNull(Level(level));

        if (!Meta.ExportLocation.IsViewer)
        {
            foreach (var streamingLevelLazy in world.StreamingLevels)
            {
                if (streamingLevelLazy.Load() is not ULevelStreaming levelStreaming) continue;
                if (levelStreaming.WorldAsset?.Load() is not UWorld worldAsset) continue;
                if (worldAsset.PersistentLevel.Load() is not ULevel streamingLevel) continue;
                
                actors.AddRangeIfNotNull(Level(streamingLevel));
            }
        }

        var exportWorldPartition = Meta.WorldFlags.HasFlag(EWorldFlags.WorldPartitionGrids);
        var exportHLODs = Meta.WorldFlags.HasFlag(EWorldFlags.HLODs);
        if (!Meta.ExportLocation.IsViewer && (exportWorldPartition || exportHLODs) && level.GetOrDefault<UObject>("WorldSettings") is { } worldSettings
                                   && worldSettings.GetOrDefault<UObject>("WorldPartition") is { } worldPartition
                                   && worldPartition.GetOrDefault<UObject>("RuntimeHash") is { } runtimeHash)
        {
            if (exportWorldPartition)
                Meta.WorldFlags |= EWorldFlags.Actors;
            
            foreach (var streamingData in runtimeHash.GetOrDefault("RuntimeStreamingData", Array.Empty<FStructFallback>()))
            {
                var cells = new List<FPackageIndex>();
                cells.AddRange(streamingData.GetOrDefault("SpatiallyLoadedCells", Array.Empty<FPackageIndex>()));
                cells.AddRange(streamingData.GetOrDefault("NonSpatiallyLoadedCells", Array.Empty<FPackageIndex>()));

                foreach (var cell in cells)
                {
                    var gridCell = cell.Load();
                    var levelStreaming = gridCell?.GetOrDefault<UObject?>("LevelStreaming");
                    if (levelStreaming is null) continue;

                    var worldAsset = levelStreaming.Get<FSoftObjectPath>("WorldAsset");
                    var subWorld = worldAsset.Load<UWorld>();
                    var subLevel = subWorld.PersistentLevel.Load<ULevel>();
                    if (subLevel is null) continue;
                    
                    actors.AddRangeIfNotNull(Level(subLevel));
                }
            }
            
            foreach (var streamingGrid in runtimeHash.GetOrDefault("StreamingGrids", Array.Empty<FStructFallback>()))
            {
                foreach (var gridLevel in streamingGrid.GetOrDefault("GridLevels", Array.Empty<FStructFallback>()))
                foreach (var layerCell in gridLevel.GetOrDefault("LayerCells", Array.Empty<FStructFallback>()))
                foreach (var gridCell in layerCell.GetOrDefault("GridCells", Array.Empty<UObject>()))
                {
                    var levelStreaming = gridCell.GetOrDefault<UObject?>("LevelStreaming");
                    if (levelStreaming is null) continue;

                    var worldAsset = levelStreaming.Get<FSoftObjectPath>("WorldAsset");
                    var subWorld = worldAsset.Load<UWorld>();
                    var subLevel = subWorld.PersistentLevel.Load<ULevel>();
                    if (subLevel is null) continue;
                    
                    actors.AddRangeIfNotNull(Level(subLevel));
                }

                break;
            }
        }

        return actors;
    }

    private static readonly string[] ViewerSkippedActorKeywords =
    [
        "BlockingVolume", "TriggerVolume", "KillZVolume", "PainCausingVolume",
        "NavMeshBoundsVolume", "PostProcessVolume", "RVTVolume", "WaterBodyExclusionVolume",
        "WaterDisplacementMask", "AnalyticNoiseFog", "ExponentialHeightFog", "FogSheet",
        "FogPlane", "MistSheet", "SteamSheet", "DustMote", "Sunbeam", "GodRay", "Volumetric",
        "SkyAtmosphere", "SkySphere", "LevelBounds", "CullDistanceVolume",
        "LightmassImportanceVolume", "SmokeSheet", "SimpleCollision",
        "JumpCollision", "Ambient_Cone", "Lightshaft", "LightShaft", "LightCone",
        "UrbanLightCone", "Geyser_FX", "WaterSpout", "Whirlpool", "Vortex_Mesh",
        "Updraft_Mesh", "WaterMonster", "S_FX_GeyserCone", "SM_GeyserSpout",
        "FlopperSpawn", "FishingHole", "FishingSpot", "FishRipple", "WaterRipple",
        "FoamRing", "WaterRing", "VFX_", "_VFX",
        "WaterZone", "WaterMesh", "WaterHLOD", "VolumetricCloud", "CloudSheet",
        "CloudPlane", "SkyDome", "SkyBox", "WorldPartitionMiniMap", "TerrainCollision",
        "LandscapeCollision", "LowAltitudeClouds", "LowCloudMist", "CloudCard",
        "CloudMesh", "DistantFog", "FogMesh", "HologramIndicatorBeam",
        "LightBeam", "Light_Pillar", "UnderOceanPlane"
    ];

    private static bool IsViewerSkippedComponentName(string name) =>
        name.Contains("Collider", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Collision", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Interact", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Trigger", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Volume", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ShadowProxy", StringComparison.OrdinalIgnoreCase)
        || name.Contains("SM_FX_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("FX_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("VFX", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_FX_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("LightPillar", StringComparison.OrdinalIgnoreCase)
        || name.Contains("LightCone", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GlyphBeam", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GamerGlow", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GeyserCone", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Flopper", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FishingHole", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FishingSpot", StringComparison.OrdinalIgnoreCase)
        || name.Contains("WaterRipple", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FishRipple", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FoamRing", StringComparison.OrdinalIgnoreCase)
        || name.Contains("WaterHLOD", StringComparison.OrdinalIgnoreCase)
        || name.Contains("WaterMesh", StringComparison.OrdinalIgnoreCase)
        || name.Contains("CloudSheet", StringComparison.OrdinalIgnoreCase)
        || name.Contains("CloudPlane", StringComparison.OrdinalIgnoreCase)
        || name.Contains("SkyDome", StringComparison.OrdinalIgnoreCase)
        || name.Contains("SkyBox", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FogSheet", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FogPlane", StringComparison.OrdinalIgnoreCase)
        || name.Contains("LowAltitudeClouds", StringComparison.OrdinalIgnoreCase)
        || name.Contains("LowCloudMist", StringComparison.OrdinalIgnoreCase)
        || name.Contains("CloudCard", StringComparison.OrdinalIgnoreCase)
        || name.Contains("CloudMesh", StringComparison.OrdinalIgnoreCase)
        || name.Contains("DistantFog", StringComparison.OrdinalIgnoreCase)
        || name.Contains("FogMesh", StringComparison.OrdinalIgnoreCase)
        || name.Contains("HologramIndicatorBeam", StringComparison.OrdinalIgnoreCase)
        || name.Contains("LightBeam", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Light_Pillar", StringComparison.OrdinalIgnoreCase)
        || name.Contains("UnderOceanPlane", StringComparison.OrdinalIgnoreCase)
        || name.Contains("TallPlane", StringComparison.OrdinalIgnoreCase)
        || name.Contains("VirtualTextureFallbackMeshComponent", StringComparison.OrdinalIgnoreCase)
        || name.Equals("FarFieldMeshComponent", StringComparison.OrdinalIgnoreCase);

    private static bool IsViewerSkippedMaterialPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return path.Contains("LowAltitudeClouds", StringComparison.OrdinalIgnoreCase)
            || path.Contains("LowCloudMist", StringComparison.OrdinalIgnoreCase)
            || path.Contains("CloudSheet", StringComparison.OrdinalIgnoreCase)
            || path.Contains("CloudCard", StringComparison.OrdinalIgnoreCase)
            || path.Contains("DistantFog", StringComparison.OrdinalIgnoreCase)
            || path.Contains("Generic_LightBeam", StringComparison.OrdinalIgnoreCase)
            || path.Contains("Light_Pillar", StringComparison.OrdinalIgnoreCase)
            || path.Contains("UnderOceanPlane", StringComparison.OrdinalIgnoreCase);
    }

    public static string DebugCheckViewerSkipReason(string actorName, string exportType)
    {
        if (actorName.StartsWith("Device_", StringComparison.Ordinal)
            || actorName.StartsWith("VerseDevice_", StringComparison.Ordinal)
            || actorName.StartsWith("BP_Device_", StringComparison.Ordinal))
            return "prefix:Device";
        if (exportType.Contains("Volume", StringComparison.OrdinalIgnoreCase)) return "type:Volume";
        if (exportType.Contains("Audio", StringComparison.OrdinalIgnoreCase) || exportType.Contains("AmbientSound", StringComparison.OrdinalIgnoreCase)) return "type:Audio";
        if (exportType.Contains("Niagara", StringComparison.OrdinalIgnoreCase) || exportType.Contains("Particle", StringComparison.OrdinalIgnoreCase)) return "type:VFX";
        if (exportType.Contains("Decal", StringComparison.OrdinalIgnoreCase)) return "type:Decal";
        if (exportType.Contains("ReflectionCapture", StringComparison.OrdinalIgnoreCase)) return "type:ReflectionCapture";
        if (exportType.Contains("WaterZone", StringComparison.OrdinalIgnoreCase) || exportType.Contains("WaterMesh", StringComparison.OrdinalIgnoreCase) || exportType.Contains("WaterBodyOcean", StringComparison.OrdinalIgnoreCase) || exportType.Contains("LandscapeWater", StringComparison.OrdinalIgnoreCase)) return "type:Water";
        if (exportType.Contains("LandscapeCollision", StringComparison.OrdinalIgnoreCase)) return "type:Collision";
        if (exportType.Contains("VolumetricCloud", StringComparison.OrdinalIgnoreCase)) return "type:Cloud";
        if (exportType.Contains("WorldPartitionMiniMap", StringComparison.OrdinalIgnoreCase)) return "type:MiniMap";
        if (exportType.Contains("KillZ", StringComparison.OrdinalIgnoreCase) || exportType.Contains("SafeZone", StringComparison.OrdinalIgnoreCase) || exportType.Contains("Barrier", StringComparison.OrdinalIgnoreCase)) return "type:Gameplay";
        if (exportType is "PointLight" or "SpotLight" or "RectLight" or "DirectionalLight" or "SkyLight") return "type:Light";
        foreach (var kw in ViewerSkippedActorKeywords)
            if (actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return $"kw:{kw}";
        return string.Empty;
    }

    private static bool ShouldSkipViewerActorEarly(string actorName, string exportType)
    {
        if (exportType.Contains("Volume", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Audio", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("AmbientSound", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Niagara", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Particle", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Decal", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("ReflectionCapture", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("WaterZone", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("WaterMesh", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("WaterBodyOcean", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("LandscapeWater", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("LandscapeCollision", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("VolumetricCloud", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("WorldPartitionMiniMap", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("KillZ", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("SafeZone", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Barrier", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("PointLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("SpotLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("RectLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("DirectionalLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("SkyLight", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var kw in ViewerSkippedActorKeywords)
        {
            if (actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public List<ExportMesh> Level(ULevel level)
    {
        var actors = new List<ExportMesh>();
        var totalActors = level.Actors.Length;
        var currentActor = 0;
        var isViewer = Meta.ExportLocation.IsViewer;
        
        foreach (var actorLazy in level.Actors)
        {
            if (CancellationToken.IsCancellationRequested) break;
            
            currentActor++;
            if (actorLazy is null || actorLazy.IsNull) continue;

            if (isViewer)
            {
                System.Threading.Interlocked.Increment(ref StatActorTotal);
                var preName = actorLazy.ResolvedObject?.Name.Text;
                if (!string.IsNullOrEmpty(preName))
                {
                    if (preName.StartsWith("Device_", StringComparison.Ordinal)
                        || preName.StartsWith("VerseDevice_", StringComparison.Ordinal)
                        || preName.StartsWith("BP_Device_", StringComparison.Ordinal))
                    {
                        System.Threading.Interlocked.Increment(ref StatActorSkippedPre);
                        continue;
                    }
                    if (Meta.WorldFlags != EWorldFlags.Landscape
                        && !IsLikelyVfxActorName(preName)
                        && !preName.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                        && ShouldSkipViewerActorEarly(preName, string.Empty))
                    {
                        System.Threading.Interlocked.Increment(ref StatActorSkippedPre);
                        continue;
                    }
                    if (Meta.OnlyTreeImpostors
                        && !IsLikelyTreeAssetName(preName)
                        && !preName.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                        && !preName.Contains("Instanced", StringComparison.OrdinalIgnoreCase))
                    {
                        System.Threading.Interlocked.Increment(ref StatActorSkippedPre);
                        continue;
                    }
                }
            }

            var alT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var actor = actorLazy.Load();
            if (isViewer)
            {
                System.Threading.Interlocked.Add(ref StatActorLoadTicks, System.Diagnostics.Stopwatch.GetTimestamp() - alT0);
                if (actor is not null) System.Threading.Interlocked.Increment(ref StatActorLoaded);
            }
            if (actor is null) continue;
            if (actor.ExportType == "LODActor") continue;
            if (Meta.SkipLandscapeActors && actor is ALandscapeProxy) continue;
            if (actor.Name.StartsWith("Device_") 
                || actor.Name.StartsWith("VerseDevice_")
                || actor.Name.StartsWith("BP_Device_")) continue;

            if (isViewer)
            {
                if (Meta.WorldFlags == EWorldFlags.Landscape && actor is not ALandscapeProxy)
                    continue;
                if (actor is not ALandscapeProxy
                    && IsLikelyVfxActorName(actor.ExportType + " " + actor.Name))
                {
                    TryExtractViewerNiagaraEmitter(actor);
                }
                if (actor is not ALandscapeProxy
                    && (actor.ExportType.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                        || actor.Name.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                        || actor.TryGetValue(out FPackageIndex? _, "Decal")
                        || actor.TryGetValue(out FPackageIndex? _, "DecalComponent")))
                {
                    TryExtractViewerDecal(actor);
                }
                if (actor is not ALandscapeProxy && ShouldSkipViewerActorEarly(actor.Name, actor.ExportType))
                    continue;
            }

            // Only log per-actor progress when not in parallel 3D Viewer world export (avoids 137,000+ disk log locks across threads!)
            if (!isViewer)
            {
                Log.Information("Processing {ActorName}: {CurrentActor}/{TotalActors}", actor.Name, currentActor, totalActors);
                Meta.OnUpdateProgress(actor.Name, currentActor, totalActors);
            }
            else if (currentActor == 1 || (currentActor & 63) == 0 || currentActor == totalActors)
            {
                Meta.OnUpdateProgress(actor.Name, currentActor, totalActors);
            }
            var abT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            actors.AddRangeIfNotNull(Actor(actor));
            if (isViewer)
                System.Threading.Interlocked.Add(ref StatExportActorTicks, System.Diagnostics.Stopwatch.GetTimestamp() - abT0);
        }

        // UE5.5+ FastGeoStreaming (UFastGeoContainer in ULevel.AssetUserData): modern Chapter 6+ / UEFN maps store static & instanced geometry here!
        if (isViewer && Meta.WorldFlags.HasFlag(EWorldFlags.Actors) && level.AssetUserData is { Length: > 0 } userDataList)
        {
            var fgT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            System.Threading.Interlocked.Increment(ref StatFastGeoCount);
            for (var udIdx = 0; udIdx < userDataList.Length; udIdx++)
            {
                if (CancellationToken.IsCancellationRequested) break;
                if (userDataList[udIdx] is not { IsNull: false } udRef) continue;
                try
                {
                    if (!udRef.TryLoad<UFastGeoContainer>(out var fgContainer) || fgContainer?.ComponentClusters is null)
                        continue;

                    foreach (var cluster in fgContainer.ComponentClusters)
                    {
                        if (IsViewerSkippedComponentName(cluster.Name)) continue;
                        if (cluster.StaticMeshComponents is { Length: > 0 } fgStaticComps)
                        {
                            foreach (var fgSm in fgStaticComps)
                            {
                                if (!fgSm.bVisible || fgSm.SceneProxyDesc?.PrimitiveSceneProxyDesc?.bIsHidden == true) continue;
                                var smIdx = fgSm.SceneProxyDesc?.StaticMeshSceneProxyDesc?.StaticMesh;
                                if (smIdx is null || smIdx.IsNull) continue;
                                var smName = smIdx.ResolvedObject?.Name.Text ?? string.Empty;
                                if (IsViewerSkippedComponentName(smName)) continue;
                                if (Meta.OnlyTreeImpostors && !IsLikelyTreeAssetName(smName)) continue;
                                var em = CreateViewerStaticMeshExport(smIdx);
                                if (em is null) continue;
                                em.Name = $"{cluster.Name}_FG_{fgSm.ComponentIndex}";
                                em.Location = fgSm.WorldTransform.Translation;
                                em.Rotation = fgSm.WorldTransform.Rotator();
                                em.Scale = fgSm.WorldTransform.Scale3D;
                                if (Meta.OnlyTreeImpostors)
                                {
                                    em.HlodLevel = 1;
                                    em.IsImpostorOnlyProxy = true;
                                }
                                var skipByMat = false;
                                if (fgSm.OverrideMaterials is { Length: > 0 } fgOv)
                                {
                                    for (var oi = 0; oi < fgOv.Length; oi++)
                                    {
                                        if (fgOv[oi] is not { IsNull: false } ovIdx) continue;
                                        var ovPath = UnwrapOverrideMaterialPath(ovIdx);
                                        if (IsViewerSkippedMaterialPath(ovPath))
                                        {
                                            skipByMat = true;
                                            break;
                                        }
                                        if (!string.IsNullOrEmpty(ovPath))
                                        {
                                            em.OverrideMaterials.Add(new ExportMaterial
                                            {
                                                Path = ovPath,
                                                Name = ovPath.SubstringAfterLast('.'),
                                                Slot = oi
                                            });
                                        }
                                    }
                                }
                                if (skipByMat) continue;
                                if (em.CustomPrimitiveColor is null && fgSm.CustomPrimitiveData is { Length: >= 3 } fgSmCpd)
                                {
                                    var cand = new FLinearColor(fgSmCpd[0], fgSmCpd[1], fgSmCpd[2], fgSmCpd.Length >= 4 ? Math.Clamp(fgSmCpd[3], 0f, 1f) : 0f);
                                    if (IsValidCustomColor(cand, requirePositiveAlpha: false))
                                    {
                                        em.CustomPrimitiveColor = cand;
                                        em.CustomPrimitiveColorIsInstance = true;
                                    }
                                }
                                actors.Add(em);
                            }
                        }

                        if (Meta.WorldFlags.HasFlag(EWorldFlags.InstancedFoliage) && cluster.InstancedStaticMeshComponents is { Length: > 0 } fgIsmComps)
                        {
                            foreach (var fgIsm in fgIsmComps)
                            {
                                if (!fgIsm.bVisible || fgIsm.SceneProxyDesc?.PrimitiveSceneProxyDesc?.bIsHidden == true) continue;
                                if (fgIsm.PerInstanceSMData is not { Length: > 0 }) continue;
                                var smIdx = fgIsm.SceneProxyDesc?.StaticMeshSceneProxyDesc?.StaticMesh;
                                if (smIdx is null || smIdx.IsNull) continue;
                                var smName = smIdx.ResolvedObject?.Name.Text ?? string.Empty;
                                if (IsViewerSkippedComponentName(smName)) continue;
                                if (Meta.OnlyTreeImpostors && !IsLikelyTreeAssetName(smName)) continue;
                                var em = CreateViewerStaticMeshExport(smIdx);
                                if (em is null) continue;
                                em.Name = $"{cluster.Name}_FGISM_{fgIsm.ComponentIndex}";
                                em.Location = fgIsm.WorldTransform.Translation;
                                em.Rotation = fgIsm.WorldTransform.Rotator();
                                em.Scale = fgIsm.WorldTransform.Scale3D;
                                if (Meta.OnlyTreeImpostors)
                                {
                                    em.HlodLevel = 1;
                                    em.IsImpostorOnlyProxy = true;
                                }
                                var skipByMat = false;
                                if (fgIsm.OverrideMaterials is { Length: > 0 } fgIsmOv)
                                {
                                    for (var oi = 0; oi < fgIsmOv.Length; oi++)
                                    {
                                        if (fgIsmOv[oi] is not { IsNull: false } ovIdx) continue;
                                        var ovPath = UnwrapOverrideMaterialPath(ovIdx);
                                        if (IsViewerSkippedMaterialPath(ovPath))
                                        {
                                            skipByMat = true;
                                            break;
                                        }
                                        if (!string.IsNullOrEmpty(ovPath))
                                        {
                                            em.OverrideMaterials.Add(new ExportMaterial
                                            {
                                                Path = ovPath,
                                                Name = ovPath.SubstringAfterLast('.'),
                                                Slot = oi
                                            });
                                        }
                                    }
                                }
                                if (skipByMat) continue;
                                var fgTransforms = new List<ExportTransform>(fgIsm.PerInstanceSMData.Length);
                                for (var ii = 0; ii < fgIsm.PerInstanceSMData.Length; ii++)
                                    fgTransforms.Add(new ExportTransform(fgIsm.PerInstanceSMData[ii].TransformData));
                                SplitAndAddIsmWithCustomData(actors, em, fgTransforms, fgIsm.CustomPrimitiveData, fgIsm.PerInstanceSMCustomData, 0);
                            }
                        }
                    }

                    // UE5.5+ FastGeo World Partition HLODs (UFastGeoContainer.HLODs)
                    if (!Meta.OnlyTreeImpostors && Meta.WorldFlags.HasFlag(EWorldFlags.HLODs) && fgContainer.HLODs is { Length: > 0 } fgHlods)
                    {
                        foreach (var hlod in fgHlods)
                        {
                            if (IsViewerSkippedComponentName(hlod.Name)) continue;
                            var fgTier = hlod.Name.Contains("HLOD2", StringComparison.OrdinalIgnoreCase) ? 3
                                       : hlod.Name.Contains("HLOD1", StringComparison.OrdinalIgnoreCase) ? 2
                                       : 1;
                            if (hlod.StaticMeshComponents is { Length: > 0 } hStaticComps)
                            {
                                foreach (var fgSm in hStaticComps)
                                {
                                    if (!fgSm.bVisible || fgSm.SceneProxyDesc?.PrimitiveSceneProxyDesc?.bIsHidden == true) continue;
                                    var smIdx = fgSm.SceneProxyDesc?.StaticMeshSceneProxyDesc?.StaticMesh;
                                    if (smIdx is null || smIdx.IsNull) continue;
                                    var smName = smIdx.ResolvedObject?.Name.Text ?? string.Empty;
                                    if (IsViewerSkippedComponentName(smName)) continue;
                                    var em = CreateViewerStaticMeshExport(smIdx);
                                    if (em is null) continue;
                                    em.Name = $"{hlod.Name}_FGHLOD_{fgSm.ComponentIndex}";
                                    em.Location = fgSm.WorldTransform.Translation;
                                    em.Rotation = fgSm.WorldTransform.Rotator();
                                    em.Scale = fgSm.WorldTransform.Scale3D;
                                    em.HlodLevel = fgTier;
                                    em.SourceCellGuid = hlod.SourceCellGuid;
                                    if (fgSm.OverrideMaterials is { Length: > 0 } hOv)
                                    {
                                        for (var oi = 0; oi < hOv.Length; oi++)
                                        {
                                            if (hOv[oi] is not { IsNull: false } ovIdx) continue;
                                            var ovPath = UnwrapOverrideMaterialPath(ovIdx);
                                            if (!string.IsNullOrEmpty(ovPath))
                                                em.OverrideMaterials.Add(new ExportMaterial { Path = ovPath, Name = ovPath.SubstringAfterLast('.'), Slot = oi });
                                        }
                                    }
                                    var hasGrid = TryParseUe5HlodGridCoord(em.OverrideMaterials.FirstOrDefault()?.Name ?? hlod.Name, out var gx, out var gz, out var szM);
                                    if (hasGrid)
                                        TagHlodMetadataRecursive(em, fgTier, true, gx, gz, szM);
                                    actors.Add(em);
                                }
                            }
                            if (hlod.InstancedStaticMeshComponents is { Length: > 0 } hIsmComps)
                            {
                                foreach (var fgIsm in hIsmComps)
                                {
                                    if (!fgIsm.bVisible || fgIsm.SceneProxyDesc?.PrimitiveSceneProxyDesc?.bIsHidden == true) continue;
                                    if (fgIsm.PerInstanceSMData is not { Length: > 0 }) continue;
                                    var smIdx = fgIsm.SceneProxyDesc?.StaticMeshSceneProxyDesc?.StaticMesh;
                                    if (smIdx is null || smIdx.IsNull) continue;
                                    var smName = smIdx.ResolvedObject?.Name.Text ?? string.Empty;
                                    if (IsViewerSkippedComponentName(smName)) continue;
                                    var em = CreateViewerStaticMeshExport(smIdx);
                                    if (em is null) continue;
                                    em.Name = $"{hlod.Name}_FGHLODISM_{fgIsm.ComponentIndex}";
                                    em.Location = fgIsm.WorldTransform.Translation;
                                    em.Rotation = fgIsm.WorldTransform.Rotator();
                                    em.Scale = fgIsm.WorldTransform.Scale3D;
                                    em.HlodLevel = fgTier;
                                    em.SourceCellGuid = hlod.SourceCellGuid;
                                    if (fgIsm.OverrideMaterials is { Length: > 0 } hIsmOv)
                                    {
                                        for (var oi = 0; oi < hIsmOv.Length; oi++)
                                        {
                                            if (hIsmOv[oi] is not { IsNull: false } ovIdx) continue;
                                            var ovPath = UnwrapOverrideMaterialPath(ovIdx);
                                            if (!string.IsNullOrEmpty(ovPath))
                                                em.OverrideMaterials.Add(new ExportMaterial { Path = ovPath, Name = ovPath.SubstringAfterLast('.'), Slot = oi });
                                        }
                                    }
                                    var hTransforms = new List<ExportTransform>(fgIsm.PerInstanceSMData.Length);
                                    for (var ii = 0; ii < fgIsm.PerInstanceSMData.Length; ii++)
                                        hTransforms.Add(new ExportTransform(fgIsm.PerInstanceSMData[ii].TransformData));
                                    TagHlodMetadataRecursive(em, 1, false, 0, 0, 0f);
                                    SplitAndAddIsmWithCustomData(actors, em, hTransforms, fgIsm.CustomPrimitiveData, fgIsm.PerInstanceSMCustomData, 0);
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            System.Threading.Interlocked.Add(ref StatFastGeoTicks, System.Diagnostics.Stopwatch.GetTimestamp() - fgT0);
        }

        return actors;
    } 

    public List<ExportMesh> Actor(UObject actor, bool loadTemplate = true)
    {
        var meshes = new List<ExportMesh>();

        if (Meta.ExportLocation.IsViewer && actor.GetOrDefault("bIsEditorOnlyActor", false))
            return meshes;

        var isWpHlodActor = actor.ExportType == "FortMainHLOD"
                            || actor.ExportType == "WorldPartitionHLOD"
                            || actor is global::CUE4Parse.UE4.Assets.Exports.Actor.AWorldPartitionHLOD;

        var isWaterActor = actor.ExportType.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                           || actor.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)
                           || actor.ExportType.Contains("WaterZone", StringComparison.OrdinalIgnoreCase);

        if (!isWpHlodActor && !isWaterActor && Meta.WorldFlags.HasFlag(EWorldFlags.Actors))
        {
            UStaticMeshComponent? primarySmc = null;
            actor.TryGetValue(out primarySmc, "StaticMeshComponent", "StaticMesh", "Mesh", "LightMesh");

            HashSet<UObject>? seenIsmComps = null;
            if (Meta.WorldFlags.HasFlag(EWorldFlags.InstancedFoliage) && actor.TryGetValue(out FPackageIndex[] instanceComponents, "InstanceComponents"))
            {
                foreach (var instanceComponentLazy in instanceComponents)
                {
                    var loadedComp = instanceComponentLazy.Load();
                    if (loadedComp is UInstancedStaticMeshComponent instanceComponent)
                    {
                        if (instanceComponent.ExportType == "HLODInstancedStaticMeshComponent") continue;
                        if (Meta.OnlyTreeImpostors && !IsLikelyTreeAssetName(instanceComponent.GetStaticMesh()?.ResolvedObject?.Name.Text))
                            continue;
                        seenIsmComps ??= new HashSet<UObject>();
                        seenIsmComps.Add(instanceComponent);
                        
                        var exportMesh = MeshComponent(instanceComponent);
                        if (exportMesh is null) continue;
                        
                        var instanceTransform = instanceComponent.GetAbsoluteTransform();
                        
                        exportMesh.Location = instanceTransform.Translation;
                        exportMesh.Rotation = instanceTransform.Rotator();
                        exportMesh.Scale = instanceTransform.Scale3D;
                        if (Meta.OnlyTreeImpostors)
                        {
                            exportMesh.HlodLevel = 1;
                            exportMesh.IsImpostorOnlyProxy = true;
                        }

                        meshes.Add(exportMesh);
                    }
                    else if (Meta.ExportLocation.IsViewer
                             && loadedComp is UStaticMeshComponent extraStaticComp
                             && !ReferenceEquals(extraStaticComp, primarySmc)
                             && !IsViewerSkippedComponentName(extraStaticComp.Name))
                    {
                        if (Meta.OnlyTreeImpostors && !IsLikelyTreeAssetName(extraStaticComp.GetStaticMesh()?.ResolvedObject?.Name.Text))
                            continue;
                        seenIsmComps ??= new HashSet<UObject>();
                        if (!seenIsmComps.Add(extraStaticComp)) continue;
                        var extraExport = MeshComponent(extraStaticComp);
                        if (extraExport is not null)
                        {
                            extraExport.Name = $"{actor.Name}_{extraStaticComp.Name}";
                            if (Meta.OnlyTreeImpostors)
                            {
                                extraExport.HlodLevel = 1;
                                extraExport.IsImpostorOnlyProxy = true;
                            }
                            meshes.Add(extraExport);
                        }
                    }
                }
            }

            // Also extract AInstancedFoliageActor.FoliageInfos components that aren't listed in InstanceComponents
            if (Meta.WorldFlags.HasFlag(EWorldFlags.InstancedFoliage) && actor is AInstancedFoliageActor foliageActor && foliageActor.FoliageInfos is { Count: > 0 })
            {
                foreach (var fi in foliageActor.FoliageInfos.Values)
                {
                    if (fi.Implementation is FFoliageStaticMesh fsm
                        && fsm.Component.TryLoad<UInstancedStaticMeshComponent>(out var fiComp)
                        && fiComp.ExportType != "HLODInstancedStaticMeshComponent"
                        && (seenIsmComps is null || seenIsmComps.Add(fiComp)))
                    {
                        if (Meta.OnlyTreeImpostors && !IsLikelyTreeAssetName(fiComp.GetStaticMesh()?.ResolvedObject?.Name.Text))
                            continue;
                        var exportMesh = MeshComponent(fiComp);
                        if (exportMesh is null) continue;
                        var xf = fiComp.GetAbsoluteTransform();
                        exportMesh.Location = xf.Translation;
                        exportMesh.Rotation = xf.Rotator();
                        exportMesh.Scale = xf.Scale3D;
                        if (Meta.OnlyTreeImpostors)
                        {
                            exportMesh.HlodLevel = 1;
                            exportMesh.IsImpostorOnlyProxy = true;
                        }
                        meshes.Add(exportMesh);
                    }
                }
            }
            
            var addedExtraMeshes = false;
            if (primarySmc is { } staticMeshComponent
                && (!Meta.OnlyTreeImpostors
                    || IsLikelyTreeAssetName(actor.Name)
                    || IsLikelyTreeAssetName(staticMeshComponent.GetStaticMesh()?.ResolvedObject?.Name.Text)))
            {
                var exportMesh = MeshComponent(staticMeshComponent) ?? new ExportMesh { IsEmpty = true };
                exportMesh.Name = actor.Name;
                if (Meta.OnlyTreeImpostors)
                {
                    exportMesh.HlodLevel = 1;
                    exportMesh.IsImpostorOnlyProxy = true;
                }

                // Read real UE5 distance-cull & HLOD-exclusion flags so large RVT cliffs / AlwaysLoaded landmarks
                // NEVER disappear when HLOD cells switch or camera flies far away!
                var neverDistCull = staticMeshComponent.GetOrDefault("bNeverDistanceCull", false)
                                    || !actor.GetOrDefault("bIsSpatiallyLoaded", true)
                                    || !actor.GetOrDefault("bEnableAutoLODGeneration", true)
                                    || !actor.GetOrDefault("bIsHLODRelevant", true);
                exportMesh.NeverDistanceCull = neverDistCull;

                // Preserve full absolute transform (including AttachParent & template offsets) computed by MeshComponent()!
                // Previously overwriting with RelativeLocation dropped AttachParent, causing floating rocks & displaced floors!
                if (exportMesh.IsEmpty)
                {
                    var absXf = staticMeshComponent.GetAbsoluteTransform();
                    exportMesh.Location = absXf.Translation;
                    exportMesh.Rotation = absXf.Rotator();
                    exportMesh.Scale = absXf.Scale3D;
                }

                if (Meta.ExportLocation.IsViewer && !Meta.OnlyTreeImpostors)
                {
                    var actorTpl = GetOrBuildActorTemplate(actor);
                    // Propagate Blueprint/Actor Color / Color_2 if component didn't already carry CustomPrimitiveData
                    if (exportMesh.CustomPrimitiveColor is null)
                    {
                        if (actor.TryGetValue(out FLinearColor instCol, "Color") && IsValidCustomColor(instCol))
                        {
                            exportMesh.CustomPrimitiveColor = instCol;
                            exportMesh.CustomPrimitiveColorIsInstance = true;
                        }
                        else if (!exportMesh.HasInstanceMeshOrMaterialOverride && actorTpl.ActorColor.HasValue)
                        {
                            exportMesh.CustomPrimitiveColor = actorTpl.ActorColor;
                            exportMesh.CustomPrimitiveColorIsInstance = false;
                        }
                    }
                    if (exportMesh.CustomPrimitiveColor2 is null)
                    {
                        if (actor.TryGetValue(out FLinearColor instCol2, "Color_2") && IsValidCustomColor(instCol2))
                            exportMesh.CustomPrimitiveColor2 = instCol2;
                        else if (!exportMesh.HasInstanceMeshOrMaterialOverride && actorTpl.ActorColor2.HasValue)
                            exportMesh.CustomPrimitiveColor2 = actorTpl.ActorColor2;
                    }

                    // Fast door extraction from instance or cached template (ZERO GatherTemplateProperties!)
                    var hasInstanceDoor = actor.Properties.Any(p =>
                        p.Name.Text.Equals("DoorMesh", StringComparison.Ordinal)
                        || p.Name.Text.Equals("bDoubleDoor", StringComparison.Ordinal)
                        || p.Name.Text.Equals("DoorOffset", StringComparison.Ordinal));
                    if (hasInstanceDoor)
                    {
                        foreach (var extraMesh in ExtraActorMeshes(actor))
                        {
                            if (extraMesh is not null)
                            {
                                extraMesh.SkipParentTextureData = true;
                                exportMesh.Children.Add(extraMesh);
                            }
                        }
                    }
                    else if (actorTpl.Door is { } door)
                    {
                        var exportDoorMesh = CreateViewerStaticMeshExport(null, door.DoorMeshPath);
                        if (exportDoorMesh is not null)
                        {
                            exportDoorMesh.Location = door.Offset;
                            exportDoorMesh.Rotation = door.Rotation;
                            exportDoorMesh.SkipParentTextureData = true;
                            exportMesh.Children.Add(exportDoorMesh);

                            if (door.IsDoubleDoor)
                            {
                                var exportDoubleDoorMesh = exportDoorMesh with
                                {
                                    Location = exportDoorMesh.Location with { X = -exportDoorMesh.Location.X },
                                    Scale = exportDoorMesh.Scale with { X = -exportDoorMesh.Scale.X },
                                    SkipParentTextureData = true
                                };
                                exportMesh.Children.Add(exportDoubleDoorMesh);
                            }
                            else if (!string.IsNullOrEmpty(door.DoubleDoorMeshPath))
                            {
                                var exportDoubleDoorMesh = CreateViewerStaticMeshExport(null, door.DoubleDoorMeshPath);
                                if (exportDoubleDoorMesh is not null)
                                {
                                    exportDoubleDoorMesh.Location = door.Offset;
                                    exportDoubleDoorMesh.Rotation = door.Rotation;
                                    exportDoubleDoorMesh.SkipParentTextureData = true;
                                    exportMesh.Children.Add(exportDoubleDoorMesh);
                                }
                            }
                        }
                    }
                    addedExtraMeshes = true;

                    // Merge instance TextureData + cached template TextureData without loading template .uasset!
                    HashSet<int>? seenTdIndices = null;
                    for (var pIdx = 0; pIdx < actor.Properties.Count; pIdx++)
                    {
                        var prop = actor.Properties[pIdx];
                        if (!prop.Name.Text.Equals("TextureData", StringComparison.Ordinal)) continue;
                        if (prop.Tag?.GenericValue is FPackageIndex pkgIdx)
                        {
                            seenTdIndices ??= new HashSet<int>();
                            seenTdIndices.Add(prop.ArrayIndex);
                            if (!pkgIdx.IsNull)
                            {
                                var tdPath = pkgIdx.ResolvedObject?.GetPathName();
                                if (!string.IsNullOrWhiteSpace(tdPath))
                                {
                                    exportMesh.TextureData.Add(new ExportTextureData
                                    {
                                        Index = prop.ArrayIndex,
                                        Path = tdPath,
                                        Hash = tdPath.GetHashCode()
                                    });
                                }
                            }
                        }
                    }
                    if (actorTpl.TextureData is { Length: > 0 } tplTds)
                    {
                        for (var tIdx = 0; tIdx < tplTds.Length; tIdx++)
                        {
                            var (idx, tdPath) = tplTds[tIdx];
                            if (seenTdIndices is not null && seenTdIndices.Contains(idx)) continue;
                            exportMesh.TextureData.Add(new ExportTextureData
                            {
                                Index = idx,
                                Path = tdPath,
                                Hash = tdPath.GetHashCode()
                            });
                        }
                    }

                    if (actor.TryGetValue(out FSoftObjectPath[] additionalWorlds, "AdditionalWorlds"))
                    {
                        foreach (var additionalWorldPath in additionalWorlds)
                        {
                            if (additionalWorldPath.TryLoad<UWorld>(out var world))
                            {
                                exportMesh.Children.AddRange(World(world));
                            }
                        }
                    }

                    if (loadTemplate)
                    {
                        AppendCachedBlueprintChildren(exportMesh, actor, actorTpl);
                    }
                }
                else if (Meta.ExportLocation.IsViewer && Meta.OnlyTreeImpostors)
                {
                    if (exportMesh.CustomPrimitiveColor is null)
                    {
                        if (actor.TryGetValue(out FLinearColor instCol, "Color") && IsValidCustomColor(instCol))
                        {
                            exportMesh.CustomPrimitiveColor = instCol;
                            exportMesh.CustomPrimitiveColorIsInstance = true;
                        }
                        else if (!exportMesh.HasInstanceMeshOrMaterialOverride)
                        {
                            var actorTpl = GetOrBuildActorTemplate(actor);
                            if (actorTpl.ActorColor.HasValue)
                            {
                                exportMesh.CustomPrimitiveColor = actorTpl.ActorColor;
                                exportMesh.CustomPrimitiveColorIsInstance = false;
                            }
                            if (exportMesh.CustomPrimitiveColor2 is null && actorTpl.ActorColor2.HasValue)
                                exportMesh.CustomPrimitiveColor2 = actorTpl.ActorColor2;
                        }
                    }
                    if (exportMesh.CustomPrimitiveColor2 is null
                        && actor.TryGetValue(out FLinearColor instCol2, "Color_2") && IsValidCustomColor(instCol2))
                        exportMesh.CustomPrimitiveColor2 = instCol2;
                }
                else if (!Meta.ExportLocation.IsViewer)
                {
                    foreach (var extraMesh in ExtraActorMeshes(actor))
                    {
                        exportMesh.Children.AddIfNotNull(extraMesh);
                    }
                    addedExtraMeshes = true;

                    actor.GatherTemplateProperties();
                    var textureDatas = actor.GetAllProperties<UBuildingTextureData>("TextureData");

                    foreach (var (textureData, index) in textureDatas)
                    {
                        exportMesh.TextureData.AddIfNotNull(TextureData(textureData, index));
                    }

                    if (actor.TryGetValue(out FSoftObjectPath[] additionalWorlds, "AdditionalWorlds"))
                    {
                        foreach (var additionalWorldPath in additionalWorlds)
                        {
                            if (additionalWorldPath.TryLoad<UWorld>(out var world))
                            {
                                exportMesh.Children.AddRange(World(world));
                            }
                        }
                    }

                    if (loadTemplate)
                    {
                        AppendCachedBlueprintChildren(exportMesh, actor);
                    }
                }

                if (exportMesh.TextureData.Count > 0 && exportMesh.Children.Count > 0)
                {
                    // Authentic UE5 ABuildingActor::TextureData rule:
                    // NEVER overwrite doors (DoorMesh/DoubleDoorMesh), window glass panes (MI_BreakableGlass*),
                    // or blueprint child components that already define their own OverrideMaterials!
                    static bool ShouldSkipParentTd(ExportMesh child)
                    {
                        if (child.SkipParentTextureData || child.OverrideMaterials.Count > 0)
                            return true;
                        var p = child.Path;
                        var n = child.Name ?? string.Empty;
                        if (string.IsNullOrEmpty(p)) return false;
                        if (p.Contains("Graybox_Prop", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Shutter", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Lamp", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("LightSource", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Tarp", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("Tarp", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Cloth", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Banner", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Flag", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Awning", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Curtain", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Sign", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Poster", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Wire", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Cable", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Vine", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                            || p.Contains("Plant", StringComparison.OrdinalIgnoreCase))
                            return true;
                        if (p.Contains("Door", StringComparison.OrdinalIgnoreCase)
                            && !p.Contains("Doorway", StringComparison.OrdinalIgnoreCase)
                            && !p.Contains("DoorFrame", StringComparison.OrdinalIgnoreCase))
                            return true;
                        return false;
                    }

                    void PropagateTextureData(ExportMesh node, List<ExportTextureData> tdList)
                    {
                        foreach (var child in node.Children)
                        {
                            if (ShouldSkipParentTd(child))
                                continue;
                            if (child.TextureData.Count == 0)
                                child.TextureData.AddRange(tdList);
                            if (child.Children.Count > 0)
                                PropagateTextureData(child, child.TextureData.Count > 0 ? child.TextureData : tdList);
                        }
                    }
                    PropagateTextureData(exportMesh, exportMesh.TextureData);
                }

                meshes.Add(exportMesh);
            }
            
            if (!Meta.OnlyTreeImpostors && actor.TryGetValue(out USkeletalMeshComponent skeletalMeshComponent, "SkeletalMeshComponent", "SkeletalMesh"))
            {
                var exportMesh = MeshComponent(skeletalMeshComponent) ?? new ExportMesh { IsEmpty = true };
                exportMesh.Name = actor.Name;

                if (exportMesh.IsEmpty)
                {
                    var absXf = skeletalMeshComponent.GetAbsoluteTransform();
                    exportMesh.Location = absXf.Translation;
                    exportMesh.Rotation = absXf.Rotator();
                    exportMesh.Scale = absXf.Scale3D;
                }

                if (!addedExtraMeshes)
                {
                    foreach (var extraMesh in ExtraActorMeshes(actor))
                    {
                        exportMesh.Children.AddIfNotNull(extraMesh);
                    }
                    addedExtraMeshes = true;
                }
                
                if (loadTemplate)
                {
                    AppendCachedBlueprintChildren(exportMesh, actor);
                }

                meshes.Add(exportMesh);
            }
            
            // extra meshes i.e. doors and such (only if not already added above!)
            if (!addedExtraMeshes && !Meta.OnlyTreeImpostors)
            {
                var targetMesh = meshes.FirstOrDefault();
                if (targetMesh is not null)
                {
                    foreach (var extraMesh in ExtraActorMeshes(actor))
                    {
                        targetMesh.Children.AddIfNotNull(extraMesh);
                    }
                }
            }

            // Composite Gameplay Blueprint actors & inline ISM crop actors (e.g. Sprite Shrines, farm bed ScatterPepper ISMs):
            // Always scan BlueprintCreatedComponents for extra UInstancedStaticMeshComponent crops even when actor already has a primary mesh!
            if (Meta.ExportLocation.IsViewer
                && !Meta.OnlyTreeImpostors
                && !actor.ExportType.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                && !actor.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)
                && !actor.ExportType.Contains("WaterZone", StringComparison.OrdinalIgnoreCase)
                && actor is not ALandscapeProxy)
            {
                var hadPrimaryMeshes = meshes.Count > 0;
                if (actor.TryGetValue(out FPackageIndex[] bpCreatedComps, "BlueprintCreatedComponents"))
                {
                    var bpT0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    System.Threading.Interlocked.Increment(ref StatBpCreatedCount);
                    var addedCompMeshes = 0;
                    foreach (var compRef in bpCreatedComps)
                    {
                        if (compRef is null || compRef.IsNull) continue;
                        var compName = compRef.ResolvedObject?.Name.Text ?? string.Empty;
                        if (IsViewerSkippedComponentName(compName)) continue;
                        var loadedComp = compRef.Load();
                        if (loadedComp is UInstancedStaticMeshComponent subIsm && !IsViewerSkippedComponentName(subIsm.Name))
                        {
                            var subExport = MeshComponent(subIsm);
                            if (subExport is not null)
                            {
                                subExport.Name = $"{actor.Name}_{subIsm.Name}";
                                meshes.Add(subExport);
                                addedCompMeshes++;
                            }
                        }
                        else if ((!hadPrimaryMeshes || loadedComp is USplineMeshComponent) && loadedComp is UStaticMeshComponent subSmc && !IsViewerSkippedComponentName(subSmc.Name))
                        {
                            var subExport = MeshComponent(subSmc);
                            if (subExport is not null)
                            {
                                // Fix Blueprint ConstructionScript spline cables (e.g. BP_Athena_Environmental_ZipLine_Spline_C)
                                // whose AttachParent ZiplineSpline sits at (0,0,0) while real world poles live on actor properties!
                                if (subSmc is USplineMeshComponent zSmc && subExport.Location.IsNearlyZero(1f))
                                {
                                    var sp = zSmc.SplineParams;
                                    var poleA = actor.GetOrDefault<FVector>("PoleASocketLocation");
                                    var poleB = actor.GetOrDefault<FVector>("PoleBSocketLocation");
                                    var hiEnd = actor.GetOrDefault<FVector>("HigherEndLocation");
                                    var loEnd = actor.GetOrDefault<FVector>("LowerEndLocation");
                                    FVector? resolvedOrigin = null;
                                    if (!poleA.IsNearlyZero(1f) && !poleB.IsNearlyZero(1f))
                                    {
                                        var oAB = poleA - sp.StartPos;
                                        var oAB2 = poleB - sp.EndPos;
                                        var oBA = poleB - sp.StartPos;
                                        var oBA2 = poleA - sp.EndPos;
                                        if ((oAB - oAB2).Size() < 100f)
                                            resolvedOrigin = (oAB + oAB2) * 0.5f;
                                        else if ((oBA - oBA2).Size() < 100f)
                                            resolvedOrigin = (oBA + oBA2) * 0.5f;
                                    }
                                    if (resolvedOrigin is null && !hiEnd.IsNearlyZero(1f) && !loEnd.IsNearlyZero(1f))
                                    {
                                        var oHL = hiEnd - sp.StartPos;
                                        var oHL2 = loEnd - sp.EndPos;
                                        var oLH = loEnd - sp.StartPos;
                                        var oLH2 = hiEnd - sp.EndPos;
                                        if ((oHL - oHL2).Size() < 100f)
                                            resolvedOrigin = (oHL + oHL2) * 0.5f;
                                        else if ((oLH - oLH2).Size() < 100f)
                                            resolvedOrigin = (oLH + oLH2) * 0.5f;
                                        else
                                            resolvedOrigin = ((hiEnd + loEnd) * 0.5f) - ((sp.StartPos + sp.EndPos) * 0.5f);
                                    }
                                    if (resolvedOrigin.HasValue)
                                    {
                                        subExport.Location = resolvedOrigin.Value;
                                    }
                                    else
                                    {
                                        var actorRootLoc = actor.GetAbsoluteTransformFromRootComponent().Translation;
                                        if (!actorRootLoc.IsNearlyZero(1f))
                                            subExport.Location = actorRootLoc;
                                    }
                                }
                                subExport.Name = $"{actor.Name}_{subSmc.Name}";
                                meshes.Add(subExport);
                                addedCompMeshes++;
                            }
                        }
                        else if (!hadPrimaryMeshes && loadedComp is USkeletalMeshComponent subSkel && !IsViewerSkippedComponentName(subSkel.Name))
                        {
                            var subExport = MeshComponent(subSkel);
                            if (subExport is not null)
                            {
                                subExport.Name = $"{actor.Name}_{subSkel.Name}";
                                meshes.Add(subExport);
                                addedCompMeshes++;
                            }
                        }
                    }

                    // If BlueprintCreatedComponents had no inline meshes, check Blueprint template (SCS) at actor's RootComponent transform
                    if (!hadPrimaryMeshes && addedCompMeshes == 0 && loadTemplate)
                    {
                        var rootXf = actor.GetAbsoluteTransformFromRootComponent();
                        if (!rootXf.Translation.IsNearlyZero())
                        {
                            var proxyRoot = new ExportMesh
                            {
                                Name = actor.Name,
                                IsEmpty = true,
                                Location = rootXf.Translation,
                                Rotation = rootXf.Rotator(),
                                Scale = rootXf.Scale3D
                            };
                            AppendCachedBlueprintChildren(proxyRoot, actor);
                            if (proxyRoot.Children.Count > 0)
                                meshes.Add(proxyRoot);
                        }
                    }
                    System.Threading.Interlocked.Add(ref StatBpCreatedTicks, System.Diagnostics.Stopwatch.GetTimestamp() - bpT0);
                }
            }
        }

        if (Meta.ExportLocation.IsViewer
            && !Meta.OnlyTreeImpostors
            && (actor.ExportType.Contains("Waterbody_SwimmingPool", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("Waterbody_Lake", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("WaterBodyLake", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("Waterbody_River", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("WaterBodyRiver", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("WaterBodyCustom", StringComparison.OrdinalIgnoreCase))
            && !actor.ExportType.Contains("LakeOceanEdge", StringComparison.OrdinalIgnoreCase))
        {
            // Prefer WaterBodyComponent (e.g. WaterBodyCustomComponent on Pirate Cove's pool) which carries exact Location + Scale3D!
            FTransform wt = default;
            if (actor.GetOrDefault<FPackageIndex?>("WaterBodyComponent")?.Load() is USceneComponent wbSceneComp)
            {
                wt = wbSceneComp.GetAbsoluteTransform();
            }
            if (wt.Translation.IsNearlyZero())
            {
                wt = actor.GetAbsoluteTransformFromRootComponent();
            }
            if (wt.Translation.IsNearlyZero())
            {
                foreach (var prop in actor.Properties)
                {
                    if (prop.Name.Text.Contains("Spline", StringComparison.OrdinalIgnoreCase)) continue;
                    if (prop.Tag?.GenericValue is FPackageIndex { IsNull: false } pkgRef
                        && pkgRef.Load() is USceneComponent sceneComp)
                    {
                        var candidate = sceneComp.GetAbsoluteTransform();
                        if (!candidate.Translation.IsNearlyZero())
                        {
                            wt = candidate;
                            break;
                        }
                    }
                }
            }
            if (wt.Translation.IsNearlyZero() && actor.Owner is not null)
            {
                foreach (var exp in actor.Owner.GetExports())
                {
                    if (exp.ExportType.Contains("Spline", StringComparison.OrdinalIgnoreCase)) continue;
                    if (exp is USceneComponent sc && ReferenceEquals(sc.Outer, actor))
                    {
                        var candidate = sc.GetAbsoluteTransform();
                        if (!candidate.Translation.IsNearlyZero())
                        {
                            wt = candidate;
                            break;
                        }
                    }
                }
            }
            meshes.Add(new ExportMesh
            {
                Name = actor.Name,
                Path = actor.GetPathName(),
                Location = wt.Translation,
                Rotation = wt.Rotator(),
                Scale = wt.Scale3D,
                NumLods = 1,
                SourceMesh = actor
            });
        }

        if (Meta.WorldFlags.HasFlag(EWorldFlags.Landscape)
            && !Meta.SkipLandscapeActors
            && actor is ALandscapeProxy landscapeProxy
            && landscapeProxy.LandscapeComponents is { Length: > 0 })
        {
            var transform = landscapeProxy.GetAbsoluteTransformFromRootComponent();
            if (Meta.ExportLocation.IsViewer)
            {
                meshes.Add(new ExportMesh
                {
                    Name = landscapeProxy.Name,
                    Path = landscapeProxy.GetPathName(),
                    Location = transform.Translation,
                    Scale = transform.Scale3D,
                    NumLods = 1,
                    SourceMesh = landscapeProxy
                });
            }
            else
            {
                using var landscapeMesh = new LandscapeMeshDto(landscapeProxy, FileExportOptions, ELandscapeFlags.Mesh);
                var exportMesh = new ExportMesh
                {
                    Name = landscapeProxy.Name,
                    Path = Export(landscapeProxy, embeddedAsset: true, synchronousExport: true),
                    Location = transform.Translation,
                    Scale = transform.Scale3D,
                    NumLods = LodCount(landscapeMesh),
                    SourceMesh = landscapeProxy
                };

                AddMeshMaterials(exportMesh, landscapeMesh);
                meshes.Add(exportMesh);
            }
        }

        if (!isWpHlodActor
            && !Meta.OnlyTreeImpostors
            && Meta.ExportLocation.IsViewer
            && Meta.WorldFlags.HasFlag(EWorldFlags.Actors)
            && meshes.Count == 0
            && _levelInstanceDepth < 3
            && (actor.ExportType.Contains("LevelInstance", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("PackedLevelActor", StringComparison.OrdinalIgnoreCase))
            && actor.TryGetValue(out FSoftObjectPath liWorldPath, "WorldAsset")
            && !string.IsNullOrEmpty(liWorldPath.AssetPathName.Text))
        {
            var normPath = liWorldPath.AssetPathName.Text.Split('.')[0];
            _visitedLevelInstances ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_visitedLevelInstances.Add(normPath))
            {
                var liT0 = System.Diagnostics.Stopwatch.GetTimestamp();
                System.Threading.Interlocked.Increment(ref StatLevelInstCount);
                _levelInstanceDepth++;
                try
                {
                    if (liWorldPath.TryLoad<UWorld>(out var liWorld) && liWorld.PersistentLevel.Load() is ULevel liLevel)
                    {
                        var liMeshes = Level(liLevel);
                        if (liMeshes.Count > 0)
                        {
                            var liXf = actor.GetAbsoluteTransformFromRootComponent();
                            var container = new ExportMesh
                            {
                                Name = actor.Name,
                                IsEmpty = true,
                                Location = liXf.Translation,
                                Rotation = liXf.Rotator(),
                                Scale = liXf.Scale3D
                            };
                            container.Children.AddRange(liMeshes);
                            meshes.Add(container);
                        }
                    }
                }
                catch { }
                finally
                {
                    _levelInstanceDepth--;
                    _visitedLevelInstances.Remove(normPath);
                    System.Threading.Interlocked.Add(ref StatLevelInstTicks, System.Diagnostics.Stopwatch.GetTimestamp() - liT0);
                }
            }
        }

        if (isWpHlodActor && Meta.WorldFlags.HasFlag(EWorldFlags.HLODs) && !Meta.OnlyTreeImpostors)
        {
            var hlT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            System.Threading.Interlocked.Increment(ref StatHlodCount);
            {
                var sourceCellGuid = actor.GetOrDefault<global::CUE4Parse.UE4.Objects.Core.Misc.FGuid>("SourceCellGuid");
                var hlodBounds = actor.GetOrDefault<FBox>("HLODBounds");
                var minVisDistCm = actor.GetOrDefault("MinVisibleDistance", 0.0);
                var hlodTier = actor.Name.Contains("HLOD2", StringComparison.OrdinalIgnoreCase) ? 3
                             : actor.Name.Contains("HLOD1", StringComparison.OrdinalIgnoreCase) ? 2
                             : 1;
                var instanceComponents = actor.GetOrDefault<FPackageIndex[]>("InstanceComponents", []);
                var seenComp = new HashSet<UObject>();
                var compsToExport = new List<USceneComponent>();
                foreach (var instanceComponentLazy in instanceComponents)
                {
                    if (instanceComponentLazy is { IsNull: false } && instanceComponentLazy.Load<USceneComponent>() is { } sc && seenComp.Add(sc))
                        compsToExport.Add(sc);
                }
                if (actor.GetOrDefault<FPackageIndex?>("RootComponent") is { IsNull: false } rootRef
                    && rootRef.Load<USceneComponent>() is { } rootSc && seenComp.Add(rootSc))
                    compsToExport.Add(rootSc);

                foreach (var instanceComponent in compsToExport)
                {
                    // Skip WaterHLODMeshComponent (untextured/duplicate water plane; we render live WaterRenderer)
                    if (instanceComponent.Name.Contains("WaterHLOD", StringComparison.OrdinalIgnoreCase))
                        continue;

                    ExportMesh? component;
                    string? matCoordSource = null;
                    if (instanceComponent is UStaticMeshComponent hSmc)
                    {
                        var ovArr = hSmc.GetOrDefault<FPackageIndex[]?>("OverrideMaterials", null);
                        matCoordSource = ovArr?.FirstOrDefault(m => m is { IsNull: false })?.ResolvedObject?.Name.Text;
                        if (string.IsNullOrEmpty(matCoordSource) && !TryParseUe5HlodGridCoord(actor.Name, out _, out _, out _))
                        {
                            var smDef = hSmc.GetStaticMesh()?.Load<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
                            matCoordSource = smDef?.Materials?.FirstOrDefault(m => m is { IsNull: false })?.ResolvedObject?.Name.Text;
                        }
                    }

                    if (instanceComponent is UInstancedStaticMeshComponent ismComp)
                    {
                        if (ismComp.PerInstanceSMData is not { Length: > 0 }) continue;
                        component = MeshComponent(ismComp);
                        if (component is null) continue;
                        var transform = ismComp.GetAbsoluteTransform();
                        component.Location = transform.Translation;
                        component.Rotation = transform.Rotation.Rotator();
                        component.Scale = transform.Scale3D;
                        var instTransforms = new List<ExportTransform>(ismComp.PerInstanceSMData.Length);
                        for (var ii = 0; ii < ismComp.PerInstanceSMData.Length; ii++)
                            instTransforms.Add(new ExportTransform(ismComp.PerInstanceSMData[ii].TransformData));
                        TagHlodMetadataRecursive(component, 1, false, 0, 0, 0f);
                        component.SourceCellGuid = sourceCellGuid;
                        component.HlodBounds = hlodBounds;
                        component.MinVisibleDistance = (float)(minVisDistCm * 0.01);
                        ismComp.TryGetValue(out float[]? perInstCpd, "PerInstanceSMCustomData");
                        ismComp.TryGetValue(out int numCdf, "NumCustomDataFloats");
                        SplitAndAddIsmWithCustomData(meshes, component, instTransforms, null, perInstCpd, numCdf);
                        continue;
                    }
                    else
                    {
                        component = MeshComponent(instanceComponent);
                        if (component is null) continue;
                        var transform = instanceComponent.GetAbsoluteTransform();
                        component.Location = transform.Translation;
                        component.Rotation = transform.Rotation.Rotator();
                        component.Scale = transform.Scale3D;
                    }

                    if (component.Instances.Count > 0)
                    {
                        TagHlodMetadataRecursive(component, 1, false, 0, 0, 0f);
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(matCoordSource))
                            matCoordSource = component.OverrideMaterials.FirstOrDefault()?.Name ?? component.Materials.FirstOrDefault()?.Name ?? actor.Name;
                        var hasGrid = TryParseUe5HlodGridCoord(matCoordSource, out var gx, out var gz, out var szM);
                        TagHlodMetadataRecursive(component, hlodTier, hasGrid, gx, gz, szM);
                    }
                    component.SourceCellGuid = sourceCellGuid;
                    component.HlodBounds = hlodBounds;
                    component.MinVisibleDistance = (float)(minVisDistCm * 0.01);
                    meshes.Add(component);
                }
            }
            System.Threading.Interlocked.Add(ref StatHlodTicks, System.Diagnostics.Stopwatch.GetTimestamp() - hlT0);
        }

        return meshes;
    }

    public List<ExportObject> Blueprint(UBlueprintGeneratedClass blueprintGeneratedClass)
    {
        var objects = new List<ExportObject>();

        // Walk up SuperStruct chain (max 4 levels) so child vehicle/prop Blueprints inherit their Skeletal/Static mesh components!
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentBp = blueprintGeneratedClass;
        for (var depth = 0; currentBp is not null && depth < 4; depth++)
        {
            var bpPath = currentBp.GetPathName();
            if (!visited.Add(bpPath)) break;

            objects.AddRangeIfNotNull(ConstructionScript(currentBp));
            objects.AddRangeIfNotNull(InheritableComponentHandler(currentBp));

            if (currentBp.ClassDefaultObject != null && currentBp.ClassDefaultObject.TryLoad(out var classDefaultObject))
            {
                objects.AddRangeIfNotNull(Actor(classDefaultObject!, loadTemplate: false));
            }

            if (objects.Any(o => o is ExportMesh { IsEmpty: false }))
                break;

            currentBp = currentBp.SuperStruct?.Load<UBlueprintGeneratedClass>();
        }

        // Deduplicate by mesh path + transform when base and child both expose the same component
        if (objects.Count > 1)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            objects.RemoveAll(o => o is ExportMesh em && !em.IsEmpty
                && !seen.Add($"{em.Path}|{em.Location.X:0.##},{em.Location.Y:0.##},{em.Location.Z:0.##}"));
        }

        return objects;
    }

    public List<ExportObject> ConstructionScript(UObject blueprint)
    {
        if (!blueprint.TryGetValue(out UObject constructionScript, "SimpleConstructionScript")) return [];
        
        var objects = new List<ExportObject>();
        
        var allNodes = constructionScript.GetOrDefault("AllNodes", Array.Empty<UObject>());
        foreach (var node in allNodes)
        {
            var componentTemplate = node.GetOrDefault<UObject>("ComponentTemplate");
            if (componentTemplate is null) continue;
            if (Meta.ExportLocation.IsViewer && IsViewerSkippedComponentName(componentTemplate.Name)) continue;

            if (componentTemplate is UInstancedStaticMeshComponent instancedStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(instancedStaticMeshComponent));
            }
            else if (componentTemplate is UStaticMeshComponent subStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(subStaticMeshComponent));
            }
            else if (componentTemplate is USkeletalMeshComponent subSkeletalMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(subSkeletalMeshComponent));
            }
            else if (componentTemplate is ULightComponentBase pointLightComponent)
            {
                objects.AddIfNotNull(LightComponent(pointLightComponent));
            }
        }

        return objects;
    }
    
    public List<ExportObject> InheritableComponentHandler(UObject blueprint)
    {
        if (!blueprint.TryGetValue(out UObject inheritableComponentHandler, "InheritableComponentHandler")) return [];
        
        var objects = new List<ExportObject>();
        
        var records = inheritableComponentHandler.GetOrDefault("Records", Array.Empty<FStructFallback>());
        foreach (var record in records)
        {
            var componentTemplate = record.GetOrDefault<UObject>("ComponentTemplate");
            if (componentTemplate is null) continue;
            if (Meta.ExportLocation.IsViewer && IsViewerSkippedComponentName(componentTemplate.Name)) continue;

            if (componentTemplate is UInstancedStaticMeshComponent instancedStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(instancedStaticMeshComponent));
            }
            else if (componentTemplate is UStaticMeshComponent subStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(subStaticMeshComponent));
            }
            else if (componentTemplate is USkeletalMeshComponent subSkeletalMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(subSkeletalMeshComponent));
            }
            else if (componentTemplate is ULightComponentBase pointLightComponent)
            {
                objects.AddIfNotNull(LightComponent(pointLightComponent));
            }
        }

        return objects;
    }

    public ExportLight? LightComponent(ULightComponentBase lightComponent)
    {
        lightComponent.GatherTemplateProperties();
        return lightComponent switch
        {
            UPointLightComponent pointLightComponent => LightComponent(pointLightComponent),
            _ => null
        };
    }

    public ExportLight LightComponent(UPointLightComponent pointLightComponent)
    {
        return new ExportPointLight
        {
            Name = pointLightComponent.Name,
            Location = pointLightComponent.RelativeLocation,
            Rotation = pointLightComponent.RelativeRotation,
            Scale = pointLightComponent.RelativeScale3D,
            Intensity = pointLightComponent.Intensity,
            Color = pointLightComponent.LightColor.ToLinearColor(),
            CastShadows = pointLightComponent.CastShadows,
            AttenuationRadius = pointLightComponent.AttenuationRadius,
            Radius = pointLightComponent.SourceRadius
        };
    }
}
