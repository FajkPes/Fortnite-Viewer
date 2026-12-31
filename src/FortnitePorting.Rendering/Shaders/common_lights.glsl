// Shared Local Lights module: cooked UE5 SpotLight / PointLight PBR evaluation for 3D Lobbies (up to 4 lights).
// Shared by shader.frag (characters, sidekicks, mirror pedestals) and shader_mdi_opaque.frag (props, floor, trees).
vec3 evaluateLobbyLocalLights(
    vec3 worldPos,
    vec3 N,
    vec3 V,
    vec3 albedo,
    vec3 F0,
    float roughness,
    float metallic,
    float NdotV,
    int lightCount,
    vec4 posRad[4],
    vec4 colInt[4],
    vec4 dirCone[4])
{
    if (lightCount <= 0) return vec3(0.0);
    vec3 total = vec3(0.0);
    int n = min(lightCount, 4);
    for (int i = 0; i < n; i++)
    {
        vec3 toLight = posRad[i].xyz - worldPos;
        float dist2 = dot(toLight, toLight);
        float radius = max(posRad[i].w, 0.5);
        if (dist2 >= radius * radius || dist2 < 0.0001) continue;

        float dist = sqrt(dist2);
        vec3 L = toLight / dist;
        float NoL = max(dot(N, L), 0.0);
        if (NoL <= 0.001) continue;

        float falloffExp = max(dirCone[i].w, 0.8);
        float normDist = clamp(1.0 - dist / radius, 0.0, 1.0);
        float atten = pow(normDist, falloffExp);

        // UE5 SpotLight smooth angular cone (cosOuter stored in colInt[i].w when IsSpot; < -1.5 means PointLight!)
        float cosOuter = colInt[i].w;
        if (cosOuter > -1.2)
        {
            float cosAngle = dot(-L, normalize(dirCone[i].xyz));
            float cosInner = mix(cosOuter, 1.0, 0.25);
            float spot = smoothstep(cosOuter, max(cosInner, cosOuter + 0.02), cosAngle);
            if (spot <= 0.001) continue;
            atten *= spot;
        }

        vec3 H = normalize(V + L);
        float NDF = DistributionGGX(N, H, roughness);
        float G = GeometrySmith(N, V, L, roughness);
        vec3 F = fresnelSchlick(max(dot(H, V), 0.0), F0);
        vec3 kD = (vec3(1.0) - F) * (1.0 - metallic);
        vec3 spec = (NDF * G * F) / (4.0 * NdotV * NoL + 0.0001);
        total += (kD * albedo / PI + spec) * colInt[i].rgb * (NoL * atten);
    }
    return total;
}
