using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Data.Buffers;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Shared.Options;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Renderers;

public sealed record SkeletalMeshSnapshot(
    global::CUE4Parse.UE4.Objects.Core.Math.FBox BoundingBox,
    float[] Vertices,
    uint[] Indices,
    List<Section> Sections,
    SkeletonSnapshot Skeleton);

public class SkeletalMeshRenderer : MeshRenderer
{
    private const int InfluenceSlots = 8;

    public List<Section> Sections = [];
    public RenderMaterial[] Materials = [];
    public static string? LastAnimPlayError { get; set; }
    public SkeletalPoseEvaluator Pose;
    public bool HasCoreBodySkeleton { get; }
    public int MorphTargetsApplied { get; }
    public event Action<float>? AfterAnimationUpdate;
    public Func<IReadOnlyList<(Vector3 Center, float Radius)>>? ExternalColliderProvider { get; set; }

    private SSBO<Matrix4> _boneBuffer = new();
    private bool _isBoneBufferInitialized;
    private Matrix4[] _uploadBones = [];
    private bool _hasToonSections;
    private static ShaderProgram? _toonOutlineShader;

    public SkeletalMeshRenderer(
        USkeletalMesh skeletalMesh,
        UAnimationAsset? animation = null,
        int lodLevel = 0,
        Dictionary<int, UMaterialInterface>? overrideMaterials = null,
        Dictionary<string, UMaterialInterface>? swapMaterials = null,
        IReadOnlyDictionary<string, float>? activeMorphTargets = null)
        : base(ShaderProgram.GetOrCreate("skinned", "shader"))
    {
        using var convertedMesh = new SkeletalMeshDto(skeletalMesh, SharedExportOptions.Default);
        if (convertedMesh.LODs.Count == 0)
        {
            throw new RenderingXException("Failed to convert skeletal mesh.");
        }

        BoundingBox = convertedMesh.Bounds;

        var refPose = skeletalMesh.ReferenceSkeleton.FinalRefBonePose;
        Pose = new SkeletalPoseEvaluator(convertedMesh.Bones, refPose, skeletalMesh.ReferenceSkeleton);
        skeletalMesh.Skeleton.TryLoad<USkeleton>(out var loadedSkel);
        Pose.LoadSockets(loadedSkel, skeletalMesh);
        HasCoreBodySkeleton = Pose.HasBone("pelvis") || Pose.HasBone("spine_01");
        _uploadBones = new Matrix4[Pose.BoneCount];
        Array.Fill(_uploadBones, Matrix4.Identity);

        var lod = convertedMesh.LODs[Math.Min(lodLevel, convertedMesh.LODs.Count - 1)];

        Indices = lod.Indices;

        var vertices = lod.Vertices;
        var extraUVs = lod.ExtraUvs;
        var vertColors = lod.VertexColors is { Length: > 0 } ? lod.VertexColors[0].Colors : null;

        global::CUE4Parse.UE4.Objects.Core.Math.FVector[]? morphOffsets = null;
        if (activeMorphTargets is { Count: > 0 } && skeletalMesh.MorphTargets.Length > 0)
        {
            try
            {
                skeletalMesh.PopulateMorphTargetVerticesData();
                foreach (var mtRef in skeletalMesh.MorphTargets)
                {
                    var mtName = mtRef?.ResolvedObject?.Name.Text;
                    if (string.IsNullOrEmpty(mtName) || !activeMorphTargets.TryGetValue(mtName, out var weight) || MathF.Abs(weight) <= 0.001f)
                        continue;
                    if (mtRef?.TryLoad<UMorphTarget>(out var mt) != true || mt?.MorphLODModels is null)
                        continue;
                    var mLodIdx = Math.Min(lodLevel, mt.MorphLODModels.Length - 1);
                    if (mLodIdx < 0 || mt.MorphLODModels[mLodIdx]?.Vertices is not { Length: > 0 } deltas)
                        continue;

                    morphOffsets ??= new global::CUE4Parse.UE4.Objects.Core.Math.FVector[vertices.Length];
                    for (var di = 0; di < deltas.Length; di++)
                    {
                        var delta = deltas[di];
                        if (delta.SourceIdx < (uint)morphOffsets.Length)
                            morphOffsets[delta.SourceIdx] += delta.PositionDelta * weight;
                    }
                    MorphTargetsApplied++;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning("Failed to apply morph targets on {Mesh}: {Message}", skeletalMesh.Name, ex.Message);
            }
        }
        
        var buildVertices = new List<float>(vertices.Length * 33);

        for (var vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++)
        {
            var vertex = vertices[vertexIndex];
            var position = morphOffsets is not null
                ? (vertex.Position + morphOffsets[vertexIndex]) * 0.01f
                : vertex.Position * 0.01f;
            var normal = vertex.Normal;
            var tangent = vertex.Tangent;
            var uv = vertex.Uv;
            var materialLayer = extraUVs.Length > 0 ? extraUVs[0][vertexIndex].U : 0;
            var normalW = normal.W < 0f ? -1f : 1f;
            var vc = vertColors is not null && vertexIndex < vertColors.Length
                ? vertColors[vertexIndex]
                : new global::CUE4Parse.UE4.Objects.Core.Math.FColor(255, 255, 255, 255);

            buildVertices.AddRange([
                position.X, position.Z, position.Y,
                normal.X, normal.Z, normal.Y, normalW,
                tangent.X, tangent.Z, tangent.Y,
                uv.U, uv.V,
                materialLayer,
                vc.R / 255f, vc.G / 255f, vc.B / 255f, vc.A / 255f
            ]);

            PackInfluences(vertex, buildVertices);
        }

        Vertices = buildVertices.ToArray();

        var sections = lod.Sections;
        var maxMatIndex = sections.Length > 0 ? sections.Max(s => s.MaterialIndex) + 1 : 0;
        Materials = new RenderMaterial[Math.Max(sections.Length, maxMatIndex)];
        for (var i = 0; i < Materials.Length; i++)
            Materials[i] = new RenderMaterial();

        for (var sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
        {
            var section = sections[sectionIndex];
            if (section.IsDisabled) continue;
            Sections.Add(new Section(section.MaterialIndex, section.NumFaces * 3, section.FirstIndex));

            UMaterialInterface? resolvedMaterial = null;
            if (overrideMaterials is not null && overrideMaterials.TryGetValue(section.MaterialIndex, out var slotOverride))
            {
                resolvedMaterial = slotOverride;
            }
            else if (section.MaterialIndex >= 0 && section.MaterialIndex < skeletalMesh.Materials.Length
                     && (skeletalMesh.Materials[section.MaterialIndex]?.TryLoad(out var sectionMaterial) ?? false)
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
                Materials[section.MaterialIndex] = MaterialCache.GetOrCreate(resolvedMaterial);
            }
        }

        if (animation is not null)
        {
            Play(animation, skeletalMesh);
        }
    }

    public SkeletalMeshRenderer(SkeletalMeshSnapshot snapshot, RenderMaterial[] materials)
        : base(ShaderProgram.GetOrCreate("skinned", "shader"))
    {
        BoundingBox = snapshot.BoundingBox;
        Pose = new SkeletalPoseEvaluator(snapshot.Skeleton);
        HasCoreBodySkeleton = snapshot.Skeleton.HasCoreBodySkeleton;
        _uploadBones = new Matrix4[Pose.BoneCount];
        Array.Fill(_uploadBones, Matrix4.Identity);
        Vertices = snapshot.Vertices;
        Indices = snapshot.Indices;
        Sections = new List<Section>(snapshot.Sections);
        Materials = materials.Length > 0 ? materials : [];
    }

    public bool TryExportSnapshot(out SkeletalMeshSnapshot snapshot)
    {
        if (!TryReadBackBuffers(out var verts, out var inds) || verts.Length == 0 || inds.Length == 0)
        {
            snapshot = null!;
            return false;
        }
        snapshot = new SkeletalMeshSnapshot(
            BoundingBox,
            verts,
            inds,
            new List<Section>(Sections),
            Pose.ExportSkeletonSnapshot());
        return true;
    }

    public void PlayBaked(BakedAnimClip clip, bool loop = true, float speed = 1f)
    {
        Pose.PlayBaked(clip, loop, speed);
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public void Play(UAnimationAsset animation, USkeletalMesh mesh, bool loop = true, float speed = 1f)
    { 
        var animationSkeleton = animation.Skeleton.Load<USkeleton>()
                                ?? mesh.Skeleton.Load<USkeleton>()
                                ?? throw new RenderingXException("Could not resolve a skeleton for animation playback.");

        Pose.Play(animation, animationSkeleton, loop, speed);
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public void Play(CAnimSequence sequence, bool loop = true, float speed = 1f)
    {
        Pose.Play(sequence, loop, speed);
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public void Stop()
    {
        Pose.Stop();
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public void Pause() => Pose.Pause();

    public void Resume() => Pose.Resume();

    public void Seek(float timeSeconds)
    {
        Pose.Seek(timeSeconds);
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public void JumpToSection(int index)
    {
        Pose.JumpToSection(index);
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public void JumpToSection(string name)
    {
        Pose.JumpToSection(name);
        UploadBoneMatrices(Pose.SkinMatrices);
    }

    public override void Initialize()
    {
        base.Initialize();

        _boneBuffer.Generate();
        _isBoneBufferInitialized = true;
        UploadBoneMatrices(Pose.SkinMatrices);

        foreach (var material in Materials)
        {
            Shader.Use();
            material.SetUniforms(Shader);
        }
        RefreshToonFlag();
    }

    private void RefreshToonFlag()
    {
        _hasToonSections = false;
        for (var i = 0; i < Sections.Count; i++)
        {
            if (Materials.Length == 0) break;
            var mat = Materials[Math.Clamp(Sections[i].MaterialIndex, 0, Materials.Length - 1)];
            if (mat.ShadingModelId == RenderMaterial.ShadingModelToon && !mat.IsTranslucent && !mat.IsShadowProxy)
            {
                _hasToonSections = true;
                break;
            }
        }
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);

        var needsUpload = false;
        if (Pose.Sequence is not null || Pose.ActiveBakedClip is not null)
        {
            if (Pose.IsPlaying)
            {
                Pose.Update(deltaTime);
                needsUpload = true;
            }
            else if ((Core.Scene.CurrentRenderSettings.EnableDynamicBones && Pose.DynamicBones.DynamicBoneCount > 0)
                     || (Core.Scene.CurrentRenderSettings.FacialAnimations && Pose.FacialEvaluator is not null))
            {
                // Keep natural blinking & dynamic bones alive even when an emote is paused or finished!
                Pose.AdvanceWallClock(deltaTime);
                Pose.SampleCurrent();
                needsUpload = true;
            }
        }
        else if ((Core.Scene.CurrentRenderSettings.FacialAnimations && Pose.FacialEvaluator is not null)
                 || (Core.Scene.CurrentRenderSettings.EnableDynamicBones && Pose.DynamicBones.DynamicBoneCount > 0))
        {
            Pose.Update(deltaTime);
            needsUpload = true;
        }

        if (needsUpload)
        {
            var settings = Core.Scene.CurrentRenderSettings;
            var worldMat = Component?.WorldMatrix ?? Matrix4.Identity;
            var extColliders = ExternalColliderProvider?.Invoke();
            Pose.SolveDynamicBones(deltaTime, worldMat, extColliders, settings.EnableDynamicBones, settings.DynamicBonesStrength);
            UploadBoneMatrices(Pose.SkinMatrices);
        }

        AfterAnimationUpdate?.Invoke(deltaTime);
    }

    public void RefreshGroundOffsetFromSource()
    {
        if (Pose.SyncGroundOffsetFromSource())
            UploadBoneMatrices(Pose.SkinMatrices);
    }

    private void UploadBoneMatrices(Matrix4[] skinMatrices)
    {
        for (var i = 0; i < skinMatrices.Length; i++)
            _uploadBones[i] = Matrix4.Transpose(skinMatrices[i]);

        if (_isBoneBufferInitialized)
            _boneBuffer.Fill(_uploadBones);
    }

    protected override void BuildMesh()
    {
        RegisterAttribute("Position", 3, VertexAttribPointerType.Float);
        RegisterAttribute("Normal", 4, VertexAttribPointerType.Float);
        RegisterAttribute("Tangent", 3, VertexAttribPointerType.Float);
        RegisterAttribute("TexCoord", 2, VertexAttribPointerType.Float);
        RegisterAttribute("MaterialLayer", 1, VertexAttribPointerType.Float);
        RegisterAttribute("VertexColor", 4, VertexAttribPointerType.Float);
        RegisterAttribute("BoneIndices0", 4, VertexAttribPointerType.Float);
        RegisterAttribute("BoneIndices1", 4, VertexAttribPointerType.Float);
        RegisterAttribute("BoneWeights0", 4, VertexAttribPointerType.Float);
        RegisterAttribute("BoneWeights1", 4, VertexAttribPointerType.Float);

        base.BuildMesh();
    }

    protected override void RenderShader(CameraComponent camera)
    {
        base.RenderShader(camera);

        _boneBuffer.BindBufferBase();
    }

    public override void RenderShadow(ShaderProgram shadowShader)
    {
        if (IndexCount == 0 || Sections.Count == 0 || VertexArray is null) return;

        _boneBuffer.BindBufferBase();
        shadowShader.SetUniform("uInstanced", 0);
        shadowShader.SetUniform("uSkinned", 1);
        shadowShader.SetMatrix4("uTransform", Component.WorldMatrix);
        shadowShader.SetUniform("uAlphaMask", 0);
        VertexArray.Bind();

        foreach (var section in Sections)
        {
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                // Skip translucent glass (windshields/lenses) & shadow proxies so studio light illuminates car interiors cleanly!
                if (mat.IsTranslucent || mat.IsShadowProxy)
                    continue;
            }
            GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
        }

        shadowShader.SetUniform("uSkinned", 0);
    }

    public bool DeferTranslucentPass { get; set; }
    public bool HasTranslucentSections { get; private set; }
    private bool _onlyTranslucentPass;

    private void RenderTranslucentSections(bool globalCull)
    {
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.DepthMask(false);
        if (globalCull)
            GL.Disable(EnableCap.CullFace);

        foreach (var section in Sections)
        {
            var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
            if (!mat.IsTranslucent || mat.IsShadowProxy) continue;
            if (mat.IsAdditive)
                GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.One, BlendingFactor.Zero, BlendingFactor.One);
            else
                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            mat.SetUniforms(Shader);
            mat.Bind();
            GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
        }

        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        if (globalCull)
            GL.Enable(EnableCap.CullFace);
    }

    public void RenderDeferredTranslucent(CameraComponent camera)
    {
        if (!HasTranslucentSections || IndexCount == 0 || Sections.Count == 0 || Materials.Length == 0)
            return;

        _onlyTranslucentPass = true;
        try
        {
            Render(camera);
        }
        finally
        {
            _onlyTranslucentPass = false;
        }
    }

    protected override void RenderGeometry(CameraComponent camera)
    {
        if (IndexCount == 0 || Sections.Count == 0) return;

        VertexArray.Bind();
        var globalCull = Core.Scene.CurrentRenderSettings.BackfaceCulling;
        if (_onlyTranslucentPass)
        {
            RenderTranslucentSections(globalCull);
            return;
        }
        var hasTranslucent = false;

        // Pass 1: Opaque and alpha-masked sections (write depth)
        foreach (var section in Sections)
        {
            var twoSided = false;
            if (Materials.Length > 0)
            {
                var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (mat.IsShadowProxy) continue;
                if (mat.IsTranslucent)
                {
                    hasTranslucent = true;
                    continue;
                }
                twoSided = mat.IsMasked || mat.IsTwoSidedFoliage || mat.IsTwoSided;
                if (twoSided && globalCull)
                    GL.Disable(EnableCap.CullFace);
                mat.SetUniforms(Shader);
                mat.Bind();
            }
            GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);

            // Real 5-shell extruded 3D fur pass for Sidekick materials with cooked UseFurShells + FurShellMap!
            if (Materials.Length > 0)
            {
                var vm = Core.Scene.CurrentRenderSettings.ViewMode;
                var furMat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
                if (furMat.IsCompanionFurShell && furMat.FurShellMap is not null
                    && vm is Core.ERenderViewMode.Lit or Core.ERenderViewMode.Unlit or Core.ERenderViewMode.Normals)
                {
                    furMat.FurShellMap.Bind(TextureUnit.Texture12);
                    const int shells = 5;
                    for (var si = 1; si <= shells; si++)
                    {
                        var layerFrac = si / (float)shells;
                        Shader.SetUniform("uShellOffset", furMat.FurShellMaxLength * layerFrac);
                        Shader.SetUniform("uShellLayer", layerFrac);
                        GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
                    }
                    Shader.SetUniform("uShellOffset", 0f);
                    Shader.SetUniform("uShellLayer", 0f);
                }
            }

            if (twoSided && globalCull)
                GL.Enable(EnableCap.CullFace);
        }

        HasTranslucentSections = hasTranslucent;

        // Inverted-hull ink outlines ONLY for ShadingModelToon (6) anime characters (0 cost when no Toon section exists!).
        if (_hasToonSections
            && Core.Scene.CurrentRenderSettings.ViewMode == Core.ERenderViewMode.Lit
            && !Core.Scene.CurrentRenderSettings.EnableCelShading
            && Core.Scene.CurrentRenderSettings.ToonOutlineThickness > 0.01f)
        {
            RenderToonOutlines(camera, globalCull);
        }

        // Pass 2: Translucent sections (car windows, water/slime skins, headlight lenses, glass visors, FX).
        // When MeshRenderSystem defers this pass, it runs AFTER GridRenderer so the floor grid never cuts through translucent skins!
        if (hasTranslucent && !DeferTranslucentPass)
            RenderTranslucentSections(globalCull);
    }

    private void RenderToonOutlines(CameraComponent camera, bool globalCull)
    {
        if (_toonOutlineShader is null)
        {
            _toonOutlineShader = ShaderProgram.GetOrCreate("toon_outline", "toon_outline");
            _toonOutlineShader.Generate();
            _toonOutlineShader.Link();
        }
        else if (!_toonOutlineShader.IsLinked)
        {
            _toonOutlineShader.Generate();
            _toonOutlineShader.Link();
        }
        if (!_toonOutlineShader.IsLinked) return;

        var view = ActiveFrameId != 0 ? CachedViewMatrix : camera.ViewMatrix();
        var proj = ActiveFrameId != 0 ? CachedProjectionMatrix : camera.ProjectionMatrix();
        _toonOutlineShader.Use();
        _toonOutlineShader.SetMatrix4("uTransform", Component.WorldMatrix);
        _toonOutlineShader.SetMatrix4("uView", view);
        _toonOutlineShader.SetMatrix4("uProjection", proj);
        _toonOutlineShader.SetUniform3("uCameraPosition", camera.WorldPosition);
        _toonOutlineShader.SetUniform("uHdrActive", Core.Scene.IsHdrActive ? 1 : 0);
        _toonOutlineShader.SetUniform("uOutlineScale", Core.Scene.CurrentRenderSettings.ToonOutlineThickness);
        _toonOutlineShader.SetUniform("diffuse0", 0);
        _boneBuffer.BindBufferBase();

        GL.Enable(EnableCap.CullFace);
        GL.CullFace(TriangleFace.Front);
        GL.DepthMask(true);

        foreach (var section in Sections)
        {
            var mat = Materials[Math.Clamp(section.MaterialIndex, 0, Materials.Length - 1)];
            if (mat.ShadingModelId != RenderMaterial.ShadingModelToon || mat.IsTranslucent || mat.IsShadowProxy)
                continue;
            var diffTex = mat.Diffuse[0] ?? RenderMaterial.DefaultDiffuse.Value;
            diffTex.Bind(TextureUnit.Texture0);
            _toonOutlineShader.SetUniform("uHasAlphaMask", mat.IsMasked ? 1 : 0);
            _toonOutlineShader.SetUniform("uAlphaCutoff", mat.AlphaCutoff);
            _toonOutlineShader.SetUniform3("uBaseColorTint", mat.BaseColorTint);
            GL.DrawElements(PrimitiveType.Triangles, section.FaceCount, DrawElementsType.UnsignedInt, section.FirstFaceIndexPtr);
        }

        GL.CullFace(TriangleFace.Back);
        if (!globalCull)
            GL.Disable(EnableCap.CullFace);

        // Restore primary skinned shader for any subsequent translucent pass in the same draw
        Shader.Use();
        _boneBuffer.BindBufferBase();
    }

    public override void Destroy()
    {
        base.Destroy();
        if (_isBoneBufferInitialized)
        {
            _boneBuffer.Delete();
            _isBoneBufferInitialized = false;
        }
    }

    private static void PackInfluences(SkinnedMeshVertex vertex, List<float> buildVertices)
    {
        Span<float> indices = stackalloc float[InfluenceSlots];
        Span<float> weights = stackalloc float[InfluenceSlots];

        var influences = vertex.Influences;
        var sources = influences.Length <= InfluenceSlots
            ? influences
            : influences.OrderByDescending(i => i.Weight).Take(InfluenceSlots).ToArray();

        var weightSum = 0f;
        for (var i = 0; i < sources.Length; i++)
        {
            indices[i] = sources[i].Bone;
            weights[i] = sources[i].Weight;
            weightSum += sources[i].Weight;
        }

        if (weightSum > 0f)
        {
            for (var i = 0; i < sources.Length; i++)
                weights[i] /= weightSum;
        }
        else
        {
            indices[0] = 0;
            weights[0] = 1f;
        }

        buildVertices.AddRange([
            indices[0], indices[1], indices[2], indices[3],
            indices[4], indices[5], indices[6], indices[7],
            weights[0], weights[1], weights[2], weights[3],
            weights[4], weights[5], weights[6], weights[7]
        ]);
    }
}
