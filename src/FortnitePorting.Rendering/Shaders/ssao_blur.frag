#version 460 core
in vec2 vUV;
out float FragAo;

uniform sampler2D uAoTex;
uniform sampler2D uDepthTex;
uniform vec2 uStepUv;
uniform vec2 uNearFar;

// 7-tap separable depth-bilateral Gaussian blur (22% fewer taps with identical silky smoothness!)
const float GAUSS_W[4] = float[4](0.2546, 0.2143, 0.1246, 0.0338);

float linDepth(float d, float linA, float linB)
{
    return 1.0 / max(linA - (d * 2.0 - 1.0) * linB, 1e-6);
}

void main()
{
    float dC = texture(uDepthTex, vUV).r;
    if (dC >= 0.99992)
    {
        FragAo = 0.0;
        return;
    }

    float inv2NF = 1.0 / max(2.0 * uNearFar.x * uNearFar.y, 1e-5);
    float linA = (uNearFar.y + uNearFar.x) * inv2NF;
    float linB = (uNearFar.y - uNearFar.x) * inv2NF;
    float zC = linDepth(dC, linA, linB);
    float sigmaZ = max(zC * 0.032, 0.06);

    float sum = texture(uAoTex, vUV).r * GAUSS_W[0];
    float wSum = GAUSS_W[0];

    for (int i = 1; i <= 3; i++)
    {
        vec2 off = uStepUv * (float(i) * 1.65);
        vec2 uvP = clamp(vUV + off, vec2(0.001), vec2(0.999));
        vec2 uvN = clamp(vUV - off, vec2(0.001), vec2(0.999));

        float zP = linDepth(texture(uDepthTex, uvP).r, linA, linB);
        float zN = linDepth(texture(uDepthTex, uvN).r, linA, linB);
        float wP = GAUSS_W[i] * exp(-abs(zP - zC) / sigmaZ);
        float wN = GAUSS_W[i] * exp(-abs(zN - zC) / sigmaZ);

        sum += texture(uAoTex, uvP).r * wP + texture(uAoTex, uvN).r * wN;
        wSum += wP + wN;
    }

    FragAo = sum / max(wSum, 1e-4);
}
