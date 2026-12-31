#version 460 core
out vec4 FragColor;

in vec3 fPosition;
in vec3 fRootPos;
in vec3 fNormal;
in vec2 fTexCoord;
in vec2 fBiomeUv;
in vec2 fBiomeAC;
in float fBladeHeight;
in float fSeed;
in float fIsFlower;
in float fCamDist;

uniform sampler2D uGrassDetailTex;
uniform int uHasGrassTex;
uniform int uHasGrassAlpha;
uniform sampler2D uRvtBiomeTex;
uniform int uHasRvtBiome; // 0=none, 1=legacy biome mask, 2=universal baked world-space RVT
uniform vec4 uBakedRvtBounds; // (minX, minZ, invSizeX, invSizeZ)
uniform int uUseTextures;
uniform int uViewMode;
uniform float uWpoMaxDist;
uniform int uEnableCelShading;
uniform int uEnableShadows;
uniform float uLightIntensity;
uniform float uFogDensity;
uniform vec3 uFogColor;
uniform vec3 fCameraPosition;
uniform vec3 uTerrainBiomeWeights; // X=CherryWeight, Y=CherryBrightness, Z=TealWeight
uniform vec4 uTerrainBiomeAdjust;  // X=CherrySat, Y=TealSat, Z=TealBright, W=GrassSat
uniform vec4 uTerrainBiomeFlags;   // X=HasCherry, Y=HasVolcano, Z=HasDesert, W=HasTeal
uniform float uTerrainBrightness;
uniform float uTerrainSaturation;
uniform float uTerrainGrassBrightness;

uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArrayShadow uShadowMap;
uniform int uHasFarShadow;
uniform float uShadowFarDist;

#include "common_aces.glsl"
#include "common_brdf.glsl"
#include "common_atmosphere.glsl"

float calcShadowFast(vec3 worldPos, vec3 N)
{
    if (uEnableShadows == 0 || fCamDist > min(uShadowFarDist, 140.0)) return 1.0;
    vec3 biased = worldPos + N * 0.06;
    vec4 clip = vec4(biased, 1.0) * uLightSpaceMatrix;
    vec3 proj = (clip.xyz / clip.w) * 0.5 + 0.5;
    if (proj.x > 0.02 && proj.x < 0.98 && proj.y > 0.02 && proj.y < 0.98 && proj.z >= 0.0 && proj.z <= 1.0)
    {
        return mix(0.25, 1.0, texture(uShadowMap, vec4(proj.xy, 0.0, proj.z - 0.0012)));
    }
    if (uHasFarShadow != 0)
    {
        vec4 farClip = vec4(biased + N * 0.14, 1.0) * uLightSpaceMatrixFar;
        vec3 farProj = (farClip.xyz / farClip.w) * 0.5 + 0.5;
        if (farProj.x > 0.02 && farProj.x < 0.98 && farProj.y > 0.02 && farProj.y < 0.98 && farProj.z >= 0.0 && farProj.z <= 1.0)
        {
            return mix(0.25, 1.0, texture(uShadowMap, vec4(farProj.xy, 1.0, farProj.z - 0.0020)));
        }
    }
    return 1.0;
}

void main()
{
    if (uViewMode == 3) {
        FragColor = vec4(0.32, 0.85, 0.44, 1.0);
        return;
    }
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }
    if (uViewMode == 8) {
        FragColor = vec4(0.18, 0.82, 0.32, 1.0);
        return;
    }
    if (uViewMode == 11) {
        FragColor = vec4(0.88, 0.16, 0.16, 1.0);
        return;
    }
    if (uViewMode == 12 || uViewMode == 13 || uViewMode == 14) {
        FragColor = vec4(0.14, 0.16, 0.18, 1.0);
        return;
    }
    if (uViewMode == 15) {
        FragColor = vec4(0.32, 0.88, 0.24, 1.0);
        return;
    }
    if (uViewMode == 16) {
        float wShade = 0.62 + 0.38 * clamp(fBladeHeight, 0.0, 1.0);
        vec3 wCol = (fCamDist < max(uWpoMaxDist, 10.0)) ? vec3(0.10, 0.92, 0.26) : vec3(0.94, 0.16, 0.16);
        FragColor = vec4(wCol * wShade, 1.0);
        return;
    }

    // Match landscape.frag biome colors 1:1 via BOTH per-vertex BiomeA/BiomeC weightmaps AND RVT BiomeMask!
    // Zero discard in foliage.frag -> 100% hardware Early-Z / Hi-Z occlusion!
    float hasCherry  = clamp(uTerrainBiomeFlags.x, 0.0, 1.0);
    float hasVolcano = clamp(uTerrainBiomeFlags.y, 0.0, 1.0);
    float hasDesert  = clamp(uTerrainBiomeFlags.z, 0.0, 1.0);
    float hasTeal    = clamp(uTerrainBiomeFlags.w, 0.0, 1.0);

    float cherryWeight = clamp(uTerrainBiomeWeights.x, 0.0, 2.0) * hasCherry;
    float cherryBright = clamp(uTerrainBiomeWeights.y, 0.2, 2.0);
    float tealWeight   = clamp(uTerrainBiomeWeights.z, 0.0, 2.0) * hasTeal;

    float biomeAMask = smoothstep(0.08, 0.58, fBiomeAC.x) * clamp(cherryWeight, 0.0, 1.0);
    float biomeCMask = smoothstep(0.08, 0.58, fBiomeAC.y) * clamp(tealWeight, 0.0, 1.0);
    float cherryAmt  = clamp(biomeAMask * 0.96 * max(cherryWeight, 1.0), 0.0, 1.0);
    float forestAmt  = 0.0;
    float desertAmt  = 0.0;

    // Lush sunlit Fortnite meadow grass palette matching landscape.frag seamlessly from root to tip!
    vec3 rootGreen = vec3(0.24, 0.45, 0.14);
    vec3 tipGreen  = vec3(0.44, 0.72, 0.24);
    vec3 baseCol = mix(rootGreen, tipGreen, clamp(fBladeHeight * 1.08, 0.0, 1.0));
    bool usedBakedRvt = false;

    if (uHasRvtBiome == 2 && uBakedRvtBounds.z > 0.0)
    {
        // Sample at the exact same root position, mip 0, and alpha threshold (0.24) as foliage.vert
        // -> eliminates the 0.24..0.35 dead zone that fell back to hardcoded neon green!
        vec2 rvtUv = (fRootPos.xz - uBakedRvtBounds.xy) * uBakedRvtBounds.zw;
        if (rvtUv.x > 0.002 && rvtUv.x < 0.998 && rvtUv.y > 0.002 && rvtUv.y < 0.998)
        {
            vec4 baked = textureLod(uRvtBiomeTex, rvtUv, 0.0);
            if (dot(baked.rgb, vec3(1.0)) > 0.02 && baked.a >= 0.24)
            {
                baseCol = mix(baked.rgb * 0.96, min(baked.rgb * 1.24, vec3(1.38)), clamp(fBladeHeight * 1.04, 0.0, 1.0));
                usedBakedRvt = true;
            }
        }
    }
    else if (uHasRvtBiome == 1)
    {
        vec4 bMask = texture(uRvtBiomeTex, fBiomeUv * 0.5);
        desertAmt = smoothstep(0.18, 0.72, bMask.a) * hasDesert;
        forestAmt = smoothstep(0.18, 0.68, bMask.g) * hasVolcano;
        float cherryBM = smoothstep(0.18, 0.72, bMask.r) * clamp(cherryWeight, 0.0, 1.0);
        cherryAmt = max(cherryAmt, cherryBM * 0.92) * hasCherry;
    }

    // Per-tuft subtle hue/brightness variation + per-layer Grass saturation
    baseCol *= mix(vec3(0.90, 0.96, 0.88), vec3(1.10, 1.06, 0.90), fSeed);
    float grassSat = clamp(uTerrainBiomeAdjust.w, 0.0, 2.2);
    if (!usedBakedRvt && abs(grassSat - 1.0) > 0.005)
    {
        float gL = dot(baseCol, vec3(0.299, 0.587, 0.114));
        baseCol = clamp(mix(vec3(gL), baseCol, grassSat), 0.0, 1.5);
    }

    if (!usedBakedRvt && biomeCMask > 0.01)
    {
        vec3 tealCol = mix(vec3(0.14, 0.44, 0.40), vec3(0.29, 0.68, 0.60), fBladeHeight) * clamp(uTerrainBiomeAdjust.z, 0.2, 2.0);
        float tSat = clamp(uTerrainBiomeAdjust.y, 0.0, 2.2);
        float tL = dot(tealCol, vec3(0.299, 0.587, 0.114));
        tealCol = clamp(mix(vec3(tL), tealCol, tSat), 0.0, 1.5);
        baseCol = mix(baseCol, tealCol, clamp(biomeCMask * 0.85 * max(tealWeight, 1.0), 0.0, 1.0));
    }
    if (!usedBakedRvt && forestAmt > 0.01)
    {
        vec3 forestCol = mix(vec3(0.14, 0.34, 0.10), vec3(0.28, 0.54, 0.16), fBladeHeight);
        if (abs(grassSat - 1.0) > 0.005)
        {
            float fL = dot(forestCol, vec3(0.299, 0.587, 0.114));
            forestCol = clamp(mix(vec3(fL), forestCol, grassSat), 0.0, 1.5);
        }
        baseCol = mix(baseCol, forestCol, forestAmt * 0.55);
    }
    if (!usedBakedRvt && desertAmt > 0.01)
    {
        vec3 dryGrass = mix(vec3(0.55, 0.42, 0.19), vec3(0.76, 0.60, 0.30), fBladeHeight);
        baseCol = mix(baseCol, dryGrass, desertAmt * 0.85);
    }
    if (!usedBakedRvt && cherryAmt > 0.01)
    {
        vec3 cherryGrass = mix(vec3(0.62, 0.34, 0.70), vec3(0.96, 0.60, 0.86), fBladeHeight) * cherryBright;
        float cSat = clamp(uTerrainBiomeAdjust.x, 0.0, 2.2);
        float cL = dot(cherryGrass, vec3(0.299, 0.587, 0.114));
        cherryGrass = clamp(mix(vec3(cL), cherryGrass, cSat), 0.0, 1.5);
        baseCol = mix(baseCol, cherryGrass, cherryAmt * 0.96);
    }

    // Subtle real UE5 grass blade texture modulation when Textures ON (discard-free for 100% Early-Z / Hi-Z!)
    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    if (texturesOn && uHasGrassTex != 0 && fIsFlower < 0.5)
    {
        vec4 texSample = texture(uGrassDetailTex, fTexCoord);
        float texLum = dot(texSample.rgb, vec3(0.299, 0.587, 0.114));
        baseCol *= clamp(0.78 + texLum * 0.48, 0.75, 1.24);
    }

    // Wildflower / Sakura petal bloom tips on ~18% of meadow tufts!
    if (fIsFlower > 0.5)
    {
        vec3 petalCol;
        if (cherryAmt > 0.25)
            petalCol = mix(vec3(0.98, 0.72, 0.86), vec3(1.00, 0.88, 0.94), fSeed);
        else if (desertAmt > 0.35)
            petalCol = vec3(0.96, 0.74, 0.26);
        else if (fSeed > 0.93)
            petalCol = vec3(0.98, 0.84, 0.22); // Buttercup yellow
        else if (fSeed > 0.88)
            petalCol = vec3(0.96, 0.95, 0.92); // White daisy
        else
            petalCol = vec3(0.84, 0.62, 0.96); // Lavender wildflower
        baseCol = petalCol;
    }

    // Baked RVT already includes uTerrainGrassBrightness, uTerrainSaturation, and uTerrainBrightness - never apply twice!
    if (!usedBakedRvt)
    {
        baseCol *= uTerrainGrassBrightness;
        float luma = dot(baseCol, vec3(0.299, 0.587, 0.114));
        baseCol = mix(vec3(luma), baseCol, clamp(uTerrainSaturation, 0.0, 2.0));
        baseCol = clamp(baseCol * max(uTerrainBrightness, 0.1), 0.0, 1.5);
    }

    if (!texturesOn)
        baseCol = vec3(0.58, 0.62, 0.56);

    if (uViewMode == 1) {
        FragColor = vec4(clamp(baseCol, 0.0, 1.0), 1.0);
        return;
    }
    if (uViewMode == 4) {
        FragColor = vec4(normalize(fNormal) * 0.5 + 0.5, 1.0);
        return;
    }

    vec3 albedo = pow(clamp(baseCol, 0.0, 1.5), vec3(2.2));
    vec3 N = normalize(mix(fNormal, vec3(0.0, 1.0, 0.0), 0.58)); // Blend toward terrain up-normal for soft continuous meadow shading!
    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 L_sun = getAtmosphereSunDir();

    float NdotL = max(dot(N, L_sun), 0.0);
    float shadowVis = calcShadowFast(fPosition, vec3(0.0, 1.0, 0.0));
    // Warm sunlit UE5 TwoSidedBxDF translucency across grass blades (~1.5x global lift to match sunlit terrain across all biomes!)
    vec3 sunColor = getAtmosphereKeyColorLinear() * 1.48;
    vec3 foliageSss = twoSidedFoliageTransmission(N, V, L_sun, sunColor, albedo * vec3(1.02, 1.08, 0.78)) * fBladeHeight * mix(0.55, 1.0, shadowVis) * 1.35;
    float rootAo = mix(0.92, 1.16, fBladeHeight);

    vec3 skyAmbient = getAtmosphereSkyAmbientLinear() * albedo * rootAo * 1.52;

    vec3 color;
    if (uEnableCelShading != 0)
    {
        float celLit = NdotL * mix(0.28, 1.0, shadowVis);
        float toon = mix(0.45, 1.02, smoothstep(0.18, 0.30, celLit));
        color = skyAmbient * 0.80 + (albedo / PI) * sunColor * toon * rootAo + foliageSss * 0.65;
    }
    else
    {
        color = skyAmbient + ((albedo / PI) * sunColor * (NdotL * mix(0.30, 1.0, shadowVis)) + foliageSss) * rootAo;
    }

    color *= max(uLightIntensity, 0.05);
    color = atmFinalizeLitColor(color);

    color = applyUe5AtmosphereFog(color, fPosition, fCameraPosition, fCamDist, texturesOn);

    // Alpha = 0.33 tags 3D terrain grass separately from trees (0.67) and wheat/crops (0.0)
    FragColor = vec4(color, 0.33);
}
