using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace FortnitePorting.Rendering.Renderers;

/// <summary>
/// Upgraded UE5-style 3D gizmo renderer for ERenderViewMode.LightsCameras.
/// Draws two-pass depth-aware Directional, Point, Spot (inner + outer cones), and Area/Rect lights
/// plus detailed Camera bodies, lens barrels, 16:9 frustums, and UP indicators in 2 batched draw calls.
/// Allocates zero GPU buffers until LightsCameras mode is actually enabled.
/// </summary>
public sealed class DebugGizmoRenderer
{
    private int _vao;
    private int _vbo;
    private int _program;
    private int _locVp = -1;
    private int _locAlpha = -1;
    private readonly List<float> _verts = new(8192); // interleaved x,y,z,r,g,b

    private void EnsureInit()
    {
        if (_program != 0) return;
        const string vsSrc = """
            #version 460 core
            layout(location = 0) in vec3 aPos;
            layout(location = 1) in vec3 aCol;
            out vec3 vCol;
            uniform mat4 uVP;
            void main() {
                vCol = aCol;
                gl_Position = vec4(aPos, 1.0) * uVP;
            }
            """;
        const string fsSrc = """
            #version 460 core
            in vec3 vCol;
            out vec4 FragColor;
            uniform float uAlpha;
            void main() {
                FragColor = vec4(vCol, uAlpha);
            }
            """;

        var vs = GL.CreateShader(ShaderType.VertexShader);
        GL.ShaderSource(vs, vsSrc);
        GL.CompileShader(vs);
        var fs = GL.CreateShader(ShaderType.FragmentShader);
        GL.ShaderSource(fs, fsSrc);
        GL.CompileShader(fs);
        _program = GL.CreateProgram();
        GL.AttachShader(_program, vs);
        GL.AttachShader(_program, fs);
        GL.LinkProgram(_program);
        GL.DeleteShader(vs);
        GL.DeleteShader(fs);
        _locVp = GL.GetUniformLocation(_program, "uVP");
        _locAlpha = GL.GetUniformLocation(_program, "uAlpha");

        _vao = GL.GenVertexArray();
        _vbo = GL.GenBuffer();
        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 24, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, 24, 12);
        GL.BindVertexArray(0);
    }

    private void Line(Vector3 a, Vector3 b, Vector3 c)
    {
        _verts.Add(a.X); _verts.Add(a.Y); _verts.Add(a.Z); _verts.Add(c.X); _verts.Add(c.Y); _verts.Add(c.Z);
        _verts.Add(b.X); _verts.Add(b.Y); _verts.Add(b.Z); _verts.Add(c.X); _verts.Add(c.Y); _verts.Add(c.Z);
    }

    private void BuildBasis(Vector3 forward, out Vector3 d, out Vector3 right, out Vector3 orthoUp)
    {
        d = forward.LengthSquared > 1e-6f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        var refUp = MathF.Abs(Vector3.Dot(d, Vector3.UnitY)) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
        right = Vector3.Normalize(Vector3.Cross(d, refUp));
        orthoUp = Vector3.Normalize(Vector3.Cross(right, d));
    }

    private void Circle(Vector3 center, Vector3 u, Vector3 v, float radius, int segs, Vector3 col, bool dashed = false)
    {
        var prev = center + u * radius;
        for (var i = 1; i <= segs; i++)
        {
            var a = (i / (float)segs) * MathF.Tau;
            var cur = center + (u * MathF.Cos(a) + v * MathF.Sin(a)) * radius;
            if (!dashed || (i % 2 == 1))
                Line(prev, cur, col);
            prev = cur;
        }
    }

    private void ArrowHead(Vector3 tip, Vector3 d, Vector3 right, Vector3 orthoUp, float headLen, float headRad, Vector3 col)
    {
        var baseC = tip - d * headLen;
        Circle(baseC, right, orthoUp, headRad, 8, col);
        for (var i = 0; i < 8; i++)
        {
            var a = (i / 8f) * MathF.Tau;
            Line(tip, baseC + (right * MathF.Cos(a) + orthoUp * MathF.Sin(a)) * headRad, col);
        }
    }

    private void Arrow(Vector3 origin, Vector3 dir, float len, Vector3 col)
    {
        BuildBasis(dir, out var d, out var right, out var orthoUp);
        var tip = origin + d * len;
        Line(origin, tip, col);
        ArrowHead(tip, d, right, orthoUp, len * 0.16f, len * 0.055f, col);
    }

    private void Box(Vector3 center, Vector3 right, Vector3 up, Vector3 fwd, Vector3 halfExt, Vector3 col)
    {
        var c000 = center - right * halfExt.X - up * halfExt.Y - fwd * halfExt.Z;
        var c100 = center + right * halfExt.X - up * halfExt.Y - fwd * halfExt.Z;
        var c110 = center + right * halfExt.X + up * halfExt.Y - fwd * halfExt.Z;
        var c010 = center - right * halfExt.X + up * halfExt.Y - fwd * halfExt.Z;
        var c001 = center - right * halfExt.X - up * halfExt.Y + fwd * halfExt.Z;
        var c101 = center + right * halfExt.X - up * halfExt.Y + fwd * halfExt.Z;
        var c111 = center + right * halfExt.X + up * halfExt.Y + fwd * halfExt.Z;
        var c011 = center - right * halfExt.X + up * halfExt.Y + fwd * halfExt.Z;
        Line(c000, c100, col); Line(c100, c110, col); Line(c110, c010, col); Line(c010, c000, col);
        Line(c001, c101, col); Line(c101, c111, col); Line(c111, c011, col); Line(c011, c001, col);
        Line(c000, c001, col); Line(c100, c101, col); Line(c110, c111, col); Line(c010, c011, col);
    }

    private void AddLight(DebugLightGizmo light, float distScale)
    {
        var col = light.Color;
        var dim = col * 0.55f;
        BuildBasis(light.Forward, out var d, out var right, out var orthoUp);
        var coreR = Math.Clamp(0.14f * distScale, 0.12f, 1.2f);

        if (light.Kind == "Directional")
        {
            var len = Math.Clamp(light.RangeMeters, 1.6f * distScale, 12f);
            var discR = coreR * 1.9f;
            Circle(light.Position, right, orthoUp, discR, 24, col);
            Circle(light.Position, right, orthoUp, discR * 0.65f, 16, col * 1.15f);
            // Parallel sun ray bundle + central arrowhead
            Arrow(light.Position, d, len, col);
            var off = discR * 0.72f;
            for (var i = 0; i < 4; i++)
            {
                var a = i * MathF.PI * 0.5f + MathF.PI * 0.25f;
                var p0 = light.Position + (right * MathF.Cos(a) + orthoUp * MathF.Sin(a)) * off;
                Line(p0, p0 + d * (len * 0.80f), dim);
            }
        }
        else if (light.Kind == "Spot")
        {
            var coneLen = Math.Clamp(light.RangeMeters * 0.65f, 1.1f, 5.0f);
            var outerDeg = Math.Clamp(light.OuterConeDeg, 5f, 82f);
            var innerDeg = Math.Clamp(outerDeg * 0.68f, 3f, outerDeg - 1f);
            var outerR = MathF.Tan(MathHelper.DegreesToRadians(outerDeg)) * coneLen;
            var innerR = MathF.Tan(MathHelper.DegreesToRadians(innerDeg)) * coneLen;
            var baseC = light.Position + d * coneLen;

            // Emitter housing ring + inner bright cone + outer falloff cone
            Circle(light.Position, right, orthoUp, coreR * 0.85f, 16, col);
            Circle(baseC, right, orthoUp, outerR, 32, dim, dashed: true);
            Circle(baseC, right, orthoUp, innerR, 28, col);
            for (var i = 0; i < 8; i++)
            {
                var a = (i / 8f) * MathF.Tau;
                var rim = right * MathF.Cos(a) + orthoUp * MathF.Sin(a);
                if (i % 2 == 0)
                    Line(light.Position, baseC + rim * outerR, dim);
                Line(light.Position, baseC + rim * innerR, col);
            }
            Arrow(light.Position, d, coneLen * 0.82f, Vector3.Lerp(col, Vector3.One, 0.35f));
        }
        else if (light.Kind == "Area")
        {
            var hw = Math.Max(light.WidthMeters * 0.5f, 0.25f);
            var hh = Math.Max(light.HeightMeters * 0.5f, 0.25f);
            var c0 = light.Position - right * hw - orthoUp * hh;
            var c1 = light.Position + right * hw - orthoUp * hh;
            var c2 = light.Position + right * hw + orthoUp * hh;
            var c3 = light.Position - right * hw + orthoUp * hh;
            Line(c0, c1, col); Line(c1, c2, col); Line(c2, c3, col); Line(c3, c0, col);
            // Softbox inner frame + diagonal cross + normal arrow
            var ihw = hw * 0.84f;
            var ihh = hh * 0.84f;
            var i0 = light.Position - right * ihw - orthoUp * ihh;
            var i1 = light.Position + right * ihw - orthoUp * ihh;
            var i2 = light.Position + right * ihw + orthoUp * ihh;
            var i3 = light.Position - right * ihw + orthoUp * ihh;
            Line(i0, i1, dim); Line(i1, i2, dim); Line(i2, i3, dim); Line(i3, i0, dim);
            Line(c0, c2, dim); Line(c1, c3, dim);
            Arrow(light.Position, d, Math.Clamp(Math.Max(hw, hh) * 1.35f, 0.8f, 2.4f), col);
        }
        else // Point Light: bright core rings + subtle outer attenuation sphere
        {
            Circle(light.Position, Vector3.UnitX, Vector3.UnitY, coreR * 1.4f, 24, col);
            Circle(light.Position, Vector3.UnitX, Vector3.UnitZ, coreR * 1.4f, 24, col);
            Circle(light.Position, Vector3.UnitY, Vector3.UnitZ, coreR * 1.4f, 24, col);
            var ax = coreR * 1.95f;
            var bright = Vector3.Lerp(col, Vector3.One, 0.45f);
            Line(light.Position - Vector3.UnitX * ax, light.Position + Vector3.UnitX * ax, bright);
            Line(light.Position - Vector3.UnitY * ax, light.Position + Vector3.UnitY * ax, bright);
            Line(light.Position - Vector3.UnitZ * ax, light.Position + Vector3.UnitZ * ax, bright);

            var attenR = Math.Clamp(light.RangeMeters * 0.35f, coreR * 2.4f, 4.5f);
            Circle(light.Position, Vector3.UnitX, Vector3.UnitY, attenR, 32, dim, dashed: true);
            Circle(light.Position, Vector3.UnitX, Vector3.UnitZ, attenR, 32, dim, dashed: true);
            Circle(light.Position, Vector3.UnitY, Vector3.UnitZ, attenR, 32, dim, dashed: true);
        }
    }

    private void AddCamera(DebugCameraGizmo cam, float distScale)
    {
        var col = new Vector3(0.14f, 0.94f, 1.0f);
        var dim = new Vector3(0.08f, 0.56f, 0.72f);
        BuildBasis(cam.Forward, out var d, out var right, out var orthoUp);

        // UE5-style miniature camera body + lens barrel behind optical center
        var bodyScale = Math.Clamp(0.26f * distScale, 0.16f, 0.95f);
        var bodyCenter = cam.Position - d * (bodyScale * 0.85f);
        Box(bodyCenter, right, orthoUp, d, new Vector3(bodyScale * 0.48f, bodyScale * 0.34f, bodyScale * 0.62f), col);
        var barrelCenter = cam.Position - d * (bodyScale * 0.08f);
        Circle(barrelCenter, right, orthoUp, bodyScale * 0.24f, 16, col);

        // 16:9 Frustum pyramid + center optical axis + top UP orientation triangle
        var depth = Math.Clamp(1.0f * distScale, 0.75f, 3.2f);
        var hh = MathF.Tan(MathHelper.DegreesToRadians(Math.Clamp(cam.FovDeg, 10f, 120f) * 0.5f)) * depth;
        var hw = hh * (16f / 9f);
        var fc = cam.Position + d * depth;
        var tl = fc - right * hw + orthoUp * hh;
        var tr = fc + right * hw + orthoUp * hh;
        var br = fc + right * hw - orthoUp * hh;
        var bl = fc - right * hw - orthoUp * hh;
        Line(cam.Position, tl, col); Line(cam.Position, tr, col);
        Line(cam.Position, br, col); Line(cam.Position, bl, col);
        Line(tl, tr, col); Line(tr, br, col); Line(br, bl, col); Line(bl, tl, col);
        // Subtle frustum center crosshair
        Line(fc - right * (hw * 0.15f), fc + right * (hw * 0.15f), dim);
        Line(fc - orthoUp * (hh * 0.15f), fc + orthoUp * (hh * 0.15f), dim);
        // UP indicator triangle above frustum
        var upTop = fc + orthoUp * (hh * 1.42f);
        var upCol = new Vector3(0.45f, 1.0f, 0.65f);
        Line(fc + orthoUp * (hh * 1.05f) - right * (hw * 0.35f), upTop, upCol);
        Line(fc + orthoUp * (hh * 1.05f) + right * (hw * 0.35f), upTop, upCol);
        Line(fc + orthoUp * (hh * 1.05f) - right * (hw * 0.35f), fc + orthoUp * (hh * 1.05f) + right * (hw * 0.35f), upCol);
        Arrow(cam.Position, d, depth * 1.28f, Vector3.One);
    }

    public void Render(CameraComponent camera, Vector3 sceneCenter, float sceneRadius, bool isWorldScene)
    {
        EnsureInit();
        _verts.Clear();
        var camPos = camera.WorldPosition;

        float ScaleFor(Vector3 pos) => isWorldScene
            ? Math.Clamp((pos - camPos).Length * 0.08f, 0.8f, 4.0f)
            : Math.Clamp((pos - camPos).Length * 0.14f, 0.55f, 1.9f);

        // Real extracted Blueprint / Lobby lights
        foreach (var l in Scene.DebugLights)
            AddLight(l, ScaleFor(l.Position));

        // Always show active Key Sun / Studio rig outside character/vehicle bounds (aligned 1:1 with shader.frag L_key/L_fill!)
        var rigDist = isWorldScene ? 25f : Math.Clamp(sceneRadius * 2.5f, 3.0f, 6.0f);
        var keyDir = ShadowMap.SunDirection;
        var keyPos = sceneCenter + keyDir * rigDist;
        AddLight(new DebugLightGizmo("KeySun", "Directional", keyPos, -keyDir, new Vector3(1.0f, 0.86f, 0.22f), isWorldScene ? 8f : 1.15f), ScaleFor(keyPos));
        if (!isWorldScene)
        {
            var fillDir = keyDir.X < 0f
                ? Vector3.Normalize(new Vector3(0.62f, 0.35f, -0.55f))
                : Vector3.Normalize(new Vector3(-0.62f, 0.35f, -0.55f));
            var fillPos = sceneCenter + fillDir * rigDist;
            AddLight(new DebugLightGizmo("StudioFill", "Point", fillPos, -fillDir, new Vector3(0.32f, 0.74f, 1.0f), 1.8f), ScaleFor(fillPos));
            var rimPos = sceneCenter + Vector3.Normalize(new Vector3(0f, 0.65f, -1f)) * (rigDist * 0.95f);
            AddLight(new DebugLightGizmo("StudioRim", "Spot", rimPos, Vector3.Normalize(sceneCenter - rimPos), new Vector3(0.95f, 0.34f, 0.92f), 2.2f, 34f), ScaleFor(rimPos));
        }

        foreach (var c in Scene.DebugCameras)
        {
            // Skip drawing a camera frustum directly on top of the active viewer lens (visible once you orbit away!).
            if ((c.Position - camPos).LengthSquared < 0.25f) continue;
            AddCamera(c, ScaleFor(c.Position));
        }

        if (_verts.Count == 0) return;

        var vp = camera.ViewMatrix() * camera.ProjectionMatrix();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        unsafe
        {
            fixed (float* ptr = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_verts))
            {
                GL.BufferData(BufferTarget.ArrayBuffer, _verts.Count * sizeof(float), (IntPtr)ptr, BufferUsage.DynamicDraw);
            }
        }

        var vertCount = _verts.Count / 6;
        GL.UseProgram(_program);
        GL.UniformMatrix4f(_locVp, 1, true, ref vp);
        GL.BindVertexArray(_vao);

        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

        // Pass 1: subtle occluded X-ray lines behind geometry
        GL.Disable(EnableCap.DepthTest);
        GL.LineWidth(1.25f);
        GL.Uniform1f(_locAlpha, 0.28f);
        GL.DrawArrays(PrimitiveType.Lines, 0, vertCount);

        // Pass 2: crisp foreground gizmo lines
        GL.Enable(EnableCap.DepthTest);
        GL.LineWidth(2.2f);
        GL.Uniform1f(_locAlpha, 0.96f);
        GL.DrawArrays(PrimitiveType.Lines, 0, vertCount);

        GL.BindVertexArray(0);
        GL.LineWidth(1.0f);
        GL.Disable(EnableCap.Blend);
    }

    public void RenderCollisions(CameraComponent camera, bool isWorldScene)
    {
        EnsureInit();
        _verts.Clear();
        var camPos = camera.WorldPosition;

        // 1. Cyan wireframe spheres for active DynamicBoneSolver body/head/arm/chest colliders
        var bodyCol = new Vector3(0.10f, 0.96f, 1.0f);
        foreach (var (center, radius) in Scene.ActiveDebugBodyColliders)
        {
            var r = Math.Clamp(radius, 0.02f, 2.0f);
            Circle(center, Vector3.UnitX, Vector3.UnitY, r, 18, bodyCol);
            Circle(center, Vector3.UnitX, Vector3.UnitZ, r, 18, bodyCol);
            Circle(center, Vector3.UnitY, Vector3.UnitZ, r, 18, bodyCol);
        }

        // 2. Amber wireframe OBBs for FoliageOcclusionGrid (nearest buildings/sidewalks/floors blocking grass)
        if (Scene.ActiveGrassOcclusionGrid is { } occGrid)
        {
            var obbList = new List<(Matrix4 World, Vector3 LocalMin, Vector3 LocalMax)>(128);
            occGrid.CollectDebugBoxesNear(camPos, isWorldScene ? 180f : 35f, 260, obbList);
            var obbCol = new Vector3(1.0f, 0.62f, 0.12f);
            foreach (var (wMat, lMin, lMax) in obbList)
            {
                var p000 = (new Vector4(lMin.X, lMin.Y, lMin.Z, 1f) * wMat).Xyz;
                var p100 = (new Vector4(lMax.X, lMin.Y, lMin.Z, 1f) * wMat).Xyz;
                var p110 = (new Vector4(lMax.X, lMax.Y, lMin.Z, 1f) * wMat).Xyz;
                var p010 = (new Vector4(lMin.X, lMax.Y, lMin.Z, 1f) * wMat).Xyz;
                var p001 = (new Vector4(lMin.X, lMin.Y, lMax.Z, 1f) * wMat).Xyz;
                var p101 = (new Vector4(lMax.X, lMin.Y, lMax.Z, 1f) * wMat).Xyz;
                var p111 = (new Vector4(lMax.X, lMax.Y, lMax.Z, 1f) * wMat).Xyz;
                var p011 = (new Vector4(lMin.X, lMax.Y, lMax.Z, 1f) * wMat).Xyz;
                Line(p000, p100, obbCol); Line(p100, p110, obbCol); Line(p110, p010, obbCol); Line(p010, p000, obbCol);
                Line(p001, p101, obbCol); Line(p101, p111, obbCol); Line(p111, p011, obbCol); Line(p011, p001, obbCol);
                Line(p000, p001, obbCol); Line(p100, p101, obbCol); Line(p110, p111, obbCol); Line(p010, p011, obbCol);
            }
        }

        // 3. Blue water-grass exclusion plane grid around camera (waterY + 0.42m threshold)
        if (isWorldScene && Scene.CurrentRenderSettings.ShowWater)
        {
            var wy = Scene.CurrentRenderSettings.WaterLevel + 0.42f;
            var gx0 = MathF.Floor(camPos.X / 10f) * 10f - 80f;
            var gz0 = MathF.Floor(camPos.Z / 10f) * 10f - 80f;
            var watCol = new Vector3(0.20f, 0.56f, 1.0f);
            for (var i = 0; i <= 16; i++)
            {
                var off = i * 10f;
                Line(new Vector3(gx0 + off, wy, gz0), new Vector3(gx0 + off, wy, gz0 + 160f), watCol);
                Line(new Vector3(gx0, wy, gz0 + off), new Vector3(gx0 + 160f, wy, gz0 + off), watCol);
            }
        }

        if (_verts.Count == 0) return;
        var vp = camera.ViewMatrix() * camera.ProjectionMatrix();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        unsafe
        {
            fixed (float* ptr = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_verts))
            {
                GL.BufferData(BufferTarget.ArrayBuffer, _verts.Count * sizeof(float), (IntPtr)ptr, BufferUsage.DynamicDraw);
            }
        }
        var vertCount = _verts.Count / 6;
        GL.UseProgram(_program);
        GL.UniformMatrix4f(_locVp, 1, true, ref vp);
        GL.BindVertexArray(_vao);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.Disable(EnableCap.DepthTest);
        GL.LineWidth(1.1f);
        GL.Uniform1f(_locAlpha, 0.25f);
        GL.DrawArrays(PrimitiveType.Lines, 0, vertCount);
        GL.Enable(EnableCap.DepthTest);
        GL.LineWidth(2.0f);
        GL.Uniform1f(_locAlpha, 0.88f);
        GL.DrawArrays(PrimitiveType.Lines, 0, vertCount);
        GL.BindVertexArray(0);
        GL.LineWidth(1.0f);
        GL.Disable(EnableCap.Blend);
    }

    public void Dispose()
    {
        if (_vao != 0) { GL.DeleteVertexArray(_vao); _vao = 0; }
        if (_vbo != 0) { GL.DeleteBuffer(_vbo); _vbo = 0; }
        if (_program != 0) { GL.DeleteProgram(_program); _program = 0; }
    }
}
