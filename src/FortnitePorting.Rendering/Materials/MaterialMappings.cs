using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Data.Textures;

namespace FortnitePorting.Rendering.Materials;

public class MaterialMappings(string[] names, bool rejectNonDiffuse = false)
{
    public string[] Names = names;

    public static bool IsLikelyNonDiffuseTexture(UTexture2D texture)
    {
        if (texture.IsNormalMap) return true;
        if (texture.CompressionSettings is TextureCompressionSettings.TC_Normalmap
            or TextureCompressionSettings.TC_Masks
            or TextureCompressionSettings.TC_Alpha
            or TextureCompressionSettings.TC_Grayscale
            or TextureCompressionSettings.TC_VectorDisplacementmap)
            return true;

        // In UE, almost all normal/mask/roughness textures have SRGB = false
        if (!texture.SRGB) return true;

        return IsLikelyNonDiffuseTextureName(texture.Name);
    }

    public static bool IsLikelyNonDiffuseTextureName(string? texName)
    {
        if (string.IsNullOrEmpty(texName)) return false;
        // Explicit diffuse suffixes (e.g. T_Hera_Oak_MedAlder_N_A_diffuse or T_Hera_BananaTree_Leaves_N_D where '_N_' is variant N, NOT Normal!)
        if (texName.EndsWith("_diffuse", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_albedo", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_basecolor", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_D", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_BC", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_Base_Color", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_Diff", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_Col", StringComparison.OrdinalIgnoreCase)
            || texName.EndsWith("_Color", StringComparison.OrdinalIgnoreCase))
            return false;
        return texName.EndsWith("_N", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_NM", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_NRM", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Normals", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_S", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_SRM", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_M", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Mask", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_R", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Roughness", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_AO", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_N_", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_NM_", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_NRM", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("Normal", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_SRM", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_SMR", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_ORM", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_OSSR", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("OSSR", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_Position", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_XVector", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("T_Ramp", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_Ramp_", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_MSK", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_LUT", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("DefaultTexture", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("T_MidgreysRGB", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("T_Midgrey", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("BaseColor_White", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("BlankWhite", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("T_WhitesRGB", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("T_White", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("DefaultWhite", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("T_Black", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("T_Black_Linear", StringComparison.OrdinalIgnoreCase)
               || texName.Equals("T_BlackMask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("T_BlankNormal", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("BodyTextures", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("ChassisTextures", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("InteriorTextures", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("CarbonTextures", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("CompositeMask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("Accentmask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("EffectsMask", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_PBR", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Curv", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_OBR", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_MRA", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_MRO", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_ARM", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_RMA", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_COMP", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Packed", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_DPM", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_DISP", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Height", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Bump", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Flow", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Noise", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Grunge", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Emissive", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Alpha", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Opacity", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_SSS", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_BentNormal", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Cavity", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_ColorID", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_MatID", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Splat", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Weight", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("_Mask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("Overlay_A_M", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("WeatheringMask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("ColorMask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("BlendMask", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("Curvature", StringComparison.OrdinalIgnoreCase)
               || texName.EndsWith("_Opacity", StringComparison.OrdinalIgnoreCase)
               || texName.Contains("opacity", StringComparison.OrdinalIgnoreCase)
               || texName.StartsWith("T_Ramp", StringComparison.OrdinalIgnoreCase);
    }

    public bool TrySetTexture(ref Texture2D? targetTexture, FTextureParameterValue parameter)
    {
        if (targetTexture is not null) return false;
        if (!Names.Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) return false;

        var resolved = parameter.ParameterValue?.ResolvedObject;
        var texName = resolved?.Name.Text;
        if (rejectNonDiffuse && IsLikelyNonDiffuseTextureName(texName))
            return false;

        var maxSizeOverride = !rejectNonDiffuse ? TextureCache.ResolveNonDiffuseMaxSize(parameter.Name) : null;
        var texPath = resolved?.GetPathName();
        if (texPath is not null && TextureCache.TryGetOrCreateByPath(texPath, rejectNonDiffuse, out var cachedTex, maxSizeOverride))
        {
            if (cachedTex is null) return false;
            targetTexture = cachedTex;
            return true;
        }

        if (parameter.ParameterValue.Load<UTexture2D>() is not { } texture) return false;
        if (rejectNonDiffuse && IsLikelyNonDiffuseTexture(texture)) return false;

        targetTexture = TextureCache.GetOrCreate(texture, maxSizeOverride);
        
        return targetTexture is not null;
    }
}