#version 460 core
layout (location = 0) in vec3 aPosition;

out vec3 fPosition;

uniform mat4 uTransform;
uniform mat4 uView;
uniform mat4 uProjection;

void main()
{
    vec4 worldPos = vec4(aPosition, 1.0) * uTransform;
    fPosition = worldPos.xyz;
    gl_Position = worldPos * uView * uProjection;
}
