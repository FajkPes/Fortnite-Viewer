using System.Runtime.InteropServices;

namespace FortnitePorting.Rendering.Systems;

internal static unsafe class NativeCuller
{
    public const byte FlagShadowProxy   = 1 << 0;
    public const byte FlagGroundFoliage = 1 << 1;
    public const byte FlagSkipFrustum   = 1 << 2;
    public const byte FlagSolidOccluder = 1 << 3;
    public const byte FlagSkipShadow    = 1 << 4;

    public const byte BFlagCanBatch    = 1 << 0;
    public const byte BFlagIsMirrored  = 1 << 1;
    public const byte BFlagHasMultiLod = 1 << 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct CullSceneParams
    {
        public float CamX;
        public float CamY;
        public float CamZ;
        public float MaxGrassDistSq;
        public float ProjScaleX;
        public float ProjScaleY;
        public int CullEnabled;
        public int SmallCullEnabled;
        public int ShowGroundFoliage;
        public int UseSoftwareOcclusion;
        public fixed float FrustumPlanes[24];
        public fixed float Vp[16];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CullShadowParams
    {
        public float FocusX;
        public float FocusY;
        public float FocusZ;
        public float MaxDist;
        public float MinRadius;
        public int IsWorld;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BuildBatchesParams
    {
        public float CamX;
        public float CamY;
        public float CamZ;
        public float MidThSq;
        public float FarThSq;
        public int LodMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeDrawBatch
    {
        public int RepEntryIdx;
        public int MatrixOffset;
        public int Count;
        public int IsMirrored;
        public int LodTier;
    }

    private const string DllName = "fortnite_viewer_native";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int fv_native_caps();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int fv_cull_scene(
        int count,
        float* cx,
        float* cy,
        float* cz,
        float* radii,
        byte* flags,
        CullSceneParams* parms,
        int* outVisible,
        int* outOccluderCount,
        int* outOccludedCount);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int fv_cull_shadows(
        int count,
        float* cx,
        float* cy,
        float* cz,
        float* radii,
        byte* flags,
        CullShadowParams* parms,
        int* outVisible);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int fv_build_render_batches(
        int visCount,
        int* visIndices,
        int* batchGroupIds,
        byte* batchFlags,
        float* cx,
        float* cy,
        float* cz,
        float* radii,
        Matrix4* srcMatrices,
        BuildBatchesParams* parms,
        Matrix4* outMatrices,
        NativeDrawBatch* outBatches,
        int maxBatches,
        int* outNonInstanced,
        int* outMatrixCount,
        int* outNonInstancedCount);

    public static bool IsAvailable { get; }
    public static string EngineDescription { get; }

    static NativeCuller()
    {
        try
        {
            var caps = fv_native_caps();
            IsAvailable = true;
            EngineDescription = caps switch
            {
                2 => "Rust Native (AVX2+FMA SoA + BatchPacker)",
                1 => "Rust Native (SSE4.1 SoA + BatchPacker)",
                _ => "Rust Native (Scalar SoA + BatchPacker)"
            };
        }
        catch
        {
            IsAvailable = false;
            EngineDescription = "Managed C# Fallback";
        }
    }

    public static int CullScene(
        int count,
        float[] cx,
        float[] cy,
        float[] cz,
        float[] radii,
        byte[] flags,
        ref CullSceneParams parms,
        int[] outVisible,
        out int occluderCount,
        out int occludedCount)
    {
        int occ = 0, culled = 0;
        fixed (float* pCx = cx, pCy = cy, pCz = cz, pR = radii)
        fixed (byte* pF = flags)
        fixed (CullSceneParams* pParms = &parms)
        fixed (int* pOut = outVisible)
        {
            var vis = fv_cull_scene(count, pCx, pCy, pCz, pR, pF, pParms, pOut, &occ, &culled);
            occluderCount = occ;
            occludedCount = culled;
            return vis;
        }
    }

    public static int CullShadows(
        int count,
        float[] cx,
        float[] cy,
        float[] cz,
        float[] radii,
        byte[] flags,
        ref CullShadowParams parms,
        int[] outVisible)
    {
        fixed (float* pCx = cx, pCy = cy, pCz = cz, pR = radii)
        fixed (byte* pF = flags)
        fixed (CullShadowParams* pParms = &parms)
        fixed (int* pOut = outVisible)
        {
            return fv_cull_shadows(count, pCx, pCy, pCz, pR, pF, pParms, pOut);
        }
    }

    public static int BuildRenderBatches(
        int visCount,
        int[] visIndices,
        int[] batchGroupIds,
        byte[] batchFlags,
        float[] cx,
        float[] cy,
        float[] cz,
        float[] radii,
        Matrix4[] srcMatrices,
        ref BuildBatchesParams parms,
        Matrix4[] outMatrices,
        NativeDrawBatch[] outBatches,
        int[] outNonInstanced,
        out int matrixCount,
        out int nonInstancedCount)
    {
        int mCount = 0, niCount = 0;
        fixed (int* pVis = visIndices, pGrp = batchGroupIds, pNon = outNonInstanced)
        fixed (byte* pBf = batchFlags)
        fixed (float* pCx = cx, pCy = cy, pCz = cz, pR = radii)
        fixed (Matrix4* pSrc = srcMatrices, pOutM = outMatrices)
        fixed (BuildBatchesParams* pParms = &parms)
        fixed (NativeDrawBatch* pOutB = outBatches)
        {
            var bCount = fv_build_render_batches(
                visCount, pVis, pGrp, pBf, pCx, pCy, pCz, pR, pSrc,
                pParms, pOutM, pOutB, outBatches.Length, pNon, &mCount, &niCount);
            matrixCount = mCount;
            nonInstancedCount = niCount;
            return bCount;
        }
    }
}
