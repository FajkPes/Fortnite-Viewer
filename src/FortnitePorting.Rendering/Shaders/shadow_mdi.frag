#version 460 core
#extension GL_ARB_bindless_texture : require

in vec2 fTexCoord;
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

void main()
{
    uint matIdx = uDrawMaterialIds[fDrawId] & 0x00FFFFFFu;
    uint mFlags = uMaterials[matIdx].flags;
    bool hasOpacity = (mFlags & 8u) != 0u;
    uint opCh = (mFlags >> 12u) & 3u;
    uvec2 h = hasOpacity ? uMaterials[matIdx].opacityMask : uMaterials[matIdx].diffuse0;
    if (h.x != 0u || h.y != 0u)
    {
        // Use mip-zero in shadow maps too so distant tree canopies keep full shadow coverage
        vec4 texVal = textureLod(sampler2D(h), fTexCoord, 0.0);
        float alpha = hasOpacity
            ? ((opCh == 1u) ? texVal.g : (opCh == 2u) ? texVal.b : texVal.r)
            : texVal.a;
        if (alpha < min(uMaterials[matIdx].alphaCutoff, 0.35))
            discard;
    }
}
