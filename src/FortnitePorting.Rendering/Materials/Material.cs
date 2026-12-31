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
    public Texture2D?[] Diffuse = new Texture2D[4];
    public Texture2D?[] Normals = new Texture2D[4];
    public Texture2D?[] SpecularMasks = new Texture2D[4];
    public Texture2D? OpacityMask;
    public Texture2D? Emissive;
    public Texture2D? MaterialMask;
    public Texture2D? ShadedDiffuse;
    public string MaterialMaskTexName = string.Empty;
    public float ToonShadedDarkening = 0.52f;
    public float ToonRimStrength = 1.0f;
    public bool ToonUseSpec = true;
    public Vector4 SkinColor = Vector4.Zero;
    public bool DisableSkinShader;
    public bool IsCompanionFurShell;
    public Texture2D? FurShellMap;
    public float FurShellMaxLength = 0.016f;
    public Vector3 EmissiveColor = Vector3.Zero;
    public int OpacityMaskChannel; // 0=R, 1=G, 2=B (used by UE5 P_FN_Base_2022 SFX_Mask + M_FoliageMaster_2023 SMR_Texture.G)
    public int OpacityMaskLayerMask = 0xF; // bitmask of layers (0..3) that apply OpacityMask
    public int SfxLayer2MaskChannel = -1; // -1=none, 0=R, 1=G, 2=B (UE5 P_FN_Base_2022 SFX Layer 2 Mask Ch in OpacityMask/SFX_Mask)
    public int SfxEmissiveChannel = -1;   // -1=none, 0=R, 1=G, 2=B (UE5 P_FN_Base_2022 SFX_Emissive_Ch in OpacityMask/SFX_Mask)
    public int SpecularMaskLayout;        // 0=FN SMR(Spec,Metal,Rough), 1=ORM(AO,Rough,Metal), 2=MRA(Metal,Rough,AO), 3=SDR
    public bool SwizzleRoughnessToGreen;  // true => SRM (R=Spec, G=Roughness, B=Metallic)
    public float RoughnessMin;
    public float RoughnessMax = 1f;
    public float ScalarMetallic = -1f;
    public float ScalarRoughness = -1f;
    public float ClearCoatWeight;
    public float ClearCoatRoughness = 0.08f;
    /// <summary>Compact shader ShadingModel ID: 0=DefaultLit, 1=SubsurfaceProfile, 2=Hair, 3=Cloth/Fur, 4=Eye, 5=ClearCoat.</summary>
    public int ShadingModelId;
    public bool HasRealSpecularMap;
    public string SpecularTexName = string.Empty;
    public bool IsVehicleLightMask;
    public bool IsTwoSided;
    public string BaseMaterialName = string.Empty;
    public string DiffuseTexName = string.Empty;
    public string NormalTexName = string.Empty;
    public bool UseLayers;
    public int MaxLayer;
    public bool IsMasked;
    public bool IsTranslucent;
    public bool IsAdditive;
    public bool IsModulate;
    public bool IsHlodFlatten;
    public bool IsVolumetricOverlay;
    public bool IsSplineRoad;
    public int DirtPathEndMode; // 0=middle, 1=End (V->0 fade), 2=End_Inverted (V->1 fade)
    public bool CanUseTreeWpo;
    public bool IsVfxMaterial;
    public bool IsTwoSidedFoliage;
    public bool IsUnlit;
    public bool IsImpostor;
    public bool IsShadowProxy;
    public bool IsTerrainRock;
    public bool IsPropRock;
    public bool SuppressRvtGrass;
    public bool HasTopSnow;
    public bool IsBiomeGrass;
    public bool IsMossyCover;
    public bool IsWaterSurface;
    public bool IsPlanarReflective;
    public bool IsArchWindowGlass;
    public bool TintAllLayers;
    public bool IsMatteNaturalSurface;
    public bool AcceptsCustomPrimitiveColor;
    public bool ExplicitlyUsesPrimitiveData;
    public bool HasExplicitMaterialLeafColor;
    public bool IsOpaqueBarkOrTrunk;
    public bool IsPreColoredFoliage;
    public bool HasSfxTint;
    public float SnowAmount;
    public float ImpostorFramesXY;
    public float ImpostorMeshSize;
    public bool ImpostorBaseColorIsSrgb;
    public Vector3 ImpostorPivotOffset = Vector3.Zero;
    public string SourceName = string.Empty;
    public float AlphaCutoff = 0.33f;
    public Vector3 BaseColorTint = Vector3.One;
    public int GpuMaterialIndex = -1;
    public int GpuMaterialGeneration;
    private Material[]? _singleArray;
    public Material[] SingleArray => _singleArray ??= [this];

    public static string? FallbackSoilDiffusePath;
    public static string? FallbackSoilNormalPath;

    public static Lazy<Texture2D> DefaultDiffuse = CreateDefaultDiffuseLazy();
    public static Lazy<Texture2D> DefaultNormal = CreateDefaultNormalLazy();
    public static Lazy<Texture2D> DefaultSpecular = CreateDefaultSpecularLazy();

    private static Lazy<Texture2D> CreateDefaultDiffuseLazy() => new(() =>
    {
        var texture = new Texture2D(1, 1, [178, 178, 178, 255]);
        texture.Generate();
        return texture;
    });

    private static Lazy<Texture2D> CreateDefaultNormalLazy() => new(() =>
    {
        var texture = new Texture2D(1, 1, [128, 128, 255, 255]);
        texture.Generate();
        return texture;
    });

    private static Lazy<Texture2D> CreateDefaultSpecularLazy() => new(() =>
    {
        var texture = new Texture2D(1, 1, [0, 0, 255, 255]);
        texture.Generate();
        return texture;
    });

    public static void ResetDefaultTextures()
    {
        if (DefaultDiffuse.IsValueCreated) DefaultDiffuse.Value.Delete();
        if (DefaultNormal.IsValueCreated) DefaultNormal.Value.Delete();
        if (DefaultSpecular.IsValueCreated) DefaultSpecular.Value.Delete();
        DefaultDiffuse = CreateDefaultDiffuseLazy();
        DefaultNormal = CreateDefaultNormalLazy();
        DefaultSpecular = CreateDefaultSpecularLazy();
        _cachedMatShader = null;
    }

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

    public Material Clone()
    {
        var copy = new Material
        {
            OpacityMask = OpacityMask,
            Emissive = Emissive,
            MaterialMask = MaterialMask,
            ShadedDiffuse = ShadedDiffuse,
            MaterialMaskTexName = MaterialMaskTexName,
            ToonShadedDarkening = ToonShadedDarkening,
            ToonRimStrength = ToonRimStrength,
            ToonUseSpec = ToonUseSpec,
            SkinColor = SkinColor,
            DisableSkinShader = DisableSkinShader,
            CompanionRootMic = CompanionRootMic,
            IsCompanionFurShell = IsCompanionFurShell,
            FurShellMap = FurShellMap,
            FurShellMaxLength = FurShellMaxLength,
            EmissiveColor = EmissiveColor,
            OpacityMaskChannel = OpacityMaskChannel,
            OpacityMaskLayerMask = OpacityMaskLayerMask,
            SfxLayer2MaskChannel = SfxLayer2MaskChannel,
            SfxEmissiveChannel = SfxEmissiveChannel,
            SpecularMaskLayout = SpecularMaskLayout,
            SwizzleRoughnessToGreen = SwizzleRoughnessToGreen,
            RoughnessMin = RoughnessMin,
            RoughnessMax = RoughnessMax,
            ScalarMetallic = ScalarMetallic,
            ScalarRoughness = ScalarRoughness,
            ClearCoatWeight = ClearCoatWeight,
            ClearCoatRoughness = ClearCoatRoughness,
            ShadingModelId = ShadingModelId,
            HasRealSpecularMap = HasRealSpecularMap,
            SpecularTexName = SpecularTexName,
            IsVehicleLightMask = IsVehicleLightMask,
            IsTwoSided = IsTwoSided,
            BaseMaterialName = BaseMaterialName,
            DiffuseTexName = DiffuseTexName,
            NormalTexName = NormalTexName,
            UseLayers = UseLayers,
            MaxLayer = MaxLayer,
            IsMasked = IsMasked,
            IsTranslucent = IsTranslucent,
            IsAdditive = IsAdditive,
            IsModulate = IsModulate,
            IsHlodFlatten = IsHlodFlatten,
            IsVolumetricOverlay = IsVolumetricOverlay,
            IsSplineRoad = IsSplineRoad,
            DirtPathEndMode = DirtPathEndMode,
            CanUseTreeWpo = CanUseTreeWpo,
            IsVfxMaterial = IsVfxMaterial,
            IsTwoSidedFoliage = IsTwoSidedFoliage,
            IsUnlit = IsUnlit,
            IsImpostor = IsImpostor,
            IsShadowProxy = IsShadowProxy,
            IsTerrainRock = IsTerrainRock,
            IsPropRock = IsPropRock,
            SuppressRvtGrass = SuppressRvtGrass,
            HasTopSnow = HasTopSnow,
            IsBiomeGrass = IsBiomeGrass,
            IsMossyCover = IsMossyCover,
            IsWaterSurface = IsWaterSurface,
            IsPlanarReflective = IsPlanarReflective,
            IsArchWindowGlass = IsArchWindowGlass,
            TintAllLayers = TintAllLayers,
            IsMatteNaturalSurface = IsMatteNaturalSurface,
            AcceptsCustomPrimitiveColor = AcceptsCustomPrimitiveColor,
            ExplicitlyUsesPrimitiveData = ExplicitlyUsesPrimitiveData,
            HasExplicitMaterialLeafColor = HasExplicitMaterialLeafColor,
            IsOpaqueBarkOrTrunk = IsOpaqueBarkOrTrunk,
            IsPreColoredFoliage = IsPreColoredFoliage,
            HasSfxTint = HasSfxTint,
            SnowAmount = SnowAmount,
            ImpostorFramesXY = ImpostorFramesXY,
            ImpostorMeshSize = ImpostorMeshSize,
            ImpostorBaseColorIsSrgb = ImpostorBaseColorIsSrgb,
            ImpostorPivotOffset = ImpostorPivotOffset,
            SourceName = SourceName,
            AlphaCutoff = AlphaCutoff,
            BaseColorTint = BaseColorTint
        };
        Array.Copy(Diffuse, copy.Diffuse, Diffuse.Length);
        Array.Copy(Normals, copy.Normals, Normals.Length);
        Array.Copy(SpecularMasks, copy.SpecularMasks, SpecularMasks.Length);
        return copy;
    }

    public int GetRvtMode()
    {
        var hasSnow = HasTopSnow;
        if ((IsMasked || IsImpostor) && !IsOpaqueBarkOrTrunk)
        {
            if (hasSnow) return IsPreColoredFoliage ? 9 : 8;
            if (IsPreColoredFoliage) return 7;
        }
        return IsWaterSurface ? 3
            : IsBiomeGrass ? 2
            : HasTopSnow ? 6
            : IsMossyCover ? 5
            : IsTerrainRock ? 1
            : IsPropRock ? 4
            : (SourceName.Contains("DirtMound", StringComparison.OrdinalIgnoreCase)
               || SourceName.Contains("CropRow", StringComparison.OrdinalIgnoreCase)
               || SourceName.Contains("PepperPuzzle_Mound", StringComparison.OrdinalIgnoreCase)
               || SourceName.Contains("TilledSoil", StringComparison.OrdinalIgnoreCase)
               || SourceName.Contains("FarmMound", StringComparison.OrdinalIgnoreCase)) ? 10
            : 0;
    }
    

    private bool ComputeCanUseTreeWpo()
    {
        if (IsOpaqueBarkOrTrunk || IsImpostor || IsShadowProxy || IsWaterSurface || IsArchWindowGlass
            || IsSplineRoad || IsVolumetricOverlay || IsVfxMaterial || IsTerrainRock || IsPropRock || IsHlodFlatten)
            return false;
        if (!IsMasked && !IsTwoSidedFoliage && !IsBiomeGrass)
            return false;
        var src = SourceName ?? string.Empty;
        var isExplicitLeafMat = src.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
                                || src.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
                                || src.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
                                || src.Contains("Frond", StringComparison.OrdinalIgnoreCase)
                                || src.Contains("Needle", StringComparison.OrdinalIgnoreCase);
        var combined = $"{src} {BaseMaterialName} {DiffuseTexName}";
        if (combined.Contains("Fence", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Tarp", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("ChainLink", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Grate", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Barbed", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Wire", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Banner", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Flag", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Net", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Scaffold", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Lattice", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Sign", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Decal", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Lamp", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Glass", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Window", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Trash", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Debris", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Ornament", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Splash", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Flipbook", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Ripple", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Foam", StringComparison.OrdinalIgnoreCase)
            || (!isExplicitLeafMat && (src.Contains("Bark", StringComparison.OrdinalIgnoreCase)
                                       || src.Contains("Trunk", StringComparison.OrdinalIgnoreCase)))
            || combined.Contains("P_FN_Base", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("M_4Layer", StringComparison.OrdinalIgnoreCase))
            return false;
        return IsTwoSidedFoliage
               || IsBiomeGrass
               || combined.Contains("Tree", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Leaf", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Leaves", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Canopy", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Pine", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Cypress", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Conifer", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Spruce", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Fir", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Birch", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Oak", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Maple", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Palm", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Frond", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Willow", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Bamboo", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Sakura", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Wisteria", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Blossom", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Bush", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Shrub", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Hedge", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Fern", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Vine", StringComparison.OrdinalIgnoreCase)
               || combined.Contains("Needle", StringComparison.OrdinalIgnoreCase);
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
    private static int _locSpecLayout = -1;
    private static int _locRoughRange = -1;
    private static int _locEmissiveColor = -1;
    private static int _locHasEmissive = -1;
    private static int _locIsUnlit = -1;
    private static int _locHasMatMask = -1;
    private static int _locSkinColor = -1;
    private static int _locPbrOverrides = -1;
    private static int _locIsVfx = -1;
    private static int _locIsPlanarReflective = -1;
    private static int _locShadingModel = -1;

    private static int _lastUseLayers = -1;
    private static int _lastMaxLayer = -1;
    private static int _lastAlphaMask = -1;
    private static int _lastTranslucent = -1;
    private static float _lastAlphaCutoff = -1f;
    private static int _lastHasOpacityMask = -1;
    private static int _lastAllowRvt = -1;
    private static Vector3 _lastBaseColorTint = new(-1f, -1f, -1f);
    private static int _lastSpecLayout = -1;
    private static Vector2 _lastRoughRange = new(-1f, -1f);
    private static Vector3 _lastEmissiveColor = new(-1f, -1f, -1f);
    private static int _lastHasEmissive = -1;
    private static int _lastIsUnlit = -1;
    private static int _lastHasMatMask = -1;
    private static Vector4 _lastSkinColor = new(-1f, -1f, -1f, -1f);
    private static Vector4 _lastPbrOverrides = new(-9f, -9f, -9f, -9f);
    private static int _lastIsVfx = -1;
    private static int _lastIsPlanarReflective = -1;
    private static int _lastShadingModel = -1;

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
        _lastSpecLayout = -1;
        _lastRoughRange = new(-1f, -1f);
        _lastEmissiveColor = new(-1f, -1f, -1f);
        _lastHasEmissive = -1;
        _lastIsUnlit = -1;
        _lastHasMatMask = -1;
        _lastSkinColor = new(-1f, -1f, -1f, -1f);
        _lastPbrOverrides = new(-9f, -9f, -9f, -9f);
        _lastIsVfx = -1;
        _lastIsPlanarReflective = -1;
        _lastShadingModel = -1;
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
            _locSpecLayout = shader.GetUniformLocation("uSpecularMaskLayout");
            _locRoughRange = shader.GetUniformLocation("uRoughnessRange");
            _locEmissiveColor = shader.GetUniformLocation("uEmissiveColor");
            _locHasEmissive = shader.GetUniformLocation("uHasEmissive");
            _locIsUnlit = shader.GetUniformLocation("uIsUnlit");
            _locHasMatMask = shader.GetUniformLocation("uHasMatMask");
            _locSkinColor = shader.GetUniformLocation("uSkinColor");
            _locPbrOverrides = shader.GetUniformLocation("uPbrOverrides");
            _locIsVfx = shader.GetUniformLocation("uIsVfx");
            _locIsPlanarReflective = shader.GetUniformLocation("uIsPlanarReflective");
            _locShadingModel = shader.GetUniformLocation("uShadingModel");
            ResetUniformStateCache();
        }

        var useL = UseLayers ? 1 : 0;
        if (useL != _lastUseLayers) { ShaderProgram.SetUniformLoc(_locUseLayers, useL); _lastUseLayers = useL; }
        if (MaxLayer != _lastMaxLayer) { ShaderProgram.SetUniformLoc(_locMaxLayer, MaxLayer); _lastMaxLayer = MaxLayer; }
        var mask = IsMasked ? 1 : 0;
        if (mask != _lastAlphaMask) { ShaderProgram.SetUniformLoc(_locAlphaMask, mask); _lastAlphaMask = mask; }
        var trans = GetTranslucentMode();
        if (trans != _lastTranslucent) { ShaderProgram.SetUniformLoc(_locTranslucent, trans); _lastTranslucent = trans; }
        if ((mask != 0 || trans != 0) && AlphaCutoff != _lastAlphaCutoff) { ShaderProgram.SetUniformLoc(_locAlphaCutoff, AlphaCutoff); _lastAlphaCutoff = AlphaCutoff; }
        var hasOp = OpacityMask is not null ? (1 + OpacityMaskChannel) : 0;
        if (hasOp != _lastHasOpacityMask) { ShaderProgram.SetUniformLoc(_locHasOpacityMask, hasOp); _lastHasOpacityMask = hasOp; }
        var rvt = GetRvtMode();
        if (rvt != _lastAllowRvt) { ShaderProgram.SetUniformLoc(_locAllowRvt, rvt); _lastAllowRvt = rvt; }
        if (BaseColorTint != _lastBaseColorTint) { ShaderProgram.SetUniform3Loc(_locBaseColorTint, BaseColorTint); _lastBaseColorTint = BaseColorTint; }
        var specLayout = !HasRealSpecularMap ? 0 : ((SwizzleRoughnessToGreen && SpecularMaskLayout == 0) ? 4 : SpecularMaskLayout);
        if (specLayout != _lastSpecLayout) { ShaderProgram.SetUniformLoc(_locSpecLayout, specLayout); _lastSpecLayout = specLayout; }
        var roughRange = new Vector2(RoughnessMin, RoughnessMax);
        if (roughRange != _lastRoughRange) { ShaderProgram.SetUniform2Loc(_locRoughRange, roughRange); _lastRoughRange = roughRange; }
        if (EmissiveColor != _lastEmissiveColor) { ShaderProgram.SetUniform3Loc(_locEmissiveColor, EmissiveColor); _lastEmissiveColor = EmissiveColor; }
        var hasEm = Emissive is null ? 0 : (IsVehicleLightMask ? 2 : 1);
        if (hasEm != _lastHasEmissive) { ShaderProgram.SetUniformLoc(_locHasEmissive, hasEm); _lastHasEmissive = hasEm; }
        var unlit = IsUnlit ? 1 : 0;
        if (unlit != _lastIsUnlit) { ShaderProgram.SetUniformLoc(_locIsUnlit, unlit); _lastIsUnlit = unlit; }
        var hasMm = (ShadingModelId == ShadingModelToon ? ShadedDiffuse : MaterialMask) is not null ? 1 : 0;
        if (hasMm != _lastHasMatMask) { ShaderProgram.SetUniformLoc(_locHasMatMask, hasMm); _lastHasMatMask = hasMm; }
        var skinCol = DisableSkinShader ? Vector4.Zero : SkinColor;
        if (skinCol != _lastSkinColor) { ShaderProgram.SetUniform4Loc(_locSkinColor, skinCol); _lastSkinColor = skinCol; }
        var pbrOv = ShadingModelId == ShadingModelToon
            ? new Vector4(ToonShadedDarkening, ToonRimStrength, ShadedDiffuse is not null ? 1f : 0f, ToonUseSpec ? 1f : 0f)
            : new Vector4(HasRealSpecularMap ? -1f : ScalarMetallic, HasRealSpecularMap ? -1f : ScalarRoughness, ClearCoatWeight, ClearCoatRoughness);
        if (pbrOv != _lastPbrOverrides) { ShaderProgram.SetUniform4Loc(_locPbrOverrides, pbrOv); _lastPbrOverrides = pbrOv; }
        var isVfx = IsVfxMaterial ? 1 : 0;
        if (isVfx != _lastIsVfx) { ShaderProgram.SetUniformLoc(_locIsVfx, isVfx); _lastIsVfx = isVfx; }
        var isPlanar = IsPlanarReflective ? 1 : 0;
        if (isPlanar != _lastIsPlanarReflective) { ShaderProgram.SetUniformLoc(_locIsPlanarReflective, isPlanar); _lastIsPlanarReflective = isPlanar; }
        if (ShadingModelId != _lastShadingModel) { ShaderProgram.SetUniformLoc(_locShadingModel, ShadingModelId); _lastShadingModel = ShadingModelId; }
    }

    public void SetUniforms(ShaderProgram shader)
    {
        // Note: fixed sampler units (diffuse0..3 = 0..3, normal0..3 = 4..7, specular0..3 = 8..11, opacityMask = 12, emissive0 = 16, matMask0 = 17)
        // are bound ONCE per frame in MeshRenderer.RenderShader instead of 15 glUniform1i + string allocations per material!
        shader.SetUniform("useLayers", UseLayers ? 1 : 0);
        shader.SetUniform("maxLayer", MaxLayer);
        shader.SetUniform("uAlphaMask", IsMasked ? 1 : 0);
        shader.SetUniform("uTranslucent", GetTranslucentMode());
        shader.SetUniform("uAlphaCutoff", AlphaCutoff);
        shader.SetUniform("uHasOpacityMask", OpacityMask is not null ? (1 + OpacityMaskChannel) : 0);
        shader.SetUniform("uAllowRvt", GetRvtMode());
        shader.SetUniform3("uBaseColorTint", BaseColorTint);
        shader.SetUniform("uSpecularMaskLayout", !HasRealSpecularMap ? 0 : ((SwizzleRoughnessToGreen && SpecularMaskLayout == 0) ? 4 : SpecularMaskLayout));
        shader.SetUniform2("uRoughnessRange", new Vector2(RoughnessMin, RoughnessMax));
        shader.SetUniform3("uEmissiveColor", EmissiveColor);
        shader.SetUniform("uHasEmissive", Emissive is null ? 0 : (IsVehicleLightMask ? 2 : 1));
        shader.SetUniform("uIsUnlit", IsUnlit ? 1 : 0);
        shader.SetUniform("uHasMatMask", (ShadingModelId == ShadingModelToon ? ShadedDiffuse : MaterialMask) is not null ? 1 : 0);
        shader.SetUniform4("uSkinColor", DisableSkinShader ? Vector4.Zero : SkinColor);
        shader.SetUniform4("uPbrOverrides", ShadingModelId == ShadingModelToon
            ? new Vector4(ToonShadedDarkening, ToonRimStrength, ShadedDiffuse is not null ? 1f : 0f, ToonUseSpec ? 1f : 0f)
            : new Vector4(HasRealSpecularMap ? -1f : ScalarMetallic, HasRealSpecularMap ? -1f : ScalarRoughness, ClearCoatWeight, ClearCoatRoughness));
        shader.SetUniform("uIsVfx", IsVfxMaterial ? 1 : 0);
        shader.SetUniform("uIsPlanarReflective", IsPlanarReflective ? 1 : 0);
        shader.SetUniform("uShadingModel", ShadingModelId);
        ResetUniformStateCache();
    }

    private int GetTranslucentMode()
    {
        if (IsVolumetricOverlay) return 3;
        if (IsSplineRoad && IsTranslucent) return 4;
        if (IsAdditive) return 2;
        if (!IsTranslucent) return 0;
        return Cache.BindlessTextureManager.IsFogCloudMaterial(this) ? 5 : 1;
    }
    
    public void Bind()
    {
        var hasMultiLayerTextures = UseLayers
            || !ReferenceEquals(Diffuse[1], Diffuse[0])
            || !ReferenceEquals(Diffuse[2], Diffuse[0])
            || !ReferenceEquals(Diffuse[3], Diffuse[0])
            || !ReferenceEquals(Normals[1], Normals[0])
            || !ReferenceEquals(Normals[2], Normals[0])
            || !ReferenceEquals(Normals[3], Normals[0])
            || !ReferenceEquals(SpecularMasks[1], SpecularMasks[0])
            || !ReferenceEquals(SpecularMasks[2], SpecularMasks[0])
            || !ReferenceEquals(SpecularMasks[3], SpecularMasks[0]);
        if (!hasMultiLayerTextures)
        {
            // Fast single-layer path (>95% of Fortnite materials): bind ONLY the active units (0, 4, 8) + unit 12 if masked + unit 16 if emissive + unit 17 if matMask!
            (Diffuse[0] ?? DefaultDiffuse.Value).Bind(TextureUnit.Texture0);
            if (Core.Scene.CurrentRenderSettings.UseNormalMaps)
                (Normals[0] ?? DefaultNormal.Value).Bind(TextureUnit.Texture4);
            (SpecularMasks[0] ?? DefaultSpecular.Value).Bind(TextureUnit.Texture8);
            if ((IsMasked || IsVolumetricOverlay || IsSplineRoad || IsTranslucent) && !IsImpostor && OpacityMask is not null)
                OpacityMask.Bind(TextureUnit.Texture12);
            if (Emissive is not null)
                Emissive.Bind(TextureUnit.Texture16);
            var mmTex = ShadingModelId == ShadingModelToon ? ShadedDiffuse : MaterialMask;
            if (mmTex is not null)
                mmTex.Bind(TextureUnit.Texture17);
            return;
        }

        for (var i = 0; i < 4; i++)
            (Diffuse[i] ?? DefaultDiffuse.Value).Bind((TextureUnit)((int)TextureUnit.Texture0 + i));
        for (var i = 0; i < 4; i++)
            (Normals[i] ?? DefaultNormal.Value).Bind((TextureUnit)((int)TextureUnit.Texture4 + i));
        for (var i = 0; i < 4; i++)
            (SpecularMasks[i] ?? DefaultSpecular.Value).Bind((TextureUnit)((int)TextureUnit.Texture8 + i));

        (OpacityMask ?? DefaultDiffuse.Value).Bind(TextureUnit.Texture12);
        if (Emissive is not null)
            Emissive.Bind(TextureUnit.Texture16);
        var mmTexMulti = ShadingModelId == ShadingModelToon ? ShadedDiffuse : MaterialMask;
        if (mmTexMulti is not null)
            mmTexMulti.Bind(TextureUnit.Texture17);
    }

    private void CheckLayerUsage(UUnrealMaterial? material)
    {
        MaxLayer = 4;
        var maxLayerSetByToggle = false;
        while (material is UMaterialInstanceConstant materialInstance)
        {
            maxLayerSetByToggle = SetLayerParameters(materialInstance.StaticParameters, maxLayerSetByToggle);

            if (!Cache.MaterialCache.IsParentBatchActive && materialInstance.StaticParameters is null &&
                materialInstance.TryLoadEditorData<UMaterialInstanceEditorOnlyData>(out var materialInstanceEditorData) &&
                materialInstanceEditorData?.StaticParameters is not null)
            {
                maxLayerSetByToggle = SetLayerParameters(materialInstanceEditorData.StaticParameters, maxLayerSetByToggle);
            }

            if (!Cache.MaterialCache.TryLoadParentCached(materialInstance.Parent?.ResolvedObject, out var parentMaterial) || parentMaterial is null)
                break;

            material = parentMaterial;
        }
    }

    private bool SetLayerParameters(FStaticParameterSet? staticParameterSet, bool maxLayerAlreadySet)
    {
        if (staticParameterSet is null)
            return maxLayerAlreadySet;
        
        UseLayers |= staticParameterSet.StaticSwitchParameters.Any(param => UseLayerNames.Contains(param.Name, StringComparer.OrdinalIgnoreCase) && param.Value);
        
        bool HasLayerToggle(params string[] keys)
        {
            return keys.Any(key => staticParameterSet.StaticSwitchParameters.Any(param => param.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && param.Value));
        }

        if (!maxLayerAlreadySet)
        {
            if (HasLayerToggle("Use 4 Materials", "Use 4 Layers"))
            {
                MaxLayer = 4;
                return true;
            }
            if (HasLayerToggle("Use 3 Materials", "Use 3 Layers"))
            {
                MaxLayer = 3;
                return true;
            }
            if (HasLayerToggle("Use 2 Materials", "Use 2 Layers"))
            {
                MaxLayer = 2;
                return true;
            }
        }
        return maxLayerAlreadySet;
    }

    public const int ShadingModelDefaultLit = 0;
    public const int ShadingModelSubsurfaceProfile = 1;
    public const int ShadingModelHair = 2;
    public const int ShadingModelCloth = 3;
    public const int ShadingModelEye = 4;
    public const int ShadingModelClearCoat = 5;
    public const int ShadingModelToon = 6;

    internal static int ResolveShadingModelId(
        EMaterialShadingModel? resolvedShadingModel,
        Ue5MaterialAnalyzer.MasterMaterialProfile? rootProfile,
        bool isHairShader,
        bool isFurMaterial,
        bool isCompanionMaterial,
        float clearCoatWeight)
    {
        if (isHairShader || resolvedShadingModel == EMaterialShadingModel.MSM_Hair
            || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile?.IsHair == true))
            return ShadingModelHair;
        if (isFurMaterial || resolvedShadingModel == EMaterialShadingModel.MSM_Cloth
            || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile?.IsCloth == true))
            return ShadingModelCloth;
        if (!isCompanionMaterial && (resolvedShadingModel == EMaterialShadingModel.MSM_Eye
            || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile?.IsEye == true)))
            return ShadingModelEye;
        if (resolvedShadingModel is EMaterialShadingModel.MSM_SubsurfaceProfile
                or EMaterialShadingModel.MSM_PreintegratedSkin
            || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile?.IsSubsurfaceProfile == true))
            return ShadingModelSubsurfaceProfile;
        if (!isCompanionMaterial && (clearCoatWeight > 0.01f
            || resolvedShadingModel == EMaterialShadingModel.MSM_ClearCoat
            || (resolvedShadingModel == EMaterialShadingModel.MSM_FromMaterialExpression && rootProfile?.IsClearCoat == true)))
            return ShadingModelClearCoat;
        return ShadingModelDefaultLit;
    }

    private void FillWithDefaults(Texture2D?[] textures, Texture2D defaultTexture)
    {
        for (var textureIndex = 0; textureIndex < textures.Length; textureIndex++)
        {
            textures[textureIndex] ??= defaultTexture;
        }
    }
}
