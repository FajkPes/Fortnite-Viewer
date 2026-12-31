#version 460 core

in vec2 fTexCoord;

uniform sampler2D uDiffuseTex;
uniform sampler2D uMaskTex;
uniform int uHasDiffuseTex;
uniform int uHasMaskTex;
uniform int uAlphaCutout;

void main()
{
    if (uAlphaCutout != 0)
    {
        float alphaVal = (uHasMaskTex != 0)
            ? texture(uMaskTex, fTexCoord).r
            : (uHasDiffuseTex != 0 ? texture(uDiffuseTex, fTexCoord).a : 1.0);
        if (alphaVal < 0.35)
            discard;
    }
}
