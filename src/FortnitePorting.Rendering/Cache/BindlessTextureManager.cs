using System.Runtime.InteropServices;
using FortnitePorting.Rendering.Data.Textures;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Cache;

/// <summary>
/// GL_ARB_bindless_texture + GPU Material SSBO manager (binding = 2).
/// Allows OpenGL 4.6 MultiDrawElementsIndirect (MDI) to sample thousands of unique
/// materials &amp; textures inside a single draw call with ZERO glBindTexture calls!
/// </summary>
public static unsafe class BindlessTextureManager
{
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuMaterialData
    {
        public ulong Diffuse0;     // offset  0
        public ulong Diffuse1;     // offset  8
        public ulong Diffuse2;     // offset 16
        public ulong Diffuse3;     // offset 24
        public ulong Normal0;      // offset 32
        public ulong Normal1;      // offset 40
        public ulong Normal2;      // offset 48
        public ulong Normal3;      // offset 56
        public ulong Specular0;    // offset 64
        public ulong Specular1;    // offset 72
        public ulong Specular2;    // offset 80
        public ulong Specular3;    // offset 88
        public ulong OpacityMask;  // offset 96
        public uint Flags;         // offset 104: bit0=useLayers, bit1=alphaMask, bit2=translucent, bit3=hasOpacityMask, bits4..7=maxLayer, bits8..11=allowRvt
        public float AlphaCutoff;  // offset 108
        public float TintR;        // offset 112
        public float TintG;        // offset 116
        public float TintB;        // offset 120
        public float TintPad;      // offset 124 -> total = 128 bytes (exact std430 alignment!)
    }

    private static delegate* unmanaged[Stdcall]<int, ulong> _glGetTextureHandleARB;
    private static delegate* unmanaged[Stdcall]<ulong, void> _glMakeTextureHandleResidentARB;
    private static delegate* unmanaged[Stdcall]<ulong, void> _glMakeTextureHandleNonResidentARB;

    private static bool _probed;
    private static bool _supported;
    public static bool IsSupported
    {
        get
        {
            if (!_probed) Probe();
            return _supported;
        }
    }

    public static int Generation { get; private set; } = 1;

    private static int _materialSsbo;
    private static int _materialSsboCapacity; // in GpuMaterialData entries
    private static GpuMaterialData[] _cpuMaterials = new GpuMaterialData[256];
    private static int _materialCount;
    private static int _uploadedCount;

    public static int RegisteredMaterialCount => _materialCount;

    private static void Probe()
    {
        _probed = true;
        try
        {
            var extCount = GL.GetInteger(GetPName.NumExtensions);
            var hasExt = false;
            for (var i = 0; i < extCount; i++)
            {
                var ext = GL.GetStringi(StringName.Extensions, (uint)i);
                if (string.Equals(ext, "GL_ARB_bindless_texture", StringComparison.Ordinal))
                {
                    hasExt = true;
                    break;
                }
            }

            if (!hasExt)
            {
                _supported = false;
                Log.Information("OpenGL GL_ARB_bindless_texture not present; using standard instanced path");
                return;
            }

            var pGet = GLFW.GetProcAddress("glGetTextureHandleARB");
            var pRes = GLFW.GetProcAddress("glMakeTextureHandleResidentARB");
            var pNon = GLFW.GetProcAddress("glMakeTextureHandleNonResidentARB");
            if (pGet == IntPtr.Zero || pRes == IntPtr.Zero || pNon == IntPtr.Zero)
            {
                _supported = false;
                return;
            }

            _glGetTextureHandleARB = (delegate* unmanaged[Stdcall]<int, ulong>)pGet;
            _glMakeTextureHandleResidentARB = (delegate* unmanaged[Stdcall]<ulong, void>)pRes;
            _glMakeTextureHandleNonResidentARB = (delegate* unmanaged[Stdcall]<ulong, void>)pNon;
            _supported = true;
            Log.Information("OpenGL 4.6 AZDO enabled: GL_ARB_bindless_texture + MegaBuffer + MultiDrawElementsIndirect");
        }
        catch (Exception ex)
        {
            _supported = false;
            Log.Warning("Bindless texture probe failed: {Msg}", ex.Message);
        }
    }

    public static ulong GetResidentHandle(Texture? texture)
    {
        if (!_supported || texture is null || texture.TextureHandle == 0)
            return 0;

        if (texture.BindlessHandle != 0)
            return texture.BindlessHandle;

        var handle = _glGetTextureHandleARB(texture.TextureHandle);
        if (handle != 0)
        {
            _glMakeTextureHandleResidentARB(handle);
            texture.BindlessHandle = handle;
        }
        return handle;
    }

    public static void ReleaseTextureHandle(Texture texture)
    {
        if (!_supported || texture.BindlessHandle == 0)
            return;

        try
        {
            _glMakeTextureHandleNonResidentARB(texture.BindlessHandle);
        }
        catch { }
        texture.BindlessHandle = 0;
    }

    public static uint GetOrRegisterMaterialIndex(RenderMaterial mat)
    {
        if (mat.GpuMaterialGeneration == Generation && mat.GpuMaterialIndex >= 0)
            return (uint)mat.GpuMaterialIndex;

        var defDiff = RenderMaterial.DefaultDiffuse.Value;
        var defNorm = RenderMaterial.DefaultNormal.Value;
        var defSpec = RenderMaterial.DefaultSpecular.Value;

        var d0 = GetResidentHandle(mat.Diffuse[0] ?? defDiff);
        var d1 = GetResidentHandle(mat.Diffuse[1] ?? mat.Diffuse[0] ?? defDiff);
        var d2 = GetResidentHandle(mat.Diffuse[2] ?? mat.Diffuse[0] ?? defDiff);
        var d3 = GetResidentHandle(mat.Diffuse[3] ?? mat.Diffuse[0] ?? defDiff);

        var n0 = GetResidentHandle(mat.Normals[0] ?? defNorm);
        var n1 = GetResidentHandle(mat.Normals[1] ?? mat.Normals[0] ?? defNorm);
        var n2 = GetResidentHandle(mat.Normals[2] ?? mat.Normals[0] ?? defNorm);
        var n3 = GetResidentHandle(mat.Normals[3] ?? mat.Normals[0] ?? defNorm);

        var s0 = GetResidentHandle(mat.SpecularMasks[0] ?? defSpec);
        var s1 = GetResidentHandle(mat.SpecularMasks[1] ?? mat.SpecularMasks[0] ?? defSpec);
        var s2 = GetResidentHandle(mat.SpecularMasks[2] ?? mat.SpecularMasks[0] ?? defSpec);
        var s3 = GetResidentHandle(mat.SpecularMasks[3] ?? mat.SpecularMasks[0] ?? defSpec);

        var op = GetResidentHandle(mat.OpacityMask ?? defDiff);

        uint flags = 0;
        if (mat.UseLayers) flags |= 1u << 0;
        if (mat.IsMasked) flags |= 1u << 1;
        if (mat.IsTranslucent) flags |= 1u << 2;
        if (mat.OpacityMask is not null) flags |= 1u << 3;
        var maxLayer = (uint)Math.Clamp(mat.MaxLayer, 1, 4);
        flags |= (maxLayer & 0xFu) << 4;
        var rvt = (uint)(mat.IsWaterSurface ? 3 : mat.IsBiomeGrass ? 2 : mat.IsTerrainRock ? 1 : mat.IsPropRock ? 4 : 0);
        flags |= (rvt & 0xFu) << 8;

        var idx = _materialCount;
        if (idx >= _cpuMaterials.Length)
            Array.Resize(ref _cpuMaterials, _cpuMaterials.Length * 2);

        _cpuMaterials[idx] = new GpuMaterialData
        {
            Diffuse0 = d0,
            Diffuse1 = d1,
            Diffuse2 = d2,
            Diffuse3 = d3,
            Normal0 = n0,
            Normal1 = n1,
            Normal2 = n2,
            Normal3 = n3,
            Specular0 = s0,
            Specular1 = s1,
            Specular2 = s2,
            Specular3 = s3,
            OpacityMask = op,
            Flags = flags,
            AlphaCutoff = mat.AlphaCutoff,
            TintR = mat.BaseColorTint.X,
            TintG = mat.BaseColorTint.Y,
            TintB = mat.BaseColorTint.Z,
            TintPad = 0f
        };

        _materialCount++;
        mat.GpuMaterialIndex = idx;
        mat.GpuMaterialGeneration = Generation;
        return (uint)idx;
    }

    public static void FlushAndBindMaterialSsbo(uint bindingIndex = 2)
    {
        if (!_supported || _materialCount == 0) return;

        if (_materialSsbo == 0)
            _materialSsbo = GL.GenBuffer();

        var entryBytes = sizeof(GpuMaterialData);
        if (_materialCount > _materialSsboCapacity)
        {
            var newCap = Math.Max(256, _materialSsboCapacity * 2);
            while (newCap < _materialCount) newCap *= 2;

            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _materialSsbo);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, (nint)(newCap * entryBytes), IntPtr.Zero, BufferUsage.StaticDraw);
            fixed (GpuMaterialData* ptr = _cpuMaterials)
            {
                GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, (nint)(_materialCount * entryBytes), (IntPtr)ptr);
            }
            _materialSsboCapacity = newCap;
            _uploadedCount = _materialCount;
        }
        else if (_uploadedCount < _materialCount)
        {
            var delta = _materialCount - _uploadedCount;
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _materialSsbo);
            fixed (GpuMaterialData* ptr = &_cpuMaterials[_uploadedCount])
            {
                GL.BufferSubData(BufferTarget.ShaderStorageBuffer, (nint)(_uploadedCount * entryBytes), (nint)(delta * entryBytes), (IntPtr)ptr);
            }
            _uploadedCount = _materialCount;
        }

        GL.BindBufferBase(BufferTarget.ShaderStorageBuffer, bindingIndex, _materialSsbo);
    }

    public static void ResetMaterials()
    {
        Generation++;
        _materialCount = 0;
        _uploadedCount = 0;
        if (_materialSsbo != 0)
        {
            GL.DeleteBuffer(_materialSsbo);
            _materialSsbo = 0;
            _materialSsboCapacity = 0;
        }
        if (_cpuMaterials.Length > 256)
            _cpuMaterials = new GpuMaterialData[256];
    }
}
