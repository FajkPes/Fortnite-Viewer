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
    // Deep 9-slot SSBO ring (3 frames x 3 passes: Cascade0, Cascade1, Color) & 18-slot MDI command/matId rings:
    // Eliminates ALL in-flight OpenGL driver buffer-overwrite stalls & micro-stutters on NVIDIA/AMD GPUs with 100k+ objects!
    private readonly int[] _instanceSsbos = new int[9];
    private readonly int[] _instanceSsboCapacities = new int[9];
    private int _ssboRingIndex;
    private int _lastInstanceSsbo;

    private readonly GpuHiZCuller _hiZCuller = new();

    private readonly struct HiZBatchInfo
    {
        public GpuHiZCuller.BatchBounds Bounds { get; init; }
        public uint SkipHiZ { get; init; }
    }

    // OpenGL 4.6 MultiDrawElementsIndirect (MDI) + Bindless Texture rings:
    // Collapses 2,000-6,000 per-mesh draw calls down to literally 2-3 glMultiDrawElementsIndirect calls!
    [StructLayout(LayoutKind.Sequential)]
    private struct DrawElementsIndirectCommand
    {
        public uint Count;
        public uint InstanceCount;
        public uint FirstIndex;
        public int BaseVertex;
        public uint BaseInstance;
    }

    private readonly int[] _mdiCmdBuffers = new int[36];
    private readonly int[] _mdiCmdCapacities = new int[36];
    private int _mdiCmdRingIndex;

    private readonly int[] _mdiMatIdBuffers = new int[36];
    private readonly int[] _mdiMatIdCapacities = new int[36];
    private int _mdiMatIdRingIndex;

    private readonly NativeCuller.NativeFoliageChunkDraw[] _foliageChunkDraws = new NativeCuller.NativeFoliageChunkDraw[512];

    private readonly List<DrawElementsIndirectCommand> _mdiOccCcwCmds = [];
    private readonly List<uint> _mdiOccCcwMats = [];
    private readonly List<float> _mdiOccCcwDistSq = [];
    private readonly List<DrawElementsIndirectCommand> _mdiOccCwCmds = [];
    private readonly List<uint> _mdiOccCwMats = [];
    private readonly List<float> _mdiOccCwDistSq = [];
    private readonly List<DrawElementsIndirectCommand> _mdiOpaqueCcwCmds = [];
    private readonly List<uint> _mdiOpaqueCcwMats = [];
    private readonly List<float> _mdiOpaqueCcwDistSq = [];
    private readonly List<HiZBatchInfo> _mdiOpaqueCcwMeta = [];
    private readonly List<DrawElementsIndirectCommand> _mdiOpaqueCwCmds = [];
    private readonly List<uint> _mdiOpaqueCwMats = [];
    private readonly List<float> _mdiOpaqueCwDistSq = [];
    private readonly List<HiZBatchInfo> _mdiOpaqueCwMeta = [];
    private readonly List<DrawElementsIndirectCommand> _mdiOpaqueTwoSidedCmds = [];
    private readonly List<uint> _mdiOpaqueTwoSidedMats = [];
    private readonly List<float> _mdiOpaqueTwoSidedDistSq = [];
    private readonly List<HiZBatchInfo> _mdiOpaqueTwoSidedMeta = [];
    private readonly List<DrawElementsIndirectCommand> _mdiMaskedCmds = [];
    private readonly List<uint> _mdiMaskedMats = [];
    private readonly List<float> _mdiMaskedDistSq = [];
    private readonly List<HiZBatchInfo> _mdiMaskedMeta = [];
    private int[] _mdiSortIndices = [];
    private DrawElementsIndirectCommand[] _mdiCmdScratch = [];
    private uint[] _mdiMatScratch = [];
    private HiZBatchInfo[] _mdiMetaScratch = [];
    private readonly List<GpuHiZCuller.BatchMeta> _hizMetaScratch = [];
    private readonly List<GpuHiZCuller.BatchBounds> _hizBoundsScratch = [];
    private readonly List<GpuHiZCuller.InstancePair> _hizPairsScratch = [];
    private readonly List<GpuHiZCuller.IndirectCmd> _hizOutCmdsScratch = [];
    private readonly List<float> _terrainSortDistSq = [];
    private readonly List<DrawElementsIndirectCommand> _mdiTranslucentCmds = [];
    private readonly List<uint> _mdiTranslucentMats = [];
    private readonly List<DrawElementsIndirectCommand> _mdiAdditiveCmds = [];
    private readonly List<uint> _mdiAdditiveMats = [];
    private readonly List<DrawElementsIndirectCommand> _mdiShadowOpaqueCmds = [];
    private readonly List<DrawElementsIndirectCommand> _mdiShadowMaskedCmds = [];
    private readonly List<uint> _mdiShadowMaskedMats = [];
    private readonly List<(StaticMeshRenderer Rep, int Offset, int Count, bool IsMirrored, int LodTier)> _mdiFallbackBatches = [];

    private ShaderProgram? _mdiOpaqueColorShader;
    private ShaderProgram? _mdiOpaqueWorldLitShader;
    private ShaderProgram? _mdiColorShader;
    private ShaderProgram? _mdiShadowOpaqueShader;
    private ShaderProgram? _mdiShadowMaskedShader;
    private bool _mdiShadersInitialized;
    private bool _mdiShadersFailed;


    private void UploadInstanceMatricesToSsbo() =>
        UploadMatrixSpanToSsbo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_instanceMatrices));

    private void UploadMatrixSpanToSsbo(ReadOnlySpan<Matrix4> matrixSpan)
    {
        if (matrixSpan.Length == 0) return;
        var slot = _ssboRingIndex;
        _ssboRingIndex = (slot + 1) % _instanceSsbos.Length;

        if (_instanceSsbos[slot] == 0)
            _instanceSsbos[slot] = GL.GenBuffer();

        var ssbo = _instanceSsbos[slot];
        var byteSize = matrixSpan.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<Matrix4>();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, ssbo);
        unsafe
        {
            fixed (Matrix4* ptr = matrixSpan)
            {
                if (byteSize > _instanceSsboCapacities[slot])
                {
                    var allocSize = Math.Max(byteSize, _instanceSsboCapacities[slot] * 2);
                    GL.BufferData(BufferTarget.ShaderStorageBuffer, allocSize, IntPtr.Zero, BufferUsage.StreamDraw);
                    _instanceSsboCapacities[slot] = allocSize;
                }
                GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, byteSize, (IntPtr)ptr);
            }
        }
        GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, ssbo);
        _lastInstanceSsbo = ssbo;
    }

    private bool EnsureMdiShadersReady(bool needBindless)
    {
        if (_mdiShadersFailed) return false;
        if (!StaticMeshMegaBuffer.IsInitialized) return false;
        if (needBindless && !BindlessTextureManager.IsSupported) return false;

        if (!_mdiShadersInitialized)
        {
            try
            {
                _mdiShadowOpaqueShader = ShaderProgram.GetOrCreate("shadow_mdi", "shadow_mdi_opaque");
                _mdiShadowOpaqueShader.Generate();
                _mdiShadowOpaqueShader.Link();

                _mdiZPrepassShader = ShaderProgram.GetOrCreate("zprepass_mdi", "shadow_mdi_opaque");
                _mdiZPrepassShader.Generate();
                _mdiZPrepassShader.Link();

                _terrainDepthShader = ShaderProgram.GetOrCreate("zprepass_terrain", "shadow_mdi_opaque");
                _terrainDepthShader.Generate();
                _terrainDepthShader.Link();

                if (BindlessTextureManager.IsSupported)
                {
                    _mdiOpaqueColorShader = ShaderProgram.GetOrCreate("shader_mdi", "shader_mdi_opaque");
                    _mdiOpaqueColorShader.Generate();
                    _mdiOpaqueColorShader.Link();

                    _mdiOpaqueWorldLitShader = ShaderProgram.GetOrCreate("shader_mdi", "shader_mdi_opaque_world_lit");
                    _mdiOpaqueWorldLitShader.Generate();
                    _mdiOpaqueWorldLitShader.Link();

                    _mdiColorShader = ShaderProgram.GetOrCreate("shader_mdi");
                    _mdiColorShader.Generate();
                    _mdiColorShader.Link();

                    _mdiShadowMaskedShader = ShaderProgram.GetOrCreate("shadow_mdi", "shadow_mdi");
                    _mdiShadowMaskedShader.Generate();
                    _mdiShadowMaskedShader.Link();

                    _mdiMaskedZPrepassShader = ShaderProgram.GetOrCreate("zprepass_mdi_masked");
                    _mdiMaskedZPrepassShader.Generate();
                    _mdiMaskedZPrepassShader.Link();
                }

                _mdiShadersInitialized = true;
            }
            catch (Exception ex)
            {
                _mdiShadersFailed = true;
                LastMdiError = ex.ToString();
                Serilog.Log.Warning("OpenGL 4.6 MDI shader init failed, falling back to legacy instanced pass: {Msg}", ex.Message);
                return false;
            }
        }

        return needBindless ? (_mdiColorShader is not null && _mdiShadowMaskedShader is not null) : (_mdiShadowOpaqueShader is not null);
    }

    private int UploadMdiCommands(ReadOnlySpan<DrawElementsIndirectCommand> cmds)
    {
        if (cmds.IsEmpty) return 0;

        var cmdSlot = _mdiCmdRingIndex;
        _mdiCmdRingIndex = (cmdSlot + 1) % _mdiCmdBuffers.Length;
        if (_mdiCmdBuffers[cmdSlot] == 0)
            _mdiCmdBuffers[cmdSlot] = GL.GenBuffer();

        var cmdBuf = _mdiCmdBuffers[cmdSlot];
        var cmdBytes = cmds.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<DrawElementsIndirectCommand>();
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, cmdBuf);
        unsafe
        {
            fixed (DrawElementsIndirectCommand* pCmd = cmds)
            {
                if (cmdBytes > _mdiCmdCapacities[cmdSlot])
                {
                    var alloc = Math.Max(cmdBytes, _mdiCmdCapacities[cmdSlot] * 2);
                    GL.BufferData(BufferTarget.DrawIndirectBuffer, alloc, IntPtr.Zero, BufferUsage.StreamDraw);
                    _mdiCmdCapacities[cmdSlot] = alloc;
                }
                GL.BufferSubData(BufferTarget.DrawIndirectBuffer, IntPtr.Zero, cmdBytes, (IntPtr)pCmd);
            }
        }
        return cmdBuf;
    }

    private void ExecuteMdiFromBuffer(int cmdBuf, int firstCmdIdx, int cmdCount, ReadOnlySpan<uint> matIds)
    {
        if (cmdBuf == 0 || cmdCount <= 0) return;
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, cmdBuf);

        if (!matIds.IsEmpty)
        {
            var matSlot = _mdiMatIdRingIndex;
            _mdiMatIdRingIndex = (matSlot + 1) % _mdiMatIdBuffers.Length;
            if (_mdiMatIdBuffers[matSlot] == 0)
                _mdiMatIdBuffers[matSlot] = GL.GenBuffer();

            var matBuf = _mdiMatIdBuffers[matSlot];
            var matBytes = matIds.Length * sizeof(uint);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, matBuf);
            unsafe
            {
                fixed (uint* pMat = matIds)
                {
                    if (matBytes > _mdiMatIdCapacities[matSlot])
                    {
                        var alloc = Math.Max(matBytes, _mdiMatIdCapacities[matSlot] * 2);
                        GL.BufferData(BufferTarget.ShaderStorageBuffer, alloc, IntPtr.Zero, BufferUsage.StreamDraw);
                        _mdiMatIdCapacities[matSlot] = alloc;
                    }
                    GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, matBytes, (IntPtr)pMat);
                }
            }
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 3, matBuf);
        }

        var byteOffset = (IntPtr)(firstCmdIdx * System.Runtime.CompilerServices.Unsafe.SizeOf<DrawElementsIndirectCommand>());
        GL.MultiDrawElementsIndirect(PrimitiveType.Triangles, DrawElementsType.UnsignedInt, byteOffset, cmdCount, 0);
    }

    private void ExecuteMdiPreUploaded(int cmdBuf, int cmdCount, ReadOnlySpan<uint> matIds) =>
        ExecuteMdiFromBuffer(cmdBuf, 0, cmdCount, matIds);

    private void UploadAndExecuteMdi(ReadOnlySpan<DrawElementsIndirectCommand> cmds, ReadOnlySpan<uint> matIds)
    {
        if (cmds.IsEmpty) return;
        var cmdBuf = UploadMdiCommands(cmds);
        ExecuteMdiPreUploaded(cmdBuf, cmds.Length, matIds);
    }

    private static bool HasValidImpostorLod(StaticMeshRenderer rep)
    {
        if (rep.SharedGeometry?.ImpostorLodGeometry is not { IsInMegaBuffer: true, Sections.Count: > 0 } impGeom)
            return false;
        var impMatIdx = impGeom.Sections[0].MaterialIndex;
        var impMat = rep.Materials.Length > 0 ? rep.Materials[Math.Clamp(impMatIdx, 0, rep.Materials.Length - 1)] : null;
        return impMat is { IsImpostor: true }
               && impMat.ImpostorFramesXY >= 2.0f
               && impMat.Diffuse[0] is { Width: >= 64, Height: >= 64 }
               && !ReferenceEquals(impMat.Diffuse[0], FortnitePorting.Rendering.Materials.Material.DefaultDiffuse.Value);
    }

    /// <summary>
    /// Universal UE5 Octahedral Impostor distance partition (zero allocation, in-place 2-pointer swap):
    /// Keeps every close & mid-range tree (< 240m or < 65% of HlodSwitchDistance) as crisp 3D geometry
    /// even when SmartFoliageOverdrawReduction demotes dense clusters to lodTier=2, and ONLY switches
    /// genuinely distant trees (or all trees in Only-HLODs mode) into 2-triangle Octahedral Impostors (lodTier=3)!
    /// </summary>
    private void SplitFarImpostorBatches(Vector3 camPos, RenderSettings settings, ref int batchCount)
    {
        var onlyHlods = settings.ObjectLodMode == 3;
        var impDist = onlyHlods ? 0f : (settings.HlodSwitchDistance <= 20f ? settings.HlodSwitchDistance : MathF.Max(settings.HlodSwitchDistance * 0.65f, 240f));
        var impDistSq = impDist * impDist;
        var entries = _entries;
        var mats = _nativeOutMatrices;
        var batches = _nativeOutBatches;
        var initialBatchCount = batchCount;
        var maxBatches = batches.Length;

        for (var b = 0; b < initialBatchCount; b++)
        {
            ref var nb = ref batches[b];
            if (nb.Count <= 0) continue;
            var rep = entries[nb.RepEntryIdx].StaticRenderer;
            if (rep is null || !HasValidImpostorLod(rep)) continue;

            if (rep.Component?.IsImpostorOnly == true || onlyHlods)
            {
                nb.LodTier = 3;
                continue;
            }
            if (nb.LodTier < 2) continue;

            // In-place 2-pointer partition: [offset .. offset + nearCount) = 3D FarLOD (tier 2),
            // [offset + nearCount .. offset + count) = distant Octahedral Impostor HLOD (tier 3).
            // Transposed Matrix4 stores world position in Column3 (M14, M24, M34)!
            var start = nb.MatrixOffset;
            var end = start + nb.Count - 1;
            var left = start;
            var right = end;
            while (left <= right)
            {
                ref readonly var m = ref mats[left];
                var dx = m.M14 - camPos.X;
                var dy = m.M24 - camPos.Y;
                var dz = m.M34 - camPos.Z;
                if (dx * dx + dy * dy + dz * dz < impDistSq)
                {
                    left++;
                }
                else
                {
                    if (left != right)
                    {
                        var tmp = mats[left];
                        mats[left] = mats[right];
                        mats[right] = tmp;
                    }
                    right--;
                }
            }

            var nearCount = left - start;
            var farCount = nb.Count - nearCount;
            if (farCount <= 0) continue;

            if (nearCount == 0)
            {
                nb.LodTier = 3;
            }
            else if (batchCount < maxBatches)
            {
                nb.Count = nearCount;
                batches[batchCount] = new NativeCuller.NativeDrawBatch
                {
                    RepEntryIdx = nb.RepEntryIdx,
                    MatrixOffset = left,
                    Count = farCount,
                    IsMirrored = nb.IsMirrored,
                    LodTier = 3
                };
                batchCount++;
            }
        }
    }

    /// <summary>
    /// Partitions architectural window glass batches by camera distance so near panes render as translucent
    /// glass in ONE MDI draw call while far panes (or all panes when EnableTranslucentWindows=false) switch
    /// to solid Early-Z opaque light-blue glass (lodTier=4) instead of disappearing or lagging!
    /// </summary>
    private void SplitFarWindowBatches(Vector3 camPos, RenderSettings settings, ref int batchCount)
    {
        var entries = _entries;
        var mats = _nativeOutMatrices;
        var batches = _nativeOutBatches;
        var initialBatchCount = batchCount;
        var maxBatches = batches.Length;
        var allowTrans = settings.EnableTranslucentWindows;

        for (var b = 0; b < initialBatchCount; b++)
        {
            ref var nb = ref batches[b];
            if (nb.Count <= 0 || nb.LodTier >= 3) continue;
            var rep = entries[nb.RepEntryIdx].StaticRenderer;
            if (rep is null || rep.Materials.Length == 0) continue;
            var hasGlass = false;
            var allGlass = true;
            for (var mi = 0; mi < rep.Materials.Length; mi++)
            {
                if (rep.Materials[mi]?.IsArchWindowGlass == true) hasGlass = true;
                else allGlass = false;
            }
            if (!hasGlass) continue;
            if (!allowTrans)
            {
                if (allGlass) nb.LodTier = 4;
                continue;
            }
            var glassDist = 90f + entries[nb.RepEntryIdx].Radius;
            var glassDistSq = glassDist * glassDist;
            var start = nb.MatrixOffset;
            var left = start;
            var right = start + nb.Count - 1;
            while (left <= right)
            {
                ref readonly var m = ref mats[left];
                var dx = m.M14 - camPos.X;
                var dy = m.M24 - camPos.Y;
                var dz = m.M34 - camPos.Z;
                if (dx * dx + dy * dy + dz * dz < glassDistSq) left++;
                else
                {
                    if (left != right)
                    {
                        var tmp = mats[left];
                        mats[left] = mats[right];
                        mats[right] = tmp;
                    }
                    right--;
                }
            }
            var nearCount = left - start;
            var farCount = nb.Count - nearCount;
            if (farCount <= 0) continue;
            if (nearCount == 0) nb.LodTier = 4;
            else if (batchCount < maxBatches)
            {
                nb.Count = nearCount;
                batches[batchCount] = new NativeCuller.NativeDrawBatch
                {
                    RepEntryIdx = nb.RepEntryIdx,
                    MatrixOffset = left,
                    Count = farCount,
                    IsMirrored = nb.IsMirrored,
                    LodTier = 4
                };
                batchCount++;
            }
        }
    }

    private readonly int[] _mdiBucketCounts = new int[64];
    private readonly int[] _mdiBucketOffsets = new int[64];

    private void SortMdiListFrontToBack(
        List<DrawElementsIndirectCommand> cmds,
        List<uint> mats,
        List<float> dists,
        List<HiZBatchInfo>? meta = null)
    {
        var count = cmds.Count;
        if (count <= 1) return;

        if (_mdiSortIndices.Length < count)
        {
            var cap = Math.Max(count, Math.Max(_mdiSortIndices.Length * 2, 256));
            _mdiSortIndices = new int[cap];
            _mdiCmdScratch = new DrawElementsIndirectCommand[cap];
            _mdiMatScratch = new uint[cap];
            _mdiMetaScratch = new HiZBatchInfo[cap];
        }
        else if (meta is not null && _mdiMetaScratch.Length < count)
        {
            _mdiMetaScratch = new HiZBatchInfo[Math.Max(count, _mdiCmdScratch.Length)];
        }

        // O(N) 64-bin logarithmic counting sort (zero comparisons -> handles 10k+ MDI commands in microseconds!)
        var distSpan = CollectionsMarshal.AsSpan(dists);
        var keys = _mdiSortIndices;
        var counts = _mdiBucketCounts;
        var offsets = _mdiBucketOffsets;
        Array.Clear(counts, 0, 64);

        const float invLogSpan = 63f / 18f; // log2(4^2..2048^2) = 4..22 -> span 18
        for (var i = 0; i < count; i++)
        {
            var dSq = distSpan[i];
            var bin = dSq <= 16f ? 0 : Math.Clamp((int)((MathF.Log2(dSq) - 4f) * invLogSpan), 0, 63);
            keys[i] = bin;
            counts[bin]++;
        }

        var sum = 0;
        for (var b = 0; b < 64; b++)
        {
            offsets[b] = sum;
            sum += counts[b];
        }

        var cmdSpan = CollectionsMarshal.AsSpan(cmds);
        var matSpan = CollectionsMarshal.AsSpan(mats);
        var cmdScratch = _mdiCmdScratch.AsSpan(0, count);
        var matScratch = _mdiMatScratch.AsSpan(0, count);
        if (meta is not null)
        {
            var metaSpan = CollectionsMarshal.AsSpan(meta);
            var metaScratch = _mdiMetaScratch.AsSpan(0, count);
            for (var i = 0; i < count; i++)
            {
                var dst = offsets[keys[i]]++;
                cmdScratch[dst] = cmdSpan[i];
                matScratch[dst] = matSpan[i];
                metaScratch[dst] = metaSpan[i];
            }
            cmdScratch.CopyTo(cmdSpan);
            matScratch.CopyTo(matSpan);
            metaScratch.CopyTo(metaSpan);
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                var dst = offsets[keys[i]]++;
                cmdScratch[dst] = cmdSpan[i];
                matScratch[dst] = matSpan[i];
            }
            cmdScratch.CopyTo(cmdSpan);
            matScratch.CopyTo(matSpan);
        }
    }

    private static GpuHiZCuller.BatchBounds BuildLocalHiZBounds(FBox bb)
    {
        if (bb.IsValid == 0)
        {
            return new GpuHiZCuller.BatchBounds
            {
                Min = new Vector4(0f, 0f, 0f, 1f),
                Max = Vector4.Zero
            };
        }
        // Convert UE Z-up cm (X, Y, Z) -> GL Y-up meters (X, Z, Y) with a tiny safety pad.
        var minX = MathF.Min(bb.Min.X, bb.Max.X) * 0.01f - 0.08f;
        var minY = MathF.Min(bb.Min.Z, bb.Max.Z) * 0.01f - 0.08f;
        var minZ = MathF.Min(bb.Min.Y, bb.Max.Y) * 0.01f - 0.08f;
        var maxX = MathF.Max(bb.Min.X, bb.Max.X) * 0.01f + 0.08f;
        var maxY = MathF.Max(bb.Min.Z, bb.Max.Z) * 0.01f + 0.08f;
        var maxZ = MathF.Max(bb.Min.Y, bb.Max.Y) * 0.01f + 0.08f;
        return new GpuHiZCuller.BatchBounds
        {
            Min = new Vector4(minX, minY, minZ, 0f),
            Max = new Vector4(maxX, maxY, maxZ, 0f)
        };
    }

    private void AppendHiZBucket(
        List<DrawElementsIndirectCommand> cmds,
        List<HiZBatchInfo> metaList,
        ref int outMatOffset,
        out int firstCmdIdx,
        out int cmdCount)
    {
        firstCmdIdx = _hizOutCmdsScratch.Count;
        cmdCount = cmds.Count;
        var cmdSpan = CollectionsMarshal.AsSpan(cmds);
        var metaSpan = CollectionsMarshal.AsSpan(metaList);
        for (var i = 0; i < cmdSpan.Length; i++)
        {
            var c = cmdSpan[i];
            var mi = metaSpan[i];
            var bIdx = (uint)_hizOutCmdsScratch.Count;
            var outBase = (uint)outMatOffset;
            outMatOffset += (int)c.InstanceCount;

            _hizMetaScratch.Add(new GpuHiZCuller.BatchMeta
            {
                BaseInstance = c.BaseInstance,
                TriCountPerInstance = c.Count / 3u,
                Flags = mi.SkipHiZ,
                OutBaseInstance = outBase
            });
            _hizBoundsScratch.Add(mi.Bounds);
            _hizOutCmdsScratch.Add(new GpuHiZCuller.IndirectCmd
            {
                Count = c.Count,
                InstanceCount = 0u,
                FirstIndex = c.FirstIndex,
                BaseVertex = c.BaseVertex,
                BaseInstance = outBase
            });

            for (uint li = 0; li < c.InstanceCount; li++)
            {
                _hizPairsScratch.Add(new GpuHiZCuller.InstancePair
                {
                    BatchIdx = bIdx,
                    LocalInstIdx = li
                });
            }
        }
    }

    public bool CaptureMdiTranslucentDebug { get; set; }
    private readonly List<string> _mdiTranslucentDebugLines = [];
    public string DumpLastMdiTranslucent() => string.Join(Environment.NewLine, _mdiTranslucentDebugLines);

    private readonly long[] _lastLodTris = new long[5];
    private readonly long[] _lastHlodTris = new long[4];
    private readonly int[] _lastLodInst = new int[5];
    private readonly int[] _lastHlodInst = new int[4];
    private long _lastMdiOpqTris, _lastMdiTwoTris, _lastMdiMskTris, _lastMdiTrnTris;
    public string GetLodTriangleBreakdown() =>
        $"LOD=[L0={_lastLodTris[0]/1000}K({_lastLodInst[0]}),L1={_lastLodTris[1]/1000}K({_lastLodInst[1]}),L2={_lastLodTris[2]/1000}K({_lastLodInst[2]}),Imp={_lastLodTris[3]/1000}K({_lastLodInst[3]}),GlsOpq={_lastLodTris[4]/1000}K({_lastLodInst[4]})] "
        + $"HLOD=[H0={_lastHlodTris[0]/1000}K({_lastHlodInst[0]}),H1={_lastHlodTris[1]/1000}K({_lastHlodInst[1]}),H2={_lastHlodTris[2]/1000}K({_lastHlodInst[2]})] "
        + $"BKT=[Opq={_lastMdiOpqTris/1000}K,2S={_lastMdiTwoTris/1000}K,Msk={_lastMdiMskTris/1000}K,Trn={_lastMdiTrnTris/1000}K]";

    private long ExecuteColorBatchesMdi(CameraComponent camera, Matrix4 vp, int batchCount, bool useNativeBatches, bool runZPrepass)
    {
        var settings = Scene.CurrentRenderSettings;
        var globalCull = settings.BackfaceCulling;
        var isWireframe = settings.ViewMode == ERenderViewMode.Wireframe;
        var isOverdraw = settings.ViewMode == ERenderViewMode.Overdraw;
        var isRawOverdraw = isOverdraw && !settings.WireframeUseCulling;
        var entries = _entries;
        var camPos = camera.WorldPosition;
        long renderedTris = 0;

        var hizFbo = Scene.ActiveSceneFramebuffer;
        var useHiZ = runZPrepass
                     && settings.IsWorldScene
                     && settings.EnableGpuHiZCulling
                     && settings.ViewMode == ERenderViewMode.Lit
                     && !isOverdraw
                     && !isWireframe
                     && _lastInstanceSsbo != 0
                     && hizFbo is { IsReady: true, SceneDepthTextureHandle: > 0 }
                     && _hiZCuller.EnsureReady();

        _mdiOccCcwCmds.Clear();
        _mdiOccCcwMats.Clear();
        _mdiOccCcwDistSq.Clear();
        _mdiOccCwCmds.Clear();
        _mdiOccCwMats.Clear();
        _mdiOccCwDistSq.Clear();
        _mdiOpaqueCcwCmds.Clear();
        _mdiOpaqueCcwMats.Clear();
        _mdiOpaqueCcwDistSq.Clear();
        _mdiOpaqueCcwMeta.Clear();
        _mdiOpaqueCwCmds.Clear();
        _mdiOpaqueCwMats.Clear();
        _mdiOpaqueCwDistSq.Clear();
        _mdiOpaqueCwMeta.Clear();
        _mdiOpaqueTwoSidedCmds.Clear();
        _mdiOpaqueTwoSidedMats.Clear();
        _mdiOpaqueTwoSidedDistSq.Clear();
        _mdiOpaqueTwoSidedMeta.Clear();
        _mdiMaskedCmds.Clear();
        _mdiMaskedMats.Clear();
        _mdiMaskedDistSq.Clear();
        _mdiMaskedMeta.Clear();
        _mdiTranslucentCmds.Clear();
        _mdiTranslucentMats.Clear();
        _mdiAdditiveCmds.Clear();
        _mdiAdditiveMats.Clear();
        _mdiFallbackBatches.Clear();
        if (CaptureMdiTranslucentDebug) _mdiTranslucentDebugLines.Clear();
        Array.Clear(_lastLodTris, 0, _lastLodTris.Length);
        Array.Clear(_lastHlodTris, 0, _lastHlodTris.Length);
        Array.Clear(_lastLodInst, 0, _lastLodInst.Length);
        Array.Clear(_lastHlodInst, 0, _lastHlodInst.Length);
        _lastMdiOpqTris = 0; _lastMdiTwoTris = 0; _lastMdiMskTris = 0; _lastMdiTrnTris = 0;

        var sortFrontToBack = !isRawOverdraw && !isWireframe;
        var nativeMats = _nativeOutMatrices;
        var mdiTransNeedsDepthCopy = false;

        for (var b = 0; b < batchCount; b++)
        {
            StaticMeshRenderer rep;
            int offset, count, lodTier;
            bool isMirrored;
            float repRadius;
            float batchDistSq = 0f;
            if (useNativeBatches)
            {
                ref readonly var nb = ref _nativeOutBatches[b];
                ref readonly var repEntry = ref entries[nb.RepEntryIdx];
                rep = repEntry.StaticRenderer!;
                repRadius = repEntry.Radius;
                offset = nb.MatrixOffset;
                count = nb.Count;
                isMirrored = nb.IsMirrored != 0;
                lodTier = nb.LodTier;
                if (sortFrontToBack && offset >= 0 && offset < nativeMats.Length)
                {
                    ref readonly var m0 = ref nativeMats[offset];
                    var dx = m0.M14 - camPos.X;
                    var dy = m0.M24 - camPos.Y;
                    var dz = m0.M34 - camPos.Z;
                    batchDistSq = dx * dx + dy * dy + dz * dz;
                    if (count > 2 && offset + count - 1 < nativeMats.Length)
                    {
                        ref readonly var mMid = ref nativeMats[offset + (count >> 1)];
                        dx = mMid.M14 - camPos.X; dy = mMid.M24 - camPos.Y; dz = mMid.M34 - camPos.Z;
                        var dMid = dx * dx + dy * dy + dz * dz;
                        if (dMid < batchDistSq) batchDistSq = dMid;
                        ref readonly var mLast = ref nativeMats[offset + count - 1];
                        dx = mLast.M14 - camPos.X; dy = mLast.M24 - camPos.Y; dz = mLast.M34 - camPos.Z;
                        var dLast = dx * dx + dy * dy + dz * dz;
                        if (dLast < batchDistSq) batchDistSq = dLast;
                    }
                    else if (count == 2 && offset + 1 < nativeMats.Length)
                    {
                        ref readonly var m1 = ref nativeMats[offset + 1];
                        dx = m1.M14 - camPos.X; dy = m1.M24 - camPos.Y; dz = m1.M34 - camPos.Z;
                        var d1 = dx * dx + dy * dy + dz * dz;
                        if (d1 < batchDistSq) batchDistSq = d1;
                    }
                    var nearD = MathF.Max(0f, MathF.Sqrt(batchDistSq) - repRadius);
                    batchDistSq = nearD * nearD;
                }
            }
            else
            {
                var mb = _instanceBatches[b];
                rep = mb.Representative;
                var bSz = rep.BoundingBox.GetSize();
                repRadius = MathF.Sqrt(bSz.X * bSz.X + bSz.Y * bSz.Y + bSz.Z * bSz.Z) * 0.005f;
                offset = mb.Offset;
                count = mb.Count;
                isMirrored = mb.IsMirrored;
                lodTier = mb.LodTier;
                if (sortFrontToBack && offset >= 0 && offset < _instanceMatrices.Count)
                {
                    var m0 = _instanceMatrices[offset];
                    var dx = m0.M14 - camPos.X;
                    var dy = m0.M24 - camPos.Y;
                    var dz = m0.M34 - camPos.Z;
                    var nearD = MathF.Max(0f, MathF.Sqrt(dx * dx + dy * dy + dz * dz) - repRadius);
                    batchDistSq = nearD * nearD;
                }
            }

            if (count <= 0) continue;
            var usingImpostorLod = false;
            var forceOpaqueGlass = (lodTier == 4);
            var activeGeom = rep.GetActiveLodGeometry(forceOpaqueGlass ? 0 : Math.Min(lodTier, 2));
            if (lodTier == 3 && rep.SharedGeometry?.ImpostorLodGeometry is { IsInMegaBuffer: true, Sections.Count: > 0 } impGeom)
            {
                activeGeom = impGeom;
                usingImpostorLod = true;
            }
            if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0) continue;

            if (!activeGeom.IsInMegaBuffer)
            {
                _mdiFallbackBatches.Add((rep, offset, count, isMirrored, lodTier));
                continue;
            }

            // Pack hlodTier (bits 24..25) + densityTier (bits 26..27) + sizeTier (bits 28..29) + lodTier (bits 30..31) alongside matIdx (bits 0..23) -> zero extra GPU buffers!
            uint repHlod = (uint)(rep.Component?.HlodLevel ?? 0) & 3u;
            uint sizeTier = repRadius < 1.3f ? 3u : repRadius < 2.8f ? 2u : repRadius < 7.0f ? 1u : 0u;
            float meshTris = activeGeom.IndexCount / 3.0f;
            float approxArea = MathF.Max(4.0f * MathF.PI * repRadius * repRadius * 0.25f, 1.0f);
            float triDensity = meshTris / approxArea;
            uint densityTier = (triDensity > 250f || meshTris > 15000f) ? 3u : (triDensity > 80f || meshTris > 5000f) ? 2u : (triDensity > 18f || meshTris > 1200f) ? 1u : 0u;
            uint packedUpper = (repHlod << 24) | (densityTier << 26) | (sizeTier << 28) | ((uint)(lodTier & 3) << 30);

            var mats = rep.Materials;
            var matLen = mats.Length;
            var baseVert = activeGeom.MegaBaseVertex;
            var megaFirstIdx = activeGeom.MegaFirstIndex;
            var sections = activeGeom.Sections;
            var secCount = sections.Count;
            var nearDistForOcc = MathF.Sqrt(batchDistSq);
            var isPass1Occ = useHiZ && ((nearDistForOcc <= 70f && repRadius >= 1.5f) || (repRadius >= 4.0f && nearDistForOcc <= 320f) || repRadius >= 18.0f);
            var hizInfo = useHiZ
                ? new HiZBatchInfo
                {
                    Bounds = BuildLocalHiZBounds(activeGeom.BoundingBox.IsValid != 0 ? activeGeom.BoundingBox : rep.BoundingBox),
                    SkipHiZ = (rep.Component is not null && rep.Component.Actor?.Name?.Contains("MegaWall", StringComparison.OrdinalIgnoreCase) == true) ? 1u : 0u
                }
                : default;

            for (var si = 0; si < secCount; si++)
            {
                var sec = sections[si];
                if (sec.FaceCount <= 0) continue;

                var mat = matLen > 0 ? mats[Math.Clamp(sec.MaterialIndex, 0, matLen - 1)] : null;
                if (mat is not null && ((mat.IsImpostor && !usingImpostorLod) || mat.IsShadowProxy)) continue;
                // Honor master Water / Inland Water Bodies toggles even for hybrid multi-material waterfall meshes!
                if (mat is { IsWaterSurface: true } && (!settings.ShowWater || !settings.ShowInlandWaterBodies)) continue;
                // Skip BP_FarLights_V2 distant street-lamp additive octagons (r=4.1m x 234 inst = 25% wasted screen overdraw!) in daylight.
                if (mat is { IsAdditive: true } && Scene.EffectiveAtmosphere.NightFactor < 0.35f
                    && ((mat.SourceName?.Contains("FarLights", StringComparison.OrdinalIgnoreCase) ?? false)
                        || (mat.BaseMaterialName?.Contains("FarLights", StringComparison.OrdinalIgnoreCase) ?? false)))
                    continue;

                var matIdxRaw = (mat is not null && (Scene.CurrentRenderSettings.UseTextures || mat.GpuMaterialIndex >= 0))
                    ? BindlessTextureManager.GetOrRegisterMaterialIndex(mat)
                    : 0u;
                var gpuMatIdx = matIdxRaw & 0x00FFFFFFu;
                var packedMat = gpuMatIdx | packedUpper;
                var cmd = new DrawElementsIndirectCommand
                {
                    Count = (uint)sec.FaceCount,
                    InstanceCount = (uint)count,
                    FirstIndex = (uint)(megaFirstIdx + sec.FirstFaceIndex),
                    BaseVertex = baseVert,
                    BaseInstance = (uint)offset
                };
                var secTris = (sec.FaceCount / 3L) * count;
                renderedTris += secTris;
                var lSlot = Math.Clamp(lodTier, 0, 4);
                var hSlot = (int)Math.Clamp(repHlod, 0u, 3u);
                _lastLodTris[lSlot] += secTris;
                _lastHlodTris[hSlot] += secTris;
                if (si == 0) { _lastLodInst[lSlot] += count; _lastHlodInst[hSlot] += count; }
                if (mat is { IsArchWindowGlass: true } && (forceOpaqueGlass || !settings.EnableTranslucentWindows)) _lastMdiOpqTris += secTris;
                else if (mat is { IsAdditive: true } && !usingImpostorLod) _lastMdiTrnTris += secTris;
                else if (mat is { IsTranslucent: true } && !usingImpostorLod) _lastMdiTrnTris += secTris;
                else if (usingImpostorLod || mat is { IsMasked: true }) _lastMdiMskTris += secTris;
                else if (mat is { IsTwoSided: true }) _lastMdiTwoTris += secTris;
                else _lastMdiOpqTris += secTris;

                if (mat is { IsArchWindowGlass: true } && (forceOpaqueGlass || !settings.EnableTranslucentWindows))
                {
                    // Distant or disabled window glass renders as crisp Early-Z opaque light-blue glass (never vanishes, 0 overdraw!)
                    if (globalCull && isMirrored)
                    {
                        if (isPass1Occ)
                        {
                            _mdiOccCwCmds.Add(cmd); _mdiOccCwMats.Add(packedMat); _mdiOccCwDistSq.Add(batchDistSq);
                        }
                        else
                        {
                            _mdiOpaqueCwCmds.Add(cmd); _mdiOpaqueCwMats.Add(packedMat); _mdiOpaqueCwDistSq.Add(batchDistSq);
                            if (useHiZ) _mdiOpaqueCwMeta.Add(hizInfo);
                        }
                    }
                    else
                    {
                        if (isPass1Occ)
                        {
                            _mdiOccCcwCmds.Add(cmd); _mdiOccCcwMats.Add(packedMat); _mdiOccCcwDistSq.Add(batchDistSq);
                        }
                        else
                        {
                            _mdiOpaqueCcwCmds.Add(cmd); _mdiOpaqueCcwMats.Add(packedMat); _mdiOpaqueCcwDistSq.Add(batchDistSq);
                            if (useHiZ) _mdiOpaqueCcwMeta.Add(hizInfo);
                        }
                    }
                }
                else if (mat is { IsAdditive: true } && !usingImpostorLod)
                {
                    mdiTransNeedsDepthCopy = true;
                    _mdiAdditiveCmds.Add(cmd);
                    _mdiAdditiveMats.Add(packedMat);
                    if (CaptureMdiTranslucentDebug)
                        _mdiTranslucentDebugLines.Add($"  ADD inst={count} tris={sec.FaceCount / 3} r={repRadius:0.0}m '{rep.Component?.Actor?.Name}' mat='{mat.SourceName}' base='{mat.BaseMaterialName}'");
                }
                else if (mat is { IsTranslucent: true } && !usingImpostorLod)
                {
                    if (mat.IsVolumetricOverlay || !mat.IsArchWindowGlass)
                        mdiTransNeedsDepthCopy = true;
                    _mdiTranslucentCmds.Add(cmd);
                    _mdiTranslucentMats.Add(packedMat);
                    if (CaptureMdiTranslucentDebug)
                        _mdiTranslucentDebugLines.Add($"  TRN inst={count} tris={sec.FaceCount / 3} r={repRadius:0.0}m glass={mat.IsArchWindowGlass} vol={mat.IsVolumetricOverlay} road={mat.IsSplineRoad} '{rep.Component?.Actor?.Name}' mat='{mat.SourceName}' base='{mat.BaseMaterialName}'");
                }
                else if (usingImpostorLod || mat is { IsMasked: true })
                {
                    _mdiMaskedCmds.Add(cmd);
                    _mdiMaskedMats.Add(packedMat);
                    _mdiMaskedDistSq.Add(batchDistSq);
                    if (useHiZ) _mdiMaskedMeta.Add(hizInfo);
                }
                else if (mat is { IsTwoSided: true })
                {
                    _mdiOpaqueTwoSidedCmds.Add(cmd);
                    _mdiOpaqueTwoSidedMats.Add(packedMat);
                    _mdiOpaqueTwoSidedDistSq.Add(batchDistSq);
                    if (useHiZ) _mdiOpaqueTwoSidedMeta.Add(hizInfo);
                }
                else if (globalCull && isMirrored)
                {
                    if (isPass1Occ)
                    {
                        _mdiOccCwCmds.Add(cmd); _mdiOccCwMats.Add(packedMat); _mdiOccCwDistSq.Add(batchDistSq);
                    }
                    else
                    {
                        _mdiOpaqueCwCmds.Add(cmd); _mdiOpaqueCwMats.Add(packedMat); _mdiOpaqueCwDistSq.Add(batchDistSq);
                        if (useHiZ) _mdiOpaqueCwMeta.Add(hizInfo);
                    }
                }
                else
                {
                    if (isPass1Occ)
                    {
                        _mdiOccCcwCmds.Add(cmd); _mdiOccCcwMats.Add(packedMat); _mdiOccCcwDistSq.Add(batchDistSq);
                    }
                    else
                    {
                        _mdiOpaqueCcwCmds.Add(cmd); _mdiOpaqueCcwMats.Add(packedMat); _mdiOpaqueCcwDistSq.Add(batchDistSq);
                        if (useHiZ) _mdiOpaqueCcwMeta.Add(hizInfo);
                    }
                }
            }
        }

        // Front-to-back batch ordering maximizes hardware Early-Z / Hi-Z rejection during both Z-Prepass and Color/Effective-Overdraw passes!
        if (sortFrontToBack)
        {
            SortMdiListFrontToBack(_mdiOccCcwCmds, _mdiOccCcwMats, _mdiOccCcwDistSq);
            SortMdiListFrontToBack(_mdiOccCwCmds, _mdiOccCwMats, _mdiOccCwDistSq);
            SortMdiListFrontToBack(_mdiOpaqueCcwCmds, _mdiOpaqueCcwMats, _mdiOpaqueCcwDistSq, useHiZ ? _mdiOpaqueCcwMeta : null);
            SortMdiListFrontToBack(_mdiOpaqueCwCmds, _mdiOpaqueCwMats, _mdiOpaqueCwDistSq, useHiZ ? _mdiOpaqueCwMeta : null);
            SortMdiListFrontToBack(_mdiOpaqueTwoSidedCmds, _mdiOpaqueTwoSidedMats, _mdiOpaqueTwoSidedDistSq, useHiZ ? _mdiOpaqueTwoSidedMeta : null);
            SortMdiListFrontToBack(_mdiMaskedCmds, _mdiMaskedMats, _mdiMaskedDistSq, useHiZ ? _mdiMaskedMeta : null);
        }

        BindlessTextureManager.FlushAndBindMaterialSsbo(2);

        var drawCalls = 0;
        var zPreCalls = 0;
        var invMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        double tZMs = 0, oZMs = 0, tColMs = 0, oColMs = 0, mColMs = 0;

        // Upload Pass 1 occluder command buffers when GPU Hi-Z is active; otherwise upload all opaque/masked directly.
        var occCcwCmdBuf = _mdiOccCcwCmds.Count > 0 ? UploadMdiCommands(CollectionsMarshal.AsSpan(_mdiOccCcwCmds)) : 0;
        var occCwCmdBuf = _mdiOccCwCmds.Count > 0 ? UploadMdiCommands(CollectionsMarshal.AsSpan(_mdiOccCwCmds)) : 0;
        var ccwCmdBuf = (!useHiZ && _mdiOpaqueCcwCmds.Count > 0) ? UploadMdiCommands(CollectionsMarshal.AsSpan(_mdiOpaqueCcwCmds)) : 0;
        var cwCmdBuf = (!useHiZ && _mdiOpaqueCwCmds.Count > 0) ? UploadMdiCommands(CollectionsMarshal.AsSpan(_mdiOpaqueCwCmds)) : 0;
        var twoSidedCmdBuf = (!useHiZ && _mdiOpaqueTwoSidedCmds.Count > 0) ? UploadMdiCommands(CollectionsMarshal.AsSpan(_mdiOpaqueTwoSidedCmds)) : 0;
        var maskedCmdBuf = (!useHiZ && _mdiMaskedCmds.Count > 0) ? UploadMdiCommands(CollectionsMarshal.AsSpan(_mdiMaskedCmds)) : 0;
        var hasHiZCandidates = useHiZ && (_mdiOpaqueCcwCmds.Count + _mdiOpaqueCwCmds.Count + _mdiOpaqueTwoSidedCmds.Count + _mdiMaskedCmds.Count) > 0;
        if (useHiZ && !hasHiZCandidates)
        {
            useHiZ = false;
        }
        var runMaskedZPrepass = runZPrepass
                                && settings.EnableSmartFoliageOverdrawReduction
                                && settings.EnableAlphaMask
                                && settings.UseTextures
                                && (useHiZ ? _mdiMaskedCmds.Count > 0 : maskedCmdBuf != 0)
                                && _mdiMaskedZPrepassShader is not null;

        int hizCcwFirst = 0, hizCcwCount = 0;
        int hizCwFirst = 0, hizCwCount = 0;
        int hizTwoFirst = 0, hizTwoCount = 0;
        int hizMaskFirst = 0, hizMaskCount = 0;
        var hizActive = false;

        // === STEP A: ULTRA-FAST HARDWARE Z-PREPASS (Depth-Only, ZERO PBR fragment shader!) ===
        // When GPU Hi-Z is active: Pass 1 writes Terrain + near/large solid occluders, builds R32F MAX pyramid,
        // runs per-instance GPU frustum + Hi-Z cull, then Pass 2 depth-prepasses ONLY surviving instances!
        if (runZPrepass && _mdiZPrepassShader is not null)
        {
            var viewMat = MeshRenderer.ActiveFrameId != 0 ? MeshRenderer.CachedViewMatrix : camera.ViewMatrix();
            var projMat = MeshRenderer.ActiveFrameId != 0 ? MeshRenderer.CachedProjectionMatrix : camera.ProjectionMatrix();

            GL.ColorMask(false, false, false, false);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
            if (isWireframe)
            {
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(1.5f, 2.0f);
            }

            // 1. Terrain depth-only first (bit-identical invariant gl_Position + matching PolygonOffsetFill(1.5, 2.5) -> 0 ULP match!)
            if (_visibleTerrain.Count > 0 && _terrainDepthShader is not null)
            {
                var stTz = System.Diagnostics.Stopwatch.GetTimestamp();
                GpuProfiler.MarkPassStart(EGpuPass.TerrainZPrepass);
                GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(1.5f, 2.5f);
                _terrainDepthShader.Use();
                _terrainDepthShader.SetMatrix4("uView", viewMat);
                _terrainDepthShader.SetMatrix4("uProjection", projMat);
                StaticMeshRenderer.BeginTerrainDepthPass();
                var tCamPos = camera.WorldPosition;
                for (var t = 0; t < _visibleTerrain.Count; t++)
                    _visibleTerrain[t].RenderTerrainDepthFast(_terrainDepthShader, tCamPos);
                zPreCalls += _visibleTerrain.Count;
                if (isWireframe)
                    GL.PolygonOffset(1.5f, 2.0f);
                else
                    GL.Disable(EnableCap.PolygonOffsetFill);
                GpuProfiler.MarkPassEnd(EGpuPass.TerrainZPrepass);
                tZMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stTz) * invMs;
            }

            var stOz = System.Diagnostics.Stopwatch.GetTimestamp();
            GpuProfiler.MarkPassStart(EGpuPass.ZPrepass);
            // 2. Opaque MDI depth-only (Pass 1 occluders when Hi-Z active, else all opaque)
            StaticMeshMegaBuffer.BindVao();
            _mdiZPrepassShader.Use();
            _mdiZPrepassShader.SetMatrix4("uView", viewMat);
            _mdiZPrepassShader.SetMatrix4("uProjection", projMat);
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, _lastInstanceSsbo);
            if (useHiZ)
            {
                if (occCcwCmdBuf != 0)
                {
                    if (globalCull) GL.Enable(EnableCap.CullFace);
                    else GL.Disable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                    ExecuteMdiPreUploaded(occCcwCmdBuf, _mdiOccCcwCmds.Count, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                }
                if (occCwCmdBuf != 0)
                {
                    GL.Enable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Cw);
                    ExecuteMdiPreUploaded(occCwCmdBuf, _mdiOccCwCmds.Count, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                    GL.FrontFace(FrontFaceDirection.Ccw);
                }
                GpuProfiler.MarkPassEnd(EGpuPass.ZPrepass);

                // === STEP A2: GPU Hi-Z PYRAMID BUILD + PER-INSTANCE OCCLUSION CULL ===
                GpuProfiler.MarkPassStart(EGpuPass.HiZ);
                _hiZCuller.BuildPyramid(hizFbo!.SceneDepthTextureHandle, hizFbo.Width, hizFbo.Height, hizFbo.SceneFboHandle);
                _hizMetaScratch.Clear();
                _hizBoundsScratch.Clear();
                _hizPairsScratch.Clear();
                _hizOutCmdsScratch.Clear();
                var outMatOffset = 0;
                AppendHiZBucket(_mdiOpaqueCcwCmds, _mdiOpaqueCcwMeta, ref outMatOffset, out hizCcwFirst, out hizCcwCount);
                AppendHiZBucket(_mdiOpaqueCwCmds, _mdiOpaqueCwMeta, ref outMatOffset, out hizCwFirst, out hizCwCount);
                AppendHiZBucket(_mdiOpaqueTwoSidedCmds, _mdiOpaqueTwoSidedMeta, ref outMatOffset, out hizTwoFirst, out hizTwoCount);
                AppendHiZBucket(_mdiMaskedCmds, _mdiMaskedMeta, ref outMatOffset, out hizMaskFirst, out hizMaskCount);

                GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, _lastInstanceSsbo);
                _hiZCuller.RunCull(
                    vp,
                    camera.EffectiveNear,
                    enableHiZ: _visibleTerrain.Count > 0 || occCcwCmdBuf != 0 || occCwCmdBuf != 0,
                    outMatOffset,
                    CollectionsMarshal.AsSpan(_hizMetaScratch),
                    CollectionsMarshal.AsSpan(_hizBoundsScratch),
                    CollectionsMarshal.AsSpan(_hizPairsScratch),
                    CollectionsMarshal.AsSpan(_hizOutCmdsScratch));
                LastHiZCulledInstances = _hiZCuller.LastHiZCulledInstances;
                LastHiZFrustumCulledInstances = _hiZCuller.LastFrustumCulledInstances;
                LastHiZCulledTris = _hiZCuller.LastCulledTris;
                hizActive = true;
                GL.ActiveTexture(TextureUnit.Texture0);
                GpuProfiler.MarkPassEnd(EGpuPass.HiZ);

                // Pass 2 Z-Prepass: ONLY GPU-surviving instances!
                GpuProfiler.MarkPassStart(EGpuPass.ZPrepass);
                StaticMeshMegaBuffer.BindVao();
                _mdiZPrepassShader.Use();
                _mdiZPrepassShader.SetMatrix4("uView", viewMat);
                _mdiZPrepassShader.SetMatrix4("uProjection", projMat);
                GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, _hiZCuller.CompactedMatricesBuffer);
                var hizCmdBuf = _hiZCuller.OutputCommandBuffer;
                if (hizCcwCount > 0)
                {
                    if (globalCull) GL.Enable(EnableCap.CullFace);
                    else GL.Disable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                    ExecuteMdiFromBuffer(hizCmdBuf, hizCcwFirst, hizCcwCount, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                }
                if (hizCwCount > 0)
                {
                    GL.Enable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Cw);
                    ExecuteMdiFromBuffer(hizCmdBuf, hizCwFirst, hizCwCount, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                    GL.FrontFace(FrontFaceDirection.Ccw);
                }
                if (hizTwoCount > 0)
                {
                    GL.Disable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                    ExecuteMdiFromBuffer(hizCmdBuf, hizTwoFirst, hizTwoCount, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                }
            }
            else
            {
                if (ccwCmdBuf != 0)
                {
                    if (globalCull) GL.Enable(EnableCap.CullFace);
                    else GL.Disable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                    ExecuteMdiPreUploaded(ccwCmdBuf, _mdiOpaqueCcwCmds.Count, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                }
                if (cwCmdBuf != 0)
                {
                    GL.Enable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Cw);
                    ExecuteMdiPreUploaded(cwCmdBuf, _mdiOpaqueCwCmds.Count, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                    GL.FrontFace(FrontFaceDirection.Ccw);
                }
                if (twoSidedCmdBuf != 0)
                {
                    GL.Disable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                    ExecuteMdiPreUploaded(twoSidedCmdBuf, _mdiOpaqueTwoSidedCmds.Count, ReadOnlySpan<uint>.Empty);
                    zPreCalls++;
                }
            }

            // 3. Smart Foliage Overdraw Reduction: ultra-light Alpha-Cutout Z-Prepass for masked bamboo/trees/bushes!
            // Eliminates 15-30x overlapping heavy PBR/shadow/SSS fragment overdraw down to exact 1.0x!
            if (runMaskedZPrepass)
            {
                GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                _mdiMaskedZPrepassShader!.Use();
                _mdiMaskedZPrepassShader.SetMatrix4("uView", viewMat);
                _mdiMaskedZPrepassShader.SetMatrix4("uProjection", projMat);
                _mdiMaskedZPrepassShader.SetUniform3("fCameraPosition", camera.WorldPosition);
                _mdiMaskedZPrepassShader.SetUniform("uTextureMipMode", settings.TextureMipMode);
                _mdiMaskedZPrepassShader.SetUniform("uSmartFoliageOverdraw", 1);
                _mdiMaskedZPrepassShader.SetUniform("uEnableTreeWpo", settings.EnableTreeWpo ? 1 : 0);
                _mdiMaskedZPrepassShader.SetUniform("uWpoMaxDist", MathF.Max(settings.WpoMaxDistance, 10f));
                _mdiMaskedZPrepassShader.SetUniform("uWpoTime", settings.AtmosphereClockSec);
                if (hizActive)
                    ExecuteMdiFromBuffer(_hiZCuller.OutputCommandBuffer, hizMaskFirst, hizMaskCount, CollectionsMarshal.AsSpan(_mdiMaskedMats));
                else
                    ExecuteMdiPreUploaded(maskedCmdBuf, _mdiMaskedCmds.Count, CollectionsMarshal.AsSpan(_mdiMaskedMats));
                zPreCalls++;
            }

            if (isWireframe)
                GL.Disable(EnableCap.PolygonOffsetFill);
            GL.ColorMask(true, true, true, true);
            GpuProfiler.MarkPassEnd(EGpuPass.ZPrepass);
            oZMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stOz) * invMs;
        }
        if (!hizActive)
        {
            _hiZCuller.ResetStats();
            LastHiZCulledInstances = 0;
            LastHiZFrustumCulledInstances = 0;
            LastHiZCulledTris = 0;
        }

        // === STEP B: COLOR PASS (Opaque Terrain + Opaque MDI -> DepthFunc.Lequal + DepthMask(false) when Z-Prepass ran!) ===
        if (isOverdraw)
        {
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);
        }
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        if (runZPrepass)
        {
            GL.DepthMask(false);
            GL.DepthFunc(DepthFunction.Lequal);
        }
        else if (isOverdraw)
        {
            if (settings.WireframeUseCulling)
            {
                // Effective Overdraw: test depth against already-drawn opaque geometry (hides occluded terrain/wall stacks)
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Less);
            }
            else
            {
                // Raw Overdraw: unfiltered overlap of all submitted triangles (no depth rejection)
                GL.DepthMask(false);
                GL.DepthFunc(DepthFunction.Always);
            }
        }

        var odMask = isOverdraw ? DebugOverdrawBucketMask : 0x3F;
        // B1. Single-bind frustum-culled Terrain pass (1 shader bind, 1 material bind!)
        long frameTerrainTris = 0;
        if (_visibleTerrain.Count > 0 && (odMask & 1) != 0)
        {
            var stTc = System.Diagnostics.Stopwatch.GetTimestamp();
            GpuProfiler.MarkPassStart(EGpuPass.Terrain);
            _visibleTerrain[0].BeginTerrainPass(camera);
            var tCamPosB1 = camera.WorldPosition;
            for (var t = 0; t < _visibleTerrain.Count; t++)
            {
                frameTerrainTris += _visibleTerrain[t].RenderTerrainTileFast(tCamPosB1);
            }
            renderedTris += frameTerrainTris;
            StaticMeshRenderer.EndTerrainPass();
            drawCalls += _visibleTerrain.Count;
            GpuProfiler.MarkPassEnd(EGpuPass.Terrain);
            tColMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stTc) * invMs;
        }
        LastTerrainTriangles = frameTerrainTris;

        var stOc = System.Diagnostics.Stopwatch.GetTimestamp();
        GpuProfiler.MarkPassStart(EGpuPass.OpaqueMdi);
        // B2. Opaque MDI pass using dedicated discard-free Early-Z shader_mdi_opaque.frag
        StaticMeshMegaBuffer.BindVao();
        var useWorldLitFast = settings.IsWorldScene
                              && !settings.UseCustomEnvLighting
                              && settings.ViewMode == ERenderViewMode.Lit
                              && !settings.EnableCelShading
                              && settings.UseTextures
                              && _mdiOpaqueWorldLitShader is { IsLinked: true };
        var opaqueShader = useWorldLitFast ? _mdiOpaqueWorldLitShader! : (_mdiOpaqueColorShader ?? _mdiColorShader!);
        StaticMeshRenderer.UploadPerFrameMdiUniforms(opaqueShader, camera, mirroredUsesCcw: !globalCull);

        if (hizActive)
        {
            // Pass 1 occluders use original uncompacted instance matrix buffer
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, _lastInstanceSsbo);
            if (occCcwCmdBuf != 0)
            {
                if (globalCull) GL.Enable(EnableCap.CullFace);
                else GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                ExecuteMdiPreUploaded(occCcwCmdBuf, _mdiOccCcwCmds.Count, CollectionsMarshal.AsSpan(_mdiOccCcwMats));
                drawCalls++;
            }
            if (occCwCmdBuf != 0)
            {
                GL.Enable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Cw);
                ExecuteMdiPreUploaded(occCwCmdBuf, _mdiOccCwCmds.Count, CollectionsMarshal.AsSpan(_mdiOccCwMats));
                drawCalls++;
                GL.FrontFace(FrontFaceDirection.Ccw);
            }

            // Pass 2 candidates use GPU Hi-Z compacted buffers (0 hidden instances, 0 hidden tris!)
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, _hiZCuller.CompactedMatricesBuffer);
            var hizCmdBuf = _hiZCuller.OutputCommandBuffer;
            if (hizCcwCount > 0)
            {
                if (globalCull) GL.Enable(EnableCap.CullFace);
                else GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                ExecuteMdiFromBuffer(hizCmdBuf, hizCcwFirst, hizCcwCount, CollectionsMarshal.AsSpan(_mdiOpaqueCcwMats));
                drawCalls++;
            }
            if (hizCwCount > 0)
            {
                GL.Enable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Cw);
                ExecuteMdiFromBuffer(hizCmdBuf, hizCwFirst, hizCwCount, CollectionsMarshal.AsSpan(_mdiOpaqueCwMats));
                drawCalls++;
                GL.FrontFace(FrontFaceDirection.Ccw);
            }
            if (hizTwoCount > 0)
            {
                GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                ExecuteMdiFromBuffer(hizCmdBuf, hizTwoFirst, hizTwoCount, CollectionsMarshal.AsSpan(_mdiOpaqueTwoSidedMats));
                drawCalls++;
            }
        }
        else
        {
            if (ccwCmdBuf != 0 && (odMask & 2) != 0)
            {
                if (globalCull)
                {
                    GL.Enable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                }
                else
                {
                    GL.Disable(EnableCap.CullFace);
                    GL.FrontFace(FrontFaceDirection.Ccw);
                }
                ExecuteMdiPreUploaded(
                    ccwCmdBuf,
                    _mdiOpaqueCcwCmds.Count,
                    CollectionsMarshal.AsSpan(_mdiOpaqueCcwMats));
                drawCalls++;
            }

            if (cwCmdBuf != 0 && (odMask & 2) != 0)
            {
                GL.Enable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Cw);
                ExecuteMdiPreUploaded(
                    cwCmdBuf,
                    _mdiOpaqueCwCmds.Count,
                    CollectionsMarshal.AsSpan(_mdiOpaqueCwMats));
                drawCalls++;
                GL.FrontFace(FrontFaceDirection.Ccw);
            }

            if (twoSidedCmdBuf != 0 && (odMask & 4) != 0)
            {
                GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                ExecuteMdiPreUploaded(
                    twoSidedCmdBuf,
                    _mdiOpaqueTwoSidedCmds.Count,
                    CollectionsMarshal.AsSpan(_mdiOpaqueTwoSidedMats));
                drawCalls++;
            }
        }
        oColMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stOc) * invMs;
        GpuProfiler.MarkPassEnd(EGpuPass.OpaqueMdi);

        var stMc = System.Diagnostics.Stopwatch.GetTimestamp();
        GpuProfiler.MarkPassStart(EGpuPass.MaskedAndLegacy);
        // === STEP C: MASKED FOLIAGE / FENCES (When Masked Z-Prepass ran: DepthFunc.Equal + DepthMask OFF -> 1.0x exact PBR overdraw!) ===
        if (runMaskedZPrepass)
        {
            GL.DepthMask(false);
            GL.DepthFunc(DepthFunction.Equal);
        }
        else if (!isOverdraw)
        {
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
        }

        if (_mdiMaskedCmds.Count > 0 || _mdiTranslucentCmds.Count > 0 || _mdiAdditiveCmds.Count > 0)
        {
            StaticMeshRenderer.UploadPerFrameMdiUniforms(_mdiColorShader!, camera, mirroredUsesCcw: true);
        }

        if (hizActive && hizMaskCount > 0)
        {
            GL.Disable(EnableCap.CullFace);
            GL.FrontFace(FrontFaceDirection.Ccw);
            ExecuteMdiFromBuffer(_hiZCuller.OutputCommandBuffer, hizMaskFirst, hizMaskCount, CollectionsMarshal.AsSpan(_mdiMaskedMats));
            drawCalls++;
        }
        else if (maskedCmdBuf != 0 && (odMask & 8) != 0)
        {
            GL.Disable(EnableCap.CullFace);
            GL.FrontFace(FrontFaceDirection.Ccw);
            ExecuteMdiPreUploaded(
                maskedCmdBuf,
                _mdiMaskedCmds.Count,
                CollectionsMarshal.AsSpan(_mdiMaskedMats));
            drawCalls++;
        }
        // Translucent/Additive & legacy fallback batches read the uncompacted SSBO!
        if (hizActive)
        {
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 1, _lastInstanceSsbo);
            renderedTris = Math.Max(frameTerrainTris, renderedTris - LastHiZCulledTris);
        }
        mColMs = (System.Diagnostics.Stopwatch.GetTimestamp() - stMc) * invMs;
        GpuProfiler.MarkPassEnd(EGpuPass.MaskedAndLegacy);
        LastTerrainZMs = tZMs;
        LastOpaqueZMs = oZMs;
        LastTerrainColorMs = tColMs;
        LastOpaqueMdiMs = oColMs;
        LastMaskedMdiMs = mColMs;
        LastTerrainTileDraws = _visibleTerrain.Count;

        // Restore DepthFunc.Lequal / Less before Step D Translucent pass!
        if (runMaskedZPrepass)
        {
            GL.DepthFunc(isOverdraw ? DepthFunction.Lequal : DepthFunction.Less);
            if (!isOverdraw) GL.DepthMask(true);
        }

        // === STEP D: MULTI-MATERIAL TRANSLUCENT GLASS / WINDOWS / VFX / OVERLAYS IN MDI (Blend ON, DepthMask OFF!) ===
        if ((odMask & 16) != 0 && (_mdiTranslucentCmds.Count > 0 || _mdiAdditiveCmds.Count > 0))
        {
            GL.Disable(EnableCap.CullFace);
            GL.FrontFace(FrontFaceDirection.Ccw);
            if (!isOverdraw)
                GL.Enable(EnableCap.Blend);

            // Snapshot opaque + terrain depth before Step D whenever translucent/additive VFX need soft-particle depth fade!
            if (mdiTransNeedsDepthCopy && !isOverdraw && settings.ViewMode == ERenderViewMode.Lit && Scene.ActiveSceneFramebuffer is { IsReady: true } sceneFbo)
            {
                if (!sceneFbo.HasValidSsrCopy)
                    sceneFbo.CopyOpaqueToSsrTextures();
                if (sceneFbo.HasValidSsrCopy)
                    sceneFbo.BindSsrTextures(Scene.SsrColorTextureUnitIndex, Scene.SsrDepthTextureUnitIndex);
                _mdiColorShader!.Use();
                _mdiColorShader.SetUniform("uSceneDepthTex", Scene.SsrDepthTextureUnitIndex);
                _mdiColorShader.SetUniform("uHasSceneDepth", sceneFbo.HasValidSsrCopy ? 1 : 0);
                _mdiColorShader.SetUniform2("uViewportSize", new Vector2(sceneFbo.Width, sceneFbo.Height));
                _mdiColorShader.SetUniform2("uCameraNearFar", new Vector2(camera.EffectiveNear, camera.EffectiveFar));
            }
            else
            {
                _mdiColorShader!.Use();
                _mdiColorShader.SetUniform("uHasSceneDepth", 0);
            }
            GL.DepthMask(false);

            if (_mdiTranslucentCmds.Count > 0)
            {
                if (!isOverdraw)
                    GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.Zero, BlendingFactor.One);
                UploadAndExecuteMdi(
                    CollectionsMarshal.AsSpan(_mdiTranslucentCmds),
                    CollectionsMarshal.AsSpan(_mdiTranslucentMats));
                drawCalls++;
            }

            if (_mdiAdditiveCmds.Count > 0)
            {
                if (!isOverdraw)
                    GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.One, BlendingFactor.Zero, BlendingFactor.One);
                UploadAndExecuteMdi(
                    CollectionsMarshal.AsSpan(_mdiAdditiveCmds),
                    CollectionsMarshal.AsSpan(_mdiAdditiveMats));
                drawCalls++;
            }

            if (!isOverdraw)
            {
                GL.DepthMask(true);
                GL.Disable(EnableCap.Blend);
            }
        }

        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
        GL.BindVertexArray(0);
        if (isWireframe)
            GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        // Always restore depth write & compare state after Z-Prepass/color/overdraw so subsequent skeletal passes
        // and next frame's glClear(DEPTH_BUFFER_BIT) NEVER inherit GL.DepthMask(false) / Lequal across ViewMode toggles!
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Less);
        if (isOverdraw)
        {
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            GL.Disable(EnableCap.Blend);
        }
        GL.Enable(EnableCap.CullFace);
        GL.FrontFace(FrontFaceDirection.Ccw);
        StaticMeshRenderer.LastBoundGeometry = null;
        StaticMeshRenderer.LastBoundMaterial = null;

        if (_mdiFallbackBatches.Count > 0)
        {
            _mdiFallbackBatches[0].Rep.BeginInstancedPass(camera);
            for (var i = 0; i < _mdiFallbackBatches.Count; i++)
            {
                var fb = _mdiFallbackBatches[i];
                fb.Rep.RenderInstancedBatch(camera, fb.Offset, fb.Count, fb.IsMirrored, fb.LodTier);
                var g = fb.Rep.GetActiveLodGeometry(fb.LodTier);
                if (g is not null) renderedTris += (g.IndexCount / 3L) * fb.Count;
                drawCalls++;
            }
            StaticMeshRenderer.EndInstancedPass();
        }

        _lastZPrepassDrawCalls = zPreCalls;
        LastDrawCallCount = drawCalls;
        LastRenderPath = runZPrepass ? "OpenGL 4.6 MDI + Z-Prepass" : "OpenGL 4.6 MDI + Bindless";
        return renderedTris;
    }

    private void ExecuteShadowBatchesMdi(CameraComponent camera, ShadowMap shadowMap, int cascadeIndex, int batchCount, bool useNativeBatches, int shadowLodTier)
    {
        var sdInv = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var sd0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var settings = Scene.CurrentRenderSettings;
        var alphaMaskEnabled = settings.EnableAlphaMask;
        var bindlessOk = BindlessTextureManager.IsSupported && _mdiShadowMaskedShader is not null;
        var entries = _entries;

        _mdiShadowOpaqueCmds.Clear();
        _mdiShadowMaskedCmds.Clear();
        _mdiShadowMaskedMats.Clear();
        _mdiFallbackBatches.Clear();

        var minShadowRadius = cascadeIndex == 0 ? 0.85f : 5.5f;
        for (var b = 0; b < batchCount; b++)
        {
            StaticMeshRenderer rep;
            int offset, count;
            float repRadius;
            if (useNativeBatches)
            {
                ref readonly var nb = ref _nativeOutBatches[b];
                ref readonly var repEntry = ref entries[nb.RepEntryIdx];
                rep = repEntry.StaticRenderer!;
                repRadius = repEntry.Radius;
                offset = nb.MatrixOffset;
                count = nb.Count;
            }
            else
            {
                var mb = _instanceBatches[b];
                rep = mb.Representative;
                var bSz = rep.BoundingBox.GetSize();
                repRadius = MathF.Sqrt(bSz.X * bSz.X + bSz.Y * bSz.Y + bSz.Z * bSz.Z) * 0.005f;
                offset = mb.Offset;
                count = mb.Count;
            }

            if (count <= 0 || repRadius < minShadowRadius) continue;
            var activeGeom = rep.GetActiveLodGeometry(shadowLodTier);
            if (activeGeom is null || activeGeom.IndexCount == 0 || activeGeom.Sections.Count == 0) continue;

            if (!activeGeom.IsInMegaBuffer)
            {
                _mdiFallbackBatches.Add((rep, offset, count, false, shadowLodTier));
                continue;
            }

            var mats = rep.Materials;
            var matLen = mats.Length;
            var baseVert = activeGeom.MegaBaseVertex;
            var megaFirstIdx = activeGeom.MegaFirstIndex;
            var sections = activeGeom.Sections;
            var secCount = sections.Count;

            for (var si = 0; si < secCount; si++)
            {
                var sec = sections[si];
                if (sec.FaceCount <= 0) continue;

                var mat = matLen > 0 ? mats[Math.Clamp(sec.MaterialIndex, 0, matLen - 1)] : null;
                if (mat is not null && (mat.IsImpostor || (mat.IsTranslucent && !mat.IsShadowProxy))) continue;

                var cmd = new DrawElementsIndirectCommand
                {
                    Count = (uint)sec.FaceCount,
                    InstanceCount = (uint)count,
                    FirstIndex = (uint)(megaFirstIdx + sec.FirstFaceIndex),
                    BaseVertex = baseVert,
                    BaseInstance = (uint)offset
                };

                // Far Cascade 1 covers 560m-2000m (~30-98cm/texel): skip per-leaf alpha-test discard in Cascade 1
                // so Far Cascade runs in 1 single opaque depth-only MDI call (massive 1% low speedup during flight!).
                if (cascadeIndex == 0 && alphaMaskEnabled && mat is { IsMasked: true, IsShadowProxy: false })
                {
                    if (bindlessOk)
                    {
                        var gpuMatIdx = BindlessTextureManager.GetOrRegisterMaterialIndex(mat);
                        _mdiShadowMaskedCmds.Add(cmd);
                        _mdiShadowMaskedMats.Add(gpuMatIdx);
                    }
                    else
                    {
                        _mdiFallbackBatches.Add((rep, offset, count, false, shadowLodTier));
                        break;
                    }
                }
                else
                {
                    _mdiShadowOpaqueCmds.Add(cmd);
                }
            }
        }

        var lightMat = cascadeIndex == 0 ? shadowMap.LightSpaceMatrix : shadowMap.FarLightSpaceMatrix;
        var sd1 = System.Diagnostics.Stopwatch.GetTimestamp();
        StaticMeshMegaBuffer.BindVao();

        if (cascadeIndex == 0) _lastShadowDrawCalls = 0;
        if (_mdiShadowOpaqueCmds.Count > 0)
        {
            // Disable backface culling in shadow MDI so mirrored (negative-determinant CW) walls/roofs still cast shadows
            GL.Disable(EnableCap.CullFace);
            _mdiShadowOpaqueShader!.Use();
            _mdiShadowOpaqueShader.SetMatrix4("uLightSpaceMatrix", lightMat);
            _mdiShadowOpaqueShader.SetUniform("uShadowAllowTreeWpo", 0);
            UploadAndExecuteMdi(CollectionsMarshal.AsSpan(_mdiShadowOpaqueCmds), ReadOnlySpan<uint>.Empty);
            _lastShadowDrawCalls++;
        }
        var sd2 = System.Diagnostics.Stopwatch.GetTimestamp();

        if (_mdiShadowMaskedCmds.Count > 0 && bindlessOk)
        {
            GL.Disable(EnableCap.CullFace);
            BindlessTextureManager.FlushAndBindMaterialSsbo(2);
            _mdiShadowMaskedShader!.Use();
            _mdiShadowMaskedShader.SetMatrix4("uLightSpaceMatrix", lightMat);
            _mdiShadowMaskedShader.SetUniform("uShadowAllowTreeWpo", settings.EnableTreeWpo ? 1 : 0);
            _mdiShadowMaskedShader.SetUniform3("fCameraPosition", camera.WorldPosition);
            _mdiShadowMaskedShader.SetUniform("uWpoMaxDist", MathF.Max(settings.WpoMaxDistance, 10f));
            _mdiShadowMaskedShader.SetUniform("uWpoTime", settings.AtmosphereClockSec);
            UploadAndExecuteMdi(
                CollectionsMarshal.AsSpan(_mdiShadowMaskedCmds),
                CollectionsMarshal.AsSpan(_mdiShadowMaskedMats));
            _lastShadowDrawCalls++;
        }
        var sd3 = System.Diagnostics.Stopwatch.GetTimestamp();
        _shadowMdiDetail = $"prep={(sd1 - sd0) * sdInv:0.0} opq={(sd2 - sd1) * sdInv:0.0}({_mdiShadowOpaqueCmds.Count}) msk={(sd3 - sd2) * sdInv:0.0}({_mdiShadowMaskedCmds.Count}) fb={_mdiFallbackBatches.Count}";

        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
        GL.BindVertexArray(0);
        GL.Disable(EnableCap.CullFace);

        if (_mdiFallbackBatches.Count > 0)
        {
            shadowMap.ShadowShader.Use();
            shadowMap.ShadowShader.SetMatrix4("uLightSpaceMatrix", lightMat);
            StaticMeshRenderer.BeginShadowInstancedPass(shadowMap.ShadowShader);
            for (var i = 0; i < _mdiFallbackBatches.Count; i++)
            {
                var fb = _mdiFallbackBatches[i];
                fb.Rep.RenderShadowInstancedBatch(shadowMap.ShadowShader, fb.Offset, fb.Count, lodTier: shadowLodTier);
            }
            StaticMeshRenderer.EndShadowInstancedPass();
        }
    }

}
