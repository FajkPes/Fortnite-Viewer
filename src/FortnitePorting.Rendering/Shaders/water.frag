#version 460 core
out vec4 FragColor;

in vec3 fPosition;

uniform mat4 uView;
uniform mat4 uProjection;
uniform mat4 uViewProj;
uniform vec3 fCameraPosition;
uniform float uLightIntensity;
uniform float uFogDensity;
uniform vec3 uFogColor;
uniform float uWaterTime;
uniform int uEnableSkyClouds;
uniform float uCloudDensity;
uniform int uTerrainShadingMode;
uniform int uEnableSsr;
uniform int uHasSsr;
uniform vec2 uViewportSize;
uniform vec2 uNearFar;
uniform sampler2D uSceneColorTex;
uniform sampler2D uSceneDepthTex;
uniform int uHasWaterNormal;
uniform sampler2D uWaterNormalTex;
uniform int uHasWaterFoam;
uniform sampler2D uWaterFoamTex;
uniform int uViewMode;
uniform int uWaterLodTier;
uniform float uWaterSaturation;
uniform float uWaterBrightness;
uniform float uWaterHueShift;
uniform float uWaterClarity;
uniform float uWaterFoamStrength;
uniform int uIsSlurpWater;

#include "common_atmosphere.glsl"

float hash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float noise2D(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
        mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

float cloudFbm(vec2 p)
{
    float v = 0.0;
    float a = 0.52;
    mat2 rot = mat2(0.80, -0.60, 0.60, 0.80);
    for (int i = 0; i < 3; i++)
    {
        v += a * noise2D(p);
        p = rot * p * 2.03 + vec2(17.1, 31.7);
        a *= 0.48;
    }
    return v;
}

float linearizeDepth(float depth01)
{
    // Orthographic projection has uProjection[3][3] == 1.0 and linear depth01 in [near, far]!
    if (uProjection[3][3] > 0.5)
        return mix(uNearFar.x, uNearFar.y, depth01);
    float z = depth01 * 2.0 - 1.0;
    return (2.0 * uNearFar.x * uNearFar.y) / max(uNearFar.y + uNearFar.x - z * (uNearFar.y - uNearFar.x), 0.0001);
}

// Multi-scale distance-attenuated UE5 water normals: crisp ripples close up, ZERO repeating grid or moire aliasing at distance!
vec4 evalWaterSurface(vec2 p, float t, float camDist, float detailFade)
{
    float highFade = smoothstep(140.0, 18.0, camDist);
    float midFade  = smoothstep(420.0, 55.0, camDist);
    float farFade  = smoothstep(1100.0, 150.0, camDist);

    // Smooth low-frequency organic swell (breaks up any periodic grid in the open ocean)
    float wx = noise2D(p * 0.018 + vec2(t * 0.032, -t * 0.025)) - 0.5;
    float wz = noise2D(p * 0.018 + vec2(19.3 - t * 0.025, 41.7 + t * 0.032)) - 0.5;
    vec2 pw = p + vec2(wx, wz) * 14.0;

    // Gentle non-corrugated swell waves (softer ripples eliminate harsh zebra striping)
    float sineScale = (uHasWaterNormal != 0) ? 0.18 : 0.72;
    const vec2 d1 = vec2( 0.86,  0.51);
    const vec2 d2 = vec2(-0.42,  0.91);
    const vec2 d3 = vec2( 0.28, -0.96);
    float ph1 = dot(pw, d1) * 0.08 + t * 0.52;
    float ph2 = dot(pw, d2) * 0.14 - t * 0.42;
    float ph3 = dot(pw, d3) * 0.24 + t * 0.58;

    float farSwell = 0.10 + 0.90 * farFade;
    vec2 grad = (d1 * (cos(ph1) * 0.011 * farSwell)
              +  d2 * (cos(ph2) * 0.008 * (0.18 + 0.82 * midFade))
              +  d3 * (cos(ph3) * 0.004 * highFade)) * sineScale;
    float crest = (sin(ph1) * 0.45 + sin(ph2) * 0.35 + sin(ph3) * 0.20) * 0.5 + 0.5;
    float heightTex = crest;

    if (uHasWaterNormal != 0)
    {
        // Silky softened UE5 water normals: avoids harsh corrugated stripes while preserving crisp sunlight sparkle
        vec2 uvBroad = (mat2( 0.7986,  0.6018, -0.6018,  0.7986) * pw) * 0.009 + vec2(t * 0.008, -t * 0.006);
        vec4 sBroad = texture(uWaterNormalTex, uvBroad);
        vec2 nBroad = sBroad.rg * 2.0 - 1.0;
        vec2 texGrad = nBroad * (0.018 * (0.35 + 0.65 * farFade));
        float hAccum = sBroad.b;
        float hW = 1.0;

        if (midFade > 0.01 && uWaterLodTier == 0)
        {
            vec2 uv2 = (mat2(0.80, -0.60, 0.60, 0.80) * (p + vec2(wz, wx) * 6.0)) * 0.020 + vec2(-t * 0.015, t * 0.021);
            vec4 s2 = texture(uWaterNormalTex, uv2);
            vec2 n2 = s2.rg * 2.0 - 1.0;
            texGrad += n2 * (0.020 * midFade);
            hAccum += s2.b * midFade;
            hW += midFade;
        }
        if (highFade > 0.01 && uWaterLodTier == 0)
        {
            vec2 uv1 = (mat2(0.94, 0.34, -0.34, 0.94) * (p + vec2(wx, -wz) * 3.5)) * 0.038 + vec2(t * 0.022, t * 0.016);
            vec4 s1 = texture(uWaterNormalTex, uv1);
            vec2 n1 = s1.rg * 2.0 - 1.0;
            texGrad += n1 * (0.024 * highFade);
            hAccum += s1.b * highFade;
            hW += highFade;
        }
        grad += texGrad;
        heightTex = clamp(mix(crest, hAccum / hW, 0.62), 0.0, 1.0);
    }
    else if (detailFade > 0.02)
    {
        const vec2 d4 = vec2( 0.74, -0.67);
        const vec2 d5 = vec2(-0.61,  0.79);
        float ph4 = dot(pw, d4) * 1.45 + t * 1.35;
        float ph5 = dot(pw, d5) * 2.65 - t * 1.65;
        grad += d4 * (cos(ph4) * 0.018 * highFade) + d5 * (cos(ph5) * 0.013 * highFade);
    }

    vec3 N = normalize(vec3(-grad.x, 1.0, -grad.y));
    return vec4(N, heightTex);
}

vec3 sampleWaterSkyReflection(vec3 R, vec3 L_sun, float camDist)
{
    if (camDist > 750.0)
        return evaluateUe5SkyGradient(R);
    vec3 skyOnly = evaluateUe5SkyColor(R);
    if (uEnableSkyClouds != 0 && uWaterLodTier == 0 && camDist < 260.0)
    {
        float cloudFade = 1.0 - smoothstep(160.0, 260.0, camDist);
        return mix(skyOnly, evaluateUe5CloudsAndSky(R, uCloudDensity, uWaterTime, uFogColor, false), cloudFade);
    }
    return skyOnly;
}

// Real World-Space Adaptive Raymarched Screen-Space Reflections (SSR) + Binary Search Refinement
vec4 traceWaterSSR(vec3 startPos, vec3 R, float camDist)
{
    // Interleaved Gradient Noise (IGN) dither eliminates all horizontal raymarch stepping bands cleanly!
    float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float stepSize = clamp(camDist * 0.018, 0.45, 7.5);
    float t = stepSize * (0.25 + 0.75 * jitter);
    float prevT = 0.0;

    bool hit = false;
    vec2 hitUV = vec2(0.0);
    float hitT = 0.0;

    // Precompute linear clip-space ray start & dir (2 mat4 multiplies instead of 14 per pixel!)
    vec4 startClip = vec4(startPos, 1.0) * uViewProj;
    vec4 dirClip = vec4(R, 0.0) * uViewProj;
    float inv2NF = 1.0 / max(2.0 * uNearFar.x * uNearFar.y, 1e-5);
    float linA = (uNearFar.y + uNearFar.x) * inv2NF;
    float linB = (uNearFar.y - uNearFar.x) * inv2NF;
    float bestSceneRaw = 1.0;

    for (int i = 0; i < 10; i++)
    {
        vec4 clip = startClip + dirClip * t;
        if (clip.w <= 0.1)
            break;

        vec3 ndc = clip.xyz / clip.w;
        vec2 uv = ndc.xy * 0.5 + 0.5;
        if (uv.x < 0.001 || uv.x > 0.999 || uv.y < 0.001 || uv.y > 0.999)
            break;

        float sceneDepthRaw = texture(uSceneDepthTex, uv).r;
        if (sceneDepthRaw < 0.999999)
        {
            float rayInvZ = max(linA - ndc.z * linB, 1e-6);
            float sceneInvZ = max(linA - (sceneDepthRaw * 2.0 - 1.0) * linB, 1e-6);
            float rayDepth = 1.0 / rayInvZ;
            float sceneDepth = 1.0 / sceneInvZ;
            float diff = rayDepth - sceneDepth;
            float thickness = max(stepSize * 2.6, rayDepth * 0.055);

            if (diff > 0.0 && diff < thickness)
            {
                // 2-step binary search refines the exact surface hit point using division-free invZ comparison!
                float lo = prevT;
                float hi = t;
                vec2 bestUV = uv;
                bestSceneRaw = sceneDepthRaw;
                for (int b = 0; b < 2; b++)
                {
                    float mid = 0.5 * (lo + hi);
                    vec4 midClip = startClip + dirClip * mid;
                    vec3 midNdc = midClip.xyz / max(midClip.w, 0.001);
                    vec2 midUV = midNdc.xy * 0.5 + 0.5;
                    float midSceneRaw = texture(uSceneDepthTex, clamp(midUV, 0.001, 0.999)).r;
                    float midInvRay = linA - midNdc.z * linB;
                    float midInvScene = linA - (midSceneRaw * 2.0 - 1.0) * linB;
                    if (midInvRay < midInvScene)
                    {
                        hi = mid;
                        bestUV = midUV;
                        bestSceneRaw = midSceneRaw;
                    }
                    else
                    {
                        lo = mid;
                    }
                }
                hit = true;
                hitUV = clamp(bestUV, 0.002, 0.998);
                hitT = hi;
                break;
            }
        }

        prevT = t;
        t += stepSize;
        stepSize *= 1.30;
    }

    if (!hit || bestSceneRaw >= 0.999999)
        return vec4(0.0);

    vec3 reflCol = texture(uSceneColorTex, hitUV).rgb;

    // Smooth screen-border fade so SSR never shows a hard box cutoff
    vec2 edge = smoothstep(vec2(0.0), vec2(0.09), hitUV) * smoothstep(vec2(0.0), vec2(0.09), 1.0 - hitUV);
    float edgeFade = edge.x * edge.y;
    // Fade gracefully at extreme ray distance
    float distFade = 1.0 - smoothstep(140.0, 520.0, hitT);
    float confidence = clamp(edgeFade * (0.35 + 0.65 * distFade), 0.0, 1.0);
    return vec4(reflCol, confidence);
}

vec3 rotateWaterHue(vec3 col, float turns)
{
    if (abs(turns) < 0.001) return col;
    float angle = turns * 6.2831853;
    const vec3 k = vec3(0.57735027);
    float c = cos(angle);
    return clamp(col * c + cross(k, col) * sin(angle) + k * dot(k, col) * (1.0 - c), 0.0, 1.5);
}

void main()
{
    if (uViewMode == 3) {
        FragColor = vec4(0.24, 0.76, 0.96, 1.0);
        return;
    }
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }
    if (uViewMode == 8 || uViewMode == 13) {
        vec3 wCol = (uWaterLodTier == 0) ? vec3(0.08, 0.92, 0.96)
                  : (uWaterLodTier == 1) ? vec3(0.16, 0.88, 0.34)
                  : (uWaterLodTier == 2) ? vec3(0.98, 0.68, 0.12)
                  :                        vec3(0.92, 0.18, 0.88);
        // Subtle world-space grid line so individual water quads/tiers read unmistakably!
        vec2 g = abs(fract(fPosition.xz * 0.01) - 0.5);
        float line = smoothstep(0.47, 0.495, max(g.x, g.y));
        FragColor = vec4(mix(wCol, vec3(1.0), line * 0.35), 1.0);
        return;
    }
    if (uViewMode == 12 || uViewMode == 14) {
        FragColor = vec4(0.10, 0.14, 0.20, 0.72);
        return;
    }
    if (uViewMode == 15) {
        FragColor = vec4(0.10, 0.82, 0.32, 0.90);
        return;
    }
    if (uViewMode == 16) {
        FragColor = vec4(0.12, 0.15, 0.19, 0.90);
        return;
    }

    bool isOrtho = (uProjection[3][3] > 0.5);
    vec2 p = fPosition.xz;
    float radialDist = length(p);
    // Exact outer-ocean early-out: >= 7360m is always alpha < 0.01 (discarded) and >= 4400m is 100% sky horizon!
    if (radialDist >= 7360.0)
        discard;

    float camDist = isOrtho ? abs(fCameraPosition.y - fPosition.y) : length(fCameraPosition - fPosition);
    vec3 exactSkyHorizon = ((uEnableSkyClouds != 0) ? uAtmSkyHorizon.rgb : uFogColor) * max(uLightIntensity, 0.20);
    if (max(camDist, radialDist) >= 4400.0)
    {
        float farAlpha = 1.0 - smoothstep(4600.0, 7400.0, radialDist);
        if (farAlpha < 0.01) discard;
        FragColor = vec4(atmHdrFromLegacySrgb(exactSkyHorizon), farAlpha);
        return;
    }

    float detailFade = 1.0 / (1.0 + camDist * 0.0065);

    vec4 surf = evalWaterSurface(p, uWaterTime, camDist, detailFade);
    vec3 N = surf.xyz;
    float waveH = surf.w;

    vec3 V = isOrtho ? vec3(0.0, 1.0, 0.0) : normalize(fCameraPosition - fPosition);
    vec3 L_sun = getAtmosphereSunDir();

    // Underwater view looking up at the surface: clean Snell's Window + smooth TIR (unified fog/overlay/vignette runs in fxaa.frag!)
    if (!isOrtho && fCameraPosition.y < fPosition.y - 0.04)
    {
        float nightU = getAtmosphereNightFactor();
        vec3 N_down = normalize(vec3(-N.x, -abs(N.y), -N.z));
        vec3 rayUp = -V;
        float upCos = clamp(dot(rayUp, vec3(0.0, 1.0, 0.0)) + N_down.x * 0.05 + N_down.z * 0.05, 0.0, 1.0);
        float snell = smoothstep(0.58, 0.72, upCos);
        vec3 refrSkyDir = normalize(vec3(rayUp.x + N_down.x * 0.07, max(rayUp.y, 0.08), rayUp.z + N_down.z * 0.07));
        vec3 skyClean = evaluateUe5SkyColor(refrSkyDir) * mix(1.06, 0.34, nightU);
        float sunDisk = pow(max(dot(refrSkyDir, L_sun), 0.0), 28.0) * mix(0.95, 0.18, nightU);
        vec3 snellCol = mix(skyClean, vec3(0.42, 0.84, 0.96), 0.22) + mix(vec3(1.0, 0.96, 0.86), uAtmSunColor.rgb, 0.45) * sunDisk;

        vec3 tirShallow = (uIsSlurpWater != 0) ? vec3(0.06, 0.74, 0.88) : vec3(0.05, 0.48, 0.68);
        vec3 tirDeep    = (uIsSlurpWater != 0) ? vec3(0.02, 0.32, 0.56) : vec3(0.01, 0.20, 0.38);
        float rippleGlint = pow(max(dot(reflect(-rayUp, N_down), L_sun), 0.0), 20.0) * detailFade * mix(0.32, 0.08, nightU);
        vec3 tirCol = mix(tirDeep, tirShallow, smoothstep(0.0, 0.62, upCos)) * mix(1.0, 0.36, nightU)
                    + vec3(0.35, 0.78, 0.90) * rippleGlint;

        vec3 underCol = mix(tirCol, snellCol, snell) * max(uLightIntensity, 0.20);
        float alphaU = clamp(mix(0.88, 0.52, snell), 0.45, 0.92);
        FragColor = vec4(atmHdrFromLegacySrgb(underCol), alphaU);
        return;
    }

    vec3 H = normalize(V + L_sun);

    // Calmer normal for reflections keeps islands, trees & buildings crisp and recognizable on the water!
    vec3 N_refl = normalize(mix(vec3(0.0, 1.0, 0.0), N, 0.42));
    vec3 R = reflect(-V, N_refl);
    vec3 R_sky = R;
    R_sky.y = max(R_sky.y, 0.01);

    float NdotV = clamp(dot(N, V), 0.001, 1.0);
    float schlick = 0.04 + 0.96 * pow(1.0 - NdotV, 4.2);

    // Real depth buffer reading for shallow turquoise refraction & shoreline foam!
    vec2 screenUV = gl_FragCoord.xy / max(uViewportSize, vec2(1.0));
    float verticalDepth = 18.0;
    vec3 refractedBg = vec3(0.03, 0.34, 0.56);
    bool hasDepth = (uHasSsr != 0);
    float clarityScale = 1.0 / clamp(uWaterClarity, 0.20, 3.0);
    bool hasRefractSample = false;

    if (hasDepth)
    {
        float waterLin = linearizeDepth(gl_FragCoord.z);
        float sceneRaw = texture(uSceneDepthTex, screenUV).r;
        float sceneLin = (sceneRaw >= 0.999999) ? (waterLin + 40.0) : linearizeDepth(sceneRaw);
        float rayDepth = max(sceneLin - waterLin, 0.0);
        // True vertical depth below water surface (works accurately both top-down and grazing)
        verticalDepth = rayDepth * clamp(abs(V.y), 0.28, 1.0);

        // Skip dead dependent-UV refraction taps on deep/distant ocean where transmittance < 1.5%!
        if (uWaterLodTier < 2 && sceneRaw < 0.999999 && verticalDepth * clarityScale < 10.0)
        {
            float refractAmp = 0.016 * clamp(verticalDepth * 0.35, 0.0, 1.0) * detailFade;
            vec2 refractUV = clamp(screenUV + N.xz * refractAmp, vec2(0.002), vec2(0.998));
            float refrRaw = texture(uSceneDepthTex, refractUV).r;
            float refrLin = (refrRaw >= 0.999999) ? (waterLin + 40.0) : linearizeDepth(refrRaw);
            vec2 validRefractUV = (refrLin >= waterLin - 0.10) ? refractUV : screenUV;
            refractedBg = atmSrgbFromHdr(texture(uSceneColorTex, validRefractUV).rgb);
            hasRefractSample = true;
        }
    }

    // Authentic Fortnite Chapter 8 SingleLayerWater absorption (vibrant turquoise shallows -> rich sapphire ocean, plus glowing Slurp rivers!)
    float night = getAtmosphereNightFactor();
    vec3 shallowCol = rotateWaterHue((uIsSlurpWater != 0) ? vec3(0.08, 0.96, 0.98) : vec3(0.09, 0.80, 0.82), uWaterHueShift);
    vec3 midCol     = rotateWaterHue((uIsSlurpWater != 0) ? vec3(0.04, 0.78, 0.95) : vec3(0.02, 0.44, 0.74), uWaterHueShift);
    vec3 deepCol    = rotateWaterHue((uIsSlurpWater != 0) ? vec3(0.02, 0.46, 0.76) : vec3(0.01, 0.16, 0.42), uWaterHueShift);
    float todDarken = mix(1.0, (uIsSlurpWater != 0) ? 0.78 : 0.32, night);
    shallowCol *= todDarken;
    midCol *= todDarken;
    deepCol *= todDarken;

    float midExp = exp(-verticalDepth * 0.42 * clarityScale);
    float midT  = 1.0 - midExp;
    float deepT = 1.0 - exp(-verticalDepth * 0.22 * clarityScale);
    vec3 waterTint = mix(shallowCol, midCol, clamp(midT, 0.0, 1.0));
    waterTint = mix(waterTint, deepCol, clamp(deepT, 0.0, 1.0));

    // Subsurface turquoise glow through sunlit wave crests
    float sssBase = max(dot(V, normalize(-L_sun + N * 0.45)), 0.0);
    float sss = (sssBase * sssBase * sssBase) * (0.45 + 0.55 * waveH);
    waterTint += rotateWaterHue(vec3(0.08, 0.65, 0.72), uWaterHueShift) * sss * 0.38;

    float wSat = clamp(uWaterSaturation, 0.0, 2.2);
    float wBri = clamp(uWaterBrightness, 0.25, 2.2);
    float wLuma = dot(waterTint, vec3(0.299, 0.587, 0.114));
    waterTint = clamp(mix(vec3(wLuma), waterTint, wSat) * wBri, 0.0, 1.5);

    // Subtle sunlit underwater caustics in shallow water (< 4.5m)
    vec3 waterBody = waterTint;
    if (hasRefractSample)
    {
        float transmit = midExp;
        float causticMask = exp(-verticalDepth * 0.48 * clarityScale) * detailFade;
        float caustic = smoothstep(0.54, 0.90, waveH) * causticMask * 0.28;
        vec3 litSeabed = refractedBg * mix(vec3(1.0), vec3(0.68, 0.96, 0.98), clamp(verticalDepth * 0.25 * clarityScale, 0.0, 0.75))
                       + vec3(0.18, 0.42, 0.44) * caustic;
        waterBody = mix(waterTint, litSeabed, clamp(transmit * 0.86, 0.0, 0.88));
    }

    // Sky + Clouds reflection + True Screen-Space World Reflections (SSR)!
    vec3 skyReflect = sampleWaterSkyReflection(R_sky, L_sun, camDist);
    vec3 envReflect = skyReflect;
    float ssrBoost = 0.0;

    if (hasDepth && !isOrtho && uEnableSsr != 0 && uWaterLodTier < 2 && R.y > -0.05 && NdotV < 0.96 && camDist < 155.0)
    {
        float ssrDistFade = 1.0 - smoothstep(105.0, 155.0, camDist);
        vec4 ssr = traceWaterSSR(fPosition + vec3(0.0, 0.08, 0.0), normalize(vec3(R.x, max(R.y, 0.005), R.z)), camDist);
        if (ssr.a > 0.001)
        {
            envReflect = mix(skyReflect, atmSrgbFromHdr(ssr.rgb), ssr.a * 0.92 * ssrDistFade);
            ssrBoost = ssr.a * ssrDistFade;
        }
    }

    // Balanced reflection weight: visible crisp SSR reflections even at moderate angles + strong mirror Fresnel at grazing angles!
    float baseReflect = clamp(schlick * 0.84 + 0.16, 0.16, 0.92);
    float reflectFactor = clamp(mix(baseReflect, max(baseReflect, 0.52), ssrBoost * 0.80), 0.16, 0.94);
    // Reduce reflection slightly in ultra-shallow shoreline (< 0.45m) so sandy shallows stay crystal clear
    reflectFactor *= smoothstep(0.05, 0.55, verticalDepth);

    vec3 waterCol = mix(waterBody, envReflect, reflectFactor);

    // Stylized glowing foam shimmer on Slurp/Anomaly rivers & crisp shoreline foam on ocean/lakes
    if (uIsSlurpWater != 0)
    {
        float bubbleN = noise2D(p * 0.42 + vec2(uWaterTime * 0.18, -uWaterTime * 0.14));
        float sparkleB = smoothstep(0.66, 0.92, bubbleN) * detailFade;
        waterCol += vec3(0.10, 0.42, 0.52) * (0.35 + 0.65 * sparkleB + 0.45 * night);
    }

    vec3 sunTint = mix(vec3(1.00, 0.97, 0.88), uAtmSunColor.rgb, 0.55);
    if (hasDepth && verticalDepth < 1.85)
    {
        float foamNoise;
        if (uHasWaterFoam != 0)
        {
            vec2 fuv1 = p * 0.14 + vec2(uWaterTime * 0.03, -uWaterTime * 0.02);
            vec2 fuv2 = p * 0.075 - vec2(uWaterTime * 0.02, uWaterTime * 0.025);
            foamNoise = texture(uWaterFoamTex, fuv1).r * 0.65 + texture(uWaterFoamTex, fuv2).r * 0.35;
        }
        else
        {
            foamNoise = noise2D(p * 0.55 + vec2(uWaterTime * 0.25, -uWaterTime * 0.18));
        }

        float shoreMask = 1.0 - smoothstep(0.0, 1.65, verticalDepth);
        float contactLine = 1.0 - smoothstep(0.0, 0.28, verticalDepth);
        float waveBands = sin(verticalDepth * 4.4 - uWaterTime * 1.9 + foamNoise * 5.2) * 0.5 + 0.5;
        float foamPattern = smoothstep(0.50, 0.78, waveBands * shoreMask + foamNoise * 0.45 * shoreMask);
        float foam = clamp(contactLine * 0.76 + foamPattern * 0.56, 0.0, 0.86);
        foam *= mix(0.68, 1.0, detailFade) * clamp(uWaterFoamStrength, 0.0, 2.0);
        foam = clamp(foam, 0.0, 0.95);

        vec3 foamBase = (uIsSlurpWater != 0) ? vec3(0.62, 0.98, 1.00) : mix(vec3(0.92, 0.97, 1.00), sunTint, 0.22);
        vec3 foamColor = foamBase * mix(1.0, (uIsSlurpWater != 0) ? 0.85 : 0.38, night) * clamp(uLightIntensity, 0.65, 1.25);
        waterCol = mix(waterCol, foamColor, foam);
    }

    // Distance-anti-aliased sun/moon specular path tinted by active Time of Day
    float NdotH = max(dot(N, H), 0.0);
    float specDistFade = smoothstep(45.0, 420.0, camDist);
    float specExp = mix(128.0, 52.0, specDistFade);
    float specGain = mix(0.55, 0.32, specDistFade) * mix(1.0, 0.45, night);
    float sparkle = pow(NdotH, specExp) * specGain + pow(NdotH, 32.0) * 0.12 * (1.0 - night * 0.55);
    float waterLight = max(uLightIntensity, 0.15);
    if (isHdrPipelineActive())
    {
        waterCol = atmHdrFromLegacySrgb(waterCol * waterLight)
                 + atmSrgbToLinFast(sunTint) * (sparkle * 1.45 * waterLight);
    }
    else
    {
        waterCol += sunTint * sparkle;
        waterCol *= waterLight;
    }

    // Seamless atmospheric horizon melt: blends distant ocean 100% into exact sky.frag horizon color + outer radial fade
    waterCol = applyUe5AtmosphereFog(waterCol, fPosition, fCameraPosition, camDist, true);

    float horizonMelt = smoothstep(1450.0, 4400.0, max(camDist, radialDist));
    waterCol = mix(waterCol, atmHdrFromLegacySrgb(exactSkyHorizon), horizonMelt);

    // With real refracted seabed already composited in waterCol, use razor-smooth shoreline feather alpha
    // plus smooth outer-horizon fade to 0.0 so the outer ring edge is completely invisible against the sky!
    float alpha = hasDepth
        ? smoothstep(0.0, 0.10, verticalDepth)
        : mix(0.62, 0.94, clamp(schlick, 0.0, 1.0));
    alpha *= (1.0 - smoothstep(4600.0, 7400.0, radialDist));
    if (alpha < 0.01)
        discard;
    FragColor = vec4(waterCol, alpha);
}
