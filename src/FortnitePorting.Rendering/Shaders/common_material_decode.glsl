// Shared PBR channel decoding & packed GpuMaterialData.emissivePad parity across all shaders.
// SpecularMaskLayout: 0=FN SMR, 1=ORM(AO,R,M), 2=MRA(M,R,AO), 3=SRM-noMetal, 4=Swizzle(S,R,M), 5=Valet MRS, 6=RMA(R,M,AO)
vec4 decodePackedSpecChannels(vec3 rawSpec, int specLayout, uvec2 emissivePad)
{
    bool hasRealSpec = (emissivePad.x & 4u) != 0u;
    float matSpec = 0.28;
    float matMetal = 0.0;
    float matRough = 0.72;
    float matAo = 1.0;

    if (hasRealSpec) {
        matSpec = (specLayout == 0 || specLayout == 3 || specLayout == 4) ? rawSpec.r
                : (specLayout == 5) ? rawSpec.b
                : 0.45;
        matMetal = (specLayout == 0) ? rawSpec.g
                 : (specLayout == 1 || specLayout == 4) ? rawSpec.b
                 : (specLayout == 2 || specLayout == 5) ? rawSpec.r
                 : (specLayout == 6) ? rawSpec.g
                 : 0.0;
        matRough = (specLayout == 1 || specLayout == 2 || specLayout == 4 || specLayout == 5) ? rawSpec.g
                 : (specLayout == 6) ? rawSpec.r
                 : rawSpec.b;
        matAo = (specLayout == 1) ? rawSpec.r : (specLayout == 2 || specLayout == 6) ? rawSpec.b : 1.0;
    }

    float roughMin = float((emissivePad.x >> 8u) & 255u) / 255.0;
    float roughMax = float((emissivePad.x >> 16u) & 255u) / 255.0;
    if (roughMax > roughMin + 0.001) {
        matRough = mix(roughMin, roughMax, matRough);
    }
    if (!hasRealSpec) {
        uint scalarMetalQ = (emissivePad.x >> 24u) & 255u;
        uint scalarRoughQ = emissivePad.y & 255u;
        if (scalarMetalQ < 255u) matMetal = clamp(float(scalarMetalQ) / 254.0, 0.0, 1.0);
        if (scalarRoughQ < 255u) matRough = clamp(float(scalarRoughQ) / 254.0, 0.02, 1.0);
    }
    return vec4(matSpec, matMetal, matRough, matAo);
}

vec3 evaluateVehicleLightMask(vec3 rawMask)
{
    vec3 rawM = max(rawMask, vec3(0.0));
    float redLight = max(rawM.r, rawM.b);
    float whiteLight = rawM.g;
    float comboWhite = smoothstep(0.35, 0.75, min(whiteLight, redLight));
    vec3 tailGlow = vec3(1.65, 0.035, 0.015) * pow(redLight, 1.4);
    vec3 headGlow = vec3(1.50, 1.44, 1.32) * pow(whiteLight, 1.4);
    vec3 revGlow  = vec3(1.45, 1.42, 1.38) * pow(max(redLight, whiteLight), 1.3);
    return clamp(mix(tailGlow + headGlow, revGlow, comboWhite), vec3(0.0), vec3(2.5));
}
