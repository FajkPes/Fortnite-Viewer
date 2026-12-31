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
    private int _waterMegaVao;
    private int _waterMegaVbo;
    private int _waterMegaEbo;
    private readonly int[] _waterMdiBufs = new int[12];
    private readonly int[] _waterMdiCaps = new int[12];
    private int _waterMdiRingIdx;
    private bool _waterMegaDirty = true;
    private bool _waterMegaBuilt;

    private readonly List<DrawElementsIndirectCommand> _wmCmdsLocal0 = [];
    private readonly List<DrawElementsIndirectCommand> _wmCmdsLocal1 = [];
    private readonly List<DrawElementsIndirectCommand> _wmCmdsSlurp0 = [];
    private readonly List<DrawElementsIndirectCommand> _wmCmdsSlurp1 = [];
    private readonly List<DrawElementsIndirectCommand> _wmAllCmds = [];
    private readonly List<WaterRenderer> _wmFallback = [];

    [StructLayout(LayoutKind.Sequential)]
    private struct StaticWaterInstanceData
    {
        public Matrix4 Model;
        public Vector4 BaseColorTint;
    }

    private ShaderProgram? _waterStaticMdiShader;
    private bool _waterStaticMdiFailed;
    private readonly int[] _waterStaticSsboBufs = new int[6];
    private readonly int[] _waterStaticSsboCaps = new int[6];
    private readonly int[] _waterStaticCmdBufs = new int[6];
    private readonly int[] _waterStaticCmdCaps = new int[6];
    private int _waterStaticRingIdx;
    private readonly List<DrawElementsIndirectCommand> _wsCmds = [];
    private readonly List<StaticWaterInstanceData> _wsData = [];
    private readonly List<MeshRenderer> _wsFallback = [];

    private void DestroyWaterStaticMdiResources()
    {
        for (var i = 0; i < _waterStaticSsboBufs.Length; i++)
        {
            if (_waterStaticSsboBufs[i] != 0)
            {
                GL.DeleteBuffer(_waterStaticSsboBufs[i]);
                _waterStaticSsboBufs[i] = 0;
                _waterStaticSsboCaps[i] = 0;
            }
            if (_waterStaticCmdBufs[i] != 0)
            {
                GL.DeleteBuffer(_waterStaticCmdBufs[i]);
                _waterStaticCmdBufs[i] = 0;
                _waterStaticCmdCaps[i] = 0;
            }
        }
        _waterStaticRingIdx = 0;
    }

    private bool EnsureWaterStaticMdiShader()
    {
        if (_waterStaticMdiFailed || !StaticMeshMegaBuffer.IsInitialized) return false;
        if (_waterStaticMdiShader is { IsLinked: true }) return true;
        try
        {
            _waterStaticMdiShader = ShaderProgram.GetOrCreate("water_static_mdi");
            if (!_waterStaticMdiShader.IsLinked)
            {
                _waterStaticMdiShader.Generate();
                _waterStaticMdiShader.Link();
            }
            return _waterStaticMdiShader.IsLinked;
        }
        catch (Exception ex)
        {
            _waterStaticMdiFailed = true;
            Serilog.Log.Warning("water_static_mdi shader init failed, falling back to per-mesh static water draws: {Msg}", ex.Message);
            return false;
        }
    }

    private int RenderVisibleWaterStaticBatched(CameraComponent camera, RenderSettings settings, in Matrix4 view, in Matrix4 proj, out long waterTris)
    {
        waterTris = 0;
        var count = _visibleWaterStaticScratch.Count;
        if (count == 0) return 0;

        var canBatch = settings.ViewMode == ERenderViewMode.Lit
                       && EnsureWaterStaticMdiShader();
        if (!canBatch)
        {
            for (var i = 0; i < count; i++)
            {
                var wr = _visibleWaterStaticScratch[i];
                wr.Render(camera);
                waterTris += wr.IndexCount / 3L;
            }
            return count;
        }

        _wsCmds.Clear();
        _wsData.Clear();
        _wsFallback.Clear();

        for (var i = 0; i < count; i++)
        {
            var wr = _visibleWaterStaticScratch[i];
            if (wr is not StaticMeshRenderer smr
                || smr.Component is null
                || smr.SharedGeometry is not { IsInMegaBuffer: true } geom
                || geom.Sections.Count == 0
                || smr.Materials.Length == 0)
            {
                _wsFallback.Add(wr);
                continue;
            }

            var allWater = true;
            var anyDrawable = false;
            for (var si = 0; si < geom.Sections.Count; si++)
            {
                var sec = geom.Sections[si];
                if (sec.FaceCount <= 0) continue;
                var mat = smr.Materials[Math.Clamp(sec.MaterialIndex, 0, smr.Materials.Length - 1)];
                if (mat.IsImpostor || mat.IsShadowProxy) continue;
                if (!mat.IsWaterSurface)
                {
                    allWater = false;
                    break;
                }
                anyDrawable = true;
            }
            if (!allWater || !anyDrawable)
            {
                _wsFallback.Add(wr);
                continue;
            }

            var instIdx = (uint)_wsData.Count;
            var tint = smr.PrimaryMaterial?.BaseColorTint ?? new Vector3(0.18f, 0.52f, 0.72f);
            _wsData.Add(new StaticWaterInstanceData
            {
                // Raw SSBO upload bypasses SetMatrix4(transpose: true) — match MeshRenderSystem.cs:832 & InstanceBuffer convention!
                Model = Matrix4.Transpose(smr.Component.WorldMatrix),
                BaseColorTint = new Vector4(tint, 1f)
            });

            for (var si = 0; si < geom.Sections.Count; si++)
            {
                var sec = geom.Sections[si];
                if (sec.FaceCount <= 0) continue;
                var mat = smr.Materials[Math.Clamp(sec.MaterialIndex, 0, smr.Materials.Length - 1)];
                if (mat.IsImpostor || mat.IsShadowProxy) continue;
                _wsCmds.Add(new DrawElementsIndirectCommand
                {
                    Count = (uint)sec.FaceCount,
                    InstanceCount = 1u,
                    FirstIndex = (uint)(geom.MegaFirstIndex + sec.FirstFaceIndex),
                    BaseVertex = geom.MegaBaseVertex,
                    BaseInstance = instIdx
                });
                waterTris += sec.FaceCount / 3L;
            }
        }

        var drawCalls = 0;
        if (_wsCmds.Count > 0 && _waterStaticMdiShader is { IsLinked: true } shader)
        {
            _waterStaticRingIdx = (_waterStaticRingIdx + 1) % _waterStaticSsboBufs.Length;
            var slot = _waterStaticRingIdx;

            var instSpan = CollectionsMarshal.AsSpan(_wsData);
            var instBytes = instSpan.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<StaticWaterInstanceData>();
            if (_waterStaticSsboBufs[slot] == 0)
                _waterStaticSsboBufs[slot] = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _waterStaticSsboBufs[slot]);
            if (_waterStaticSsboCaps[slot] < instBytes)
            {
                var cap = Math.Max(instBytes, 8 * 1024);
                GL.BufferData(BufferTarget.ShaderStorageBuffer, cap, IntPtr.Zero, BufferUsage.StreamDraw);
                _waterStaticSsboCaps[slot] = cap;
            }
            unsafe
            {
                fixed (StaticWaterInstanceData* p = instSpan)
                    GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, instBytes, (IntPtr)p);
            }
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 5, _waterStaticSsboBufs[slot]);

            var cmdSpan = CollectionsMarshal.AsSpan(_wsCmds);
            var cmdBytes = cmdSpan.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<DrawElementsIndirectCommand>();
            if (_waterStaticCmdBufs[slot] == 0)
                _waterStaticCmdBufs[slot] = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, _waterStaticCmdBufs[slot]);
            if (_waterStaticCmdCaps[slot] < cmdBytes)
            {
                var cap = Math.Max(cmdBytes, 8 * 1024);
                GL.BufferData(BufferTarget.DrawIndirectBuffer, cap, IntPtr.Zero, BufferUsage.StreamDraw);
                _waterStaticCmdCaps[slot] = cap;
            }
            unsafe
            {
                fixed (DrawElementsIndirectCommand* p = cmdSpan)
                    GL.BufferSubData(BufferTarget.DrawIndirectBuffer, IntPtr.Zero, cmdBytes, (IntPtr)p);
            }

            shader.Use();
            shader.SetMatrix4("uView", view);
            shader.SetMatrix4("uProjection", proj);
            shader.SetMatrix4("uViewProj", view * proj);
            shader.SetUniform3("fCameraPosition", camera.WorldPosition);
            shader.SetUniform("uLightIntensity", settings.LightIntensity);
            shader.SetUniform("uWaterTime", MeshRenderer.ActiveWaterTime);
            shader.SetUniform("uIsWorldScene", settings.IsWorldScene ? 1 : 0);
            shader.SetUniform("uEnableSkyClouds", settings.EnableSkyClouds ? 1 : 0);
            shader.SetUniform("uCloudDensity", settings.CloudDensity);
            shader.SetUniform("uEnableSsr", settings.EnableWaterSsr ? 1 : 0);
            shader.SetUniform("uUseTextures", settings.UseTextures ? 1 : 0);
            shader.SetUniform("uViewMode", (int)settings.ViewMode);
            shader.SetUniform("uFogDensity", settings.EnableFog ? settings.FogDensity : 0.0f);
            shader.SetUniform3("uFogColor", settings.BackgroundColor);
            shader.SetUniform2("uNearFar", new Vector2(camera.EffectiveNear, camera.EffectiveFar));

            var fbo = Scene.ActiveSceneFramebuffer;
            var hasSsr = fbo is { IsReady: true, HasValidSsrCopy: true };
            shader.SetUniform("uHasSsr", hasSsr ? 1 : 0);
            shader.SetUniform2("uViewportSize", hasSsr ? new Vector2(fbo!.Width, fbo.Height) : new Vector2(1280f, 720f));
            shader.SetUniform("uSceneColorTex", Scene.SsrColorTextureUnitIndex);
            shader.SetUniform("uSceneDepthTex", Scene.SsrDepthTextureUnitIndex);

            var hasWaterFoam = Scene.ActiveWaterFoamTexture is not null;
            shader.SetUniform("uHasWaterFoam", hasWaterFoam ? 1 : 0);
            shader.SetUniform("uWaterFoamTex", Scene.WaterFoamTextureUnitIndex);

            var hasWaterNormal = Scene.ActiveWaterNormalTexture is not null;
            shader.SetUniform("uHasWaterNormal", hasWaterNormal ? 1 : 0);
            shader.SetUniform("uWaterNormalTex", Scene.WaterNormalTextureUnitIndex);

            StaticMeshMegaBuffer.BindVao();
            GL.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedInt, IntPtr.Zero, cmdSpan.Length, 0);
            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
            GL.BindVertexArray(0);
            drawCalls++;
        }

        for (var i = 0; i < _wsFallback.Count; i++)
        {
            var wr = _wsFallback[i];
            wr.Render(camera);
            waterTris += wr.IndexCount / 3L;
            drawCalls++;
        }
        return drawCalls;
    }

    public int LastWaterBodiesVisible => _visibleWaterScratch.Count;
    public int LastWaterStaticVisible => _visibleWaterStaticScratch.Count;

    private void DestroyWaterMegaBuffer()
    {
        if (_waterMegaVao != 0) { GL.DeleteVertexArray(_waterMegaVao); _waterMegaVao = 0; }
        if (_waterMegaVbo != 0) { GL.DeleteBuffer(_waterMegaVbo); _waterMegaVbo = 0; }
        if (_waterMegaEbo != 0) { GL.DeleteBuffer(_waterMegaEbo); _waterMegaEbo = 0; }
        for (var i = 0; i < _waterMdiBufs.Length; i++)
        {
            if (_waterMdiBufs[i] != 0)
            {
                GL.DeleteBuffer(_waterMdiBufs[i]);
                _waterMdiBufs[i] = 0;
                _waterMdiCaps[i] = 0;
            }
        }
        _waterMdiRingIdx = 0;
        _waterMegaBuilt = false;
        _waterMegaDirty = true;
    }

    private void EnsureWaterMegaBuffer()
    {
        if (!_waterMegaDirty && _waterMegaBuilt) return;
        DestroyWaterMegaBuffer();
        _waterMegaDirty = false;

        if (_waterEntries.Count == 0) return;

        var totalFloats = 0;
        var totalIndices = 0;
        var localEntries = 0;
        var alreadyBuiltCount = 0;
        for (var i = 0; i < _waterEntries.Count; i++)
        {
            if (_waterEntries[i].Renderer is WaterRenderer wrCheck)
            {
                if (wrCheck.IsLocalWaterBody) localEntries++;
                if (wrCheck.IsInMegaBuffer) alreadyBuiltCount++;
                if (wrCheck.PendingMegaVerts is { Length: >= 9 } v && wrCheck.PendingMegaIndices is { Length: >= 3 } idx)
                {
                    totalFloats += v.Length;
                    totalIndices += idx.Length;
                }
            }
        }
        if (totalFloats < 9 || totalIndices < 3)
        {
            Serilog.Log.Information("[WATER_MEGA] Skip pack: total={Total} local={Local} alreadyInMega={Mega} floats={Floats}",
                _waterEntries.Count, localEntries, alreadyBuiltCount, totalFloats);
            return;
        }

        var megaVerts = new float[totalFloats];
        var megaIndices = new uint[totalIndices];
        var vCursor = 0;
        var iCursor = 0;
        var packedCount = 0;

        for (var i = 0; i < _waterEntries.Count; i++)
        {
            if (_waterEntries[i].Renderer is not WaterRenderer wr) continue;
            wr.IsInMegaBuffer = false;
            var srcV = wr.PendingMegaVerts;
            var srcI = wr.PendingMegaIndices;
            if (srcV is null || srcI is null || srcV.Length < 9 || srcI.Length < 3 || wr.Component is null)
                continue;

            var baseVert = vCursor / 3;
            var wm = wr.Component.WorldMatrix;
            // Pre-bake world transform for local water bodies (lakes/rivers/pools) -> 1 single Identity draw call per bucket!
            if (wr.IsLocalWaterBody)
            {
                for (var vi = 0; vi < srcV.Length; vi += 3)
                {
                    var p = Vector3.TransformPosition(new Vector3(srcV[vi], srcV[vi + 1], srcV[vi + 2]), wm);
                    megaVerts[vCursor++] = p.X;
                    megaVerts[vCursor++] = p.Y;
                    megaVerts[vCursor++] = p.Z;
                }
            }
            else
            {
                Array.Copy(srcV, 0, megaVerts, vCursor, srcV.Length);
                vCursor += srcV.Length;
            }

            Array.Copy(srcI, 0, megaIndices, iCursor, srcI.Length);
            wr.MegaBaseVertex = baseVert;
            wr.MegaFirstIndex = iCursor;
            wr.MegaIndexCount = srcI.Length;
            wr.IsInMegaBuffer = true;
            // Keep PendingMegaVerts/Indices (~460 KB total for entire map!) until WaterRenderer.Destroy()
            // so future EnsureSortedRenderList() rebuilds during cell streaming remain 100% idempotent!
            iCursor += srcI.Length;
            packedCount++;
        }

        _waterMegaVao = GL.GenVertexArray();
        _waterMegaVbo = GL.GenBuffer();
        _waterMegaEbo = GL.GenBuffer();

        GL.BindVertexArray(_waterMegaVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _waterMegaVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vCursor * sizeof(float), megaVerts, BufferUsage.StaticDraw);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _waterMegaEbo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, iCursor * sizeof(uint), megaIndices, BufferUsage.StaticDraw);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), 0);
        GL.EnableVertexAttribArray(0);
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        _waterMegaBuilt = true;
        Serilog.Log.Information("[WATER_MEGA] Built VAO={Vao} packed={Packed}/{Total} verts={Verts} indices={Idx}",
            _waterMegaVao, packedCount, _waterEntries.Count, vCursor / 3, iCursor);
    }

    private int RenderVisibleWaterBatched(CameraComponent camera, RenderSettings settings, out long waterTris)
    {
        waterTris = 0;
        if (_visibleWaterScratch.Count == 0) return 0;

        EnsureWaterMegaBuffer();
        var drawCalls = 0;
        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;

        _wmCmdsLocal0.Clear();
        _wmCmdsLocal1.Clear();
        _wmCmdsSlurp0.Clear();
        _wmCmdsSlurp1.Clear();
        _wmAllCmds.Clear();
        _wmFallback.Clear();

        for (var i = 0; i < _visibleWaterScratch.Count; i++)
        {
            if (_visibleWaterScratch[i] is not WaterRenderer wr) continue;
            if (!wr.IsLocalWaterBody || !_waterMegaBuilt || !wr.IsInMegaBuffer)
            {
                _wmFallback.Add(wr);
                continue;
            }
            var cmd = new DrawElementsIndirectCommand
            {
                Count = (uint)wr.MegaIndexCount,
                InstanceCount = 1u,
                FirstIndex = (uint)wr.MegaFirstIndex,
                BaseVertex = wr.MegaBaseVertex,
                BaseInstance = 0u
            };
            if (wr.IsSlurpWater)
            {
                if (wr.WaterLodTier == 0) _wmCmdsSlurp0.Add(cmd);
                else _wmCmdsSlurp1.Add(cmd);
            }
            else
            {
                if (wr.WaterLodTier == 0) _wmCmdsLocal0.Add(cmd);
                else _wmCmdsLocal1.Add(cmd);
            }
            waterTris += wr.MegaIndexCount / 3L;
        }

        // 1. Render non-local water (cooked ocean + outer horizon ring chunks, ~1-5 draws) first with DepthMask ON.
        for (var i = 0; i < _wmFallback.Count; i++)
        {
            var wr = _wmFallback[i];
            wr.Render(camera);
            waterTris += wr.IndexCount / 3L;
            drawCalls++;
        }

        // 2. Collapse ALL 45-65+ frustum-visible local rivers/lakes/pools into 1 single GPU indirect upload + 1-4 MDI calls!
        var totalCmds = _wmCmdsLocal0.Count + _wmCmdsLocal1.Count + _wmCmdsSlurp0.Count + _wmCmdsSlurp1.Count;
        if (totalCmds > 0 && _waterMegaVao != 0)
        {
            var sL0 = 0; var cL0 = _wmCmdsLocal0.Count; if (cL0 > 0) _wmAllCmds.AddRange(_wmCmdsLocal0);
            var sL1 = _wmAllCmds.Count; var cL1 = _wmCmdsLocal1.Count; if (cL1 > 0) _wmAllCmds.AddRange(_wmCmdsLocal1);
            var sS0 = _wmAllCmds.Count; var cS0 = _wmCmdsSlurp0.Count; if (cS0 > 0) _wmAllCmds.AddRange(_wmCmdsSlurp0);
            var sS1 = _wmAllCmds.Count; var cS1 = _wmCmdsSlurp1.Count; if (cS1 > 0) _wmAllCmds.AddRange(_wmCmdsSlurp1);

            var cmdSize = System.Runtime.CompilerServices.Unsafe.SizeOf<DrawElementsIndirectCommand>();
            var span = CollectionsMarshal.AsSpan(_wmAllCmds);
            var byteLen = span.Length * cmdSize;

            _waterMdiRingIdx = (_waterMdiRingIdx + 1) % _waterMdiBufs.Length;
            if (_waterMdiBufs[_waterMdiRingIdx] == 0)
                _waterMdiBufs[_waterMdiRingIdx] = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, _waterMdiBufs[_waterMdiRingIdx]);
            if (_waterMdiCaps[_waterMdiRingIdx] < byteLen)
            {
                var cap = Math.Max(byteLen, 16 * 1024);
                GL.BufferData(BufferTarget.DrawIndirectBuffer, cap, IntPtr.Zero, BufferUsage.StreamDraw);
                _waterMdiCaps[_waterMdiRingIdx] = cap;
            }
            unsafe
            {
                fixed (DrawElementsIndirectCommand* p = span)
                    GL.BufferSubData(BufferTarget.DrawIndirectBuffer, IntPtr.Zero, byteLen, (IntPtr)p);
            }

            var shader = ShaderProgram.GetOrCreate("water");
            GL.DepthMask(false);
            shader.SetMatrix4("uTransform", Matrix4.Identity);
            GL.BindVertexArray(_waterMegaVao);

            static int FlushMdi(ShaderProgram s, int lodTier, int slurp, int startCmd, int count, int strideBytes)
            {
                if (count == 0) return 0;
                s.SetUniform("uWaterLodTier", lodTier);
                s.SetUniform("uIsSlurpWater", slurp);
                GL.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedInt, (IntPtr)(startCmd * strideBytes), count, 0);
                return 1;
            }

            drawCalls += FlushMdi(shader, 0, 0, sL0, cL0, cmdSize);
            drawCalls += FlushMdi(shader, 1, 0, sL1, cL1, cmdSize);
            drawCalls += FlushMdi(shader, 0, 1, sS0, cS0, cmdSize);
            drawCalls += FlushMdi(shader, 1, 1, sS1, cS1, cmdSize);

            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
            GL.BindVertexArray(0);
            if (!isOverdraw && !isWireframe)
                GL.DepthMask(true);
        }

        return drawCalls;
    }

    public bool TryGetWaterSurfaceAt(Vector3 camPos, float oceanLevel, out float surfaceY, out bool isSlurp)
    {
        var bestY = float.MaxValue;
        var bestSlurp = false;
        var found = false;

        // 1. Local WaterBody lakes, sloping rivers, pools & Slurp rivers (exact barycentric surface triangle test)
        for (var i = 0; i < _waterRenderers.Count; i++)
        {
            if (_waterRenderers[i] is WaterRenderer { IsLocalWaterBody: true } wr
                && wr.TrySampleSurfaceY(camPos, out var wy)
                && wy < bestY)
            {
                bestY = wy;
                bestSlurp = wr.IsSlurpWater;
                found = true;
            }
        }

        // 2. Static-mesh water surfaces (swimming pools, fountains, cave basins, custom water meshes) using cached AABBs
        for (var i = 0; i < _waterStaticEntries.Count; i++)
        {
            ref readonly var we = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_waterStaticEntries)[i];
            if (camPos.X < we.Min.X || camPos.X > we.Max.X || camPos.Z < we.Min.Z || camPos.Z > we.Max.Z)
                continue;
            var topY = we.Max.Y;
            if (camPos.Y < topY - 0.02f && camPos.Y > we.Min.Y - 30.0f && topY < bestY)
            {
                bestY = topY;
                bestSlurp = we.IsSlurp;
                found = true;
            }
        }

        // 3. Global ocean level
        if (camPos.Y < oceanLevel - 0.02f && oceanLevel < bestY)
        {
            bestY = oceanLevel;
            bestSlurp = false;
            found = true;
        }

        surfaceY = found ? bestY : oceanLevel;
        isSlurp = bestSlurp;
        return found;
    }

    public bool TryFindElevatedLocalWaterSpot(float oceanLevel, out Vector3 spotPos, out float surfY, out bool isSlurp)
    {
        spotPos = Vector3.Zero;
        surfY = oceanLevel;
        isSlurp = false;
        for (var i = 0; i < _waterEntries.Count; i++)
        {
            ref readonly var we = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_waterEntries)[i];
            if (we.Renderer is not WaterRenderer { IsLocalWaterBody: true } wr || wr.Component is null)
                continue;
            var wMin = we.Min;
            var wMax = we.Max;
            if (wMax.Y < oceanLevel + 2.5f) continue;
            // Sample a small 5x5 grid across this elevated river/lake AABB to locate a true interior water triangle
            for (var gz = 1; gz <= 5; gz++)
            for (var gx = 1; gx <= 5; gx++)
            {
                var tx = wMin.X + (wMax.X - wMin.X) * (gx / 6f);
                var tz = wMin.Z + (wMax.Z - wMin.Z) * (gz / 6f);
                var probe = new Vector3(tx, wMin.Y - 1.5f, tz);
                if (wr.TrySampleSurfaceY(probe, out var sy) && sy > oceanLevel + 2.0f)
                {
                    spotPos = new Vector3(tx, sy - 1.4f, tz);
                    surfY = sy;
                    isSlurp = wr.IsSlurpWater;
                    return true;
                }
            }
        }
        return false;
    }

}
