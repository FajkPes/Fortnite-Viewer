#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec4 aNormal;
layout (location = 2) in vec4 aTangent;
layout (location = 3) in vec2 aTexCoord;
layout (location = 4) in float aMaterialLayer;
layout (location = 5) in vec4 aVertexColor;

out vec3 fPosition;
out vec3 fNormal;
out vec3 fTangent;
out vec2 fTexCoord;
out float fMaterialLayer;
out float fMirrorFlip;
out float fBitangentSign;
out vec4 fVertexColor;
flat out uint fDrawId;

invariant gl_Position;

uniform mat4 uView;
uniform mat4 uProjection;
uniform vec3 fCameraPosition;
uniform int uEnableTreeWpo;
uniform float uWpoMaxDist;
uniform float uWpoTime;

struct GpuMaterialData {
    uvec2 diffuse0;
    uvec2 diffuse1;
    uvec2 diffuse2;
    uvec2 diffuse3;
    uvec2 normal0;
    uvec2 normal1;
    uvec2 normal2;
    uvec2 normal3;
    uvec2 specular0;
    uvec2 specular1;
    uvec2 specular2;
    uvec2 specular3;
    uvec2 opacityMask;
    uint  flags;
    float alphaCutoff;
    vec4  baseColorTint;
    uvec2 emissive;
    uvec2 emissivePad;
    vec4  emissiveColor;
};

layout(std430, binding = 1) readonly buffer InstanceBuffer {
    mat4 uInstanceTransforms[];
};

layout(std430, binding = 2) readonly buffer MaterialBuffer {
    GpuMaterialData uMaterials[];
};

layout(std430, binding = 3) readonly buffer DrawMaterialBuffer {
    uint uDrawMaterialIds[];
};

void main()
{
    mat4 model = uInstanceTransforms[uint(gl_BaseInstance) + uint(gl_InstanceID)];
    uint drawId = uint(gl_DrawID);
    uint matIdx = uDrawMaterialIds[drawId] & 0x00FFFFFFu;
    uint mFlags = uMaterials[matIdx].flags;

    if ((mFlags & (1u << 27u)) != 0u)
    {
        // Universal UE5 Hemi-Octahedral Impostor Billboard (FramesXY x FramesXY atlas)
        vec3 worldCenter = vec3(vec4(aPosition, 1.0) * model);
        mat3 m3 = mat3(model);
        vec3 axX = vec3(m3[0].x, m3[1].x, m3[2].x);
        vec3 axY = vec3(m3[0].y, m3[1].y, m3[2].y);
        vec3 axZ = vec3(m3[0].z, m3[1].z, m3[2].z);
        float lenX = max(length(axX), 1e-5);
        float lenY = max(length(axY), 1e-5);
        float lenZ = max(length(axZ), 1e-5);
        float instScale = max(lenX, max(lenY, lenZ));

        vec3 toCam = normalize(fCameraPosition - worldCenter);
        vec3 rawRight = cross(vec3(0.0, 1.0, 0.0), toCam);
        float rLen = length(rawRight);
        vec3 bbRight = (rLen > 0.001) ? (rawRight / rLen) : vec3(1.0, 0.0, 0.0);
        vec3 bbUp = normalize(cross(toCam, bbRight));

        float impHalfSzRaw = uMaterials[matIdx].emissiveColor.w;
        float halfSz = (impHalfSzRaw > 0.1) ? (impHalfSzRaw * 0.5) : aMaterialLayer;
        vec2 qOff = (aTexCoord - 0.5) * 2.0;
        vec3 worldPos = worldCenter + bbRight * (qOff.x * halfSz * instScale) + bbUp * (qOff.y * halfSz * instScale);

        // UE5 ImpostorBaker Hemi-Octahedral view-angle atlas lookup
        vec3 localDir = normalize(vec3(dot(toCam, axX / lenX), dot(toCam, axY / lenY), dot(toCam, axZ / lenZ)));
        vec3 hemiDir = normalize(vec3(localDir.x, localDir.z, max(localDir.y, 0.001)));
        vec3 oct = hemiDir / (abs(hemiDir.x) + abs(hemiDir.y) + abs(hemiDir.z));
        vec2 octUV = vec2(oct.x + oct.y, oct.y - oct.x) * 0.5 + 0.5;
        float frames = max(abs(uMaterials[matIdx].baseColorTint.w), 1.0);
        vec2 gridCell = clamp(floor(octUV * (frames - 1.0) + 0.5), vec2(0.0), vec2(frames - 1.0));
        vec2 tileUV = (gridCell + vec2(aTexCoord.x, 1.0 - aTexCoord.y)) / frames;

        fMirrorFlip = 1.0;
        fBitangentSign = 1.0;
        fDrawId = drawId;
        fPosition = worldPos;
        fNormal = toCam;
        fTangent = bbRight;
        fTexCoord = tileUV;
        fMaterialLayer = 0.0;
        fVertexColor = vec4(bbUp * 0.5 + 0.5, 1.0);
        gl_Position = vec4(worldPos, 1.0) * uView * uProjection;
        return;
    }

    vec4 finalPos = vec4(aPosition, 1.0);
    mat3 m3 = mat3(model);
    vec3 c0 = cross(m3[1], m3[2]);
    vec3 c1 = cross(m3[2], m3[0]);
    vec3 c2 = cross(m3[0], m3[1]);
    float det = dot(m3[0], c0);
    float sgn = (det < 0.0) ? -1.0 : 1.0;
    mat3 normalMat = mat3(c0, c1, c2) * sgn;

    // Keep fMirrorFlip purely as matrix determinant sign for gl_FrontFacing face-winding flip;
    // keep TangentZ.W handedness separate in fBitangentSign so mirrored UVs NEVER invert N = -N!
    float tanSign = (aNormal.w < 0.0) ? -1.0 : 1.0;
    vec3 transformedNormal = normalize(aNormal.xyz * normalMat);
    vec3 transformedTangent = normalize(aTangent.xyz * m3);

    fMirrorFlip = sgn;
    fBitangentSign = sgn * tanSign;
    fDrawId = drawId;
    fVertexColor = aVertexColor;

    vec4 worldPos4 = finalPos * model;
    if (uEnableTreeWpo != 0 && (uMaterials[matIdx].emissivePad.y & (1u << 24u)) != 0u)
    {
        float dist = length(worldPos4.xyz - fCameraPosition);
        if (dist < uWpoMaxDist)
        {
            float fade = 1.0 - smoothstep(uWpoMaxDist * 0.72, uWpoMaxDist, dist);
            float canopyW = smoothstep(0.45, 3.20, aPosition.y) * fade;
            if (canopyW > 0.0001)
            {
                float ph = uWpoTime * 1.45 + worldPos4.x * 0.22 + worldPos4.z * 0.19;
                float gust = sin(ph) * 0.65 + sin(ph * 2.15 + worldPos4.y * 0.35) * 0.35;
                float flutter = sin(uWpoTime * 3.4 + worldPos4.x * 1.3 + worldPos4.z * 1.1 + worldPos4.y * 0.9) * 0.032;
                float amp = (0.14 * gust + flutter) * canopyW;
                worldPos4.xyz += vec3(amp, -abs(amp) * 0.15, amp * 0.62);
            }
        }
    }

    fPosition = worldPos4.xyz;
    fNormal = transformedNormal;
    fTangent = transformedTangent;
    fTexCoord = aTexCoord;
    fMaterialLayer = aMaterialLayer;

    gl_Position = worldPos4 * uView * uProjection;
}
