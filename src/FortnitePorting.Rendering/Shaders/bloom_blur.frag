#version 460 core
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uSrcTex;
uniform vec2 uStep;
uniform int uMode; // 0 = 9-tap separable Gaussian, 1 = glare streaks, 2 = Dual-Kawase downsample, 3 = 9-tap tent upsample

void main()
{
    if (uMode == 2)
    {
        // Dual-Kawase 5-tap downsample (wide, silky, zero ringing across mip levels)
        vec3 sum = texture(uSrcTex, vUV).rgb * 0.25;
        sum += texture(uSrcTex, clamp(vUV + vec2(-1.0, -1.0) * uStep, vec2(0.001), vec2(0.999))).rgb * 0.1875;
        sum += texture(uSrcTex, clamp(vUV + vec2( 1.0, -1.0) * uStep, vec2(0.001), vec2(0.999))).rgb * 0.1875;
        sum += texture(uSrcTex, clamp(vUV + vec2(-1.0,  1.0) * uStep, vec2(0.001), vec2(0.999))).rgb * 0.1875;
        sum += texture(uSrcTex, clamp(vUV + vec2( 1.0,  1.0) * uStep, vec2(0.001), vec2(0.999))).rgb * 0.1875;
        FragColor = vec4(sum, 1.0);
        return;
    }

    if (uMode == 3)
    {
        // 9-tap tent filter upsample (UE5/COD-style circular soft luminous bloom wrap)
        vec2 s = uStep;
        vec3 acc = texture(uSrcTex, clamp(vUV + vec2(-s.x, -s.y), vec2(0.001), vec2(0.999))).rgb * 1.0;
        acc += texture(uSrcTex, clamp(vUV + vec2( 0.0, -s.y), vec2(0.001), vec2(0.999))).rgb * 2.0;
        acc += texture(uSrcTex, clamp(vUV + vec2( s.x, -s.y), vec2(0.001), vec2(0.999))).rgb * 1.0;
        acc += texture(uSrcTex, clamp(vUV + vec2(-s.x,  0.0), vec2(0.001), vec2(0.999))).rgb * 2.0;
        acc += texture(uSrcTex, clamp(vUV,                    vec2(0.001), vec2(0.999))).rgb * 4.0;
        acc += texture(uSrcTex, clamp(vUV + vec2( s.x,  0.0), vec2(0.001), vec2(0.999))).rgb * 2.0;
        acc += texture(uSrcTex, clamp(vUV + vec2(-s.x,  s.y), vec2(0.001), vec2(0.999))).rgb * 1.0;
        acc += texture(uSrcTex, clamp(vUV + vec2( 0.0,  s.y), vec2(0.001), vec2(0.999))).rgb * 2.0;
        acc += texture(uSrcTex, clamp(vUV + vec2( s.x,  s.y), vec2(0.001), vec2(0.999))).rgb * 1.0;
        FragColor = vec4(acc * (0.55 / 16.0), 1.0);
        return;
    }

    if (uMode == 1)
    {
        // Crisp cinematic anamorphic lens glare streaks (13-tap exponential falloff with subtle warm/cool prism shift)
        vec3 sum = texture(uSrcTex, vUV).rgb * 0.22;
        float w = 0.16;
        for (int i = 1; i <= 6; i++)
        {
            vec2 off = uStep * float(i) * 2.4;
            vec3 sL = texture(uSrcTex, clamp(vUV - off, vec2(0.001), vec2(0.999))).rgb;
            vec3 sR = texture(uSrcTex, clamp(vUV + off, vec2(0.001), vec2(0.999))).rgb;
            vec3 tint = mix(vec3(1.00, 0.98, 0.95), vec3(0.76, 0.90, 1.08), float(i) / 6.0);
            sum += (sL + sR) * w * tint;
            w *= 0.72;
        }
        FragColor = vec4(sum, 1.0);
        return;
    }

    // 9-tap separable Gaussian kernel (bilinear-optimized offsets)
    vec3 acc = texture(uSrcTex, vUV).rgb * 0.227027;
    acc += (texture(uSrcTex, clamp(vUV + uStep * 1.384615, vec2(0.001), vec2(0.999))).rgb
          + texture(uSrcTex, clamp(vUV - uStep * 1.384615, vec2(0.001), vec2(0.999))).rgb) * 0.316216;
    acc += (texture(uSrcTex, clamp(vUV + uStep * 3.230769, vec2(0.001), vec2(0.999))).rgb
          + texture(uSrcTex, clamp(vUV - uStep * 3.230769, vec2(0.001), vec2(0.999))).rgb) * 0.070270;
    FragColor = vec4(acc, 1.0);
}
