#version 460 core
out vec4 FragColor;

in vec3 fPosition;
in vec3 fNormal;
flat in vec3 fWaterTint;

uniform vec3 fCameraPosition;
uniform mat4 uViewProj;
uniform float uLightIntensity;
uniform float uWaterTime;
uniform int uIsWorldScene;
uniform int uEnableSkyClouds;
uniform float uCloudDensity;
uniform int uEnableSsr;
uniform int uHasSsr;
uniform vec2 uViewportSize;
uniform vec2 uNearFar;
uniform sampler2D uSceneColorTex;
uniform sampler2D uSceneDepthTex;
uniform int uHasWaterFoam;
uniform sampler2D uWaterFoamTex;
uniform int uHasWaterNormal;
uniform sampler2D uWaterNormalTex;
uniform int uUseTextures;
uniform int uViewMode;
uniform float uFogDensity;
uniform vec3 uFogColor;

#include "common_aces.glsl"
#include "common_atmosphere.glsl"
#include "common_static_water.glsl"

void main()
{
    bool texturesOn = (uUseTextures != 0) && (uViewMode != 2);
    float camDist = length(fCameraPosition - fPosition);
    FragColor = evaluateStaticWaterSurface(fPosition, fNormal, fWaterTint, camDist, texturesOn);
}
