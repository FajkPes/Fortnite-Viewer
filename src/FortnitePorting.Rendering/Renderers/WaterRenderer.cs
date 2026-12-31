using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;

namespace FortnitePorting.Rendering.Renderers;

public class WaterRenderer : MeshRenderer
{
    private float _time;
    private readonly bool _isLocalWaterBody;
    private readonly bool _isCookedOceanMesh;
    private readonly bool _isOuterHorizonRing;
    private readonly float _baseWaterY;
    public int WaterLodTier { get; set; }
    public bool IsSlurpWater { get; set; }

    public bool TryReadWaterGeometry(out float[] vertices, out uint[] indices)
    {
        if (PendingMegaVerts is { Length: > 0 } pv && PendingMegaIndices is { Length: > 0 } pi)
        {
            vertices = pv;
            indices = pi;
            return true;
        }
        return TryReadBackBuffers(out vertices, out indices);
    }

    // Lightweight world-space surface mesh copy for exact inland lake/river/pool underwater detection
    private Vector3[]? _localSurfVerts;
    private uint[]? _localSurfIndices;
    private Vector3[]? _worldSurfVerts;
    private Vector3 _worldSurfMin;
    private Vector3 _worldSurfMax;
    private Matrix4 _worldSurfCachedMat;
    private bool _worldSurfReady;

    private static bool _passActive;
    private static Matrix4 _passView;
    private static Matrix4 _passProj;
    private static Matrix4 _passViewProj;
    private static bool _passHasSsr;
    private static bool _passHasWaterNorm;
    private static bool _passHasWaterFoam;
    private static float _passTime;
    private static int _passLastLodTier = -1;
    private static int _passLastSlurp = -1;
    private static bool _passLastDepthMask;

    // Raw geometry retained briefly until MeshRenderSystem packs all WaterRenderer bodies into 1 MultiDrawElements VAO.
    internal float[]? PendingMegaVerts { get; private set; }
    internal uint[]? PendingMegaIndices { get; private set; }
    internal int MegaBaseVertex { get; set; }
    internal int MegaFirstIndex { get; set; }
    internal int MegaIndexCount { get; set; }
    internal bool IsInMegaBuffer { get; set; }

    internal void ReleasePendingMegaData()
    {
        PendingMegaVerts = null;
        PendingMegaIndices = null;
    }

    public WaterRenderer(float[] vertices, uint[] indices, FBox bounds, bool isLocalWaterBody = true, bool isCookedOceanMesh = false, float baseWaterY = -0.46f, bool isOuterHorizonRing = false)
        : base(ShaderProgram.GetOrCreate("water"))
    {
        _isLocalWaterBody = isLocalWaterBody;
        _isCookedOceanMesh = isCookedOceanMesh;
        _isOuterHorizonRing = isOuterHorizonRing;
        _baseWaterY = baseWaterY;
        WaterLodTier = isOuterHorizonRing ? 3 : (isCookedOceanMesh ? 1 : 0);
        Vertices = vertices;
        Indices = indices;
        BoundingBox = bounds;
    }

    public WaterRenderer(float minX, float maxX, float minZ, float maxZ, float waterY)
        : base(ShaderProgram.GetOrCreate("water"))
    {
        _isLocalWaterBody = false;
        // Flat water shader (water.vert has zero vertex displacement): a coarse 24x24 grid (1,152 tris vs 32,768!)
        // preserves rock-solid perspective interpolation with 28x fewer triangles!
        const int gridDivs = 24;
        const int vertsPerSide = gridDivs + 1;
        var verts = new float[vertsPerSide * vertsPerSide * 3];
        var indices = new uint[gridDivs * gridDivs * 6];

        var stepX = (maxX - minX) / gridDivs;
        var stepZ = (maxZ - minZ) / gridDivs;
        var vDst = 0;
        for (var iz = 0; iz <= gridDivs; iz++)
        {
            var z = minZ + iz * stepZ;
            for (var ix = 0; ix <= gridDivs; ix++)
            {
                verts[vDst++] = minX + ix * stepX;
                verts[vDst++] = 0f;
                verts[vDst++] = z;
            }
        }

        var iDst = 0;
        for (var iz = 0; iz < gridDivs; iz++)
        {
            var row0 = (uint)(iz * vertsPerSide);
            var row1 = (uint)((iz + 1) * vertsPerSide);
            for (var ix = 0; ix < gridDivs; ix++)
            {
                var i00 = row0 + (uint)ix;
                var i10 = i00 + 1;
                var i01 = row1 + (uint)ix;
                var i11 = i01 + 1;

                indices[iDst++] = i00;
                indices[iDst++] = i10;
                indices[iDst++] = i11;
                indices[iDst++] = i00;
                indices[iDst++] = i11;
                indices[iDst++] = i01;
            }
        }

        Vertices = verts;
        Indices = indices;
        BoundingBox = new FBox(new FVector(minX * 100f, minZ * 100f, waterY * 100f),
            new FVector(maxX * 100f, maxZ * 100f, waterY * 100f));
    }

    protected override void BuildMesh()
    {
        if (Vertices.Length >= 9 && Indices.Length >= 3)
        {
            var vCopy = new float[Vertices.Length];
            Array.Copy(Vertices, vCopy, Vertices.Length);
            var iCopy = new uint[Indices.Length];
            Array.Copy(Indices, iCopy, Indices.Length);
            PendingMegaVerts = vCopy;
            PendingMegaIndices = iCopy;
        }
        if (_isLocalWaterBody && Vertices.Length >= 9 && Indices.Length >= 3)
        {
            var vCount = Vertices.Length / 3;
            var lv = new Vector3[vCount];
            for (var i = 0; i < vCount; i++)
                lv[i] = new Vector3(Vertices[i * 3], Vertices[i * 3 + 1], Vertices[i * 3 + 2]);
            var li = new uint[Indices.Length];
            Array.Copy(Indices, li, Indices.Length);
            _localSurfVerts = lv;
            _localSurfIndices = li;
            _worldSurfReady = false;
        }
        RegisterAttribute("Position", 3, VertexAttribPointerType.Float);
        base.BuildMesh();
    }

    public override void Destroy()
    {
        _localSurfVerts = null;
        _localSurfIndices = null;
        _worldSurfVerts = null;
        _worldSurfReady = false;
        PendingMegaVerts = null;
        PendingMegaIndices = null;
        IsInMegaBuffer = false;
        base.Destroy();
    }

    /// <summary>
    /// Tests whether a world-space camera position lies beneath this local water surface (river, lake, pool, Slurp river)
    /// using an exact XZ AABB reject + 2D barycentric triangle height interpolation (0 allocs, &lt;0.01 ms).
    /// </summary>
    public bool TrySampleSurfaceY(Vector3 camPos, out float surfaceY)
    {
        surfaceY = float.MinValue;
        if (!_isLocalWaterBody || _localSurfVerts is null || _localSurfIndices is null || Component is null)
            return false;

        var mat = Component.WorldMatrix;
        if (!_worldSurfReady || _worldSurfVerts is null || mat != _worldSurfCachedMat)
        {
            var n = _localSurfVerts.Length;
            var wv = (_worldSurfVerts is not null && _worldSurfVerts.Length == n) ? _worldSurfVerts : new Vector3[n];
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var i = 0; i < n; i++)
            {
                var p = Vector3.TransformPosition(_localSurfVerts[i], mat);
                wv[i] = p;
                if (p.X < min.X) min.X = p.X; if (p.X > max.X) max.X = p.X;
                if (p.Y < min.Y) min.Y = p.Y; if (p.Y > max.Y) max.Y = p.Y;
                if (p.Z < min.Z) min.Z = p.Z; if (p.Z > max.Z) max.Z = p.Z;
            }
            _worldSurfVerts = wv;
            _worldSurfMin = min;
            _worldSurfMax = max;
            _worldSurfCachedMat = mat;
            _worldSurfReady = true;
        }

        // Fast O(1) bounding rejection (camera above max water height, outside XZ footprint, or deep below river bed)
        if (camPos.X < _worldSurfMin.X - 0.25f || camPos.X > _worldSurfMax.X + 0.25f
            || camPos.Z < _worldSurfMin.Z - 0.25f || camPos.Z > _worldSurfMax.Z + 0.25f
            || camPos.Y >= _worldSurfMax.Y - 0.02f
            || camPos.Y < _worldSurfMin.Y - 45.0f)
            return false;

        var verts = _worldSurfVerts;
        var idx = _localSurfIndices;
        var bestAbove = float.MaxValue;
        var found = false;
        var px = camPos.X;
        var pz = camPos.Z;

        for (var i = 0; i + 2 < idx.Length; i += 3)
        {
            var a = verts[idx[i]];
            var b = verts[idx[i + 1]];
            var c = verts[idx[i + 2]];

            // Quick triangle XZ AABB reject
            var triMinX = MathF.Min(a.X, MathF.Min(b.X, c.X));
            if (px < triMinX - 0.02f) continue;
            var triMaxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
            if (px > triMaxX + 0.02f) continue;
            var triMinZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z));
            if (pz < triMinZ - 0.02f) continue;
            var triMaxZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            if (pz > triMaxZ + 0.02f) continue;

            var v0x = c.X - a.X; var v0z = c.Z - a.Z;
            var v1x = b.X - a.X; var v1z = b.Z - a.Z;
            var denom = v0x * v1z - v1x * v0z;
            if (MathF.Abs(denom) < 1e-6f) continue;

            var v2x = px - a.X; var v2z = pz - a.Z;
            var invD = 1.0f / denom;
            var u = (v2x * v1z - v1x * v2z) * invD;
            if (u < -0.005f || u > 1.005f) continue;
            var v = (v0x * v2z - v2x * v0z) * invD;
            if (v < -0.005f || u + v > 1.005f) continue;

            var w = 1.0f - u - v;
            var sy = w * a.Y + v * b.Y + u * c.Y;
            if (sy > camPos.Y + 0.02f && sy - camPos.Y < 45.0f && sy < bestAbove)
            {
                bestAbove = sy;
                found = true;
            }
        }

        if (found)
        {
            surfaceY = bestAbove;
            return true;
        }
        return false;
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        _time += deltaTime;
    }

    public bool IsCookedOceanMesh => _isCookedOceanMesh;
    public bool IsOuterHorizonRing => _isOuterHorizonRing;
    public bool IsLocalWaterBody => _isLocalWaterBody;
    public float BaseWaterY => _baseWaterY;

    public static void BeginWaterPass(CameraComponent camera, float waterTime)
    {
        var settings = Scene.CurrentRenderSettings;
        var shader = ShaderProgram.GetOrCreate("water");
        shader.Use();
        _passView = ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix();
        _passProj = ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix();
        _passViewProj = _passView * _passProj;
        _passTime = waterTime;

        shader.SetMatrix4("uView", _passView);
        shader.SetMatrix4("uProjection", _passProj);
        shader.SetMatrix4("uViewProj", _passViewProj);
        shader.SetUniform3("fCameraPosition", camera.WorldPosition);
        shader.SetUniform("uLightIntensity", settings.LightIntensity);
        shader.SetUniform("uFogDensity", settings.EnableFog ? settings.FogDensity : 0.0f);
        shader.SetUniform3("uFogColor", settings.BackgroundColor);
        shader.SetUniform("uWaterTime", _passTime);
        shader.SetUniform("uEnableSkyClouds", settings.EnableSkyClouds ? 1 : 0);
        shader.SetUniform("uCloudDensity", settings.CloudDensity);
        shader.SetUniform("uTerrainShadingMode", settings.TerrainShadingMode);
        shader.SetUniform("uEnableSsr", settings.EnableWaterSsr ? 1 : 0);
        shader.SetUniform("uViewMode", (int)settings.ViewMode);
        shader.SetUniform("uWaterSaturation", settings.WaterSaturation);
        shader.SetUniform("uWaterBrightness", settings.WaterBrightness);
        shader.SetUniform("uWaterHueShift", settings.WaterHueShift);
        shader.SetUniform("uWaterClarity", settings.WaterClarity);
        shader.SetUniform("uWaterFoamStrength", settings.WaterFoamStrength);
        shader.SetUniform2("uNearFar", new Vector2(camera.EffectiveNear, camera.EffectiveFar));

        var fbo = Scene.ActiveSceneFramebuffer;
        _passHasSsr = fbo is { IsReady: true, HasValidSsrCopy: true };
        shader.SetUniform("uHasSsr", _passHasSsr ? 1 : 0);
        if (_passHasSsr)
        {
            fbo!.BindSsrTextures(0, 1);
            shader.SetUniform("uSceneColorTex", 0);
            shader.SetUniform("uSceneDepthTex", 1);
            shader.SetUniform2("uViewportSize", new Vector2(fbo.Width, fbo.Height));
        }
        else
        {
            shader.SetUniform2("uViewportSize", new Vector2(1280f, 720f));
        }

        _passHasWaterNorm = Scene.ActiveWaterNormalTexture is not null;
        shader.SetUniform("uHasWaterNormal", _passHasWaterNorm ? 1 : 0);
        if (_passHasWaterNorm)
        {
            Scene.ActiveWaterNormalTexture!.Bind(TextureUnit.Texture2);
            shader.SetUniform("uWaterNormalTex", 2);
        }

        _passHasWaterFoam = Scene.ActiveWaterFoamTexture is not null;
        shader.SetUniform("uHasWaterFoam", _passHasWaterFoam ? 1 : 0);
        if (_passHasWaterFoam)
        {
            Scene.ActiveWaterFoamTexture!.Bind(TextureUnit.Texture3);
            shader.SetUniform("uWaterFoamTex", 3);
        }

        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.Blend);
        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;
        if (isOverdraw)
            GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
        else
            GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.Zero);
        if (isOverdraw && !settings.WireframeUseCulling)
            GL.DepthFunc(DepthFunction.Always);
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);
        _passActive = true;
        _passLastLodTier = -1;
        _passLastSlurp = -1;
        _passLastDepthMask = true;
    }

    public static void EndWaterPass()
    {
        if (!_passActive) return;
        _passActive = false;
        _passLastLodTier = -1;
        _passLastSlurp = -1;
        _passLastDepthMask = true;
        var settings = Scene.CurrentRenderSettings;
        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        if (isOverdraw && !settings.WireframeUseCulling)
            GL.DepthFunc(DepthFunction.Less);
        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        if (settings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture1);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture2);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture3);
    }

    public override void Render(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        if (!settings.ShowWater) return;

        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;

        if (_passActive)
        {
            var wantDepthMask = !_isLocalWaterBody && !isOverdraw && !isWireframe;
            if (wantDepthMask != _passLastDepthMask)
            {
                GL.DepthMask(wantDepthMask);
                _passLastDepthMask = wantDepthMask;
            }
            var yShift = _isCookedOceanMesh ? (settings.WaterLevel - _baseWaterY) : (_isLocalWaterBody ? 0f : settings.WaterLevel);
            var waterTransform = MathF.Abs(yShift) < 1e-4f
                ? Component.WorldMatrix
                : Component.WorldMatrix * Matrix4.CreateTranslation(0f, yShift, 0f);
            Shader.SetMatrix4("uTransform", waterTransform);
            if (WaterLodTier != _passLastLodTier)
            {
                Shader.SetUniform("uWaterLodTier", WaterLodTier);
                _passLastLodTier = WaterLodTier;
            }
            var slurpInt = IsSlurpWater ? 1 : 0;
            if (slurpInt != _passLastSlurp)
            {
                Shader.SetUniform("uIsSlurpWater", slurpInt);
                _passLastSlurp = slurpInt;
            }
            RenderGeometry(camera);
            return;
        }

        BeginWaterPass(camera, _time);
        GL.DepthMask(!_isLocalWaterBody && !isOverdraw && !isWireframe);
        var wf = _isCookedOceanMesh
            ? Component.WorldMatrix * Matrix4.CreateTranslation(0f, settings.WaterLevel - _baseWaterY, 0f)
            : _isLocalWaterBody
                ? Component.WorldMatrix
                : Component.WorldMatrix * Matrix4.CreateTranslation(0f, settings.WaterLevel, 0f);
        Shader.SetMatrix4("uTransform", wf);
        Shader.SetUniform("uWaterLodTier", WaterLodTier);
        Shader.SetUniform("uIsSlurpWater", IsSlurpWater ? 1 : 0);
        RenderGeometry(camera);
        EndWaterPass();
    }

    protected override void RenderShader(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        Shader.Use();
        var waterTransform = _isCookedOceanMesh
            ? Component.WorldMatrix * Matrix4.CreateTranslation(0f, settings.WaterLevel - _baseWaterY, 0f)
            : _isLocalWaterBody
                ? Component.WorldMatrix
                : Component.WorldMatrix * Matrix4.CreateTranslation(0f, settings.WaterLevel, 0f);
        Shader.SetMatrix4("uTransform", waterTransform);
        Shader.SetUniform("uWaterLodTier", WaterLodTier);
        Shader.SetUniform("uIsSlurpWater", IsSlurpWater ? 1 : 0);
    }

    /// <summary>
    /// Creates 4 separate frustum-cullable outer ocean horizon quadrant strips around [-inner..+inner]
    /// with ultra-low flat triangle count (224 tris total vs 7,680 previously -> 34x lighter!).
    /// Looking at the sky culls all 4 quadrants to 0 water tris and 0 SSR blit.
    /// </summary>
    public static List<MeshComponent> CreateOuterOceanRingChunks(float innerHalfExtent, float outerHalfExtent, float waterY)
    {
        var chunks = new List<MeshComponent>(4);
        void AddStrip(float x0, float x1, float z0, float z1, int nx, int nz)
        {
            var verts = new float[(nx + 1) * (nz + 1) * 3];
            var indices = new uint[nx * nz * 6];
            var vDst = 0;
            for (var iz = 0; iz <= nz; iz++)
            {
                var z = z0 + (z1 - z0) * iz / nz;
                for (var ix = 0; ix <= nx; ix++)
                {
                    var x = x0 + (x1 - x0) * ix / nx;
                    verts[vDst++] = x;
                    verts[vDst++] = 0f;
                    verts[vDst++] = z;
                }
            }
            var rowStride = (uint)(nx + 1);
            var iDst = 0;
            for (var iz = 0; iz < nz; iz++)
            {
                var r0 = (uint)iz * rowStride;
                var r1 = r0 + rowStride;
                for (var ix = 0; ix < nx; ix++)
                {
                    var i00 = r0 + (uint)ix;
                    var i10 = i00 + 1;
                    var i01 = r1 + (uint)ix;
                    var i11 = i01 + 1;
                    indices[iDst++] = i00; indices[iDst++] = i10; indices[iDst++] = i11;
                    indices[iDst++] = i00; indices[iDst++] = i11; indices[iDst++] = i01;
                }
            }
            var bounds = new FBox(
                new FVector(x0 * 100f, z0 * 100f, waterY * 100f),
                new FVector(x1 * 100f, z1 * 100f, waterY * 100f));
            chunks.Add(new MeshComponent(new WaterRenderer(verts, indices, bounds, isLocalWaterBody: false, isOuterHorizonRing: true)));
        }

        // Ultra-light radial-style strips (only 192-224 tris total for the entire 16km x 16km horizon!)
        AddStrip(-outerHalfExtent, outerHalfExtent, -outerHalfExtent, -innerHalfExtent, 8, 4);
        AddStrip(-outerHalfExtent, outerHalfExtent, innerHalfExtent, outerHalfExtent, 8, 4);
        AddStrip(-outerHalfExtent, -innerHalfExtent, -innerHalfExtent, innerHalfExtent, 4, 6);
        AddStrip(innerHalfExtent, outerHalfExtent, -innerHalfExtent, innerHalfExtent, 4, 6);
        return chunks;
    }

    public static MeshComponent CreateOuterOceanRing(float innerHalfExtent, float outerHalfExtent, float waterY)
    {
        var verts = new List<float>();
        var indices = new List<uint>();

        void AddGrid(float x0, float x1, float z0, float z1, int nx, int nz)
        {
            var baseV = (uint)(verts.Count / 3);
            for (var iz = 0; iz <= nz; iz++)
            {
                var z = z0 + (z1 - z0) * iz / nz;
                for (var ix = 0; ix <= nx; ix++)
                {
                    var x = x0 + (x1 - x0) * ix / nx;
                    verts.Add(x);
                    verts.Add(0f);
                    verts.Add(z);
                }
            }
            var rowStride = (uint)(nx + 1);
            for (var iz = 0; iz < nz; iz++)
            {
                var r0 = baseV + (uint)iz * rowStride;
                var r1 = r0 + rowStride;
                for (var ix = 0; ix < nx; ix++)
                {
                    var i00 = r0 + (uint)ix;
                    var i10 = i00 + 1;
                    var i01 = r1 + (uint)ix;
                    var i11 = i01 + 1;
                    indices.Add(i00); indices.Add(i10); indices.Add(i11);
                    indices.Add(i00); indices.Add(i11); indices.Add(i01);
                }
            }
        }

        AddGrid(-outerHalfExtent, outerHalfExtent, -outerHalfExtent, -innerHalfExtent, 8, 4);
        AddGrid(-outerHalfExtent, outerHalfExtent, innerHalfExtent, outerHalfExtent, 8, 4);
        AddGrid(-outerHalfExtent, -innerHalfExtent, -innerHalfExtent, innerHalfExtent, 4, 6);
        AddGrid(innerHalfExtent, outerHalfExtent, -innerHalfExtent, innerHalfExtent, 4, 6);

        var bounds = new FBox(
            new FVector(-outerHalfExtent * 100f, -outerHalfExtent * 100f, waterY * 100f),
            new FVector(outerHalfExtent * 100f, outerHalfExtent * 100f, waterY * 100f));
        return new MeshComponent(new WaterRenderer(verts.ToArray(), indices.ToArray(), bounds, isLocalWaterBody: false, isOuterHorizonRing: true));
    }

    public sealed record PreparedWaterBodyData(
        float[] Vertices,
        uint[] Indices,
        FBox Bounds,
        bool IsLocalWaterBody,
        bool IsCookedOceanMesh,
        float BaseWaterY,
        bool IsSlurpWater);

    public static MeshComponent CreateMeshComponent(PreparedWaterBodyData data) =>
        new(new WaterRenderer(
            data.Vertices, data.Indices, data.Bounds,
            isLocalWaterBody: data.IsLocalWaterBody,
            isCookedOceanMesh: data.IsCookedOceanMesh,
            baseWaterY: data.BaseWaterY)
        { IsSlurpWater = data.IsSlurpWater });

    public static MeshComponent? TryCreateFromWaterBodyActor(UObject waterBodyActor, bool isOceanMesh = false, float baseOceanY = -0.46f) =>
        PrepareFromWaterBodyActor(waterBodyActor, isOceanMesh, baseOceanY) is { } data
            ? CreateMeshComponent(data)
            : null;

    public static PreparedWaterBodyData? PrepareFromWaterBodyActor(UObject waterBodyActor, bool isOceanMesh = false, float baseOceanY = -0.46f)
    {
        try
        {
            // 1. PRIORITY: Use UE5's EXACT pre-baked 3D water surface mesh!
            //    - Lakes, Rivers, Ocean, OceanEdge: WaterInfoMeshComponent.StaticMesh (exact islands/exclusion cutouts & river Z slopes!)
            //    - Swimming Pools / Pirate Cove Grotto / Custom WaterBodies: WaterBodyComponent.MeshComp (SM_Apollo_SwimmingPool_2x2 etc.)
            //    - Fallback: WaterBodyComponent.LakeMeshComp
            //    Reading these cooked StaticMeshes directly ALSO avoids deserializing UE5.5+ FSpline on WaterSplineComponent!
            UStaticMesh? cookedWaterSm = null;
            FTransform? subCompRelative = null;

            var infoComp = waterBodyActor.GetOrDefault<FPackageIndex?>("WaterInfoMeshComponent")?.Load();
            if (infoComp is not null)
            {
                cookedWaterSm = infoComp.GetOrDefault<FPackageIndex?>("StaticMesh")?.Load<UStaticMesh>();
            }

            if (cookedWaterSm is null)
            {
                var wbComp = waterBodyActor.GetOrDefault<FPackageIndex?>("WaterBodyComponent")?.Load();
                if (wbComp is not null)
                {
                    if (wbComp.GetOrDefault<FPackageIndex?>("MeshComp")?.Load() is UStaticMeshComponent customMeshComp)
                    {
                        customMeshComp.GatherTemplateProperties();
                        cookedWaterSm = customMeshComp.GetStaticMesh()?.Load<UStaticMesh>();
                        var rl = customMeshComp.GetOrDefault("RelativeLocation", FVector.ZeroVector);
                        var rr = customMeshComp.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
                        var rs = customMeshComp.GetOrDefault("RelativeScale3D", FVector.OneVector);
                        if (!rl.IsNearlyZero() || rr.Pitch != 0f || rr.Yaw != 0f || rr.Roll != 0f || rs != FVector.OneVector)
                            subCompRelative = new FTransform(rr, rl, rs);
                    }

                    if (cookedWaterSm is null && wbComp.GetOrDefault<FPackageIndex?>("LakeMeshComp")?.Load() is { } lakeComp)
                    {
                        cookedWaterSm = lakeComp.GetOrDefault<FPackageIndex?>("StaticMesh")?.Load<UStaticMesh>();
                    }
                }
            }

            var isSlurpWater = !isOceanMesh && IsSlurpWaterBody(waterBodyActor);
            if (cookedWaterSm is not null
                && TryBuildWaterMeshFromStaticMesh(cookedWaterSm, subCompRelative,
                    maxEdgeMeters: isOceanMesh ? 240f : 140f,
                    maxTriangles: isOceanMesh ? 4500 : 1200,
                    out var cVerts, out var cIndices, out var cBounds))
            {
                return new PreparedWaterBodyData(cVerts, cIndices, cBounds, !isOceanMesh, isOceanMesh, baseOceanY, isSlurpWater);
            }

            // 2. Fallback for older maps without cooked WaterInfoMesh/MeshComp: spline geometry (avoid crashing on UE5.5 FSpline)
            if (isOceanMesh)
                return null;

            var isRiver = waterBodyActor.ExportType.Contains("River", StringComparison.OrdinalIgnoreCase)
                || waterBodyActor.Name.Contains("River", StringComparison.OrdinalIgnoreCase);

            var splinePoints = ExtractWaterSplinePoints(waterBodyActor);
            var channelWidth = ExtractWaterChannelWidth(waterBodyActor, isRiver ? 1400f : 3200f); // in UE cm

            float[] verts;
            uint[] indices;
            FBox bounds;

            if (isRiver && splinePoints.Count >= 2)
            {
                BuildRiverRibbonMesh(splinePoints, channelWidth * 0.005f, out verts, out indices, out bounds);
            }
            else if (splinePoints.Count >= 3)
            {
                BuildLakePolygonMesh(splinePoints, out verts, out indices, out bounds);
            }
            else
            {
                return null;
            }

            if (verts.Length == 0 || indices.Length == 0)
                return null;

            return new PreparedWaterBodyData(verts, indices, bounds, true, false, baseOceanY, isSlurpWater);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSlurpWaterBody(UObject waterBodyActor)
    {
        static bool Match(string? s) => !string.IsNullOrEmpty(s) && (
            s.Contains("Slurp", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Slrup", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Anomaly", StringComparison.OrdinalIgnoreCase));

        if (Match(waterBodyActor.Name) || Match(waterBodyActor.ExportType))
            return true;
        try
        {
            var wbComp = waterBodyActor.GetOrDefault<FPackageIndex?>("WaterBodyComponent")?.Load();
            if (wbComp is not null)
            {
                var matName = wbComp.GetOrDefault<FPackageIndex?>("WaterMaterial")?.ResolvedObject?.Name.Text;
                if (Match(matName)) return true;
                var staticMatName = wbComp.GetOrDefault<FPackageIndex?>("WaterStaticMeshMaterial")?.ResolvedObject?.Name.Text;
                if (Match(staticMatName)) return true;
                var hlodMatName = wbComp.GetOrDefault<FPackageIndex?>("WaterHLODMaterial")?.ResolvedObject?.Name.Text;
                if (Match(hlodMatName)) return true;
            }
            var infoComp = waterBodyActor.GetOrDefault<FPackageIndex?>("WaterInfoMeshComponent")?.Load();
            if (infoComp is not null)
            {
                var sm = infoComp.GetOrDefault<FPackageIndex?>("StaticMesh")?.Load<UStaticMesh>();
                if (sm?.StaticMaterials is { Length: > 0 } mats)
                {
                    foreach (var m in mats)
                    {
                        if (Match(m?.MaterialInterface?.Name) || Match(m?.MaterialSlotName?.Text))
                            return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    private static bool TryBuildWaterMeshFromStaticMesh(
        UStaticMesh staticMesh,
        FTransform? localSubTransform,
        float maxEdgeMeters,
        int maxTriangles,
        out float[] outVerts,
        out uint[] outIndices,
        out FBox outBounds)
    {
        outVerts = [];
        outIndices = [];
        outBounds = new FBox();

        var lod = staticMesh.RenderData?.LODs?.FirstOrDefault(l =>
            l?.PositionVertexBuffer?.Verts is { Length: > 0 }
            && l.IndexBuffer?.Buffer is { Length: >= 3 });
        if (lod is null) return false;

        var rawVerts = lod.PositionVertexBuffer!.Verts;
        var rawIdx = lod.IndexBuffer!.Buffer;
        var vertList = new List<Vector3>(rawVerts.Length);
        var minUe = new FVector(float.MaxValue, float.MaxValue, float.MaxValue);
        var maxUe = new FVector(float.MinValue, float.MinValue, float.MinValue);

        for (var i = 0; i < rawVerts.Length; i++)
        {
            var p = rawVerts[i];
            if (localSubTransform is { } st)
                p = st.TransformPosition(p);
            minUe = new FVector(MathF.Min(minUe.X, p.X), MathF.Min(minUe.Y, p.Y), MathF.Min(minUe.Z, p.Z));
            maxUe = new FVector(MathF.Max(maxUe.X, p.X), MathF.Max(maxUe.Y, p.Y), MathF.Max(maxUe.Z, p.Z));
            // UE cm (X, Y, Z) -> Viewer meters (X * 0.01, Z * 0.01, Y * 0.01)
            vertList.Add(new Vector3(p.X * 0.01f, p.Z * 0.01f, p.Y * 0.01f));
        }

        var tris = new List<(uint A, uint B, uint C)>(rawIdx.Length / 3);
        for (var i = 0; i + 2 < rawIdx.Length; i += 3)
        {
            var a = rawIdx[i];
            var b = rawIdx[i + 1];
            var c = rawIdx[i + 2];
            if (a < vertList.Count && b < vertList.Count && c < vertList.Count)
                tris.Add((a, b, c));
        }

        if (tris.Count == 0) return false;

        // Subdivide large ocean/lake triangles so perspective depth interpolation & SSR have ZERO wobble
        var maxEdgeSq = maxEdgeMeters * maxEdgeMeters;
        for (var pass = 0; pass < 6 && tris.Count < maxTriangles; pass++)
        {
            var splitAny = false;
            var nextTris = new List<(uint A, uint B, uint C)>(tris.Count * 2);
            var edgeCache = new Dictionary<long, uint>();

            uint GetMid(uint i0, uint i1)
            {
                var lo = Math.Min(i0, i1);
                var hi = Math.Max(i0, i1);
                var key = ((long)lo << 32) | hi;
                if (edgeCache.TryGetValue(key, out var existing))
                    return existing;
                var midIdx = (uint)vertList.Count;
                vertList.Add((vertList[(int)i0] + vertList[(int)i1]) * 0.5f);
                edgeCache[key] = midIdx;
                return midIdx;
            }

            foreach (var (a, b, c) in tris)
            {
                var va = vertList[(int)a];
                var vb = vertList[(int)b];
                var vc = vertList[(int)c];
                var dAB = (vb - va).LengthSquared;
                var dBC = (vc - vb).LengthSquared;
                var dCA = (va - vc).LengthSquared;
                var longest = MathF.Max(dAB, MathF.Max(dBC, dCA));

                if (longest > maxEdgeSq && nextTris.Count + 4 <= maxTriangles)
                {
                    splitAny = true;
                    var mab = GetMid(a, b);
                    var mbc = GetMid(b, c);
                    var mca = GetMid(c, a);
                    nextTris.Add((a, mab, mca));
                    nextTris.Add((mab, b, mbc));
                    nextTris.Add((mca, mbc, c));
                    nextTris.Add((mab, mbc, mca));
                }
                else
                {
                    nextTris.Add((a, b, c));
                }
            }

            tris = nextTris;
            if (!splitAny) break;
        }

        outVerts = new float[vertList.Count * 3];
        var vDst = 0;
        for (var i = 0; i < vertList.Count; i++)
        {
            var v = vertList[i];
            outVerts[vDst++] = v.X;
            outVerts[vDst++] = v.Y;
            outVerts[vDst++] = v.Z;
        }

        outIndices = new uint[tris.Count * 3];
        var iDst = 0;
        for (var i = 0; i < tris.Count; i++)
        {
            var (a, b, c) = tris[i];
            outIndices[iDst++] = a;
            outIndices[iDst++] = b;
            outIndices[iDst++] = c;
        }

        outBounds = new FBox(minUe, maxUe);
        return true;
    }

    private static float ExtractWaterChannelWidth(UObject actor, float defaultWidthCm)
    {
        UObject?[] targets =
        [
            actor,
            actor.GetOrDefault<FPackageIndex?>("WaterBodyComponent")?.Load(),
            actor.GetOrDefault<FPackageIndex?>("SplineComp")?.Load(),
            actor.GetOrDefault<FPackageIndex?>("WaterSpline")?.Load()
        ];

        foreach (var target in targets)
        {
            if (target is null) continue;
            foreach (var prop in target.Properties)
            {
                var name = prop.Name.Text;
                if (name.Contains("ChannelWidth", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("RiverWidth", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Width", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Tag?.GenericValue is float f && f > 100f && f < 50000f)
                        return f;
                    if (prop.Tag?.GenericValue is double d && d > 100.0 && d < 50000.0)
                        return (float)d;
                }
            }
        }

        return defaultWidthCm;
    }

    private static List<FVector> ExtractWaterSplinePoints(UObject actor)
    {
        var points = new List<FVector>();
        var targets = new List<UObject?>
        {
            actor.GetOrDefault<FPackageIndex?>("SplineComp")?.Load(),
            actor.GetOrDefault<FPackageIndex?>("WaterSpline")?.Load(),
            actor.GetOrDefault<FPackageIndex?>("WaterBodyComponent")?.Load(),
            actor.GetOrDefault<FPackageIndex?>("WaterBodyCustomComponent")?.Load(),
            actor
        };

        // Also inspect sibling component exports whose Outer is this WaterBody actor (UE5 World Partition pattern)
        if (actor.Owner is not null)
        {
            foreach (var exp in actor.Owner.GetExports())
            {
                if (ReferenceEquals(exp.Outer, actor)
                    && (exp.ExportType.Contains("Spline", StringComparison.OrdinalIgnoreCase)
                        || exp.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)))
                {
                    targets.Add(exp);
                }
            }
        }

        foreach (var target in targets)
        {
            if (target is null) continue;

            // Also check nested SplineComp on WaterBodyComponent
            var nestedSpline = target.GetOrDefault<FPackageIndex?>("SplineComp")?.Load()
                ?? target.GetOrDefault<FPackageIndex?>("WaterSpline")?.Load();
            if (nestedSpline is not null && TryReadSplineCurvesFromObject(nestedSpline, points) && points.Count >= 2)
                return points;

            if (TryReadSplineCurvesFromObject(target, points) && points.Count >= 2)
                return points;
        }

        return points;
    }

    private static bool TryReadSplineCurvesFromObject(UObject obj, List<FVector> points)
    {
        points.Clear();
        if (!obj.TryGetValue(out FStructFallback splineCurves, "SplineCurves"))
            return false;
        if (!splineCurves.TryGetValue(out FStructFallback positionCurve, "Position"))
            return false;

        foreach (var prop in positionCurve.Properties)
        {
            if (!prop.Name.Text.Equals("Points", StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Tag?.GenericValue is not UScriptArray arr) continue;

            foreach (var elem in arr.Properties)
            {
                if (elem.GenericValue is FStructFallback ptStruct
                    && ptStruct.TryGetValue(out FVector outVal, "OutVal"))
                {
                    points.Add(outVal);
                }
            }
        }

        return points.Count >= 2;
    }

    private static void BuildLakePolygonMesh(List<FVector> uePoints, out float[] verts, out uint[] indices, out FBox bounds)
    {
        // Convert UE local cm (X, Y, Z) -> Viewer meters (X * 0.01, Z * 0.01, Y * 0.01)
        var n = uePoints.Count;
        var pts = new Vector3[n];
        var centroid = Vector3.Zero;
        var minUe = new FVector(float.MaxValue, float.MaxValue, float.MaxValue);
        var maxUe = new FVector(float.MinValue, float.MinValue, float.MinValue);

        for (var i = 0; i < n; i++)
        {
            var p = uePoints[i];
            minUe = new FVector(MathF.Min(minUe.X, p.X), MathF.Min(minUe.Y, p.Y), MathF.Min(minUe.Z, p.Z));
            maxUe = new FVector(MathF.Max(maxUe.X, p.X), MathF.Max(maxUe.Y, p.Y), MathF.Max(maxUe.Z, p.Z));
            var v = new Vector3(p.X * 0.01f, p.Z * 0.01f, p.Y * 0.01f);
            pts[i] = v;
            centroid += v;
        }
        centroid /= n;

        // Subdivide radial rings (center -> mid ring -> outer boundary) for smooth water normals
        verts = new float[(1 + n * 2) * 3];
        verts[0] = centroid.X;
        verts[1] = centroid.Y;
        verts[2] = centroid.Z;

        var vIdx = 3;
        for (var i = 0; i < n; i++)
        {
            var mid = (centroid + pts[i]) * 0.5f;
            verts[vIdx++] = mid.X;
            verts[vIdx++] = mid.Y;
            verts[vIdx++] = mid.Z;
        }
        for (var i = 0; i < n; i++)
        {
            verts[vIdx++] = pts[i].X;
            verts[vIdx++] = pts[i].Y;
            verts[vIdx++] = pts[i].Z;
        }

        indices = new uint[n * 9];
        var iIdx = 0;
        for (var i = 0; i < n; i++)
        {
            var next = (i + 1) % n;
            var mid0 = (uint)(1 + i);
            var mid1 = (uint)(1 + next);
            var out0 = (uint)(1 + n + i);
            var out1 = (uint)(1 + n + next);

            indices[iIdx++] = 0;
            indices[iIdx++] = mid0;
            indices[iIdx++] = mid1;

            indices[iIdx++] = mid0;
            indices[iIdx++] = out0;
            indices[iIdx++] = out1;

            indices[iIdx++] = mid0;
            indices[iIdx++] = out1;
            indices[iIdx++] = mid1;
        }

        bounds = new FBox(minUe, maxUe);
    }

    private static void BuildCircularLakeDisc(float radiusMeters, out float[] verts, out uint[] indices, out FBox bounds)
    {
        const int segments = 24;
        var pts = new List<FVector>(segments);
        var rCm = radiusMeters * 100f;
        for (var i = 0; i < segments; i++)
        {
            var a = i * MathF.Tau / segments;
            pts.Add(new FVector(MathF.Cos(a) * rCm, MathF.Sin(a) * rCm, 0f));
        }
        BuildLakePolygonMesh(pts, out verts, out indices, out bounds);
    }

    private static void BuildRiverRibbonMesh(List<FVector> uePoints, float halfWidthMeters, out float[] verts, out uint[] indices, out FBox bounds)
    {
        // Catmull-Rom / linear subdivision along river spline so river curves and elevation slopes smoothly
        var raw = new List<Vector3>(uePoints.Count);
        var minUe = new FVector(float.MaxValue, float.MaxValue, float.MaxValue);
        var maxUe = new FVector(float.MinValue, float.MinValue, float.MinValue);
        var padCm = halfWidthMeters * 100f;

        for (var i = 0; i < uePoints.Count; i++)
        {
            var p = uePoints[i];
            minUe = new FVector(MathF.Min(minUe.X, p.X - padCm), MathF.Min(minUe.Y, p.Y - padCm), MathF.Min(minUe.Z, p.Z - 50f));
            maxUe = new FVector(MathF.Max(maxUe.X, p.X + padCm), MathF.Max(maxUe.Y, p.Y + padCm), MathF.Max(maxUe.Z, p.Z + 50f));
            raw.Add(new Vector3(p.X * 0.01f, p.Z * 0.01f, p.Y * 0.01f));
        }

        var path = new List<Vector3>(raw.Count * 3);
        for (var i = 0; i < raw.Count - 1; i++)
        {
            var p0 = raw[i];
            var p1 = raw[i + 1];
            path.Add(p0);
            path.Add(Vector3.Lerp(p0, p1, 0.333f));
            path.Add(Vector3.Lerp(p0, p1, 0.667f));
        }
        path.Add(raw[^1]);

        var m = path.Count;
        verts = new float[m * 2 * 3];
        var vIdx = 0;
        for (var i = 0; i < m; i++)
        {
            var prev = path[Math.Max(0, i - 1)];
            var next = path[Math.Min(m - 1, i + 1)];
            var dir = new Vector2(next.X - prev.X, next.Z - prev.Z);
            var len = dir.Length;
            var perp = len > 1e-4f ? new Vector2(-dir.Y / len, dir.X / len) : new Vector2(1f, 0f);

            var c = path[i];
            verts[vIdx++] = c.X - perp.X * halfWidthMeters;
            verts[vIdx++] = c.Y;
            verts[vIdx++] = c.Z - perp.Y * halfWidthMeters;

            verts[vIdx++] = c.X + perp.X * halfWidthMeters;
            verts[vIdx++] = c.Y;
            verts[vIdx++] = c.Z + perp.Y * halfWidthMeters;
        }

        indices = new uint[(m - 1) * 6];
        var iIdx = 0;
        for (var i = 0; i < m - 1; i++)
        {
            var b0 = (uint)(i * 2);
            var b1 = b0 + 1;
            var b2 = b0 + 2;
            var b3 = b0 + 3;

            indices[iIdx++] = b0;
            indices[iIdx++] = b1;
            indices[iIdx++] = b3;

            indices[iIdx++] = b0;
            indices[iIdx++] = b3;
            indices[iIdx++] = b2;
        }

        bounds = new FBox(minUe, maxUe);
    }
}

public class WaterMeshComponent(float minX, float maxX, float minZ, float maxZ, float waterY)
    : MeshComponent(new WaterRenderer(minX, maxX, minZ, maxZ, waterY));
