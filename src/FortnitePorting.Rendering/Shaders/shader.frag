#version 460 core
out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec3 fTangent;
in vec2 fTexCoord;
in float fMaterialLayer;
in float fMirrorFlip;
in float fBitangentSign;
in vec4 fVertexColor;

uniform bool useLayers;
uniform int maxLayer;

uniform sampler2D diffuse0;
uniform sampler2D diffuse1;
uniform sampler2D diffuse2;
uniform sampler2D diffuse3;

uniform sampler2D normal0;
uniform sampler2D normal1;
uniform sampler2D normal2;
uniform sampler2D normal3;

uniform sampler2D specular0;
uniform sampler2D specular1;
uniform sampler2D specular2;
uniform sampler2D specular3;

uniform sampler2D opacityMask;
uniform sampler2D emissive0;
uniform sampler2D matMask0;

uniform vec3 fCameraDirection;
uniform vec3 fCameraPosition;

uniform int uViewMode;
uniform int uUseTextures;
uniform int uUseNormalMaps;
uniform int uTextureMipMode;
uniform int uEnableSubsurface;
uniform int uEnableCelShading;
uniform int uEnableRimLight;
uniform float uRimLightStrength;
uniform int uEnableAlphaMask;
uniform int uHlodLevel;
uniform float uLightIntensity;
uniform float uSceneSaturation;
uniform int uMirroredUsesCcw;

uniform int uCustomEnvActive;
uniform vec3 uCustomEnvSkyTop;
uniform vec3 uCustomEnvSkyHorizon;
uniform vec3 uCustomEnvGroundBounce;
uniform vec3 uCustomEnvKeyColor;
uniform vec3 uCustomEnvFillColor;
uniform vec3 uCustomEnvRimColor;
uniform float uCustomShadowLift;
uniform int uLobbyLightCount;
uniform vec4 uLobbyLightPosRad[4];
uniform vec4 uLobbyLightColInt[4];
uniform vec4 uLobbyLightDirCone[4];

uniform int uAlphaMask;
uniform int uTranslucent;
uniform float uAlphaCutoff;
uniform int uHasOpacityMask;
uniform vec3 uBaseColorTint;
uniform int uSpecularMaskLayout;
uniform vec2 uRoughnessRange;
uniform vec3 uEmissiveColor;
uniform int uHasEmissive;
uniform int uIsUnlit;
uniform int uHasMatMask;
uniform vec4 uSkinColor;
uniform float uTextureAoStrength;
uniform float uCavityStrength;
uniform float uSkinBoostStrength;
uniform float uSubsurfaceStrength;
uniform float uSkinSoftness;
uniform int uEnableCharGloss;
uniform vec4 uPbrOverrides;
uniform int uIsVfx;
uniform int uShadingModel;
uniform float uShellLayer;

uniform float uFogDensity;
uniform vec3 uFogColor;

uniform int uIsWorldScene;
uniform int uEnableShadows;
uniform int uHasFarShadow;
uniform float uShadowFarDist;
uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArrayShadow uShadowMap;

uniform mat4 uView;
uniform mat4 uProjection;
uniform mat4 uViewProj;
uniform float uWaterTime;
uniform int uEnableSkyClouds;
uniform float uCloudDensity;
uniform int uEnableSsr;
uniform int uHasSsr;
uniform vec2 uViewportSize;
uniform vec2 uNearFar;
uniform sampler2D uSceneColorTex;
uniform sampler2D uSceneDepthTex;
uniform int uHasWaterFoam;
uniform sampler2D uWaterFoamTex;

uniform int uEnableRvtBlend;
uniform int uAllowRvt;
uniform sampler2D uRvtMap;
uniform vec4 uRvtParams;
uniform int uRvtRotateGrid;
uniform int uIsDelilahMap;
uniform float uRvtTerrainBrightness;
uniform float uRvtTerrainSaturation;
uniform float uRvtGrassBrightness;
uniform int uHasWaterNormal;
uniform sampler2D uWaterNormalTex;
uniform int uIsPlanarReflective;
uniform int uHasPlanarRefl;
uniform mat4 uPlanarReflVP;
uniform sampler2D uPlanarReflTex;

#include "common_aces.glsl"
#include "common_brdf.glsl"
#include "common_atmosphere.glsl"
#include "common_shadows.glsl"
#include "common_static_water.glsl"

const vec2 VOGEL_DISK[8] = vec2[8](
    vec2( 0.2500,  0.0000),
    vec2(-0.3198,  0.2923),
    vec2( 0.0493, -0.5569),
    vec2( 0.4368,  0.5117),
    vec2(-0.7458, -0.0680),
    vec2( 0.6199, -0.5565),
    vec2(-0.0884,  0.8920),
    vec2(-0.6248, -0.7611)
);

float calcShadow(vec3 worldPos, vec3 N, vec3 L, float camDist)
{
    bool isWorld = (uIsWorldScene != 0);
    vec4 nearParams = isWorld ? vec4(0.07, 0.018, 0.0010, 0.0003) : vec4(0.020, 0.007, 0.0012, 0.00040);
    return calcCascadedShadow(
        worldPos, N, L, camDist, isWorld, isWorld ? 1.85 : 3.20,
        nearParams,
        vec4(0.28, 0.07, 0.0020, 0.0006));
}

float g_mipBias = 0.0;

vec4 sampleWithMip(sampler2D tex)
{
    if (uTextureMipMode == 1) return textureLod(tex, fTexCoord, 1.0);
    if (uTextureMipMode == 2) return textureLod(tex, fTexCoord, 2.0);
    if (uTextureMipMode == 3 || g_mipBias < -5.0) return textureLod(tex, fTexCoord, 0.0);
    return texture(tex, fTexCoord, g_mipBias);
}

vec3 sampleTexture(sampler2D tex)
{
    return sampleWithMip(tex).rgb;
}

vec4 getDiffuseRGBA(int layer) {
    switch (layer) {
        case 0: return sampleWithMip(diffuse0);
        case 1: return sampleWithMip(diffuse1);
        case 2: return sampleWithMip(diffuse2);
        case 3: return sampleWithMip(diffuse3);
        default: return vec4(0.0, 0.0, 0.0, 1.0);
    }
}

vec3 sampleStudioEnv(vec3 R, float rough)
{
    return sampleEnvIBL(R, rough, uCustomEnvActive, uCustomEnvSkyTop, uCustomEnvSkyHorizon, uCustomEnvGroundBounce);
}

vec3 getDiffuse(int layer) {
    return getDiffuseRGBA(layer).rgb;
}

vec3 getNormal(int layer) {
    switch (layer) {
        case 0: return sampleTexture(normal0);
        case 1: return sampleTexture(normal1);
        case 2: return sampleTexture(normal2);
        case 3: return sampleTexture(normal3);
        default: return vec3(0.0);
    }
}

vec3 getSpecular(int layer) {
    switch (layer) {
        case 0: return sampleTexture(specular0);
        case 1: return sampleTexture(specular1);
        case 2: return sampleTexture(specular2);
        case 3: return sampleTexture(specular3);
        default: return vec3(0.0);
    }
}

vec3 calculateNormals(vec3 normalMap)
{
    vec2 xy = vec2(normalMap.x, 1.0 - normalMap.y) * 2.0 - 1.0;
    float z = (normalMap.z > 0.01)
        ? (normalMap.z * 2.0 - 1.0)
        : sqrt(max(1.0 - dot(xy, xy), 0.001));
    vec3 tsN = normalize(vec3(xy, z));

    vec3 N = normalize(fNormal);
    vec3 Tproj = fTangent - dot(fTangent, N) * N;
    float Tlen2 = dot(Tproj, Tproj);
    if (Tlen2 < 1e-6) return N;
    vec3 T = Tproj * inversesqrt(Tlen2);
    vec3 B = cross(N, T) * fBitangentSign;

    mat3 TBN = mat3(T, B, N);
    return normalize(TBN * tsN);
}

void main()
{
    if (uViewMode == 3) {
        vec3 nW = normalize(fNormal);
        float shade = 0.62 + 0.38 * max(dot(nW, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.42, 0.78, 1.0) * shade, 1.0);
        return;
    }

    // ViewMode 11: VFX Debug (Green = VFX, Red = Non-VFX)
    if (uViewMode == 11) {
        vec3 nV = normalize(fNormal);
        float shade = 0.45 + 0.55 * max(dot(nV, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 vfxDbgCol = (uIsVfx != 0) ? vec3(0.10, 0.96, 0.24) : vec3(0.88, 0.16, 0.16);
        FragColor = vec4(vfxDbgCol * shade, 1.0);
        return;
    }

    if (uViewMode == 12 || uViewMode == 13) {
        vec3 nM = normalize(fNormal);
        float shade = 0.45 + 0.55 * max(dot(nM, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.18, 0.20, 0.24) * shade, 1.0);
        return;
    }

    if (uViewMode == 14) {
        vec3 nF = normalize(fNormal);
        float shade = 0.45 + 0.55 * max(dot(nF, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(((uTranslucent == 3 || uTranslucent == 5) ? vec3(0.25, 0.95, 1.0) : vec3(0.15, 0.16, 0.19)) * shade, 1.0);
        return;
    }

    if (uViewMode == 15) {
        vec3 nD = normalize(fNormal);
        float shade = 0.50 + 0.50 * max(dot(nD, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.20, 0.62, 0.95) * shade, 1.0);
        return;
    }

    float fragCamDist = length(fCameraPosition - fPosition);
    // Disable mipmaps on HLOD buildings/props, 3x farther mip start on HLOD foliage, and never erode masked tree cutouts
    g_mipBias = (uHlodLevel > 0 && uAlphaMask == 0)
        ? -10.0
        : (uHlodLevel > 0 && uAlphaMask != 0)
            ? (-1.6 + smoothstep(260.0, 960.0, fragCamDist) * 2.2)
            : (uIsWorldScene != 0 && uAlphaMask == 0)
                ? smoothstep(18.0, 150.0, fragCamDist) * 2.6
                : 0.0;

    int layer = useLayers ? clamp(int(floor(fMaterialLayer + 0.001)), 0, max(maxLayer - 1, 0)) : 0;

    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    vec4 diffuseRGBA = texturesOn ? getDiffuseRGBA(layer) : vec4(0.62, 0.64, 0.68, 1.0);
    bool isEyes2023 = (uShadingModel == 4) && (uHasOpacityMask != 0);
    bool isEyes2023Lash = isEyes2023 && (fVertexColor.g > 0.5);
    vec3 layerTint = isEyes2023 ? vec3(1.0) : ((texturesOn && (!useLayers || layer == 0)) ? uBaseColorTint : vec3(1.0));
    vec3 diffuseSample = isEyes2023Lash ? clamp(uBaseColorTint, 0.0, 1.0) : clamp(diffuseRGBA.rgb * layerTint, 0.0, 1.0);

    float alpha = diffuseRGBA.a;
    if (uHasOpacityMask != 0 && texturesOn) {
        vec4 opTex = sampleWithMip(opacityMask);
        alpha = (uHasOpacityMask == 2) ? opTex.g : (uHasOpacityMask == 3) ? opTex.b : opTex.r;
    }

    if (isEyes2023) {
        // M_Eyes_Parent_2023: only cut out eyelash cards (vc.g > 0.5), leave eyeball spheres opaque!
        if (isEyes2023Lash && texturesOn && uViewMode != 3 && alpha < uAlphaCutoff) {
            discard;
        }
    } else if (texturesOn && uEnableAlphaMask != 0 && uAlphaMask != 0 && uViewMode != 3) {
        float distPreserve = smoothstep(24.0, 135.0, fragCamDist);
        float preservedAlpha = clamp(alpha * mix(1.0, 1.45, distPreserve), 0.0, 1.0);
        float effectiveCutoff = mix(uAlphaCutoff, min(uAlphaCutoff, 0.16), distPreserve);
        if (preservedAlpha < effectiveCutoff) {
            discard;
        }
    }
    if (uShellLayer > 0.001 && texturesOn && uViewMode != 3) {
        float furDensity = texture(opacityMask, fTexCoord).r;
        float shellCutoff = 0.18 + uShellLayer * 0.72;
        if (furDensity < shellCutoff) {
            discard;
        }
        // Subtle root-to-tip self-occlusion gives true fluffy 3D shell fur depth!
        diffuseSample = clamp(diffuseSample * mix(0.70, 1.15, uShellLayer), 0.0, 1.0);
    }

    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }
    if (uViewMode == 8) {
        float shade = 0.50 + 0.50 * max(dot(normalize(fNormal), normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 lodCol = (uHlodLevel == 1) ? vec3(0.14, 0.36, 0.98)
                    : (uHlodLevel >= 2) ? vec3(0.68, 0.22, 0.98)
                    : vec3(0.14, 0.86, 0.28);
        FragColor = vec4(lodCol * shade, 1.0);
        return;
    }
    if (uViewMode == 9) {
        float shade = 0.50 + 0.50 * max(dot(normalize(fNormal), normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        float mip = (uHlodLevel > 0 && uAlphaMask == 0) ? 0.0
                  : (uTextureMipMode == 1) ? 1.0 : (uTextureMipMode == 2) ? 2.0 : (uTextureMipMode == 3) ? 0.0
                  : max(textureQueryLod(diffuse0, fTexCoord).y + g_mipBias, 0.0);
        vec3 mipCol = (mip < 1.0) ? vec3(0.14, 0.86, 0.28)
                    : (mip < 2.0) ? vec3(0.76, 0.84, 0.14)
                    : (mip < 3.0) ? vec3(0.98, 0.52, 0.10)
                    : vec3(0.94, 0.16, 0.16);
        FragColor = vec4(mipCol * shade, 1.0);
        return;
    }

    float diffuseLum = dot(diffuseSample, vec3(0.299, 0.587, 0.114));
    diffuseSample = clamp(mix(vec3(diffuseLum), diffuseSample, clamp(uSceneSaturation, 0.0, 2.0)), 0.0, 1.0);
    vec3 albedo = pow(diffuseSample, vec3(2.2));

    vec3 N = (uUseNormalMaps != 0 && texturesOn)
        ? calculateNormals(getNormal(layer))
        : normalize(fNormal);

    bool isFrontFace = (uMirroredUsesCcw != 0 && fMirrorFlip < 0.0) ? !gl_FrontFacing : gl_FrontFacing;
    if (!isFrontFace) {
        N = -N;
    }

    // Winter / Snow Biome Tree Frosting (3D Foliage)
    if (texturesOn && uAlphaMask != 0) {
        float snowBiome = (uAllowRvt == 8 || uAllowRvt == 9) ? 1.0 : 0.0;
        if (snowBiome < 0.99 && uIsWorldScene != 0 && uRvtRotateGrid != 0 && uRvtParams.z > 0.0 && uRvtParams.w > 0.0) {
            vec2 snowUv = (fPosition.xz - uRvtParams.xy) * uRvtParams.zw;
            if (snowUv.x > 0.002 && snowUv.x < 0.998 && snowUv.y > 0.002 && snowUv.y < 0.998) {
                vec4 rvtGround = texture(uRvtMap, snowUv);
                float gMin = min(rvtGround.r, min(rvtGround.g, rvtGround.b));
                float warmChroma = max(rvtGround.r, rvtGround.g) - min(rvtGround.r, rvtGround.g);
                float notWarmSand = smoothstep(-0.07, 0.01, rvtGround.b - rvtGround.r);
                float rvtSnow = smoothstep(0.45, 0.66, gMin) * (1.0 - smoothstep(0.08, 0.18, warmChroma)) * notWarmSand;
                snowBiome = max(snowBiome, rvtSnow);
            }
        }
        if (snowBiome > 0.01) {
            float upSnow = smoothstep(0.08, 0.72, N.y);
            vec3 snowTintLin = vec3(0.76, 0.83, 0.93);
            albedo = mix(albedo, snowTintLin, snowBiome * mix(0.08, 0.78, upSnow));
            diffuseSample = pow(albedo, vec3(1.0 / 2.2));
        }
    }

    vec3 rawSpec = texturesOn ? getSpecular(layer) : vec3(0.25, 0.0, 0.65);
    float matSpec = (uSpecularMaskLayout == 0 || uSpecularMaskLayout == 3 || uSpecularMaskLayout == 4) ? rawSpec.r
                  : (uSpecularMaskLayout == 5) ? rawSpec.b
                  : 0.45;
    float matMetal = (uSpecularMaskLayout == 0) ? rawSpec.g
                   : (uSpecularMaskLayout == 1 || uSpecularMaskLayout == 4) ? rawSpec.b
                   : (uSpecularMaskLayout == 2 || uSpecularMaskLayout == 5) ? rawSpec.r
                   : (uSpecularMaskLayout == 6) ? rawSpec.g
                   : 0.0;
    float matRough = (uSpecularMaskLayout == 1 || uSpecularMaskLayout == 2 || uSpecularMaskLayout == 4 || uSpecularMaskLayout == 5) ? rawSpec.g
                   : (uSpecularMaskLayout == 6) ? rawSpec.r
                   : rawSpec.b;
    float rawMatAo = (uSpecularMaskLayout == 1) ? rawSpec.r : (uSpecularMaskLayout == 2 || uSpecularMaskLayout == 6) ? rawSpec.b : 1.0;
    float matAo = mix(1.0, rawMatAo, clamp(uTextureAoStrength, 0.0, 1.0));
    if (uRoughnessRange.y > uRoughnessRange.x + 0.001) {
        matRough = mix(uRoughnessRange.x, uRoughnessRange.y, matRough);
    }
    if (uPbrOverrides.x >= 0.0) matMetal = clamp(uPbrOverrides.x, 0.0, 1.0);
    if (uPbrOverrides.y >= 0.0) matRough = clamp(uPbrOverrides.y, 0.02, 1.0);
    vec3 specularMasks = vec3(matSpec, matMetal, matRough);

    // uAllowRvt == 3 -> UE5 SingleLayerWater mesh (Lake / River / SwimmingPool / Scrying Pool / Fountain Water):
    if (uAllowRvt == 3 && uViewMode != 2) {
        FragColor = evaluateStaticWaterSurface(fPosition, fNormal, uBaseColorTint, fragCamDist, texturesOn);
        return;
    }

    // Experimental GPU RVT Terrain Blend:
    // uAllowRvt == 1 -> Terrain cliffs/rocks inherit local terrain biome color on upward-facing surfaces
    // uAllowRvt == 2 -> SpawnGrass / NaniteGrass blades inherit lush local biome grass color (never volcanic grey!)
    // uAllowRvt == 5 -> Mossy turtle shell / statue cover blends lush green moss on upward faces
    bool doRockRvt  = (uEnableRvtBlend != 0 && uAllowRvt == 1 && uAlphaMask == 0 && uTranslucent == 0);
    bool doGrassRvt = (uAllowRvt == 2);
    bool doMossTop  = (uAllowRvt == 5 && uAlphaMask == 0 && uTranslucent == 0);
    if ((doRockRvt || doGrassRvt || doMossTop) && uIsWorldScene != 0 && texturesOn) {
        float upFace = doGrassRvt ? 1.0 : doMossTop ? smoothstep(0.24, 0.70, N.y) : smoothstep(0.52, 0.88, N.y) * (1.0 - specularMasks.g);
        if (upFace > 0.01) {
            vec2 np = fPosition.xz * 0.25;
            vec2 ni = floor(np);
            vec2 nf = fract(np);
            vec2 nu = nf * nf * (3.0 - 2.0 * nf);
            float h00 = fract(sin(dot(ni, vec2(127.1, 311.7))) * 43758.5453);
            float h10 = fract(sin(dot(ni + vec2(1.0, 0.0), vec2(127.1, 311.7))) * 43758.5453);
            float h01 = fract(sin(dot(ni + vec2(0.0, 1.0), vec2(127.1, 311.7))) * 43758.5453);
            float h11 = fract(sin(dot(ni + vec2(1.0, 1.0), vec2(127.1, 311.7))) * 43758.5453);
            float smoothN = mix(mix(h00, h10, nu.x), mix(h01, h11, nu.x), nu.y);

            vec3 rvtColor = vec3(0.32, 0.57, 0.18) * mix(0.88, 1.12, smoothN) * max(uRvtGrassBrightness, 0.1);
            bool hasRvtUv = false;
            bool usedBakedRvt = false;
            if (uRvtRotateGrid != 0 && uRvtParams.z > 0.0 && uRvtParams.w > 0.0) {
                vec2 rvtUV = (fPosition.xz - uRvtParams.xy) * uRvtParams.zw;
                if (rvtUV.x > 0.002 && rvtUV.x < 0.998 && rvtUV.y > 0.002 && rvtUV.y < 0.998) {
                    vec4 baked = texture(uRvtMap, rvtUV);
                    if (dot(baked.rgb, vec3(1.0)) > 0.015) {
                        hasRvtUv = true;
                        if (doMossTop && baked.a < 0.35) {
                            rvtColor = vec3(0.32, 0.57, 0.18) * mix(0.88, 1.12, smoothN) * max(uRvtGrassBrightness, 0.1);
                        } else {
                            rvtColor = baked.rgb * mix(0.93, 1.07, smoothN);
                            usedBakedRvt = true;
                        }
                    }
                }
            }

            if (doGrassRvt) {
                rvtColor *= mix(0.78, 1.14, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
            }

            if (!usedBakedRvt) {
                float rvtLuma = dot(rvtColor, vec3(0.299, 0.587, 0.114));
                rvtColor = mix(vec3(rvtLuma), rvtColor, clamp(uRvtTerrainSaturation, 0.0, 2.0));
                rvtColor = clamp(rvtColor * max(uRvtTerrainBrightness, 0.1), 0.0, 1.0);
            } else {
                rvtColor = clamp(rvtColor, 0.0, 1.0);
            }

            if (hasRvtUv || doGrassRvt || doMossTop) {
                float blendAmt = doGrassRvt
                    ? 0.96
                    : doMossTop
                        ? smoothstep(0.26, 0.68, N.y + (smoothN - 0.5) * 0.18) * 0.92
                        : smoothstep(0.50, 0.82, N.y + (smoothN - 0.5) * 0.16) * (1.0 - specularMasks.g);
                diffuseSample = mix(diffuseSample, rvtColor, blendAmt);
                albedo = pow(clamp(diffuseSample, 0.0, 1.0), vec3(2.2));
            }
        }
    }

    // ViewMode 1: Unlit (Albedo)
    if (uViewMode == 1) {
        FragColor = vec4(diffuseSample, 1.0);
        return;
    }

    // ViewMode 3: Wireframe (subtle bright tint)
    if (uViewMode == 3) {
        vec3 wireColor = texturesOn ? mix(diffuseSample, vec3(0.45, 0.78, 1.0), 0.35) : vec3(0.45, 0.78, 1.0);
        FragColor = vec4(wireColor, 1.0);
        return;
    }

    // ViewMode 4: World Normals
    if (uViewMode == 4) {
        FragColor = vec4(normalize(N) * 0.5 + 0.5, 1.0);
        return;
    }

    // ViewMode 5: UV Checker
    if (uViewMode == 5) {
        vec2 uv = fTexCoord * 16.0;
        float checker = mod(floor(uv.x) + floor(uv.y), 2.0);
        vec3 c1 = vec3(0.16, 0.18, 0.22);
        vec3 c2 = vec3(0.75, 0.78, 0.84);
        vec3 uvTint = vec3(fract(fTexCoord.x), fract(fTexCoord.y), 0.35);
        FragColor = vec4(mix(mix(c1, c2, checker), uvTint, 0.35), 1.0);
        return;
    }

    // ViewMode 6: Specular / PBR Masks
    if (uViewMode == 6) {
        FragColor = vec4(specularMasks, 1.0);
        return;
    }

    bool isRockSurface = (uAllowRvt == 1 || uAllowRvt == 4);
    if (uEnableCelShading != 0 && texturesOn) {
        float cLum = max(dot(diffuseSample, vec3(0.299, 0.587, 0.114)), 0.0001);
        float cScaled = cLum * 4.0;
        float qLum = (floor(cScaled) + smoothstep(0.40, 0.60, fract(cScaled))) / 4.0;
        vec3 qCol = (diffuseSample / cLum) * mix(cLum, qLum, 0.80);
        float qL = dot(qCol, vec3(0.299, 0.587, 0.114));
        diffuseSample = clamp(mix(vec3(qL), qCol, 1.12), 0.0, 1.0);
        albedo = pow(diffuseSample, vec3(2.2));
    }

    float specularStrength = isRockSurface ? min(specularMasks.r, 0.22) : specularMasks.r;
    float metallic = isRockSurface ? 0.0 : specularMasks.g;
    // Clamp non-metallic minimum roughness to 0.18 (and 0.80 on matte rocks/cliffs so stones never look glossy/plastic!)
    float minRough = isRockSurface ? 0.80 : mix(0.18, 0.06, metallic);
    float roughness = clamp(specularMasks.b, minRough, 0.98);

    vec3 V = normalize(fCameraPosition - fPosition);
    float skinSssMask = -1.0;
    float hairMaskR = 0.0;
    if (uHasMatMask != 0 && uShadingModel != 6 && texturesOn) {
        vec3 maskM = sampleTexture(matMask0);
        if (uShadingModel == 2) {
            hairMaskR = maskM.r;
            // M_FN_Character_Hair_MASTER packs non-AO masks in M.r (0.0 on hair roots/mid, ~0.95 on hats/caps);
            // multiplying albedo *= maskM.r crushes hair to black & shifts color, while cavOverlay blows out bright caps.
            // Keep only subtle curl/seam fold depth from M.g and leave M.b excluded from skin SSS.
            albedo *= mix(1.0, mix(0.86, 1.0, maskM.g), clamp(uTextureAoStrength, 0.0, 1.0) * 0.42);
            // Remove artificial sRGB lift on dark hair: real cooked UE5 Hair diffuse + uncrushed diffuse energy
            // (fixed SRM.b metallic crush) gives true espresso/black base tones while keeping silky anisotropic sheen.
            vec3 hairSrgb = pow(max(albedo, vec3(0.0)), vec3(1.0 / 2.2));
            float hairMaxCh = max(hairSrgb.r, max(hairSrgb.g, hairSrgb.b));
            float hairSat = (hairMaxCh > 0.001) ? ((hairMaxCh - min(hairSrgb.r, min(hairSrgb.g, hairSrgb.b))) / hairMaxCh) : 0.0;
            float isNotCap = 1.0 - smoothstep(0.70, 0.82, roughness);
            float darkHairGate = (1.0 - smoothstep(0.18, 0.34, hairMaxCh)) * (1.0 - smoothstep(0.45, 0.78, hairSat)) * isNotCap;
            vec3 tunedHairSrgb = mix(hairSrgb, hairSrgb * 0.82, darkHairGate);
            albedo = clamp(pow(clamp(tunedHairSrgb, 0.0, 1.0), vec3(2.2)), vec3(0.0), vec3(1.0));
        } else {
            // FPv4 Material Build: M.r = AO, M.g = Cavity, M.b = Skin/SSS Mask
            albedo *= mix(1.0, maskM.r, clamp(uTextureAoStrength, 0.0, 1.0));
            vec3 cavOverlay = mix(2.0 * albedo * maskM.g, 1.0 - 2.0 * (1.0 - albedo) * (1.0 - maskM.g), step(vec3(0.5), albedo));
            albedo = mix(albedo, clamp(cavOverlay, 0.0, 1.0), clamp(uCavityStrength, 0.0, 1.0));
            if (uSkinColor.w > 0.001 && maskM.b > 0.005 && uSkinBoostStrength > 0.001) {
                // Respect the real cooked UE5 Skin Boost Color (e.g. Ruby Body = 0.52,0.36,0.33) so body & midriff match the head naturally!
                vec3 skinTint = clamp(uSkinColor.rgb, vec3(0.42, 0.28, 0.24), vec3(1.12));
                vec3 skinWarm = albedo * mix(vec3(1.0), skinTint, 0.62) * vec3(1.04, 0.95, 0.86);
                float skinBlend = clamp(maskM.b * clamp(uSkinBoostStrength, 0.0, 1.0) * 0.72, 0.0, 0.82);
                albedo = mix(albedo, clamp(skinWarm, 0.0, 1.0), skinBlend);
            }
            skinSssMask = clamp(maskM.b, 0.0, 1.0);
        }
    }
    vec3 V_horizontal = normalize(vec3(V.x, 0.0, V.z) + vec3(0.0001, 0.0, 0.0));
    vec3 cameraRight = normalize(cross(V_horizontal, vec3(0.0, 1.0, 0.0)));
    vec3 cameraUp = vec3(0.0, 1.0, 0.0);

    // Lock key light direction strictly to ShadowMap.SunDirection (broadcast via AtmosphereUbo) across ALL scenes
    // (Worlds, Lobbies, AND standalone Asset Viewer) so cast shadows, contact shadows & PBR highlights match 1:1!
    vec3 L_key = getAtmosphereSunDir();
    vec3 L_fill = (uIsWorldScene != 0)
        ? normalize(vec3(-0.65, 0.42, -0.55))
        : ((L_key.x < 0.0) ? normalize(vec3(0.62, 0.35, -0.55)) : normalize(vec3(-0.62, 0.35, -0.55)));
    vec3 L_rim = normalize(-V_horizontal * 0.75 + cameraUp * 0.65);

    vec3 keyColor = (uIsWorldScene != 0)
        ? getAtmosphereKeyColorLinear()
        : ((uCustomEnvActive != 0) ? uCustomEnvKeyColor : vec3(1.00, 0.99, 0.97) * 1.92);
    vec3 fillColor = (uIsWorldScene != 0)
        ? getAtmosphereFillColorLinear()
        : ((uCustomEnvActive != 0) ? uCustomEnvFillColor : vec3(0.84, 0.89, 0.97) * 0.68);
    vec3 rimColor = (uIsWorldScene != 0)
        ? mix(vec3(0.82, 0.91, 1.00), uAtmSunColor.rgb, 0.32) * mix(1.40, 0.65, getAtmosphereNightFactor())
        : ((uCustomEnvActive != 0) ? uCustomEnvRimColor : vec3(0.86, 0.92, 1.00) * 0.78);

    bool isFoliage = (uAlphaMask != 0);
    float isSkinFactor = (!isFoliage && !isRockSurface && skinSssMask > 0.05) ? clamp(skinSssMask, 0.0, 1.0) : 0.0;
    // Protect classic baked-eye/teeth sclera AND brown iris (uShadingModel == 1 non-skin) from icy cyan tint & plastic glare
    float diffMaxC = max(diffuseSample.r, max(diffuseSample.g, diffuseSample.b));
    float diffMinC = min(diffuseSample.r, min(diffuseSample.g, diffuseSample.b));
    float diffSat = (diffMaxC > 0.01) ? ((diffMaxC - diffMinC) / diffMaxC) : 0.0;
    float isClassicSclera = (uIsWorldScene == 0 && uShadingModel == 1 && isSkinFactor < 0.08)
        ? smoothstep(0.45, 0.72, diffuseLum) * (1.0 - smoothstep(0.14, 0.30, diffSat))
        : 0.0;
    float isClassicEyeGloss = (uIsWorldScene == 0 && uShadingModel == 1 && isSkinFactor < 0.08)
        ? max(isClassicSclera, 1.0 - smoothstep(0.26, 0.38, roughness))
        : 0.0;
    if (isClassicSclera > 0.01) {
        keyColor = mix(keyColor, vec3(dot(keyColor, vec3(0.299, 0.587, 0.114))) * 0.96, isClassicSclera * 0.82);
        fillColor = mix(fillColor, vec3(dot(fillColor, vec3(0.299, 0.587, 0.114))) * 0.82, isClassicSclera * 0.85);
        rimColor = mix(rimColor, vec3(dot(rimColor, vec3(0.299, 0.587, 0.114))) * 0.55, isClassicSclera * 0.85);
    }
    // Keep human skin naturally warm-peach under cool moonlight instead of letting blue channel surpass red!
    if (uIsWorldScene == 0 && isSkinFactor > 0.05) {
        keyColor *= mix(vec3(1.0), vec3(1.05, 0.99, 0.84), isSkinFactor);
        fillColor *= mix(vec3(1.0), vec3(0.95, 0.90, 0.72), isSkinFactor);
    }
    if (isSkinFactor > 0.05 && diffuseLum < 0.65) {
        // Gentle 1.08x face/skin lift for classic darker skin heads (e.g. Ruby) without blowing out bright skin
        albedo = min(albedo * mix(1.0, 1.08, isSkinFactor * (1.0 - smoothstep(0.32, 0.65, diffuseLum))), vec3(1.0));
    }
    bool isMatteSurface = isRockSurface || (roughness > 0.62 && metallic < 0.15);

    // Real human skin PBR calibration (UE5 SS_HeroSkin_02 Roughness0 = 0.8, IOR = 1.40 -> F0 = 0.028):
    // SkinSoftness (0..1) gently blends sharp sculpted normal-map ridges toward the smooth geometric normal
    // and widens velvet/pore roughness so faces & skin read soft and organic instead of plasticky clay!
    float skinSoft = clamp(uSkinSoftness, 0.0, 1.0);
    // Detect lipstick on human head materials (uShadingModel == 1, excluding cheek blush) for softer berry-rose hue & subtle gloss
    float isLip = (uIsWorldScene == 0 && uShadingModel == 1)
        ? smoothstep(1.45, 1.92, diffuseSample.r / max(diffuseSample.g, 0.01))
          * smoothstep(1.18, 1.48, diffuseSample.r / max(diffuseSample.b, 0.01))
          * smoothstep(0.10, 0.24, diffuseSample.r)
          * (1.0 - smoothstep(0.60, 0.76, diffuseLum))
        : 0.0;
    if (isLip > 0.01) {
        // Keep exact C6 lip luminance & gently desaturate to 0.75x (no darkening!)
        float lipLum = dot(albedo, vec3(0.2126, 0.7152, 0.0722));
        albedo = mix(albedo, mix(vec3(lipLum), albedo, 0.75), isLip);
    }
    if (isSkinFactor > 0.05 && skinSoft > 0.005) {
        vec3 Ng_skin = normalize(fNormal);
        if (!isFrontFace) Ng_skin = -Ng_skin;
        N = normalize(mix(N, Ng_skin, skinSoft * 0.18 * isSkinFactor));
    }
    float targetSkinMinR = mix(0.36, 0.50, skinSoft);
    float effRoughness = mix(roughness, clamp(max(roughness, targetSkinMinR) * mix(0.95, 1.03, skinSoft), targetSkinMinR, 0.78), isSkinFactor * 0.84);
    float effSpec = mix(specularStrength, min(specularStrength, mix(0.54, 0.42, skinSoft)), isSkinFactor * 0.86);
    if (isLip > 0.01) {
        effRoughness = mix(effRoughness, 0.24, isLip);
        effSpec = mix(effSpec, 0.65, isLip);
    }
    bool isHairPre = (uShadingModel == 2) && !isFoliage && !isRockSurface;
    // On Hair shading models, ClearCoatWeight/Roughness carry cooked Hair_Anisotropy_Max & Hair_Metallic.
    // On classic M_FN_Character_Hair_MASTER (hairAniso <= 0.01), isolate hats/caps packed in the same atlas via M.r & roughness.
    float hairAniso = isHairPre ? clamp(uPbrOverrides.z, 0.0, 1.0) : 0.0;
    float hairMetalParam = isHairPre ? clamp(uPbrOverrides.w, 0.0, 1.0) : 0.0;
    float capInHairMask = (isHairPre && hairAniso <= 0.01)
        ? ((uHasMatMask != 0 && texturesOn)
            ? smoothstep(0.60, 0.88, hairMaskR) * smoothstep(0.68, 0.80, roughness)
            : smoothstep(0.76, 0.84, roughness))
        : 0.0;
    // In UE5 Hair BSDF, Hair_Metallic / SRM.b tints & boosts anisotropic hair sheen; it does NOT kill diffuse energy!
    float effMetallic = isHairPre ? mix(0.0, metallic, capInHairMask) : metallic;
    float NdotV = max(dot(N, V), 0.001);
    float hairDielectricF0 = mix(mix(0.020, 0.032, hairAniso), 0.04 * max(effSpec * 2.0, 0.35), capInHairMask);
    vec3 dielectricF0 = vec3(mix(isHairPre ? hairDielectricF0 : 0.04 * max(effSpec * 2.0, 0.35), 0.028, isSkinFactor));
    vec3 F0 = mix(dielectricF0, albedo, effMetallic);
    roughness = effRoughness;

    vec3 H_key = normalize(V + L_key);
    float NdotL_key_raw = dot(N, L_key);
    float NdotL_key = max(NdotL_key_raw, 0.0);
    // Evaluate shadows cleanly without snapping indirect fill/rim/env across NdotL=0.001 or -0.35!
    // (Snapping needsShadow caused razor-sharp sliced dark bands across backs, cheeks, necks & cars.)
    bool evalShadow = (uEnableShadows != 0) && (uIsWorldScene == 0 || fragCamDist < uShadowFarDist);
    bool queryShadow = evalShadow && (uIsWorldScene == 0 || NdotL_key_raw > -0.35);
    // Bias shadows along the smooth geometric normal (NOT perturbed normal-map N) to eliminate jagged fur/tuft self-shadow acne!
    vec3 Ng_shadow = normalize(fNormal);
    if (!isFrontFace) Ng_shadow = -Ng_shadow;
    float shadowVisibility = queryShadow ? calcShadow(fPosition, Ng_shadow, L_key, fragCamDist) : 1.0;
    float indirectShadowVis = mix(1.0, shadowVisibility, smoothstep(-0.22, 0.16, NdotL_key_raw));
    float shadowLiftMul = getShadowLiftScale();

    float hemiMix = N.y * 0.5 + 0.5;
    float caveCeiling = (uIsWorldScene != 0 && uEnableShadows != 0 && !isFoliage)
        ? (1.0 - shadowVisibility) * smoothstep(0.40, -0.35, N.y)
        : 0.0;
    float caveWall = (uIsWorldScene != 0 && uEnableShadows != 0 && !isFoliage)
        ? (1.0 - shadowVisibility) * smoothstep(0.35, 0.0, NdotL_key) * (isRockSurface ? 0.22 : 0.24)
        : 0.0;
    float caveOcc = mix(1.0, 0.54, clamp(caveCeiling * 0.72 + caveWall, 0.0, 1.0));
    vec3 skyAmbient = ((uIsWorldScene != 0)
        ? getAtmosphereSkyAmbientLinear()
        : ((uCustomEnvActive != 0) ? mix(uCustomEnvSkyTop, uCustomEnvSkyHorizon, 0.55) * 0.82 : vec3(0.45, 0.49, 0.55))) * caveOcc;
    vec3 groundAmbient = ((uIsWorldScene != 0)
        ? getAtmosphereGroundAmbientLinear()
        : ((uCustomEnvActive != 0) ? uCustomEnvGroundBounce * 0.85 : vec3(0.28, 0.30, 0.34))) * mix(1.0, 0.65, clamp(caveCeiling + caveWall, 0.0, 1.0));
    vec3 R = reflect(-V, N);
    float envSpecMix = R.y * 0.5 + 0.5;
    vec3 envTop = (uIsWorldScene != 0) ? pow(clamp(uAtmSkyHorizon.rgb, vec3(0.0), vec3(1.2)), vec3(2.2)) * 0.95 : vec3(0.55, 0.65, 0.80);
    vec3 envReflect = (uIsWorldScene == 0)
        ? sampleStudioEnv(R, roughness)
        : mix(groundAmbient * 0.75, envTop, envSpecMix) * mix(1.0, 0.35, caveCeiling);

    float lightScale = max(uLightIntensity, 0.05);
    vec3 color;
    bool isDedicatedToon = (uShadingModel == 6 && uEnableCelShading == 0);
    if (uEnableCelShading != 0 || uShadingModel == 6) {
        if (isDedicatedToon) {
            // Authentic UE5 anime / cel-shaded character shading (M_MASTER_AnimeShading & M_AnimeShader_2023):
            // computed in display-calibrated sRGB space and converted once via atmHdrFromLegacySrgb so white hoodies,
            // sailor collars & peach anime skin match Fortnite.GG 1:1 with ZERO blowout or radioactive bloom!
            float toonDark = clamp(uPbrOverrides.x, 0.35, 0.88);
            float toonRimParam = clamp(uPbrOverrides.y, 0.25, 1.50);
            float hasShadedMap = uPbrOverrides.z;
            float toonUseSpec = uPbrOverrides.w;
            float toonContrast = getToonShadowContrast();

            float toonNdl = NdotL_key * mix(0.32, 1.0, shadowVisibility);
            float toonLit = smoothstep(0.08, 0.15, toonNdl);

            vec3 litSrgb = clamp(diffuseSample, vec3(0.0), vec3(1.0));
            // Subtle normalized environment tint (keeps anime palette faithful to source art even in blue/lavender night lobbies!)
            vec3 keyTintNorm = keyColor / max(dot(keyColor, vec3(0.2126, 0.7152, 0.0722)), 0.05);
            keyTintNorm = clamp(keyTintNorm, vec3(0.78), vec3(1.24));
            float envTintAmt = (uCustomEnvActive != 0) ? 0.10 : 0.05;
            vec3 litColSrgb = litSrgb * mix(vec3(1.0), keyTintNorm, envTintAmt) * mix(1.0, clamp(lightScale, 0.45, 1.25), 0.25);

            vec3 shadedColSrgb;
            if (hasShadedMap > 0.5 && uHasMatMask != 0 && texturesOn) {
                vec3 rawSh = clamp(texture(matMask0, fTexCoord).rgb * layerTint, vec3(0.0), vec3(1.0));
                shadedColSrgb = rawSh * mix(vec3(1.0), mix(vec3(0.92, 0.94, 1.02), keyTintNorm, 0.20), envTintAmt);
                shadedColSrgb = mix(litColSrgb, shadedColSrgb, clamp(toonContrast, 0.0, 1.5));
            } else {
                // Hue-aware anime shadow shift: soft rosy-neutral on fair skin, cool slate-blue on dark/neutral garments
                float warmSkinLike = smoothstep(0.06, 0.22, litSrgb.r - litSrgb.b) * smoothstep(0.45, 0.75, litSrgb.r);
                vec3 shadeTint = mix(vec3(0.85, 0.90, 1.02), vec3(0.99, 0.90, 0.92), warmSkinLike);
                if (uCustomEnvActive != 0) {
                    vec3 fillTintNorm = clamp(fillColor / max(dot(fillColor, vec3(0.2126, 0.7152, 0.0722)), 0.05), vec3(0.75), vec3(1.25));
                    shadeTint = mix(shadeTint, fillTintNorm, mix(0.20, 0.06, warmSkinLike));
                }
                float effDark = clamp(mix(1.0, toonDark, toonContrast), 0.32, 0.92);
                // Keep dark navy/black fabric readable in shadow instead of crushing to solid #000!
                float darkLift = mix(effDark, min(effDark + 0.16, 0.90), 1.0 - smoothstep(0.08, 0.32, diffuseLum));
                shadedColSrgb = litSrgb * shadeTint * darkLift;
            }

            vec3 toonSrgb = mix(shadedColSrgb, litColSrgb, toonLit);

            // Clean two-tone anime rim highlight (cool sky rim on shadow edge + subtle warm key rim on lit edge)
            if (uEnableRimLight != 0 && uRimLightStrength > 0.001) {
                float rimStep = smoothstep(0.74, 0.85, 1.0 - NdotV);
                float coolRimSide = smoothstep(-0.15, 0.35, dot(N, L_rim));
                float warmRimSide = smoothstep(0.15, 0.55, NdotL_key);
                vec3 coolRimCol = (uCustomEnvActive != 0)
                    ? clamp(rimColor / max(dot(rimColor, vec3(0.2126, 0.7152, 0.0722)), 0.05), vec3(0.6), vec3(1.4)) * vec3(0.55, 0.82, 1.00)
                    : vec3(0.66, 0.80, 0.98);
                vec3 warmRimCol = vec3(1.00, 0.90, 0.74);
                float rimAmt = 0.16 * toonRimParam * clamp(uRimLightStrength, 0.0, 1.5);
                toonSrgb += coolRimCol * (rimStep * coolRimSide * rimAmt * 0.85);
                toonSrgb += warmRimCol * (rimStep * warmRimSide * rimAmt * 0.45 * toonLit);
            }

            // Crisp cel specular accent (hair arcs / shiny belts / glossy accessories) without wet plastic sheen
            if (toonUseSpec > 0.5 && toonLit > 0.5) {
                float toonSpec = smoothstep(0.90, 0.94, max(dot(N, H_key), 0.0)) * (1.0 - smoothstep(0.55, 0.85, diffuseLum));
                toonSrgb += vec3(0.22) * toonSpec * clamp(uRimLightStrength + 0.35, 0.0, 1.2);
            }

            // Scale uniformly in sRGB BEFORE atmInverseAcesFilm so bright pale anime skin NEVER shifts orange
            // under the convex ACES inverse curve! 0.885 sRGB -> ~0.84 linear HDR (zero diffuse bloom halo, exact hue!).
            float toonPeakSrgb = max(toonSrgb.r, max(toonSrgb.g, toonSrgb.b));
            vec3 safeToonSrgb = (isHdrPipelineActive() && toonPeakSrgb > 0.885)
                ? (toonSrgb * (0.885 / toonPeakSrgb))
                : clamp(toonSrgb, vec3(0.0), vec3(0.95));
            color = atmHdrFromLegacySrgb(clamp(safeToonSrgb, vec3(0.0), vec3(0.95)));
        } else {
            float celLit = NdotL_key * mix(0.20, 1.0, shadowVisibility);
            float band1 = smoothstep(0.08, 0.15, celLit);
            float band2 = smoothstep(0.46, 0.54, celLit);
            float toon = mix(0.25, mix(0.68, 1.06, band2), band1);
            vec3 shadowTint = mix(vec3(0.76, 0.84, 1.05), vec3(1.03, 0.99, 0.93), band1);
            float celSpecDot = max(dot(N, H_key), 0.0);
            float celSpec = smoothstep(0.88, 0.93, celSpecDot) * (1.0 - roughness) * ((isFoliage || isRockSurface || isMatteSurface) ? 0.04 : 0.45) * shadowVisibility;
            float celRim = (uEnableRimLight != 0 && uRimLightStrength > 0.001 && !isRockSurface && !isMatteSurface)
                ? smoothstep(0.78, 0.90, 1.0 - NdotV) * smoothstep(0.20, 0.55, NdotL_key) * (1.0 - roughness) * (isFoliage ? 0.08 : 0.16) * uRimLightStrength
                : 0.0;
            vec3 celAmbient = mix(groundAmbient, skyAmbient, hemiMix) * albedo * 0.76 * matAo;
            color = (celAmbient + (albedo / PI) * keyColor * toon * shadowTint * 0.92 + vec3(celSpec + celRim) * keyColor * 0.35) * lightScale;
        }
    } else if (uIsUnlit != 0) {
        color = albedo;
    } else {
        float NDF_key = DistributionGGX(N, H_key, roughness);
        float G_key = GeometrySmith(N, V, L_key, roughness);
        vec3 F_key = fresnelSchlick(max(dot(H_key, V), 0.0), F0);
        vec3 kD_key = (vec3(1.0) - F_key) * (1.0 - effMetallic);
        vec3 spec_key = (NDF_key * G_key * F_key) / (4.0 * NdotV * NdotL_key + 0.0001);
        // V1 selected: clean single-lobe GGX PBR on skin & cloth (plus subtle lip-gloss highlight strictly on lips)
        if (isLip > 0.01) {
            float lipSpec = (DistributionGGX(N, H_key, 0.22) * GeometrySmith(N, V, L_key, 0.22)) / (4.0 * NdotV * NdotL_key + 0.0001);
            vec3 F_lip = fresnelSchlick(max(dot(H_key, V), 0.0), vec3(0.044));
            spec_key += vec3(lipSpec) * F_lip * (0.28 * isLip);
        }
        bool isHairModel = (uShadingModel == 2) && !isFoliage && !isRockSurface;
        bool isClothModel = (uShadingModel == 3) && !isFoliage && !isRockSurface;
        bool isEyeModel = (uShadingModel == 4) && !isEyes2023Lash && !isFoliage && !isRockSurface;
        bool charGlossOn = (uEnableCharGloss != 0) || (uIsWorldScene != 0 && uShadingModel == 0 && uHasMatMask == 0);
        if (isClassicEyeGloss > 0.01) {
            spec_key *= mix(1.0, 0.20, isClassicEyeGloss);
        }
        else if (isHairModel) {
            if (!charGlossOn) {
                spec_key *= 0.03;
            } else {
                // Classic matte hair (hairAniso=0) gets gentle silky sheen; caps in classic hair atlases get subtle fabric specular.
                float hairSpecMul = mix(0.050, 0.062, hairAniso);
                spec_key *= mix(hairSpecMul, 1.45, capInHairMask);
                if (capInHairMask > 0.01) {
                    float capSatinR = clamp(roughness * 0.66, 0.42, 0.62);
                    float capSpec2 = (DistributionGGX(N, H_key, capSatinR) * GeometrySmith(N, V, L_key, capSatinR)) / (4.0 * NdotV * NdotL_key + 0.0001);
                    vec3 F_cap = fresnelSchlick(max(dot(H_key, V), 0.0), vec3(0.042));
                    spec_key += vec3(capSpec2) * F_cap * (0.34 * capInHairMask);
                }
            }
        }
        else if (isFoliage) spec_key *= 0.25;
        else if (!charGlossOn && !isEyeModel && !isRockSurface) {
            spec_key *= 0.14;
        }
        else if (!isRockSurface && isSkinFactor <= 0.05 && !isClothModel) {
            // V1 selected: no extra cloth specular ribbon on lobby characters (non-lobby world gloss preserved)
            bool isCharMat = (uIsWorldScene == 0 && uHasMatMask != 0 && uIsPlanarReflective == 0);
            if (!isCharMat) {
                float glossGate = 1.0 - smoothstep(0.42, 0.68, roughness);
                if (glossGate > 0.01) {
                    float satinR = clamp(roughness * 0.72, 0.18, 0.48);
                    float satinSpec = (DistributionGGX(N, H_key, satinR) * GeometrySmith(N, V, L_key, satinR)) / (4.0 * NdotV * NdotL_key + 0.0001);
                    vec3 F_satin = fresnelSchlick(max(dot(H_key, V), 0.0), max(F0, vec3(0.040)));
                    spec_key += vec3(satinSpec) * F_satin * (0.08 * glossGate);
                }
            }
        }

        vec3 sssContribution = vec3(0.0);
        if (uEnableSubsurface != 0 && texturesOn) {
            float sssMask;
            if (skinSssMask >= 0.0 && !isFoliage) {
                // Full living skin scatter across cheeks, torso, limbs (only suppress metallic/pure-white glare!)
                sssMask = skinSssMask * (1.0 - metallic) * clamp(1.18 - diffuseLum * 0.50, 0.38, 1.0);
            } else if (isFoliage) {
                float warmth = clamp((albedo.r - albedo.b) * 1.8 + 0.15, 0.0, 1.0);
                sssMask = (1.0 - metallic) * mix(0.25, 1.0, warmth);
            } else {
                // Non-skin materials (clothes, plastic, hair, snow) get subtle warmth-gated scatter so fabrics feel soft, not waxy!
                sssMask = 0.0;
            }
            sssContribution = evaluateSkinSSS(
                NdotL_key_raw, NdotL_key, N, V, L_key, albedo, keyColor,
                sssMask, shadowVisibility, clamp(uSubsurfaceStrength, 0.0, 2.0), skinSoft, isFoliage);
        }

        float baseKeyFloor = (uIsWorldScene == 0)
            ? ((uCustomEnvActive != 0) ? clamp(uCustomShadowLift, 0.08, 0.45) : 0.24)
            : ((isFoliage || isRockSurface) ? 0.38 : 0.20);
        float keyShadowFloor = clamp(baseKeyFloor * shadowLiftMul, 0.04, 0.90);
        // Apply per-channel SSS directly (NOT crushed down by keyShadowFloor!) so skin terminators stay warm & alive!
        vec3 Lo_key = ((kD_key * albedo / PI) * keyColor * NdotL_key + spec_key * keyColor * NdotL_key) * mix(keyShadowFloor, 1.0, shadowVisibility)
                    + sssContribution;

        // Subtle velvet peach-fuzz (skin), dedicated MSM_Cloth/Fur microfiber sheen, and matte cotton/fleece grazing sheen
        vec3 Lo_sheen = vec3(0.0);
        if (!isFoliage && !isRockSurface && metallic < 0.25) {
            if (isClothModel) {
                Lo_sheen = evaluateClothSheen(NdotV, NdotL_key_raw, albedo, keyColor, roughness, shadowVisibility, matAo, 0.24);
            } else if (uIsWorldScene == 0 && uHasMatMask != 0) {
                if (isSkinFactor > 0.05) {
                    vec3 skinSheenLight = mix(keyColor, skyAmbient * 1.45 + keyColor * 0.45, 0.35);
                    Lo_sheen = evaluateVelvetSheen(NdotV, NdotL_key_raw, mix(vec3(0.98, 0.80, 0.72), albedo, 0.40), mix(0.10, 0.22, skinSoft) * isSkinFactor) * skinSheenLight * mix(0.35, 1.0, shadowVisibility);
                } else if (roughness > 0.42 && !isHairModel && !isEyeModel && uIsPlanarReflective == 0) {
                    vec3 clothSheenTint = mix(albedo, vec3(0.92, 0.94, 1.00), 0.34);
                    vec3 clothSheenLight = mix(keyColor, skyAmbient * 1.45 + keyColor * 0.48, 0.46);
                    Lo_sheen = evaluateVelvetSheen(NdotV, NdotL_key_raw, clothSheenTint, 0.38 * smoothstep(0.42, 0.78, roughness)) * clothSheenLight * mix(0.28, 1.0, shadowVisibility);
                }
            }
        }

        vec3 H_fill = normalize(V + L_fill);
        float NdotL_fill = max(dot(N, L_fill), 0.0);
        float NDF_fill = DistributionGGX(N, H_fill, roughness);
        float G_fill = GeometrySmith(N, V, L_fill, roughness);
        vec3 F_fill = fresnelSchlick(max(dot(H_fill, V), 0.0), F0);
        vec3 spec_fill = (NDF_fill * G_fill * F_fill) / (4.0 * NdotV * NdotL_fill + 0.0001);
        if (isHairModel) spec_fill *= charGlossOn ? mix(mix(0.055, 0.08, hairAniso), 0.90, capInHairMask) : 0.03;
        else if (isFoliage) spec_fill *= 0.20;
        vec3 Lo_fill = ((vec3(1.0) - F_fill) * (1.0 - effMetallic) * albedo / PI + spec_fill * 0.35) * fillColor * NdotL_fill;
        Lo_fill *= (uIsWorldScene == 0)
            ? mix(clamp(0.34 * shadowLiftMul, 0.10, 0.95), 1.0, indirectShadowVis) * mix(0.36, 1.0, matAo)
            : mix(1.0, 0.58, clamp(caveCeiling * 0.72 + caveWall, 0.0, 1.0));

        vec3 Lo_rim = vec3(0.0);
        if (uEnableRimLight != 0 && uRimLightStrength > 0.001) {
            float fresnelRim = pow(clamp(1.0 - NdotV, 0.0, 1.0), (uIsWorldScene == 0 && isSkinFactor <= 0.05) ? 2.6 : 3.1);
            float rimFacing = max(dot(N, L_rim) * 0.5 + 0.5, 0.0);
            float roughDamp = pow(clamp(1.0 - roughness, 0.0, 1.0), 1.25);
            float hairSurfaceAtten = mix(mix(0.14, 0.26, hairAniso), 0.52, capInHairMask);
            float surfaceAtten = isFoliage ? 0.14 : (isRockSurface ? 0.16 : (isHairModel ? hairSurfaceAtten : (isEyeModel ? 0.08 : mix(uIsWorldScene != 0 ? 0.68 : 0.86, 0.34, isSkinFactor))));
            float roughRim = (uIsWorldScene != 0) ? mix(0.14, 0.90, roughDamp) : mix(0.38, 0.90, roughDamp);
            float rimShadowGate = (uIsWorldScene == 0)
                ? mix(clamp(0.22 * shadowLiftMul, 0.08, 0.95), 1.0, indirectShadowVis)
                : mix(0.19, 1.0, indirectShadowVis);
            // Keep shadowed hair clean while separating matte dark gloves/sleeves/shoulders cleanly against cool lobby backdrops!
            Lo_rim = rimColor * uRimLightStrength * fresnelRim * rimFacing * roughRim * mix(vec3(1.0), albedo, (uIsWorldScene == 0) ? 0.14 : 0.26) * surfaceAtten * (isHairModel ? mix(clamp(0.19 * shadowLiftMul, 0.06, 0.95), 1.0, indirectShadowVis) : rimShadowGate) * mix(0.55, 1.0, matAo);
        }

        vec3 envDiffuse = mix(groundAmbient, skyAmbient, hemiMix) * albedo * (1.0 - effMetallic * 0.7) * matAo;
        if (isClassicSclera > 0.01) {
            float skyL = dot(envDiffuse, vec3(0.299, 0.587, 0.114));
            envDiffuse = mix(envDiffuse, vec3(skyL * 1.08), isClassicSclera * 0.85);
        }
        vec3 F_env = isHairModel
            ? mix(fresnelSchlickRoughness(NdotV, F0, roughness) * (1.0 - roughness * 0.82), EnvBRDFApprox(F0, roughness, NdotV), capInHairMask)
            : ((isRockSurface || isFoliage) ? (fresnelSchlickRoughness(NdotV, F0, roughness) * (1.0 - roughness * 0.82)) : EnvBRDFApprox(F0, roughness, NdotV));
        float hairEnvScale = charGlossOn ? mix(mix(0.082, 0.095, hairAniso), 0.30, capInHairMask) : 0.03;
        float baseCharEnvScale = isEyeModel
            ? 0.14
            : (charGlossOn
                ? mix((uIsWorldScene == 0 ? mix(0.41, 1.04, effMetallic) : mix(0.36, 0.79, effMetallic)), 0.18, isSkinFactor)
                : 0.10);
        if (isClassicEyeGloss > 0.01) baseCharEnvScale = mix(baseCharEnvScale, 0.06, isClassicEyeGloss);
        float envSpecScale = isFoliage ? 0.10 : (isRockSurface ? 0.08 : (isHairModel ? hairEnvScale : (isClothModel ? (charGlossOn ? 0.24 : 0.08) : baseCharEnvScale)));
        // Keep vertical beveled outer skirts of metallic lobby pedestals shaded & crisp instead of blowing out white!
        if (uIsPlanarReflective != 0 && uTranslucent == 0) {
            envSpecScale *= mix(0.28, 0.62, smoothstep(0.68, 0.96, clamp(N.y, 0.0, 1.0)));
        }
        bool useNeutralEyeEnv = isEyeModel || (isClassicEyeGloss > 0.45);
        vec3 eyeSafeEnv = useNeutralEyeEnv ? vec3(dot(envReflect, vec3(0.299, 0.587, 0.114)) * 0.36 + 0.04) : envReflect;
        vec3 envSpecular = eyeSafeEnv * F_env * envSpecScale * mix(0.46, 1.0, matAo);
        if (uIsWorldScene == 0) {
            envDiffuse *= mix(clamp(0.48 * shadowLiftMul, 0.16, 0.98), 1.0, indirectShadowVis);
            envSpecular *= mix(clamp(0.28 * shadowLiftMul, 0.08, 0.95), 1.0, indirectShadowVis);
        }

        vec3 Lo_hair = vec3(0.0);
        if (isHairModel && charGlossOn && capInHairMask < 0.99) {
            vec3 strandDir = resolveHairStrandDirection(N, fTangent, fBitangentSign);
            Lo_hair = evaluateHairAnisotropic(N, strandDir, V, L_key, H_key, albedo, keyColor, roughness, NdotL_key_raw, shadowVisibility, matAo, hairAniso, hairMetalParam) * (1.0 - capInHairMask);
        }

        vec3 clearCoatLobe = vec3(0.0);
        float effCoatWeight = isEyeModel ? clamp(uPbrOverrides.z, 0.14, 0.24) : (charGlossOn ? uPbrOverrides.z : 0.0);
        float effCoatRough = isEyeModel ? max(uPbrOverrides.w, 0.09) : uPbrOverrides.w;
        if (effCoatWeight > 0.01 && !isFoliage && !isRockSurface && !isHairModel) {
            vec3 rawCoatEnv = (uIsWorldScene == 0) ? sampleStudioEnv(R, clamp(effCoatRough, 0.03, 0.65)) : envReflect;
            // Balanced neutral reflection + crisp catchlight on human & companion eyes (between flat matte & glassy blue!)
            vec3 coatEnv = isEyeModel ? vec3(dot(rawCoatEnv, vec3(0.299, 0.587, 0.114)) * 0.26) : rawCoatEnv;
            vec3 coatKeyCol = isEyeModel ? vec3(dot(keyColor, vec3(0.333)) * 0.85) : keyColor;
            vec3 coatFillCol = isEyeModel ? vec3(dot(fillColor, vec3(0.333)) * 0.22) : fillColor;
            clearCoatLobe = computeClearCoatLobe(N, V, L_key, H_key, L_fill, H_fill,
                coatKeyCol, coatFillCol, coatEnv, NdotV, NdotL_key, NdotL_fill, shadowVisibility, effCoatWeight, effCoatRough);
        }
        vec3 Lo_local = (uLobbyLightCount > 0)
            ? evaluateLobbyLocalLights(fPosition, N, V, albedo, F0, roughness, effMetallic, NdotV, uLobbyLightCount, uLobbyLightPosRad, uLobbyLightColInt, uLobbyLightDirCone)
            : vec3(0.0);
        color = (envDiffuse + envSpecular + clearCoatLobe + Lo_key + Lo_hair + Lo_sheen + Lo_fill + Lo_rim + Lo_local) * lightScale;
    }

    if (texturesOn && (uHasEmissive != 0 || (uIsUnlit != 0 && dot(uEmissiveColor, vec3(1.0)) > 0.01))) {
        if (uHasEmissive == 2) {
            // MAT_Vehicle_Chassis_Base_v2 RGB light mask: R/B = red brake & taillights, G = white headlights, R+G+B = reverse white
            vec3 rawM = max(sampleTexture(emissive0), vec3(0.0));
            float redLight = max(rawM.r, rawM.b);
            float whiteLight = rawM.g;
            float comboWhite = smoothstep(0.35, 0.75, min(whiteLight, redLight));
            vec3 tailGlow = vec3(1.65, 0.035, 0.015) * pow(redLight, 1.4);
            vec3 headGlow = vec3(1.50, 1.44, 1.32) * pow(whiteLight, 1.4);
            vec3 revGlow  = vec3(1.45, 1.42, 1.38) * pow(max(redLight, whiteLight), 1.3);
            color += clamp(mix(tailGlow + headGlow, revGlow, comboWhite), vec3(0.0), vec3(2.5));
        } else {
            vec3 emTex = (uHasEmissive != 0) ? pow(max(sampleTexture(emissive0), vec3(0.0)), vec3(2.2)) : vec3(1.0);
            vec3 emGain = (dot(uEmissiveColor, vec3(1.0)) > 0.01) ? uEmissiveColor : vec3(1.0);
            // Restrict M_Lobby_Pad_Floating cyan emissive ring strictly to the top bevel lip so vertical outer skirts stay crisp dark metal!
            if (uIsPlanarReflective != 0 && uTranslucent == 0) {
                emGain *= smoothstep(0.72, 0.96, clamp(fNormal.y, 0.0, 1.0));
            }
            color += clamp(emTex * emGain, vec3(0.0), vec3(2.5));
        }
    }

    // Deferred HDR output when RGBA16F scene FBO is active; falls back to legacy ACES + sRGB otherwise
    // (Dedicated toon skins already passed through atmHdrFromLegacySrgb so skip double-conversion!)
    if (!isDedicatedToon)
        color = atmFinalizeLitColor(color);
    else if (uHasEmissive != 0 && texturesOn)
        color = max(color, vec3(0.0));

    color = applyUe5AtmosphereFog(color, fPosition, fCameraPosition, fragCamDist, texturesOn);

    float outAlpha = doGrassRvt ? 0.33 : (isFoliage ? 0.67 : 1.0);
    if (texturesOn && uTranslucent == 5) {
        // ContinentalClouds_v2 / M_LowCloudCover rendered via StaticMeshRenderer translucent path
        vec4 sea = evaluateLowCloudSea(fPosition, fNormal, V, fCameraPosition, fragCamDist, computeDepthFade(165.0));
        if (sea.a < 0.015) discard;
        FragColor = sea;
        return;
    }
    if (texturesOn && uTranslucent == 3) {
        // UE5 MD_Volume / Buzzcool_Overlay: soft wispy smoke/haze with depth fade (never solid white cube!)
        float procNoise = clamp(0.48 + 0.34 * sin(fPosition.x * 0.35 + sin(fPosition.z * 0.27)) * cos(fPosition.y * 0.29 + fPosition.z * 0.21), 0.12, 0.92);
        float smokeDensity = (uHasOpacityMask != 0) ? alpha : procNoise;
        float rimSoft = pow(clamp(NdotV, 0.0, 1.0), 1.35);
        float depthFade = computeDepthFade(4.0);
        float smokeAlpha = clamp(smokeDensity * rimSoft * depthFade * clamp(fVertexColor.a, 0.15, 1.0) * 0.42, 0.0, 0.42);
        if (smokeAlpha < 0.015) discard;
        vec3 smokeCol = atmHdrFromLegacySrgb(clamp(diffuseSample * 0.68, 0.0, 0.72));
        smokeCol = applyUe5AtmosphereFog(smokeCol, fPosition, fCameraPosition, fragCamDist, true);
        FragColor = vec4(smokeCol, smokeAlpha);
        return;
    }
    if (texturesOn && uTranslucent == 4) {
        // Spline roads / dirt paths: soft edge blend via Road_Mask / VertexColor.a into terrain
        float edgeMask = (uHasOpacityMask != 0) ? (alpha * fVertexColor.a) : fVertexColor.a;
        float roadAlpha = smoothstep(0.04, 0.45, edgeMask);
        if (roadAlpha < 0.02) discard;
        FragColor = vec4(color, clamp(roadAlpha, 0.0, 0.96));
        return;
    }
    if (texturesOn && uTranslucent == 2) {
        // UE5 Additive VFX Glow (chest auras, light shafts, FarLights halos, water ripples, energy meshes):
        // Respects vertex colors & textured silhouettes without killing real fire/beam meshes!
        vec3 emTint = uEmissiveColor;
        vec3 baseVfx = max(diffuseSample, vec3(0.0)) * max(fVertexColor.rgb, vec3(0.0));
        vec3 vfxCol = (length(emTint) > 0.02) ? max(baseVfx * max(emTint, vec3(0.35)), emTint * 0.72) : baseVfx;
        float luma = clamp(dot(vfxCol, vec3(0.299, 0.587, 0.114)), 0.0, 2.0);
        bool isUntexturedHalo = (textureSize(diffuse0, 0).x <= 2 && uHasOpacityMask == 0);
        float radial = isUntexturedHalo ? pow(smoothstep(0.50, 0.04, length(fTexCoord - vec2(0.5))), 1.45) : 1.0;
        float edgeFade = isUntexturedHalo ? pow(clamp(NdotV, 0.0, 1.0), 1.85) : mix(0.65, 1.0, clamp(NdotV, 0.0, 1.0));
        float depthFade = computeDepthFade(2.5);
        float vfxMask = (alpha < 0.96) ? alpha : luma;
        float dayGate = (uIsWorldScene != 0 && isUntexturedHalo && length(emTint) < 0.02)
            ? smoothstep(0.08, -0.06, getAtmosphereSunDir().y)
            : 1.0;
        float vfxAlpha = clamp(vfxMask * radial * edgeFade * depthFade * dayGate * clamp(fVertexColor.a, 0.0, 1.0) * (isUntexturedHalo ? 0.42 : 0.85), 0.0, 0.95);
        if (vfxAlpha < 0.012) discard;
        vec3 vfxOut = isHdrPipelineActive() ? pow(max(vfxCol * 1.25, vec3(0.0)), vec3(2.2)) : clamp(vfxCol * 1.25, vec3(0.0), vec3(2.2));
        FragColor = vec4(clamp(vfxOut, vec3(0.0), vec3(isHdrPipelineActive() ? 5.0 : 2.2)), vfxAlpha);
        return;
    }
    if (texturesOn && uEnableAlphaMask != 0 && uTranslucent == 1) {
        if (alpha < 0.02) discard;
        if (alpha < 0.96) {
            outAlpha = clamp(alpha, 0.0, 0.92);
        } else {
            // Glossy automotive glass, headlight crystal lenses & solid tinted glass
            float fresnelPow = pow(clamp(1.0 - NdotV, 0.0, 1.0), 3.4);
            float baseGlassAlpha = (uAlphaMask == 0 && uAlphaCutoff > 0.05 && uAlphaCutoff < 0.95)
                ? uAlphaCutoff
                : 0.24;
            float fresnelGlass = clamp(baseGlassAlpha + (1.0 - baseGlassAlpha) * fresnelPow * 0.55, 0.14, 0.86);
            outAlpha = fresnelGlass;
            vec3 gH_key = normalize(V + L_key);
            vec3 gH_fill = normalize(V + L_fill);
            float gNight = (uIsWorldScene != 0) ? getAtmosphereNightFactor() : 0.0;
            float glassSpec = (pow(max(dot(N, gH_key), 0.0), 140.0) * 0.48 + pow(max(dot(N, gH_fill), 0.0), 48.0) * 0.14) * mix(1.0, 0.28, gNight);
            vec3 gSkyTop = (uIsWorldScene != 0) ? uAtmSkyZenith.rgb : vec3(0.42, 0.58, 0.78);
            vec3 gSkyBot = (uIsWorldScene != 0) ? uAtmSkyHorizon.rgb : vec3(0.24, 0.34, 0.44);
            vec3 glassTint = clamp(uBaseColorTint, 0.12, 0.85);
            vec3 glassRefl = mix(gSkyBot, gSkyTop, clamp(R.y * 0.5 + 0.5, 0.0, 1.0)) * mix(vec3(1.0), glassTint, 0.72);
            if (isHdrPipelineActive()) {
                color = mix(color, atmHdrFromLegacySrgb(glassRefl), 0.14 + 0.32 * fresnelPow) + atmSrgbToLinFast(vec3(0.86, 0.94, 1.0)) * (glassSpec * 1.65);
            } else {
                color = mix(color, glassRefl, 0.14 + 0.32 * fresnelPow) + vec3(0.86, 0.94, 1.0) * glassSpec;
                color = clamp(color, 0.0, 1.0);
            }
        }
    }

    // True planar reflection on horizontal mirror pedestals (e.g. M_Lobby_Pad_Floating):
    // matches scene color space directly (linear HDR RGBA16F when HDR is active, sRGB RGBA8 fallback otherwise).
    if (texturesOn && uIsPlanarReflective != 0 && uHasPlanarRefl != 0 && uTranslucent == 0) {
        // Match shader.vert row-vector OpenTK matrix convention (v * M, transpose=true)
        vec4 reflClip = vec4(fPosition, 1.0) * uPlanarReflVP;
        if (reflClip.w > 0.001) {
            vec2 reflUv = (reflClip.xy / reflClip.w) * 0.5 + 0.5;
            vec2 reflTexel = vec2(1.0) / vec2(max(textureSize(uPlanarReflTex, 0), ivec2(1)));
            // Subtle mirror ripple/normal offset + 5-tap micro-blur matching brushed chrome clearcoat (rough ~0.05)
            vec2 uv = clamp(reflUv + N.xz * 0.004, reflTexel * 1.5, 1.0 - reflTexel * 1.5);
            vec3 reflCol = texture(uPlanarReflTex, uv).rgb * 0.36
                         + texture(uPlanarReflTex, clamp(uv + vec2( reflTexel.x * 1.35, 0.0), reflTexel, 1.0 - reflTexel)).rgb * 0.16
                         + texture(uPlanarReflTex, clamp(uv + vec2(-reflTexel.x * 1.35, 0.0), reflTexel, 1.0 - reflTexel)).rgb * 0.16
                         + texture(uPlanarReflTex, clamp(uv + vec2(0.0,  reflTexel.y * 1.35), reflTexel, 1.0 - reflTexel)).rgb * 0.16
                         + texture(uPlanarReflTex, clamp(uv + vec2(0.0, -reflTexel.y * 1.35), reflTexel, 1.0 - reflTexel)).rgb * 0.16;
            // Brushed metallic tint driven directly by pad BaseColorTint (deep gunmetal-blue on Winterfest, bright silver on s4300)
            float topMask = smoothstep(0.88, 0.985, clamp(N.y, 0.0, 1.0));
            float padFresnel = mix(0.36, 0.68, pow(1.0 - clamp(NdotV, 0.0, 1.0), 2.5));
            float footGrounding = mix(0.50, 1.0, shadowVisibility);
            vec3 discTint = mix(uBaseColorTint, vec3(1.0), 0.20);
            vec3 tintedRefl = reflCol * discTint * footGrounding;
            color = mix(color, tintedRefl, padFresnel * topMask);
        }
    }

    FragColor = vec4(color, outAlpha);
}