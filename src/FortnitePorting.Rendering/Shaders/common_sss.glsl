// Shared Subsurface Scattering (SSS) & Velvet Sheen module.
// Ported from UE5 SS_HeroSkin_02 separable RGB pre-integrated skin diffusion (Burley/Jimenez approximation):
// Red scatters widest deep into shadow terminators, green medium, blue tightest - eliminates grey/plastic CGI skin!
vec3 evaluateSkinSSS(
    float NdotL_raw,
    float NdotL_pos,
    vec3 N,
    vec3 V,
    vec3 L,
    vec3 albedo,
    vec3 keyColor,
    float sssMask,
    float shadowVis,
    float strength,
    float softness,
    bool isFoliage)
{
    if (sssMask <= 0.004 || strength <= 0.001) return vec3(0.0);

    if (isFoliage)
    {
        float wrap = clamp((NdotL_raw + 0.48) / 1.48, 0.0, 1.0);
        float term = smoothstep(-0.35, 0.25, NdotL_raw) * (1.0 - smoothstep(0.05, 0.65, NdotL_raw));
        float back = pow(clamp(dot(V, -L + N * 0.35), 0.0, 1.0), 3.0) * 0.35;
        vec3 col = albedo * vec3(0.55, 0.95, 0.25) * (term * 0.38 + back)
                 + albedo * vec3(0.65, 1.0, 0.35) * max(wrap - NdotL_pos, 0.0) * 0.22;
        return col * sssMask * keyColor * (strength / PI) * mix(0.28, 1.0, shadowVis);
    }

    // Softness (0..1) widens Burley/Jimenez RGB pre-integrated skin diffusion so shadow terminators glow softly
    // warm peach-rose instead of dropping into flat grey/brown CGI shading (UE5 SS_HeroSkin_02 parity).
    float soft = clamp(softness, 0.0, 1.0);
    vec3 wrapWidth = mix(vec3(0.68, 0.30, 0.14), vec3(1.05, 0.56, 0.30), soft);
    vec3 wrapped = clamp((vec3(NdotL_raw) + wrapWidth) / (vec3(1.0) + wrapWidth), 0.0, 1.0);
    vec3 diffExcess = max(wrapped - vec3(NdotL_pos), vec3(0.0));
    vec3 bleedTint = vec3(1.0, 0.52, 0.42);

    // Rich rosy subsurface band straddling the curved shadow terminator (cheeks, nose bridge, jawline, midriff, knees)
    float bandWidth = mix(2.75, 1.85, soft);
    float termX = (NdotL_raw - 0.02) * bandWidth;
    float termBand = exp(-(termX * termX));

    // Soft grazing translucent skin wrap (ears, cheekbones, waist, shoulders) active even under front-lit lobby keys
    float grazingSss = pow(clamp(1.0 - max(dot(N, V), 0.0), 0.0, 1.0), 2.4)
                     * smoothstep(-0.35, 0.65, NdotL_raw)
                     * mix(0.24, 0.40, soft);

    // Back-transmission for thin backlit skin features (ears, nostrils, fingers)
    float backTrans = pow(clamp(dot(V, -L + N * 0.28), 0.0, 1.0), 2.6) * mix(0.38, 0.56, soft);

    float sssShadow = mix(mix(0.26, 0.36, soft), 1.0, shadowVis);
    vec3 scatter = albedo * diffExcess * mix(vec3(1.0, 0.58, 0.46), bleedTint, 0.52) * mix(0.62, 0.80, soft)
                 + albedo * bleedTint * (termBand * mix(0.36, 0.52, soft) + grazingSss + backTrans * 0.42);
    return scatter * sssMask * keyColor * (strength / PI) * sssShadow;
}

// Soft grazing velvet/peach-fuzz sheen (Ashikhmin/Charlie approximation) for human skin & cotton/fleece clothing.
vec3 evaluateVelvetSheen(float NdotV, float NdotL_raw, vec3 sheenColor, float intensity)
{
    float grazing = pow(clamp(1.0 - NdotV, 0.0, 1.0), 3.6);
    float lightWrap = clamp((NdotL_raw + 0.55) / 1.55, 0.0, 1.0);
    return sheenColor * (grazing * lightWrap * intensity);
}
