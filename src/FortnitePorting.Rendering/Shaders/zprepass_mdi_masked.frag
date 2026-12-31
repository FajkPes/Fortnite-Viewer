#version 460 core
#extension GL_ARB_bindless_texture : require

in vec3 fPosition;
in vec2 fTexCoord;
in float fMaterialLayer;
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

uniform vec3 fCameraPosition;
uniform int uTextureMipMode;
uniform int uSmartFoliageOverdraw;

float g_mipBias = 0.0;

vec4 sampleHandle(uvec2 h)
{
    if (h.x == 0u && h.y == 0u) return vec4(1.0);
    sampler2D tex = sampler2D(h);
    if (uTextureMipMode == 1) return textureLod(tex, fTexCoord, 1.0);
    if (uTextureMipMode == 2) return textureLod(tex, fTexCoord, 2.0);
    if (uTextureMipMode == 3) return textureLod(tex, fTexCoord, 0.0);
    return texture(tex, fTexCoord, g_mipBias);
}

void main()
{
    uint matIdx = uDrawMaterialIds[fDrawId] & 0x00FFFFFFu;
    uint mFlags = uMaterials[matIdx].flags;

    bool useLayers = (mFlags & 1u) != 0u;
    int uHasOpacityMask = ((mFlags & 8u) != 0u) ? 1 : 0;
    int maxLayer = int((mFlags >> 4u) & 15u);
    int uOpacityCh = int((mFlags >> 12u) & 3u);
    int uOpacityLayers = int((mFlags >> 14u) & 15u);
    int uSfxLayer2Mode = int((mFlags >> 18u) & 3u);

    int layer = (useLayers && uSfxLayer2Mode == 0) ? clamp(int(floor(fMaterialLayer + 0.001)), 0, max(maxLayer - 1, 0)) : 0;
    bool layerUsesOpacity = (uOpacityLayers == 0) || ((uOpacityLayers & (1 << layer)) != 0);
    if (!layerUsesOpacity)
        return;

    bool isOctImpostorMat = (mFlags & (1u << 27u)) != 0u;
    float fragCamDist = length(fCameraPosition - fPosition);
    // Match shader_mdi.frag g_mipBias identically so Z-prepass and color pass never disagree and punch cyan holes!
    g_mipBias = isOctImpostorMat
        ? (-1.6 + smoothstep(260.0, 960.0, fragCamDist) * 2.2)
        : (smoothstep(48.0, 420.0, fragCamDist) * 1.1);
    float alpha = 1.0;
    if (isOctImpostorMat) {
        vec4 diffTex = sampleHandle(uMaterials[matIdx].diffuse0);
        alpha = diffTex.a;
        if (alpha > 0.995 && (uMaterials[matIdx].normal0.x != 0u || uMaterials[matIdx].normal0.y != 0u)) {
            float nAlpha = sampleHandle(uMaterials[matIdx].normal0).a;
            if (nAlpha < 0.995) alpha = nAlpha;
        }
        if (alpha > 0.995 && dot(diffTex.rgb, vec3(1.0)) < 0.03) alpha = 0.0;
    } else if (uHasOpacityMask != 0) {
        vec4 opTex = sampleHandle(uMaterials[matIdx].opacityMask);
        alpha = (uOpacityCh == 1) ? opTex.g : (uOpacityCh == 2) ? opTex.b : opTex.r;
    } else {
        uvec2 diffH = (layer == 0) ? uMaterials[matIdx].diffuse0 : (layer == 1) ? uMaterials[matIdx].diffuse1 : (layer == 2) ? uMaterials[matIdx].diffuse2 : uMaterials[matIdx].diffuse3;
        alpha = sampleHandle(diffH).a;
    }

    float distPreserve = smoothstep(24.0, 135.0, fragCamDist);
    float rawCutoff = uMaterials[matIdx].alphaCutoff;
    float preservedAlpha = clamp(alpha * mix(1.0, uSmartFoliageOverdraw != 0 ? 1.28 : 1.45, distPreserve), 0.0, 1.0);
    float baseCut = uSmartFoliageOverdraw != 0 ? clamp(rawCutoff + 0.06, 0.25, 0.62) : rawCutoff;
    float effectiveCutoff = mix(baseCut, min(baseCut, uSmartFoliageOverdraw != 0 ? 0.28 : 0.16), distPreserve);
    if (preservedAlpha < effectiveCutoff)
        discard;
}
