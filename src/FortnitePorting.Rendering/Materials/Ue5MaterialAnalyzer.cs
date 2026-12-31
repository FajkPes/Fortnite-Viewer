using System.Collections.Concurrent;
using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Objects;

namespace FortnitePorting.Rendering.Materials;

/// <summary>
/// Data-driven UE5 material metadata extractor for cooked <see cref="UMaterial"/> and <see cref="UMaterialInstance"/> assets.
/// Replaces fragile material-name string heuristics with authoritative UE5 domain, blend mode, shading model, and usage flags.
/// </summary>
public static class Ue5MaterialAnalyzer
{
    public sealed record MasterMaterialProfile(
        string MasterName,
        EMaterialDomain MaterialDomain,
        EBlendMode BlendMode,
        EMaterialShadingModel ShadingModel,
        uint ShadingModelsMask,
        bool TwoSided,
        float OpacityMaskClipValue,
        bool UsedWithSplineMeshes,
        bool UsedWithInstancedStaticMeshes,
        bool IsUnlit,
        bool IsTwoSidedFoliage,
        bool IsSubsurface,
        bool IsSubsurfaceProfile,
        bool IsHair,
        bool IsCloth,
        bool IsEye,
        bool IsClearCoat,
        bool IsUberShadingModels,
        bool IsVolumetricDomain,
        bool IsSingleLayerWater);

    public readonly record struct InstanceOverrideProperties(
        EBlendMode? BlendMode,
        EMaterialShadingModel? ShadingModel,
        bool? TwoSided,
        float? OpacityMaskClipValue);

    private static readonly ConcurrentDictionary<string, MasterMaterialProfile> ProfileCache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearCache() => ProfileCache.Clear();

    public static MasterMaterialProfile GetProfile(UMaterial material)
    {
        var cacheKey = material.GetPathName();
        if (string.IsNullOrEmpty(cacheKey))
            cacheKey = material.Name;

        return ProfileCache.GetOrAdd(cacheKey, _ => ExtractProfile(material));
    }

    public static bool IsAnyTranslucentBlend(EBlendMode blendMode)
    {
        return blendMode is EBlendMode.BLEND_Translucent
            or EBlendMode.BLEND_Additive
            or EBlendMode.BLEND_Modulate
            or EBlendMode.BLEND_AlphaComposite
            or EBlendMode.BLEND_AlphaHoldout
            or EBlendMode.BLEND_TranslucentColoredTransmittance;
    }

    public static InstanceOverrideProperties ReadInstanceBasePropertyOverrides(UMaterialInstanceConstant instance)
    {
        EBlendMode? blend = null;
        EMaterialShadingModel? shading = null;
        bool? twoSided = null;
        float? clipValue = null;

        var ov = instance.BasePropertyOverrides;
        if (ov is null)
            return default;

        if (ov.bOverride_BlendMode)
            blend = ov.BlendMode;
        if (ov.bOverride_TwoSided)
            twoSided = ov.TwoSided;
        if (ov.bOverride_OpacityMaskClipValue && ov.OpacityMaskClipValue > 0f)
            clipValue = ov.OpacityMaskClipValue;

        if (instance.TryGetValue(out FStructFallback rawOverrides, "BasePropertyOverrides"))
        {
            if (rawOverrides.GetOrDefault<bool>("bOverride_ShadingModel"))
                shading = rawOverrides.GetOrDefault("ShadingModel", EMaterialShadingModel.MSM_DefaultLit);
        }

        return new InstanceOverrideProperties(blend, shading, twoSided, clipValue);
    }

    private static MasterMaterialProfile ExtractProfile(UMaterial material)
    {
        var domain = material.MaterialDomain;
        var blendMode = material.BlendMode;
        var twoSided = material.TwoSided;
        var clipValue = material.OpacityMaskClipValue > 0f ? material.OpacityMaskClipValue : 0.333f;

        uint shadingMask = 0u;
        if (material.TryGetValue(out FStructFallback shadingModelsStruct, "ShadingModels"))
            shadingMask = shadingModelsStruct.GetOrDefault<uint>("ShadingModelField");

        var hasExplicitShadingModel = material.TryGetValue(out EMaterialShadingModel explicitShadingModel, "ShadingModel");
        EMaterialShadingModel shadingModel;
        if (hasExplicitShadingModel)
        {
            shadingModel = explicitShadingModel;
        }
        else if (shadingMask != 0u)
        {
            if (shadingMask == (1u << (int)EMaterialShadingModel.MSM_Unlit))
                shadingModel = EMaterialShadingModel.MSM_Unlit;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_TwoSidedFoliage)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_TwoSidedFoliage;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_SingleLayerWater)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_SingleLayerWater;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_Subsurface)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_Subsurface;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_SubsurfaceProfile)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_SubsurfaceProfile;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_PreintegratedSkin)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_PreintegratedSkin;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_ClearCoat)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_ClearCoat;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_Hair)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_Hair;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_Cloth)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_Cloth;
            else if ((shadingMask & (1u << (int)EMaterialShadingModel.MSM_Eye)) != 0u)
                shadingModel = EMaterialShadingModel.MSM_Eye;
            else
                shadingModel = EMaterialShadingModel.MSM_DefaultLit;
        }
        else
        {
            shadingModel = EMaterialShadingModel.MSM_DefaultLit;
        }

        if (shadingMask == 0u && shadingModel != EMaterialShadingModel.MSM_FromMaterialExpression)
            shadingMask = 1u << (int)shadingModel;

        var usedWithSplineMeshes = material.GetOrDefault<bool>("bUsedWithSplineMeshes");
        var usedWithInstancedStaticMeshes = material.GetOrDefault<bool>("bUsedWithInstancedStaticMeshes");

        const uint unlitBit = 1u << (int)EMaterialShadingModel.MSM_Unlit;
        var isUberShadingModels = shadingModel == EMaterialShadingModel.MSM_FromMaterialExpression
                                  && BitOperations.PopCount(shadingMask) > 1;
        // Uber-materials (e.g. M_FN_Character_MASTER=822, M_CharacterParent_2023=310, M_FurParent_2025=310)
        // set multiple optional ShadingModel bits at once. Only treat single-model bits as active on the whole
        // material; otherwise instance overrides/switches/parameters must decide (prevents plastic ClearCoat everywhere!).
        var allowMaskBit = shadingModel != EMaterialShadingModel.MSM_FromMaterialExpression
                           || BitOperations.PopCount(shadingMask) == 1;
        var isUnlit = shadingMask != 0u
            ? (shadingMask == unlitBit)
            : (hasExplicitShadingModel && explicitShadingModel == EMaterialShadingModel.MSM_Unlit);
        var isTwoSidedFoliage = HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_TwoSidedFoliage);
        var isSubsurface = allowMaskBit && (
                           HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_Subsurface)
                        || HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_SubsurfaceProfile)
                        || HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_PreintegratedSkin));
        var isSubsurfaceProfile = allowMaskBit && HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_SubsurfaceProfile);
        var isHair = allowMaskBit && HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_Hair);
        var isCloth = allowMaskBit && HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_Cloth);
        var isEye = allowMaskBit && HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_Eye);
        var isClearCoat = allowMaskBit && HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_ClearCoat);
        var isVolumetric = domain == EMaterialDomain.MD_Volume;
        var isSingleLayerWater = HasShadingModel(shadingModel, shadingMask, EMaterialShadingModel.MSM_SingleLayerWater);

        return new MasterMaterialProfile(
            material.Name,
            domain,
            blendMode,
            shadingModel,
            shadingMask,
            twoSided,
            clipValue,
            usedWithSplineMeshes,
            usedWithInstancedStaticMeshes,
            isUnlit,
            isTwoSidedFoliage,
            isSubsurface,
            isSubsurfaceProfile,
            isHair,
            isCloth,
            isEye,
            isClearCoat,
            isUberShadingModels,
            isVolumetric,
            isSingleLayerWater);
    }

    private static bool HasShadingModel(EMaterialShadingModel primary, uint mask, EMaterialShadingModel target)
    {
        if (primary == target)
            return true;
        var bit = 1u << (int)target;
        return (mask & bit) != 0u;
    }
}
