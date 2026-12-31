// Shared UE5 SingleLayerWater surface & waterfall shading for static meshes (pools, rivers, fountains, falls).
// Included by both shader.frag (uAllowRvt == 3 fallback / non-Lit modes) and water_static_mdi.frag (GPU MDI batch).
// Strictly 7-bit ASCII.

float waterHash21(vec2 p)
{
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float waterLinearDepth(float depth01)
{
    float z = depth01 * 2.0 - 1.0;
    return (2.0 * uNearFar.x * uNearFar.y) / max(uNearFar.y + uNearFar.x - z * (uNearFar.y - uNearFar.x), 0.0001);
}

float computeDepthFade(float fadeDistMeters)
{
    if (uHasSsr == 0) return 1.0;
    vec2 screenUV = clamp(gl_FragCoord.xy / max(uViewportSize, vec2(1.0)), vec2(0.001), vec2(0.999));
    float sceneRaw = texture(uSceneDepthTex, screenUV).r;
    if (sceneRaw >= 0.999999) return 1.0;
    float sceneLin = waterLinearDepth(sceneRaw);
    float fragLin = waterLinearDepth(gl_FragCoord.z);
    return clamp((sceneLin - fragLin) / max(fadeDistMeters, 0.01), 0.0, 1.0);
}

vec4 traceStaticWaterSSR(vec3 startPos, vec3 R, float camDist)
{
    float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float stepSize = clamp(camDist * 0.022, 0.55, 8.0);
    float t = stepSize * (0.25 + 0.75 * jitter);
    float prevT = 0.0;

    bool hit = false;
    vec2 hitUV = vec2(0.0);
    float hitT = 0.0;

    vec4 startClip = vec4(startPos, 1.0) * uViewProj;
    vec4 dirClip = vec4(R, 0.0) * uViewProj;
    float inv2NF = 1.0 / max(2.0 * uNearFar.x * uNearFar.y, 1e-5);
    float linA = (uNearFar.y + uNearFar.x) * inv2NF;
    float linB = (uNearFar.y - uNearFar.x) * inv2NF;
    float bestSceneRaw = 1.0;

    for (int i = 0; i < 10; i++)
    {
        vec4 clip = startClip + dirClip * t;
        if (clip.w <= 0.1) break;

        vec3 ndc = clip.xyz / clip.w;
        vec2 uv = ndc.xy * 0.5 + 0.5;
        if (uv.x < 0.001 || uv.x > 0.999 || uv.y < 0.001 || uv.y > 0.999) break;

        float sceneRaw = texture(uSceneDepthTex, uv).r;
        if (sceneRaw < 0.999999)
        {
            float rayInvZ = max(linA - ndc.z * linB, 1e-6);
            float sceneInvZ = max(linA - (sceneRaw * 2.0 - 1.0) * linB, 1e-6);
            float rayLin = 1.0 / rayInvZ;
            float sceneLin = 1.0 / sceneInvZ;
            float diff = rayLin - sceneLin;
            float thickness = max(stepSize * 2.6, rayLin * 0.055);
            if (diff > 0.0 && diff < thickness)
            {
                float lo = prevT;
                float hi = t;
                vec2 bestUV = uv;
                bestSceneRaw = sceneRaw;
                for (int b = 0; b < 2; b++)
                {
                    float mid = 0.5 * (lo + hi);
                    vec4 midClip = startClip + dirClip * mid;
                    vec3 midNdc = midClip.xyz / max(midClip.w, 0.001);
                    vec2 midUV = midNdc.xy * 0.5 + 0.5;
                    float midSceneRaw = texture(uSceneDepthTex, clamp(midUV, 0.001, 0.999)).r;
                    float midInvRay = linA - midNdc.z * linB;
                    float midInvScene = linA - (midSceneRaw * 2.0 - 1.0) * linB;
                    if (midInvRay < midInvScene) { hi = mid; bestUV = midUV; bestSceneRaw = midSceneRaw; } else { lo = mid; }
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
    vec2 edge = smoothstep(vec2(0.0), vec2(0.09), hitUV) * smoothstep(vec2(0.0), vec2(0.09), 1.0 - hitUV);
    float distFade = 1.0 - smoothstep(120.0, 420.0, hitT);
    return vec4(reflCol, clamp(edge.x * edge.y * (0.35 + 0.65 * distFade), 0.0, 1.0));
}

vec4 evaluateStaticWaterSurface(vec3 pos, vec3 norm, vec3 baseColorTint, float camDist, bool texturesOn)
{
    vec2 wp = pos.xz;
    float detailFade = 1.0 / (1.0 + camDist * 0.0065);
    float t = uWaterTime;
    float night = (uIsWorldScene != 0) ? getAtmosphereNightFactor() : 0.0;
    vec3 Lw = (uIsWorldScene != 0) ? getAtmosphereSunDir() : normalize(vec3(0.55, 0.78, 0.45));
    vec3 Vw = normalize(fCameraPosition - pos);

    // Detect vertical waterfalls (e.g. M_NewWaterfallMat_Rewrite / MegaWall falls) vs horizontal pools/rivers
    float geoUp = abs(normalize(norm).y);
    float waterfallMask = 1.0 - smoothstep(0.42, 0.76, geoUp);
    vec3 wfCol = vec3(0.0);
    float wfAlpha = 0.0;
    if (waterfallMask > 0.01)
    {
        vec3 Nf = normalize(norm);
        if (dot(Nf, Vw) < 0.0) Nf = -Nf;
        vec2 tangXZ = normalize(vec2(-Nf.z, Nf.x) + vec2(1e-5, 0.0));
        float sideCoord = dot(pos.xz, tangXZ);
        vec2 flowUv1 = vec2(sideCoord * 0.075, pos.y * 0.042 + t * 0.55);
        vec2 flowUv2 = vec2(sideCoord * 0.140 + 0.37, pos.y * 0.085 + t * 0.92);
        float texFoam = 0.5;
        if (uHasWaterFoam != 0)
        {
            float f1 = texture(uWaterFoamTex, flowUv1).r;
            float f2 = texture(uWaterFoamTex, flowUv2).r;
            texFoam = mix(f1, f2, 0.45);
        }
        float normPerturb = 0.0;
        if (uHasWaterNormal != 0)
        {
            normPerturb = (texture(uWaterNormalTex, flowUv1 * 1.15).r - 0.5) * 0.35;
        }
        float flow1 = pos.y * 0.065 + t * 2.2 + normPerturb * 3.0;
        float flow2 = pos.y * 0.14  + t * 3.8 - normPerturb * 2.0;
        float colA = sin(sideCoord * 0.31 + sin(flow1 * 0.45) * 0.35) * 0.5 + 0.5;
        float colB = sin(sideCoord * 0.87 + 1.9 + sin(flow1 * 0.8 + sideCoord * 0.12) * 0.28) * 0.5 + 0.5;
        float rip1 = sin(flow1 + colA * 2.1) * 0.5 + 0.5;
        float rip2 = sin(flow2 - colB * 1.8) * 0.5 + 0.5;
        float foamStreak = smoothstep(0.38, 0.92, texFoam * 0.62 + colA * 0.20 + colB * 0.18 + rip1 * 0.14);
        float softMist   = smoothstep(0.18, 0.85, texFoam * 0.55 + rip2 * 0.45) * 0.28;

        vec3 tintDay = clamp(baseColorTint, vec3(0.05), vec3(1.0));
        vec3 wfDeep  = mix(tintDay * 0.48, tintDay * 0.14, night);
        vec3 wfMid   = mix(tintDay * 0.96, tintDay * 0.30, night);
        vec3 wfFoam  = mix(mix(vec3(0.86, 0.95, 1.00), tintDay * 1.15, 0.24), vec3(0.24, 0.42, 0.62), night);
        wfCol = mix(wfDeep, wfMid, clamp(colA * 0.50 + rip2 * 0.30 + texFoam * 0.20, 0.0, 1.0));
        wfCol = mix(wfCol, wfFoam, clamp(foamStreak * 0.52 + softMist * 0.36, 0.0, 0.74));
        float ndlWf = max(dot(Nf, Lw) * 0.5 + 0.5, 0.28);
        vec3 wfLight = (uIsWorldScene != 0)
            ? mix(vec3(1.0), uAtmSunColor.rgb * 1.05, 0.38) * mix(0.95, 0.42, night) * mix(0.75, 1.06, ndlWf)
            : vec3(1.0);
        wfCol *= wfLight * max(uLightIntensity, 0.15);
        wfCol = atmHdrFromLegacySrgb(wfCol);
        wfCol = applyUe5AtmosphereFog(wfCol, pos, fCameraPosition, camDist, texturesOn);
        wfAlpha = mix(0.70, 0.92, clamp(foamStreak * 0.58 + softMist, 0.0, 1.0));
        if (waterfallMask > 0.98)
            return vec4(wfCol, wfAlpha);
    }

    const vec2 d1 = vec2( 0.86,  0.51);
    const vec2 d2 = vec2(-0.42,  0.91);
    const vec2 d3 = vec2( 0.28, -0.96);
    float ph1 = dot(wp, d1) * 0.28 + t * 0.72;
    float ph2 = dot(wp, d2) * 0.52 - t * 0.60;
    float ph3 = dot(wp, d3) * 1.15 + t * 0.92;
    vec2 grad = d1 * (cos(ph1) * 0.022) + d2 * (cos(ph2) * 0.017) + d3 * (cos(ph3) * 0.012 * detailFade);
    float crest = (sin(ph1) * 0.45 + sin(ph2) * 0.35 + sin(ph3) * 0.20) * 0.5 + 0.5;
    if (uHasWaterNormal != 0)
    {
        vec2 uv1 = wp * 0.075 + vec2(t * 0.038, t * 0.024);
        vec4 s1 = texture(uWaterNormalTex, uv1);
        grad += (s1.rg * 2.0 - 1.0) * (0.08 * detailFade);
        if (camDist < 220.0)
        {
            vec2 uv2 = (mat2(0.80, -0.60, 0.60, 0.80) * wp) * 0.036 + vec2(-t * 0.021, t * 0.032);
            vec4 s2 = texture(uWaterNormalTex, uv2);
            grad += (s2.rg * 2.0 - 1.0) * (0.055 * (0.30 + 0.70 * detailFade));
            crest = clamp(mix(crest, (s1.b + s2.b) * 0.5, 0.55), 0.0, 1.0);
        }
        else
        {
            crest = clamp(mix(crest, s1.b, 0.55), 0.0, 1.0);
        }
    }
    vec3 Nw = normalize(vec3(-grad.x, 1.0, -grad.y));

    vec3 Hw = normalize(Vw + Lw);
    vec3 Nrefl = normalize(mix(vec3(0.0, 1.0, 0.0), Nw, 0.38));
    vec3 Rw = reflect(-Vw, Nrefl);
    vec3 Rsky = Rw;
    Rsky.y = max(Rsky.y, 0.01);

    float ndotv = clamp(dot(Nw, Vw), 0.001, 1.0);
    float schlick = 0.04 + 0.96 * pow(1.0 - ndotv, 4.2);

    vec2 screenUV = gl_FragCoord.xy / max(uViewportSize, vec2(1.0));
    float verticalDepth = 10.0;
    vec3 refractedBg = mix(vec3(0.04, 0.42, 0.64), vec3(0.01, 0.08, 0.22), night);
    bool hasDepth = (uHasSsr != 0);

    if (hasDepth)
    {
        float waterLin = waterLinearDepth(gl_FragCoord.z);
        float sceneRaw = texture(uSceneDepthTex, screenUV).r;
        float sceneLin = (sceneRaw >= 0.999999) ? (waterLin + 24.0) : waterLinearDepth(sceneRaw);
        verticalDepth = max(sceneLin - waterLin, 0.0) * clamp(abs(Vw.y), 0.28, 1.0);

        vec2 refractUV = clamp(screenUV + Nw.xz * (0.015 * clamp(verticalDepth * 0.35, 0.0, 1.0) * detailFade), vec2(0.002), vec2(0.998));
        float refrRaw = texture(uSceneDepthTex, refractUV).r;
        float refrLin = (refrRaw >= 0.999999) ? (waterLin + 24.0) : waterLinearDepth(refrRaw);
        refractedBg = atmSrgbFromHdr(texture(uSceneColorTex, (refrLin >= waterLin - 0.10) ? refractUV : screenUV).rgb);
    }

    vec3 shallowCol = mix(vec3(0.11, 0.78, 0.78), vec3(0.03, 0.24, 0.36), night);
    vec3 midCol     = mix(vec3(0.04, 0.52, 0.76), vec3(0.01, 0.14, 0.28), night);
    vec3 deepCol    = mix(vec3(0.02, 0.26, 0.50), vec3(0.01, 0.06, 0.18), night);
    float midExp = exp(-verticalDepth * 0.34);
    vec3 wTint = mix(shallowCol, midCol, clamp(1.0 - midExp, 0.0, 1.0));
    wTint = mix(wTint, deepCol, clamp(1.0 - exp(-verticalDepth * 0.11), 0.0, 1.0));
    float sssBase = max(dot(Vw, normalize(-Lw + Nw * 0.45)), 0.0);
    float sss = (sssBase * sssBase * sssBase) * (0.45 + 0.55 * crest);
    wTint += mix(vec3(0.08, 0.65, 0.72), vec3(0.02, 0.18, 0.32), night) * sss * mix(0.36, 0.12, night);

    vec3 wBody = wTint;
    if (hasDepth)
    {
        float transmit = midExp;
        vec3 litBed = refractedBg * mix(vec3(1.0), vec3(0.68, 0.96, 0.98), clamp(verticalDepth * 0.25, 0.0, 0.75));
        wBody = mix(wTint, litBed, clamp(transmit * 0.86, 0.0, 0.88));
    }

    float upT = clamp(Rsky.y, 0.0, 1.0);
    vec3 skyRef = (uIsWorldScene != 0)
        ? evaluateUe5SkyColor(normalize(Rsky))
        : mix(vec3(0.76, 0.90, 1.00), vec3(0.18, 0.48, 0.92), smoothstep(0.0, 0.78, upT));

    vec3 envRef = skyRef;
    float ssrBoost = 0.0;
    if (hasDepth && uEnableSsr != 0 && waterfallMask < 0.5 && Rw.y > -0.15 && camDist < 190.0)
    {
        vec4 ssr = traceStaticWaterSSR(pos + vec3(0.0, 0.08, 0.0), normalize(vec3(Rw.x, max(Rw.y, 0.005), Rw.z)), camDist);
        if (ssr.a > 0.001)
        {
            envRef = mix(skyRef, atmSrgbFromHdr(ssr.rgb), ssr.a * 0.92);
            ssrBoost = ssr.a;
        }
    }

    float baseRef = clamp(schlick * 0.84 + 0.16, 0.16, 0.92);
    float refFac = clamp(mix(baseRef, max(baseRef, 0.54), ssrBoost * 0.80), 0.16, 0.94) * smoothstep(0.05, 0.55, verticalDepth);
    vec3 wCol = mix(wBody, envRef, refFac);

    if (hasDepth && verticalDepth < 1.75)
    {
        float fNoise = (uHasWaterFoam != 0)
            ? texture(uWaterFoamTex, wp * 0.14 + vec2(t * 0.03, -t * 0.02)).r
            : waterHash21(floor(wp * 1.5));
        float shoreMask = 1.0 - smoothstep(0.0, 1.55, verticalDepth);
        float contact = 1.0 - smoothstep(0.0, 0.30, verticalDepth);
        float bands = sin(verticalDepth * 7.0 - t * 2.3 + fNoise * 3.5) * 0.5 + 0.5;
        float foam = clamp(contact * 0.85 + smoothstep(0.46, 0.72, bands * shoreMask + fNoise * 0.36 * shoreMask) * 0.68, 0.0, 0.90);
        vec3 foamCol = mix(vec3(0.92, 0.98, 1.00), vec3(0.24, 0.38, 0.56), night) * mix(clamp(uLightIntensity, 0.65, 1.25), 0.55, night);
        wCol = mix(wCol, foamCol, foam);
    }

    float ndoth = max(dot(Nw, Hw), 0.0);
    vec3 sunSpecTint = (uIsWorldScene != 0) ? mix(vec3(1.0, 0.97, 0.88), uAtmSunColor.rgb, 0.45) : vec3(1.0, 0.97, 0.88);
    float staticWaterLight = max(uLightIntensity, 0.15);
    float staticSparkle = (pow(ndoth, 320.0) * 1.10 + pow(ndoth, 42.0) * 0.18) * mix(1.0, 0.30, night);
    if (isHdrPipelineActive())
    {
        wCol = atmHdrFromLegacySrgb(wCol * staticWaterLight)
             + atmSrgbToLinFast(sunSpecTint) * (staticSparkle * 1.45 * staticWaterLight);
    }
    else
    {
        wCol += sunSpecTint * staticSparkle;
        wCol *= staticWaterLight;
    }

    wCol = applyUe5AtmosphereFog(wCol, pos, fCameraPosition, camDist, texturesOn);

    float wAlpha = hasDepth ? smoothstep(0.0, 0.10, verticalDepth) : mix(0.62, 0.92, clamp(schlick, 0.0, 1.0));
    if (waterfallMask > 0.01)
    {
        wCol = mix(wCol, wfCol, waterfallMask);
        wAlpha = mix(wAlpha, wfAlpha, waterfallMask);
    }
    return vec4(wCol, wAlpha);
}
