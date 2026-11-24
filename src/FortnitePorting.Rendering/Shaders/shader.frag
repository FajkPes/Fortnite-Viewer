#version 460 core
out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
in vec3 fTangent;
in vec2 fTexCoord;
in float fMaterialLayer;
in float fMirrorFlip;

uniform bool useLayers;
uniform int maxLayer;

uniform sampler2D diffuse0;
uniform sampler2D diffuse1;
uniform sampler2D diffuse2;
uniform sampler2D diffuse3;

uniform sampler2D normal0;
uniform sampler2D normal1;
uniform sampler2D normal2;
uniform sampler2D normal3;

uniform sampler2D specular0;
uniform sampler2D specular1;
uniform sampler2D specular2;
uniform sampler2D specular3;

uniform sampler2D opacityMask;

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

uniform int uAlphaMask;
uniform int uTranslucent;
uniform float uAlphaCutoff;
uniform int uHasOpacityMask;
uniform vec3 uBaseColorTint;

uniform float uFogDensity;
uniform vec3 uFogColor;

uniform int uIsWorldScene;
uniform int uEnableShadows;
uniform mat4 uLightSpaceMatrix;
uniform mat4 uLightSpaceMatrixFar;
uniform sampler2DArray uShadowMap;

uniform mat4 uView;
uniform mat4 uProjection;
uniform float uWaterTime;
uniform int uEnableSkyClouds;
uniform float uCloudDensity;
uniform int uEnableSsr;
uniform int uHasSsr;
uniform vec2 uViewportSize;
uniform vec2 uNearFar;
uniform sampler2D uSceneColorTex;
uniform sampler2D uSceneDepthTex;
uniform int uHasWaterFoam;
uniform sampler2D uWaterFoamTex;

uniform int uEnableRvtBlend;
uniform int uAllowRvt;
uniform sampler2D uRvtMap;
uniform vec4 uRvtParams;
uniform int uRvtRotateGrid;
uniform float uRvtTerrainBrightness;
uniform float uRvtTerrainSaturation;
uniform float uRvtGrassBrightness;
uniform int uHasWaterNormal;
uniform sampler2D uWaterNormalTex;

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
    // 1. Ultra-Sharp Near Cascade 0 (+-28m, ~2.7cm texels, 8-tap rotated Poisson Disk PCF)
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

    // 2. Long-Distance Cascade 1 (+-280m, 560m diameter)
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

vec4 sampleWithMip(sampler2D tex)
{
    if (uTextureMipMode == 1) return textureLod(tex, fTexCoord, 1.0);
    if (uTextureMipMode == 2) return textureLod(tex, fTexCoord, 2.0);
    if (uTextureMipMode == 3) return textureLod(tex, fTexCoord, 0.0);
    return texture(tex, fTexCoord, g_mipBias);
}

vec3 sampleTexture(sampler2D tex)
{
    return sampleWithMip(tex).rgb;
}

vec4 getDiffuseRGBA(int layer) {
    switch (layer) {
        case 0: return sampleWithMip(diffuse0);
        case 1: return sampleWithMip(diffuse1);
        case 2: return sampleWithMip(diffuse2);
        case 3: return sampleWithMip(diffuse3);
        default: return vec4(0.0, 0.0, 0.0, 1.0);
    }
}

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

vec4 traceStaticWaterSSR(vec3 startPos, vec3 R, float camDist)
{
    float jitter = waterHash21(gl_FragCoord.xy + fract(uWaterTime * 7.0));
    float stepSize = clamp(camDist * 0.014, 0.40, 6.5);
    float t = stepSize * (0.45 + 0.55 * jitter);
    float prevT = 0.0;

    bool hit = false;
    vec2 hitUV = vec2(0.0);
    float hitT = 0.0;

    for (int i = 0; i < 24; i++)
    {
        vec3 pRay = startPos + R * t;
        vec4 clip = vec4(pRay, 1.0) * uView * uProjection;
        if (clip.w <= 0.1) break;

        vec3 ndc = clip.xyz / clip.w;
        vec2 uv = ndc.xy * 0.5 + 0.5;
        if (uv.x < 0.001 || uv.x > 0.999 || uv.y < 0.001 || uv.y > 0.999) break;

        float sceneRaw = texture(uSceneDepthTex, uv).r;
        if (sceneRaw < 0.99985)
        {
            float rayLin = waterLinearDepth(ndc.z * 0.5 + 0.5);
            float sceneLin = waterLinearDepth(sceneRaw);
            float diff = rayLin - sceneLin;
            float thickness = max(stepSize * 2.4, rayLin * 0.048);
            if (diff > 0.0 && diff < thickness)
            {
                float lo = prevT;
                float hi = t;
                vec2 bestUV = uv;
                for (int b = 0; b < 3; b++)
                {
                    float mid = 0.5 * (lo + hi);
                    vec4 midClip = vec4(startPos + R * mid, 1.0) * uView * uProjection;
                    vec3 midNdc = midClip.xyz / max(midClip.w, 0.001);
                    vec2 midUV = midNdc.xy * 0.5 + 0.5;
                    float midScene = waterLinearDepth(texture(uSceneDepthTex, clamp(midUV, 0.001, 0.999)).r);
                    float midRay = waterLinearDepth(midNdc.z * 0.5 + 0.5);
                    if (midRay > midScene) { hi = mid; bestUV = midUV; } else { lo = mid; }
                }
                hit = true;
                hitUV = clamp(bestUV, 0.002, 0.998);
                hitT = hi;
                break;
            }
        }
        prevT = t;
        t += stepSize;
        stepSize *= 1.15;
    }

    if (!hit || texture(uSceneDepthTex, hitUV).r >= 0.99985)
        return vec4(0.0);

    vec3 reflCol = texture(uSceneColorTex, hitUV).rgb;
    vec2 edge = smoothstep(vec2(0.0), vec2(0.09), hitUV) * smoothstep(vec2(0.0), vec2(0.09), 1.0 - hitUV);
    float distFade = 1.0 - smoothstep(120.0, 420.0, hitT);
    return vec4(reflCol, clamp(edge.x * edge.y * (0.35 + 0.65 * distFade), 0.0, 1.0));
}

vec3 getDiffuse(int layer) {
    return getDiffuseRGBA(layer).rgb;
}

vec3 getNormal(int layer) {
    switch (layer) {
        case 0: return sampleTexture(normal0);
        case 1: return sampleTexture(normal1);
        case 2: return sampleTexture(normal2);
        case 3: return sampleTexture(normal3);
        default: return vec3(0.0);
    }
}

vec3 getSpecular(int layer) {
    switch (layer) {
        case 0: return sampleTexture(specular0);
        case 1: return sampleTexture(specular1);
        case 2: return sampleTexture(specular2);
        case 3: return sampleTexture(specular3);
        default: return vec3(0.0);
    }
}

vec3 calculateNormals(vec3 normalMap)
{
    normalMap.y = 1 - normalMap.y;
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
    float fragCamDist = length(fCameraPosition - fPosition);
    // Aggressive distance-based mipmap bias for Auto Distance Mips mode (uTextureMipMode == 0):
    g_mipBias = (uIsWorldScene != 0) ? smoothstep(18.0, 150.0, fragCamDist) * 2.6 : 0.0;

    int layer = useLayers ? clamp(int(floor(fMaterialLayer + 0.001)), 0, max(maxLayer - 1, 0)) : 0;

    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    vec4 diffuseRGBA = texturesOn ? getDiffuseRGBA(layer) : vec4(0.62, 0.64, 0.68, 1.0);
    vec3 layerTint = (texturesOn && (!useLayers || layer == 0)) ? uBaseColorTint : vec3(1.0);
    vec3 diffuseSample = clamp(diffuseRGBA.rgb * layerTint, 0.0, 1.0);

    float alpha = (uHasOpacityMask != 0 && texturesOn)
        ? sampleWithMip(opacityMask).r
        : diffuseRGBA.a;

    if (texturesOn && uEnableAlphaMask != 0 && uAlphaMask != 0 && uViewMode != 3) {
        if (alpha < uAlphaCutoff) {
            discard;
        }
    }

    if (uViewMode == 7) {
        FragColor = vec4(0.0625, 0.0, 0.0, 1.0);
        return;
    }
    if (uViewMode == 8) {
        float shade = 0.50 + 0.50 * max(dot(normalize(fNormal), normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        FragColor = vec4(vec3(0.14, 0.86, 0.28) * shade, 1.0);
        return;
    }
    if (uViewMode == 9) {
        float shade = 0.50 + 0.50 * max(dot(normalize(fNormal), normalize(vec3(0.55, 0.78, 0.45))), 0.0);
        float mip = (uTextureMipMode == 1) ? 1.0 : (uTextureMipMode == 2) ? 2.0 : (uTextureMipMode == 3) ? 0.0
                  : max(textureQueryLod(diffuse0, fTexCoord).y + g_mipBias, 0.0);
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
        ? calculateNormals(getNormal(layer))
        : normalize(fNormal);

    bool isFrontFace = (uMirroredUsesCcw != 0 && fMirrorFlip < 0.0) ? !gl_FrontFacing : gl_FrontFacing;
    if (!isFrontFace) {
        N = -N;
    }

    vec3 specularMasks = texturesOn ? getSpecular(layer) : vec3(0.25, 0.0, 0.65);

    // uAllowRvt == 3 -> UE5 SingleLayerWater mesh (Lake / River / SwimmingPool / Scrying Pool / Fountain Water):
    // Full SSR world reflections, real depth shoreline foam, turquoise seabed refraction & UE5 normal/foam textures!
    if (uAllowRvt == 3 && uViewMode != 2) {
        vec2 wp = fPosition.xz;
        float camDist = fragCamDist;
        float detailFade = 1.0 / (1.0 + camDist * 0.0065);
        float t = uWaterTime;

        const vec2 d1 = vec2( 0.86,  0.51);
        const vec2 d2 = vec2(-0.42,  0.91);
        const vec2 d3 = vec2( 0.28, -0.96);
        float ph1 = dot(wp, d1) * 0.28 + t * 0.72;
        float ph2 = dot(wp, d2) * 0.52 - t * 0.60;
        float ph3 = dot(wp, d3) * 1.15 + t * 0.92;
        vec2 grad = d1 * (cos(ph1) * 0.026) + d2 * (cos(ph2) * 0.020) + d3 * (cos(ph3) * 0.015 * detailFade);
        float crest = (sin(ph1) * 0.45 + sin(ph2) * 0.35 + sin(ph3) * 0.20) * 0.5 + 0.5;
        if (uHasWaterNormal != 0)
        {
            vec2 uv1 = wp * 0.075 + vec2(t * 0.038, t * 0.024);
            vec2 uv2 = (mat2(0.80, -0.60, 0.60, 0.80) * wp) * 0.036 + vec2(-t * 0.021, t * 0.032);
            vec4 s1 = texture(uWaterNormalTex, uv1);
            vec4 s2 = texture(uWaterNormalTex, uv2);
            grad += (s1.rg * 2.0 - 1.0) * (0.11 * detailFade) + (s2.rg * 2.0 - 1.0) * (0.075 * (0.30 + 0.70 * detailFade));
            crest = clamp(mix(crest, (s1.b + s2.b) * 0.5, 0.55), 0.0, 1.0);
        }
        vec3 Nw = normalize(vec3(-grad.x, 1.0, -grad.y));

        vec3 Vw = normalize(fCameraPosition - fPosition);
        vec3 Lw = normalize(vec3(0.55, 0.78, 0.45));
        vec3 Hw = normalize(Vw + Lw);
        vec3 Nrefl = normalize(mix(vec3(0.0, 1.0, 0.0), Nw, 0.42));
        vec3 Rw = reflect(-Vw, Nrefl);
        vec3 Rsky = Rw;
        Rsky.y = max(Rsky.y, 0.01);

        float ndotv = max(dot(Nw, Vw), 0.001);
        float schlick = 0.04 + 0.96 * pow(1.0 - ndotv, 4.2);

        vec2 screenUV = gl_FragCoord.xy / max(uViewportSize, vec2(1.0));
        float verticalDepth = 10.0;
        vec3 refractedBg = vec3(0.04, 0.42, 0.64);
        bool hasDepth = (uHasSsr != 0);

        if (hasDepth)
        {
            float waterLin = waterLinearDepth(gl_FragCoord.z);
            float sceneRaw = texture(uSceneDepthTex, screenUV).r;
            float sceneLin = (sceneRaw >= 0.99985) ? (waterLin + 24.0) : waterLinearDepth(sceneRaw);
            verticalDepth = max(sceneLin - waterLin, 0.0) * clamp(abs(Vw.y), 0.28, 1.0);

            vec2 refractUV = clamp(screenUV + Nw.xz * (0.015 * clamp(verticalDepth * 0.35, 0.0, 1.0) * detailFade), vec2(0.002), vec2(0.998));
            float refrRaw = texture(uSceneDepthTex, refractUV).r;
            float refrLin = (refrRaw >= 0.99985) ? (waterLin + 24.0) : waterLinearDepth(refrRaw);
            refractedBg = texture(uSceneColorTex, (refrLin >= waterLin - 0.10) ? refractUV : screenUV).rgb;
        }

        vec3 shallowCol = vec3(0.11, 0.78, 0.78);
        vec3 midCol     = vec3(0.04, 0.52, 0.76);
        vec3 deepCol    = vec3(0.02, 0.26, 0.50);
        vec3 wTint = mix(shallowCol, midCol, clamp(1.0 - exp(-verticalDepth * 0.34), 0.0, 1.0));
        wTint = mix(wTint, deepCol, clamp(1.0 - exp(-verticalDepth * 0.11), 0.0, 1.0));
        float sss = pow(max(dot(Vw, normalize(-Lw + Nw * 0.45)), 0.0), 3.0) * (0.45 + 0.55 * crest);
        wTint += vec3(0.08, 0.65, 0.72) * sss * 0.36;

        vec3 wBody = wTint;
        if (hasDepth)
        {
            float transmit = exp(-verticalDepth * 0.30);
            vec3 litBed = refractedBg * mix(vec3(1.0), vec3(0.68, 0.96, 0.98), clamp(verticalDepth * 0.25, 0.0, 0.75));
            wBody = mix(wTint, litBed, clamp(transmit * 0.86, 0.0, 0.88));
        }

        float upT = clamp(Rsky.y, 0.0, 1.0);
        vec3 skyRef = mix(vec3(0.76, 0.90, 1.00), vec3(0.18, 0.48, 0.92), smoothstep(0.0, 0.78, upT));
        float sunRef = max(dot(Rsky, Lw), 0.0);
        skyRef += vec3(1.0, 0.94, 0.80) * pow(sunRef, 14.0) * 0.35;

        vec3 envRef = skyRef;
        float ssrBoost = 0.0;
        if (hasDepth && uEnableSsr != 0 && Rw.y > -0.15)
        {
            vec4 ssr = traceStaticWaterSSR(fPosition + vec3(0.0, 0.08, 0.0), normalize(vec3(Rw.x, max(Rw.y, 0.005), Rw.z)), camDist);
            if (ssr.a > 0.001)
            {
                envRef = mix(skyRef, ssr.rgb, ssr.a * 0.92);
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
            wCol = mix(wCol, vec3(0.92, 0.98, 1.00) * clamp(uLightIntensity, 0.65, 1.25), foam);
        }

        float ndoth = max(dot(Nw, Hw), 0.0);
        wCol += vec3(1.0, 0.97, 0.88) * (pow(ndoth, 320.0) * 1.20 + pow(ndoth, 42.0) * 0.20);
        wCol *= max(uLightIntensity, 0.15);

        if (uFogDensity > 0.000001) {
            float fogFactor = clamp(1.0 - exp(-pow(camDist * uFogDensity, 1.45)), 0.0, 0.88);
            wCol = mix(wCol, mix(uFogColor, vec3(0.70, 0.86, 0.99), 0.5), fogFactor);
        }

        FragColor = vec4(wCol, hasDepth ? smoothstep(0.0, 0.10, verticalDepth) : mix(0.62, 0.92, clamp(schlick, 0.0, 1.0)));
        return;
    }

    // Experimental GPU RVT Terrain Blend:
    // uAllowRvt == 1 -> Terrain cliffs/rocks inherit local terrain biome color on upward-facing surfaces
    // uAllowRvt == 2 -> SpawnGrass blades inherit exact local terrain biome color unconditionally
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
                // Smooth value noise (no blocky squares!)
                vec2 np = fPosition.xz * 0.25;
                vec2 ni = floor(np);
                vec2 nf = fract(np);
                vec2 nu = nf * nf * (3.0 - 2.0 * nf);
                float h00 = fract(sin(dot(ni, vec2(127.1, 311.7))) * 43758.5453);
                float h10 = fract(sin(dot(ni + vec2(1.0, 0.0), vec2(127.1, 311.7))) * 43758.5453);
                float h01 = fract(sin(dot(ni + vec2(0.0, 1.0), vec2(127.1, 311.7))) * 43758.5453);
                float h11 = fract(sin(dot(ni + vec2(1.0, 1.0), vec2(127.1, 311.7))) * 43758.5453);
                float smoothN = mix(mix(h00, h10, nu.x), mix(h01, h11, nu.x), nu.y);

                // Match exact landscape.frag biome palette via T_Delilah_BiomeMask (rvtUV * 0.5)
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

                // Apply identical Terrain Saturation & Brightness so rock tops & grass match the ground 1:1
                float rvtLuma = dot(rvtColor, vec3(0.299, 0.587, 0.114));
                rvtColor = mix(vec3(rvtLuma), rvtColor, clamp(uRvtTerrainSaturation, 0.0, 2.0));
                rvtColor = clamp(rvtColor * max(uRvtTerrainBrightness, 0.1), 0.0, 1.0);

                float blendAmt = doGrassRvt ? 0.95 : smoothstep(0.50, 0.82, N.y + (smoothN - 0.5) * 0.16) * (1.0 - specularMasks.g);
                diffuseSample = mix(diffuseSample, rvtColor, blendAmt);
                albedo = pow(clamp(diffuseSample, 0.0, 1.0), vec3(2.2));
            }
        }
    }

    // ViewMode 1: Unlit (Albedo)
    if (uViewMode == 1) {
        FragColor = vec4(diffuseSample, 1.0);
        return;
    }

    // ViewMode 3: Wireframe (subtle bright tint)
    if (uViewMode == 3) {
        vec3 wireColor = texturesOn ? mix(diffuseSample, vec3(0.45, 0.78, 1.0), 0.35) : vec3(0.45, 0.78, 1.0);
        FragColor = vec4(wireColor, 1.0);
        return;
    }

    // ViewMode 4: World Normals
    if (uViewMode == 4) {
        FragColor = vec4(normalize(N) * 0.5 + 0.5, 1.0);
        return;
    }

    // ViewMode 5: UV Checker
    if (uViewMode == 5) {
        vec2 uv = fTexCoord * 16.0;
        float checker = mod(floor(uv.x) + floor(uv.y), 2.0);
        vec3 c1 = vec3(0.16, 0.18, 0.22);
        vec3 c2 = vec3(0.75, 0.78, 0.84);
        vec3 uvTint = vec3(fract(fTexCoord.x), fract(fTexCoord.y), 0.35);
        FragColor = vec4(mix(mix(c1, c2, checker), uvTint, 0.35), 1.0);
        return;
    }

    // ViewMode 6: Specular / PBR Masks
    if (uViewMode == 6) {
        FragColor = vec4(specularMasks, 1.0);
        return;
    }

    bool isRockSurface = (uAllowRvt == 1 || uAllowRvt == 4);
    if (uEnableCelShading != 0 && texturesOn) {
        float cLum = max(dot(diffuseSample, vec3(0.299, 0.587, 0.114)), 0.0001);
        float cScaled = cLum * 4.0;
        float qLum = (floor(cScaled) + smoothstep(0.40, 0.60, fract(cScaled))) / 4.0;
        vec3 qCol = (diffuseSample / cLum) * mix(cLum, qLum, 0.80);
        float qL = dot(qCol, vec3(0.299, 0.587, 0.114));
        diffuseSample = clamp(mix(vec3(qL), qCol, 1.12), 0.0, 1.0);
        albedo = pow(diffuseSample, vec3(2.2));
    }

    float specularStrength = isRockSurface ? min(specularMasks.r, 0.22) : specularMasks.r;
    float metallic = isRockSurface ? 0.0 : specularMasks.g;
    // Clamp non-metallic minimum roughness to 0.18 (and 0.80 on matte rocks/cliffs so stones never look glossy/plastic!)
    float minRough = isRockSurface ? 0.80 : mix(0.18, 0.06, metallic);
    float roughness = clamp(specularMasks.b, minRough, 0.98);

    vec3 V = normalize(fCameraPosition - fPosition);
    vec3 V_horizontal = normalize(vec3(V.x, 0.0, V.z) + vec3(0.0001, 0.0, 0.0));
    vec3 cameraRight = normalize(cross(V_horizontal, vec3(0.0, 1.0, 0.0)));
    vec3 cameraUp = vec3(0.0, 1.0, 0.0);

    // 3-Point Studio Lighting (characters) or Fixed Outdoor Sun (world maps)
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

    // Key Light (Cook-Torrance PBR) - skip 4-tap PCF shadow fetches on back-facing or beyond-frustum pixels!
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

    // Pre-Integrated Wrap Diffuse + Subsurface Scattering (for skin / organic surfaces)
    vec3 sssContribution = vec3(0.0);
    if (uEnableSubsurface != 0 && texturesOn) {
        // Estimate skin/organic warmth so metallic & dark cloth don't glow red
        float warmth = clamp((albedo.r - albedo.b) * 1.8 + 0.15, 0.0, 1.0);
        float sssMask = (1.0 - metallic) * mix(0.25, 1.0, warmth);
        // Attenuate SSS on bright skin/belly surfaces so only shadowed contours get warm subsurface wrap (never blows out bright skin!)
        float lumaSuppress = isFoliage ? 1.0 : clamp(1.15 - diffuseLum * 0.90, 0.18, 1.0);
        sssMask *= lumaSuppress;
        float wrapNdotL = clamp((NdotL_key_raw + 0.45) / 1.45, 0.0, 1.0);
        // Bell curve concentrated at the shadow terminator
        float terminator = smoothstep(-0.35, 0.25, NdotL_key_raw) * (1.0 - smoothstep(0.05, 0.65, NdotL_key_raw));
        // Back-scatter translucency when backlit
        float backScatter = pow(clamp(dot(V, -L_key + N * 0.35), 0.0, 1.0), 3.0) * 0.35;
        vec3 sssTint = isFoliage ? vec3(0.55, 0.95, 0.25) : vec3(1.0, 0.34, 0.20);
        sssContribution = (albedo * sssTint * (terminator * 0.42 + backScatter) + albedo * max(wrapNdotL - NdotL_key, 0.0) * 0.22) * sssMask * keyColor / PI;
    }

    vec3 Lo_key = ((kD_key * albedo / PI + spec_key) * keyColor * NdotL_key + sssContribution) * mix(0.28, 1.0, shadowVisibility);

    // Fill Light (soft cool sky bounce)
    vec3 H_fill = normalize(V + L_fill);
    float NdotL_fill = max(dot(N, L_fill), 0.0);
    float NDF_fill = DistributionGGX(N, H_fill, roughness);
    float G_fill = GeometrySmith(N, V, L_fill, roughness);
    vec3 F_fill = fresnelSchlick(max(dot(H_fill, V), 0.0), F0);
    vec3 spec_fill = (NDF_fill * G_fill * F_fill) / (4.0 * NdotV * NdotL_fill + 0.0001);
    if (isFoliage) spec_fill *= 0.20;
    vec3 Lo_fill = ((vec3(1.0) - F_fill) * (1.0 - metallic) * albedo / PI + spec_fill * 0.5) * fillColor * NdotL_fill;

    // Rim Light (studio edge separation, toned down on foliage & matte cliffs/rocks to avoid shiny/white halo)
    vec3 Lo_rim = vec3(0.0);
    if (uEnableRimLight != 0 && uRimLightStrength > 0.001) {
        float fresnelRim = pow(1.0 - NdotV, 3.2);
        float rimFacing = max(dot(N, L_rim) * 0.5 + 0.5, 0.0);
        float surfaceAtten = isFoliage ? 0.18 : (isRockSurface ? 0.20 : 1.0);
        Lo_rim = rimColor * uRimLightStrength * fresnelRim * rimFacing * mix(0.35, 1.0, 1.0 - roughness * 0.6) * mix(vec3(1.0), albedo, 0.35) * surfaceAtten * mix(0.4, 1.0, shadowVisibility);
    }

    // Hemisphere Sky/Ground IBL Ambient + Env Specular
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

    // ACES Filmic Tone Mapping + sRGB Gamma
    color = acesFilm(color);
    color = pow(color, vec3(1.0 / 2.2));

    // Optional Atmospheric Distance Fog for large maps
    if (uFogDensity > 0.000001) {
        float fogFactor = clamp(1.0 - exp(-pow(fragCamDist * uFogDensity, 1.5)), 0.0, 0.85);
        color = mix(color, uFogColor, fogFactor);
    }

    float outAlpha = 1.0;
    if (texturesOn && uEnableAlphaMask != 0 && uTranslucent != 0) {
        // Glass / water tanks / translucent FX: use physical Fresnel glass alpha so glass cylinders & windows are crystal-clear instead of solid white!
        float fresnelGlass = 0.14 + 0.42 * pow(1.0 - NdotV, 3.0);
        outAlpha = (alpha < 0.96) ? clamp(alpha, 0.10, 0.88) : fresnelGlass;
        color = mix(color, mix(vec3(0.72, 0.88, 0.98), envReflect, 0.55), 0.35);
    }

    FragColor = vec4(color, outAlpha);
}