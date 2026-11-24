using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Shared.Options;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Renderers;

public class StaticMeshRenderer : MeshRenderer
{
    private static readonly Lazy<RenderMaterial> SharedDefaultMaterial = new(() => new RenderMaterial());
    private static readonly List<Section> EmptySections = [];

    public List<Section> Sections = EmptySections;
    public RenderMaterial[] Materials = [];
    public string?[]? DeferredMaterialPaths { get; private set; }
    public string?[]? DebugMaterialPaths { get; private set; }
    public List<(string Path, int Index)>? DeferredTextureDataPaths { get; private set; }
    public bool HasDeferredMaterials => DeferredMaterialPaths is not null;

    private readonly SharedStaticMeshGeometry? _sharedGeometry;
    private readonly bool _isLandscape;
    public bool IsLandscape => _isLandscape;
    private static int _lastLandscapeUniformFrameId;

    public override int IndexCount => _sharedGeometry?.IndexCount ?? base.IndexCount;

    public StaticMeshRenderer(
        UStaticMesh staticMesh,
        List<KeyValuePair<UBuildingTextureData, int>>? textureData = null,
        int lodLevel = 0,
        Dictionary<int, UMaterialInterface>? overrideMaterials = null,
        Dictionary<string, UMaterialInterface>? swapMaterials = null,
        bool skipMaterials = false,
        Dictionary<int, string>? overrideMaterialPaths = null,
        List<(string Path, int Index)>? deferredTextureDataPaths = null) : base(ShaderProgram.GetOrCreate("shader"))
    {
        _sharedGeometry = StaticMeshGeometryCache.GetOrCreate(staticMesh, lodLevel);
        BoundingBox = _sharedGeometry.BoundingBox;

        var sharedSections = _sharedGeometry.Sections;
        var maxMatIndex = sharedSections.Count > 0 ? sharedSections.Max(s => s.MaterialIndex) + 1 : 0;
        if (_sharedGeometry.MidLodGeometry is { Sections.Count: > 0 } midGeom)
            maxMatIndex = Math.Max(maxMatIndex, midGeom.Sections.Max(s => s.MaterialIndex) + 1);
        if (_sharedGeometry.FarLodGeometry is { Sections.Count: > 0 } farGeom)
            maxMatIndex = Math.Max(maxMatIndex, farGeom.Sections.Max(s => s.MaterialIndex) + 1);
        var slotCount = Math.Max(Math.Max(sharedSections.Count, maxMatIndex), staticMesh.Materials.Length);

        if (skipMaterials)
        {
            Sections = sharedSections;
            Materials = SharedDefaultMaterial.Value.SingleArray;
            if (slotCount > 0)
            {
                var paths = new string?[slotCount];
                for (var matIdx = 0; matIdx < slotCount; matIdx++)
                {
                    if (overrideMaterialPaths is not null && overrideMaterialPaths.TryGetValue(matIdx, out var slotOverridePath))
                    {
                        paths[matIdx] = slotOverridePath;
                    }
                    else if (overrideMaterials is not null && overrideMaterials.TryGetValue(matIdx, out var slotOverride))
                    {
                        paths[matIdx] = slotOverride.GetPathName();
                    }
                    else if (matIdx < staticMesh.Materials.Length && staticMesh.Materials[matIdx] is { IsNull: false } matRef)
                    {
                        // Resolve path string WITHOUT loading the material package or decoding any textures!
                        paths[matIdx] = matRef.ResolvedObject?.GetPathName();
                    }
                }
                DeferredMaterialPaths = paths;
                if (RenderMaterial.EnableDiagnostics)
                    DebugMaterialPaths = paths;
                DeferredTextureDataPaths = deferredTextureDataPaths;
            }
            return;
        }

        Sections = sharedSections;
        Materials = new RenderMaterial[slotCount];
        if (Materials.Length == 0) return;

        for (var i = 0; i < Materials.Length; i++)
            Materials[i] = SharedDefaultMaterial.Value;

        for (var matIdx = 0; matIdx < slotCount; matIdx++)
        {
            UMaterialInterface? resolvedMaterial = null;
            if (overrideMaterials is not null && overrideMaterials.TryGetValue(matIdx, out var slotOverride))
            {
                resolvedMaterial = slotOverride;
            }
            else if (matIdx < staticMesh.Materials.Length
                     && (staticMesh.Materials[matIdx]?.TryLoad(out var sectionMaterial) ?? false)
                     && sectionMaterial is UMaterialInterface matInterface)
            {
                resolvedMaterial = matInterface;
            }

            if (resolvedMaterial is not null && swapMaterials is not null
                && swapMaterials.TryGetValue(resolvedMaterial.Name, out var swapped))
            {
                resolvedMaterial = swapped;
            }

            if (resolvedMaterial is not null)
            {
                var hasTextureData = textureData?.Count > 0;
                Materials[matIdx] = hasTextureData
                    ? MaterialCache.GetOrCreateWithTextureData(resolvedMaterial, textureData!, allowOverrideMaterial: matIdx == 0)
                    : MaterialCache.GetOrCreate(resolvedMaterial);
            }
        }
    }

    public readonly record struct PreparedLandscapeData(float[] Vertices, uint[] Indices, FBox Bounds);

    public static PreparedLandscapeData? PrepareLandscapeData(
        ALandscapeProxy landscapeProxy,
        int mipLevel = 3,
        Func<FVector, (float U, float V)>? terrainUvMapper = null)
    {
        using var convertedMesh = LandscapeMeshDto.CreateFastPreview(landscapeProxy, mipLevel);
        if (convertedMesh.LODs.Count == 0)
            return null;

        var lod = convertedMesh.LODs[0];
        var indices = lod.Indices;
        var bounds = convertedMesh.Bounds;

        var vertices = lod.Vertices;
        var colors = lod.VertexColors is { Length: > 0 } ? lod.VertexColors[0].Colors : null;
        var packed = new float[vertices.Length * 15];
        var dst = 0;

        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            var position = vertex.Position * 0.01f;
            var normal = vertex.Normal;
            var tangent = vertex.Tangent;
            var u = vertex.Uv.U;
            var v = vertex.Uv.V;
            if (terrainUvMapper is not null)
            {
                (u, v) = terrainUvMapper(vertex.Position);
            }

            float cr = 0.40f, cg = 0.54f, cb = 0.28f, ca = 0.85f;
            if (colors is not null && i < colors.Length)
            {
                var c = colors[i];
                cr = c.R * (1f / 255f);
                cg = c.G * (1f / 255f);
                cb = c.B * (1f / 255f);
                ca = c.A * (1f / 255f);
            }

            packed[dst++] = position.X;
            packed[dst++] = position.Z;
            packed[dst++] = position.Y;
            packed[dst++] = normal.X;
            packed[dst++] = normal.Z;
            packed[dst++] = normal.Y;
            packed[dst++] = tangent.X;
            packed[dst++] = tangent.Y;
            packed[dst++] = tangent.Z;
            packed[dst++] = u;
            packed[dst++] = v;
            packed[dst++] = cr;
            packed[dst++] = cg;
            packed[dst++] = cb;
            packed[dst++] = ca;
        }

        return new PreparedLandscapeData(packed, indices, bounds);
    }

    public StaticMeshRenderer(
        PreparedLandscapeData prepared,
        RenderMaterial? terrainMaterial = null)
        : base(ShaderProgram.GetOrCreate("landscape"))
    {
        _isLandscape = true;
        Vertices = prepared.Vertices;
        Indices = prepared.Indices;
        BoundingBox = prepared.Bounds;
        Materials = (terrainMaterial ?? SharedDefaultMaterial.Value).SingleArray;
        if (Indices.Length > 0)
        {
            Sections = [new Section(0, Indices.Length, 0)];
        }
    }

    public StaticMeshRenderer(
        ALandscapeProxy landscapeProxy,
        int mipLevel = 3,
        RenderMaterial? terrainMaterial = null,
        Func<FVector, (float U, float V)>? terrainUvMapper = null)
        : this(
            PrepareLandscapeData(landscapeProxy, mipLevel, terrainUvMapper)
                ?? throw new RenderingXException("Failed to convert landscape mesh."),
            terrainMaterial)
    {
    }

    public override void Initialize()
    {
        if (_sharedGeometry is not null)
        {
            if (!Shader.IsLinked)
            {
                Shader.Generate();
                Shader.Link();
            }
            _sharedGeometry.EnsureUploaded();
        }
        else
        {
            base.Initialize();
        }
    }

    protected override void BuildMesh()
    {
        RegisterAttribute("Position", 3, VertexAttribPointerType.Float);
        RegisterAttribute("Normal", 3, VertexAttribPointerType.Float);
        RegisterAttribute("Tangent", 3, VertexAttribPointerType.Float);
        RegisterAttribute("TexCoord", 2, VertexAttribPointerType.Float);
        if (_isLandscape)
            RegisterAttribute("Color", 4, VertexAttribPointerType.Float);
        else
            RegisterAttribute("MaterialLayer", 1, VertexAttribPointerType.Float);
        
        base.BuildMesh();
    }

    protected override void RenderShader(CameraComponent camera)
    {
        base.RenderShader(camera);
        if (_isLandscape && (_lastLandscapeUniformFrameId != ActiveFrameId || ActiveFrameId == 0))
        {
            _lastLandscapeUniformFrameId = ActiveFrameId;
            var rs = Core.Scene.CurrentRenderSettings;
            Shader.SetUniform("uTerrainShadingMode", rs.TerrainShadingMode);
            Shader.SetUniform("uTerrainBlendSharpness", rs.TerrainBlendSharpness);
            Shader.SetUniform("uTerrainBrightness", rs.TerrainBrightness);
            Shader.SetUniform("uTerrainSaturation", rs.TerrainSaturation);
            Shader.SetUniform("uTerrainSandSaturation", rs.TerrainSandSaturation);
            Shader.SetUniform("uEnableCelShading", rs.EnableCelShading ? 1 : 0);
            Shader.SetUniform4("uTerrainLayerWeights", new Vector4(rs.TerrainGrassWeight, rs.TerrainGravelWeight, rs.TerrainSandWeight, rs.TerrainMudWeight));
            Shader.SetUniform4("uTerrainLayerBrightness", new Vector4(rs.TerrainGrassBrightness, rs.TerrainGravelBrightness, rs.TerrainSandBrightness, rs.TerrainMudBrightness));
            Shader.SetUniform("uTerrainCliffStrength", rs.TerrainCliffStrength);
            Shader.SetUniform3("uTerrainBiomeWeights", new Vector3(rs.TerrainCherryWeight, rs.TerrainCherryBrightness, rs.TerrainTealWeight));
        }
    }

    public void BeginTerrainPass(CameraComponent camera)
    {
        var settings = Core.Scene.CurrentRenderSettings;
        if (settings.BackfaceCulling)
            GL.Enable(EnableCap.CullFace);
        else
            GL.Disable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);

        RenderShader(camera);
        if (Materials.Length > 0)
        {
            var mat = Materials[0];
            mat.SetUniformsCached(Shader);
            if (settings.UseTextures && settings.ViewMode != Core.ERenderViewMode.Solid)
                mat.Bind();
        }
    }

    public void RenderTerrainTileFast()
    {
        if (IndexCount == 0 || VertexArray is null) return;
        Shader.SetMatrix4("uTransform", Component.WorldMatrix);
        VertexArray.Bind();
        GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
    }

    public void RenderTerrainDepthFast(ShaderProgram depthShader)
    {
        if (IndexCount == 0 || VertexArray is null) return;
        depthShader.SetMatrix4("uTransform", Component.WorldMatrix);
        VertexArray.Bind();
        GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
    }

    public static void EndTerrainPass()
    {
        GL.BindVertexArray(0);
        GL.Enable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);
    }

    public static SharedStaticMeshGeometry? LastBoundGeometry;
    public static RenderMaterial? LastBoundMaterial;
    public static SharedStaticMeshGeometry? LastShadowBoundGeometry;
    private static int _lastShadowAlphaMask = -1;
    private static ShaderProgram? _cachedInstancedShader;
    private static int _locInstOffset = -1;
    private static ShaderProgram? _cachedShadowShader;
    private static int _locShadowInstanced = -1;
    private static int _locShadowInstOffset = -1;
    private static int _locShadowAlphaMask = -1;
    private static int _locShadowHasOpacity = -1;
    private static int _locShadowAlphaCutoff = -1;
    private static bool _instancedPassMirrored;
    private static bool _instancedPassWireframe;
    private static bool _instancedPassCullEnabled;

    public static void BeginShadowInstancedPass(ShaderProgram shadowShader)
    {
        if (!ReferenceEquals(_cachedShadowShader, shadowShader))
        {
            _cachedShadowShader = shadowShader;
            _locShadowInstanced = shadowShader.GetUniformLocation("uInstanced");
            _locShadowInstOffset = shadowShader.GetUniformLocation("uInstanceOffset");
            _locShadowAlphaMask = shadowShader.GetUniformLocation("uAlphaMask");
            _locShadowHasOpacity = shadowShader.GetUniformLocation("uHasOpacityMask");
            _locShadowAlphaCutoff = shadowShader.GetUniformLocation("uAlphaCutoff");
            shadowShader.SetUniform("diffuse0", 0);
            shadowShader.SetUniform("opacityMask", 1);
        }
        LastShadowBoundGeometry = null;
        _lastShadowAlphaMask = -1;
        ShaderProgram.SetUniformLoc(_locShadowInstanced, 1);
    }

    public static void EndShadowInstancedPass()
    {
        LastShadowBoundGeometry = null;
        _lastShadowAlphaMask = -1;
    }

    public SharedStaticMeshGeometry? SharedGeometry => _sharedGeometry;
    public RenderMaterial? PrimaryMaterial => Materials.Length > 0 ? Materials[0] : null;
    public bool CanBatchInstance => _sharedGeometry is not null && !_isLandscape && IndexCount > 0 && Sections.Count > 0;

    public bool HasSameMaterialsAs(StaticMeshRenderer other)
    {
        if (ReferenceEquals(Materials, other.Materials)) return true;
        if (Materials.Length != other.Materials.Length) return false;
        for (var i = 0; i < Materials.Length; i++)
        {
            if (!ReferenceEquals(Materials[i], other.Materials[i]))
                return false;
        }
        return true;
    }

    public SharedStaticMeshGeometry? GetActiveLodGeometry(int lodTier)
    {
        if (_sharedGeometry is null) return null;
        return lodTier switch
        {
            2 => _sharedGeometry.FarLodGeometry ?? _sharedGeometry.MidLodGeometry ?? _sharedGeometry,
            1 => _sharedGeometry.MidLodGeometry ?? _sharedGeometry.FarLodGeometry ?? _sharedGeometry,
            _ => _sharedGeometry
        };
    }

    public void BeginInstancedPass(CameraComponent camera)
    {
        var settings = Core.Scene.CurrentRenderSettings;
        _instancedPassCullEnabled = settings.BackfaceCulling;
        if (_instancedPassCullEnabled)
            GL.Enable(EnableCap.CullFace);
        else
            GL.Disable(EnableCap.CullFace);

        _instancedPassMirrored = false;
        GL.FrontFace(FrontFaceDirection.Ccw);

        _instancedPassWireframe = settings.ViewMode == Core.ERenderViewMode.Wireframe;
        if (_instancedPassWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        RenderShader(camera);
        if (!ReferenceEquals(_cachedInstancedShader, Shader))
        {
            _cachedInstancedShader = Shader;
            _locInstOffset = Shader.GetUniformLocation("uInstanceOffset");
        }
        Shader.SetUniform("uInstanced", 1);
        // When BackfaceCulling is OFF, mirrored & non-mirrored instances are merged in 1 batch with GL.FrontFace=CCW,
        // so shader.frag flips gl_FrontFacing for fMirrorFlip < 0 to preserve true outward normals!
        Shader.SetUniform("uMirroredUsesCcw", _instancedPassCullEnabled ? 0 : 1);
    }

    public static void EndInstancedPass()
    {
        if (_instancedPassMirrored)
        {
            GL.FrontFace(FrontFaceDirection.Ccw);
            _instancedPassMirrored = false;
        }
        if (_instancedPassWireframe)
        {
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            _instancedPassWireframe = false;
        }
        if (!_instancedPassCullEnabled)
        {
            GL.Enable(EnableCap.CullFace);
            _instancedPassCullEnabled = true;
        }
    }

    public void RenderInstancedBatch(CameraComponent camera, int instanceOffset, int instanceCount, bool isMirrored = false, int lodTier = 0)
    {
        var activeGeom = GetActiveLodGeometry(lodTier);
        if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0 || instanceCount <= 0) return;

        var settings = Core.Scene.CurrentRenderSettings;
        var globalCull = settings.BackfaceCulling;
        // When BackfaceCulling is ON, mirrored batches are split and MUST always sync GL.FrontFace so gl_FrontFacing stays exact (even on two-sided sections)!
        if (globalCull && isMirrored != _instancedPassMirrored)
        {
            _instancedPassMirrored = isMirrored;
            GL.FrontFace(isMirrored ? FrontFaceDirection.Cw : FrontFaceDirection.Ccw);
        }

        ShaderProgram.SetUniformLoc(_locInstOffset, instanceOffset);

        var inMega = activeGeom.IsInMegaBuffer;
        if (inMega)
        {
            if (LastBoundGeometry is not null || !StaticMeshMegaBuffer.IsInitialized)
            {
                StaticMeshMegaBuffer.BindVao();
                LastBoundGeometry = null;
            }
            else
            {
                StaticMeshMegaBuffer.BindVao();
            }
        }
        else if (!ReferenceEquals(LastBoundGeometry, activeGeom))
        {
            activeGeom.VertexArray.Bind();
            LastBoundGeometry = activeGeom;
        }

        var texturesOn = settings.UseTextures && settings.ViewMode != Core.ERenderViewMode.Solid;

        var secCount = activeGeom.Sections.Count;
        for (var si = 0; si < secCount; si++)
        {
            var section = activeGeom.Sections[si];
            if (section.FaceCount <= 0) continue;
            var wantCull = globalCull;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || mat.IsShadowProxy) continue;
                if (mat.IsMasked || mat.IsTranslucent)
                    wantCull = false;

                if (!ReferenceEquals(LastBoundMaterial, mat))
                {
                    mat.SetUniformsCached(Shader);
                    if (texturesOn)
                        mat.Bind();
                    LastBoundMaterial = mat;
                }
            }
            if (wantCull != _instancedPassCullEnabled)
            {
                _instancedPassCullEnabled = wantCull;
                if (wantCull)
                {
                    GL.Enable(EnableCap.CullFace);
                    if (isMirrored != _instancedPassMirrored)
                    {
                        _instancedPassMirrored = isMirrored;
                        GL.FrontFace(isMirrored ? FrontFaceDirection.Cw : FrontFaceDirection.Ccw);
                    }
                }
                else
                {
                    GL.Disable(EnableCap.CullFace);
                }
            }
            if (inMega)
            {
                var idxPtr = new IntPtr((long)(activeGeom.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsInstancedBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, instanceCount, activeGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElementsInstanced(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr, instanceCount);
            }
        }
    }

    public static int ComputeDistanceLodTier(in Vector3 camPos, in Vector3 objPos, float lodDist)
    {
        var dx = objPos.X - camPos.X;
        var dy = objPos.Y - camPos.Y;
        var dz = objPos.Z - camPos.Z;
        var distSq = dx * dx + dy * dy + dz * dz;
        var farThreshold = MathF.Max(lodDist, 40f);
        if (distSq > farThreshold * farThreshold) return 2;
        var midThreshold = farThreshold * 0.45f;
        if (distSq > midThreshold * midThreshold) return 1;
        return 0;
    }

    public static void ResetFrameBindCache()
    {
        LastBoundGeometry = null;
        LastBoundMaterial = null;
        RenderMaterial.ResetUniformStateCache();
        Data.Textures.Texture.ResetUnitBindCache();
    }

    public static void UploadPerFrameMdiUniforms(ShaderProgram mdiShader, CameraComponent camera, bool mirroredUsesCcw)
    {
        var settings = Core.Scene.CurrentRenderSettings;
        mdiShader.Use();
        mdiShader.SetMatrix4("uView", ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix());
        mdiShader.SetMatrix4("uProjection", ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix());
        mdiShader.SetUniform3("fCameraDirection", camera.Forward);
        mdiShader.SetUniform3("fCameraPosition", camera.WorldPosition);
        mdiShader.SetUniform("uViewMode", (int)settings.ViewMode);
        mdiShader.SetUniform("uUseTextures", settings.UseTextures ? 1 : 0);
        mdiShader.SetUniform("uUseNormalMaps", settings.UseNormalMaps ? 1 : 0);
        mdiShader.SetUniform("uTextureMipMode", settings.TextureMipMode);
        mdiShader.SetUniform("uEnableSubsurface", settings.EnableSubsurface ? 1 : 0);
        mdiShader.SetUniform("uEnableCelShading", settings.EnableCelShading ? 1 : 0);
        mdiShader.SetUniform("uEnableRimLight", settings.EnableRimLight ? 1 : 0);
        mdiShader.SetUniform("uRimLightStrength", settings.RimLightStrength);
        mdiShader.SetUniform("uEnableAlphaMask", settings.EnableAlphaMask ? 1 : 0);
        mdiShader.SetUniform("uLightIntensity", settings.LightIntensity);
        mdiShader.SetUniform("uSceneSaturation", settings.SceneSaturation);
        mdiShader.SetUniform("uMirroredUsesCcw", mirroredUsesCcw ? 1 : 0);
        mdiShader.SetUniform("uFogDensity", settings.EnableFog ? settings.FogDensity : 0.0f);
        mdiShader.SetUniform3("uFogColor", settings.BackgroundColor);
        mdiShader.SetUniform("uIsWorldScene", settings.IsWorldScene ? 1 : 0);

        var shadowMap = Core.Scene.ActiveShadowMap;
        var shadowsOn = settings.EnableShadows && shadowMap is { IsReady: true };
        mdiShader.SetUniform("uEnableShadows", shadowsOn ? 1 : 0);
        if (shadowsOn)
        {
            mdiShader.SetMatrix4("uLightSpaceMatrix", shadowMap!.LightSpaceMatrix);
            mdiShader.SetMatrix4("uLightSpaceMatrixFar", shadowMap.FarLightSpaceMatrix);
            mdiShader.SetUniform("uShadowMap", Core.ShadowMap.ShadowTextureUnitIndex);
        }

        var hasRvt = settings.IsWorldScene && Core.Scene.ActiveRvtTexture is not null;
        var rvtOn = settings.EnableRvtTerrainBlend && hasRvt;
        mdiShader.SetUniform("uEnableRvtBlend", rvtOn ? 1 : 0);
        if (hasRvt)
        {
            mdiShader.SetUniform("uRvtMap", Core.Scene.RvtTextureUnitIndex);
            mdiShader.SetUniform4("uRvtParams", Core.Scene.ActiveRvtParams);
            mdiShader.SetUniform("uRvtRotateGrid", Core.Scene.ActiveRvtRotateGrid ? 1 : 0);
            mdiShader.SetUniform("uRvtTerrainBrightness", settings.TerrainBrightness);
            mdiShader.SetUniform("uRvtTerrainSaturation", settings.TerrainSaturation);
            mdiShader.SetUniform("uRvtGrassBrightness", settings.TerrainGrassBrightness);
        }
        else
        {
            mdiShader.SetUniform4("uRvtParams", Vector4.Zero);
        }
    }

    protected override void RenderGeometry(CameraComponent camera)
    {
        if (IndexCount == 0 || Sections.Count == 0) return;

        var settings = Core.Scene.CurrentRenderSettings;
        var activeGeom = _sharedGeometry;
        if (activeGeom is not null && settings.IsWorldScene)
        {
            var lodTier = settings.ObjectLodMode switch
            {
                2 => 2,
                1 => 0,
                _ => ComputeDistanceLodTier(camera.WorldPosition, Component.WorldPosition, settings.LodDistance)
            };
            activeGeom = GetActiveLodGeometry(lodTier);
        }

        var activeSections = activeGeom?.Sections ?? Sections;
        var inMega = activeGeom is { IsInMegaBuffer: true };

        if (activeGeom is not null)
        {
            if (inMega)
            {
                StaticMeshMegaBuffer.BindVao();
                LastBoundGeometry = null;
            }
            else if (!ReferenceEquals(LastBoundGeometry, activeGeom))
            {
                activeGeom.VertexArray.Bind();
                LastBoundGeometry = activeGeom;
            }
        }
        else
        {
            VertexArray.Bind();
            LastBoundGeometry = null;
        }

        var globalCull = settings.BackfaceCulling;
        var texturesOn = settings.UseTextures && settings.ViewMode != Core.ERenderViewMode.Solid;

        foreach (var section in activeSections)
        {
            var twoSided = false;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || mat.IsShadowProxy) continue;
                twoSided = mat.IsMasked || mat.IsTranslucent;
                if (twoSided && globalCull)
                    GL.Disable(EnableCap.CullFace);

                if (texturesOn || _isLandscape)
                {
                    if (!ReferenceEquals(LastBoundMaterial, mat))
                    {
                        mat.SetUniforms(Shader);
                        mat.Bind();
                        LastBoundMaterial = mat;
                    }
                }
            }
            if (inMega)
            {
                var idxPtr = new IntPtr((long)(activeGeom!.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, activeGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
            }
            if (twoSided && globalCull)
                GL.Enable(EnableCap.CullFace);
        }
    }

    public override void RenderShadow(ShaderProgram shadowShader)
    {
        if (IndexCount == 0 || Sections.Count == 0) return;

        shadowShader.SetUniform("uInstanced", 0);
        shadowShader.SetMatrix4("uTransform", Component.WorldMatrix);

        var shadowGeom = Core.Scene.CurrentRenderSettings.IsWorldScene
            ? GetActiveLodGeometry(2)
            : _sharedGeometry;
        var shadowSections = shadowGeom?.Sections ?? Sections;
        var inMega = shadowGeom is { IsInMegaBuffer: true };

        if (shadowGeom is not null)
        {
            if (inMega)
                StaticMeshMegaBuffer.BindVao();
            else
                shadowGeom.VertexArray.Bind();
        }
        else
            VertexArray.Bind();

        var alphaMaskEnabled = Core.Scene.CurrentRenderSettings.EnableAlphaMask;

        foreach (var section in shadowSections)
        {
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor) continue;

                // ShadowProxy meshes cast solid opaque shadows even though they are invisible in the color pass!
                var useMask = alphaMaskEnabled && mat.IsMasked && !mat.IsShadowProxy;
                shadowShader.SetUniform("uAlphaMask", useMask ? 1 : 0);
                if (useMask)
                {
                    var hasOpacity = mat.OpacityMask is not null;
                    shadowShader.SetUniform("uHasOpacityMask", hasOpacity ? 1 : 0);
                    shadowShader.SetUniform("uAlphaCutoff", mat.AlphaCutoff);
                    shadowShader.SetUniform("diffuse0", 0);
                    shadowShader.SetUniform("opacityMask", 1);
                    (mat.Diffuse[0] ?? RenderMaterial.DefaultDiffuse.Value).Bind(TextureUnit.Texture0);
                    (mat.OpacityMask ?? RenderMaterial.DefaultDiffuse.Value).Bind(TextureUnit.Texture1);
                }
            }
            else
            {
                shadowShader.SetUniform("uAlphaMask", 0);
            }

            if (inMega)
            {
                var idxPtr = new IntPtr((long)(shadowGeom!.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, shadowGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
            }
        }
    }

    public void RenderShadowInstancedBatch(ShaderProgram shadowShader, int instanceOffset, int instanceCount, int lodTier = 0)
    {
        var activeGeom = GetActiveLodGeometry(lodTier);
        if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0 || instanceCount <= 0) return;

        ShaderProgram.SetUniformLoc(_locShadowInstOffset, instanceOffset);
        var inMega = activeGeom.IsInMegaBuffer;
        if (inMega)
        {
            StaticMeshMegaBuffer.BindVao();
            LastShadowBoundGeometry = null;
        }
        else if (!ReferenceEquals(LastShadowBoundGeometry, activeGeom))
        {
            activeGeom.VertexArray.Bind();
            LastShadowBoundGeometry = activeGeom;
        }

        var alphaMaskEnabled = Core.Scene.CurrentRenderSettings.EnableAlphaMask;
        var secCount = activeGeom.Sections.Count;
        for (var si = 0; si < secCount; si++)
        {
            var section = activeGeom.Sections[si];
            if (section.FaceCount <= 0) continue;
            var wantMask = 0;
            RenderMaterial? maskMat = null;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsImpostor || (mat.IsTranslucent && !mat.IsShadowProxy)) continue;

                if (alphaMaskEnabled && mat.IsMasked && !mat.IsShadowProxy)
                {
                    wantMask = 1;
                    maskMat = mat;
                }
            }

            if (wantMask != _lastShadowAlphaMask)
            {
                ShaderProgram.SetUniformLoc(_locShadowAlphaMask, wantMask);
                _lastShadowAlphaMask = wantMask;
            }

            if (maskMat is not null)
            {
                ShaderProgram.SetUniformLoc(_locShadowHasOpacity, maskMat.OpacityMask is not null ? 1 : 0);
                ShaderProgram.SetUniformLoc(_locShadowAlphaCutoff, maskMat.AlphaCutoff);
                (maskMat.Diffuse[0] ?? RenderMaterial.DefaultDiffuse.Value).Bind(TextureUnit.Texture0);
                if (maskMat.OpacityMask is not null)
                    maskMat.OpacityMask.Bind(TextureUnit.Texture1);
            }

            if (inMega)
            {
                var idxPtr = new IntPtr((long)(activeGeom.MegaFirstIndex + section.FirstFaceIndex) * sizeof(uint));
                GL.DrawElementsInstancedBaseVertex(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, idxPtr, instanceCount, activeGeom.MegaBaseVertex);
            }
            else
            {
                GL.DrawElementsInstanced(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr, instanceCount);
            }
        }
    }

    public void ApplyLoadedMaterials(
        Dictionary<string, RenderMaterial> loadedByPath,
        Func<string, int, List<(string Path, int Index)>, RenderMaterial?>? resolveWithTextureData = null)
    {
        if (DeferredMaterialPaths is null) return;
        var paths = DeferredMaterialPaths;
        var tdPaths = DeferredTextureDataPaths;
        if (paths.Length == 1)
        {
            RenderMaterial mat0 = SharedDefaultMaterial.Value;
            if (paths[0] is { Length: > 0 } p0)
            {
                if (tdPaths is { Count: > 0 } && resolveWithTextureData is not null
                    && resolveWithTextureData(p0, 0, tdPaths) is { } tdMat0)
                {
                    mat0 = tdMat0;
                }
                else if (loadedByPath.TryGetValue(p0, out var found0))
                {
                    mat0 = found0;
                }
            }
            Materials = mat0.SingleArray;
            DeferredMaterialPaths = null;
            DeferredTextureDataPaths = null;
            return;
        }

        var mats = new RenderMaterial[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            if (paths[i] is { Length: > 0 } p)
            {
                if (tdPaths is { Count: > 0 } && resolveWithTextureData is not null
                    && resolveWithTextureData(p, i, tdPaths) is { } tdMat)
                {
                    mats[i] = tdMat;
                }
                else if (loadedByPath.TryGetValue(p, out var found))
                {
                    mats[i] = found;
                }
                else
                {
                    mats[i] = SharedDefaultMaterial.Value;
                }
            }
            else
            {
                mats[i] = SharedDefaultMaterial.Value;
            }
        }
        Materials = mats;
        DeferredMaterialPaths = null;
        DeferredTextureDataPaths = null;
    }

    public override void Destroy()
    {
        if (_sharedGeometry is not null)
        {
            // Shared GPU geometry is owned by StaticMeshGeometryCache and freed on scene clear
            return;
        }

        base.Destroy();
    }
}
