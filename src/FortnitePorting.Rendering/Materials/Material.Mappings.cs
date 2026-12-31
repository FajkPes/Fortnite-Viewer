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

    private static readonly LayeredMaterialMappings DiffuseMappings = new()
    {
        Layers = [
            new MaterialMappings([
                "Diffuse",
                "D",
                "Base Color",
                "BaseColor",
                "Base_Color",
                "BaseColor Map",
                "Diffuse Texture",
                "LitDiffuse",
                "Color_Lit_Map",
                "ShadedDiffuse",
                "Color_Shaded_Map",
                "Albedo",
                "Color",
                "DiffuseTexture",
                "BaseColorTexture",
                "Tex_BaseColor",
                "Base Color Texture",
                "Texture_BaseColor",
                "SkinBaseColor",
                "GlassDiffuse",
                "Color_DarkTint",
                "Diffuse Texture with Alpha Mask",
                "Iris",
                "Sclera",
                "Eye_Diffuse",
                "Hair_BaseColor",
                "Hair_Diffuse",
                "Body_Diffuse",
                "Head_Diffuse",
                "Clothing_Diffuse",
                "Tire_DiffuseTexture",
                "Rim_DiffuseTexture",
                "Diffuse_A",
                "BaseColor_A",
                "Diffuse_01",
                "Diffuse_Texture_1",
                "BaseColor_01",
                "BaseColor_1",
                "BaseColor_Texture",
                "Base_Color_Texture",
                "BaseColor_Layer1",
                "Diffuse_Texture",
                "Diffuse_1",
                "DiffuseMap",
                "AlbedoMap",
                "Albedo_Texture",
                "Color_Texture",
                "MainTex",
                "ColorMap",
                "L1_Diffuse",
                "L1 Diffuse",
                "L1_BaseColor",
                "Layer1_Diffuse",
                "Layer 0 Diffuse",
                "Concrete",
                "Prop_Diffuse",
                "Wall_Diffuse",
                "Floor_Diffuse",
                "Roof_Diffuse",
                "Road_Diffuse",
                "Fence_Diffuse",
                "Wood_Diffuse",
                "Wood_BaseColor",
                "Log_Diffuse",
                "Log_BaseColor",
                "BarkTexture",
                "TrunkTexture",
                "Trunk_BaseColor",
                "Bark_BaseColor",
                "Trunk_Diffuse",
                "Bark_Diffuse",
                "Trunk BaseColor",
                "Bark BaseColor",
                "Metal_Diffuse",
                "Decal_Diffuse",
                "Decal_BaseColor",
                "Trunk_BaseColor",
                "Trunk_Diffuse",
                "Bark_BaseColor",
                "Bark_Diffuse",
                "BaseColor_Bark",
                "Diffuse Top",
                "BaseColor_Trunk",
                "CliffTexture",
                "Cliff_Diffuse",
                "Cliff_BaseColor",
                "CliffDiffuse",
                "Rock_Diffuse",
                "Rock_BaseColor",
                "RockDiffuse",
                "Stone_Diffuse",
                "Stone_BaseColor",
                "Main_Diffuse",
                "Main_BaseColor",
                "Gravel_Diffuse",
                "Scree_Diffuse",
                "FoliageDiffuse",
                "Foliage_BaseColor",
                "LeafDiffuse",
                "Leaf_Diffuse",
                "Leaf_BaseColor",
                "Leaves_Diffuse",
                "Leaves_BaseColor",
                "Canopy_BaseColor",
                "Branch_BaseColor",
                "PM_Diffuse",
                "___Diffuse",
                "Background Diffuse",
                "BG Diffuse Texture"
            ], rejectNonDiffuse: true),
            new MaterialMappings(["Diffuse_Texture_2", "Diffuse_B", "BaseColor_B", "Diffuse_02"], rejectNonDiffuse: true),
            new MaterialMappings(["Diffuse_Texture_3", "Diffuse_C", "BaseColor_C", "Diffuse_03"], rejectNonDiffuse: true),
            new MaterialMappings(["Diffuse_Texture_4", "Diffuse_D", "BaseColor_D", "Diffuse_04"], rejectNonDiffuse: true),
        ]
    };

    private static readonly LayeredMaterialMappings NormalMappings = new()
    {
        Layers = [
            new MaterialMappings([
                "Normals",
                "N",
                "Normal",
                "NormalMap",
                "Normal_Map",
                "NormalTexture",
                "BakedNormal",
                "Normal Map",
                "Normal_Texture",
                "L1_Normal",
                "Strands Normal",
                "Hair_Normal",
                "Eye_Normal",
                "Texture_Normal",
                "Tire_Normal",
                "Rim_Normal",
                "Normals_A",
                "Normal_A",
                "Normal_01",
                "ConcreteTextureNormal",
                "Trunk_Normal",
                "Bark_Normal",
                "Trunk Normal",
                "Bark Normal",
                "Normals Top",
                "Normal_Trunk",
                "CliffNormal",
                "Cliff_Normal",
                "Rock_Normal",
                "PM_Normals",
                "_Normal"
            ]),
            new MaterialMappings(["Normals_Texture_2", "Normal_B", "Normals_B", "Normal_02"]),
            new MaterialMappings(["Normals_Texture_3", "Normal_C", "Normals_C", "Normal_03"]),
            new MaterialMappings(["Normals_Texture_4", "Normal_D", "Normals_D", "Normal_04"]),
        ]
    };


    private static readonly LayeredMaterialMappings SpecularMappings = new()
    {
        Layers = [
            new MaterialMappings([
                "SpecularMasks",
                "S",
                "SRM",
                "SRM_Texture",
                "S Mask",
                "Specular Mask",
                "SpecularMask",
                "L1_SpecularMasks",
                "SpecularMasks_1",
                "Specular_Texture",
                "PBRMasks",
                "ORM_Texture",
                "MRO",
                "Specular_A",
                "SRM_A",
                "ORM",
                "MRA",
                "Concrete_SpecMask",
                "Trunk_Specular",
                "Bark_Specular",
                "Trunk Specular",
                "Bark Specular",
                "Specular Top",
                "SMR_Trunk",
                "SMR_Texture",
                "Cliff Spec Texture",
                "PM_SpecularMasks",
                "__PBR Masks"
            ]),
            new MaterialMappings(["SpecularMasks_2", "Specular_B", "SRM_B"]),
            new MaterialMappings(["SpecularMasks_3", "Specular_C", "SRM_C"]),
            new MaterialMappings(["SpecularMasks_4", "Specular_D", "SRM_D"]),
        ]
    };
    
    private static readonly string[] UseLayerNames =
    [
        "Use 2 Layers", "Use 3 Layers", "Use 4 Layers", "Use 5 Layers", "Use 6 Layers", "Use 7 Layers",
        "Use 2 Materials", "Use 3 Materials", "Use 4 Materials", "Use 5 Materials", "Use 6 Materials", "Use 7 Materials",
        "Use_Multiple_Material_Textures"
    ];

    private static readonly string[] OpacityMaskNames =
    [
        "OpacityMask", "Opacity Mask", "Opacity_Mask", "Opacity", "OpacityTexture", "Opacity_Texture",
        "Alpha", "AlphaMask", "Alpha_Mask", "AlphaTexture", "Mask", "MaskTexture", "MessHairMask",
        "Mask2DTexture", "OSSR_Texture", "OSSR",
        "LeafMask", "Leaf_Mask", "LeavesMask", "Leaves_Mask", "FoliageMask", "Foliage_Mask",
        "LeafOpacity", "LeavesOpacity", "CanopyMask", "Cutout"
    ];


    private static readonly string[] MaskedMaterialKeywords =
    [
        "Foliage", "Leaves", "Leaf", "Canopy", "Frond", "Grass", "Bush", "Hedge",
        "Flower", "Vine", "Ivy", "Fern", "Chainlink", "Net", "Masked", "Cutout"
    ];

    private static readonly string[] ImpostorMaterialKeywords =
    [
        "Impostor", "Imposter", "Billboard", "Octahedral"
    ];

    private static readonly string[] ShadowProxyKeywords =
    [
        "ShadowProxy", "Shadow_Proxy", "ShadowVolume", "ShadowCaster", "ShadowOnly",
        "OpaqueCanopy", "CanopyCore", "InnerCanopy", "Occluder", "WorldGridMaterial",
        "M_Empty", "TempDisableRipple", "TempWaterfallSkirt",
        "M_Smoke_", "M_Cherst_Corona", "M_Chest_Glow", "M_Chest_ScatteredSprites",
        "M_NoTick_Embers", "M_Tire_JumpCollision", "CandleFlame_MeshFX", "CandelSet_Flame",
        "M_PointDecal", "Ambient_Cone", "LightBeam", "LightCone", "UrbanLightCone",
        "StreetLight_04_ambient", "GodRay", "VolumetricBeam", "Volumetric", "Sunbeam",
        "M_Geyser_", "MI_Geyser_", "Geyser_SteamCone", "Geyser_Waterjet", "GeyserLaunch",
        "GeyserSpout", "S_FX_GeyserCone", "SM_FX_BuildPlatform", "FX_LightPillar", "FX_GlyphBeam",
        "WaterMonster_Placeholder", "WaterMonster_Trail", "WaterMonster_Splashes",
        "SimpleCollision", "Jump_Collision", "BoundsTranslucent", "M_Barrier_Bounds",
        "Flopper", "FishingHole", "FishingSpot", "FishRipple", "WaterRipple", "WaterSplash",
        "FoamRing", "WaterFoam", "Caustic", "FogPlane", "FogSheet", "MistSheet", "SteamSheet",
        "DustMote", "VFX_", "_VFX", "M_FX_", "MI_FX_", "MeshFX", "Shockwave", "SpawnEffect",
        "M_Invisible", "MI_Invisible"
    ];

    private static readonly string[] FoliageParentKeywords =
    [
        "Tree", "Bush", "Canopy", "Foliage", "Leaves", "Leaf", "Hedge"
    ];

    private static bool IsBoundaryChar(char c) => !char.IsLetter(c);

    private static bool MatchesWholeToken(string text, string keyword)
    {
        var idx = 0;
        while ((idx = text.IndexOf(keyword, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var leftOk = idx == 0 || IsBoundaryChar(text[idx - 1]);
            var rightIdx = idx + keyword.Length;
            var rightOk = rightIdx >= text.Length || IsBoundaryChar(text[rightIdx]);
            if (leftOk && rightOk)
                return true;
            idx += keyword.Length;
        }
        return false;
    }

    private static bool MatchesAnyKeyword(string? name, string[] keywords)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (var kw in keywords)
        {
            // Short/ambiguous English words must match on token boundaries so e.g.
            // "Tree" does not match "Street", "Net" != "Planet", "Fern" != "Inferno",
            // "Vine" != "Ravine", "Ivy" != "Privy", "Leaf" != "Leaflet".
            if (kw.Length <= 4)
            {
                if (MatchesWholeToken(name, kw))
                    return true;
            }
            else if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsHiddenVertexCrunchOrOutlineName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.Contains("MI_VertexCrunch", StringComparison.OrdinalIgnoreCase)
            || name.Contains("M_VertexCrunch", StringComparison.OrdinalIgnoreCase)
            || name.Contains("M_Invis", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MI_Invis", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Transparent", StringComparison.OrdinalIgnoreCase)
            || name.Equals("M_Transparent", StringComparison.OrdinalIgnoreCase)
            || name.Equals("MI_Transparent", StringComparison.OrdinalIgnoreCase))
            return true;

        if ((name.Contains("_Outline", StringComparison.OrdinalIgnoreCase)
             || name.StartsWith("M_Outline", StringComparison.OrdinalIgnoreCase)
             || name.StartsWith("MI_Outline", StringComparison.OrdinalIgnoreCase)
             || name.Contains("M_AnimeOutline", StringComparison.OrdinalIgnoreCase)
             || name.Contains("MI_AnimeOutline", StringComparison.OrdinalIgnoreCase)
             || name.EndsWith("Outline", StringComparison.OrdinalIgnoreCase)
             || name.EndsWith("Outlines", StringComparison.OrdinalIgnoreCase)
             || name.Contains("Toon_Lines", StringComparison.OrdinalIgnoreCase))
            && !name.Contains("OutlineOverlap", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("MI_OutlineLove", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsCharacterGlassMasterName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.Contains("M_MED_Glass_Master", StringComparison.OrdinalIgnoreCase)
               || name.Contains("M_GlassParent", StringComparison.OrdinalIgnoreCase)
               || name.Contains("M_MED_Glass_WithDiffuse", StringComparison.OrdinalIgnoreCase)
               || name.Contains("M_Glass_Master", StringComparison.OrdinalIgnoreCase)
               || name.Contains("M_Valet_Glass_Master", StringComparison.OrdinalIgnoreCase)
               || name.Contains("M_Sedan_Getaway_Glass", StringComparison.OrdinalIgnoreCase)
               || name.Contains("M_Sedan_NeonCity_Glass", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNonOpacityMaskParam(string pName) =>
        pName.Equals("Hair Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Hair_Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Hair Mask Height", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Strand Map", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("SkinMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Skin_Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Layer Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("LayerMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Custom Color Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("CustomColor_mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("Pattern Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("PatternMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("EyelashMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("EmissiveMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("EmissiveMasks", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("FXMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("ColorMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("TintMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("MetallicMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("RoughnessMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("AO_Mask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("CurvatureMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("DetailMask", StringComparison.OrdinalIgnoreCase)
        || pName.Equals("NoiseMask", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("UV2Composite", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("UV2_", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("Layer2", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("CompositeAlpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("Composite_Alpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("OverlayAlpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("DecalAlpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("DissolveAlpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("ReactiveAlpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("ReactivityAlpha", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("ThinFilm", StringComparison.OrdinalIgnoreCase)
        || pName.Contains("Caustics", StringComparison.OrdinalIgnoreCase);


    private static bool IsPlaceholderBaseTextureName(string tName) =>
        string.IsNullOrEmpty(tName)
        || tName.Contains("T_White", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_Black", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("DefaultWhite", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("DefaultDiffuse", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("DefaultTexture", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("White_Square", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("SolidWhite", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("FlatWhite", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("Midgrey", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("Midgray", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_Grey", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_Gray", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("WorldGrid", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("Checker", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("GraffitiSample", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T-Graffiti", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_EV_BlankWhite", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_Midgrey", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_FlatGrey", StringComparison.OrdinalIgnoreCase)
        || tName.Contains("T_Blank", StringComparison.OrdinalIgnoreCase);

    private static bool IsVfxMaterialName(string? name) =>
        !string.IsNullOrEmpty(name)
        && (name.Contains("DropSmoke", StringComparison.OrdinalIgnoreCase)
            || name.Contains("VFX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_FX_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("M_FX_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MI_FX_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Smoke", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mist", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Steam", StringComparison.OrdinalIgnoreCase)
            || name.Contains("LightBeam", StringComparison.OrdinalIgnoreCase)
            || name.Contains("LightCone", StringComparison.OrdinalIgnoreCase)
            || name.Contains("LightShaft", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Hologram", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Particle", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Niagara", StringComparison.OrdinalIgnoreCase)
            || name.Contains("FarLights", StringComparison.OrdinalIgnoreCase));

}
