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
    vNearPoint = UnprojectPoint(vPos.xy, 0.0, viewInv, projInv);
    vFarPoint = UnprojectPoint(vPos.xy, 1.0, viewInv, projInv);
    // Exact far-plane depth (1.0) enables 100% Hardware Early-Z rejection behind all opaque world geometry!
    gl_Position = vec4(vPos.xy, 1.0, 1.0);
}
