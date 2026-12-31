#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 3) in vec2 aTexCoord;
layout (location = 6) in vec4 aBoneIndices0;
layout (location = 7) in vec4 aBoneIndices1;
layout (location = 8) in vec4 aBoneWeights0;
layout (location = 9) in vec4 aBoneWeights1;

out vec2 fTexCoord;

uniform mat4 uTransform;
uniform mat4 uLightSpaceMatrix;
uniform int uInstanced;
uniform int uInstanceOffset;
uniform int uSkinned;

layout(std430, binding = 0) readonly buffer Bones {
    mat4 BoneMatrices[];
};

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

void main()
{
    mat4 model = (uInstanced != 0) ? uInstanceTransforms[uInstanceOffset + gl_InstanceID] : uTransform;
    vec4 localPos = vec4(aPosition, 1.0);
    if (uSkinned != 0)
    {
        float totalWeight =
            aBoneWeights0[0] + aBoneWeights0[1] + aBoneWeights0[2] + aBoneWeights0[3] +
            aBoneWeights1[0] + aBoneWeights1[1] + aBoneWeights1[2] + aBoneWeights1[3];
        if (totalWeight > 0.0)
        {
            mat4 skinMat = mat4(0.0);
            for (int i = 0; i < 4; i++)
            {
                float w0 = aBoneWeights0[i];
                if (w0 > 0.0)
                    skinMat += BoneMatrices[int(aBoneIndices0[i])] * w0;
                float w1 = aBoneWeights1[i];
                if (w1 > 0.0)
                    skinMat += BoneMatrices[int(aBoneIndices1[i])] * w1;
            }
            localPos = localPos * skinMat;
        }
    }
    fTexCoord = aTexCoord;
    gl_Position = localPos * model * uLightSpaceMatrix;
}
