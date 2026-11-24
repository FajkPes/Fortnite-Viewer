#version 460 core
layout (location = 0) in vec3 aPosition;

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
    gl_Position = finalPos * model * uView * uProjection;
}
