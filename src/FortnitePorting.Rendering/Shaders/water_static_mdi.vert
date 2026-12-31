#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec4 aNormal;

out vec3 fPosition;
out vec3 fNormal;
flat out vec3 fWaterTint;

uniform mat4 uView;
uniform mat4 uProjection;

struct StaticWaterInstance {
    mat4 model;
    vec4 baseColorTint;
};

layout(std430, binding = 5) readonly buffer StaticWaterBuffer {
    StaticWaterInstance uStaticWater[];
};

void main()
{
    uint instId = uint(gl_BaseInstance) + uint(gl_InstanceID);
    StaticWaterInstance inst = uStaticWater[instId];
    mat4 model = inst.model;

    vec4 finalPos = vec4(aPosition, 1.0);
    mat3 m3 = mat3(model);
    vec3 c0 = cross(m3[1], m3[2]);
    vec3 c1 = cross(m3[2], m3[0]);
    vec3 c2 = cross(m3[0], m3[1]);
    float det = dot(m3[0], c0);
    float sgn = (det < 0.0) ? -1.0 : 1.0;
    mat3 normalMat = mat3(c0, c1, c2) * sgn;

    fPosition = vec3(finalPos * model);
    fNormal = normalize(aNormal.xyz * normalMat);
    fWaterTint = inst.baseColorTint.rgb;
    gl_Position = finalPos * model * uView * uProjection;
}
