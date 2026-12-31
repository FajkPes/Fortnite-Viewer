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
    public static readonly System.Collections.Concurrent.ConcurrentBag<string> DiagnosticDump = [];
    public static bool EnableDiagnostics { get; set; }

    public Material(UMaterialInstanceConstant materialInstance)
    {
        SourceName = materialInstance.Name;
        // Walk child -> parent chain so inherited textures & blend mode are resolved properly
        UUnrealMaterial? current = materialInstance;
        var fallbackCandidates = new List<FTextureParameterValue>();
        EBlendMode? resolvedBlendMode = null;
        EMaterialShadingModel? resolvedShadingModel = null;
        bool? resolvedTwoSided = null;
        float? resolvedClipValue = null;
        var hasStencilValueParam = false;
        Texture2D? overlayNoiseTex = null;
        Texture2D? roadMaskTex = null;
        FTextureParameterValue? roadLineMaskParam = null;
        FTextureParameterValue? roadLineNormalParam = null;
        UTexture2D? rootRoadLineMaskUt = null;
        UTexture2D? rootRoadLineNormalUt = null;
        FLinearColor? roadCenterLineCol = null;
        FLinearColor? roadEdgeLineCol = null;
        FLinearColor? roadAsphaltCol1 = null;
        FLinearColor? roadAsphaltCol2 = null;
        var nameIndicatesMasked = false;
        var nameIndicatesImpostor = false;
        var nameIndicatesShadowProxy = false;
        var nameIndicatesFoliage = false;
        var nameIndicatesTerrainRock = false;
        var nameIndicatesMossyCover = false;
        var nameIndicatesNoRvt = false;
        var nameIndicatesWater = false;
        var isPropRock = false;
        var isGroundScatterOrGravel = materialInstance.Name.Contains("Gravel", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Scatter", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Pebble", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("BlackSand", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Scree", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("NoBiome", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Rock", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Stone", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Twig", StringComparison.OrdinalIgnoreCase)
                                      || materialInstance.Name.Contains("Debris", StringComparison.OrdinalIgnoreCase);
        var isExplicitBiomeGrass = !isGroundScatterOrGravel && (
                                   materialInstance.Name.Contains("Grass_Nanite", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("LeafyGrass", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("SpawnGrass", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("MeshGrass", StringComparison.OrdinalIgnoreCase)
                                   || (materialInstance.Parent?.Name.Contains("M_Delilah_Grass", StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (materialInstance.Parent?.Name.Contains("M_Delilah_LGT_Base", StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (materialInstance.Parent?.Name.Contains("Terrain_Mat_Biome", StringComparison.OrdinalIgnoreCase) ?? false));
        Texture2D? sfxMaskTex = null;
        int? sfxOpCh1 = null;
        int? sfxOpCh2 = null;
        int? sfxLayer2Ch = null;
        int? sfxEmissiveCh = null;
        float? emissiveBrightness = null;
        var emissiveTexFromChild = false;
        var emissiveColorFromChild = false;
        Texture2D? smrFallbackTex = null;
        string smrFallbackTexName = string.Empty;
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
            && !name.Contains("Watercraft", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("RiverSign", StringComparison.OrdinalIgnoreCase)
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
            && !name.Contains("PoolFloat", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Mop", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Bucket", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Ripple", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Splash", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Foam", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Mist", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Spray", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Caustic", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Decal", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("VFX", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("_FX", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Fishing", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Flopper", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Bubble", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Wake", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Painting", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Picture", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Frame", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Poster", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Fountain", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Frozen", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("IceLake", StringComparison.OrdinalIgnoreCase);

        static bool IsBuildingMasterOrWood(string name) =>
            name.Contains("GenericSet", StringComparison.OrdinalIgnoreCase)
            || name.Contains("P_FN_Base", StringComparison.OrdinalIgnoreCase)
            || name.Contains("P_Delilah_Base", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Fortress_Base", StringComparison.OrdinalIgnoreCase)
            || (MatchesWholeToken(name, "Wood") && !name.Contains("RedWood", StringComparison.OrdinalIgnoreCase))
            || name.Contains("Stair", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Wall", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Floor", StringComparison.OrdinalIgnoreCase)
            || MatchesWholeToken(name, "Roof")
            || MatchesWholeToken(name, "Trim")
            || name.Contains("Rail", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Pillar", StringComparison.OrdinalIgnoreCase)
            || MatchesWholeToken(name, "Door")
            || name.Contains("Window", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Fence", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Plank", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Brick", StringComparison.OrdinalIgnoreCase)
            || name.Contains("House", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Village", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Cabin", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Bridge", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Porch", StringComparison.OrdinalIgnoreCase);

        static bool IsLargeTerrainCliffKeyword(string name) =>
            !IsBuildingMasterOrWood(name)
            && (name.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase)
                || name.Contains("CliffRock", StringComparison.OrdinalIgnoreCase)
                || name.Contains("TerrainRock", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Hera_Cliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Helios_Cliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Delilah_Cliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Hermes_Cliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Asteria_Cliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("ApolloRocks", StringComparison.OrdinalIgnoreCase)
                || name.Contains("RockCliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Cliff_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_Cliff", StringComparison.OrdinalIgnoreCase)
                || name.Contains("TurtleStatue", StringComparison.OrdinalIgnoreCase));

        static bool IsNoRvtOrPropRockKeyword(string name) =>
            (name.Contains("NoRVT", StringComparison.OrdinalIgnoreCase) && !name.Contains("GrassTop", StringComparison.OrdinalIgnoreCase))
            || name.Contains("PropRock", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Harvest", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Pebble", StringComparison.OrdinalIgnoreCase)
            || IsBuildingMasterOrWood(name);

        var isBuildingOrWoodChain = IsBuildingMasterOrWood(materialInstance.Name);
        var isVehicleGlass = false;
        var isVehicleLens = false;
        var isVehicleTrim = false;
        var isVehicleCarbon = false;
        var isVehicleBody = false;
        var isVehicleWheel = false;
        var isVehicleChassis = false;
        var isVehicleInterior = false;
        var isValetMaster = false;
        var isVehicleLight = false;
        var isVehicleAlphaMask = materialInstance.Name.Contains("Alphamask", StringComparison.OrdinalIgnoreCase);
        var isTurtleBodyShell = (materialInstance.Name.Contains("Turtle_Body", StringComparison.OrdinalIgnoreCase)
                                 || materialInstance.Name.Contains("TurtleIsland_Body", StringComparison.OrdinalIgnoreCase))
                                && !materialInstance.Name.Contains("Head", StringComparison.OrdinalIgnoreCase)
                                && !materialInstance.Name.Contains("Eye", StringComparison.OrdinalIgnoreCase);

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
        var isArchWindowGlass = false;
        bool? swUseRvt = null;
        bool? swTopSand = null;
        bool? swUseBlackSandTop = null;
        bool? swTopGravel = null;
        bool? swTopSnow = null;
        bool? swTopGrass = null;
        bool? swUsePrimitiveData = null;
        bool? swSwizzleRoughness = null;
        bool? swUseSrm = null;
        bool? swCrunchVerts = null;
        bool? swUseBasicEmissive = null;
        bool? swUseAdvancedEmissive = null;
        bool? swUseEmissive = null;
        bool? swDisableSkin = null;
        bool? swUseSkin = null;
        bool? swUseClearCoat = null;
        var specMatchedBySrmParam = false;
        var specMatchedBySrmTex = false;
        var isVertexCrunchOrOutline = IsHiddenVertexCrunchOrOutlineName(materialInstance.Name);
        var isCharacterGlass = IsCharacterGlassMasterName(materialInstance.Name);
        var isFurMaterial = materialInstance.Name.Contains("FurParent", StringComparison.OrdinalIgnoreCase)
                            || materialInstance.Name.Contains("M_Companion_Fur", StringComparison.OrdinalIgnoreCase);
        var isHairShader = materialInstance.Name.Contains("M_FN_Character_Hair_MASTER", StringComparison.OrdinalIgnoreCase)
                           || materialInstance.Name.Contains("CharacterShader_Hair", StringComparison.OrdinalIgnoreCase)
                           || materialInstance.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase);
        var isHairParent2023 = materialInstance.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase)
                               || materialInstance.Name.Contains("MI_HairParent", StringComparison.OrdinalIgnoreCase);
        var isHairOrFur = isFurMaterial || materialInstance.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase);
        float? roughnessMin = null;
        float? roughnessMax = null;
        float? hairAnisoMax = null;
        float? hairAnisoMin = null;
        float? hairMetallic = null;
        float? hairSpecMax = null;
        float? scalarMetallic = null;
        float? scalarRoughness = null;
        float? clearCoatWeight = null;
        float? clearCoatRoughness = null;
        float? glassInnerAlpha = null;
        FLinearColor? glassTintVec = null;
        FLinearColor? simpleGrassVec = null;
        FLinearColor? iceColorVec = null;
        FLinearColor? slurpWaterVec = null;
        FLinearColor? vfxColorMulVec = null;
        FLinearColor? cloudAlbedoVec = null;
        FLinearColor? rockDetailMultVec = null;
        FLinearColor? rockDetailDetailMultVec = null;
        FLinearColor? rockBaseMultVec = null;
        FLinearColor? rockPrimaryTintVec = null;
        bool? swIsSlurpWater = null;
        bool? isFrozenLakeMat = null;
        float? topIceOpacity = null;
        FLinearColor? hairBrightVec = null;
        FLinearColor? hairDarkVec = null;
        FLinearColor? hairVarVec = null;
        FLinearColor? skinColorVec = null;
        FLinearColor? taillightColorVec = null;
        FLinearColor? headlightColorVec = null;
        Texture2D? valetLightsTex = null;
        FTextureParameterValue? deferredBlendMaskParam = null;
        bool? swSfxTint = null;
        bool? swModulateBaseColor = null;
        bool? swDirtIsEnd = null;
        bool? swDirtInvertEnd = null;
        FLinearColor? baseColorMultiplierVec = null;
        FLinearColor? m4LayerL1Tint = null;

        while (current is UMaterialInstanceConstant mic && depth++ < 12)
        {
            var ov = Ue5MaterialAnalyzer.ReadInstanceBasePropertyOverrides(mic);
            resolvedBlendMode ??= ov.BlendMode;
            resolvedShadingModel ??= ov.ShadingModel;
            resolvedTwoSided ??= ov.TwoSided;
            resolvedClipValue ??= ov.OpacityMaskClipValue;

            isVertexCrunchOrOutline |= IsHiddenVertexCrunchOrOutlineName(mic.Name);
            isCharacterGlass |= IsCharacterGlassMasterName(mic.Name);
            isFurMaterial |= mic.Name.Contains("FurParent", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("M_Companion_Fur", StringComparison.OrdinalIgnoreCase);
            isHairShader |= mic.Name.Contains("M_FN_Character_Hair_MASTER", StringComparison.OrdinalIgnoreCase)
                            || mic.Name.Contains("CharacterShader_Hair", StringComparison.OrdinalIgnoreCase)
                            || mic.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase);
            isHairParent2023 |= mic.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase)
                                || mic.Name.Contains("MI_HairParent", StringComparison.OrdinalIgnoreCase);
            isHairOrFur |= isFurMaterial || mic.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase);

            // Read authentic UE5 StaticSwitchParameters (child overrides parent!) for RVT blending, SRM, Emissive & VertexCrunch
            if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } switches)
            {
                foreach (var sw in switches)
                {
                    var swName = sw.Name ?? string.Empty;
                    if (swUseRvt is null && (swName.Equals("Use_RVT Blending", StringComparison.OrdinalIgnoreCase)
                                             || swName.Equals("Use RVT Blending", StringComparison.OrdinalIgnoreCase)
                                             || swName.Equals("UseRVT", StringComparison.OrdinalIgnoreCase)
                                             || swName.Equals("EnableRVT", StringComparison.OrdinalIgnoreCase)))
                        swUseRvt = sw.Value;
                    else if (swTopSand is null && (swName.Equals("TopSand", StringComparison.OrdinalIgnoreCase)
                                                   || swName.Equals("Top Sand", StringComparison.OrdinalIgnoreCase)))
                        swTopSand = sw.Value;
                    else if (swUseBlackSandTop is null && (swName.Equals("UseBlackSandTop", StringComparison.OrdinalIgnoreCase)
                                                           || swName.Equals("Use Black Sand Top", StringComparison.OrdinalIgnoreCase)))
                        swUseBlackSandTop = sw.Value;
                    else if (swTopGravel is null && (swName.Equals("TopGravel", StringComparison.OrdinalIgnoreCase)
                                                     || swName.Equals("Top Gravel", StringComparison.OrdinalIgnoreCase)))
                        swTopGravel = sw.Value;
                    else if (swTopSnow is null && (swName.Equals("TopSnow", StringComparison.OrdinalIgnoreCase)
                                                   || swName.Equals("Top Snow", StringComparison.OrdinalIgnoreCase)))
                        swTopSnow = sw.Value;
                    else if (swTopGrass is null && (swName.Equals("Top DesertGrass", StringComparison.OrdinalIgnoreCase)
                                                    || swName.Equals("TopGrass", StringComparison.OrdinalIgnoreCase)
                                                    || swName.Equals("TopMoss", StringComparison.OrdinalIgnoreCase)))
                        swTopGrass = sw.Value;
                    else if (swUsePrimitiveData is null && (swName.Equals("UsePrimitiveData", StringComparison.OrdinalIgnoreCase)
                                                            || swName.Equals("UseCustomPrimitiveData", StringComparison.OrdinalIgnoreCase)
                                                            || swName.Equals("Use_PrimitiveData", StringComparison.OrdinalIgnoreCase)
                                                            || swName.Equals("Use_CustomPrimitiveData", StringComparison.OrdinalIgnoreCase)
                                                            || swName.Equals("UsePrimData", StringComparison.OrdinalIgnoreCase)
                                                            || swName.Equals("UsePrimDataColor", StringComparison.OrdinalIgnoreCase)))
                        swUsePrimitiveData = sw.Value;
                    else if (swSwizzleRoughness is null && swName.Equals("SwizzleRoughnessToGreen", StringComparison.OrdinalIgnoreCase))
                        swSwizzleRoughness = sw.Value;
                    else if (swUseSrm is null && swName.Equals("useSRM", StringComparison.OrdinalIgnoreCase))
                        swUseSrm = sw.Value;
                    else if (swCrunchVerts is null && swName.Equals("HT_CrunchVerts", StringComparison.OrdinalIgnoreCase))
                        swCrunchVerts = sw.Value;
                    else if (swUseBasicEmissive is null && swName.Equals("UseBasicEmissive", StringComparison.OrdinalIgnoreCase))
                        swUseBasicEmissive = sw.Value;
                    else if (swUseAdvancedEmissive is null && swName.Equals("UseAdvancedEmissive", StringComparison.OrdinalIgnoreCase))
                        swUseAdvancedEmissive = sw.Value;
                    else if (swUseEmissive is null && (swName.Equals("Use Emissive", StringComparison.OrdinalIgnoreCase)
                                                       || swName.Equals("UseEmissive", StringComparison.OrdinalIgnoreCase)))
                        swUseEmissive = sw.Value;
                    else if (swDisableSkin is null && swName.Equals("Disable Skin Material", StringComparison.OrdinalIgnoreCase))
                        swDisableSkin = sw.Value;
                    else if (swUseSkin is null && swName.Equals("UseSkinShader", StringComparison.OrdinalIgnoreCase))
                        swUseSkin = sw.Value;
                    else if (swUseClearCoat is null && (swName.Equals("Use Clear Coat", StringComparison.OrdinalIgnoreCase)
                                                        || swName.Equals("UseClearCoat", StringComparison.OrdinalIgnoreCase)))
                        swUseClearCoat = sw.Value;
                    else if (swSfxTint is null && swName.Contains("SFX Layers (Tint)", StringComparison.OrdinalIgnoreCase))
                        swSfxTint = sw.Value;
                    else if (swModulateBaseColor is null && (swName.Equals("Modulate Base Color", StringComparison.OrdinalIgnoreCase)
                                                             || swName.Equals("ModulateBaseColor", StringComparison.OrdinalIgnoreCase)))
                        swModulateBaseColor = sw.Value;
                    else if (swDirtIsEnd is null && swName.Equals("IsEnd", StringComparison.OrdinalIgnoreCase))
                        swDirtIsEnd = sw.Value;
                    else if (swDirtInvertEnd is null && swName.Equals("InvertEnd", StringComparison.OrdinalIgnoreCase))
                        swDirtInvertEnd = sw.Value;
                }
            }

            nameIndicatesImpostor |= MatchesAnyKeyword(mic.Name, ImpostorMaterialKeywords);
            // Capture UE5 Octahedral Impostor scalars & vectors (FramesXY, Default Mesh Size, Pivot Offset, Leaf Tint)
            foreach (var sp in mic.ScalarParameterValues)
            {
                var spName = sp.Name ?? string.Empty;
                if (ImpostorFramesXY <= 0f && (spName.Equals("FramesXY", StringComparison.OrdinalIgnoreCase)
                                               || spName.Equals("NumberOfFrames", StringComparison.OrdinalIgnoreCase)))
                    ImpostorFramesXY = sp.ParameterValue;
                else if (ImpostorMeshSize <= 0f && (spName.Equals("Default Mesh Size", StringComparison.OrdinalIgnoreCase)
                                                    || spName.Equals("MeshSize", StringComparison.OrdinalIgnoreCase)))
                    ImpostorMeshSize = sp.ParameterValue * 0.01f;
            }
            if (ImpostorPivotOffset == Vector3.Zero || (nameIndicatesImpostor && BaseColorTint == Vector3.One))
            {
                FLinearColor? impHi = null;
                FLinearColor? impMult = null;
                FLinearColor? impBase = null;
                FLinearColor? impCanopy = null;
                FLinearColor? impCol = null;
                foreach (var vp in mic.VectorParameterValues)
                {
                    if (vp.ParameterValue is not { } pvc) continue;
                    var vpName = vp.Name ?? string.Empty;
                    if (ImpostorPivotOffset == Vector3.Zero && (vpName.Equals("Pivot Offset", StringComparison.OrdinalIgnoreCase)
                                                                || vpName.Equals("PivotOffset", StringComparison.OrdinalIgnoreCase)))
                    {
                        // UE5 cm (X, Y, Z) -> Viewer meters (X, Z, Y)
                        ImpostorPivotOffset = new Vector3(pvc.R * 0.01f, pvc.B * 0.01f, pvc.G * 0.01f);
                    }
                    else if (nameIndicatesImpostor && BaseColorTint == Vector3.One)
                    {
                        var maxC = MathF.Max(pvc.R, MathF.Max(pvc.G, pvc.B));
                        if (maxC <= 0.02f) continue;
                        var chroma = MathF.Abs(pvc.R - pvc.G) + MathF.Abs(pvc.G - pvc.B) + MathF.Abs(pvc.R - pvc.B);
                        var isChromatic = chroma > 0.035f;
                        if (impHi is null && vpName.Equals("RN_Color1_Highlight", StringComparison.OrdinalIgnoreCase))
                            impHi = pvc;
                        else if (impMult is null && vpName.Equals("BaseColor Multiplier", StringComparison.OrdinalIgnoreCase))
                            impMult = pvc;
                        else if (impBase is null && vpName.Equals("RN_Color2_BaseColor", StringComparison.OrdinalIgnoreCase))
                            impBase = pvc;
                        else if (impCanopy is null && (vpName.Equals("Canopy Color", StringComparison.OrdinalIgnoreCase)
                                                       || vpName.Equals("Canopy_Color", StringComparison.OrdinalIgnoreCase)
                                                       || vpName.Equals("CanopyColor", StringComparison.OrdinalIgnoreCase))
                                 && isChromatic)
                            impCanopy = pvc;
                        else if (impCol is null && (vpName.Equals("Color", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("Color1", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("Color2", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("Color_1", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("Color_2", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("LeafColor", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("LeavesColor", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("FoliageColor", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("Tint", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("ColorTint", StringComparison.OrdinalIgnoreCase)
                                                    || vpName.Equals("BaseColorTint", StringComparison.OrdinalIgnoreCase))
                                 && isChromatic)
                            impCol = pvc;
                    }
                }
                if (nameIndicatesImpostor && BaseColorTint == Vector3.One)
                {
                    var hasExplicit = impBase.HasValue || impHi.HasValue || impCanopy.HasValue || impCol.HasValue;
                    var picked = (impBase.HasValue && impHi.HasValue)
                        ? new FLinearColor(
                            impBase.Value.R * 0.55f + impHi.Value.R * 0.45f,
                            impBase.Value.G * 0.55f + impHi.Value.G * 0.45f,
                            impBase.Value.B * 0.55f + impHi.Value.B * 0.45f, 1f)
                        : (impBase ?? impCanopy ?? impHi ?? impMult ?? impCol);
                    if (picked is { } ic)
                    {
                        var sr = MathF.Pow(Math.Clamp(ic.R, 0.005f, 1.0f), 1f / 2.2f);
                        var sg = MathF.Pow(Math.Clamp(ic.G, 0.005f, 1.0f), 1f / 2.2f);
                        var sb = MathF.Pow(Math.Clamp(ic.B, 0.005f, 1.0f), 1f / 2.2f);
                        BaseColorTint = new Vector3(
                            Math.Clamp(sr, 0.06f, 1.0f),
                            Math.Clamp(sg, 0.06f, 1.0f),
                            Math.Clamp(sb, 0.06f, 1.0f));
                        if (hasExplicit)
                            HasExplicitMaterialLeafColor = true;
                    }
                }
            }

            isBuildingOrWoodChain |= IsBuildingMasterOrWood(mic.Name);
            isRockOrCliff |= !isBuildingOrWoodChain && (mic.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("PropRock", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("SMTerrain", StringComparison.OrdinalIgnoreCase));
            nameIndicatesMasked |= !isRockOrCliff && MatchesAnyKeyword(mic.Name, MaskedMaterialKeywords);
            nameIndicatesImpostor |= MatchesAnyKeyword(mic.Name, ImpostorMaterialKeywords);
            nameIndicatesShadowProxy |= MatchesAnyKeyword(mic.Name, ShadowProxyKeywords);
            nameIndicatesFoliage |= !isRockOrCliff && MatchesAnyKeyword(mic.Name, FoliageParentKeywords);
            nameIndicatesTerrainRock |= IsLargeTerrainCliffKeyword(mic.Name);
            if (!isBuildingOrWoodChain && !nameIndicatesTerrainRock)
            {
                foreach (var sp in mic.ScalarParameterValues)
                {
                    var spName = sp.Name ?? string.Empty;
                    if (spName.Contains("Blend RVT", StringComparison.OrdinalIgnoreCase)
                        || spName.Equals("RVT_Contrast", StringComparison.OrdinalIgnoreCase))
                    {
                        nameIndicatesTerrainRock = true;
                        break;
                    }
                }
            }
            nameIndicatesMossyCover |= mic.Name.Contains("TurtleStatue", StringComparison.OrdinalIgnoreCase)
                                       || mic.Name.Contains("MossTurtle", StringComparison.OrdinalIgnoreCase)
                                       || mic.Name.Contains("FrogStatue", StringComparison.OrdinalIgnoreCase)
                                       || isTurtleBodyShell
                                       || (mic.Name.Contains("M_Turtle_BaseMat", StringComparison.OrdinalIgnoreCase)
                                           && !materialInstance.Name.Contains("Head", StringComparison.OrdinalIgnoreCase)
                                           && !materialInstance.Name.Contains("Eye", StringComparison.OrdinalIgnoreCase));
            nameIndicatesNoRvt |= IsNoRvtOrPropRockKeyword(mic.Name);
            nameIndicatesWater |= IsWaterSurfaceMaterialName(mic.Name);
            isPropRock |= !isBuildingOrWoodChain && (mic.Name.Contains("PropRock", StringComparison.OrdinalIgnoreCase)
                          || mic.Name.Contains("Cliff", StringComparison.OrdinalIgnoreCase));

            isVehicleGlass |= mic.Name.Contains("MI_Glass_", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("M_Glass_Base", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("Valet_Glass", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("Vehicle_Glass", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("Windshield", StringComparison.OrdinalIgnoreCase);
            isArchWindowGlass |= mic.Name.Contains("BreakableGlass", StringComparison.OrdinalIgnoreCase)
                                 || mic.Name.Contains("WindowGlass", StringComparison.OrdinalIgnoreCase)
                                 || mic.Name.Contains("Window_Glass", StringComparison.OrdinalIgnoreCase)
                                 || mic.Name.Contains("Glass_Pane", StringComparison.OrdinalIgnoreCase)
                                 || mic.Name.Contains("GlassPane", StringComparison.OrdinalIgnoreCase)
                                 || mic.Name.Contains("Storefront_Glass", StringComparison.OrdinalIgnoreCase)
                                 || mic.Name.Contains("Skylight_Glass", StringComparison.OrdinalIgnoreCase);
            isVehicleLens |= mic.Name.Contains("Vehicle_Lenses", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.EndsWith("_Lenses", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("_Lenses_", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("Headlight_Glass", StringComparison.OrdinalIgnoreCase);
            isVehicleTrim |= mic.Name.Contains("Vehicle_Trim", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.EndsWith("_Trim", StringComparison.OrdinalIgnoreCase);
            isVehicleCarbon |= mic.Name.Contains("CarbonFiber", StringComparison.OrdinalIgnoreCase);
            isVehicleBody |= mic.Name.Contains("Vehicle_Body", StringComparison.OrdinalIgnoreCase);
            isVehicleWheel |= mic.Name.Contains("Vehicle_Wheel", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("Vehicle_Tire", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("WheelParent", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("_Tire", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("_Rim", StringComparison.OrdinalIgnoreCase)
                              || mic.Name.Contains("Wheel_", StringComparison.OrdinalIgnoreCase);
            isValetMaster |= mic.Name.Contains("Valet_Master", StringComparison.OrdinalIgnoreCase)
                             || mic.Name.Contains("M_FN_Valet", StringComparison.OrdinalIgnoreCase);
            isVehicleChassis |= mic.Name.Contains("Vehicle_Chassis", StringComparison.OrdinalIgnoreCase);
            isVehicleInterior |= mic.Name.Contains("Vehicle_Interior", StringComparison.OrdinalIgnoreCase);
            isVehicleLight |= (mic.Name.Contains("Light", StringComparison.OrdinalIgnoreCase)
                               || materialInstance.Name.Contains("Light", StringComparison.OrdinalIgnoreCase)
                               || materialInstance.Name.Contains("Tail", StringComparison.OrdinalIgnoreCase)
                               || materialInstance.Name.Contains("Brake", StringComparison.OrdinalIgnoreCase))
                              && (isVehicleBody || isVehicleLens || isValetMaster
                                  || materialInstance.Name.Contains("Vehicle", StringComparison.OrdinalIgnoreCase)
                                  || materialInstance.Name.Contains("Tail", StringComparison.OrdinalIgnoreCase)
                                  || materialInstance.Name.Contains("Headlight", StringComparison.OrdinalIgnoreCase)
                                  || materialInstance.Name.Contains("Brake", StringComparison.OrdinalIgnoreCase));

            if (resolvedBlendMode is null && mic.BasePropertyOverrides is { bOverride_BlendMode: true } overrides)
            {
                resolvedBlendMode = overrides.BlendMode;
            }
            if (mic.BasePropertyOverrides is { bOverride_OpacityMaskClipValue: true } clipOverrides)
            {
                AlphaCutoff = Math.Clamp(clipOverrides.OpacityMaskClipValue, 0.05f, 0.95f);
            }

            // On bark/trunk/stalk materials, resolve Trunk_BaseColor/Bark_BaseColor FIRST so inherited Leaf Diffuse never overwrites bark
            if (Diffuse[0] is null && !isArchWindowGlass)
            {
                foreach (var textureParameter in mic.TextureParameterValues)
                {
                    var pName = textureParameter.Name ?? string.Empty;
                    if (pName.Contains("Trunk", StringComparison.OrdinalIgnoreCase)
                        || pName.Contains("Bark", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!isOpaqueBarkOrTrunk
                            && !materialInstance.Name.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Frond", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Blossom", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("Petal", StringComparison.OrdinalIgnoreCase)
                            && !materialInstance.Name.Contains("ShadowProxy", StringComparison.OrdinalIgnoreCase))
                        {
                            isOpaqueBarkOrTrunk = true;
                            isUnmaskedCanopyProxy = false;
                            nameIndicatesMasked = false;
                        }
                        var hadTrunkDiff0 = Diffuse[0] is not null;
                        var hadTrunkNorm0 = Normals[0] is not null;
                        var hadTrunkSpec0 = SpecularMasks[0] is not null;
                        var trunkTexName = textureParameter.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                        DiffuseMappings.TrySetTexture(Diffuse, textureParameter);
                        NormalMappings.TrySetTexture(Normals, textureParameter);
                        SpecularMappings.TrySetTexture(SpecularMasks, textureParameter);
                        if (!hadTrunkDiff0 && Diffuse[0] is not null)
                            DiffuseTexName = trunkTexName;
                        if (!hadTrunkNorm0 && Normals[0] is not null)
                            NormalTexName = trunkTexName;
                        if (!hadTrunkSpec0 && SpecularMasks[0] is not null)
                        {
                            SpecularTexName = trunkTexName;
                            HasRealSpecularMap = true;
                        }
                    }
                }
            }

            foreach (var textureParameter in mic.TextureParameterValues)
            {
                var texObjName = textureParameter.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                // UE5 ImpostorBaker packs T_*_Bake_Impostor_BaseColor with SRGB=false (linear RGBA + cutout Alpha in A)!
                // Bypass MaterialMappings' !texture.SRGB rejection so ALL tree Octahedral Impostors load their real BaseColor atlas!
                if (nameIndicatesImpostor && Diffuse[0] is null)
                {
                    var impPName = textureParameter.Name ?? string.Empty;
                    if (impPName.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)
                        || impPName.Equals("Base Color", StringComparison.OrdinalIgnoreCase)
                        || impPName.Equals("Impostor_BaseColor", StringComparison.OrdinalIgnoreCase)
                        || impPName.Equals("Albedo", StringComparison.OrdinalIgnoreCase)
                        || impPName.Equals("Diffuse", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Impostor_BaseColor", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Imposter_BaseColor", StringComparison.OrdinalIgnoreCase))
                    {
                        var impPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                        if (Cache.TextureCache.TryGetOrCreateByPath(impPath, rejectNonDiffuse: false, out var cachedImp) && cachedImp is not null)
                        {
                            Diffuse[0] = cachedImp;
                            ImpostorBaseColorIsSrgb = Cache.TextureCache.TryGetIsSrgb(impPath, out var cachedSrgb) ? cachedSrgb : true;
                        }
                        else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } impTex)
                        {
                            ImpostorBaseColorIsSrgb = impTex.SRGB;
                            Diffuse[0] = Cache.TextureCache.GetOrCreate(impTex);
                        }
                        if (Diffuse[0] is not null)
                            continue;
                    }
                }
                if ((textureParameter.Name?.Equals("Cover Diffuse", StringComparison.OrdinalIgnoreCase) ?? false)
                    && (texObjName.Contains("Moss", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Grass", StringComparison.OrdinalIgnoreCase))
                    && !isBuildingOrWoodChain
                    && !materialInstance.Name.Contains("4Layer", StringComparison.OrdinalIgnoreCase)
                    && !materialInstance.Name.Contains("Temple", StringComparison.OrdinalIgnoreCase)
                    && !materialInstance.Name.Contains("Ruins", StringComparison.OrdinalIgnoreCase)
                    && !materialInstance.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase)
                    && !materialInstance.Name.Contains("Floor", StringComparison.OrdinalIgnoreCase))
                {
                    nameIndicatesMossyCover = true;
                }
                if (isExplicitBiomeGrass && (texObjName.Contains("BiomeMask", StringComparison.OrdinalIgnoreCase)
                    || (textureParameter.Name?.Contains("Biome", StringComparison.OrdinalIgnoreCase) ?? false)))
                {
                    continue;
                }
                if (isOpaqueBarkOrTrunk
                    && (texObjName.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Frond", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Moss", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Lichen", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Grass", StringComparison.OrdinalIgnoreCase)
                        || (textureParameter.Name?.Contains("Lichen", StringComparison.OrdinalIgnoreCase) ?? false)
                        || (textureParameter.Name?.Contains("Moss", StringComparison.OrdinalIgnoreCase) ?? false)))
                {
                    continue;
                }

                if ((textureParameter.Name?.StartsWith("DFX_", StringComparison.OrdinalIgnoreCase) ?? false)
                    || texObjName.Contains("GraffitiSample", StringComparison.OrdinalIgnoreCase)
                    || texObjName.Contains("T-Graffiti", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var hadDiff0 = Diffuse[0] is not null;
                var hadNorm0 = Normals[0] is not null;
                var hadSpec0 = SpecularMasks[0] is not null;
                var curParamName = textureParameter.Name ?? string.Empty;
                var isPrimaryDiffuseParam = curParamName.Equals("Background Diffuse", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("BG Diffuse Texture", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("Base Color", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("Diffuse", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("Diffuse_Texture_1", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("Albedo", StringComparison.OrdinalIgnoreCase)
                                            || curParamName.Equals("Nebula", StringComparison.OrdinalIgnoreCase);
                var prevDiff0 = Diffuse[0];
                var replacePlaceholderDiff = hadDiff0
                    && isPrimaryDiffuseParam
                    && !IsPlaceholderBaseTextureName(texObjName)
                    && (prevDiff0 is { Width: <= 32, Height: <= 32 } || IsPlaceholderBaseTextureName(DiffuseTexName));
                if (replacePlaceholderDiff)
                    Diffuse[0] = null;
                var matched = DiffuseMappings.TrySetTexture(Diffuse, textureParameter)
                              | NormalMappings.TrySetTexture(Normals, textureParameter)
                              | SpecularMappings.TrySetTexture(SpecularMasks, textureParameter);
                if (!matched && Diffuse[0] is null && curParamName.Equals("Nebula", StringComparison.OrdinalIgnoreCase))
                {
                    var nebPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    if (Cache.TextureCache.TryGetOrCreateByPath(nebPath, rejectNonDiffuse: false, out var cachedNeb, 1024))
                    {
                        Diffuse[0] = cachedNeb;
                        matched = true;
                    }
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } nebTex)
                    {
                        Diffuse[0] = Cache.TextureCache.GetOrCreate(nebTex, 1024);
                        matched = true;
                    }
                }
                if (replacePlaceholderDiff && Diffuse[0] is null)
                    Diffuse[0] = prevDiff0;
                else if (Diffuse[0] is not null && !ReferenceEquals(Diffuse[0], prevDiff0))
                    DiffuseTexName = texObjName;
                if (!hadNorm0 && Normals[0] is not null)
                    NormalTexName = texObjName;
                if (!hadSpec0 && SpecularMasks[0] is not null)
                {
                    SpecularTexName = texObjName;
                    HasRealSpecularMap = true;
                    var spName = textureParameter.Name ?? string.Empty;
                    if (isValetMaster
                        || texObjName.EndsWith("_MRS", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("_MRS_", StringComparison.OrdinalIgnoreCase)
                        || (spName.Equals("Specular Mask", StringComparison.OrdinalIgnoreCase) && (isVehicleBody || isVehicleTrim || isVehicleWheel)))
                        SpecularMaskLayout = 5; // Valet / FlattenMaterial MRS: R=Metallic, G=Roughness, B=Specular
                    else if (spName.Equals("ORM", StringComparison.OrdinalIgnoreCase) || spName.Equals("ORM_Texture", StringComparison.OrdinalIgnoreCase) || texObjName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase) || texObjName.Contains("_ORM_", StringComparison.OrdinalIgnoreCase))
                        SpecularMaskLayout = 1; // R=AO, G=Roughness, B=Metallic
                    else if (spName.Equals("MRA", StringComparison.OrdinalIgnoreCase) || spName.Equals("MRO", StringComparison.OrdinalIgnoreCase) || texObjName.EndsWith("_MRA", StringComparison.OrdinalIgnoreCase) || texObjName.EndsWith("_MRO", StringComparison.OrdinalIgnoreCase))
                        SpecularMaskLayout = 2; // R=Metallic, G=Roughness, B=AO
                    else if (spName.Equals("SDR", StringComparison.OrdinalIgnoreCase) || texObjName.EndsWith("_SDR", StringComparison.OrdinalIgnoreCase))
                        SpecularMaskLayout = 3; // R=Spec, G=Dirt/Mask(metallic=0), B=Roughness
                    else if (texObjName.EndsWith("_OSSR", StringComparison.OrdinalIgnoreCase) || texObjName.Contains("_OSSR_", StringComparison.OrdinalIgnoreCase))
                        SpecularMaskLayout = 3; // Foliage OSSR has no metallic channel; layout 3 forces metallic=0 to stop shiny cyan sparkle!
                    if (spName.Equals("SRM", StringComparison.OrdinalIgnoreCase) || spName.Equals("SRM_Texture", StringComparison.OrdinalIgnoreCase))
                        specMatchedBySrmParam = true;
                    if (texObjName.Contains("_SRM", StringComparison.OrdinalIgnoreCase))
                        specMatchedBySrmTex = true;
                }
                if (valetLightsTex is null && (textureParameter.Name?.Equals("Gmap/Emissive/Lights", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    var vlPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var vlCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(textureParameter.Name);
                    if (Cache.TextureCache.TryGetOrCreateByPath(vlPath, rejectNonDiffuse: false, out var cachedVl, vlCap))
                        valetLightsTex = cachedVl;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } vlTexObj)
                        valetLightsTex = Cache.TextureCache.GetOrCreate(vlTexObj, vlCap);
                }
                if ((textureParameter.Name?.Equals("Hair Mask", StringComparison.OrdinalIgnoreCase) ?? false)
                    || (textureParameter.Name?.Equals("Strand Map", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    isHairOrFur = true;
                    isHairShader = true;
                }
                if (!hadDiff0 && Diffuse[0] is not null
                    && (texObjName.Contains("_grey", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("_gray", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("_GS", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Grayscale", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Greyscale", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("_BW", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("_Desat", StringComparison.OrdinalIgnoreCase)))
                {
                    isGreyLeafTexture = true;
                }

                if (isOpaqueBarkOrTrunk && Diffuse[0] is null
                    && (textureParameter.Name?.Equals("OverlayTexture", StringComparison.OrdinalIgnoreCase) ?? false)
                    && (texObjName.Contains("Trunk", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Bark", StringComparison.OrdinalIgnoreCase)
                        || texObjName.Contains("Wood", StringComparison.OrdinalIgnoreCase)))
                {
                    var ovPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    if (Cache.TextureCache.TryGetOrCreateByPath(ovPath, rejectNonDiffuse: true, out var preBark))
                    {
                        if (preBark is not null) Diffuse[0] = preBark;
                    }
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } barkTex
                             && !MaterialMappings.IsLikelyNonDiffuseTexture(barkTex))
                    {
                        Diffuse[0] = Cache.TextureCache.GetOrCreate(barkTex);
                    }
                }

                var opParamName = textureParameter.Name ?? string.Empty;
                if (MaterialMask is null
                    && (opParamName.Equals("M", StringComparison.OrdinalIgnoreCase)
                        || opParamName.Equals("M Mask", StringComparison.OrdinalIgnoreCase)
                        || opParamName.Equals("Mask_M", StringComparison.OrdinalIgnoreCase)
                        || (opParamName.Equals("Mask", StringComparison.OrdinalIgnoreCase)
                            && (texObjName.EndsWith("_M", StringComparison.OrdinalIgnoreCase)
                                || texObjName.Contains("_M_", StringComparison.OrdinalIgnoreCase)))))
                {
                    var mmPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var mmCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(textureParameter.Name);
                    if (Cache.TextureCache.TryGetOrCreateByPath(mmPath, rejectNonDiffuse: false, out var cachedMm, mmCap))
                        MaterialMask = cachedMm;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } mmTex)
                        MaterialMask = Cache.TextureCache.GetOrCreate(mmTex, mmCap);
                    if (MaterialMask is not null)
                        MaterialMaskTexName = texObjName;
                }

                var isExplicitMaskParam = OpacityMaskNames.Contains(opParamName, StringComparer.OrdinalIgnoreCase);
                var isGenericMaskParam = opParamName.Equals("Mask", StringComparison.OrdinalIgnoreCase)
                                         || opParamName.Equals("MaskTexture", StringComparison.OrdinalIgnoreCase);
                var isBlendMaskAllowed = (!isGenericMaskParam && !opParamName.Contains("Alpha", StringComparison.OrdinalIgnoreCase))
                                         || resolvedBlendMode is EBlendMode.BLEND_Masked or EBlendMode.BLEND_Translucent
                                         || nameIndicatesMasked
                                         || nameIndicatesFoliage;
                if (deferredBlendMaskParam is null && OpacityMask is null && isGenericMaskParam && !isBlendMaskAllowed && !isOpaqueBarkOrTrunk)
                {
                    // Defer generic Mask/MaskTexture until root UMaterial resolves BlendMode / ShadingModel (e.g. M_Cornwall)!
                    deferredBlendMaskParam = textureParameter;
                }
                if (OpacityMask is null && !isOpaqueBarkOrTrunk && !IsNonOpacityMaskParam(opParamName) && isBlendMaskAllowed
                    && (isExplicitMaskParam
                        || opParamName.Contains("Opacity", StringComparison.OrdinalIgnoreCase)
                        || opParamName.Contains("Alpha", StringComparison.OrdinalIgnoreCase))
                    && !texObjName.EndsWith("_N", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase)
                    && (isExplicitMaskParam
                        || (!texObjName.EndsWith("_D", StringComparison.OrdinalIgnoreCase)
                            && !texObjName.EndsWith("_M", StringComparison.OrdinalIgnoreCase)
                            && !texObjName.EndsWith("_SMR", StringComparison.OrdinalIgnoreCase)
                            && !texObjName.EndsWith("_SRM", StringComparison.OrdinalIgnoreCase)
                            && !texObjName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase)
                            && !texObjName.EndsWith("_S", StringComparison.OrdinalIgnoreCase)
                            && !texObjName.EndsWith("_MSK", StringComparison.OrdinalIgnoreCase))))
                {
                    var maskPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var maskCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(textureParameter.Name);
                    if (Cache.TextureCache.TryGetOrCreateByPath(maskPath, rejectNonDiffuse: false, out var cachedMask, maskCap))
                        OpacityMask = cachedMask;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } maskTex)
                        OpacityMask = Cache.TextureCache.GetOrCreate(maskTex, maskCap);
                }

                if (sfxMaskTex is null && (textureParameter.Name?.Equals("SFX_Mask", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    var sfxPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var sfxCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(textureParameter.Name);
                    if (Cache.TextureCache.TryGetOrCreateByPath(sfxPath, rejectNonDiffuse: false, out var cachedSfx, sfxCap))
                        sfxMaskTex = cachedSfx;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } sfxTex)
                        sfxMaskTex = Cache.TextureCache.GetOrCreate(sfxTex, sfxCap);
                }

                if (smrFallbackTex is null && (textureParameter.Name?.Equals("SMR_Texture", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    smrFallbackTex = SpecularMasks[0];
                    if (smrFallbackTex is null)
                    {
                        var smrPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                        var smrCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(textureParameter.Name);
                        if (Cache.TextureCache.TryGetOrCreateByPath(smrPath, rejectNonDiffuse: false, out var cachedSmr, smrCap))
                            smrFallbackTex = cachedSmr;
                        else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } smrTexObj)
                            smrFallbackTex = Cache.TextureCache.GetOrCreate(smrTexObj, smrCap);
                    }
                    smrFallbackTexName = texObjName;
                }

                if (Emissive is null && depth <= 2 && (textureParameter.Name is { } epName) && (
                    epName.Equals("Emissive", StringComparison.OrdinalIgnoreCase)
                    || epName.Equals("EmissiveTexture", StringComparison.OrdinalIgnoreCase)
                    || epName.Equals("Emissive_Texture", StringComparison.OrdinalIgnoreCase)
                    || epName.Equals("EmissiveMap", StringComparison.OrdinalIgnoreCase)
                    || epName.Equals("EmissiveMasks", StringComparison.OrdinalIgnoreCase)
                    || epName.Equals("PM_Emissive", StringComparison.OrdinalIgnoreCase))
                    && !string.IsNullOrEmpty(texObjName)
                    && !texObjName.Contains("T_Black", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("T_White", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("DefaultWhite", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("White_Square", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("SolidWhite", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("FlatWhite", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("Midgrey", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("T_Grey", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("T_Gray", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("DefaultTexture", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_TA_Mask", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.EndsWith("_FX", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
                    && !texObjName.Contains("Swatch", StringComparison.OrdinalIgnoreCase))
                {
                    var emPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var emCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(textureParameter.Name);
                    if (Cache.TextureCache.TryGetOrCreateByPath(emPath, rejectNonDiffuse: false, out var cachedEm, emCap))
                        Emissive = cachedEm;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } emTexObj)
                        Emissive = Cache.TextureCache.GetOrCreate(emTexObj, emCap);
                    if (Emissive is not null && depth == 1)
                        emissiveTexFromChild = true;
                }

                if (overlayNoiseTex is null && (textureParameter.Name is { } noisePName) && (
                    noisePName.Contains("NoiseTexture", StringComparison.OrdinalIgnoreCase)
                    || noisePName.Contains("SmokeTexture", StringComparison.OrdinalIgnoreCase)
                    || noisePName.Contains("CloudTexture", StringComparison.OrdinalIgnoreCase)
                    || noisePName.Equals("Noise", StringComparison.OrdinalIgnoreCase)))
                {
                    var nPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var nCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(noisePName);
                    if (Cache.TextureCache.TryGetOrCreateByPath(nPath, rejectNonDiffuse: false, out var cachedNoise, nCap))
                        overlayNoiseTex = cachedNoise;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } noiseTexObj)
                        overlayNoiseTex = Cache.TextureCache.GetOrCreate(noiseTexObj, nCap);
                }

                if (roadMaskTex is null && (textureParameter.Name is { } rmPName) && (
                    rmPName.Equals("Road_Mask", StringComparison.OrdinalIgnoreCase)
                    || rmPName.Equals("RoadMask", StringComparison.OrdinalIgnoreCase)
                    || rmPName.Equals("EdgeMask", StringComparison.OrdinalIgnoreCase)))
                {
                    var rmPath = textureParameter.ParameterValue?.ResolvedObject?.GetPathName();
                    var rmCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(rmPName);
                    if (Cache.TextureCache.TryGetOrCreateByPath(rmPath, rejectNonDiffuse: false, out var cachedRm, rmCap))
                        roadMaskTex = cachedRm;
                    else if (textureParameter.ParameterValue?.Load<UTexture2D>() is { } rmTexObj)
                        roadMaskTex = Cache.TextureCache.GetOrCreate(rmTexObj, rmCap);
                }
                if (roadLineMaskParam is null && (textureParameter.Name?.Equals("Road Line Mask", StringComparison.OrdinalIgnoreCase) ?? false))
                    roadLineMaskParam = textureParameter;
                if (roadLineNormalParam is null && (textureParameter.Name?.Equals("Road Line Normal", StringComparison.OrdinalIgnoreCase) ?? false))
                    roadLineNormalParam = textureParameter;

                if (!matched)
                    fallbackCandidates.Add(textureParameter);
            }

            // Capture explicit Emissive brightness/intensity, RoughnessMin/Max, HT_CrunchVerts & Glass transparency scalars
            foreach (var sp in mic.ScalarParameterValues)
            {
                var spn = sp.Name ?? string.Empty;
                if (spn.Equals("Is Slurp?", StringComparison.OrdinalIgnoreCase) && sp.ParameterValue >= 0.5f)
                    swIsSlurpWater = true;
                else if (topIceOpacity is null && spn.Equals("Top Ice Opacity", StringComparison.OrdinalIgnoreCase))
                    topIceOpacity = Math.Clamp(sp.ParameterValue, 0.1f, 1f);
                if (spn.Equals("Stencil_Value", StringComparison.OrdinalIgnoreCase)
                    || spn.Equals("StencilValue", StringComparison.OrdinalIgnoreCase))
                {
                    hasStencilValueParam = true;
                }
                else if (spn.Equals("HT_CrunchVerts", StringComparison.OrdinalIgnoreCase) && sp.ParameterValue >= 0.99f)
                {
                    isVertexCrunchOrOutline = true;
                }
                else if (roughnessMin is null && (spn.Equals("RoughnessMin", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("SpecRoughnessMin", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("RawRoughnessMin", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("Roughness Min", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("Roughness_Min", StringComparison.OrdinalIgnoreCase)))
                {
                    roughnessMin = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (roughnessMax is null && (spn.Equals("RoughnessMax", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("SpecRoughnessMax", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("RawRoughnessMax", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("Roughness Max", StringComparison.OrdinalIgnoreCase)
                                                  || spn.Equals("Roughness_Max", StringComparison.OrdinalIgnoreCase)))
                {
                    roughnessMax = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (hairAnisoMax is null && spn.Equals("Hair_Anisotropy_Max", StringComparison.OrdinalIgnoreCase))
                {
                    hairAnisoMax = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (hairAnisoMin is null && spn.Equals("Hair_Anisotropy_Min", StringComparison.OrdinalIgnoreCase))
                {
                    hairAnisoMin = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (hairMetallic is null && spn.Equals("Hair_Metallic", StringComparison.OrdinalIgnoreCase))
                {
                    hairMetallic = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (hairSpecMax is null && spn.Equals("Hair_Specular_MAX", StringComparison.OrdinalIgnoreCase))
                {
                    hairSpecMax = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (glassInnerAlpha is null && (spn.Equals("InnerTransparency", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Inner Transparency", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Fresnel Inner Transparency", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Opacity", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("GlassOpacity", StringComparison.OrdinalIgnoreCase)))
                {
                    glassInnerAlpha = Math.Clamp(sp.ParameterValue, 0.05f, 0.95f);
                }
                else if (scalarMetallic is null && (spn.Equals("Metallic", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("Metalness", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("PaintMetallic", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("Chassis_Metallic", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("BodyMetallic", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("RimMetallic", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("GlassMetallic", StringComparison.OrdinalIgnoreCase)
                                                    || spn.Equals("PrimaryMetallic", StringComparison.OrdinalIgnoreCase)))
                {
                    scalarMetallic = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (scalarRoughness is null && (spn.Equals("Roughness", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("PaintRoughness", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Chassis_Roughness", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("BodyRoughness", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("RimRoughness", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("GlassRoughness", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("PrimaryRoughness", StringComparison.OrdinalIgnoreCase)))
                {
                    scalarRoughness = Math.Clamp(sp.ParameterValue, 0.02f, 1f);
                }
                else if (clearCoatWeight is null && (spn.Equals("CC_defaultlayer", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("ClearCoat", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Clear Coat", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("ClearCoatWeight", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Clearcoat Weight", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("Clearcoat Base Weight", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("CoatWeight", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("CarPaint_ClearCoat", StringComparison.OrdinalIgnoreCase)
                                                     || spn.Equals("ClearCoatStrength", StringComparison.OrdinalIgnoreCase)))
                {
                    clearCoatWeight = Math.Clamp(sp.ParameterValue, 0f, 1f);
                }
                else if (clearCoatRoughness is null && (spn.Equals("CCR_defaultlayer", StringComparison.OrdinalIgnoreCase)
                                                        || spn.Equals("ClearCoatRoughness", StringComparison.OrdinalIgnoreCase)
                                                        || spn.Equals("Clear Coat Roughness", StringComparison.OrdinalIgnoreCase)
                                                        || spn.Equals("Clearcoat Roughness", StringComparison.OrdinalIgnoreCase)
                                                        || spn.Equals("Clearcoat Base Roughness", StringComparison.OrdinalIgnoreCase)
                                                        || spn.Equals("CoatRoughness", StringComparison.OrdinalIgnoreCase)))
                {
                    clearCoatRoughness = Math.Clamp(sp.ParameterValue, 0.02f, 0.95f);
                }
            }
            if (emissiveBrightness is null)
            {
                foreach (var sp in mic.ScalarParameterValues)
                {
                    var spn = sp.Name ?? string.Empty;
                    if (spn.Equals("EmissiveBrightness", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("Emissive_Brightness", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("Emissive_Fur_Brightness", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("emissive mult", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("DayMult", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("EmissiveStrength", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("Emissive_Strength", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("EmissiveIntensity", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("Emissive_Intensity", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("EmissiveMultiplier", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("Emissive_Multiplier", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("EmissivePower", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("Emissive_Power", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("EmissiveScale", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("SFX_Emissive_Intensity", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("SelfIllumination", StringComparison.OrdinalIgnoreCase)
                        || spn.Equals("GlowIntensity", StringComparison.OrdinalIgnoreCase))
                    {
                        emissiveBrightness = sp.ParameterValue;
                        break;
                    }
                }
            }

            // Capture UE5 P_FN_Base_2022 SFX_Mask channel selectors (opacity, layer-2 mask, emissive glow) & real EmissiveColor
            foreach (var vp in mic.VectorParameterValues)
            {
                if (vp.ParameterValue is not { } vc) continue;
                var vpn = vp.Name ?? string.Empty;
                static int? PickChannel(FLinearColor c)
                {
                    var maxC = MathF.Max(c.R, MathF.Max(c.G, c.B));
                    if (maxC < 0.25f) return null;
                    if (c.B >= c.R && c.B >= c.G) return 2;
                    if (c.G >= c.R && c.G >= c.B) return 1;
                    return 0;
                }
                if (sfxOpCh1 is null && (vpn.Equals("SFX_OpacityMask_Ch_1", StringComparison.OrdinalIgnoreCase)
                                         || vpn.Equals("SFX_OpacityMask_Ch", StringComparison.OrdinalIgnoreCase)))
                    sfxOpCh1 = PickChannel(vc);
                else if (sfxOpCh2 is null && vpn.Equals("SFX_OpacityMask_Ch_2", StringComparison.OrdinalIgnoreCase))
                    sfxOpCh2 = PickChannel(vc);
                else if (sfxLayer2Ch is null && (vpn.Equals("SFX Layer 2 Mask Ch", StringComparison.OrdinalIgnoreCase)
                                                 || vpn.Equals("SFX_Layer_2_Mask_Ch", StringComparison.OrdinalIgnoreCase)))
                    sfxLayer2Ch = PickChannel(vc);
                else if (sfxEmissiveCh is null && vpn.Equals("SFX_Emissive_Ch", StringComparison.OrdinalIgnoreCase))
                    sfxEmissiveCh = PickChannel(vc);
                else if (EmissiveColor == Vector3.Zero
                         && (vpn.Equals("EmissiveColor", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("Emissive_Color", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("Emissive Color", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("EmissiveTint", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("SFX_Emissive_Tint(Expand)", StringComparison.OrdinalIgnoreCase))
                         && (vc.R > 0.02f || vc.G > 0.02f || vc.B > 0.02f))
                {
                    // Normalize HDR values (e.g. 75,24,10) cleanly into 0..2.2 glow range so ACES keeps crisp color
                    var maxV = MathF.Max(vc.R, MathF.Max(vc.G, vc.B));
                    var scale = maxV > 2.0f ? (1.8f / maxV) : 1.0f;
                    EmissiveColor = new Vector3(
                        Math.Clamp(vc.R * scale, 0f, 2.2f),
                        Math.Clamp(vc.G * scale, 0f, 2.2f),
                        Math.Clamp(vc.B * scale, 0f, 2.2f));
                    if (depth == 1)
                        emissiveColorFromChild = true;
                }
                else if (glassTintVec is null && (vpn.Equals("GlassDiffuse", StringComparison.OrdinalIgnoreCase)
                                                  || vpn.Equals("ColorFront", StringComparison.OrdinalIgnoreCase)
                                                  || vpn.Equals("GlassColor", StringComparison.OrdinalIgnoreCase)
                                                  || vpn.Equals("Mobile Color", StringComparison.OrdinalIgnoreCase)
                                                  || vpn.Equals("TintColor", StringComparison.OrdinalIgnoreCase)))
                {
                    glassTintVec = vc;
                }
                else if (hairBrightVec is null && (vpn.Equals("Paint_Hair_Color_Brightness", StringComparison.OrdinalIgnoreCase)
                                                   || vpn.Equals("Fur_Color_Brightness", StringComparison.OrdinalIgnoreCase)
                                                   || vpn.Equals("HairColor", StringComparison.OrdinalIgnoreCase)
                                                   || vpn.Equals("Hair_Color", StringComparison.OrdinalIgnoreCase)
                                                   || vpn.Equals("HairTint", StringComparison.OrdinalIgnoreCase)))
                {
                    hairBrightVec = vc;
                }
                else if (hairDarkVec is null && (vpn.Equals("Paint_Hair_Color_Darkness", StringComparison.OrdinalIgnoreCase)
                                                 || vpn.Equals("Fur_Color_Darkness", StringComparison.OrdinalIgnoreCase)
                                                 || vpn.Equals("RootColor", StringComparison.OrdinalIgnoreCase)))
                {
                    hairDarkVec = vc;
                }
                else if (hairVarVec is null && vpn.Equals("Hair_Color_Variation", StringComparison.OrdinalIgnoreCase))
                {
                    hairVarVec = vc;
                }
                else if (skinColorVec is null && (vpn.Equals("Skin Boost Color And Exponent", StringComparison.OrdinalIgnoreCase)
                                                  || vpn.Equals("SkinTint", StringComparison.OrdinalIgnoreCase)
                                                  || vpn.Equals("SkinColor", StringComparison.OrdinalIgnoreCase)))
                {
                    skinColorVec = vc;
                }
                else if (taillightColorVec is null && (vpn.Equals("Taillight Color", StringComparison.OrdinalIgnoreCase)
                                                       || vpn.Equals("TaillightColor", StringComparison.OrdinalIgnoreCase)
                                                       || vpn.Equals("TaillightBrakingColor", StringComparison.OrdinalIgnoreCase)
                                                       || vpn.Equals("BrakeLightColor", StringComparison.OrdinalIgnoreCase)
                                                       || vpn.Equals("TailLight_Color", StringComparison.OrdinalIgnoreCase)))
                {
                    taillightColorVec = vc;
                }
                else if (headlightColorVec is null && (vpn.Equals("Headlight Color", StringComparison.OrdinalIgnoreCase)
                                                       || vpn.Equals("HeadlightColor", StringComparison.OrdinalIgnoreCase)
                                                       || vpn.Equals("HeadLight_Color", StringComparison.OrdinalIgnoreCase)))
                {
                    headlightColorVec = vc;
                }
                else if (m4LayerL1Tint is null
                         && (vpn.Equals("L1 Tint Color A", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("L1 Tint Color", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("Basecolor_Tint", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("Dirt Mound Color Mult", StringComparison.OrdinalIgnoreCase))
                         && vc.R >= 0.01f && vc.G >= 0.01f && vc.B >= 0.01f
                         && vc.R <= 2.0f && vc.G <= 2.0f && vc.B <= 2.0f
                         && (vc.R < 0.96f || vc.G < 0.96f || vc.B < 0.96f))
                {
                    m4LayerL1Tint = vc;
                }
                else if (simpleGrassVec is null && (vpn.Equals("SimpleGrassColor_NoBiomeMask", StringComparison.OrdinalIgnoreCase)
                                                    || vpn.Equals("SimpleGrassColor_NoBiomeMask_Mobile", StringComparison.OrdinalIgnoreCase))
                         && (vc.R > 0.002f || vc.G > 0.002f || vc.B > 0.002f))
                {
                    simpleGrassVec = vc;
                }
                else if (iceColorVec is null && (vpn.Equals("Sub Ice Color", StringComparison.OrdinalIgnoreCase)
                                                 || vpn.Equals("Sub Ice Color - Mobile", StringComparison.OrdinalIgnoreCase)
                                                 || vpn.Equals("Ice Deep Color - Mobile", StringComparison.OrdinalIgnoreCase))
                         && (vc.R > 0.01f || vc.G > 0.01f || vc.B > 0.01f))
                {
                    iceColorVec = vc;
                }
                else if (slurpWaterVec is null && (vpn.Equals("Mobile Slurp Color Whitewater", StringComparison.OrdinalIgnoreCase)
                                                   || vpn.Equals("Mobile Slurp Color Light", StringComparison.OrdinalIgnoreCase)
                                                   || vpn.Equals("Mobile Color Light", StringComparison.OrdinalIgnoreCase))
                         && (vc.R > 0.005f || vc.G > 0.005f || vc.B > 0.005f))
                {
                    slurpWaterVec = vc;
                }
                else if (vfxColorMulVec is null && vpn.Equals("ColorMul", StringComparison.OrdinalIgnoreCase)
                         && (vc.R > 0.01f || vc.G > 0.01f || vc.B > 0.01f))
                {
                    vfxColorMulVec = vc;
                }
                else if (cloudAlbedoVec is null && vpn.Equals("Albedo", StringComparison.OrdinalIgnoreCase)
                         && (vc.R > 0.05f || vc.G > 0.05f || vc.B > 0.05f))
                {
                    cloudAlbedoVec = vc;
                }
                else if (rockDetailMultVec is null && vpn.Contains("L2 | Detail - Color - Multiply", StringComparison.OrdinalIgnoreCase)
                         && (vc.R > 0.05f || vc.G > 0.05f || vc.B > 0.05f))
                {
                    rockDetailMultVec = vc;
                }
                else if (rockDetailDetailMultVec is null && vpn.Contains("L2 | Detail - Detail - Color - Multiply", StringComparison.OrdinalIgnoreCase)
                         && (vc.R > 0.05f || vc.G > 0.05f || vc.B > 0.05f))
                {
                    rockDetailDetailMultVec = vc;
                }
                else if (rockBaseMultVec is null && vpn.Contains("L1 | Base - Color - Multiply", StringComparison.OrdinalIgnoreCase)
                         && (vc.R > 0.05f || vc.G > 0.05f || vc.B > 0.05f))
                {
                    rockBaseMultVec = vc;
                }
                else if (rockPrimaryTintVec is null && vpn.Contains("Tinting - Primary Color", StringComparison.OrdinalIgnoreCase)
                         && (vc.R > 0.05f || vc.G > 0.05f || vc.B > 0.05f))
                {
                    rockPrimaryTintVec = vc;
                }
                else if (baseColorMultiplierVec is null
                         && (vpn.Equals("Base Color Multiplier", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("BaseColor Multiplier", StringComparison.OrdinalIgnoreCase)
                             || vpn.Equals("BaseColorMultiplier", StringComparison.OrdinalIgnoreCase))
                         && vc.R >= 0.005f && vc.G >= 0.005f && vc.B >= 0.005f
                         && vc.R <= 2.5f && vc.G <= 2.5f && vc.B <= 2.5f)
                {
                    baseColorMultiplierVec = vc;
                }
            }

            if (!Cache.MaterialCache.TryLoadParentCached(mic.Parent?.ResolvedObject, out var parentMaterial) || parentMaterial is null)
                break;

            current = parentMaterial;
        }

        // Strict emissive gate: disable inherited default emissive textures on standard buildings/walls when EmissiveBrightness <= 0
        // or when no child emissive texture/color/scalar was explicitly activated, or when UE5 Use*Emissive switch is OFF!
        if ((swUseBasicEmissive == false && swUseAdvancedEmissive != true) || swUseEmissive == false)
        {
            if (!sfxEmissiveCh.HasValue)
            {
                Emissive = null;
                EmissiveColor = Vector3.Zero;
            }
        }
        else if (emissiveBrightness is <= 0.02f)
        {
            Emissive = null;
            if (!sfxEmissiveCh.HasValue)
                EmissiveColor = Vector3.Zero;
        }
        else if (Emissive is not null && !emissiveTexFromChild && !emissiveColorFromChild && !(emissiveBrightness > 0.05f))
        {
            Emissive = null;
            if (!sfxEmissiveCh.HasValue)
                EmissiveColor = Vector3.Zero;
        }
        else if (Emissive is null && !sfxEmissiveCh.HasValue && !IsUnlit && !IsAdditive)
        {
            if (Diffuse[0] is null && BaseColorTint == Vector3.One && EmissiveColor != Vector3.Zero)
            {
                // Untextured props driven solely by Emissive color (e.g. M_HugeHotPepper_BirghtCalm_Red)
                var maxEc = MathF.Max(EmissiveColor.X, MathF.Max(EmissiveColor.Y, EmissiveColor.Z));
                var ecScale = maxEc > 1.0f ? (1.0f / maxEc) : 1.0f;
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(EmissiveColor.X * ecScale, 0f, 1f), 1f / 2.2f), 0.05f, 1.0f),
                    Math.Clamp(MathF.Pow(Math.Clamp(EmissiveColor.Y * ecScale, 0f, 1f), 1f / 2.2f), 0.05f, 1.0f),
                    Math.Clamp(MathF.Pow(Math.Clamp(EmissiveColor.Z * ecScale, 0f, 1f), 1f / 2.2f), 0.05f, 1.0f));
            }
            EmissiveColor = Vector3.Zero;
        }
        else if (Emissive is not null && emissiveBrightness is > 0.02f and < 1.0f && EmissiveColor != Vector3.Zero)
        {
            EmissiveColor *= emissiveBrightness.Value;
        }

        Ue5MaterialAnalyzer.MasterMaterialProfile? rootProfile = null;
        if (current is UMaterial rootMat)
        {
            BaseMaterialName = rootMat.Name;
            rootProfile = Ue5MaterialAnalyzer.GetProfile(rootMat);
            isBuildingOrWoodChain |= IsBuildingMasterOrWood(rootMat.Name);
            isVertexCrunchOrOutline |= IsHiddenVertexCrunchOrOutlineName(rootMat.Name);
            isCharacterGlass |= IsCharacterGlassMasterName(rootMat.Name);
            isFurMaterial |= rootMat.Name.Contains("FurParent", StringComparison.OrdinalIgnoreCase)
                             || rootMat.Name.Contains("M_Companion_Fur", StringComparison.OrdinalIgnoreCase);
            isHairShader |= rootMat.Name.Contains("M_FN_Character_Hair_MASTER", StringComparison.OrdinalIgnoreCase)
                            || rootMat.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase);
            isHairParent2023 |= rootMat.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase)
                                || rootMat.Name.Contains("MI_HairParent", StringComparison.OrdinalIgnoreCase);
            isHairOrFur |= isFurMaterial || rootMat.Name.Contains("M_HairParent", StringComparison.OrdinalIgnoreCase);
            nameIndicatesMasked |= MatchesAnyKeyword(rootMat.Name, MaskedMaterialKeywords);
            nameIndicatesImpostor |= MatchesAnyKeyword(rootMat.Name, ImpostorMaterialKeywords);
            nameIndicatesShadowProxy |= MatchesAnyKeyword(rootMat.Name, ShadowProxyKeywords);
            nameIndicatesFoliage |= MatchesAnyKeyword(rootMat.Name, FoliageParentKeywords);
            nameIndicatesTerrainRock |= IsLargeTerrainCliffKeyword(rootMat.Name);
            nameIndicatesMossyCover |= rootMat.Name.Contains("M_Turtle_BaseMat", StringComparison.OrdinalIgnoreCase)
                                       && !materialInstance.Name.Contains("Head", StringComparison.OrdinalIgnoreCase)
                                       && !materialInstance.Name.Contains("Eye", StringComparison.OrdinalIgnoreCase);
            nameIndicatesWater |= IsWaterSurfaceMaterialName(rootMat.Name);
            isVehicleGlass |= rootMat.Name.Contains("M_Glass_Base", StringComparison.OrdinalIgnoreCase)
                              || rootMat.Name.Contains("Vehicle_Glass", StringComparison.OrdinalIgnoreCase);
            isVehicleLens |= rootMat.Name.Contains("Vehicle_Lenses", StringComparison.OrdinalIgnoreCase);
            isVehicleTrim |= rootMat.Name.Contains("Vehicle_Trim", StringComparison.OrdinalIgnoreCase);
            isVehicleCarbon |= rootMat.Name.Contains("M_CarbonFiber", StringComparison.OrdinalIgnoreCase);
            isVehicleBody |= rootMat.Name.Contains("Vehicle_Body", StringComparison.OrdinalIgnoreCase);
            isVehicleWheel |= rootMat.Name.Contains("Vehicle_Wheel", StringComparison.OrdinalIgnoreCase)
                              || rootMat.Name.Contains("Vehicle_Tire", StringComparison.OrdinalIgnoreCase);
            isValetMaster |= rootMat.Name.Contains("Valet_Master", StringComparison.OrdinalIgnoreCase)
                             || rootMat.Name.Contains("M_FN_Valet", StringComparison.OrdinalIgnoreCase);
            isVehicleChassis |= rootMat.Name.Contains("Vehicle_Chassis", StringComparison.OrdinalIgnoreCase);
            isVehicleInterior |= rootMat.Name.Contains("Vehicle_Interior", StringComparison.OrdinalIgnoreCase);
            if (isValetMaster && HasRealSpecularMap && SpecularMaskLayout == 0)
                SpecularMaskLayout = 5;
            var hasInstanceShadingOverride = resolvedShadingModel.HasValue;
            resolvedBlendMode ??= rootProfile.BlendMode;
            resolvedShadingModel ??= rootProfile.ShadingModel;
            resolvedTwoSided ??= rootProfile.TwoSided;
            resolvedClipValue ??= rootProfile.OpacityMaskClipValue;

            IsUnlit = hasInstanceShadingOverride
                ? (resolvedShadingModel == EMaterialShadingModel.MSM_Unlit)
                : rootProfile.IsUnlit;
            IsTwoSidedFoliage = resolvedShadingModel == EMaterialShadingModel.MSM_TwoSidedFoliage
                                || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile.IsTwoSidedFoliage);
            if (resolvedShadingModel == EMaterialShadingModel.MSM_Hair
                || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile.IsHair))
                isHairOrFur = true;
            if (resolvedClipValue is > 0.01f and < 0.99f)
                AlphaCutoff = Math.Max(AlphaCutoff, resolvedClipValue.Value);

            if (OpacityMask is null && deferredBlendMaskParam is { } pendingMask
                && !isOpaqueBarkOrTrunk
                && (resolvedBlendMode is EBlendMode.BLEND_Masked or EBlendMode.BLEND_Translucent
                    || IsTwoSidedFoliage
                    || nameIndicatesMasked
                    || nameIndicatesFoliage))
            {
                var pMaskPath = pendingMask.ParameterValue?.ResolvedObject?.GetPathName();
                var pMaskCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(pendingMask.Name);
                if (Cache.TextureCache.TryGetOrCreateByPath(pMaskPath, rejectNonDiffuse: false, out var cachedPendingMask, pMaskCap))
                    OpacityMask = cachedPendingMask;
                else if (pendingMask.ParameterValue?.Load<UTexture2D>() is { } pendingMaskTex)
                    OpacityMask = Cache.TextureCache.GetOrCreate(pendingMaskTex, pMaskCap);
            }

            // Promote layer-2 diffuse (e.g. MI_Vega_Rock_PARENT Diffuse_Texture_2) before root fallback
            if ((Diffuse[0] is null || IsPlaceholderBaseTextureName(DiffuseTexName)) && Diffuse[1] is not null)
            {
                Diffuse[0] = Diffuse[1];
                Diffuse[1] = null;
                if (Normals[0] is null && Normals[1] is not null)
                {
                    Normals[0] = Normals[1];
                    Normals[1] = null;
                }
                if (SpecularMasks[0] is null && SpecularMasks[1] is not null)
                {
                    SpecularMasks[0] = SpecularMasks[1];
                    SpecularMasks[1] = null;
                }
            }

            // Detect authentic UE5 CustomPrimitiveData vector consumption directly from root UMaterial.CachedExpressionData
            if (rootMat.CachedExpressionData is { } ced
                && ced.TryGetValue(out int[] vecPrimIndices, "VectorPrimitiveDataIndexValues")
                && vecPrimIndices is { Length: > 0 })
            {
                for (var vi = 0; vi < vecPrimIndices.Length; vi++)
                {
                    if (vecPrimIndices[vi] >= 0)
                    {
                        AcceptsCustomPrimitiveColor = true;
                        ExplicitlyUsesPrimitiveData = true;
                        break;
                    }
                }
            }

            // Extract Road Line Mask / Normal / asphalt colors when defined only on root UMaterial (e.g. M_Vega_Roads_Base)
            if (roadLineMaskParam is null
                && (rootMat.Name.Contains("Road", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Road", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("TwoLane", StringComparison.OrdinalIgnoreCase)))
            {
                var rMp = new CMaterialParams2();
                rootMat.GetParams(rMp, EMaterialDepth.AllLayersNoRef);
                foreach (var kv in rMp.Textures)
                {
                    if (kv.Value is not UTexture2D rUt) continue;
                    if (rootRoadLineMaskUt is null && kv.Key.Equals("Road Line Mask", StringComparison.OrdinalIgnoreCase))
                        rootRoadLineMaskUt = rUt;
                    else if (rootRoadLineNormalUt is null && kv.Key.Equals("Road Line Normal", StringComparison.OrdinalIgnoreCase))
                        rootRoadLineNormalUt = rUt;
                }
                foreach (var kv in rMp.Colors)
                {
                    if (roadCenterLineCol is null && kv.Key.Equals("CenterLine", StringComparison.OrdinalIgnoreCase)) roadCenterLineCol = kv.Value;
                    else if (roadEdgeLineCol is null && kv.Key.Equals("EdgeLine", StringComparison.OrdinalIgnoreCase)) roadEdgeLineCol = kv.Value;
                    else if (roadAsphaltCol1 is null && kv.Key.Equals("Mobile Asphalt Color 1", StringComparison.OrdinalIgnoreCase)) roadAsphaltCol1 = kv.Value;
                    else if (roadAsphaltCol2 is null && kv.Key.Equals("Mobile Asphalt Color 2", StringComparison.OrdinalIgnoreCase)) roadAsphaltCol2 = kv.Value;
                }
            }

            // If MI chain had no diffuse texture, pull real default textures directly via UE5 AllLayersNoRef
            // across BOTH the MIC hierarchy (e.g. MI_MegaWall_Blocks_B_NoRVT, M_DirtPath_Vega, MI_CozyTea_Street_A_A)
            // and the root UMaterial.CachedExpressionData (placeholder textures are filtered inside ApplyBaseMaterialParams).
            if (Diffuse[0] is null
                && !isExplicitBiomeGrass
                && !nameIndicatesWater
                && !isVehicleGlass
                && !isVehicleLens
                && !isVehicleTrim
                && !isVehicleCarbon
                && !isVehicleBody
                && !isArchWindowGlass)
            {
                ApplyBaseMaterialParams(materialInstance, applyFallbackColor: false);
                if (Diffuse[0] is null)
                    ApplyBaseMaterialParams(rootMat, applyFallbackColor: false);
            }
        }

        IsOpaqueBarkOrTrunk = isOpaqueBarkOrTrunk;
        HasSfxTint = swSfxTint == true;
        IsTwoSided = (resolvedTwoSided == true) || isHairOrFur;
        if (roughnessMin.HasValue) RoughnessMin = roughnessMin.Value;
        if (roughnessMax.HasValue) RoughnessMax = Math.Max(roughnessMax.Value, RoughnessMin);
        SwizzleRoughnessToGreen = (swSwizzleRoughness == true)
                                  || (swUseSrm == true)
                                  || (SpecularMaskLayout == 0 && swSwizzleRoughness != false && (specMatchedBySrmTex || (!isBuildingOrWoodChain && specMatchedBySrmParam)));
        DisableSkinShader = (swDisableSkin == true) || (swUseSkin == false);
        if (!DisableSkinShader && skinColorVec is { } scv && (scv.R > 0.005f || scv.G > 0.005f || scv.B > 0.005f))
        {
            SkinColor = new Vector4(
                Math.Clamp(scv.R, 0.01f, 2.0f),
                Math.Clamp(scv.G, 0.01f, 2.0f),
                Math.Clamp(scv.B, 0.01f, 2.0f),
                scv.A > 0.05f ? Math.Clamp(scv.A, 0.25f, 12.0f) : 1.0f);
        }

        ScalarMetallic = scalarMetallic ?? -1f;
        ScalarRoughness = scalarRoughness ?? -1f;
        var isCompanionMaterial = materialInstance.Name.Contains("Companion", StringComparison.OrdinalIgnoreCase)
                                  || BaseMaterialName.Contains("Companion", StringComparison.OrdinalIgnoreCase);
        var isClearCoatShadingModel = (resolvedShadingModel == EMaterialShadingModel.MSM_ClearCoat
                                       || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile?.IsClearCoat == true))
                                      && !isCompanionMaterial;
        ClearCoatWeight = clearCoatWeight ?? (swUseClearCoat == true || (isClearCoatShadingModel && swUseClearCoat != false) ? 0.85f : 0f);
        ClearCoatRoughness = Math.Clamp(clearCoatRoughness ?? 0.08f, 0.02f, 0.95f);
        ShadingModelId = ResolveShadingModelId(resolvedShadingModel, rootProfile, isHairShader && !isFurMaterial, isFurMaterial, isCompanionMaterial, ClearCoatWeight);
        if (ShadingModelId == ShadingModelHair)
        {
            // M_HairParent_2023* packs Marschner strand roughness multipliers (e.g. Roughness Min=0.9, Max=1.3),
            // which would clamp opaque GGX roughness to [0.9..1.0] and erase strand sheen; keep raw SRM/SMR roughness.
            if (isHairParent2023 || hairAnisoMax.HasValue || hairAnisoMin.HasValue || RoughnessMin >= 0.75f)
            {
                RoughnessMin = 0f;
                RoughnessMax = 1f;
            }
            // Repurpose unused ClearCoatWeight/ClearCoatRoughness slots on Hair materials to carry real cooked UE5 hair parameters:
            //   .z = Hair_Anisotropy_Max * Hair_Specular_MAX scale (0.0 on classic M_FN_Character_Hair_MASTER, e.g. 0.8 on Madison, 0.5 on Redway Ruby)
            //   .w = Hair_Metallic       (0.0 on classic M_FN_Character_Hair_MASTER, e.g. 0.4 on M_HairParent_2023*)
            var rawAniso = Math.Clamp(hairAnisoMax ?? hairAnisoMin ?? (isHairParent2023 ? 0.60f : 0f), 0f, 1f);
            var specScale = hairSpecMax.HasValue ? Math.Clamp(hairSpecMax.Value / 0.50f, 0.35f, 1.0f) : 1.0f;
            ClearCoatWeight = rawAniso * specScale;
            ClearCoatRoughness = Math.Clamp(hairMetallic ?? (isHairParent2023 ? 0.45f : 0f), 0f, 1f);
        }

        // Specular fallback pass for vehicles/props using packed ORM/MRO/ARM/RMA/_S textures under non-standard param names
        if (!HasRealSpecularMap && SpecularMasks[0] is null)
        {
            foreach (var candidate in fallbackCandidates)
            {
                var pName = candidate.Name ?? string.Empty;
                var candTexName = candidate.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                if (string.IsNullOrEmpty(candTexName)) continue;
                if (pName.Contains("Normal", StringComparison.OrdinalIgnoreCase)
                    || candTexName.EndsWith("_N", StringComparison.OrdinalIgnoreCase)
                    || candTexName.Contains("_N_", StringComparison.OrdinalIgnoreCase)
                    || candTexName.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase))
                    continue;
                static bool HasPackedToken(string s, string token)
                {
                    if (string.IsNullOrEmpty(s)) return false;
                    var idx = 0;
                    while ((idx = s.IndexOf(token, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                    {
                        var beforeOk = idx == 0 || !char.IsLetter(s[idx - 1]);
                        var afterIdx = idx + token.Length;
                        var afterOk = afterIdx >= s.Length || !char.IsLetter(s[afterIdx]);
                        if (beforeOk && afterOk) return true;
                        idx += token.Length;
                    }
                    return false;
                }
                var isSpecByTex = candTexName.EndsWith("_ORM", StringComparison.OrdinalIgnoreCase)
                                  || candTexName.Contains("_ORM_", StringComparison.OrdinalIgnoreCase)
                                  || candTexName.EndsWith("_MRO", StringComparison.OrdinalIgnoreCase)
                                  || candTexName.Contains("_MRO_", StringComparison.OrdinalIgnoreCase)
                                  || HasPackedToken(candTexName, "MRA")
                                  || HasPackedToken(candTexName, "ARM")
                                  || HasPackedToken(candTexName, "RMA")
                                  || candTexName.EndsWith("_SMR", StringComparison.OrdinalIgnoreCase)
                                  || candTexName.EndsWith("_SRM", StringComparison.OrdinalIgnoreCase)
                                  || candTexName.EndsWith("_S", StringComparison.OrdinalIgnoreCase);
                var isSpecByParam = HasPackedToken(pName, "ORM")
                                    || HasPackedToken(pName, "MRO")
                                    || HasPackedToken(pName, "MRA")
                                    || HasPackedToken(pName, "RMA")
                                    || HasPackedToken(pName, "ARM")
                                    || pName.Contains("MetallicRoughness", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("RoughnessMetallic", StringComparison.OrdinalIgnoreCase)
                                    || pName.Contains("SpecMask", StringComparison.OrdinalIgnoreCase)
                                    || HasPackedToken(pName, "PBR");
                if (!isSpecByTex && !isSpecByParam) continue;

                var candPath = candidate.ParameterValue?.ResolvedObject?.GetPathName();
                var candCap = Cache.TextureCache.ResolveNonDiffuseMaxSize(candidate.Name);
                Texture2D? loadedSpec = null;
                if (Cache.TextureCache.TryGetOrCreateByPath(candPath, rejectNonDiffuse: false, out var cachedSpec, candCap))
                    loadedSpec = cachedSpec;
                else if (candidate.ParameterValue?.Load<UTexture2D>() is { } specObj)
                    loadedSpec = Cache.TextureCache.GetOrCreate(specObj, candCap);
                if (loadedSpec is null) continue;

                SpecularMasks[0] = loadedSpec;
                SpecularTexName = candTexName;
                HasRealSpecularMap = true;
                if (HasPackedToken(candTexName, "ORM") || HasPackedToken(candTexName, "ARM")
                    || HasPackedToken(pName, "ORM") || HasPackedToken(pName, "ARM"))
                    SpecularMaskLayout = 1;
                else if (HasPackedToken(candTexName, "MRO") || HasPackedToken(candTexName, "MRA")
                         || HasPackedToken(pName, "MRO") || HasPackedToken(pName, "MRA"))
                    SpecularMaskLayout = 2;
                else if (HasPackedToken(candTexName, "RMA") || HasPackedToken(pName, "RMA"))
                    SpecularMaskLayout = 6;
                else if (HasPackedToken(candTexName, "SRM") || HasPackedToken(pName, "SRM"))
                    SwizzleRoughnessToGreen = true;
                else if (isValetMaster)
                    SpecularMaskLayout = 5;
                break;
            }
        }

        // Reject bogus diffuse-as-specular assignments (e.g. Epic's M_VegaVistaMountain_Prop2 / tripo_mat_* binding tripo_image_*_0 to PM_SpecularMasks)
        var isVistaTripoMat = BaseMaterialName.Contains("VegaVistaMountain", StringComparison.OrdinalIgnoreCase)
                              || materialInstance.Name.Contains("tripo_mat_", StringComparison.OrdinalIgnoreCase)
                              || BaseMaterialName.Contains("VistaMountain", StringComparison.OrdinalIgnoreCase);
        if (SpecularMasks[0] is { } sp0 && Diffuse[0] is { } df0
            && !string.IsNullOrEmpty(sp0.AssetPath)
            && string.Equals(sp0.AssetPath, df0.AssetPath, StringComparison.OrdinalIgnoreCase))
        {
            for (var si = 0; si < SpecularMasks.Length; si++)
                SpecularMasks[si] = null;
            HasRealSpecularMap = false;
            SpecularTexName = string.Empty;
            SpecularMaskLayout = 0;
        }
        if (isVistaTripoMat)
        {
            IsMatteNaturalSurface = true;
            ScalarMetallic = 0.0f;
            ScalarRoughness = 0.85f;
        }

        if (!HasRealSpecularMap)
        {
            if (isVehicleBody)
            {
                if (ScalarMetallic < 0f) ScalarMetallic = 0.65f;
                if (ScalarRoughness < 0f) ScalarRoughness = 0.18f;
                if (ClearCoatWeight <= 0.01f) { ClearCoatWeight = 0.90f; ClearCoatRoughness = 0.06f; }
            }
            else if (isVehicleChassis)
            {
                if (ScalarMetallic < 0f) ScalarMetallic = 0.42f;
                if (ScalarRoughness < 0f) ScalarRoughness = 0.28f;
            }
            else if (isVehicleInterior)
            {
                if (ScalarMetallic < 0f) ScalarMetallic = 0.08f;
                if (ScalarRoughness < 0f) ScalarRoughness = 0.48f;
            }
            else if (isVehicleCarbon)
            {
                if (ScalarMetallic < 0f) ScalarMetallic = 0.15f;
                if (ScalarRoughness < 0f) ScalarRoughness = 0.28f;
                if (ClearCoatWeight <= 0.01f) { ClearCoatWeight = 0.55f; ClearCoatRoughness = 0.10f; }
            }
            else if (isVehicleWheel)
            {
                var isTire = materialInstance.Name.Contains("Tire", StringComparison.OrdinalIgnoreCase)
                             || materialInstance.Name.Contains("Rubber", StringComparison.OrdinalIgnoreCase)
                             || materialInstance.Name.Contains("Tread", StringComparison.OrdinalIgnoreCase);
                if (isTire)
                {
                    ScalarMetallic = 0f;
                    ScalarRoughness = 0.84f;
                }
                else
                {
                    if (ScalarMetallic < 0f) ScalarMetallic = 0.85f;
                    if (ScalarRoughness < 0f) ScalarRoughness = 0.22f;
                }
            }
            else if (isVehicleTrim)
            {
                if (ScalarMetallic < 0f) ScalarMetallic = 0.14f;
                if (ScalarRoughness < 0f) ScalarRoughness = 0.42f;
            }
        }
        else if (isVehicleBody && ClearCoatWeight <= 0.01f)
        {
            ClearCoatWeight = 0.75f;
            ClearCoatRoughness = 0.07f;
        }

        if (isValetMaster && Emissive is null && valetLightsTex is not null)
        {
            Emissive = valetLightsTex;
            if (EmissiveColor == Vector3.Zero)
            {
                var lc = (materialInstance.Name.Contains("Tail", StringComparison.OrdinalIgnoreCase) || materialInstance.Name.Contains("Brake", StringComparison.OrdinalIgnoreCase))
                    ? (taillightColorVec ?? new FLinearColor(1.2f, 0.04f, 0.02f, 1f))
                    : (headlightColorVec ?? new FLinearColor(1.0f, 0.95f, 0.88f, 1f));
                EmissiveColor = new Vector3(Math.Clamp(lc.R, 0f, 2.2f), Math.Clamp(lc.G, 0f, 2.2f), Math.Clamp(lc.B, 0f, 2.2f));
            }
        }
        else if (isVehicleLight && EmissiveColor == Vector3.Zero)
        {
            var lc = (materialInstance.Name.Contains("Tail", StringComparison.OrdinalIgnoreCase) || materialInstance.Name.Contains("Brake", StringComparison.OrdinalIgnoreCase))
                ? taillightColorVec
                : headlightColorVec;
            if (lc is { } vlc && (vlc.R > 0.02f || vlc.G > 0.02f || vlc.B > 0.02f))
                EmissiveColor = new Vector3(Math.Clamp(vlc.R, 0f, 2.2f), Math.Clamp(vlc.G, 0f, 2.2f), Math.Clamp(vlc.B, 0f, 2.2f));
        }

        IsVehicleLightMask = (isVehicleChassis && Emissive is not null && EmissiveColor == Vector3.Zero)
                             || (isValetMaster && Emissive is not null);

        if (!IsTranslucent && !IsAdditive && !IsVolumetricOverlay
            && (isVehicleBody || isVehicleChassis || isVehicleInterior || isVehicleCarbon || isVehicleTrim || isVehicleWheel))
        {
            IsUnlit = false;
        }

        // Apply authentic UE5 StaticSwitchParameters for cliff/rock RVT blending & top-surface grass suppression
        if (swUseRvt == false)
            nameIndicatesNoRvt = true;
        else if (swUseRvt == true && (isRockOrCliff || nameIndicatesTerrainRock) && !isBuildingOrWoodChain)
            nameIndicatesTerrainRock = true;

        IsImpostor = nameIndicatesImpostor;
        if (IsImpostor || (IsTwoSidedFoliage && !isOpaqueBarkOrTrunk && OpacityMask is not null))
        {
            IsMasked = true;
            IsTranslucent = false;
        }
        IsShadowProxy = nameIndicatesShadowProxy
                        || isVertexCrunchOrOutline
                        || (swCrunchVerts == true)
                        || isUnmaskedCanopyProxy
                        || materialInstance.Name.Contains("OpaqueCanopy", StringComparison.OrdinalIgnoreCase)
                        || (instanceEndsWithOpaque && nameIndicatesFoliage && !isOpaqueBarkOrTrunk);
        IsMossyCover = nameIndicatesMossyCover && !isOpaqueBarkOrTrunk && !nameIndicatesFoliage;
        IsTerrainRock = nameIndicatesTerrainRock && !isBuildingOrWoodChain && !IsMossyCover && !nameIndicatesNoRvt && !isOpaqueBarkOrTrunk && !nameIndicatesFoliage;
        IsPropRock = !IsTerrainRock && !isBuildingOrWoodChain && !IsMossyCover && (isRockOrCliff || isPropRock) && !isOpaqueBarkOrTrunk && !nameIndicatesFoliage && !nameIndicatesWater;
        HasTopSnow = (swTopSnow == true)
                     || materialInstance.Name.Contains("SnowTop", StringComparison.OrdinalIgnoreCase)
                     || materialInstance.Name.Contains("Rock_Snow", StringComparison.OrdinalIgnoreCase);
        SuppressRvtGrass = (swTopSand == true)
                           || (swUseBlackSandTop == true)
                           || (swTopGravel == true)
                           || (swTopSnow == true)
                           || (swUseRvt == false && swTopGrass != true)
                           || materialInstance.Name.Contains("BlackSand", StringComparison.OrdinalIgnoreCase)
                           || materialInstance.Name.Contains("SandTop", StringComparison.OrdinalIgnoreCase)
                           || materialInstance.Name.Contains("GravelTop", StringComparison.OrdinalIgnoreCase)
                           || materialInstance.Name.Contains("SnowTop", StringComparison.OrdinalIgnoreCase)
                           || materialInstance.Name.Contains("NoRVT", StringComparison.OrdinalIgnoreCase);
        var isCharacterAsset = materialInstance.GetPathName().Contains("/Characters/", StringComparison.OrdinalIgnoreCase);
        IsWaterSurface = nameIndicatesWater && !isCharacterAsset;
        // Classify rough organic / matte architectural surfaces (tree bark, trunks, roots, wood, stone/cobble/concrete floors, plaster, dirt)
        // so rim light & grazing Fresnel stay grounded and natural instead of plastic-shiny (while keeping cars, metal, glass, wet/marble glossy!)
        var srcName = materialInstance.Name;
        var isExplicitGlossy = isVehicleBody || isVehicleGlass || isVehicleLens || isVehicleTrim || isVehicleCarbon || isVehicleWheel
                               || nameIndicatesWater
                               || srcName.Contains("Metal", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Chrome", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Marble", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Puddle", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Wet", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Gloss", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Polished", StringComparison.OrdinalIgnoreCase)
                               || MatchesWholeToken(srcName, "Ice")
                               || srcName.Contains("Gold", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Brass", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Copper", StringComparison.OrdinalIgnoreCase)
                               || srcName.Contains("Neon", StringComparison.OrdinalIgnoreCase);
        IsMatteNaturalSurface = !isExplicitGlossy && (
            isOpaqueBarkOrTrunk
            || IsMossyCover
            || IsTerrainRock
            || IsPropRock
            || isGroundScatterOrGravel
            || srcName.Contains("Bark", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Trunk", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Root", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Wood", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Plank", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Timber", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Floor", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Cobble", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Concrete", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Road", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Plaster", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Stucco", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Brick", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Stone", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Mud", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Sand", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Thatch", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Straw", StringComparison.OrdinalIgnoreCase)
            || srcName.Contains("Bamboo", StringComparison.OrdinalIgnoreCase));
        // Apply authentic UE5 M_Rocks_PARENT_* color multipliers (e.g. MI_Vega_Cliff_Baked_SlurpMask L2 Multiply = 2.3x,
        // MI_Vega_Rock_PARENT L2=1.30x * DetailDetail=1.80x * Primary=0.61 -> prevents dark brown-purple rocks!)
        if ((isRockOrCliff || BaseMaterialName.Contains("Rocks_PARENT", StringComparison.OrdinalIgnoreCase))
            && BaseColorTint == Vector3.One
            && (rockDetailMultVec.HasValue || rockDetailDetailMultVec.HasValue || rockBaseMultVec.HasValue || rockPrimaryTintVec.HasValue))
        {
            var mR = (rockDetailMultVec?.R ?? rockBaseMultVec?.R ?? 1f) * (rockDetailDetailMultVec?.R ?? 1f) * (rockPrimaryTintVec?.R ?? 1f);
            var mG = (rockDetailMultVec?.G ?? rockBaseMultVec?.G ?? 1f) * (rockDetailDetailMultVec?.G ?? 1f) * (rockPrimaryTintVec?.G ?? 1f);
            var mB = (rockDetailMultVec?.B ?? rockBaseMultVec?.B ?? 1f) * (rockDetailDetailMultVec?.B ?? 1f) * (rockPrimaryTintVec?.B ?? 1f);
            // Convert linear multiplier to sRGB space for diffuseSample * uBaseColorTint (clamped to avoid snow/rock blowout)
            var sR = Math.Clamp(MathF.Pow(Math.Clamp(mR, 0.25f, 3.0f), 1f / 2.2f), 0.72f, 1.55f);
            var sG = Math.Clamp(MathF.Pow(Math.Clamp(mG, 0.25f, 3.0f), 1f / 2.2f), 0.72f, 1.55f);
            var sB = Math.Clamp(MathF.Pow(Math.Clamp(mB, 0.25f, 3.0f), 1f / 2.2f), 0.72f, 1.55f);
            if (MathF.Abs(sR - 1f) > 0.02f || MathF.Abs(sG - 1f) > 0.02f || MathF.Abs(sB - 1f) > 0.02f)
                BaseColorTint = new Vector3(sR, sG, sB);
        }

        if (IsWaterSurface)
        {
            IsTranslucent = true;
            if (slurpWaterVec is { } swv)
            {
                // Apply authentic game waterfall/Slurp tint (e.g. MI_NewWaterfallMat_Rewrite_SlurpFalls cyan vs standard river blue)
                var maxSw = MathF.Max(swv.R, MathF.Max(swv.G, swv.B));
                var swScale = maxSw > 1.0f ? (1.0f / maxSw) : 1.0f;
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(swv.R * swScale, 0.002f, 1f), 1f / 2.2f), 0.06f, 0.96f),
                    Math.Clamp(MathF.Pow(Math.Clamp(swv.G * swScale, 0.002f, 1f), 1f / 2.2f), 0.14f, 0.98f),
                    Math.Clamp(MathF.Pow(Math.Clamp(swv.B * swScale, 0.002f, 1f), 1f / 2.2f), 0.22f, 1.00f));
            }
            else
            {
                BaseColorTint = swIsSlurpWater == true
                    ? new Vector3(0.08f, 0.72f, 0.86f)
                    : new Vector3(0.10f, 0.56f, 0.74f);
            }
        }
        else if (materialInstance.Name.Contains("FrozenLake", StringComparison.OrdinalIgnoreCase)
                 || (BaseMaterialName.Contains("FrozenLake", StringComparison.OrdinalIgnoreCase)))
        {
            isFrozenLakeMat = true;
            // Authentic cracked glacial ice tint from real Sub Ice Color / Surface Cracks (MI_Vega_FrozenLake_A_A)
            if (iceColorVec is { } icv)
            {
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(icv.R, 0.01f, 1f), 1f / 2.2f), 0.18f, 0.95f),
                    Math.Clamp(MathF.Pow(Math.Clamp(icv.G, 0.01f, 1f), 1f / 2.2f), 0.42f, 0.98f),
                    Math.Clamp(MathF.Pow(Math.Clamp(icv.B, 0.01f, 1f), 1f / 2.2f), 0.55f, 1.00f));
            }
            else
            {
                BaseColorTint = new Vector3(0.36f, 0.68f, 0.80f);
            }
            ScalarRoughness = 0.14f;
            if (topIceOpacity.HasValue) AlphaCutoff = Math.Clamp(topIceOpacity.Value, 0.45f, 0.92f);
        }
        else if (materialInstance.Name.Contains("LowCloudUnderFog", StringComparison.OrdinalIgnoreCase))
        {
            // Real UE5 M_LowCloudUnderFog has BlendMode=BLEND_Opaque TwoSided=True:
            // keep it opaque so you can NEVER see through the bottom of the cloud sea!
            IsTranslucent = false;
            IsMasked = false;
            IsTwoSided = true;
            IsUnlit = true;
            IsVfxMaterial = true;
            BaseColorTint = new Vector3(0.90f, 0.94f, 0.98f);
        }
        else if (materialInstance.Name.Contains("LowCloudCover", StringComparison.OrdinalIgnoreCase)
                 || materialInstance.Name.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase))
        {
            // ContinentalClouds_v2 meshes often omit BlendMode=Translucent in MIC metadata; route to translucent cloud-sea shader!
            IsTranslucent = true;
            IsMasked = false;
            IsVfxMaterial = true;
            if (cloudAlbedoVec is { } cav)
            {
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(cav.R, 0.05f, 1f), 1f / 2.2f), 0.55f, 1.0f),
                    Math.Clamp(MathF.Pow(Math.Clamp(cav.G, 0.05f, 1f), 1f / 2.2f), 0.55f, 1.0f),
                    Math.Clamp(MathF.Pow(Math.Clamp(cav.B, 0.05f, 1f), 1f / 2.2f), 0.55f, 1.0f));
            }
            // NOTE: Do NOT bind T_LowCloud_Billows_Mobile (PF_BC5 2-channel XY slope/normal map) as Diffuse[0];
            // shader_mdi.frag synthesizes clean multi-octave cloud billows with atmBillowShape/atmCloudFbm!
        }
        else if (isVehicleLens)
        {
            // Automotive headlight & taillight glass covers (MI_Glass_Lenses / MAT_Vehicle_Lenses_v2): crystal-clear reflective lens glass!
            IsTranslucent = true;
            IsMasked = false;
            BaseColorTint = new Vector3(0.72f, 0.76f, 0.82f);
            AlphaCutoff = 0.16f;
        }
        else if (isVehicleGlass)
        {
            // Automotive windows (M_Glass_Base / MI_Glass_DarkTint / MI_Glass_Transparent / MI_Glass_Opaque):
            // Render as glossy smoked automotive glass (AlphaCutoff carries base glass opacity for shader.frag!).
            IsTranslucent = true;
            IsMasked = false;
            if (materialInstance.Name.Contains("Transparent", StringComparison.OrdinalIgnoreCase))
            {
                BaseColorTint = new Vector3(0.14f, 0.19f, 0.24f);
                AlphaCutoff = 0.28f;
            }
            else if (materialInstance.Name.Contains("Opaque", StringComparison.OrdinalIgnoreCase))
            {
                BaseColorTint = new Vector3(0.05f, 0.06f, 0.08f);
                AlphaCutoff = 0.80f;
            }
            else
            {
                // DarkTint / standard tinted car windshield & side windows
                BaseColorTint = new Vector3(0.07f, 0.09f, 0.12f);
                AlphaCutoff = 0.54f;
            }
        }
        else if (isArchWindowGlass)
        {
            // Architectural building window panes (MI_BreakableGlass_XLCity, WindowGlass, Storefront_Glass):
            // Read real game tint (e.g. Mobile Color=(0.151,0.237,0.286) -> sRGB (0.42,0.52,0.57)) as calm subtle blue-grey,
            // never blinding white.
            IsArchWindowGlass = true;
            IsTranslucent = true;
            IsMasked = false;
            Diffuse[0] = null;
            if (glassTintVec is { } gtArch && (gtArch.R > 0.005f || gtArch.G > 0.005f || gtArch.B > 0.005f))
            {
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(gtArch.R, 0.005f, 1.0f), 1f / 2.2f), 0.14f, 0.56f),
                    Math.Clamp(MathF.Pow(Math.Clamp(gtArch.G, 0.005f, 1.0f), 1f / 2.2f), 0.20f, 0.64f),
                    Math.Clamp(MathF.Pow(Math.Clamp(gtArch.B, 0.005f, 1.0f), 1f / 2.2f), 0.24f, 0.72f));
            }
            else
            {
                BaseColorTint = new Vector3(0.36f, 0.48f, 0.58f);
            }
            AlphaCutoff = 0.34f;
        }
        else if (isCharacterGlass || (resolvedBlendMode is EBlendMode.BLEND_Translucent && (srcName.Contains("Glass", StringComparison.OrdinalIgnoreCase) || srcName.Contains("Lens", StringComparison.OrdinalIgnoreCase) || srcName.Contains("Visor", StringComparison.OrdinalIgnoreCase) || srcName.Contains("Goggle", StringComparison.OrdinalIgnoreCase) || srcName.Contains("Eyewear", StringComparison.OrdinalIgnoreCase) || srcName.Contains("Sunglass", StringComparison.OrdinalIgnoreCase))))
        {
            IsTranslucent = true;
            IsMasked = false;
            IsAdditive = false;
            AlphaCutoff = glassInnerAlpha.HasValue ? Math.Clamp(glassInnerAlpha.Value, 0.14f, 0.88f) : 0.28f;
            if (Diffuse[0] is null or { Width: <= 32, Height: <= 32 } && glassTintVec is { } gtv)
            {
                Diffuse[0] = null;
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(gtv.R, 0.002f, 1.5f), 1f / 2.2f), 0.05f, 1.2f),
                    Math.Clamp(MathF.Pow(Math.Clamp(gtv.G, 0.002f, 1.5f), 1f / 2.2f), 0.05f, 1.2f),
                    Math.Clamp(MathF.Pow(Math.Clamp(gtv.B, 0.002f, 1.5f), 1f / 2.2f), 0.05f, 1.2f));
            }
            else if (Diffuse[0] is null)
            {
                BaseColorTint = new Vector3(0.18f, 0.24f, 0.30f);
            }
        }

        if (isHairOrFur && Diffuse[0] is null)
        {
            FLinearColor? chosenHair = null;
            if (hairBrightVec is { } hb && hairDarkVec is { } hd)
                chosenHair = new FLinearColor((hb.R + hd.R) * 0.5f, (hb.G + hd.G) * 0.5f, (hb.B + hd.B) * 0.5f, 1f);
            else
                chosenHair = hairBrightVec ?? hairDarkVec ?? hairVarVec;
            if (chosenHair is { } hc && (hc.R > 0.005f || hc.G > 0.005f || hc.B > 0.005f))
            {
                BaseColorTint = new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(hc.R, 0.002f, 1.5f), 1f / 2.2f), 0.04f, 1.15f),
                    Math.Clamp(MathF.Pow(Math.Clamp(hc.G, 0.002f, 1.5f), 1f / 2.2f), 0.04f, 1.15f),
                    Math.Clamp(MathF.Pow(Math.Clamp(hc.B, 0.002f, 1.5f), 1f / 2.2f), 0.04f, 1.15f));
            }
        }

        if (isExplicitBiomeGrass)
        {
            // 3D geometric grass blades (SM_Delilah_Grass_*, LeafyGrass, SpawnGrass) are shaded via RVT biome grass colors or SimpleGrassColor_NoBiomeMask!
            IsBiomeGrass = true;
            if (Diffuse[0] is null && !isArchWindowGlass)
            {
                IsMasked = false;
                if (simpleGrassVec is { } sgv)
                {
                    BaseColorTint = new Vector3(
                        Math.Clamp(MathF.Pow(Math.Clamp(sgv.R, 0.005f, 1f), 1f / 2.2f), 0.08f, 0.95f),
                        Math.Clamp(MathF.Pow(Math.Clamp(sgv.G, 0.005f, 1f), 1f / 2.2f), 0.14f, 0.95f),
                        Math.Clamp(MathF.Pow(Math.Clamp(sgv.B, 0.005f, 1f), 1f / 2.2f), 0.04f, 0.85f));
                }
                else
                {
                    BaseColorTint = new Vector3(0.32f, 0.58f, 0.18f);
                }
            }
        }

        // Wire M_FoliageMaster_2023 / M_SproutFoliageMaster_2023 fallback cutout mask packed in SMR_Texture.G (*_S_F / *Fallback*_S, e.g. ChaparralSage, JacobsLadder, planters!)
        if (OpacityMask is null && smrFallbackTex is not null && !isOpaqueBarkOrTrunk
            && (resolvedBlendMode is EBlendMode.BLEND_Masked
                || smrFallbackTexName.EndsWith("_S_F", StringComparison.OrdinalIgnoreCase)
                || smrFallbackTexName.Contains("Fallback", StringComparison.OrdinalIgnoreCase)))
        {
            OpacityMask = smrFallbackTex;
            OpacityMaskChannel = 1; // GREEN channel holds binary opacity cutout in M_FoliageMaster_2023 fallback SMR textures
            OpacityMaskLayerMask = 0xF;
            IsMasked = true;
            if (AlphaCutoff < 0.35f) AlphaCutoff = 0.45f;
        }

        // Wire UE5 P_FN_Base_2022 SFX_Mask:
        // 1) Opacity cutout ONLY when BlendMode is BLEND_Masked (e.g. MI_Street_Lamps_B_B, nets, wrought cutouts)
        var sfxIsMasked = resolvedBlendMode is EBlendMode.BLEND_Masked;
        if (OpacityMask is null && sfxMaskTex is not null && !isOpaqueBarkOrTrunk && sfxIsMasked && (sfxOpCh1.HasValue || sfxOpCh2.HasValue))
        {
            OpacityMask = sfxMaskTex;
            if (sfxOpCh1.HasValue)
            {
                OpacityMaskChannel = sfxOpCh1.Value;
                OpacityMaskLayerMask = 0xF;
            }
            else if (sfxOpCh2.HasValue)
            {
                OpacityMaskChannel = sfxOpCh2.Value;
                OpacityMaskLayerMask = 0x2; // Layer 1 (Diffuse_Texture_2) only
            }
            IsMasked = true;
            if (AlphaCutoff < 0.30f) AlphaCutoff = 0.33f;
        }
        // 2) Layer-2 blend mask & emissive mask (e.g. MI_Street_Lamps_B_A lantern glass glow + iron/brass split!)
        if (sfxMaskTex is not null && ((sfxLayer2Ch.HasValue && Diffuse[1] is not null) || sfxEmissiveCh.HasValue))
        {
            OpacityMask ??= sfxMaskTex;
            if (ReferenceEquals(OpacityMask, sfxMaskTex))
            {
                if (sfxLayer2Ch.HasValue && Diffuse[1] is not null)
                    SfxLayer2MaskChannel = sfxLayer2Ch.Value;
                if (sfxEmissiveCh.HasValue)
                    SfxEmissiveChannel = sfxEmissiveCh.Value;
            }
        }

        var hasRealOpacityMask = OpacityMask is not null && (!ReferenceEquals(OpacityMask, sfxMaskTex) || sfxIsMasked);
        if (!isOpaqueBarkOrTrunk && !isExplicitBiomeGrass && !isVehicleGlass && !isVehicleLens && !isArchWindowGlass && !isCharacterGlass && (resolvedBlendMode is EBlendMode.BLEND_Masked || nameIndicatesMasked || hasRealOpacityMask))
        {
            IsMasked = true;
            if (nameIndicatesMasked && AlphaCutoff < 0.45f)
                AlphaCutoff = 0.50f;
        }
        else if (!isVehicleGlass && !isVehicleLens && !isArchWindowGlass && !isCharacterGlass && resolvedBlendMode.HasValue && Ue5MaterialAnalyzer.IsAnyTranslucentBlend(resolvedBlendMode.Value))
        {
            IsTranslucent = true;
            var isPostProcessOrSmoke = srcName.Contains("GlowDonut", StringComparison.OrdinalIgnoreCase)
                                       || srcName.Contains("PostProcess", StringComparison.OrdinalIgnoreCase)
                                       || srcName.Contains("_PP_", StringComparison.OrdinalIgnoreCase)
                                       || srcName.Contains("Smoke", StringComparison.OrdinalIgnoreCase);
            var isVfxGlowName = srcName.Contains("Chest_FX", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("LootGlow", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("LightShaft", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("LightBeam", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("GodRay", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("Aura", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("VFX", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("_FX_", StringComparison.OrdinalIgnoreCase)
                                || (srcName.Contains("Glow", StringComparison.OrdinalIgnoreCase) && !isPostProcessOrSmoke)
                                || srcName.Contains("Ripple", StringComparison.OrdinalIgnoreCase)
                                || srcName.Contains("WaterRing", StringComparison.OrdinalIgnoreCase);
            IsAdditive = resolvedBlendMode == EBlendMode.BLEND_Additive || (isVfxGlowName && resolvedBlendMode != EBlendMode.BLEND_Modulate);
            IsModulate = resolvedBlendMode == EBlendMode.BLEND_Modulate;
            if (IsAdditive && vfxColorMulVec is { } cmv && EmissiveColor == Vector3.Zero)
            {
                var maxCm = MathF.Max(cmv.R, MathF.Max(cmv.G, cmv.B));
                var cmScale = maxCm > 1.8f ? (1.6f / maxCm) : 1.0f;
                EmissiveColor = new Vector3(
                    Math.Clamp(cmv.R * cmScale, 0.05f, 1.8f),
                    Math.Clamp(cmv.G * cmScale, 0.05f, 1.8f),
                    Math.Clamp(cmv.B * cmScale, 0.05f, 1.8f));
            }
            else if (IsAdditive && EmissiveColor == Vector3.Zero && srcName.Contains("Chest", StringComparison.OrdinalIgnoreCase))
            {
                EmissiveColor = new Vector3(1.65f, 1.25f, 0.35f);
            }
            else if (IsAdditive && EmissiveColor == Vector3.Zero && srcName.Contains("Slurp", StringComparison.OrdinalIgnoreCase))
            {
                EmissiveColor = new Vector3(0.16f, 0.85f, 1.15f);
            }
        }

        // Allow flipbook/splash/smoke VFX and frozen-lake crack masks to pull "Param" / "Surface Cracks" when no standard diffuse matched
        if (Diffuse[0] is null && (isFrozenLakeMat == true
                                   || srcName.Contains("Flipbook", StringComparison.OrdinalIgnoreCase)
                                   || srcName.Contains("Splash", StringComparison.OrdinalIgnoreCase)
                                   || srcName.Contains("Smoke", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var candidate in fallbackCandidates)
            {
                var pn = candidate.Name ?? string.Empty;
                if (pn.Equals("Surface Cracks", StringComparison.OrdinalIgnoreCase)
                    || pn.Equals("Param", StringComparison.OrdinalIgnoreCase)
                    || pn.Equals("WhiteWaterMain_Texture", StringComparison.OrdinalIgnoreCase))
                {
                    var pPath = candidate.ParameterValue?.ResolvedObject?.GetPathName();
                    if (Cache.TextureCache.TryGetOrCreateByPath(pPath, rejectNonDiffuse: false, out var fxTex, 512) && fxTex is not null)
                    {
                        Diffuse[0] = fxTex;
                        DiffuseTexName = candidate.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                        break;
                    }
                    if (candidate.ParameterValue?.Load<UTexture2D>() is { } fxTexObj
                        && Cache.TextureCache.GetOrCreate(fxTexObj, 512) is { } createdFx)
                    {
                        Diffuse[0] = createdFx;
                        DiffuseTexName = candidate.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                        break;
                    }
                }
            }
        }

        // Detect UE5 Volumetric Overlays (MD_Volume or Unlit Translucent Stencil/Buzzcool/ZP/PP_Smoke overlays) so smoke volumes never render as solid white glass boxes
        var isVolumetricOverlay = (rootProfile?.IsVolumetricDomain == true)
                                  || (IsUnlit && IsTranslucent && (hasStencilValueParam
                                                                    || srcName.Contains("Buzzcool_Overlay", StringComparison.OrdinalIgnoreCase)
                                                                    || srcName.Contains("ZP_Overlay", StringComparison.OrdinalIgnoreCase)
                                                                    || srcName.Contains("_PP_Smoke", StringComparison.OrdinalIgnoreCase)
                                                                    || srcName.Contains("PostProcess", StringComparison.OrdinalIgnoreCase)
                                                                    || srcName.Contains("SmokeStack", StringComparison.OrdinalIgnoreCase)
                                                                    || srcName.Contains("FogVolume", StringComparison.OrdinalIgnoreCase)
                                                                    || srcName.Contains("VolumetricFog", StringComparison.OrdinalIgnoreCase)));
        if (isVolumetricOverlay)
        {
            IsVolumetricOverlay = true;
            IsTranslucent = true;
            IsMasked = false;
            IsAdditive = false;
            IsModulate = false;
            if (OpacityMask is null && overlayNoiseTex is not null)
            {
                OpacityMask = overlayNoiseTex;
                OpacityMaskChannel = 0;
                OpacityMaskLayerMask = 0xF;
            }
        }

        // Detect Spline Roads & Dirt Paths for soft edge blending (fVertexColor / Road_Mask)
        var isRoadAsset = MatchesWholeToken(srcName, "Road")
                          || MatchesWholeToken(srcName, "Roads")
                          || srcName.Contains("TwoLane", StringComparison.OrdinalIgnoreCase)
                          || srcName.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
                          || srcName.Contains("Dirt_Path", StringComparison.OrdinalIgnoreCase)
                          || srcName.Contains("M_Path_", StringComparison.OrdinalIgnoreCase)
                          || srcName.Contains("MI_Path_", StringComparison.OrdinalIgnoreCase)
                          || MatchesWholeToken(srcName, "Trail")
                          || srcName.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)
                          || roadMaskTex is not null
                          || roadLineMaskParam is not null
                          || rootRoadLineMaskUt is not null;
        if (isRoadAsset && (rootProfile?.UsedWithSplineMeshes == true
                            || srcName.Contains("SplineRoad", StringComparison.OrdinalIgnoreCase)
                            || srcName.Contains("TwoLane_Fade", StringComparison.OrdinalIgnoreCase)
                            || srcName.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
                            || srcName.Contains("Dirt_Path", StringComparison.OrdinalIgnoreCase)
                            || srcName.Contains("M_Path_", StringComparison.OrdinalIgnoreCase)
                            || srcName.Contains("MI_Path_", StringComparison.OrdinalIgnoreCase)
                            || MatchesWholeToken(srcName, "Trail")
                            || roadMaskTex is not null))
        {
            IsSplineRoad = true;
            if (OpacityMask is null && roadMaskTex is not null)
            {
                OpacityMask = roadMaskTex;
                OpacityMaskChannel = 0;
                OpacityMaskLayerMask = 0xF;
            }
            var isSoftEdgePath = (srcName.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
                                  || srcName.Contains("Dirt_Path", StringComparison.OrdinalIgnoreCase)
                                  || srcName.Contains("TwoLane_Fade", StringComparison.OrdinalIgnoreCase)
                                  || srcName.Contains("M_Path_", StringComparison.OrdinalIgnoreCase)
                                  || srcName.Contains("MI_Path_", StringComparison.OrdinalIgnoreCase)
                                  || srcName.Contains("Gravel", StringComparison.OrdinalIgnoreCase)
                                  || srcName.Contains("Trail", StringComparison.OrdinalIgnoreCase)
                                  || roadMaskTex is not null)
                                 && !srcName.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)
                                 && !srcName.Contains("Highway", StringComparison.OrdinalIgnoreCase);
            if (isSoftEdgePath)
            {
                IsTranslucent = true;
                IsMasked = false;
                if (swDirtInvertEnd == true || srcName.Contains("Invert", StringComparison.OrdinalIgnoreCase))
                    DirtPathEndMode = 2;
                else if (swDirtIsEnd == true || srcName.EndsWith("_End", StringComparison.OrdinalIgnoreCase) || srcName.Contains("_End_", StringComparison.OrdinalIgnoreCase))
                    DirtPathEndMode = 1;
            }
            else if (isRoadAsset
                     || srcName.Contains("Street", StringComparison.OrdinalIgnoreCase)
                     || srcName.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase)
                     || srcName.Contains("Crosswalk", StringComparison.OrdinalIgnoreCase)
                     || srcName.Contains("Highway", StringComparison.OrdinalIgnoreCase))
            {
                // Solid asphalt/paved roads must NEVER alpha-cutout discard sky-blue holes from wear/puddle masks!
                IsMasked = false;
                OpacityMask = null;
            }
        }
        else if (srcName.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)
                 || srcName.Contains("Highway", StringComparison.OrdinalIgnoreCase)
                 || srcName.Contains("Road_Asphalt", StringComparison.OrdinalIgnoreCase)
                 || srcName.Contains("MI_Road_", StringComparison.OrdinalIgnoreCase))
        {
            IsMasked = false;
            OpacityMask = null;
        }

        // Authentic UE5 Asphalt Spline Roads (e.g. M_Vega_Roads_Base / MI_Vega_Roads_TwoLane_Straight):
        // Replace fallback PM_Diffuse scree gravel (T_Hera_Scree_A_D) by compositing real Road Line Mask
        // (R=CenterLine, G=EdgeLine, B=Asphalt wear/pavement) with real game colors & Road Line Normal!
        if (isRoadAsset && (roadLineMaskParam is not null || rootRoadLineMaskUt is not null))
        {
            var rCur = (UUnrealMaterial?)materialInstance;
            for (var rDepth = 0; rDepth < 8 && rCur is not null; rDepth++)
            {
                if (rCur is UMaterialInstanceConstant rMic)
                {
                    foreach (var vp in rMic.VectorParameterValues)
                    {
                        if (vp.ParameterValue is not { } lc) continue;
                        var vn = vp.Name ?? string.Empty;
                        if (roadCenterLineCol is null && vn.Equals("CenterLine", StringComparison.OrdinalIgnoreCase)) roadCenterLineCol = lc;
                        else if (roadEdgeLineCol is null && vn.Equals("EdgeLine", StringComparison.OrdinalIgnoreCase)) roadEdgeLineCol = lc;
                        else if (roadAsphaltCol1 is null && vn.Equals("Mobile Asphalt Color 1", StringComparison.OrdinalIgnoreCase)) roadAsphaltCol1 = lc;
                        else if (roadAsphaltCol2 is null && vn.Equals("Mobile Asphalt Color 2", StringComparison.OrdinalIgnoreCase)) roadAsphaltCol2 = lc;
                    }
                    rCur = Cache.MaterialCache.TryLoadParentCached(rMic.Parent?.ResolvedObject, out var rParent) ? rParent : null;
                }
                else if (rCur is UMaterial rUm)
                {
                    var mp = new CMaterialParams2();
                    rUm.GetParams(mp, EMaterialDepth.AllLayersNoRef);
                    foreach (var kv in mp.Colors)
                    {
                        var vn = kv.Key ?? string.Empty;
                        if (roadCenterLineCol is null && vn.Equals("CenterLine", StringComparison.OrdinalIgnoreCase)) roadCenterLineCol = kv.Value;
                        else if (roadEdgeLineCol is null && vn.Equals("EdgeLine", StringComparison.OrdinalIgnoreCase)) roadEdgeLineCol = kv.Value;
                        else if (roadAsphaltCol1 is null && vn.Equals("Mobile Asphalt Color 1", StringComparison.OrdinalIgnoreCase)) roadAsphaltCol1 = kv.Value;
                        else if (roadAsphaltCol2 is null && vn.Equals("Mobile Asphalt Color 2", StringComparison.OrdinalIgnoreCase)) roadAsphaltCol2 = kv.Value;
                    }
                    break;
                }
                else break;
            }

            static Vector3 LinToSrgbVec(FLinearColor lc) => new(
                Math.Clamp(MathF.Pow(Math.Clamp(lc.R, 0f, 1.5f), 1f / 2.2f), 0f, 1f),
                Math.Clamp(MathF.Pow(Math.Clamp(lc.G, 0f, 1.5f), 1f / 2.2f), 0f, 1f),
                Math.Clamp(MathF.Pow(Math.Clamp(lc.B, 0f, 1.5f), 1f / 2.2f), 0f, 1f));

            var cA1 = LinToSrgbVec(roadAsphaltCol1 ?? new FLinearColor(0.036f, 0.036f, 0.029f, 1f));
            var cA2 = LinToSrgbVec(roadAsphaltCol2 ?? new FLinearColor(0.068f, 0.067f, 0.054f, 1f));
            var cCen = LinToSrgbVec(roadCenterLineCol ?? new FLinearColor(0.413f, 0.235f, 0.000f, 1f));
            var cEdg = LinToSrgbVec(roadEdgeLineCol ?? new FLinearColor(0.734f, 0.685f, 0.620f, 1f));
            var cShld = Vector3.Lerp(cA1, new Vector3(0.32f, 0.30f, 0.27f), 0.65f);

            var maskPath = roadLineMaskParam?.ParameterValue?.ResolvedObject?.GetPathName() ?? rootRoadLineMaskUt?.GetPathName() ?? string.Empty;
            var synthKey = $"asphalt_comp_v2:{maskPath}|{cA1.X:0.00},{cA1.Y:0.00},{cA1.Z:0.00}|{cCen.X:0.00},{cCen.Y:0.00}|{cEdg.X:0.00}";
            var compTex = Cache.TextureCache.GetOrCreateSynthetic(synthKey, () =>
            {
                var maskUt = roadLineMaskParam?.ParameterValue?.Load<UTexture2D>() ?? rootRoadLineMaskUt;
                if (maskUt is null)
                    return null;
                var dec = maskUt.Decode(1024, Shared.Options.SharedExportOptions.Default);
                if (dec is null || dec.Width <= 0 || dec.Height <= 0)
                    return null;
                var w = dec.Width;
                var h = dec.Height;
                var src = dec.Data;
                var dst = new byte[w * h * 4];
                static float Smooth(float e0, float e1, float x)
                {
                    var t = Math.Clamp((x - e0) / MathF.Max(e1 - e0, 1e-5f), 0f, 1f);
                    return t * t * (3f - 2f * t);
                }
                for (var i = 0; i < w * h * 4; i += 4)
                {
                    // CUE4Parse decodes BGRA8. Verified on AsphaltRoad1_rgb:
                    // G = ALL 4 painted stripes (left edge, double center, right edge)
                    // R = CenterLine color selector (yellow inside center band, EdgeLine white outside)
                    // B = Asphalt pavement + tire-track wear mask (low on outer shoulders)
                    var mB = src[i] * (1f / 255f);
                    var mG = src[i + 1] * (1f / 255f);
                    var mR = src[i + 2] * (1f / 255f);
                    var asphalt = Vector3.Lerp(cA1, cA2, Math.Clamp(mB * 0.78f, 0f, 1f));
                    var pavW = Smooth(0.08f, 0.30f, mB);
                    var col = Vector3.Lerp(cShld, asphalt, pavW);
                    var lineMask = Smooth(0.18f, 0.52f, mG);
                    var lineCol = Vector3.Lerp(cEdg, cCen, Smooth(0.25f, 0.75f, mR));
                    col = Vector3.Lerp(col, lineCol, lineMask);
                    dst[i] = (byte)Math.Clamp((int)(col.X * 255f + 0.5f), 0, 255);
                    dst[i + 1] = (byte)Math.Clamp((int)(col.Y * 255f + 0.5f), 0, 255);
                    dst[i + 2] = (byte)Math.Clamp((int)(col.Z * 255f + 0.5f), 0, 255);
                    dst[i + 3] = 255;
                }
                var t2 = new Texture2D(w, h, dst) { IsSrgb = true, AssetPath = synthKey, DebugName = $"{maskUt.Name}_Asphalt" };
                t2.Generate();
                return t2;
            });

            if (compTex is not null)
            {
                Diffuse[0] = compTex;
                DiffuseTexName = compTex.DebugName;
                for (var di = 1; di < Diffuse.Length; di++)
                    Diffuse[di] = compTex;
                var isRoadFade = srcName.Contains("TwoLane_Fade", StringComparison.OrdinalIgnoreCase);
                BaseColorTint = Vector3.One;
                IsSplineRoad = isRoadFade;
                IsMasked = false;
                IsTranslucent = isRoadFade;
                OpacityMask = null;
                IsMatteNaturalSurface = true;
                ScalarMetallic = 0.0f;
                ScalarRoughness = 0.82f;
                HasRealSpecularMap = false;
                for (var si = 0; si < SpecularMasks.Length; si++)
                    SpecularMasks[si] = null;
                if (roadLineNormalParam is not null || rootRoadLineNormalUt is not null)
                {
                    var rnPath = roadLineNormalParam?.ParameterValue?.ResolvedObject?.GetPathName() ?? rootRoadLineNormalUt?.GetPathName();
                    var rnCap = Cache.TextureCache.ResolveNonDiffuseMaxSize("Road Line Normal");
                    Texture2D? rnTex = null;
                    if (Cache.TextureCache.TryGetOrCreateByPath(rnPath, rejectNonDiffuse: false, out var cachedRn, rnCap))
                        rnTex = cachedRn;
                    else if ((roadLineNormalParam?.ParameterValue?.Load<UTexture2D>() ?? rootRoadLineNormalUt) is { } rnUt)
                        rnTex = Cache.TextureCache.GetOrCreate(rnUt, rnCap);
                    if (rnTex is not null)
                    {
                        for (var ni = 0; ni < Normals.Length; ni++)
                            Normals[ni] = rnTex;
                        NormalTexName = rnTex.DebugName;
                    }
                }
            }
        }

        // Smart fallback for modern UE5/Fortnite materials with non-standard diffuse parameter names
        static bool IsSecondaryOrEffectTexParam(string pName) =>
            pName.Contains("Normal", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Spec", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Rough", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("AO", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Height", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Detail", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Overlay", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Snow", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Subsurface", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("SSS", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Gradient", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Ramp", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("LUT", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("FX", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Layer2", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Layer3", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("L2_", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("L3_", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("LightMask", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("LightsMask", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("TaillightMask", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("HeadlightMask", StringComparison.OrdinalIgnoreCase)
            || pName.Equals("Gmap/Emissive/Lights", StringComparison.OrdinalIgnoreCase);

        if (Diffuse[0] is null && !isArchWindowGlass)
        {
            foreach (var candidate in fallbackCandidates)
            {
                var pName = candidate.Name ?? string.Empty;
                if (IsSecondaryOrEffectTexParam(pName))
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
                    var candTexName = candidate.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                    if (MaterialMappings.IsLikelyNonDiffuseTextureName(candTexName))
                        continue;
                    var candPath = candidate.ParameterValue?.ResolvedObject?.GetPathName();
                    if (Cache.TextureCache.TryGetOrCreateByPath(candPath, rejectNonDiffuse: true, out var preCached))
                    {
                        if (preCached is not null)
                        {
                            Diffuse[0] = preCached;
                            break;
                        }
                    }
                    else if (candidate.ParameterValue?.Load<UTexture2D>() is { } tex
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
        // (Skip on PropRock, SingleLayerWater, and BiomeGrass; reject secondary/effect params unless filename explicitly ends with _D!)
        if (Diffuse[0] is null && !isPropRock && !nameIndicatesWater && !isExplicitBiomeGrass && !isArchWindowGlass)
        {
            foreach (var candidate in fallbackCandidates)
            {
                var pName = candidate.Name ?? string.Empty;
                var candTexName = candidate.ParameterValue?.ResolvedObject?.Name.Text ?? string.Empty;
                var isExplicitDiffuseFile = candTexName.EndsWith("_D", StringComparison.OrdinalIgnoreCase)
                                            || candTexName.EndsWith("_BC", StringComparison.OrdinalIgnoreCase);
                if (!isExplicitDiffuseFile && (IsSecondaryOrEffectTexParam(pName) || MaterialMappings.IsLikelyNonDiffuseTextureName(candTexName) || candTexName.EndsWith("_MSK", StringComparison.OrdinalIgnoreCase) || candTexName.EndsWith("_Mask", StringComparison.OrdinalIgnoreCase) || candTexName.EndsWith("_EmissiveMask", StringComparison.OrdinalIgnoreCase)))
                    continue;
                var candPath = candidate.ParameterValue?.ResolvedObject?.GetPathName();
                if (Cache.TextureCache.TryGetOrCreateByPath(candPath, rejectNonDiffuse: true, out var preCached))
                {
                    if (preCached is not null)
                    {
                        Diffuse[0] = preCached;
                        break;
                    }
                }
                else if (candidate.ParameterValue?.Load<UTexture2D>() is { } tex
                         && !MaterialMappings.IsLikelyNonDiffuseTexture(tex)
                         && Cache.TextureCache.GetOrCreate(tex) is { } created)
                {
                    Diffuse[0] = created;
                    break;
                }
            }
        }

        // For smooth harvestable rocks (PropRock) or untextured solid-color materials, pull real UE5 vector color!
        if (!IsMasked && Diffuse[0] is null && !nameIndicatesWater && !isArchWindowGlass)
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
                                                   || pn.Equals("Chassis_PaintColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("BodyColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("TrimColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Plastic_Color", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("CarbonFiberColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("TireColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("RimColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("WallColor", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Color", StringComparison.OrdinalIgnoreCase)))
                        solidBase = c;
                }
                if (!Cache.MaterialCache.TryLoadParentCached(vMic.Parent?.ResolvedObject, out var nextP) || nextP is null)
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
            else if (isVehicleCarbon)
            {
                // Sleek dark weave charcoal for untextured M_CarbonFiber car splitters/roofs/mirrors
                BaseColorTint = new Vector3(0.12f, 0.12f, 0.13f);
            }
            else if (isVehicleTrim)
            {
                // Satin dark automotive trim (steering wheels, skirts, vents, pillar trim) instead of raw white!
                BaseColorTint = new Vector3(0.14f, 0.14f, 0.15f);
            }
            else if (isVehicleWheel)
            {
                var isTire = materialInstance.Name.Contains("Tire", StringComparison.OrdinalIgnoreCase)
                             || materialInstance.Name.Contains("Rubber", StringComparison.OrdinalIgnoreCase)
                             || materialInstance.Name.Contains("Tread", StringComparison.OrdinalIgnoreCase);
                BaseColorTint = isTire
                    ? new Vector3(0.11f, 0.11f, 0.12f)
                    : new Vector3(0.56f, 0.58f, 0.62f);
            }
            else if (isVehicleBody)
            {
                // Glossy showroom automotive paint fallback when no livery texture or body color override is set
                BaseColorTint = new Vector3(0.86f, 0.18f, 0.12f);
            }
        }
        else if (isVehicleAlphaMask && Diffuse[0] is null && BaseColorTint == Vector3.One)
        {
            BaseColorTint = new Vector3(0.10f, 0.10f, 0.11f);
        }

        if (isGroundScatterOrGravel && BaseColorTint == Vector3.One)
        {
            if (materialInstance.Name.Contains("BlackSand", StringComparison.OrdinalIgnoreCase))
                BaseColorTint = new Vector3(0.28f, 0.28f, 0.30f);
            else if (Diffuse[0] is null)
                BaseColorTint = new Vector3(0.46f, 0.45f, 0.43f);
        }

        // Pull Fortnite M_Apollo_Tree_Master / Foliage tint colors (Color1_Base, Color2_Lit, RN_Color1_Highlight, RN_BaseColorSSS, Masked Tint)
        // Universal UE5 helper: reject RGBA channel selector masks like (1,0,0), (0,1,0), (0,0,1)
        // which UE5 master materials (P_FN_Base_2022, M_FN_Base) use for Tint_Ch / Opacity_Ch / MaskChannel!
        static bool IsLikelyChannelMaskVector(FLinearColor c)
        {
            var rHigh = c.R >= 0.94f;
            var gHigh = c.G >= 0.94f;
            var bHigh = c.B >= 0.94f;
            var rLow = c.R <= 0.025f;
            var gLow = c.G <= 0.025f;
            var bLow = c.B <= 0.025f;
            return (rHigh && gLow && bLow) || (gHigh && rLow && bLow) || (bHigh && rLow && gLow);
        }

        static bool IsNonBaseColorVectorParam(string pName) =>
            pName.Contains("_Ch", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Channel", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("SFX_", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("AO", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Mask", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Subsurface", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("SSS", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Rim", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Fresnel", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Specular", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Highlight", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Debug", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Preview", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Vertex", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Glow", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Bloom", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Accent", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Secondary", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Detail", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Overlay", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Damage", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Burn", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Storm", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Rift", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Hologram", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("FX", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("L2", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("L3", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("L4", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Layer2", StringComparison.OrdinalIgnoreCase)
            || pName.Contains("Layer3", StringComparison.OrdinalIgnoreCase);

        if (!isOpaqueBarkOrTrunk && (IsMasked || IsImpostor) && !isGreyLeafTexture && Diffuse[0] is { IsLowSaturation: false })
            IsPreColoredFoliage = true;

        if (IsMasked && !IsImpostor)
        {
            FLinearColor? color1Base = null;
            FLinearColor? color2Lit = null;
            FLinearColor? rnHighlight = null;
            FLinearColor? rnBaseColor = null;
            FLinearColor? rnSss = null;
            FLinearColor? maskedTint = null;
            FLinearColor? glColorA = null;
            FLinearColor? glColorB = null;
            FLinearColor? grassFallbackColor = null;

            FLinearColor? explicitLeafColor = null;
            UUnrealMaterial? vecCurrent = materialInstance;
            var vecDepth = 0;
            while (vecCurrent is UMaterialInstanceConstant vecMic && vecDepth++ < 8)
            {
                foreach (var vecParam in vecMic.VectorParameterValues)
                {
                    if (vecParam.ParameterValue is not { } c) continue;
                    if (IsLikelyChannelMaskVector(c)) continue;
                    var pName = vecParam.Name ?? string.Empty;

                    if (color1Base is null && (pName.Equals("Color1_Base", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Color_1", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Color1", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("LeafColor", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Leaf_Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("LeavesColor", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Leaves_Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("FoliageColor", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Foliage_Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("CanopyColor", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Canopy_Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("TreeColor", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Tree_Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("TopColor", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("Top_Color", StringComparison.OrdinalIgnoreCase)
                                               || pName.Equals("AutumnColor", StringComparison.OrdinalIgnoreCase)))
                        color1Base = c;
                    else if (color2Lit is null && (pName.Equals("Color2_Lit", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("Color_2", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("Color2", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("Leaf_Tint", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("LeafTint", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("SeasonColor", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("BottomColor", StringComparison.OrdinalIgnoreCase)
                                                   || pName.Equals("Bottom_Color", StringComparison.OrdinalIgnoreCase)))
                        color2Lit = c;
                    else if (rnHighlight is null && pName.Equals("RN_Color1_Highlight", StringComparison.OrdinalIgnoreCase))
                        rnHighlight = c;
                    else if (rnBaseColor is null && pName.Equals("RN_Color2_BaseColor", StringComparison.OrdinalIgnoreCase))
                        rnBaseColor = c;
                    else if (rnSss is null && pName.Equals("RN_BaseColorSSS", StringComparison.OrdinalIgnoreCase))
                        rnSss = c;
                    else if (glColorA is null && pName.Equals("GL_CA", StringComparison.OrdinalIgnoreCase))
                        glColorA = c;
                    else if (glColorB is null && pName.Equals("GL_CB", StringComparison.OrdinalIgnoreCase))
                        glColorB = c;
                    else if (grassFallbackColor is null && (pName.Contains("FlowerColor", StringComparison.OrdinalIgnoreCase)
                                                            || pName.Contains("GrassColor", StringComparison.OrdinalIgnoreCase)))
                        grassFallbackColor = c;
                    else if (explicitLeafColor is null && vecDepth <= 3 && pName.Equals("Color", StringComparison.OrdinalIgnoreCase))
                        explicitLeafColor = c;
                    else if (maskedTint is null && (pName.Equals("Masked Tint", StringComparison.OrdinalIgnoreCase)
                                                    || (vecDepth <= 2 && pName.Equals("Tint", StringComparison.OrdinalIgnoreCase))))
                        maskedTint = c;
                }

                if (!Cache.MaterialCache.TryLoadParentCached(vecMic.Parent?.ResolvedObject, out var nextParent) || nextParent is null)
                    break;
                vecCurrent = nextParent;
            }

            static bool IsChromatic(FLinearColor c) =>
                MathF.Abs(c.R - c.G) + MathF.Abs(c.G - c.B) + MathF.Abs(c.R - c.B) > 0.035f;

            var isIntentionalPurpleOrPink = materialInstance.Name.Contains("Purple", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Pink", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Blossom", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Lavender", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Violet", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Lilac", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Jacaranda", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Magenta", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Bloom", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Flower", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Blue", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Cyan", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Teal", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Ice", StringComparison.OrdinalIgnoreCase)
                                            || materialInstance.Name.Contains("Frost", StringComparison.OrdinalIgnoreCase);

            // Ignore ONLY pure dark-navy legacy preset blue (e.g. MI_Delilah_Katsura_Leaves_FB_A Color1_Base=(0.11,0.08,0.58))
            // while NEVER stripping genuine purple/pink/lavender/wisteria/sakura/slurp-cyan tints!
            static bool IsBogusLegacyBlue(FLinearColor c) =>
                c.B > 0.42f && c.R < 0.14f && c.G < 0.12f && c.B > c.R * 2.5f && c.B > c.G * 2.5f;

            if (!isIntentionalPurpleOrPink && color1Base is { } c1Test && IsBogusLegacyBlue(c1Test))
                color1Base = null;
            if (!isIntentionalPurpleOrPink && color2Lit is { } c2Test && IsBogusLegacyBlue(c2Test))
                color2Lit = null;
            if (!isIntentionalPurpleOrPink && rnHighlight is { } rnTest && IsBogusLegacyBlue(rnTest))
                rnHighlight = null;
            if (!isIntentionalPurpleOrPink && rnBaseColor is { } rnbTest && IsBogusLegacyBlue(rnbTest))
                rnBaseColor = null;
            if (!isIntentionalPurpleOrPink && explicitLeafColor is { } elTest && IsBogusLegacyBlue(elTest))
                explicitLeafColor = null;
            if (!isIntentionalPurpleOrPink && maskedTint is { } mtTest && IsBogusLegacyBlue(mtTest))
                maskedTint = null;
            if (color1Base is null && explicitLeafColor is { } elValid && IsChromatic(elValid))
                color1Base = elValid;

            FLinearColor? chosen = null;
            var chosenFromMaskedTint = false;
            // Modern UE5 Delilah RenderNode (RN_Color2_BaseColor + RN_Color1_Highlight) takes priority over dark legacy Apollo Color1_Base!
            if (rnBaseColor is { } rnb && IsChromatic(rnb))
            {
                if (rnHighlight is { } rnhMix && IsChromatic(rnhMix))
                {
                    chosen = new FLinearColor(
                        rnb.R * 0.60f + rnhMix.R * 0.40f,
                        rnb.G * 0.60f + rnhMix.G * 0.40f,
                        rnb.B * 0.60f + rnhMix.B * 0.40f,
                        1f);
                }
                else
                {
                    chosen = rnb;
                }
            }
            else if (rnHighlight is { } rnh && IsChromatic(rnh))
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
                chosenFromMaskedTint = true;
            }

            var isOrnamentMat = materialInstance.Name.Contains("Ornament", StringComparison.OrdinalIgnoreCase);
            if (isOrnamentMat && !isGreyLeafTexture && Diffuse[0] is { IsLowSaturation: false })
            {
                // Preserve colorful pre-colored ornament textures (e.g. MI_Hermes_HolidayTree_Ornaments_B_F) instead of multiplying by parent foliage Color1_Base.
                chosen = null;
            }

            if (chosen is { } finalCol)
            {
                // Convert linear UE foliage color to sRGB multiplier without aggressive 2x over-lifting
                // (prevents neon-lime Balsa trees and pure-white blown-out cherry trees!).
                var sr = MathF.Pow(Math.Clamp(finalCol.R, 0f, 1.25f), 1f / 2.2f);
                var sg = MathF.Pow(Math.Clamp(finalCol.G, 0f, 1.25f), 1f / 2.2f);
                var sb = MathF.Pow(Math.Clamp(finalCol.B, 0f, 1.25f), 1f / 2.2f);
                var maxS = MathF.Max(sr, MathF.Max(sg, sb));
                // If the diffuse texture is ALREADY colored (non-grayscale, e.g. BlackPine_B_F_Leaf / HolidayTree_Leaf_D),
                // a dark material tint would double-darken it to pitch-black; lift crushed-dark foliage textures cleanly!
                var hasPreColoredDiffuse = !isGreyLeafTexture && Diffuse[0] is { IsLowSaturation: false };
                if (!isOpaqueBarkOrTrunk && !isOrnamentMat && hasPreColoredDiffuse
                    && Diffuse[0] is { AverageSrgbLuma: > 0.04f and < 0.24f } crushedTex)
                {
                    var isSnowLeaf = materialInstance.Name.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                                     || materialInstance.Name.Contains("Frost", StringComparison.OrdinalIgnoreCase)
                                     || materialInstance.Name.Contains("Winter", StringComparison.OrdinalIgnoreCase);
                    // Target natural forest evergreen (~0.33 sRGB instead of neon mint 0.45 sRGB) with subtle pine warmth on non-snow variants.
                    var darkLeafLift = Math.Clamp(0.33f / crushedTex.AverageSrgbLuma, 1.0f, 2.45f);
                    BaseColorTint = isSnowLeaf
                        ? new Vector3(darkLeafLift * 0.88f, darkLeafLift * 0.95f, darkLeafLift)
                        : new Vector3(darkLeafLift * 1.00f, darkLeafLift * 0.96f, darkLeafLift * 0.78f);
                }
                else
                {
                    var lift = 1.0f;
                    if (!isOpaqueBarkOrTrunk && maxS > 0.03f)
                    {
                        if (hasPreColoredDiffuse && maxS < 0.65f)
                            lift = Math.Clamp(0.86f / maxS, 1.0f, 2.20f);
                        else if (maxS < 0.30f)
                            lift = Math.Clamp(0.34f / maxS, 1.0f, 1.35f);
                    }
                    var tr = Math.Clamp(sr * lift, 0.02f, 1.0f);
                    var tg = Math.Clamp(sg * lift, 0.02f, 1.0f);
                    var tb = Math.Clamp(sb * lift, 0.02f, 1.0f);
                    // On M_FoliageMaster_2023 plants (e.g. ChaparralSage_Purple), Masked Tint only colors flower petals in UE5,
                    // not the green stems/leaves; soften tint over full-color diffuse so leaves stay green instead of black!
                    if (chosenFromMaskedTint && Diffuse[0] is not null && !isGreyLeafTexture)
                    {
                        tr = 1f + (tr - 1f) * 0.55f;
                        tg = 1f + (tg - 1f) * 0.55f;
                        tb = 1f + (tb - 1f) * 0.55f;
                    }
                    BaseColorTint = new Vector3(tr, tg, tb);
                    HasExplicitMaterialLeafColor = true;
                }
            }
            else if (BaseColorTint == Vector3.One
                     && !isOpaqueBarkOrTrunk
                     && !materialInstance.Name.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                     && !materialInstance.Name.Contains("Winter", StringComparison.OrdinalIgnoreCase)
                     && !materialInstance.Name.Contains("Frost", StringComparison.OrdinalIgnoreCase)
                     && !materialInstance.Name.Contains("White", StringComparison.OrdinalIgnoreCase)
                     && !materialInstance.Name.Contains("Ice", StringComparison.OrdinalIgnoreCase)
                     && ((materialInstance.Parent?.Name.Contains("Tree_BaseMaterial", StringComparison.OrdinalIgnoreCase) ?? false)
                         || (!materialInstance.Name.Contains("Palm", StringComparison.OrdinalIgnoreCase)
                             && (materialInstance.Name.Contains("_Leaves_FB", StringComparison.OrdinalIgnoreCase)
                                 || materialInstance.Name.Contains("_Leaf_FB", StringComparison.OrdinalIgnoreCase)))
                         || ((isGreyLeafTexture || (Diffuse[0]?.IsLowSaturation ?? false)) && nameIndicatesFoliage)))
            {
                // Grayscale UE5 fallback tree leaves (e.g. MI_Hera_MediumAlder_Leaves_FB_A_A, MI_Hera_OakUmbrella_Leaves_FB_A_A,
                // M_WildEstate_Tree_BaseMaterial) rely on runtime biome/season color curves instead of static MIC vector params.
                if (materialInstance.Name.Contains("Autumn", StringComparison.OrdinalIgnoreCase)
                    || MatchesWholeToken(materialInstance.Name, "Fall")
                    || materialInstance.Name.Contains("Orange", StringComparison.OrdinalIgnoreCase)
                    || (materialInstance.Name.Contains("BorealConifer", StringComparison.OrdinalIgnoreCase)
                        && materialInstance.Name.EndsWith("_CS", StringComparison.OrdinalIgnoreCase)))
                    BaseColorTint = new Vector3(0.76f, 0.42f, 0.14f);
                else if (materialInstance.Name.Contains("Yellow", StringComparison.OrdinalIgnoreCase)
                         || materialInstance.Name.Contains("Gold", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.82f, 0.66f, 0.18f);
                else if (materialInstance.Name.Contains("Red", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.74f, 0.24f, 0.14f);
                else if (materialInstance.Name.Contains("CypressTree", StringComparison.OrdinalIgnoreCase)
                         || materialInstance.Name.Contains("Vega_Cypress", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.47f, 0.79f, 0.34f);
                else
                    BaseColorTint = new Vector3(0.38f, 0.72f, 0.28f);
            }
            else if (BaseColorTint == Vector3.One
                     && !isOpaqueBarkOrTrunk
                     && !HasExplicitMaterialLeafColor
                     && !isGreyLeafTexture
                     && Diffuse[0] is { IsLowSaturation: false } preColTex
                     && preColTex.AverageSrgbLuma is > 0.04f and < 0.275f)
            {
                // Crushed-dark pre-colored conifer/pine leaf textures (e.g. T_Hera_BlackPine_Leaf_Fallback P50=0.23 sRGB)
                // render far darker than their HLOD impostors without matching UE5 two-sided foliage lift.
                // Recalibrated for single-multiply tint (double-multiply removed from shader_mdi.frag / shader.frag).
                var darkLeafLift = Math.Clamp(0.33f / preColTex.AverageSrgbLuma, 1.0f, 2.45f);
                BaseColorTint = new Vector3(darkLeafLift * 1.00f, darkLeafLift * 0.96f, darkLeafLift * 0.78f);
            }
        }
        else if (IsImpostor && BaseColorTint == Vector3.One)
        {
            // Octahedral tree impostors (e.g. MI_SM_BalsaTree_Impostor, MI_SM_Hera_PlumeriaTree_A_B_Bake_Impostor,
            // MI_SM_MediumAlder_Impostor, MI_SM_Pine1_Impostor) store their canopy color in Color1_Base.
            UUnrealMaterial? impCur = materialInstance;
            var impDepth = 0;
            while (impCur is UMaterialInstanceConstant iMic && impDepth++ < 4)
            {
                FLinearColor? impColor = null;
                FLinearColor? impColor2 = null;
                FLinearColor? impCanopyColor = null;
                FLinearColor? impRnBase = null;
                FLinearColor? impRnHighlight = null;
                var isImpIntentionalBlueOrPink = materialInstance.Name.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
                                                 || materialInstance.Name.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                                                 || materialInstance.Name.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
                                                 || materialInstance.Name.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
                                                 || materialInstance.Name.Contains("Purple", StringComparison.OrdinalIgnoreCase)
                                                 || materialInstance.Name.Contains("Pink", StringComparison.OrdinalIgnoreCase)
                                                 || materialInstance.Name.Contains("Cyan", StringComparison.OrdinalIgnoreCase);
                foreach (var vp in iMic.VectorParameterValues)
                {
                    if (vp.ParameterValue is not { } ic || IsLikelyChannelMaskVector(ic)) continue;
                    var pn = (vp.Name ?? string.Empty).Trim();
                    var chroma = MathF.Abs(ic.R - ic.G) + MathF.Abs(ic.G - ic.B) + MathF.Abs(ic.R - ic.B);
                    var isBogusBlue = !isImpIntentionalBlueOrPink && ic.B > 0.42f && ic.R < 0.14f && ic.G < 0.12f && ic.B > ic.R * 2.5f && ic.B > ic.G * 2.5f;
                    if (chroma <= 0.035f || isBogusBlue) continue;
                    if (impCanopyColor is null && (pn.Equals("Canopy Color", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Canopy_Color", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("CanopyColor", StringComparison.OrdinalIgnoreCase)
                                                   || (pn.Equals("BaseColor Multiplier", StringComparison.OrdinalIgnoreCase)
                                                       && ((Diffuse[0]?.IsLowSaturation ?? false)
                                                           || chroma > 0.35f
                                                           || MathF.Min(ic.R, MathF.Min(ic.G, ic.B)) < 0.60f))))
                    {
                        impCanopyColor = ic;
                    }
                    else if (impRnBase is null && pn.Equals("RN_Color2_BaseColor", StringComparison.OrdinalIgnoreCase))
                    {
                        impRnBase = ic;
                    }
                    else if (impRnHighlight is null && pn.Equals("RN_Color1_Highlight", StringComparison.OrdinalIgnoreCase))
                    {
                        impRnHighlight = ic;
                    }
                    else if (impColor is null && (pn.Equals("Color1_Base", StringComparison.OrdinalIgnoreCase)
                                                  || pn.Equals("Color", StringComparison.OrdinalIgnoreCase)
                                                  || pn.Equals("LeafColor", StringComparison.OrdinalIgnoreCase)
                                                  || pn.Equals("TreeColor", StringComparison.OrdinalIgnoreCase)))
                    {
                        impColor = ic;
                    }
                    else if (impColor2 is null && (pn.Equals("Color2_Lit", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Color_2", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("LeafTint", StringComparison.OrdinalIgnoreCase)
                                                   || pn.Equals("Leaf_Tint", StringComparison.OrdinalIgnoreCase)))
                    {
                        impColor2 = ic;
                    }
                }
                FLinearColor? chosenImp = impCanopyColor;
                if (chosenImp is null && impRnBase is { } irb)
                    chosenImp = impRnHighlight is { } irh
                        ? new FLinearColor(irb.R * 0.60f + irh.R * 0.40f, irb.G * 0.60f + irh.G * 0.40f, irb.B * 0.60f + irh.B * 0.40f, 1f)
                        : irb;
                chosenImp ??= impRnHighlight;
                if (chosenImp is null && impColor is { } ic1 && impColor2 is { } ic2)
                    chosenImp = new FLinearColor(ic1.R * 0.45f + ic2.R * 0.55f, ic1.G * 0.45f + ic2.G * 0.55f, ic1.B * 0.45f + ic2.B * 0.55f, 1f);
                chosenImp ??= impColor ?? impColor2;
                if (chosenImp is { } fc)
                {
                    var sr = MathF.Pow(Math.Clamp(fc.R, 0f, 1.0f), 1f / 2.2f);
                    var sg = MathF.Pow(Math.Clamp(fc.G, 0f, 1.0f), 1f / 2.2f);
                    var sb = MathF.Pow(Math.Clamp(fc.B, 0f, 1.0f), 1f / 2.2f);
                    BaseColorTint = new Vector3(
                        Math.Clamp(sr, 0.02f, 1.0f),
                        Math.Clamp(sg, 0.02f, 1.0f),
                        Math.Clamp(sb, 0.02f, 1.0f));
                    HasExplicitMaterialLeafColor = true;
                    break;
                }
                if (!Cache.MaterialCache.TryLoadParentCached(iMic.Parent?.ResolvedObject, out var nextI) || nextI is null)
                    break;
                impCur = nextI;
            }

            if (BaseColorTint == Vector3.One
                && !materialInstance.Name.Contains("Snow", StringComparison.OrdinalIgnoreCase)
                && !materialInstance.Name.Contains("Winter", StringComparison.OrdinalIgnoreCase)
                && !materialInstance.Name.Contains("Frost", StringComparison.OrdinalIgnoreCase)
                && !materialInstance.Name.Contains("Dead", StringComparison.OrdinalIgnoreCase)
                && ((Diffuse[0]?.IsLowSaturation ?? false)
                    || materialInstance.Name.Contains("Alder", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Umbrella_Tree", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("UmbrellaTree", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Oak_Tree", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("OakTree", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Maple_Tree", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("MapleTree", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Katsura", StringComparison.OrdinalIgnoreCase)))
            {
                if (materialInstance.Name.Contains("Cherry", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Pink", StringComparison.OrdinalIgnoreCase)
                    || materialInstance.Name.Contains("Blossom", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.88f, 0.46f, 0.68f);
                else if (materialInstance.Name.Contains("Autumn", StringComparison.OrdinalIgnoreCase)
                         || materialInstance.Name.Contains("Orange", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.76f, 0.42f, 0.14f);
                else if (materialInstance.Name.Contains("Yellow", StringComparison.OrdinalIgnoreCase)
                         || materialInstance.Name.Contains("Gold", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.82f, 0.66f, 0.18f);
                else if (materialInstance.Name.Contains("Red", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.74f, 0.24f, 0.14f);
                else if (materialInstance.Name.Contains("CypressTree", StringComparison.OrdinalIgnoreCase)
                         || materialInstance.Name.Contains("Vega_Cypress", StringComparison.OrdinalIgnoreCase))
                    BaseColorTint = new Vector3(0.47f, 0.79f, 0.34f);
                else
                    BaseColorTint = new Vector3(0.38f, 0.72f, 0.28f);
            }
        }
        else if (isOpaqueBarkOrTrunk && BaseColorTint == Vector3.One)
        {
            UUnrealMaterial? barkCur = materialInstance;
            var barkDepth = 0;
            while (barkCur is UMaterialInstanceConstant bMic && barkDepth++ < 3)
            {
                foreach (var vp in bMic.VectorParameterValues)
                {
                    if (vp.ParameterValue is not { } bc || IsLikelyChannelMaskVector(bc)) continue;
                    var pn = (vp.Name ?? string.Empty).Trim();
                    if (pn.Equals("Trunk_Color", StringComparison.OrdinalIgnoreCase)
                        || pn.Equals("Bark_Color", StringComparison.OrdinalIgnoreCase)
                        || pn.Equals("BarkColor", StringComparison.OrdinalIgnoreCase)
                        || pn.Equals("TrunkColor", StringComparison.OrdinalIgnoreCase))
                    {
                        if (bc.R > 0.005f || bc.G > 0.005f || bc.B > 0.005f)
                        {
                            BaseColorTint = new Vector3(
                                Math.Clamp(MathF.Pow(Math.Clamp(bc.R, 0f, 1.5f), 1f / 2.2f) * 1.15f, 0.08f, 1.15f),
                                Math.Clamp(MathF.Pow(Math.Clamp(bc.G, 0f, 1.5f), 1f / 2.2f) * 1.15f, 0.08f, 1.15f),
                                Math.Clamp(MathF.Pow(Math.Clamp(bc.B, 0f, 1.5f), 1f / 2.2f) * 1.15f, 0.08f, 1.15f));
                        }
                        barkDepth = 99;
                        break;
                    }
                }
                if (barkDepth >= 99 || !Cache.MaterialCache.TryLoadParentCached(bMic.Parent?.ResolvedObject, out var nextB) || nextB is null)
                    break;
                barkCur = nextB;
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
                // Walk child -> immediate parent chain for explicit L1 Tint (Expand) / TintColor on grayscale-base props
                UUnrealMaterial? tintCur = materialInstance;
                var tintDepth = 0;
                var foundTint = false;
                while (tintCur is UMaterialInstanceConstant tintMic && tintDepth++ < 3 && !foundTint)
                {
                    foreach (var vecParam in tintMic.VectorParameterValues)
                    {
                        if (vecParam.ParameterValue is not { } c) continue;
                        if (IsLikelyChannelMaskVector(c)) continue;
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
                    if (!Cache.MaterialCache.TryLoadParentCached(tintMic.Parent?.ResolvedObject, out var nextT) || nextT is null)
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
                        var ePath = candidate.ParameterValue?.ResolvedObject?.GetPathName();
                        if (Cache.TextureCache.TryGetOrCreateByPath(ePath, rejectNonDiffuse: true, out var cachedEm))
                        {
                            if (cachedEm is not null)
                            {
                                Diffuse[0] = cachedEm;
                                break;
                            }
                        }
                        else if (candidate.ParameterValue?.Load<UTexture2D>() is { } eTex
                                 && !MaterialMappings.IsLikelyNonDiffuseTexture(eTex)
                                 && Cache.TextureCache.GetOrCreate(eTex) is { } created)
                        {
                            Diffuse[0] = created;
                            break;
                        }
                    }
                }
            }

            if (Diffuse[0] is null && !isArchWindowGlass)
            {
                // Detect RVT-driven ground grass (e.g. HeliosTerrain_SpawnGrass_*, Parent=Asteria_Terrain_Mat_Biome)
                // NEVER treat Gravel/Scatter/Pebble/BlackSand ground scatter meshes as green biome grass!
                var isSpawnGrass = !isGroundScatterOrGravel && (
                                   materialInstance.Name.Contains("SpawnGrass", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("MeshGrass", StringComparison.OrdinalIgnoreCase)
                                   || materialInstance.Name.Contains("LeafyGrass", StringComparison.OrdinalIgnoreCase)
                                   || (materialInstance.Parent?.Name.Contains("Terrain_Mat_Biome", StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (materialInstance.Parent?.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase) ?? false));
                if (isSpawnGrass)
                {
                    IsBiomeGrass = true;
                    BaseColorTint = new Vector3(0.32f, 0.58f, 0.18f);
                }
                else
                {
                    // Walk child -> parent chain for fallback color on lamps/glass/solid props!
                    // Reject channel masks (1,0,0)/(0,1,0)/(0,0,1), debug/FX/rim/SSS params, and deep master defaults!
                    UUnrealMaterial? vecCur = materialInstance;
                    var vecDepth = 0;
                    FLinearColor? priorityColor = null;
                    FLinearColor? genericColor = null;
                    while (vecCur is UMaterialInstanceConstant vMic && vecDepth++ < 4 && priorityColor is null)
                    {
                        foreach (var vecParam in vMic.VectorParameterValues)
                        {
                            if (vecParam.ParameterValue is not { } c) continue;
                            if (IsLikelyChannelMaskVector(c)) continue;
                            if (c.R <= 0.02f && c.G <= 0.02f && c.B <= 0.02f) continue;

                            var pName = (vecParam.Name ?? string.Empty).Trim();
                            if (IsNonBaseColorVectorParam(pName)) continue;
                            if (!isLightOrLamp && pName.Contains("Emissive", StringComparison.OrdinalIgnoreCase)) continue;

                            if (pName.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Base_Color", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Base Color", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Color Base", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("DiffuseColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("AlbedoColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("PaintColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("MainColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("SolidColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Color", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("TintColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("L1 Tint (Expand)", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("L1 Tint  (Expand)", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("BaseColorOpaque", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("BaseColorOpaqueFill", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Glass_Color_Day", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("GlassColor_Day", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("AsphaltColor", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Road_Color", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Trunk_Color", StringComparison.OrdinalIgnoreCase)
                                || pName.Equals("Bark_Color", StringComparison.OrdinalIgnoreCase))
                            {
                                priorityColor = c;
                                break;
                            }
                            else if (genericColor is null && vecDepth <= 2
                                     && (pName.Contains("Color", StringComparison.OrdinalIgnoreCase)
                                         || pName.Contains("Tint", StringComparison.OrdinalIgnoreCase)
                                         || pName.Contains("Albedo", StringComparison.OrdinalIgnoreCase)))
                            {
                                genericColor = c;
                            }
                        }

                        if (!Cache.MaterialCache.TryLoadParentCached(vMic.Parent?.ResolvedObject, out var nextParent) || nextParent is null)
                            break;
                        vecCur = nextParent;
                    }

                    if ((priorityColor ?? genericColor) is { } chosenFallback)
                    {
                        BaseColorTint = new Vector3(
                            Math.Clamp(MathF.Pow(Math.Clamp(chosenFallback.R, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                            Math.Clamp(MathF.Pow(Math.Clamp(chosenFallback.G, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                            Math.Clamp(MathF.Pow(Math.Clamp(chosenFallback.B, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f));
                    }
                }
            }
            }
        }

        // Any untextured ground grass material (MI_Delilah_Grass_Nanite, MI_Delilah_LeafyGrass_A_A, MI_Grass_Helios_*, SpawnGrass) uses RVT biome color!
        // Never mark rocks or cliffs (e.g. MI_Delilah_Cliff_TealGrass) as IsBiomeGrass!
        if (Diffuse[0] is null && !IsBiomeGrass && !isGroundScatterOrGravel && !isRockOrCliff && !IsTerrainRock && !isOpaqueBarkOrTrunk && (
            materialInstance.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase)
            || (materialInstance.Parent?.Name.Contains("Terrain_Mat_Biome", StringComparison.OrdinalIgnoreCase) ?? false)
            || (materialInstance.Parent?.Name.Contains("Grass", StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            IsBiomeGrass = true;
            if (BaseColorTint == Vector3.One)
                BaseColorTint = new Vector3(0.32f, 0.58f, 0.18f);
        }

        if (isVehicleWheel && !isVehicleGlass && !isVehicleLens)
        {
            // M_WheelParent_Simple (MI_Wheel_OEM, etc.) blends dark tire rubber + dark metallic alloy spokes via Rim_ColorA/Base.
            // Without tinting, grayscale OEM_D/Tire_Swarm_Tyr_D renders chalky white!
            var isTireOnly = materialInstance.Name.Contains("Tire", StringComparison.OrdinalIgnoreCase)
                             || materialInstance.Name.Contains("Rubber", StringComparison.OrdinalIgnoreCase);
            if (isTireOnly)
            {
                BaseColorTint = new Vector3(0.14f, 0.14f, 0.15f);
            }
            else if (BaseColorTint == Vector3.One)
            {
                BaseColorTint = new Vector3(0.24f, 0.25f, 0.27f);
            }
            // Don't alpha-cut solid tires when M_WheelParent_Simple is BLEND_Masked without a dedicated cutout alpha!
            if (OpacityMask is null)
                IsMasked = false;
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

        // Prevent Diffuse textures from leaking into SpecularMasks (e.g. CUE4Parse AllLayersNoRef on Vista/Tripo materials)
        var clearedAnySpec = false;
        for (var si = 0; si < SpecularMasks.Length; si++)
        {
            if (SpecularMasks[si] is not null && (ReferenceEquals(SpecularMasks[si], Diffuse[si]) || ReferenceEquals(SpecularMasks[si], Diffuse[0])))
            {
                SpecularMasks[si] = null;
                clearedAnySpec = true;
            }
        }
        if (clearedAnySpec && SpecularMasks.All(s => s is null))
            HasRealSpecularMap = false;

        // Ensure Vista mountains, Tripo meshes, landmass cliffs, dirt/asphalt roads, and natural stone/cliffs remain matte (never fake chrome)
        if (materialInstance.Name.Contains("Vista", StringComparison.OrdinalIgnoreCase)
            || materialInstance.Name.Contains("tripo_", StringComparison.OrdinalIgnoreCase)
            || materialInstance.Name.Contains("Mountain", StringComparison.OrdinalIgnoreCase)
            || materialInstance.Name.Contains("Landmass", StringComparison.OrdinalIgnoreCase)
            || materialInstance.Name.Contains("CliffEdge", StringComparison.OrdinalIgnoreCase)
            || materialInstance.Name.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
            || materialInstance.Name.Contains("Road", StringComparison.OrdinalIgnoreCase)
            || IsTerrainRock
            || IsPropRock)
        {
            IsMatteNaturalSurface = true;
        }

        // Soften DropSmoke flipbook sheets (e.g. M_MergedDropSmoke_Inst1 around MegaWall) into gentle volumetric mist!
        if (IsTranslucent && (materialInstance.Name.Contains("DropSmoke", StringComparison.OrdinalIgnoreCase) || (materialInstance.Parent?.Name.Contains("DropSmoke", StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            IsVolumetricOverlay = true;
            IsVfxMaterial = true;
            IsUnlit = true;
            IsMasked = false;
            AlphaCutoff = 0.05f;
            BaseColorTint = new Vector3(0.84f, 0.88f, 0.94f);
        }

        if (!IsVfxMaterial && (IsVolumetricOverlay || IsAdditive || IsVfxMaterialName(SourceName) || IsVfxMaterialName(BaseMaterialName)))
        {
            IsVfxMaterial = true;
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

        // Allow UE5 CustomPrimitiveData colors on masked foliage, tree impostors, or materials whose root UMaterial
        // reads VectorPrimitiveDataIndexValues — NEVER on opaque bark/trunks, water, glass, RVT terrain cliffs, or when disabled by static switch!
        if (swUsePrimitiveData == false || IsOpaqueBarkOrTrunk || IsWaterSurface || IsTerrainRock || isVehicleGlass || isVehicleLens || isArchWindowGlass)
            AcceptsCustomPrimitiveColor = false;
        else if (swUsePrimitiveData == true || (IsMasked && (nameIndicatesFoliage || isGreyLeafTexture)) || IsImpostor || IsBiomeGrass)
            AcceptsCustomPrimitiveColor = true;

        // Real MegaWall HLOD fallback (e.g. SM_MegaWall_Wall_Top_A_A using MI_MegaWall_Master_3Layer without per-instance TextureData):
        // Match neighboring baked HLOD_5/HLOD_19 warm sandy tan (derived from TD_MegaWall_Trim_A_B TintColorB Col(196,154,119,255)),
        // and force matte non-metallic stone so SpecLayout=1/T_MegaWall_Trim_A_A_S does NOT treat specular R as AO=0.22 or metallic B!
        if (BaseMaterialName.Contains("M_4Layer_Vega_MegaWall", StringComparison.OrdinalIgnoreCase)
            || SourceName.Contains("MI_MegaWall_Master_3Layer", StringComparison.OrdinalIgnoreCase)
            || SourceName.Contains("MI_MegaWall_Pillar", StringComparison.OrdinalIgnoreCase))
        {
            if (BaseColorTint == Vector3.One)
            {
                // Tuned to match neighboring HLOD_5/HLOD_19 RGB identically after the shared HLOD boost (C/R ~ 1.00).
                BaseColorTint = new Vector3(0.705f, 0.615f, 0.554f);
                TintAllLayers = true;
            }
            IsMatteNaturalSurface = true;
            ScalarMetallic = 0.0f;
            ScalarRoughness = 0.88f;
            if (SpecularMaskLayout == 1)
                SpecularMaskLayout = 3; // Avoid reading specular R channel as AO=0.22!
        }

        // Detect UE5 HLOD Flatten material proxies (BaseFlattenMaterialAthena) so black-baked SingleLayerWater
        // surfaces can be restored as clean reflective river water and single-sided HLOD walls/arches never leave see-through holes.
        if (BaseMaterialName.Contains("BaseFlattenMaterial", StringComparison.OrdinalIgnoreCase)
            || SourceName.Contains("BaseFlattenMaterial", StringComparison.OrdinalIgnoreCase))
        {
            IsHlodFlatten = true;
            IsTwoSided = true;
        }

        // Honor authentic UE5 "Modulate Base Color" + "Base Color Multiplier" (e.g. S_ChainLink_Tarp blue tarp!)
        if (swModulateBaseColor == true
            && baseColorMultiplierVec is { } bcm
            && BaseColorTint == Vector3.One
            && !nameIndicatesImpostor
            && !nameIndicatesFoliage
            && !isOpaqueBarkOrTrunk
            && !isRockOrCliff
            && !IsWaterSurface
            && (MathF.Abs(bcm.R - 1f) > 0.02f || MathF.Abs(bcm.G - 1f) > 0.02f || MathF.Abs(bcm.B - 1f) > 0.02f))
        {
            BaseColorTint = new Vector3(
                Math.Clamp(MathF.Pow(Math.Clamp(bcm.R, 0.005f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                Math.Clamp(MathF.Pow(Math.Clamp(bcm.G, 0.005f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                Math.Clamp(MathF.Pow(Math.Clamp(bcm.B, 0.005f, 1.5f), 1f / 2.2f), 0.05f, 1.25f));
            TintAllLayers = true;
        }

        // Fix untextured DirtMound / PepperPuzzle_Mound (e.g. M_HugeHotPepper_BirghtCalm_DirtMound & _Darker)
        // using real game soil texture + authentic earthy brown tint instead of raw purple/yellow RVT override!
        if (SourceName.Contains("DirtMound", StringComparison.OrdinalIgnoreCase)
            || SourceName.Contains("PepperPuzzle_Mound", StringComparison.OrdinalIgnoreCase)
            || (BaseMaterialName.Contains("M_HugeHotPepper", StringComparison.OrdinalIgnoreCase)
                && SourceName.Contains("Mound", StringComparison.OrdinalIgnoreCase)))
        {
            IsMatteNaturalSurface = true;
            ScalarMetallic = 0.0f;
            ScalarRoughness = 0.92f;
            var isDarkerMound = SourceName.Contains("Darker", StringComparison.OrdinalIgnoreCase);
            var boundRealSoil = false;
            if (Diffuse[0] is null
                || IsPlaceholderBaseTextureName(DiffuseTexName)
                || (DiffuseTexName.Contains("GiantPepper_A_D", StringComparison.OrdinalIgnoreCase) && !DiffuseTexName.Contains("Mound", StringComparison.OrdinalIgnoreCase)))
            {
                var soilDiffPath = FallbackSoilDiffusePath ?? "/BRCoreMaterials/Shared/Hermes/Terrain/Textures/T_Hermes_ForestFloor_A_D.T_Hermes_ForestFloor_A_D";
                var soilNormPath = FallbackSoilNormalPath ?? "/BRCoreMaterials/Shared/Hermes/Terrain/Textures/T_Hermes_ForestFloor_A_N.T_Hermes_ForestFloor_A_N";
                if (Cache.TextureCache.TryGetOrCreateByPath(soilDiffPath, rejectNonDiffuse: true, out var soilTex, 512) && soilTex is not null)
                {
                    Diffuse[0] = soilTex;
                    DiffuseTexName = soilTex.DebugName ?? "T_Hermes_ForestFloor_A_D";
                    boundRealSoil = true;
                }
                else if (Cache.TextureCache.PackageTextureLoader?.Invoke(soilDiffPath) is { } loadedSoilDiff
                         && Cache.TextureCache.GetOrCreate(loadedSoilDiff, 512) is { } soilGlDiff)
                {
                    Diffuse[0] = soilGlDiff;
                    DiffuseTexName = loadedSoilDiff.Name;
                    boundRealSoil = true;
                }
                if (Normals[0] is null)
                {
                    if (Cache.TextureCache.TryGetOrCreateByPath(soilNormPath, rejectNonDiffuse: false, out var soilNorm, 512) && soilNorm is not null)
                    {
                        Normals[0] = soilNorm;
                        NormalTexName = soilNorm.DebugName ?? "T_Hermes_ForestFloor_A_N";
                    }
                    else if (Cache.TextureCache.PackageTextureLoader?.Invoke(soilNormPath) is { } loadedSoilNorm
                             && Cache.TextureCache.GetOrCreate(loadedSoilNorm, 512) is { } soilGlNorm)
                    {
                        Normals[0] = soilGlNorm;
                        NormalTexName = loadedSoilNorm.Name;
                    }
                }
            }
            // Note: M_HugeHotPepper_BirghtCalm_DirtMound_Darker's "Dirt Mound Color Mult" (Lin 0.313, 0.225, 0.2965)
            // is authored to tint an orange-brown partial blend layer — multiplying it across the entire ForestFloor soil turns mounds purple!
            // Keep warm earthy soil balance unless Diffuse[0] came from an authored mound diffuse texture.
            var useAuthoredMoundTint = m4LayerL1Tint is { } mt
                                       && !boundRealSoil
                                       && mt.R >= mt.B;
            BaseColorTint = useAuthoredMoundTint
                ? new Vector3(
                    Math.Clamp(MathF.Pow(Math.Clamp(m4LayerL1Tint!.Value.R, 0.01f, 1.5f), 1f / 2.2f), 0.15f, 1.20f),
                    Math.Clamp(MathF.Pow(Math.Clamp(m4LayerL1Tint.Value.G, 0.01f, 1.5f), 1f / 2.2f), 0.15f, 1.20f),
                    Math.Clamp(MathF.Pow(Math.Clamp(m4LayerL1Tint.Value.B, 0.01f, 1.5f), 1f / 2.2f), 0.15f, 1.20f))
                : boundRealSoil
                    ? (isDarkerMound ? new Vector3(0.76f, 0.50f, 0.34f) : new Vector3(0.98f, 0.68f, 0.46f))
                    : (isDarkerMound ? new Vector3(0.58f, 0.44f, 0.36f) : new Vector3(0.74f, 0.56f, 0.44f));
        }

        // Exempt all vegetation/crop asset classes from SSAO halos when EnableFoliageAmbientOcclusion == false
        if (!isOpaqueBarkOrTrunk && !IsWaterSurface && !IsVolumetricOverlay)
        {
            var folCheckName = $"{SourceName} {BaseMaterialName}";
            if (folCheckName.Contains("ScatterPepper", StringComparison.OrdinalIgnoreCase)
                || folCheckName.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
                || folCheckName.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                || folCheckName.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
                || folCheckName.Contains("Wheat", StringComparison.OrdinalIgnoreCase)
                || MatchesWholeToken(folCheckName, "Crop")
                || MatchesWholeToken(folCheckName, "Crops")
                || MatchesWholeToken(folCheckName, "Bush")
                || MatchesWholeToken(folCheckName, "Fern")
                || MatchesWholeToken(folCheckName, "Shrub")
                || MatchesWholeToken(folCheckName, "Hedge")
                || MatchesWholeToken(folCheckName, "Vine")
                || MatchesWholeToken(folCheckName, "Weed")
                || MatchesWholeToken(folCheckName, "Flower")
                || MatchesWholeToken(folCheckName, "Corn")
                || MatchesWholeToken(folCheckName, "Reed")
                || MatchesWholeToken(folCheckName, "Kelp")
                || MatchesWholeToken(folCheckName, "Leaf")
                || MatchesWholeToken(folCheckName, "Grass"))
            {
                IsTwoSidedFoliage = true;
            }
        }

        // Fill missing secondary layer slots with Diffuse[0] (NOT blank grey DefaultDiffuse!) so UV1 >= 1 never turns grey
        // Apply M_4Layer / architectural L1 Tint Color A when Diffuse[0] is missing, placeholder (T_BaseColor), or neutral greyscale!
        if (BaseColorTint == Vector3.One
            && m4LayerL1Tint is { } l1t
            && !nameIndicatesFoliage
            && !isOpaqueBarkOrTrunk
            && (Diffuse[0] is null
                || Diffuse[0]!.IsLowSaturation
                || IsPlaceholderBaseTextureName(DiffuseTexName)
                || DiffuseTexName.Equals("T_BaseColor", StringComparison.OrdinalIgnoreCase)))
        {
            BaseColorTint = new Vector3(
                Math.Clamp(MathF.Pow(Math.Clamp(l1t.R, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                Math.Clamp(MathF.Pow(Math.Clamp(l1t.G, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f),
                Math.Clamp(MathF.Pow(Math.Clamp(l1t.B, 0f, 1.5f), 1f / 2.2f), 0.05f, 1.25f));
        }

        // Universal VFX / Glass / Frozen Lake / Untextured Emissive classification before default fill
        if (!IsShadowProxy)
        {
            var matCombo = $"{SourceName} {BaseMaterialName}";
            if (Diffuse[0] is null && (matCombo.Contains("Waterfall", StringComparison.OrdinalIgnoreCase)
                                        || matCombo.Contains("WhiteWater", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var candidate in fallbackCandidates)
                {
                    var pName = candidate.Name ?? string.Empty;
                    if (!pName.Contains("WhiteWater2_Texture", StringComparison.OrdinalIgnoreCase)
                        && !pName.Contains("WhiteWaterMain_Texture", StringComparison.OrdinalIgnoreCase)
                        && !pName.Contains("Foam_Texture", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var wfPath = candidate.ParameterValue?.ResolvedObject?.GetPathName();
                    if (Cache.TextureCache.TryGetOrCreateByPath(wfPath, rejectNonDiffuse: false, out var wfTex) && wfTex is not null)
                    {
                        Diffuse[0] = wfTex;
                        DiffuseTexName = candidate.ParameterValue?.ResolvedObject?.Name.Text ?? pName;
                        break;
                    }
                    if (candidate.ParameterValue?.Load<UTexture2D>() is { } loadedWf
                        && Cache.TextureCache.GetOrCreate(loadedWf) is { } wfGl)
                    {
                        Diffuse[0] = wfGl;
                        DiffuseTexName = loadedWf.Name;
                        break;
                    }
                }
            }

            if ((matCombo.Contains("DropSmoke", StringComparison.OrdinalIgnoreCase)
                 || matCombo.Contains("Industrial_Smoke", StringComparison.OrdinalIgnoreCase)
                 || matCombo.Contains("FallingMist", StringComparison.OrdinalIgnoreCase))
                && !IsWaterSurface)
            {
                IsVolumetricOverlay = true;
                IsTranslucent = true;
                IsMasked = false;
                IsAdditive = false;
            }
            else if (matCombo.Contains("BreakableGlass", StringComparison.OrdinalIgnoreCase)
                     && !SourceName.Contains("Frame", StringComparison.OrdinalIgnoreCase)
                     && !SourceName.Contains("Mullion", StringComparison.OrdinalIgnoreCase)
                     && !SourceName.Contains("Opaque", StringComparison.OrdinalIgnoreCase))
            {
                IsArchWindowGlass = true;
                IsTranslucent = true;
                IsMasked = false;
            }
            else if (Diffuse[0] is null
                     && BaseColorTint != Vector3.One
                     && !IsWaterSurface
                     && matCombo.Contains("Emissive", StringComparison.OrdinalIgnoreCase))
            {
                IsUnlit = true;
                if (EmissiveColor == Vector3.Zero)
                    EmissiveColor = BaseColorTint * 1.15f;
            }
        }

        ApplyFrontendLobbyFallback(SourceName, BaseMaterialName);
        TryApplyCompanionMaterialBaking(materialInstance);
        ApplyCharacterSpecialMaterials(materialInstance);
        FillWithDefaults(Diffuse, Diffuse[0] ?? DefaultDiffuse.Value);
        FillWithDefaults(Normals, Normals[0] ?? DefaultNormal.Value);
        FillWithDefaults(SpecularMasks, SpecularMasks[0] ?? DefaultSpecular.Value);
        CanUseTreeWpo = ComputeCanUseTreeWpo();
    }

}
