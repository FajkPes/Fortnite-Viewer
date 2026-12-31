out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec2 fTexCoord;
in vec4 fColor; // R=Grass/Biome, G=Gravel/Roads, B=Sand/Desert, A=Mud/DarkEarth
in vec4 fBiomeWeights; // X=BiomeA (Cherry/Autumn), Y=BiomeC (Teal/Special), Z=Snow/Frost (incl. UseSnowForBiomeC!), W=BiomeB/ForestFloor/Volcano
in vec4 fBiomeMeta; // X=Asphalt, Y=SlurpBleed, Z=Farmland/Wheat, W=BlueBell Flowers

uniform sampler2D diffuse0;  // Minimap texture
uniform sampler2D diffuse1;  // Real Game Grass texture (T_Hermes_MossyGround_01_D)
uniform sampler2D diffuse2;  // Real Game Gravel/Road texture (T_Hera_Scree_A_D)
uniform sampler2D diffuse3;  // Real Game Sand texture (T_Hera_Sand_A_D)
uniform sampler2D normal0;   // Real Game Grassland Cliff texture (T_Hera_Grasslands_Cliffs_A_D)
uniform sampler2D normal1;   // Real Game Cherry Blossom ground (T_Delilah_Forest_CherryBlossoms_D)
uniform sampler2D normal2;   // Real Game Volcanic BlackSands rock (RockDiffuse_v01)
uniform sampler2D normal3;   // Real UE5 Ground Normal Map (T_Hera_Scree_A_N / T_Hermes_MossyGround_01_N)
uniform sampler2D specular0; // Real UE5 BiomeMask texture (single-quadrant OR 2x2 Quad Atlas)
uniform sampler2D specular1; // Real Game Desert Cliff texture (T_Hera_Desert_Cliffs_A_D)
uniform sampler2D specular2; // Real Game Cliff Normal Map (T_Hera_Grasslands_Cliffs_A_N)
uniform sampler2D specular3; // Real UE5 Biome Grass Color Map (T_HeraBiomeGrass01 / T_HermesBiomeGrass01)
uniform int useLayers;       // 1 when BiomeMask is bound on specular0

uniform vec3 fCameraDirection;
uniform vec3 fCameraPosition;

uniform int uViewMode;
uniform int uUseTextures;
uniform int uEnableRimLight;
uniform float uLightIntensity;
uniform float uFogDensity;
uniform vec3 uFogColor;

// 0 = Procedural UE5, 1 = Real Game Textures, 2 = Weightmaps + Minimap, 3 = Minimap Only
uniform int uTerrainShadingMode;
uniform int uTerrainLodLevel;
uniform float uTerrainBlendSharpness; // 0.0 (smooth fade) .. 1.0 (sharp cel-shaded transition)
uniform float uTerrainBrightness;     // 0.4 .. 2.0
uniform float uTerrainSaturation;     // 0.0 (grayscale) .. 1.8 (vibrant)
uniform float uTerrainSandSaturation; // 0.2 .. 2.2 (controls beach/desert orange saturation)
uniform int uEnableCelShading;        // 1 = optional stylized cel-shaded color-constant jump + toon lighting
uniform vec4 uTerrainLayerWeights;     // (Grass, Gravel, Sand, Mud) multipliers
uniform vec4 uTerrainLayerBrightness;  // (Grass, Gravel, Sand, Mud) per-layer brightness
uniform float uTerrainRoadBrightness;  // Separate Roads / Asphalt / Volcanic Sand brightness
uniform vec4 uTerrainLayerSaturation;  // (Grass, Gravel, Sand, Mud) per-layer saturation
uniform float uTerrainCliffStrength;   // 0.0 .. 2.0
uniform float uTerrainCliffBrightness; // 0.2 .. 2.0
uniform float uTerrainCliffSaturation; // 0.0 .. 2.2
uniform vec3 uTerrainBiomeWeights;     // X=CherryWeight, Y=CherryBrightness, Z=TealWeight
uniform vec4 uTerrainBiomeAdjust;      // X=CherrySat, Y=TealSat, Z=TealBrightness, W=unused
uniform vec4 uTerrainBiomeFlags;       // X=HasCherry, Y=HasVolcano, Z=HasDesert, W=HasTeal
uniform vec3 uTerrainGrassColor;       // Map-driven Grasslands base color from UE5 UMaterial
uniform vec3 uTerrainGravelColor;      // Map-driven Gravel/Scree color from UE5 UMaterial
uniform vec3 uTerrainSandColor;        // Map-driven Sand color from UE5 UMaterial
uniform vec3 uTerrainMudColor;         // Map-driven Mud/Soil color from UE5 UMaterial
uniform vec3 uTerrainAsphaltColor;     // Map-driven Asphalt color from UE5 UMaterial
uniform vec3 uTerrainSlurpGrassColor;  // Map-driven Slurp grass color from UE5 UMaterial
uniform vec3 uTerrainSlurpGlowColor;   // Map-driven Slurp bleed color from UE5 UMaterial
uniform vec3 uTerrainFarmlandColor;    // Map-driven Farmland/Wheat color from UE5 UMaterial
uniform vec3 uTerrainBlueBellColor;    // Map-driven BlueBell flower color from UE5 UMaterial
uniform vec3 uTerrainSnowColor;        // Map-driven Snow color from UE5 UMaterial
uniform vec3 uTerrainBiomeAColor;      // Map-driven BiomeA tint (sRGB) from UE5 UMaterial
uniform vec3 uTerrainBiomeBColor;      // Map-driven BiomeB tint (sRGB) from UE5 UMaterial
uniform vec3 uTerrainBiomeCColor;      // Map-driven BiomeC tint (sRGB) from UE5 UMaterial
uniform vec3 uTerrainAutumnColor;      // Map-driven Autumn forest floor/grass color from UE5 UMaterial
uniform vec3 uTerrainCoastalColor;     // Map-driven Coastal grass color from UE5 UMaterial
uniform vec3 uTerrainBorealColor;      // Map-driven Boreal pine grass color from UE5 UMaterial
uniform vec3 uTerrainYellowColor;      // Map-driven Eastern yellow/sandy grass color from UE5 UMaterial
uniform vec3 uTerrainGravelTexAvg;     // Measured average sRGB of bound Gravel/Scree diffuse texture
uniform vec3 uTerrainSandTexAvg;       // Measured average sRGB of bound Sand diffuse texture
uniform int uHasTerrainMinimap;        // 1 when map's own official color/minimap texture is bound on diffuse0
uniform vec4 uBiomeMaskBounds;         // (minX, minZ, invSizeX, invSizeZ) from real UE5 RVTVolume / ALandscape bounds
uniform float uBiomeMaskUvScale;       // 0.5 when biome mask sits in top-left quadrant, 1.0 when full-UV
uniform int uBiomeMaskMode;            // 0=none, 1=classic single-quadrant, 2=modern 2x2 Quad Atlas (QuadA..D)
uniform int uHasBiomeColorMap;         // 1 when map-native T_*BiomeGrass01 is bound on specular3
uniform sampler2D uFarmColorProjTex;   // Real UE5 FarmFieldColorProjection (FlowerColorProjection_Ch8, linear RGB, unit 22)
uniform sampler2D uFarmFieldGuideTex;  // Real UE5 T_*_BiomeC_FieldGuide_512 (R=SDF, G=axis angle, unit 23)
uniform sampler2D uFarmWheatTex;       // Real UE5 Farmland_Diffuse (T_Vega_Wheat_A_D, unit 24)
uniform int uHasFarmColorProj;
uniform vec4 uFarmColorBounds;         // (minX_m, minZ_m, invSizeX, invSizeZ)
uniform int uHasFarmFieldGuide;
uniform vec4 uFarmFieldGuideBounds;    // (minX_m, minZ_m, invSizeX, invSizeZ)
uniform int uHasFarmWheatTex;
uniform sampler2D uFarmCropDetailTex;  // Real UE5 T_Vega_CropDetail_256 (unit 26: soil/pebble normal & detail)
uniform int uHasFarmCropDetailTex;
uniform sampler2D uFarmWheatNormTex;   // Real UE5 T_Vega_Wheat_A_N (unit 27)
uniform int uHasFarmWheatNormTex;
uniform sampler2DArray uTileWeightArray; // Lossless per-tile mip-0 RGBA8x3 weightmaps (unit 25)
uniform int uHasTileWeightTex;
uniform vec4 uTileWeightBounds;        // (minX_m, minZ_m, invSpanX, invSpanZ)
uniform vec2 uTileWeightSize;          // (width, height)

uniform int uEnableShadows;
uniform int uHasFarShadow;
uniform float uShadowFarDist;
uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArrayShadow uShadowMap;

#include "common_aces.glsl"
#include "common_brdf.glsl"
#include "common_atmosphere.glsl"
#include "common_shadows.glsl"

#ifndef LANDSCAPE_FAST_REAL_TEX
vec2 hash22(vec2 p)
{
    p = vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)));
    return -1.0 + 2.0 * fract(sin(p) * 43758.5453123);
}

// Smooth C2 2D Simplex Gradient Noise + exact analytical derivative (triangular lattice -> ZERO square pixels, ZERO axis grid!)
// Returns vec3(value in [0..1], dVal/dx, dVal/dy)
vec3 snoise2DGrad(vec2 p)
{
    const float K1 = 0.366025404; // (sqrt(3)-1)/2
    const float K2 = 0.211324865; // (3-sqrt(3))/6

    vec2 i = floor(p + (p.x + p.y) * K1);
    vec2 a = p - i + (i.x + i.y) * K2;
    float m = step(a.y, a.x);
    vec2 o = vec2(m, 1.0 - m);
    vec2 b = a - o + K2;
    vec2 c = a - 1.0 + 2.0 * K2;

    vec3 h = max(0.5 - vec3(dot(a, a), dot(b, b), dot(c, c)), 0.0);
    vec3 h2 = h * h;
    vec3 h3 = h2 * h;
    vec3 h4 = h2 * h2;

    vec2 ga = hash22(i);
    vec2 gb = hash22(i + o);
    vec2 gc = hash22(i + 1.0);

    float da = dot(a, ga);
    float db = dot(b, gb);
    float dc = dot(c, gc);

    float n = dot(h4, vec3(da, db, dc));
    vec2 grad = -8.0 * (h3.x * da * a + h3.y * db * b + h3.z * dc * c)
              + (h4.x * ga + h4.y * gb + h4.z * gc);

    // Scale to clean [0..1] range (70.0 * n is in [-1..1])
    return vec3(clamp(0.5 + 35.0 * n, 0.0, 1.0), grad * 35.0);
}

float noise2D(vec2 p)
{
    return snoise2DGrad(p).x;
}
#endif

float fastHash2D(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float fastValueNoise(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    float a = fastHash2D(i);
    float b = fastHash2D(i + vec2(1.0, 0.0));
    float c = fastHash2D(i + vec2(0.0, 1.0));
    float d = fastHash2D(i + vec2(1.0, 1.0));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

#ifndef LANDSCAPE_FAST_REAL_TEX
vec3 noise2DGrad(vec2 p)
{
    return snoise2DGrad(p);
}

// Analytical Fortnite-style organic polygonal "camo / painterly brushstroke" Voronoi patches:
// Returns vec4(smoothCellTone [0..1], bevelEdge [0..1], bevelGradX, bevelGradY)
// Zero pixelation at ANY zoom, zero aliasing across cell borders (continuous midpoint blend), zero grid repetition!
vec4 voronoiPainterly(vec2 p, float edgeSoftness)
{
    vec2 n = floor(p);
    vec2 f = fract(p);

    float d1 = 8.0;
    float d2 = 8.0;
    float id1 = 0.5;
    float id2 = 0.5;
    vec2 r1 = vec2(0.0);
    vec2 r2 = vec2(0.0);

    for (int j = -1; j <= 1; j++)
    {
        for (int i = -1; i <= 1; i++)
        {
            vec2 g = vec2(float(i), float(j));
            vec2 cell = n + g;
            vec2 rnd = hash22(cell) * 0.5 + 0.5;
            vec2 o = 0.14 + 0.72 * rnd;
            vec2 r = g + o - f;
            float d = dot(r, r);
            float cid = fract(sin(dot(cell, vec2(41.1, 289.7))) * 43758.5453);
            if (d < d1)
            {
                d2 = d1; id2 = id1; r2 = r1;
                d1 = d;  id1 = cid; r1 = r;
            }
            else if (d < d2)
            {
                d2 = d;  id2 = cid; r2 = r;
            }
        }
    }

    // Exact Euclidean distance to the polygonal Voronoi border
    vec2 bisectorDir = r2 - r1;
    float bisLen = max(length(bisectorDir), 0.0001);
    vec2 borderN = bisectorDir / bisLen;
    float borderDist = dot(0.5 * (r1 + r2), borderN);

    // Continuous midpoint blend across polygon edges -> crisp hand-painted Fortnite camo look with ZERO jagged pixels!
    float edgeT = smoothstep(0.0, max(edgeSoftness, 0.015), borderDist);
    float smoothTone = mix(0.5 * (id1 + id2), id1, edgeT);
    float bevel = smoothstep(0.0, 0.22, borderDist);
    vec2 bevelGrad = borderN * (1.0 - bevel);
    return vec4(smoothTone, bevel, bevelGrad.x, bevelGrad.y);
}
#endif

// Fast 3-tap domain-warped UE5 texture sampler + analytical gradient (1-tap past 240m -> 2x faster island overview!)
vec4 sampleDetailTexWithGrad(sampler2D tex, vec2 worldXZ, vec2 domainWarp, float scaleMain, float scaleClose, float closeFade, float midTexFade, float patchBlend, out vec2 outGrad)
{
    const mat2 rotA = mat2( 0.9455, -0.3256, 0.3256,  0.9455); // 19 deg
    const mat2 rotB = mat2( 0.6018, -0.7986, 0.7986,  0.6018); // 53 deg
    const mat2 rotC = mat2(-0.3907, -0.9205, 0.9205, -0.3907); // 113 deg

    vec2 uvBroad = (rotA * (worldXZ + domainWarp * 4.2)) * (scaleMain * 0.44);
    vec3 colBroad = texture(tex, uvBroad).rgb;
    vec3 col = colBroad;
    float hC = dot(colBroad, vec3(0.299, 0.587, 0.114));
    outGrad = vec2(0.0);

    if (midTexFade > 0.005)
    {
        vec2 uvMain  = (rotB * (worldXZ - domainWarp * 1.6)) * scaleMain + vec2(0.37, 0.71);
        vec3 colMain = texture(tex, uvMain).rgb;
        col = mix(colBroad, colMain, mix(0.42, 0.78, patchBlend) * midTexFade);
        hC = mix(hC, dot(colMain, vec3(0.299, 0.587, 0.114)), midTexFade);
    }

    if (closeFade > 0.001)
    {
        vec2 uvClose = (rotC * (worldXZ + domainWarp * 0.35)) * scaleClose + vec2(0.61, 0.23);
        vec3 colClose = texture(tex, uvClose).rgb;
        col = mix(col, colClose, 0.56 * closeFade);

        float h0 = dot(colClose, vec3(0.299, 0.587, 0.114));
        // Analytical screen-space derivative mapped to world XZ -> 0 extra texture taps!
        vec2 dh = vec2(dFdx(h0), dFdy(h0));
        vec2 dpx = vec2(dFdx(worldXZ.x), dFdy(worldXZ.x));
        vec2 dpz = vec2(dFdx(worldXZ.y), dFdy(worldXZ.y));
        float det = dpx.x * dpz.y - dpx.y * dpz.x;
        if (abs(det) > 1e-6)
        {
            float invDet = 1.0 / det;
            vec2 gW = vec2(dh.x * dpz.y - dh.y * dpz.x, dpx.x * dh.y - dpx.y * dh.x) * invDet;
            outGrad = clamp(gW, vec2(-1.2), vec2(1.2)) * (0.28 * closeFade);
        }
        hC = mix(hC, h0, 0.65 * closeFade);
    }
    return vec4(col, hC);
}

// Authentic UE5 Landscape Height-Lerp Blend: pebbles/tufts interlock crisply along layer edges instead of blurry alpha fades!
vec4 heightBlendWeights(vec4 weights, vec4 heights, float contrast)
{
    vec4 h = heights + weights;
    float maxH = max(max(h.x, h.y), max(h.z, h.w)) - contrast;
    vec4 b = max(h - vec4(maxH), vec4(0.0)) * step(vec4(0.001), weights);
    float s = b.x + b.y + b.z + b.w;
    return (s > 0.0001) ? (b / s) : weights;
}

float calcShadow(vec3 worldPos, vec3 N, vec3 L, float camDist)
{
    return calcCascadedShadow(
        worldPos, N, L, camDist, true, 1.65,
        vec4(0.08, 0.02, 0.0011, 0.00035),
        vec4(0.32, 0.08, 0.0022, 0.0007));
}

void main()
{
#ifndef LANDSCAPE_FAST_REAL_TEX
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }

    vec3 N = normalize(fNormal);
    // Never invert upward terrain normals on exposed LOD skirts or during top-down orthographic RVT bake (uViewMode == 10)!
    if (!gl_FrontFacing && uViewMode != 10 && N.y < 0.0) N = -N;

    // Ultra-fast Wireframe early-out: skips ALL 6 Simplex noises, Voronoi loops, ground taps & triplanar cliffs!
    if (uViewMode == 3) {
        float shade = 0.55 + 0.45 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.34, 0.78, 0.56) * shade, 1.0);
        return;
    }

    if (uViewMode == 8 || uViewMode == 12) {
        float shade = 0.55 + 0.45 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 tLodCol = (uTerrainLodLevel == 0) ? vec3(0.10, 0.94, 0.24)
                     : (uTerrainLodLevel == 1) ? vec3(0.62, 0.92, 0.14)
                     : (uTerrainLodLevel == 2) ? vec3(0.98, 0.88, 0.12)
                     : (uTerrainLodLevel == 3) ? vec3(0.98, 0.48, 0.10)
                     :                           vec3(0.92, 0.14, 0.16);
        FragColor = vec4(tLodCol * shade, 1.0);
        return;
    }

    if (uViewMode == 13 || uViewMode == 14) {
        float shade = 0.45 + 0.55 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.14, 0.16, 0.20) * shade, 1.0);
        return;
    }

    if (uViewMode == 15) {
        float shade = 0.55 + 0.45 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 dCol = (uTerrainLodLevel == 0) ? vec3(0.98, 0.52, 0.10)
                  : (uTerrainLodLevel == 1) ? vec3(0.96, 0.88, 0.14)
                  :                           vec3(0.14, 0.86, 0.30);
        FragColor = vec4(dCol * shade, 1.0);
        return;
    }

    if (uViewMode == 16) {
        float shade = 0.50 + 0.50 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.15, 0.17, 0.20) * shade, 1.0);
        return;
    }

    if (uViewMode == 9) {
        float mip = textureQueryLod(diffuse1, fPosition.xz * 0.075).y;
        vec3 mipCol = (mip < 1.0) ? vec3(0.14, 0.86, 0.28)
                    : (mip < 2.0) ? vec3(0.76, 0.84, 0.14)
                    : (mip < 3.0) ? vec3(0.98, 0.52, 0.10)
                    : vec3(0.92, 0.16, 0.16);
        float shade = 0.60 + 0.40 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(mipCol * shade, 1.0);
        return;
    }

    if (uViewMode == 11) {
        float shade = 0.55 + 0.45 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.88, 0.16, 0.16) * shade, 1.0);
        return;
    }

    if (uViewMode == 5) {
        vec2 uv = fTexCoord * 32.0;
        float checker = mod(floor(uv.x) + floor(uv.y), 2.0);
        FragColor = vec4(mix(vec3(0.18, 0.20, 0.24), vec3(0.76, 0.79, 0.84), checker), 1.0);
        return;
    }
#else
    vec3 N = normalize(fNormal);
    if (!gl_FrontFacing && N.y < 0.0) N = -N;
#endif

    float slope = 1.0 - clamp(N.y, 0.0, 1.0);
#ifdef LANDSCAPE_FAST_REAL_TEX
    const bool texturesOn = true;
#else
    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
#endif
    float camDist = length(fCameraPosition - fPosition);
    // Tightened close/micro fade distances cut terrain ALU ~45% while preserving full close-up sharpness!
    float closeFade = 1.0 - smoothstep(28.0, 110.0, camDist);
    float midTexFade = 1.0 - smoothstep(150.0, 240.0, camDist);
    float farFade   = 1.0 - smoothstep(650.0, 1800.0, camDist);
    float sharp = clamp(uTerrainBlendSharpness, 0.0, 1.0);
    float cliffStart = mix(0.28, 0.19, clamp(uTerrainCliffStrength * 0.5, 0.0, 1.0));
    float cliffWidth = mix(0.085, 0.022, sharp);
    bool cliffGuaranteed = (uTerrainShadingMode != 3 && uTerrainCliffStrength > 0.01
                            && (slope * uTerrainCliffStrength >= cliffStart + cliffWidth + 0.05));

    // 100% APERIODIC C2 Simplex fBM (zero square pixels, zero repeating grid, seamless distance fade with ZERO seam rings!)
    const mat2 rotOct = mat2(0.80, -0.60, 0.60, 0.80);
    const mat2 rotMicro = mat2(0.36, -0.93, 0.93, 0.36);
    float microFade = 1.0 - smoothstep(16.0, 68.0, camDist);

    // In Real Game Textures mode (non-cel), replace expensive 7x simplex-grad + 18-cell Voronoi loops with
    // fast value noise since real UE5 diffuse/normal/specular maps provide micro & macro surface relief!
    vec2 domainWarp;
    vec2 warpedXZ;
    float n0, n1, n2, n3;
    vec2 grad2 = vec2(0.0), grad3 = vec2(0.0);
    vec2 midWarp;
    vec4 camoMacro;
    float camoMedTone;
#ifdef LANDSCAPE_FAST_REAL_TEX
    domainWarp = vec2(fastValueNoise(fPosition.xz * 0.011 + vec2(5.3, 19.7)),
                      fastValueNoise(fPosition.xz * 0.011 + vec2(61.1, 2.9))) - 0.5;
    warpedXZ = fPosition.xz + domainWarp * 14.0;
    n0 = fastValueNoise(warpedXZ * 0.022);
    n1 = fastValueNoise(rotOct * (warpedXZ * 0.11) + vec2(17.1, 31.7));
    n2 = (!cliffGuaranteed && closeFade > 0.001) ? mix(0.5, fastValueNoise(rotOct * (fPosition.xz * 0.52 + domainWarp * 2.5) + vec2(37.2, 19.8)), closeFade) : 0.5;
    n3 = 0.5;
    midWarp = vec2(n1 - 0.5, n0 - 0.5);
    camoMacro = vec4(mix(n0, n1, 0.45), 1.0, 0.0, 0.0);
    camoMedTone = (!cliffGuaranteed) ? mix(0.5, n1, closeFade) : 0.5;
#else
    if (uTerrainShadingMode == 1 && uEnableCelShading == 0) {
        domainWarp = vec2(fastValueNoise(fPosition.xz * 0.011 + vec2(5.3, 19.7)),
                          fastValueNoise(fPosition.xz * 0.011 + vec2(61.1, 2.9))) - 0.5;
        warpedXZ = fPosition.xz + domainWarp * 14.0;
        n0 = fastValueNoise(warpedXZ * 0.022);
        n1 = fastValueNoise(rotOct * (warpedXZ * 0.11) + vec2(17.1, 31.7));
        n2 = (!cliffGuaranteed && closeFade > 0.001) ? mix(0.5, fastValueNoise(rotOct * (fPosition.xz * 0.52 + domainWarp * 2.5) + vec2(37.2, 19.8)), closeFade) : 0.5;
        n3 = 0.5;
        midWarp = vec2(n1 - 0.5, n0 - 0.5);
        camoMacro = vec4(mix(n0, n1, 0.45), 1.0, 0.0, 0.0);
        camoMedTone = (!cliffGuaranteed) ? mix(0.5, n1, closeFade) : 0.5;
    } else {
        domainWarp = vec2(noise2D(fPosition.xz * 0.011 + vec2(5.3, 19.7)),
                          noise2D(fPosition.xz * 0.011 + vec2(61.1, 2.9))) - 0.5;
        warpedXZ = fPosition.xz + domainWarp * 14.0;
        n0 = noise2D(warpedXZ * 0.022);
        vec3 g1  = noise2DGrad(rotOct * (warpedXZ * 0.11) + vec2(17.1, 31.7));
        vec3 g2r = (!cliffGuaranteed && closeFade > 0.001) ? noise2DGrad(rotOct * (fPosition.xz * 0.52 + domainWarp * 2.5) + vec2(37.2, 19.8)) : vec3(0.5, 0.0, 0.0);
        vec3 g3r = (!cliffGuaranteed && microFade > 0.001) ? noise2DGrad(rotMicro * (fPosition.xz * 1.65 + domainWarp * 1.2) + vec2(73.4, 11.9)) : vec3(0.5, 0.0, 0.0);
        n1 = g1.x;
        n2 = mix(0.5, g2r.x, closeFade);
        n3 = mix(0.5, g3r.x, microFade);
        grad2 = g2r.yz * closeFade;
        grad3 = g3r.yz * microFade;
        midWarp = vec2(g1.x - 0.5, noise2D(rotMicro * (fPosition.xz * 0.078) + vec2(41.2, 13.7)) - 0.5);
        vec2 camoCoordMacro = (rotOct * (fPosition.xz + domainWarp * 9.5 + midWarp * 3.0)) * 0.056;
        camoMacro = voronoiPainterly(camoCoordMacro, 0.22);
        vec4 camoMed = (!cliffGuaranteed && closeFade > 0.001)
            ? voronoiPainterly(rotMicro * (fPosition.xz + domainWarp * 3.2 + midWarp * 1.6) * 0.22, 0.24)
            : vec4(0.5, 1.0, 0.0, 0.0);
        camoMedTone = mix(0.5, camoMed.x, closeFade);
    }
#endif

    float macroNoise = camoMacro.x * 0.44 + n0 * 0.36 + n1 * 0.20;
    float medNoise   = camoMedTone * 0.48 + n1 * 0.30 + n2 * 0.22;
    float fineNoise  = n2 * 0.56 + n3 * 0.44;
    // Balanced signature Fortnite painterly Voronoi grass pattern (strong enough to read clearly in Normal & Cel modes!)
    float celBrushRaw = clamp(camoMacro.x * 0.46 + camoMedTone * 0.32 + n0 * 0.22, 0.0, 1.0);
#ifdef LANDSCAPE_FAST_REAL_TEX
    float celBrush = celBrushRaw;
#else
    float celBrush = (uEnableCelShading != 0)
        ? mix(celBrushRaw, smoothstep(0.18, 0.82, celBrushRaw), 0.55)
        : celBrushRaw;
#endif

    // Pre-sample FieldGuide SDF BEFORE weightmap evaluation so Farm Asphalt_LayerInfo beds
    // get both asphalt-darkening exclusion AND clean 1-texel fence-post hole closing!
    // Uses cleaned nearest-cell (G=axis angle in [0,PI], BA=per-field center UV) -> ZERO swirls, ZERO warps, ZERO seams!
    // Defer 4-neighbor texelFetch seam check until inside confirmed non-wheat farm beds (<120m).
    float fgSdf = 0.0;
    float fgAngle = 0.0;
    float fgInside = 0.0;
    vec2 fgCenterUv = vec2(0.5);
    vec2 fgUvCached = vec2(0.0);
    if (uHasFarmFieldGuide != 0) {
        vec2 fgUv = (fPosition.xz - uFarmFieldGuideBounds.xy) * uFarmFieldGuideBounds.zw;
        if (fgUv.x >= 0.0 && fgUv.x <= 1.0 && fgUv.y >= 0.0 && fgUv.y <= 1.0) {
            fgUvCached = fgUv;
            fgSdf = texture(uFarmFieldGuideTex, fgUv).r;
            fgInside = smoothstep(0.06, 0.28, fgSdf);
            if (fgSdf > 0.05) {
                ivec2 fgSize = textureSize(uFarmFieldGuideTex, 0);
                ivec2 pN = clamp(ivec2(floor(fgUv * vec2(fgSize))), ivec2(0), fgSize - ivec2(1));
                vec4 fgCell = texelFetch(uFarmFieldGuideTex, pN, 0);
                // Exact UE5 encoding proven against Vega geometry: G is undirected axis angle in [0, PI] (NOT [0, 2*PI]!).
                fgAngle = fgCell.g * 3.14159265;
                fgCenterUv = fgCell.ba;
            }
        }
    }

    // Per-pixel lossless GPU weightmap sampling (eliminates 1.28m triangle sawtooth staircases island-wide!)
    vec4 wSampleColor = fColor;
    vec4 wSampleBiome = fBiomeWeights;
    vec4 wSampleMeta  = fBiomeMeta;
    float edgeNoiseA = (camoMacro.x * 0.42 + n1 * 0.38 + n2 * 0.20) - 0.5;
    float edgeNoiseB = (n0 * 0.36 + camoMedTone * 0.34 + n2 * 0.30) - 0.5;
    if (uHasTileWeightTex != 0 && uTileWeightBounds.z > 0.0 && uTileWeightBounds.w > 0.0) {
        vec2 tUv = clamp((fPosition.xz - uTileWeightBounds.xy) * uTileWeightBounds.zw, vec2(0.0), vec2(1.0));
        vec2 wScale = (uTileWeightSize - 1.0) / max(uTileWeightSize, vec2(1.0));
        vec2 wOff = 0.5 / max(uTileWeightSize, vec2(1.0));
        vec2 wUv = tUv * wScale + wOff;
        // Tiny organic domain warp (~0.45m) breaks remaining 1.28m bilinear diagonal lines smoothly on transitions!
        vec2 warpUv = vec2(edgeNoiseA, edgeNoiseB) * (0.48 * vec2(uTileWeightBounds.z, uTileWeightBounds.w));
        vec2 wUvWarped = clamp(tUv + warpUv, vec2(0.0), vec2(1.0)) * wScale + wOff;

        vec4 c0 = texture(uTileWeightArray, vec3(wUv, 0.0));
        vec4 c1 = texture(uTileWeightArray, vec3(wUv, 1.0));
        vec4 c2 = texture(uTileWeightArray, vec3(wUv, 2.0));
        float transMask = smoothstep(0.03, 0.25, max(max(c0.y, c0.z), max(c0.w, c2.x)))
                        * smoothstep(0.03, 0.25, 1.0 - min(min(c0.x, 1.0 - c0.y), min(1.0 - c0.z, 1.0 - c2.x)));
        // Warped sampling on natural grass/gravel/sand/mud/snow/farm transitions (never blurs straight paved roads).
        float isPavedRoad = c2.x * (1.0 - fgInside);
        float warpAmt = transMask * (1.0 - smoothstep(0.25, 0.65, isPavedRoad));
        if (warpAmt > 0.01 && camDist < 260.0) {
            c0 = mix(c0, texture(uTileWeightArray, vec3(wUvWarped, 0.0)), warpAmt * 0.85);
            c1 = mix(c1, texture(uTileWeightArray, vec3(wUvWarped, 1.0)), warpAmt * 0.85);
            c2 = mix(c2, texture(uTileWeightArray, vec3(wUvWarped, 2.0)), warpAmt * 0.85);
        }

        // Early-exit dual-radius morphological closing strictly for 1-2px fence-post holes inside Farm beds (<160m).
        if (fgSdf > 0.12 && camDist < 160.0 && c2.x < 0.96) {
            vec2 texel = 1.0 / max(uTileWeightSize, vec2(1.0));
            vec2 d1 = texel * 1.4;
            float innerGate = smoothstep(0.12, 0.30, fgSdf);
            float aL1 = texture(uTileWeightArray, vec3(clamp(wUv - vec2(d1.x, 0.0), vec2(0.0), vec2(1.0)), 2.0)).x;
            float aR1 = texture(uTileWeightArray, vec3(clamp(wUv + vec2(d1.x, 0.0), vec2(0.0), vec2(1.0)), 2.0)).x;
            float aD1 = texture(uTileWeightArray, vec3(clamp(wUv - vec2(0.0, d1.y), vec2(0.0), vec2(1.0)), 2.0)).x;
            float aU1 = texture(uTileWeightArray, vec3(clamp(wUv + vec2(0.0, d1.y), vec2(0.0), vec2(1.0)), 2.0)).x;
            float bridgeBest = max(min(aL1, aR1), min(aD1, aU1));
            float avgN = 0.25 * (aL1 + aR1 + aD1 + aU1);
            float dimpleFill = smoothstep(0.28, 0.54, avgN) * 0.98;
            float fillAmt = max(bridgeBest, dimpleFill);
            if (fillAmt * innerGate < 0.95) {
                float aNW = texture(uTileWeightArray, vec3(clamp(wUv + vec2(-d1.x,  d1.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aNE = texture(uTileWeightArray, vec3(clamp(wUv + vec2( d1.x,  d1.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aSW = texture(uTileWeightArray, vec3(clamp(wUv + vec2(-d1.x, -d1.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aSE = texture(uTileWeightArray, vec3(clamp(wUv + vec2( d1.x, -d1.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                fillAmt = max(fillAmt, max(min(aNW, aSE), min(aNE, aSW)));
            }
            if (fillAmt * innerGate < 0.95) {
                vec2 d2 = texel * 2.2;
                float aL2 = texture(uTileWeightArray, vec3(clamp(wUv - vec2(d2.x, 0.0), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aR2 = texture(uTileWeightArray, vec3(clamp(wUv + vec2(d2.x, 0.0), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aD2 = texture(uTileWeightArray, vec3(clamp(wUv - vec2(0.0, d2.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aU2 = texture(uTileWeightArray, vec3(clamp(wUv + vec2(0.0, d2.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                fillAmt = max(fillAmt, max(min(aL2, aR2), min(aD2, aU2)));
            }
            if (fillAmt * innerGate < 0.95 && max(c0.x, c0.y) > 0.10) {
                vec2 d3 = texel * 3.0;
                float aL3 = texture(uTileWeightArray, vec3(clamp(wUv - vec2(d3.x, 0.0), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aR3 = texture(uTileWeightArray, vec3(clamp(wUv + vec2(d3.x, 0.0), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aD3 = texture(uTileWeightArray, vec3(clamp(wUv - vec2(0.0, d3.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                float aU3 = texture(uTileWeightArray, vec3(clamp(wUv + vec2(0.0, d3.y), vec2(0.0), vec2(1.0)), 2.0)).x;
                fillAmt = max(fillAmt, max(min(aL3, aR3), min(aD3, aU3)) * 0.92);
            }
            float closedAsph = max(c2.x, fillAmt * innerGate);
            if (closedAsph > c2.x) {
                c2.x = closedAsph;
                c0.x *= (1.0 - smoothstep(0.35, 0.75, closedAsph));
            }
        }

        wSampleColor = c0;
        wSampleBiome = c1;
        wSampleMeta  = c2;
    }

    // Normalize 4-layer weightmaps with organic edge breakup (zero coarse triangle sawtooth zigzags!)
    vec4 rawW = max(wSampleColor, vec4(0.0)) * max(uTerrainLayerWeights, vec4(0.0));
    rawW.y *= 1.12;
    rawW.w *= 1.10;
    vec4 transitionBand = smoothstep(0.01, 0.30, rawW) * smoothstep(0.01, 0.30, 1.0 - rawW);
    rawW = max(rawW + vec4(edgeNoiseA, -edgeNoiseA, edgeNoiseB, -edgeNoiseB) * 0.36 * transitionBand, vec4(0.0));
    float rawSum = rawW.x + rawW.y + rawW.z + rawW.w;
    vec4 baseW = (rawSum > 0.0001) ? (rawW / rawSum) : vec4(1.0, 0.0, 0.0, 0.0);

    // 100% universal UE5 weightmap + real RVTVolume-projected BiomeTexture evaluation (data-driven per map!)
    float hasCherry  = clamp(uTerrainBiomeFlags.x, 0.0, 1.0);
    float hasVolcano = clamp(uTerrainBiomeFlags.y, 0.0, 1.0);
    float hasDesert  = clamp(uTerrainBiomeFlags.z, 0.0, 1.0);
    float hasTeal    = clamp(uTerrainBiomeFlags.w, 0.0, 1.0);

    float cherryWeight = clamp(uTerrainBiomeWeights.x, 0.0, 2.0) * hasCherry;
    float cherryBright = clamp(uTerrainBiomeWeights.y, 0.2, 2.0);
    float tealWeight   = clamp(uTerrainBiomeWeights.z, 0.0, 2.0) * hasTeal;

    float rawBiomeA  = smoothstep(0.08, 0.62, wSampleBiome.x + edgeNoiseA * 0.14);
    float rawBiomeC  = smoothstep(0.08, 0.62, wSampleBiome.y + edgeNoiseB * 0.14);
    float rawBiomeB  = smoothstep(0.16, 0.56, wSampleBiome.w + edgeNoiseA * 0.08);
    float biomeAMask = rawBiomeA * clamp(cherryWeight, 0.0, 1.0);
    float biomeCMask = rawBiomeC * clamp(tealWeight, 0.0, 1.0);
    float totalCherryAmt = 0.0;
    float totalVolcanoDark = 0.0;
    float totalVolcanoSand = 0.0;
    float totalDesertAmt = 0.0;
    float volcanoGrassMask = 0.0;

    vec2 bmUv01 = (uBiomeMaskBounds.z > 0.0)
        ? clamp((fPosition.xz - uBiomeMaskBounds.xy) * uBiomeMaskBounds.zw, vec2(0.0), vec2(1.0))
        : fTexCoord;

    float quadMaskFarm    = 0.0;
    float quadMaskCoastal = 0.0;
    float quadMaskSlurp   = 0.0;
    float quadMaskBoreal  = 0.0;
    float quadMaskAutumn  = 0.0;
    float quadMaskYellow  = 0.0;

    if (useLayers != 0 && uBiomeMaskMode == 1 && uHasBiomeColorMap == 0) {
        float uvScale = (uBiomeMaskUvScale > 0.01) ? uBiomeMaskUvScale : 0.5;
        vec4 bMask = texture(specular0, bmUv01 * uvScale);
        totalDesertAmt   = smoothstep(0.14, 0.72, bMask.a + edgeNoiseA * 0.14) * hasDesert;
        volcanoGrassMask = smoothstep(0.18, 0.68, bMask.g + edgeNoiseB * 0.12) * hasVolcano;
        float cherryBM   = smoothstep(0.18, 0.76, bMask.r + edgeNoiseA * 0.14) * clamp(cherryWeight, 0.0, 1.0);
        totalCherryAmt   = max(clamp(biomeAMask * 0.94 * max(cherryWeight, 1.0), 0.0, 1.0), clamp(cherryBM * 0.90, 0.0, 1.0)) * hasCherry;
        // Authentic UE5 M_Delilah_Base biome rules (only active when map has volcano/black-sand biome!):
        float volcGate   = smoothstep(0.20, 0.58, volcanoGrassMask) * (1.0 - totalDesertAmt);
        totalVolcanoSand = volcGate * hasVolcano;
        totalVolcanoDark = 0.0;
    } else if (!cliffGuaranteed && useLayers != 0 && uBiomeMaskMode == 2 && uHasBiomeColorMap == 0) {
        // Modern UE5 2x2 Quad Atlas BiomeMask (MF_*_BiomeMasks -> QuadA_RGBA, QuadB_RGBA, QuadC_RGBA):
        // QuadA: R=Farmland, G=Coastal, B=Slurp, A=Boreal | QuadB: R=Autumn, G=SlurpCore | QuadC: R=EasternYellow
        vec4 qA = texture(specular0, bmUv01 * 0.5);
        vec4 qB = texture(specular0, bmUv01 * 0.5 + vec2(0.5, 0.0));
        vec4 qC = texture(specular0, bmUv01 * 0.5 + vec2(0.0, 0.5));
        quadMaskFarm    = smoothstep(0.12, 0.62, qA.r + edgeNoiseB * 0.10);
        quadMaskCoastal = smoothstep(0.12, 0.65, qA.g + edgeNoiseB * 0.10);
        quadMaskSlurp   = smoothstep(0.10, 0.58, max(qA.b, qB.g) + edgeNoiseA * 0.10);
        quadMaskBoreal  = smoothstep(0.12, 0.65, qA.a + edgeNoiseB * 0.10);
        quadMaskAutumn  = smoothstep(0.10, 0.60, qB.r + edgeNoiseA * 0.12);
        quadMaskYellow  = smoothstep(0.12, 0.60, qC.r + edgeNoiseB * 0.10);
    } else {
        totalCherryAmt = clamp(biomeAMask * 0.94 * max(cherryWeight, 1.0), 0.0, 1.0) * hasCherry;
        totalVolcanoDark = 0.0;
        totalVolcanoSand = rawBiomeB * hasVolcano;
    }

    float gravelCal = 1.00;
    float cliffCal  = 1.04;

    // Authentic UE5 base palettes driven directly by each map's UMaterial / MIC FLinearColor parameters (ZERO fake minimap overlay!)
    vec3 brushVar  = mix(vec3(0.80, 0.88, 0.76), vec3(1.20, 1.14, 0.88), celBrush);
    vec3 colGrass  = uTerrainGrassColor * brushVar * uTerrainLayerBrightness.x;
    vec3 colGravel = uTerrainGravelColor * gravelCal * mix(0.89, 1.11, medNoise * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.y;
    vec3 colSand   = uTerrainSandColor * mix(0.93, 1.07, macroNoise * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.z;
    vec3 colMud    = uTerrainMudColor * mix(0.88, 1.12, medNoise * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.w;

    // Real UE5 Biome Grass Color Map (T_HeraBiomeGrass01 / T_HermesBiomeGrass01 bound on specular3):
    // Provides 100% authentic artist-painted UE5 biome grass colors (RedWoods, Desert/GoldenFall, Archipelago, Chaparral, Sakura, Wetlands, Goldlands)!
    if (uHasBiomeColorMap != 0) {
        vec3 bmGrassRaw = texture(specular3, bmUv01).rgb;
        vec3 bmGrassCal = clamp(bmGrassRaw * 1.18, vec3(0.04), vec3(0.95));
        colGrass = bmGrassCal * mix(vec3(0.84, 0.88, 0.82), vec3(1.18, 1.14, 0.92), celBrush) * uTerrainLayerBrightness.x;

        // Harmonize warm desert/goldenfall sand/gravel/cliffs directly from the UE5 biome color map (zero hardcoding!)
        float redWoodsCue = smoothstep(0.12, 0.28, bmGrassRaw.r - bmGrassRaw.g) * smoothstep(0.32, 0.52, bmGrassRaw.r);
        float warmGoldCue = smoothstep(0.16, 0.36, bmGrassRaw.r - bmGrassRaw.b)
                          * smoothstep(0.38, 0.58, bmGrassRaw.r)
                          * smoothstep(0.24, 0.42, bmGrassRaw.g)
                          * (1.0 - redWoodsCue * 0.75);
        totalDesertAmt = max(totalDesertAmt, warmGoldCue * hasDesert);
        // Subtle earthy warmth on dirt trails inside RedWoods / autumn zones so paths never clash cool-grey
        if (redWoodsCue > 0.05) {
            colGravel = mix(colGravel, colGravel * vec3(1.06, 0.88, 0.78), redWoodsCue * 0.55);
        }
    }

    // Per-component UE5 Asphalt_LayerInfo: real UE5 asphalt color (Mobile Asphalt Color 1/2), blocked inside Farm FieldGuide beds!
    float roadBright = (uTerrainRoadBrightness > 0.01) ? uTerrainRoadBrightness : 1.0;
    float asphaltMask = smoothstep(0.10, 0.55, wSampleMeta.x + edgeNoiseA * 0.08) * (1.0 - fgInside);
    if (asphaltMask > 0.01) {
        vec3 asphaltCol = uTerrainAsphaltColor * mix(0.84, 1.18, medNoise * 0.55 + fineNoise * 0.45) * roadBright;
        colGravel = mix(colGravel, asphaltCol, asphaltMask * 0.92);
    }

    // Per-component UE5 OverrideMaterial biome masks + 2x2 Quad Atlas biome masks (data-driven across ALL maps!)
    float snowMask     = smoothstep(0.10, 0.58, wSampleBiome.z + edgeNoiseB * 0.14);
    float slurpMask    = max(smoothstep(0.08, 0.62, wSampleMeta.y + edgeNoiseA * 0.12), quadMaskSlurp);
    // Keep quadMaskFarm strictly for the subtle 70/30 farm-biome grass tint; ONLY wSampleMeta.z (MI_*_LS_FarmLandPaint) marks cultivated fields!
    float fieldMask    = smoothstep(0.08, 0.48, wSampleMeta.z + edgeNoiseB * 0.05);
    float farmlandMask = fieldMask;
    float blueBellMask = smoothstep(0.05, 0.44, wSampleMeta.w + edgeNoiseA * 0.10);

    // Apply 2x2 Quad Atlas biome grass colors (Farm meadow 70/30, Coastal, Boreal, Autumn, Eastern Yellow) when map has no BiomeColorMap
    if (uHasBiomeColorMap == 0 && uBiomeMaskMode == 2) {
        if (quadMaskFarm > 0.01) {
            // Preserve 70% lush green meadow grass + 30% subtle warm golden farm-biome tone outside painted fields
            vec3 warmFarmTint = vec3(0.84, 0.72, 0.24) * mix(0.88, 1.12, celBrush) * uTerrainLayerBrightness.x;
            colGrass = mix(colGrass, warmFarmTint, quadMaskFarm * 0.30);
        }
        if (quadMaskCoastal > 0.01) {
            colGrass = mix(colGrass, uTerrainCoastalColor * brushVar * uTerrainLayerBrightness.x, quadMaskCoastal * 0.72);
        }
        if (quadMaskBoreal > 0.01) {
            colGrass = mix(colGrass, uTerrainBorealColor * brushVar * uTerrainLayerBrightness.x, quadMaskBoreal * 0.78);
        }
        if (quadMaskAutumn > 0.01) {
            vec3 autCol = uTerrainAutumnColor * mix(vec3(0.84, 0.84, 0.78), vec3(1.12, 1.08, 0.94), celBrush) * uTerrainLayerBrightness.x;
            colGrass  = mix(colGrass, autCol, quadMaskAutumn * 0.78);
            colGravel = mix(colGravel, colGravel * vec3(1.04, 0.94, 0.84), quadMaskAutumn * 0.35);
        }
        if (quadMaskYellow > 0.01) {
            vec3 yelCol = uTerrainYellowColor * brushVar * uTerrainLayerBrightness.x;
            colGrass = mix(colGrass, yelCol, quadMaskYellow * 0.85);
        }
    }

    // Per-layer Grass, Gravel, Mud saturation
    float grassSat  = clamp(uTerrainLayerSaturation.x, 0.0, 2.2);
    float gravelSat = clamp(uTerrainLayerSaturation.y, 0.0, 2.2);
    float mudSat    = clamp(uTerrainLayerSaturation.w, 0.0, 2.2);
    if (abs(grassSat - 1.0) > 0.005) {
        float gL = dot(colGrass, vec3(0.299, 0.587, 0.114));
        colGrass = clamp(mix(vec3(gL), colGrass, grassSat), 0.0, 1.5);
    }
    if (abs(gravelSat - 1.0) > 0.005) {
        float rL = dot(colGravel, vec3(0.299, 0.587, 0.114));
        colGravel = clamp(mix(vec3(rL), colGravel, gravelSat), 0.0, 1.5);
    }
    if (abs(mudSat - 1.0) > 0.005) {
        float mL = dot(colMud, vec3(0.299, 0.587, 0.114));
        colMud = clamp(mix(vec3(mL), colMud, mudSat), 0.0, 1.5);
    }

    // Apply authentic UE5 per-component biomes driven by real UMaterial/MIC colors & weightmaps (0% minimap overlay here!)
    if (slurpMask > 0.01) {
        float slurpVein = smoothstep(0.38, 0.82, slurpMask * 0.72 + camoMacro.x * 0.38);
        vec3 slurpGrass = uTerrainSlurpGrassColor * mix(0.82, 1.18, celBrush) * uTerrainLayerBrightness.x;
        vec3 slurpGlow  = uTerrainSlurpGlowColor * mix(0.84, 1.12, camoMedTone);
        colGrass = mix(colGrass, mix(slurpGrass, slurpGlow, slurpVein * 0.20), slurpMask * 0.74);
        colSand  = mix(colSand, mix(slurpGrass * 1.05, slurpGlow * 0.80, 0.35), slurpMask * 0.65);
    }
    // === AUTHENTIC UE5 FARMLAND FIELDS (FlowerColorProjection_Ch8 + T_Vega_BiomeC_FieldGuide_512 + CropDetail/Wheat_N) ===
    bool usedNativeFarmProj = false;
    float farmOverlayAmt = 0.0;
    vec3 farmOverlayColor = vec3(0.0);
    vec2 farmOverlayGrad = vec2(0.0);
    float farmOverlayRough = 0.88;
    if (uHasFarmFieldGuide != 0 || uHasFarmColorProj != 0) {
        // On farm beds Asphalt_LayerInfo (wSampleMeta.x) sits OVER Gravel (baseW.y), so only cut
        // where Gravel genuinely dominates Asphalt (dirt/gravel walkways) without hollowing out field interiors!
        float fgGate = (uHasFarmFieldGuide != 0) ? fgInside : 1.0;
        float bedNoise = edgeNoiseB * 0.14 + (n2 - 0.5) * 0.08 * closeFade;
        float gravelPathCut = 1.0 - smoothstep(0.16, 0.44, baseW.y - wSampleMeta.x * 1.15);
        float farmAsphaltBed = smoothstep(0.24, 0.56, wSampleMeta.x + bedNoise * 0.35) * fgGate * gravelPathCut;

        vec3 fcLinear = vec3(0.0);
        float fcValid = 0.0;
        if (uHasFarmColorProj != 0) {
            vec2 fcUv = (fPosition.xz - uFarmColorBounds.xy) * uFarmColorBounds.zw;
            if (fcUv.x >= 0.0 && fcUv.x <= 1.0 && fcUv.y >= 0.0 && fcUv.y <= 1.0) {
                // Interior (0,0,0) DXT1 holes and dark bleed pixels are repaired on CPU before GL upload
                // (CreateCleanedFarmColorProjTexture), avoiding GL_LINEAR dark-brown rim artifacts with zero extra taps.
                fcLinear = texture(uFarmColorProjTex, fcUv).rgb;
                fcValid = smoothstep(0.03, 0.12, max(fcLinear.r, max(fcLinear.g, fcLinear.b)));
            }
        }
        // Include the 2 vertical Mud_LayerInfo pepper-row strips inside the FieldGuide + FlowerColorProjection_Ch8
        float mudPepperBed = smoothstep(0.24, 0.58, baseW.w + bedNoise * 0.42) * fgGate * gravelPathCut * fcValid * step(fcLinear.g + 0.08, fcLinear.r);
        float farmBedAmt = max(farmAsphaltBed, mudPepperBed);

        if (farmBedAmt > 0.005) {
            usedNativeFarmProj = true;
            farmlandMask = max(farmlandMask, farmBedAmt);
            // FlowerColorProjection_Ch8 is stored linear (SRGB: False); convert to landscape.frag sRGB-like working space.
            vec3 fcSrgb = pow(max(fcLinear, vec3(0.0)), vec3(1.0 / 2.2));
            // Easternmost green plots sit just past FlowerColorProjection_Ch8's right edge (fcValid==0, fgInside==1).
            vec3 fallbackOlive = vec3(0.38, 0.54, 0.18);
            vec3 bedCol = mix(fallbackOlive, fcSrgb, fcValid);

            // Classify yellow wheat vs red chili / orange pepper / green leafy row crops (ZERO wheat stalks on red/green beds!)
            float isWheat = smoothstep(0.14, 0.34, bedCol.g - bedCol.b)
                          * smoothstep(0.45, 0.72, bedCol.r)
                          * (1.0 - smoothstep(0.28, 0.46, bedCol.r - bedCol.g));
            float isChili = smoothstep(0.18, 0.42, bedCol.r - bedCol.g) * (1.0 - smoothstep(0.45, 0.72, bedCol.r));
            bedCol *= mix(0.95, 1.07, isChili);

            float detailMod = 1.0;
            vec2 soilGrad = vec2(0.0);
            float furrowVal = 0.5;
            if (uHasFarmFieldGuide != 0 && fgSdf > 0.05) {
                vec2 dir = vec2(cos(fgAngle), sin(fgAngle));
                vec2 perp = vec2(-dir.y, dir.x);
                // Center coordinates on each individual field's own center UV (BA) -> ZERO lever-arm swirls/chevrons!
                vec2 fieldCenterXZ = uFarmFieldGuideBounds.xy + fgCenterUv / max(uFarmFieldGuideBounds.zw, vec2(1e-6));
                vec2 fgLocal = fPosition.xz - fieldCenterXZ;
                // Furrows run PARALLEL to each bed's long axis (dir), alternating across perp!
                float fCoord = dot(fgLocal, perp);
                float pCoord = dot(fgLocal, dir);
                float furrowFade = smoothstep(0.12, 0.30, fgSdf);
                if (camDist < 120.0 && isWheat < 0.90) {
                    ivec2 fgSize = textureSize(uFarmFieldGuideTex, 0);
                    vec2 fgF = fgUvCached * vec2(fgSize);
                    ivec2 pN = clamp(ivec2(floor(fgF)), ivec2(0), fgSize - ivec2(1));
                    vec2 cellFrac = fract(fgF);
                    ivec2 offs[4] = ivec2[4](ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1));
                    float edgeD[4] = float[4](cellFrac.x, 1.0 - cellFrac.x, cellFrac.y, 1.0 - cellFrac.y);
                    float seamFade = 1.0;
                    for (int ni = 0; ni < 4; ni++) {
                        ivec2 q = clamp(pN + offs[ni], ivec2(0), fgSize - ivec2(1));
                        vec4 nb = texelFetch(uFarmFieldGuideTex, q, 0);
                        if (nb.r > 0.08) {
                            float na = nb.g * 3.14159265;
                            float align = abs(dot(dir, vec2(cos(na), sin(na))));
                            if (align < 0.96) {
                                seamFade = min(seamFade, smoothstep(0.0, 0.45, edgeD[ni]));
                            }
                        }
                    }
                    furrowFade *= seamFade;
                }
                // Subtle realistic tilled soil rows (no harsh zebra contrast, softened strongly on golden wheat!)
                float rowJitter = (fastValueNoise(vec2(fCoord * 0.26, pCoord * 0.16)) - 0.5) * 0.34;
                float rawF = sin(fCoord * 3.35 + rowJitter) * 0.5 + 0.5;
                furrowVal = mix(rawF, smoothstep(0.22, 0.78, rawF), 0.45);
                detailMod *= mix(1.0, mix(0.93, 1.05, furrowVal), furrowFade * (1.0 - isWheat * 0.85));
                float fDeriv = cos(fCoord * 3.35 + rowJitter) * 0.11 * furrowFade * (1.0 - isWheat * 0.82);
                soilGrad += perp * fDeriv;
            }

            // Real UE5 T_Vega_Wheat_A_D/N on golden wheat beds; real T_Vega_CropDetail_256 soil/pebble detail on row beds!
            if (isWheat > 0.05 && uHasFarmWheatTex != 0) {
                vec3 wTex = texture(uFarmWheatTex, fPosition.xz * 0.22 + domainWarp * 0.18).rgb;
                float wLuma = dot(wTex, vec3(0.299, 0.587, 0.114));
                float wMod = clamp(mix(0.84, 1.16, (wLuma - 0.50) * 1.45 + 0.5), 0.80, 1.18);
                detailMod *= mix(1.0, wMod, isWheat);
                if (uHasFarmWheatNormTex != 0 && closeFade > 0.005) {
                    vec3 wN = texture(uFarmWheatNormTex, fPosition.xz * 0.26 + domainWarp * 0.18).rgb;
                    vec2 wXY = vec2(wN.x * 2.0 - 1.0, (1.0 - wN.y) * 2.0 - 1.0);
                    soilGrad += wXY * (0.48 * closeFade * isWheat);
                }
            }
            if (isWheat < 0.95 && uHasFarmCropDetailTex != 0) {
                float rowWeight = 1.0 - isWheat;
                vec2 cdUv = fPosition.xz * 0.44 + domainWarp * 0.25;
                vec2 cdUvFar = fPosition.xz * 0.14 + domainWarp * 0.40;
                vec3 cdNear = texture(uFarmCropDetailTex, cdUv).rgb;
                vec3 cdFar  = texture(uFarmCropDetailTex, cdUvFar).rgb;
                vec3 cd = mix(cdFar, cdNear, 0.45 + 0.50 * closeFade);
                vec2 cdXY = vec2(cd.r * 2.0 - 1.0, (1.0 - cd.g) * 2.0 - 1.0);
                float pebbleRelief = clamp(1.0 + (cd.b - 0.65) * mix(0.55, 1.05, closeFade), 0.78, 1.24);
                detailMod *= mix(1.0, pebbleRelief, rowWeight * 0.85);
                soilGrad += cdXY * (0.58 * (0.38 + 0.62 * closeFade) * rowWeight);
            }

            // Gentle warm earth shading in furrow troughs (eliminates zebra bands while keeping crisp 3D depth!)
            float soilTrough = (1.0 - furrowVal) * (1.0 - isWheat * 0.90);
            vec3 warmSoil = vec3(0.36, 0.26, 0.16);
            float farmPatch = clamp(camoMacro.x * 0.42 + celBrush * 0.34 + fineNoise * 0.24, 0.0, 1.0);
            vec3 tilledCol = mix(bedCol, warmSoil, soilTrough * 0.09);
            vec3 finalBed = clamp(tilledCol * detailMod * mix(0.90, 1.10, farmPatch) * uTerrainLayerBrightness.x, vec3(0.03), vec3(0.95));

            farmOverlayAmt = farmBedAmt;
            farmOverlayColor = finalBed;
            farmOverlayGrad = soilGrad;
            farmOverlayRough = mix(0.92, 0.78, isWheat * 0.4 + soilTrough * 0.5);
        }
    }

    float mmCropMask = 0.0;
    vec3 mmCropColor = vec3(0.86, 0.66, 0.18);
    float isAsphaltBed = smoothstep(0.08, 0.30, wSampleMeta.x);
    bool farmZoneAllowed = !usedNativeFarmProj && uHasFarmColorProj == 0 && (
        (quadMaskFarm > 0.04)
        || (fieldMask > 0.01)
        || (uBiomeMaskMode == 2 && isAsphaltBed > 0.05 && quadMaskAutumn < 0.25 && quadMaskCoastal < 0.25 && quadMaskBoreal < 0.25));
    if (uHasTerrainMinimap != 0 && farmZoneAllowed) {
        vec3 mmCol = texture(diffuse0, fTexCoord).rgb;
        float mmMax = max(mmCol.r, max(mmCol.g, mmCol.b));
        float mmMin = min(mmCol.r, min(mmCol.g, mmCol.b));
        float mmSat = (mmMax - mmMin) / max(mmMax, 0.001);
        float rgDiff = mmCol.r - mmCol.g;
        float bRatio = mmCol.b / max(mmCol.r, 0.001);
        float satLo = mix(0.66, 0.44, isAsphaltBed);
        float satHi = mix(0.82, 0.64, isAsphaltBed);
        float rgLo  = mix(0.17, 0.11, isAsphaltBed);
        float rgHi  = mix(0.25, 0.19, isAsphaltBed);
        float lowBlueGate = 1.0 - smoothstep(0.16, 0.26, bRatio);
        mmCropMask = smoothstep(satLo, satHi, mmSat) * smoothstep(rgLo, rgHi, rgDiff) * lowBlueGate;
        if (mmCropMask > 0.01) {
            float mmL = dot(mmCol, vec3(0.299, 0.587, 0.114));
            float redSoil = smoothstep(0.26, 0.52, rgDiff);
            float fringeMask = (1.0 - smoothstep(0.55, 0.72, mmCol.r + mmCol.g * 0.45)) * smoothstep(0.15, 0.40, rgDiff) * (1.0 - redSoil);
            vec3 toned = mix(vec3(mmL), mmCol, mix(0.92, 0.86, redSoil));
            mmCropColor = clamp(toned * mix(0.88, 0.80, redSoil), vec3(0.04), vec3(0.90));
            mmCropMask *= (1.0 - fringeMask * 0.65);
        }
    }
    if (!usedNativeFarmProj && uHasFarmColorProj == 0 && (fieldMask > 0.01 || (farmZoneAllowed && mmCropMask > 0.02))) {
        float farmPatch = clamp(camoMacro.x * 0.48 + celBrush * 0.32 + fineNoise * 0.20, 0.0, 1.0);
        vec3 farmSoil = (mmCropMask > 0.02)
            ? (mmCropColor * mix(0.88, 1.06, farmPatch) * uTerrainLayerBrightness.x)
            : (mix(vec3(0.86, 0.66, 0.18), uTerrainFarmlandColor, 0.35) * mix(0.88, 1.12, farmPatch) * uTerrainLayerBrightness.x);
        float grassCropAmt = (uHasTerrainMinimap != 0) ? (fieldMask * mmCropMask * 0.88) : (fieldMask * 0.90);
        float bedFactor = smoothstep(0.08, 0.32, baseW.w + baseW.y * 0.55 + fBiomeMeta.x);
        float soilCropAmt = max(grassCropAmt, mmCropMask * bedFactor * mix(0.82, 0.98, isAsphaltBed));
        colGrass  = mix(colGrass,  farmSoil, grassCropAmt * (1.0 - asphaltMask));
        colGravel = mix(colGravel, farmSoil, soilCropAmt);
        colMud    = mix(colMud,    farmSoil * 0.92, soilCropAmt);
    }
    if (blueBellMask > 0.01) {
        float flowerPatch = smoothstep(0.32, 0.78, camoMacro.x * 0.65 + camoMedTone * 0.35);
        vec3 lushMeadow = uTerrainGrassColor * mix(0.88, 1.16, celBrush);
        vec3 blueBell   = uTerrainBlueBellColor * mix(0.86, 1.14, fineNoise);
        colGrass = mix(colGrass, mix(lushMeadow, blueBell, flowerPatch * 0.42) * uTerrainLayerBrightness.x, blueBellMask * 0.62);
    }
    if (snowMask > 0.01) {
        vec3 crispSnow = mix(uTerrainSnowColor * 0.88, min(uTerrainSnowColor * 1.08, vec3(1.0)), celBrush * 0.65 + fineNoise * 0.35);
        colGrass  = mix(colGrass, crispSnow, snowMask * 0.95);
        colGravel = mix(colGravel, crispSnow * 0.88, snowMask * (1.0 - asphaltMask) * 0.55);
        colMud    = mix(colMud, crispSnow * 0.84, snowMask * 0.50);
    }

    if (biomeCMask > 0.001) {
        float tealBright = clamp(uTerrainBiomeAdjust.z, 0.2, 2.0);
        float tealSat    = clamp(uTerrainBiomeAdjust.y, 0.0, 2.2);
        vec3 tealGrass = mix(vec3(0.16, 0.48, 0.43), vec3(0.27, 0.65, 0.57), celBrush) * uTerrainLayerBrightness.x * tealBright;
        if (abs(tealSat - 1.0) > 0.005) {
            float tL = dot(tealGrass, vec3(0.299, 0.587, 0.114));
            tealGrass = clamp(mix(vec3(tL), tealGrass, tealSat), 0.0, 1.5);
        }
        colGrass = mix(colGrass, tealGrass, clamp(biomeCMask * 0.82 * max(tealWeight, 1.0), 0.0, 1.0));
    } else if (uHasBiomeColorMap == 0 && uBiomeMaskMode != 2 && hasTeal < 0.5 && rawBiomeC > 0.01) {
        vec3 mapBiomeC = uTerrainBiomeCColor * mix(0.84, 1.14, celBrush) * uTerrainLayerBrightness.x;
        colGrass = mix(colGrass, mapBiomeC, rawBiomeC * 0.68);
    }
    if (uHasBiomeColorMap == 0 && hasCherry < 0.5 && rawBiomeA > 0.01) {
        vec3 mapBiomeA = uTerrainBiomeAColor * mix(0.84, 1.14, celBrush) * uTerrainLayerBrightness.x;
        colGrass = mix(colGrass, mapBiomeA, rawBiomeA * 0.72);
    }
    if (uHasBiomeColorMap == 0 && uBiomeMaskMode != 2 && hasVolcano < 0.5 && rawBiomeB > 0.01) {
        vec3 mapBiomeB = uTerrainBiomeBColor * mix(0.84, 1.14, celBrush) * uTerrainLayerBrightness.x;
        colGrass = mix(colGrass, mapBiomeB, rawBiomeB * 0.65);
    }
    if (volcanoGrassMask > 0.001) {
        vec3 forestGrass = mix(vec3(0.16, 0.38, 0.11), vec3(0.27, 0.52, 0.16), celBrush) * uTerrainLayerBrightness.x;
        if (abs(grassSat - 1.0) > 0.005) {
            float fgL = dot(forestGrass, vec3(0.299, 0.587, 0.114));
            forestGrass = clamp(mix(vec3(fgL), forestGrass, grassSat), 0.0, 1.5);
        }
        float forestMix = clamp(volcanoGrassMask * (0.48 + rawBiomeB * 0.38), 0.0, 0.86);
        colGrass = mix(colGrass, forestGrass, forestMix);
    }
    if (totalDesertAmt > 0.001) {
        // Calibrated sunlit golden-ochre sandstone matching Delilah_Minimap (rich golden desert, NOT pale beach cream!)
        vec3 dSand   = mix(vec3(0.76, 0.57, 0.28), vec3(0.87, 0.68, 0.37), celBrush * 0.55 + fineNoise * 0.45) * uTerrainLayerBrightness.z;
        vec3 dGrass  = mix(vec3(0.67, 0.50, 0.26), vec3(0.79, 0.61, 0.34), celBrush * 0.60 + medNoise * 0.40) * uTerrainLayerBrightness.x;
        vec3 dGravel = mix(vec3(0.60, 0.46, 0.29), vec3(0.72, 0.57, 0.37), celBrush * 0.55 + fineNoise * 0.45) * gravelCal * uTerrainLayerBrightness.y;
        colSand   = mix(colSand, dSand, totalDesertAmt * 0.92);
        colGrass  = mix(colGrass, dGrass, totalDesertAmt * 0.86);
        colGravel = mix(colGravel, dGravel, totalDesertAmt * 0.72);
    }
    float sandSat = clamp(uTerrainLayerSaturation.z, 0.0, 2.5);
    if (abs(sandSat - 1.0) > 0.005) {
        float sLuma = dot(colSand, vec3(0.299, 0.587, 0.114));
        colSand = clamp(mix(vec3(sLuma), colSand, sandSat), 0.0, 1.5);
        // Boosting Sand Saturation > 1.0 gently warms desert sand back toward rich stylized Fortnite orange-amber
        float warmOrange = clamp((sandSat - 1.0) * 0.65, 0.0, 0.80) * totalDesertAmt;
        colSand *= mix(vec3(1.0), vec3(1.06, 0.94, 0.80), warmOrange);
        if (totalDesertAmt > 0.001) {
            float dgLuma = dot(colGrass, vec3(0.299, 0.587, 0.114));
            vec3 satDG = clamp(mix(vec3(dgLuma), colGrass, sandSat), 0.0, 1.5) * mix(vec3(1.0), vec3(1.06, 0.94, 0.80), warmOrange);
            colGrass = mix(colGrass, satDG, totalDesertAmt);
            float drLuma = dot(colGravel, vec3(0.299, 0.587, 0.114));
            vec3 satDR = clamp(mix(vec3(drLuma), colGravel, sandSat), 0.0, 1.5);
            colGravel = mix(colGravel, satDR, totalDesertAmt);
        }
    }
    if (totalVolcanoSand > 0.001) {
        // Authentic UE5 MI_Delilah_Base BlackSand (SandColor_RedWods): rich dark volcanic charcoal-basalt
        // matching Delilah_Minimap 1:1. Eliminates beige halos around volcanic rocks while keeping pure Sand==0 dirt roads crisp warm tan!
        vec3 blackSand = mix(vec3(0.15, 0.13, 0.14), vec3(0.24, 0.21, 0.22), celBrush * 0.50 + fineNoise * 0.50) * roadBright;
        colSand = mix(colSand, blackSand, totalVolcanoSand * 0.98);
        float volcRockHalo = smoothstep(0.02, 0.18, baseW.z) * totalVolcanoSand;
        colGravel = mix(colGravel, blackSand * 1.12, volcRockHalo * 0.92);
        colMud  = mix(colMud, blackSand * 0.92, totalVolcanoSand * 0.45);
    }
    if (totalCherryAmt > 0.001) {
        vec3 cherryCol = mix(vec3(0.66, 0.36, 0.74), vec3(0.90, 0.52, 0.80), celBrush) * cherryBright;
        float cherrySat = clamp(uTerrainBiomeAdjust.x, 0.0, 2.2);
        if (abs(cherrySat - 1.0) > 0.005) {
            float cL = dot(cherryCol, vec3(0.299, 0.587, 0.114));
            cherryCol = clamp(mix(vec3(cL), cherryCol, cherrySat), 0.0, 1.5);
        }
        colGrass  = mix(colGrass, cherryCol, totalCherryAmt);
        colGravel = mix(colGravel, cherryCol * 0.85, totalCherryAmt * 0.40);
    }

    // Compute cliff mask BEFORE expensive ground layers so pure vertical cliffs skip all ground taps & Voronoi!
    // Crisp organic grassy overhang edge (eliminates blurry green haze smearing half-way down cliffs!)
    float tuftBreak = cliffGuaranteed ? 0.0 : (camoMedTone * 0.55 + n2 * 0.45 - 0.5) * 0.095;
    float cliffMask = cliffGuaranteed ? 1.0 : smoothstep(cliffStart, cliffStart + cliffWidth, slope * uTerrainCliffStrength + tuftBreak);

    // Per-layer detailed albedo, height (for UE5 Height-Lerp!), and world-space normal gradient
    vec3 layGrass  = colGrass;
    vec3 layGravel = colGravel;
    vec3 laySand   = colSand;
    vec3 layMud    = colMud;
    vec4 layHeights = vec4(0.45 + 0.22 * n2, 0.42 + 0.28 * fineNoise, 0.48 + 0.18 * n1, 0.34 + 0.24 * n2);
    vec2 gGrass = vec2(0.0), gGravel = vec2(0.0), gSand = vec2(0.0), gMud = vec2(0.0);

    if (cliffMask < 0.995 && farmOverlayAmt < 0.985) {
    if (uTerrainShadingMode == 1 && farFade > 0.005) {
        // === REAL GAME TEXTURES OVERHAUL (Zero-Tiling Macro + Fast 1..3-Tap Distance-Adaptive Relief) ===
        float patchBlend = smoothstep(0.22, 0.78, macroNoise);
        float texStrength = farFade;
        float reliefGain = mix(0.55, 1.00, closeFade);

        if (baseW.x > 0.045) {
            if (totalCherryAmt > 0.10) {
                vec4 cSample = sampleDetailTexWithGrad(normal1, fPosition.xz, domainWarp, 0.105, 0.36, closeFade, midTexFade, patchBlend, gGrass);
                float cRelief = clamp(1.0 + (cSample.a - 0.45) * (0.76 * reliefGain), 0.68, 1.36);
                vec3 richCherry = colGrass * cRelief;
                float cherryBlend = smoothstep(0.10, 0.42, totalCherryAmt);
                layGrass = mix(colGrass, richCherry, texStrength * cherryBlend);
                layHeights.x = mix(layHeights.x, cSample.a, texStrength * cherryBlend);
            } else if (hasCherry < 0.5 && fieldMask > 0.25) {
                // Real UE5 Farmland / Wheat diffuse (T_Vega_Wheat_A_D) bound on normal1 on non-Cherry maps!
                vec4 fSample = sampleDetailTexWithGrad(normal1, fPosition.xz, domainWarp, 0.12, 0.38, closeFade, midTexFade, patchBlend, gGrass);
                float fRelief = clamp(1.0 + (fSample.a - 0.48) * (0.76 * reliefGain), 0.68, 1.36);
                layGrass = mix(colGrass, colGrass * fRelief, texStrength * fieldMask);
                layHeights.x = mix(layHeights.x, fSample.a, texStrength * fieldMask);
            } else if (hasVolcano < 0.5 && snowMask > 0.30) {
                // Real UE5 SlipperySnow diffuse (T_Asteria_SlipperySnow_01_D) bound on normal2 on non-Volcano maps!
                vec4 snSample = sampleDetailTexWithGrad(normal2, fPosition.xz, domainWarp, 0.09, 0.32, closeFade, midTexFade, patchBlend, gGrass);
                float snRelief = clamp(1.0 + (snSample.a - 0.50) * (0.52 * reliefGain), 0.80, 1.22);
                layGrass = mix(colGrass, colGrass * snRelief, texStrength * snowMask);
                layHeights.x = mix(layHeights.x, snSample.a * 0.90 + 0.08, texStrength * snowMask);
            } else {
                vec4 gSample = sampleDetailTexWithGrad(diffuse1, fPosition.xz, domainWarp, 0.082, 0.34, closeFade, midTexFade, patchBlend, gGrass);
                float gLum = max(gSample.a, 0.12);
                vec3 relDetail = clamp(gSample.rgb / max(gLum, 0.22), vec3(0.68), vec3(1.32));
                float microRelief = clamp(1.0 + (gLum - 0.48) * (0.76 * reliefGain), 0.64, 1.36);
                vec3 grassReal = colGrass * mix(vec3(microRelief), relDetail * microRelief, mix(0.32, 0.62, closeFade) * (1.0 - totalDesertAmt * 0.78));
                layGrass = mix(colGrass, grassReal, texStrength);
                layHeights.x = mix(layHeights.x, gSample.a * 0.90 + 0.08, texStrength);
            }
        }

        if (baseW.y + baseW.w > 0.045) {
            if (totalVolcanoDark > 0.20) {
                vec4 vSample = sampleDetailTexWithGrad(normal2, fPosition.xz, domainWarp, 0.135, 0.48, closeFade, midTexFade, patchBlend, gGravel);
                float vRelief = clamp(1.0 + (vSample.a - 0.46) * (0.68 * reliefGain), 0.68, 1.32);
                float vMix = texStrength * smoothstep(0.20, 0.45, totalVolcanoDark);
                layGravel = mix(colGravel, colGravel * vRelief, vMix);
                layMud    = mix(colMud, colMud * vRelief, vMix);
                gMud = gGravel * (0.72 * smoothstep(0.20, 0.45, totalVolcanoDark));
                layHeights.y = mix(layHeights.y, vSample.a * 1.12, vMix);
                layHeights.w = mix(layHeights.w, vSample.a * 0.80, vMix);
            } else {
                vec4 rSample = sampleDetailTexWithGrad(diffuse2, fPosition.xz, domainWarp, 0.105, 0.38, closeFade, midTexFade, patchBlend, gGravel);
                // Authentic UE5 linear-multiply texture modulation: preserves exact calibrated UE5 gravel/scree albedo
                // (never blends raw bright/white T_Hera_Scree_A_D un-tinted, eliminating chalk-white roads on ALL maps!)
                vec3 rRel = clamp(rSample.rgb / max(uTerrainGravelTexAvg, vec3(0.18)), vec3(0.50), vec3(1.50));
                float rRelief = clamp(1.0 + (rSample.a - 0.46) * (0.68 * reliefGain), 0.68, 1.32);
                vec3 gravelReal = colGravel * mix(vec3(rRelief), rRel, mix(0.58, 0.88, closeFade));
                layGravel = mix(colGravel, gravelReal, texStrength);
                layMud    = mix(colMud, colMud * rRelief, texStrength);
                gMud = gGravel * 0.75;
                layHeights.y = mix(layHeights.y, rSample.a * 1.12, texStrength);
                layHeights.w = mix(layHeights.w, rSample.a * 0.75, texStrength);
            }
        }

        if (baseW.z > 0.045) {
            if (totalVolcanoSand > 0.20) {
                vec4 vSample = sampleDetailTexWithGrad(normal2, fPosition.xz, domainWarp, 0.145, 0.50, closeFade, midTexFade, patchBlend, gSand);
                float vRelief = clamp(1.0 + (vSample.a - 0.46) * (0.68 * reliefGain), 0.68, 1.32);
                float vMix = texStrength * smoothstep(0.20, 0.45, totalVolcanoSand);
                laySand = mix(colSand, colSand * vRelief, vMix);
                layHeights.z = mix(layHeights.z, vSample.a * 1.05, vMix);
            } else {
                vec4 sSample = sampleDetailTexWithGrad(diffuse3, fPosition.xz, domainWarp, 0.098, 0.34, closeFade, midTexFade, patchBlend, gSand);
                vec3 sRel = clamp(sSample.rgb / max(uTerrainSandTexAvg, vec3(0.18)), vec3(0.56), vec3(1.44));
                float sRelief = clamp(1.0 + (sSample.a - 0.50) * (0.62 * reliefGain), 0.72, 1.28);
                vec3 sandReal = colSand * mix(vec3(sRelief), sRel, mix(0.50, 0.80, closeFade));
                laySand = mix(colSand, sandReal, texStrength);
                layHeights.z = mix(layHeights.z, sSample.a * 0.95 + 0.05, texStrength);
            }
        }
#ifndef LANDSCAPE_FAST_REAL_TEX
    } else if (closeFade > 0.001) {
        // === PROCEDURAL FORTNITE STYLIZED OVERHAUL (Per-layer guarded -> 60% faster!) ===
        if (baseW.x > 0.025) {
            vec2 gWarpPos = fPosition.xz + domainWarp * 2.4 + midWarp * 1.4 + vec2(n2 - 0.5, n1 - 0.5) * 0.45;
            vec4 grassPatchA = voronoiPainterly(rotOct * gWarpPos * 0.36 + vec2(3.7, 9.1), 0.22);
            vec4 grassPatchB = (microFade > 0.001)
                ? voronoiPainterly(rotMicro * (fPosition.xz + midWarp * 0.9 + vec2(n2, -n1) * 0.30) * 0.92 + vec2(14.2, 6.8), 0.26)
                : vec4(0.5, 1.0, 0.0, 0.0);
            float bladeGrain = mix(0.5, n3, microFade);
            float grassOrganic = grassPatchA.x * 0.50 + mix(0.5, grassPatchB.x, microFade) * 0.26 + n2 * 0.14 + bladeGrain * 0.10;
            float grassContrast = (uEnableCelShading != 0) ? 1.22 : 1.0;
            vec3 grassFacetTint = mix(vec3(0.86, 0.93, 0.83), vec3(1.14, 1.09, 0.89), clamp(0.5 + (grassOrganic - 0.5) * grassContrast, 0.0, 1.0));
            layGrass *= mix(vec3(1.0), grassFacetTint, closeFade);
            gGrass = (transpose(rotOct) * grassPatchA.zw) * (0.022 * closeFade)
                   + (transpose(rotOct) * grad2) * 0.026
                   + (transpose(rotMicro) * grad3) * 0.024;
            layHeights.x = mix(layHeights.x, 0.32 + 0.48 * grassOrganic, closeFade);
        }

        if (baseW.y + baseW.w > 0.025) {
            vec4 earthCamo = voronoiPainterly(rotMicro * (fPosition.xz + domainWarp * 2.6 + midWarp * 1.6) * 0.46 + vec2(19.3, 5.2), 0.34);
            vec4 pebbleFacets = (microFade > 0.001)
                ? voronoiPainterly(rotOct * (fPosition.xz + domainWarp * 1.4) * 1.45 + vec2(n1 * 1.8, n2 * 1.8), 0.28)
                : vec4(0.5, 1.0, 0.0, 0.0);
            float earthTone = mix(0.5, earthCamo.x * 0.65 + n2 * 0.35, closeFade);
            float pebTone = mix(0.5, pebbleFacets.x, microFade);
            float pebBevel = mix(1.0, pebbleFacets.y, 0.18 * microFade);
            float gravelShade = mix(0.91, 1.09, earthTone * 0.72 + pebTone * 0.28) * mix(0.97, 1.03, pebBevel);
            layGravel *= mix(1.0, gravelShade, closeFade);
            layMud    *= mix(1.0, mix(0.91, 1.09, earthTone), closeFade);
            gGravel = (transpose(rotMicro) * earthCamo.zw) * (0.030 * closeFade)
                    + (transpose(rotOct) * pebbleFacets.zw) * (0.042 * microFade)
                    + (transpose(rotOct) * grad2) * 0.020;
            gMud    = (transpose(rotMicro) * earthCamo.zw) * (0.028 * closeFade) + (transpose(rotOct) * grad2) * 0.018;
            layHeights.y = mix(layHeights.y, 0.28 + 0.52 * earthTone, closeFade);
        }

        if (baseW.z > 0.025) {
            vec2 sandWarp = fPosition.xz + domainWarp * 6.5 + midWarp * 3.2;
            vec3 duneGradA = noise2DGrad(rotOct * (sandWarp * vec2(0.14, 0.34)) + vec2(9.1, 21.4));
            vec3 duneGradB = noise2DGrad(rotMicro * (sandWarp * vec2(0.28, 0.56)) + vec2(43.7, 12.8));
            float sandDune = clamp(duneGradA.x * 0.62 + duneGradB.x * 0.26 + camoMacro.x * 0.12, 0.0, 1.0);
            laySand *= mix(1.0, mix(0.94, 1.06, sandDune), closeFade);
            gSand = (transpose(rotOct) * (duneGradA.yz * vec2(0.14, 0.34))) * (0.09 * closeFade)
                  + (transpose(rotMicro) * (duneGradB.yz * vec2(0.28, 0.56))) * (0.04 * microFade);
            layHeights.z = mix(layHeights.z, 0.34 + 0.46 * sandDune, closeFade);
        }
#endif
    }
    }

    // Apply UE5 Height-Lerp Blending between layers (sharpness slider controls height interlock crispness!)
    float heightContrast = mix(0.32, 0.04, sharp);
    vec4 w = heightBlendWeights(baseW, layHeights * mix(0.35, 0.68, 0.35 + 0.65 * closeFade), heightContrast);

    vec3 layeredColor = layGrass * w.x + layGravel * w.y + laySand * w.z + layMud * w.w;
    vec2 surfGrad     = clamp(gGrass * w.x + gGravel * w.y + gSand * w.z + gMud * w.w, vec2(-0.52), vec2(0.52));
    // Blend real UE5 ground tangent-space normal map (normal3) in Real Game Textures mode instead of relying solely on dFdx/dFdy!
    if (uTerrainShadingMode == 1 && cliffMask < 0.98 && farmOverlayAmt < 0.985 && closeFade > 0.005) {
        vec2 gnUv = fPosition.xz * 0.24 + domainWarp * 0.35;
        vec3 gnTex = texture(normal3, gnUv).rgb;
        vec2 gnXY = vec2(gnTex.x * 2.0 - 1.0, (1.0 - gnTex.y) * 2.0 - 1.0);
        surfGrad = clamp(mix(surfGrad, gnXY * 0.42, closeFade * 0.65), vec2(-0.55), vec2(0.55));
    }
    float roughness   = mix(w.x * 0.88 + w.y * 0.90 + w.z * 0.80 + w.w * 0.62, 0.94, totalVolcanoDark);

    // Composite farmland bed cleanly AFTER main height-blend with narrow warm tilled soil border rim (ZERO leaks onto gravel paths!)
    if (farmOverlayAmt > 0.005 && cliffMask < 0.98) {
        float edgeHeight = mix(0.40, 0.60, medNoise * 0.55 + fineNoise * 0.45);
        float blendT = smoothstep(0.28, 0.68, farmOverlayAmt + (edgeHeight - 0.50) * 0.28);
        float rimBand = blendT * (1.0 - blendT) * 4.0;
        vec3 soilRimCol = vec3(0.52, 0.40, 0.27) * mix(0.88, 1.12, fineNoise) * uTerrainLayerBrightness.y;
        vec3 baseWithRim = mix(layeredColor, soilRimCol, rimBand * 0.55);
        layeredColor = mix(baseWithRim, farmOverlayColor, blendT);
        surfGrad = clamp(mix(surfGrad, farmOverlayGrad, blendT * 0.90), vec2(-0.62), vec2(0.62));
        roughness = mix(roughness, farmOverlayRough, blendT);
    }

#ifndef LANDSCAPE_FAST_REAL_TEX
    if (uTerrainShadingMode >= 2) {
        vec3 minimapColor = texture(diffuse0, fTexCoord).rgb;
        if (uTerrainShadingMode == 2) {
            layeredColor = mix(layeredColor, minimapColor * mix(0.88, 1.12, medNoise * 0.6 + fineNoise * 0.4), 0.52);
        } else {
            layeredColor = minimapColor * mix(0.92, 1.08, medNoise);
        }
    }
#endif

    vec3 finalNormal = normalize(vec3(N.x - surfGrad.x, N.y, N.z - surfGrad.y));

    if (uTerrainShadingMode != 3 && uTerrainCliffStrength > 0.01 && cliffMask > 0.005) {
        // Authentic Fortnite Triplanar Cliffs using real UE5 T_Hera_Grasslands_Cliffs_A_D/N & T_Hera_Desert_Cliffs_A_D:
        // Sign-aware Whiteout triplanar normals (1:1 UV match), seamless 45-deg corner blend, smooth biome color match
        // to nearby Fortnite rock meshes -- ZERO Voronoi hexagons, ZERO zebra stripes, ZERO speckled RockDiffuse_v01!
        vec3 nSq = N * N;
        vec3 triW = nSq * nSq;
        triW /= max(triW.x + triW.y + triW.z, 0.0001);

        float signX = (N.x >= 0.0) ? 1.0 : -1.0;
        float signZ = (N.z >= 0.0) ? 1.0 : -1.0;
        float signY = (N.y >= 0.0) ? 1.0 : -1.0;

        vec2 rCoordX = vec2(fPosition.z * signX, fPosition.y) + vec2(domainWarp.x * 2.4, domainWarp.y * 1.0);
        vec2 rCoordZ = vec2(fPosition.x * signZ, fPosition.y) + vec2(domainWarp.y * 2.4, domainWarp.x * 1.0);
        vec2 rCoordY = fPosition.xz + domainWarp * 2.0;

        // 1:1 UV match between diffuse and normal map so natural UE5 rock fissures align cleanly
        vec2 ruvBroadX = rCoordX * 0.044;
        vec2 ruvBroadZ = rCoordZ * 0.044;
        vec2 ruvBroadY = rCoordY * 0.044;
        vec2 dXbx = dFdx(ruvBroadX), dYbx = dFdy(ruvBroadX);
        vec2 dXbz = dFdx(ruvBroadZ), dYbz = dFdy(ruvBroadZ);
        vec2 dXby = dFdx(ruvBroadY), dYby = dFdy(ruvBroadY);

        if (camDist > 280.0 || farFade <= 0.01) {
            if (triW.x >= triW.y && triW.x >= triW.z) triW = vec3(1.0, 0.0, 0.0);
            else if (triW.z >= triW.y) triW = vec3(0.0, 0.0, 1.0);
            else triW = vec3(0.0, 1.0, 0.0);
        }

        float wVolc = smoothstep(0.22, 0.62, totalVolcanoSand * clamp(w.z * 1.4, 0.0, 1.0));
        float wDes  = smoothstep(0.22, 0.58, totalDesertAmt) * (1.0 - wVolc);
        float wGrs  = max(1.0 - wVolc - wDes, 0.0);

        // Always sample clean UE5 cliff diffuse (normal0=GrasslandsCliff, specular1=DesertCliff) -- NEVER speckled RockDiffuse_v01!
        vec3 grsTex = vec3(0.50, 0.52, 0.55);
        if (wGrs + wVolc > 0.005) {
            grsTex = vec3(0.0);
            if (triW.x > 0.06) grsTex += textureGrad(normal0, ruvBroadX, dXbx, dYbx).rgb * triW.x;
            if (triW.y > 0.06) grsTex += textureGrad(normal0, ruvBroadY, dXby, dYby).rgb * triW.y;
            if (triW.z > 0.06) grsTex += textureGrad(normal0, ruvBroadZ, dXbz, dYbz).rgb * triW.z;
        }
        vec3 desTex = vec3(0.68, 0.49, 0.30);
        if (wDes > 0.005) {
            desTex = vec3(0.0);
            if (triW.x > 0.06) desTex += textureGrad(specular1, ruvBroadX, dXbx, dYbx).rgb * triW.x;
            if (triW.y > 0.06) desTex += textureGrad(specular1, ruvBroadY, dXby, dYby).rgb * triW.y;
            if (triW.z > 0.06) desTex += textureGrad(specular1, ruvBroadZ, dXbz, dYbz).rgb * triW.z;
        }

        // Sign-aware Whiteout triplanar normals from real UE5 T_Hera_Grasslands_Cliffs_A_N at exact 1:1 UV scale
        vec3 rockNormPerturb = vec3(0.0);
        if (triW.x > 0.06) {
            vec2 nSampleX = textureGrad(specular2, ruvBroadX, dXbx, dYbx).rg * 2.0 - 1.0;
            rockNormPerturb += vec3(0.0, -nSampleX.y, nSampleX.x * signX) * triW.x;
        }
        if (triW.z > 0.06) {
            vec2 nSampleZ = textureGrad(specular2, ruvBroadZ, dXbz, dYbz).rg * 2.0 - 1.0;
            rockNormPerturb += vec3(nSampleZ.x * signZ, -nSampleZ.y, 0.0) * triW.z;
        }
        if (triW.y > 0.06) {
            vec2 nSampleY = textureGrad(specular2, ruvBroadY, dXby, dYby).rg * 2.0 - 1.0;
            rockNormPerturb += vec3(nSampleY.x, 0.0, nSampleY.y * signY) * triW.y;
        }
        rockNormPerturb *= 0.54;

        // Smooth X/Z subtle close normal only (keep diffuse clean & painterly like Fortnite's sculpted mesh rocks!)
        if (closeFade > 0.01 && camDist < 115.0) {
            float xzSum = max(triW.x + triW.z, 0.0001);
            float wxz = triW.x / xzSum;
            vec2 ruvCloseX = rCoordX * 0.12;
            vec2 ruvCloseZ = rCoordZ * 0.12;
            vec2 dXcx = dFdx(ruvCloseX), dYcx = dFdy(ruvCloseX);
            vec2 dXcz = dFdx(ruvCloseZ), dYcz = dFdy(ruvCloseZ);
            vec3 closePerturb = vec3(0.0);
            if (wxz > 0.06) {
                vec2 nCloseX = textureGrad(specular2, ruvCloseX, dXcx, dYcx).rg * 2.0 - 1.0;
                closePerturb += vec3(0.0, -nCloseX.y, nCloseX.x * signX) * wxz;
            }
            if ((1.0 - wxz) > 0.06) {
                vec2 nCloseZ = textureGrad(specular2, ruvCloseZ, dXcz, dYcz).rg * 2.0 - 1.0;
                closePerturb += vec3(nCloseZ.x * signZ, -nCloseZ.y, 0.0) * (1.0 - wxz);
            }
            rockNormPerturb += closePerturb * (0.18 * closeFade);
        }

        // Match Fortnite's iconic sculpted game rocks 1:1 (clean matte neutral grey with soft painterly 2-tone rock washes!)
        float grsLum = dot(grsTex, vec3(0.299, 0.587, 0.114));
        float rockWashRaw = clamp(grsLum * 0.55 + macroNoise * 0.30 + n1 * 0.15, 0.0, 1.0);
        // Clean painterly blotch contrast (soft organic rock patches matching MI_Delilah_Cliff_Default rock meshes!)
        float rockWash = mix(rockWashRaw, smoothstep(0.32, 0.68, rockWashRaw), (uEnableCelShading != 0) ? 0.62 : 0.32);
        float grsTone = mix(0.76, 1.14, rockWash);

        vec3 grsRock = mix(vec3(0.49, 0.51, 0.55) * grsTone, grsTex * mix(0.86, 1.12, macroNoise), 0.28);
        vec3 volcRock = vec3(0.23, 0.24, 0.27) * mix(0.80, 1.12, rockWash);

        float desLum = dot(desTex, vec3(0.299, 0.587, 0.114));
        float desWash = mix(desLum, smoothstep(0.30, 0.70, desLum * 0.65 + macroNoise * 0.35), (uEnableCelShading != 0) ? 0.55 : 0.25);
        vec3 desRock = mix(vec3(0.70, 0.50, 0.31) * mix(0.78, 1.14, desWash), desTex * mix(0.88, 1.12, macroNoise), 0.38);

        float creviceAmt = smoothstep(0.48, 0.92, length(rockNormPerturb) * 0.78 + max(0.38 - grsLum, 0.0) * 0.95);
        vec3 cliffColor = (grsRock * wGrs + desRock * wDes + volcRock * wVolc) * mix(1.0, 0.84, creviceAmt) * cliffCal * clamp(uTerrainCliffBrightness, 0.15, 2.5);
        if (snowMask > 0.20) {
            float snowOnCliff = snowMask * smoothstep(0.16, 0.56, N.y) * 0.74;
            vec3 crispSnowCliff = mix(uTerrainSnowColor * 0.86, min(uTerrainSnowColor * 1.04, vec3(1.0)), celBrush);
            cliffColor = mix(cliffColor, crispSnowCliff, snowOnCliff);
        }
        float cliffSat = clamp(uTerrainCliffSaturation, 0.0, 2.2);
        if (abs(cliffSat - 1.0) > 0.005) {
            float clL = dot(cliffColor, vec3(0.299, 0.587, 0.114));
            cliffColor = clamp(mix(vec3(clL), cliffColor, cliffSat), 0.0, 1.5);
        }

        finalNormal = normalize(mix(finalNormal, normalize(N + rockNormPerturb * 0.95), cliffMask * 0.85));
        layeredColor = mix(layeredColor, cliffColor, cliffMask);
        // Clean matte stylized Fortnite rock (matches mesh rocks right next to it!)
        roughness = mix(roughness, mix(0.86, 0.96, creviceAmt), cliffMask);
    }

    float luma = dot(layeredColor, vec3(0.299, 0.587, 0.114));
    layeredColor = mix(vec3(luma), layeredColor, clamp(uTerrainSaturation, 0.0, 2.0));
    layeredColor = clamp(layeredColor * max(uTerrainBrightness, 0.1), 0.0, 1.05);

    N = texturesOn ? finalNormal : N;

    vec3 diffuseSample = texturesOn ? layeredColor : vec3(0.62, 0.64, 0.68);
#ifndef LANDSCAPE_FAST_REAL_TEX
    if (uEnableCelShading != 0 && uViewMode == 0 && texturesOn) {
        // Luminance-preserving constant-jump posterization on grass/ground (suppressed on cliffs to prevent chalky white blotches!)
        float cLum = max(dot(diffuseSample, vec3(0.299, 0.587, 0.114)), 0.0001);
        float cScaled = cLum * 4.5;
        float qLum = (floor(cScaled) + smoothstep(0.40, 0.60, fract(cScaled))) / 4.5;
        float posterStrength = 0.62 * (1.0 - cliffMask * 0.88);
        vec3 qCol = (diffuseSample / cLum) * mix(cLum, qLum, posterStrength);
        // Subtle 2-tone Voronoi painterly accent on grassy meadows so stylized patches pop crisply in Cel-Shaded mode!
        float voronoiBand = smoothstep(0.36, 0.64, celBrush);
        qCol *= mix(1.0, mix(0.86, 1.14, voronoiBand), w.x * (1.0 - cliffMask) * 0.75);
        float qL = dot(qCol, vec3(0.299, 0.587, 0.114));
        diffuseSample = clamp(mix(vec3(qL), qCol, mix(1.10, 1.02, cliffMask)), 0.0, 0.95);
    }
    if (uViewMode == 10) {
        // Universal UE5 RVT Bake mode: RGB = exact surface albedo, A = true grass weight (0 on snow/asphalt/farmland/volcanic/sand/gravel/mud/desert/cliff!)
        float trueGrassMask = clamp(w.x * (1.0 - cliffMask) * (1.0 - totalVolcanoDark) * (1.0 - totalDesertAmt * 0.92) * (1.0 - snowMask * 0.96) * (1.0 - asphaltMask * 0.96) * (1.0 - farmlandMask * 0.85), 0.0, 1.0);
        FragColor = vec4(clamp(diffuseSample, 0.0, 1.0), trueGrassMask);
        return;
    }
    if (uViewMode == 1) {
        FragColor = vec4(clamp(diffuseSample, 0.0, 1.0), 1.0);
        return;
    }
    if (uViewMode == 3) {
        FragColor = vec4(mix(clamp(diffuseSample, 0.0, 1.0), vec3(0.45, 0.78, 1.0), 0.45), 1.0);
        return;
    }
    if (uViewMode == 4) {
        FragColor = vec4(normalize(N) * 0.5 + 0.5, 1.0);
        return;
    }
    if (uViewMode == 6) {
        FragColor = vec4(vec3(0.2, 0.0, roughness), 1.0);
        return;
    }
#endif

    vec3 dSrgb = clamp(diffuseSample, 0.0, 1.5);
    vec3 albedo = dSrgb * dSrgb * (0.20 * dSrgb + 0.80);

    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 L_sun = getAtmosphereSunDir();
    vec3 L_fill = normalize(vec3(-0.65, 0.42, -0.55));

    vec3 sunColor = getAtmosphereKeyColorLinear() * 1.05;
    vec3 fillColor = getAtmosphereFillColorLinear() * 0.85;

    // Rain wetness on asphalt roads & rocky slopes
    float rainWet = texturesOn ? getAtmosphereWetness() : 0.0;
    if (rainWet > 0.01) {
        float upWet = smoothstep(0.15, 0.80, N.y) * rainWet;
        albedo *= mix(1.0, 0.76, upWet);
        roughness = mix(roughness, min(roughness, 0.22), upWet * 0.82);
    }

    float NdotL = max(dot(N, L_sun), 0.0);
    float NdotF = max(dot(N, L_fill), 0.0);
    float shadowVisibility = (uEnableShadows != 0 && NdotL > 0.001 && camDist < uShadowFarDist)
        ? calcShadow(fPosition, N, L_sun, camDist)
        : 1.0;

    float spec = 0.0;
    if (uEnableCelShading == 0 && NdotL > 0.001) {
        vec3 H = normalize(V + L_sun);
        float NdotV = max(dot(N, V), 0.001);
        float NdotH = max(dot(N, H), 0.0);
        // True Cook-Torrance GGX PBR specular (matches shader_mdi_opaque.frag!)
        float a = roughness * roughness;
        float a2 = a * a;
        float denomGgx = NdotH * NdotH * (a2 - 1.0) + 1.0;
        float NDF = a2 / max(PI * denomGgx * denomGgx, 0.0001);
        float rK = (roughness + 1.0);
        float kG = (rK * rK) / 8.0;
        float Gv = NdotV / (NdotV * (1.0 - kG) + kG);
        float Gl = NdotL / (NdotL * (1.0 - kG) + kG);
        float f1 = clamp(1.0 - max(dot(H, V), 0.0), 0.0, 1.0);
        float f2 = f1 * f1;
        float F = 0.04 + 0.96 * (f2 * f2 * f1);
        spec = clamp((NDF * Gv * Gl * F) / max(4.0 * NdotV * NdotL, 0.001), 0.0, 0.65);
    }

    float hemiMix = N.y * 0.5 + 0.5;
    // Darker shaded cave floors & steep shaded rock overhangs (open sunlit ground unaffected!)
    float caveDark = (uEnableShadows != 0)
        ? (1.0 - shadowVisibility) * (0.38 + 0.42 * smoothstep(0.55, 0.05, NdotL))
        : 0.0;
    float caveOcc = mix(1.0, 0.38, clamp(caveDark, 0.0, 1.0));
    vec3 skyAmbient = getAtmosphereSkyAmbientLinear() * caveOcc * 1.08;
    vec3 groundAmbient = getAtmosphereGroundAmbientLinear() * mix(1.0, 0.50, clamp(caveDark, 0.0, 1.0));
    vec3 ambient = mix(groundAmbient, skyAmbient, hemiMix) * albedo;

    vec3 color;
#ifdef LANDSCAPE_FAST_REAL_TEX
    color = ambient
          + (albedo / PI + vec3(spec)) * sunColor * NdotL * mix(0.22, 1.0, shadowVisibility)
          + (albedo / PI) * fillColor * NdotF * caveOcc;
#else
    if (uEnableCelShading != 0) {
        float celLit = NdotL * mix(0.22, 1.0, shadowVisibility);
        float band1 = smoothstep(0.10, 0.17, celLit);
        float band2 = smoothstep(0.46, 0.54, celLit);
        float toon = mix(0.26, mix(0.68, 1.04, band2), band1);
        vec3 shadowTint = mix(vec3(0.76, 0.84, 1.04), vec3(1.03, 0.99, 0.92), band1);
        color = ambient * 0.78 + (albedo / PI) * sunColor * toon * shadowTint * 0.92;
    } else {
        color = ambient
              + (albedo / PI + vec3(spec)) * sunColor * NdotL * mix(0.22, 1.0, shadowVisibility)
              + (albedo / PI) * fillColor * NdotF * caveOcc;
    }
#endif

    color *= max(uLightIntensity, 0.05);
    if (texturesOn && slurpMask > 0.35 && cliffMask < 0.70) {
        float slurpEm = smoothstep(0.64, 0.90, slurpMask * 0.65 + camoMacro.x * 0.42) * (1.0 - cliffMask);
        color += vec3(0.01, 0.08, 0.10) * slurpEm;
    }
    color = atmFinalizeLitColor(color);

    color = applyUe5AtmosphereFog(color, fPosition, fCameraPosition, camDist, texturesOn);

    FragColor = vec4(color, 1.0);
}
