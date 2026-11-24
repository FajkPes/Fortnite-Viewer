#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec3 aTangent;
layout (location = 3) in vec2 aTexCoord;
layout (location = 4) in vec4 aColor;

out vec3 fPosition;
out vec3 fNormal;
out vec2 fTexCoord;
out vec4 fColor;
out vec3 fBiomeWeights;

invariant gl_Position;

uniform mat4 uTransform;
uniform mat4 uView;
uniform mat4 uProjection;

void main()
{
    vec4 finalPos = vec4(aPosition, 1.0);
    // Terrain tiles use uniform/identity rotation; avoid 3.35M per-vertex 4x4 matrix inversions every frame!
    vec3 transformedNormal = normalize(aNormal * mat3(uTransform));

    fPosition = vec3(finalPos * uTransform);
    fNormal = transformedNormal;
    fTexCoord = aTexCoord;
    fColor = aColor;
    fBiomeWeights = aTangent;

    gl_Position = finalPos * uTransform * uView * uProjection;
}
