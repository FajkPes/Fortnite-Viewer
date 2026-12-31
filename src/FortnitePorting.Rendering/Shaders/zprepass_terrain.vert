#version 460 core
layout (location = 0) in vec3 aPosition;
layout (location = 5) in vec4 aMorphDelta;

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
    gl_Position = finalPos * uTransform * uView * uProjection;
}
