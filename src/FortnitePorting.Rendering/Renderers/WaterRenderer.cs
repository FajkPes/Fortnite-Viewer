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
    private readonly float _baseWaterY;

    public WaterRenderer(float[] vertices, uint[] indices, FBox bounds, bool isLocalWaterBody = true, bool isCookedOceanMesh = false, float baseWaterY = -0.46f)
        : base(ShaderProgram.GetOrCreate("water"))
    {
        _isLocalWaterBody = isLocalWaterBody;
        _isCookedOceanMesh = isCookedOceanMesh;
        _baseWaterY = baseWaterY;
        Vertices = vertices;
        Indices = indices;
        BoundingBox = bounds;
    }

    public WaterRenderer(float minX, float maxX, float minZ, float maxZ, float waterY)
        : base(ShaderProgram.GetOrCreate("water"))
    {
        _isLocalWaterBody = false;
        // Subdivide the 6.4km ocean plane into a 128x128 grid (~50m cells) so near/far perspective
        // depth interpolation is rock-solid with ZERO Z-buffer wobble/flicker when flying the camera!
        const int gridDivs = 128;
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
        RegisterAttribute("Position", 3, VertexAttribPointerType.Float);
        base.BuildMesh();
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        _time += deltaTime;
    }

    public override void Render(CameraComponent camera)
    {
        var settings = Scene.CurrentRenderSettings;
        if (!settings.ShowWater) return;

        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.Blend);
        if (settings.ViewMode == ERenderViewMode.Overdraw)
            GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
        else
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.DepthMask(false);

        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        RenderShader(camera);
        RenderGeometry(camera);

        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);

        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        if (settings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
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
        var view = ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix();
        var proj = ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix();
        Shader.SetMatrix4("uTransform", waterTransform);
        Shader.SetMatrix4("uView", view);
        Shader.SetMatrix4("uProjection", proj);
        Shader.SetUniform3("fCameraPosition", camera.WorldPosition);
        Shader.SetUniform("uLightIntensity", settings.LightIntensity);
        Shader.SetUniform("uFogDensity", settings.EnableFog ? settings.FogDensity : 0.0f);
        Shader.SetUniform3("uFogColor", settings.BackgroundColor);
        Shader.SetUniform("uWaterTime", _time);
        Shader.SetUniform("uEnableSkyClouds", settings.EnableSkyClouds ? 1 : 0);
        Shader.SetUniform("uCloudDensity", settings.CloudDensity);
        Shader.SetUniform("uTerrainShadingMode", settings.TerrainShadingMode);
        Shader.SetUniform("uEnableSsr", settings.EnableWaterSsr ? 1 : 0);
        Shader.SetUniform("uViewMode", (int)settings.ViewMode);
        Shader.SetUniform2("uNearFar", new Vector2(camera.EffectiveNear, camera.EffectiveFar));

        var fbo = Scene.ActiveSceneFramebuffer;
        var hasSsr = fbo is { IsReady: true, HasValidSsrCopy: true };
        Shader.SetUniform("uHasSsr", hasSsr ? 1 : 0);
        if (hasSsr)
        {
            fbo!.BindSsrTextures(0, 1);
            Shader.SetUniform("uSceneColorTex", 0);
            Shader.SetUniform("uSceneDepthTex", 1);
            Shader.SetUniform2("uViewportSize", new Vector2(fbo.Width, fbo.Height));
        }
        else
        {
            Shader.SetUniform2("uViewportSize", new Vector2(1280f, 720f));
        }

        var hasWaterNorm = Scene.ActiveWaterNormalTexture is not null;
        Shader.SetUniform("uHasWaterNormal", hasWaterNorm ? 1 : 0);
        if (hasWaterNorm)
        {
            Scene.ActiveWaterNormalTexture!.Bind(TextureUnit.Texture2);
            Shader.SetUniform("uWaterNormalTex", 2);
        }

        var hasWaterFoam = Scene.ActiveWaterFoamTexture is not null;
        Shader.SetUniform("uHasWaterFoam", hasWaterFoam ? 1 : 0);
        if (hasWaterFoam)
        {
            Scene.ActiveWaterFoamTexture!.Bind(TextureUnit.Texture3);
            Shader.SetUniform("uWaterFoamTex", 3);
        }

        FortnitePorting.Rendering.Data.Textures.Texture.ResetUnitBindCache();
    }

    /// <summary>
    /// Creates a seamless 360-degree outer ocean horizon ring outside the cooked inner ocean box
    /// (innerHalfExtent .. outerHalfExtent) at exact ocean waterY with ZERO island overlap and ZERO corner gaps!
    /// </summary>
    public static MeshComponent CreateOuterOceanRing(float innerHalfExtent, float outerHalfExtent, float waterY)
    {
        // Build 4 stitched strips around the inner square [-inner..+inner]:
        // North: [-outer..+outer] x [-outer..-inner]
        // South: [-outer..+outer] x [+inner..+outer]
        // West:  [-outer..-inner] x [-inner..+inner]
        // East:  [+inner..+outer] x [-inner..+inner]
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

        AddGrid(-outerHalfExtent, outerHalfExtent, -outerHalfExtent, -innerHalfExtent, 48, 24);
        AddGrid(-outerHalfExtent, outerHalfExtent, innerHalfExtent, outerHalfExtent, 48, 24);
        AddGrid(-outerHalfExtent, -innerHalfExtent, -innerHalfExtent, innerHalfExtent, 24, 32);
        AddGrid(innerHalfExtent, outerHalfExtent, -innerHalfExtent, innerHalfExtent, 24, 32);

        var bounds = new FBox(
            new FVector(-outerHalfExtent * 100f, -outerHalfExtent * 100f, waterY * 100f),
            new FVector(outerHalfExtent * 100f, outerHalfExtent * 100f, waterY * 100f));
        return new MeshComponent(new WaterRenderer(verts.ToArray(), indices.ToArray(), bounds, isLocalWaterBody: false));
    }

    public static MeshComponent? TryCreateFromWaterBodyActor(UObject waterBodyActor, bool isOceanMesh = false, float baseOceanY = -0.46f)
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

            if (cookedWaterSm is not null
                && TryBuildWaterMeshFromStaticMesh(cookedWaterSm, subCompRelative,
                    maxEdgeMeters: isOceanMesh ? 55f : 28f,
                    maxTriangles: isOceanMesh ? 28000 : 12000,
                    out var cVerts, out var cIndices, out var cBounds))
            {
                return new MeshComponent(new WaterRenderer(cVerts, cIndices, cBounds,
                    isLocalWaterBody: !isOceanMesh,
                    isCookedOceanMesh: isOceanMesh,
                    baseWaterY: baseOceanY));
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

            return new MeshComponent(new WaterRenderer(verts, indices, bounds, isLocalWaterBody: true));
        }
        catch
        {
            return null;
        }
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
