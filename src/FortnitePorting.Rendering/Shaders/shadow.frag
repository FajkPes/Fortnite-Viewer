#version 460 core
in vec2 fTexCoord;

uniform sampler2D diffuse0;
uniform sampler2D opacityMask;
uniform int uAlphaMask;
uniform int uHasOpacityMask;
uniform float uAlphaCutoff;

void main()
{
    if (uAlphaMask != 0)
    {
        float alpha = (uHasOpacityMask != 0)
            ? texture(opacityMask, fTexCoord).r
            : texture(diffuse0, fTexCoord).a;
        if (alpha < uAlphaCutoff)
            discard;
    }
}
