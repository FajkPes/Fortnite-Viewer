#version 460 core

layout (location = 0) in vec2 aCorner;           // quad vertex in [-0.5, 0.5]
layout (location = 1) in vec4 aInstPosScale;     // xyz = emitter world pos (m), w = base particle size (m)
layout (location = 2) in vec4 aInstColorKind;    // rgb = sRGB tint, w = kind (0=splash,1=bubble,2=steam,3=fire,4=ambient,5=snow/ash,6=spark,7=ribbon)
layout (location = 3) in vec4 aInstSubUvPhase;   // xy = SubImageSize (cols, rows), z = phase seed [0..1), w = travel height/spread (m)
layout (location = 4) in vec4 aInstExtra;        // x = emissiveGain, y = opacity, z = rateScale, w = stretchAspect

out vec2 fUv;
out vec2 fUvNext;
out float fFrameBlend;
out vec3 fColor;
out float fAlpha;
out float fCamDist;
out float fKind;
out float fEmissiveGain;
out float fOpacity;
out vec3 fWorldPos;

uniform mat4 uView;
uniform mat4 uProjection;
uniform vec3 uCamRight;
uniform vec3 uCamUp;
uniform vec3 uCamPos;
uniform float uTime;

vec3 evalParticleOffset(float kind, float life, float seed, float spread, float baseAngle)
{
    float radialOff = fract(seed * 17.31) * spread * 0.48;
    if (kind < 0.5)
    {
        float h = sin(life * 3.14159265) * spread * 0.55;
        return vec3(cos(baseAngle) * (radialOff + life * spread * 0.55), h, sin(baseAngle) * (radialOff + life * spread * 0.55));
    }
    if (kind < 1.5)
        return vec3(cos(baseAngle) * radialOff, life * spread * 0.42, sin(baseAngle) * radialOff);
    if (kind < 2.5)
    {
        float swirl = sin(uTime * 0.8 + seed * 12.0 + life * 4.0) * 0.35;
        return vec3(cos(baseAngle) * (radialOff * 0.45 + life * spread * 0.38) + swirl,
                    life * spread * 1.45,
                    sin(baseAngle) * (radialOff * 0.45 + life * spread * 0.38));
    }
    if (kind < 3.5)
    {
        float flicker = sin(uTime * 5.0 + seed * 23.0) * 0.18;
        return vec3(cos(baseAngle) * radialOff * 0.35 + flicker, life * spread * 1.15, sin(baseAngle) * radialOff * 0.35);
    }
    if (kind < 4.5)
    {
        return vec3(cos(baseAngle) * radialOff + sin(uTime * 0.3 + seed * 9.0) * 0.8,
                    sin(uTime * 0.45 + seed * 15.0) * spread * 0.35,
                    sin(baseAngle) * radialOff);
    }
    if (kind < 5.5)
    {
        float swayX = sin(uTime * 0.9 + seed * 19.0) * 0.45;
        float swayZ = cos(uTime * 0.75 + seed * 13.0) * 0.45;
        return vec3(cos(baseAngle) * radialOff * 1.3 + swayX,
                    (0.6 - life) * spread * 1.15,
                    sin(baseAngle) * radialOff * 1.3 + swayZ);
    }
    if (kind < 6.5)
    {
        float r = life * spread * 0.92;
        float elev = (fract(seed * 31.7) - 0.25) * 1.6;
        return vec3(cos(baseAngle) * r, elev * life * spread * 0.65 - life * life * 0.9, sin(baseAngle) * r);
    }
    float t = (life - 0.5) * spread * 1.35;
    return vec3(cos(baseAngle + life * 3.2) * radialOff * 0.65, t, sin(baseAngle + life * 3.2) * radialOff * 0.65);
}

vec2 frameCornerUv(float frameIdx, vec2 subUv, vec2 localUv)
{
    float col = mod(frameIdx, subUv.x);
    float row = floor(frameIdx / subUv.x);
    return (vec2(col, subUv.y - 1.0 - row) + localUv) / subUv;
}

void main()
{
    vec3 origin = aInstPosScale.xyz;
    float baseSize = max(aInstPosScale.w, 0.20);
    float kind = aInstColorKind.w;
    vec2 subUv = max(aInstSubUvPhase.xy, vec2(1.0));
    float seed = aInstSubUvPhase.z;
    float spread = max(aInstSubUvPhase.w, 0.5);
    float emissiveGain = clamp(aInstExtra.x, 0.2, 4.0);
    float opacity = clamp(aInstExtra.y, 0.1, 2.0);
    float rateScale = clamp(aInstExtra.z, 0.25, 3.0);
    float stretchAspect = clamp(aInstExtra.w, 0.5, 4.0);

    float baseRate = (kind < 0.5) ? 0.52
                   : (kind < 1.5) ? 0.36
                   : (kind < 2.5) ? 0.22
                   : (kind < 3.5) ? 0.58
                   : (kind < 4.5) ? 0.18
                   : (kind < 5.5) ? 0.14
                   : (kind < 6.5) ? 0.85
                   :                0.42;
    float life = fract(seed + uTime * baseRate * rateScale);
    float angle = seed * 6.2831853 + uTime * ((kind < 2.5) ? 0.35 : (kind > 5.5 && kind < 6.5 ? 0.18 : 0.75));

    vec3 offset = evalParticleOffset(kind, life, seed, spread, angle);
    float sizeMul;
    float fadeInOut;
    vec3 colorCurve = vec3(1.0);
    if (kind < 0.5)
    {
        sizeMul = mix(0.65, 1.85, life);
        fadeInOut = smoothstep(0.0, 0.18, life) * (1.0 - smoothstep(0.55, 1.0, life));
        colorCurve = mix(vec3(1.06, 1.08, 1.12), vec3(0.86, 0.92, 1.0), life);
    }
    else if (kind < 1.5)
    {
        sizeMul = mix(0.45, 1.25, life);
        fadeInOut = smoothstep(0.0, 0.22, life) * (1.0 - smoothstep(0.65, 1.0, life));
    }
    else if (kind < 2.5)
    {
        sizeMul = mix(0.65, 2.35, life);
        fadeInOut = smoothstep(0.0, 0.20, life) * (1.0 - smoothstep(0.50, 1.0, life));
        colorCurve = mix(vec3(1.05, 1.03, 1.0), vec3(0.76, 0.80, 0.86), life);
    }
    else if (kind < 3.5)
    {
        // Fire / ember thermal curve: white-hot core -> vibrant orange -> crimson tail
        sizeMul = mix(1.05, 0.35, life);
        fadeInOut = smoothstep(0.0, 0.14, life) * (1.0 - smoothstep(0.45, 1.0, life));
        colorCurve = mix(vec3(1.35, 1.15, 0.72), vec3(0.88, 0.28, 0.12), smoothstep(0.05, 0.85, life));
    }
    else if (kind < 4.5)
    {
        sizeMul = mix(0.85, 1.20, sin(life * 3.14159265));
        fadeInOut = smoothstep(0.0, 0.25, life) * (1.0 - smoothstep(0.75, 1.0, life));
    }
    else if (kind < 5.5)
    {
        sizeMul = mix(0.80, 1.10, fract(seed * 7.13));
        fadeInOut = smoothstep(0.0, 0.15, life) * (1.0 - smoothstep(0.75, 1.0, life));
    }
    else if (kind < 6.5)
    {
        // Sparks thermal curve: bright white-gold -> amber -> ember red
        sizeMul = mix(1.0, 0.28, life);
        fadeInOut = smoothstep(0.0, 0.08, life) * (1.0 - smoothstep(0.45, 1.0, life));
        colorCurve = mix(vec3(1.42, 1.30, 0.92), vec3(1.0, 0.42, 0.16), smoothstep(0.0, 0.78, life));
    }
    else
    {
        sizeMul = mix(0.55, 1.15, sin(life * 3.14159265));
        fadeInOut = smoothstep(0.0, 0.18, life) * (1.0 - smoothstep(0.72, 1.0, life));
        colorCurve = mix(vec3(1.18), vec3(0.78, 0.88, 1.05), life);
    }

    vec3 worldCenter = origin + offset;
    float camDist = length(uCamPos - worldCenter);
    float distFade = 1.0 - smoothstep(750.0, 1200.0, camDist);
    float nearFade = smoothstep(0.4, 3.2, camDist);
    float sz = baseSize * sizeMul;

    // Velocity-aligned billboard axes for sparks, ribbons/trails & fast splashes
    vec3 rightAxis = uCamRight;
    vec3 upAxis = uCamUp;
    bool alignVel = (kind < 0.5) || (kind > 5.5) || (stretchAspect > 1.15);
    if (alignVel)
    {
        vec3 nextOff = evalParticleOffset(kind, min(life + 0.02, 0.999), seed, spread, angle);
        vec3 vel = nextOff - offset;
        float vx = dot(vel, uCamRight);
        float vy = dot(vel, uCamUp);
        float vLen = length(vec2(vx, vy));
        if (vLen > 0.0005)
        {
            vec2 dir2 = vec2(vx, vy) / vLen;
            rightAxis = uCamRight * dir2.x + uCamUp * dir2.y;
            upAxis = -uCamRight * dir2.y + uCamUp * dir2.x;
        }
    }

    vec2 cornerScaled = vec2(aCorner.x * sz * stretchAspect, aCorner.y * sz / max(stretchAspect * 0.65, 1.0));
    vec3 worldPos = worldCenter + rightAxis * cornerScaled.x + upAxis * cornerScaled.y;
    fWorldPos = worldPos;

    // Smooth 2-frame SubUV flipbook crossfade from real UNiagaraSpriteRendererProperties.SubImageSize
    float totalFrames = subUv.x * subUv.y;
    float frameF = life * totalFrames;
    float frameIdx = floor(frameF);
    float frameNext = mod(frameIdx + 1.0, max(totalFrames, 1.0));
    vec2 localUv = aCorner + vec2(0.5);
    fUv = frameCornerUv(frameIdx, subUv, localUv);
    fUvNext = frameCornerUv(frameNext, subUv, localUv);
    fFrameBlend = (totalFrames > 1.5) ? smoothstep(0.0, 1.0, fract(frameF)) : 0.0;

    fColor = clamp(aInstColorKind.rgb * colorCurve, vec3(0.0), vec3(2.2));
    fAlpha = fadeInOut * distFade * nearFade;
    fCamDist = camDist;
    fKind = kind;
    fEmissiveGain = emissiveGain;
    fOpacity = opacity;

    gl_Position = vec4(worldPos, 1.0) * uView * uProjection;
}
