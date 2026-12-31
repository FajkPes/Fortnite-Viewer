#version 460 core

layout(early_fragment_tests) in;

out vec4 FragColor;

in vec3 vNearPoint;
in vec3 vFarPoint;

uniform float u_CloudDensity;
uniform float u_SkyTime;
uniform float u_LightIntensity;
uniform vec3 u_BgColor;

#include "common_atmosphere.glsl"

void main()
{
    vec3 rayDir = normalize(vFarPoint - vNearPoint);
    vec3 sky = evaluateUe5CloudsAndSky(rayDir, u_CloudDensity, u_SkyTime, u_BgColor, true) * max(u_LightIntensity, 0.2);
    FragColor = vec4(atmHdrFromLegacySrgb(sky), 1.0);
}
