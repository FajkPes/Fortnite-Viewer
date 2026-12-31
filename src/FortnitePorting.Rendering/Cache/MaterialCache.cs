using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Data.Textures;
using System.Collections.Concurrent;
using FortnitePorting.Rendering.Materials;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Cache;

public sealed record PreparedBuildingTextureData(
    string Path,
    Texture2D? Diffuse,
    string? DiffuseName,
    Texture2D? Normal,
    Texture2D? Specular,
    FColor? TintColor,
    RenderMaterial? OverrideMaterial,
    string? OverrideMaterialPath,
    bool HasExplicitV2Tint = false);

public sealed record ExtractedBaseMaterialInfo(
    string? BestDiffusePath,
    string? FallbackDiffusePath,
    string? BestNormalPath,
    string? BestSpecPath,
    FLinearColor? FallbackColor);

public sealed record MaterialOverrideParamSet(
    string MaterialNameToAlter,
    IReadOnlyList<(string Name, UTexture2D Texture)> Textures,
    IReadOnlyList<(string Name, FLinearColor Value)> Vectors,
    IReadOnlyList<(string Name, float Value)> Scalars);

public static class MaterialCache
{
    private static readonly ConcurrentDictionary<string, RenderMaterial> Cache = new();
    private static readonly ConcurrentDictionary<string, ExtractedBaseMaterialInfo> BaseMaterialParamCache = new(StringComparer.OrdinalIgnoreCase);
    // Short-lived scoped cache for shared parent UMaterial / UMaterialInstanceConstant packages during batch texture loads
    // (eliminates loading M_Fort_Building_Master / M_Props_Master 2,500+ times; always cleared immediately after batch load!)
    private static readonly ConcurrentDictionary<string, UUnrealMaterial?> ScopedParentCache = new(StringComparer.OrdinalIgnoreCase);
    private static volatile bool _useScopedParentCache;
    public static bool IsParentBatchActive => _useScopedParentCache;

    public static int Count => Cache.Count;

    public static void BeginParentMaterialBatch()
    {
        ScopedParentCache.Clear();
        _useScopedParentCache = true;
    }

    public static void EndParentMaterialBatch()
    {
        _useScopedParentCache = false;
        ScopedParentCache.Clear();
    }

    public static bool TryLoadParentCached(global::CUE4Parse.UE4.Assets.ResolvedObject? parentRef, out UUnrealMaterial? parentMat)
    {
        parentMat = null;
        if (parentRef is null) return false;
        if (!_useScopedParentCache)
            return parentRef.TryLoad(out parentMat);

        var path = parentRef.GetPathName();
        if (string.IsNullOrEmpty(path))
            return parentRef.TryLoad(out parentMat);

        if (ScopedParentCache.TryGetValue(path, out var cached))
        {
            parentMat = cached;
            return cached is not null;
        }

        if (parentRef.TryLoad(out UUnrealMaterial? loaded))
        {
            if (ScopedParentCache.Count < 4096)
                ScopedParentCache.TryAdd(path, loaded);
            parentMat = loaded;
            return true;
        }

        if (ScopedParentCache.Count < 4096)
            ScopedParentCache.TryAdd(path, null);
        return false;
    }

    public static ExtractedBaseMaterialInfo GetOrExtractBaseMaterialInfo(
        UUnrealMaterial material,
        Func<UUnrealMaterial, ExtractedBaseMaterialInfo> extractor)
    {
        var path = material.GetPathName();
        if (string.IsNullOrEmpty(path))
            return extractor(material);
        return BaseMaterialParamCache.GetOrAdd(path, _ => extractor(material));
    }

    public static void Clear()
    {
        _useScopedParentCache = false;
        ScopedParentCache.Clear();
        BaseMaterialParamCache.Clear();
        Cache.Clear();
        BindlessTextureManager.ResetMaterials();
    }

    public static void RegisterSnapshotMaterial(string key, RenderMaterial material)
    {
        Cache[key] = material;
    }

    public static bool TryGetOrCreateByPath(string? materialPath, out RenderMaterial? material)
    {
        material = null;
        if (string.IsNullOrEmpty(materialPath))
            return false;
        return Cache.TryGetValue(materialPath, out material);
    }

    public static RenderMaterial GetOrCreate(UMaterialInterface? materialInterface)
    {
        if (materialInterface is null)
            return new RenderMaterial();

        var key = materialInterface.GetPathName();
        
        if (Cache.TryGetValue(key, out var cachedMaterial))
            return cachedMaterial;

        var material = materialInterface switch
        {
            UMaterialInstanceConstant materialInstance => new RenderMaterial(materialInstance),
            UMaterialInstance dynamicInstance => CreateFromDynamicInstance(dynamicInstance),
            UMaterial baseMaterial => new RenderMaterial(baseMaterial),
            _ => new RenderMaterial()
        };

        Cache.TryAdd(key, material);
        return material;
    }

    /// <summary>
    /// Universal support for UMaterialInstanceDynamic (MID_*), UMaterialInstanceTimeVarying, and plain UMaterialInstance.
    /// Previously these fell through to an empty white 1x1 DefaultDiffuse material!
    /// Walks Parent up to 6 hops reusing GetOrCreate (zero duplicate parsing), then applies any inline texture/color overrides.
    /// </summary>
    private static RenderMaterial CreateFromDynamicInstance(UMaterialInstance dynamicInstance)
    {
        var chain = new List<UMaterialInstance>(4) { dynamicInstance };
        UMaterialInterface? resolvedBase = null;
        var cur = dynamicInstance.Parent;
        for (var hop = 0; cur is not null && hop < 6; hop++)
        {
            if (!TryLoadParentCached(cur.ResolvedObject, out var loaded) || loaded is null)
                break;
            if (ReferenceEquals(loaded, dynamicInstance))
                break;
            if (loaded is UMaterialInstanceConstant or UMaterial)
            {
                resolvedBase = loaded as UMaterialInterface;
                break;
            }
            if (loaded is UMaterialInstance mid)
            {
                chain.Add(mid);
                cur = mid.Parent;
                continue;
            }
            break;
        }

        if (resolvedBase is null)
            return new RenderMaterial { SourceName = dynamicInstance.Name };

        var baseMat = GetOrCreate(resolvedBase);
        var hasTexOv = false;
        var hasVecOv = false;
        for (var i = 0; i < chain.Count; i++)
        {
            if (chain[i].TryGetValue(out FTextureParameterValue[] tv, "TextureParameterValues") && tv.Length > 0)
                hasTexOv = true;
            if (chain[i].TryGetValue(out FVectorParameterValue[] vv, "VectorParameterValues") && vv.Length > 0)
                hasVecOv = true;
        }
        if (!hasTexOv && !hasVecOv)
            return baseMat;

        var copy = baseMat.Clone();
        copy.SourceName = dynamicInstance.Name;
        var appliedDiff = false;
        var appliedOp = false;
        var appliedTint = false;
        // Apply base->leaf so closest dynamic override wins
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var inst = chain[i];
            if (inst.TryGetValue(out FTextureParameterValue[] texParams, "TextureParameterValues"))
            {
                foreach (var tp in texParams)
                {
                    var pName = tp.Name;
                    if (string.IsNullOrEmpty(pName) || tp.ParameterValue is not { IsNull: false } pv) continue;
                    var isOp = pName.Contains("Opacity", StringComparison.OrdinalIgnoreCase)
                               || pName.Contains("Alpha", StringComparison.OrdinalIgnoreCase)
                               || pName.Contains("Mask", StringComparison.OrdinalIgnoreCase);
                    var isNorm = pName.Contains("Normal", StringComparison.OrdinalIgnoreCase)
                                 || pName.EndsWith("_N", StringComparison.OrdinalIgnoreCase);
                    var isSpec = pName.Contains("Spec", StringComparison.OrdinalIgnoreCase)
                                 || pName.Contains("Rough", StringComparison.OrdinalIgnoreCase)
                                 || pName.Contains("Metal", StringComparison.OrdinalIgnoreCase)
                                 || pName.Contains("ORM", StringComparison.OrdinalIgnoreCase);
                    var isDiff = !isNorm && !isSpec && (
                        pName.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Color", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Texture", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Main", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Logo", StringComparison.OrdinalIgnoreCase));
                    if (!isDiff && !isOp && !isNorm) continue;
                    if (!pv.TryLoad<UTexture2D>(out var ut) || ut is null) continue;
                    var gpuTex = TextureCache.GetOrCreate(ut);
                    if (gpuTex is null) continue;
                    if (isDiff && !appliedDiff)
                    {
                        copy.Diffuse[0] = gpuTex;
                        copy.IsShadowProxy = false;
                        appliedDiff = true;
                    }
                    else if (isOp && !appliedOp)
                    {
                        copy.OpacityMask = gpuTex;
                        appliedOp = true;
                    }
                    else if (isNorm)
                    {
                        copy.Normals[0] = gpuTex;
                    }
                }
            }

            if (!appliedTint && inst.TryGetValue(out FVectorParameterValue[] vecParams, "VectorParameterValues"))
            {
                foreach (var vp in vecParams)
                {
                    if (vp.ParameterValue is not { } lc) continue;
                    var pName = vp.Name;
                    if (string.IsNullOrEmpty(pName)) continue;
                    if (pName.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                        || pName.Equals("Color", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("DecalColor", StringComparison.OrdinalIgnoreCase))
                    {
                        var r = MathF.Pow(Math.Clamp(lc.R, 0f, 1f), 1f / 2.2f);
                        var g = MathF.Pow(Math.Clamp(lc.G, 0f, 1f), 1f / 2.2f);
                        var b = MathF.Pow(Math.Clamp(lc.B, 0f, 1f), 1f / 2.2f);
                        if (r + g + b > 0.01f)
                        {
                            copy.BaseColorTint = new Vector3(r, g, b);
                            appliedTint = true;
                            break;
                        }
                    }
                }
            }
        }
        return copy;
    }

    /// <summary>
    /// Universal UE5 CustomPrimitiveData / Blueprint Color variant resolver:
    /// applies per-actor/component linear-to-sRGB tint ONLY to materials that accept CustomPrimitiveData
    /// (foliage leaves, tree impostors, and materials reading VectorPrimitiveDataIndexValues), never to bark/trunks!
    /// Cached by quantized RGB key so all autumn/boreal/slurp trees share ~30-80 lightweight clones at 0 GPU texture cost.
    /// </summary>
    public static RenderMaterial GetOrCreateWithCustomColor(
        string baseMatPath,
        RenderMaterial baseMaterial,
        Vector3 srgbTint,
        bool isInstanceColor = true,
        float cpdAlpha = 0f)
    {
        if (!baseMaterial.AcceptsCustomPrimitiveColor || baseMaterial.IsOpaqueBarkOrTrunk)
            return baseMaterial;
        if (baseMatPath.Contains("Ornament", StringComparison.OrdinalIgnoreCase)
            && !baseMaterial.IsImpostor
            && baseMaterial.Diffuse[0] is { IsLowSaturation: false })
            return baseMaterial;
        // Preserve explicitly named color variants (Cherry, Sakura, Wisteria, Slurp, Snow, Autumn, etc.),
        // while allowing Blueprint CDO Color/Color_2 on generic tree/impostor masters (e.g. Katsura, Pine1, Umbrella).
        var isNamedColorVariant = baseMatPath.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Purple", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Pink", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                                  || baseMatPath.Contains("Autumn", StringComparison.OrdinalIgnoreCase)
                                  || ContainsWholeWord(baseMatPath, "Red")
                                  || ContainsWholeWord(baseMatPath, "Gold");
        if (baseMaterial.HasExplicitMaterialLeafColor && isNamedColorVariant)
            return baseMaterial;

        var snow = Math.Clamp(cpdAlpha, 0f, 1f);
        var qr = (byte)Math.Clamp((int)MathF.Round(srgbTint.X * 160f), 0, 255);
        var qg = (byte)Math.Clamp((int)MathF.Round(srgbTint.Y * 160f), 0, 255);
        var qb = (byte)Math.Clamp((int)MathF.Round(srgbTint.Z * 160f), 0, 255);
        var qs = (byte)Math.Clamp((int)MathF.Round(snow * 16f), 0, 16);
        var key = $"{baseMatPath}#cpd={qr:X2}{qg:X2}{qb:X2}_{qs:X1}";

        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var clone = baseMaterial.Clone();
        var isPreColored3DFoliage = !clone.IsImpostor && clone.IsMasked && clone.Diffuse[0] is { IsLowSaturation: false };
        // Preserve calibrated dark-leaf lift (> 1.0) on dark pre-colored foliage (e.g. BlackPine, CoconutPalm)
        // so inherited Blueprint CDO tints never crush needles to near-black.
        var baseMax = MathF.Max(baseMaterial.BaseColorTint.X, MathF.Max(baseMaterial.BaseColorTint.Y, baseMaterial.BaseColorTint.Z));
        if (isPreColored3DFoliage && baseMax > 1.05f)
        {
            clone.SnowAmount = snow;
            Cache.TryAdd(key, clone);
            return clone;
        }
        var maxS = MathF.Max(srgbTint.X, MathF.Max(srgbTint.Y, srgbTint.Z));
        var lift = (isPreColored3DFoliage && maxS > 0.03f && maxS < 0.92f)
            ? Math.Clamp(0.96f / maxS, 1.0f, 2.0f)
            : (maxS > 0.03f && maxS < 0.52f)
                ? Math.Clamp(0.54f / maxS, 1.0f, 1.45f)
                : 1.0f;
        var lr = Math.Clamp(srgbTint.X * lift, 0.02f, 1.0f);
        var lg = Math.Clamp(srgbTint.Y * lift, 0.02f, 1.0f);
        var lb = Math.Clamp(srgbTint.Z * lift, 0.02f, 1.0f);
        var luma = 0.299f * lr + 0.587f * lg + 0.114f * lb;
        const float satBoost = 1.03f;
        clone.BaseColorTint = new Vector3(
            Math.Clamp(luma + (lr - luma) * satBoost, 0.02f, 1.0f),
            Math.Clamp(luma + (lg - luma) * satBoost, 0.02f, 1.0f),
            Math.Clamp(luma + (lb - luma) * satBoost, 0.02f, 1.0f));
        clone.SnowAmount = snow;
        Cache.TryAdd(key, clone);
        return clone;
    }

    private static bool ContainsWholeWord(string text, string word)
    {
        var idx = 0;
        while ((idx = text.IndexOf(word, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var leftOk = idx == 0 || !char.IsLetter(text[idx - 1]);
            var rightIdx = idx + word.Length;
            var rightOk = rightIdx >= text.Length || !char.IsLetter(text[rightIdx]);
            if (leftOk && rightOk)
                return true;
            idx += word.Length;
        }
        return false;
    }

    public static RenderMaterial GetOrCreateWithSnowOverride(RenderMaterial baseMaterial, float snowAmount = 1.0f)
    {
        if (baseMaterial.HasTopSnow && baseMaterial.SnowAmount >= snowAmount)
            return baseMaterial;
        var key = $"{baseMaterial.SourceName}#snow={snowAmount:0.00}";
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var clone = baseMaterial.Clone();
        clone.HasTopSnow = true;
        clone.SnowAmount = MathF.Max(clone.SnowAmount, snowAmount);
        Cache.TryAdd(key, clone);
        return clone;
    }
    
    public static RenderMaterial GetOrCreateWithParameterOverrides(
        RenderMaterial baseMaterial,
        IReadOnlyList<MaterialOverrideParamSet> overrides,
        FLinearColor? headSkinColor = null)
    {
        var matching = new List<MaterialOverrideParamSet>();
        for (var i = 0; i < overrides.Count; i++)
        {
            var ov = overrides[i];
            if (string.IsNullOrEmpty(ov.MaterialNameToAlter)
                || string.Equals(ov.MaterialNameToAlter, "global", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ov.MaterialNameToAlter, baseMaterial.SourceName, StringComparison.OrdinalIgnoreCase))
            {
                matching.Add(ov);
            }
        }

        var sn = baseMaterial.SourceName;
        var hasUntexturedDiffuse = ReferenceEquals(baseMaterial.Diffuse[0], RenderMaterial.DefaultDiffuse.Value)
                                   || baseMaterial.Diffuse[0] is null;
        var isBareSkinSlot = hasUntexturedDiffuse
                             && headSkinColor is { } sc
                             && (sc.R > 0.01f || sc.G > 0.01f || sc.B > 0.01f)
                             && (sn.Contains("Skin", StringComparison.OrdinalIgnoreCase)
                                 || sn.Contains("Body", StringComparison.OrdinalIgnoreCase))
                             && !sn.Contains("Eye", StringComparison.OrdinalIgnoreCase)
                             && !sn.Contains("Teeth", StringComparison.OrdinalIgnoreCase)
                             && !sn.Contains("Hair", StringComparison.OrdinalIgnoreCase)
                             && !sn.Contains("Glass", StringComparison.OrdinalIgnoreCase);

        var applyHeadSkinToMask = !baseMaterial.DisableSkinShader
                                  && baseMaterial.MaterialMask is not null
                                  && baseMaterial.SkinColor.W <= 0.001f
                                  && headSkinColor is { } hsc
                                  && (hsc.R > 0.01f || hsc.G > 0.01f || hsc.B > 0.01f);

        if (matching.Count == 0 && !isBareSkinSlot && !applyHeadSkinToMask)
            return baseMaterial;

        var hc = new HashCode();
        hc.Add(sn, StringComparer.OrdinalIgnoreCase);
        hc.Add(matching.Count);
        foreach (var ov in matching)
        {
            foreach (var (tn, tx) in ov.Textures) { hc.Add(tn); hc.Add(tx.GetPathName()); }
            foreach (var (vn, vv) in ov.Vectors) { hc.Add(vn); hc.Add(vv.R); hc.Add(vv.G); hc.Add(vv.B); hc.Add(vv.A); }
            foreach (var (scn, scv) in ov.Scalars) { hc.Add(scn); hc.Add(scv); }
        }
        if ((isBareSkinSlot || applyHeadSkinToMask) && headSkinColor is { } skinC)
        {
            hc.Add(skinC.R); hc.Add(skinC.G); hc.Add(skinC.B); hc.Add(skinC.A);
        }
        var key = $"{sn}#ov={hc.ToHashCode():X8}";
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var clone = baseMaterial.Clone();
        var explicitColorChanged = false;
        foreach (var ov in matching)
        {
            foreach (var (pName, tex) in ov.Textures)
            {
                var glTex = TextureCache.GetOrCreate(tex);
                if (glTex is null) continue;
                if (pName.Contains("Normal", StringComparison.OrdinalIgnoreCase) || pName.EndsWith("_N", StringComparison.OrdinalIgnoreCase))
                    clone.Normals[0] = glTex;
                else if (pName.Contains("Spec", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("ORM", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("MRO", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("MRA", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("SRM", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("SMR", StringComparison.OrdinalIgnoreCase))
                {
                    clone.SpecularMasks[0] = glTex;
                    if (pName.Equals("SRM", StringComparison.OrdinalIgnoreCase) || pName.Equals("SRM_Texture", StringComparison.OrdinalIgnoreCase))
                        clone.SwizzleRoughnessToGreen = true;
                }
                else if (pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase))
                {
                    clone.Emissive = glTex;
                    if (clone.EmissiveColor == Vector3.Zero) clone.EmissiveColor = Vector3.One;
                }
                else if ((pName.Equals("OpacityMask", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("Opacity Mask", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("OpacityTexture", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("AlphaMask", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("MessHairMask", StringComparison.OrdinalIgnoreCase))
                         && (clone.IsMasked || clone.IsTranslucent))
                {
                    clone.OpacityMask = glTex;
                }
                else if (pName.Equals("M", StringComparison.OrdinalIgnoreCase)
                         || pName.Equals("M Mask", StringComparison.OrdinalIgnoreCase))
                {
                    clone.MaterialMask = glTex;
                    clone.MaterialMaskTexName = tex.Name;
                }
                else if (pName.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("Base_Color", StringComparison.OrdinalIgnoreCase)
                         || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase)
                         || pName.Equals("Color", StringComparison.OrdinalIgnoreCase)
                         || !MaterialMappings.IsLikelyNonDiffuseTexture(tex))
                {
                    clone.Diffuse[0] = glTex;
                    clone.DiffuseTexName = tex.Name;
                }
            }

            foreach (var (pName, col) in ov.Vectors)
            {
                if (float.IsNaN(col.R) || float.IsNaN(col.G) || float.IsNaN(col.B)) continue;
                if (col.R < 0f || col.G < 0f || col.B < 0f) continue;

                if (pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase))
                {
                    var maxV = MathF.Max(col.R, MathF.Max(col.G, col.B));
                    var scale = maxV > 2.0f ? (1.8f / maxV) : 1.0f;
                    clone.EmissiveColor = new Vector3(
                        Math.Clamp(col.R * scale, 0f, 2.5f),
                        Math.Clamp(col.G * scale, 0f, 2.5f),
                        Math.Clamp(col.B * scale, 0f, 2.5f));
                }
                else if (pName.Equals("Skin Boost Color And Exponent", StringComparison.OrdinalIgnoreCase)
                         || pName.Equals("SkinTint", StringComparison.OrdinalIgnoreCase)
                         || pName.Equals("SkinColor", StringComparison.OrdinalIgnoreCase))
                {
                    clone.SkinColor = new Vector4(
                        Math.Clamp(col.R, 0.01f, 2.0f),
                        Math.Clamp(col.G, 0.01f, 2.0f),
                        Math.Clamp(col.B, 0.01f, 2.0f),
                        col.A > 0.05f ? Math.Clamp(col.A, 0.25f, 12.0f) : 1.0f);
                }
                else if ((pName.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("Base Color", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("Base_Color", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("Diffuse", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("DiffuseColor", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("BaseColorTint", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("Tint", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase)
                          || pName.Equals("Primary Color", StringComparison.OrdinalIgnoreCase)
                          || (hasUntexturedDiffuse && (pName.Contains("Paint_Hair_Color", StringComparison.OrdinalIgnoreCase)
                                                      || pName.Equals("HairColor", StringComparison.OrdinalIgnoreCase)))))
                {
                    clone.BaseColorTint = new Vector3(
                        MathF.Pow(Math.Clamp(col.R, 0.002f, 1.5f), 1f / 2.2f),
                        MathF.Pow(Math.Clamp(col.G, 0.002f, 1.5f), 1f / 2.2f),
                        MathF.Pow(Math.Clamp(col.B, 0.002f, 1.5f), 1f / 2.2f));
                    explicitColorChanged = true;
                }
            }

            foreach (var (pName, val) in ov.Scalars)
            {
                if (float.IsNaN(val)) continue;
                if (pName.Equals("RoughnessMin", StringComparison.OrdinalIgnoreCase)
                    || pName.Equals("Roughness Min", StringComparison.OrdinalIgnoreCase)
                    || pName.Equals("Roughness_Min", StringComparison.OrdinalIgnoreCase))
                {
                    clone.RoughnessMin = Math.Clamp(val, 0f, 1f);
                    clone.RoughnessMax = Math.Max(clone.RoughnessMax, clone.RoughnessMin);
                }
                else if (pName.Equals("RoughnessMax", StringComparison.OrdinalIgnoreCase)
                         || pName.Equals("Roughness Max", StringComparison.OrdinalIgnoreCase)
                         || pName.Equals("Roughness_Max", StringComparison.OrdinalIgnoreCase))
                {
                    clone.RoughnessMax = Math.Max(Math.Clamp(val, 0f, 1f), clone.RoughnessMin);
                }
                else if (pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase))
                {
                    if (val <= 0.01f)
                    {
                        clone.Emissive = null;
                        clone.EmissiveColor = Vector3.Zero;
                    }
                    else
                    {
                        var s = Math.Clamp(val, 0f, 2.5f);
                        clone.EmissiveColor = (clone.EmissiveColor == Vector3.Zero ? Vector3.One : clone.EmissiveColor) * s;
                    }
                }
            }
        }

        if (isBareSkinSlot && !explicitColorChanged && headSkinColor is { } skinCol)
        {
            clone.BaseColorTint = new Vector3(
                MathF.Pow(Math.Clamp(skinCol.R, 0.002f, 1.5f), 1f / 2.2f),
                MathF.Pow(Math.Clamp(skinCol.G, 0.002f, 1.5f), 1f / 2.2f),
                MathF.Pow(Math.Clamp(skinCol.B, 0.002f, 1.5f), 1f / 2.2f));
        }
        // Universal Sidekick re-bake: when Assets->Sidekicks or Lobbies supply Base/Accent/Eyes colors,
        // re-bake from the neutral greyscale base texture instead of multiplying Fawn over baked default orange!
        if (clone.TryRebakeCompanionWithOverrides(matching))
        {
            clone.BaseColorTint = Vector3.One;
        }
        if (applyHeadSkinToMask && clone.SkinColor.W <= 0.001f && headSkinColor is { } maskSkinCol)
        {
            clone.SkinColor = new Vector4(
                Math.Clamp(maskSkinCol.R, 0.01f, 2.0f),
                Math.Clamp(maskSkinCol.G, 0.01f, 2.0f),
                Math.Clamp(maskSkinCol.B, 0.01f, 2.0f),
                maskSkinCol.A > 0.05f ? Math.Clamp(maskSkinCol.A, 0.25f, 12.0f) : 1.0f);
        }

        Cache.TryAdd(key, clone);
        return clone;
    }

    public static RenderMaterial GetOrCreateWithTextureData(
        UMaterialInterface? materialInterface,
        List<KeyValuePair<UBuildingTextureData, int>> textureData,
        bool allowOverrideMaterial = true)
    {
        if (materialInterface is null)
            return new RenderMaterial();
        
        if (textureData.Count == 0)
            return GetOrCreate(materialInterface);

        var key = GenerateTextureDataKey(materialInterface, textureData, allowOverrideMaterial);
        
        if (Cache.TryGetValue(key, out var cachedMaterial))
            return cachedMaterial;

        var baseMaterial = materialInterface;
        var isPlaceholderBase = baseMaterial.Name.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase);
        if (allowOverrideMaterial || isPlaceholderBase)
        {
            var overrideData = textureData
                .Where(td => td.Value == 0 && !td.Key.OverrideMaterial.IsNull)
                .OrderBy(td => td.Value)
                .FirstOrDefault();
            if (overrideData.Key is null && isPlaceholderBase)
            {
                overrideData = textureData
                    .Where(td => td.Value > 0 && !td.Key.OverrideMaterial.IsNull)
                    .OrderBy(td => td.Value)
                    .FirstOrDefault();
            }
            if (overrideData.Key?.OverrideMaterial.TryLoad(out UMaterialInterface overrideMaterial) ?? false)
            {
                baseMaterial = overrideMaterial;
            }
        }

        var material = baseMaterial switch
        {
            UMaterialInstanceConstant materialInstance => new RenderMaterial(materialInstance),
            UMaterial mat => new RenderMaterial(mat),
            _ => new RenderMaterial()
        };

        ApplyTextureDataToMaterial(ref material, textureData);

        Cache.TryAdd(key, material);
        return material;
    }

    /// <summary>
    /// Fast zero-UObject overload: creates/caches a TextureData-layered RenderMaterial from already-uploaded
    /// GPU textures and a cached base RenderMaterial without retaining any UBuildingTextureData or UMaterialInterface packages in RAM!
    /// </summary>
    public static RenderMaterial GetOrCreateWithPreparedTextureData(
        string baseMatPath,
        RenderMaterial baseMaterial,
        List<(PreparedBuildingTextureData Data, int LayerIndex)> textureData,
        bool allowOverrideMaterial = true)
    {
        if (textureData.Count == 0)
            return baseMaterial;

        var effectiveBasePath = baseMatPath;
        var effectiveBase = baseMaterial;
        var isPlaceholderBase = effectiveBase.IsShadowProxy
                                || effectiveBase.SourceName.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase);
        if (allowOverrideMaterial || isPlaceholderBase)
        {
            PreparedBuildingTextureData? pickedOv = null;
            string? pickedOvPath = null;
            var pickedLayer = int.MaxValue;
            for (var i = 0; i < textureData.Count; i++)
            {
                var (td, layerIdx) = textureData[i];
                if (td.OverrideMaterial is null) continue;
                if (layerIdx == 0)
                {
                    pickedOv = td;
                    pickedOvPath = td.OverrideMaterialPath;
                    pickedLayer = 0;
                    break;
                }
                if (isPlaceholderBase && layerIdx > 0 && layerIdx < pickedLayer)
                {
                    pickedOv = td;
                    pickedOvPath = td.OverrideMaterialPath;
                    pickedLayer = layerIdx;
                }
            }
            if (pickedOv?.OverrideMaterial is not null)
            {
                effectiveBase = pickedOv.OverrideMaterial;
                effectiveBasePath = pickedOvPath ?? effectiveBasePath;
            }
        }

        var key = textureData.Count == 1
            ? $"{effectiveBasePath}_{(allowOverrideMaterial ? "S0" : "SX")}_{textureData[0].Data.Path}:{textureData[0].LayerIndex}"
            : $"{effectiveBasePath}_{(allowOverrideMaterial ? "S0" : "SX")}_{string.Join("|", textureData.Select(x => $"{x.Data.Path}:{x.LayerIndex}"))}";

        if (Cache.TryGetValue(key, out var cachedMaterial))
            return cachedMaterial;

        var material = effectiveBase.Clone();
        var defaultDiff = RenderMaterial.DefaultDiffuse.Value;
        var maxAssignedLayer = 0;
        var assignedDiffuse0 = false;
        string? firstPromotedDiffName = null;
        var firstPromotedLayer = -1;
        for (var i = 0; i < textureData.Count; i++)
        {
            var (td, layerIndex) = textureData[i];
            if (layerIndex < 0 || layerIndex >= material.Diffuse.Length)
                continue;

            var assignedAny = false;
            if (td.Diffuse is not null)
            {
                material.Diffuse[layerIndex] = td.Diffuse;
                if (layerIndex == 0)
                {
                    material.BaseColorTint = Vector3.One;
                    if (!string.IsNullOrEmpty(td.DiffuseName))
                        material.DiffuseTexName = td.DiffuseName;
                    assignedDiffuse0 = true;
                }
                else if (firstPromotedLayer < 0)
                {
                    firstPromotedLayer = layerIndex;
                    firstPromotedDiffName = td.DiffuseName;
                }
                assignedAny = true;
            }

            if (layerIndex == 0 && td.TintColor is { } tdTint
                && (tdTint.R < 252 || tdTint.G < 252 || tdTint.B < 252)
                && (tdTint.R > 4 || tdTint.G > 4 || tdTint.B > 4))
            {
                // P_FN_Base_2022 only multiplies legacy UBuildingTextureData.TintColor when "SFX Layers (Tint)" is ON;
                // ignoring unused artist placeholder tints (e.g. #FFB0F3 hot-pink on TD_ChainLink_Fence_A/B) keeps steel fences authentic!
                var blocksUnusedLegacyTint = !td.HasExplicitV2Tint
                                             && !material.HasSfxTint
                                             && !(td.OverrideMaterial?.HasSfxTint ?? false)
                                             && material.BaseMaterialName.Contains("P_FN_Base_2022", StringComparison.OrdinalIgnoreCase);
                if (!blocksUnusedLegacyTint && ShouldApplyBuildingTint(td.DiffuseName, td.Diffuse, td.HasExplicitV2Tint || material.HasSfxTint || (td.OverrideMaterial?.HasSfxTint ?? false)))
                {
                    var tr = Math.Clamp(tdTint.R * (1f / 255f), 0.05f, 1.25f);
                    var tg = Math.Clamp(tdTint.G * (1f / 255f), 0.05f, 1.25f);
                    var tb = Math.Clamp(tdTint.B * (1f / 255f), 0.05f, 1.25f);
                    material.BaseColorTint = new Vector3(tr, tg, tb);
                    if (td.HasExplicitV2Tint && textureData.Count > 1)
                    {
                        var matchingLayerTints = 0;
                        var distinctLayerTints = 0;
                        foreach (var (otherTd, otherLayer) in textureData)
                        {
                            if (otherLayer <= 0 || otherTd.TintColor is not { } ot) continue;
                            if (Math.Abs(ot.R - tdTint.R) <= 6 && Math.Abs(ot.G - tdTint.G) <= 6 && Math.Abs(ot.B - tdTint.B) <= 6)
                                matchingLayerTints++;
                            else if ((ot.R < 252 || ot.G < 252 || ot.B < 252) && (ot.R > 4 || ot.G > 4 || ot.B > 4))
                                distinctLayerTints++;
                        }
                        if (matchingLayerTints > 0 && distinctLayerTints == 0)
                            material.TintAllLayers = true;
                    }
                    assignedAny = true;
                }
            }

            if (td.Normal is not null)
            {
                material.Normals[layerIndex] = td.Normal;
                assignedAny = true;
            }

            if (td.Specular is not null)
            {
                material.SpecularMasks[layerIndex] = td.Specular;
                assignedAny = true;
            }

            if (!assignedAny && td.OverrideMaterial is { } ovMat)
            {
                if (ovMat.Diffuse[0] is not null)
                {
                    material.Diffuse[layerIndex] = ovMat.Diffuse[0];
                    if (layerIndex == 0)
                    {
                        if (!string.IsNullOrEmpty(ovMat.DiffuseTexName))
                            material.DiffuseTexName = ovMat.DiffuseTexName;
                        assignedDiffuse0 = true;
                    }
                    else if (firstPromotedLayer < 0)
                    {
                        firstPromotedLayer = layerIndex;
                        firstPromotedDiffName = ovMat.DiffuseTexName;
                    }
                }
                if (ovMat.Normals[0] is not null)
                    material.Normals[layerIndex] = ovMat.Normals[0];
                if (ovMat.SpecularMasks[0] is not null)
                    material.SpecularMasks[layerIndex] = ovMat.SpecularMasks[0];
                if (layerIndex == 0)
                    material.BaseColorTint = ovMat.BaseColorTint;
                assignedAny = true;
            }

            if (assignedAny && layerIndex > maxAssignedLayer)
                maxAssignedLayer = layerIndex;
        }

        // If TD[0] only provided baked normal/mask (e.g. TD_Vega_Rock_Large_A_A) while TD[1] provided real tileable diffuse, promote TD[1] to layer 0!
        if (!assignedDiffuse0 && firstPromotedLayer > 0 && material.Diffuse[firstPromotedLayer] is { } promotedDiff && !ReferenceEquals(promotedDiff, defaultDiff))
        {
            material.Diffuse[0] = promotedDiff;
            if (!string.IsNullOrEmpty(firstPromotedDiffName))
                material.DiffuseTexName = firstPromotedDiffName;
            if (material.IsPropRock || material.Normals[0] is null)
                material.Normals[0] = material.Normals[firstPromotedLayer];
            if (material.IsPropRock || material.SpecularMasks[0] is null)
                material.SpecularMasks[0] = material.SpecularMasks[firstPromotedLayer];
            material.Diffuse[firstPromotedLayer] = null;
            if (material.Diffuse.Skip(1).All(d => d is null || ReferenceEquals(d, defaultDiff)))
            {
                material.UseLayers = false;
                material.MaxLayer = 1;
                maxAssignedLayer = 0;
            }
        }

        if (material.Diffuse[0] is not null && !ReferenceEquals(material.Diffuse[0], defaultDiff))
        {
            for (var i = 1; i < material.Diffuse.Length; i++)
            {
                if (material.Diffuse[i] is null || ReferenceEquals(material.Diffuse[i], defaultDiff))
                    material.Diffuse[i] = material.Diffuse[0];
            }
        }

        if (maxAssignedLayer > 0)
        {
            material.UseLayers = true;
            material.MaxLayer = Math.Max(material.MaxLayer, maxAssignedLayer + 1);
        }

        // Never leave a WorldGridMaterial clone hidden as IsShadowProxy once TextureData supplied real diffuse textures!
        if (material.IsShadowProxy
            && material.SourceName.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase)
            && material.Diffuse[0] is not null
            && !ReferenceEquals(material.Diffuse[0], defaultDiff))
        {
            material.IsShadowProxy = false;
        }

        Cache.TryAdd(key, material);
        return material;
    }

    /// <summary>
    /// Single source of truth for reading UE5 UBuildingTextureData tint colors:
    /// supports both legacy TintColor and Chapter 6/7 BREnv_Sets / M_4Layer TintColorA/TintColorB
    /// (respecting negative TintMaskContrast which flips M_4Layer's mask from TintColorA to TintColorB!).
    /// </summary>
    public static (FColor? Color, bool HasExplicitV2Tint) ExtractBuildingTextureDataTint(UBuildingTextureData td)
    {
        static bool IsUsableColor(FColor c) =>
            (c.R < 252 || c.G < 252 || c.B < 252) && (c.R > 4 || c.G > 4 || c.B > 4);

        static FColor? TryReadColorProp(UBuildingTextureData obj, string name)
        {
            // In CUE4Parse, StructProperty<FColor> wraps the value in FScriptStruct, so
            // `prop.Tag?.GenericValue is FColor` silently returns false! Always use TryGetValue.
            if (obj.TryGetValue(out FColor fc, name) && IsUsableColor(fc))
                return fc;

            if (obj.TryGetValue(out FLinearColor flc, name)
                && (flc.R > 0.01f || flc.G > 0.01f || flc.B > 0.01f)
                && (flc.R < 0.98f || flc.G < 0.98f || flc.B < 0.98f)
                && flc.R <= 2.0f && flc.G <= 2.0f && flc.B <= 2.0f)
            {
                var r = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(flc.R, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
                var g = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(flc.G, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
                var b = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(flc.B, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
                var conv = new FColor(r, g, b, 255);
                if (IsUsableColor(conv))
                    return conv;
            }
            return null;
        }

        if (td.TintColor is { } legacy && IsUsableColor(legacy))
            return (legacy, false);

        var hasContrast = td.TryGetValue(out float tintMaskContrast, "TintMaskContrast");
        var tintA = TryReadColorProp(td, "TintColorA");
        var tintB = TryReadColorProp(td, "TintColorB");

        // In UE5 M_4Layer: tintMask = saturate((mask - 0.5) * TintMaskContrast + 0.5); tint = lerp(A, B, tintMask).
        // Negative TintMaskContrast (e.g. -16 on TD_BaseKit_Farm_BarnWall_B_A) inverts the mask to show TintColorB
        // (barn red #BF574C) instead of unused placeholder TintColorA (#7A34FF purple)!
        if (hasContrast && tintMaskContrast < 0f && tintB is { } invertedTint)
            return (invertedTint, true);

        if (tintA is { } primaryTint)
            return (primaryTint, true);

        if (tintB is { } fallbackTint)
            return (fallbackTint, true);

        return (null, false);
    }

    private static bool ShouldApplyBuildingTint(string? appliedDiffuseName, Texture2D? appliedDiffuseTex, bool hasSfxTint)
    {
        if (hasSfxTint || appliedDiffuseTex is null || string.IsNullOrEmpty(appliedDiffuseName))
            return true;
        if (appliedDiffuseTex.IsLowSaturation)
            return true;
        return appliedDiffuseName.Contains("Swatch", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Midgrey", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Grayscale", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Greyscale", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("FlatWhite", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("SolidWhite", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Umbrella", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Awning", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Cloth", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Fabric", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Chair", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Couch", StringComparison.OrdinalIgnoreCase)
               || appliedDiffuseName.Contains("Sofa", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyTextureDataToMaterial(ref RenderMaterial material, List<KeyValuePair<UBuildingTextureData, int>> textureData)
    {
        var defaultDiff = RenderMaterial.DefaultDiffuse.Value;
        var assignedDiffuse0 = material.Diffuse[0] is not null && !ReferenceEquals(material.Diffuse[0], defaultDiff);
        var firstPromotedLayer = -1;
        string? firstPromotedDiffName = null;
        string? firstPromotedSpecName = null;
        var firstPromotedSpecLayout = 0;
        var firstPromotedSwizzleSrm = false;
        var maxAssignedLayer = 0;
        foreach (var (buildingTextureData, layerIndex) in textureData)
        {
            if (layerIndex < 0 || layerIndex >= material.Diffuse.Length)
                continue;

            var assignedAny = false;
            string? appliedDiffuseName = null;
            Texture2D? appliedDiffuseTex = null;
            if (buildingTextureData.Diffuse.TryLoad(out UTexture2D diffuseTexture)
                && !MaterialMappings.IsLikelyNonDiffuseTexture(diffuseTexture))
            {
                var tex = TextureCache.GetOrCreate(diffuseTexture);
                if (tex is not null)
                {
                    material.Diffuse[layerIndex] = tex;
                    appliedDiffuseName = diffuseTexture.Name;
                    appliedDiffuseTex = tex;
                    // Clear any placeholder red/grey BaseColorTint once real building Diffuse is applied
                    if (layerIndex == 0)
                    {
                        material.BaseColorTint = Vector3.One;
                        material.DiffuseTexName = appliedDiffuseName;
                        assignedDiffuse0 = true;
                    }
                    else if (!assignedDiffuse0 && firstPromotedLayer < 0)
                    {
                        firstPromotedLayer = layerIndex;
                        firstPromotedDiffName = appliedDiffuseName;
                    }
                    assignedAny = true;
                }
            }

            // Apply UE5 UBuildingTextureData TintColor / v2 TintColorA on tint-only entries, neutral/low-sat textures,
            // explicitly authored BREnv_Sets v2 TintColorA entries, or UE5 SFX Layers (Tint) materials!
            var (tdTintOpt, tdHasV2Tint) = ExtractBuildingTextureDataTint(buildingTextureData);
            if (layerIndex == 0 && tdTintOpt is { } tdTint
                && (tdTint.R < 252 || tdTint.G < 252 || tdTint.B < 252)
                && (tdTint.R > 4 || tdTint.G > 4 || tdTint.B > 4))
            {
                var blocksUnusedLegacyTint = !tdHasV2Tint
                                             && !material.HasSfxTint
                                             && material.BaseMaterialName.Contains("P_FN_Base_2022", StringComparison.OrdinalIgnoreCase);
                if (!blocksUnusedLegacyTint && ShouldApplyBuildingTint(appliedDiffuseName, appliedDiffuseTex, tdHasV2Tint || material.HasSfxTint))
                {
                    var tr = Math.Clamp(tdTint.R * (1f / 255f), 0.05f, 1.25f);
                    var tg = Math.Clamp(tdTint.G * (1f / 255f), 0.05f, 1.25f);
                    var tb = Math.Clamp(tdTint.B * (1f / 255f), 0.05f, 1.25f);
                    material.BaseColorTint = new Vector3(tr, tg, tb);
                    if (tdHasV2Tint && textureData.Count > 1)
                    {
                        var matchingLayerTints = 0;
                        var distinctLayerTints = 0;
                        foreach (var (otherTd, otherLayer) in textureData)
                        {
                            if (otherLayer <= 0) continue;
                            var (otherTintOpt, _) = ExtractBuildingTextureDataTint(otherTd);
                            if (otherTintOpt is not { } ot) continue;
                            if (Math.Abs(ot.R - tdTint.R) <= 6 && Math.Abs(ot.G - tdTint.G) <= 6 && Math.Abs(ot.B - tdTint.B) <= 6)
                                matchingLayerTints++;
                            else if ((ot.R < 252 || ot.G < 252 || ot.B < 252) && (ot.R > 4 || ot.G > 4 || ot.B > 4))
                                distinctLayerTints++;
                        }
                        if (matchingLayerTints > 0 && distinctLayerTints == 0)
                            material.TintAllLayers = true;
                    }
                    assignedAny = true;
                }
            }
            
            if (buildingTextureData.Normal.TryLoad(out UTexture2D normalTexture))
            {
                material.Normals[layerIndex] = TextureCache.GetOrCreate(normalTexture);
                assignedAny = true;
            }
            
            if (buildingTextureData.Specular.TryLoad(out UTexture2D specularTexture))
            {
                material.SpecularMasks[layerIndex] = TextureCache.GetOrCreate(specularTexture);
                var sName = specularTexture.Name ?? string.Empty;
                var sLayout = sName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase) || sName.Contains("_ORM_", StringComparison.OrdinalIgnoreCase)
                              || sName.EndsWith("_ARM", StringComparison.OrdinalIgnoreCase) || sName.Contains("_ARM_", StringComparison.OrdinalIgnoreCase) ? 1
                            : sName.EndsWith("_MRO", StringComparison.OrdinalIgnoreCase) || sName.Contains("_MRO_", StringComparison.OrdinalIgnoreCase)
                              || sName.EndsWith("_MRA", StringComparison.OrdinalIgnoreCase) || sName.Contains("_MRA_", StringComparison.OrdinalIgnoreCase) ? 2
                            : sName.EndsWith("_RMA", StringComparison.OrdinalIgnoreCase) || sName.Contains("_RMA_", StringComparison.OrdinalIgnoreCase) ? 6
                            : 0;
                var sSwizzle = sName.EndsWith("_SRM", StringComparison.OrdinalIgnoreCase) || sName.Contains("_SRM_", StringComparison.OrdinalIgnoreCase);
                if (layerIndex == 0)
                {
                    material.HasRealSpecularMap = true;
                    material.SpecularTexName = sName;
                    material.SpecularMaskLayout = sLayout;
                    if (sSwizzle) material.SwizzleRoughnessToGreen = true;
                }
                else if (!assignedDiffuse0 && (firstPromotedLayer == layerIndex || firstPromotedLayer < 0) && string.IsNullOrEmpty(firstPromotedSpecName))
                {
                    firstPromotedSpecName = sName;
                    firstPromotedSpecLayout = sLayout;
                    firstPromotedSwizzleSrm = sSwizzle;
                }
                assignedAny = true;
            }

            // If this TextureData layer has an OverrideMaterial instead of direct Diffuse/Normal/Specular
            if (!assignedAny && !buildingTextureData.OverrideMaterial.IsNull
                && buildingTextureData.OverrideMaterial.TryLoad(out UMaterialInterface layerOverrideMat))
            {
                var ovMat = GetOrCreate(layerOverrideMat);
                if (ovMat.Diffuse[0] is not null)
                {
                    material.Diffuse[layerIndex] = ovMat.Diffuse[0];
                    if (layerIndex == 0)
                    {
                        material.DiffuseTexName = ovMat.DiffuseTexName;
                        assignedDiffuse0 = true;
                    }
                    else if (!assignedDiffuse0 && firstPromotedLayer < 0)
                    {
                        firstPromotedLayer = layerIndex;
                        firstPromotedDiffName = ovMat.DiffuseTexName;
                    }
                }
                if (ovMat.Normals[0] is not null)
                    material.Normals[layerIndex] = ovMat.Normals[0];
                if (ovMat.SpecularMasks[0] is not null)
                {
                    material.SpecularMasks[layerIndex] = ovMat.SpecularMasks[0];
                    if (layerIndex == 0 && ovMat.HasRealSpecularMap)
                    {
                        material.HasRealSpecularMap = true;
                        material.SpecularTexName = ovMat.SpecularTexName;
                        material.SpecularMaskLayout = ovMat.SpecularMaskLayout;
                        material.SwizzleRoughnessToGreen = ovMat.SwizzleRoughnessToGreen;
                    }
                    else if (!assignedDiffuse0 && ovMat.HasRealSpecularMap && (firstPromotedLayer == layerIndex || firstPromotedLayer < 0))
                    {
                        firstPromotedSpecName = ovMat.SpecularTexName;
                        firstPromotedSpecLayout = ovMat.SpecularMaskLayout;
                        firstPromotedSwizzleSrm = ovMat.SwizzleRoughnessToGreen;
                    }
                }
                if (layerIndex == 0)
                    material.BaseColorTint = ovMat.BaseColorTint;
                assignedAny = true;
            }

            if (assignedAny && layerIndex > maxAssignedLayer)
                maxAssignedLayer = layerIndex;
        }

        // Promote first populated secondary layer to slot 0 when TD[0] had no real diffuse (parity with prepared path)
        if (!assignedDiffuse0 && firstPromotedLayer > 0 && material.Diffuse[firstPromotedLayer] is { } promotedDiff && !ReferenceEquals(promotedDiff, defaultDiff))
        {
            material.Diffuse[0] = promotedDiff;
            material.BaseColorTint = Vector3.One;
            if (!string.IsNullOrEmpty(firstPromotedDiffName))
                material.DiffuseTexName = firstPromotedDiffName;
            if (material.IsPropRock || material.Normals[0] is null)
                material.Normals[0] = material.Normals[firstPromotedLayer];
            if (material.IsPropRock || material.SpecularMasks[0] is null)
            {
                material.SpecularMasks[0] = material.SpecularMasks[firstPromotedLayer];
                if (!string.IsNullOrEmpty(firstPromotedSpecName))
                {
                    material.HasRealSpecularMap = true;
                    material.SpecularTexName = firstPromotedSpecName;
                    material.SpecularMaskLayout = firstPromotedSpecLayout;
                    if (firstPromotedSwizzleSrm) material.SwizzleRoughnessToGreen = true;
                }
            }
            material.Diffuse[firstPromotedLayer] = null;
            if (material.Diffuse.Skip(1).All(d => d is null || ReferenceEquals(d, defaultDiff)))
            {
                material.UseLayers = false;
                material.MaxLayer = 1;
                maxAssignedLayer = 0;
            }
        }

        // Propagate real Diffuse[0] into any unassigned DefaultDiffuse secondary layers so UV1 never falls back to blank grey
        if (material.Diffuse[0] is not null && !ReferenceEquals(material.Diffuse[0], defaultDiff))
        {
            for (var i = 1; i < material.Diffuse.Length; i++)
            {
                if (material.Diffuse[i] is null || ReferenceEquals(material.Diffuse[i], defaultDiff))
                    material.Diffuse[i] = material.Diffuse[0];
            }
        }

        if (maxAssignedLayer > 0)
        {
            material.UseLayers = true;
            material.MaxLayer = Math.Max(material.MaxLayer, maxAssignedLayer + 1);
        }

        // Never leave a WorldGridMaterial clone hidden as IsShadowProxy once TextureData supplied real diffuse textures!
        if (material.IsShadowProxy
            && material.SourceName.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase)
            && material.Diffuse[0] is not null
            && !ReferenceEquals(material.Diffuse[0], defaultDiff))
        {
            material.IsShadowProxy = false;
        }
    }

    private static string GenerateTextureDataKey(UMaterialInterface materialInterface, List<KeyValuePair<UBuildingTextureData, int>> textureData, bool allowOverrideMaterial)
    {
        var basePath = materialInterface?.GetPathName() ?? "Invalid";
        var isPlaceholderBase = materialInterface?.Name.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase) ?? false;
        
        if (allowOverrideMaterial || isPlaceholderBase)
        {
            var overrideData = textureData.FirstOrDefault(td => td.Value == 0 && !td.Key.OverrideMaterial.IsNull);
            if (overrideData.Key is null && isPlaceholderBase)
            {
                overrideData = textureData
                    .Where(td => td.Value > 0 && !td.Key.OverrideMaterial.IsNull)
                    .OrderBy(td => td.Value)
                    .FirstOrDefault();
            }
            if (overrideData.Key?.OverrideMaterial.TryLoad(out var overrideMaterial) ?? false)
            {
                basePath = overrideMaterial.GetPathName();
            }
        }
        
        var textureDataKey = string.Join("|", textureData.Select(kvp => 
            $"{kvp.Key.GetPathName()}:{kvp.Value}"));
        
        return $"{basePath}_{(allowOverrideMaterial ? "S0" : "SX")}_{textureDataKey}";
    }
}