#version 460 core

out vec4 FragColor;

in OUT_IN_VARIABLES {
    vec3 nearPoint;
    vec3 farPoint;
    vec3 cameraPos;
    mat4 proj;
    mat4 view;
    float near;
    float far;
} inVar;


uniform float u_GridScale1;
uniform float u_GridScale2;
uniform vec3 u_GridColor1;
uniform vec3 u_GridColor2;
uniform float u_FadeStart;
uniform float u_FadeEnd;
uniform int u_ShowGrid;
uniform int u_EnableSkyClouds;
uniform float u_CloudDensity;
uniform float u_SkyTime;
uniform float u_LightIntensity;
uniform vec3 u_BgColor;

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
    for (int i = 0; i < 4; i++)
    {
        v += a * noise2D(p);
        p = rot * p * 2.03 + vec2(17.1, 31.7);
        a *= 0.48;
    }
    return v;
}

vec3 evalAtmosphericSky(vec3 rayDir)
{
    vec3 L_sun = normalize(vec3(0.55, 0.78, 0.45));
    float elev = clamp(rayDir.y, -0.15, 1.0);
    float upT = clamp(elev, 0.0, 1.0);

    vec3 zenithCol  = vec3(0.24, 0.54, 0.92);
    vec3 midSkyCol  = vec3(0.44, 0.72, 0.96);
    vec3 horizonCol = vec3(0.74, 0.88, 0.99);

    vec3 sky = mix(horizonCol, midSkyCol, smoothstep(0.0, 0.25, upT));
    sky = mix(sky, zenithCol, smoothstep(0.20, 0.85, upT));

    // Below horizon hazy ocean/atmosphere continuation
    if (elev < 0.0)
    {
        vec3 lowerHaze = mix(horizonCol, u_BgColor, clamp(-elev * 4.5, 0.0, 0.75));
        sky = lowerHaze;
    }

    // Sun glow + crisp solar disc
    float sunDot = max(dot(rayDir, L_sun), 0.0);
    sky += vec3(1.0, 0.92, 0.76) * pow(sunDot, 12.0) * 0.22;
    sky += vec3(1.0, 0.97, 0.88) * smoothstep(0.9982, 0.9996, sunDot) * 1.35;

    // Ultra-light procedural cumulus clouds above the horizon
    if (rayDir.y > 0.025 && u_CloudDensity > 0.01)
    {
        float horizonFade = smoothstep(0.025, 0.18, rayDir.y);
        vec2 skyUV = rayDir.xz / (rayDir.y + 0.16);
        vec2 drift = vec2(u_SkyTime * 0.008, u_SkyTime * 0.004);

        float cBase = cloudFbm(skyUV * 0.55 + drift);
        float cDetail = noise2D(skyUV * 1.85 - drift * 1.4);
        float thresh = mix(0.62, 0.36, clamp(u_CloudDensity * 0.5, 0.0, 1.0));
        float density = smoothstep(thresh, thresh + 0.26, cBase + (cDetail - 0.5) * 0.14) * horizonFade * clamp(u_CloudDensity, 0.0, 1.35);

        if (density > 0.001)
        {
            // Fake sun directional self-shadowing along sun vector
            float cLit = cloudFbm((skyUV + L_sun.xz * 0.06) * 0.55 + drift);
            float shadow = clamp((cLit - cBase) * 3.2, -0.35, 0.45);

            vec3 cloudBright = vec3(1.00, 0.99, 0.97);
            vec3 cloudShade  = vec3(0.68, 0.77, 0.89);
            vec3 cloudCol = mix(cloudBright, cloudShade, clamp(0.32 + shadow, 0.0, 1.0));
            cloudCol += vec3(1.0, 0.93, 0.80) * pow(sunDot, 5.0) * 0.25;

            sky = mix(sky, cloudCol, density * 0.88);
        }
    }

    return sky * max(u_LightIntensity, 0.2);
}

vec4 grid(vec3 fragPos, float scale, vec3 color, float baseOpacity)
{
    vec2 coord = fragPos.xz * scale;
    vec2 derivative = fwidth(coord);

    vec2 gridUV = abs(fract(coord - 0.5) - 0.5) / derivative;
    float line = min(gridUV.x, gridUV.y);
    float opacity = (1.0 - min(line, 1.0)) * baseOpacity;

    float xAxis = 1.0 - min(abs(coord.y) / derivative.y, 1.0);
    float zAxis = 1.0 - min(abs(coord.x) / derivative.x, 1.0);

    // Axis colors
    vec3 axisColor = color;
    if (xAxis > 0.0)
        axisColor = vec3(1.0, 0.0, 0.0);
    else if (zAxis > 0.0)
        axisColor = vec3(0.15, 0.3, 1.0);

    float axisAlpha = max(xAxis, zAxis) * baseOpacity;

    vec3 finalColor = mix(color, axisColor, axisAlpha);
    float finalAlpha = max(opacity, axisAlpha);

    return vec4(finalColor, finalAlpha);
}

float computeDepth(vec3 pos) {
    vec4 clip_space_pos = inVar.proj * inVar.view * vec4(pos, 1.0);
    return (clip_space_pos.z / clip_space_pos.w) * 0.5 + 0.5;
}

float computeLinearDepth(vec3 pos) {
    vec4 clip_space_pos = inVar.proj * inVar.view * vec4(pos, 1.0);
    float clip_space_depth = (clip_space_pos.z / clip_space_pos.w) * 2.0 - 1.0;
    float linearDepth = (2.0 * inVar.near * inVar.far) / (inVar.far + inVar.near - clip_space_depth * (inVar.far - inVar.near));
    return linearDepth / inVar.far;
}
vec4 axisLines(vec3 fragPos, float baseOpacity)
{
    float dx = fwidth(fragPos.x);
    float dz = fwidth(fragPos.z);

    float xAxis = 1.0 - smoothstep(0.0, dx * 2.0, abs(fragPos.z));
    float zAxis = 1.0 - smoothstep(0.0, dz * 2.0, abs(fragPos.x));

    vec4 xColor = vec4(1.0, 0.0, 0.0, xAxis * baseOpacity);
    vec4 zColor = vec4(0.0, 0.0, 1.0, zAxis * baseOpacity);

    return xColor + zColor * (1.0 - xColor.a);
}

void main() {
    vec3 rayDir = normalize(inVar.farPoint - inVar.nearPoint);

    // 1. Check floor grid intersection if enabled
    if (u_ShowGrid != 0)
    {
        float t = -inVar.nearPoint.y / (inVar.farPoint.y - inVar.nearPoint.y);
        if (t > 0.0)
        {
            vec3 fragPos3D = inVar.nearPoint + t * (inVar.farPoint - inVar.nearPoint);
            float depth = computeDepth(fragPos3D);
            if (depth < 1.0)
            {
                float distanceToCamera = length(fragPos3D - inVar.cameraPos);
                float fadeFactor = 1.0 - smoothstep(u_FadeStart, u_FadeEnd, distanceToCamera);
                if (fadeFactor > 0.0)
                {
                    vec4 grid1 = grid(fragPos3D, u_GridScale1, u_GridColor1, 0.8 * fadeFactor);
                    vec4 grid2 = grid(fragPos3D, u_GridScale2, u_GridColor2, 0.6 * fadeFactor);
                    vec4 combinedGrid = grid1 + grid2 * (1.0 - grid1.a);
                    combinedGrid.a *= fadeFactor;
                    if (combinedGrid.a >= 0.01)
                    {
                        gl_FragDepth = depth;
                        if (u_EnableSkyClouds != 0)
                        {
                            vec3 skyBg = evalAtmosphericSky(rayDir);
                            FragColor = vec4(mix(skyBg, combinedGrid.rgb, combinedGrid.a), 1.0);
                        }
                        else
                        {
                            FragColor = combinedGrid;
                        }
                        return;
                    }
                }
            }
        }
    }

    // 2. Render procedural sky & cumulus clouds at far depth (1.0) where no geometry drew
    if (u_EnableSkyClouds != 0)
    {
        gl_FragDepth = 0.999999;
        FragColor = vec4(evalAtmosphericSky(rayDir), 1.0);
        return;
    }

    discard;
}