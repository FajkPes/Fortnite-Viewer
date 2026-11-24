#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 3) in vec2 aTexCoord;

out vec2 fTexCoord;

uniform mat4 uTransform;
uniform mat4 uLightSpaceMatrix;
uniform int uInstanced;
uniform int uInstanceOffset;

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

void main()
{
    mat4 model = (uInstanced != 0) ? uInstanceTransforms[uInstanceOffset + gl_InstanceID] : uTransform;
    fTexCoord = aTexCoord;
    gl_Position = vec4(aPosition, 1.0) * model * uLightSpaceMatrix;
}
