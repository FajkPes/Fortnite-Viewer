#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec4 aNormal;
layout (location = 2) in vec4 aTangent;
layout (location = 3) in vec2 aTexCoord;
layout (location = 4) in float aMaterialLayer;
layout (location = 5) in vec4 aVertexColor;


out vec3 fPosition;
out vec3 fNormal;
out vec3 fTangent;
out vec2 fTexCoord;
out float fMaterialLayer;
out float fMirrorFlip;
out float fBitangentSign;
out vec4 fVertexColor;

uniform mat4 uTransform;
uniform mat4 uView;
uniform mat4 uProjection;
uniform int uInstanced;
uniform int uInstanceOffset;

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

void main()
{
    mat4 model = (uInstanced != 0) ? uInstanceTransforms[uInstanceOffset + gl_InstanceID] : uTransform;

    vec4 finalPos = vec4(aPosition, 1.0);
    // Fast 3x3 cofactor/adjugate for normal matrix (10x faster than full 4x4 Gauss-Jordan inverse() per vertex!)
    mat3 m3 = mat3(model);
    vec3 c0 = cross(m3[1], m3[2]);
    vec3 c1 = cross(m3[2], m3[0]);
    vec3 c2 = cross(m3[0], m3[1]);
    float det = dot(m3[0], c0);
    float sgn = (det < 0.0) ? -1.0 : 1.0;
    mat3 normalMat = mat3(c0, c1, c2) * sgn;

    vec3 transformedNormal = normalize(aNormal.xyz * normalMat);
    vec3 transformedTangent = normalize(aTangent.xyz * m3);

    // Keep fMirrorFlip purely as matrix determinant sign for gl_FrontFacing face-winding flip;
    // keep TangentZ.W handedness separate in fBitangentSign so mirrored UVs NEVER invert N = -N!
    float tanSign = (aNormal.w < 0.0) ? -1.0 : 1.0;
    fMirrorFlip = sgn;
    fBitangentSign = sgn * tanSign;

    fPosition = vec3(finalPos * model);
    fNormal = transformedNormal;
    fTangent = transformedTangent;
    fTexCoord = aTexCoord;
    fMaterialLayer = aMaterialLayer;
    fVertexColor = aVertexColor;

    gl_Position = finalPos * model * uView * uProjection;
}