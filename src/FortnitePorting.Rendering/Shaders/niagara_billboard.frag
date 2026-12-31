#version 460 core

out vec4 FragColor;

in vec2 fUv;
in vec2 fUvNext;
in float fFrameBlend;
in vec3 fColor;
in float fAlpha;
in float fCamDist;
in float fKind;
in float fEmissiveGain;
in float fOpacity;
in vec3 fWorldPos;

uniform sampler2D uSpriteTex;
uniform int uHasSpriteTex;
uniform int uIsAdditive;
uniform int uViewMode;
uniform float uLightIntensity;
uniform vec2 uSubUv;
uniform vec3 uCamPos;
uniform sampler2D uSceneDepthTex;
uniform int uHasSceneDepth;
uniform vec2 uViewportSize;
uniform vec2 uCameraNearFar;

#include "common_atmosphere.glsl"

float linearizeVfxDepth(float d)
{
    float z = d * 2.0 - 1.0;
    return (2.0 * uCameraNearFar.x * uCameraNearFar.y) / max(uCameraNearFar.y + uCameraNearFar.x - z * (uCameraNearFar.y - uCameraNearFar.x), 0.0001);
}

void main()
{
    if (fAlpha <= 0.01) discard;

    // Soft circular fallback ONLY when untextured; real sprite atlases keep their authentic silhouettes
    vec2 cellUv = fract(fUv * max(uSubUv, vec2(1.0)));
    float softEdge = smoothstep(0.50, 0.24, max(abs(cellUv.x - 0.5), abs(cellUv.y - 0.5)));

    vec3 col;
    float mask;
    if (uHasSpriteTex != 0)
    {
        vec4 s0 = texture(uSpriteTex, fUv);
        vec4 s = (fFrameBlend > 0.01) ? mix(s0, texture(uSpriteTex, fUvNext), fFrameBlend) : s0;
        float luma = dot(s.rgb, vec3(0.299, 0.587, 0.114));
        mask = (uIsAdditive != 0) ? max(s.a, luma) : s.a;
        mask *= softEdge;
        col = s.rgb * fColor;
    }
    else
    {
        float radial = smoothstep(0.50, 0.14, length(cellUv - vec2(0.5)));
        mask = radial;
        col = fColor;
    }

    // Soft-particle intersection fade against scene depth
    float depthFade = 1.0;
    if (uHasSceneDepth != 0 && uViewportSize.x > 1.0)
    {
        vec2 screenUv = clamp(gl_FragCoord.xy / uViewportSize, vec2(0.001), vec2(0.999));
        float sceneZ = linearizeVfxDepth(texture(uSceneDepthTex, screenUv).r);
        float fragZ = linearizeVfxDepth(gl_FragCoord.z);
        depthFade = smoothstep(0.0, 2.2, sceneZ - fragZ);
    }

    float night = getAtmosphereNightFactor();
    bool isEmissiveKind = (uIsAdditive != 0) || (fKind > 2.5 && fKind < 3.5) || (fKind > 5.5);
    float todLit = isEmissiveKind ? mix(1.05, 1.32, night) : mix(0.96, 0.44, night);
    col *= todLit * fEmissiveGain * max(uLightIntensity, 0.20);
    if (uIsAdditive == 0)
    {
        col = atmHdrFromLegacySrgb(col);
        col = applyUe5AtmosphereFog(col, fWorldPos, uCamPos, fCamDist, true);
    }
    else if (isHdrPipelineActive())
    {
        col = pow(max(col, vec3(0.0)), vec3(2.2));
    }

    float peakOpacity = (uIsAdditive != 0) ? 0.78 : (fKind < 0.5 ? 0.52 : (fKind < 2.5 ? 0.42 : (fKind > 4.5 && fKind < 5.5 ? 0.68 : 0.58)));
    float finalAlpha = clamp(mask * fAlpha * depthFade * peakOpacity * fOpacity, 0.0, 0.94);
    if (finalAlpha < 0.012) discard;
    if (uViewMode == 7) { FragColor = vec4(0.0625, 0.0, 0.0, 1.0); return; }

    FragColor = vec4(clamp(col, vec3(0.0), vec3(isHdrPipelineActive() ? 6.0 : 3.2)), finalAlpha);
}
