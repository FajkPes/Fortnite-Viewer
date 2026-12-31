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
uniform int uHasRvtBiome;
uniform vec4 uBakedRvtBounds;
uniform int uUseTextures;
uniform int uViewMode;
uniform float uWpoMaxDist;
uniform int uEnableCelShading;
uniform int uEnableShadows;
uniform float uLightIntensity;
uniform float uFogDensity;
uniform vec3 uFogColor;
uniform vec3 fCameraPosition;
uniform vec3 uTerrainBiomeWeights;
uniform vec4 uTerrainBiomeAdjust;
uniform vec4 uTerrainBiomeFlags;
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
        return mix(0.25, 1.0, texture(uShadowMap, vec4(proj.xy, 0.0, proj.z - 0.0012)));
    if (uHasFarShadow != 0)
    {
        vec4 farClip = vec4(biased + N * 0.14, 1.0) * uLightSpaceMatrixFar;
        vec3 farProj = (farClip.xyz / farClip.w) * 0.5 + 0.5;
        if (farProj.x > 0.02 && farProj.x < 0.98 && farProj.y > 0.02 && farProj.y < 0.98 && farProj.z >= 0.0 && farProj.z <= 1.0)
            return mix(0.25, 1.0, texture(uShadowMap, vec4(farProj.xy, 1.0, farProj.z - 0.0020)));
    }
    return 1.0;
}

void main()
{
    if (uViewMode == 3) { FragColor = vec4(0.32, 0.85, 0.44, 1.0); return; }
    if (uViewMode == 7)
    {
        if (uUseTextures != 0 && uHasGrassTex != 0 && uHasGrassAlpha != 0 && fIsFlower < 0.5)
        {
            if (texture(uGrassDetailTex, fTexCoord).a < 0.35)
                discard;
        }
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }
    if (uViewMode == 8) { FragColor = vec4(0.18, 0.82, 0.32, 1.0); return; }
    if (uViewMode == 11) { FragColor = vec4(0.88, 0.16, 0.16, 1.0); return; }
    if (uViewMode == 12 || uViewMode == 13 || uViewMode == 14) { FragColor = vec4(0.14, 0.16, 0.18, 1.0); return; }
    if (uViewMode == 15) { FragColor = vec4(0.32, 0.88, 0.24, 1.0); return; }
    if (uViewMode == 16) {
        if (uUseTextures != 0 && uHasGrassTex != 0 && uHasGrassAlpha != 0 && fIsFlower < 0.5 && texture(uGrassDetailTex, fTexCoord).a < 0.35)
            discard;
        float wShade = 0.62 + 0.38 * clamp(fBladeHeight, 0.0, 1.0);
        vec3 wCol = (fCamDist < max(uWpoMaxDist, 10.0)) ? vec3(0.10, 0.92, 0.26) : vec3(0.94, 0.16, 0.16);
        FragColor = vec4(wCol * wShade, 1.0);
        return;
    }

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

    vec3 baseCol = mix(vec3(0.24, 0.45, 0.14), vec3(0.44, 0.72, 0.24), clamp(fBladeHeight * 1.08, 0.0, 1.0));
    bool usedBakedRvt = false;

    if (uHasRvtBiome == 2 && uBakedRvtBounds.z > 0.0)
    {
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
        baseCol = mix(baseCol, clamp(mix(vec3(tL), tealCol, tSat), 0.0, 1.5), clamp(biomeCMask * 0.85 * max(tealWeight, 1.0), 0.0, 1.0));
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
        baseCol = mix(baseCol, mix(vec3(0.55, 0.42, 0.19), vec3(0.76, 0.60, 0.30), fBladeHeight), desertAmt * 0.85);
    if (!usedBakedRvt && cherryAmt > 0.01)
    {
        vec3 cherryGrass = mix(vec3(0.62, 0.34, 0.70), vec3(0.96, 0.60, 0.86), fBladeHeight) * cherryBright;
        float cSat = clamp(uTerrainBiomeAdjust.x, 0.0, 2.2);
        float cL = dot(cherryGrass, vec3(0.299, 0.587, 0.114));
        baseCol = mix(baseCol, clamp(mix(vec3(cL), cherryGrass, cSat), 0.0, 1.5), cherryAmt * 0.96);
    }

    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    if (texturesOn && uHasGrassTex != 0 && fIsFlower < 0.5)
    {
        vec4 texSample = texture(uGrassDetailTex, fTexCoord);
        if (uHasGrassAlpha != 0 && texSample.a < 0.35)
            discard;
        float texLum = dot(texSample.rgb, vec3(0.299, 0.587, 0.114));
        baseCol *= clamp(0.78 + texLum * 0.48, 0.75, 1.24);
    }

    if (fIsFlower > 0.5)
    {
        if (cherryAmt > 0.25) baseCol = mix(vec3(0.98, 0.72, 0.86), vec3(1.00, 0.88, 0.94), fSeed);
        else if (desertAmt > 0.35) baseCol = vec3(0.96, 0.74, 0.26);
        else if (fSeed > 0.93) baseCol = vec3(0.98, 0.84, 0.22);
        else if (fSeed > 0.88) baseCol = vec3(0.96, 0.95, 0.92);
        else baseCol = vec3(0.84, 0.62, 0.96);
    }

    if (!usedBakedRvt)
    {
        baseCol *= uTerrainGrassBrightness;
        float luma = dot(baseCol, vec3(0.299, 0.587, 0.114));
        baseCol = clamp(mix(vec3(luma), baseCol, clamp(uTerrainSaturation, 0.0, 2.0)) * max(uTerrainBrightness, 0.1), 0.0, 1.5);
    }
    if (!texturesOn) baseCol = vec3(0.58, 0.62, 0.56);

    if (uViewMode == 1) { FragColor = vec4(clamp(baseCol, 0.0, 1.0), 1.0); return; }
    if (uViewMode == 4) { FragColor = vec4(normalize(fNormal) * 0.5 + 0.5, 1.0); return; }

    vec3 albedo = pow(clamp(baseCol, 0.0, 1.5), vec3(2.2));
    vec3 N = normalize(mix(fNormal, vec3(0.0, 1.0, 0.0), 0.58));
    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 L_sun = getAtmosphereSunDir();

    float NdotL = max(dot(N, L_sun), 0.0);
    float shadowVis = calcShadowFast(fPosition, vec3(0.0, 1.0, 0.0));
    vec3 sunColor = getAtmosphereKeyColorLinear() * 1.48;
    vec3 foliageSss = twoSidedFoliageTransmission(N, V, L_sun, sunColor, albedo * vec3(1.02, 1.08, 0.78)) * fBladeHeight * mix(0.55, 1.0, shadowVis) * 1.35;
    float rootAo = mix(0.92, 1.16, fBladeHeight);
    vec3 skyAmbient = getAtmosphereSkyAmbientLinear() * albedo * rootAo * 1.52;

    vec3 color = (uEnableCelShading != 0)
        ? skyAmbient * 0.80 + (albedo / PI) * sunColor * mix(0.45, 1.02, smoothstep(0.18, 0.30, NdotL * mix(0.28, 1.0, shadowVis))) * rootAo + foliageSss * 0.65
        : skyAmbient + ((albedo / PI) * sunColor * (NdotL * mix(0.30, 1.0, shadowVis)) + foliageSss) * rootAo;

    color *= max(uLightIntensity, 0.05);
    color = atmFinalizeLitColor(color);
    color = applyUe5AtmosphereFog(color, fPosition, fCameraPosition, fCamDist, texturesOn);
    FragColor = vec4(color, 0.33);
}
