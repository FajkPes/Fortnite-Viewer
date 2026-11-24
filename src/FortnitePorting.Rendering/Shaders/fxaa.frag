#version 460 core
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uSceneTex;
uniform sampler2D uDepthTex;
uniform vec2 uInvScreenSize;
uniform int uOverdrawMode;
uniform int uCelShading;

float luma(vec3 c)
{
    return dot(c, vec3(0.299, 0.587, 0.114));
}

void main()
{
    vec3 rgbM  = texture(uSceneTex, vUV).rgb;
    if (uOverdrawMode != 0)
    {
        float hits = rgbM.r * 16.0;
        vec3 col;
        if (hits < 0.4)
            col = vec3(0.05, 0.06, 0.09);
        else if (hits < 1.5)
            col = vec3(0.10, 0.72, 0.24);
        else if (hits < 2.5)
            col = vec3(0.92, 0.86, 0.14);
        else if (hits < 3.5)
            col = vec3(0.98, 0.46, 0.08);
        else
            col = mix(vec3(0.95, 0.12, 0.10), vec3(1.0, 0.85, 0.85), clamp((hits - 4.0) * 0.16, 0.0, 1.0));
        FragColor = vec4(col, 1.0);
        return;
    }
    vec3 rgbNW = texture(uSceneTex, vUV + vec2(-1.0, -1.0) * uInvScreenSize).rgb;
    vec3 rgbNE = texture(uSceneTex, vUV + vec2( 1.0, -1.0) * uInvScreenSize).rgb;
    vec3 rgbSW = texture(uSceneTex, vUV + vec2(-1.0,  1.0) * uInvScreenSize).rgb;
    vec3 rgbSE = texture(uSceneTex, vUV + vec2( 1.0,  1.0) * uInvScreenSize).rgb;

    float lumaM  = luma(rgbM);
    float lumaNW = luma(rgbNW);
    float lumaNE = luma(rgbNE);
    float lumaSW = luma(rgbSW);
    float lumaSE = luma(rgbSE);

    float lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
    float lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
    float lumaRange = lumaMax - lumaMin;

    // Early-out for flat/low-contrast pixels so textures stay razor-sharp
    vec3 finalRgb;
    if (lumaRange < max(0.035, lumaMax * 0.125))
    {
        finalRgb = rgbM;
    }
    else
    {
        vec2 dir;
        dir.x = -((lumaNW + lumaNE) - (lumaSW + lumaSE));
        dir.y =  ((lumaNW + lumaSW) - (lumaNE + lumaSE));

        float dirReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.03125, 0.0078125);
        float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
        dir = clamp(dir * rcpDirMin, vec2(-8.0), vec2(8.0)) * uInvScreenSize;

        vec3 rgbA = 0.5 * (
            texture(uSceneTex, vUV + dir * (1.0 / 3.0 - 0.5)).rgb +
            texture(uSceneTex, vUV + dir * (2.0 / 3.0 - 0.5)).rgb);

        vec3 rgbB = rgbA * 0.5 + 0.25 * (
            texture(uSceneTex, vUV + dir * -0.5).rgb +
            texture(uSceneTex, vUV + dir *  0.5).rgb);

        float lumaB = luma(rgbB);
        finalRgb = (lumaB < lumaMin || lumaB > lumaMax) ? rgbA : rgbB;
    }

    if (uCelShading != 0)
    {
        // Fast scale-invariant depth silhouette ink outline + subtle strong-color edge accent
        float dC = texture(uDepthTex, vUV).r;
        if (dC < 0.9999)
        {
            float dL = texture(uDepthTex, vUV + vec2(-1.0,  0.0) * uInvScreenSize).r;
            float dR = texture(uDepthTex, vUV + vec2( 1.0,  0.0) * uInvScreenSize).r;
            float dU = texture(uDepthTex, vUV + vec2( 0.0, -1.0) * uInvScreenSize).r;
            float dD = texture(uDepthTex, vUV + vec2( 0.0,  1.0) * uInvScreenSize).r;
            float invOneMinusD = 1.0 / max(1.0 - dC, 0.00025);
            float maxRelJump = max(max(dL - dC, dR - dC), max(dU - dC, dD - dC)) * invOneMinusD;
            float distFade = smoothstep(0.0006, 0.0045, 1.0 - dC);
            float depthEdge = smoothstep(0.18, 0.42, maxRelJump) * distFade;

            // Major color boundary ink (ignores tiny texture noise, catches architectural trim/roof silhouettes)
            vec3 cDiff1 = abs(rgbNW - rgbSE);
            vec3 cDiff2 = abs(rgbNE - rgbSW);
            float colorJump = max(length(cDiff1), length(cDiff2));
            float colorEdge = smoothstep(0.32, 0.62, colorJump) * 0.42 * distFade;

            float ink = clamp(max(depthEdge * 0.72, colorEdge), 0.0, 0.78);
            vec3 inkCol = finalRgb * 0.16;
            finalRgb = mix(finalRgb, inkCol, ink);
        }
    }

    FragColor = vec4(finalRgb, 1.0);
}
