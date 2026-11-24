#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 3) in vec2 aTexCoord;

out vec2 fTexCoord;
flat out uint fDrawId;

uniform mat4 uLightSpaceMatrix;

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

void main()
{
    mat4 model = uInstanceTransforms[uint(gl_BaseInstance) + uint(gl_InstanceID)];
    fTexCoord = aTexCoord;
    fDrawId = uint(gl_DrawID);
    gl_Position = vec4(aPosition, 1.0) * model * uLightSpaceMatrix;
}
