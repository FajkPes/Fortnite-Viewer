out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec2 fTexCoord;
in vec3 fInstTint;
in float fSeed;
in float fCamDist;
in float fBladeH;

uniform sampler2D uDiffuseTex;
uniform sampler2D uNormalTex;
uniform sampler2D uMaskTex;
uniform int uHasDiffuseTex;
uniform int uHasNormalTex;
uniform int uHasMaskTex;
uniform int uAlphaCutout;
uniform int uIsFoliageScatter;
uniform int uScatterAoCategory;
uniform int uUseInstanceTint;
uniform vec3 uLayerTint;
uniform int uUseTextures;
uniform int uViewMode;
uniform float uWindScale;
uniform float uWpoMaxDist;
uniform int uEnableCelShading;
uniform int uEnableShadows;
uniform float uLightIntensity;
uniform vec3 fCameraPosition;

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
    if (uEnableShadows == 0 || fCamDist > min(uShadowFarDist, 120.0)) return 1.0;
    vec3 biased = worldPos + N * 0.05;
    vec4 clip = vec4(biased, 1.0) * uLightSpaceMatrix;
    vec3 proj = (clip.xyz / clip.w) * 0.5 + 0.5;
    if (proj.x > 0.02 && proj.x < 0.98 && proj.y > 0.02 && proj.y < 0.98 && proj.z >= 0.0 && proj.z <= 1.0)
        return mix(0.28, 1.0, texture(uShadowMap, vec4(proj.xy, 0.0, proj.z - 0.0012)));
    if (uHasFarShadow != 0)
    {
        vec4 farClip = vec4(biased + N * 0.14, 1.0) * uLightSpaceMatrixFar;
        vec3 farProj = (farClip.xyz / farClip.w) * 0.5 + 0.5;
        if (farProj.x > 0.02 && farProj.x < 0.98 && farProj.y > 0.02 && farProj.y < 0.98 && farProj.z >= 0.0 && farProj.z <= 1.0)
            return mix(0.28, 1.0, texture(uShadowMap, vec4(farProj.xy, 1.0, farProj.z - 0.0020)));
    }
    return 1.0;
}

void main()
{
    if (uViewMode == 3) { FragColor = vec4(0.85, 0.65, 0.30, 1.0); return; }

    vec4 texCol = (uHasDiffuseTex != 0) ? texture(uDiffuseTex, fTexCoord) : vec4(1.0);
#ifndef SCATTER_DEPTH_PREPASSED
    if (uAlphaCutout != 0)
    {
        float alphaVal = (uHasMaskTex != 0) ? texture(uMaskTex, fTexCoord).r : texCol.a;
        if (alphaVal < 0.35)
            discard;
    }
#endif

    if (uViewMode == 7) { FragColor = vec4(0.0625, 0.0, 0.0, 1.0); return; }
    if (uViewMode == 8) { FragColor = vec4(0.88, 0.72, 0.18, 1.0); return; }
    if (uViewMode == 11) { FragColor = vec4(0.88, 0.16, 0.16, 1.0); return; }
    if (uViewMode == 12 || uViewMode == 13 || uViewMode == 14) { FragColor = vec4(0.14, 0.16, 0.18, 1.0); return; }
    if (uViewMode == 15) { FragColor = vec4(0.95, 0.68, 0.16, 1.0); return; }
    if (uViewMode == 16) {
        float wShade = 0.60 + 0.40 * clamp(fBladeH, 0.0, 1.0);
        vec3 wCol = (uWindScale > 0.0001)
            ? ((fCamDist < max(uWpoMaxDist, 10.0)) ? vec3(0.10, 0.92, 0.26) : vec3(0.94, 0.16, 0.16))
            : vec3(0.17, 0.19, 0.22);
        FragColor = vec4(wCol * wShade, 1.0);
        return;
    }

    vec3 tint = (uUseInstanceTint != 0) ? (fInstTint * uLayerTint) : uLayerTint;
    // Slight per-instance brightness variation so scattered pebbles/leaves/wheat never look copy-pasted
    float varTone = mix(0.88, 1.12, fSeed);
    vec3 baseCol = (uUseTextures != 0 && uViewMode != 2) ? (texCol.rgb * tint * varTone) : vec3(0.58, 0.56, 0.54);
    if (uUseInstanceTint != 0 && uUseTextures != 0 && uViewMode != 2)
    {
        // Strongly normalize source atlas chroma (88%) & lift dark texels so colored wheat stays vibrant red/green/yellow even in shadow
        float tl = dot(texCol.rgb, vec3(0.299, 0.587, 0.114));
        vec3 neutralDetail = vec3(clamp(tl * 1.55, 0.58, 1.28));
        vec3 lifted = mix(texCol.rgb, neutralDetail, 0.90);
        baseCol = lifted * tint * varTone;
    }
    baseCol = clamp(baseCol, vec3(0.02), vec3((uAlphaCutout != 0) ? 1.18 : 0.96));

    if (uViewMode == 1) { FragColor = vec4(clamp(baseCol, 0.0, 1.0), 1.0); return; }

    vec3 N = normalize(fNormal);
    if (!gl_FrontFacing) N = -N;
    if (uAlphaCutout != 0 && uIsFoliageScatter != 0)
    {
        // Soften steep thin-blade foliage normals gently upward (UE5 TangentSpaceNormal=false)
        // so cooked LOD0 & LOD1 wheat/wildflowers match seamlessly in brightness from every camera angle!
        N = normalize(mix(N, vec3(0.0, 1.0, 0.0), 0.42));
    }
    if (uHasNormalTex != 0 && uUseTextures != 0 && uViewMode != 2 && fCamDist < 18.0)
    {
        vec3 nMap = texture(uNormalTex, fTexCoord).rgb * 2.0 - 1.0;
        vec3 upRef = abs(N.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
        vec3 T = normalize(cross(upRef, N));
        vec3 B = cross(N, T);
        float nFade = 1.0 - smoothstep(11.0, 18.0, fCamDist);
        N = normalize(N + (T * nMap.x - B * nMap.y) * (0.48 * nFade));
    }

    if (uViewMode == 4) { FragColor = vec4(N * 0.5 + 0.5, 1.0); return; }

    vec3 albedo = baseCol * baseCol * (0.20 * baseCol + 0.80);
    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 L_sun = getAtmosphereSunDir();
    float NdotL = max(dot(N, L_sun), 0.0);
    float shadowVis = calcShadowFast(fPosition, N);

    vec3 sunColor = getAtmosphereKeyColorLinear() * ((uAlphaCutout != 0) ? 1.25 : 0.92);
    vec3 skyAmbient = getAtmosphereSkyAmbientLinear() * albedo * ((uUseInstanceTint != 0) ? 1.72 : ((uAlphaCutout != 0) ? 1.38 : 1.05));
    vec3 groundAmbient = getAtmosphereGroundAmbientLinear() * albedo * ((uUseInstanceTint != 0) ? 1.05 : 0.70);
    vec3 ambient = mix(groundAmbient, skyAmbient, N.y * 0.5 + 0.5);

    vec3 color;
    if (uEnableCelShading != 0)
    {
        float celLit = NdotL * mix(0.28, 1.0, shadowVis);
        float toon = mix(0.42, 1.02, smoothstep(0.16, 0.28, celLit));
        color = ambient * 0.85 + (albedo / PI) * sunColor * toon;
    }
    else
    {
        vec3 sss = (uAlphaCutout != 0)
            ? twoSidedFoliageTransmission(N, V, L_sun, sunColor, albedo) * (0.35 + 0.65 * fBladeH) * mix(0.45, 1.0, shadowVis) * 0.70
            : vec3(0.0);
        color = ambient + (albedo / PI) * sunColor * NdotL * mix(0.26, 1.0, shadowVis) + sss;
    }

    color *= max(uLightIntensity, 0.05);
    color = atmFinalizeLitColor(color);
    color = applyUe5AtmosphereFog(color, fPosition, fCameraPosition, fCamDist, uUseTextures != 0);

    // 4-level AO mask encoded in alpha: 1.0=solid, 0.33=3D grass/wildflowers, 0.0=wheat/crops
    float aoMask = (uScatterAoCategory == 0) ? 0.0 : (uScatterAoCategory == 1) ? 0.33 : 1.0;
    FragColor = vec4(color, aoMask);
}
