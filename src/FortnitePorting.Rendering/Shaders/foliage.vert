#version 460 core
invariant gl_Position;

layout(location = 0) in vec3 vPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vTexCoord;
layout(location = 3) in float vBladeHeight; // 0.0 at root, 1.0 at tip; > 1.5 marks flower petal tip!
layout(location = 4) in vec4 aInstPosScale; // xyz = world pos, w = base scale
layout(location = 5) in vec2 aInstBiomeUv;  // xy = minimap/biome UV
layout(location = 6) in vec4 aInstProps;    // x = yaw/(2pi), y = seed, z = biomeA (Cherry), w = biomeC (Teal)
layout(location = 7) in vec4 aInstSlope;    // xy = signed terrain normal (nx, nz) in [-1, 1]

out vec3 fPosition;
out vec3 fRootPos;
out vec3 fNormal;
out vec2 fTexCoord;
out vec2 fBiomeUv;
out vec2 fBiomeAC;
out float fBladeHeight;
out float fSeed;
out float fIsFlower;
out float fCamDist;

uniform mat4 uView;
uniform mat4 uProjection;
uniform vec3 fCameraPosition;
uniform float uTime;
uniform int uEnableWpo;
uniform float uWpoMaxDist;
uniform float uFoliageDistance;
uniform float uFoliageDensityFrac;
uniform sampler2D uRvtBiomeTex;
uniform int uHasRvtBiome;
uniform vec4 uBakedRvtBounds;

void main()
{
    vec3 instPos = aInstPosScale.xyz;
    float baseScale = aInstPosScale.w;

    // Universal UE5 Baked RVT gate: cull any 3D grass tuft sitting on volcanic ash, black sand, desert, gravel, or cliff!
    // (Keeps mossy statues / Turtle Island over ocean intact because ocean pixels have baked RGB ~ 0.)
    if (uHasRvtBiome == 2 && uBakedRvtBounds.z > 0.0)
    {
        vec2 rvtUv = (instPos.xz - uBakedRvtBounds.xy) * uBakedRvtBounds.zw;
        if (rvtUv.x > 0.002 && rvtUv.x < 0.998 && rvtUv.y > 0.002 && rvtUv.y < 0.998)
        {
            vec4 baked = textureLod(uRvtBiomeTex, rvtUv, 0.0);
            if (dot(baked.rgb, vec3(1.0)) > 0.02 && baked.a < 0.24)
            {
                gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
                fPosition = instPos;
                fRootPos = instPos;
                fNormal = vec3(0.0, 1.0, 0.0);
                fTexCoord = vTexCoord;
                fBiomeUv = aInstBiomeUv;
                fBiomeAC = aInstProps.zw;
                fBladeHeight = 0.0;
                fSeed = 0.0;
                fIsFlower = 0.0;
                fCamDist = 9999.0;
                return;
            }
        }
    }

    vec3 toCam = instPos - fCameraPosition;
    float camDist = length(toCam);
    float maxDist = max(uFoliageDistance, 20.0);

    float yaw = aInstProps.x * 6.2831853;
    float seed = aInstProps.y;

    // Seamless per-tuft progressive grow-in / shrink-out based on each tuft's sorted seed rank!
    // Eliminates ALL visible 21m/32m chunk block pop-in: individual tufts rise organically from the soil!
    float dens = max(uFoliageDensityFrac, 0.01);
    float rank = clamp(seed / dens, 0.0, 1.0);
    float outerFade = 1.0 - smoothstep(maxDist * 0.58, maxDist, camDist);
    float tierFade = 1.0;
    if (rank > 0.25)
    {
        float tierT = (rank - 0.25) / 0.75;
        float tuftMax = mix(maxDist * 0.88, min(maxDist * 0.55, 34.0), tierT);
        float fadeBand = max(tuftMax * 0.34, 16.0);
        tierFade = 1.0 - smoothstep(max(tuftMax - fadeBand, 4.0), tuftMax, camDist);
    }
    float distScale = outerFade * tierFade;

    float isFlower = step(1.5, vBladeHeight);
    float h = fract(vBladeHeight);

    // Only show flower petal sub-geometry on ~18% of tufts (using yaw hash so flowers stay uniform across all density ranks!)
    float flowerHash = fract(aInstProps.x * 13.37 + seed * 7.13);
    float flowerKeep = (isFlower > 0.5) ? step(0.82, flowerHash) : 1.0;
    float finalScale = baseScale * distScale * flowerKeep;

    if (finalScale < 0.004)
    {
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
        fPosition = instPos;
        fRootPos = instPos;
        fNormal = vec3(0.0, 1.0, 0.0);
        fTexCoord = vTexCoord;
        fBiomeUv = aInstBiomeUv;
        fBiomeAC = aInstProps.zw;
        fBladeHeight = h;
        fSeed = seed;
        fIsFlower = isFlower;
        fCamDist = camDist;
        return;
    }

    float c = cos(yaw);
    float s = sin(yaw);

    // Tilt grass tufts partially along the real terrain slope normal (packed in unused 4B slot, 0 extra VRAM!)
    vec2 snXZ = aInstSlope.xy;
    float snY = sqrt(max(1.0 - dot(snXZ, snXZ), 0.0));
    vec3 terrainUp = normalize(mix(vec3(0.0, 1.0, 0.0), vec3(snXZ.x, snY, snXZ.y), 0.65));
    vec3 refAxis = (abs(terrainUp.z) < 0.9) ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0);
    vec3 slopeRight = normalize(cross(terrainUp, refAxis));
    vec3 slopeFwd = cross(slopeRight, terrainUp);
    vec3 rotRight = slopeRight * c + slopeFwd * s;
    vec3 rotFwd = -slopeRight * s + slopeFwd * c;

    vec3 localPos = (rotRight * vPosition.x + terrainUp * vPosition.y + rotFwd * vPosition.z) * finalScale;
    vec3 localNorm = rotRight * vNormal.x + terrainUp * vNormal.y + rotFwd * vNormal.z;

    // Gentle Fortnite wind wave (OFF by default; 0 ALU when disabled or beyond uWpoMaxDist!)
    if (uEnableWpo != 0 && camDist < uWpoMaxDist)
    {
        float wpoFade = 1.0 - smoothstep(uWpoMaxDist * 0.72, uWpoMaxDist, camDist);
        float windPhase = uTime * 2.1 + instPos.x * 0.34 + instPos.z * 0.26 + seed * 6.28318;
        float gust = sin(windPhase) * 0.65 + sin(windPhase * 2.3 + instPos.x * 0.12) * 0.35;
        float bend = (h * h) * 0.11 * finalScale * wpoFade;
        localPos += (rotRight + rotFwd * 0.65) * (gust * bend);
        localPos -= terrainUp * (abs(gust) * bend * 0.22);
    }

    vec3 worldPos = instPos + localPos;
    fPosition = worldPos;
    fRootPos = instPos;
    fNormal = normalize(localNorm);
    fTexCoord = vTexCoord;
    fBiomeUv = aInstBiomeUv;
    fBiomeAC = aInstProps.zw;
    fBladeHeight = h;
    fSeed = seed;
    fIsFlower = isFlower;
    fCamDist = camDist;

    gl_Position = vec4(worldPos, 1.0) * uView * uProjection;
}
