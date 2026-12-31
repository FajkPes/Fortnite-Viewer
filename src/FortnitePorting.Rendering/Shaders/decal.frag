#version 460 core

out vec4 FragColor;

uniform mat4 uInvViewProj;
uniform mat4 uInvModel;
uniform vec2 uViewportSize;
uniform sampler2D uSceneDepthTex;
uniform sampler2D uDiffuseTex;
uniform sampler2D uOpacityTex;
uniform vec3 uTint;
uniform int uHasDiffuse;
uniform int uHasOpacity;
uniform int uOpacityChannel;
uniform int uIsAdditive;
uniform float uLightIntensity;
uniform int uUnlitMode;
uniform int uHdrActive;

void main()
{
    vec2 screenUv = clamp(gl_FragCoord.xy / max(uViewportSize, vec2(1.0)), vec2(0.001), vec2(0.999));
    float rawDepth = texture(uSceneDepthTex, screenUv).r;
    if (rawDepth >= 0.999999) discard;

    vec4 clipPos = vec4(screenUv * 2.0 - 1.0, rawDepth * 2.0 - 1.0, 1.0);
    vec4 worldH = clipPos * uInvViewProj;
    if (abs(worldH.w) < 1e-6) discard;
    vec3 worldPos = worldH.xyz / worldH.w;

    vec3 localPos = (vec4(worldPos, 1.0) * uInvModel).xyz;
    vec3 aLocal = abs(localPos);
    if (aLocal.x > 1.0 || aLocal.y > 1.0 || aLocal.z > 1.0) discard;

    // UE5 UDecalComponent projects along local X; UV spans the orthogonal YZ face.
    vec2 uv = vec2(localPos.z * 0.5 + 0.5, 1.0 - (localPos.y * 0.5 + 0.5));
    float depthFade = 1.0 - smoothstep(0.62, 1.0, aLocal.x);
    float edgeFade = (1.0 - smoothstep(0.90, 1.0, aLocal.y)) * (1.0 - smoothstep(0.90, 1.0, aLocal.z));

    vec4 diffSample = (uHasDiffuse != 0) ? texture(uDiffuseTex, uv) : vec4(1.0);
    vec3 col = clamp(diffSample.rgb * uTint, vec3(0.0), vec3(1.5));
    float alpha = (uHasDiffuse != 0) ? diffSample.a : 1.0;

    if (uHasOpacity != 0)
    {
        vec4 opS = texture(uOpacityTex, uv);
        float opVal = (uOpacityChannel == 1) ? opS.g : (uOpacityChannel == 2) ? opS.b : (uOpacityChannel == 3) ? opS.a : opS.r;
        alpha = (uHasDiffuse != 0) ? min(alpha, opVal) : opVal;
    }
    else if (uIsAdditive != 0)
    {
        alpha = max(alpha, dot(col, vec3(0.299, 0.587, 0.114)));
    }

    alpha = clamp(alpha * depthFade * edgeFade, 0.0, 0.96);
    if (alpha < 0.02) discard;

    if (uUnlitMode == 0 && uIsAdditive == 0)
        col *= clamp(0.86 * max(uLightIntensity, 0.25), 0.25, 1.25);

    if (uHdrActive != 0)
        col = pow(clamp(col, vec3(0.0), vec3(2.5)), vec3(2.2));

    FragColor = vec4(col, alpha);
}
