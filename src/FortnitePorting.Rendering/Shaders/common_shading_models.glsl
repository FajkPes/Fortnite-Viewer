// Shared UE5 ShadingModel helpers (strictly 7-bit ASCII):
//   0 = DefaultLit
//   1 = SubsurfaceProfile / Skin (driven per-pixel by matMask0.b via evaluateSkinSSS in common_sss.glsl)
//   2 = Hair (dual shifted Kajiya-Kay / Marschner-style anisotropic strands)
//   3 = Cloth / Soft Fur (Ashikhmin/Charlie grazing microfiber sheen)
//   4 = Eye (wet cornea clearcoat + crisp iris specular; Companion eyes excluded in parser)
//   5 = ClearCoat

float kajiyaKaySpecular(vec3 tangent, vec3 H, float exponent)
{
    float dotTH = clamp(dot(tangent, H), -1.0, 1.0);
    float sinTH = sqrt(max(1.0 - dotTH * dotTH, 0.0));
    float dirAtten = smoothstep(-1.0, 0.0, dotTH);
    return dirAtten * pow(sinTH, exponent);
}

vec3 resolveHairStrandDirection(vec3 N, vec3 tangent, float bitangentSign)
{
    vec3 Tproj = tangent - dot(tangent, N) * N;
    float Tlen2 = dot(Tproj, Tproj);
    if (Tlen2 > 1e-6)
    {
        vec3 T = Tproj * inversesqrt(Tlen2);
        return normalize(cross(N, T) * (bitangentSign < 0.0 ? -1.0 : 1.0));
    }
    vec3 up = (abs(N.y) < 0.96) ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    return normalize(up - N * dot(up, N));
}

vec3 evaluateHairAnisotropic(
    vec3 N,
    vec3 strandDir,
    vec3 V,
    vec3 L,
    vec3 H,
    vec3 albedo,
    vec3 lightColor,
    float roughness,
    float NdotL_raw,
    float shadowVis,
    float matAo,
    float hairAniso,
    float hairMetal)
{
    float litGate = smoothstep(0.0, 0.35, NdotL_raw);
    if (litGate <= 0.001) return vec3(0.0);

    float r = clamp(roughness, 0.14, 0.95);
    float effAniso = clamp(hairAniso, 0.0, 1.0);
    float effMetal = clamp(hairMetal, 0.0, 1.0);
    // Matte hats/caps/beanies packed into classic *_Hair atlases carry high roughness; fade strands only on classic hair
    // (modern M_HairParent_2023* hair drives anisotropy from cooked Hair_Anisotropy_Max & Hair_Metallic).
    float strandMask = (effAniso > 0.01) ? 1.0 : (1.0 - smoothstep(0.70, 0.82, r));
    if (strandMask <= 0.001) return vec3(0.0);

    vec3 T1 = normalize(strandDir + N * (-0.10));
    vec3 T2 = normalize(strandDir + N * (0.14));
    float exp1 = mix(mix(64.0, 26.0, r), mix(108.0, 44.0, r), effAniso);
    float exp2 = mix(mix(38.0, 14.0, r), mix(56.0, 20.0, r), effAniso);
    float s1 = kajiyaKaySpecular(T1, H, exp1);
    float s2 = kajiyaKaySpecular(T2, H, exp2);

    float viewSoft = mix(0.45, 1.0, clamp(dot(N, V), 0.0, 1.0));
    float primaryGain = mix(0.040, 0.092, effAniso) * mix(0.82, 1.32, effMetal);
    float secondaryGain = mix(0.042, 0.068, effAniso);
    vec3 primaryTint = mix(vec3(0.95, 0.92, 0.89), albedo * 2.0 + vec3(0.28), effMetal * 0.42);
    vec3 primaryCol = primaryTint * (s1 * primaryGain * (1.0 - r * 0.35) * viewSoft);
    vec3 secondaryCol = mix(albedo * 1.35 + vec3(0.015, 0.011, 0.009), albedo * vec3(1.12, 1.05, 0.99), 0.35) * (s2 * secondaryGain);
    float shadowGate = mix(0.08, 1.0, shadowVis) * matAo;
    return (primaryCol + secondaryCol) * lightColor * (litGate * shadowGate * strandMask);
}

vec3 evaluateClothSheen(
    float NdotV,
    float NdotL_raw,
    vec3 albedo,
    vec3 lightColor,
    float roughness,
    float shadowVis,
    float matAo,
    float strength)
{
    float grazing = pow(clamp(1.0 - NdotV, 0.0, 1.0), 3.0);
    float lightWrap = clamp((NdotL_raw + 0.45) / 1.45, 0.0, 1.0);
    float velvetFactor = mix(0.65, 1.10, smoothstep(0.25, 0.85, roughness));
    vec3 sheenTint = mix(albedo, vec3(0.96, 0.95, 0.94), 0.42);
    float shadowGate = mix(0.18, 1.0, shadowVis) * matAo;
    return sheenTint * lightColor * (grazing * lightWrap * velvetFactor * strength * shadowGate);
}
