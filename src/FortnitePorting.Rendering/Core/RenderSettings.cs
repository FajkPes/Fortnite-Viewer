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

    [Description("LOD Levels (G/O/R)")]
    LodDebug = 8,

    [Description("Texture Mipmaps (G/O/R)")]
    MipmapDebug = 9
}

public class RenderSettings
{
    public ERenderViewMode ViewMode { get; set; } = ERenderViewMode.Lit;
    public bool UseTextures { get; set; } = true;
    public bool UseNormalMaps { get; set; } = true;
    public bool BackfaceCulling { get; set; } = false;
    public bool EnableFrustumCulling { get; set; } = true;
    public bool EnableSmallObjectCulling { get; set; } = true;
    public bool WireframeUseCulling { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public bool EnableSubsurface { get; set; } = true;
    public bool EnableCelShading { get; set; } = false;
    public bool EnableRimLight { get; set; } = true;
    public float RimLightStrength { get; set; } = 0.75f;
    public bool EnableSkyClouds { get; set; } = true;
    public float CloudDensity { get; set; } = 1.80f;
    public int ObjectLodMode { get; set; } = 0; // 0 = Auto 3-Tier (Best/Mid/Far), 1 = High (LOD 0/1), 2 = Fast 80M+ (LOD 2/3)
    public float LodDistance { get; set; } = 500f;
    public bool IncludeHlods { get; set; } = false;
    public int TargetFpsMode { get; set; } = 0; // 0 = Native Monitor VSync, 1 = 120 FPS, 2 = 240 FPS, 3 = Unlimited, 4 = 60 FPS
    public bool EnableAlphaMask { get; set; } = true;
    public bool EnableShadows { get; set; } = true;
    public bool ShowGroundFoliage { get; set; } = true;
    public float GroundFoliageDistance { get; set; } = 120f;
    public bool ShowWater { get; set; } = true;
    public bool EnableWaterSsr { get; set; } = true;
    public float WaterLevel { get; set; } = -1.92f;
    public int TextureMipMode { get; set; } = 0; // 0 = Auto Distance Mips (Base -> 1/4x), 1 = Force 1/2x Mip (Test), 2 = Force 1/4x Mip (Test), 3 = Full Base Res (Mip 0)
    public bool EnableFog { get; set; } = true;
    public float FogStrength { get; set; } = 2.00f;
    public float FogDensity { get; set; } = 0.0f;
    public bool IsWorldScene { get; set; } = false;
    public int TerrainShadingMode { get; set; } = 0; // 0 = Procedural UE5, 1 = Real Game Textures, 2 = Weightmaps + Minimap, 3 = Minimap Only
    public float TerrainBlendSharpness { get; set; } = 0.25f; // 0 = smooth fade, 1 = crisp cel-shaded cutoff
    public float TerrainBrightness { get; set; } = 1.0f;
    public float TerrainSaturation { get; set; } = 1.0f;
    public float TerrainGrassWeight { get; set; } = 1.0f;
    public float TerrainGravelWeight { get; set; } = 1.0f;
    public float TerrainSandWeight { get; set; } = 1.0f;
    public float TerrainMudWeight { get; set; } = 1.0f;
    public float TerrainGrassBrightness { get; set; } = 1.0f;
    public float TerrainGravelBrightness { get; set; } = 1.0f;
    public float TerrainSandBrightness { get; set; } = 1.0f;
    public float TerrainSandSaturation { get; set; } = 1.0f;
    public float TerrainMudBrightness { get; set; } = 1.0f;
    public float TerrainCliffStrength { get; set; } = 1.0f;
    public float TerrainCherryWeight { get; set; } = 1.0f;
    public float TerrainCherryBrightness { get; set; } = 1.0f;
    public float TerrainTealWeight { get; set; } = 1.0f;
    public bool EnableRvtTerrainBlend { get; set; } = true;
    public bool FacialAnimations { get; set; } = false;
    public float LightIntensity { get; set; } = 1.0f;
    public float SceneSaturation { get; set; } = 1.0f;
    public Vector3 BackgroundColor { get; set; } = new(24f / 255f, 24f / 255f, 28f / 255f);
}
