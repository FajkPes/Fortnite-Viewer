using System.ComponentModel;

namespace FortnitePorting.Rendering.Core;

public enum ERenderViewMode
{
    [Description("Lit (PBR)")]
    Lit = 0,

    [Description("Unlit (Albedo)")]
    Unlit = 1,

    [Description("Solid (Clay)")]
    Solid = 2,

    [Description("Wireframe")]
    Wireframe = 3,

    [Description("Normals")]
    Normals = 4,

    [Description("UV Checker")]
    UV = 5,

    [Description("Specular / PBR Masks")]
    Specular = 6,

    [Description("Overdraw Heatmap")]
    Overdraw = 7,

    [Description("LOD Levels (G/O/R + HLOD B/P)")]
    LodDebug = 8,

    [Description("Texture Mipmaps (G/O/R)")]
    MipmapDebug = 9,

    [Description("VFX Debug (Green + BBox / Red)")]
    VfxDebug = 11,

    [Description("Terrain LODs (G/L/Y/O/R)")]
    TerrainLodDebug = 12,

    [Description("Ocean / Water LODs")]
    OceanLodDebug = 13,

    [Description("Fog & Clouds")]
    FogCloudDebug = 14,

    [Description("Poly / Vertex Density")]
    DensityDebug = 15,

    [Description("WPO Distance (Green=Active / Red=Far)")]
    WpoDebug = 16,

    [Description("Lights & Cameras Gizmos")]
    LightsCameras = 17,

    [Description("Collisions & Grass Exclusions")]
    Collisions = 18
}

public class RenderSettings
{
    public ERenderViewMode ViewMode { get; set; } = ERenderViewMode.Lit;
    public bool UseTextures { get; set; } = true;
    public bool UseNormalMaps { get; set; } = true;
    public bool EnableTextureAo { get; set; } = true;
    public float TextureAoStrength { get; set; } = 0.55f;
    public float CavityStrength { get; set; } = 0.22f;
    public float SkinBoostStrength { get; set; } = 1.0f;
    public float SubsurfaceStrength { get; set; } = 1.0f;
    public float SkinSoftness { get; set; } = 0.50f;
    public bool EnableCharacterGloss { get; set; } = true;
    public float ToonOutlineThickness { get; set; } = 1.0f;
    public float ToonShadowContrast { get; set; } = 1.0f;
    public bool BackfaceCulling { get; set; } = true;
    public bool EnableFrustumCulling { get; set; } = true;
    public bool EnableSmallObjectCulling { get; set; } = true;
    public float SmallObjectCullDistance { get; set; } = 140f;
    public float SmallObjectCullMaxRadius { get; set; } = 1.35f;
    public bool EnableHlodSmallCulling { get; set; } = true;
    public float HlodSmallCullDistance { get; set; } = 1100f;
    public float HlodSmallCullMaxRadius { get; set; } = 15.0f;
    public float ImpostorTreeCullDistance { get; set; } = 1750f;
    public bool EnableImpostorSmallCulling { get; set; } = true;
    public float ImpostorSmallCullDistance { get; set; } = 1200f;
    public float ImpostorSmallCullMinPixels { get; set; } = 3.5f;
    public bool EnableTerrainOcclusionCulling { get; set; } = true;
    public bool EnableGpuHiZCulling { get; set; } = false; // Disabled by default: measured -23% to -35% FPS vs Early-Z + Rust AVX2 on Vega_Terrain!
    public int CullingAggressiveness { get; set; } = 0; // 0 = Balanced, 1 = Aggressive, 2 = Ultra Performance
    public bool WireframeUseCulling { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public bool ShowGpuStats { get; set; } = false;
    public int GpuStatsLevel { get; set; } = 0; // 0 = Off, 1 = Basic, 2 = Advanced Bottleneck Hunter
    public bool EnableSubsurface { get; set; } = true;
    public bool EnableCelShading { get; set; } = false;
    public bool EnableRimLight { get; set; } = true;
    public float RimLightStrength { get; set; } = 0.55f;
    public bool EnableSkyClouds { get; set; } = true;
    public float CloudDensity { get; set; } = 1.80f;
    public int ObjectLodMode { get; set; } = 0; // 0 = Auto 3-Tier (Best/Mid/Far), 1 = High (LOD 0/1), 2 = Fast 80M+ (LOD 2/3), 3 = Only HLODs (Debug)
    public float LodDistance { get; set; } = 500f;
    public bool IncludeHlods { get; set; } = true;
    public float HlodSwitchDistance { get; set; } = 505f;
    public bool EnableSmartFoliageOverdrawReduction { get; set; } = true;

    // Camera Options (8cm default near clip with Depth32f eliminates doorway/character near clipping!)
    public float CameraNearClip { get; set; } = 0.08f;
    public float CameraFarClip { get; set; } = 24000f;
    public float CameraFov { get; set; } = 70f;

    // Separate Color Grading for Normal Lit vs Cel-Shaded modes (all neutral 1.0 by default -> 0.00ms cost when untouched!)
    public float NormalBrightness { get; set; } = 1.0f;
    public float NormalContrast { get; set; } = 1.0f;
    public float NormalSaturation { get; set; } = 1.0f;
    public float CelBrightness { get; set; } = 1.0f;
    public float CelContrast { get; set; } = 1.0f;
    public float CelSaturation { get; set; } = 1.0f;

    // Post-Process Effects (quarter-res Bloom/Streaks + radial God Rays + 2-line Vignette)
    public bool EnablePostProcess { get; set; } = true;
    public float BloomStrength { get; set; } = 0.22f;
    public float BloomThreshold { get; set; } = 0.94f;
    public float GlareStreaksStrength { get; set; } = 0.14f;
    public float GodRaysStrength { get; set; } = 0.38f;
    public float VignetteStrength { get; set; } = 0.18f;
    public float GroundMistStrength { get; set; } = 0.45f;
    public float FarHorizonHazeStrength { get; set; } = 1.0f;
    public float WallCloudMistStrength { get; set; } = 1.0f;
    public float FogStartDistOffset { get; set; } = 0.0f;
    public float FogMaxOpacity { get; set; } = 0.78f;
    public int TargetFpsMode { get; set; } = 0; // 0 = Native Monitor VSync, 1 = 120 FPS, 2 = 240 FPS, 3 = Unlimited, 4 = 60 FPS, 5 = 30 FPS, 6 = 144 FPS
    public bool PauseWhenMinimized { get; set; } = true;
    public bool LimitBackgroundFps { get; set; } = true;
    public volatile bool IsWindowMinimized;
    public volatile bool IsWindowFocused = true;
    public bool EnableAlphaMask { get; set; } = true;
    public bool EnableShadows { get; set; } = true;
    public float FarShadowDistance { get; set; } = 560f;
    public float ShadowPcfScale { get; set; } = 1.0f;
    public float ShadowBiasScale { get; set; } = 1.0f;
    public float ShadowLiftScale { get; set; } = 1.0f;
    public bool EnableContactShadows { get; set; } = true;
    public float ContactShadowStrength { get; set; } = 0.28f;
    public float ContactShadowDistanceScale { get; set; } = 1.0f;
    public bool EnableAmbientOcclusion { get; set; } = true;
    public bool EnableFoliageAmbientOcclusion { get; set; } = true;
    public bool EnableGrassAmbientOcclusion { get; set; } = false;
    public bool EnableCropAmbientOcclusion { get; set; } = false;
    public float AmbientOcclusionStrength { get; set; } = 1.0f;
    public bool ShowTerrain { get; set; } = true;
    public bool ShowGroundFoliage { get; set; } = false;
    public bool ShowGeneratedTerrainFoliage { get; set; } = true;
    public bool EnableGrassStructureExclusion { get; set; } = true;
    public float TerrainFoliageDensity { get; set; } = 1.5f;
    public float GroundFoliageDistance { get; set; } = 120f;
    public bool EnableFoliageWpo { get; set; } = true;
    public bool EnableTreeWpo { get; set; } = false;
    public float WpoMaxDistance { get; set; } = 90f;
    public bool ShowWater { get; set; } = true;
    public bool ShowOceanWater { get; set; } = true;
    public bool ShowInlandWaterBodies { get; set; } = true;
    public bool EnableWaterSsr { get; set; } = true;
    public float WaterLevel { get; set; } = -0.46f;
    public float WaterSaturation { get; set; } = 1.0f;
    public float WaterBrightness { get; set; } = 1.0f;
    public float WaterHueShift { get; set; } = 0.0f;
    public float WaterClarity { get; set; } = 1.0f;
    public float WaterFoamStrength { get; set; } = 1.0f;
    public int TextureMipMode { get; set; } = 0; // 0 = Auto Distance Mips (Base -> 1/4x), 1 = Force 1/2x Mip (Test), 2 = Force 1/4x Mip (Test), 3 = Full Base Res (Mip 0)
    public bool EnableFog { get; set; } = true;
    public float FogStrength { get; set; } = 1.80f;
    public float FogDensity { get; set; } = 0.0f;
    public float FogHeightMistScale { get; set; } = 1.00f;
    public int FogColorPreset { get; set; } = 0; // 0 = Auto (Sky/TODM), 1 = Cool Blue, 2 = Golden Peach, 3 = Lavender Dusk, 4 = Midnight Blue, 5 = Dense White Mist
    public ETimeOfDayPreset TimeOfDayPreset { get; set; } = ETimeOfDayPreset.Day;
    public float TimeOfDayHours { get; set; } = 12.50f;
    public float SunAzimuthDeg { get; set; } = 0.0f;
    public bool AutoCycleTimeOfDay { get; set; } = false;
    public float TimeOfDayCycleSpeed { get; set; } = 0.65f; // game hours per real second
    public EWeatherPreset WeatherPreset { get; set; } = EWeatherPreset.PartlyCloudy;
    public EAtmosphereQuality AtmosphereQuality { get; set; } = EAtmosphereQuality.Performance;
    public float AtmosphereClockSec { get; set; } = 0.0f;
    public bool IsWorldScene { get; set; } = false;
    public bool IsLobbyScene { get; set; } = false;
    public int TerrainShadingMode { get; set; } = 1; // 0 = Procedural UE5, 1 = Real Game Textures, 2 = Weightmaps + Minimap, 3 = Minimap Only
    public float TerrainLodAggressiveness { get; set; } = 3.0f;
    public float TerrainBlendSharpness { get; set; } = 0.40f; // 0 = smooth fade, 1 = crisp cel-shaded cutoff
    public const float DefaultTerrainBrightness = 1.20f;
    public const float DefaultTerrainGravelBrightness = 1.45f;
    public const float DefaultTerrainRoadBrightness = 1.00f;
    public const float DefaultTerrainSandBrightness = 1.30f;

    public float TerrainBrightness { get; set; } = DefaultTerrainBrightness;
    public float TerrainSaturation { get; set; } = 1.0f;
    public float TerrainGrassWeight { get; set; } = 1.0f;
    public float TerrainGravelWeight { get; set; } = 1.0f;
    public float TerrainSandWeight { get; set; } = 1.0f;
    public float TerrainMudWeight { get; set; } = 1.0f;
    public float TerrainGrassBrightness { get; set; } = 1.0f;
    public float TerrainGravelBrightness { get; set; } = DefaultTerrainGravelBrightness;
    public float TerrainRoadBrightness { get; set; } = DefaultTerrainRoadBrightness;
    public float TerrainSandBrightness { get; set; } = DefaultTerrainSandBrightness;
    public float TerrainMudBrightness { get; set; } = 1.0f;
    public float TerrainGrassSaturation { get; set; } = 1.0f;
    public float TerrainGravelSaturation { get; set; } = 1.0f;
    public float TerrainSandSaturation { get; set; } = 1.0f;
    public float TerrainMudSaturation { get; set; } = 1.0f;
    public float TerrainCliffStrength { get; set; } = 1.0f;
    public float TerrainCliffBrightness { get; set; } = 1.0f;
    public float TerrainCliffSaturation { get; set; } = 1.0f;
    public float TerrainCherryWeight { get; set; } = 1.0f;
    public float TerrainCherryBrightness { get; set; } = 1.0f;
    public float TerrainCherrySaturation { get; set; } = 1.0f;
    public float TerrainTealWeight { get; set; } = 1.0f;
    public float TerrainTealBrightness { get; set; } = 1.0f;
    public float TerrainTealSaturation { get; set; } = 1.0f;
    public bool EnableRvtTerrainBlend { get; set; } = true;
    public bool EnableTranslucentWindows { get; set; } = true;
    public bool ShowVfxParticles { get; set; } = false;
    public bool FacialAnimations { get; set; } = true;
    public bool EnableDynamicBones { get; set; } = true;
    public float DynamicBonesStrength { get; set; } = 1.0f;
    public bool CharacterDragMode { get; set; } = false;
    public bool ObjectInspectMode { get; set; } = false;
    public bool IsLobbyUiVisible { get; set; } = false;
    public float LightIntensity { get; set; } = 1.0f;
    public float SceneSaturation { get; set; } = 1.0f;
    public Vector3 BackgroundColor { get; set; } = new(24f / 255f, 24f / 255f, 28f / 255f);

    // Optional scene-matched IBL / lobby environment lighting (neutral off by default; zero impact on world maps)
    public bool UseCustomEnvLighting { get; set; } = false;
    // Classic / Legacy Style per-element preservation toggles (keeps the beloved viewer look selectable
    // independently as real game-file UTextureCube / PostProcessVolume / Niagara systems are rolled out).
    public bool LegacySky { get; set; } = true;
    public bool LegacyAtmosphere { get; set; } = true;
    public bool LegacyClouds { get; set; } = true;
    public bool LegacyFog { get; set; } = true;
    public bool LegacyWater { get; set; } = true;
    public bool LegacyLightingAndPostProcess { get; set; } = true;
    public Vector3 CustomEnvSkyTop { get; set; } = new(0.10f, 0.30f, 0.78f);
    public Vector3 CustomEnvSkyHorizon { get; set; } = new(0.38f, 0.74f, 1.00f);
    public Vector3 CustomEnvGroundBounce { get; set; } = new(0.24f, 0.56f, 0.90f);
    public Vector3 CustomEnvKeyColor { get; set; } = new(2.25f, 2.18f, 2.10f);
    public Vector3 CustomEnvFillColor { get; set; } = new(0.62f, 0.98f, 1.38f);
    public Vector3 CustomEnvRimColor { get; set; } = new(1.32f, 1.72f, 2.05f);
    public float CustomShadowLift { get; set; } = 0.50f;
    public float CustomExposureGain { get; set; } = 1.0f;
    public float CustomContrast { get; set; } = 1.0f;
    public float CustomSaturation { get; set; } = 1.0f;
}
