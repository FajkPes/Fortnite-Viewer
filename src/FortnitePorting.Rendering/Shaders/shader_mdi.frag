#version 460 core
#extension GL_ARB_bindless_texture : require

out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec3 fTangent;
in vec2 fTexCoord;
in float fMaterialLayer;
in float fMirrorFlip;
flat in uint fDrawId;

struct GpuMaterialData {
    uvec2 diffuse0;
    uvec2 diffuse1;
    uvec2 diffuse2;
    uvec2 diffuse3;
    uvec2 normal0;
    uvec2 normal1;
    uvec2 normal2;
    uvec2 normal3;
    uvec2 specular0;
    uvec2 specular1;
    uvec2 specular2;
    uvec2 specular3;
    uvec2 opacityMask;
    uint  flags;
    float alphaCutoff;
    vec4  baseColorTint;
};

layout(std430, binding = 2) readonly buffer MaterialBuffer {
    GpuMaterialData uMaterials[];
};

layout(std430, binding = 3) readonly buffer DrawMaterialBuffer {
    uint uDrawMaterialIds[];
};

uniform vec3 fCameraDirection;
uniform vec3 fCameraPosition;

uniform int uViewMode;
uniform int uUseTextures;
uniform int uUseNormalMaps;
uniform int uTextureMipMode;
uniform int uEnableSubsurface;
uniform int uEnableCelShading;
uniform int uEnableRimLight;
uniform float uRimLightStrength;
uniform int uEnableAlphaMask;
uniform float uLightIntensity;
uniform float uSceneSaturation;
uniform int uMirroredUsesCcw;

uniform float uFogDensity;
uniform vec3 uFogColor;

uniform int uIsWorldScene;
uniform int uEnableShadows;
uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArray uShadowMap;

uniform int uEnableRvtBlend;
uniform sampler2D uRvtMap;
uniform vec4 uRvtParams;
uniform int uRvtRotateGrid;
uniform float uRvtTerrainBrightness;
uniform float uRvtTerrainSaturation;
uniform float uRvtGrassBrightness;

const float PI = 3.14159265359;

const vec2 POISSON_DISK[8] = vec2[8](
    vec2(-0.613392,  0.617481),
    vec2( 0.170019, -0.040254),
    vec2(-0.299417,  0.791925),
    vec2( 0.645680,  0.493210),
    vec2(-0.651784,  0.717887),
    vec2( 0.421003,  0.027070),
    vec2(-0.817194, -0.271096),
    vec2( 0.779540, -0.584426)
);

float sampleCascadeNear(vec3 proj, float bias)
{
    vec2 texelSize = 1.0 / vec2(textureSize(uShadowMap, 0).xy);
    float ang = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))) * 6.2831853;
    float s = sin(ang), c = cos(ang);
    mat2 rot = mat2(c, -s, s, c);
    float spread = 1.85;
    float sum = 0.0;
    for (int i = 0; i < 8; i++)
    {
        vec2 off = (rot * POISSON_DISK[i]) * texelSize * spread;
        sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + off, 0.0)).r) ? 0.0 : 0.125;
    }
    return sum;
}

float sampleCascadeFar(vec3 proj, float bias)
{
    vec2 texelSize = 1.0 / vec2(textureSize(uShadowMap, 0).xy);
    float sum = 0.0;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2(-0.75, -0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2( 0.75, -0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2(-0.75,  0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    sum += (proj.z - bias > texture(uShadowMap, vec3(proj.xy + vec2( 0.75,  0.75) * texelSize, 1.0)).r) ? 0.0 : 0.25;
    return sum;
}

float calcShadow(vec3 worldPos, vec3 N, vec3 L)
{
    if (uEnableShadows == 0) return 1.0;

    float NdotL = max(dot(N, L), 0.0);
    vec3 nearBiased = worldPos + N * mix(0.07, 0.018, NdotL);
    vec4 nearClip = vec4(nearBiased, 1.0) * uLightSpaceMatrix;
    vec3 nearProj = (nearClip.xyz / nearClip.w) * 0.5 + 0.5;

    float nearMask = smoothstep(0.0, 0.12, nearProj.x) * smoothstep(0.0, 0.12, 1.0 - nearProj.x)
                   * smoothstep(0.0, 0.12, nearProj.y) * smoothstep(0.0, 0.12, 1.0 - nearProj.y)
                   * step(0.0, nearProj.z) * step(nearProj.z, 1.0);

    float nearVis = 1.0;
    if (nearMask > 0.001)
    {
        float nearBias = max(0.0010 * (1.0 - NdotL), 0.0003);
        nearVis = sampleCascadeNear(nearProj, nearBias);
        if (nearMask >= 0.999 || uIsWorldScene == 0)
            return mix(1.0, nearVis, nearMask);
    }
    if (uIsWorldScene == 0)
        return 1.0;

    vec3 farBiased = worldPos + N * mix(0.28, 0.07, NdotL);
    vec4 farClip = vec4(farBiased, 1.0) * uLightSpaceMatrixFar;
    vec3 farProj = (farClip.xyz / farClip.w) * 0.5 + 0.5;
    float farVis = 1.0;
    if (farProj.z <= 1.0 && farProj.x >= 0.0 && farProj.x <= 1.0 && farProj.y >= 0.0 && farProj.y <= 1.0)
    {
        float edgeFade = smoothstep(0.0, 0.08, farProj.x) * smoothstep(0.0, 0.08, 1.0 - farProj.x)
                       * smoothstep(0.0, 0.08, farProj.y) * smoothstep(0.0, 0.08, 1.0 - farProj.y);
        float farBias = max(0.0020 * (1.0 - NdotL), 0.0006);
        farVis = mix(1.0, sampleCascadeFar(farProj, farBias), edgeFade);
    }

    return mix(farVis, nearVis, nearMask);
}

vec3 acesFilm(vec3 x)
{
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

float g_mipBias = 0.0;

vec4 sampleHandleWithMip(uvec2 h)
{
    if (h.x == 0u && h.y == 0u) return vec4(0.70, 0.70, 0.70, 1.0);
    sampler2D tex = sampler2D(h);
    if (uTextureMipMode == 1) return textureLod(tex, fTexCoord, 1.0);
    if (uTextureMipMode == 2) return textureLod(tex, fTexCoord, 2.0);
    if (uTextureMipMode == 3) return textureLod(tex, fTexCoord, 0.0);
    return texture(tex, fTexCoord, g_mipBias);
}

vec3 calculateNormals(vec3 normalMap)
{
    normalMap.y = 1.0 - normalMap.y;
    normalMap = normalize(normalMap * 2.0 - 1.0);

    vec3 N = normalize(fNormal);
    vec3 T = normalize(fTangent);
    T = normalize(T - dot(T, N) * N);
    vec3 B = cross(N, T) * fMirrorFlip;

    mat3 TBN = mat3(T, B, N);
    return normalize(TBN * normalMap);
}

vec3 fresnelSchlick(float cosTheta, vec3 F0)
{
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

float DistributionGGX(vec3 N, vec3 H, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;

    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;

    return num / denom;
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float r = (roughness + 1.0);
    float k = (r * r) / 8.0;

    float num = NdotV;
    float denom = NdotV * (1.0 - k) + k;

    return num / denom;
}

float GeometrySmith(vec3 N, vec3 V, vec3 L, float roughness)
{
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    float ggx2 = GeometrySchlickGGX(NdotV, roughness);
    float ggx1 = GeometrySchlickGGX(NdotL, roughness);

    return ggx1 * ggx2;
}

void main()
{
    uint rawDrawMeta = uDrawMaterialIds[fDrawId];
    uint matIdx = rawDrawMeta & 0x0FFFFFFFu;
    uint lodTier = (rawDrawMeta >> 30u) & 3u;
    uint sizeTier = (rawDrawMeta >> 28u) & 3u;
    GpuMaterialData mat = uMaterials[matIdx];

    bool useLayers      = (mat.flags & 1u) != 0u;
    int uAlphaMask      = ((mat.flags & 2u) != 0u) ? 1 : 0;
    int uTranslucent    = ((mat.flags & 4u) != 0u) ? 1 : 0;
    int uHasOpacityMask = ((mat.flags & 8u) != 0u) ? 1 : 0;
    int maxLayer        = int((mat.flags >> 4u) & 15u);
    int uAllowRvt       = int((mat.flags >> 8u) & 15u);
    float uAlphaCutoff  = mat.alphaCutoff;
    vec3 uBaseColorTint = mat.baseColorTint.xyz;

    float fragCamDist = length(fCameraPosition - fPosition);
    // Balanced aggressive distance + small-object mip bias: crisp close up (< 24m), smooth Mip 1/2 mid-range, Mip 3+ far & small clutter!
    float sizeBias = (sizeTier == 3u) ? 1.55 : (sizeTier == 2u) ? 0.95 : (sizeTier == 1u) ? 0.45 : 0.0;
    g_mipBias = (uIsWorldScene != 0)
        ? (smoothstep(24.0, 210.0, fragCamDist) * 2.2 + sizeBias * smoothstep(10.0, 50.0, fragCamDist))
        : 0.0;

    int layer = useLayers ? clamp(int(floor(fMaterialLayer + 0.001)), 0, max(maxLayer - 1, 0)) : 0;

    uvec2 diffH = (layer == 0) ? mat.diffuse0 : (layer == 1) ? mat.diffuse1 : (layer == 2) ? mat.diffuse2 : mat.diffuse3;
    uvec2 normH = (layer == 0) ? mat.normal0  : (layer == 1) ? mat.normal1  : (layer == 2) ? mat.normal2  : mat.normal3;
    uvec2 specH = (layer == 0) ? mat.specular0 : (layer == 1) ? mat.specular1 : (layer == 2) ? mat.specular2 : mat.specular3;

    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    vec4 diffuseRGBA = texturesOn ? sampleHandleWithMip(diffH) : vec4(0.62, 0.64, 0.68, 1.0);
    // Apply BuildingTextureData BaseColorTint ONLY to Layer 0 on multi-layer walls so Layer 1/2/3 trims & cornices stay crisp white/stone!
    vec3 layerTint = (texturesOn && (!useLayers || layer == 0)) ? uBaseColorTint : vec3(1.0);
    vec3 diffuseSample = clamp(diffuseRGBA.rgb * layerTint, 0.0, 1.0);

    float alpha = (uHasOpacityMask != 0 && texturesOn)
        ? sampleHandleWithMip(mat.opacityMask).r
        : diffuseRGBA.a;

    if (texturesOn && uEnableAlphaMask != 0 && uAlphaMask != 0 && uViewMode != 3) {
        if (alpha < uAlphaCutoff) {
            discard;
        }
    }

    // ViewMode 7: Real Fragment Overdraw Heatmap (decoded in fxaa.frag into Green/Yellow/Orange/Red)
    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }

    // ViewMode 8: LOD Tier Debug (Green = LOD 0/1 Best, Orange = LOD 2 Mid, Red = Lowest/Far LOD)
    if (uViewMode == 8) {
        vec3 nL = normalize(fNormal);
        float shade = 0.50 + 0.50 * max(dot(nL, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        vec3 lodCol = (lodTier == 0u) ? vec3(0.14, 0.86, 0.28)
                    : (lodTier == 1u) ? vec3(0.98, 0.55, 0.10)
                    : vec3(0.94, 0.16, 0.16);
        FragColor = vec4(lodCol * shade, 1.0);
        return;
    }

    // ViewMode 9: Texture Mipmap Level Debug (Green = Mip 0-1, Orange = Mip 2, Red = Mip 3+ lowest)
    if (uViewMode == 9) {
        vec3 nM = normalize(fNormal);
        float shade = 0.50 + 0.50 * max(dot(nM, normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        float mip = 0.0;
        if (diffH.x != 0u || diffH.y != 0u) {
            if (uTextureMipMode == 1) mip = 1.0;
            else if (uTextureMipMode == 2) mip = 2.0;
            else if (uTextureMipMode == 3) mip = 0.0;
            else mip = max(textureQueryLod(sampler2D(diffH), fTexCoord).y + g_mipBias, 0.0);
        }
        vec3 mipCol = (mip < 1.0) ? vec3(0.14, 0.86, 0.28)
                    : (mip < 2.0) ? vec3(0.76, 0.84, 0.14)
                    : (mip < 3.0) ? vec3(0.98, 0.52, 0.10)
                    : vec3(0.94, 0.16, 0.16);
        FragColor = vec4(mipCol * shade, 1.0);
        return;
    }

    float diffuseLum = dot(diffuseSample, vec3(0.299, 0.587, 0.114));
    diffuseSample = clamp(mix(vec3(diffuseLum), diffuseSample, clamp(uSceneSaturation, 0.0, 2.0)), 0.0, 1.0);
    vec3 albedo = pow(diffuseSample, vec3(2.2));

    vec3 N = (uUseNormalMaps != 0 && texturesOn)
        ? calculateNormals(sampleHandleWithMip(normH).rgb)
        : normalize(fNormal);

    bool isFrontFace = (uMirroredUsesCcw != 0 && fMirrorFlip < 0.0) ? !gl_FrontFacing : gl_FrontFacing;
    if (!isFrontFace) {
        N = -N;
    }

    vec3 specularMasks = texturesOn ? sampleHandleWithMip(specH).rgb : vec3(0.25, 0.0, 0.65);

    bool doRockRvt = (uEnableRvtBlend != 0 && uAllowRvt == 1 && uAlphaMask == 0 && uTranslucent == 0);
    bool doGrassRvt = (uAllowRvt == 2 && uRvtParams.w > 0.0);
    if ((doRockRvt || doGrassRvt) && uIsWorldScene != 0 && texturesOn) {
        float upFace = doGrassRvt ? 1.0 : smoothstep(0.52, 0.88, N.y) * (1.0 - specularMasks.g);
        if (upFace > 0.01) {
            float wx = fPosition.x * 100.0;
            float wy = fPosition.z * 100.0;
            float rx = (uRvtRotateGrid != 0) ? wy : wx;
            float ry = (uRvtRotateGrid != 0) ? -wx : wy;
            vec2 rvtUV = vec2(0.5 + (rx * uRvtParams.x + uRvtParams.y) * uRvtParams.w,
                              0.5 + (ry * uRvtParams.x + uRvtParams.z) * uRvtParams.w);
            if (rvtUV.x > 0.005 && rvtUV.x < 0.995 && rvtUV.y > 0.005 && rvtUV.y < 0.995) {
                vec2 np = fPosition.xz * 0.25;
                vec2 ni = floor(np);
                vec2 nf = fract(np);
                vec2 nu = nf * nf * (3.0 - 2.0 * nf);
                float h00 = fract(sin(dot(ni, vec2(127.1, 311.7))) * 43758.5453);
                float h10 = fract(sin(dot(ni + vec2(1.0, 0.0), vec2(127.1, 311.7))) * 43758.5453);
                float h01 = fract(sin(dot(ni + vec2(0.0, 1.0), vec2(127.1, 311.7))) * 43758.5453);
                float h11 = fract(sin(dot(ni + vec2(1.0, 1.0), vec2(127.1, 311.7))) * 43758.5453);
                float smoothN = mix(mix(h00, h10, nu.x), mix(h01, h11, nu.x), nu.y);

                vec4 bMask = texture(uRvtMap, rvtUV * 0.5);
                float desertMask  = smoothstep(0.14, 0.72, bMask.a);
                float volcanoMask = smoothstep(0.10, 0.65, bMask.g);
                float edgeNoise   = (smoothN - 0.5) * 0.20;
                float eastMtn     = smoothstep(170.0, 250.0, fPosition.x) * smoothstep(80.0, 150.0, fPosition.z) * smoothstep(10.0, 20.0, fPosition.y);
                float volReg      = clamp(max(bMask.g * 1.45, eastMtn * (1.0 - desertMask)), 0.0, 1.0);
                float peakMask    = smoothstep(0.20, 0.62, volReg + edgeNoise) * smoothstep(12.0, 26.0, fPosition.y + edgeNoise * 25.0);
                float cherryMask  = smoothstep(0.18, 0.76, bMask.r);

                vec3 rvtColor = vec3(0.33, 0.58, 0.19) * mix(0.90, 1.10, smoothN) * max(uRvtGrassBrightness, 0.1);
                vec3 forestGrass = vec3(0.20, 0.44, 0.14) * mix(0.90, 1.10, smoothN) * max(uRvtGrassBrightness, 0.1);
                rvtColor = mix(rvtColor, forestGrass, volcanoMask * 0.52);
                rvtColor = mix(rvtColor, vec3(0.77, 0.63, 0.40) * mix(0.92, 1.08, smoothN), desertMask * 0.85);
                rvtColor = mix(rvtColor, vec3(0.24, 0.24, 0.26) * mix(0.86, 1.14, smoothN), peakMask * 0.96);
                rvtColor = mix(rvtColor, vec3(0.76, 0.44, 0.76) * mix(0.92, 1.08, smoothN), cherryMask * 0.85);

                float rvtLuma = dot(rvtColor, vec3(0.299, 0.587, 0.114));
                rvtColor = mix(vec3(rvtLuma), rvtColor, clamp(uRvtTerrainSaturation, 0.0, 2.0));
                rvtColor = clamp(rvtColor * max(uRvtTerrainBrightness, 0.1), 0.0, 1.0);

                float blendAmt = doGrassRvt ? 0.95 : smoothstep(0.50, 0.82, N.y + (smoothN - 0.5) * 0.16) * (1.0 - specularMasks.g);
                diffuseSample = mix(diffuseSample, rvtColor, blendAmt);
                albedo = pow(clamp(diffuseSample, 0.0, 1.0), vec3(2.2));
            }
        }
    }

    if (uViewMode == 1) {
        FragColor = vec4(diffuseSample, 1.0);
        return;
    }

    if (uViewMode == 3) {
        vec3 wireColor = texturesOn ? mix(diffuseSample, vec3(0.45, 0.78, 1.0), 0.35) : vec3(0.45, 0.78, 1.0);
        FragColor = vec4(wireColor, 1.0);
        return;
    }

    if (uViewMode == 4) {
        FragColor = vec4(normalize(N) * 0.5 + 0.5, 1.0);
        return;
    }

    if (uViewMode == 5) {
        vec2 uv = fTexCoord * 16.0;
        float checker = mod(floor(uv.x) + floor(uv.y), 2.0);
        vec3 c1 = vec3(0.16, 0.18, 0.22);
        vec3 c2 = vec3(0.75, 0.78, 0.84);
        vec3 uvTint = vec3(fract(fTexCoord.x), fract(fTexCoord.y), 0.35);
        FragColor = vec4(mix(mix(c1, c2, checker), uvTint, 0.35), 1.0);
        return;
    }

    if (uViewMode == 6) {
        FragColor = vec4(specularMasks, 1.0);
        return;
    }

    if (uEnableCelShading != 0 && texturesOn) {
        float cLum = max(dot(diffuseSample, vec3(0.299, 0.587, 0.114)), 0.0001);
        float cScaled = cLum * 4.0;
        float qLum = (floor(cScaled) + smoothstep(0.40, 0.60, fract(cScaled))) / 4.0;
        vec3 qCol = (diffuseSample / cLum) * mix(cLum, qLum, 0.80);
        float qL = dot(qCol, vec3(0.299, 0.587, 0.114));
        diffuseSample = clamp(mix(vec3(qL), qCol, 1.12), 0.0, 1.0);
        albedo = pow(diffuseSample, vec3(2.2));
    }

    bool isRockSurface = (uAllowRvt == 1 || uAllowRvt == 4);
    float specularStrength = isRockSurface ? min(specularMasks.r, 0.22) : specularMasks.r;
    float metallic = isRockSurface ? 0.0 : specularMasks.g;
    float minRough = isRockSurface ? 0.80 : mix(0.18, 0.06, metallic);
    float roughness = clamp(specularMasks.b, minRough, 0.98);

    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 V_horizontal = normalize(vec3(V.x, 0.0, V.z) + vec3(0.0001, 0.0, 0.0));
    vec3 cameraRight = normalize(cross(V_horizontal, vec3(0.0, 1.0, 0.0)));
    vec3 cameraUp = vec3(0.0, 1.0, 0.0);

    vec3 L_key = (uIsWorldScene != 0)
        ? normalize(vec3(0.55, 0.78, 0.45))
        : normalize(V_horizontal * 0.85 + cameraRight * 0.65 + cameraUp * 0.95);
    vec3 L_fill = (uIsWorldScene != 0)
        ? normalize(vec3(-0.65, 0.42, -0.55))
        : normalize(V_horizontal * 0.5 - cameraRight * 0.85 + cameraUp * 0.35);
    vec3 L_rim = normalize(-V_horizontal * 0.85 - cameraRight * 0.25 + cameraUp * 0.65);

    vec3 keyColor = vec3(1.00, 0.96, 0.90) * 2.4;
    vec3 fillColor = vec3(0.62, 0.78, 1.00) * 0.85;
    vec3 rimColor = vec3(0.82, 0.91, 1.00) * 1.45;

    bool isFoliage = (uAlphaMask != 0);

    float NdotV = max(dot(N, V), 0.001);
    vec3 F0 = mix(vec3(0.04 * max(specularStrength * 2.0, 0.35)), albedo, metallic);

    vec3 H_key = normalize(V + L_key);
    float NdotL_key_raw = dot(N, L_key);
    float NdotL_key = max(NdotL_key_raw, 0.0);
    bool needsShadow = (uEnableShadows != 0)
                    && (uIsWorldScene == 0 || fragCamDist < 420.0)
                    && (NdotL_key > 0.001 || (uEnableSubsurface != 0 && NdotL_key_raw > -0.35));
    float shadowVisibility = needsShadow ? calcShadow(fPosition, N, L_key) : 1.0;
    float NDF_key = DistributionGGX(N, H_key, roughness);
    float G_key = GeometrySmith(N, V, L_key, roughness);
    vec3 F_key = fresnelSchlick(max(dot(H_key, V), 0.0), F0);
    vec3 kD_key = (vec3(1.0) - F_key) * (1.0 - metallic);
    vec3 spec_key = (NDF_key * G_key * F_key) / (4.0 * NdotV * NdotL_key + 0.0001);
    if (isFoliage) spec_key *= 0.25;

    vec3 sssContribution = vec3(0.0);
    if (uEnableSubsurface != 0 && texturesOn) {
        float warmth = clamp((albedo.r - albedo.b) * 1.8 + 0.15, 0.0, 1.0);
        float sssMask = (1.0 - metallic) * mix(0.25, 1.0, warmth);
        float lumaSuppress = isFoliage ? 1.0 : clamp(1.15 - diffuseLum * 0.90, 0.18, 1.0);
        sssMask *= lumaSuppress;
        float wrapNdotL = clamp((NdotL_key_raw + 0.45) / 1.45, 0.0, 1.0);
        float terminator = smoothstep(-0.35, 0.25, NdotL_key_raw) * (1.0 - smoothstep(0.05, 0.65, NdotL_key_raw));
        float backScatter = pow(clamp(dot(V, -L_key + N * 0.35), 0.0, 1.0), 3.0) * 0.35;
        vec3 sssTint = isFoliage ? vec3(0.55, 0.95, 0.25) : vec3(1.0, 0.34, 0.20);
        sssContribution = (albedo * sssTint * (terminator * 0.42 + backScatter) + albedo * max(wrapNdotL - NdotL_key, 0.0) * 0.22) * sssMask * keyColor / PI;
    }

    vec3 Lo_key = ((kD_key * albedo / PI + spec_key) * keyColor * NdotL_key + sssContribution) * mix(0.28, 1.0, shadowVisibility);

    vec3 H_fill = normalize(V + L_fill);
    float NdotL_fill = max(dot(N, L_fill), 0.0);
    float NDF_fill = DistributionGGX(N, H_fill, roughness);
    float G_fill = GeometrySmith(N, V, L_fill, roughness);
    vec3 F_fill = fresnelSchlick(max(dot(H_fill, V), 0.0), F0);
    vec3 spec_fill = (NDF_fill * G_fill * F_fill) / (4.0 * NdotV * NdotL_fill + 0.0001);
    if (isFoliage) spec_fill *= 0.20;
    vec3 Lo_fill = ((vec3(1.0) - F_fill) * (1.0 - metallic) * albedo / PI + spec_fill * 0.5) * fillColor * NdotL_fill;

    vec3 Lo_rim = vec3(0.0);
    if (uEnableRimLight != 0 && uRimLightStrength > 0.001) {
        float fresnelRim = pow(1.0 - NdotV, 3.2);
        float rimFacing = max(dot(N, L_rim) * 0.5 + 0.5, 0.0);
        float surfaceAtten = isFoliage ? 0.18 : (isRockSurface ? 0.20 : 1.0);
        Lo_rim = rimColor * uRimLightStrength * fresnelRim * rimFacing * mix(0.35, 1.0, 1.0 - roughness * 0.6) * mix(vec3(1.0), albedo, 0.35) * surfaceAtten * mix(0.4, 1.0, shadowVisibility);
    }

    float hemiMix = N.y * 0.5 + 0.5;
    vec3 skyAmbient = vec3(0.30, 0.36, 0.46);
    vec3 groundAmbient = vec3(0.14, 0.12, 0.11);
    vec3 envDiffuse = mix(groundAmbient, skyAmbient, hemiMix) * albedo * (1.0 - metallic * 0.7);

    vec3 R = reflect(-V, N);
    float envSpecMix = R.y * 0.5 + 0.5;
    vec3 envReflect = mix(vec3(0.10, 0.11, 0.13), vec3(0.55, 0.65, 0.80), envSpecMix);
    vec3 F_env = fresnelSchlick(NdotV, F0);
    float envSpecScale = isFoliage ? 0.12 : (isRockSurface ? 0.08 : mix(0.38, 0.72, metallic));
    vec3 envSpecular = envReflect * F_env * (1.0 - roughness * 0.80) * envSpecScale;

    float lightScale = max(uLightIntensity, 0.05);
    vec3 color;
    if (uEnableCelShading != 0) {
        float celLit = NdotL_key * mix(0.20, 1.0, shadowVisibility);
        float band1 = smoothstep(0.08, 0.15, celLit);
        float band2 = smoothstep(0.46, 0.54, celLit);
        float toon = mix(0.25, mix(0.68, 1.06, band2), band1);
        vec3 shadowTint = mix(vec3(0.76, 0.84, 1.05), vec3(1.03, 0.99, 0.93), band1);
        float celSpecDot = max(dot(N, H_key), 0.0);
        float celSpec = smoothstep(0.88, 0.93, celSpecDot) * (1.0 - roughness) * (isFoliage || isRockSurface ? 0.08 : 0.45) * shadowVisibility;
        float celRim = (uEnableRimLight != 0 && uRimLightStrength > 0.001)
            ? smoothstep(0.68, 0.78, 1.0 - NdotV) * smoothstep(0.15, 0.45, NdotL_key) * (isFoliage ? 0.15 : 0.32) * uRimLightStrength
            : 0.0;
        vec3 celAmbient = mix(groundAmbient, skyAmbient, hemiMix) * albedo * 0.76;
        color = (celAmbient + (albedo / PI) * keyColor * toon * shadowTint * 0.92 + vec3(celSpec + celRim) * keyColor * 0.35) * lightScale;
    } else {
        color = (envDiffuse + envSpecular + Lo_key + Lo_fill + Lo_rim) * lightScale;
    }

    color = acesFilm(color);
    color = pow(color, vec3(1.0 / 2.2));

    if (uFogDensity > 0.000001) {
        float fogFactor = clamp(1.0 - exp(-pow(fragCamDist * uFogDensity, 1.5)), 0.0, 0.85);
        color = mix(color, uFogColor, fogFactor);
    }

    float outAlpha = 1.0;
    if (texturesOn && uEnableAlphaMask != 0 && uTranslucent != 0) {
        float fresnelGlass = 0.14 + 0.42 * pow(1.0 - NdotV, 3.0);
        outAlpha = (alpha < 0.96) ? clamp(alpha, 0.10, 0.88) : fresnelGlass;
        color = mix(color, mix(vec3(0.72, 0.88, 0.98), envReflect, 0.55), 0.35);
    }

    FragColor = vec4(color, outAlpha);
}
