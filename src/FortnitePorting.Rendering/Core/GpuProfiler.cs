using System.Diagnostics;
using System.Text;
using FortnitePorting.Rendering.Cache;
using OpenTK.Graphics.OpenGL;

namespace FortnitePorting.Rendering.Core;

public enum EGpuPass : int
{
    Shadows = 0,
    PlanarReflection = 1,
    TerrainZPrepass = 2,
    ZPrepass = 3,
    Terrain = 4,
    OpaqueMdi = 5,
    MaskedAndLegacy = 6,
    FoliageGrass = 7,
    GroundScatter = 8,
    SsrBlit = 9,
    Water = 10,
    TranslucentAndVfx = 11,
    Ssao = 12,
    Bloom = 13,
    PostProcess = 14,
    Gizmos = 15,
    HiZ = 16,
    Count = 17
}

public readonly struct FrameProfilerSnapshot
{
    public int ProfilerLevel { get; init; } // 0 = Off, 1 = Basic, 2 = Advanced
    public double Fps { get; init; }
    public double Low1PctFps { get; init; }
    public double P99FrameMs { get; init; }
    public double MaxFrameMs { get; init; }
    public double TotalFrameGpuMs { get; init; }
    public double SceneUpdateMs { get; init; }
    public double ProcessCmdMs { get; init; }
    public int CmdQueueDepth { get; init; }
    public double FenceWaitMs { get; init; }
    public double SwapMs { get; init; }
    public double PaceWaitMs { get; init; }
    public double InspectHoverMs { get; init; }
    public double CullMs { get; init; }
    public double BatchMs { get; init; }
    public double DrawCpuMs { get; init; }
    public double TerrainZCpuMs { get; init; }
    public double OpaqueZCpuMs { get; init; }
    public double TerrainColorCpuMs { get; init; }
    public double OpaqueMdiCpuMs { get; init; }
    public double MaskedMdiCpuMs { get; init; }
    public double FoliageCpuMs { get; init; }
    public double WaterCpuMs { get; init; }
    public double TransCpuMs { get; init; }
    public double ShadowCpuMs { get; init; }
    public int TotalDrawCalls { get; init; }
    public int ZPrepassDrawCalls { get; init; }
    public int ShadowDrawCalls { get; init; }
    public int TerrainTileDraws { get; init; }
    public int FoliageDrawCalls { get; init; }
    public int ScatterDrawCalls { get; init; }
    public int VisibleFoliageTiles { get; init; }
    public int WaterDrawCalls { get; init; }
    public int WaterBodiesVisible { get; init; }
    public int WaterStaticVisible { get; init; }
    public int TranslucentDrawCalls { get; init; }
    public int VfxDrawCalls { get; init; }
    public int ObjectsVisible { get; init; }
    public int ObjectsTotal { get; init; }
    public int SwOccludedCount { get; init; }
    public int SmallCulledCount { get; init; }
    public int HiZCulledInstances { get; init; }
    public int HiZFrustumCulledInstances { get; init; }
    public long HiZCulledTris { get; init; }
    public long TotalSceneTris { get; init; }
    public long RenderedTris { get; init; }
    public long CulledTris { get; init; }
    public long TerrainTris { get; init; }
    public long FoliageTris { get; init; }
    public long WaterTris { get; init; }
    public long TranslucentTris { get; init; }
    public string ViewModeName { get; init; }
    public string RenderPath { get; init; }
    public string CullerEngine { get; init; }
    public string FeatureFlags { get; init; }
    public int TargetFpsMode { get; init; }
    public int DetectedMonitorHz { get; init; }
    public int ViewportWidth { get; init; }
    public int ViewportHeight { get; init; }
    public int TextureMipMode { get; init; }
    public int WorkingSetMb { get; init; }
    public long PrivateCommitMb { get; init; }
    public double SysRamUsedGb { get; init; }
    public double SysRamTotalGb { get; init; }
    public double StatsPollMs { get; init; }
    public double UiApplyMs { get; init; }
    public double OverlaySyncMs { get; init; }
    public double FrameJitterMs { get; init; }
    public int StutterCount3s { get; init; }
    public float CamStepM { get; init; }
    public float CamRotStepDeg { get; init; }
    public float CamJumpRatio { get; init; }
    public int SmoothnessPct { get; init; }
    public int SmoothnessMinPct { get; init; }
    public double VBlankMissPct { get; init; }
    public int DwmMissed3s { get; init; }
    public double ActualRefreshHz { get; init; }
    public double SwapPhaseMs { get; init; }
}

/// <summary>
/// Non-blocking Unreal Engine style "stat gpu" profiler overlay with Basic (Level 1) and
/// Advanced Bottleneck Hunter (Level 2) modes. Uses a 4-frame ring of GL_TIMESTAMP queries
/// (zero GL.Finish() stalls, zero CPU/GPU cost when OFF). Supports vendor-safe NVIDIA/AMD VRAM telemetry.
/// </summary>
public static class GpuProfiler
{
    private const int RingSlots = 4;
    private const int PassCount = (int)EGpuPass.Count;
    private const int QueriesPerSlot = PassCount * 2;

    // Vendor-safe OpenGL VRAM query enums (NVX_gpu_memory_info + ATI_meminfo)
    private const GetPName GlGpuMemTotalKbNvx = (GetPName)0x9048;
    private const GetPName GlGpuMemAvailKbNvx = (GetPName)0x9049;
    private const GetPName GlGpuMemEvictionCountNvx = (GetPName)0x904A;
    private const GetPName GlGpuMemEvictedKbNvx = (GetPName)0x904B;
    private const GetPName GlVboFreeMemoryAti = (GetPName)0x87FB;
    private const GetPName GlTexFreeMemoryAti = (GetPName)0x87FC;

    private static readonly string[] PassNames =
    [
        "Shadows (CSM)",
        "Planar Reflections",
        "Terrain Z-Prepass",
        "Opaque/Mask Z-Prepass",
        "Terrain & Landscape",
        "Opaque / Instanced MDI",
        "Masked / Legacy Meshes",
        "3D Terrain Grass",
        "Ground Scatter",
        "SSR Color+Depth Blit",
        "Water & Ocean",
        "Translucent & VFX",
        "AO / SSAO + Blur",
        "Bloom & Glare Streaks",
        "FXAA / GodRays / LUT",
        "Lights & Cams Gizmos",
        "GPU Hi-Z Pyr + Cull"
    ];

    private static readonly string[] MipModeLabels =
    [
        "Auto Distance",
        "Force 1/2x",
        "Force 1/4x",
        "Full Base (Mip0)"
    ];

    private static readonly int[,] _queries = new int[RingSlots, QueriesPerSlot];
    private static readonly bool[] _slotInFlight = new bool[RingSlots];
    private static readonly bool[,] _passRecorded = new bool[RingSlots, PassCount];
    private static readonly double[] _smoothedMs = new double[PassCount];
    private static readonly double[] _latestMs = new double[PassCount];
    private static bool _initialized;
    private static int _writeSlot;
    private static int _activeSlot = -1;
    private static bool _frameEnabled;
    private static string _cachedOverlayText = string.Empty;
    private static readonly StringBuilder _overlaySb = new(2400);
    private static readonly StringBuilder _diagSb = new(96);
    private static readonly int[] _atiMemScratch = new int[4];
    private static long _lastTextBuildTick;

    // GC & pause telemetry (1-second delta window)
    private static int _lastGc0;
    private static int _lastGc1;
    private static int _lastGc2;
    private static int _gc0PerSec;
    private static int _gc1PerSec;
    private static int _gc2PerSec;
    private static TimeSpan _lastGcPause;
    private static double _gcPauseMsPerSec;
    private static long _lastGcTick;

    // VRAM telemetry (polled at 2 Hz on GL thread only when Advanced mode is active)
    private static int _vramVendor; // 0=unknown, 1=NVX, 2=ATI, -1=unsupported
    private static int _vramTotalMb;
    private static int _vramUsedMb;
    private static int _vramFreeMb;
    private static int _vramEvictions;
    private static long _lastVramPollTick;

    // UI/App-side timings updated by ModelPreviewWindowModel / LobbyUiOverlayWindow (0-cost writes!)
    public static double LastStatsPollMs { get; set; }
    public static double LastUiApplyMs { get; set; }
    public static double LastOverlaySyncMs { get; set; }
    public static double LastSysRamUsedGb { get; set; }
    public static double LastSysRamTotalGb { get; set; }
    public static long LastPrivateCommitMb { get; set; }

    public static bool IsActiveThisFrame => _frameEnabled && _activeSlot >= 0;
    public static double TotalPassGpuMs { get; private set; }
    public static double GetSmoothedPassMs(EGpuPass pass) => (uint)pass < PassCount ? _smoothedMs[(int)pass] : 0.0;
    public static string OverlayText => _cachedOverlayText;

    public static double GetPassMs(EGpuPass pass) => _smoothedMs[(int)pass];

    private static void PollVramIfNeeded(long nowTicks)
    {
        if (_vramVendor == -1) return;
        if (nowTicks - _lastVramPollTick < Stopwatch.Frequency / 2 && _lastVramPollTick != 0)
            return;
        _lastVramPollTick = nowTicks;

        try
        {
            if (_vramVendor == 0)
            {
                var hasNvx = false;
                var hasAti = false;
                GL.GetInteger(GetPName.NumExtensions, out var extCount);
                for (var ei = 0; ei < extCount; ei++)
                {
                    var ext = GL.GetStringi(StringName.Extensions, (uint)ei);
                    if (ext == "GL_NVX_gpu_memory_info") { hasNvx = true; break; }
                    if (ext == "GL_ATI_meminfo") hasAti = true;
                }
                if (hasNvx)
                    _vramVendor = 1;
                else if (hasAti)
                    _vramVendor = 2;
                else
                {
                    _vramVendor = -1;
                    return;
                }
            }

            if (_vramVendor == 1)
            {
                GL.GetInteger(GlGpuMemTotalKbNvx, out var totalKb);
                GL.GetInteger(GlGpuMemAvailKbNvx, out var availKb);
                GL.GetInteger(GlGpuMemEvictionCountNvx, out var evictCnt);
                if (totalKb > 0)
                {
                    _vramTotalMb = totalKb / 1024;
                    _vramFreeMb = Math.Max(0, availKb / 1024);
                    _vramUsedMb = Math.Max(0, _vramTotalMb - _vramFreeMb);
                    _vramEvictions = evictCnt;
                }
            }
            else if (_vramVendor == 2)
            {
                GL.GetInteger(GlTexFreeMemoryAti, _atiMemScratch);
                if (_atiMemScratch[0] > 0)
                {
                    _vramFreeMb = _atiMemScratch[0] / 1024;
                    _vramTotalMb = 0;
                    _vramUsedMb = 0;
                }
                else
                {
                    GL.GetInteger(GlVboFreeMemoryAti, _atiMemScratch);
                    if (_atiMemScratch[0] > 0) _vramFreeMb = _atiMemScratch[0] / 1024;
                }
            }
        }
        catch
        {
            _vramVendor = -1;
        }
    }

    public static void BeginFrame(bool enabled)
    {
        if (!enabled)
        {
            _frameEnabled = false;
            _activeSlot = -1;
            return;
        }

        if (!_initialized)
        {
            for (var s = 0; s < RingSlots; s++)
            {
                for (var q = 0; q < QueriesPerSlot; q++)
                    _queries[s, q] = GL.GenQuery();
            }
            _initialized = true;
        }

        // Non-blocking drain of completed ring slots.
        for (var off = 0; off < RingSlots; off++)
        {
            var s = (_writeSlot + off) % RingSlots;
            if (!_slotInFlight[s]) continue;

            var lastQuery = -1;
            for (var p = PassCount - 1; p >= 0; p--)
            {
                if (_passRecorded[s, p])
                {
                    lastQuery = _queries[s, p * 2 + 1];
                    break;
                }
            }
            if (lastQuery < 0)
            {
                _slotInFlight[s] = false;
                continue;
            }

            GL.GetQueryObjecti(lastQuery, QueryObjectParameterName.QueryResultAvailable, out var avail);
            if (avail == 0) continue;

            var total = 0.0;
            for (var p = 0; p < PassCount; p++)
            {
                if (!_passRecorded[s, p])
                {
                    _latestMs[p] = 0.0;
                    _smoothedMs[p] *= 0.85;
                    if (_smoothedMs[p] < 0.0005) _smoothedMs[p] = 0.0;
                    continue;
                }
                GL.GetQueryObjectui64(_queries[s, p * 2], QueryObjectParameterName.QueryResult, out var t0);
                GL.GetQueryObjectui64(_queries[s, p * 2 + 1], QueryObjectParameterName.QueryResult, out var t1);
                var ms = t1 > t0 ? (t1 - t0) * 1e-6 : 0.0;
                if (ms > 500.0) ms = 0.0;
                _latestMs[p] = ms;
                _smoothedMs[p] = _smoothedMs[p] <= 0.0005 ? ms : (_smoothedMs[p] * 0.82 + ms * 0.18);
                total += _smoothedMs[p];
            }
            TotalPassGpuMs = total;
            _slotInFlight[s] = false;
        }

        if (_slotInFlight[_writeSlot])
        {
            _frameEnabled = false;
            _activeSlot = -1;
            return;
        }

        _activeSlot = _writeSlot;
        _frameEnabled = true;
        for (var p = 0; p < PassCount; p++)
            _passRecorded[_activeSlot, p] = false;
    }

    public static void MarkPassStart(EGpuPass pass)
    {
        if (!_frameEnabled || _activeSlot < 0) return;
        GL.QueryCounter(_queries[_activeSlot, (int)pass * 2], QueryCounterTarget.Timestamp);
    }

    public static void MarkPassEnd(EGpuPass pass)
    {
        if (!_frameEnabled || _activeSlot < 0) return;
        var idx = (int)pass;
        GL.QueryCounter(_queries[_activeSlot, idx * 2 + 1], QueryCounterTarget.Timestamp);
        _passRecorded[_activeSlot, idx] = true;
    }

    private static void AppendBottleneck(StringBuilder outSb, in FrameProfilerSnapshot snap, double cpuWorkMs, double frameBudgetMs)
    {
        var sb = _diagSb;
        sb.Clear();

        var sysPct = snap.SysRamTotalGb > 0.1 ? (snap.SysRamUsedGb / snap.SysRamTotalGb) * 100.0 : 0.0;
        var vramPct = _vramTotalMb > 0 ? (_vramUsedMb / (double)_vramTotalMb) * 100.0 : 0.0;

        if (_gc2PerSec > 0 || _gcPauseMsPerSec > 8.0) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"GC-PAUSE({_gcPauseMsPerSec:0.0}ms/s)"); }
        if (vramPct > 90.0) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"VRAM-LIMIT({vramPct:0}%)"); }
        if (sysPct > 88.0) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"RAM-LIMIT({sysPct:0}%)"); }
        if (snap.CmdQueueDepth >= 16 || snap.ProcessCmdMs > 3.0) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"CMD-STALL({snap.ProcessCmdMs:0.0}ms/Q{snap.CmdQueueDepth})"); }
        if (snap.FenceWaitMs > 1.5) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"FENCE-WAIT({snap.FenceWaitMs:0.0}ms)"); }
        if (snap.StutterCount3s >= 2) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"FRAME-STUTTER({snap.StutterCount3s}/3s)"); }
        if (snap.CamJumpRatio >= 2.2f) { if (sb.Length > 0) sb.Append(" + "); sb.Append($"CAM-JUDDER({snap.CamJumpRatio:0.0}x)"); }

        var gpuMs = Math.Max(snap.TotalFrameGpuMs, TotalPassGpuMs);
        var targetHz = snap.TargetFpsMode switch
        {
            0 => Math.Max(snap.DetectedMonitorHz, 30),
            1 => 120,
            2 => 240,
            4 => 60,
            5 => 30,
            6 => 144,
            _ => 0
        };
        if (targetHz > 0 && snap.Fps >= targetHz * 0.93 && gpuMs < frameBudgetMs * 0.78 && cpuWorkMs < frameBudgetMs * 0.72)
        {
            if (sb.Length > 0) sb.Append(" + ");
            sb.Append($"VSYNC-CAP({targetHz}Hz)");
        }
        else if (gpuMs >= cpuWorkMs * 1.15 && gpuMs >= frameBudgetMs * 0.48)
        {
            if (sb.Length > 0) sb.Append(" + ");
            sb.Append($"GPU-BOUND({gpuMs:0.00}ms)");
        }
        else if (cpuWorkMs >= frameBudgetMs * 0.48 && cpuWorkMs > gpuMs)
        {
            if (sb.Length > 0) sb.Append(" + ");
            sb.Append($"CPU-BOUND({cpuWorkMs:0.00}ms)");
        }
        else if (snap.SwapMs > 2.0 && snap.SwapMs > gpuMs * 1.4)
        {
            if (sb.Length > 0) sb.Append(" + ");
            sb.Append($"SWAP/DWM-WAIT({snap.SwapMs:0.0}ms)");
        }

        if (sb.Length == 0) outSb.Append("BALANCED / HEADROOM");
        else outSb.Append(sb);
    }

    public static void EndFrame(in FrameProfilerSnapshot snap)
    {
        if (_frameEnabled && _activeSlot >= 0)
        {
            var any = false;
            for (var p = 0; p < PassCount; p++)
                if (_passRecorded[_activeSlot, p]) { any = true; break; }
            if (any)
            {
                _slotInFlight[_activeSlot] = true;
                _writeSlot = (_activeSlot + 1) % RingSlots;
            }
            _activeSlot = -1;
            _frameEnabled = false;
        }

        var now = Stopwatch.GetTimestamp();
        if (snap.ProfilerLevel >= 2)
            PollVramIfNeeded(now);

        var intervalDiv = snap.ProfilerLevel >= 2 ? 3 : 4; // Calm readable ~3 Hz / ~4 Hz refresh (no number strobing!)
        if (now - _lastTextBuildTick < Stopwatch.Frequency / intervalDiv && _cachedOverlayText.Length > 0)
            return;
        _lastTextBuildTick = now;

        var c0 = GC.CollectionCount(0);
        var c1 = GC.CollectionCount(1);
        var c2 = GC.CollectionCount(2);
        var curPause = GC.GetTotalPauseDuration();
        if (_lastGcTick == 0)
        {
            _lastGc0 = c0; _lastGc1 = c1; _lastGc2 = c2;
            _lastGcPause = curPause;
            _lastGcTick = now;
        }
        else if (now - _lastGcTick >= Stopwatch.Frequency)
        {
            var elapsedSec = (now - _lastGcTick) / (double)Stopwatch.Frequency;
            _gc0PerSec = (int)Math.Round((c0 - _lastGc0) / elapsedSec);
            _gc1PerSec = (int)Math.Round((c1 - _lastGc1) / elapsedSec);
            _gc2PerSec = (int)Math.Round((c2 - _lastGc2) / elapsedSec);
            _gcPauseMsPerSec = Math.Max(0.0, (curPause - _lastGcPause).TotalMilliseconds / elapsedSec);
            _lastGc0 = c0; _lastGc1 = c1; _lastGc2 = c2;
            _lastGcPause = curPause;
            _lastGcTick = now;
        }

        var mipIdx = Math.Clamp(snap.TextureMipMode, 0, MipModeLabels.Length - 1);
        var sb = _overlaySb;
        sb.Clear();

        if (snap.ProfilerLevel >= 2)
        {
            var frameBudgetMs = snap.Fps > 0.1 ? 1000.0 / snap.Fps : 16.67;
            var cpuWorkMs = snap.SceneUpdateMs + snap.CullMs + snap.BatchMs + snap.DrawCpuMs
                          + snap.FoliageCpuMs + snap.WaterCpuMs + snap.TransCpuMs + snap.ProcessCmdMs + snap.InspectHoverMs;
            var topPassIdx = -1;
            var topPassMs = 0.0;
            for (var p = 0; p < PassCount; p++)
            {
                if (_smoothedMs[p] > topPassMs) { topPassMs = _smoothedMs[p]; topPassIdx = p; }
            }

            sb.AppendLine($"STAT GPU [ADV] | {snap.Fps:0.0} FPS (1% {snap.Low1PctFps:0.0}) | {snap.ViewportWidth}x{snap.ViewportHeight}");
            sb.Append("BOTTLENECK: ");
            AppendBottleneck(sb, snap, cpuWorkMs, frameBudgetMs);
            sb.AppendLine();
            sb.AppendLine($"Mode: {snap.ViewModeName ?? "?"} | {snap.RenderPath ?? "?"} | {snap.CullerEngine ?? "?"}");
            sb.AppendLine($"Flags: {(string.IsNullOrEmpty(snap.FeatureFlags) ? "default" : snap.FeatureFlags)}");
            sb.AppendLine($"Frame: {frameBudgetMs:0.00}ms | GPU {snap.TotalFrameGpuMs:0.00}ms | p99 {snap.P99FrameMs:0.0} | max {snap.MaxFrameMs:0.0}ms");
            var dwmTag = snap.DwmMissed3s > 0 ? $" | DwmMiss:{snap.DwmMissed3s}" : string.Empty;
            var hzTag = snap.ActualRefreshHz > 1.0 ? $" | {snap.ActualRefreshHz:0.00}Hz" : string.Empty;
            var phTag = snap.ActualRefreshHz > 1.0 ? $" Ph:{snap.SwapPhaseMs:0.0}ms" : string.Empty;
            sb.AppendLine($"Pace : Jitter {snap.FrameJitterMs:0.00}ms | Stut/3s:{snap.StutterCount3s} | Miss:{snap.VBlankMissPct:0.0}% | Smooth:{snap.SmoothnessPct}%(min {snap.SmoothnessMinPct}%){dwmTag}{hzTag}{phTag}");
            sb.AppendLine($"Cam  : Step {snap.CamStepM:0.00}m | Rot {snap.CamRotStepDeg:0.0}deg | Jump {snap.CamJumpRatio:0.0}x");
            sb.AppendLine("---- GPU PASSES (FIXED 2x9 GRID, ZERO JUMP) ------");
            var passDenom = Math.Max(TotalPassGpuMs, 0.001);
            void AppendPass(int idx)
            {
                if (idx >= PassCount)
                {
                    sb.Append($"{"",-22}              ");
                    return;
                }
                var ms = _smoothedMs[idx];
                var active = ms >= 0.001 || _latestMs[idx] >= 0.001;
                if (!active)
                {
                    sb.Append($"{PassNames[idx],-22}  --   (--)");
                    return;
                }
                var pct = (int)Math.Round(ms / passDenom * 100.0);
                var mark = idx == topPassIdx ? "*" : " ";
                sb.Append($"{PassNames[idx],-22}{ms,5:0.00}({pct,2}%){mark}");
            }
            for (var r = 0; r < 9; r++)
            {
                AppendPass(r);
                sb.Append(" | ");
                AppendPass(r + 9);
                sb.AppendLine();
            }
            sb.AppendLine($"{"Passes Sum",-22}{TotalPassGpuMs,5:0.00} ms  (* = heaviest pass)");
            sb.AppendLine("---- GRASS / WATER / COLLISION INTERACTIONS ------");
            var gi = Scene.GrassInteractionStats;
            sb.AppendLine($"ObjExcl: {(gi.StructureExclusionEnabled ? "ON " : "OFF")} | Scan {gi.OccBuildMs,5:0.0}ms | {gi.OccMeshesAdded}/{gi.OccMeshesScanned} OBB ({gi.OccCells} cells)");
            sb.AppendLine($"Grass  : Gen {gi.GrassGenMs,5:0.0}ms | Kept {gi.GrassTuftsKept / 1000.0:0.0}K | Drop Obj:{gi.GrassBlockedByObj / 1000.0:0.0}K Wat:{gi.GrassBlockedByWater / 1000.0:0.0}K");
            sb.AppendLine($"Scatter: Gen {gi.ScatterGenMs,5:0.0}ms | Kept {gi.ScatterKept / 1000.0:0.0}K | Drop Obj:{gi.ScatterBlockedByObj / 1000.0:0.0}K Wat:{gi.ScatterBlockedByWater / 1000.0:0.0}K");
            sb.AppendLine($"Water  : Build {gi.WaterBuildMs,5:0.0}ms | Ocean:{gi.WaterOceanMeshes} Bodies:{gi.WaterBodiesCount} | RigCols:{gi.BodyCollidersActive}");
            sb.AppendLine("---- CPU / WAIT / UI / APP -----------------------");
            sb.AppendLine($"Update(Anim/Bone/Atm)   {snap.SceneUpdateMs,6:0.00} ms | Inspect {snap.InspectHoverMs:0.00} ms");
            sb.AppendLine($"Cull/Batch/Draw         {snap.CullMs,5:0.00}/{snap.BatchMs,5:0.00}/{snap.DrawCpuMs,5:0.00} ms (Tot {cpuWorkMs:0.00})");
            sb.AppendLine($"Sub: TZ:{snap.TerrainZCpuMs:0.00} OZ:{snap.OpaqueZCpuMs:0.00} TC:{snap.TerrainColorCpuMs:0.00} Opq:{snap.OpaqueMdiCpuMs:0.00} Msk:{snap.MaskedMdiCpuMs:0.00} Shd:{snap.ShadowCpuMs:0.00}");
            sb.AppendLine($"     Fol:{snap.FoliageCpuMs:0.00} Wat:{snap.WaterCpuMs:0.00} Tr:{snap.TransCpuMs:0.00} ms");
            sb.AppendLine($"Wait: Cmd:{snap.ProcessCmdMs:0.00}(Q{snap.CmdQueueDepth}) Fence:{snap.FenceWaitMs:0.00} Swap:{snap.SwapMs:0.00} Pace:{snap.PaceWaitMs:0.00} ms");
            sb.AppendLine($"UI  : Poll:{snap.StatsPollMs:0.00} Apply:{snap.UiApplyMs:0.00} Overlay:{snap.OverlaySyncMs:0.00} ms");
            sb.AppendLine("---- POLYGONS / CULLING / DRAW CALLS -------------");
            var keptPct = snap.TotalSceneTris > 0 ? snap.RenderedTris * 100.0 / snap.TotalSceneTris : 0.0;
            var opqTris = Math.Max(0, snap.RenderedTris - snap.TerrainTris - snap.FoliageTris - snap.WaterTris - snap.TranslucentTris);
            sb.AppendLine($"Tris: {snap.RenderedTris / 1000.0:0.0}K / {snap.TotalSceneTris / 1000.0:0.0}K ({keptPct:0.0}%) | Cull:{snap.CulledTris / 1000.0:0.0}K");
            sb.AppendLine($"      Opq:{opqTris / 1000.0:0.0}K Ter:{snap.TerrainTris / 1000.0:0.0}K Fol:{snap.FoliageTris / 1000.0:0.0}K Wat:{snap.WaterTris / 1000.0:0.0}K Tr:{snap.TranslucentTris / 1000.0:0.0}K");
            sb.AppendLine($"Obj : {snap.ObjectsVisible:N0} / {snap.ObjectsTotal:N0} | SwOcc:{snap.SwOccludedCount:N0} Small:{snap.SmallCulledCount:N0} | HiZ:-{snap.HiZCulledInstances:N0}i/-{snap.HiZFrustumCulledInstances:N0}f (-{snap.HiZCulledTris / 1000.0:0.0}Kt)");
            sb.AppendLine($"DCs : Tot:{snap.TotalDrawCalls} Shd:{snap.ShadowDrawCalls} Z:{snap.ZPrepassDrawCalls} Ter:{snap.TerrainTileDraws} Grs:{snap.FoliageDrawCalls} Sct:{snap.ScatterDrawCalls} W:{snap.WaterDrawCalls}({snap.WaterBodiesVisible}/{snap.WaterStaticVisible}) Tr:{snap.TranslucentDrawCalls} Vfx:{snap.VfxDrawCalls}");
            sb.AppendLine("---- RAM / GC / VRAM / TEXTURES ------------------");
            var heapMb = GC.GetTotalMemory(false) / (1024L * 1024L);
            sb.AppendLine($"RAM : WS:{snap.WorkingSetMb}MB Commit:{snap.PrivateCommitMb}MB Heap:{heapMb}MB | Sys:{snap.SysRamUsedGb:0.0}/{snap.SysRamTotalGb:0.0}GB");
            sb.AppendLine($"GC/s: G0:{_gc0PerSec} G1:{_gc1PerSec} G2:{_gc2PerSec} | Pause:{_gcPauseMsPerSec:0.0} ms/s");
            if (_vramVendor == 1 && _vramTotalMb > 0)
                sb.AppendLine($"VRAM: {_vramUsedMb}/{_vramTotalMb} MB ({_vramFreeMb} MB free, Evict:{_vramEvictions}) [NVX]");
            else if (_vramVendor == 2)
                sb.AppendLine($"VRAM: {_vramFreeMb} MB free [ATI]");
            else
                sb.AppendLine("VRAM: N/A (driver has no NVX/ATI query ext)");
            sb.AppendLine($"Tex : {TextureCache.Count} cached | BC:{TextureCache.CompressedGpuUploads} CPU:{TextureCache.CpuDecodedUploads} Sync:{TextureCache.GlSyncFallbackLoads} Fail:{TextureCache.FailedTextureLoads} | Bindless:{BindlessTextureManager.RegisteredMaterialCount}");
            sb.AppendLine($"Mips: {MipModeLabels[mipIdx]} (Max {TextureCache.MaxTextureSize}px) | {FortniteVersionCompat.GetShortSummary()}");
            sb.Append("[F3: Cycle Off/Basic/Adv | Shift+F3: Adv Toggle]");
        }
        else
        {
            sb.AppendLine($"STAT GPU | {snap.Fps:0.0} FPS (1% {snap.Low1PctFps:0.0}) | GPU {snap.TotalFrameGpuMs:0.00} ms");
            sb.AppendLine($"Frame    | p99 {snap.P99FrameMs:0.0} ms | max {snap.MaxFrameMs:0.0} ms | GC/s {_gc0PerSec}/{_gc1PerSec}/{_gc2PerSec}");
            sb.AppendLine("----------------------------------------------");
            for (var r = 0; r < 9; r++)
            {
                var lMs = _smoothedMs[r];
                var lStr = (lMs >= 0.001 || _latestMs[r] >= 0.001) ? $"{PassNames[r],-22}{lMs,5:0.00}" : $"{PassNames[r],-22}  -- ";
                string rStr;
                if (r + 9 < PassCount)
                {
                    var rMs = _smoothedMs[r + 9];
                    rStr = (rMs >= 0.001 || _latestMs[r + 9] >= 0.001) ? $"{PassNames[r + 9],-22}{rMs,5:0.00}" : $"{PassNames[r + 9],-22}  -- ";
                }
                else
                {
                    rStr = string.Empty;
                }
                sb.AppendLine($"{lStr} | {rStr}");
            }
            sb.AppendLine($"{"Passes Sum",-22}{TotalPassGpuMs,5:0.00} ms");
            sb.AppendLine("----------------------------------------------");
            sb.AppendLine($"CPU Cull/Batch/Draw     {snap.CullMs:0.00}/{snap.BatchMs:0.00}/{snap.DrawCpuMs:0.00} ms");
            sb.AppendLine($"CPU Cmd/Fence/Swap      {snap.ProcessCmdMs:0.00}/{snap.FenceWaitMs:0.00}/{snap.SwapMs:0.00} ms");
            sb.AppendLine($"DCs Tot:{snap.TotalDrawCalls,-4} Shd:{snap.ShadowDrawCalls,-3} Z:{snap.ZPrepassDrawCalls,-3} Ter:{snap.TerrainTileDraws,-3} Grs:{snap.FoliageDrawCalls,-3} Sct:{snap.ScatterDrawCalls,-3} W:{snap.WaterDrawCalls,-3} Tr:{snap.TranslucentDrawCalls,-3}");
            sb.AppendLine($"Tris Draw:{snap.RenderedTris / 1000.0,7:0.0}K  Cull:{snap.CulledTris / 1000.0,7:0.0}K");
            sb.AppendLine($"Ter:{snap.TerrainTris / 1000.0:0.0}K ({snap.TerrainColorCpuMs:0.00}ms) Fol:{snap.FoliageTris / 1000.0:0.0}K ({snap.FoliageCpuMs:0.00}ms) Wat:{snap.WaterTris / 1000.0:0.0}K ({snap.WaterCpuMs:0.00}ms)");
            sb.AppendLine($"Textures: {TextureCache.Count} cached | BC:{TextureCache.CompressedGpuUploads} CPU:{TextureCache.CpuDecodedUploads} Sync:{TextureCache.GlSyncFallbackLoads} Fail:{TextureCache.FailedTextureLoads}");
            sb.AppendLine($"Mipmaps : {MipModeLabels[mipIdx]} (Max {TextureCache.MaxTextureSize}px) | RAM {snap.WorkingSetMb} MB");
            sb.Append($"Version : {FortniteVersionCompat.GetShortSummary()} | F3: Advanced");
        }
        _cachedOverlayText = sb.ToString();
    }

    public static void Destroy()
    {
        if (!_initialized) return;
        try
        {
            for (var s = 0; s < RingSlots; s++)
            {
                for (var q = 0; q < QueriesPerSlot; q++)
                    GL.DeleteQuery(_queries[s, q]);
            }
        }
        catch { }
        Array.Clear(_slotInFlight, 0, RingSlots);
        Array.Clear(_passRecorded, 0, RingSlots * PassCount);
        Array.Clear(_smoothedMs, 0, PassCount);
        _initialized = false;
        _activeSlot = -1;
        _frameEnabled = false;
    }
}
