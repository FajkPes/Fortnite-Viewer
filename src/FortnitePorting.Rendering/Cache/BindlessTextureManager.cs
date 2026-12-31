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
        public uint Flags;         // offset 104: bit0=useLayers, bit1=alphaMask, bit2=translucent, bit3=hasOpacityMask, bits4..7=maxLayer, bits8..11=allowRvt, bits12..13=opCh, bits14..17=opLayers, bits18..19=sfxL2, bits20..21=sfxEm, bits22..23=specLayout, bit24=hasEmissiveTex
        public float AlphaCutoff;  // offset 108
        public float TintR;        // offset 112
        public float TintG;        // offset 116
        public float TintB;        // offset 120
        public float TintPad;      // offset 124
        public ulong Emissive;     // offset 128
        public ulong EmissivePad;  // offset 136
        public float EmissiveR;    // offset 144
        public float EmissiveG;    // offset 148
        public float EmissiveB;    // offset 152
        public float EmissivePad2; // offset 156 -> total = 160 bytes (exact std430 alignment!)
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

        var d0 = (mat.IsAdditive && (mat.Diffuse[0] is null || ReferenceEquals(mat.Diffuse[0], defDiff))) ? 0UL : GetResidentHandle(mat.Diffuse[0] ?? defDiff);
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
        var em = mat.Emissive is not null ? GetResidentHandle(mat.Emissive) : 0UL;

        var isOctImpostor = mat.IsImpostor
                            && mat.ImpostorFramesXY >= 2.0f
                            && mat.Diffuse[0] is { Width: >= 64, Height: >= 64 }
                            && !ReferenceEquals(mat.Diffuse[0], defDiff);

        var hasCustomOpacityMask = mat.OpacityMask is not null
                                   && !isOctImpostor
                                   && (mat.IsMasked
                                       || mat.IsVolumetricOverlay
                                       || mat.IsSplineRoad
                                       || (mat.IsTranslucent && mat.SfxLayer2MaskChannel < 0 && mat.SfxEmissiveChannel < 0));
        uint flags = 0;
        if (mat.UseLayers) flags |= 1u << 0;
        if (mat.IsMasked || isOctImpostor) flags |= 1u << 1;
        if (mat.IsTranslucent) flags |= 1u << 2;
        if (hasCustomOpacityMask) flags |= 1u << 3;
        var maxLayer = (uint)Math.Clamp(mat.MaxLayer, 1, 4);
        flags |= (maxLayer & 0xFu) << 4;
        var rvt = (uint)mat.GetRvtMode();
        flags |= (rvt & 0xFu) << 8;
        flags |= ((uint)mat.OpacityMaskChannel & 0x3u) << 12;
        flags |= ((uint)mat.OpacityMaskLayerMask & 0xFu) << 14;
        if (mat.OpacityMask is not null && mat.SfxLayer2MaskChannel >= 0)
            flags |= ((uint)(mat.SfxLayer2MaskChannel + 1) & 0x3u) << 18;
        if (mat.OpacityMask is not null && mat.SfxEmissiveChannel >= 0)
            flags |= ((uint)(mat.SfxEmissiveChannel + 1) & 0x3u) << 20;
        var specLayout = (uint)((mat.SwizzleRoughnessToGreen && mat.SpecularMaskLayout == 0) ? 4 : mat.SpecularMaskLayout);
        flags |= (specLayout & 0x3u) << 22;
        if (em != 0UL) flags |= 1u << 24;
        if (mat.IsMatteNaturalSurface) flags |= 1u << 25;
        if (mat.IsAdditive) flags |= 1u << 26;
        if (isOctImpostor) flags |= 1u << 27;
        if (mat.IsVolumetricOverlay) flags |= 1u << 28;
        if (mat.IsSplineRoad) flags |= 1u << 29;
        if (mat.IsTwoSidedFoliage) flags |= 1u << 30;
        if (mat.IsUnlit) flags |= 1u << 31;

        var emCol = mat.EmissiveColor;
        if (emCol == Vector3.Zero && (mat.SfxEmissiveChannel >= 0 || em != 0UL))
            emCol = mat.SfxEmissiveChannel >= 0 ? new Vector3(1.25f, 1.02f, 0.66f) : new Vector3(0.85f, 0.85f, 0.85f);

        // Pack zero-cost PBR parity fields into the 63 unused bits of EmissivePad (exact 160-byte std430 struct unchanged!):
        // .x (low 32):  bit0=specLayout bit2, bit1=IsVehicleLightMask, bit2=HasRealSpecularMap, bit3=HasRealDiffuse,
        //               bit4=IsArchWindowGlass, bit5=TintAllLayers, bit6=IsModulate, bit7=IsHlodFlatten,
        //               bits8..15=RoughnessMin, bits16..23=RoughnessMax, bits24..31=ScalarMetallic (255=disabled)
        // .y (high 32): bits0..7=ScalarRoughness (255=disabled), bits8..15=ClearCoatWeight, bits16..23=ClearCoatRoughness,
        //               bit24=CanUseTreeWpo, bits25..26=DirtPathEndMode (0=mid, 1=IsEnd, 2=InvertEnd),
        //               bits27..29=ShadingModelId (0=Lit, 1=SSS, 2=Hair, 3=Cloth/Fur, 4=Eye, 5=ClearCoat)
        static uint Quantize255(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        static uint QuantizeOpt254(float v) => v < 0f ? 255u : (uint)Math.Clamp((int)MathF.Round(v * 254f), 0, 254);

        var hasRealDiffuse = mat.Diffuse[0] is { Width: > 1 } or { Height: > 1 };
        var padLo = ((specLayout >> 2) & 1u)
                  | (mat.IsVehicleLightMask ? (1u << 1) : 0u)
                  | (mat.HasRealSpecularMap ? (1u << 2) : 0u)
                  | (hasRealDiffuse ? (1u << 3) : 0u)
                  | (mat.IsArchWindowGlass ? (1u << 4) : 0u)
                  | (mat.TintAllLayers ? (1u << 5) : 0u)
                  | (mat.IsModulate ? (1u << 6) : 0u)
                  | (mat.IsHlodFlatten ? (1u << 7) : 0u)
                  | (Quantize255(mat.RoughnessMin) << 8)
                  | (Quantize255(mat.RoughnessMax) << 16)
                  | (QuantizeOpt254(mat.ScalarMetallic) << 24);
        var padHi = QuantizeOpt254(mat.ScalarRoughness)
                  | (Quantize255(mat.ClearCoatWeight) << 8)
                  | (Quantize255(mat.ClearCoatRoughness) << 16)
                  | (mat.CanUseTreeWpo ? (1u << 24) : 0u)
                  | (((uint)Math.Clamp(mat.DirtPathEndMode, 0, 2) & 3u) << 25)
                  | (((uint)Math.Clamp(mat.ShadingModelId, 0, 7) & 7u) << 27);
        var packedEmissivePad = padLo | ((ulong)padHi << 32);

        var idx = _materialCount;
        if (idx >= _cpuMaterials.Length)
            Array.Resize(ref _cpuMaterials, _cpuMaterials.Length * 2);

        var impFrames = mat.ImpostorFramesXY > 0.5f ? mat.ImpostorFramesXY : 8.0f;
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
            AlphaCutoff = isOctImpostor ? 0.36f : mat.AlphaCutoff,
            TintR = mat.BaseColorTint.X,
            TintG = mat.BaseColorTint.Y,
            TintB = mat.BaseColorTint.Z,
            TintPad = isOctImpostor ? (mat.ImpostorBaseColorIsSrgb ? -impFrames : impFrames) : 0f,
            Emissive = em,
            EmissivePad = packedEmissivePad,
            EmissiveR = emCol.X,
            EmissiveG = emCol.Y,
            EmissiveB = emCol.Z,
            EmissivePad2 = isOctImpostor ? mat.ImpostorMeshSize : (IsMeshPartitionMaterial(mat) ? -3.0f : (IsFogCloudMaterial(mat) ? -2.0f : (mat.IsVfxMaterial ? -1.0f : 0.0f)))
        };

        _materialCount++;
        mat.GpuMaterialIndex = idx;
        mat.GpuMaterialGeneration = Generation;
        return (uint)idx;
    }

    public static bool IsMeshPartitionMaterial(RenderMaterial mat)
    {
        var n = mat.SourceName;
        if (string.IsNullOrEmpty(n)) return false;
        return n.StartsWith("CompiledSectionMIC", StringComparison.OrdinalIgnoreCase)
            || n.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsFogCloudMaterial(RenderMaterial mat)
    {
        if (mat.IsVolumetricOverlay) return true;
        var sn = mat.SourceName;
        var bn = mat.BaseMaterialName;
        return (!string.IsNullOrEmpty(sn) && (
                sn.Contains("LowCloud", StringComparison.OrdinalIgnoreCase)
                || sn.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase)
                || sn.Contains("FogCover", StringComparison.OrdinalIgnoreCase)
                || sn.Contains("FogSheet", StringComparison.OrdinalIgnoreCase)
                || sn.Contains("FogVolume", StringComparison.OrdinalIgnoreCase)
                || sn.Contains("CloudLayer", StringComparison.OrdinalIgnoreCase)
                || sn.Contains("SimpleFog", StringComparison.OrdinalIgnoreCase)))
            || (!string.IsNullOrEmpty(bn) && (
                bn.Contains("LowCloud", StringComparison.OrdinalIgnoreCase)
                || bn.Contains("ContinentalCloud", StringComparison.OrdinalIgnoreCase)
                || bn.Contains("FogSheet", StringComparison.OrdinalIgnoreCase)
                || bn.Contains("FogVolume", StringComparison.OrdinalIgnoreCase)
                || bn.Contains("SimpleFog", StringComparison.OrdinalIgnoreCase)));
    }

    public static void PreRegisterMaterials(IEnumerable<RenderMaterial> materials)
    {
        if (!_supported) return;
        foreach (var mat in materials)
        {
            if (mat is not null)
                GetOrRegisterMaterialIndex(mat);
        }
        FlushAndBindMaterialSsbo(2);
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
            GL.BufferData(BufferTarget.ShaderStorageBuffer, (nint)(newCap * entryBytes), IntPtr.Zero, BufferUsage.DynamicDraw);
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
