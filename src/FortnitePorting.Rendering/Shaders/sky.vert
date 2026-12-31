#version 460 core

layout (location = 0) in vec3 vPos;

out vec3 vNearPoint;
out vec3 vFarPoint;

uniform mat4 u_Proj;
uniform mat4 u_View;

vec3 UnprojectPoint(vec2 xy, float z, mat4 viewInv, mat4 projInv)
{
    vec4 unprojectedPoint = viewInv * projInv * vec4(xy, z, 1.0);
    return unprojectedPoint.xyz / unprojectedPoint.w;
}

void main()
{
    mat4 viewInv = inverse(u_View);
    mat4 projInv = inverse(u_Proj);
    // OpenGL NDC depth spans -1 (near) to +1 (far)
    vNearPoint = UnprojectPoint(vPos.xy, -1.0, viewInv, projInv);
    vFarPoint = UnprojectPoint(vPos.xy, 1.0, viewInv, projInv);
    // Keep strictly inside clip volume (0.999999 < 1.0) so far-plane precision never drops the sky quad!
    gl_Position = vec4(vPos.xy, 0.999999, 1.0);
}
