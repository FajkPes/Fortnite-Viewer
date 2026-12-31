#version 460 core

out vec4 FragColor;

in OUT_IN_VARIABLES {
    vec3 nearPoint;
    vec3 farPoint;
    vec3 cameraPos;
    mat4 proj;
    mat4 view;
    float near;
    float far;
} inVar;


uniform float u_GridScale1;
uniform float u_GridScale2;
uniform vec3 u_GridColor1;
uniform vec3 u_GridColor2;
uniform float u_FadeStart;
uniform float u_FadeEnd;
uniform int u_ShowGrid;
uniform int u_EnableSkyClouds;
uniform float u_CloudDensity;
uniform float u_SkyTime;
uniform float u_LightIntensity;
uniform vec3 u_BgColor;

#include "common_atmosphere.glsl"

vec3 evalAtmosphericSky(vec3 rayDir)
{
    return evaluateUe5CloudsAndSky(rayDir, u_CloudDensity, u_SkyTime, u_BgColor, true) * max(u_LightIntensity, 0.2);
}

vec4 grid(vec3 fragPos, float scale, vec3 color, float baseOpacity)
{
    vec2 coord = fragPos.xz * scale;
    vec2 derivative = fwidth(coord);

    vec2 gridUV = abs(fract(coord - 0.5) - 0.5) / derivative;
    float line = min(gridUV.x, gridUV.y);
    float opacity = (1.0 - min(line, 1.0)) * baseOpacity;

    float xAxis = 1.0 - min(abs(coord.y) / derivative.y, 1.0);
    float zAxis = 1.0 - min(abs(coord.x) / derivative.x, 1.0);

    // Axis colors
    vec3 axisColor = color;
    if (xAxis > 0.0)
        axisColor = vec3(1.0, 0.0, 0.0);
    else if (zAxis > 0.0)
        axisColor = vec3(0.15, 0.3, 1.0);

    float axisAlpha = max(xAxis, zAxis) * baseOpacity;

    vec3 finalColor = mix(color, axisColor, axisAlpha);
    float finalAlpha = max(opacity, axisAlpha);

    return vec4(finalColor, finalAlpha);
}

float computeDepth(vec3 pos) {
    vec4 clip_space_pos = inVar.proj * inVar.view * vec4(pos, 1.0);
    return (clip_space_pos.z / clip_space_pos.w) * 0.5 + 0.5;
}

float computeLinearDepth(vec3 pos) {
    vec4 clip_space_pos = inVar.proj * inVar.view * vec4(pos, 1.0);
    float clip_space_depth = (clip_space_pos.z / clip_space_pos.w) * 2.0 - 1.0;
    float linearDepth = (2.0 * inVar.near * inVar.far) / (inVar.far + inVar.near - clip_space_depth * (inVar.far - inVar.near));
    return linearDepth / inVar.far;
}
vec4 axisLines(vec3 fragPos, float baseOpacity)
{
    float dx = fwidth(fragPos.x);
    float dz = fwidth(fragPos.z);

    float xAxis = 1.0 - smoothstep(0.0, dx * 2.0, abs(fragPos.z));
    float zAxis = 1.0 - smoothstep(0.0, dz * 2.0, abs(fragPos.x));

    vec4 xColor = vec4(1.0, 0.0, 0.0, xAxis * baseOpacity);
    vec4 zColor = vec4(0.0, 0.0, 1.0, zAxis * baseOpacity);

    return xColor + zColor * (1.0 - xColor.a);
}

void main() {
    vec3 rayDir = normalize(inVar.farPoint - inVar.nearPoint);

    // 1. Check floor grid intersection if enabled
    if (u_ShowGrid != 0)
    {
        float t = -inVar.nearPoint.y / (inVar.farPoint.y - inVar.nearPoint.y);
        if (t > 0.0)
        {
            vec3 fragPos3D = inVar.nearPoint + t * (inVar.farPoint - inVar.nearPoint);
            float depth = computeDepth(fragPos3D);
            if (depth < 1.0)
            {
                float distanceToCamera = length(fragPos3D - inVar.cameraPos);
                float fadeFactor = 1.0 - smoothstep(u_FadeStart, u_FadeEnd, distanceToCamera);
                if (fadeFactor > 0.0)
                {
                    vec4 grid1 = grid(fragPos3D, u_GridScale1, u_GridColor1, 0.8 * fadeFactor);
                    vec4 grid2 = grid(fragPos3D, u_GridScale2, u_GridColor2, 0.6 * fadeFactor);
                    vec4 combinedGrid = grid1 + grid2 * (1.0 - grid1.a);
                    combinedGrid.a *= fadeFactor;
                    if (combinedGrid.a >= 0.01)
                    {
                        gl_FragDepth = depth;
                        if (u_EnableSkyClouds != 0)
                        {
                            vec3 skyBg = evalAtmosphericSky(rayDir);
                            vec3 outRgb = mix(skyBg, combinedGrid.rgb, combinedGrid.a);
                            FragColor = vec4(atmHdrFromLegacySrgb(outRgb), 1.0);
                        }
                        else
                        {
                            FragColor = vec4(atmHdrFromLegacySrgb(combinedGrid.rgb), combinedGrid.a);
                        }
                        return;
                    }
                }
            }
        }
    }

    // 2. Render procedural sky & cumulus clouds at far depth (1.0) where no geometry drew
    if (u_EnableSkyClouds != 0)
    {
        gl_FragDepth = 0.999999;
        FragColor = vec4(atmHdrFromLegacySrgb(evalAtmosphericSky(rayDir)), 1.0);
        return;
    }

    discard;
}