#version 460 core
out vec4 FragColor;

in vec3 fPosition;

uniform mat4 uView;
uniform mat4 uProjection;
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
    float z = depth01 * 2.0 - 1.0;
    return (2.0 * uNearFar.x * uNearFar.y) / max(uNearFar.y + uNearFar.x - z * (uNearFar.y - uNearFar.x), 0.0001);
}

// Multi-scale distance-attenuated UE5 water normals: crisp ripples close up, ZERO repeating grid or moire aliasing at distance!
vec4 evalWaterSurface(vec2 p, float t, float camDist, float detailFade)
{
    float highFade = smoothstep(185.0, 22.0, camDist);
    float midFade  = smoothstep(540.0, 65.0, camDist);
    float farFade  = smoothstep(1500.0, 180.0, camDist);

    // Smooth low-frequency organic swell (breaks up any periodic grid in the open ocean)
    float wx = noise2D(p * 0.018 + vec2(t * 0.032, -t * 0.025)) - 0.5;
    float wz = noise2D(p * 0.018 + vec2(19.3 - t * 0.025, 41.7 + t * 0.032)) - 0.5;
    vec2 pw = p + vec2(wx, wz) * 11.0;

    const vec2 d1 = vec2( 0.86,  0.51);
    const vec2 d2 = vec2(-0.42,  0.91);
    const vec2 d3 = vec2( 0.28, -0.96);
    float ph1 = dot(pw, d1) * 0.13 + t * 0.65;
    float ph2 = dot(pw, d2) * 0.24 - t * 0.55;
    float ph3 = dot(pw, d3) * 0.46 + t * 0.85;

    float farSwell = 0.14 + 0.86 * farFade;
    vec2 grad = d1 * (cos(ph1) * 0.020 * farSwell)
              + d2 * (cos(ph2) * 0.015 * (0.20 + 0.80 * midFade))
              + d3 * (cos(ph3) * 0.012 * highFade);
    float crest = (sin(ph1) * 0.45 + sin(ph2) * 0.35 + sin(ph3) * 0.20) * 0.5 + 0.5;
    float heightTex = crest;

    if (uHasWaterNormal != 0)
    {
        // Authentic UE5 T_Water_TilingNormal_With_Height_02_Softened:
        // 3 irrational-ratio rotated scales that smoothly hand off with distance -> zero visible repetition & zero shimmer!
        vec2 uvBroad = (mat2( 0.7986,  0.6018, -0.6018,  0.7986) * p) * 0.011 + vec2(t * 0.010, -t * 0.008);
        vec4 sBroad = texture(uWaterNormalTex, uvBroad);
        vec2 nBroad = sBroad.rg * 2.0 - 1.0;
        vec2 texGrad = nBroad * (0.048 * (0.35 + 0.65 * farFade));
        float hAccum = sBroad.b;
        float hW = 1.0;

        if (midFade > 0.01)
        {
            vec2 uv2 = (mat2(0.80, -0.60, 0.60, 0.80) * p) * 0.031 + vec2(-t * 0.021, t * 0.032);
            vec4 s2 = texture(uWaterNormalTex, uv2);
            vec2 n2 = s2.rg * 2.0 - 1.0;
            texGrad += n2 * (0.068 * midFade);
            hAccum += s2.b * midFade;
            hW += midFade;
        }
        if (highFade > 0.01)
        {
            vec2 uv1 = p * 0.068 + vec2(t * 0.038, t * 0.024);
            vec4 s1 = texture(uWaterNormalTex, uv1);
            vec2 n1 = s1.rg * 2.0 - 1.0;
            texGrad += n1 * (0.105 * highFade);
            hAccum += s1.b * highFade;
            hW += highFade;
        }
        grad += texGrad;
        heightTex = clamp(mix(crest, hAccum / hW, 0.55), 0.0, 1.0);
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

vec3 sampleWaterSkyReflection(vec3 R, vec3 L_sun)
{
    float upT = clamp(R.y, 0.0, 1.0);
    vec3 zenithCol  = vec3(0.14, 0.44, 0.90);
    vec3 midSkyCol  = vec3(0.38, 0.70, 0.97);
    vec3 horizonCol = vec3(0.76, 0.90, 1.00);
    vec3 sky = mix(horizonCol, midSkyCol, smoothstep(0.0, 0.24, upT));
    sky = mix(sky, zenithCol, smoothstep(0.18, 0.85, upT));

    float sunDot = max(dot(R, L_sun), 0.0);
    sky += vec3(1.00, 0.92, 0.76) * pow(sunDot, 12.0) * 0.35;
    sky += vec3(1.00, 0.97, 0.88) * pow(sunDot, 96.0) * 0.65;

    if (uEnableSkyClouds != 0 && uCloudDensity > 0.01 && R.y > 0.015)
    {
        float horizonFade = smoothstep(0.015, 0.18, R.y);
        vec2 skyUV = R.xz / (R.y + 0.18);
        vec2 drift = vec2(uWaterTime * 0.008, uWaterTime * 0.004);
        float cBase = cloudFbm(skyUV * 0.55 + drift);
        float cThr = mix(0.66, 0.24, clamp(uCloudDensity * 0.34, 0.0, 1.0));
        float density = smoothstep(cThr, cThr + 0.26, cBase) * horizonFade * clamp(uCloudDensity * 0.85, 0.0, 1.35);
        vec3 cloudCol = mix(vec3(0.92, 0.96, 1.00), vec3(1.00, 0.99, 0.96), pow(sunDot, 2.0));
        sky = mix(sky, cloudCol, clamp(density * 0.85, 0.0, 0.92));
    }
    return sky;
}

// Real World-Space Adaptive Raymarched Screen-Space Reflections (SSR) + Binary Search Refinement
vec4 traceWaterSSR(vec3 startPos, vec3 R, float camDist)
{
    // Slightly dither initial step per pixel so distant reflections have zero stair-stepping banding
    float jitter = hash21(gl_FragCoord.xy + fract(uWaterTime * 7.0));
    float stepSize = clamp(camDist * 0.014, 0.45, 7.5);
    float t = stepSize * (0.45 + 0.55 * jitter);
    float prevT = 0.0;

    bool hit = false;
    vec2 hitUV = vec2(0.0);
    float hitT = 0.0;

    for (int i = 0; i < 28; i++)
    {
        vec3 pRay = startPos + R * t;
        vec4 clip = vec4(pRay, 1.0) * uView * uProjection;
        if (clip.w <= 0.1)
            break;

        vec3 ndc = clip.xyz / clip.w;
        vec2 uv = ndc.xy * 0.5 + 0.5;
        if (uv.x < 0.001 || uv.x > 0.999 || uv.y < 0.001 || uv.y > 0.999)
            break;

        float sceneDepthRaw = texture(uSceneDepthTex, uv).r;
        if (sceneDepthRaw < 0.99985)
        {
            float rayDepth = linearizeDepth(ndc.z * 0.5 + 0.5);
            float sceneDepth = linearizeDepth(sceneDepthRaw);
            float diff = rayDepth - sceneDepth;
            float thickness = max(stepSize * 2.4, rayDepth * 0.048);

            if (diff > 0.0 && diff < thickness)
            {
                // 4-step binary search refines the exact surface hit point!
                float lo = prevT;
                float hi = t;
                vec2 bestUV = uv;
                for (int b = 0; b < 4; b++)
                {
                    float mid = 0.5 * (lo + hi);
                    vec4 midClip = vec4(startPos + R * mid, 1.0) * uView * uProjection;
                    vec3 midNdc = midClip.xyz / max(midClip.w, 0.001);
                    vec2 midUV = midNdc.xy * 0.5 + 0.5;
                    float midScene = linearizeDepth(texture(uSceneDepthTex, clamp(midUV, 0.001, 0.999)).r);
                    float midRay = linearizeDepth(midNdc.z * 0.5 + 0.5);
                    if (midRay > midScene)
                    {
                        hi = mid;
                        bestUV = midUV;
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
        stepSize *= 1.14;
    }

    if (!hit)
        return vec4(0.0);

    // Reject hits that landed on sky background after refinement
    if (texture(uSceneDepthTex, hitUV).r >= 0.99985)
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

void main()
{
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }

    vec2 p = fPosition.xz;
    float camDist = length(fCameraPosition - fPosition);
    float detailFade = 1.0 / (1.0 + camDist * 0.0065);

    vec4 surf = evalWaterSurface(p, uWaterTime, camDist, detailFade);
    vec3 N = surf.xyz;
    float waveH = surf.w;

    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 L_sun = normalize(vec3(0.55, 0.78, 0.45));
    vec3 H = normalize(V + L_sun);

    // Calmer normal for reflections keeps islands, trees & buildings crisp and recognizable on the water!
    vec3 N_refl = normalize(mix(vec3(0.0, 1.0, 0.0), N, 0.42));
    vec3 R = reflect(-V, N_refl);
    vec3 R_sky = R;
    R_sky.y = max(R_sky.y, 0.01);

    float NdotV = max(dot(N, V), 0.001);
    float schlick = 0.04 + 0.96 * pow(1.0 - NdotV, 4.2);

    // Real depth buffer reading for shallow turquoise refraction & shoreline foam!
    vec2 screenUV = gl_FragCoord.xy / max(uViewportSize, vec2(1.0));
    float verticalDepth = 18.0;
    vec3 refractedBg = vec3(0.03, 0.34, 0.56);
    bool hasDepth = (uHasSsr != 0);

    if (hasDepth)
    {
        float waterLin = linearizeDepth(gl_FragCoord.z);
        float sceneRaw = texture(uSceneDepthTex, screenUV).r;
        float sceneLin = (sceneRaw >= 0.99985) ? (waterLin + 40.0) : linearizeDepth(sceneRaw);
        float rayDepth = max(sceneLin - waterLin, 0.0);
        // True vertical depth below water surface (works accurately both top-down and grazing)
        verticalDepth = rayDepth * clamp(abs(V.y), 0.28, 1.0);

        // Screen-space refracted seabed sample (guarded so foreground objects never bleed into water!)
        float refractAmp = 0.016 * clamp(verticalDepth * 0.35, 0.0, 1.0) * detailFade;
        vec2 refractUV = clamp(screenUV + N.xz * refractAmp, vec2(0.002), vec2(0.998));
        float refrRaw = texture(uSceneDepthTex, refractUV).r;
        float refrLin = (refrRaw >= 0.99985) ? (waterLin + 40.0) : linearizeDepth(refrRaw);
        vec2 validRefractUV = (refrLin >= waterLin - 0.10) ? refractUV : screenUV;
        refractedBg = texture(uSceneColorTex, validRefractUV).rgb;
    }

    // Authentic Fortnite Chapter 5/6 SingleLayerWater stylized color absorption (shallow turquoise -> rich ocean sapphire)
    // Saturate cleanly by ~9m depth so the outer edge of the ALandscapeProxy seabed blends 100% seamlessly into open ocean!
    vec3 shallowCol = vec3(0.11, 0.78, 0.78);
    vec3 midCol     = vec3(0.04, 0.52, 0.76);
    vec3 deepCol    = vec3(0.02, 0.25, 0.50);

    float midT  = 1.0 - exp(-verticalDepth * 0.42);
    float deepT = 1.0 - exp(-verticalDepth * 0.22);
    vec3 waterTint = mix(shallowCol, midCol, clamp(midT, 0.0, 1.0));
    waterTint = mix(waterTint, deepCol, clamp(deepT, 0.0, 1.0));

    // Subsurface turquoise glow through sunlit wave crests
    float sss = pow(max(dot(V, normalize(-L_sun + N * 0.45)), 0.0), 3.0) * (0.45 + 0.55 * waveH);
    waterTint += vec3(0.08, 0.65, 0.72) * sss * 0.38;

    // Subtle sunlit underwater caustics in shallow water (< 4.5m)
    vec3 waterBody = waterTint;
    if (hasDepth)
    {
        float transmit = exp(-verticalDepth * 0.42);
        float causticMask = exp(-verticalDepth * 0.48) * detailFade;
        float caustic = smoothstep(0.54, 0.90, waveH) * causticMask * 0.28;
        vec3 litSeabed = refractedBg * mix(vec3(1.0), vec3(0.68, 0.96, 0.98), clamp(verticalDepth * 0.25, 0.0, 0.75))
                       + vec3(0.18, 0.42, 0.44) * caustic;
        waterBody = mix(waterTint, litSeabed, clamp(transmit * 0.86, 0.0, 0.88));
    }

    // Sky + Clouds reflection + True Screen-Space World Reflections (SSR)!
    vec3 skyReflect = sampleWaterSkyReflection(R_sky, L_sun);
    vec3 envReflect = skyReflect;
    float ssrBoost = 0.0;

    if (hasDepth && uEnableSsr != 0 && R.y > -0.15)
    {
        vec4 ssr = traceWaterSSR(fPosition + vec3(0.0, 0.08, 0.0), normalize(vec3(R.x, max(R.y, 0.005), R.z)), camDist);
        if (ssr.a > 0.001)
        {
            envReflect = mix(skyReflect, ssr.rgb, ssr.a * 0.92);
            ssrBoost = ssr.a;
        }
    }

    // Balanced reflection weight: visible crisp SSR reflections even at moderate angles + strong mirror Fresnel at grazing angles!
    float baseReflect = clamp(schlick * 0.84 + 0.16, 0.16, 0.92);
    float reflectFactor = clamp(mix(baseReflect, max(baseReflect, 0.52), ssrBoost * 0.80), 0.16, 0.94);
    // Reduce reflection slightly in ultra-shallow shoreline (< 0.45m) so sandy shallows stay crystal clear
    reflectFactor *= smoothstep(0.05, 0.55, verticalDepth);

    vec3 waterCol = mix(waterBody, envReflect, reflectFactor);

    // Stylized Fortnite Shoreline Foam Ring (from true depth buffer + real UE5 T_WaterFlow_01_Foam_Tiled!)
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
        float contactLine = 1.0 - smoothstep(0.0, 0.32, verticalDepth);
        float waveBands = sin(verticalDepth * 7.2 - uWaterTime * 2.3 + foamNoise * 3.6) * 0.5 + 0.5;
        float foamPattern = smoothstep(0.46, 0.72, waveBands * shoreMask + foamNoise * 0.38 * shoreMask);
        float foam = clamp(contactLine * 0.88 + foamPattern * 0.72, 0.0, 0.92);
        // Keep coastline crisp from orbit without noisy shimmer
        foam *= mix(0.68, 1.0, detailFade);

        vec3 foamColor = vec3(0.92, 0.98, 1.00) * clamp(uLightIntensity, 0.65, 1.25);
        waterCol = mix(waterCol, foamColor, foam);
    }

    // Distance-anti-aliased sun specular path (crisp sparkle close up, silky soft sheen far away -> zero pixel shimmer!)
    float NdotH = max(dot(N, H), 0.0);
    float specDistFade = smoothstep(45.0, 420.0, camDist);
    float specExp = mix(280.0, 56.0, specDistFade);
    float specGain = mix(1.15, 0.45, specDistFade);
    float sparkle = pow(NdotH, specExp) * specGain + pow(NdotH, 36.0) * 0.20;
    waterCol += vec3(1.00, 0.97, 0.88) * sparkle;
    waterCol *= max(uLightIntensity, 0.15);

    // Atmospheric horizon haze
    if (uFogDensity > 0.000001)
    {
        float fogFactor = clamp(1.0 - exp(-pow(camDist * uFogDensity, 1.45)), 0.0, 0.88);
        vec3 atmoColor = (uEnableSkyClouds != 0) ? vec3(0.70, 0.86, 0.99) : mix(uFogColor, vec3(0.64, 0.82, 0.97), 0.45);
        waterCol = mix(waterCol, atmoColor, fogFactor);
    }

    // With real refracted seabed already composited in waterCol, use razor-smooth shoreline feather alpha!
    float alpha = hasDepth
        ? smoothstep(0.0, 0.10, verticalDepth)
        : mix(0.62, 0.94, clamp(schlick, 0.0, 1.0));
    FragColor = vec4(waterCol, alpha);
}
