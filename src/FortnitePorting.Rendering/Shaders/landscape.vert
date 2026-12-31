#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec4 aTangent;
layout (location = 3) in vec2 aTexCoord;
layout (location = 4) in vec4 aColor;
layout (location = 5) in vec4 aMorphDelta;
layout (location = 6) in vec4 aBiomeMeta;

out vec3 fPosition;
out vec3 fNormal;
out vec2 fTexCoord;
out vec4 fColor;
out vec4 fBiomeWeights;
out vec4 fBiomeMeta;

invariant gl_Position;

uniform mat4 uTransform;
uniform mat4 uView;
uniform mat4 uProjection;
uniform int uTerrainLodLevel;
uniform float uTerrainMorphFactor;

void main()
{
    float morphY = (uTerrainLodLevel == 0) ? aMorphDelta.x
                 : (uTerrainLodLevel == 1) ? aMorphDelta.y
                 : (uTerrainLodLevel == 2) ? aMorphDelta.z
                 : (uTerrainLodLevel == 3) ? aMorphDelta.w
                 : 0.0;
    vec4 finalPos = vec4(aPosition.x, aPosition.y + morphY * uTerrainMorphFactor, aPosition.z, 1.0);
    // Terrain tiles use uniform/identity rotation; avoid 3.35M per-vertex 4x4 matrix inversions every frame!
    vec3 transformedNormal = normalize(aNormal * mat3(uTransform));

    fPosition = vec3(finalPos * uTransform);
    fNormal = transformedNormal;
    fTexCoord = aTexCoord;
    fColor = aColor;
    fBiomeWeights = aTangent;
    fBiomeMeta = aBiomeMeta;

    gl_Position = finalPos * uTransform * uView * uProjection;
}
