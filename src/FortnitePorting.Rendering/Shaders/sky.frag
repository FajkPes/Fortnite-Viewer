#version 460 core

layout(early_fragment_tests) in;

out vec4 FragColor;

in vec3 vNearPoint;
in vec3 vFarPoint;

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

float cloudFbm3(vec2 p)
{
    float v = 0.0;
    float a = 0.54;
    const mat2 rot = mat2(0.80, -0.60, 0.60, 0.80);
    for (int i = 0; i < 3; i++)
    {
        v += a * noise2D(p);
        p = rot * p * 2.04 + vec2(17.1, 31.7);
        a *= 0.48;
    }
    return v;
}

void main()
{
    vec3 rayDir = normalize(vFarPoint - vNearPoint);
    const vec3 L_sun = normalize(vec3(0.55, 0.78, 0.45));
    float elev = clamp(rayDir.y, -0.15, 1.0);
    float upT = clamp(elev, 0.0, 1.0);

    vec3 zenithCol  = vec3(0.24, 0.54, 0.92);
    vec3 midSkyCol  = vec3(0.44, 0.72, 0.96);
    vec3 horizonCol = vec3(0.74, 0.88, 0.99);

    vec3 sky = mix(horizonCol, midSkyCol, smoothstep(0.0, 0.25, upT));
    sky = mix(sky, zenithCol, smoothstep(0.20, 0.85, upT));

    if (elev < 0.0)
    {
        sky = mix(horizonCol, u_BgColor, clamp(-elev * 4.5, 0.0, 0.75));
    }

    float sunDot = max(dot(rayDir, L_sun), 0.0);
    sky += vec3(1.0, 0.92, 0.76) * pow(sunDot, 12.0) * 0.22;
    sky += vec3(1.0, 0.97, 0.88) * smoothstep(0.9982, 0.9996, sunDot) * 1.35;

    if (rayDir.y > 0.025 && u_CloudDensity > 0.01)
    {
        float horizonFade = smoothstep(0.025, 0.18, rayDir.y);
        vec2 skyUV = rayDir.xz / (rayDir.y + 0.16);
        vec2 drift = vec2(u_SkyTime * 0.008, u_SkyTime * 0.004);

        float cBase = cloudFbm3(skyUV * 0.55 + drift);
        float cDetail = noise2D(skyUV * 1.85 - drift * 1.4);
        float thresh = mix(0.64, 0.24, clamp(u_CloudDensity * 0.34, 0.0, 1.0));
        float density = smoothstep(thresh, thresh + 0.26, cBase + (cDetail - 0.5) * 0.14) * horizonFade * clamp(u_CloudDensity * 0.85, 0.0, 1.35);

        if (density > 0.001)
        {
            // Fast 1-tap directional cloud self-shadow (2x faster than second full FBM loop)
            float cLit = noise2D((skyUV + L_sun.xz * 0.08) * 0.55 + drift) * 0.65 + cBase * 0.35;
            float shadow = clamp((cLit - cBase) * 3.4, -0.35, 0.45);

            vec3 cloudBright = vec3(1.00, 0.99, 0.97);
            vec3 cloudShade  = vec3(0.68, 0.77, 0.89);
            vec3 cloudCol = mix(cloudBright, cloudShade, clamp(0.32 + shadow, 0.0, 1.0));
            cloudCol += vec3(1.0, 0.93, 0.80) * pow(sunDot, 5.0) * 0.25;

            sky = mix(sky, cloudCol, density * 0.88);
        }
    }

    FragColor = vec4(sky * max(u_LightIntensity, 0.2), 1.0);
}
