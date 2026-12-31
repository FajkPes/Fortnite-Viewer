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
        float alpha;
        if (uHasOpacityMask != 0)
        {
            vec4 opTex = texture(opacityMask, fTexCoord);
            alpha = (uHasOpacityMask == 2) ? opTex.g : (uHasOpacityMask == 3) ? opTex.b : opTex.r;
        }
        else
        {
            alpha = texture(diffuse0, fTexCoord).a;
        }
        if (alpha < uAlphaCutoff)
            discard;
    }
}
