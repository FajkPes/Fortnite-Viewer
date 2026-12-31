// Core PBR BRDF module. Feature modules are split into focused #include files with 0 runtime cost:
//   - common_material_decode.glsl : packed SMR/ORM/MRA/MRS/RMA decoding & vehicle light mask
//   - common_sss.glsl             : UE5 SS_HeroSkin_02 Subsurface Scattering (SSS) & velvet sheen
//   - common_lights.glsl          : cooked UE5 SpotLight / PointLight LocalLights evaluation
//   - common_ao.glsl              : 4-level alpha Ambient Occlusion (AO) tag contract

const float PI = 3.14159265359;

float distributionGGX(float roughness, float NoH)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float denom = (NoH * NoH * (a2 - 1.0) + 1.0);
    return a2 / max(PI * denom * denom, 0.0001);
}

float DistributionGGX(vec3 N, vec3 H, float roughness)
{
    return distributionGGX(roughness, max(dot(N, H), 0.0));
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float r = (roughness + 1.0);
    float k = (r * r) / 8.0;
    return NdotV / max(NdotV * (1.0 - k) + k, 0.0001);
}

float GeometrySmith(vec3 N, vec3 V, vec3 L, float roughness)
{
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    return GeometrySchlickGGX(NdotV, roughness) * GeometrySchlickGGX(NdotL, roughness);
}

vec3 fresnelSchlick(float cosTheta, vec3 F0)
{
    float t = clamp(1.0 - cosTheta, 0.0, 1.0);
    float t2 = t * t;
    return F0 + (1.0 - F0) * (t2 * t2 * t);
}

vec3 fresnelSchlickRoughness(float cosTheta, vec3 F0, float roughness)
{
    float t = clamp(1.0 - cosTheta, 0.0, 1.0);
    float t2 = t * t;
    return F0 + (max(vec3(1.0 - roughness), F0) - F0) * (t2 * t2 * t);
}

// UE5 Engine/Shaders/Private/BRDF.ush exact split-sum specular reflectance approximation
vec3 EnvBRDFApprox(vec3 specularColor, float roughness, float noV)
{
    const vec4 c0 = vec4(-1.0, -0.0275, -0.572, 0.022);
    const vec4 c1 = vec4( 1.0,  0.0425,  1.04, -0.04);
    vec4 r = clamp(roughness, 0.0, 1.0) * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * clamp(noV, 0.0, 1.0))) * r.x + r.y;
    vec2 ab = vec2(-1.04, 1.04) * a004 + r.zw;
    ab.y = max(ab.y, 0.0) * clamp(50.0 * specularColor.g, 0.0, 1.0);
    return max(specularColor * ab.x + ab.y, vec3(0.0));
}

// Ported from UE5 Engine/Shaders/Private/ShadingModels.ush:949-962 (TwoSidedBxDF)
vec3 twoSidedFoliageTransmission(vec3 N, vec3 V, vec3 L, vec3 sunColor, vec3 subsurfaceColor)
{
    const float wrap = 0.5;
    float wrapNoL = clamp((-dot(N, L) + wrap) / ((1.0 + wrap) * (1.0 + wrap)), 0.0, 1.0);
    float voL = clamp(dot(V, -L), 0.0, 1.0);
    float scatter = distributionGGX(0.36, voL);
    float backDiffuse = 0.24 / PI;
    return sunColor * (wrapNoL * (scatter * 0.65 + backDiffuse)) * subsurfaceColor;
}

vec3 computeClearCoatLobe(vec3 N, vec3 V, vec3 L_key, vec3 H_key, vec3 L_fill, vec3 H_fill,
                          vec3 keyColor, vec3 fillColor, vec3 envReflect,
                          float NdotV, float NdotL_key, float NdotL_fill, float shadowVis,
                          float coatWeight, float coatRough)
{
    float w = clamp(coatWeight, 0.0, 1.0);
    float r = clamp(coatRough, 0.03, 0.65);
    vec3 F0_coat = vec3(0.04);
    float NDF_ck = DistributionGGX(N, H_key, r);
    float G_ck = GeometrySmith(N, V, L_key, r);
    vec3 F_ck = fresnelSchlick(max(dot(H_key, V), 0.0), F0_coat);
    vec3 spec_ck = (NDF_ck * G_ck * F_ck) / (4.0 * NdotV * NdotL_key + 0.0001);
    float NDF_cf = DistributionGGX(N, H_fill, r);
    float G_cf = GeometrySmith(N, V, L_fill, r);
    vec3 F_cf = fresnelSchlick(max(dot(H_fill, V), 0.0), F0_coat);
    vec3 spec_cf = (NDF_cf * G_cf * F_cf) / (4.0 * NdotV * NdotL_fill + 0.0001);
    vec3 F_coat_env = fresnelSchlickRoughness(NdotV, F0_coat, r);
    return (spec_ck * keyColor * NdotL_key * mix(0.10, 1.0, shadowVis)
          + spec_cf * fillColor * NdotL_fill * mix(0.45, 1.0, shadowVis)
          + envReflect * F_coat_env * mix(0.35, 1.0, shadowVis)) * w;
}

uniform int uHasEnvCube;
uniform sampler2D uEnvCubeTex;
uniform float uEnvCubeIntensity;

// Single Source of Truth environment IBL shared by shader.frag & shader_mdi_opaque.frag.
vec3 sampleEnvIBL(vec3 R, float rough, int useCustomEnv, vec3 skyTop, vec3 skyHoriz, vec3 groundBounce)
{
    if (uHasEnvCube != 0)
    {
        vec3 dir = normalize(R);
        float phi = atan(dir.z, dir.x);
        float theta = acos(clamp(dir.y, -1.0, 1.0));
        vec2 eqUv = vec2(phi * (0.5 / PI) + 0.5, theta / PI);
        float mip = clamp(rough, 0.0, 1.0) * 6.0;
        vec3 cubeCol = max(textureLod(uEnvCubeTex, eqUv, mip).rgb, vec3(0.0));
        return min(cubeCol * max(uEnvCubeIntensity, 0.1), vec3(6.0));
    }
    float up = clamp(R.y, -1.0, 1.0);
    if (useCustomEnv != 0)
    {
        vec3 env = (up >= 0.0)
            ? mix(skyHoriz, skyTop, pow(up, 0.55))
            : mix(skyHoriz * 0.80, groundBounce, pow(-up, 0.42));
        float softbox1 = smoothstep(0.45 - rough * 0.34, 0.91, dot(R, normalize(vec3(0.44, 0.76, 0.48))));
        float softbox2 = smoothstep(0.50 - rough * 0.34, 0.93, dot(R, normalize(vec3(-0.54, 0.66, -0.36))));
        float strip = exp(-abs(R.y - 0.17) * mix(11.0, 2.7, rough)) * 0.92;
        env += vec3(2.05, 2.10, 2.25) * softbox1 * mix(1.0, 0.30, rough);
        env += mix(vec3(0.88, 1.18, 1.70), skyHoriz * 1.85, 0.48) * softbox2 * mix(1.0, 0.28, rough);
        env += mix(skyHoriz, vec3(0.90, 0.96, 1.0), 0.45) * strip;
        return env;
    }

    vec3 groundCol = vec3(0.09, 0.12, 0.17);
    vec3 horizonCol = vec3(0.58, 0.66, 0.78);
    vec3 skyCol = vec3(0.20, 0.26, 0.38);
    vec3 env = (up >= 0.0)
        ? mix(horizonCol, skyCol, pow(up, 0.55))
        : mix(horizonCol * 0.68, groundCol, pow(-up, 0.45));

    float softbox1 = smoothstep(0.52 - rough * 0.34, 0.94, dot(R, normalize(vec3(0.42, 0.80, 0.42))));
    float softbox2 = smoothstep(0.56 - rough * 0.34, 0.95, dot(R, normalize(vec3(-0.50, 0.74, -0.36))));
    float strip = exp(-abs(R.y - 0.15) * mix(14.0, 3.0, rough)) * 0.52;
    env += vec3(1.80, 1.77, 1.74) * softbox1 * mix(1.0, 0.28, rough);
    env += vec3(0.82, 0.98, 1.30) * softbox2 * mix(0.88, 0.24, rough);
    env += vec3(0.88, 0.94, 1.05) * strip;
    return env;
}

#include "common_material_decode.glsl"
#include "common_sss.glsl"
#include "common_shading_models.glsl"
#include "common_lights.glsl"
