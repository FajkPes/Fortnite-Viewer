#version 460 core
out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec2 fTexCoord;
in vec4 fColor; // R=Grass/Biome, G=Gravel/Roads, B=Sand/Desert, A=Mud/DarkEarth
in vec3 fBiomeWeights; // X=BiomeA (Cherry/Purple), Y=BiomeC (Teal), Z=BiomeB/D

uniform sampler2D diffuse0;  // Minimap texture
uniform sampler2D diffuse1;  // Real Game Grass texture (T_Hermes_MossyGround_01_D)
uniform sampler2D diffuse2;  // Real Game Gravel/Road texture (T_Hera_Scree_A_D)
uniform sampler2D diffuse3;  // Real Game Sand texture (T_Hera_Sand_A_D)
uniform sampler2D normal0;   // Real Game Grassland Cliff texture (T_Hera_Grasslands_Cliffs_A_D)
uniform sampler2D normal1;   // Real Game Cherry Blossom ground (T_Delilah_Forest_CherryBlossoms_D)
uniform sampler2D normal2;   // Real Game Volcanic BlackSands rock (RockDiffuse_v01)
uniform sampler2D normal3;   // Real UE5 Stylized Cel-Shaded Noise (T_Apollo_TCNoise)
uniform sampler2D specular0; // Real UE5 BiomeMask texture (R=Cherry, G=Volcano/BlackSands, B=Grassland, A=Desert/Orange)
uniform sampler2D specular1; // Real Game Desert Cliff texture (T_Hera_Desert_Cliffs_A_D)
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
uniform float uTerrainBlendSharpness; // 0.0 (smooth fade) .. 1.0 (sharp cel-shaded transition)
uniform float uTerrainBrightness;     // 0.4 .. 2.0
uniform float uTerrainSaturation;     // 0.0 (grayscale) .. 1.8 (vibrant)
uniform float uTerrainSandSaturation; // 0.2 .. 2.2 (controls beach/desert orange saturation)
uniform int uEnableCelShading;        // 1 = optional stylized cel-shaded color-constant jump + toon lighting
uniform vec4 uTerrainLayerWeights;    // (Grass, Gravel, Sand, Mud) multipliers
uniform vec4 uTerrainLayerBrightness; // (Grass, Gravel, Sand, Mud) per-layer brightness
uniform float uTerrainCliffStrength;  // 0.0 .. 2.0
uniform vec3 uTerrainBiomeWeights;    // X=CherryWeight, Y=CherryBrightness, Z=TealWeight

uniform int uEnableShadows;
uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArray uShadowMap;

const float PI = 3.14159265359;

vec3 acesFilm(vec3 x)
{
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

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

// Non-repeating domain-warped UE5 texture sampler + clean finite-difference height gradient (zero grid tiling & zero 2x2 dFdx blockiness!)
vec4 sampleDetailTexWithGrad(sampler2D tex, vec2 worldXZ, vec2 domainWarp, float scaleMain, float scaleClose, float closeFade, float microFade, float patchBlend, out vec2 outGrad)
{
    const mat2 rotA = mat2( 0.9455, -0.3256, 0.3256,  0.9455); // 19 deg
    const mat2 rotB = mat2( 0.6018, -0.7986, 0.7986,  0.6018); // 53 deg
    const mat2 rotC = mat2(-0.3907, -0.9205, 0.9205, -0.3907); // 113 deg
    const mat2 rotD = mat2( 0.2588, -0.9659, 0.9659,  0.2588); // 75 deg

    // Gentle aperiodic domain warp completely breaks any planar grid repetition at mid & far distance
    vec2 uvBroad = (rotA * (worldXZ + domainWarp * 4.2)) * (scaleMain * 0.44);
    vec2 uvMain  = (rotB * (worldXZ - domainWarp * 1.6)) * scaleMain + vec2(0.37, 0.71);
    vec3 colBroad = texture(tex, uvBroad).rgb;
    vec3 colMain  = texture(tex, uvMain).rgb;
    vec3 col = mix(colBroad, colMain, mix(0.42, 0.78, patchBlend));

    float hC = dot(colMain, vec3(0.299, 0.587, 0.114));
    outGrad = vec2(0.0);

    if (closeFade > 0.001)
    {
        vec2 uvClose = (rotC * (worldXZ + domainWarp * 0.35)) * scaleClose + vec2(0.61, 0.23);
        vec3 colClose = texture(tex, uvClose).rgb;
        col = mix(col, colClose, 0.58 * closeFade);

        // Clean world-space 2-tap height gradient from the high-res close texture (razor-sharp normal lighting!)
        float eps = 0.0038;
        float h0 = dot(colClose, vec3(0.299, 0.587, 0.114));
        float hx = dot(texture(tex, uvClose + vec2(eps, 0.0)).rgb, vec3(0.299, 0.587, 0.114));
        float hy = dot(texture(tex, uvClose + vec2(0.0, eps)).rgb, vec3(0.299, 0.587, 0.114));
        vec2 gUv = clamp(vec2(hx - h0, hy - h0) / eps, vec2(-10.0), vec2(10.0));
        outGrad = (transpose(rotC) * gUv) * (0.068 * closeFade);
        hC = mix(hC, h0, 0.65 * closeFade);

        // Ultra-crisp close-up micro detail octave (smoothly faded by microFade -> zero seam rings!)
        if (microFade > 0.001)
        {
            vec2 uvMicro = (rotD * worldXZ) * (scaleClose * 2.35) + vec2(0.19, 0.83);
            vec3 colMicro = texture(tex, uvMicro).rgb;
            float hm0 = dot(colMicro, vec3(0.299, 0.587, 0.114));
            float hmx = dot(texture(tex, uvMicro + vec2(0.0045, 0.0)).rgb, vec3(0.299, 0.587, 0.114));
            float hmy = dot(texture(tex, uvMicro + vec2(0.0, 0.0045)).rgb, vec3(0.299, 0.587, 0.114));
            vec2 gMicro = clamp(vec2(hmx - hm0, hmy - hm0) / 0.0045, vec2(-9.0), vec2(9.0));
            col = mix(col, col * clamp(0.68 + hm0 * 0.68, 0.68, 1.32), 0.52 * microFade);
            outGrad += (transpose(rotD) * gMicro) * (0.042 * microFade);
            hC = mix(hC, hm0, 0.35 * microFade);
        }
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

const vec2 POISSON_DISK[8] = vec2[8](
    vec2(-0.613392,  0.617481),
    vec2( 0.170019, -0.040254),
    vec2(-0.299417,  0.791925),
    vec2( 0.645680,  0.493210),
    vec2(-0.651784,  0.717887),
    vec2( 0.421003,  0.027070),
    vec2(-0.817194, -0.271096),
    vec2( 0.779540, -0.584426)
);

float sampleCascadeNear(vec3 proj, float bias)
{
    vec2 texelSize = 1.0 / vec2(textureSize(uShadowMap, 0).xy);
    float ang = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))) * 6.2831853;
    float s = sin(ang), c = cos(ang);
    mat2 rot = mat2(c, -s, s, c);
    float spread = 1.85;
    float sum = 0.0;
    for (int i = 0; i < 8; i++)
    {
        vec2 off = (rot * POISSON_DISK[i]) * texelSize * spread;
        sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + off, 0.0)).r) ? 0.0 : 0.125;
    }
    return sum;
}

float sampleCascadeFar(vec3 proj, float bias)
{
    vec2 texelSize = 1.0 / vec2(textureSize(uShadowMap, 0).xy);
    float sum = 0.0;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2(-0.75, -0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2( 0.75, -0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2(-0.75,  0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2( 0.75,  0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    return sum;
}

float calcShadow(vec3 worldPos, vec3 N, vec3 L)
{
    if (uEnableShadows == 0) return 1.0;

    float NdotL = max(dot(N, L), 0.0);
    vec3 nearBiased = worldPos + N * mix(0.08, 0.02, NdotL);
    vec4 nearClip = vec4(nearBiased, 1.0) * uLightSpaceMatrix;
    vec3 nearProj = (nearClip.xyz / nearClip.w) * 0.5 + 0.5;

    float nearMask = smoothstep(0.0, 0.12, nearProj.x) * smoothstep(0.0, 0.12, 1.0 - nearProj.x)
                   * smoothstep(0.0, 0.12, nearProj.y) * smoothstep(0.0, 0.12, 1.0 - nearProj.y)
                   * step(0.0, nearProj.z) * step(nearProj.z, 1.0);

    float nearVis = 1.0;
    if (nearMask > 0.001)
    {
        float nearBias = max(0.0011 * (1.0 - NdotL), 0.00035);
        nearVis = sampleCascadeNear(nearProj, nearBias);
        if (nearMask >= 0.999)
            return nearVis;
    }

    vec3 farBiased = worldPos + N * mix(0.32, 0.08, NdotL);
    vec4 farClip = vec4(farBiased, 1.0) * uLightSpaceMatrixFar;
    vec3 farProj = (farClip.xyz / farClip.w) * 0.5 + 0.5;
    float farVis = 1.0;
    if (farProj.z <= 1.0 && farProj.x >= 0.0 && farProj.x <= 1.0 && farProj.y >= 0.0 && farProj.y <= 1.0)
    {
        float edgeFade = smoothstep(0.0, 0.08, farProj.x) * smoothstep(0.0, 0.08, 1.0 - farProj.x)
                       * smoothstep(0.0, 0.08, farProj.y) * smoothstep(0.0, 0.08, 1.0 - farProj.y);
        float farBias = max(0.0022 * (1.0 - NdotL), 0.0007);
        farVis = mix(1.0, sampleCascadeFar(farProj, farBias), edgeFade);
    }

    return mix(farVis, nearVis, nearMask);
}

void main()
{
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }

    vec3 N = normalize(fNormal);
    if (!gl_FrontFacing) N = -N;

    if (uViewMode == 8) {
        float shade = 0.55 + 0.45 * max(dot(N, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.28, 0.34, 0.40) * shade, 1.0);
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

    float slope = 1.0 - clamp(N.y, 0.0, 1.0);
    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    float camDist = length(fCameraPosition - fPosition);
    float closeFade = 1.0 - smoothstep(22.0, 130.0, camDist);
    float farFade   = 1.0 - smoothstep(280.0, 820.0, camDist);

    // 100% APERIODIC C2 Simplex fBM (zero square pixels, zero repeating grid, seamless distance fade with ZERO seam rings!)
    const mat2 rotOct = mat2(0.80, -0.60, 0.60, 0.80);
    const mat2 rotMicro = mat2(0.36, -0.93, 0.93, 0.36);
    float microFade = 1.0 - smoothstep(14.0, 62.0, camDist);

    // Smooth non-repeating domain warp breaks up any directional linearity across the entire 2.5km island
    vec2 domainWarp = vec2(noise2D(fPosition.xz * 0.011 + vec2(5.3, 19.7)),
                           noise2D(fPosition.xz * 0.011 + vec2(61.1, 2.9))) - 0.5;
    vec2 warpedXZ = fPosition.xz + domainWarp * 14.0;

    float n0 = noise2D(warpedXZ * 0.022);
    vec3 g1  = noise2DGrad(rotOct * (warpedXZ * 0.11) + vec2(17.1, 31.7));
    vec3 g2r = (closeFade > 0.001) ? noise2DGrad(rotOct * (fPosition.xz * 0.52 + domainWarp * 2.5) + vec2(37.2, 19.8)) : vec3(0.5, 0.0, 0.0);
    vec3 g3r = (microFade > 0.001) ? noise2DGrad(rotMicro * (fPosition.xz * 1.65 + domainWarp * 1.2) + vec2(73.4, 11.9)) : vec3(0.5, 0.0, 0.0);

    // ALWAYS blend each detail octave smoothly by its distance fade -> 100% ZERO pop-in seam lines!
    float n1 = g1.x;
    float n2 = mix(0.5, g2r.x, closeFade);
    float n3 = mix(0.5, g3r.x, microFade);
    vec2 grad2 = g2r.yz * closeFade;
    vec2 grad3 = g3r.yz * microFade;

    // Smooth organic Fortnite painterly "camo / polygonal" macro patches (domain-warped Voronoi -> authentic stylized look, ZERO square pixels!)
    vec2 camoCoordMacro = (rotOct * (fPosition.xz + domainWarp * 12.0)) * 0.055;
    vec4 camoMacro = voronoiPainterly(camoCoordMacro, 0.14);
    vec4 camoMed   = (closeFade > 0.001)
        ? voronoiPainterly(rotMicro * (fPosition.xz + domainWarp * 4.5) * 0.24, 0.12)
        : vec4(0.5, 1.0, 0.0, 0.0);
    float camoMedTone = mix(0.5, camoMed.x, closeFade);

    float macroNoise = n0 * 0.50 + camoMacro.x * 0.32 + n1 * 0.18;
    float medNoise   = camoMedTone * 0.48 + n1 * 0.34 + n2 * 0.18;
    float fineNoise  = n2 * 0.58 + n3 * 0.42;
    // Authentic Fortnite painterly grass brush sweep: combines broad organic sunlit sweep + stylized soft-polygonal camo patches!
    float celBrush   = clamp(n0 * 0.44 + camoMacro.x * 0.34 + camoMedTone * 0.22, 0.0, 1.0);

    // Normalize 4-layer weightmaps with organic Voronoi+Simplex edge breakup (eliminates coarse triangle sawtooth zigzags!)
    vec4 rawW = max(fColor, vec4(0.0)) * max(uTerrainLayerWeights, vec4(0.0));
    rawW.y *= 1.12;
    rawW.w *= 1.10;
    float edgeNoiseA = (camoMacro.x * 0.42 + n1 * 0.38 + n2 * 0.20) - 0.5;
    float edgeNoiseB = (n0 * 0.36 + camoMedTone * 0.34 + n2 * 0.30) - 0.5;
    vec4 transitionBand = smoothstep(0.01, 0.30, rawW) * smoothstep(0.01, 0.30, 1.0 - rawW);
    rawW = max(rawW + vec4(edgeNoiseA, -edgeNoiseA, edgeNoiseB, -edgeNoiseB) * 0.34 * transitionBand, vec4(0.0));
    float rawSum = rawW.x + rawW.y + rawW.z + rawW.w;
    vec4 baseW = (rawSum > 0.0001) ? (rawW / rawSum) : vec4(1.0, 0.0, 0.0, 0.0);

    float sharp = clamp(uTerrainBlendSharpness, 0.0, 1.0);

    // Biome evaluation (Per-vertex BiomeA=Cherry, BiomeC=Teal + T_Delilah_BiomeMask R/G/A)
    float cherryWeight = clamp(uTerrainBiomeWeights.x, 0.0, 2.0);
    float cherryBright = clamp(uTerrainBiomeWeights.y, 0.2, 2.0);
    float tealWeight   = clamp(uTerrainBiomeWeights.z, 0.0, 2.0);

    float biomeAMask = smoothstep(0.08, 0.62, fBiomeWeights.x + edgeNoiseA * 0.14) * clamp(cherryWeight, 0.0, 1.0);
    float biomeCMask = smoothstep(0.08, 0.62, fBiomeWeights.y + edgeNoiseB * 0.14) * clamp(tealWeight, 0.0, 1.0);
    float totalCherryAmt = 0.0;
    float totalVolcanoDark = 0.0;
    float totalDesertAmt = 0.0;
    float volcanoGrassMask = 0.0;

    if (useLayers != 0) {
        vec4 bMask = texture(specular0, fTexCoord * 0.5);
        totalDesertAmt   = smoothstep(0.14, 0.72, bMask.a + edgeNoiseA * 0.14);
        volcanoGrassMask = smoothstep(0.10, 0.65, bMask.g + edgeNoiseB * 0.14);
        float cherryBM   = smoothstep(0.18, 0.76, bMask.r + edgeNoiseA * 0.14) * clamp(cherryWeight, 0.0, 1.0);
        totalCherryAmt   = max(clamp(biomeAMask * 0.94 * max(cherryWeight, 1.0), 0.0, 1.0), clamp(cherryBM * 0.90, 0.0, 1.0));

        // Cover the entire eastern volcanic mountain massif with dark basalt (zero sand bleed while coastal beaches Y<10m stay golden!)
        float eastMountainZone = smoothstep(170.0, 250.0, fPosition.x) * smoothstep(80.0, 150.0, fPosition.z) * smoothstep(10.0, 20.0, fPosition.y);
        float volcanoRegion = clamp(max(bMask.g * 1.45, eastMountainZone * (1.0 - totalDesertAmt)), 0.0, 1.0);
        float blackSandMask = smoothstep(0.04, 0.32, volcanoRegion + edgeNoiseA * 0.11) * smoothstep(5.5, 13.5, fPosition.y + edgeNoiseB * 2.5);
        float peakMask      = smoothstep(0.20, 0.60, volcanoRegion + edgeNoiseA * 0.15) * smoothstep(12.0, 26.0, fPosition.y + edgeNoiseB * 5.0);
        totalVolcanoDark = clamp(max(peakMask, blackSandMask * 0.96), 0.0, 1.0);
    } else {
        totalCherryAmt = clamp(biomeAMask * 0.94 * max(cherryWeight, 1.0), 0.0, 1.0);
    }

    // Iconic original Fortnite base palettes (clean lush sunlit meadow, natural trails, warm beach sand, rich soil)
    vec3 colGrass  = vec3(0.33, 0.58, 0.20) * mix(vec3(0.90, 0.96, 0.86), vec3(1.10, 1.06, 0.92), celBrush) * uTerrainLayerBrightness.x;
    vec3 colGravel = vec3(0.62, 0.55, 0.44) * mix(0.89, 1.11, medNoise * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.y;
    vec3 colSand   = vec3(0.90, 0.81, 0.56) * mix(0.93, 1.07, macroNoise * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.z;
    vec3 colMud    = vec3(0.38, 0.30, 0.22) * mix(0.88, 1.12, medNoise * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.w;

    if (biomeCMask > 0.001) {
        vec3 tealGrass = mix(vec3(0.16, 0.48, 0.43), vec3(0.27, 0.65, 0.57), celBrush) * uTerrainLayerBrightness.x;
        colGrass = mix(colGrass, tealGrass, clamp(biomeCMask * 0.82 * max(tealWeight, 1.0), 0.0, 1.0));
    }
    if (volcanoGrassMask > 0.001) {
        vec3 forestGrass = mix(vec3(0.18, 0.42, 0.13), vec3(0.29, 0.55, 0.18), celBrush) * uTerrainLayerBrightness.x;
        colGrass = mix(colGrass, forestGrass, volcanoGrassMask * 0.52);
    }
    if (totalDesertAmt > 0.001) {
        // Calibrated sunlit golden-ochre sandstone matching Delilah_Minimap (rich golden desert, NOT pale beach cream!)
        vec3 dSand   = mix(vec3(0.76, 0.57, 0.28), vec3(0.87, 0.68, 0.37), celBrush * 0.55 + fineNoise * 0.45) * uTerrainLayerBrightness.z;
        vec3 dGrass  = mix(vec3(0.67, 0.50, 0.26), vec3(0.79, 0.61, 0.34), celBrush * 0.60 + medNoise * 0.40) * uTerrainLayerBrightness.x;
        vec3 dGravel = mix(vec3(0.60, 0.46, 0.29), vec3(0.72, 0.57, 0.37), celBrush * 0.55 + fineNoise * 0.45) * uTerrainLayerBrightness.y;
        colSand   = mix(colSand, dSand, totalDesertAmt * 0.92);
        colGrass  = mix(colGrass, dGrass, totalDesertAmt * 0.86);
        colGravel = mix(colGravel, dGravel, totalDesertAmt * 0.72);
    }
    if (abs(uTerrainSandSaturation - 1.0) > 0.005) {
        float sandSat = clamp(uTerrainSandSaturation, 0.1, 2.5);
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
    if (totalVolcanoDark > 0.001) {
        // Authentic MI_Delilah_Base BlackSand basalt matching dark volcanic RVT rock tops (0.22..0.28)
        vec3 peakDark = mix(vec3(0.20, 0.20, 0.22), vec3(0.28, 0.28, 0.30), celBrush * 0.50 + fineNoise * 0.50) * uTerrainLayerBrightness.y;
        colSand   = mix(colSand, peakDark, totalVolcanoDark * 0.98);
        colGravel = mix(colGravel, peakDark * 1.04, totalVolcanoDark * 0.96);
        colMud    = mix(colMud, peakDark * 0.84, totalVolcanoDark * 0.85);
    }
    if (totalCherryAmt > 0.001) {
        vec3 cherryCol = mix(vec3(0.66, 0.36, 0.74), vec3(0.90, 0.52, 0.80), celBrush) * cherryBright;
        colGrass  = mix(colGrass, cherryCol, totalCherryAmt);
        colGravel = mix(colGravel, cherryCol * 0.85, totalCherryAmt * 0.40);
    }

    // Per-layer detailed albedo, height (for UE5 Height-Lerp!), and world-space normal gradient
    vec3 layGrass  = colGrass;
    vec3 layGravel = colGravel;
    vec3 laySand   = colSand;
    vec3 layMud    = colMud;
    vec4 layHeights = vec4(0.45 + 0.22 * n2, 0.42 + 0.28 * fineNoise, 0.48 + 0.18 * n1, 0.34 + 0.24 * n2);
    vec2 gGrass = vec2(0.0), gGravel = vec2(0.0), gSand = vec2(0.0), gMud = vec2(0.0);

    if (uTerrainShadingMode == 1 && farFade > 0.005) {
        // === REAL GAME TEXTURES OVERHAUL (Zero-Tiling Macro + Ultra-Crisp Close-Up Micro Relief) ===
        // Keeps the iconic clean Fortnite meadow look from afar, while revealing real UE5 grass blades, scree pebbles,
        // volcanic basalt chips, cherry blossom petals & wind-rippled sand with true 3D micro-normal lighting up close!
        float patchBlend = smoothstep(0.22, 0.78, macroNoise);
        float texStrength = farFade;
        // Soft relief at mid/far distance (smooth clean Fortnite look), ramping smoothly into crisp detail up close!
        float reliefGain = mix(0.55, 1.00, closeFade);

        if (baseW.x > 0.01) {
            if (totalCherryAmt > 0.10) {
                vec4 cSample = sampleDetailTexWithGrad(normal1, fPosition.xz, domainWarp, 0.105, 0.36, closeFade, microFade, patchBlend, gGrass);
                // T_Delilah_Forest_CherryBlossoms_D stores petal luminance/relief over soil -> preserve exact pink colGrass hue!
                float cRelief = clamp(1.0 + (cSample.a - 0.45) * (0.76 * reliefGain), 0.68, 1.36);
                vec3 richCherry = colGrass * cRelief;
                float cherryBlend = smoothstep(0.10, 0.42, totalCherryAmt);
                layGrass = mix(colGrass, richCherry, texStrength * cherryBlend);
                layHeights.x = mix(layHeights.x, cSample.a, texStrength * cherryBlend);
            } else {
                vec4 gSample = sampleDetailTexWithGrad(diffuse1, fPosition.xz, domainWarp, 0.082, 0.34, closeFade, microFade, patchBlend, gGrass);
                float gLum = max(gSample.a, 0.12);
                vec3 relDetail = clamp(gSample.rgb / max(gLum, 0.22), vec3(0.68), vec3(1.32));
                float microRelief = clamp(1.0 + (gLum - 0.48) * (0.76 * reliefGain), 0.64, 1.36);
                vec3 grassReal = colGrass * mix(vec3(microRelief), relDetail * microRelief, mix(0.26, 0.54, closeFade) * (1.0 - totalDesertAmt * 0.78));
                layGrass = mix(colGrass, grassReal, texStrength);
                layHeights.x = mix(layHeights.x, gSample.a * 0.90 + 0.08, texStrength);
            }
        }

        if (baseW.y + baseW.w > 0.01) {
            if (totalVolcanoDark > 0.20) {
                // Slightly finer volcanic basalt grain matching the dark mountain crater rocks cleanly
                vec4 vSample = sampleDetailTexWithGrad(normal2, fPosition.xz, domainWarp, 0.135, 0.48, closeFade, microFade, patchBlend, gGravel);
                float vRelief = clamp(1.0 + (vSample.a - 0.46) * (0.68 * reliefGain), 0.68, 1.32);
                float vMix = texStrength * smoothstep(0.20, 0.45, totalVolcanoDark);
                layGravel = mix(colGravel, colGravel * vRelief, vMix);
                layMud    = mix(colMud, colMud * vRelief, vMix);
                gMud = gGravel * (0.72 * smoothstep(0.20, 0.45, totalVolcanoDark));
                layHeights.y = mix(layHeights.y, vSample.a * 1.12, vMix);
                layHeights.w = mix(layHeights.w, vSample.a * 0.80, vMix);
            } else {
                vec4 rSample = sampleDetailTexWithGrad(diffuse2, fPosition.xz, domainWarp, 0.105, 0.38, closeFade, microFade, patchBlend, gGravel);
                float rRelief = clamp(1.0 + (rSample.a - 0.46) * (0.76 * reliefGain), 0.66, 1.34);
                vec3 gravelReal = mix(colGravel * rRelief, rSample.rgb * uTerrainLayerBrightness.y, mix(0.36, 0.56, closeFade));
                layGravel = mix(colGravel, gravelReal, texStrength);
                layMud    = mix(colMud, colMud * rRelief, texStrength);
                gMud = gGravel * 0.75;
                layHeights.y = mix(layHeights.y, rSample.a * 1.12, texStrength);
                layHeights.w = mix(layHeights.w, rSample.a * 0.75, texStrength);
            }
        }

        if (baseW.z > 0.01) {
            if (totalVolcanoDark > 0.20) {
                vec4 vSample = sampleDetailTexWithGrad(normal2, fPosition.xz, domainWarp, 0.145, 0.50, closeFade, microFade, patchBlend, gSand);
                float vRelief = clamp(1.0 + (vSample.a - 0.46) * (0.68 * reliefGain), 0.68, 1.32);
                float vMix = texStrength * smoothstep(0.20, 0.45, totalVolcanoDark);
                laySand = mix(colSand, colSand * vRelief, vMix);
                layHeights.z = mix(layHeights.z, vSample.a * 1.05, vMix);
            } else {
                vec4 sSample = sampleDetailTexWithGrad(diffuse3, fPosition.xz, domainWarp, 0.098, 0.34, closeFade, microFade, patchBlend, gSand);
                float sRelief = clamp(1.0 + (sSample.a - 0.50) * (0.68 * reliefGain), 0.72, 1.30);
                vec3 sandReal = mix(colSand * sRelief, sSample.rgb * uTerrainLayerBrightness.z, mix(0.24, 0.38, closeFade) * (1.0 - totalDesertAmt * 0.65));
                laySand = mix(colSand, sandReal, texStrength);
                layHeights.z = mix(layHeights.z, sSample.a * 0.95 + 0.05, texStrength);
            }
        }
    } else {
        // === PROCEDURAL FORTNITE STYLIZED OVERHAUL (Polygonal Camo / Hand-Painted Voronoi Patches, ZERO pixels, ZERO seam rings!) ===
        if (closeFade > 0.001) {
            // 1. Stylized Fortnite Grass: organic warped polygonal brushstroke patches (camo-like harmonized green facets!)
            vec4 grassCamo = voronoiPainterly(rotOct * (fPosition.xz + domainWarp * 2.2) * 0.58 + vec2(3.7, 9.1), 0.14);
            float grassTuftBevel = mix(1.0, grassCamo.y, 0.35 * microFade);
            vec3 grassFacetTint = mix(vec3(0.93, 0.97, 0.91), vec3(1.07, 1.04, 0.92), grassCamo.x) * mix(0.96, 1.03, grassTuftBevel);
            layGrass *= mix(vec3(1.0), grassFacetTint, closeFade);
            gGrass = (transpose(rotOct) * grassCamo.zw) * (0.045 * closeFade) + (transpose(rotOct) * grad2) * 0.018;
            layHeights.x = mix(layHeights.x, 0.30 + 0.52 * grassCamo.x, closeFade);

            // 2. Stylized Fortnite Dirt / Gravel Trails: organic hand-painted polygonal packed-earth camo patches (zero honeycomb grid!)
            vec4 earthCamo = voronoiPainterly(rotMicro * (fPosition.xz + domainWarp * 2.2) * 0.52 + vec2(19.3, 5.2), 0.16);
            vec4 pebbleFacets = (microFade > 0.001)
                ? voronoiPainterly(rotOct * (fPosition.xz + domainWarp * 1.4) * 1.55 + vec2(n1 * 1.8, n2 * 1.8), 0.16)
                : vec4(0.5, 1.0, 0.0, 0.0);
            float earthTone = mix(0.5, earthCamo.x, closeFade);
            float pebTone = mix(0.5, pebbleFacets.x, microFade);
            float pebBevel = mix(1.0, pebbleFacets.y, 0.22 * microFade);
            float gravelShade = mix(0.91, 1.09, earthTone * 0.72 + pebTone * 0.28) * mix(0.96, 1.03, pebBevel);
            layGravel *= mix(1.0, gravelShade, closeFade);
            layMud    *= mix(1.0, mix(0.91, 1.09, earthTone), closeFade);
            gGravel = (transpose(rotMicro) * earthCamo.zw) * (0.045 * closeFade)
                    + (transpose(rotOct) * pebbleFacets.zw) * (0.048 * microFade);
            gMud    = (transpose(rotMicro) * earthCamo.zw) * (0.038 * closeFade);
            layHeights.y = mix(layHeights.y, 0.28 + 0.52 * earthCamo.x, closeFade);

            // 3. Stylized Fortnite Sand: sweeping hand-painted wind-carved dune ribbons (smooth, zero TV-static!)
            float ripplePhase = dot(fPosition.xz + domainWarp * 3.0, vec2(0.82, 0.57)) * 2.8 + camoMacro.x * 2.2;
            float sandRipple = smoothstep(0.12, 0.88, sin(ripplePhase) * 0.5 + 0.5);
            float rippleDeriv = cos(ripplePhase) * 2.8;
            laySand *= mix(1.0, mix(0.95, 1.05, sandRipple), closeFade);
            gSand = vec2(0.82, 0.57) * (rippleDeriv * 0.022 * closeFade) + (transpose(rotOct) * grad2) * 0.015;
            layHeights.z = mix(layHeights.z, 0.35 + 0.45 * sandRipple, closeFade);
        }
    }

    // Apply UE5 Height-Lerp Blending between layers (sharpness slider controls height interlock crispness!)
    float heightContrast = mix(0.32, 0.04, sharp);
    vec4 w = heightBlendWeights(baseW, layHeights * mix(0.35, 0.68, 0.35 + 0.65 * closeFade), heightContrast);

    vec3 layeredColor = layGrass * w.x + layGravel * w.y + laySand * w.z + layMud * w.w;
    vec2 surfGrad     = clamp(gGrass * w.x + gGravel * w.y + gSand * w.z + gMud * w.w, vec2(-0.52), vec2(0.52));
    float roughness   = mix(w.x * 0.88 + w.y * 0.90 + w.z * 0.80 + w.w * 0.62, 0.94, totalVolcanoDark);

    if (uTerrainShadingMode >= 2) {
        vec3 minimapColor = texture(diffuse0, fTexCoord).rgb;
        if (uTerrainShadingMode == 2) {
            layeredColor = mix(layeredColor, minimapColor * mix(0.88, 1.12, medNoise * 0.6 + fineNoise * 0.4), 0.52);
        } else {
            layeredColor = minimapColor * mix(0.92, 1.08, medNoise);
        }
    }

    // Cliff slopes: stratified rock with real Grassland Cliff (normal0) or Desert Cliff (specular1) + crisp rock normal relief!
    float cliffStart = mix(0.28, 0.18, clamp(uTerrainCliffStrength * 0.5, 0.0, 1.0));
    float cliffWidth = mix(0.22, 0.03, sharp);
    float cliffMask = smoothstep(cliffStart, cliffStart + cliffWidth, slope * uTerrainCliffStrength + (medNoise - 0.5) * 0.07);
    vec3 finalNormal = normalize(vec3(N.x - surfGrad.x, N.y, N.z - surfGrad.y));

    if (uTerrainShadingMode != 3 && uTerrainCliffStrength > 0.01 && cliffMask > 0.005) {
        // Horizontal sedimentary rock strata + vertical fractures
        float strata = sin(fPosition.y * 1.45 + n1 * 4.2) * 0.5 + 0.5;
        vec2 rockCoordB = vec2(fPosition.z * 0.38 - fPosition.x * 0.22, fPosition.y * 0.45);
        float rockDetail = noise2D(rockCoordB * 1.1);
        float rockCracks = smoothstep(0.25, 0.75, strata * 0.45 + rockDetail * 0.55);
        vec3 cliffDark  = mix(vec3(0.22, 0.23, 0.26), vec3(0.38, 0.25, 0.16), totalDesertAmt);
        vec3 cliffMid   = mix(vec3(0.39, 0.40, 0.43), vec3(0.60, 0.42, 0.26), totalDesertAmt);
        vec3 cliffLight = mix(vec3(0.52, 0.52, 0.51), vec3(0.76, 0.57, 0.38), totalDesertAmt);
        vec3 cliffColor = mix(cliffDark, mix(cliffMid, cliffLight, rockCracks), mix(0.45, 1.0, macroNoise));
        cliffColor *= mix(0.86, 1.14, fineNoise);

        if (uTerrainShadingMode == 1) {
            vec2 rockUv = (abs(N.x) > abs(N.z)) ? fPosition.zy : fPosition.xy;
            vec2 ruvBroad = rockUv * 0.048;
            vec2 ruvClose = rockUv * 0.175;
            vec3 realRockTex = (totalDesertAmt > 0.35)
                ? texture(specular1, ruvBroad).rgb
                : texture(normal0, ruvBroad).rgb;
            if (closeFade > 0.01) {
                vec3 rClose = (totalDesertAmt > 0.35)
                    ? texture(specular1, ruvClose).rgb
                    : texture(normal0, ruvClose).rgb;
                float r0 = dot(rClose, vec3(0.299, 0.587, 0.114));
                float rx = dot(((totalDesertAmt > 0.35) ? texture(specular1, ruvClose + vec2(0.006, 0.0)).rgb : texture(normal0, ruvClose + vec2(0.006, 0.0)).rgb), vec3(0.299, 0.587, 0.114));
                float ry = dot(((totalDesertAmt > 0.35) ? texture(specular1, ruvClose + vec2(0.0, 0.006)).rgb : texture(normal0, ruvClose + vec2(0.0, 0.006)).rgb), vec3(0.299, 0.587, 0.114));
                vec3 rockPerturb = (abs(N.x) > abs(N.z))
                    ? vec3(0.0, -(ry - r0) * 6.5, -(rx - r0) * 6.5)
                    : vec3(-(rx - r0) * 6.5, -(ry - r0) * 6.5, 0.0);
                finalNormal = normalize(mix(finalNormal, normalize(N + rockPerturb * closeFade), cliffMask));
                realRockTex = mix(realRockTex, rClose, 0.48 * closeFade);
            }
            realRockTex *= uTerrainLayerBrightness.w;
            cliffColor = mix(realRockTex, cliffColor * clamp(dot(realRockTex, vec3(0.333)) * 1.65, 0.65, 1.35), 0.22);
        }

        layeredColor = mix(layeredColor, cliffColor, cliffMask);
        roughness = mix(roughness, 0.90, cliffMask);
    }

    float luma = dot(layeredColor, vec3(0.299, 0.587, 0.114));
    layeredColor = mix(vec3(luma), layeredColor, clamp(uTerrainSaturation, 0.0, 2.0));
    layeredColor = clamp(layeredColor * max(uTerrainBrightness, 0.1), 0.0, 1.5);

    N = texturesOn ? finalNormal : N;

    vec3 diffuseSample = texturesOn ? layeredColor : vec3(0.62, 0.64, 0.68);
    if (uEnableCelShading != 0 && uViewMode == 0 && texturesOn) {
        // Luminance-preserving constant-jump posterization: keeps exact main biome colors & major edges, flattens micro-clutter!
        float cLum = max(dot(diffuseSample, vec3(0.299, 0.587, 0.114)), 0.0001);
        float cScaled = cLum * 4.5;
        float qLum = (floor(cScaled) + smoothstep(0.40, 0.60, fract(cScaled))) / 4.5;
        vec3 qCol = (diffuseSample / cLum) * mix(cLum, qLum, 0.78);
        float qL = dot(qCol, vec3(0.299, 0.587, 0.114));
        diffuseSample = clamp(mix(vec3(qL), qCol, 1.10), 0.0, 1.45);
    }
    vec3 albedo = pow(clamp(diffuseSample, 0.0, 1.5), vec3(2.2));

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
    if (uViewMode == 5) {
        vec2 uv = fTexCoord * 32.0;
        float checker = mod(floor(uv.x) + floor(uv.y), 2.0);
        FragColor = vec4(mix(vec3(0.18, 0.20, 0.24), vec3(0.76, 0.79, 0.84), checker), 1.0);
        return;
    }
    if (uViewMode == 6) {
        FragColor = vec4(vec3(0.2, 0.0, roughness), 1.0);
        return;
    }

    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 L_sun = normalize(vec3(0.55, 0.78, 0.45));
    vec3 L_fill = normalize(vec3(-0.65, 0.42, -0.55));

    vec3 sunColor = vec3(1.00, 0.96, 0.88) * 2.55;
    vec3 fillColor = vec3(0.55, 0.74, 1.00) * 0.70;

    float NdotL = max(dot(N, L_sun), 0.0);
    float NdotF = max(dot(N, L_fill), 0.0);
    float shadowVisibility = (uEnableShadows != 0 && NdotL > 0.001 && camDist < 420.0)
        ? calcShadow(fPosition, N, L_sun)
        : 1.0;

    vec3 H = normalize(V + L_sun);
    float specPower = mix(64.0, 6.0, roughness);
    float spec = pow(max(dot(N, H), 0.0), specPower) * (1.0 - roughness) * 0.26;

    float hemiMix = N.y * 0.5 + 0.5;
    vec3 skyAmbient = vec3(0.32, 0.40, 0.52);
    vec3 groundAmbient = vec3(0.14, 0.12, 0.10);
    vec3 ambient = mix(groundAmbient, skyAmbient, hemiMix) * albedo;

    vec3 color;
    if (uEnableCelShading != 0) {
        float celLit = NdotL * mix(0.22, 1.0, shadowVisibility);
        float band1 = smoothstep(0.10, 0.17, celLit);
        float band2 = smoothstep(0.46, 0.54, celLit);
        float toon = mix(0.26, mix(0.68, 1.04, band2), band1);
        vec3 shadowTint = mix(vec3(0.76, 0.84, 1.04), vec3(1.03, 0.99, 0.92), band1);
        color = ambient * 0.78 + (albedo / PI) * sunColor * toon * shadowTint * 0.92;
    } else {
        color = ambient
              + (albedo / PI + vec3(spec)) * sunColor * NdotL * mix(0.26, 1.0, shadowVisibility)
              + (albedo / PI) * fillColor * NdotF;
    }

    color *= max(uLightIntensity, 0.05);
    color = acesFilm(color);
    color = pow(color, vec3(1.0 / 2.2));

    if (uFogDensity > 0.000001) {
        float fogFactor = clamp(1.0 - exp(-pow(camDist * uFogDensity, 1.5)), 0.0, 0.85);
        color = mix(color, uFogColor, fogFactor);
    }

    FragColor = vec4(color, 1.0);
}
