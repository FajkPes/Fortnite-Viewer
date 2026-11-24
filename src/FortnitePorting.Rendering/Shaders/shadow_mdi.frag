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
};

layout(std430, binding = 2) readonly buffer MaterialBuffer {
    GpuMaterialData uMaterials[];
};

layout(std430, binding = 3) readonly buffer DrawMaterialBuffer {
    uint uDrawMaterialIds[];
};

void main()
{
    uint matIdx = uDrawMaterialIds[fDrawId];
    GpuMaterialData mat = uMaterials[matIdx];
    bool hasOpacity = (mat.flags & 8u) != 0u;
    uvec2 h = hasOpacity ? mat.opacityMask : mat.diffuse0;
    if (h.x != 0u || h.y != 0u)
    {
        float alpha = hasOpacity
            ? texture(sampler2D(h), fTexCoord).r
            : texture(sampler2D(h), fTexCoord).a;
        if (alpha < mat.alphaCutoff)
            discard;
    }
}
