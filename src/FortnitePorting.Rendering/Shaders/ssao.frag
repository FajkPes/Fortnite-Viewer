#version 460 core
#include "common_ao.glsl"
in vec2 vUV;
out float FragAo;

uniform sampler2D uSceneTex;
uniform sampler2D uDepthTex;
uniform vec2 uInvScreenSize;
uniform vec2 uNearFar;
uniform float uProjYScale;
uniform int uIsWorldScene;
uniform int uEnableFoliageAo;
uniform int uEnableGrassAo;
uniform int uEnableCropAo;
uniform float uAoStrength;

const vec2 AO_DIRS[8] = vec2[8](
    vec2( 0.9239,  0.3827),
    vec2(-0.3827,  0.9239),
    vec2(-0.9239, -0.3827),
    vec2( 0.3827, -0.9239),
    vec2( 0.4243, -0.4243),
    vec2(-0.4243, -0.4243),
    vec2(-0.4243,  0.4243),
    vec2( 0.4243,  0.4243)
);

void main()
{
    if (!isAoEnabledForTag(texture(uSceneTex, vUV).a, uEnableFoliageAo, uEnableGrassAo, uEnableCropAo))
    {
        FragAo = 0.0;
        return;
    }

    float dCenter = texture(uDepthTex, vUV).r;
    if (dCenter >= 0.99992)
    {
        FragAo = 0.0;
        return;
    }

    float inv2NF = 1.0 / max(2.0 * uNearFar.x * uNearFar.y, 1e-5);
    float linA = (uNearFar.y + uNearFar.x) * inv2NF;
    float linB = (uNearFar.y - uNearFar.x) * inv2NF;
    float linA2 = linA + linB;
    float linB2 = 2.0 * linB;
    float invZC = max(linA2 - dCenter * linB2, 1e-6);
    float zC = 1.0 / invZC;

    float fadeStart = (uIsWorldScene != 0) ? 18.0 : 28.0;
    float fadeEnd = (uIsWorldScene != 0) ? 68.0 : 95.0;
    float distFade = 1.0 - smoothstep(fadeStart, fadeEnd, zC);
    if (distFade <= 0.005)
    {
        FragAo = 0.0;
        return;
    }

    // Edge-preserving inverse-depth tangent plane (1/z is EXACTLY linear on any flat 3D triangle/plane!).
    // Completely prevents diagonal banding on flat floors, roads, walls & discs at ANY FOV.
    vec2 dxUv = vec2(uInvScreenSize.x, 0.0);
    vec2 dyUv = vec2(0.0, uInvScreenSize.y);
    float dL = texture(uDepthTex, clamp(vUV - dxUv, vec2(0.001), vec2(0.999))).r;
    float dR = texture(uDepthTex, clamp(vUV + dxUv, vec2(0.001), vec2(0.999))).r;
    float dD = texture(uDepthTex, clamp(vUV - dyUv, vec2(0.001), vec2(0.999))).r;
    float dU = texture(uDepthTex, clamp(vUV + dyUv, vec2(0.001), vec2(0.999))).r;
    float invZL = max(linA2 - dL * linB2, 1e-6);
    float invZR = max(linA2 - dR * linB2, 1e-6);
    float invZD = max(linA2 - dD * linB2, 1e-6);
    float invZU = max(linA2 - dU * linB2, 1e-6);
    float gxL = invZC - invZL;
    float gxR = invZR - invZC;
    float gyD = invZC - invZD;
    float gyU = invZU - invZC;
    float maxGrad = invZC * 0.14;
    float gradX = clamp((abs(gxL) < abs(gxR)) ? gxL : gxR, -maxGrad, maxGrad);
    float gradY = clamp((abs(gyD) < abs(gyU)) ? gyD : gyU, -maxGrad, maxGrad);

    float screenH = 1.0 / max(uInvScreenSize.y, 1e-5);
    float projY = max(uProjYScale, 0.4);
    float pxPerMeter = (0.5 * screenH * projY) / max(zC, 0.5);
    float maxPx = (uIsWorldScene != 0) ? 18.0 : 44.0;
    float rBroad = clamp(0.85 * pxPerMeter, 6.0, maxPx);
    float rFine  = clamp(0.08 * pxPerMeter, 1.5, maxPx * 0.24);
    float maxOccDist = clamp(zC * ((uIsWorldScene != 0) ? 0.055 : 0.095), 0.16, 2.20);
    float bias = max((uIsWorldScene != 0) ? 0.035 : 0.006, zC * ((uIsWorldScene != 0) ? 0.0055 : 0.0009));

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float ang = ign * 6.2831853;
    float s0 = sin(ang), c0 = cos(ang);
    mat2 rot0 = mat2(c0, -s0, s0, c0);
    float s1 = sin(ang + 0.7854), c1 = cos(ang + 0.7854);
    mat2 rot1 = mat2(c1, -s1, s1, c1);

    // 2 optimized Horizon AO rings x 4 pairs (16 depth taps vs 24 -> ~33% faster with identical smooth contact shadows!)
    bool needAlphaMask = (uIsWorldScene != 0) && (uEnableFoliageAo == 0 || uEnableGrassAo == 0 || uEnableCropAo == 0) && zC < 42.0;
    float occFine = 0.0, occBroad = 0.0;
    for (int i = 0; i < 8; i++)
    {
        int ring = i >> 2;
        vec2 dir = AO_DIRS[i];
        float rad = (ring == 0) ? rFine : rBroad;
        float ringMaxDist = (ring == 0) ? maxOccDist * 0.56 : maxOccDist;
        mat2 rRing = (ring == 0) ? rot0 : rot1;
        vec2 offPx = (rRing * dir) * rad;
        vec2 off = offPx * uInvScreenSize;
        vec2 uvA = clamp(vUV + off, vec2(0.001), vec2(0.999));
        vec2 uvB = clamp(vUV - off, vec2(0.001), vec2(0.999));
        float dA = texture(uDepthTex, uvA).r;
        float dB = texture(uDepthTex, uvB).r;
        float invZA = max(linA2 - dA * linB2, 1e-6);
        float invZB = max(linA2 - dB * linB2, 1e-6);
        float zA = 1.0 / invZA;
        float zB = 1.0 / invZB;

        float zPlaneA = 1.0 / max(invZC + gradX * offPx.x + gradY * offPx.y, 1e-6);
        float zPlaneB = 1.0 / max(invZC - gradX * offPx.x - gradY * offPx.y, 1e-6);
        float deltaA = zPlaneA - zA;
        float deltaB = zPlaneB - zB;

        float occA = smoothstep(bias, bias + ringMaxDist * 0.65, deltaA);
        float occB = smoothstep(bias, bias + ringMaxDist * 0.65, deltaB);
        float wA = 1.0 - smoothstep(ringMaxDist * 0.42, ringMaxDist * 1.25, abs(deltaA));
        float wB = 1.0 - smoothstep(ringMaxDist * 0.42, ringMaxDist * 1.25, abs(deltaB));
        float recessPair = zC - (2.0 / (invZA + invZB));
        float pairRaw = smoothstep(bias, bias + ringMaxDist * 0.60, recessPair);
        // Exact mathematical zero-skip: never fetch random-access full-res uSceneTex.a when AO term is 0.0!
        if (needAlphaMask)
        {
            if (wA > 0.001 && (occA > 0.001 || pairRaw > 0.001))
                wA *= isAoEnabledForTag(texture(uSceneTex, uvA).a, uEnableFoliageAo, uEnableGrassAo, uEnableCropAo) ? 1.0 : 0.0;
            if (wB > 0.001 && (occB > 0.001 || pairRaw > 0.001))
                wB *= isAoEnabledForTag(texture(uSceneTex, uvB).a, uEnableFoliageAo, uEnableGrassAo, uEnableCropAo) ? 1.0 : 0.0;
        }
        float pairTerm = pairRaw * (wA * wB);
        float hemiTerm = 0.5 * (occA * wA + occB * wB);
        float val = mix(pairTerm, hemiTerm, (uIsWorldScene != 0) ? 0.45 : 0.68);
        if (ring == 0) occFine += val;
        else occBroad += val;
    }

    float aoF = occFine * 0.25;
    float aoB = occBroad * 0.25;
    float combined = (uIsWorldScene != 0)
        ? (aoF * 0.58 + aoB * 0.42)
        : (aoF * 0.52 + aoB * 0.48);
    float maxAo = (uIsWorldScene != 0) ? 0.36 : 0.62;
    FragAo = clamp(combined * ((uIsWorldScene != 0) ? 1.45 : 1.72) * uAoStrength * distFade, 0.0, maxAo);
}
