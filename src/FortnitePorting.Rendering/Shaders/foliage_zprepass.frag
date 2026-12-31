#version 460 core

in vec2 fTexCoord;
in float fIsFlower;

uniform sampler2D uGrassDetailTex;
uniform int uHasGrassTex;
uniform int uHasGrassAlpha;

void main()
{
    if (uHasGrassTex != 0 && uHasGrassAlpha != 0 && fIsFlower < 0.5)
    {
        if (texture(uGrassDetailTex, fTexCoord).a < 0.35)
            discard;
    }
}
