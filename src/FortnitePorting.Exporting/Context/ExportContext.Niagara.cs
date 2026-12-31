using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.CUE4Parse.Extensions;
using Serilog;

namespace FortnitePorting.Exporting.Context;

public partial class ExportContext
{
    public readonly record struct ViewerVfxEmitter(
        float X, float Y, float Z,
        float ColorR, float ColorG, float ColorB,
        int SubUvX, int SubUvY,
        string? SpriteTexturePath,
        int Kind,
        float BaseScaleMeters,
        float SpreadMeters,
        int ParticlesPerEmitter,
        bool IsAdditive,
        float EmissiveGain = 1.0f,
        float Opacity = 1.0f,
        float RateScale = 1.0f,
        float StretchAspect = 1.0f);

    private sealed record CachedNiagaraSpriteMeta(
        string? SpriteTexturePath,
        int SubUvX,
        int SubUvY,
        float ColorR, float ColorG, float ColorB,
        bool IsAdditive,
        int Kind,
        float EmissiveGain,
        float Opacity,
        float ScaleHint,
        float RateScale,
        float StretchAspect,
        string RendererKind);

    public static readonly ConcurrentQueue<ViewerVfxEmitter> PendingViewerVfxEmitters = new();
    private static readonly ConcurrentDictionary<string, CachedNiagaraSpriteMeta[]?> ViewerNiagaraCache = new(StringComparer.OrdinalIgnoreCase);
    public static int VfxDiagActorsSeen;
    public static int VfxDiagCompsFound;
    public static int VfxDiagAssetsFound;
    public static int VfxDiagMetasResolved;
    public static int VfxDiagEnqueued;

    public static void ClearViewerNiagaraCache()
    {
        while (PendingViewerVfxEmitters.TryDequeue(out _)) { }
        ViewerNiagaraCache.Clear();
        VfxDiagActorsSeen = 0;
        VfxDiagCompsFound = 0;
        VfxDiagAssetsFound = 0;
        VfxDiagMetasResolved = 0;
        VfxDiagEnqueued = 0;
    }

    /// <summary>
    /// Extracts real renderer metadata from a standalone UNiagaraSystem / UNiagaraEmitter
    /// and queues animated GPU-instanced billboards for immediate 3D Viewer inspection.
    /// </summary>
    public static int TryExtractStandaloneNiagaraSystem(UObject niagaraSysObj, float x = 0f, float y = 1.0f, float z = 0f)
    {
        var sysPath = niagaraSysObj.GetPathName();
        if (string.IsNullOrEmpty(sysPath)) sysPath = niagaraSysObj.Name;
        var metas = ResolveNiagaraSpriteMetas(niagaraSysObj, sysPath);
        if (metas is null || metas.Length == 0)
        {
            Log.Warning("[NIAGARA] Standalone system '{Sys}' had no supported enabled renderers (Sprite/Ribbon/Mesh).", sysPath);
            return 0;
        }

        var enqueued = 0;
        foreach (var meta in metas)
        {
            var (baseScale, spread, pCount) = GetDefaultEmitterSizing(meta);
            // Slightly richer density for isolated single-system inspection
            pCount = Math.Clamp((int)(pCount * 1.6f), 10, 36);
            PendingViewerVfxEmitters.Enqueue(new ViewerVfxEmitter(
                x, y, z,
                meta.ColorR, meta.ColorG, meta.ColorB,
                meta.SubUvX, meta.SubUvY,
                meta.SpriteTexturePath,
                meta.Kind,
                baseScale * 0.45f,
                spread * 0.42f,
                pCount,
                meta.IsAdditive,
                meta.EmissiveGain,
                meta.Opacity,
                meta.RateScale,
                meta.StretchAspect));
            enqueued++;
            Log.Information("[NIAGARA] Standalone emitter '{Kind}' tex='{Tex}' subUV={Sx}x{Sy} add={Add} kind={K} gain={Gain:0.00} op={Op:0.00} rate={Rate:0.00} stretch={Str:0.00}",
                meta.RendererKind, meta.SpriteTexturePath ?? "<radial>", meta.SubUvX, meta.SubUvY,
                meta.IsAdditive, meta.Kind, meta.EmissiveGain, meta.Opacity, meta.RateScale, meta.StretchAspect);
        }
        return enqueued;
    }

    private static (float BaseScale, float Spread, int Count) GetDefaultEmitterSizing(CachedNiagaraSpriteMeta meta)
    {
        var (baseScale, spread, count) = meta.Kind switch
        {
            0 => (4.2f, 8.5f, 14), // splash / waterfall / slurp
            1 => (1.8f, 3.5f, 10), // bubble / ripple
            2 => (3.8f, 6.0f, 12), // steam / smoke / mist
            3 => (1.25f, 2.2f, 12), // fire / flame / ember
            5 => (0.65f, 6.5f, 20), // snow / ash / falling
            6 => (0.85f, 3.8f, 16), // spark / burst
            7 => (1.35f, 3.2f, 10), // ribbon / trail / beam
            _ => (2.2f, 4.0f, 8)   // ambient / dust / aura
        };
        return (baseScale * meta.ScaleHint, spread * Math.Clamp(meta.ScaleHint, 0.7f, 1.5f), count);
    }

    private static bool IsPlaceholderVfxTexture(string path)
    {
        var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        var file = slash >= 0 ? path[(slash + 1)..] : path;
        var dot = file.IndexOf('.');
        if (dot > 0) file = file[..dot];
        if (string.IsNullOrWhiteSpace(file)) return true;

        var lower = file.ToLowerInvariant();
        if (lower is "white" or "black" or "gray" or "grey" or "grid" or "blank" or "default"
            or "defaultwhite" or "defaultblack" or "defaultdiffuse" or "defaulttexture"
            or "t_defaultwhite" or "t_defaultblack" or "t_default_white" or "t_default_black"
            or "white_1x1" or "black_1x1" or "t_blank" or "t_grid" or "t_flatnormal"
            or "flatnormal" or "lineargray" or "normalmap")
            return true;

        return lower.EndsWith("_n", StringComparison.Ordinal)
               || lower.EndsWith("_nm", StringComparison.Ordinal)
               || lower.EndsWith("_normal", StringComparison.Ordinal)
               || lower.EndsWith("_normalmap", StringComparison.Ordinal)
               || lower.StartsWith("default_normal", StringComparison.Ordinal);
    }

    private static CachedNiagaraSpriteMeta[]? ResolveNiagaraSpriteMetas(UObject niagaraSysObj, string sysPath)
    {
        return ViewerNiagaraCache.GetOrAdd(sysPath, _ =>
        {
            try
            {
                var exports = niagaraSysObj.Owner?.GetExports();
                if (exports is null) return null;
                var results = new List<CachedNiagaraSpriteMeta>(6);
                var meshRenderersSkipped = 0;

                foreach (var ex in exports)
                {
                    var isSprite = ex.ExportType.Equals("NiagaraSpriteRendererProperties", StringComparison.OrdinalIgnoreCase);
                    var isRibbon = ex.ExportType.Equals("NiagaraRibbonRendererProperties", StringComparison.OrdinalIgnoreCase);
                    var isMesh = ex.ExportType.Equals("NiagaraMeshRendererProperties", StringComparison.OrdinalIgnoreCase);
                    if (!isSprite && !isRibbon && !isMesh) continue;
                    if (!ex.GetOrDefault("bIsEnabled", true)) continue;

                    FPackageIndex? matRef = null;
                    if (isSprite || isRibbon)
                    {
                        matRef = ex.GetOrDefault<FPackageIndex?>("Material");
                    }
                    else if (isMesh)
                    {
                        // Extract real override material or first mesh slot material for lightweight preview
                        if (ex.TryGetValue(out UScriptArray ovMats, "OverrideMaterials"))
                        {
                            foreach (var ov in ovMats.Properties)
                            {
                                var fs = UnwrapStruct(ov.GenericValue);
                                var candidate = fs?.GetOrDefault<FPackageIndex?>("ExplicitMat")
                                                ?? fs?.GetOrDefault<FPackageIndex?>("Material")
                                                ?? ov.GenericValue as FPackageIndex;
                                if (candidate is { IsNull: false })
                                {
                                    matRef = candidate;
                                    break;
                                }
                            }
                        }
                        if (matRef is null || matRef.IsNull)
                        {
                            // Fallback to slot-0 material of the real UStaticMesh assigned to NiagaraMeshRendererProperties.Meshes
                            if (ex.TryGetValue(out UScriptArray meshArr, "Meshes"))
                            {
                                foreach (var me in meshArr.Properties)
                                {
                                    var mfs = UnwrapStruct(me.GenericValue);
                                    var meshRef = mfs?.GetOrDefault<FPackageIndex?>("Mesh") ?? me.GenericValue as FPackageIndex;
                                    if (meshRef is not { IsNull: false } || meshRef.Load() is not UStaticMesh sm) continue;
                                    if (sm.Materials is { Length: > 0 } && sm.Materials[0] is { IsNull: false } slot0)
                                    {
                                        matRef = slot0;
                                        break;
                                    }
                                    if (sm.StaticMaterials is { Length: > 0 } && sm.StaticMaterials[0].MaterialInterface is { IsNull: false } sSlot0)
                                    {
                                        matRef = sSlot0;
                                        break;
                                    }
                                }
                            }
                        }
                        if (matRef is null || matRef.IsNull)
                        {
                            meshRenderersSkipped++;
                            continue;
                        }
                    }

                    if (matRef is null || matRef.IsNull) continue;
                    var matObj = matRef.Load();
                    if (matObj is null) continue;

                    var sx = 1;
                    var sy = 1;
                    var stretchAspect = 1.0f;
                    if (isSprite)
                    {
                        var subUv = ex.GetOrDefault<FVector2D>("SubImageSize");
                        sx = Math.Clamp((int)MathF.Round(subUv.X), 1, 16);
                        sy = Math.Clamp((int)MathF.Round(subUv.Y), 1, 16);
                        if (ex.TryGetValue(out FName alignName, "Alignment")
                            && alignName.Text.Contains("Velocity", StringComparison.OrdinalIgnoreCase))
                        {
                            stretchAspect = 1.85f;
                        }
                    }
                    else if (isRibbon)
                    {
                        stretchAspect = 1.75f;
                    }

                    string? texPath = null;
                    string? fallbackTexPath = null;
                    float cr = 0.88f, cg = 0.94f, cb = 1.0f;
                    float emissiveGain = 1.0f;
                    float opacity = 1.0f;
                    float scaleHint = 1.0f;
                    float rateScale = 1.0f;
                    var gotColor = false;
                    var gotBlendMode = false;

                    var isAdditive = matObj.Name.Contains("Glow", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Fire", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Flame", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Ember", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Spark", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Beam", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Laser", StringComparison.OrdinalIgnoreCase)
                                     || matObj.Name.Contains("Add", StringComparison.OrdinalIgnoreCase);

                    // Walk material instance + up to 5 parent materials for real UE5 texture, blend mode, HDR emissive & tint
                    UObject? curMat = matObj;
                    for (var d = 0; curMat is not null && d < 6; d++)
                    {
                        if (!gotBlendMode)
                        {
                            if (curMat.TryGetValue(out FStructFallback baseOv, "BasePropertyOverrides")
                                && baseOv.TryGetValue(out FName bmOv, "BlendMode"))
                            {
                                gotBlendMode = ApplyNiagaraBlendMode(bmOv.Text, ref isAdditive);
                            }
                            else if (curMat.TryGetValue(out FName bmBase, "BlendMode"))
                            {
                                gotBlendMode = ApplyNiagaraBlendMode(bmBase.Text, ref isAdditive);
                            }
                        }

                        if (texPath is null && curMat.TryGetValue(out UScriptArray tArr, "TextureParameterValues"))
                        {
                            foreach (var it in tArr.Properties)
                            {
                                var fs = UnwrapStruct(it.GenericValue);
                                if (fs is null) continue;
                                var pName = ReadParamName(fs);
                                var pv = fs.GetOrDefault<FPackageIndex?>("ParameterValue");
                                if (pv?.ResolvedObject?.GetPathName() is not { Length: > 0 } pPath) continue;
                                if (IsPlaceholderVfxTexture(pPath)) continue;

                                var preferred = pName.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Sprite", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("SubUV", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Flipbook", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Smoke", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Flame", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Fire", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Particle", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Spark", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Mist", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Splash", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Glow", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Base", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Main", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Tex", StringComparison.OrdinalIgnoreCase);
                                var noisy = pName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Ramp", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Distort", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("Flow", StringComparison.OrdinalIgnoreCase);
                                if (preferred && !noisy)
                                {
                                    texPath = pPath;
                                    break;
                                }
                                fallbackTexPath ??= pPath;
                            }
                        }

                        if (!gotColor && curMat.TryGetValue(out UScriptArray vArr, "VectorParameterValues"))
                        {
                            foreach (var it in vArr.Properties)
                            {
                                var fs = UnwrapStruct(it.GenericValue);
                                if (fs is null) continue;
                                var pName = ReadParamName(fs);
                                var isColorParam = pName.Equals("ColorMul", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("Color", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("EmissiveColor", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("EmissiveTint", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("GlowColor", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("FireColor", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("SmokeColor", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("Tint", StringComparison.OrdinalIgnoreCase);
                                if (!isColorParam || !fs.TryGetValue(out FLinearColor col, "ParameterValue")) continue;

                                var maxC = MathF.Max(col.R, MathF.Max(col.G, col.B));
                                if (maxC > 0.05f)
                                {
                                    if (maxC > 1.05f)
                                    {
                                        // Preserve HDR brightness as perceptual EmissiveGain instead of crushing fire/sparks!
                                        emissiveGain = Math.Max(emissiveGain, Math.Clamp(MathF.Pow(maxC, 0.55f), 1.0f, 3.2f));
                                        var inv = 1.0f / maxC;
                                        cr = Math.Clamp(MathF.Pow(Math.Clamp(col.R * inv, 0f, 1f), 1f / 2.2f), 0.08f, 1f);
                                        cg = Math.Clamp(MathF.Pow(Math.Clamp(col.G * inv, 0f, 1f), 1f / 2.2f), 0.08f, 1f);
                                        cb = Math.Clamp(MathF.Pow(Math.Clamp(col.B * inv, 0f, 1f), 1f / 2.2f), 0.08f, 1f);
                                    }
                                    else
                                    {
                                        cr = Math.Clamp(MathF.Pow(Math.Clamp(col.R, 0f, 1f), 1f / 2.2f), 0.08f, 1f);
                                        cg = Math.Clamp(MathF.Pow(Math.Clamp(col.G, 0f, 1f), 1f / 2.2f), 0.08f, 1f);
                                        cb = Math.Clamp(MathF.Pow(Math.Clamp(col.B, 0f, 1f), 1f / 2.2f), 0.08f, 1f);
                                    }
                                    gotColor = true;
                                    break;
                                }
                            }
                        }

                        if (curMat.TryGetValue(out UScriptArray sArr, "ScalarParameterValues"))
                        {
                            foreach (var it in sArr.Properties)
                            {
                                var fs = UnwrapStruct(it.GenericValue);
                                if (fs is null) continue;
                                var pName = ReadParamName(fs);
                                if (!fs.TryGetValue(out float sv, "ParameterValue") || !float.IsFinite(sv)) continue;
                                if (sv <= 0f) continue;

                                if (pName.Equals("EmissiveStrength", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("EmissiveIntensity", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("EmissiveBoost", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("EmissiveMul", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("Brightness", StringComparison.OrdinalIgnoreCase)
                                    || pName.Equals("GlowIntensity", StringComparison.OrdinalIgnoreCase))
                                {
                                    emissiveGain = Math.Clamp(emissiveGain * Math.Clamp(MathF.Pow(sv, 0.45f), 0.45f, 2.4f), 0.25f, 3.8f);
                                }
                                else if (pName.Equals("Opacity", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("OpacityMul", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("AlphaMultiplier", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("AlphaScale", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("Density", StringComparison.OrdinalIgnoreCase))
                                {
                                    opacity = Math.Clamp(sv, 0.15f, 1.8f);
                                }
                                else if (pName.Equals("SubUVRate", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("FlipbookSpeed", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("PlayRate", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("Speed", StringComparison.OrdinalIgnoreCase))
                                {
                                    rateScale = Math.Clamp(sv, 0.35f, 2.5f);
                                }
                                else if (pName.Equals("SizeMul", StringComparison.OrdinalIgnoreCase)
                                         || pName.Equals("Scale", StringComparison.OrdinalIgnoreCase))
                                {
                                    scaleHint = Math.Clamp(sv, 0.5f, 2.0f);
                                }
                            }
                        }

                        curMat = curMat.GetOrDefault<FPackageIndex?>("Parent")?.Load();
                    }

                    texPath ??= fallbackTexPath;
                    var nameL = (sysPath + " " + matObj.Name).ToLowerInvariant();
                    var kind = isRibbon ? 7
                             : nameL.Contains("spark") || nameL.Contains("electric") || nameL.Contains("lightning") || nameL.Contains("muzzle") || nameL.Contains("tracer") || nameL.Contains("burst") ? 6
                             : nameL.Contains("snow") || nameL.Contains("blizzard") || nameL.Contains("ash") || nameL.Contains("petal") || nameL.Contains("confetti") ? 5
                             : nameL.Contains("ribbon") || nameL.Contains("trail") || nameL.Contains("beam") || nameL.Contains("laser") ? 7
                             : nameL.Contains("fire") || nameL.Contains("flame") || nameL.Contains("ember") || nameL.Contains("torch") || nameL.Contains("campfire") ? 3
                             : nameL.Contains("geyser") || nameL.Contains("steam") || nameL.Contains("smoke") || nameL.Contains("fog") || nameL.Contains("mist") ? 2
                             : nameL.Contains("bubble") || nameL.Contains("ripple") ? 1
                             : nameL.Contains("splash") || nameL.Contains("waterfall") || nameL.Contains("slurp") || nameL.Contains("spray") || nameL.Contains("fountain") ? 0
                             : 4;
                    if (!gotColor && kind == 0 && nameL.Contains("slurp")) { cr = 0.25f; cg = 0.88f; cb = 0.98f; }
                    else if (!gotColor && kind == 3 && cr > 0.8f && cg > 0.8f && cb > 0.8f) { cr = 1.0f; cg = 0.56f; cb = 0.16f; }
                    else if (!gotColor && kind == 6) { cr = 1.0f; cg = 0.82f; cb = 0.36f; emissiveGain = Math.Max(emissiveGain, 1.45f); }
                    else if (!gotColor && kind == 5) { cr = 0.92f; cg = 0.96f; cb = 1.0f; }

                    var rendererLabel = isRibbon ? "Ribbon" : isMesh ? "MeshProxy" : "Sprite";
                    results.Add(new CachedNiagaraSpriteMeta(
                        texPath, sx, sy, cr, cg, cb, isAdditive, kind,
                        emissiveGain, opacity, scaleHint, rateScale, stretchAspect, rendererLabel));
                    if (results.Count >= 6) break;
                }

                if (meshRenderersSkipped > 0 && results.Count == 0)
                    Log.Debug("[NIAGARA] '{Sys}' has {Count} mesh renderer(s) with no override material.", sysPath, meshRenderersSkipped);

                return results.Count > 0 ? results.ToArray() : null;
            }
            catch (Exception ex)
            {
                Log.Debug("[NIAGARA] Failed reading Niagara metadata for '{Sys}': {Msg}", sysPath, ex.Message);
            }
            return null;
        });
    }

    private static FStructFallback? UnwrapStruct(object? value) =>
        value is FStructFallback direct ? direct
        : value is FScriptStruct { StructType: FStructFallback inner } ? inner
        : null;

    private static string ReadParamName(FStructFallback fs) =>
        fs.TryGetValue(out FStructFallback pi, "ParameterInfo") && pi.TryGetValue(out FName fn, "Name")
            ? fn.Text
            : string.Empty;

    private static bool ApplyNiagaraBlendMode(string blendModeText, ref bool isAdditive)
    {
        if (blendModeText.Contains("Additive", StringComparison.OrdinalIgnoreCase))
        {
            isAdditive = true;
            return true;
        }
        if (blendModeText.Contains("Translucent", StringComparison.OrdinalIgnoreCase)
            || blendModeText.Contains("Masked", StringComparison.OrdinalIgnoreCase)
            || blendModeText.Contains("AlphaComposite", StringComparison.OrdinalIgnoreCase)
            || blendModeText.Contains("Modulate", StringComparison.OrdinalIgnoreCase))
        {
            isAdditive = false;
            return true;
        }
        return false;
    }

    private static FPackageIndex? FindNiagaraAssetAlongTemplate(UObject comp)
    {
        var cur = comp;
        for (var d = 0; cur is not null && d < 4; d++)
        {
            if (cur.TryGetValue(out FPackageIndex? sysRef, "Asset") && sysRef is { IsNull: false })
                return sysRef;
            cur = cur.Template?.Load();
        }
        return null;
    }

    private static bool IsLikelyVfxActorName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        // Skip obvious non-VFX static snow/fire props so winter maps don't scan ~1,800 meshes per load!
        if (name.Contains("SnowPile", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SnowBank", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SnowRock", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SnowDrift", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Snowman", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SnowFlake", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SnowGlobe", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Snowy", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FireHydrant", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FireExtinguisher", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FireTruck", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FireAlarm", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FireEscape", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Firewood", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SplashPad", StringComparison.OrdinalIgnoreCase))
            return false;
        return name.Contains("Niagara", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Geyser", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Campfire", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SlurpGeyser", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Smoke", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Steam", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Torch", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Fire", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Flame", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Fountain", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Snow", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Spark", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Lightning", StringComparison.OrdinalIgnoreCase)
            || name.Contains("VFX_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_VFX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FogSheet", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MistSheet", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DustMote", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Splash", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryExtractViewerNiagaraEmitter(UObject actor)
    {
        if (PendingViewerVfxEmitters.Count >= 2048) return;
        System.Threading.Interlocked.Increment(ref VfxDiagActorsSeen);
        try
        {
            var actorXf = actor.GetAbsoluteTransformFromRootComponent();
            var actorLoc = actorXf.Translation;
            if (actorLoc.IsNearlyZero() && actor.TryGetValue(out FPackageIndex? rootRef, "RootComponent") && rootRef?.Load() is { } rootComp)
                rootComp.TryGetValue(out actorLoc, "RelativeLocation");

            var compCandidates = new List<UObject>(4);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddIfNiagara(UObject? co)
            {
                if (co is null) return;
                if (!co.ExportType.Contains("Niagara", StringComparison.OrdinalIgnoreCase)) return;
                var key = co.GetPathName();
                if (seen.Add(key)) compCandidates.Add(co);
            }

            if (actor.TryGetValue(out FPackageIndex? nc, "NiagaraComponent")) AddIfNiagara(nc?.Load());
            if (actor.TryGetValue(out UScriptArray instComps, "InstanceComponents"))
                foreach (var it in instComps.Properties)
                    if (it.GenericValue is FPackageIndex pi) AddIfNiagara(pi.Load());
            if (actor.TryGetValue(out FPackageIndex[] bpCreated, "BlueprintCreatedComponents"))
                foreach (var pi in bpCreated) AddIfNiagara(pi?.Load());
            AddIfNiagara(actor);

            // Walk Blueprint SCS & ICH template hierarchy if actor instance carries no inline NiagaraComponent
            if (compCandidates.Count == 0 && actor.Class?.Load() is { } bpClass)
            {
                if (bpClass.TryGetValue(out UObject scs, "SimpleConstructionScript")
                    && scs.TryGetValue(out UObject[] allNodes, "AllNodes"))
                {
                    foreach (var node in allNodes)
                        AddIfNiagara(node?.GetOrDefault<UObject>("ComponentTemplate"));
                }
                if (bpClass.TryGetValue(out UObject ich, "InheritableComponentHandler")
                    && ich.TryGetValue(out FStructFallback[] records, "Records"))
                {
                    foreach (var rec in records)
                        AddIfNiagara(rec?.GetOrDefault<UObject>("ComponentTemplate"));
                }
            }

            foreach (var comp in compCandidates)
            {
                System.Threading.Interlocked.Increment(ref VfxDiagCompsFound);
                var sysRef = FindNiagaraAssetAlongTemplate(comp);
                if (sysRef is null || sysRef.IsNull) continue;
                System.Threading.Interlocked.Increment(ref VfxDiagAssetsFound);
                var sysPath = sysRef.ResolvedObject?.GetPathName();
                if (string.IsNullOrEmpty(sysPath)) continue;

                CachedNiagaraSpriteMeta[]? metas;
                if (ViewerNiagaraCache.TryGetValue(sysPath, out var cached))
                    metas = cached;
                else if (sysRef.Load() is { } sysObj)
                    metas = ResolveNiagaraSpriteMetas(sysObj, sysPath);
                else
                    continue;

                if (metas is null || metas.Length == 0) continue;
                System.Threading.Interlocked.Increment(ref VfxDiagMetasResolved);
                var pos = comp.TryGetValue(out FVector cl, "RelativeLocation") && (cl.X != 0 || cl.Y != 0 || cl.Z != 0) && !ReferenceEquals(comp, actor)
                    ? new FVector(actorLoc.X + cl.X, actorLoc.Y + cl.Y, actorLoc.Z + cl.Z)
                    : actorLoc;

                foreach (var meta in metas)
                {
                    if (PendingViewerVfxEmitters.Count >= 2048) break;
                    var (baseScale, spread, pCount) = GetDefaultEmitterSizing(meta);

                    PendingViewerVfxEmitters.Enqueue(new ViewerVfxEmitter(
                        pos.X * 0.01f, pos.Z * 0.01f, pos.Y * 0.01f,
                        meta.ColorR, meta.ColorG, meta.ColorB,
                        meta.SubUvX, meta.SubUvY,
                        meta.SpriteTexturePath,
                        meta.Kind, baseScale, spread, pCount, meta.IsAdditive,
                        meta.EmissiveGain, meta.Opacity, meta.RateScale, meta.StretchAspect));
                    System.Threading.Interlocked.Increment(ref VfxDiagEnqueued);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[NIAGARA] Skipped actor '{Actor}': {Msg}", actor.Name, ex.Message);
        }
    }
}
