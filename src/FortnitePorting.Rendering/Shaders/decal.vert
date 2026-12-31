#version 460 core

layout (location = 0) in vec3 aPos;

uniform mat4 uModel;
uniform mat4 uViewProj;

void main()
{
    gl_Position = vec4(aPos, 1.0) * uModel * uViewProj;
}
