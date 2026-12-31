#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 3) in vec2 aTexCoord;

out vec2 fTexCoord;
flat out uint fDrawId;

uniform mat4 uLightSpaceMatrix;
uniform int uShadowAllowTreeWpo;
uniform vec3 fCameraPosition;
uniform float uWpoMaxDist;
uniform float uWpoTime;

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

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

layout(std430, binding = 2) readonly buffer MaterialBuffer {
    GpuMaterialData uMaterials[];
};

layout(std430, binding = 3) readonly buffer DrawMaterialBuffer {
    uint uDrawMaterialIds[];
};

void main()
{
    mat4 model = uInstanceTransforms[uint(gl_BaseInstance) + uint(gl_InstanceID)];
    uint drawId = uint(gl_DrawID);
    vec4 worldPos4 = vec4(aPosition, 1.0) * model;
    if (uShadowAllowTreeWpo != 0)
    {
        uint matIdx = uDrawMaterialIds[drawId] & 0x00FFFFFFu;
        if ((uMaterials[matIdx].emissivePad.y & (1u << 24u)) != 0u)
        {
            float dist = length(worldPos4.xyz - fCameraPosition);
            if (dist < uWpoMaxDist)
            {
                float fade = 1.0 - smoothstep(uWpoMaxDist * 0.72, uWpoMaxDist, dist);
                float canopyW = smoothstep(0.45, 3.20, aPosition.y) * fade;
                if (canopyW > 0.0001)
                {
                    float ph = uWpoTime * 1.45 + worldPos4.x * 0.22 + worldPos4.z * 0.19;
                    float gust = sin(ph) * 0.65 + sin(ph * 2.15 + worldPos4.y * 0.35) * 0.35;
                    float flutter = sin(uWpoTime * 3.4 + worldPos4.x * 1.3 + worldPos4.z * 1.1 + worldPos4.y * 0.9) * 0.032;
                    float amp = (0.14 * gust + flutter) * canopyW;
                    worldPos4.xyz += vec3(amp, -abs(amp) * 0.15, amp * 0.62);
                }
            }
        }
    }
    fTexCoord = aTexCoord;
    fDrawId = drawId;
    gl_Position = worldPos4 * uLightSpaceMatrix;
}
