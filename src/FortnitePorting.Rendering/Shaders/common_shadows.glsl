// Shared 2-cascade shadow map sampling (strictly 7-bit ASCII, zero runtime overhead).
// Expects uniforms: uEnableShadows, uHasFarShadow, uShadowFarDist,
// uLightSpaceMatrix, uLightSpaceMatrixFar, uShadowMap.

const vec2 SHADOW_INV_RES = vec2(1.0 / 2048.0);

// Fixed deterministic 9-tap Poisson disk (zero per-pixel IGN stipple/diagonal noise on curved faces & skin without TAA!)
const vec2 SHADOW_PCF9_DISK[9] = vec2[9](
    vec2( 0.000000,  0.000000),
    vec2(-0.613392,  0.617481),
    vec2( 0.645680,  0.493210),
    vec2(-0.651784, -0.417887),
    vec2( 0.579540, -0.584426),
    vec2( 0.000000,  0.880000),
    vec2( 0.000000, -0.880000),
    vec2( 0.880000,  0.000000),
    vec2(-0.880000,  0.000000)
);

float sampleCascadeNear(vec3 proj, float bias, float camDist, float spread)
{
    if (camDist > 26.0)
        return texture(uShadowMap, vec4(proj.xy, 0.0, proj.z - bias));
    float cmpZ = proj.z - bias;
    float sum = 0.0;
    for (int i = 0; i < 9; i++)
    {
        vec2 off = SHADOW_PCF9_DISK[i] * SHADOW_INV_RES * spread;
        sum += texture(uShadowMap, vec4(proj.xy + off, 0.0, cmpZ));
    }
    return sum * (1.0 / 9.0);
}

float sampleCascadeFar(vec3 proj, float bias)
{
    // Hardware 2x2 bilinear PCF via sampler2DArrayShadow in a single fetch.
    return texture(uShadowMap, vec4(proj.xy, 1.0, proj.z - bias));
}

// nearParams / farParams: x = maxNormalOffset, y = minNormalOffset, z = maxBias, w = minBias
float calcCascadedShadow(
    vec3 worldPos,
    vec3 N,
    vec3 L,
    float camDist,
    bool isWorld,
    float spread,
    vec4 nearParams,
    vec4 farParams)
{
    if (uEnableShadows == 0) return 1.0;

    float pcfScale = getShadowPcfScale();
    float biasScale = getShadowBiasScale();
    float NdotL = max(dot(N, L), 0.0);
    vec3 nearBiased = worldPos + N * (mix(nearParams.x, nearParams.y, NdotL) * biasScale);
    vec4 nearClip = vec4(nearBiased, 1.0) * uLightSpaceMatrix;
    vec3 nearProj = (nearClip.xyz / nearClip.w) * 0.5 + 0.5;

    float nearMask = smoothstep(0.0, 0.12, nearProj.x) * smoothstep(0.0, 0.12, 1.0 - nearProj.x)
                   * smoothstep(0.0, 0.12, nearProj.y) * smoothstep(0.0, 0.12, 1.0 - nearProj.y)
                   * step(0.0, nearProj.z) * step(nearProj.z, 1.0);

    float nearVis = 1.0;
    if (nearMask > 0.001)
    {
        float nearBias = max(nearParams.z * (1.0 - NdotL), nearParams.w) * biasScale;
        nearVis = sampleCascadeNear(nearProj, nearBias, camDist, spread * pcfScale);
        if (nearMask >= 0.999 || !isWorld || uHasFarShadow == 0)
            return mix(1.0, nearVis, nearMask);
    }
    if (!isWorld || uHasFarShadow == 0)
        return 1.0;

    vec3 farBiased = worldPos + N * (mix(farParams.x, farParams.y, NdotL) * biasScale);
    vec4 farClip = vec4(farBiased, 1.0) * uLightSpaceMatrixFar;
    vec3 farProj = (farClip.xyz / farClip.w) * 0.5 + 0.5;
    float farVis = 1.0;
    if (farProj.z <= 1.0 && farProj.x >= 0.0 && farProj.x <= 1.0 && farProj.y >= 0.0 && farProj.y <= 1.0)
    {
        float edgeFade = smoothstep(0.0, 0.08, farProj.x) * smoothstep(0.0, 0.08, 1.0 - farProj.x)
                       * smoothstep(0.0, 0.08, farProj.y) * smoothstep(0.0, 0.08, 1.0 - farProj.y);
        float distFade = 1.0 - smoothstep(uShadowFarDist * 0.85, uShadowFarDist, camDist);
        float farBias = max(farParams.z * (1.0 - NdotL), farParams.w) * biasScale;
        farVis = mix(1.0, sampleCascadeFar(farProj, farBias), edgeFade * distFade);
    }

    return mix(farVis, nearVis, nearMask);
}
