#version 460 core
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uSceneTex;
uniform vec2 uInvSrcSize;
uniform float uThreshold;

void main()
{
    // 4-tap box downsample at quarter-res prevents firefly shimmer in bloom & streaks
    vec3 c0 = texture(uSceneTex, vUV + vec2(-0.5, -0.5) * uInvSrcSize).rgb;
    vec3 c1 = texture(uSceneTex, vUV + vec2( 0.5, -0.5) * uInvSrcSize).rgb;
    vec3 c2 = texture(uSceneTex, vUV + vec2(-0.5,  0.5) * uInvSrcSize).rgb;
    vec3 c3 = texture(uSceneTex, vUV + vec2( 0.5,  0.5) * uInvSrcSize).rgb;
    // Clamp extreme single-pixel specular spikes before downsampling so wide mip bloom stays silky & natural
    vec3 col = min((c0 + c1 + c2 + c3) * 0.25, vec3(6.0));

    float br = max(col.r, max(col.g, col.b));
    // Tighter soft knee keeps bright diffuse whites/pastels & anime faces crisp without neon diffuse halos
    float knee = max(uThreshold * 0.22, 0.06);
    float soft = clamp(br - uThreshold + knee, 0.0, 2.0 * knee);
    soft = (soft * soft) / max(4.0 * knee, 0.0001);
    float contrib = max(soft, br - uThreshold) / max(br, 0.0001);
    FragColor = vec4(col * max(contrib, 0.0), 1.0);
}
