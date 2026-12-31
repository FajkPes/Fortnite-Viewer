using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using FortnitePorting.Rendering.Exceptions;
using OpenTK.Graphics.OpenGL;
using Serilog;

namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Same-frame 2-pass GPU Hi-Z Occlusion &amp; Exact 8-Corner AABB Frustum Culler (OpenGL 4.6 compute).
/// Builds a conservative MAX depth pyramid (R32F) from Pass 1 (Terrain + large/near solid occluders),
/// culls individual hidden instances across Pass 2 opaque/two-sided/masked MDI batches in-place,
/// and reads back counters asynchronously via a 4-slot fence ring (0 ms CPU stall).
/// </summary>
public sealed class GpuHiZCuller
{
    public const int HiZTextureUnitIndex = 29;
    private const int MaxMipLevels = 16;
    private const int StatsRingSlots = 4;
    private const int StatsUIntCount = 5; // [0]=tested, [1]=hizCulled, [2]=frustumCulled, [3]=trisLo, [4]=trisHi

    [StructLayout(LayoutKind.Sequential)]
    public struct BatchMeta
    {
        public uint BaseInstance;
        public uint TriCountPerInstance;
        public uint Flags; // bit 0 = skipHiZ (frustum-only)
        public uint OutBaseInstance;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BatchBounds
    {
        public Vector4 Min; // w > 0.5 => invalid, always keep
        public Vector4 Max;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InstancePair
    {
        public uint BatchIdx;
        public uint LocalInstIdx;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IndirectCmd
    {
        public uint Count;
        public uint InstanceCount;
        public uint FirstIndex;
        public int BaseVertex;
        public uint BaseInstance;
    }

    private int _buildProg;
    private int _locBuildPassMode = -1;
    private int _locBuildSrcSize = -1;
    private int _locBuildDstSize = -1;
    private int _locBuildDepthTex = -1;

    private int _cullProg;
    private int _locCullVp = -1;
    private int _locCullPairCount = -1;
    private int _locCullMipCount = -1;
    private int _locCullMipSizes = -1;
    private int _locCullNearClip = -1;
    private int _locCullEnableHiZ = -1;
    private int _locCullHiZTex = -1;

    private int _hiZTex;
    private int _srcDepthW;
    private int _srcDepthH;
    private int _mipCount;
    private readonly int[] _mipSizesFlat = new int[MaxMipLevels * 2];

    private int _metaSsbo;
    private int _metaCap;
    private int _boundsSsbo;
    private int _boundsCap;
    private int _pairsSsbo;
    private int _pairsCap;
    private int _outCmdSsbo;
    private int _outCmdCap;
    private int _outMatricesSsbo;
    private int _outMatricesCap;
    private int _statsSsbo;

    private readonly int[] _statsReadRing = new int[StatsRingSlots];
    private readonly OpenTK.Graphics.GLSync?[] _statsFences = new OpenTK.Graphics.GLSync?[StatsRingSlots];
    private readonly uint[] _statsScratch = new uint[StatsUIntCount];
    private int _statsRingIdx;

    private bool _initAttempted;
    private bool _ready;
    private bool _failed;

    public bool IsReady => _ready && !_failed;
    public int OutputCommandBuffer => _outCmdSsbo;
    public int CompactedMatricesBuffer => _outMatricesSsbo;

    public int LastTestedInstances { get; private set; }
    public int LastHiZCulledInstances { get; private set; }
    public int LastFrustumCulledInstances { get; private set; }
    public long LastCulledTris { get; private set; }

    public void ResetStats()
    {
        LastTestedInstances = 0;
        LastHiZCulledInstances = 0;
        LastFrustumCulledInstances = 0;
        LastCulledTris = 0;
    }

    public bool EnsureReady()
    {
        if (_failed) return false;
        if (_ready) return true;
        if (_initAttempted) return false;
        _initAttempted = true;

        try
        {
            _buildProg = CompileComputeProgram("hiz_build");
            _locBuildPassMode = GL.GetUniformLocation(_buildProg, "uPassMode");
            _locBuildSrcSize = GL.GetUniformLocation(_buildProg, "uSrcSize");
            _locBuildDstSize = GL.GetUniformLocation(_buildProg, "uDstSize");
            _locBuildDepthTex = GL.GetUniformLocation(_buildProg, "uDepthTex");

            _cullProg = CompileComputeProgram("hiz_cull");
            _locCullVp = GL.GetUniformLocation(_cullProg, "uViewProj");
            _locCullPairCount = GL.GetUniformLocation(_cullProg, "uPairCount");
            _locCullMipCount = GL.GetUniformLocation(_cullProg, "uMipCount");
            _locCullMipSizes = GL.GetUniformLocation(_cullProg, "uMipSizes[0]");
            _locCullNearClip = GL.GetUniformLocation(_cullProg, "uNearClip");
            _locCullEnableHiZ = GL.GetUniformLocation(_cullProg, "uEnableHiZ");
            _locCullHiZTex = GL.GetUniformLocation(_cullProg, "uHiZTex");

            _statsSsbo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _statsSsbo);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, StatsUIntCount * sizeof(uint), IntPtr.Zero, BufferUsage.DynamicDraw);

            for (var i = 0; i < StatsRingSlots; i++)
            {
                _statsReadRing[i] = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.CopyWriteBuffer, _statsReadRing[i]);
                GL.BufferData(BufferTarget.CopyWriteBuffer, StatsUIntCount * sizeof(uint), IntPtr.Zero, BufferUsage.StreamRead);
            }
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);

            _ready = true;
            return true;
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Warning(ex, "GPU Hi-Z compute shader init failed; continuing without GPU Hi-Z occlusion culling.");
            Dispose();
            return false;
        }
    }

    private static int CompileComputeProgram(string name)
    {
        string source;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"FortnitePorting.Rendering.Shaders.{name}.comp"))
        {
            if (stream is null)
                throw new RenderingXException($"Missing embedded compute shader resource: {name}.comp");
            using var reader = new BinaryReader(stream);
            source = Encoding.UTF8.GetString(reader.ReadBytes((int)stream.Length)).TrimStart('\uFEFF');
        }
        source = source.Replace("\r\n", "\n").Replace('\r', '\n');

        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] > 127)
                throw new RenderingXException($"Non-ASCII char U+{(int)source[i]:X4} in compute shader '{name}.comp' at {i}.");
        }

        var shader = GL.CreateShader(ShaderType.ComputeShader);
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        GL.GetShaderi(shader, ShaderParameterName.CompileStatus, out var compiled);
        if (compiled == 0)
        {
            GL.GetShaderInfoLog(shader, out var log);
            GL.DeleteShader(shader);
            throw new RenderingXException($"Compute shader '{name}.comp' compile failed: {log}");
        }

        var prog = GL.CreateProgram();
        GL.AttachShader(prog, shader);
        GL.LinkProgram(prog);
        GL.GetProgrami(prog, ProgramProperty.LinkStatus, out var linked);
        GL.DetachShader(prog, shader);
        GL.DeleteShader(shader);
        if (linked == 0)
        {
            GL.GetProgramInfoLog(prog, out var log);
            GL.DeleteProgram(prog);
            throw new RenderingXException($"Compute program '{name}.comp' link failed: {log}");
        }
        return prog;
    }

    private void EnsurePyramidSize(int srcW, int srcH)
    {
        srcW = Math.Max(srcW, 2);
        srcH = Math.Max(srcH, 2);
        if (_hiZTex != 0 && _srcDepthW == srcW && _srcDepthH == srcH)
            return;

        if (_hiZTex != 0)
        {
            GL.DeleteTexture(_hiZTex);
            _hiZTex = 0;
        }

        _srcDepthW = srcW;
        _srcDepthH = srcH;
        // 4-mip 4x pyramid: 512x256 -> 128x64 -> 32x16 -> 8x4 (only 4 compute dispatches total!).
        const int baseW = 512;
        const int baseH = 256;

        _mipCount = 4;
        _mipSizesFlat[0] = baseW; _mipSizesFlat[1] = baseH;
        _mipSizesFlat[2] = 128;   _mipSizesFlat[3] = 64;
        _mipSizesFlat[4] = 32;    _mipSizesFlat[5] = 16;
        _mipSizesFlat[6] = 8;     _mipSizesFlat[7] = 4;

        _hiZTex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, _hiZTex);
        GL.TexStorage2D(TextureTarget.Texture2d, _mipCount, SizedInternalFormat.R32f, baseW, baseH);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.NearestMipmapNearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureBaseLevel, 0);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMaxLevel, _mipCount - 1);
        GL.BindTexture(TextureTarget.Texture2d, 0);
    }

    public void BuildPyramid(int srcDepthTex, int srcW, int srcH, int activeSceneFbo)
    {
        if (!IsReady || srcDepthTex == 0 || srcW < 2 || srcH < 2) return;

        EnsurePyramidSize(srcW, srcH);

        // CRITICAL (OpenGL 4.6): unbind activeSceneFbo before sampling its Depth32F attachment in compute!
        // Sampling an attached depth buffer causes a feedback loop returning 0.0 and culling all Pass 2 geometry!
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit | MemoryBarrierMask.FramebufferBarrierBit);

        GL.UseProgram(_buildProg);
        GL.ActiveTexture(TextureUnit.Texture0 + HiZTextureUnitIndex);
        GL.BindTexture(TextureTarget.Texture2d, srcDepthTex);
        if (_locBuildDepthTex >= 0) GL.Uniform1i(_locBuildDepthTex, HiZTextureUnitIndex);

        // Pass 0: full-res depth texture -> mip 0 (512x256)
        var dstW = _mipSizesFlat[0];
        var dstH = _mipSizesFlat[1];
        GL.Uniform1i(_locBuildPassMode, 0);
        GL.Uniform2i(_locBuildSrcSize, srcW, srcH);
        GL.Uniform2i(_locBuildDstSize, dstW, dstH);
        GL.BindImageTexture(1, _hiZTex, 0, false, 0, BufferAccess.WriteOnly, InternalFormat.R32f);
        GL.DispatchCompute((uint)((dstW + 15) / 16), (uint)((dstH + 15) / 16), 1u);

        // Passes 1..3: 4x4 downsample chain (128x64 -> 32x16 -> 8x4)
        GL.Uniform1i(_locBuildPassMode, 1);
        for (var m = 1; m < _mipCount; m++)
        {
            GL.MemoryBarrier(MemoryBarrierMask.ShaderImageAccessBarrierBit);
            var sw = _mipSizesFlat[(m - 1) * 2];
            var sh = _mipSizesFlat[(m - 1) * 2 + 1];
            dstW = _mipSizesFlat[m * 2];
            dstH = _mipSizesFlat[m * 2 + 1];
            GL.Uniform2i(_locBuildSrcSize, sw, sh);
            GL.Uniform2i(_locBuildDstSize, dstW, dstH);
            GL.BindImageTexture(0, _hiZTex, m - 1, false, 0, BufferAccess.ReadOnly, InternalFormat.R32f);
            GL.BindImageTexture(1, _hiZTex, m, false, 0, BufferAccess.WriteOnly, InternalFormat.R32f);
            GL.DispatchCompute((uint)((dstW + 15) / 16), (uint)((dstH + 15) / 16), 1u);
        }

        GL.BindTexture(TextureTarget.Texture2d, 0);
        GL.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit | MemoryBarrierMask.ShaderImageAccessBarrierBit);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, activeSceneFbo);
    }

    private static void UploadBuffer<T>(ref int buffer, ref int capacity, BufferTarget target, int bindingIndex, ReadOnlySpan<T> data, BufferUsage usage) where T : unmanaged
    {
        if (buffer == 0) buffer = GL.GenBuffer();
        var bytes = data.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
        GL.BindBuffer(target, buffer);
        if (bytes > capacity)
        {
            var alloc = Math.Max(bytes, Math.Max(capacity * 2, 4096));
            GL.BufferData(target, alloc, IntPtr.Zero, usage);
            capacity = alloc;
        }
        if (bytes > 0)
        {
            unsafe
            {
                fixed (T* ptr = data)
                    GL.BufferSubData(target, IntPtr.Zero, bytes, (IntPtr)ptr);
            }
        }
        if (bindingIndex >= 0)
            GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, (uint)bindingIndex, buffer);
    }

    private void EnsureOutMatricesCapacity(int matrixCount)
    {
        var bytes = Math.Max(1, matrixCount) * System.Runtime.CompilerServices.Unsafe.SizeOf<Matrix4>();
        if (_outMatricesSsbo == 0) _outMatricesSsbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _outMatricesSsbo);
        if (bytes > _outMatricesCap)
        {
            var alloc = Math.Max(bytes, Math.Max(_outMatricesCap * 2, 64 * 1024));
            GL.BufferData(BufferTarget.ShaderStorageBuffer, alloc, IntPtr.Zero, BufferUsage.DynamicDraw);
            _outMatricesCap = alloc;
        }
        GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 10, _outMatricesSsbo);
    }

    public void DrainAsyncStats()
    {
        for (var i = 0; i < StatsRingSlots; i++)
        {
            var slot = (_statsRingIdx + i) % StatsRingSlots;
            if (_statsFences[slot] is not { } fence) continue;
            var status = (int)GL.ClientWaitSync(fence, (SyncObjectMask)0, 0UL);
            // GL_ALREADY_SIGNALED = 0x911A, GL_CONDITION_SATISFIED = 0x911C
            if (status is not (0x911A or 0x911C))
                continue;

            GL.DeleteSync(fence);
            _statsFences[slot] = null;
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _statsReadRing[slot]);
            unsafe
            {
                fixed (uint* p = _statsScratch)
                    GL.GetBufferSubData(BufferTarget.CopyReadBuffer, IntPtr.Zero, StatsUIntCount * sizeof(uint), (IntPtr)p);
            }
            LastTestedInstances = (int)_statsScratch[0];
            LastHiZCulledInstances = (int)_statsScratch[1];
            LastFrustumCulledInstances = (int)_statsScratch[2];
            LastCulledTris = ((long)_statsScratch[4] << 32) | _statsScratch[3];
        }
    }

    public void RunCull(
        in Matrix4 viewProj,
        float nearClip,
        bool enableHiZ,
        int totalMatrixCapacity,
        ReadOnlySpan<BatchMeta> meta,
        ReadOnlySpan<BatchBounds> bounds,
        ReadOnlySpan<InstancePair> pairs,
        ReadOnlySpan<IndirectCmd> zeroedOutCmds)
    {
        if (!IsReady || pairs.IsEmpty || zeroedOutCmds.IsEmpty)
        {
            ResetStats();
            return;
        }

        DrainAsyncStats();

        UploadBuffer(ref _metaSsbo, ref _metaCap, BufferTarget.ShaderStorageBuffer, 6, meta, BufferUsage.StreamDraw);
        UploadBuffer(ref _boundsSsbo, ref _boundsCap, BufferTarget.ShaderStorageBuffer, 7, bounds, BufferUsage.StreamDraw);
        UploadBuffer(ref _pairsSsbo, ref _pairsCap, BufferTarget.ShaderStorageBuffer, 8, pairs, BufferUsage.StreamDraw);
        UploadBuffer(ref _outCmdSsbo, ref _outCmdCap, BufferTarget.ShaderStorageBuffer, 9, zeroedOutCmds, BufferUsage.StreamDraw);
        EnsureOutMatricesCapacity(totalMatrixCapacity);

        _statsScratch[0] = (uint)pairs.Length;
        _statsScratch[1] = 0;
        _statsScratch[2] = 0;
        _statsScratch[3] = 0;
        _statsScratch[4] = 0;
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _statsSsbo);
        unsafe
        {
            fixed (uint* p = _statsScratch)
                GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, StatsUIntCount * sizeof(uint), (IntPtr)p);
        }
        GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, 11, _statsSsbo);

        GL.UseProgram(_cullProg);
        var vp = viewProj;
        GL.UniformMatrix4f(_locCullVp, 1, true, ref vp);
        GL.Uniform1ui(_locCullPairCount, (uint)pairs.Length);
        GL.Uniform1i(_locCullMipCount, _mipCount);
        unsafe
        {
            fixed (int* pMip = _mipSizesFlat)
                GL.Uniform2iv(_locCullMipSizes, _mipCount, pMip);
        }
        GL.Uniform1f(_locCullNearClip, nearClip);
        GL.Uniform1i(_locCullEnableHiZ, enableHiZ && _hiZTex != 0 ? 1 : 0);

        GL.ActiveTexture(TextureUnit.Texture0 + HiZTextureUnitIndex);
        GL.BindTexture(TextureTarget.Texture2d, _hiZTex);
        if (_locCullHiZTex >= 0) GL.Uniform1i(_locCullHiZTex, HiZTextureUnitIndex);

        var groups = (pairs.Length + 63) / 64;
        GL.DispatchCompute((uint)groups, 1u, 1u);
        GL.MemoryBarrier(MemoryBarrierMask.CommandBarrierBit | MemoryBarrierMask.ShaderStorageBarrierBit | MemoryBarrierMask.BufferUpdateBarrierBit);

        // Non-blocking async readback into ring slot (0 ms wait!).
        var slot = _statsRingIdx;
        if (_statsFences[slot] is null)
        {
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _statsSsbo);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, _statsReadRing[slot]);
            GL.CopyBufferSubData(CopyBufferSubDataTarget.CopyReadBuffer, CopyBufferSubDataTarget.CopyWriteBuffer, IntPtr.Zero, IntPtr.Zero, StatsUIntCount * sizeof(uint));
            _statsFences[slot] = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, SyncBehaviorFlags.None);
            _statsRingIdx = (slot + 1) % StatsRingSlots;
        }
        GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
    }

    public void Dispose()
    {
        for (var i = 0; i < StatsRingSlots; i++)
        {
            if (_statsFences[i] is { } f)
            {
                try { GL.DeleteSync(f); } catch { }
                _statsFences[i] = null;
            }
            if (_statsReadRing[i] != 0)
            {
                GL.DeleteBuffer(_statsReadRing[i]);
                _statsReadRing[i] = 0;
            }
        }
        if (_hiZTex != 0) { GL.DeleteTexture(_hiZTex); _hiZTex = 0; }
        if (_metaSsbo != 0) { GL.DeleteBuffer(_metaSsbo); _metaSsbo = 0; _metaCap = 0; }
        if (_boundsSsbo != 0) { GL.DeleteBuffer(_boundsSsbo); _boundsSsbo = 0; _boundsCap = 0; }
        if (_pairsSsbo != 0) { GL.DeleteBuffer(_pairsSsbo); _pairsSsbo = 0; _pairsCap = 0; }
        if (_outCmdSsbo != 0) { GL.DeleteBuffer(_outCmdSsbo); _outCmdSsbo = 0; _outCmdCap = 0; }
        if (_outMatricesSsbo != 0) { GL.DeleteBuffer(_outMatricesSsbo); _outMatricesSsbo = 0; _outMatricesCap = 0; }
        if (_statsSsbo != 0) { GL.DeleteBuffer(_statsSsbo); _statsSsbo = 0; }
        if (_buildProg != 0) { GL.DeleteProgram(_buildProg); _buildProg = 0; }
        if (_cullProg != 0) { GL.DeleteProgram(_cullProg); _cullProg = 0; }
        _srcDepthW = 0;
        _srcDepthH = 0;
        _mipCount = 0;
        _ready = false;
        ResetStats();
    }
}
