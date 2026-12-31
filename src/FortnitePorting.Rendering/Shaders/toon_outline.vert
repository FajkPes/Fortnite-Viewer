#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec4 aNormal;
layout (location = 3) in vec2 aTexCoord;
layout (location = 6) in vec4 aBoneIndices0;
layout (location = 7) in vec4 aBoneIndices1;
layout (location = 8) in vec4 aBoneWeights0;
layout (location = 9) in vec4 aBoneWeights1;

out vec2 fTexCoord;

uniform mat4 uTransform;
uniform mat4 uView;
uniform mat4 uProjection;
uniform vec3 uCameraPosition;
uniform float uOutlineScale;

layout(std430, binding = 0) readonly buffer BoneBuffer {
    mat4 uBones[];
};

mat4 skinMatrix()
{
    float totalWeight =
        aBoneWeights0[0] + aBoneWeights0[1] + aBoneWeights0[2] + aBoneWeights0[3] +
        aBoneWeights1[0] + aBoneWeights1[1] + aBoneWeights1[2] + aBoneWeights1[3];

    if (totalWeight <= 0.0)
        return mat4(1.0);

    mat4 result = mat4(0.0);
    for (int i = 0; i < 4; i++)
    {
        float w0 = aBoneWeights0[i];
        if (w0 > 0.0)
            result += uBones[int(aBoneIndices0[i])] * w0;

        float w1 = aBoneWeights1[i];
        if (w1 > 0.0)
            result += uBones[int(aBoneIndices1[i])] * w1;
    }
    return result;
}

void main()
{
    mat4 skin = skinMatrix();
    vec4 finalPos = vec4(aPosition, 1.0) * skin;
    vec3 skinnedNormal = normalize((vec4(aNormal.xyz, 0.0) * skin).xyz);
    mat3 normalMat = transpose(inverse(mat3(uTransform)));
    vec3 worldNormal = normalize(skinnedNormal * normalMat);

    vec4 worldPos = finalPos * uTransform;
    float camDist = length(uCameraPosition - worldPos.xyz);
    // Crisp fine anime ink hull (1px at normal lobby distance, matching Fortnite.GG) scaled by user slider.
    float outlineThickness = clamp(camDist * 0.00050, 0.00036, 0.0019) * clamp(uOutlineScale, 0.0, 2.5);
    worldPos.xyz += worldNormal * outlineThickness;

    fTexCoord = aTexCoord;
    gl_Position = worldPos * uView * uProjection;
}
