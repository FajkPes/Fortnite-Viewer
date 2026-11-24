#version 460 core
layout (location = 0) in vec3 aPosition;

invariant gl_Position;

uniform mat4 uTransform;
uniform mat4 uView;
uniform mat4 uProjection;

void main()
{
    vec4 finalPos = vec4(aPosition, 1.0);
    gl_Position = finalPos * uTransform * uView * uProjection;
}
