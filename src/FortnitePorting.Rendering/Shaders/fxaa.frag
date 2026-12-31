#version 460 core
#include "common_ao.glsl"
#include "common_aces.glsl"
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uSceneTex;
uniform sampler2D uDepthTex;
uniform sampler2D uAoTex;
uniform sampler2D uBloomTex;
uniform sampler2D uStreakTex;
uniform sampler2D uColorLutTex;
uniform int uHasColorLut;
uniform float uLutStrength;
uniform vec2 uInvScreenSize;
uniform int uOverdrawMode;
uniform int uCelShading;
uniform int uEnableAo;
uniform int uEnableFoliageAo;
uniform int uEnableGrassAo;
uniform int uEnableCropAo;
uniform float uAoStrength;
uniform vec2 uNearFar;
uniform float uProjYScale;
uniform int uIsWorldScene;
uniform int uIsLobbyScene;
uniform int uEnablePostProcess;
uniform float uBloomStrength;
uniform float uGlareStreaksStrength;
uniform float uGodRaysStrength;
uniform float uVignetteStrength;
uniform vec3 uColorGrade; // x=Brightness, y=Contrast, z=Saturation (default 1,1,1 = exact identity)
uniform int uUseScenePpv;
uniform vec3 uPpvGain;
uniform vec3 uPpvGamma;
uniform vec3 uPpvContrast;
uniform vec3 uPpvSaturation;
uniform vec3 uPpvOffset;
uniform vec4 uPpvFilm; // slope, toe, shoulder, whiteClip
uniform int uVolumetricMode;
uniform vec3 uSunScreenPos; // xy = UV, z = facing weight (0 = behind camera)
uniform vec3 uSunTint;
uniform float uRainStrength;
uniform float uClockSec;
uniform float uUnderwaterDepth;
uniform int uUnderwaterIsSlurp;
uniform float uNightFactor;
uniform mat4 uViewProj;
uniform mat4 uInvViewProj;
uniform vec3 uKeyLightDir;
uniform int uHdrActive;
uniform int uEnableContactShadows;
uniform float uContactShadowStrength;
uniform float uContactShadowDistScale;
uniform float uWaterLevel;

float uwCausticCell(vec2 p, float t)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    float minD = 1.0;
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            vec2 n = vec2(float(x), float(y));
            vec2 cell = i + n;
            vec2 h = fract(sin(vec2(dot(cell, vec2(127.1, 311.7)), dot(cell, vec2(269.5, 183.3)))) * 43758.5453);
            vec2 pt = 0.5 + 0.42 * sin(t * 1.1 + 6.2831853 * h);
            vec2 diff = n + pt - f;
            minD = min(minD, dot(diff, diff));
        }
    }
    return sqrt(minD);
}

float linearizeDepth(float depth01)
{
    float z = depth01 * 2.0 - 1.0;
    return (2.0 * uNearFar.x * uNearFar.y) / max(uNearFar.y + uNearFar.x - z * (uNearFar.y - uNearFar.x), 0.0001);
}

const vec2 AO_TAPS[8] = vec2[8](
    vec2( 0.9239,  0.3827),
    vec2(-0.3827,  0.9239),
    vec2(-0.9239, -0.3827),
    vec2( 0.3827, -0.9239),
    vec2( 0.4243, -0.4243),
    vec2(-0.4243, -0.4243),
    vec2(-0.4243,  0.4243),
    vec2( 0.4243,  0.4243)
);

float luma(vec3 c)
{
    return dot(c, vec3(0.299, 0.587, 0.114));
}

float fxaaLuma(vec3 c)
{
    if (uHdrActive != 0)
    {
        float peak = max(c.r, max(c.g, c.b));
        c = max(c, vec3(0.0)) / (1.0 + peak);
    }
    return luma(c);
}

// Deterministic normal-biased screen-space contact shadows (zero IGN stipple/diagonal noise on curved skin!)
float computeContactShadow(float dCenter, float zCenter)
{
    float maxFadeDist = (uIsWorldScene != 0) ? 55.0 : 28.0;
    float fadeStart = (uIsWorldScene != 0) ? 22.0 : 14.0;
    float distFade = 1.0 - smoothstep(fadeStart, maxFadeDist, zCenter);
    if (distFade <= 0.005)
        return 0.0;

    vec4 clipP = vec4(vUV * 2.0 - 1.0, dCenter * 2.0 - 1.0, 1.0);
    vec4 worldH = clipP * uInvViewProj;
    if (abs(worldH.w) < 1e-6)
        return 0.0;
    vec3 worldPos = worldH.xyz / worldH.w;

    // Reconstruct geometric world normal from depth derivatives and reject curved/back-facing surfaces (ears, cheeks, sclera)
    vec3 dPx = dFdx(worldPos);
    vec3 dPy = dFdy(worldPos);
    vec3 rawN = cross(dPx, dPy);
    float nLen2 = dot(rawN, rawN);
    if (nLen2 < 1e-10)
        return 0.0;
    vec3 Ng = rawN * inversesqrt(nLen2);
    vec4 camH = vec4(0.0, 0.0, -1.0, 1.0) * uInvViewProj;
    vec3 camWorld = (abs(camH.w) > 1e-6) ? (camH.xyz / camH.w) : (worldPos + vec3(0.0, 0.0, 1.0));
    if (dot(Ng, camWorld - worldPos) < 0.0)
        Ng = -Ng;

    float normalFacing = smoothstep(0.12, 0.48, dot(Ng, uKeyLightDir));
    if (normalFacing <= 0.005)
        return 0.0;

    float normalBias = max(0.016, zCenter * 0.0028);
    vec3 originPos = worldPos + Ng * normalBias;
    float maxRayDist = ((uIsWorldScene != 0) ? 0.60 : 0.20) * clamp(uContactShadowDistScale, 0.25, 2.5);
    float stepLen = maxRayDist / 6.0;
    float maxThick = ((uIsWorldScene != 0) ? 0.42 : 0.14) * clamp(uContactShadowDistScale, 0.5, 2.0);
    float baseBias = max(0.024, zCenter * 0.0040);

    float occ = 0.0;
    for (int i = 1; i <= 6; i++)
    {
        float t = float(i) * stepLen;
        vec3 rayWorld = originPos + uKeyLightDir * t;
        vec4 rayClip = vec4(rayWorld, 1.0) * uViewProj;
        if (rayClip.w <= 0.0001)
            continue;
        vec3 rayNdc = rayClip.xyz / rayClip.w;
        vec2 rayUv = rayNdc.xy * 0.5 + 0.5;
        if (rayUv.x < 0.002 || rayUv.x > 0.998 || rayUv.y < 0.002 || rayUv.y > 0.998)
            break;

        float sampleD = texture(uDepthTex, rayUv).r;
        if (sampleD >= 0.99998)
            continue;
        float rayZ = linearizeDepth(rayNdc.z * 0.5 + 0.5);
        float sampleZ = linearizeDepth(sampleD);
        float delta = rayZ - sampleZ;
        float bias = baseBias * (1.0 + float(i) * 0.18);
        if (delta > bias && delta < maxThick)
        {
            float hitStrength = smoothstep(bias, bias + 0.035, delta) * smoothstep(maxThick, maxThick * 0.40, delta);
            float stepFade = 1.0 - (float(i) - 1.0) / 6.0;
            occ = max(occ, hitStrength * stepFade);
        }
    }
    return occ * distFade * normalFacing;
}

void main()
{
    vec4 centerTex = texture(uSceneTex, vUV);
    vec3 rgbM  = centerTex.rgb;
    bool centerAoOn = isAoEnabledForTag(centerTex.a, uEnableFoliageAo, uEnableGrassAo, uEnableCropAo);
    float centerAoMask = centerAoOn ? 1.0 : 0.0;
    if (uOverdrawMode != 0)
    {
        float hits = rgbM.r * 16.0;
        vec3 col;
        if (hits < 0.4)
            col = vec3(0.05, 0.06, 0.09);
        else if (hits < 1.5)
            col = vec3(0.10, 0.72, 0.24);
        else if (hits < 2.5)
            col = vec3(0.92, 0.86, 0.14);
        else if (hits < 3.5)
            col = vec3(0.98, 0.46, 0.08);
        else
            col = mix(vec3(0.95, 0.12, 0.10), vec3(1.0, 0.85, 0.85), clamp((hits - 4.0) * 0.16, 0.0, 1.0));
        FragColor = vec4(col, 1.0);
        return;
    }
    vec3 rgbNW = texture(uSceneTex, vUV + vec2(-1.0, -1.0) * uInvScreenSize).rgb;
    vec3 rgbNE = texture(uSceneTex, vUV + vec2( 1.0, -1.0) * uInvScreenSize).rgb;
    vec3 rgbSW = texture(uSceneTex, vUV + vec2(-1.0,  1.0) * uInvScreenSize).rgb;
    vec3 rgbSE = texture(uSceneTex, vUV + vec2( 1.0,  1.0) * uInvScreenSize).rgb;

    float lumaM  = fxaaLuma(rgbM);
    float lumaNW = fxaaLuma(rgbNW);
    float lumaNE = fxaaLuma(rgbNE);
    float lumaSW = fxaaLuma(rgbSW);
    float lumaSE = fxaaLuma(rgbSE);

    float lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
    float lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
    float lumaRange = lumaMax - lumaMin;

    // Early-out for flat/low-contrast pixels so textures stay razor-sharp
    vec3 finalRgb;
    if (lumaRange < max(0.035, lumaMax * 0.125))
    {
        finalRgb = rgbM;
    }
    else
    {
        vec2 dir;
        dir.x = -((lumaNW + lumaNE) - (lumaSW + lumaSE));
        dir.y =  ((lumaNW + lumaSW) - (lumaNE + lumaSE));

        float dirReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.03125, 0.0078125);
        float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
        dir = clamp(dir * rcpDirMin, vec2(-8.0), vec2(8.0)) * uInvScreenSize;

        vec3 rgbA = 0.5 * (
            texture(uSceneTex, vUV + dir * (1.0 / 3.0 - 0.5)).rgb +
            texture(uSceneTex, vUV + dir * (2.0 / 3.0 - 0.5)).rgb);

        vec3 rgbB = rgbA * 0.5 + 0.25 * (
            texture(uSceneTex, vUV + dir * -0.5).rgb +
            texture(uSceneTex, vUV + dir *  0.5).rgb);

        float lumaB = fxaaLuma(rgbB);
        finalRgb = (lumaB < lumaMin || lumaB > lumaMax) ? rgbA : rgbB;
    }

    float needCenterDepth = (uCelShading != 0 || uEnableContactShadows != 0) ? 1.0 : 0.0;
    float dCenter = (needCenterDepth > 0.5) ? texture(uDepthTex, vUV).r : 1.0;

    if (uEnableAo != 0 && uAoStrength > 0.01 && centerAoMask > 0.5)
    {
        // Silky-smooth half-res edge-preserving bilateral-blurred SSAO (1 bilinear tap, 0 speckling, 0 stripes!).
        float aoVal = texture(uAoTex, vUV).r;
        float aoWeight = (uIsWorldScene != 0)
            ? mix(1.0, 0.45, smoothstep(0.35, 0.92, lumaM))
            : mix(1.0, 0.65, smoothstep(0.60, 0.96, lumaM));
        vec3 aoTint = (uIsWorldScene == 0) ? vec3(0.76, 0.85, 0.98) : vec3(0.92, 0.95, 1.00);
        float aoMul = clamp(aoVal * aoWeight, 0.0, 0.52);
        vec3 aoTarget = (uHdrActive != 0) ? srgbToLinear(aoTint * 0.14) : (aoTint * 0.14);
        finalRgb *= mix(vec3(1.0), aoTarget, aoMul);
    }

    if (uHdrActive != 0 && uEnableContactShadows != 0 && uContactShadowStrength > 0.005 && centerAoMask > 0.5 && dCenter < 0.9999)
    {
        float zCenter = linearizeDepth(dCenter);
        float contactOcc = computeContactShadow(dCenter, zCenter);
        finalRgb *= mix(1.0, 1.0 - clamp(uContactShadowStrength, 0.0, 0.90), contactOcc);
    }

    if (uCelShading != 0)
    {
        // Fast scale-invariant depth silhouette ink outline + subtle strong-color edge accent
        if (dCenter < 0.999999)
        {
            float dC = dCenter;
            float dL = texture(uDepthTex, vUV + vec2(-1.0,  0.0) * uInvScreenSize).r;
            float dR = texture(uDepthTex, vUV + vec2( 1.0,  0.0) * uInvScreenSize).r;
            float dU = texture(uDepthTex, vUV + vec2( 0.0, -1.0) * uInvScreenSize).r;
            float dD = texture(uDepthTex, vUV + vec2( 0.0,  1.0) * uInvScreenSize).r;
            float invOneMinusD = 1.0 / max(1.0 - dC, 0.00025);
            float maxRelJump = max(max(dL - dC, dR - dC), max(dU - dC, dD - dC)) * invOneMinusD;
            float distFade = smoothstep(0.0006, 0.0045, 1.0 - dC);
            float depthEdge = smoothstep(0.18, 0.42, maxRelJump) * distFade;

            // Major color boundary ink (ignores tiny texture noise, catches architectural trim/roof silhouettes)
            vec3 cDiff1 = abs(rgbNW - rgbSE);
            vec3 cDiff2 = abs(rgbNE - rgbSW);
            float colorJump = max(length(cDiff1), length(cDiff2));
            float colorEdge = smoothstep(0.32, 0.62, colorJump) * 0.42 * distFade;

            float ink = clamp(max(depthEdge * 0.72, colorEdge), 0.0, 0.78);
            // Keep cel outlines clean & crisp on buildings/trees/cliffs without turning dense 3D grass blades into dark ink noise
            ink *= mix(0.22, 1.0, centerTex.a);
            vec3 inkCol = finalRgb * 0.16;
            finalRgb = mix(finalRgb, inkCol, ink);
        }
    }

    if (uEnablePostProcess != 0)
    {
        vec3 postAdd = vec3(0.0);
        if (uBloomStrength > 0.001)
            postAdd += texture(uBloomTex, vUV).rgb * uBloomStrength;
        if (uGlareStreaksStrength > 0.001)
            postAdd += texture(uStreakTex, vUV).rgb * uGlareStreaksStrength;
        if (dot(postAdd, vec3(1.0)) > 0.0001)
        {
            if (uHdrActive != 0)
            {
                // True linear HDR bloom accumulation: unclamped until ACES filmic tonemapping below!
                finalRgb = max(finalRgb, vec3(0.0)) + max(postAdd, vec3(0.0));
            }
            else
            {
                // Soft screen-like highlight rolloff prevents harsh clipping while preserving crisp bloom glow
                finalRgb = finalRgb + postAdd * (1.0 - finalRgb * 0.35);
                finalRgb = clamp(finalRgb, 0.0, 1.0);
            }
        }
    }

    // Lightweight jittered radial god rays (works in BOTH Performance & Volumetric modes; 0.00ms when sun behind camera!)
    if (uVolumetricMode != 0 && uGodRaysStrength > 0.005 && uSunScreenPos.z > 0.02)
    {
        float sunFade = smoothstep(1.38, 0.06, length(vUV - uSunScreenPos.xy)) * uSunScreenPos.z;
        if (sunFade > 0.002)
        {
            float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            vec2 delta = (vUV - uSunScreenPos.xy) * (0.72 / 12.0);
            vec2 rayUv = vUV - delta * ign;
            float illum = 0.0;
            float decay = 1.0;
            for (int i = 0; i < 12; i++)
            {
                rayUv -= delta;
                vec2 clamped = clamp(rayUv, vec2(0.001), vec2(0.999));
                float skyOpen = smoothstep(0.9965, 0.9995, texture(uDepthTex, clamped).r);
                illum += skyOpen * decay;
                decay *= 0.895;
            }
            vec3 rayAdd = (uHdrActive != 0 ? srgbToLinear(uSunTint) * 1.35 : uSunTint) * (illum * 0.048 * uGodRaysStrength * sunFade);
            finalRgb = (uHdrActive != 0) ? (finalRgb + rayAdd) : clamp(finalRgb + rayAdd, 0.0, 1.0);
        }
    }

    // Single deferred ACES filmic tonemapping + sRGB encode for the entire Linear HDR scene!
    if (uHdrActive != 0)
    {
        finalRgb = linearToSrgb(acesFilm(max(finalRgb, vec3(0.0))));
    }

    // Subtle cinematic radial vignette (2-line ALU multiply, 0.00ms cost)
    if (uVignetteStrength > 0.005)
    {
        vec2 vc = vUV - vec2(0.5);
        float vig = smoothstep(0.28, 0.88, dot(vc, vc) * 2.15);
        finalRgb *= (1.0 - vig * clamp(uVignetteStrength, 0.0, 1.0) * 0.52);
    }

    // Optional screen-space diagonal rain streaks (Rain / Storm weather ONLY -> 0.00ms cost otherwise)
    if (uRainStrength > 0.01)
    {
        vec2 rUv = vec2(vUV.x * 110.0 + vUV.y * 18.0, vUV.y * 9.0 + uClockSec * 9.5);
        vec2 rCell = floor(rUv);
        vec2 rLocal = fract(rUv);
        float rHash = fract(sin(dot(rCell, vec2(127.1, 311.7))) * 43758.5453);
        float dropMask = step(0.92, rHash) * smoothstep(0.12, 0.0, abs(rLocal.x - 0.5)) * smoothstep(0.0, 0.35, rLocal.y) * smoothstep(1.0, 0.55, rLocal.y);
        float rUv2H = fract(sin(dot(floor(vec2(vUV.x * 74.0 + vUV.y * 12.0, vUV.y * 6.0 + uClockSec * 7.2)), vec2(269.5, 183.3))) * 43758.5453);
        float dropMask2 = step(0.94, rUv2H) * smoothstep(0.14, 0.0, abs(fract(vUV.x * 74.0 + vUV.y * 12.0) - 0.5));
        float rainAmt = clamp((dropMask * 0.18 + dropMask2 * 0.10) * uRainStrength, 0.0, 0.26);
        finalRgb = mix(finalRgb, vec3(0.76, 0.84, 0.94), rainAmt);
    }

    // Clean, optimized underwater blue overlay, stronger radial vignette, depth fog & world-space seabed caustics
    if (uUnderwaterDepth > 0.03)
    {
        float subFade = smoothstep(0.03, 0.25, uUnderwaterDepth);
        float dUw = texture(uDepthTex, vUV).r;
        float zUw = (dUw >= 0.99998) ? 160.0 : linearizeDepth(dUw);
        float nightDim = mix(1.0, 0.34, clamp(uNightFactor, 0.0, 1.0));
        float depthDark = exp(-uUnderwaterDepth * 0.035);

        // Reconstruct exact world position from depth buffer (row-vector * matrix matching all OpenTK shaders!)
        vec4 clipP = vec4(vUV * 2.0 - 1.0, dUw * 2.0 - 1.0, 1.0);
        vec4 worldP = clipP * uInvViewProj;
        vec3 uwWorldPos = worldP.xyz / max(worldP.w, 1e-5);
        bool isSubmergedGeom = (dUw < 0.99995) && (uwWorldPos.y < uWaterLevel + 0.06);
        bool isSlurpUw = (uUnderwaterIsSlurp != 0);

        // 1. Crisp animated world-space Voronoi seabed/riverbed caustics locked onto underwater terrain & rocks
        if (isSubmergedGeom && zUw < 44.0)
        {
            vec3 uwN = normalize(cross(dFdx(uwWorldPos), dFdy(uwWorldPos)));
            float upMask = smoothstep(0.08, 0.58, abs(uwN.y));
            if (upMask > 0.01)
            {
                vec2 wp1 = uwWorldPos.xz * 0.38 + vec2(uClockSec * 0.14, -uClockSec * 0.09);
                vec2 wp2 = (mat2(0.80, -0.60, 0.60, 0.80) * uwWorldPos.xz) * 0.52 + vec2(-uClockSec * 0.11, uClockSec * 0.13);
                float c1 = uwCausticCell(wp1, uClockSec);
                float c2 = uwCausticCell(wp2, uClockSec * 0.85);
                float web = pow(clamp(min(c1, c2) * 1.24, 0.0, 1.0), 3.4);
                float subDepthFade = exp(-max(uWaterLevel - uwWorldPos.y, 0.0) * 0.13);
                float distFade = 1.0 - smoothstep(10.0, 44.0, zUw);
                float causticAmt = web * upMask * subDepthFade * distFade * nightDim * subFade;
                vec3 causticCol = isSlurpUw ? vec3(0.35, 0.98, 1.00) : vec3(0.42, 0.86, 0.96);
                finalRgb += causticCol * causticAmt * (isSlurpUw ? 0.62 : 0.52);
            }
        }

        // 2. Gentle Beer-Lambert absorption + true exponential underwater distance fog
        vec3 absorb = exp(-(isSlurpUw ? vec3(0.075, 0.014, 0.008) : vec3(0.068, 0.019, 0.008)) * min(zUw, 55.0));
        vec3 fogShallow = isSlurpUw ? vec3(0.03, 0.58, 0.78) : vec3(0.04, 0.44, 0.66);
        vec3 fogDeep    = isSlurpUw ? vec3(0.01, 0.28, 0.50) : vec3(0.01, 0.19, 0.38);
        vec3 uwFogCol = mix(fogShallow, fogDeep, clamp(uUnderwaterDepth * 0.07, 0.0, 1.0)) * nightDim * depthDark;
        float fogRate = (isSubmergedGeom || dUw >= 0.99995) ? 0.048 : 0.016; // Keep Snell's window looking up clean & bright!
        float uwFogT = clamp((1.0 - exp(-zUw * fogRate)) * subFade, 0.0, 0.92);
        finalRgb = mix(finalRgb * mix(vec3(1.0), absorb, subFade), uwFogCol, uwFogT);

        // 3. Clean translucent blue/Slurp underwater color overlay
        vec3 blueOverlay = isSlurpUw
            ? (finalRgb * vec3(0.62, 0.96, 1.08) + vec3(0.01, 0.09, 0.14) * nightDim)
            : (finalRgb * vec3(0.68, 0.92, 1.06) + vec3(0.01, 0.06, 0.11) * nightDim);
        finalRgb = mix(finalRgb, blueOverlay, 0.30 * subFade);

        // 4. Stronger smooth radial underwater vignette (deep ocean navy / Slurp cyan-navy edges)
        vec2 uvc = vUV - vec2(0.5);
        float uwVig = smoothstep(0.15, 0.88, dot(uvc, uvc) * 2.45);
        vec3 uwVigCol = (isSlurpUw ? vec3(0.01, 0.14, 0.26) : vec3(0.01, 0.09, 0.21)) * nightDim;
        finalRgb = mix(finalRgb, uwVigCol, uwVig * 0.68 * subFade);
        finalRgb = clamp(finalRgb, 0.0, 1.0);
    }

    // Fallback shadow saturation richness ONLY when no real UE5 ColorGradingLUT is active (prevents double-saturation!).
    if (uIsLobbyScene != 0 && (uHasColorLut == 0 || uLutStrength <= 0.005))
    {
        float pLuma = luma(max(finalRgb, vec3(0.0)));
        float shMask = 1.0 - smoothstep(0.06, 0.42, pLuma);
        vec3 richSh = mix(vec3(pLuma), finalRgb, 1.12);
        finalRgb = mix(finalRgb, clamp(richSh, 0.0, 1.0), shMask * 0.75);
        float midMask = smoothstep(0.12, 0.45, pLuma) * (1.0 - smoothstep(0.55, 0.90, pLuma));
        finalRgb *= mix(vec3(1.0), vec3(1.02, 0.997, 0.994), midMask);
        finalRgb = clamp(finalRgb, 0.0, 1.0);
    }

    // Real cooked UE5 256x16 horizontal strip Color Grading LUT (T_LUT_Vibrant02 from PostProcessVolume-Global).
    // Uses exact 8-corner trilinear texelFetch (LOD 0) so discontinuous b-slice jumps across 2x2 pixel quads can NEVER
    // trigger mipmap/anisotropy/seam bleed across adjacent 16x16 slices (eliminates 1px red/blue iso-contour speckles!).
    if (uHasColorLut != 0 && uLutStrength > 0.005)
    {
        vec3 cLut = clamp(finalRgb, vec3(0.0), vec3(1.0)) * 15.0;
        ivec3 i0 = clamp(ivec3(floor(cLut)), ivec3(0), ivec3(15));
        ivec3 i1 = min(i0 + ivec3(1), ivec3(15));
        vec3 f = clamp(cLut - vec3(i0), vec3(0.0), vec3(1.0));
        vec3 c000 = texelFetch(uColorLutTex, ivec2(i0.b * 16 + i0.r, i0.g), 0).rgb;
        vec3 c100 = texelFetch(uColorLutTex, ivec2(i0.b * 16 + i1.r, i0.g), 0).rgb;
        vec3 c010 = texelFetch(uColorLutTex, ivec2(i0.b * 16 + i0.r, i1.g), 0).rgb;
        vec3 c110 = texelFetch(uColorLutTex, ivec2(i0.b * 16 + i1.r, i1.g), 0).rgb;
        vec3 c001 = texelFetch(uColorLutTex, ivec2(i1.b * 16 + i0.r, i0.g), 0).rgb;
        vec3 c101 = texelFetch(uColorLutTex, ivec2(i1.b * 16 + i1.r, i0.g), 0).rgb;
        vec3 c011 = texelFetch(uColorLutTex, ivec2(i1.b * 16 + i0.r, i1.g), 0).rgb;
        vec3 c111 = texelFetch(uColorLutTex, ivec2(i1.b * 16 + i1.r, i1.g), 0).rgb;
        vec3 c00 = mix(c000, c100, f.r);
        vec3 c10 = mix(c010, c110, f.r);
        vec3 c01 = mix(c001, c101, f.r);
        vec3 c11 = mix(c011, c111, f.r);
        vec3 graded = mix(mix(c00, c10, f.g), mix(c01, c11, f.g), f.b);
        finalRgb = mix(finalRgb, clamp(graded, vec3(0.0), vec3(1.0)), clamp(uLutStrength, 0.0, 1.0));
    }

    // Optional real UE5 PostProcessVolume color grading & filmic curve (0-cost bypass in Legacy mode!)
    if (uUseScenePpv != 0)
    {
        float pL = luma(max(finalRgb, vec3(0.0)));
        finalRgb = mix(vec3(pL), finalRgb, clamp(uPpvSaturation, vec3(0.0), vec3(2.5)));
        finalRgb = (finalRgb - 0.5) * clamp(uPpvContrast, vec3(0.2), vec3(2.5)) + 0.5;
        finalRgb = pow(max(finalRgb, vec3(0.0001)), vec3(1.0) / max(uPpvGamma, vec3(0.25)));
        finalRgb = finalRgb * uPpvGain + uPpvOffset;
        float sSlope = clamp(uPpvFilm.x, 0.4, 1.8);
        float sToe = clamp(uPpvFilm.y, 0.0, 1.2);
        float sShoulder = clamp(uPpvFilm.z, 0.0, 1.2);
        vec3 curve = clamp((finalRgb - 0.18) * sSlope + 0.18, vec3(0.0), vec3(1.0));
        finalRgb = mix(finalRgb, curve, clamp((sToe + sShoulder) * 0.45, 0.0, 0.65));
        finalRgb = clamp(finalRgb, 0.0, 1.0);
    }

    // Separate Normal vs Cel-Shaded Color Grading (exact 0-cost bypass when all sliders are at default 1.0)
    if (abs(uColorGrade.x - 1.0) + abs(uColorGrade.y - 1.0) + abs(uColorGrade.z - 1.0) > 0.002)
    {
        // Brightness
        finalRgb *= max(uColorGrade.x, 0.05);
        // Contrast pivoted around perceptual mid-gray (0.5)
        finalRgb = (finalRgb - 0.5) * clamp(uColorGrade.y, 0.1, 3.0) + 0.5;
        // Saturation
        float gLuma = luma(max(finalRgb, vec3(0.0)));
        finalRgb = mix(vec3(gLuma), finalRgb, clamp(uColorGrade.z, 0.0, 2.5));
        finalRgb = clamp(finalRgb, 0.0, 1.0);
    }

    FragColor = vec4(finalRgb, 1.0);
}
