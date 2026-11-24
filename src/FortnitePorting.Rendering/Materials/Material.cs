using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Material.Editor;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Extensions;
using Serilog;

namespace FortnitePorting.Rendering.Materials;


public class Material
{
    public Texture2D?[] Diffuse = new Texture2D[4];
    public Texture2D?[] Normals = new Texture2D[4];
    public Texture2D?[] SpecularMasks = new Texture2D[4];
    public Texture2D? OpacityMask;
    public bool UseLayers;
    public int MaxLayer;
    public bool IsMasked;
    public bool IsTranslucent;
    public bool IsImpostor;
    public bool IsShadowProxy;
    public bool IsTerrainRock;
    public bool IsPropRock;
    public bool IsBiomeGrass;
    public bool IsWaterSurface;
    public string SourceName = string.Empty;
    public float AlphaCutoff = 0.33f;
    public Vector3 BaseColorTint = Vector3.One;
    public int GpuMaterialIndex = -1;
    public int GpuMaterialGeneration;
    private Material[]? _singleArray;
    public Material[] SingleArray => _singleArray ??= [this];

    public static readonly Lazy<Texture2D> DefaultDiffuse = new(() =>
    {
        var texture = new Texture2D(1, 1, [178, 178, 178, 255]);
        texture.Generate();
        return texture;
    });
    
    public static readonly Lazy<Texture2D> DefaultNormal = new(() =>
    {
        var texture = new Texture2D(1, 1, [128, 128, 255, 255]);
        texture.Generate();
        return texture;
    });
    
    public static readonly Lazy<Texture2D> DefaultSpecular = new(() =>
    {
        var texture = new Texture2D(1, 1, [0, 0, 255, 255]);
        texture.Generate();
        return texture;
    });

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
                "Albedo",
                "Color",
                "DiffuseTexture",
                "BaseColorTexture",
                "Diffuse_A",
                "BaseColor_A",
                "Diffuse_01",
                "Diffuse_Texture_1",
                "BaseColor_01",
                "Layer 0 Diffuse",
                "Concrete",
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
                "Lichen_BaseColor",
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
                "Normals_A",
                "Normal_A",
                "Normal_01",
                "ConcreteTextureNormal",
                "Trunk_Normal",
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
                "S Mask",
                "Specular Mask",
                "SpecularMask",
                "Specular_A",
                "SRM_A",
                "ORM",
                "MRA",
                "Concrete_SpecMask",
                "Trunk_Specular",
                "Specular Top",
                "SMR_Trunk",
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
        "OpacityMask", "Opacity Mask", "Opacity_Mask", "Opacity", "OpacityTexture",
        "Alpha", "AlphaMask", "Alpha_Mask", "AlphaTexture", "Mask", "MaskTexture",
        "LeafMask", "Leaf_Mask", "LeavesMask", "Leaves_Mask", "FoliageMask", "Foliage_Mask",
        "LeafOpacity", "LeavesOpacity", "CanopyMask", "Cutout"
    ];

    public Material()
    {
        FillWithDefaults(Diffuse, DefaultDiffuse.Value);
        FillWithDefaults(Normals, DefaultNormal.Value);
        FillWithDefaults(SpecularMasks, DefaultSpecular.Value);    
    }

    public Material(Texture2D diffuseTexture)
    {
        Diffuse[0] = diffuseTexture;
        FillWithDefaults(Diffuse, DefaultDiffuse.Value);
        FillWithDefaults(Normals, DefaultNormal.Value);
        FillWithDefaults(SpecularMasks, DefaultSpecular.Value);
    }
    
    private static readonly string[] MaskedMaterialKeywords =
    [
        "Foliage", "Leaves", "Leaf", "Canopy", "Frond", "Branch", "Grass", "Bush", "Hedge",
        "Flower", "Vine", "Ivy", "Fern", "Hair", "Chainlink", "Fence", "Net", "Masked", "Cutout"
    ];

    private static readonly string[] ImpostorMaterialKeywords =
    [
        "Impostor", "Imposter", "Billboard", "Octahedral"
    ];

    private static readonly string[] ShadowProxyKeywords =
    [
        "ShadowProxy", "Shadow_Proxy", "ShadowVolume", "ShadowCaster", "ShadowOnly",
        "OpaqueCanopy", "CanopyCore", "InnerCanopy", "Occluder", "WorldGridMaterial",
        "M_Smoke_", "M_Cherst_Corona", "M_Chest_Glow", "M_Chest_ScatteredSprites",
        "M_NoTick_Embers", "M_Tire_JumpCollision", "CandleFlame_MeshFX", "CandelSet_Flame",
        "M_PointDecal", "Ambient_Cone", "LightBeam", "LightCone", "GodRay", "VolumetricBeam",
        "M_Geyser_", "MI_Geyser_", "Geyser_SteamCone", "Geyser_Waterjet", "GeyserLaunch",
        "GeyserSpout", "S_FX_GeyserCone", "SM_FX_BuildPlatform", "FX_LightPillar", "FX_GlyphBeam",
        "WaterMonster_Placeholder", "WaterMonster_Trail", "WaterMonster_Splashes",
        "BreakableGlassTest", "SimpleCollision", "Jump_Collision"
    ];

    private static readonly string[] FoliageParentKeywords =
    [
        "Tree", "Bush", "Canopy", "Foliage", "Leaves", "Leaf", "Hedge"
    ];

    private static bool MatchesAnyKeyword(string? name, string[] keywords)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (var kw in keywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static readonly System.Collections.Concurrent.ConcurrentBag<string> DiagnosticDump = [];
    public static bool EnableDiagnostics { get; set; }

    public Material(UMaterialInstanceConstant materialInstance)
    {
        SourceName = materialInstance.Name;
        // Walk child -> parent chain so inherited textures & blend mode are resolved properly
        UUnrealMaterial? current = materialInstance;
        var fallbackCandidates = new List<FTextureParameterValue>();
        EBlendMode? resolvedBlendMode = null;
        var nameIndicatesMasked = false;
        var nameIndicatesImpostor = false;
        var nameIndicatesShadowProxy = false;
        var nameIndicatesFoliage = false;
        var nameIndicatesTerrainRock = false;
        var nameIndicatesNoRvt = false;
        var nameIndicatesWater = false;
        var isPropRock = false;
        var depth = 0;

        static bool IsWaterSurfaceMaterialName(string name) =>
            (name.Contains("Water", StringComparison.OrdinalIgnoreCase)
             || name.Contains("Lake", StringComparison.OrdinalIgnoreCase)
             || name.Contains("River", StringComparison.OrdinalIgnoreCase)
             || name.Contains("Ocean", StringComparison.OrdinalIgnoreCase)
             || name.Contains("Pond", StringComparison.OrdinalIgnoreCase)
             || name.Contains("Lagoon", StringComparison.OrdinalIgnoreCase)
             || name.Contains("SwimmingPool", StringComparison.OrdinalIgnoreCase)
             || name.Contains("ScryingPool", StringComparison.OrdinalIgnoreCase))
            && !name.Contains("WaterCooler", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterTower", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterHeater", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WateringCan", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterTank", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterPipe", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterPump", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterBottle", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Watermelon", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("WaterDamage", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Waterline", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("PoolTable", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("PoolBall", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("PoolNoodle", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("PoolFloat", StringComparison.OrdinalIgnoreCase);

        static bool IsLargeTerrainCliffKeyword(string name) =>
            name.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
            || name.Contains("TerrainRock", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mesa", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mountain", StringComparison.OrdinalIgnoreCase)
            || name.Contains("TurtleStatue", StringComparison.OrdinalIgnoreCase);

        static bool IsNoRvtOrPropRockKeyword(string name) =>
            name.Contains("NoRVT", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PropRock", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Harvest", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Pebble", StringComparison.OrdinalIgnoreCase);

        var isLeafNamed = materialInstance.Name.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                          || materialInstance.Name.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                          || materialInstance.Name.Contains("Frond", StringComparison.OrdinalIgnoreCase);

        var hasOwnTrunkParam = !isLeafNamed
                               && materialInstance.TextureParameterValues.Any(p =>
                                   (p.Name?.Contains("Trunk_BaseColor", StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (p.Name?.Contains("Bark_BaseColor", StringComparison.OrdinalIgnoreCase) ?? false));

        var isOpaqueBarkOrTrunk = hasOwnTrunkParam
                                  || (!isLeafNamed && (
                                      materialInstance.Name.Contains("bark", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("trunk", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("stalk", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("stem", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("coconut", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("fruit", StringComparison.OrdinalIgnoreCase)
                                      || (materialInstance.Name.Contains("Palm", StringComparison.OrdinalIgnoreCase)
                                          && materialInstance.Name.Contains("FallBack", StringComparison.OrdinalIgnoreCase))));

        // If the parent is a foliage/leaf material and this MI does NOT have its own Trunk/Bark/Coconut texture override,
        // it is an unmasked CanopyCore / ShadowProxy fill mesh (e.g. Oak/Balsa/Lighthouse top blob) and MUST be hidden in the color pass!
        var isUnmaskedCanopyProxy = !isOpaqueBarkOrTrunk
                                    && !isLeafNamed
                                    && ((materialInstance.Parent?.Name.Contains("Leaf", StringComparison.OrdinalIgnoreCase) ?? false)
                                        || (materialInstance.Parent?.Name.Contains("Leaves", StringComparison.OrdinalIgnoreCase) ?? false));
        var isRockOrCliff = materialInstance.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                            || materialInstance.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                            || materialInstance.Name.Contains("Boulder", StringComparison.OrdinalIgnoreCase)
                            || materialInstance.Name.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase);
        var instanceEndsWithOpaque = materialInstance.Name.EndsWith("_Opaque", StringComparison.OrdinalIgnoreCase)
                                     || materialInstance.Name.Contains("_Opaque_", StringComparison.OrdinalIgnoreCase);
        var isGreyLeafTexture = false;

        while (current is UMaterialInstanceConstant mic && depth++ < 12)
        {
            isRockOrCliff |= mic.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("PropRock", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase);
            nameIndicatesMasked |= !isRockOrCliff && MatchesAnyKeyword(mic.Name, MaskedMaterialKeywords);
            nameIndicatesImpostor |= MatchesAnyKeyword(mic.Name, ImpostorMaterialKeywords);
            nameIndicatesShadowProxy |= MatchesAnyKeyword(mic.Name, ShadowProxyKeywords);
            nameIndicatesFoliage |= !isRockOrCliff && MatchesAnyKeyword(mic.Name, FoliageParentKeywords);
            nameIndicatesTerrainRock |= IsLargeTerrainCliffKeyword(mic.Name);
            nameIndicatesNoRvt |= IsNoRvtOrPropRockKeyword(mic.Name);
            nameIndicatesWater |= IsWaterSurfaceMaterialName(mic.Name);
            isPropRock |= mic.Name.Contains("PropRock", StringComparison.OrdinalIgnoreCase)
                          || mic.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase);

            if (resolvedBlendMode is null && mic.BasePropertyOverrides is { bOverride_BlendMode: true } overrides)
            {
                resolvedBlendMode = overrides.BlendMode;
            }
            if (mic.BasePropertyOverrides is { bOverride_OpacityMaskClipValue: true } clipOverrides)
            {
                AlphaCutoff = Math.Clamp(clipOverrides.OpacityMaskClipValue, 0.05f, 0.95f);
            }

            // On bark/trunk/stalk materials, resolve Trunk_BaseColor/Bark_BaseColor FIRST so inherited Leaf Diffuse never overwrites bark
            if (Diffuse[0] is null)
            {
                foreach (var textureParameter in mic.TextureParameterValues)
                {
                    var pName = textureParameter.Name ?? string.Empty;
                    if (pName.Contains("Trunk", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Bark", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!isOpaqueBarkOrTrunk
                            && !materialInstance.Name.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Leaves", StringComparison.OrdinalIgnoreCase))
                        {
                            isOpaqueBarkOrTrunk = true;
                            isUnmaskedCanopyProxy = false;
                            nameIndicatesMasked = false;
                        }
                        DiffuseMappings.TrySetTexture(Diffuse, textureParameter);
                        NormalMappings.TrySetTexture(Normals, textureParameter);
                        SpecularMappings.TrySetTexture(SpecularMasks, textureParameter);
                    }
                }
            }

            foreach (var textureParameter in mic.TextureParameterValues)
            {
                var texObjName = textureParameter.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                if ((textureParameter.Name?.Equals("Cover Diffuse", StringComparison.OrdinalIgnoreCase) ?? false)
                    && (texObjName.Contains("Moss", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Grass", StringComparison.OrdinalIgnoreCase)))
                {
                    nameIndicatesTerrainRock = true;
                }
                if (isOpaqueBarkOrTrunk
                    && (texObjName.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Frond", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Canopy", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var hadDiff0 = Diffuse[0] is not null;
                var matched = DiffuseMappings.TrySetTexture(Diffuse, textureParameter)
                              | NormalMappings.TrySetTexture(Normals, textureParameter)
                              | SpecularMappings.TrySetTexture(SpecularMasks, textureParameter);
                if (!hadDiff0 && Diffuse[0] is not null
                    && (texObjName.Contains("_grey", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("_gray", StringComparison.OrdinalIgnoreCase)))
                {
                    isGreyLeafTexture = true;
                }

                if (OpacityMask is null && !isOpaqueBarkOrTrunk
                    && (OpacityMaskNames.Contains(textureParameter.Name, StringComparer.OrdinalIgnoreCase)
                        || (textureParameter.Name?.Contains("Opacity", StringComparison.OrdinalIgnoreCase) ?? false)
                        || (textureParameter.Name?.Contains("Alpha", StringComparison.OrdinalIgnoreCase) ?? false))
                    && !texObjName.EndsWith("_SMR", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_SRM", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_S", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_N", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_MSK", StringComparison.OrdinalIgnoreCase))
                {
                    if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } maskTex)
                        OpacityMask = Cache.TextureCache.GetOrCreate(maskTex);
                }

                if (!matched)
                    fallbackCandidates.Add(textureParameter);
            }

            if (!(mic.Parent?.TryLoad<UUnrealMaterial>(out var parentMaterial) ?? false))
                break;

            current = parentMaterial;
        }

        if (current is UMaterial rootMat)
        {
            nameIndicatesMasked |= MatchesAnyKeyword(rootMat.Name, MaskedMaterialKeywords);
            nameIndicatesImpostor |= MatchesAnyKeyword(rootMat.Name, ImpostorMaterialKeywords);
            nameIndicatesShadowProxy |= MatchesAnyKeyword(rootMat.Name, ShadowProxyKeywords);
            nameIndicatesFoliage |= MatchesAnyKeyword(rootMat.Name, FoliageParentKeywords);
            nameIndicatesWater |= IsWaterSurfaceMaterialName(rootMat.Name);
            resolvedBlendMode ??= rootMat.BlendMode;

            // If MI chain had no diffuse texture, pull textures from the root UMaterial via CUE4Parse GetParams (matching Blender!)
            if (Diffuse[0] is null
                && !nameIndicatesWater
                && !rootMat.Name.Contains("Parent", StringComparison.OrdinalIgnoreCase)
                && !rootMat.Name.Contains("Base_2022", StringComparison.OrdinalIgnoreCase)
                && !rootMat.Name.Contains("BaseSimple", StringComparison.OrdinalIgnoreCase)
                && !rootMat.Name.Contains("CliffRock_Base", StringComparison.OrdinalIgnoreCase))
            {
                ApplyBaseMaterialParams(rootMat);
            }
        }

        IsImpostor = nameIndicatesImpostor;
        IsShadowProxy = nameIndicatesShadowProxy || isUnmaskedCanopyProxy || (instanceEndsWithOpaque && nameIndicatesFoliage && !isOpaqueBarkOrTrunk);
        IsTerrainRock = nameIndicatesTerrainRock && !nameIndicatesNoRvt && !isOpaqueBarkOrTrunk && !nameIndicatesFoliage;
        IsPropRock = !IsTerrainRock && (isRockOrCliff || isPropRock) && !isOpaqueBarkOrTrunk && !nameIndicatesFoliage && !nameIndicatesWater;
        IsWaterSurface = nameIndicatesWater;
        if (IsWaterSurface)
        {
            IsTranslucent = true;
            BaseColorTint = new Vector3(0.10f, 0.56f, 0.74f);
        }

        if (!isOpaqueBarkOrTrunk && (resolvedBlendMode is EBlendMode.BLEND_Masked || nameIndicatesMasked || OpacityMask is not null))
        {
            IsMasked = true;
            if (nameIndicatesMasked && AlphaCutoff < 0.45f)
                AlphaCutoff = 0.50f;
        }
        else if (resolvedBlendMode is EBlendMode.BLEND_Translucent or EBlendMode.BLEND_Additive or EBlendMode.BLEND_AlphaComposite)
            IsTranslucent = true;

        // Smart fallback for modern UE5/Fortnite materials with non-standard diffuse parameter names
        if (Diffuse[0] is null)
        {
            foreach (var candidate in fallbackCandidates)
            {
                var pName = candidate.Name ?? string.Empty;
                if (pName.Contains("Normal", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Spec", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Rough", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("AO", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Height", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (pName.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Base_Color", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Color", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Bark", StringComparison.OrdinalIgnoreCase))
                {
                    if (candidate.ParameterValue?.Load<UTexture2D>() is { } tex
                        && !MaterialMappings.IsLikelyNonDiffuseTexture(tex)
                        && Cache.TextureCache.GetOrCreate(tex) is { } created)
                    {
                        Diffuse[0] = created;
                        break;
                    }
                }
            }
        }

        // Second-pass fallback: any remaining sRGB non-normal/non-mask texture on the material
        // (Skip on PropRock and SingleLayerWater so desert sand / yellow foam noise doesn't overwrite rocks or lakes!)
        if (Diffuse[0] is null && !isPropRock && !nameIndicatesWater)
        {
            foreach (var candidate in fallbackCandidates)
            {
                if (candidate.ParameterValue?.Load<UTexture2D>() is { } tex
                    && !MaterialMappings.IsLikelyNonDiffuseTexture(tex)
                    && Cache.TextureCache.GetOrCreate(tex) is { } created)
                {
                    Diffuse[0] = created;
                    break;
                }
            }
        }

        // For smooth harvestable rocks (PropRock) or untextured solid-color materials, pull real UE5 vector color!
        if (!IsMasked && Diffuse[0] is null && !nameIndicatesWater)
        {
            UUnrealMaterial? vecCur = materialInstance;
            var vecD = 0;
            FLinearColor? rockCurvature = null;
            FLinearColor? solidBase = null;
            while (vecCur is UMaterialInstanceConstant vMic && vecD++ < 8)
            {
                foreach (var vp in vMic.VectorParameterValues)
                {
                    if (vp.ParameterValue is not { } c) continue;
                    var pn = vp.Name ?? string.Empty;
                    if (pn.Contains("_Ch", StringComparison.OrdinalIgnoreCase) || pn.Contains("Channel", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (rockCurvature is null && pn.Equals("Curvature_Color", StringComparison.OrdinalIgnoreCase))
                        rockCurvature = c;
                    else if (solidBase is null && (pn.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Base Color", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("PaintColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("WallColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Color", StringComparison.OrdinalIgnoreCase)))
                        solidBase = c;
                }
                if (!(vMic.Parent?.TryLoad<UUnrealMaterial>(out var nextP) ?? false))
                    break;
                vecCur = nextP;
            }

            if (isPropRock)
            {
                var rc = rockCurvature ?? new FLinearColor(0.32f, 0.31f, 0.30f, 1f);
                var sr = MathF.Pow(Math.Clamp(rc.R, 0.04f, 1f), 1f / 2.2f);
                var sg = MathF.Pow(Math.Clamp(rc.G, 0.04f, 1f), 1f / 2.2f);
                var sb = MathF.Pow(Math.Clamp(rc.B, 0.04f, 1f), 1f / 2.2f);
                BaseColorTint = new Vector3(sr, sg, sb);
            }
            else if (solidBase is { } sbCol)
            {
                var sr = MathF.Pow(Math.Clamp(sbCol.R, 0.02f, 1f), 1f / 2.2f);
                var sg = MathF.Pow(Math.Clamp(sbCol.G, 0.02f, 1f), 1f / 2.2f);
                var sb = MathF.Pow(Math.Clamp(sbCol.B, 0.02f, 1f), 1f / 2.2f);
                BaseColorTint = new Vector3(sr, sg, sb);
            }
        }

        // Pull Fortnite M_Apollo_Tree_Master / Foliage tint colors (Color1_Base, Color2_Lit, RN_Color1_Highlight, RN_BaseColorSSS, Masked Tint)
        if (IsMasked)
        {
            FLinearColor? color1Base = null;
            FLinearColor? color2Lit = null;
            FLinearColor? rnHighlight = null;
            FLinearColor? rnSss = null;
            FLinearColor? maskedTint = null;
            FLinearColor? glColorA = null;
            FLinearColor? glColorB = null;
            FLinearColor? grassFallbackColor = null;

            UUnrealMaterial? vecCurrent = materialInstance;
            var vecDepth = 0;
            while (vecCurrent is UMaterialInstanceConstant vecMic && vecDepth++ < 8)
            {
                foreach (var vecParam in vecMic.VectorParameterValues)
                {
                    if (vecParam.ParameterValue is not { } c) continue;
                    var pName = vecParam.Name ?? string.Empty;

                    if (color1Base is null && pName.Equals("Color1_Base", StringComparison.OrdinalIgnoreCase))
                        color1Base = c;
                    else if (color2Lit is null && pName.Equals("Color2_Lit", StringComparison.OrdinalIgnoreCase))
                        color2Lit = c;
                    else if (rnHighlight is null && pName.Equals("RN_Color1_Highlight", StringComparison.OrdinalIgnoreCase))
                        rnHighlight = c;
                    else if (rnSss is null && pName.Equals("RN_BaseColorSSS", StringComparison.OrdinalIgnoreCase))
                        rnSss = c;
                    else if (glColorA is null && pName.Equals("GL_CA", StringComparison.OrdinalIgnoreCase))
                        glColorA = c;
                    else if (glColorB is null && pName.Equals("GL_CB", StringComparison.OrdinalIgnoreCase))
                        glColorB = c;
                    else if (grassFallbackColor is null && (pName.Contains("FlowerColor", StringComparison.OrdinalIgnoreCase)
                                                            || pName.Contains("GrassColor", StringComparison.OrdinalIgnoreCase)))
                        grassFallbackColor = c;
                    else if (maskedTint is null && (pName.Equals("Masked Tint", StringComparison.OrdinalIgnoreCase)
                                                    || pName.Equals("Color", StringComparison.OrdinalIgnoreCase)
                                                    || pName.Equals("Tint", StringComparison.OrdinalIgnoreCase)))
                        maskedTint = c;
                }

                if (!(vecMic.Parent?.TryLoad<UUnrealMaterial>(out var nextParent) ?? false))
                    break;
                vecCurrent = nextParent;
            }

            static bool IsChromatic(FLinearColor c) =>
                MathF.Abs(c.R - c.G) + MathF.Abs(c.G - c.B) + MathF.Abs(c.R - c.B) > 0.035f;

            var isIntentionalPurpleOrPink = materialInstance.Name.Contains("Purple", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Pink", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Blossom", StringComparison.OrdinalIgnoreCase);

            // Ignore bogus blue Color1_Base left in legacy tree presets (e.g. MI_Delilah_Katsura_Leaves_FB_A Color1_Base=(0.11,0.08,0.58))
            if (!isIntentionalPurpleOrPink && color1Base is { } c1Test && c1Test.B > c1Test.G + 0.05f && c1Test.B > c1Test.R)
                color1Base = null;

            FLinearColor? chosen = null;
            // Modern UE5 Delilah RenderNode (RN_Color1_Highlight) takes priority over dark legacy Apollo Color1_Base!
            if (rnHighlight is { } rnh && IsChromatic(rnh))
            {
                if (color2Lit is { } c2Rn && IsChromatic(c2Rn) && (isIntentionalPurpleOrPink || c2Rn.B <= c2Rn.G + 0.05f))
                {
                    chosen = new FLinearColor(
                        rnh.R * 0.68f + c2Rn.R * 0.32f,
                        rnh.G * 0.68f + c2Rn.G * 0.32f,
                        rnh.B * 0.68f + c2Rn.B * 0.32f,
                        1f);
                }
                else
                {
                    chosen = rnh;
                }
            }
            else if (color1Base is { } c1 && color2Lit is { } c2 && (IsChromatic(c1) || IsChromatic(c2)))
            {
                chosen = new FLinearColor(
                    c1.R * 0.45f + c2.R * 0.55f,
                    c1.G * 0.45f + c2.G * 0.55f,
                    c1.B * 0.45f + c2.B * 0.55f,
                    1f);
            }
            else if (color1Base is { } c1Only && IsChromatic(c1Only))
            {
                chosen = c1Only;
            }
            else if (color2Lit is { } c2Only && IsChromatic(c2Only))
            {
                chosen = c2Only;
            }
            else if (rnSss is { } rns && IsChromatic(rns))
            {
                chosen = new FLinearColor(rns.R * 1.6f, rns.G * 1.6f, rns.B * 1.6f, 1f);
            }
            else if (glColorA is { } ga && IsChromatic(ga))
            {
                var gb = glColorB ?? ga;
                chosen = new FLinearColor(
                    (ga.R * 0.65f + gb.R * 0.35f) * 1.35f,
                    (ga.G * 0.65f + gb.G * 0.35f) * 1.35f,
                    (ga.B * 0.65f + gb.B * 0.35f) * 1.35f,
                    1f);
            }
            else if (grassFallbackColor is { } gf && IsChromatic(gf))
            {
                chosen = new FLinearColor(gf.R * 1.35f, gf.G * 1.35f, gf.B * 1.35f, 1f);
            }
            else if (maskedTint is { } mt && (mt.R > 0.02f || mt.G > 0.02f || mt.B > 0.02f))
            {
                chosen = mt;
            }

            if (chosen is { } finalCol)
            {
                // Convert linear UE foliage color to sRGB multiplier with extra lift for dark '_grey' leaf textures (e.g. Katsura, OakUmbrella)
                var sr = MathF.Pow(Math.Clamp(finalCol.R, 0f, 1.5f), 1f / 2.2f);
                var sg = MathF.Pow(Math.Clamp(finalCol.G, 0f, 1.5f), 1f / 2.2f);
                var sb = MathF.Pow(Math.Clamp(finalCol.B, 0f, 1.5f), 1f / 2.2f);
                var lift = isGreyLeafTexture ? 1.48f : 1.18f;
                var maxClamp = isGreyLeafTexture ? 1.55f : 1.28f;
                BaseColorTint = new Vector3(
                    Math.Clamp(sr * lift, 0.12f, maxClamp),
                    Math.Clamp(sg * lift, 0.12f, maxClamp),
                    Math.Clamp(sb * lift, 0.12f, maxClamp));
            }
        }
        else if (Diffuse[0] is not null && BaseColorTint == Vector3.One && !isPropRock && !IsTerrainRock && !isOpaqueBarkOrTrunk)
        {
            // SandCastle uses M_ApolloRocks with white T_Coastal_SandCastle_01_D blended over T_Apollo_Sand_D_01 Detail D!
            if (materialInstance.Name.Contains("SandCastle", StringComparison.OrdinalIgnoreCase))
            {
                BaseColorTint = new Vector3(0.90f, 0.80f, 0.58f);
            }
            else
            {
                // Walk child -> parent chain for explicit L1 Tint (Expand) / TintColor on grayscale-base props (umbrellas, chairs, awnings, bread)
                UUnrealMaterial? tintCur = materialInstance;
                var tintDepth = 0;
                var foundTint = false;
                while (tintCur is UMaterialInstanceConstant tintMic && tintDepth++ < 5 && !foundTint)
                {
                    foreach (var vecParam in tintMic.VectorParameterValues)
                    {
                        if (vecParam.ParameterValue is not { } c) continue;
                        var pName = (vecParam.Name ?? string.Empty).Trim();
                        if (pName.Equals("L1 Tint (Expand)", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("L1 Tint  (Expand)", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("TintColor", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("Basecolor_Tint", StringComparison.OrdinalIgnoreCase))
                        {
                            var isNonWhite = MathF.Abs(c.R - 1f) > 0.04f || MathF.Abs(c.G - 1f) > 0.04f || MathF.Abs(c.B - 1f) > 0.04f;
                            var isNonBlack = c.R > 0.02f || c.G > 0.02f || c.B > 0.02f;
                            if (isNonWhite && isNonBlack)
                            {
                                BaseColorTint = new Vector3(
                                    Math.Clamp(MathF.Pow(Math.Clamp(c.R, 0f, 1.5f), 1f / 2.2f), 0.08f, 1.30f),
                                    Math.Clamp(MathF.Pow(Math.Clamp(c.G, 0f, 1.5f), 1f / 2.2f), 0.08f, 1.30f),
                                    Math.Clamp(MathF.Pow(Math.Clamp(c.B, 0f, 1.5f), 1f / 2.2f), 0.08f, 1.30f));
                                foundTint = true;
                            }
                            break;
                        }
                    }
                    if (!(tintMic.Parent?.TryLoad<UUnrealMaterial>(out var nextT) ?? false))
                        break;
                    tintCur = nextT;
                }
            }
        }
        else if (Diffuse[0] is null && BaseColorTint == Vector3.One)
        {
            if (nameIndicatesWater)
            {
                IsWaterSurface = true;
                IsTranslucent = true;
                BaseColorTint = new Vector3(0.10f, 0.56f, 0.74f);
            }
            else
            {
            var isLightOrLamp = materialInstance.Name.Contains("Light", StringComparison.OrdinalIgnoreCase)
                                || materialInstance.Name.Contains("Lamp", StringComparison.OrdinalIgnoreCase)
                                || materialInstance.Name.Contains("Lantern", StringComparison.OrdinalIgnoreCase)
                                || materialInstance.Name.Contains("Neon", StringComparison.OrdinalIgnoreCase)
                                || materialInstance.Name.Contains("Glow", StringComparison.OrdinalIgnoreCase)
                                || materialInstance.Name.Contains("Emissive", StringComparison.OrdinalIgnoreCase);

            // For lamps/lights without diffuse, try EmissiveTexture first!
            if (isLightOrLamp)
            {
                foreach (var candidate in fallbackCandidates)
                {
                    var pName = candidate.Name ?? string.Empty;
                    if (pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase) || pName.Contains("Emission", StringComparison.OrdinalIgnoreCase))
                    {
                        if (candidate.ParameterValue?.Load<UTexture2D>() is { } eTex
                            && !MaterialMappings.IsLikelyNonDiffuseTexture(eTex)
                            && Cache.TextureCache.GetOrCreate(eTex) is { } created)
                        {
                            Diffuse[0] = created;
                            break;
                        }
                    }
                }
            }

            if (Diffuse[0] is null)
            {
                // Detect RVT-driven ground grass (e.g. HeliosTerrain_SpawnGrass_*, Parent=Asteria_Terrain_Mat_Biome)
                var isSpawnGrass = materialInstance.Name.Contains("SpawnGrass", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("MeshGrass", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("LeafyGrass", StringComparison.OrdinalIgnoreCase)
                                   || (materialInstance.Parent?.Name.Contains("Terrain_Mat_Biome", StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (materialInstance.Parent?.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase) ?? false);
                if (isSpawnGrass)
                {
                    IsBiomeGrass = true;
                    BaseColorTint = new Vector3(0.32f, 0.58f, 0.18f);
                }
                else
                {
                    // Walk full parent chain for fallback color on lamps/glass/solid props!
                    UUnrealMaterial? vecCur = materialInstance;
                    var vecDepth = 0;
                    var foundColor = false;
                    while (vecCur is UMaterialInstanceConstant vMic && vecDepth++ < 6 && !foundColor)
                    {
                        foreach (var vecParam in vMic.VectorParameterValues)
                        {
                            var pName = vecParam.Name ?? string.Empty;
                            // Never pick channel masks (SFX_Tint_Ch), dirt/AO tints, or technical masks as base color!
                            if (pName.Contains("_Ch", StringComparison.OrdinalIgnoreCase)
                                || pName.Contains("Channel", StringComparison.OrdinalIgnoreCase)
                                || pName.Contains("SFX_", StringComparison.OrdinalIgnoreCase)
                                || pName.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
                                || pName.Contains("AO", StringComparison.OrdinalIgnoreCase)
                                || pName.Contains("Mask", StringComparison.OrdinalIgnoreCase))
                                continue;

                            var isColorParam = pName.Contains("Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                                               || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase);
                            if (!isColorParam) continue;
                            if (!isLightOrLamp && pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)) continue;

                            if (vecParam.ParameterValue is { } c && (c.R > 0.02f || c.G > 0.02f || c.B > 0.02f))
                            {
                                BaseColorTint = new Vector3(
                                    Math.Clamp(MathF.Pow(Math.Clamp(c.R, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                                    Math.Clamp(MathF.Pow(Math.Clamp(c.G, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                                    Math.Clamp(MathF.Pow(Math.Clamp(c.B, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f));
                                foundColor = true;
                                break;
                            }
                        }

                        if (!(vMic.Parent?.TryLoad<UUnrealMaterial>(out var nextParent) ?? false))
                            break;
                        vecCur = nextParent;
                    }
                }
            }
            }
        }

        // Any untextured ground grass material (MI_Delilah_Grass_Nanite, MI_Delilah_LeafyGrass_A_A, MI_Grass_Helios_*, SpawnGrass) uses RVT biome color!
        // Never mark rocks or cliffs (e.g. MI_Delilah_Cliff_TealGrass) as IsBiomeGrass!
        if (Diffuse[0] is null && !IsBiomeGrass && !isRockOrCliff && !IsTerrainRock && !isOpaqueBarkOrTrunk && (
            materialInstance.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase)
            || (materialInstance.Parent?.Name.Contains("Terrain_Mat_Biome", StringComparison.OrdinalIgnoreCase) ?? false)
            || (materialInstance.Parent?.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            IsBiomeGrass = true;
            if (BaseColorTint == Vector3.One)
                BaseColorTint = new Vector3(0.32f, 0.58f, 0.18f);
        }

        CheckLayerUsage(materialInstance);

        // Only enable multi-layer sampling if real extra diffuse layers actually exist (matches Blender BaseLayerMappings!)
        var hasExtraDiffuseLayers = Diffuse[1] is not null || Diffuse[2] is not null || Diffuse[3] is not null;
        if (!hasExtraDiffuseLayers)
        {
            UseLayers = false;
            MaxLayer = 1;
        }
        else if (!UseLayers)
        {
            // Cooked Fortnite Base4Layers materials often strip static switches while providing Diffuse_Texture_2..4
            UseLayers = true;
            MaxLayer = Diffuse[3] is not null ? 4 : Diffuse[2] is not null ? 3 : 2;
        }

        if (EnableDiagnostics)
        {
            var texNames = string.Join(", ", materialInstance.TextureParameterValues.Select(p =>
                $"{p.Name}={p.ParameterValue?.Load<UTexture2D>()?.Name}"));
            var vecNames = string.Join(", ", materialInstance.VectorParameterValues.Select(v =>
                $"{v.Name}=({v.ParameterValue?.R:0.00},{v.ParameterValue?.G:0.00},{v.ParameterValue?.B:0.00})"));
            var parentName = materialInstance.Parent?.Name ?? "none";
            DiagnosticDump.Add($"{materialInstance.Name} (Parent={parentName}) | Masked={IsMasked} | ShadowProxy={IsShadowProxy} | Impostor={IsImpostor} | Tint=({BaseColorTint.X:0.00},{BaseColorTint.Y:0.00},{BaseColorTint.Z:0.00}) | Tex=[{texNames}] | Vec=[{vecNames}]");
        }

        // Fill missing secondary layer slots with Diffuse[0] (NOT blank grey DefaultDiffuse!) so UV1 >= 1 never turns grey
        FillWithDefaults(Diffuse, Diffuse[0] ?? DefaultDiffuse.Value);
        FillWithDefaults(Normals, Normals[0] ?? DefaultNormal.Value);
        FillWithDefaults(SpecularMasks, SpecularMasks[0] ?? DefaultSpecular.Value); 
    }

    private void ApplyBaseMaterialParams(UMaterial material)
    {
        try
        {
            var parameters = new CMaterialParams2();
            material.GetParams(parameters, EMaterialDepth.AllLayers);

            UTexture2D? bestDiffuse = null;
            UTexture2D? fallbackDiffuse = null;
            UTexture2D? bestNormal = null;
            UTexture2D? bestSpec = null;

            foreach (var (name, value) in parameters.Textures)
            {
                if (value is not UTexture2D tex) continue;
                var pName = name ?? string.Empty;
                var tName = tex.Name ?? string.Empty;

                if (bestNormal is null && (pName.Contains("Normal", StringComparison.OrdinalIgnoreCase) || tName.EndsWith("_N", StringComparison.OrdinalIgnoreCase)))
                {
                    bestNormal = tex;
                    continue;
                }
                if (bestSpec is null && (pName.Contains("Spec", StringComparison.OrdinalIgnoreCase) || tName.EndsWith("_S", StringComparison.OrdinalIgnoreCase)))
                {
                    bestSpec = tex;
                    continue;
                }
                if (MaterialMappings.IsLikelyNonDiffuseTexture(tex))
                    continue;

                if (bestDiffuse is null && (pName.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("BaseColor", StringComparison.OrdinalIgnoreCase)
                    || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_D", StringComparison.OrdinalIgnoreCase)
                    || tName.EndsWith("_BC", StringComparison.OrdinalIgnoreCase)))
                {
                    bestDiffuse = tex;
                }
                else if (fallbackDiffuse is null && !pName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
                    && !pName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                    && !pName.Contains("Rough", StringComparison.OrdinalIgnoreCase))
                {
                    fallbackDiffuse = tex;
                }
            }

            if (Diffuse[0] is null && (bestDiffuse ?? fallbackDiffuse) is { } diffTex)
                Diffuse[0] = Cache.TextureCache.GetOrCreate(diffTex);
            if (Normals[0] is null && bestNormal is not null)
                Normals[0] = Cache.TextureCache.GetOrCreate(bestNormal);
            if (SpecularMasks[0] is null && bestSpec is not null)
                SpecularMasks[0] = Cache.TextureCache.GetOrCreate(bestSpec);

            if (Diffuse[0] is null && BaseColorTint == Vector3.One)
            {
                foreach (var (cName, cVal) in parameters.Colors)
                {
                    if (cName.Contains("_Ch", StringComparison.OrdinalIgnoreCase)
                        || cName.Contains("Channel", StringComparison.OrdinalIgnoreCase)
                        || cName.Contains("SFX_", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (cVal.R > 0.02f || cVal.G > 0.02f || cVal.B > 0.02f)
                    {
                        BaseColorTint = new Vector3(
                            Math.Clamp(MathF.Pow(Math.Clamp(cVal.R, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                            Math.Clamp(MathF.Pow(Math.Clamp(cVal.G, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                            Math.Clamp(MathF.Pow(Math.Clamp(cVal.B, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f));
                        break;
                    }
                }
            }
        }
        catch { }
    }

    public Material(UMaterial material)
    {
        SourceName = material.Name;
        IsImpostor = MatchesAnyKeyword(material.Name, ImpostorMaterialKeywords);
        IsShadowProxy = MatchesAnyKeyword(material.Name, ShadowProxyKeywords)
                        || (material.Name.EndsWith("_Opaque", StringComparison.OrdinalIgnoreCase)
                            && MatchesAnyKeyword(material.Name, FoliageParentKeywords));

        if (material.BlendMode is EBlendMode.BLEND_Masked)
            IsMasked = true;
        else if (material.BlendMode is EBlendMode.BLEND_Translucent or EBlendMode.BLEND_Additive or EBlendMode.BLEND_AlphaComposite)
            IsTranslucent = true;

        ApplyBaseMaterialParams(material);

        if (Diffuse[0] is null
            && (material.Name.Contains("Water", StringComparison.OrdinalIgnoreCase)
                || material.Name.Contains("Lake", StringComparison.OrdinalIgnoreCase)
                || material.Name.Contains("River", StringComparison.OrdinalIgnoreCase)
                || material.Name.Contains("Ocean", StringComparison.OrdinalIgnoreCase))
            && !material.Name.Contains("WaterCooler", StringComparison.OrdinalIgnoreCase))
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

        FillWithDefaults(Diffuse, Diffuse[0] ?? DefaultDiffuse.Value);
        FillWithDefaults(Normals, Normals[0] ?? DefaultNormal.Value);
        FillWithDefaults(SpecularMasks, SpecularMasks[0] ?? DefaultSpecular.Value); 
    }
    
    private static ShaderProgram? _cachedMatShader;
    private static int _locUseLayers = -1;
    private static int _locMaxLayer = -1;
    private static int _locAlphaMask = -1;
    private static int _locTranslucent = -1;
    private static int _locAlphaCutoff = -1;
    private static int _locHasOpacityMask = -1;
    private static int _locAllowRvt = -1;
    private static int _locBaseColorTint = -1;

    private static int _lastUseLayers = -1;
    private static int _lastMaxLayer = -1;
    private static int _lastAlphaMask = -1;
    private static int _lastTranslucent = -1;
    private static float _lastAlphaCutoff = -1f;
    private static int _lastHasOpacityMask = -1;
    private static int _lastAllowRvt = -1;
    private static Vector3 _lastBaseColorTint = new(-1f, -1f, -1f);

    public static void ResetUniformStateCache()
    {
        _lastUseLayers = -1;
        _lastMaxLayer = -1;
        _lastAlphaMask = -1;
        _lastTranslucent = -1;
        _lastAlphaCutoff = -1f;
        _lastHasOpacityMask = -1;
        _lastAllowRvt = -1;
        _lastBaseColorTint = new(-1f, -1f, -1f);
    }

    public void SetUniformsCached(ShaderProgram shader)
    {
        if (!ReferenceEquals(_cachedMatShader, shader))
        {
            _cachedMatShader = shader;
            _locUseLayers = shader.GetUniformLocation("useLayers");
            _locMaxLayer = shader.GetUniformLocation("maxLayer");
            _locAlphaMask = shader.GetUniformLocation("uAlphaMask");
            _locTranslucent = shader.GetUniformLocation("uTranslucent");
            _locAlphaCutoff = shader.GetUniformLocation("uAlphaCutoff");
            _locHasOpacityMask = shader.GetUniformLocation("uHasOpacityMask");
            _locAllowRvt = shader.GetUniformLocation("uAllowRvt");
            _locBaseColorTint = shader.GetUniformLocation("uBaseColorTint");
            ResetUniformStateCache();
        }

        var useL = UseLayers ? 1 : 0;
        if (useL != _lastUseLayers) { ShaderProgram.SetUniformLoc(_locUseLayers, useL); _lastUseLayers = useL; }
        if (MaxLayer != _lastMaxLayer) { ShaderProgram.SetUniformLoc(_locMaxLayer, MaxLayer); _lastMaxLayer = MaxLayer; }
        var mask = IsMasked ? 1 : 0;
        if (mask != _lastAlphaMask) { ShaderProgram.SetUniformLoc(_locAlphaMask, mask); _lastAlphaMask = mask; }
        var trans = IsTranslucent ? 1 : 0;
        if (trans != _lastTranslucent) { ShaderProgram.SetUniformLoc(_locTranslucent, trans); _lastTranslucent = trans; }
        if (mask != 0 && AlphaCutoff != _lastAlphaCutoff) { ShaderProgram.SetUniformLoc(_locAlphaCutoff, AlphaCutoff); _lastAlphaCutoff = AlphaCutoff; }
        var hasOp = OpacityMask is not null ? 1 : 0;
        if (hasOp != _lastHasOpacityMask) { ShaderProgram.SetUniformLoc(_locHasOpacityMask, hasOp); _lastHasOpacityMask = hasOp; }
        var rvt = IsWaterSurface ? 3 : IsBiomeGrass ? 2 : IsTerrainRock ? 1 : IsPropRock ? 4 : 0;
        if (rvt != _lastAllowRvt) { ShaderProgram.SetUniformLoc(_locAllowRvt, rvt); _lastAllowRvt = rvt; }
        if (BaseColorTint != _lastBaseColorTint) { ShaderProgram.SetUniform3Loc(_locBaseColorTint, BaseColorTint); _lastBaseColorTint = BaseColorTint; }
    }

    public void SetUniforms(ShaderProgram shader)
    {
        // Note: fixed sampler units (diffuse0..3 = 0..3, normal0..3 = 4..7, specular0..3 = 8..11, opacityMask = 12)
        // are bound ONCE per frame in MeshRenderer.RenderShader instead of 13 glUniform1i + 12 string allocations per material!
        shader.SetUniform("useLayers", UseLayers ? 1 : 0);
        shader.SetUniform("maxLayer", MaxLayer);
        shader.SetUniform("uAlphaMask", IsMasked ? 1 : 0);
        shader.SetUniform("uTranslucent", IsTranslucent ? 1 : 0);
        shader.SetUniform("uAlphaCutoff", AlphaCutoff);
        shader.SetUniform("uHasOpacityMask", OpacityMask is not null ? 1 : 0);
        shader.SetUniform("uAllowRvt", IsWaterSurface ? 3 : IsBiomeGrass ? 2 : IsTerrainRock ? 1 : IsPropRock ? 4 : 0);
        shader.SetUniform3("uBaseColorTint", BaseColorTint);
        ResetUniformStateCache();
    }
    
    public void Bind()
    {
        var hasMultiLayerTextures = UseLayers || !ReferenceEquals(Diffuse[1], Diffuse[0]);
        if (!hasMultiLayerTextures)
        {
            // Fast single-layer path (>95% of Fortnite materials): bind ONLY the 3 active units (0, 4, 8) + unit 12 if masked!
            // Cuts OpenGL texture-unit binds from 13 down to 3 (or 1 when normals/specular hit Texture.Bind per-unit cache)!
            (Diffuse[0] ?? DefaultDiffuse.Value).Bind(TextureUnit.Texture0);
            if (Core.Scene.CurrentRenderSettings.UseNormalMaps)
                (Normals[0] ?? DefaultNormal.Value).Bind(TextureUnit.Texture4);
            (SpecularMasks[0] ?? DefaultSpecular.Value).Bind(TextureUnit.Texture8);
            if (IsMasked)
                (OpacityMask ?? DefaultDiffuse.Value).Bind(TextureUnit.Texture12);
            return;
        }

        for (var i = 0; i < 4; i++)
            (Diffuse[i] ?? DefaultDiffuse.Value).Bind((TextureUnit)((int)TextureUnit.Texture0 + i));
        for (var i = 0; i < 4; i++)
            (Normals[i] ?? DefaultNormal.Value).Bind((TextureUnit)((int)TextureUnit.Texture4 + i));
        for (var i = 0; i < 4; i++)
            (SpecularMasks[i] ?? DefaultSpecular.Value).Bind((TextureUnit)((int)TextureUnit.Texture8 + i));

        (OpacityMask ?? DefaultDiffuse.Value).Bind(TextureUnit.Texture12);
    }

    private void CheckLayerUsage(UUnrealMaterial? material)
    {
        while (material is UMaterialInstanceConstant materialInstance)
        {
            SetLayerParameters(materialInstance.StaticParameters);

            if (materialInstance.TryLoadEditorData<UMaterialInstanceEditorOnlyData>(out var materialInstanceEditorData) &&
                materialInstanceEditorData?.StaticParameters is not null)
            {
                SetLayerParameters(materialInstanceEditorData.StaticParameters);
            }

            if (!(materialInstance.Parent?.TryLoad<UUnrealMaterial>(out var parentMaterial) ?? false))
                break;

            material = parentMaterial;
        }
    }

    private void SetLayerParameters(FStaticParameterSet? staticParameterSet)
    {
        if (staticParameterSet is null)
            return;
        
        UseLayers |= staticParameterSet.StaticSwitchParameters.Any(param => UseLayerNames.Contains(param.Name, StringComparer.OrdinalIgnoreCase) && param.Value);
        
        bool HasLayerToggle(params string[] keys)
        {
            return keys.Any(key => staticParameterSet.StaticSwitchParameters.Any(param => param.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && param.Value));
        }

        MaxLayer = 4;
        if (HasLayerToggle("Use 2 Materials", "Use 2 Layers"))
        {
            MaxLayer = 2;
        } 
        
        if (HasLayerToggle("Use 3 Materials", "Use 3 Layers"))
        {
            MaxLayer = 3;
        }
        
        if (HasLayerToggle("Use 4 Materials", "Use 4 Layers"))
        {
            MaxLayer = 4;
        }
    }

    private void FillWithDefaults(Texture2D?[] textures, Texture2D defaultTexture)
    {
        for (var textureIndex = 0; textureIndex < textures.Length; textureIndex++)
        {
            textures[textureIndex] ??= defaultTexture;
        }
    }
}