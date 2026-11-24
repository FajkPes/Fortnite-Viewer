#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec3 aTangent;
layout (location = 3) in vec2 aTexCoord;
layout (location = 4) in float aMaterialLayer;

out vec3 fPosition;
out vec3 fNormal;
out vec3 fTangent;
out vec2 fTexCoord;
out float fMaterialLayer;
out float fMirrorFlip;
flat out uint fDrawId;

invariant gl_Position;

uniform mat4 uView;
uniform mat4 uProjection;

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

void main()
{
    mat4 model = uInstanceTransforms[uint(gl_BaseInstance) + uint(gl_InstanceID)];

    vec4 finalPos = vec4(aPosition, 1.0);
    mat3 m3 = mat3(model);
    vec3 c0 = cross(m3[1], m3[2]);
    vec3 c1 = cross(m3[2], m3[0]);
    vec3 c2 = cross(m3[0], m3[1]);
    float det = dot(m3[0], c0);
    float sgn = (det < 0.0) ? -1.0 : 1.0;
    mat3 normalMat = mat3(c0, c1, c2) * sgn;

    vec3 transformedNormal = normalize(aNormal * normalMat);
    vec3 transformedTangent = normalize(aTangent * m3);

    fMirrorFlip = sgn;
    fDrawId = uint(gl_DrawID);

    fPosition = vec3(finalPos * model);
    fNormal = transformedNormal;
    fTangent = transformedTangent;
    fTexCoord = aTexCoord;
    fMaterialLayer = aMaterialLayer;

    gl_Position = finalPos * model * uView * uProjection;
}
