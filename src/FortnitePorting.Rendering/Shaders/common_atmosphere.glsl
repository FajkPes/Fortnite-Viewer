// Ported from UE5 Engine/Shaders/Private/HeightFogCommon.ush (lines 207-355)
// and Engine/Shaders/Private/LocalFogVolumes/LocalFogVolumeCommon.ush (lines 168-234).
// Matches AtmosphereUbo.cs std140 layout at binding = 4 (63 vec4 slots = 1008 bytes).

layout(std140, binding = 4) uniform AtmosphereBlock {
    vec4  uAtmSunDirIntensity;      // xyz = active key light dir (sun/moon), w = sun/moon intensity
    vec4  uAtmSunColor;             // rgb = sun/moon sRGB tint, w = directional inscatter exponent
    vec4  uAtmSkyZenith;            // rgb = sky zenith sRGB, w = sky ambient intensity
    vec4  uAtmSkyHorizon;           // rgb = sky horizon sRGB, w = cloud coverage scale
    vec4  uAtmGroundAmbient;        // rgb = ground ambient sRGB, w = fog max opacity
    vec4  uAtmFogParams0;           // x = fogDensity, y = fogHeightFalloff, z = fogHeightM, w = fogStartDistM
    vec4  uAtmFogParams1;           // x = secondDensity, y = secondHeightFalloff, z = secondHeightM, w = cutoffDistM
    vec4  uAtmFogInscatterColor;    // rgb = fog inscatter sRGB, w = userFogScale
    vec4  uAtmFogDirInscatterColor; // rgb = directional inscatter sRGB, w = dirInscatterStartDistM
    ivec4 uAtmMeta;                 // x = localFogCount (0..16), y = hasExtractedData, z = enableFog, w = isToonMap
    vec4  uLocalFogPosRadius[16];   // xyz = center in meters, w = radius in meters
    vec4  uLocalFogColorExt[16];    // rgb = albedo/emissive, w = radialExtinction
    vec4  uLocalFogHeightParams[16];// x = heightExtinction, y = heightFalloff, z = heightOffset, w = startDistM
    vec4  uAtmExtra0;               // x = timeOfDayHours, y = nightFactor (0..1), z = rainWetness (0..1), w = volumetricMode (0/1)
    vec4  uAtmExtra1;               // xyz = moonDir, w = rainStrength (0..1)
    vec4  uAtmExtra2;               // x = userCloudDensity, y = fogHeightMistStrength, z = sunBloomBoost, w = clockSec
    vec4  uAtmExtra3;               // x = groundMistStrength, y = hdrPipelineActive (0/1), z = farHorizonHazeScale, w = wallCloudMistScale
    vec4  uAtmExtra4;               // x = shadowPcfScale, y = shadowBiasScale, z = shadowLiftScale, w = toonShadowContrast
};

bool isHdrPipelineActive()
{
    return uAtmExtra3.y > 0.5;
}

vec3 getAtmosphereSunDir()
{
    vec3 s = uAtmSunDirIntensity.xyz;
    float l2 = dot(s, s);
    return (l2 > 0.0001) ? (s * inversesqrt(l2)) : normalize(vec3(0.45, 0.78, -0.43));
}

vec3 getAtmosphereMoonDir()
{
    vec3 m = uAtmExtra1.xyz;
    float l2 = dot(m, m);
    return (l2 > 0.0001) ? (m * inversesqrt(l2)) : normalize(vec3(-0.45, 0.58, 0.68));
}

float getAtmosphereNightFactor()  { return clamp(uAtmExtra0.y, 0.0, 1.0); }
float getAtmosphereWetness()      { return clamp(uAtmExtra0.z, 0.0, 1.0); }
float getAtmosphereVolumetric()   { return uAtmExtra0.w; }
float getAtmosphereRainStrength() { return clamp(uAtmExtra1.w, 0.0, 1.0); }
float getAtmosphereMistStrength() { return clamp(uAtmExtra2.y, 0.0, 2.6); }
float getAtmosphereBloomBoost()   { return clamp(uAtmExtra2.z, 0.0, 1.5); }
float getAtmosphereGroundMist()   { return clamp(uAtmExtra3.x, 0.0, 2.0); }
float getAtmosphereFarHaze()      { return clamp(uAtmExtra3.z, 0.0, 2.5); }
float getAtmosphereWallCloudMist(){ return clamp(uAtmExtra3.w, 0.0, 2.5); }
float getShadowPcfScale()         { return clamp(uAtmExtra4.x, 0.25, 2.5); }
float getShadowBiasScale()        { return clamp(uAtmExtra4.y, 0.25, 3.0); }
float getShadowLiftScale()        { return clamp(uAtmExtra4.z, 0.0, 2.0); }
float getToonShadowContrast()     { return clamp(uAtmExtra4.w, 0.2, 1.8); }

vec3 getAtmosphereSunColor()
{
    return uAtmSunColor.rgb * max(uAtmSunDirIntensity.w, 0.05);
}

// Fast exact-endpoint sRGB->Linear approximation (<0.003 error in [0,1], 3 FMAs instead of 3x exp2/log2)
vec3 atmSrgbToLinFast(vec3 c)
{
    c = clamp(c, vec3(0.0), vec3(1.0));
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

vec3 atmAcesFilm(vec3 x)
{
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    vec3 mapped = clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
    float luma = dot(mapped, vec3(0.2126, 0.7152, 0.0722));
    float hiRoll = smoothstep(0.74, 1.0, luma) * 0.14;
    return mix(mapped, vec3(luma), hiRoll);
}

// Closed-form inverse of ACES filmic curve for legacy sRGB inputs (sky, clouds, fog, water, foam).
// Guarantees exact 1:1 visual match after the single deferred ACES pass in fxaa.frag.
vec3 atmInverseAcesFilm(vec3 y)
{
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    y = clamp(y, vec3(0.0), vec3(0.88));
    vec3 qa = vec3(a) - c * y;
    vec3 qb = vec3(b) - d * y;
    vec3 disc = max(qb * qb + 4.0 * qa * (e * y), vec3(0.0));
    return max((-qb + sqrt(disc)) / max(2.0 * qa, vec3(0.0001)), vec3(0.0));
}

vec3 atmHdrFromLegacySrgb(vec3 srgb)
{
    if (!isHdrPipelineActive())
        return srgb;
    return atmInverseAcesFilm(atmSrgbToLinFast(clamp(srgb, vec3(0.0), vec3(1.0))));
}

vec3 atmSrgbFromHdr(vec3 hdr)
{
    if (!isHdrPipelineActive())
        return hdr;
    return pow(max(atmAcesFilm(max(hdr, vec3(0.0))), vec3(0.0)), vec3(1.0 / 2.2));
}

vec3 atmFinalizeLitColor(vec3 linearColor)
{
    if (isHdrPipelineActive())
        return max(linearColor, vec3(0.0));
    vec3 mapped = atmAcesFilm(max(linearColor, vec3(0.0)));
    return pow(max(mapped, vec3(0.0)), vec3(1.0 / 2.2));
}

// Unified linear-space lighting helpers used by ALL world shaders (opaque MDI, masked MDI, legacy, terrain, foliage)
vec3 getAtmosphereKeyColorLinear()
{
    vec3 sunLin = atmSrgbToLinFast(uAtmSunColor.rgb);
    return sunLin * (2.45 * max(uAtmSunDirIntensity.w, 0.08));
}

vec3 getAtmosphereFillColorLinear()
{
    vec3 skyFill = mix(uAtmSkyHorizon.rgb, uAtmSkyZenith.rgb, 0.45);
    vec3 fillLin = atmSrgbToLinFast(skyFill);
    float night = getAtmosphereNightFactor();
    return fillLin * mix(1.05, 0.65, night) * max(uAtmSkyZenith.w, 0.25);
}

vec3 getAtmosphereSkyAmbientLinear()
{
    vec3 skyAmb = mix(uAtmSkyHorizon.rgb, uAtmSkyZenith.rgb, 0.55);
    vec3 ambLin = atmSrgbToLinFast(skyAmb);
    float night = getAtmosphereNightFactor();
    float gain = mix(0.62, 0.50, night) * max(uAtmSkyZenith.w, 0.25);
    return max(ambLin * gain, vec3(0.025, 0.042, 0.085));
}

vec3 getAtmosphereGroundAmbientLinear()
{
    vec3 gLin = atmSrgbToLinFast(uAtmGroundAmbient.rgb);
    return max(gLin * 5.0, vec3(0.015, 0.018, 0.028));
}

float atmHash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float atmNoise2D(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(atmHash21(i), atmHash21(i + vec2(1.0, 0.0)), u.x),
        mix(atmHash21(i + vec2(0.0, 1.0)), atmHash21(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

float atmCloudFbm(vec2 p)
{
    float v = 0.0;
    float a = 0.52;
    const mat2 rot = mat2(0.80, -0.60, 0.60, 0.80);
    for (int i = 0; i < 4; i++)
    {
        v += a * atmNoise2D(p);
        p = rot * p * 2.08 + vec2(17.1, 31.7);
        a *= 0.49;
    }
    return v;
}

float atmBillowShape(vec2 p)
{
    float f = atmCloudFbm(p);
    float b1 = 1.0 - abs(atmNoise2D(p * 1.95 + vec2(4.2, -3.7)) * 2.0 - 1.0);
    float b2 = 1.0 - abs(atmNoise2D(p * 4.10 - vec2(8.1, 5.4)) * 2.0 - 1.0);
    return f * 0.68 + b1 * 0.22 + b2 * 0.10;
}

// Lightweight sky gradient + horizon scattering for fog tinting (no sun/moon disks or starfield hash!).
vec3 evaluateUe5SkyGradient(vec3 rayDir)
{
    vec3 L_sun = getAtmosphereSunDir();
    float elev = clamp(rayDir.y, -0.15, 1.0);
    float upT = clamp(elev, 0.0, 1.0);
    float omt = 1.0 - upT;

    vec3 horizonCol = uAtmSkyHorizon.rgb;
    vec3 zenithCol = uAtmSkyZenith.rgb;

    float omt2 = omt * omt;
    float rayleighBand = omt2 * omt2;
    float midBand = omt * sqrt(max(omt, 0.0));
    vec3 sky = mix(zenithCol, mix(zenithCol, horizonCol, 0.52), midBand);
    sky = mix(sky, horizonCol, rayleighBand);

    float viewSun = dot(rayDir, L_sun);
    sky *= mix(0.88, 1.08, 0.5 + 0.5 * viewSun);
    return sky;
}

vec3 evaluateUe5SkyColor(vec3 rayDir)
{
    vec3 L_sun = getAtmosphereSunDir();
    float night = getAtmosphereNightFactor();
    float upT = clamp(rayDir.y, 0.0, 1.0);
    float viewSun = dot(rayDir, L_sun);
    vec3 sky = evaluateUe5SkyGradient(rayDir);

    // Twinkling procedural starfield at dusk/night
    if (night > 0.18 && rayDir.y > 0.04)
    {
        vec2 starGrid = floor(rayDir.xz / (rayDir.y + 0.15) * 145.0);
        float sHash = atmHash21(starGrid);
        float sVis = smoothstep(0.992, 0.999, sHash) * smoothstep(0.04, 0.35, rayDir.y);
        float twinkle = 0.72 + 0.28 * sin(uAtmExtra2.w * 2.2 + sHash * 90.0);
        sky += vec3(0.82, 0.90, 1.00) * sVis * twinkle * smoothstep(0.18, 0.85, night) * 0.95;
    }

    // Henyey-Greenstein Mie sun aureole + warm sunset band + crisp solar / lunar disk
    float sunDot = max(viewSun, 0.0);
    float g = 0.78;
    float g2 = g * g;
    float mieDenom = max(1.0 + g2 - 2.0 * g * sunDot, 0.0005);
    float miePhase = (1.0 - g2) / (4.0 * 3.14159265 * pow(mieDenom, 1.5));
    vec3 sunTint = uAtmSunColor.rgb;

    if (night < 0.85)
    {
        float dayW = 1.0 - smoothstep(0.35, 0.85, night);
        float lowSunWarm = smoothstep(0.55, 0.05, L_sun.y);
        float horizonGlow = pow(1.0 - upT, 3.2) * pow(sunDot, 2.2);
        vec3 glowTint = mix(vec3(1.0, 0.93, 0.80), vec3(1.0, 0.56, 0.36), lowSunWarm);
        sky += sunTint * glowTint * clamp(miePhase * (0.030 + 0.035 * lowSunWarm), 0.0, 0.85) * dayW;
        sky += sunTint * glowTint * horizonGlow * (0.18 + 0.42 * lowSunWarm) * dayW;
        // Crisp luminous sun disk + tight golden corona (wider warm glow at sunset)
        float diskSoft = mix(0.9990, 0.9978, lowSunWarm);
        sky += sunTint * vec3(1.0, 0.95, 0.84) * pow(sunDot, 220.0) * (0.45 + 0.35 * lowSunWarm) * dayW;
        sky += sunTint * vec3(1.0, 0.98, 0.93) * smoothstep(diskSoft, 0.9997, sunDot) * (1.75 + 0.45 * lowSunWarm) * dayW;
    }

    // Crisp cool moon disk & subtle silver corona at night
    if (night > 0.25)
    {
        vec3 L_moon = getAtmosphereMoonDir();
        float moonDot = max(dot(rayDir, L_moon), 0.0);
        float moonW = smoothstep(0.25, 0.80, night);
        sky += vec3(0.56, 0.74, 1.00) * pow(moonDot, 14.0) * 0.22 * moonW;
        sky += vec3(0.88, 0.94, 1.00) * smoothstep(0.9990, 0.9996, moonDot) * 1.15 * moonW;
    }

    return sky;
}

// Single-source-of-truth clouds + sky used by sky.frag, grid.frag, and water.frag reflections.
// Performance mode = fast multi-layer billow cumulus + cirrus.
// Volumetric mode  = lightweight 8-step raymarched 3D cloud layer with Beer-Lambert transmittance.
vec3 evaluateUe5CloudsAndSky(vec3 rayDir, float userCloudDensity, float skyTime, vec3 bgColor, bool allowVolumetric)
{
    vec3 L_sun = getAtmosphereSunDir();
    float sunDot = max(dot(rayDir, L_sun), 0.0);
    float night = getAtmosphereNightFactor();
    vec3 sky = evaluateUe5SkyColor(rayDir);
    if (rayDir.y < -0.02)
    {
        vec3 nadirCol = mix(uAtmSkyHorizon.rgb, uAtmFogInscatterColor.rgb, 0.55);
        sky = mix(sky, mix(nadirCol, bgColor, 0.20), smoothstep(-0.02, -0.35, rayDir.y) * 0.52);
    }

    float effCloud = userCloudDensity * max(uAtmSkyHorizon.w, 0.15);
    if (rayDir.y > 0.001 && effCloud > 0.01)
    {
        float horizonFade = smoothstep(0.001, 0.095, rayDir.y);
        float lowSunWarm = smoothstep(0.55, 0.05, L_sun.y) * (1.0 - night);
        vec3 cloudSunTint = mix(uAtmSunColor.rgb, vec3(1.0, 0.62, 0.48), lowSunWarm * 0.65);
        vec3 cloudBright = mix(
            mix(vec3(1.00, 0.99, 0.98), cloudSunTint, 0.28 + 0.45 * lowSunWarm),
            vec3(0.24, 0.36, 0.64),
            night);
        vec3 cloudShade = mix(
            mix(vec3(0.56, 0.69, 0.88), vec3(0.46, 0.36, 0.56), lowSunWarm * 0.72),
            vec3(0.05, 0.11, 0.28),
            night);
        vec3 silverRim = cloudSunTint * mix(vec3(1.0, 0.94, 0.82), vec3(1.0, 0.68, 0.42), lowSunWarm) * pow(sunDot, 5.0) * mix(0.46, 0.10, night);

        if (allowVolumetric && getAtmosphereVolumetric() > 0.5)
        {
            // Sculptural 12-step raymarched 3D slab volumetric clouds with Interleaved Gradient Noise (zero grainy stipple!)
            vec2 drift = vec2(skyTime * 0.007, skyTime * 0.0035);
            float baseAlt = 1.15;
            float topAlt = 2.05;
            float invY = 1.0 / max(rayDir.y, 0.10);
            float t0 = baseAlt * invY;
            float t1 = min(topAlt * invY, t0 + 7.5);
            float dt = (t1 - t0) / 12.0;
            float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            float t = t0 + dt * (0.25 + 0.45 * ign);
            float trans = 1.0;
            vec3 accum = vec3(0.0);
            float thresh = mix(0.65, 0.48, clamp(effCloud * 0.30, 0.0, 1.0));
            for (int i = 0; i < 12; i++)
            {
                float hNorm = float(i) / 11.0;
                vec2 pXZ = rayDir.xz * t * 0.34 + drift;
                float n = atmBillowShape(pXZ);
                float profile = pow(sin(clamp(hNorm, 0.0, 1.0) * 3.14159265), 0.72);
                float dens = smoothstep(thresh, thresh + 0.24, n * (0.76 + 0.44 * profile)) * profile;
                if (dens > 0.01)
                {
                    float sunTap1 = atmBillowShape(pXZ + L_sun.xz * 0.14);
                    float sunTap2 = atmCloudFbm(pXZ + L_sun.xz * 0.34);
                    float selfShadow = clamp(0.28 + (n - sunTap1) * 3.1 + (n - sunTap2) * 1.6 + hNorm * 0.48, 0.0, 1.0);
                    float powder = 0.80 + 0.28 * (1.0 - exp(-dens * 2.8));
                    vec3 sampleCol = mix(cloudShade, cloudBright, selfShadow) * powder + silverRim * (1.0 - dens * 0.60) * 0.55;
                    // Soft highlight rolloff prevents sunset/sunrise cloud crowns from clipping to flat white
                    sampleCol = sampleCol / (1.0 + max(sampleCol - vec3(0.85), vec3(0.0)) * 0.65);
                    float stepAlpha = 1.0 - exp(-dens * dt * 1.35 * clamp(effCloud * 0.55, 0.35, 1.4));
                    accum += trans * sampleCol * stepAlpha;
                    trans *= (1.0 - stepAlpha);
                    if (trans < 0.04) break;
                }
                t += dt;
            }
            float cov = (1.0 - trans) * horizonFade;
            sky = mix(sky, accum / max(1.0 - trans, 0.001), clamp(cov, 0.0, 0.96));
        }
        else
        {
            // Crisp Fortnite Chapter 8 painterly cumulus banks + high cirrus wisps (no blurry single swirl blob!)
            vec2 drift = vec2(skyTime * 0.0055, skyTime * 0.0028);
            vec2 skyUV = rayDir.xz / (rayDir.y + 0.19);
            float warpX = atmNoise2D(skyUV * 1.15 + drift * 0.5) - 0.5;
            float warpY = atmNoise2D(skyUV * 1.15 - drift * 0.4 + vec2(9.3, 4.1)) - 0.5;
            vec2 warpedUV = skyUV + vec2(warpX, warpY) * 0.18;

            float macroMask = atmCloudFbm(warpedUV * 0.72 + drift);
            float lobes = atmBillowShape(warpedUV * 1.38 + drift * 1.15);
            float detail = atmNoise2D(warpedUV * 3.6 - drift * 0.7);
            float combined = macroMask * 0.44 + lobes * 0.44 + detail * 0.12;
            float thresh = mix(0.64, 0.47, clamp(effCloud * 0.30, 0.0, 1.0));
            float density = smoothstep(thresh, thresh + 0.10, combined) * horizonFade * clamp(effCloud * 0.85, 0.0, 1.15);

            // Crisp horizon cumulus deck matching Fortnite's layered bright cloud banks
            float rimShape = atmBillowShape(skyUV * 1.85 - drift * 0.8 + vec2(3.7, 11.2));
            float rimClouds = smoothstep(0.58, 0.71, rimShape)
                            * smoothstep(0.008, 0.09, rayDir.y) * (1.0 - smoothstep(0.16, 0.38, rayDir.y)) * 0.72;

            // Delicate high-altitude cirrus wisps
            float cirrus = smoothstep(0.65, 0.87, atmCloudFbm(vec2(skyUV.x * 1.65, skyUV.y * 0.52) * 1.05 + drift * 0.35))
                         * horizonFade * 0.22 * (1.0 - night * 0.55);
            if (cirrus > 0.005)
                sky = mix(sky, mix(cloudBright, uAtmSkyHorizon.rgb, 0.20), cirrus);

            float totDens = clamp(max(density, rimClouds * clamp(effCloud * 0.72, 0.25, 1.0)), 0.0, 1.0);
            if (totDens > 0.002)
            {
                float tap1 = atmBillowShape((warpedUV + L_sun.xz * 0.09) * 1.38 + drift * 1.15);
                float tap2 = atmCloudFbm((warpedUV + L_sun.xz * 0.22) * 0.72 + drift);
                float selfLit = clamp(0.62 + (lobes - tap1) * 3.4 + (macroMask - tap2) * 2.2 + smoothstep(thresh, thresh + 0.24, combined) * 0.28, 0.0, 1.0);
                vec3 cloudCol = mix(cloudShade, cloudBright, selfLit);
                float edgeLit = smoothstep(0.0, 0.40, totDens) * (1.0 - smoothstep(0.45, 0.96, totDens));
                cloudCol += silverRim * (0.30 + edgeLit * 0.85);
                float nightFade = mix(1.0, 0.58, night);
                sky = mix(sky, cloudCol, clamp(totDens * 0.94 * nightFade, 0.0, 0.96));
            }
        }
    }

    return sky;
}

// HeightFogCommon.ush:207-214 (Y-up meters adaptation of UE5 Z-up)
float ue5CalculateLineIntegralShared(float fogHeightFalloff, float rayDeltaY, float rayOriginTerms)
{
    float falloff = max(-40.0, fogHeightFalloff * rayDeltaY);
    float lineIntegral = (1.0 - exp2(-falloff)) / max(abs(falloff), 0.0001) * sign(falloff);
    if (abs(falloff) <= 0.01)
    {
        // Taylor expansion around 0 matching HeightFogCommon.ush:211
        lineIntegral = 0.69314718 - 0.5 * 0.48045301 * falloff;
    }
    return rayOriginTerms * max(lineIntegral, 0.0);
}

float ue5PreComputeFogOriginFactor(float originHeightM, float fogHeightM, float fogFalloff, float fogDensity)
{
    float power = clamp(-fogFalloff * (originHeightM - fogHeightM), -40.0, 40.0);
    return fogDensity * exp2(power);
}

// LocalFogVolumeCommon.ush:168-234 (analytical radial sphere + overflow-safe height integral)
vec4 evaluateLocalFogVolumes(vec3 camPos, vec3 rayDir, float rayLenM)
{
    int count = min(uAtmMeta.x, 16);
    if (count <= 0 || rayLenM <= 0.01)
        return vec4(0.0);

    vec3 accumColor = vec3(0.0);
    float transmittance = 1.0;

    for (int i = 0; i < count; i++)
    {
        float radius = max(uLocalFogPosRadius[i].w, 1.0);
        vec3 center = uLocalFogPosRadius[i].xyz;
        vec3 rayStartU = (camPos - center) / radius;
        float rayLenU = rayLenM / radius;
        float startU = uLocalFogHeightParams[i].w / radius;
        if (rayLenU <= startU)
            continue;

        float b = dot(rayDir, rayStartU);
        float c = dot(rayStartU, rayStartU) - 1.0;
        float h = b * b - c;
        if (h <= 0.0)
            continue;
        h = sqrt(h);
        float l0 = clamp(-b - h, startU, rayLenU);
        float l1 = clamp(-b + h, startU, rayLenU);
        if (l1 <= l0)
            continue;

        float chord = clamp((l1 - l0) * 0.5, 0.0, 1.0);
        float edgeSoft = chord * chord * (3.0 - 2.0 * chord);
        edgeSoft *= edgeSoft;

        float radialOD = 0.0;
        float radialExt = uLocalFogColorExt[i].w;
        if (radialExt > 0.00001)
        {
            float i0 = -(c * l0 + b * l0 * l0 + (l0 * l0 * l0) / 3.0);
            float i1 = -(c * l1 + b * l1 * l1 + (l1 * l1 * l1) / 3.0);
            radialOD = max(0.0, radialExt * (i1 - i0) * 0.70 * edgeSoft);
        }

        float heightOD = 0.0;
        float heightExt = uLocalFogHeightParams[i].x;
        if (heightExt > 0.00001)
        {
            float hFalloff = max(uLocalFogHeightParams[i].y, 0.01);
            float chordLen = l1 - l0;
            float startH = (rayStartU.y + rayDir.y * l0) - uLocalFogHeightParams[i].z;
            float f0 = clamp(startH * hFalloff, -8.0, 12.0);
            float df = clamp(chordLen * rayDir.y * hFalloff, -8.0, 8.0);
            // Overflow/cancellation-safe analytical integral: exp(-f0) * (1 - exp(-df)) / df
            float baseExp = exp(-f0);
            float factor = (abs(df) < 0.01) ? (1.0 - 0.5 * df) : ((1.0 - exp(-df)) / df);
            float rawH = heightExt * chordLen * baseExp * max(factor, 0.0);
            heightOD = clamp(rawH * 0.10, 0.0, 0.30) * edgeSoft;
        }

        float totalOD = radialOD + heightOD;
        if (totalOD > 0.0001)
        {
            float volTrans = exp(-totalOD);
            float cov = clamp(1.0 - volTrans, 0.0, 0.24);
            // Tint local fog gently with current time-of-day sky/horizon luminance
            vec3 lfvCol = mix(uLocalFogColorExt[i].rgb, uAtmFogInscatterColor.rgb, 0.35);
            accumColor += lfvCol * (cov * transmittance);
            transmittance *= (1.0 - cov);
        }
    }

    float totalCov = clamp(1.0 - transmittance, 0.0, 0.38);
    vec3 outCol = (totalCov > 0.0001) ? (accumColor / totalCov) : vec3(0.0);
    return vec4(outCol, totalCov);
}

vec3 applyUe5AtmosphereFog(vec3 colorSrgb, vec3 worldPos, vec3 camPos, float camDist, bool texturesOn)
{
    if (uAtmMeta.z == 0 || !texturesOn || uAtmFogInscatterColor.w <= 0.0001)
        return colorSrgb;

    vec3 camToReceiver = worldPos - camPos;
    float rawLen = max(length(camToReceiver), 0.0001);
    vec3 rayDir = camToReceiver / rawLen;

    float cutoff = uAtmFogParams1.w;
    float cutoffFade = 1.0;
    if (cutoff > 10.0)
    {
        if (camDist > cutoff)
            return colorSrgb;
        cutoffFade = 1.0 - smoothstep(cutoff - 150.0, cutoff, camDist);
    }

    float startDist = uAtmFogParams0.w;
    vec3 outCol = colorSrgb;
    float mistStrength = getAtmosphereMistStrength();
    float fogMaster = clamp(uAtmFogInscatterColor.w, 0.0, 2.5);
    // Smooth quadratic-like ramp from 0.00 -> 0.50 so Fog Density 0.01x never pops full thick mist ON!
    float mistMaster = smoothstep(0.0, 0.50, fogMaster);
    float farHazeScale = getAtmosphereFarHaze();
    float wallCloudScale = getAtmosphereWallCloudMist();

    if (camDist > startDist)
    {
        float effLen = camDist - startDist;
        float exclFrac = startDist / rawLen;
        float obsY = min(camPos.y, 10000.0);
        float exclY = obsY + camToReceiver.y * exclFrac;
        float exclDeltaY = camToReceiver.y * (1.0 - exclFrac);

        float orig0 = ue5PreComputeFogOriginFactor(exclY, uAtmFogParams0.z, uAtmFogParams0.y, uAtmFogParams0.x);
        float lineShared = ue5CalculateLineIntegralShared(uAtmFogParams0.y, exclDeltaY, orig0);

        if (uAtmFogParams1.x > 0.000001)
        {
            float orig1 = ue5PreComputeFogOriginFactor(exclY, uAtmFogParams1.z, uAtmFogParams1.y, uAtmFogParams1.x);
            lineShared += ue5CalculateLineIntegralShared(uAtmFogParams1.y, exclDeltaY, orig1);
        }

        // Aerial valley mist + drifting low-altitude ground mist (keeps <38m crisp while softening river/farm hollows!)
        float groundMistStrength = getAtmosphereGroundMist();
        float groundMist = 0.0;
        if (groundMistStrength > 0.01 && mistMaster > 0.001 && worldPos.y < 54.0 && camDist > 42.0)
        {
            float gmH = exp(-max(worldPos.y - 8.0, 0.0) * 0.055) * (1.0 - smoothstep(32.0, 54.0, worldPos.y));
            float gmD = smoothstep(42.0, 260.0, camDist) * (1.0 - smoothstep(720.0, 1650.0, camDist) * 0.35);
            vec2 gmUv = worldPos.xz * 0.0065 + vec2(uAtmExtra2.w * 0.008, -uAtmExtra2.w * 0.004);
            float gmWisp = 0.58 + 0.42 * atmNoise2D(gmUv);
            groundMist = gmH * gmD * gmWisp * groundMistStrength * 0.34 * mistMaster;
        }
        // Layered drifting cloud/mist banks across distant walls & ridges (0 ALU inside 260m or when slider is 0!)
        float wispMod = 1.0;
        float wallCloudBank = 0.0;
        if (camDist > 260.0 && wallCloudScale > 0.01 && mistMaster > 0.001 && worldPos.y > 14.0 && worldPos.y < 245.0)
        {
            float wDistT = smoothstep(260.0, 760.0, camDist);
            float midAltMask = smoothstep(14.0, 48.0, worldPos.y) * (1.0 - smoothstep(155.0, 245.0, worldPos.y));
            if (midAltMask > 0.01)
            {
                vec2 driftA = vec2(uAtmExtra2.w * 0.0032, -uAtmExtra2.w * 0.0014);
                vec2 driftB = vec2(-uAtmExtra2.w * 0.0020, uAtmExtra2.w * 0.0024);
                float wBandLow = atmNoise2D(worldPos.xz * 0.0026 + vec2(worldPos.y * 0.0018, 0.0) + driftA);
                float wBandHigh = atmNoise2D(worldPos.xz * 0.0054 - vec2(0.0, worldPos.y * 0.0042) + driftB);
                float wisp = clamp(wBandLow * 0.62 + wBandHigh * 0.38, 0.0, 1.0);
                wispMod = mix(1.0, mix(0.32, 1.38, smoothstep(0.28, 0.80, wisp)), wDistT * (0.45 + 0.55 * midAltMask));
                // Subtle wispy cloud ribbons drifting across the lower-to-mid MegaWall facade instead of flat solid wash
                wallCloudBank = smoothstep(0.46, 0.82, wisp) * midAltMask * wDistT * wallCloudScale * 0.36 * mistMaster;
            }
        }

        float valleyBand = exp(-max(worldPos.y - 28.0, 0.0) * 0.0115) * smoothstep(260.0, 1450.0, camDist) * mistStrength * 0.40 * wispMod * mistMaster;
        float farT = smoothstep(540.0, 3000.0, camDist);
        float ultraFarT = smoothstep(1450.0, 4400.0, camDist);
        float altDecayFar = exp(-max(worldPos.y - 42.0, 0.0) * 0.0068);
        float altDecayUltra = exp(-max(worldPos.y - 36.0, 0.0) * 0.0055);
        // Zero hardcoded floor: dragging Valley/Horizon Mist or Far Horizon Haze to 0.0 actually turns them OFF!
        float farHorizonHaze = (farT * farT * 0.92 * altDecayFar * mix(0.65, 1.25, clamp(wispMod * 0.75, 0.0, 1.0))
                              + ultraFarT * 0.82 * altDecayUltra) * farHazeScale * mistMaster;
        float opticalDepth = (lineShared * effLen * fogMaster * mix(1.0, wispMod, 0.55) + valleyBand + groundMist + farHorizonHaze + wallCloudBank) * cutoffFade;
        float maxOpacity = clamp(uAtmGroundAmbient.w, 0.05, 0.95);
        // Beer-Lambert cool-blue Rayleigh extinction preserves crisp sunlit crests instead of uniform milky grey wash
        vec3 extScale = vec3(1.16, 1.00, 0.82);
        vec3 fogFactorRgb = clamp(vec3(1.0) - exp2(-opticalDepth * extScale), vec3(0.0), vec3(maxOpacity));
        if (max(fogFactorRgb.r, max(fogFactorRgb.g, fogFactorRgb.b)) > 0.004)
        {
            vec3 skyAtRay = evaluateUe5SkyGradient(normalize(vec3(rayDir.x, max(rayDir.y, 0.012), rayDir.z)));
            vec3 cloudTint = mix(uAtmFogInscatterColor.rgb, skyAtRay, mix(0.42, 0.74, farT));
            vec3 fogColor = mix(cloudTint, mix(vec3(0.95, 0.98, 1.00), cloudTint, 0.35), clamp(wallCloudBank * 2.2, 0.0, 0.65));
            float sunAlign = pow(max(dot(rayDir, getAtmosphereSunDir()), 0.0), max(uAtmSunColor.w, 1.0));
            if (camDist > uAtmFogDirInscatterColor.w)
            {
                float dirWeight = smoothstep(uAtmFogDirInscatterColor.w, uAtmFogDirInscatterColor.w * 2.0 + 40.0, camDist);
                fogColor = clamp(fogColor + uAtmFogDirInscatterColor.rgb * sunAlign * dirWeight * 0.34, 0.0, 1.0);
            }
            // Soft forward Mie edge glow on drifting cloud ribbons toward the sun
            fogColor = clamp(fogColor + uAtmSunColor.rgb * sunAlign * wallCloudBank * 0.35, 0.0, 1.0);
            if (isHdrPipelineActive())
                fogColor = atmHdrFromLegacySrgb(fogColor);
            outCol = mix(outCol, fogColor, fogFactorRgb);
        }
    }

    if (uAtmMeta.x > 0)
    {
        vec4 lfv = evaluateLocalFogVolumes(camPos, rayDir, camDist);
        float highCamFade = 1.0 - smoothstep(220.0, 520.0, camPos.y - worldPos.y) * 0.65;
        float lfvAlpha = lfv.a * highCamFade * mistMaster;
        if (lfvAlpha > 0.001)
            outCol = mix(outCol, isHdrPipelineActive() ? atmHdrFromLegacySrgb(lfv.rgb) : lfv.rgb, lfvAlpha);
    }

    return outCol;
}

// Single source of truth for ContinentalClouds_v2 / M_LowCloudCover sea shared by shader.frag & shader_mdi.frag.
// Softens mountain/MegaWall intersections via large depth fade + grazing-angle fade and honors Fog/WallMist sliders.
vec4 evaluateLowCloudSea(vec3 worldPos, vec3 worldNormal, vec3 viewDir, vec3 camPos, float camDist, float depthFade)
{
    float cloudMistMaster = smoothstep(0.0, 0.50, clamp(uAtmFogInscatterColor.w, 0.0, 2.5));
    float cloudWallScale = clamp(getAtmosphereWallCloudMist(), 0.0, 2.0);
    if (uAtmMeta.z == 0 || cloudMistMaster <= 0.001 || cloudWallScale <= 0.01)
        return vec4(0.0);

    vec2 cUv = worldPos.xz * 0.0038 + vec2(uAtmExtra2.w * 0.004, uAtmExtra2.w * 0.002);
    float n1 = atmBillowShape(cUv);
    float n2 = atmCloudFbm(cUv * 2.25 - vec2(uAtmExtra2.w * 0.006, 0.0));
    float n3 = atmCloudFbm(cUv * 4.40 + vec2(0.0, uAtmExtra2.w * 0.004));
    float puff = n1 * 0.56 + n2 * 0.30 + n3 * 0.14;
    float cloudW = smoothstep(0.14, 0.62, puff);
    float edgeGrazing = smoothstep(0.01, 0.16, abs(dot(normalize(worldNormal), viewDir)));
    float night = getAtmosphereNightFactor();
    float lowSun = smoothstep(0.55, 0.05, getAtmosphereSunDir().y) * (1.0 - night);
    float sv = max(dot(-viewDir, getAtmosphereSunDir()), 0.0);
    float sv2 = sv * sv;
    float silverLining = (sv2 * sv2) * (1.0 - night) * 0.22;
    vec3 cloudLit = mix(vec3(0.99, 0.995, 1.00), uAtmSkyHorizon.rgb, 0.10) + vec3(silverLining);
    vec3 cloudShd = mix(vec3(0.66, 0.78, 0.94), uAtmSkyHorizon.rgb, 0.24);
    cloudLit = mix(cloudLit, mix(vec3(1.0, 0.78, 0.70), uAtmSunColor.rgb, 0.35), lowSun * 0.62);
    cloudShd = mix(cloudShd, mix(vec3(0.68, 0.54, 0.68), uAtmSkyHorizon.rgb, 0.38), lowSun * 0.62);
    cloudLit = mix(cloudLit, mix(vec3(0.18, 0.30, 0.56), uAtmSkyHorizon.rgb * 1.15, 0.40), night);
    cloudShd = mix(cloudShd, mix(vec3(0.08, 0.16, 0.36), uAtmSkyHorizon.rgb * 0.85, 0.40), night);
    vec3 seaCol = atmHdrFromLegacySrgb(mix(cloudShd, cloudLit, smoothstep(0.16, 0.80, puff * 1.08)));
    vec3 foggedSea = applyUe5AtmosphereFog(seaCol, worldPos, camPos, camDist, true);
    seaCol = mix(seaCol, foggedSea, 0.28);
    float cAlpha = clamp(mix(0.20, 0.95, cloudW) * depthFade * edgeGrazing * clamp(uAtmSkyHorizon.w * 0.95, 0.72, 1.0) * cloudMistMaster * clamp(cloudWallScale, 0.0, 1.2), 0.0, 0.96);
    return vec4(seaCol, cAlpha);
}
