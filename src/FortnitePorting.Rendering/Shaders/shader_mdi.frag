#version 460 core
#extension GL_ARB_bindless_texture : require

out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec3 fTangent;
in vec2 fTexCoord;
in float fMaterialLayer;
in float fMirrorFlip;
in float fBitangentSign;
in vec4 fVertexColor;
flat in uint fDrawId;

struct GpuMaterialData {
    uvec2 diffuse0;
    uvec2 diffuse1;
    uvec2 diffuse2;
    uvec2 diffuse3;
    uvec2 normal0;
    uvec2 normal1;
    uvec2 normal2;
    uvec2 normal3;
    uvec2 specular0;
    uvec2 specular1;
    uvec2 specular2;
    uvec2 specular3;
    uvec2 opacityMask;
    uint  flags;
    float alphaCutoff;
    vec4  baseColorTint;
    uvec2 emissive;
    uvec2 emissivePad;
    vec4  emissiveColor;
};

layout(std430, binding = 2) readonly buffer MaterialBuffer {
    GpuMaterialData uMaterials[];
};

layout(std430, binding = 3) readonly buffer DrawMaterialBuffer {
    uint uDrawMaterialIds[];
};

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
uniform int uSmartFoliageOverdraw;
uniform float uWpoMaxDist;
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

uniform float uFogDensity;
uniform vec3 uFogColor;

uniform int uIsWorldScene;
uniform int uIsDelilahMap;
uniform int uEnableShadows;
uniform int uHasFarShadow;
uniform float uShadowFarDist;
uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArrayShadow uShadowMap;

uniform int uEnableRvtBlend;
uniform sampler2D uRvtMap;
uniform vec4 uRvtParams;
uniform int uRvtRotateGrid;
uniform float uRvtTerrainBrightness;
uniform float uRvtTerrainSaturation;
uniform float uRvtGrassBrightness;

uniform sampler2D uSceneDepthTex;
uniform int uHasSceneDepth;
uniform vec2 uViewportSize;
uniform vec2 uCameraNearFar;

#include "common_aces.glsl"
#include "common_brdf.glsl"
#include "common_atmosphere.glsl"
#include "common_shadows.glsl"

float linearizeMdiDepth(float depth01)
{
    float n = max(uCameraNearFar.x, 0.01);
    float f = max(uCameraNearFar.y, n + 1.0);
    float z = depth01 * 2.0 - 1.0;
    return (2.0 * n * f) / max(f + n - z * (f - n), 0.0001);
}

float computeDepthFade(float fadeDistMeters)
{
    if (uHasSceneDepth == 0) return 1.0;
    vec2 screenUV = clamp(gl_FragCoord.xy / max(uViewportSize, vec2(1.0)), vec2(0.001), vec2(0.999));
    float sceneRaw = texture(uSceneDepthTex, screenUV).r;
    if (sceneRaw >= 0.999999) return 1.0;
    float sceneLin = linearizeMdiDepth(sceneRaw);
    float fragLin = linearizeMdiDepth(gl_FragCoord.z);
    return clamp((sceneLin - fragLin) / max(fadeDistMeters, 0.01), 0.0, 1.0);
}

float calcShadow(vec3 worldPos, vec3 N, vec3 L, float camDist)
{
    bool isWorld = (uIsWorldScene != 0);
    vec4 nearParams = isWorld ? vec4(0.07, 0.018, 0.0010, 0.0003) : vec4(0.028, 0.009, 0.0014, 0.00045);
    return calcCascadedShadow(
        worldPos, N, L, camDist, isWorld, 1.65,
        nearParams,
        vec4(0.28, 0.07, 0.0020, 0.0006));
}

float g_mipBias = 0.0;

vec4 sampleHandleWithMipBias(uvec2 h, float bias)
{
    if (h.x == 0u && h.y == 0u) return vec4(0.70, 0.70, 0.70, 1.0);
    sampler2D tex = sampler2D(h);
    if (uTextureMipMode == 1) return textureLod(tex, fTexCoord, 1.0);
    if (uTextureMipMode == 2) return textureLod(tex, fTexCoord, 2.0);
    if (uTextureMipMode == 3 || bias < -5.0) return textureLod(tex, fTexCoord, 0.0);
    return texture(tex, fTexCoord, bias);
}

vec4 sampleHandleWithMip(uvec2 h)
{
    return sampleHandleWithMipBias(h, g_mipBias);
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
    // Ultra-fast Wireframe early-out: ZERO texture fetches, ZERO TBN, ZERO RVT!
    if (uViewMode == 3) {
        vec3 nW = normalize(fNormal);
        float shade = 0.62 + 0.38 * max(dot(nW, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.42, 0.78, 1.0) * shade, 1.0);
        return;
    }

    uint rawDrawMeta = uDrawMaterialIds[fDrawId];
    uint matIdx = rawDrawMeta & 0x00FFFFFFu;
    uint hlodTier = (rawDrawMeta >> 24u) & 3u;
    uint densityTier = (rawDrawMeta >> 26u) & 3u;
    uint lodTier = (rawDrawMeta >> 30u) & 3u;
    uint sizeTier = (rawDrawMeta >> 28u) & 3u;
    uint mFlags = uMaterials[matIdx].flags;
    uvec2 mEmPad = uMaterials[matIdx].emissivePad;

    bool useLayers      = (mFlags & 1u) != 0u;
    int uAlphaMask      = ((mFlags & 2u) != 0u) ? 1 : 0;
    int uTranslucent    = ((mFlags & 4u) != 0u) ? 1 : 0;
    int uHasOpacityMask = ((mFlags & 8u) != 0u) ? 1 : 0;
    int maxLayer        = int((mFlags >> 4u) & 15u);
    int uAllowRvt       = int((mFlags >> 8u) & 15u);
    int uOpacityCh      = int((mFlags >> 12u) & 3u);
    int uOpacityLayers  = int((mFlags >> 14u) & 15u);
    int uSfxLayer2Mode  = int((mFlags >> 18u) & 3u);
    int uSfxEmissiveMode = int((mFlags >> 20u) & 3u);
    int uSpecLayout     = int(((mFlags >> 22u) & 3u) | ((mEmPad.x & 1u) << 2u));
    bool isVolumetricOverlay = (mFlags & (1u << 28u)) != 0u;
    bool isSplineRoad        = (mFlags & (1u << 29u)) != 0u;
    bool isTwoSidedFoliage   = (mFlags & (1u << 30u)) != 0u;
    bool isUnlit             = (mFlags & (1u << 31u)) != 0u;
    float uAlphaCutoff  = uMaterials[matIdx].alphaCutoff;
    vec3 uBaseColorTint = uMaterials[matIdx].baseColorTint.xyz;

    bool isOctImpostorMat = (mFlags & (1u << 27u)) != 0u;
    bool isFogCloudMat = (!isOctImpostorMat && ((uMaterials[matIdx].emissiveColor.w < -1.5 && uMaterials[matIdx].emissiveColor.w > -2.5) || isVolumetricOverlay));
    bool isVfxMat = (!isOctImpostorMat && uMaterials[matIdx].emissiveColor.w < -0.5 && uMaterials[matIdx].emissiveColor.w > -2.5);

    // ViewMode 11: VFX Debug (Green = VFX, Red = Non-VFX) - before alpha discard so faint VFX sheets stay visible!
    if (uViewMode == 11) {
        vec3 nV = normalize(fNormal);
        float shade = 0.45 + 0.55 * max(dot(nV, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 vfxDbgCol = isVfxMat ? vec3(0.10, 0.96, 0.24) : vec3(0.88, 0.16, 0.16);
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
        FragColor = vec4((isFogCloudMat ? vec3(0.25, 0.95, 1.0) : vec3(0.15, 0.16, 0.19)) * shade, 1.0);
        return;
    }

    if (uViewMode == 15) {
        vec3 nD = normalize(fNormal);
        float shade = 0.50 + 0.50 * max(dot(nD, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 dCol = (densityTier == 0u) ? vec3(0.12, 0.86, 0.28)
                  : (densityTier == 1u) ? vec3(0.96, 0.88, 0.12)
                  : (densityTier == 2u) ? vec3(0.98, 0.48, 0.10)
                  :                       vec3(0.98, 0.12, 0.34);
        FragColor = vec4(dCol * shade, 1.0);
        return;
    }

    float fragCamDist = length(fCameraPosition - fPosition);
    // Disable mipmaps only on OPAQUE HLOD buildings/props; use 3x farther mip start on Octahedral Tree Impostors,
    // and half-strength gentle distance mipmaps on masked 3D tree foliage (matched identically in zprepass_mdi_masked.frag!).
    float sizeBias = (sizeTier == 3u) ? 1.55 : (sizeTier == 2u) ? 0.95 : (sizeTier == 1u) ? 0.45 : 0.0;
    g_mipBias = isOctImpostorMat
        ? (-1.6 + smoothstep(260.0, 960.0, fragCamDist) * 2.2)
        : (uAlphaMask != 0)
            ? (uIsWorldScene != 0 ? (smoothstep(48.0, 420.0, fragCamDist) * 1.1) : 0.0)
            : (hlodTier > 0u)
                ? -10.0
                : (uIsWorldScene != 0)
                    ? (smoothstep(24.0, 210.0, fragCamDist) * 2.2 + sizeBias * smoothstep(10.0, 50.0, fragCamDist))
                    : 0.0;

    int layer = (useLayers && uSfxLayer2Mode == 0) ? clamp(int(floor(fMaterialLayer + 0.001)), 0, max(maxLayer - 1, 0)) : 0;

    uvec2 diffH = (layer == 0) ? uMaterials[matIdx].diffuse0 : (layer == 1) ? uMaterials[matIdx].diffuse1 : (layer == 2) ? uMaterials[matIdx].diffuse2 : uMaterials[matIdx].diffuse3;
    uvec2 normH = (layer == 0) ? uMaterials[matIdx].normal0  : (layer == 1) ? uMaterials[matIdx].normal1  : (layer == 2) ? uMaterials[matIdx].normal2  : uMaterials[matIdx].normal3;
    uvec2 specH = (layer == 0) ? uMaterials[matIdx].specular0 : (layer == 1) ? uMaterials[matIdx].specular1 : (layer == 2) ? uMaterials[matIdx].specular2 : uMaterials[matIdx].specular3;

    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    vec4 sfxMaskSample = vec4(0.0);
    float sfxLayer2Blend = 0.0;
    float sfxEmissiveMask = 0.0;
    if (texturesOn && (uSfxLayer2Mode != 0 || uSfxEmissiveMode != 0)) {
        sfxMaskSample = sampleHandleWithMip(uMaterials[matIdx].opacityMask);
        if (uSfxLayer2Mode != 0) {
            sfxLayer2Blend = (uSfxLayer2Mode == 1) ? sfxMaskSample.r : (uSfxLayer2Mode == 2) ? sfxMaskSample.g : sfxMaskSample.b;
        }
        if (uSfxEmissiveMode != 0) {
            sfxEmissiveMask = (uSfxEmissiveMode == 1) ? sfxMaskSample.r : (uSfxEmissiveMode == 2) ? sfxMaskSample.g : sfxMaskSample.b;
        }
    }

    vec4 diffuseRGBA = texturesOn ? sampleHandleWithMip(diffH) : vec4(0.62, 0.64, 0.68, 1.0);
    if (texturesOn && uIsWorldScene != 0 && uTranslucent != 0 && isVfxMat && !isFogCloudMat && !isVolumetricOverlay && !isSplineRoad && (diffH.x != 0u || diffH.y != 0u)) {
        // Gentle vertical UV panner for waterfalls, energy beams & animated VFX sheets (reuses uAtmExtra2.w clock!)
        vec2 panUv = fTexCoord + vec2(0.0, -uAtmExtra2.w * 0.22);
        diffuseRGBA = (uTextureMipMode == 1) ? textureLod(sampler2D(diffH), panUv, 1.0)
                    : (uTextureMipMode == 2) ? textureLod(sampler2D(diffH), panUv, 2.0)
                    : texture(sampler2D(diffH), panUv, g_mipBias);
    }
    if (texturesOn && uSfxLayer2Mode != 0 && sfxLayer2Blend > 0.005) {
        vec4 diffL2 = sampleHandleWithMip(uMaterials[matIdx].diffuse1);
        diffuseRGBA.rgb = mix(diffuseRGBA.rgb, diffL2.rgb, sfxLayer2Blend);
    }
    // Apply BuildingTextureData BaseColorTint ONLY to Layer 0 on multi-layer walls so Layer 1/2/3 trims & cornices stay crisp white/stone!
    // Octahedral Impostors apply their real linear leaf tint cleanly below (skipping double-tint on already-colored atlases!).
    bool tintAllLayers = (mEmPad.x & 32u) != 0u;
    vec3 layerTint = (texturesOn && !isOctImpostorMat && (!useLayers || layer == 0 || tintAllLayers)) ? uBaseColorTint : vec3(1.0);
    vec3 diffuseSample = clamp(diffuseRGBA.rgb * layerTint, 0.0, 1.0);
    if (texturesOn && sfxEmissiveMask > 0.02) {
        // Warm frosted lantern/lamp glass base color so street lamp panes look clean and luminous even in daylight
        diffuseSample = mix(diffuseSample, vec3(0.98, 0.90, 0.72), sfxEmissiveMask * 0.85);
    }

    bool layerUsesOpacity = (uOpacityLayers == 0) || ((uOpacityLayers & (1 << layer)) != 0);
    float alpha = 1.0;
    if (isOctImpostorMat) {
        // UE5 ImpostorBaker packs cutout opacity in BaseColor.a (BC3/BC7) OR Normal.a (when BaseColor is BC1 without alpha)!
        alpha = diffuseRGBA.a;
        if (alpha > 0.995 && (normH.x != 0u || normH.y != 0u)) {
            float nAlpha = sampleHandleWithMip(normH).a;
            if (nAlpha < 0.995) alpha = nAlpha;
        }
        // Extra safety: discard pure-black empty atlas background texels on BC1 impostors
        if (alpha > 0.995 && dot(diffuseRGBA.rgb, vec3(1.0)) < 0.03) alpha = 0.0;
    } else if (texturesOn && uHasOpacityMask != 0 && layerUsesOpacity) {
        vec4 opTex = sampleHandleWithMip(uMaterials[matIdx].opacityMask);
        alpha = (uOpacityCh == 1) ? opTex.g : (uOpacityCh == 2) ? opTex.b : opTex.r;
    } else if (layerUsesOpacity) {
        alpha = diffuseRGBA.a;
    }

    if (texturesOn && uEnableAlphaMask != 0 && uAlphaMask != 0 && uViewMode != 3) {
        // Distance-preserving alpha coverage; matches zprepass_mdi_masked.frag bit-for-bit!
        float distPreserve = smoothstep(24.0, 135.0, fragCamDist);
        float preservedAlpha = clamp(alpha * mix(1.0, uSmartFoliageOverdraw != 0 ? 1.28 : 1.45, distPreserve), 0.0, 1.0);
        float baseCut = uSmartFoliageOverdraw != 0 ? clamp(uAlphaCutoff + 0.06, 0.25, 0.62) : uAlphaCutoff;
        float effectiveCutoff = mix(baseCut, min(baseCut, uSmartFoliageOverdraw != 0 ? 0.28 : 0.16), distPreserve);
        if (preservedAlpha < effectiveCutoff) {
            discard;
        }
    }

    // ViewMode 7: Real Fragment Overdraw Heatmap (decoded in fxaa.frag into Green/Yellow/Orange/Red)
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }

    // ViewMode 8: LOD & HLOD Tier Debug (Green=LOD0, Orange=LOD1, Red=Lowest LOD, Deep Blue=HLOD0 & Octahedral Tree HLODs, Purple=HLOD1+)
    if (uViewMode == 8) {
        vec3 nL = normalize(fNormal);
        float shade = 0.50 + 0.50 * max(dot(nL, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        bool isOctImpostor = (mFlags & (1u << 27u)) != 0u;
        vec3 lodCol = (isOctImpostor || hlodTier == 1u) ? vec3(0.14, 0.36, 0.98)
                    : (hlodTier >= 2u)                  ? vec3(0.68, 0.22, 0.98)
                    : (lodTier == 0u)                   ? vec3(0.14, 0.86, 0.28)
                    : (lodTier == 1u)                   ? vec3(0.98, 0.55, 0.10)
                    :                                     vec3(0.94, 0.16, 0.16);
        FragColor = vec4(lodCol * shade, 1.0);
        return;
    }

    // ViewMode 9: Texture Mipmap Level Debug (Green = Mip 0-1, Orange = Mip 2, Red = Mip 3+ lowest)
    if (uViewMode == 9) {
        vec3 nM = normalize(fNormal);
        float shade = 0.50 + 0.50 * max(dot(nM, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        float mip = 0.0;
        if (hlodTier > 0u && !isOctImpostorMat && uAlphaMask == 0) {
            mip = 0.0;
        } else if (diffH.x != 0u || diffH.y != 0u) {
            if (uTextureMipMode == 1) mip = 1.0;
            else if (uTextureMipMode == 2) mip = 2.0;
            else if (uTextureMipMode == 3) mip = 0.0;
            else mip = max(textureQueryLod(sampler2D(diffH), fTexCoord).y + g_mipBias, 0.0);
        }
        vec3 mipCol = (mip < 1.0) ? vec3(0.14, 0.86, 0.28)
                    : (mip < 2.0) ? vec3(0.76, 0.84, 0.14)
                    : (mip < 3.0) ? vec3(0.98, 0.52, 0.10)
                    : vec3(0.94, 0.16, 0.16);
        FragColor = vec4(mipCol * shade, 1.0);
        return;
    }

    // ViewMode 16: WPO Distance Visualizer (Green = WPO Active / within uWpoMaxDist, Red = WPO Too Far / Culled, Dark Grey = Static)
    if (uViewMode == 16) {
        vec3 nWpo = normalize(fNormal);
        float shade = 0.48 + 0.52 * max(dot(nWpo, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        bool isWpoObj = ((mEmPad.y & (1u << 24u)) != 0u);
        vec3 wCol = isWpoObj
            ? ((fragCamDist < max(uWpoMaxDist, 10.0)) ? vec3(0.10, 0.92, 0.26) : vec3(0.94, 0.16, 0.16))
            : vec3(0.16, 0.18, 0.21);
        FragColor = vec4(wCol * shade, 1.0);
        return;
    }

    bool isPreColoredFoliage = (uAllowRvt == 7 || uAllowRvt == 9);
    bool isForceSnowFoliage = (uAllowRvt == 8 || uAllowRvt == 9);

    float diffuseLum = dot(diffuseSample, vec3(0.299, 0.587, 0.114));
    vec3 albedo;
    if (isOctImpostorMat && texturesOn) {
        // UE5 ImpostorBaker BaseColor atlases are stored LINEAR (SRGB=False) unless explicitly flagged SRGB in baseColorTint.w < 0.
        // Pre-colored atlases (CoconutPalm, BananaTree, BanyanTree, BlackPine) must NEVER be overwritten by terrain RVT ground/sand/dirt!
        float cMax = max(diffuseRGBA.r, max(diffuseRGBA.g, diffuseRGBA.b));
        float cMin = min(diffuseRGBA.r, min(diffuseRGBA.g, diffuseRGBA.b));
        float cRelSat = (cMax - cMin) / max(cMax, 0.05);
        float isBark = smoothstep(0.05, 0.13, diffuseRGBA.r - diffuseRGBA.g)
                     * smoothstep(0.07, 0.16, diffuseRGBA.r - diffuseRGBA.b)
                     * (1.0 - smoothstep(0.32, 0.56, cMax));
        float canopyMask = (1.0 - isBark) * smoothstep(0.04, 0.14, cMax);
        bool isImpSrgb = (uMaterials[matIdx].baseColorTint.w < 0.0);
        vec3 rawLin = isImpSrgb
            ? pow(clamp(diffuseRGBA.rgb, 0.0, 1.0), vec3(2.2))
            : clamp(diffuseRGBA.rgb, 0.0, 1.0);
        bool pixelHasExplicitTint = (length(uBaseColorTint - vec3(1.0)) >= 0.06);
        bool pixelLooksNeutral = (cRelSat < 0.36) || (diffuseRGBA.b > diffuseRGBA.g + 0.02);
        bool texelPreColored = isPreColoredFoliage && !pixelLooksNeutral;
        vec3 effectiveTint = uBaseColorTint;
        if (!isPreColoredFoliage && !pixelHasExplicitTint && pixelLooksNeutral && uIsWorldScene != 0 && uRvtRotateGrid != 0 && uRvtParams.z > 0.0 && uRvtParams.w > 0.0) {
            vec2 biomeUv = (fPosition.xz - uRvtParams.xy) * uRvtParams.zw;
            if (biomeUv.x > 0.002 && biomeUv.x < 0.998 && biomeUv.y > 0.002 && biomeUv.y < 0.998) {
                vec4 bakedBiome = texture(uRvtMap, biomeUv);
                if (dot(bakedBiome.rgb, vec3(1.0)) > 0.05) {
                    effectiveTint = clamp(bakedBiome.rgb * 0.92, vec3(0.08), vec3(0.95));
                }
            }
        }
        vec3 linBase = rawLin;
        if ((pixelLooksNeutral || !texelPreColored) && length(effectiveTint - vec3(1.0)) >= 0.04) {
            vec3 linearTint = pow(clamp(effectiveTint, vec3(0.02), vec3(1.0)), vec3(2.2));
            float rawLum = dot(rawLin, vec3(0.299, 0.587, 0.114));
            float normCanopy = clamp(rawLum / 0.46, 0.28, 1.42);
            vec3 tintedCanopy = clamp(linearTint * normCanopy, 0.0, 1.0);
            linBase = mix(rawLin, tintedCanopy, canopyMask);
        }
        float linLum = dot(linBase, vec3(0.299, 0.587, 0.114));
        linBase = clamp(mix(vec3(linLum), linBase, clamp(uSceneSaturation * 1.04, 0.0, 2.0)), 0.0, 1.0);
        albedo = clamp(linBase, vec3(0.0), vec3(1.0));
        diffuseSample = pow(albedo, vec3(1.0 / 2.2));
        diffuseLum = dot(diffuseSample, vec3(0.299, 0.587, 0.114));
    } else {
        float lChroma = max(diffuseRGBA.r, max(diffuseRGBA.g, diffuseRGBA.b)) - min(diffuseRGBA.r, min(diffuseRGBA.g, diffuseRGBA.b));
        if (uAlphaMask != 0 && texturesOn && !isPreColoredFoliage && lChroma < 0.07) {
            vec3 effectiveLeafTint = uBaseColorTint;
            if (length(effectiveLeafTint - vec3(1.0)) < 0.06 && uIsWorldScene != 0 && uRvtRotateGrid != 0 && uRvtParams.z > 0.0 && uRvtParams.w > 0.0) {
                vec2 biomeUv = (fPosition.xz - uRvtParams.xy) * uRvtParams.zw;
                if (biomeUv.x > 0.002 && biomeUv.x < 0.998 && biomeUv.y > 0.002 && biomeUv.y < 0.998) {
                    vec4 bakedBiome = texture(uRvtMap, biomeUv);
                    if (dot(bakedBiome.rgb, vec3(1.0)) > 0.05) {
                        effectiveLeafTint = clamp(bakedBiome.rgb * 0.95, vec3(0.10), vec3(0.95));
                    }
                }
            }
            if (length(effectiveLeafTint - vec3(1.0)) >= 0.04) {
                float rawLumLin = pow(clamp(dot(diffuseRGBA.rgb, vec3(0.299, 0.587, 0.114)), 0.0, 1.0), 2.2);
                float normLeaf = clamp(rawLumLin / 0.46, 0.30, 1.38);
                vec3 linearTint = pow(clamp(effectiveLeafTint, vec3(0.02), vec3(1.0)), vec3(2.2));
                albedo = clamp(linearTint * normLeaf, 0.0, 1.0);
                diffuseSample = pow(albedo, vec3(1.0 / 2.2));
                diffuseLum = dot(diffuseSample, vec3(0.299, 0.587, 0.114));
            }
        }
        float effSat = clamp(uSceneSaturation * (uAlphaMask != 0 ? 1.04 : 1.0), 0.0, 2.0);
        diffuseSample = clamp(mix(vec3(diffuseLum), diffuseSample, effSat), 0.0, 1.0);
        albedo = pow(diffuseSample, vec3(2.2));
    }

    bool isOctImpostor = isOctImpostorMat;

    bool farMaskedLod = (uIsWorldScene != 0 && !isOctImpostor && fragCamDist > 180.0);
    float nonDiffBias = (!isOctImpostor && hlodTier > 0u) ? -10.0 : (uIsWorldScene != 0 ? g_mipBias + 1.0 : g_mipBias);
    vec3 N;
    if (isOctImpostor && uUseNormalMaps != 0 && texturesOn && (normH.x != 0u || normH.y != 0u)) {
        vec3 impNraw = sampleHandleWithMipBias(normH, g_mipBias).rgb * 2.0 - 1.0;
        vec3 bbRight = normalize(fTangent);
        vec3 bbUp = normalize(fVertexColor.xyz * 2.0 - 1.0);
        vec3 bbFwd = normalize(fNormal);
        vec3 worldImpN = normalize(bbRight * impNraw.x + bbUp * impNraw.y + bbFwd * max(impNraw.z, 0.15));
        N = normalize(mix(worldImpN, vec3(0.0, 1.0, 0.0), 0.18));
    } else if (isOctImpostor) {
        N = normalize(mix(normalize(fNormal), vec3(0.0, 1.0, 0.0), 0.35));
    } else if (uUseNormalMaps != 0 && texturesOn && !farMaskedLod) {
        N = calculateNormals(sampleHandleWithMipBias(normH, nonDiffBias).rgb);
    } else {
        N = normalize(fNormal);
    }

    bool isFrontFace = (uMirroredUsesCcw != 0 && fMirrorFlip < 0.0) ? !gl_FrontFacing : gl_FrontFacing;
    if (!isFrontFace) {
        N = -N;
    }

    // Winter / Snow Biome Tree Frosting (both 3D Foliage & HLOD Octahedral Impostors):
    if (texturesOn && (uAlphaMask != 0 || isOctImpostor)) {
        float snowBiome = isForceSnowFoliage ? 1.0 : 0.0;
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
            float canopyWeight = 1.0;
            if (isOctImpostor) {
                float cMaxS = max(diffuseRGBA.r, max(diffuseRGBA.g, diffuseRGBA.b));
                float isBarkS = smoothstep(0.05, 0.13, diffuseRGBA.r - diffuseRGBA.g)
                              * smoothstep(0.07, 0.16, diffuseRGBA.r - diffuseRGBA.b)
                              * (1.0 - smoothstep(0.32, 0.56, cMaxS));
                canopyWeight = 1.0 - isBarkS;
            }
            float upSnow = smoothstep(0.08, 0.72, N.y);
            vec3 snowTintLin = vec3(0.76, 0.83, 0.93);
            albedo = mix(albedo, snowTintLin, snowBiome * mix(0.08, 0.78, upSnow) * canopyWeight);
            diffuseSample = pow(albedo, vec3(1.0 / 2.2));
        }
    }

    vec4 packedSpec = (texturesOn && !farMaskedLod && !isOctImpostor)
        ? decodePackedSpecChannels(sampleHandleWithMipBias(specH, nonDiffBias).rgb, uSpecLayout, mEmPad)
        : vec4(0.25, 0.0, 0.72, 1.0);
    float matSpec = packedSpec.x;
    float matMetal = packedSpec.y;
    float matRough = packedSpec.z;
    float matAo = packedSpec.w;
    vec3 specularMasks = vec3(matSpec, matMetal, matRough);

    bool doRockRvt  = (uEnableRvtBlend != 0 && uAllowRvt == 1 && uAlphaMask == 0 && uTranslucent == 0);
    bool doGrassRvt = (uAllowRvt == 2);
    bool doMossTop  = (uAllowRvt == 5 && uAlphaMask == 0 && uTranslucent == 0);
    bool doTopSnow  = (uAllowRvt == 6 && uAlphaMask == 0 && uTranslucent == 0);
    if ((doRockRvt || doGrassRvt || doMossTop || doTopSnow) && uIsWorldScene != 0 && texturesOn) {
        float upFace = doGrassRvt ? 1.0 : doMossTop ? smoothstep(0.24, 0.70, N.y) : doTopSnow ? smoothstep(0.42, 0.78, N.y) : smoothstep(0.52, 0.88, N.y) * (1.0 - specularMasks.g);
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
            float rvtAlphaWeight = 1.0;
            if (doTopSnow) {
                hasRvtUv = true;
                usedBakedRvt = true;
                rvtColor = mix(vec3(0.80, 0.86, 0.94), vec3(0.95, 0.97, 1.00), smoothN);
            } else if (uRvtRotateGrid != 0 && uRvtParams.z > 0.0 && uRvtParams.w > 0.0) {
                // 100% universal UE5 Baked World-Space RVT: samples the EXACT terrain pixel directly underneath this rock/grass!
                vec2 rvtUV = (fPosition.xz - uRvtParams.xy) * uRvtParams.zw;
                if (rvtUV.x > 0.002 && rvtUV.x < 0.998 && rvtUV.y > 0.002 && rvtUV.y < 0.998) {
                    vec4 baked = texture(uRvtMap, rvtUV);
                    if (dot(baked.rgb, vec3(1.0)) > 0.015) {
                        if (doMossTop && baked.a < 0.35) {
                            hasRvtUv = true;
                            rvtColor = vec3(0.32, 0.57, 0.18) * mix(0.88, 1.12, smoothN) * max(uRvtGrassBrightness, 0.1);
                        } else if (doRockRvt) {
                            rvtAlphaWeight = smoothstep(0.12, 0.55, baked.a);
                            if (rvtAlphaWeight > 0.02) {
                                hasRvtUv = true;
                                rvtColor = baked.rgb * mix(0.93, 1.07, smoothN);
                                usedBakedRvt = true;
                            }
                        } else {
                            hasRvtUv = true;
                            rvtColor = baked.rgb * mix(0.93, 1.07, smoothN);
                            usedBakedRvt = true;
                        }
                    }
                }
            }

            if (doGrassRvt) {
                // Subtle natural blade shading so 3D grass tufts have lush depth and match the terrain/turtle moss seamlessly
                rvtColor *= mix(0.78, 1.14, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
            }

            if (!usedBakedRvt) {
                float rvtLuma = dot(rvtColor, vec3(0.299, 0.587, 0.114));
                rvtColor = mix(vec3(rvtLuma), rvtColor, clamp(uRvtTerrainSaturation, 0.0, 2.0));
                rvtColor = clamp(rvtColor * max(uRvtTerrainBrightness, 0.1), 0.0, 1.0);
            } else {
                rvtColor = clamp(rvtColor, 0.0, 1.0);
            }

            if (hasRvtUv || doGrassRvt || doMossTop || doTopSnow) {
                float blendAmt = doGrassRvt
                    ? 0.96
                    : doTopSnow
                        ? smoothstep(0.42, 0.76, N.y + (smoothN - 0.5) * 0.18) * 0.94
                        : doMossTop
                            ? smoothstep(0.26, 0.68, N.y + (smoothN - 0.5) * 0.18) * 0.92
                            : smoothstep(0.50, 0.82, N.y + (smoothN - 0.5) * 0.16) * (1.0 - specularMasks.g) * rvtAlphaWeight;
                diffuseSample = mix(diffuseSample, rvtColor, blendAmt);
                albedo = pow(clamp(diffuseSample, 0.0, 1.0), vec3(2.2));
            }
        }
    }

    if (uViewMode == 1) {
        FragColor = vec4(diffuseSample, 1.0);
        return;
    }

    if (uViewMode == 3) {
        vec3 wireColor = texturesOn ? mix(diffuseSample, vec3(0.45, 0.78, 1.0), 0.35) : vec3(0.45, 0.78, 1.0);
        FragColor = vec4(wireColor, 1.0);
        return;
    }

    if (uViewMode == 4) {
        FragColor = vec4(normalize(N) * 0.5 + 0.5, 1.0);
        return;
    }

    if (uViewMode == 5) {
        vec2 uv = fTexCoord * 16.0;
        float checker = mod(floor(uv.x) + floor(uv.y), 2.0);
        vec3 c1 = vec3(0.16, 0.18, 0.22);
        vec3 c2 = vec3(0.75, 0.78, 0.84);
        vec3 uvTint = vec3(fract(fTexCoord.x), fract(fTexCoord.y), 0.35);
        FragColor = vec4(mix(mix(c1, c2, checker), uvTint, 0.35), 1.0);
        return;
    }

    if (uViewMode == 6) {
        FragColor = vec4(specularMasks, 1.0);
        return;
    }

    if (uEnableCelShading != 0 && texturesOn) {
        float cLum = max(dot(diffuseSample, vec3(0.299, 0.587, 0.114)), 0.0001);
        float cScaled = cLum * 4.0;
        float qLum = (floor(cScaled) + smoothstep(0.40, 0.60, fract(cScaled))) / 4.0;
        vec3 qCol = (diffuseSample / cLum) * mix(cLum, qLum, 0.80);
        float qL = dot(qCol, vec3(0.299, 0.587, 0.114));
        diffuseSample = clamp(mix(vec3(qL), qCol, 1.12), 0.0, 1.0);
        albedo = pow(diffuseSample, vec3(2.2));
    }

    bool isRockSurface = (uAllowRvt == 1 || uAllowRvt == 4);
    bool isMatteSurface = isRockSurface || ((mFlags & (1u << 25u)) != 0u) || doGrassRvt || doMossTop;
    if (doGrassRvt) {
        N = normalize(mix(N, vec3(0.0, 1.0, 0.0), 0.58));
    }
    float specularStrength = isRockSurface ? min(specularMasks.r, 0.22) : isMatteSurface ? min(specularMasks.r, 0.28) : specularMasks.r;
    float metallic = (isRockSurface || doGrassRvt || doMossTop || isSplineRoad || uSpecLayout == 3) ? 0.0 : (isMatteSurface ? min(specularMasks.g, 0.12) : specularMasks.g);
    float minRough = isRockSurface ? 0.80 : (isMatteSurface ? 0.78 : mix(0.18, 0.06, metallic));
    float roughness = clamp(specularMasks.b, minRough, 0.98);

    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 V_horizontal = normalize(vec3(V.x, 0.0, V.z) + vec3(0.0001, 0.0, 0.0));
    vec3 cameraRight = normalize(cross(V_horizontal, vec3(0.0, 1.0, 0.0)));
    vec3 cameraUp = vec3(0.0, 1.0, 0.0);

    // Lock key light direction strictly to ShadowMap.SunDirection so cast shadows match highlights 1:1!
    vec3 L_key = (uIsWorldScene != 0 || uCustomEnvActive != 0)
        ? getAtmosphereSunDir()
        : normalize(vec3(0.55, 0.78, 0.45));
    vec3 L_fill = (uIsWorldScene != 0)
        ? normalize(vec3(-0.65, 0.42, -0.55))
        : ((L_key.x < 0.0) ? normalize(vec3(0.62, 0.35, -0.55)) : normalize(vec3(-0.62, 0.35, -0.55)));
    vec3 L_rim = normalize(-V_horizontal * 0.85 - cameraRight * 0.25 + cameraUp * 0.65);

    vec3 keyColor = (uIsWorldScene != 0)
        ? getAtmosphereKeyColorLinear()
        : ((uCustomEnvActive != 0) ? uCustomEnvKeyColor : vec3(1.00, 0.98, 0.96) * 1.95);
    vec3 fillColor = (uIsWorldScene != 0)
        ? getAtmosphereFillColorLinear()
        : ((uCustomEnvActive != 0) ? uCustomEnvFillColor : vec3(0.62, 0.80, 1.00) * 0.56);
    vec3 rimColor = (uIsWorldScene != 0)
        ? mix(vec3(0.82, 0.91, 1.00), uAtmSunColor.rgb, 0.32) * mix(1.40, 0.65, getAtmosphereNightFactor())
        : ((uCustomEnvActive != 0) ? uCustomEnvRimColor : vec3(0.76, 0.90, 1.00) * 0.84);

    bool isFoliage = (uAlphaMask != 0) || isOctImpostor;

    float NdotV = max(dot(N, V), 0.001);
    vec3 F0 = mix(vec3(0.04 * max(specularStrength * 2.0, 0.35)), albedo, metallic);

    vec3 H_key = normalize(V + L_key);
    float NdotL_key_raw = dot(N, L_key);
    float NdotL_key = max(NdotL_key_raw, 0.0);
    bool needsShadow = (uEnableShadows != 0)
                    && (uIsWorldScene == 0 || fragCamDist < uShadowFarDist)
                    && (NdotL_key > 0.001 || (uEnableSubsurface != 0 && NdotL_key_raw > -0.35));
    vec3 Ng_shadow = normalize(fNormal);
    if (!gl_FrontFacing) Ng_shadow = -Ng_shadow;
    float shadowVisibility = needsShadow ? calcShadow(fPosition, Ng_shadow, L_key, fragCamDist) : 1.0;

    float hemiMix = N.y * 0.5 + 0.5;
    // Cave & rock overhang darkening applies strictly to solid architecture/rocks, NEVER to translucent tree leaves!
    float caveCeiling = (uIsWorldScene != 0 && uEnableShadows != 0 && !isFoliage)
        ? (1.0 - shadowVisibility) * smoothstep(0.40, -0.35, N.y)
        : 0.0;
    float caveWall = (uIsWorldScene != 0 && uEnableShadows != 0 && !isFoliage)
        ? (1.0 - shadowVisibility) * smoothstep(0.35, 0.0, NdotL_key) * (isRockSurface ? 0.22 : 0.24)
        : 0.0;
    float caveOcc = mix(1.0, 0.54, clamp(caveCeiling * 0.72 + caveWall, 0.0, 1.0));
    vec3 skyAmbient = ((uIsWorldScene != 0)
        ? getAtmosphereSkyAmbientLinear()
        : ((uCustomEnvActive != 0) ? mix(uCustomEnvSkyTop, uCustomEnvSkyHorizon, 0.55) * 0.80 : vec3(0.32, 0.44, 0.60))) * caveOcc;
    vec3 groundAmbient = ((uIsWorldScene != 0)
        ? getAtmosphereGroundAmbientLinear()
        : ((uCustomEnvActive != 0) ? uCustomEnvGroundBounce * 0.82 : vec3(0.18, 0.25, 0.35))) * mix(1.0, 0.65, clamp(caveCeiling + caveWall, 0.0, 1.0));
    vec3 R = reflect(-V, N);
    float envSpecMix = R.y * 0.5 + 0.5;
    vec3 envTop = (uIsWorldScene != 0) ? atmSrgbToLinFast(uAtmSkyHorizon.rgb) * 0.95 : vec3(0.55, 0.65, 0.80);
    vec3 envReflect = (uIsWorldScene == 0)
        ? sampleEnvIBL(R, roughness, uCustomEnvActive, uCustomEnvSkyTop, uCustomEnvSkyHorizon, uCustomEnvGroundBounce)
        : mix(groundAmbient * 0.75, envTop, envSpecMix) * mix(1.0, 0.35, caveCeiling);

    float lightScale = max(uLightIntensity, 0.05);
    vec3 color;
    if (uEnableCelShading != 0) {
        // Fast Cel-Shading path: skips all unused dual-light GGX/Smith/SSS/Fill math!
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
        vec3 celAmbient = mix(groundAmbient, skyAmbient, hemiMix) * albedo * 0.76;
        color = (celAmbient + (albedo / PI) * keyColor * toon * shadowTint * 0.92 + vec3(celSpec + celRim) * keyColor * 0.35) * lightScale;
    } else {
        float NDF_key = DistributionGGX(N, H_key, roughness);
        float G_key = GeometrySmith(N, V, L_key, roughness);
        vec3 F_key = fresnelSchlick(max(dot(H_key, V), 0.0), F0);
        vec3 kD_key = (vec3(1.0) - F_key) * (1.0 - metallic);
        vec3 spec_key = (NDF_key * G_key * F_key) / (4.0 * NdotV * NdotL_key + 0.0001);
        if (isFoliage) spec_key *= 0.25;

        bool useTwoSidedLeaf = isTwoSidedFoliage || (isFoliage && uIsWorldScene != 0);
        float leafNdotL = useTwoSidedLeaf ? mix(NdotL_key, clamp((NdotL_key_raw + 0.45) / 1.45, 0.0, 1.0), 0.55) : NdotL_key;
        vec3 sssContribution = vec3(0.0);
        if (uEnableSubsurface != 0 && texturesOn && !farMaskedLod && !isOctImpostor) {
            if (useTwoSidedLeaf) {
                vec3 foliageSssColor = max(albedo, vec3(0.02)) * 0.78;
                sssContribution = twoSidedFoliageTransmission(N, V, L_key, keyColor, foliageSssColor);
            } else if (uIsWorldScene == 0 || isFoliage) {
                float warmth = clamp((albedo.r - albedo.b) * 1.8 + 0.15, 0.0, 1.0);
                float sssMask = (1.0 - metallic) * mix(0.25, 1.0, warmth);
                float lumaSuppress = isFoliage ? 1.0 : clamp(1.15 - diffuseLum * 0.90, 0.18, 1.0);
                sssMask *= lumaSuppress;
                float wrapNdotL = clamp((NdotL_key_raw + 0.45) / 1.45, 0.0, 1.0);
                float terminator = smoothstep(-0.35, 0.25, NdotL_key_raw) * (1.0 - smoothstep(0.05, 0.65, NdotL_key_raw));
                float backDot = clamp(dot(V, -L_key + N * 0.35), 0.0, 1.0);
                float backScatter = (backDot * backDot * backDot) * 0.35;
                vec3 sssTint = isFoliage ? vec3(0.55, 0.95, 0.25) : vec3(1.0, 0.34, 0.20);
                sssContribution = (albedo * sssTint * (terminator * 0.42 + backScatter) + albedo * max(wrapNdotL - NdotL_key, 0.0) * 0.22) * sssMask * keyColor / PI;
            }
        }

        float keyShadowFloor = (uIsWorldScene == 0)
            ? ((uCustomEnvActive != 0) ? clamp(uCustomShadowLift, 0.08, 0.45) : 0.16)
            : ((isFoliage || isRockSurface) ? 0.38 : 0.20);
        vec3 Lo_key = ((kD_key * albedo / PI) * keyColor * leafNdotL + spec_key * keyColor * NdotL_key) * mix(keyShadowFloor, 1.0, shadowVisibility)
                    + sssContribution * mix((useTwoSidedLeaf || isOctImpostor) ? 0.55 : keyShadowFloor, 1.0, shadowVisibility);

        float NdotL_fill = max(dot(N, L_fill), 0.0);
        vec3 Lo_fill;
        vec3 H_fill = vec3(0.0);
        if (farMaskedLod || isOctImpostor || isRockSurface || isMatteSurface || roughness > 0.78) {
            Lo_fill = ((1.0 - metallic) * albedo / PI) * fillColor * NdotL_fill;
        } else {
            H_fill = normalize(V + L_fill);
            float NDF_fill = DistributionGGX(N, H_fill, roughness);
            float G_fill = GeometrySmith(N, V, L_fill, roughness);
            vec3 F_fill = fresnelSchlick(max(dot(H_fill, V), 0.0), F0);
            vec3 spec_fill = (NDF_fill * G_fill * F_fill) / (4.0 * NdotV * NdotL_fill + 0.0001);
            if (isFoliage) spec_fill *= 0.20;
            Lo_fill = ((vec3(1.0) - F_fill) * (1.0 - metallic) * albedo / PI + spec_fill * 0.5) * fillColor * NdotL_fill;
        }
        Lo_fill *= mix(1.0, 0.58, clamp(caveCeiling * 0.72 + caveWall, 0.0, 1.0));

        vec3 Lo_rim = vec3(0.0);
        if (uEnableRimLight != 0 && uRimLightStrength > 0.001 && !farMaskedLod && !isOctImpostor) {
            float fresnelRim = pow(clamp(1.0 - NdotV, 0.0, 1.0), 3.4);
            float rimFacing = max(dot(N, L_rim) * 0.5 + 0.5, 0.0);
            float roughDamp = pow(clamp(1.0 - roughness, 0.0, 1.0), 1.35);
            float surfaceAtten = isFoliage ? 0.14 : ((isRockSurface || isMatteSurface) ? 0.16 : (uIsWorldScene != 0 ? 0.65 : 1.0));
            float roughRim = (uIsWorldScene != 0) ? mix(0.12, 0.90, roughDamp) : mix(0.24, 1.0, roughDamp);
            Lo_rim = rimColor * uRimLightStrength * fresnelRim * rimFacing * roughRim * mix(vec3(1.0), albedo, 0.35) * surfaceAtten * mix(0.4, 1.0, shadowVisibility);
        }

        float aoFactor = mix(0.55, 1.0, matAo);
        vec3 envDiffuse = (useTwoSidedLeaf
            ? mix(groundAmbient, skyAmbient, 0.35 + 0.65 * hemiMix) * albedo * 1.28
            : mix(groundAmbient, skyAmbient, hemiMix) * albedo * (1.0 - metallic * 0.7)) * aoFactor;
        vec3 F_env = (isFoliage || isRockSurface || isMatteSurface)
            ? (fresnelSchlickRoughness(NdotV, F0, roughness) * (1.0 - roughness * 0.85))
            : EnvBRDFApprox(F0, roughness, NdotV);
        float envSpecScale = isFoliage ? 0.10 : (isRockSurface ? 0.08 : (isMatteSurface ? 0.12 : ((uIsWorldScene == 0) ? mix(0.36, 1.30, metallic) : mix(0.32, 0.80, metallic))));
        vec3 envSpecular = envReflect * F_env * envSpecScale;
        vec3 clearCoatLobe = vec3(0.0);
        if (!isFoliage && !isRockSurface && !farMaskedLod && !isOctImpostor) {
            float coatWeight = float((mEmPad.y >> 8u) & 255u) / 255.0;
            if (coatWeight > 0.01) {
                float coatRough = float((mEmPad.y >> 16u) & 255u) / 255.0;
                vec3 H_fill_cc = (dot(H_fill, H_fill) > 0.01) ? H_fill : normalize(V + L_fill);
                vec3 coatEnv = (uIsWorldScene == 0)
                    ? sampleEnvIBL(R, clamp(coatRough, 0.03, 0.65), uCustomEnvActive, uCustomEnvSkyTop, uCustomEnvSkyHorizon, uCustomEnvGroundBounce)
                    : envReflect;
                clearCoatLobe = computeClearCoatLobe(N, V, L_key, H_key, L_fill, H_fill_cc,
                    keyColor, fillColor, coatEnv, NdotV, NdotL_key, NdotL_fill, shadowVisibility, coatWeight, coatRough);
            }
        }
        color = (envDiffuse + envSpecular + clearCoatLobe + Lo_key + Lo_fill + Lo_rim) * lightScale;
    }

    if (isUnlit && uViewMode == 0) {
        vec3 emColUnlit = uMaterials[matIdx].emissiveColor.rgb;
        color = ((mFlags & (1u << 24u)) == 0u && dot(emColUnlit, vec3(1.0)) > 0.01)
            ? max(albedo, emColUnlit * 0.85)
            : albedo;
    }

    if (texturesOn) {
        vec3 emCol = uMaterials[matIdx].emissiveColor.rgb;
        if (sfxEmissiveMask > 0.02) {
            float nightFactor = getAtmosphereNightFactor();
            float dayAtten = (uIsWorldScene != 0) ? mix(0.10, 1.25, nightFactor) : 1.0;
            color += emCol * sfxEmissiveMask * dayAtten;
        }
        if ((mFlags & (1u << 24u)) != 0u) {
            vec3 emRaw = sampleHandleWithMip(uMaterials[matIdx].emissive).rgb;
            if ((mEmPad.x & 2u) != 0u) {
                color += evaluateVehicleLightMask(emRaw);
            } else {
                vec3 emTex = pow(max(emRaw, vec3(0.0)), vec3(2.2));
                color += clamp(emTex * emCol, vec3(0.0), vec3(2.5));
            }
        }
    }

    color = atmFinalizeLitColor(color);

    color = applyUe5AtmosphereFog(color, fPosition, fCameraPosition, fragCamDist, texturesOn);

    // 4-level AO mask encoded in alpha: 1.0=solid, 0.67=trees/bushes, 0.33=grass, 0.0=wheat/crops
    float outAlpha = doGrassRvt ? 0.33 : (isFoliage ? 0.67 : 1.0);
    bool isAdditiveVfx = ((mFlags & (1u << 26u)) != 0u);
    if (texturesOn && uTranslucent != 0 && isFogCloudMat && !isVolumetricOverlay) {
        vec4 sea = evaluateLowCloudSea(fPosition, fNormal, V, fCameraPosition, fragCamDist, computeDepthFade(165.0));
        if (sea.a < 0.015) discard;
        FragColor = sea;
        return;
    }
    if (texturesOn && uTranslucent != 0 && isVolumetricOverlay) {
        // UE5 MD_Volume / Buzzcool_Overlay: soft wispy smoke/haze with depth fade (never solid opaque or fresnel glass!)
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
    if (texturesOn && uTranslucent != 0 && isSplineRoad) {
        // Spline roads / dirt paths: soft organic edge blend + authentic UE5 IsEnd / InvertEnd cap feathering (M_DirtPath_Vega_End / _End_Inverted)!
        float edgeN = sin(fPosition.x * 0.62 + sin(fPosition.z * 0.47) * 1.4) * 0.055;
        float fineN = sin(fPosition.x * 2.1 - fPosition.z * 1.7) * 0.035;
        float uvX = smoothstep(0.0, 0.24, fTexCoord.x + edgeN) * smoothstep(0.0, 0.24, 1.0 - fTexCoord.x - edgeN);
        uint dirtEndMode = (mEmPad.y >> 25u) & 3u;
        float endFade = 1.0;
        if (dirtEndMode == 1u) {
            // M_DirtPath_*_End (IsEnd): smoothly feather to 0 along V -> 0 with organic soil edge breakup
            float vClamped = clamp(fTexCoord.y, 0.0, 1.0);
            endFade = smoothstep(0.04, 0.62, vClamped + edgeN * 1.1 + fineN);
        } else if (dirtEndMode == 2u) {
            // M_DirtPath_*_End_Inverted (IsEnd + InvertEnd): smoothly feather to 0 along V -> 1
            float vClamped = clamp(1.0 - fTexCoord.y, 0.0, 1.0);
            endFade = smoothstep(0.04, 0.62, vClamped + edgeN * 1.1 + fineN);
        } else {
            // Middle spline segment: full opacity across joins so adjacent segments never leave seams
            endFade = 1.0;
        }
        float vtxEdgeFade = (fVertexColor.a < 0.99) ? clamp(fVertexColor.a, 0.0, 1.0) : 1.0;
        float depthFadeRoad = computeDepthFade(0.85);
        float edgeMask = (uHasOpacityMask != 0) ? (alpha * uvX * endFade * vtxEdgeFade) : (uvX * endFade * vtxEdgeFade);
        float roadAlpha = smoothstep(0.03, 0.46, edgeMask) * mix(0.38, 1.0, depthFadeRoad);
        if (roadAlpha < 0.02) discard;
        FragColor = vec4(color, clamp(roadAlpha * 0.94, 0.0, 0.94));
        return;
    }
    if (texturesOn && uTranslucent != 0 && isAdditiveVfx) {
        // UE5 Additive VFX Glow (fire, beams, M_FarLights, M_Env_SlurpFalls_Eyes_Glow):
        // Honors vertex colors & real textured silhouettes; smooths only untextured cones/halos!
        vec3 emTint = uMaterials[matIdx].emissiveColor.xyz;
        vec3 baseVfx = diffuseSample * max(fVertexColor.rgb, vec3(0.0));
        vec3 vfxCol = (length(emTint) > 0.02) ? max(baseVfx * max(emTint, vec3(0.35)), emTint * 0.72) : baseVfx;
        float luma = clamp(dot(vfxCol, vec3(0.299, 0.587, 0.114)), 0.0, 2.0);
        bool hasRealDiffTex = ((mEmPad.x & 8u) != 0u);
        float radial = hasRealDiffTex
            ? 1.0
            : smoothstep(0.02, 0.36, fTexCoord.y) * smoothstep(0.98, 0.22, fTexCoord.y);
        float edgeFade = hasRealDiffTex
            ? mix(0.65, 1.0, clamp(NdotV, 0.0, 1.0))
            : pow(clamp(NdotV, 0.0, 1.0), 2.45);
        float depthFade = computeDepthFade(hasRealDiffTex ? 2.5 : 5.5);
        float vfxMask = (alpha < 0.96) ? alpha : max(luma, hasRealDiffTex ? 0.0 : 0.45);
        float dayGate = (uIsWorldScene != 0 && !hasRealDiffTex && uHasOpacityMask == 0 && length(emTint) < 0.02)
            ? getAtmosphereNightFactor()
            : 1.0;
        float peakCap = hasRealDiffTex ? 0.85 : 0.34;
        float vfxAlpha = clamp(vfxMask * radial * edgeFade * depthFade * dayGate * clamp(fVertexColor.a, 0.0, 1.0) * peakCap, 0.0, hasRealDiffTex ? 0.95 : 0.42);
        if (vfxAlpha < 0.012) discard;
        vec3 vfxOut = isHdrPipelineActive() ? pow(max(vfxCol * 1.25, vec3(0.0)), vec3(2.2)) : clamp(vfxCol * 1.25, vec3(0.0), vec3(2.2));
        FragColor = vec4(clamp(vfxOut, vec3(0.0), vec3(isHdrPipelineActive() ? 5.0 : 2.2)), vfxAlpha);
        return;
    }
    if (texturesOn && uEnableAlphaMask != 0 && uTranslucent != 0) {
        if (alpha < 0.02) discard;
        if (alpha < 0.96) {
            outAlpha = clamp(alpha, 0.0, 0.92);
        } else {
            float fresnelGlass = clamp(0.18 + 0.62 * pow(clamp(1.0 - NdotV, 0.0, 1.0), 3.0), 0.14, 0.88);
            float baseGlassAlpha = (uAlphaCutoff > 0.05 && uAlphaCutoff < 0.92) ? uAlphaCutoff : fresnelGlass;
            outAlpha = clamp(max(baseGlassAlpha, fresnelGlass * 0.85), 0.14, 0.90);
            vec3 gSkyRef = (uIsWorldScene != 0) ? mix(uAtmSkyHorizon.rgb, uAtmSkyZenith.rgb, clamp(R.y * 0.5 + 0.5, 0.0, 1.0)) : vec3(0.45, 0.58, 0.72);
            vec3 glassRefl = isHdrPipelineActive()
                ? mix(atmHdrFromLegacySrgb(gSkyRef), envReflect, 0.28)
                : mix(gSkyRef, envReflect, 0.28);
            color = mix(color, glassRefl, clamp(fresnelGlass * 0.38, 0.10, 0.42));
        }
    }

    FragColor = vec4(color, outAlpha);
}
