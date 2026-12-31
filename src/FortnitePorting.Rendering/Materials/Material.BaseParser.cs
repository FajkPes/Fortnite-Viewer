using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Material.Editor;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Extensions;
using Serilog;

namespace FortnitePorting.Rendering.Materials;

public partial class Material
{
    public static Cache.ExtractedBaseMaterialInfo ExtractBaseMaterialInfo(
        UUnrealMaterial material,
        bool predecodeTextures = false,
        int waveId = 0)
    {
        var parameters = new CMaterialParams2();
        material.GetParams(parameters, EMaterialDepth.AllLayersNoRef);

        UTexture2D? bestDiffuse = null;
        UTexture2D? fallbackDiffuse = null;
        UTexture2D? bestNormal = null;
        UTexture2D? bestSpec = null;

        foreach (var (name, value) in parameters.Textures)
        {
            if (value is null) continue;
            var tex = value as UTexture2D ?? (value.TryLoad<UTexture2D>(out var loadedTex) ? loadedTex : null);
            if (tex is null) continue;
            var pName = name ?? string.Empty;
            var tName = tex.Name ?? string.Empty;

            if (bestNormal is null && (pName.Contains("Normal", StringComparison.OrdinalIgnoreCase) || tName.EndsWith("_N", StringComparison.OrdinalIgnoreCase)))
            {
                if (!tName.Contains("FlatNormal", StringComparison.OrdinalIgnoreCase) && !tName.Equals("T_Normal", StringComparison.OrdinalIgnoreCase))
                    bestNormal = tex;
                continue;
            }
            if (bestSpec is null && (pName.Contains("Spec", StringComparison.OrdinalIgnoreCase) || tName.EndsWith("_S", StringComparison.OrdinalIgnoreCase)))
            {
                if (!tName.Equals("T_Specular", StringComparison.OrdinalIgnoreCase))
                    bestSpec = tex;
                continue;
            }
            if (IsPlaceholderBaseTextureName(tName)
                || tName.Equals("T_BaseColor", StringComparison.OrdinalIgnoreCase)
                || tName.Equals("T_FlatGrey", StringComparison.OrdinalIgnoreCase)
                || tName.Equals("T_MF_Crystal", StringComparison.OrdinalIgnoreCase)
                || tName.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                || pName.Equals("Cover Diffuse", StringComparison.OrdinalIgnoreCase)
                || pName.Equals("Cover Normal", StringComparison.OrdinalIgnoreCase)
                || pName.Equals("Cover Specular", StringComparison.OrdinalIgnoreCase)
                || pName.Equals("Overlay Texture", StringComparison.OrdinalIgnoreCase)
                || pName.StartsWith("DFX_", StringComparison.OrdinalIgnoreCase)
                || tex.IsNormalMap)
                continue;

            var isExplicitDiffuseParam = pName.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                || pName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                || pName.Contains("Base_Color", StringComparison.OrdinalIgnoreCase)
                || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase)
                || pName.Contains("Base Tiling Texture", StringComparison.OrdinalIgnoreCase)
                || pName.Contains("CliffTexture", StringComparison.OrdinalIgnoreCase);
            var isExplicitDiffuseName = tName.EndsWith("_D", StringComparison.OrdinalIgnoreCase)
                || tName.EndsWith("_BC", StringComparison.OrdinalIgnoreCase);

            var isRampLookupTex = tName.StartsWith("T_Ramp", StringComparison.OrdinalIgnoreCase)
                                  || (tex.PlatformData?.SizeX == 32 && tex.PlatformData?.SizeY == 256);
            if (isRampLookupTex || MaterialMappings.IsLikelyNonDiffuseTextureName(tName))
                continue;
            if (tex.CompressionSettings is TextureCompressionSettings.TC_Normalmap
                or TextureCompressionSettings.TC_Masks
                or TextureCompressionSettings.TC_Alpha
                or TextureCompressionSettings.TC_Grayscale
                or TextureCompressionSettings.TC_VectorDisplacementmap)
                continue;
            if (!isExplicitDiffuseName && !isExplicitDiffuseParam && MaterialMappings.IsLikelyNonDiffuseTexture(tex))
                continue;

            if (bestDiffuse is null && (isExplicitDiffuseParam || isExplicitDiffuseName))
            {
                bestDiffuse = tex;
            }
            else if (fallbackDiffuse is null && !pName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("Rough", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("Detail", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("Biome", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("Overlay", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("Alpha", StringComparison.OrdinalIgnoreCase)
                && !pName.Contains("SDR", StringComparison.OrdinalIgnoreCase))
            {
                fallbackDiffuse = tex;
            }
        }

        // Cooked UE5 materials (e.g. M_HugeHotPepper_BirghtCalm, M_LowCloudCover, MI_BarrierTown_Rainbow_Spline) often have Expressions stripped (0),
        // leaving GetParams(AllLayersNoRef) empty while ReferencedTextures / ReferencedDefaultTextures still point to real assets.
        if (bestDiffuse is null || bestNormal is null || bestSpec is null)
        {
            var matNameHint = material.Name ?? string.Empty;
            var allowGradDiffuse = matNameHint.Contains("Rainbow", StringComparison.OrdinalIgnoreCase)
                                   || matNameHint.Contains("Gradient", StringComparison.OrdinalIgnoreCase);
            var allowWaterfallFoam = matNameHint.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
                                     || matNameHint.Contains("WhiteWater", StringComparison.OrdinalIgnoreCase);

            void ClassifyFallbackTex(UTexture2D tex, ref UTexture2D? bestD, ref UTexture2D? fallbackD, ref UTexture2D? bestN, ref UTexture2D? bestS)
            {
                var tName = tex.Name ?? string.Empty;
                if (string.IsNullOrEmpty(tName)) return;
                if (bestN is null && (tName.EndsWith("_N", StringComparison.OrdinalIgnoreCase) || tName.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase) || tex.IsNormalMap))
                {
                    if (!tName.Contains("FlatNormal", StringComparison.OrdinalIgnoreCase) && !tName.Equals("T_Normal", StringComparison.OrdinalIgnoreCase))
                        bestN = tex;
                    return;
                }
                if (bestS is null && (tName.EndsWith("_S", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_SMR", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_SRM", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_ARM", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_MRA", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_RMA", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!tName.Equals("T_Specular", StringComparison.OrdinalIgnoreCase))
                        bestS = tex;
                    return;
                }
                if (IsPlaceholderBaseTextureName(tName)
                    || tName.Equals("T_BaseColor", StringComparison.OrdinalIgnoreCase)
                    || tName.Equals("T_FlatGrey", StringComparison.OrdinalIgnoreCase)
                    || tName.Equals("T_MF_Crystal", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Slope", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Grain", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Coverage", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("DamMask", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Lights", StringComparison.OrdinalIgnoreCase)
                    || tName.Contains("Mound", StringComparison.OrdinalIgnoreCase)
                    || tex.IsNormalMap
                    || tex.Format is EPixelFormat.PF_BC5)
                    return;
                if (tName.StartsWith("T_Ramp", StringComparison.OrdinalIgnoreCase)
                    || (tex.PlatformData?.SizeX == 32 && tex.PlatformData?.SizeY == 256))
                    return;
                if (tex.CompressionSettings is TextureCompressionSettings.TC_Normalmap
                    or TextureCompressionSettings.TC_Masks
                    or TextureCompressionSettings.TC_Alpha
                    or TextureCompressionSettings.TC_Grayscale
                    or TextureCompressionSettings.TC_VectorDisplacementmap)
                    return;

                var isRainbowGrad = allowGradDiffuse
                    && (tName.Contains("Grad_Rainbow", StringComparison.OrdinalIgnoreCase)
                        || tName.Contains("Rainbow", StringComparison.OrdinalIgnoreCase)
                        || tName.Contains("Gradient", StringComparison.OrdinalIgnoreCase));
                var isWaterfallFoam = allowWaterfallFoam
                    && (tName.Contains("Water_Foam", StringComparison.OrdinalIgnoreCase)
                        || tName.Contains("WhiteWater", StringComparison.OrdinalIgnoreCase)
                        || tName.Contains("T_Clouds_", StringComparison.OrdinalIgnoreCase));

                if (!isRainbowGrad && !isWaterfallFoam && MaterialMappings.IsLikelyNonDiffuseTextureName(tName))
                    return;

                var isExplicitD = tName.EndsWith("_D", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_BC", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_BaseColor", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_Diffuse", StringComparison.OrdinalIgnoreCase)
                    || isRainbowGrad
                    || isWaterfallFoam;
                if (bestD is null && isExplicitD)
                    bestD = tex;
                else if (fallbackD is null && !MaterialMappings.IsLikelyNonDiffuseTexture(tex))
                    fallbackD = tex;
            }

            if (material is UMaterial uMat && uMat.ReferencedTextures.Count > 0)
            {
                for (var i = 0; i < uMat.ReferencedTextures.Count; i++)
                {
                    if (bestDiffuse is not null && bestNormal is not null && bestSpec is not null) break;
                    var idx = uMat.ReferencedTextures[i];
                    if (idx is null || idx.IsNull) continue;
                    if (idx.TryLoad<UTexture2D>(out var rTex) && rTex is not null)
                        ClassifyFallbackTex(rTex, ref bestDiffuse, ref fallbackDiffuse, ref bestNormal, ref bestSpec);
                }
            }
            if ((bestDiffuse is null || bestNormal is null || bestSpec is null)
                && material.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex?[] rdtPkgs, "ReferencedDefaultTextures"))
            {
                for (var i = 0; i < rdtPkgs.Length; i++)
                {
                    if (bestDiffuse is not null && bestNormal is not null && bestSpec is not null) break;
                    var idx = rdtPkgs[i];
                    if (idx is null || idx.IsNull) continue;
                    if (idx.TryLoad<UTexture2D>(out var rTex) && rTex is not null)
                        ClassifyFallbackTex(rTex, ref bestDiffuse, ref fallbackDiffuse, ref bestNormal, ref bestSpec);
                }
            }
        }

        if (predecodeTextures)
        {
            if (bestDiffuse is not null) Cache.TextureCache.Predecode(bestDiffuse, waveId: waveId);
            else if (fallbackDiffuse is not null) Cache.TextureCache.Predecode(fallbackDiffuse, waveId: waveId);
            var nsCap = Cache.TextureCache.MaxTextureSize <= 512 ? (int?)256 : null;
            if (bestNormal is not null) Cache.TextureCache.Predecode(bestNormal, maxSizeOverride: nsCap, waveId: waveId);
            if (bestSpec is not null && !ReferenceEquals(bestSpec, bestDiffuse ?? fallbackDiffuse))
                Cache.TextureCache.Predecode(bestSpec, maxSizeOverride: nsCap, waveId: waveId);
        }

        FLinearColor? preferredColor = null;
        FLinearColor? secondaryColor = null;
        foreach (var (cName, cVal) in parameters.Colors)
        {
            if (cVal.R < 0f || cVal.G < 0f || cVal.B < 0f || cVal.R > 2.5f || cVal.G > 2.5f || cVal.B > 2.5f)
                continue;
            var rHigh = cVal.R >= 0.94f;
            var gHigh = cVal.G >= 0.94f;
            var bHigh = cVal.B >= 0.94f;
            var rLow = cVal.R <= 0.025f;
            var gLow = cVal.G <= 0.025f;
            var bLow = cVal.B <= 0.025f;
            if ((rHigh && gLow && bLow) || (gHigh && rLow && bLow) || (bHigh && rLow && gLow))
                continue;

            if (cName.Contains("_Ch", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Channel", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("SFX_", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Debug", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Rim", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Subsurface", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("SSS", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Speed", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Pan", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Offset", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Scale", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Axis", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Pivot", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Location", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Direction", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Timestamp", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Payload", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Settings", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("UV", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Multiplier", StringComparison.OrdinalIgnoreCase))
                continue;

            var isColorParam = cName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Base_Color", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("DiffuseColor", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Albedo", StringComparison.OrdinalIgnoreCase);
            var isGenericColor = cName.Contains("Color", StringComparison.OrdinalIgnoreCase)
                || cName.Contains("Tint", StringComparison.OrdinalIgnoreCase);
            if (!isColorParam && !isGenericColor)
                continue;

            if (cVal.R > 0.015f || cVal.G > 0.015f || cVal.B > 0.015f)
            {
                if (isColorParam) { preferredColor = cVal; break; }
                secondaryColor ??= cVal;
            }
        }

        return new Cache.ExtractedBaseMaterialInfo(
            bestDiffuse?.GetPathName(),
            fallbackDiffuse?.GetPathName(),
            bestNormal?.GetPathName(),
            (bestSpec is not null && !ReferenceEquals(bestSpec, bestDiffuse ?? fallbackDiffuse)) ? bestSpec.GetPathName() : null,
            preferredColor ?? secondaryColor);
    }

    private static Data.Textures.Texture2D? ResolveCachedOrLoadTexture(string? path, int? maxSizeOverride = null)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (Cache.TextureCache.TryGetOrCreateByPath(path, rejectNonDiffuse: false, out var cached, maxSizeOverride))
            return cached;
        var tex = Cache.TextureCache.TryLoadTextureByPath(path);
        return tex is not null ? Cache.TextureCache.GetOrCreate(tex, maxSizeOverride) : null;
    }

    private void ApplyBaseMaterialParams(UUnrealMaterial material, bool applyFallbackColor = true)
    {
        try
        {
            var info = Cache.MaterialCache.GetOrExtractBaseMaterialInfo(material, static m => ExtractBaseMaterialInfo(m, predecodeTextures: false));
            var nsCap = Cache.TextureCache.MaxTextureSize <= 512 ? (int?)256 : null;

            if (Diffuse[0] is null && (info.BestDiffusePath ?? info.FallbackDiffusePath) is { Length: > 0 } diffPath)
                Diffuse[0] = ResolveCachedOrLoadTexture(diffPath);
            if (Normals[0] is null && info.BestNormalPath is { Length: > 0 } normPath)
                Normals[0] = ResolveCachedOrLoadTexture(normPath, nsCap);
            if (SpecularMasks[0] is null && info.BestSpecPath is { Length: > 0 } specPath)
                SpecularMasks[0] = ResolveCachedOrLoadTexture(specPath, nsCap);

            if (applyFallbackColor && Diffuse[0] is null && BaseColorTint == Vector3.One && info.FallbackColor is { } chosenCol)
            {
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(chosenCol.R, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                    Math.Clamp(MathF.Pow(Math.Clamp(chosenCol.G, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                    Math.Clamp(MathF.Pow(Math.Clamp(chosenCol.B, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f));
            }
        }
        catch { }
    }

    public Material(UMaterial material)
    {
        SourceName = material.Name;
        BaseMaterialName = material.Name;
        var profile = Ue5MaterialAnalyzer.GetProfile(material);
        IsImpostor = MatchesAnyKeyword(material.Name, ImpostorMaterialKeywords);
        IsShadowProxy = MatchesAnyKeyword(material.Name, ShadowProxyKeywords)
                        || IsHiddenVertexCrunchOrOutlineName(material.Name)
                        || (material.Name.EndsWith("_Opaque", StringComparison.OrdinalIgnoreCase)
                            && MatchesAnyKeyword(material.Name, FoliageParentKeywords));
        IsUnlit = profile.IsUnlit;
        IsTwoSidedFoliage = profile.IsTwoSidedFoliage;
        IsTwoSided = profile.TwoSided || profile.IsHair;
        var isBaseCompanion = material.Name.Contains("Companion", StringComparison.OrdinalIgnoreCase);
        if (profile.IsClearCoat && !isBaseCompanion)
            ClearCoatWeight = 0.85f;
        var isBaseFur = material.Name.Contains("FurParent", StringComparison.OrdinalIgnoreCase)
                        || material.Name.Contains("M_Companion_Fur", StringComparison.OrdinalIgnoreCase);
        var isBaseHair = !isBaseFur && (
            material.Name.Contains("M_FN_Character_Hair_MASTER", StringComparison.OrdinalIgnoreCase)
            || material.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase));
        ShadingModelId = ResolveShadingModelId(profile.ShadingModel, profile, isBaseHair, isBaseFur, isBaseCompanion, ClearCoatWeight);
        if (profile.OpacityMaskClipValue > 0.01f && profile.OpacityMaskClipValue < 0.99f)
            AlphaCutoff = Math.Max(AlphaCutoff, profile.OpacityMaskClipValue);

        if (profile.BlendMode is EBlendMode.BLEND_Masked)
            IsMasked = true;
        else if (Ue5MaterialAnalyzer.IsAnyTranslucentBlend(profile.BlendMode))
        {
            IsTranslucent = true;
            IsAdditive = profile.BlendMode == EBlendMode.BLEND_Additive;
            IsModulate = profile.BlendMode == EBlendMode.BLEND_Modulate;
        }
        var isBaseGlowOrCone = material.Name.Contains("FarLights", StringComparison.OrdinalIgnoreCase)
                               || material.Name.Contains("LightCone", StringComparison.OrdinalIgnoreCase)
                               || material.Name.Contains("LightShaft", StringComparison.OrdinalIgnoreCase)
                               || material.Name.Contains("LightBeam", StringComparison.OrdinalIgnoreCase)
                               || material.Name.Contains("GodRay", StringComparison.OrdinalIgnoreCase)
                               || (material.Name.Contains("Glow", StringComparison.OrdinalIgnoreCase)
                                   && !material.Name.Contains("GlowDonut", StringComparison.OrdinalIgnoreCase)
                                   && !material.Name.Contains("PostProcess", StringComparison.OrdinalIgnoreCase)
                                   && !material.Name.Contains("Smoke", StringComparison.OrdinalIgnoreCase));
        if (isBaseGlowOrCone)
        {
            IsTranslucent = true;
            IsAdditive = true;
            IsMasked = false;
        }
        if (profile.IsVolumetricDomain)
        {
            IsVolumetricOverlay = true;
            IsTranslucent = true;
            IsMasked = false;
            IsAdditive = false;
        }

        ApplyBaseMaterialParams(material);
        // Handle base UMaterial spline dirt paths (e.g. M_DirtPath used directly on 22+ Vega spline meshes)
        // so edges feather softly into terrain and ends blend cleanly with asphalt roads!
        if (material.Name.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
            || material.Name.Contains("Dirt_Path", StringComparison.OrdinalIgnoreCase))
        {
            IsSplineRoad = true;
            IsTranslucent = true;
            IsMasked = false;
            IsMatteNaturalSurface = true;
            if (material.Name.Contains("Invert", StringComparison.OrdinalIgnoreCase))
                DirtPathEndMode = 2;
            else if (material.Name.EndsWith("_End", StringComparison.OrdinalIgnoreCase) || material.Name.Contains("_End_", StringComparison.OrdinalIgnoreCase))
                DirtPathEndMode = 1;
        }
        else if (material.Name.Contains("LowCloudUnderFog", StringComparison.OrdinalIgnoreCase))
        {
            IsTranslucent = false;
            IsMasked = false;
            IsTwoSided = true;
            IsUnlit = true;
            IsVfxMaterial = true;
            BaseColorTint = new Vector3(0.90f, 0.94f, 0.98f);
        }
        if (isBaseGlowOrCone && EmissiveColor == Vector3.Zero && BaseColorTint != Vector3.One)
        {
            EmissiveColor = BaseColorTint * 1.15f;
        }

        if (Diffuse[0] is null
            && (material.Name.Contains("Water", StringComparison.OrdinalIgnoreCase)
                || material.Name.Contains("Lake", StringComparison.OrdinalIgnoreCase)
                || material.Name.Contains("River", StringComparison.OrdinalIgnoreCase)
                || material.Name.Contains("Ocean", StringComparison.OrdinalIgnoreCase))
            && !material.Name.Contains("WaterCooler", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("Watercraft", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("RiverSign", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("Ripple", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("Splash", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("Foam", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("Mist", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("Spray", StringComparison.OrdinalIgnoreCase)
            && !material.Name.Contains("VFX", StringComparison.OrdinalIgnoreCase))
        {
            IsWaterSurface = true;
            IsTranslucent = true;
            BaseColorTint = new Vector3(0.10f, 0.56f, 0.74f);
        }
        else if (Diffuse[0] is null && (material.Name.Contains("SpawnGrass", StringComparison.OrdinalIgnoreCase)
            || material.Name.Contains("Terrain_Mat_Biome", StringComparison.OrdinalIgnoreCase)))
        {
            IsBiomeGrass = true;
            BaseColorTint = new Vector3(0.32f, 0.58f, 0.18f);
        }
        else if (Diffuse[0] is null && (material.Name.Contains("M_Glass_Base", StringComparison.OrdinalIgnoreCase)
            || material.Name.Contains("Vehicle_Lenses", StringComparison.OrdinalIgnoreCase)))
        {
            IsTranslucent = true;
            BaseColorTint = material.Name.Contains("Lenses", StringComparison.OrdinalIgnoreCase)
                ? new Vector3(0.62f, 0.68f, 0.76f)
                : new Vector3(0.08f, 0.10f, 0.14f);
            AlphaCutoff = material.Name.Contains("Lenses", StringComparison.OrdinalIgnoreCase) ? 0.24f : 0.48f;
        }
        else if (Diffuse[0] is null && (material.Name.Contains("Alphamask", StringComparison.OrdinalIgnoreCase)
            || material.Name.Contains("CarbonFiber", StringComparison.OrdinalIgnoreCase)
            || material.Name.Contains("Vehicle_Trim", StringComparison.OrdinalIgnoreCase)))
        {
            BaseColorTint = new Vector3(0.11f, 0.11f, 0.12f);
        }

        if (material.Name.Contains("BaseFlattenMaterial", StringComparison.OrdinalIgnoreCase))
        {
            IsHlodFlatten = true;
            IsTwoSided = true;
        }
        ApplyFrontendLobbyFallback(material.Name, material.Name);
        FillWithDefaults(Diffuse, Diffuse[0] ?? DefaultDiffuse.Value);
        FillWithDefaults(Normals, Normals[0] ?? DefaultNormal.Value);
        FillWithDefaults(SpecularMasks, SpecularMasks[0] ?? DefaultSpecular.Value);
        CanUseTreeWpo = ComputeCanUseTreeWpo();
    }

    /// <summary>
    /// Shared fallback for UE5 Frontend Lobby materials whose real textures live inside base UMaterial graphs
    /// or runtime RenderTargets (never procedural placeholders — only real cooked game textures from the archive!).
    /// </summary>
    private void ApplyFrontendLobbyFallback(string sourceName, string baseName)
    {
        var isBackplateMaster = sourceName.Contains("FrontendBackplate_Master", StringComparison.OrdinalIgnoreCase)
                                || baseName.Contains("FrontendBackplate_Master", StringComparison.OrdinalIgnoreCase);
        var isBackplateFloor = sourceName.Contains("M_BackPlate_Floor", StringComparison.OrdinalIgnoreCase)
                               || baseName.Contains("M_BackPlate_Floor", StringComparison.OrdinalIgnoreCase);
        var isInfinityBackplate = sourceName.Contains("InfinityBackplate", StringComparison.OrdinalIgnoreCase)
                                  || baseName.Contains("InfinityBackplate", StringComparison.OrdinalIgnoreCase);
        var isInfinityFogPlate = sourceName.Contains("InfinityFogPlate", StringComparison.OrdinalIgnoreCase)
                                 || baseName.Contains("InfinityFogPlate", StringComparison.OrdinalIgnoreCase);
        var isLobbyRibbon = sourceName.Equals("M_Ribbon", StringComparison.OrdinalIgnoreCase)
                            || sourceName.StartsWith("M_Ribbon_", StringComparison.OrdinalIgnoreCase)
                            || baseName.Equals("M_Ribbon", StringComparison.OrdinalIgnoreCase);
        var isVolFogDomain = sourceName.Equals("M_VolFog", StringComparison.OrdinalIgnoreCase)
                             || sourceName.StartsWith("M_VolFog_", StringComparison.OrdinalIgnoreCase)
                             || baseName.Equals("M_VolFog", StringComparison.OrdinalIgnoreCase);

        if (isVolFogDomain && Diffuse[0] is null && OpacityMask is null)
        {
            // UE5 MD_Volume raymarch bounding box cannot be surface-rasterized (renders as opaque orange cube).
            IsShadowProxy = true;
            IsVolumetricOverlay = true;
            IsVfxMaterial = true;
            return;
        }

        if (isBackplateMaster)
        {
            if (Diffuse[0] is null)
            {
                const string lobbyGradPath = "FortniteGame/Content/Environments/FrontEnd/BackPlates/Textures/T_Background_LobbyDefault.T_Background_LobbyDefault";
                Diffuse[0] = ResolveCachedOrLoadTexture(lobbyGradPath);
                if (Diffuse[0] is not null) DiffuseTexName = "T_Background_LobbyDefault";
            }
            IsUnlit = true;
            IsTwoSided = true;
            IsMatteNaturalSurface = true;
            if (Diffuse[0] is not null) BaseColorTint = Vector3.One;
            return;
        }

        if (isBackplateFloor)
        {
            var isSeason4300Sand = sourceName.Contains("4300", StringComparison.OrdinalIgnoreCase);
            if (isSeason4300Sand)
            {
                if (Diffuse[0] is null)
                {
                    const string sandDiffPath = "FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_D_s4300.T_Hera_Sand_A_D_s4300";
                    Diffuse[0] = ResolveCachedOrLoadTexture(sandDiffPath);
                    if (Diffuse[0] is not null) DiffuseTexName = "T_Hera_Sand_A_D_s4300";
                }
                if (Normals[0] is null)
                {
                    const string sandNormPath = "FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_N_s4300.T_Hera_Sand_A_N_s4300";
                    Normals[0] = ResolveCachedOrLoadTexture(sandNormPath, 512);
                    if (Normals[0] is not null) NormalTexName = "T_Hera_Sand_A_N_s4300";
                }
                if (SpecularMasks[0] is null)
                {
                    const string sandSpecPath = "FortniteGame/Content/Environments/FrontEnd/BackPlates/Meshes/Season4300/T_Hera_Sand_A_S_s4300.T_Hera_Sand_A_S_s4300";
                    SpecularMasks[0] = ResolveCachedOrLoadTexture(sandSpecPath, 512);
                    if (SpecularMasks[0] is not null) { SpecularTexName = "T_Hera_Sand_A_S_s4300"; HasRealSpecularMap = true; }
                }
                IsMatteNaturalSurface = true;
                ScalarRoughness = 0.88f;
                ScalarMetallic = 0.0f;
                BaseColorTint = new Vector3(0.96f, 0.88f, 0.74f);
                return;
            }
            if (Diffuse[0] is null)
            {
                const string floorPath = "FortniteGame/Content/UI/Foundation/Lobby/textures/T_Lobby_Floor_C.T_Lobby_Floor_C";
                Diffuse[0] = ResolveCachedOrLoadTexture(floorPath);
                if (Diffuse[0] is not null) DiffuseTexName = "T_Lobby_Floor_C";
            }
            if (Normals[0] is null)
            {
                const string snowNormPath = "FortniteGame/Content/Athena/Environments/Landscape/Textures/T_Athena_Snow_01_N.T_Athena_Snow_01_N";
                Normals[0] = ResolveCachedOrLoadTexture(snowNormPath, 512);
                if (Normals[0] is not null) NormalTexName = "T_Athena_Snow_01_N";
            }
            IsMatteNaturalSurface = true;
            if (Diffuse[0] is not null) BaseColorTint = new Vector3(0.95f, 0.98f, 1.02f);
            return;
        }

        if (isInfinityBackplate)
        {
            if (Diffuse[0] is null)
            {
                const string nebulaPath = "FortniteGame/Plugins/Season44_BRLobby/Content/InfinityBackplateV5/Infinity_Original_Wider30_SubtleV_RGBA_4096x4096.Infinity_Original_Wider30_SubtleV_RGBA_4096x4096";
                Diffuse[0] = ResolveCachedOrLoadTexture(nebulaPath, 1024);
                if (Diffuse[0] is not null) DiffuseTexName = "Infinity_Original_Wider30_SubtleV_RGBA_4096x4096";
            }
            IsUnlit = true;
            IsTwoSided = true;
            // Opaque backup plane in BP_Season4400Lobby is meant to back the translucent nebula seamlessly
            if (sourceName.Contains("Opaque", StringComparison.OrdinalIgnoreCase))
            {
                IsTranslucent = false;
                IsAdditive = false;
            }
            BaseColorTint = Vector3.One;
            return;
        }

        if (isInfinityFogPlate)
        {
            if (Diffuse[0] is null)
            {
                const string lobbyGradPath = "FortniteGame/Content/Environments/FrontEnd/BackPlates/Textures/T_Background_LobbyDefault.T_Background_LobbyDefault";
                Diffuse[0] = ResolveCachedOrLoadTexture(lobbyGradPath);
                if (Diffuse[0] is not null) DiffuseTexName = "T_Background_LobbyDefault";
            }
            IsUnlit = true;
            IsTwoSided = true;
            IsTranslucent = true;
            IsAdditive = false;
            AlphaCutoff = 0.50f;
            BaseColorTint = new Vector3(0.32f, 0.24f, 0.58f);
            return;
        }

        if (isLobbyRibbon)
        {
            if (Diffuse[0] is null)
            {
                const string ribbonPath = "FortniteGame/Plugins/Season44_BRLobby/Content/FogVolume/infinity_ribbon_source_unwrapped_512x4096_RGBA.infinity_ribbon_source_unwrapped_512x4096_RGBA";
                Diffuse[0] = ResolveCachedOrLoadTexture(ribbonPath, 1024);
                if (Diffuse[0] is not null) DiffuseTexName = "infinity_ribbon_source_unwrapped_512x4096_RGBA";
            }
            IsUnlit = true;
            IsTwoSided = true;
            IsTranslucent = true;
            IsAdditive = true;
            IsMasked = false;
            EmissiveColor = new Vector3(1.15f, 0.85f, 1.45f);
            BaseColorTint = Vector3.One;
            return;
        }

        if (sourceName.Contains("M_Lobby_Pad_Floating", StringComparison.OrdinalIgnoreCase)
            || baseName.Contains("M_Lobby_Pad_Floating", StringComparison.OrdinalIgnoreCase))
        {
            if (Diffuse[0] is null)
            {
                const string padDiff = "FortniteGame/Content/UI/Foundation/Lobby/Textures/T_LobbyLightDisc_Floating_D.T_LobbyLightDisc_Floating_D";
                Diffuse[0] = ResolveCachedOrLoadTexture(padDiff);
                if (Diffuse[0] is not null) DiffuseTexName = "T_LobbyLightDisc_Floating_D";
            }
            if (Normals[0] is null)
            {
                const string padNorm = "FortniteGame/Content/UI/Foundation/Lobby/Textures/T_LobbyLightDisc_Floating_N.T_LobbyLightDisc_Floating_N";
                Normals[0] = ResolveCachedOrLoadTexture(padNorm, 512);
                if (Normals[0] is not null) NormalTexName = "T_LobbyLightDisc_Floating_N";
            }
            // Do NOT bind green-packed T_LobbyLightDisc_Floating_S (G=1.0 turns discs into flat chalky plaster!);
            // apply real M_Lobby_Pad_Floating parameters from cooked .uasset (MSM_ClearCoat, Metal=0.95, Clear Coat Roughness=0.10).
            // Default to bright neutral silver-chrome; night-theme lobbies (e.g. Winterfest 4410) tint explicitly in BlueprintActor.
            SpecularMasks[0] = null;
            IsMasked = false;
            IsTranslucent = false;
            IsShadowProxy = false;
            IsMatteNaturalSurface = false;
            IsPlanarReflective = true;
            BaseColorTint = new Vector3(0.38f, 0.46f, 0.56f);
            ScalarMetallic = 0.88f;
            ScalarRoughness = 0.14f;
            ClearCoatWeight = 0.75f;
            ClearCoatRoughness = 0.10f;
        }

        // Glazed specular coat on Winterfest sugar candy canes & foil holiday presents (matched via real asset names!)
        if (sourceName.Contains("CandyCane", StringComparison.OrdinalIgnoreCase)
            && !sourceName.Contains("Snow", StringComparison.OrdinalIgnoreCase))
        {
            ClearCoatWeight = 1.0f;
            ClearCoatRoughness = 0.05f;
            ScalarRoughness = 0.12f;
            ScalarMetallic = MathF.Max(ScalarMetallic, 0.12f);
        }
        else if (sourceName.Contains("Present", StringComparison.OrdinalIgnoreCase)
                 && sourceName.Contains("4410", StringComparison.OrdinalIgnoreCase))
        {
            ClearCoatWeight = MathF.Max(ClearCoatWeight, 0.65f);
            ClearCoatRoughness = 0.14f;
            if (ScalarRoughness < 0f || ScalarRoughness > 0.35f) ScalarRoughness = 0.28f;
        }
    }
    
}
