#version 460 core
out vec4 FragColor;

in vec2 fTexCoord;

uniform sampler2D diffuse0;
uniform int uHasAlphaMask;
uniform float uAlphaCutoff;
uniform int uHdrActive;
uniform vec3 uBaseColorTint;

#include "common_atmosphere.glsl"

void main()
{
    vec4 tex = texture(diffuse0, fTexCoord);
    if (uHasAlphaMask != 0 && tex.a < max(uAlphaCutoff, 0.25))
        discard;

    vec3 albedoSrgb = clamp(tex.rgb * uBaseColorTint, vec3(0.0), vec3(1.0));
    // Tinted dark charcoal anime ink calibrated in display space (no crushed pitch-black holes!)
    vec3 inkSrgb = albedoSrgb * 0.16 + vec3(0.024, 0.020, 0.032);
    FragColor = vec4(atmHdrFromLegacySrgb(inkSrgb), 1.0);
}
