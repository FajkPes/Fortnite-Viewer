#version 460 core
invariant gl_Position;

layout(location = 0) in vec3 vPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vTexCoord;
layout(location = 3) in float vBladeHeight;
layout(location = 4) in vec4 aInstPosScale; // xyz = world pos, w = base scale
layout(location = 5) in vec2 aInstBiomeUv;
layout(location = 6) in vec4 aInstProps;    // x = yaw/(2pi), y = seed, z = tintR (0..1), w = tintG (0..1)
layout(location = 7) in vec4 aInstSlope;    // xy = signed terrain normal (nx, nz), z = tintB (mapped -1..1 -> 0..1)

out vec3 fPosition;
out vec3 fNormal;
out vec2 fTexCoord;
out vec3 fInstTint;
out float fSeed;
out float fCamDist;
out float fBladeH;

uniform mat4 uViewProj;
uniform vec3 fCameraPosition;
uniform float uTime;
uniform int uEnableWpo;
uniform float uWpoMaxDist;
uniform float uMaxDist;
uniform float uDensityFrac;
uniform float uWindScale;
uniform float uSlopeAlign;

void main()
{
    vec3 instPos = aInstPosScale.xyz;
    float baseScale = aInstPosScale.w;

    float camDist = length(instPos - fCameraPosition);
    float maxDist = max(uMaxDist, 12.0);

    float seed = aInstProps.y;
    float dens = max(uDensityFrac, 0.01);
    float rank = clamp(seed / dens, 0.0, 1.0);
    float outerFade = 1.0 - smoothstep(maxDist * 0.62, maxDist, camDist);
    float tierFade = 1.0;
    if (rank > 0.35)
    {
        float tierT = (rank - 0.35) / 0.65;
        float itemMax = mix(maxDist * 0.90, maxDist * 0.56, tierT);
        tierFade = 1.0 - smoothstep(max(itemMax * 0.64, 4.0), itemMax, camDist);
    }
    float finalScale = baseScale * outerFade * tierFade;

    if (finalScale < 0.008)
    {
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
        fPosition = instPos;
        fNormal = vec3(0.0, 1.0, 0.0);
        fTexCoord = vTexCoord;
        fInstTint = vec3(1.0);
        fSeed = seed;
        fCamDist = 9999.0;
        fBladeH = 0.0;
        return;
    }

    float yaw = aInstProps.x * 6.2831853;
    float c = cos(yaw);
    float s = sin(yaw);

    vec2 snXZ = aInstSlope.xy;
    float snY = sqrt(max(1.0 - dot(snXZ, snXZ), 0.0));
    vec3 terrainUp = normalize(mix(vec3(0.0, 1.0, 0.0), vec3(snXZ.x, snY, snXZ.y), clamp(uSlopeAlign, 0.0, 1.0)));
    vec3 refAxis = (abs(terrainUp.z) < 0.9) ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0);
    vec3 slopeRight = normalize(cross(terrainUp, refAxis));
    vec3 slopeFwd = cross(slopeRight, terrainUp);
    vec3 rotRight = slopeRight * c + slopeFwd * s;
    vec3 rotFwd = -slopeRight * s + slopeFwd * c;

    vec3 localPos = (rotRight * vPosition.x + terrainUp * vPosition.y + rotFwd * vPosition.z) * finalScale;
    vec3 localNorm = rotRight * vNormal.x + terrainUp * vNormal.y + rotFwd * vNormal.z;

    float h = clamp(vBladeHeight, 0.0, 1.0);
    if (uEnableWpo != 0 && uWindScale > 0.0001 && camDist < uWpoMaxDist)
    {
        float wpoFade = 1.0 - smoothstep(uWpoMaxDist * 0.72, uWpoMaxDist, camDist);
        float windPhase = uTime * 2.0 + instPos.x * 0.36 + instPos.z * 0.28 + seed * 6.28318;
        float gust = sin(windPhase) * 0.65 + sin(windPhase * 2.2 + instPos.x * 0.14) * 0.35;
        float bend = (h * h) * uWindScale * finalScale * wpoFade;
        localPos += (rotRight + rotFwd * 0.55) * (gust * bend);
    }

    vec3 worldPos = instPos + localPos;
    fPosition = worldPos;
    fNormal = normalize(localNorm);
    fTexCoord = vTexCoord;
    fInstTint = vec3(aInstProps.z, aInstProps.w, clamp(aInstSlope.z * 0.5 + 0.5, 0.0, 1.0));
    fSeed = seed;
    fCamDist = camDist;
    fBladeH = h;

    gl_Position = vec4(worldPos, 1.0) * uViewProj;
}
