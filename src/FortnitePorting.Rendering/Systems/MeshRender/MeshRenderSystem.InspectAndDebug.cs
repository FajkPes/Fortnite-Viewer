using System.Runtime.InteropServices;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Extensions;
using FortnitePorting.Rendering.Renderers;

namespace FortnitePorting.Rendering.Systems;

public partial class MeshRenderSystem
{
    public string FormatInspectProbe(int entryIdx, bool? texturesEnabled = null)
    {
        if (entryIdx < 0 || entryIdx >= _entries.Length)
            return "No object selected.";

        ref readonly var hit = ref _entries[entryIdx];
        var comp = hit.Component;
        var smr = hit.StaticRenderer;
        var actorName = comp.Actor?.Name ?? "Actor";
        var lodTag = comp.IsImpostorOnly ? "Impostor" : (comp.HlodLevel > 0 ? $"HLOD{comp.HlodLevel - 1}" : "LOD0");
        var cellId = (uint)entryIdx < (uint)_soaCellIds.Length ? _soaCellIds[entryIdx] : -1;
        var cellTier = (cellId >= 0 && cellId < _cellActiveTiers.Length) ? _cellActiveTiers[cellId] : (byte)255;
        var camPos = Scene.LastActiveCamera?.WorldPosition ?? Vector3.Zero;
        var center = (hit.BoundsMin + hit.BoundsMax) * 0.5f;
        var dist = (center - camPos).Length;
        var radius = (hit.BoundsMax - hit.BoundsMin).Length * 0.5f;
        var flags = (uint)entryIdx < (uint)_soaFlags.Length ? _soaFlags[entryIdx] : (byte)0;

        var sb = new System.Text.StringBuilder(1024);
        sb.AppendLine($"=== INSPECT PROBE: {actorName} [{lodTag}] ===");
        sb.AppendLine($"Entry={entryIdx} | CellId={cellId} (ActiveTier={cellTier}) | HlodLevel={comp.HlodLevel} | IsImpostorOnly={comp.IsImpostorOnly}");
        sb.AppendLine($"TexturesEnabled={(texturesEnabled.HasValue ? texturesEnabled.Value.ToString() : "unknown")} | DeferredMaterialsPending={smr?.HasDeferredMaterials == true} | DeferredMatCount={smr?.DeferredMaterialPaths?.Length ?? 0}");
        sb.AppendLine($"Pos=({center.X:0.00}, {center.Y:0.00}, {center.Z:0.00}) | Radius={radius:0.00}m | CamDist={dist:0.00}m | Flags=0x{flags:X2}");
        sb.AppendLine($"RenderPath={LastRenderPath} | DrawCalls={LastDrawCallCount} | Cull={LastCullMs:0.00}ms | Batch={LastBatchMs:0.00}ms | Draw={LastDrawMs:0.00}ms");
        sb.AppendLine($"VersionCompat={FortniteVersionCompat.GetShortSummary()}" + (string.IsNullOrEmpty(FortniteVersionCompat.MismatchWarning) ? string.Empty : $" | WARN={FortniteVersionCompat.MismatchWarning}"));

        if (smr?.Materials is { Length: > 0 } mats)
        {
            for (var i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m is null) continue;
                var matName = !string.IsNullOrEmpty(m.SourceName) ? m.SourceName : "<unnamed>";
                var baseName = !string.IsNullOrEmpty(m.BaseMaterialName) ? m.BaseMaterialName : "<none>";
                sb.AppendLine($"  [Mat {i}] {matName} (Base={baseName})");
                sb.AppendLine($"    Flags: Masked={m.IsMasked} Translucent={m.IsTranslucent} TwoSided={m.IsTwoSided} Impostor={m.IsImpostor} PreCol={m.IsPreColoredFoliage} AcceptsCPD={m.AcceptsCustomPrimitiveColor} ShadowProxy={m.IsShadowProxy} Unlit={m.IsUnlit} HlodFlatten={m.IsHlodFlatten} SpecLayout={m.SpecularMaskLayout} AlphaCut={m.AlphaCutoff:0.00}");
                sb.AppendLine($"    PBR Applied: Rough={m.ScalarRoughness:0.00} [{m.RoughnessMin:0.00}..{m.RoughnessMax:0.00}] Metal={m.ScalarMetallic:0.00} Coat={m.ClearCoatWeight:0.00}/{m.ClearCoatRoughness:0.00} Skin=({m.SkinColor.X:0.00},{m.SkinColor.Y:0.00},{m.SkinColor.Z:0.00},{m.SkinColor.W:0.00}) Tint=({m.BaseColorTint.X:0.000},{m.BaseColorTint.Y:0.000},{m.BaseColorTint.Z:0.000})");
                sb.AppendLine($"    World/FX: Snow={m.SnowAmount:0.00} HasTopSnow={m.HasTopSnow} SplineRoad={m.IsSplineRoad} Matte={m.IsMatteNaturalSurface} PlanarRefl={m.IsPlanarReflective} FurShell={m.IsCompanionFurShell}");
                static string DescribeTex(string label, string name, Data.Textures.Texture2D? t, bool isFallbackFlag = false)
                {
                    if (t is null) return $"    {label}: none";
                    var resolvedName = !string.IsNullOrEmpty(name) ? name : (!string.IsNullOrEmpty(t.DebugName) ? t.DebugName : "<unnamed>");
                    var pathTag = !string.IsNullOrEmpty(t.AssetPath) ? $" path={t.AssetPath}" : string.Empty;
                    var fbTag = (isFallbackFlag || (t.Width == 1 && t.Height == 1)) ? " [FALLBACK_1x1]" : string.Empty;
                    return $"    {label}: '{resolvedName}' {t.Width}x{t.Height} fmt={t.InternalFormat} mips={t.MipCount} srgb={t.IsSrgb} lowSat={t.IsLowSaturation} avgLuma={t.AverageSrgbLuma:0.000}{fbTag}{pathTag}";
                }
                sb.AppendLine(DescribeTex("Diff0", m.DiffuseTexName, m.Diffuse[0]));
                sb.AppendLine(DescribeTex("Norm0", m.NormalTexName, m.Normals[0]));
                sb.AppendLine(DescribeTex("Spec0", m.SpecularTexName, m.SpecularMasks[0]));
                for (var li = 1; li < 4; li++)
                {
                    if (m.Diffuse[li] is { Width: > 1 } dt)
                        sb.AppendLine(DescribeTex($"Diff{li}", string.Empty, dt));
                }
                if (m.OpacityMask is not null)
                    sb.AppendLine(DescribeTex("OpMask", "OpacityMask", m.OpacityMask));
            }
        }
        else if (smr?.DeferredMaterialPaths is { Length: > 0 } defPaths)
        {
            sb.AppendLine($"  [Materials pending load: {defPaths.Length}]");
            for (var i = 0; i < Math.Min(defPaths.Length, 4); i++)
                sb.AppendLine($"    Deferred[{i}]: {defPaths[i]}");
        }
        return sb.ToString();
    }

    private readonly List<int> _lastVisibleSnapshot = [];
    private readonly List<int> _skeletalEntryIndices = [];
    public int SelectedInspectEntryIndex { get; private set; } = -1;
    public int HoveredInspectEntryIndex { get; private set; } = -1;
    private int _debugBoxVao;
    private int _debugBoxVbo;
    private int _debugBoxProgram;
    private int _debugBoxLocVp = -1;
    private int _debugBoxLocMin = -1;
    private int _debugBoxLocMax = -1;
    private int _debugBoxLocCol = -1;

    private int _pickFbo;
    private int _pickIdTex;
    private int _pickDepthRbo;
    private int _pickProgram;
    private int _pickLocModel = -1;
    private int _pickLocVp = -1;
    private int _pickLocId = -1;
    private readonly int[] _pickReadBuf = new int[25];
    private readonly List<int> _pickCandidates = [];

    private int _outlineMaskFbo;
    private int _outlineMaskTex;
    private int _outlineMaskW;
    private int _outlineMaskH;
    private int _outlineMaskProgram;
    private int _outlineMaskLocModel = -1;
    private int _outlineMaskLocVp = -1;
    private int _outlineCompositeProgram;
    private int _outlineCompLocTex = -1;
    private int _outlineCompLocTexel = -1;
    private int _outlineCompLocWidth = -1;
    private int _outlineCompLocColor = -1;
    private int _outlineCompLocFill = -1;
    private int _emptyOutlineVao;

    private readonly DebugGizmoRenderer _gizmoRenderer = new();

    private void RenderLightsAndCamerasGizmos(CameraComponent camera, bool isWorldScene)
    {
        var (center, radius) = GetWorldBounds();
        _gizmoRenderer.Render(camera, center, radius, isWorldScene);
    }

    private void RenderCollisionGizmos(CameraComponent camera, bool isWorldScene)
    {
        Scene.ActiveDebugBodyColliders.Clear();
        for (var i = 0; i < _entries.Length; i++)
        {
            if (_entries[i].Component is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent sk
                && sk.Renderer is SkeletalMeshRenderer smr)
            {
                smr.Pose.AppendBodyColliders(sk.WorldMatrix, Scene.ActiveDebugBodyColliders);
            }
        }
        Scene.GrassInteractionStats.BodyCollidersActive = Scene.ActiveDebugBodyColliders.Count;
        _gizmoRenderer.RenderCollisions(camera, isWorldScene);
    }

    private void DisposeDebugAndInspectResources()
    {
        _gizmoRenderer.Dispose();
        if (_debugBoxVao != 0) { GL.DeleteVertexArray(_debugBoxVao); _debugBoxVao = 0; }
        if (_debugBoxVbo != 0) { GL.DeleteBuffer(_debugBoxVbo); _debugBoxVbo = 0; }
        if (_debugBoxProgram != 0) { GL.DeleteProgram(_debugBoxProgram); _debugBoxProgram = 0; }
        if (_pickFbo != 0) { GL.DeleteFramebuffer(_pickFbo); _pickFbo = 0; }
        if (_pickIdTex != 0) { GL.DeleteTexture(_pickIdTex); _pickIdTex = 0; }
        if (_pickDepthRbo != 0) { GL.DeleteRenderbuffer(_pickDepthRbo); _pickDepthRbo = 0; }
        if (_pickProgram != 0) { GL.DeleteProgram(_pickProgram); _pickProgram = 0; }
        if (_outlineMaskFbo != 0) { GL.DeleteFramebuffer(_outlineMaskFbo); _outlineMaskFbo = 0; }
        if (_outlineMaskTex != 0) { GL.DeleteTexture(_outlineMaskTex); _outlineMaskTex = 0; }
        if (_outlineMaskProgram != 0) { GL.DeleteProgram(_outlineMaskProgram); _outlineMaskProgram = 0; }
        if (_outlineCompositeProgram != 0) { GL.DeleteProgram(_outlineCompositeProgram); _outlineCompositeProgram = 0; }
        if (_emptyOutlineVao != 0) { GL.DeleteVertexArray(_emptyOutlineVao); _emptyOutlineVao = 0; }
        _outlineMaskW = 0;
        _outlineMaskH = 0;
    }

    public void ClearInspectSelection()
    {
        SelectedInspectEntryIndex = -1;
        _selectedInspectComponent = null;
        HoveredInspectEntryIndex = -1;
    }

    public void ClearInspectHover() => HoveredInspectEntryIndex = -1;

    public string? UpdateHoverAtPixel(CameraComponent camera, float mouseX, float mouseY, int viewportW, int viewportH)
    {
        var idx = PickEntryIndexAtPixel(camera, mouseX, mouseY, viewportW, viewportH);
        HoveredInspectEntryIndex = idx;
        return idx >= 0 ? FormatInspectInfo(idx, isHover: true) : null;
    }

    public string? SelectByNameContains(string needle)
    {
        if (string.IsNullOrWhiteSpace(needle)) return null;
        for (var i = 0; i < _entries.Length; i++)
        {
            if (IsEntryHidden(i)) continue;
            var nm = _entries[i].Component.Actor?.Name;
            if (!string.IsNullOrEmpty(nm) && nm.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                SelectedInspectEntryIndex = i;
                HoveredInspectEntryIndex = -1;
                _selectedInspectComponent = _entries[i].Component;
                return FormatInspectInfo(i, isHover: false);
            }
        }
        return null;
    }

    public string? SelectAtPixel(CameraComponent camera, float mouseX, float mouseY, int viewportW, int viewportH)
    {
        var idx = PickEntryIndexAtPixel(camera, mouseX, mouseY, viewportW, viewportH);
        SelectedInspectEntryIndex = idx;
        _selectedInspectComponent = (idx >= 0 && idx < _entries.Length) ? _entries[idx].Component : null;
        return idx >= 0 ? FormatInspectInfo(idx, isHover: false) : null;
    }

    public string? PickObjectAlongRay(Vector3 rayOrigin, Vector3 rayDir)
    {
        if (_entries.Length == 0)
        {
            SelectedInspectEntryIndex = -1;
            return null;
        }

        var bestIdx = FindClosestRayAabbHit(rayOrigin, rayDir, candidatesOut: null);
        SelectedInspectEntryIndex = bestIdx;
        _selectedInspectComponent = (bestIdx >= 0 && bestIdx < _entries.Length) ? _entries[bestIdx].Component : null;
        return bestIdx >= 0 ? FormatInspectInfo(bestIdx, isHover: false) : null;
    }

    private void ComputeLiveEntryBounds(in RenderEntry e, out Vector3 min, out Vector3 max)
    {
        if (e.StaticRenderer is not null)
        {
            min = e.BoundsMin;
            max = e.BoundsMax;
            return;
        }
        (min, max) = GetWorldAabb(e.Component);
    }

    private int FindClosestRayAabbHit(Vector3 rayOrigin, Vector3 rayDir, List<int>? candidatesOut)
    {
        candidatesOut?.Clear();
        var bestIdx = -1;
        var bestDist = float.MaxValue;
        var invDir = new Vector3(
            MathF.Abs(rayDir.X) > 1e-6f ? 1f / rayDir.X : float.PositiveInfinity,
            MathF.Abs(rayDir.Y) > 1e-6f ? 1f / rayDir.Y : float.PositiveInfinity,
            MathF.Abs(rayDir.Z) > 1e-6f ? 1f / rayDir.Z : float.PositiveInfinity);

        // Scan visible snapshot plus skeletal meshes so characters & sidekicks are always selectable too!
        var scanCount = _lastVisibleSnapshot.Count > 0 ? _lastVisibleSnapshot.Count : _entries.Length;
        for (var s = 0; s < scanCount; s++)
        {
            var idx = _lastVisibleSnapshot.Count > 0 ? _lastVisibleSnapshot[s] : s;
            if (idx < 0 || idx >= _entries.Length) continue;
            ref readonly var e = ref _entries[idx];
            if (e.IsShadowProxy || IsEntryHidden(idx) || e.Renderer is GridRenderer || e.Renderer is WaterRenderer) continue;
            if (e.StaticRenderer is { IsLandscape: true }) continue;
            if (e.StaticRenderer is null && e.Renderer is not SkeletalMeshRenderer) continue;

            ComputeLiveEntryBounds(in e, out var bMin, out var bMax);
            var t1 = (bMin.X - rayOrigin.X) * invDir.X;
            var t2 = (bMax.X - rayOrigin.X) * invDir.X;
            var t3 = (bMin.Y - rayOrigin.Y) * invDir.Y;
            var t4 = (bMax.Y - rayOrigin.Y) * invDir.Y;
            var t5 = (bMin.Z - rayOrigin.Z) * invDir.Z;
            var t6 = (bMax.Z - rayOrigin.Z) * invDir.Z;

            var tMin = MathF.Max(MathF.Max(MathF.Min(t1, t2), MathF.Min(t3, t4)), MathF.Min(t5, t6));
            var tMax = MathF.Min(MathF.Min(MathF.Max(t1, t2), MathF.Max(t3, t4)), MathF.Max(t5, t6));
            if (tMax < 0f || tMin > tMax) continue;

            candidatesOut?.Add(idx);
            var hitDist = tMin > 0f ? tMin : tMax;
            if (hitDist < bestDist)
            {
                bestDist = hitDist;
                bestIdx = idx;
            }
        }
        // Guarantee characters & sidekicks are pickable even if omitted from _lastVisibleSnapshot.
        if (_skeletalEntryIndices.Count > 0)
        {
            for (var si = 0; si < _skeletalEntryIndices.Count; si++)
            {
                var idx = _skeletalEntryIndices[si];
                if (idx < 0 || idx >= _entries.Length) continue;
                ref readonly var e = ref _entries[idx];
                if (e.IsShadowProxy || IsEntryHidden(idx)) continue;
                ComputeLiveEntryBounds(in e, out var bMin, out var bMax);
                var t1 = (bMin.X - rayOrigin.X) * invDir.X;
                var t2 = (bMax.X - rayOrigin.X) * invDir.X;
                var t3 = (bMin.Y - rayOrigin.Y) * invDir.Y;
                var t4 = (bMax.Y - rayOrigin.Y) * invDir.Y;
                var t5 = (bMin.Z - rayOrigin.Z) * invDir.Z;
                var t6 = (bMax.Z - rayOrigin.Z) * invDir.Z;
                var tMin = MathF.Max(MathF.Max(MathF.Min(t1, t2), MathF.Min(t3, t4)), MathF.Min(t5, t6));
                var tMax = MathF.Min(MathF.Min(MathF.Max(t1, t2), MathF.Max(t3, t4)), MathF.Max(t5, t6));
                if (tMax < 0f || tMin > tMax) continue;
                if (candidatesOut is not null && !candidatesOut.Contains(idx))
                    candidatesOut.Add(idx);
                var hitDist = tMin > 0f ? tMin : tMax;
                if (hitDist < bestDist)
                {
                    bestDist = hitDist;
                    bestIdx = idx;
                }
            }
        }
        return bestIdx;
    }

    public string? FormatInspectInfo(int entryIdx, bool isHover = false)
    {
        if (entryIdx < 0 || entryIdx >= _entries.Length) return null;
        ref readonly var hit = ref _entries[entryIdx];
        var actorName = hit.Component.Actor?.Name ?? "Actor";
        var lodTag = hit.StaticRenderer is null
            ? (hit.Component.Renderer is SkeletalMeshRenderer ? "Skeletal" : "Dynamic")
            : (hit.Component.IsImpostorOnly ? "Impostor" : (hit.Component.HlodLevel > 0 ? $"HLOD{hit.Component.HlodLevel - 1}" : "LOD0"));
        var prefix = isHover ? "[Hover] " : string.Empty;
        var pos = hit.Component.WorldMatrix.ExtractTranslation();
        var rotDeg = hit.Component.WorldMatrix.ExtractRotation().ToEulerAngles() * (180f / MathF.PI);
        var xformTag = $"  |  Pos: ({pos.X:0.0},{pos.Y:0.0},{pos.Z:0.0})  |  Rot: ({rotDeg.X:0.0},{rotDeg.Y:0.0},{rotDeg.Z:0.0})";
        var mat = hit.StaticRenderer?.PrimaryMaterial ?? (hit.Component.Renderer as SkeletalMeshRenderer)?.Materials.FirstOrDefault(m => m is not null);
        if (mat is null)
            return $"{prefix}{actorName} [{lodTag}]{xformTag}";

        var diffName = !string.IsNullOrEmpty(mat.DiffuseTexName) ? mat.DiffuseTexName : (mat.Diffuse[0] is not null ? $"{mat.Diffuse[0].Width}x{mat.Diffuse[0].Height}" : "none");
        var normName = !string.IsNullOrEmpty(mat.NormalTexName) ? mat.NormalTexName : (mat.Normals[0] is not null ? $"{mat.Normals[0].Width}x{mat.Normals[0].Height}" : "none");
        var specName = !string.IsNullOrEmpty(mat.SpecularTexName) ? mat.SpecularTexName : (mat.SpecularMasks[0] is not null ? $"{mat.SpecularMasks[0].Width}x{mat.SpecularMasks[0].Height}" : "none");
        return $"{prefix}{actorName} [{lodTag}]  |  Mat: {mat.SourceName} ({mat.BaseMaterialName})  |  Diff: {diffName}  |  Norm: {normName}  |  Spec: {specName}  |  Tint: ({mat.BaseColorTint.X:0.00},{mat.BaseColorTint.Y:0.00},{mat.BaseColorTint.Z:0.00}){xformTag}";
    }

    private int PickEntryIndexAtPixel(CameraComponent camera, float mouseX, float mouseY, int viewportW, int viewportH)
    {
        if (_entries.Length == 0 || viewportW <= 0 || viewportH <= 0)
            return -1;

        var ndcX = (2.0f * mouseX) / viewportW - 1.0f;
        var ndcY = 1.0f - (2.0f * mouseY) / viewportH;
        var viewProj = camera.ViewMatrix() * camera.ProjectionMatrix();
        var invVp = Matrix4.Invert(viewProj);
        var nearW = new Vector4(ndcX, ndcY, -1.0f, 1.0f) * invVp;
        var farW = new Vector4(ndcX, ndcY, 1.0f, 1.0f) * invVp;
        if (MathF.Abs(nearW.W) < 1e-6f || MathF.Abs(farW.W) < 1e-6f)
            return -1;

        var pNear = nearW.Xyz / nearW.W;
        var pFar = farW.Xyz / farW.W;
        var dir = pFar - pNear;
        if (dir.LengthSquared < 1e-8f)
            return -1;
        dir.Normalize();

        var aabbBest = FindClosestRayAabbHit(pNear, dir, _pickCandidates);
        if (_pickCandidates.Count == 0)
            return -1;
        // Characters & sidekicks (SkeletalMesh) don't rasterize into the static ID buffer, so return the closest
        // skeletal hit directly instead of letting a backdrop/floor wall behind them steal the click!
        if (aabbBest >= 0 && _entries[aabbBest].StaticRenderer is null)
            return aabbBest;

        EnsurePickResources();
        if (_pickFbo == 0 || _pickProgram == 0)
            return aabbBest;

        GL.GetInteger(GetPName.DrawFramebufferBinding, out int prevFbo);
        Span<int> prevVp = stackalloc int[4];
        GL.GetInteger(GetPName.Viewport, prevVp);
        var prevCull = GL.IsEnabled(EnableCap.CullFace);
        var prevDepth = GL.IsEnabled(EnableCap.DepthTest);
        var prevBlend = GL.IsEnabled(EnableCap.Blend);

        var pickZoom = Matrix4.CreateTranslation(-ndcX, -ndcY, 0f) * Matrix4.CreateScale(viewportW / 5f, viewportH / 5f, 1f);
        var pickVp = viewProj * pickZoom;

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);
        GL.Viewport(0, 0, 5, 5);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        var zeroId = 0;
        GL.ClearBufferi(OpenTK.Graphics.OpenGL.Buffer.Color, 0, ref zeroId);
        GL.Clear(ClearBufferMask.DepthBufferBit);

        GL.UseProgram(_pickProgram);
        GL.UniformMatrix4f(_pickLocVp, 1, true, ref pickVp);

        for (var i = 0; i < _pickCandidates.Count; i++)
        {
            var idx = _pickCandidates[i];
            ref readonly var e = ref _entries[idx];
            if (e.StaticRenderer is null) continue;
            var model = e.Component.WorldMatrix;
            GL.UniformMatrix4f(_pickLocModel, 1, true, ref model);
            GL.Uniform1i(_pickLocId, idx + 1);
            DrawEntryGeometryForMaskOrPick(in e);
        }

        GL.BindVertexArray(0);
        GL.ReadPixels(0, 0, 5, 5, PixelFormat.RedInteger, PixelType.Int, _pickReadBuf);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
        GL.Viewport(prevVp[0], prevVp[1], prevVp[2], prevVp[3]);
        if (prevBlend) GL.Enable(EnableCap.Blend); else GL.Disable(EnableCap.Blend);
        if (prevCull) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
        if (prevDepth) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);

        // Prefer center pixel (2,2), then 3x3 ring, then 5x5 ring for thin poles/branches
        var pickedId = _pickReadBuf[2 * 5 + 2];
        if (pickedId <= 0)
        {
            for (var r = 1; r <= 2 && pickedId <= 0; r++)
            {
                for (var dy = -r; dy <= r && pickedId <= 0; dy++)
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                    var v = _pickReadBuf[(2 + dy) * 5 + (2 + dx)];
                    if (v > 0) { pickedId = v; break; }
                }
            }
        }

        if (pickedId > 0 && pickedId - 1 < _entries.Length)
            return pickedId - 1;
        return aabbBest;
    }

    private static void DrawEntryGeometryForMaskOrPick(in RenderEntry e)
    {
        var smr = e.StaticRenderer;
        if (smr is null || smr.SharedGeometry is null) return;
        var geom = smr.SharedGeometry;
        var activeGeom = (e.Component.HlodLevel == 0 && e.Component.IsImpostorOnly && geom.ImpostorLodGeometry is not null)
            ? geom.ImpostorLodGeometry
            : geom;
        activeGeom.EnsureUploaded();

        if (activeGeom.IsInMegaBuffer)
        {
            StaticMeshMegaBuffer.BindVao();
            var idxPtr = new IntPtr((long)activeGeom.MegaFirstIndex * sizeof(uint));
            GL.DrawElementsBaseVertex(PrimitiveType.Triangles, activeGeom.IndexCount, DrawElementsType.UnsignedInt, idxPtr, activeGeom.MegaBaseVertex);
        }
        else if (activeGeom.IndexCount > 0)
        {
            activeGeom.VertexArray.Bind();
            GL.DrawElements(PrimitiveType.Triangles, activeGeom.IndexCount, DrawElementsType.UnsignedInt, 0);
        }
    }

    private void RenderMeshSilhouetteOutline(Matrix4 vp, int entryIdx, Vector4 outlineColor, float widthPx, float fillAlpha)
    {
        if (entryIdx < 0 || entryIdx >= _entries.Length) return;
        ref readonly var e = ref _entries[entryIdx];
        if (e.StaticRenderer is null || e.StaticRenderer.SharedGeometry is null)
        {
            if (e.Component.Renderer is SkeletalMeshRenderer)
            {
                var grp = ResolveDraggableGroupActor(e.Component.Actor);
                var min = new Vector3(float.MaxValue);
                var max = new Vector3(float.MinValue);
                if (grp is not null)
                {
                    for (var i = 0; i < _entries.Length; i++)
                    {
                        if (!IsActorDescendantOf(_entries[i].Component.Actor, grp)) continue;
                        ComputeLiveEntryBounds(in _entries[i], out var cMin, out var cMax);
                        min = Vector3.ComponentMin(min, cMin);
                        max = Vector3.ComponentMax(max, cMax);
                    }
                }
                if (min.X > max.X)
                    ComputeLiveEntryBounds(in e, out min, out max);
                RenderDebugWireBox(vp, min, max, outlineColor, depthTest: false);
            }
            return;
        }

        GL.GetInteger(GetPName.DrawFramebufferBinding, out int prevFbo);
        Span<int> prevVp = stackalloc int[4];
        GL.GetInteger(GetPName.Viewport, prevVp);
        var prevCull = GL.IsEnabled(EnableCap.CullFace);
        var prevDepth = GL.IsEnabled(EnableCap.DepthTest);
        var prevBlend = GL.IsEnabled(EnableCap.Blend);

        var maskW = Math.Max(prevVp[2], 1);
        var maskH = Math.Max(prevVp[3], 1);
        EnsureOutlineResources(maskW, maskH);
        if (_outlineMaskFbo == 0 || _outlineMaskProgram == 0 || _outlineCompositeProgram == 0)
            return;

        // 1. Rasterize target mesh silhouette into R8 mask FBO
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _outlineMaskFbo);
        GL.Viewport(0, 0, _outlineMaskW, _outlineMaskH);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(false);
        GL.ClearColor(0f, 0f, 0f, 0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        GL.UseProgram(_outlineMaskProgram);
        var model = e.Component.WorldMatrix;
        GL.UniformMatrix4f(_outlineMaskLocModel, 1, true, ref model);
        GL.UniformMatrix4f(_outlineMaskLocVp, 1, true, ref vp);
        DrawEntryGeometryForMaskOrPick(in e);
        GL.BindVertexArray(0);

        // 2. Composite crisp screen-space outline edge onto main FBO
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
        GL.Viewport(prevVp[0], prevVp[1], prevVp[2], prevVp[3]);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(false);
        GL.Disable(EnableCap.CullFace);

        GL.UseProgram(_outlineCompositeProgram);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2d, _outlineMaskTex);
        GL.Uniform1i(_outlineCompLocTex, 0);
        GL.Uniform2f(_outlineCompLocTexel, 1f / _outlineMaskW, 1f / _outlineMaskH);
        GL.Uniform1f(_outlineCompLocWidth, widthPx);
        GL.Uniform4f(_outlineCompLocColor, outlineColor.X, outlineColor.Y, outlineColor.Z, outlineColor.W);
        GL.Uniform1f(_outlineCompLocFill, fillAlpha);

        GL.BindVertexArray(_emptyOutlineVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.BindVertexArray(0);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0);

        GL.DepthMask(true);
        if (prevBlend) GL.Enable(EnableCap.Blend); else GL.Disable(EnableCap.Blend);
        if (prevCull) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
        if (prevDepth) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);
    }

    private static int CompileInlineProgram(string vsSrc, string fsSrc)
    {
        var vs = GL.CreateShader(ShaderType.VertexShader);
        GL.ShaderSource(vs, vsSrc);
        GL.CompileShader(vs);
        var fs = GL.CreateShader(ShaderType.FragmentShader);
        GL.ShaderSource(fs, fsSrc);
        GL.CompileShader(fs);
        var prog = GL.CreateProgram();
        GL.AttachShader(prog, vs);
        GL.AttachShader(prog, fs);
        GL.LinkProgram(prog);
        GL.DeleteShader(vs);
        GL.DeleteShader(fs);
        return prog;
    }

    private void EnsurePickResources()
    {
        if (_pickFbo != 0) return;

        _pickIdTex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, _pickIdTex);
        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.R32i, 5, 5, 0, PixelFormat.RedInteger, PixelType.Int, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture2d, 0);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(TextureUnit.Texture0);

        _pickDepthRbo = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _pickDepthRbo);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, 5, 5);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);

        _pickFbo = GL.GenFramebuffer();
        GL.GetInteger(GetPName.DrawFramebufferBinding, out int prevFbo);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _pickIdTex, 0);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _pickDepthRbo);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);

        const string vsPick = """
            #version 460 core
            layout(location = 0) in vec3 aPos;
            uniform mat4 uModel;
            uniform mat4 uViewProj;
            void main() {
                gl_Position = vec4(aPos, 1.0) * uModel * uViewProj;
            }
            """;
        const string fsPick = """
            #version 460 core
            out int FragId;
            uniform int uEntryId;
            void main() { FragId = uEntryId; }
            """;
        _pickProgram = CompileInlineProgram(vsPick, fsPick);
        _pickLocModel = GL.GetUniformLocation(_pickProgram, "uModel");
        _pickLocVp = GL.GetUniformLocation(_pickProgram, "uViewProj");
        _pickLocId = GL.GetUniformLocation(_pickProgram, "uEntryId");
    }

    private void EnsureOutlineResources(int width, int height)
    {
        if (_outlineMaskFbo == 0 || _outlineMaskW != width || _outlineMaskH != height)
        {
            if (_outlineMaskTex != 0) { GL.DeleteTexture(_outlineMaskTex); _outlineMaskTex = 0; }
            if (_outlineMaskFbo != 0) { GL.DeleteFramebuffer(_outlineMaskFbo); _outlineMaskFbo = 0; }

            _outlineMaskW = width;
            _outlineMaskH = height;

            _outlineMaskTex = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2d, _outlineMaskTex);
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.R8, width, height, 0, PixelFormat.Red, PixelType.UnsignedByte, IntPtr.Zero);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindTexture(TextureTarget.Texture2d, 0);
            FortnitePorting.Rendering.Data.Textures.Texture.ResetUnitBindCache();

            _outlineMaskFbo = GL.GenFramebuffer();
            GL.GetInteger(GetPName.DrawFramebufferBinding, out int prevFbo);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _outlineMaskFbo);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, _outlineMaskTex, 0);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
        }

        if (_emptyOutlineVao == 0)
            _emptyOutlineVao = GL.GenVertexArray();

        if (_outlineMaskProgram == 0)
        {
            const string vsMask = """
                #version 460 core
                layout(location = 0) in vec3 aPos;
                uniform mat4 uModel;
                uniform mat4 uViewProj;
                void main() {
                    gl_Position = vec4(aPos, 1.0) * uModel * uViewProj;
                }
                """;
            const string fsMask = """
                #version 460 core
                out float FragMask;
                void main() { FragMask = 1.0; }
                """;
            _outlineMaskProgram = CompileInlineProgram(vsMask, fsMask);
            _outlineMaskLocModel = GL.GetUniformLocation(_outlineMaskProgram, "uModel");
            _outlineMaskLocVp = GL.GetUniformLocation(_outlineMaskProgram, "uViewProj");
        }

        if (_outlineCompositeProgram == 0)
        {
            const string vsComp = """
                #version 460 core
                out vec2 vUv;
                void main() {
                    vec2 pos = vec2((gl_VertexID & 1) * 4 - 1, (gl_VertexID & 2) * 2 - 1);
                    vUv = pos * 0.5 + 0.5;
                    gl_Position = vec4(pos, 0.0, 1.0);
                }
                """;
            const string fsComp = """
                #version 460 core
                in vec2 vUv;
                out vec4 FragColor;
                uniform sampler2D uMaskTex;
                uniform vec2 uTexelSize;
                uniform float uOutlineWidthPx;
                uniform vec4 uOutlineColor;
                uniform float uFillAlpha;
                void main() {
                    float c = texture(uMaskTex, vUv).r;
                    vec2 r = uTexelSize * uOutlineWidthPx;
                    vec2 rIn = r * 0.55;
                    float ringMax = 0.0;
                    const vec2 dirs[8] = vec2[8](
                        vec2( 1.0,  0.0), vec2(-1.0,  0.0), vec2(0.0,  1.0), vec2(0.0, -1.0),
                        vec2( 0.7071,  0.7071), vec2(-0.7071,  0.7071),
                        vec2( 0.7071, -0.7071), vec2(-0.7071, -0.7071)
                    );
                    for (int i = 0; i < 8; i++) {
                        ringMax = max(ringMax, texture(uMaskTex, vUv + dirs[i] * r).r);
                    }
                    for (int i = 0; i < 4; i++) {
                        ringMax = max(ringMax, texture(uMaskTex, vUv + dirs[i] * rIn).r);
                    }
                    float edge = clamp(ringMax - c, 0.0, 1.0);
                    float alpha = (edge > 0.01) ? (uOutlineColor.a * edge) : (uFillAlpha * c);
                    if (alpha < 0.005) discard;
                    FragColor = vec4(uOutlineColor.rgb, alpha);
                }
                """;
            _outlineCompositeProgram = CompileInlineProgram(vsComp, fsComp);
            _outlineCompLocTex = GL.GetUniformLocation(_outlineCompositeProgram, "uMaskTex");
            _outlineCompLocTexel = GL.GetUniformLocation(_outlineCompositeProgram, "uTexelSize");
            _outlineCompLocWidth = GL.GetUniformLocation(_outlineCompositeProgram, "uOutlineWidthPx");
            _outlineCompLocColor = GL.GetUniformLocation(_outlineCompositeProgram, "uOutlineColor");
            _outlineCompLocFill = GL.GetUniformLocation(_outlineCompositeProgram, "uFillAlpha");
        }
    }

    private void EnsureDebugBoxResources()
    {
        if (_debugBoxVao != 0) return;

        float[] verts =
        [
            0,0,0, 1,0,0,  1,0,0, 1,0,1,  1,0,1, 0,0,1,  0,0,1, 0,0,0,
            0,1,0, 1,1,0,  1,1,0, 1,1,1,  1,1,1, 0,1,1,  0,1,1, 0,1,0,
            0,0,0, 0,1,0,  1,0,0, 1,1,0,  1,0,1, 1,1,1,  0,0,1, 0,1,1
        ];
        _debugBoxVao = GL.GenVertexArray();
        _debugBoxVbo = GL.GenBuffer();
        GL.BindVertexArray(_debugBoxVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _debugBoxVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, verts.Length * sizeof(float), verts, BufferUsage.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), 0);
        GL.BindVertexArray(0);

        const string vsSrc = """
            #version 460 core
            layout(location = 0) in vec3 aPos;
            uniform mat4 uViewProj;
            uniform vec3 uBoxMin;
            uniform vec3 uBoxMax;
            void main() {
                vec3 p = mix(uBoxMin, uBoxMax, aPos);
                gl_Position = vec4(p, 1.0) * uViewProj;
            }
            """;
        const string fsSrc = """
            #version 460 core
            out vec4 FragColor;
            uniform vec4 uColor;
            void main() { FragColor = uColor; }
            """;

        var vs = GL.CreateShader(ShaderType.VertexShader);
        GL.ShaderSource(vs, vsSrc);
        GL.CompileShader(vs);
        var fs = GL.CreateShader(ShaderType.FragmentShader);
        GL.ShaderSource(fs, fsSrc);
        GL.CompileShader(fs);

        _debugBoxProgram = GL.CreateProgram();
        GL.AttachShader(_debugBoxProgram, vs);
        GL.AttachShader(_debugBoxProgram, fs);
        GL.LinkProgram(_debugBoxProgram);
        GL.DeleteShader(vs);
        GL.DeleteShader(fs);

        _debugBoxLocVp = GL.GetUniformLocation(_debugBoxProgram, "uViewProj");
        _debugBoxLocMin = GL.GetUniformLocation(_debugBoxProgram, "uBoxMin");
        _debugBoxLocMax = GL.GetUniformLocation(_debugBoxProgram, "uBoxMax");
        _debugBoxLocCol = GL.GetUniformLocation(_debugBoxProgram, "uColor");
    }

    private void RenderVfxBoundingBoxes(Matrix4 vp)
    {
        if (_lastVisibleSnapshot.Count == 0) return;
        EnsureDebugBoxResources();
        GL.UseProgram(_debugBoxProgram);
        GL.UniformMatrix4f(_debugBoxLocVp, 1, true, ref vp);
        GL.Uniform4f(_debugBoxLocCol, 0.12f, 1.0f, 0.30f, 1.0f);
        GL.BindVertexArray(_debugBoxVao);
        for (var i = 0; i < _lastVisibleSnapshot.Count; i++)
        {
            var idx = _lastVisibleSnapshot[i];
            if (idx < 0 || idx >= _entries.Length) continue;
            ref readonly var e = ref _entries[idx];
            if (!e.IsVfx) continue;
            GL.Uniform3f(_debugBoxLocMin, e.BoundsMin.X, e.BoundsMin.Y, e.BoundsMin.Z);
            GL.Uniform3f(_debugBoxLocMax, e.BoundsMax.X, e.BoundsMax.Y, e.BoundsMax.Z);
            GL.DrawArrays(PrimitiveType.Lines, 0, 24);
        }
        GL.BindVertexArray(0);
    }

    private void RenderDebugWireBox(Matrix4 vp, Vector3 min, Vector3 max, Vector4 color, bool depthTest)
    {
        EnsureDebugBoxResources();
        var prevDepth = GL.IsEnabled(EnableCap.DepthTest);
        if (!depthTest) GL.Disable(EnableCap.DepthTest);
        GL.UseProgram(_debugBoxProgram);
        GL.UniformMatrix4f(_debugBoxLocVp, 1, true, ref vp);
        GL.Uniform3f(_debugBoxLocMin, min.X, min.Y, min.Z);
        GL.Uniform3f(_debugBoxLocMax, max.X, max.Y, max.Z);
        GL.Uniform4f(_debugBoxLocCol, color.X, color.Y, color.Z, color.W);
        GL.BindVertexArray(_debugBoxVao);
        GL.DrawArrays(PrimitiveType.Lines, 0, 24);
        GL.BindVertexArray(0);
        if (!depthTest && prevDepth) GL.Enable(EnableCap.DepthTest);
    }


    public readonly record struct SceneExportItem(
        string Name,
        StaticMeshRenderer Renderer,
        Matrix4 WorldMatrix,
        bool IsLandscape,
        byte HlodLevel);

    public string DumpAreaAndHlodDiagnostics(Vector3 camPos, Vector3 camFwd, float maxDist = 1100f, int maxEntries = 80)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[HLOD_CELLS total={_hlodCells.Count} proxyCells={HlodProxyCellCount} active={ActiveHlodCellCount} loadedDetailBounds={_loadedDetailBounds.Count}]");
        var nearCells = new List<(float Dist, int Id, HlodCellEntry Cell, byte Tier)>();
        for (var c = 0; c < _hlodCells.Count; c++)
        {
            var cell = _hlodCells[c];
            var dist = DistanceToAabb(camPos, cell.BoundsMin, cell.BoundsMax);
            if (dist <= maxDist)
                nearCells.Add((dist, c, cell, c < _cellActiveTiers.Length ? _cellActiveTiers[c] : (byte)255));
        }
        nearCells.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var (d, id, cell, tier) in nearCells.Take(65))
        {
            var cx = (cell.BoundsMin.X + cell.BoundsMax.X) * 0.5f;
            var cz = (cell.BoundsMin.Z + cell.BoundsMax.Z) * 0.5f;
            sb.AppendLine($"  CELL#{id,-4} ({cell.GridX},{cell.GridZ}) 256={cell.Is256Block} fp256={cell.Is256Footprint} pMac={cell.IsPersistentMacroHlod} par={cell.ParentBlockCellId} tier={tier} dist={d:0.0}m center=({cx:0},{cz:0}) det={cell.DetailMeshCount} hasDet={cell.HasDetailMeshes} hasH1={cell.HasHlod1} hasH2={cell.HasHlod2} chDet={cell.ChildDetailCount}/{cell.HasChildDetail} chH1={cell.ChildHlod1Count}/{cell.HasChildHlod1} maxY=(d:{cell.DetailMaxY:0},h1:{cell.Hlod1MaxY:0},h2:{cell.Hlod2MaxY:0})");
        }

        sb.AppendLine($"[ENTRIES_IN_VIEW total={_entries.Length} vis={LastVisibleCount}]");
        var visSet = new HashSet<int>(_lastVisibleSnapshot);
        var hits = new List<(float Score, int Idx, float Dist, bool Vis, RenderEntry E)>();
        for (var i = 0; i < _entries.Length; i++)
        {
            ref readonly var e = ref _entries[i];
            if (e.IsShadowProxy) continue;
            var toE = e.Center - camPos;
            var dist = toE.Length;
            if (dist > 1800f) continue;
            var dirDot = dist > 0.1f ? Vector3.Dot(toE / dist, camFwd) : 1f;
            if (dirDot < 0.35f) continue;
            var nm = e.Component.Actor?.Name ?? "";
            var interesting = e.Radius >= 22f
                              || e.BoundsMax.Y >= 145f
                              || nm.Contains("MegaWall", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("WallProto", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Mountain", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Peak", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Pillar", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Tower", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Spire", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Column", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Cliff", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("Dam", StringComparison.OrdinalIgnoreCase)
                              || nm.Contains("HLOD", StringComparison.OrdinalIgnoreCase);
            if (!interesting) continue;
            hits.Add((e.BoundsMax.Y + e.Radius * 2f, i, dist, visSet.Contains(i), e));
        }
        hits.Sort((a, b) => b.Score.CompareTo(a.Score));
        foreach (var (_, idx, dist, vis, e) in hits.Take(maxEntries))
        {
            var cid = idx < _soaCellIds.Length ? _soaCellIds[idx] : -1;
            var tier = (cid >= 0 && cid < _cellActiveTiers.Length) ? _cellActiveTiers[cid] : (byte)255;
            var mat = e.StaticRenderer?.PrimaryMaterial?.SourceName ?? "";
            var bMat = e.StaticRenderer?.PrimaryMaterial?.BaseMaterialName ?? "";
            sb.AppendLine($"  ENT#{idx,-5} vis={vis} hlod={e.Component.HlodLevel} imp={e.Component.IsImpostorOnly} cid={cid}(t{tier}) d={dist:0}m r={e.Radius:0.0}m y=[{e.BoundsMin.Y:0.0}..{e.BoundsMax.Y:0.0}] pos=({e.Center.X:0.0},{e.Center.Y:0.0},{e.Center.Z:0.0}) tris={e.Renderer.IndexCount/3} name='{e.Component.Actor?.Name}' mat='{mat}' base='{bMat}'");
        }

        // Targeted check for crumpled peak patch in Cam 1 & nearby LargeIndestructible / MegaWall segments
        sb.AppendLine("[PEAK_AND_WALL_BOX_DUMP x=360..640, y=155..330, z=-1280..-920]");
        var boxHits = 0;
        for (var i = 0; i < _entries.Length && boxHits < 60; i++)
        {
            ref readonly var e = ref _entries[i];
            if (e.BoundsMax.X < 360f || e.BoundsMin.X > 640f || e.BoundsMax.Y < 155f || e.BoundsMin.Y > 330f || e.BoundsMax.Z < -1280f || e.BoundsMin.Z > -920f) continue;
            var nm = e.Component.Actor?.Name ?? "";
            if (e.Radius < 5f) continue;
            boxHits++;
            var cid = i < _soaCellIds.Length ? _soaCellIds[i] : -1;
            var flags = i < _soaFlags.Length ? _soaFlags[i] : (byte)0;
            sb.AppendLine($"  BOX#{i,-5} hlod={e.Component.HlodLevel} cid={cid} fl=0x{flags:X2} r={e.Radius:0.0}m y=[{e.BoundsMin.Y:0.0}..{e.BoundsMax.Y:0.0}] pos=({e.Center.X:0.0},{e.Center.Y:0.0},{e.Center.Z:0.0}) tris={e.Renderer.IndexCount/3} name='{nm}' mat='{e.StaticRenderer?.PrimaryMaterial?.SourceName}'");
        }
        return sb.ToString();
    }

    public string DumpV4222SceneAudit()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Registered={_registeredComponents.Count} Sorted={_sortedRenderList.Count} Entries={_entries.Length} Translucent={_translucentRenderers.Count} WaterStatic={_waterStaticRenderers.Count} WaterPlanes={_waterRenderers.Count} Terrain={_terrainEntries.Count}");

        // 1. Unique materials in _translucentRenderers
        var trGroups = new Dictionary<string, (int Count, long Tris, string Meta)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _translucentRenderers)
        {
            if (r is not StaticMeshRenderer smr) continue;
            var m = smr.PrimaryMaterial;
            var key = m is null ? "<null>" : $"{m.SourceName} (Base={m.BaseMaterialName})";
            var tris = smr.IndexCount / 3;
            if (trGroups.TryGetValue(key, out var g))
                trGroups[key] = (g.Count + 1, g.Tris + tris, g.Meta);
            else
            {
                var diff = m?.Diffuse[0];
                trGroups[key] = (1, tris, $"road={m?.IsSplineRoad} add={m?.IsAdditive} vol={m?.IsVolumetricOverlay} mask={m?.IsMasked} cut={m?.AlphaCutoff:0.00} tint=({m?.BaseColorTint.X:0.00},{m?.BaseColorTint.Y:0.00},{m?.BaseColorTint.Z:0.00}) diff={diff?.Width ?? 0}x{diff?.Height ?? 0}");
            }
        }
        sb.AppendLine($"=== TRANSLUCENT RENDERERS ({_translucentRenderers.Count} objs, {trGroups.Count} unique mats) ===");
        foreach (var kv in trGroups.OrderByDescending(k => k.Value.Count).Take(45))
            sb.AppendLine($"  x{kv.Value.Count,-5} tris={kv.Value.Tris,-8} {kv.Key} | {kv.Value.Meta}");

        // 2. Spline roads / TwoLane / Road meshes in scene
        sb.AppendLine("=== SPLINE ROAD / TWOLANE OBJECTS ===");
        var roadShown = 0;
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            if (!nm.Contains("SplineMesh", StringComparison.OrdinalIgnoreCase) && !nm.Contains("TwoLane", StringComparison.OrdinalIgnoreCase))
                continue;
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            if (roadShown < 18)
            {
                var m = smr.PrimaryMaterial;
                var d0 = m?.Diffuse[0];
                var d1 = m?.Diffuse[1];
                var (tc, trad) = GetOrComputeWorldSphere(comp);
                sb.AppendLine($"  ROAD '{nm}' hlod={comp.HlodLevel} cid={comp.HlodCellId} pos=({tc.X:0.0},{tc.Y:0.0},{tc.Z:0.0}) r={trad:0.0}m mat='{m?.SourceName}' base='{m?.BaseMaterialName}' trans={m?.IsTranslucent} road={m?.IsSplineRoad} mask={m?.IsMasked} layers={m?.UseLayers}/{m?.MaxLayer} d0={d0?.Width ?? 0}x{d0?.Height ?? 0}('{d0?.AssetPath}') d1={d1?.Width ?? 0}x{d1?.Height ?? 0}('{d1?.AssetPath}')");
            }
            roadShown++;
        }
        sb.AppendLine($"  Total SplineMesh/TwoLane in scene: {roadShown}");

        // 3. MegaWall / WallProto objects
        sb.AppendLine("=== MEGAWALL OBJECTS ===");
        var wallGroups = new Dictionary<string, (int Count, string Sample)>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            if (!nm.Contains("MegaWall", StringComparison.OrdinalIgnoreCase) && !nm.Contains("WallProto", StringComparison.OrdinalIgnoreCase))
                continue;
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            var m = smr.PrimaryMaterial;
            var key = $"{nm.Split("_C_")[0]}|hlod={comp.HlodLevel}|mat={m?.SourceName}";
            if (!wallGroups.TryGetValue(key, out var g))
            {
                var d0 = m?.Diffuse[0];
                var d1 = m?.Diffuse[1];
                var d2 = m?.Diffuse[2];
                wallGroups[key] = (1, $"base={m?.BaseMaterialName} tint=({m?.BaseColorTint.X:0.000},{m?.BaseColorTint.Y:0.000},{m?.BaseColorTint.Z:0.000}) layers={m?.UseLayers}/{m?.MaxLayer} cpd={m?.AcceptsCustomPrimitiveColor} d0='{d0?.DebugName}'({d0?.Width}x{d0?.Height}) d1='{d1?.DebugName}' d2='{d2?.DebugName}'");
            }
            else
                wallGroups[key] = (g.Count + 1, g.Sample);
        }
        foreach (var kv in wallGroups.OrderByDescending(k => k.Value.Count).Take(25))
            sb.AppendLine($"  x{kv.Value.Count,-4} {kv.Key} | {kv.Value.Sample}");

        // 4. Vista / tripo_mat / LandmassCliffEdge objects
        sb.AppendLine("=== VISTA / TRIPO OBJECTS ===");
        var vistaGroups = new Dictionary<string, (int Count, string Sample)>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in _registeredComponents)
        {
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            var m = smr.PrimaryMaterial;
            var mn = m?.SourceName ?? "";
            var bn = m?.BaseMaterialName ?? "";
            if (!mn.Contains("tripo_mat", StringComparison.OrdinalIgnoreCase)
                && !mn.Contains("LandmassCliffEdge", StringComparison.OrdinalIgnoreCase)
                && !bn.Contains("VegaVistaMountain", StringComparison.OrdinalIgnoreCase))
                continue;
            var key = $"{mn}|hlod={comp.HlodLevel}";
            if (!vistaGroups.TryGetValue(key, out var g))
            {
                var d0 = m?.Diffuse[0];
                var n0 = m?.Normals[0];
                var s0 = m?.SpecularMasks[0];
                var (tc, trad) = GetOrComputeWorldSphere(comp);
                vistaGroups[key] = (1, $"base={bn} pos=({tc.X:0.0},{tc.Y:0.0},{tc.Z:0.0}) r={trad:0.0}m tint=({m?.BaseColorTint.X:0.00},{m?.BaseColorTint.Y:0.00},{m?.BaseColorTint.Z:0.00}) d0={d0?.Width}x{d0?.Height}('{d0?.DebugName}') n0={n0?.Width}x{n0?.Height}('{n0?.DebugName}') s0={s0?.Width}x{s0?.Height}('{s0?.DebugName}') specL={m?.SpecularMaskLayout}");
            }
            else
                vistaGroups[key] = (g.Count + 1, g.Sample);
        }
        foreach (var kv in vistaGroups.OrderByDescending(k => k.Value.Count).Take(25))
            sb.AppendLine($"  x{kv.Value.Count,-4} {kv.Key} | {kv.Value.Sample}");

        // 5. BorealConifer impostor trees
        var coniferCount = 0;
        var coniferMaxR = 0f;
        var coniferSample = "";
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            if (!nm.Contains("BorealConifer_PineTree", StringComparison.OrdinalIgnoreCase)) continue;
            var (_, tr) = GetOrComputeWorldSphere(comp);
            coniferCount++;
            if (tr > coniferMaxR) coniferMaxR = tr;
            if (coniferSample.Length == 0)
                coniferSample = $"hlod={comp.HlodLevel} cid={comp.HlodCellId} impOnly={comp.IsImpostorOnly} r={tr:0.0}m";
        }
        sb.AppendLine($"=== BOREALCONIFER: count={coniferCount} maxR={coniferMaxR:0.0}m sample=({coniferSample}) ===");
        sb.AppendLine("=== MEGAWALL / WALL NEAR WATERFALL (r>=25m within 320m of 880,180,-135) ===");
        var wfShown = 0;
        foreach (var comp in _registeredComponents)
        {
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            var (tc, tr) = GetOrComputeWorldSphere(comp);
            if (tr < 25f) continue;
            var d = (tc - new Vector3(880f, 180f, -135f)).Length;
            if (d > 320f) continue;
            var m = smr.PrimaryMaterial;
            sb.AppendLine($"  [{wfShown++}] '{comp.Actor?.Name}' hlod={comp.HlodLevel} cid={comp.HlodCellId} pos=({tc.X:0},{tc.Y:0},{tc.Z:0}) r={tr:0}m mat='{m?.SourceName}' base='{m?.BaseMaterialName}' tint=({m?.BaseColorTint.X:0.000},{m?.BaseColorTint.Y:0.000},{m?.BaseColorTint.Z:0.000}) tintAll={m?.TintAllLayers} d0='{m?.Diffuse[0]?.DebugName}'");
            if (wfShown >= 20) break;
        }
        sb.AppendLine("=== FIRST ARCH WINDOW GLASS OBJECTS ===");
        var gwShown = 0;
        foreach (var comp in _registeredComponents)
        {
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            if (smr.PrimaryMaterial is not { IsArchWindowGlass: true } gm) continue;
            var (tc, tr) = GetOrComputeWorldSphere(comp);
            sb.AppendLine($"  GW '{comp.Actor?.Name}' hlod={comp.HlodLevel} pos=({tc.X:0.0},{tc.Y:0.0},{tc.Z:0.0}) r={tr:0.0}m mat='{gm.SourceName}' tint=({gm.BaseColorTint.X:0.00},{gm.BaseColorTint.Y:0.00},{gm.BaseColorTint.Z:0.00})");
            if (++gwShown >= 8) break;
        }
        return sb.ToString();
    }

    public string DumpV4224SceneAudit(Vector3 camPos)
    {
        EnsureSortedRenderList();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Registered={_registeredComponents.Count} Sorted={_sortedRenderList.Count} Entries={_entries.Length} Translucent={_translucentRenderers.Count} WaterStatic={_waterStaticRenderers.Count} WaterPlanes={_waterRenderers.Count} Terrain={_terrainEntries.Count} FoliageTiles={_foliageRenderers.Count}");

        // 1. LowCloud / ContinentalCloud / FogCover across ALL lists
        sb.AppendLine("=== CLOUD / FOG OBJECTS (ALL LISTS) ===");
        var clouds = 0;
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            var smr = comp.Renderer as StaticMeshRenderer;
            var m0 = smr?.PrimaryMaterial;
            var isMatch = nm.Contains("LowCloud", StringComparison.OrdinalIgnoreCase)
                || nm.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase)
                || nm.Contains("FogCover", StringComparison.OrdinalIgnoreCase)
                || nm.Contains("CloudLayer", StringComparison.OrdinalIgnoreCase)
                || (m0 is not null && BindlessTextureManager.IsFogCloudMaterial(m0));
            if (!isMatch) continue;
            var (c, r) = GetOrComputeWorldSphere(comp);
            var (bMin, bMax) = GetWorldAabb(comp);
            var inTrans = smr is not null && _translucentRenderers.Contains(smr);
            var cid = comp.HlodCellId;
            var tier = (cid >= 0 && cid < _cellActiveTiers.Length) ? _cellActiveTiers[cid] : (byte)255;
            var isBig = IsLargeFogOrCloud(comp, smr, r);
            sb.AppendLine($"  CLOUD '{nm}' inTrans={inTrans} mats={smr?.Materials.Length ?? 0} hlod={comp.HlodLevel} cid={cid}(tier={tier}) r={r:0.0}m isBig={isBig} neverCull={comp.NeverDistanceCull} pos=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) aabb=[({bMin.X:0.0},{bMin.Y:0.0},{bMin.Z:0.0})..({bMax.X:0.0},{bMax.Y:0.0},{bMax.Z:0.0})] mat='{m0?.SourceName}' base='{m0?.BaseMaterialName}' trans={m0?.IsTranslucent} vol={m0?.IsVolumetricOverlay} vfx={m0?.IsVfxMaterial} tris={comp.Renderer.IndexCount / 3}");
            clouds++;
        }
        sb.AppendLine($"  Total cloud/fog matches={clouds}");

        // 2. SM_MegaWall_Wall_Top_A_A vs StaticMesh_LargeIndestructible_HLOD_19 (and nearby HLODs)
        sb.AppendLine("=== MEGAWALL TOP vs LARGEINDESTRUCTIBLE_HLOD_19 ===");
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            if (!nm.Contains("SM_MegaWall_Wall_Top_A_A", StringComparison.OrdinalIgnoreCase)
                && !nm.Contains("LargeIndestructible_HLOD_19", StringComparison.OrdinalIgnoreCase)
                && !nm.Contains("LargeIndestructible_HLOD_5", StringComparison.OrdinalIgnoreCase))
                continue;
            var (c, r) = GetOrComputeWorldSphere(comp);
            var cid = comp.HlodCellId;
            var tier = (cid >= 0 && cid < _cellActiveTiers.Length) ? _cellActiveTiers[cid] : (byte)255;
            var smr = comp.Renderer as StaticMeshRenderer;
            sb.AppendLine($"  WALL '{nm}' hlod={comp.HlodLevel} cid={cid}(tier={tier}) pos=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) r={r:0.0}m mats={smr?.Materials.Length ?? 0} tris={comp.Renderer.IndexCount / 3}");
            if (smr?.Materials is { Length: > 0 } wMats)
            {
                for (var mi = 0; mi < wMats.Length; mi++)
                {
                    var m = wMats[mi];
                    if (m is null) continue;
                    var d0 = m.Diffuse[0];
                    sb.AppendLine($"    [Mat {mi}] '{m.SourceName}' base='{m.BaseMaterialName}' tint=({m.BaseColorTint.X:0.000},{m.BaseColorTint.Y:0.000},{m.BaseColorTint.Z:0.000}) tintAll={m.TintAllLayers} layers={m.UseLayers}/{m.MaxLayer} d0='{d0?.DebugName}'({d0?.Width}x{d0?.Height} lowSat={d0?.IsLowSaturation} luma={d0?.AverageSrgbLuma:0.000}) d1='{m.Diffuse[1]?.DebugName}' d2='{m.Diffuse[2]?.DebugName}'");
                }
            }
        }

        // 3. DirtPath / Road end / Road HLOD counts
        sb.AppendLine("=== DIRTPATH & ROAD OBJECTS ===");
        var roadHlod = 0; var roadL0 = 0; var dirtCount = 0;
        var roadMats = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            var smr = comp.Renderer as StaticMeshRenderer;
            var mn = smr?.PrimaryMaterial?.SourceName ?? "";
            var isDirt = mn.Contains("DirtPath", StringComparison.OrdinalIgnoreCase) || nm.Contains("DirtPath", StringComparison.OrdinalIgnoreCase);
            var isRoad = isDirt || mn.Contains("Vega_Roads", StringComparison.OrdinalIgnoreCase) || mn.Contains("TwoLane", StringComparison.OrdinalIgnoreCase);
            if (!isRoad) continue;
            if (comp.HlodLevel > 0) roadHlod++; else roadL0++;
            if (isDirt) dirtCount++;
            var key = $"{mn}|hlod={comp.HlodLevel}|trans={smr?.PrimaryMaterial?.IsTranslucent}|road={smr?.PrimaryMaterial?.IsSplineRoad}|opMask={smr?.PrimaryMaterial?.OpacityMask?.DebugName ?? "none"}";
            roadMats[key] = roadMats.TryGetValue(key, out var rv) ? rv + 1 : 1;
        }
        sb.AppendLine($"  RoadL0={roadL0} RoadHlod={roadHlod} Dirt={dirtCount}");
        foreach (var kv in roadMats.OrderByDescending(k => k.Value).Take(20))
            sb.AppendLine($"    x{kv.Value,-5} {kv.Key}");

        // 4. Cliffs & BorealConifer radii and flags
        sb.AppendLine("=== CLIFFS & BOREALCONIFER ===");
        foreach (var pat in new[] { "SM_Vega_Cliff_Medium_A_A", "SM_Vega_Cliff_Large_A_A", "SM_BorealConifer_PineTree_Bake" })
        {
            int cnt = 0, h0 = 0, h1 = 0, imp = 0;
            float minR = float.MaxValue, maxR = 0f;
            for (var i = 0; i < _entries.Length; i++)
            {
                ref readonly var e = ref _entries[i];
                var nm = e.Component.Actor?.Name ?? "";
                if (!nm.Contains(pat, StringComparison.OrdinalIgnoreCase)) continue;
                cnt++;
                if (e.Component.HlodLevel == 0) h0++; else h1++;
                if (e.Component.IsImpostorOnly) imp++;
                if (e.Radius < minR) minR = e.Radius;
                if (e.Radius > maxR) maxR = e.Radius;
            }
            sb.AppendLine($"  {pat}: cnt={cnt} h0={h0} h1+={h1} impOnly={imp} r=[{(cnt > 0 ? minR : 0):0.0}..{maxR:0.0}]m");
        }

        // 5. Water mesh triangle breakdown
        sb.AppendLine("=== WATER BREAKDOWN ===");
        long oceanTris = 0, outerTris = 0, bodyTris = 0, staticWaterTris = 0;
        int oceanCnt = 0, outerCnt = 0, bodyCnt = 0;
        foreach (var wr in _waterRenderers)
        {
            var t = wr.IndexCount / 3;
            if (wr is WaterRenderer w)
            {
                if (w.IsOuterHorizonRing) { outerCnt++; outerTris += t; }
                else if (w.IsCookedOceanMesh) { oceanCnt++; oceanTris += t; }
                else { bodyCnt++; bodyTris += t; }
            }
        }
        foreach (var wr in _waterStaticRenderers)
            staticWaterTris += wr.IndexCount / 3;
        sb.AppendLine($"  Ocean: {oceanCnt} ({oceanTris} tris) | OuterRing: {outerCnt} ({outerTris} tris) | Bodies: {bodyCnt} ({bodyTris} tris) | StaticWater: {_waterStaticRenderers.Count} ({staticWaterTris} tris)");

        // 6. Hlod cell switch distances summary
        var switchDists = _hlodCells.GroupBy(c => $"{(c.Is256Footprint ? "256" : "128")}:{c.SwitchDistMeters:0}m").Select(g => $"{g.Key}x{g.Count()}");
        sb.AppendLine($"  HlodCells={_hlodCells.Count} Dist=[{string.Join(", ", switchDists)}]");

        return sb.ToString();
    }

    public string DumpV4225SceneAudit()
    {
        EnsureSortedRenderList();
        var sb = new System.Text.StringBuilder();

        // 1. CypressTree vs bright Oak/Umbrella trees
        sb.AppendLine("=== CYPRESSTREE vs REFERENCE TREES ===");
        foreach (var pat in new[] { "CypressTree_D_A", "OakUmbrella", "Hera_Umbrella_Tree" })
        {
            var shown = 0;
            foreach (var comp in _registeredComponents)
            {
                var nm = comp.Actor?.Name ?? "";
                if (!nm.Contains(pat, StringComparison.OrdinalIgnoreCase)) continue;
                if (comp.Renderer is not StaticMeshRenderer smr) continue;
                var (c, r) = GetOrComputeWorldSphere(comp);
                sb.AppendLine($"  TREE '{nm}' hlod={comp.HlodLevel} imp={comp.IsImpostorOnly} pos=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) r={r:0.0}m");
                for (var mi = 0; mi < smr.Materials.Length; mi++)
                {
                    var m = smr.Materials[mi];
                    if (m is null) continue;
                    var d0 = m.Diffuse[0];
                    sb.AppendLine($"    [Mat {mi}] '{m.SourceName}' base='{m.BaseMaterialName}' tint=({m.BaseColorTint.X:0.000},{m.BaseColorTint.Y:0.000},{m.BaseColorTint.Z:0.000}) preCol={m.IsPreColoredFoliage} accCpd={m.AcceptsCustomPrimitiveColor} mask={m.IsMasked} cut={m.AlphaCutoff:0.00} d0='{d0?.DebugName}'({d0?.Width}x{d0?.Height} srgb={d0?.IsSrgb} lowSat={d0?.IsLowSaturation} luma={d0?.AverageSrgbLuma:0.000})");
                }
                if (++shown >= 3) break;
            }
        }

        // 2. BreakableGlass_XLCity
        sb.AppendLine("=== BREAKABLEGLASS_XLCITY ===");
        var gShown = 0;
        foreach (var comp in _registeredComponents)
        {
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            var matched = false;
            foreach (var m in smr.Materials)
            {
                if (m is not null && m.SourceName.Contains("BreakableGlass_XLCity", StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched) continue;
            var (c, r) = GetOrComputeWorldSphere(comp);
            sb.AppendLine($"  GLASS '{comp.Actor?.Name}' hlod={comp.HlodLevel} pos=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) r={r:0.0}m");
            foreach (var m in smr.Materials)
            {
                if (m is null) continue;
                sb.AppendLine($"    '{m.SourceName}' base='{m.BaseMaterialName}' archGlass={m.IsArchWindowGlass} trans={m.IsTranslucent} unlit={m.IsUnlit} tint=({m.BaseColorTint.X:0.000},{m.BaseColorTint.Y:0.000},{m.BaseColorTint.Z:0.000}) em=({m.EmissiveColor.X:0.00},{m.EmissiveColor.Y:0.00},{m.EmissiveColor.Z:0.00}) cut={m.AlphaCutoff:0.00} d0='{m.Diffuse[0]?.DebugName}'");
            }
            if (++gShown >= 4) break;
        }

        // 3. Roads near farm (-979, 30, 183)
        sb.AppendLine("=== ROADS NEAR FARM (-979, 30, 183) ===");
        var fCenter = new Vector3(-979f, 30f, 183f);
        var rShown = 0;
        foreach (var comp in _registeredComponents)
        {
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            var mn = smr.PrimaryMaterial?.SourceName ?? "";
            if (!mn.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
                && !mn.Contains("Vega_Roads", StringComparison.OrdinalIgnoreCase)
                && !mn.Contains("TwoLane", StringComparison.OrdinalIgnoreCase))
                continue;
            var (c, r) = GetOrComputeWorldSphere(comp);
            if ((c - fCenter).Length > 140f) continue;
            sb.AppendLine($"  ROAD '{comp.Actor?.Name}' mat='{mn}' pos=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) r={r:0.0}m trans={smr.PrimaryMaterial?.IsTranslucent} road={smr.PrimaryMaterial?.IsSplineRoad}");
            if (++rShown >= 15) break;
        }

        return sb.ToString();
    }

    public string DumpV4226SceneAudit(string holidayNeedle)
    {
        EnsureSortedRenderList();
        var sb = new System.Text.StringBuilder();
        Vector3? holPos = null;

        sb.AppendLine($"=== HOLIDAY TREE SEARCH ('{holidayNeedle}') ===");
        var shown = 0;
        foreach (var comp in _registeredComponents)
        {
            var nm = comp.Actor?.Name ?? "";
            if (!nm.Contains(holidayNeedle, StringComparison.OrdinalIgnoreCase)
                && !nm.Contains("HolidayTree_A_Llama", StringComparison.OrdinalIgnoreCase))
                continue;
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            var (c, r) = GetOrComputeWorldSphere(comp);
            holPos ??= c;
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  HOLIDAY '{nm}' hlod={comp.HlodLevel} imp={comp.IsImpostorOnly} HOLIDAY_POS=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) r={r:0.0}m");
            for (var mi = 0; mi < smr.Materials.Length; mi++)
            {
                var m = smr.Materials[mi];
                if (m is null) continue;
                var d0 = m.Diffuse[0];
                sb.AppendLine($"    [Mat {mi}] '{m.SourceName}' base='{m.BaseMaterialName}' tint=({m.BaseColorTint.X:0.000},{m.BaseColorTint.Y:0.000},{m.BaseColorTint.Z:0.000}) preCol={m.IsPreColoredFoliage} accCpd={m.AcceptsCustomPrimitiveColor} mask={m.IsMasked} trans={m.IsTranslucent} unlit={m.IsUnlit} matte={m.IsMatteNaturalSurface} cut={m.AlphaCutoff:0.00} specLayout={m.SpecularMaskLayout} sMetal={m.ScalarMetallic:0.00} sRough={m.ScalarRoughness:0.00} d0='{d0?.DebugName}'({d0?.Width}x{d0?.Height} srgb={d0?.IsSrgb} lowSat={d0?.IsLowSaturation} luma={d0?.AverageSrgbLuma:0.000}) path={d0?.AssetPath}");
            }
            if (++shown >= 4) break;
        }

        if (holPos is { } hp)
        {
            sb.AppendLine($"=== NEAREST NORMAL TREES TO ({hp.X:0.0},{hp.Y:0.0},{hp.Z:0.0}) ===");
            var refTrees = new List<(float Dist, string Name, MeshComponent Comp)>();
            foreach (var comp in _registeredComponents)
            {
                var nm = comp.Actor?.Name ?? "";
                if (nm.Contains("HolidayTree", StringComparison.OrdinalIgnoreCase)
                    || nm.Contains("Street", StringComparison.OrdinalIgnoreCase)) continue;
                if (!nm.Contains("Tree", StringComparison.OrdinalIgnoreCase)) continue;
                if (comp.Renderer is not StaticMeshRenderer) continue;
                var (c, _) = GetOrComputeWorldSphere(comp);
                var d = (c - hp).Length;
                if (d < 85f) refTrees.Add((d, nm, comp));
            }
            foreach (var (d, nm, comp) in refTrees.OrderBy(t => t.Dist).Take(3))
            {
                var smr = (StaticMeshRenderer)comp.Renderer!;
                var (c, r) = GetOrComputeWorldSphere(comp);
                sb.AppendLine($"  REFTREE dist={d:0.0}m '{nm}' hlod={comp.HlodLevel} pos=({c.X:0.0},{c.Y:0.0},{c.Z:0.0}) r={r:0.0}m");
                for (var mi = 0; mi < smr.Materials.Length; mi++)
                {
                    var m = smr.Materials[mi];
                    if (m is null) continue;
                    var d0 = m.Diffuse[0];
                    sb.AppendLine($"    [Mat {mi}] '{m.SourceName}' base='{m.BaseMaterialName}' tint=({m.BaseColorTint.X:0.000},{m.BaseColorTint.Y:0.000},{m.BaseColorTint.Z:0.000}) preCol={m.IsPreColoredFoliage} accCpd={m.AcceptsCustomPrimitiveColor} d0='{d0?.DebugName}'({d0?.Width}x{d0?.Height} srgb={d0?.IsSrgb} lowSat={d0?.IsLowSaturation} luma={d0?.AverageSrgbLuma:0.000})");
                }
            }
        }
        return sb.ToString();
    }

    public List<SceneExportItem> GetSceneExportSnapshot()
    {
        var list = new List<SceneExportItem>(_registeredComponents.Count);
        foreach (var comp in _registeredComponents)
        {
            if (comp.Renderer is not StaticMeshRenderer smr) continue;
            if (smr.IsShadowProxyMesh || smr.PrimaryMaterial is { IsShadowProxy: true } or { IsImpostor: true }) continue;
            list.Add(new SceneExportItem(
                comp.Actor?.Name ?? "Mesh",
                smr,
                comp.WorldMatrix,
                smr.IsLandscape,
                comp.HlodLevel));
        }
        return list;
    }

    public string DumpLastFrameCulprits(int topN = 8)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"  DC_BREAKDOWN: Mdi={LastDrawCallCount}(Terrain={LastTerrainTileDraws}) ZPre={LastZPrepassDrawCalls} Shadow={LastShadowDrawCalls} Grs={LastFoliageDrawCalls} Sct={LastScatterDrawCalls} Water={LastWaterDrawCalls}(wb={_visibleWaterScratch.Count},st={_visibleWaterStaticScratch.Count}) Trans={LastTranslucentDrawCalls} Vfx={LastVfxDrawCalls} Sky=1 | Total={LastTotalDrawCalls} | RenTris={LastRenderedTriangles:N0} TerTris={LastTerrainTriangles:N0} FolTris={LastFoliageTriangles:N0} WaterTris={LastWaterTriangles:N0} TransTris={LastTranslucentTriangles:N0}");
        sb.AppendLine($"  CPU_PASSES_MS: TerZ={LastTerrainZMs:0.00} OpqZ={LastOpaqueZMs:0.00} TerC={LastTerrainColorMs:0.00} OpqMdi={LastOpaqueMdiMs:0.00} MskMdi={LastMaskedMdiMs:0.00} Fol={LastFoliageMs:0.00} Wat={LastWaterMs:0.00} Tr={LastTransMs:0.00}");

        var visCount = Math.Min(LastVisibleCount, _entries.Length);
        var entriesList = new List<(long Tris, int Idx)>(Math.Min(visCount, 256));
        if (NativeCuller.IsAvailable && _nativeVisibleBuf.Length >= visCount)
        {
            for (var i = 0; i < visCount; i++)
            {
                var idx = _nativeVisibleBuf[i];
                if ((uint)idx >= (uint)_entries.Length) continue;
                var tris = _entries[idx].Renderer.IndexCount / 3L;
                if (tris > 0) entriesList.Add((tris, idx));
            }
        }
        else
        {
            for (var i = 0; i < Math.Min(_visibleIndices.Count, visCount); i++)
            {
                var idx = _visibleIndices[i];
                if ((uint)idx >= (uint)_entries.Length) continue;
                var tris = _entries[idx].Renderer.IndexCount / 3L;
                if (tris > 0) entriesList.Add((tris, idx));
            }
        }

        if (entriesList.Count > 0)
        {
            entriesList.Sort((a, b) => b.Tris.CompareTo(a.Tris));
            sb.AppendLine($"  TOP_VISIBLE_ENTRIES (of {entriesList.Count:N0}):");
            foreach (var (tris, idx) in entriesList.Take(topN))
            {
                ref readonly var e = ref _entries[idx];
                var mat = e.StaticRenderer?.PrimaryMaterial?.SourceName ?? "-";
                sb.AppendLine($"    {tris,9:N0} tris | HLOD={e.Component.HlodLevel} skipFr={e.SkipFrustumCull} r={e.Radius:0.0}m | '{e.Component.Actor?.Name ?? "?"}' | mat='{mat}'");
            }
        }
        if (_translucentSortBuf.Count > 0)
        {
            var tTop = _translucentSortBuf
                .Select(x => (Tris: x.Renderer.IndexCount / 3L, R: x.Renderer))
                .OrderByDescending(x => x.Tris)
                .Take(topN)
                .ToList();
            sb.AppendLine($"  TOP_TRANSLUCENT (of {_translucentSortBuf.Count}):");
            foreach (var (tris, r) in tTop)
            {
                var mat = (r as StaticMeshRenderer)?.PrimaryMaterial?.SourceName ?? "-";
                sb.AppendLine($"    {tris,9:N0} tris | '{r.Component?.Actor?.Name ?? "?"}' | mat='{mat}'");
            }
        }
        return sb.ToString().TrimEnd();
    }

    public string DumpFullAuditBreakdown()
    {
        var sb = new System.Text.StringBuilder();
        var visCount = Math.Min(LastVisibleCount, _entries.Length);
        var hlodCnt = new int[4];
        var hlodTris = new long[4];
        var impCnt = 0; long impTris = 0;
        var smallCnt = 0; long smallTris = 0;
        var bigCnt = 0; long bigTris = 0;
        var structCnt = 0; long structTris = 0;
        var perMatTris = new Dictionary<string, (int Cnt, long Tris)>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < visCount; i++)
        {
            var idx = NativeCuller.IsAvailable && _nativeVisibleBuf.Length >= visCount
                ? _nativeVisibleBuf[i]
                : (i < _visibleIndices.Count ? _visibleIndices[i] : -1);
            if ((uint)idx >= (uint)_entries.Length) continue;
            ref readonly var e = ref _entries[idx];
            var tris = e.Renderer.IndexCount / 3L;
            var h = Math.Clamp((int)e.Component.HlodLevel, 0, 3);
            hlodCnt[h]++; hlodTris[h] += tris;
            if (e.Component.IsImpostorOnly) { impCnt++; impTris += tris; }
            if (e.Radius < 3.0f) { smallCnt++; smallTris += tris; }
            else if (e.Radius > 20.0f) { bigCnt++; bigTris += tris; }
            if (e.Component.NeverDistanceCull || (_soaFlags.Length > idx && (_soaFlags[idx] & NativeCuller.FlagStructural) != 0)) { structCnt++; structTris += tris; }
            var label = e.Component.Actor?.Name ?? "?";
            var matName = e.StaticRenderer?.PrimaryMaterial?.SourceName ?? "-";
            var key = $"{label.Split('_')[0]}|{matName}";
            var cur = perMatTris.TryGetValue(key, out var v) ? v : (Cnt: 0, Tris: 0L);
            perMatTris[key] = (cur.Cnt + 1, cur.Tris + tris);
        }

        sb.AppendLine($"  VISIBLE_BUCKETS (of {visCount:N0} / {_entries.Length:N0}):");
        sb.AppendLine($"    HLOD0={hlodCnt[0]:N0} ({hlodTris[0] / 1000.0:0.0}K) | HLOD1={hlodCnt[1]:N0} ({hlodTris[1] / 1000.0:0.0}K) | HLOD2={hlodCnt[2]:N0} ({hlodTris[2] / 1000.0:0.0}K) | Impostor={impCnt:N0} ({impTris / 1000.0:0.0}K)");
        sb.AppendLine($"    Small(<3m)={smallCnt:N0} ({smallTris / 1000.0:0.0}K) | Big(>20m)={bigCnt:N0} ({bigTris / 1000.0:0.0}K) | Structural={structCnt:N0} ({structTris / 1000.0:0.0}K)");
        sb.AppendLine("  TOP_AGGREGATE_TRIS:");
        foreach (var kv in perMatTris.OrderByDescending(x => x.Value.Tris).Take(16))
            sb.AppendLine($"    {kv.Value.Tris / 1000.0,8:0.0}K tris ({kv.Value.Cnt,5:N0} inst) | {kv.Key}");

        var oceanCnt = 0; var horizCnt = 0; var localCnt = 0; var slurpCnt = 0;
        long oceanTris = 0, localTris = 0;
        var wbNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _waterEntries.Count; i++)
        {
            if (_waterEntries[i].Renderer is not WaterRenderer wr) continue;
            var t = wr.IndexCount / 3L;
            if (wr.IsOuterHorizonRing) { horizCnt++; oceanTris += t; }
            else if (wr.IsCookedOceanMesh || !wr.IsLocalWaterBody) { oceanCnt++; oceanTris += t; }
            else { localCnt++; localTris += t; if (wr.IsSlurpWater) slurpCnt++; }
            var nm = wr.Component?.Actor?.Name ?? "?";
            wbNames[nm] = wbNames.TryGetValue(nm, out var c) ? c + 1 : 1;
        }
        sb.AppendLine($"  WATER_ENTRIES (total={_waterEntries.Count}, static={_waterStaticEntries.Count}):");
        sb.AppendLine($"    Ocean={oceanCnt}, Horizon={horizCnt} ({oceanTris:N0} tris) | Local={localCnt} (Slurp={slurpCnt}, {localTris:N0} tris) | VisibleNow={_visibleWaterScratch.Count} StaticVis={_visibleWaterStaticScratch.Count}");
        var dupes = wbNames.Where(k => k.Value > 1).ToList();
        if (dupes.Count > 0)
            sb.AppendLine($"    DUPLICATE_WATER_NAMES: {string.Join(", ", dupes.Take(10).Select(d => $"{d.Key}x{d.Value}"))}");
        sb.AppendLine($"  TERRAIN_ENTRIES={_terrainEntries.Count} VisibleNow={_visibleTerrain.Count} | FOLIAGE={_foliageRenderers.Count} SCATTER={_scatterRenderers.Count} | TRANS={_translucentRenderers.Count}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Universal water surface query covering ALL loaded water bodies: elevated rivers, lakes, pools, Slurp rivers,
    /// static water meshes, and global ocean level. Returns the lowest water surface strictly above camPos.Y.
    /// </summary>
}
