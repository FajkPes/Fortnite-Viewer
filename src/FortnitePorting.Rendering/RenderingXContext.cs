using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FortnitePorting.Rendering.Core;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Common.Input;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Serilog;

namespace FortnitePorting.Rendering;

public class RenderingXContext : GameWindow
{
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod", SetLastError = true)]
    private static extern uint TimeBeginPeriod(uint uMilliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod", SetLastError = true)]
    private static extern uint TimeEndPeriod(uint uMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, IntPtr lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long pDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Win32Point lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled(out bool pfEnabled);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DwmUnsignedRatio
    {
        public uint uiNumerator;
        public uint uiDenominator;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DwmTimingInfo
    {
        public uint cbSize;
        public DwmUnsignedRatio rateRefresh;
        public ulong qpcRefreshPeriod;
        public DwmUnsignedRatio rateCompose;
        public ulong qpcVBlank;
        public ulong cRefresh;
        public uint cDXRefresh;
        public ulong qpcCompose;
        public ulong cFrame;
        public uint cDXPresent;
        public ulong cRefreshFrame;
        public ulong cFrameSubmitted;
        public uint cDXPresentSubmitted;
        public ulong cFrameConfirmed;
        public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed;
        public uint cDXRefreshConfirmed;
        public ulong cFramesLate;
        public uint cFramesOutstanding;
        public ulong cFrameDisplayed;
        public ulong qpcFrameDisplayed;
        public ulong cRefreshFrameDisplayed;
        public ulong cFrameComplete;
        public ulong qpcFrameComplete;
        public ulong cFramePending;
        public ulong qpcFramePending;
        public ulong cFramesDisplayed;
        public ulong cFramesComplete;
        public ulong cFramesPending;
        public ulong cFramesAvailable;
        public ulong cFramesDropped;
        public ulong cFramesMissed;
        public ulong cRefreshNextDisplayed;
        public ulong cRefreshNextPresented;
        public ulong cRefreshesDisplayed;
        public ulong cRefreshesPresented;
        public ulong cRefreshStarted;
        public ulong cPixelsReceived;
        public ulong cPixelsDrawn;
        public ulong cBuffersEmpty;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DwmTimingInfo pTimingInfo);

    private long _dwmQpcVBlank;
    private long _dwmQpcRefreshPeriod;
    private long _dwmLastPollTs;
    private ulong _dwmPrevMissedTotal;
    private int _dwmMissed3s;
    private readonly long[] _dwmMissEventTs = new long[64];
    private int _dwmMissEventIdx;
    private double _actualRefreshHz;
    private double _lastSwapPhaseMs;
    public double LastSwapPhaseMs => _lastSwapPhaseMs;
    public int LastDwmMissed3s => _dwmMissed3s;
    public double ActualRefreshHz => _actualRefreshHz;
    private Core.RawMouseInput? _rawMouse;

    private void PollDwmTimingInfo(long nowTs)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (_dwmLastPollTs != 0 && nowTs - _dwmLastPollTs < System.Diagnostics.Stopwatch.Frequency / 2L)
            return;
        _dwmLastPollTs = nowTs;
        try
        {
            var ti = new DwmTimingInfo { cbSize = (uint)Marshal.SizeOf<DwmTimingInfo>() };
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref ti) != 0)
                return;
            if (ti.qpcRefreshPeriod > 1000 && ti.qpcRefreshPeriod < (ulong)System.Diagnostics.Stopwatch.Frequency)
            {
                _dwmQpcRefreshPeriod = (long)ti.qpcRefreshPeriod;
                _dwmQpcVBlank = (long)ti.qpcVBlank;
                _actualRefreshHz = (double)System.Diagnostics.Stopwatch.Frequency / _dwmQpcRefreshPeriod;
            }
            var missedTotal = ti.cFramesMissed + ti.cFramesDropped;
            if (_dwmPrevMissedTotal > 0 && missedTotal > _dwmPrevMissedTotal)
            {
                var delta = Math.Min((int)(missedTotal - _dwmPrevMissedTotal), _dwmMissEventTs.Length);
                for (var i = 0; i < delta; i++)
                {
                    _dwmMissEventTs[_dwmMissEventIdx] = nowTs;
                    _dwmMissEventIdx = (_dwmMissEventIdx + 1) % _dwmMissEventTs.Length;
                }
            }
            _dwmPrevMissedTotal = missedTotal;

            var threeSecTicks = System.Diagnostics.Stopwatch.Frequency * 3L;
            var cnt = 0;
            for (var i = 0; i < _dwmMissEventTs.Length; i++)
            {
                if (_dwmMissEventTs[i] != 0 && nowTs - _dwmMissEventTs[i] <= threeSecTicks)
                    cnt++;
            }
            _dwmMissed3s = cnt;
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    public static int DetectMonitorRefreshRateHz()
    {
        if (!OperatingSystem.IsWindows()) return 60;
        try
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(null, -1 /* ENUM_CURRENT_SETTINGS */, ref dm)
                && dm.dmDisplayFrequency is >= 30 and <= 500)
            {
                return dm.dmDisplayFrequency;
            }
        }
        catch { }
        return 60;
    }

    public int DetectedMonitorHz { get; private set; } = DetectMonitorRefreshRateHz();

    private static bool IsKeyPressedWin32(int vKey) => (GetAsyncKeyState(vKey) & 0x8000) != 0;

    private Scene _scene;
    private readonly SceneFramebuffer _sceneFbo = new();

    private Thread? _renderThread;

    private volatile bool _isRunning;
    private bool _embeddedStarted;
    private volatile bool _isPaused;
    
    private volatile bool _sizeChanged;
    private volatile int _width;
    private volatile int _height;

    private volatile bool _mouseButtonStartedInViewport;
    private bool _isLooking;
    private bool _isCharacterDragging;
    private int _lockCursorX;
    private int _lockCursorY;
    private int _lastDragCursorX;
    private int _lastDragCursorY;
    private bool _skipNextMouseDelta;
    private readonly object _lookLock = new();
    private float _pendingLookDeltaX;
    private float _pendingLookDeltaY;
    
    private readonly ConcurrentQueue<Action> _commandQueue = new();
    private readonly ManualResetEventSlim _commandSignal = new(false);

    public event Action<float>? CameraSpeedChanged;
    public event Action<Vector3, float, float, float>? CameraPoseUpdated;
    public event Action<Vector3, float>? CharacterDragged;
    public event Action<string?>? ObjectInspected;

    private unsafe void SetWindowsCursorHidden(bool hidden)
    {
        if (!OperatingSystem.IsWindows() || WindowPtr == null) return;
        // Native GLFW CursorHidden uses Win32 SetCursor(NULL) cleanly — never allocates OpenTK MouseCursor.Empty RGBA bitmaps
        // that fight with Avalonia WM_SETCURSOR and flash red cursor squares!
        GLFW.SetInputMode(WindowPtr, CursorStateAttribute.Cursor,
            hidden ? CursorModeValue.CursorHidden : CursorModeValue.CursorNormal);
    }
    
    private static readonly NativeWindowSettings NativeSettings = new()
    {
        Title = "Fortnite Porting RenderingX",
        ClientSize = new Vector2i(1280, 720),
        APIVersion = new Version(4, 6),
        StartVisible = false,
        WindowBorder = WindowBorder.Hidden,
        NumberOfSamples = 0
    };

    public RenderingXContext(Scene scene) : base(GameWindowSettings.Default, NativeSettings)
    {
        _scene = scene;
        
        MouseDown += delegate(MouseButtonEventArgs args)
        {
            _scene.RenderSettings.IsWindowFocused = true;
            unsafe
            {
                if (WindowPtr != null)
                    GLFW.FocusWindow(WindowPtr);
            }
            if (args.Button is MouseButton.Left or MouseButton.Right)
            {
                if (args.Button == MouseButton.Left && _scene.RenderSettings.ObjectInspectMode && !MouseState[MouseButton.Right])
                {
                    // Allow dragging the currently selected static object immediately when Drag Mode (M) is also enabled!
                    var ms = _scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    if (_scene.RenderSettings.CharacterDragMode && ms is { SelectedInspectEntryIndex: >= 0 })
                    {
                        _mouseButtonStartedInViewport = true;
                        _isCharacterDragging = true;
                        _isLooking = false;
                        if (OperatingSystem.IsWindows() && GetCursorPos(out var opt))
                        {
                            _lastDragCursorX = opt.X;
                            _lastDragCursorY = opt.Y;
                        }
                        SetWindowsCursorHidden(false);
                        return;
                    }
                    _mouseButtonStartedInViewport = false;
                    _isCharacterDragging = false;
                    _isLooking = false;
                    SetWindowsCursorHidden(false);
                    TryInspectObjectAtMouse();
                    return;
                }
                _mouseButtonStartedInViewport = true;
                if (args.Button == MouseButton.Left && _scene.RenderSettings.CharacterDragMode && !MouseState[MouseButton.Right])
                {
                    _isCharacterDragging = true;
                    _isLooking = false;
                    if (OperatingSystem.IsWindows() && GetCursorPos(out var pt))
                    {
                        _lastDragCursorX = pt.X;
                        _lastDragCursorY = pt.Y;
                    }
                    SetWindowsCursorHidden(false);
                }
                else
                {
                    _isCharacterDragging = false;
                    SetWindowsCursorHidden(true);
                }
            }
        };

        MouseUp += delegate(MouseButtonEventArgs args)
        {
            if (args.Button is MouseButton.Left or MouseButton.Right
                && !MouseState[MouseButton.Left] && !MouseState[MouseButton.Right])
            {
                _isCharacterDragging = false;
                _mouseButtonStartedInViewport = false;
                SetWindowsCursorHidden(false);
            }
        };

        MouseMove += delegate(MouseMoveEventArgs args)
        {
            // On Windows, mouse-look is polled directly on the render thread via GetCursorPos/SetCursorPos
            // at exact native monitor Hz (zero 64Hz WM_TIMER / DispatcherTimer burst judder!).
            if (OperatingSystem.IsWindows()) return;
            if (_scene.ActiveCamera is null) return;

            var isLooking = MouseState[MouseButton.Left] || MouseState[MouseButton.Right];
            if (isLooking)
            {
                if (!_isLooking)
                {
                    Cursor = MouseCursor.Empty;
                    CursorState = CursorState.Grabbed;
                    _isLooking = true;
                    _skipNextMouseDelta = true;
                    return;
                }

                if (_skipNextMouseDelta)
                {
                    _skipNextMouseDelta = false;
                    return;
                }

                var delta = args.Delta;
                lock (_lookLock)
                {
                    _pendingLookDeltaX += delta.X;
                    _pendingLookDeltaY += delta.Y;
                }
            }
            else if (_isLooking)
            {
                Cursor = MouseCursor.Default;
                CursorState = CursorState.Normal;
                _isLooking = false;
                _skipNextMouseDelta = false;
                lock (_lookLock)
                {
                    _pendingLookDeltaX = 0f;
                    _pendingLookDeltaY = 0f;
                }
            }
        };

        MouseWheel += delegate(MouseWheelEventArgs args)
        {
            if (_scene.ActiveCamera is null) return;
            var factor = args.OffsetY > 0 ? 1.25f : 0.8f;
            _scene.ActiveCamera.Speed = Math.Clamp(_scene.ActiveCamera.Speed * factor, 1.0f, 2000.0f);
            CameraSpeedChanged?.Invoke(_scene.ActiveCamera.Speed);
        };

        Resize += delegate(ResizeEventArgs args)
        {
            if (args.Width <= 0 || args.Height <= 0)
                return;

            _width = args.Width;
            _height = args.Height;
            _sizeChanged = true;
            
            _scene.ActiveCamera?.AspectRatio = (float) args.Width / args.Height;
        };
    }
    
    public void EnqueueCommand(Action command)
    {
        _commandQueue.Enqueue(command);
        _commandSignal.Set();
    }

    public Task<(byte[] Pixels, int Width, int Height)> CaptureFramebufferAsync()
    {
        var tcs = new TaskCompletionSource<(byte[], int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueCommand(() =>
        {
            try
            {
                Render(swapBuffers: false);
                var w = Math.Max(1, _width > 0 ? _width : ClientSize.X);
                var h = Math.Max(1, _height > 0 ? _height : ClientSize.Y);
                var pixels = new byte[w * h * 4];
                GL.Finish();
                GL.ReadPixels(0, 0, w, h, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
                SwapBuffers();
                tcs.TrySetResult((pixels, w, h));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task<(byte[] Pixels, int Width, int Height)> CaptureOffscreenAsync(int targetWidth, int targetHeight)
    {
        var tcs = new TaskCompletionSource<(byte[], int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueCommand(() =>
        {
            var outFbo = 0;
            var outTex = 0;
            var prevAspect = _scene.ActiveCamera?.AspectRatio ?? 1f;
            try
            {
                var w = Math.Clamp(targetWidth, 256, 4096);
                var h = Math.Clamp(targetHeight, 256, 4096);
                if (_scene.ActiveCamera is not null)
                    _scene.ActiveCamera.AspectRatio = (float)w / h;

                outTex = GL.GenTexture();
                GL.BindTexture(TextureTarget.Texture2d, outTex);
                GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba8, w, h, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);

                outFbo = GL.GenFramebuffer();
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, outFbo);
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, outTex, 0);

                var bg = _scene.RenderSettings.ViewMode == ERenderViewMode.Overdraw
                    ? Vector3.Zero
                    : _scene.RenderSettings.BackgroundColor;
                var usingOffscreen = _sceneFbo.BeginScenePass(bg, w, h);
                Scene.ActiveSceneFramebuffer = usingOffscreen ? _sceneFbo : null;

                _scene.Render();

                if (usingOffscreen)
                    _sceneFbo.EndScenePassWithFxaa(w, h, outFbo);

                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, outFbo);
                var pixels = new byte[w * h * 4];
                GL.Finish();
                GL.ReadPixels(0, 0, w, h, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

                tcs.TrySetResult((pixels, w, h));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                if (_scene.ActiveCamera is not null)
                    _scene.ActiveCamera.AspectRatio = prevAspect;
                if (outFbo != 0) GL.DeleteFramebuffer(outFbo);
                if (outTex != 0) GL.DeleteTexture(outTex);
                var curW = Math.Max(1, _width > 0 ? _width : ClientSize.X);
                var curH = Math.Max(1, _height > 0 ? _height : ClientSize.Y);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
                GL.Viewport(0, 0, curW, curH);
            }
        });
        return tcs.Task;
    }

    public void StartEmbedded()
    {
        if (_embeddedStarted) return;
        _embeddedStarted = true;
        _isPaused = true;

        Context?.MakeCurrent();
        OnLoad();
        OnResize(new ResizeEventArgs(ClientSize));
    }

    public unsafe void ProcessEvents()
    {
        if (!_embeddedStarted || WindowPtr == null) return;

        NewInputFrame();
        ProcessWindowEvents(waitForEvents: false);
    }

    public void StopEmbedded()
    {
        if (!_embeddedStarted) return;

        _isRunning = false;
        _commandSignal.Set();
        _renderThread?.Join();
        _embeddedStarted = false;
    }

    public bool IsPaused => _isPaused;
    public void Pause() => _isPaused = true;

    public void Resume()
    {
        _justResumed = true;
        _isPaused = false;
        _commandSignal.Set();
    }
    
    private void ProcessCommands(bool enforceFrameBudget = false)
    {
        // Keep per-frame upload budget tight while actively flying/looking (1.5 ms inside an 8.33 ms 120Hz frame)
        // so background material/texture streaming never hitches the camera!
        var isMoving = _isLooking || _isCharacterDragging || System.Diagnostics.Stopwatch.GetTimestamp() < _cameraActiveUntilTs;
        var budgetSec = isMoving ? 0.0015 : 0.0035;
        var deadlineTicks = enforceFrameBudget
            ? System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * budgetSec)
            : long.MaxValue;
        var executed = 0;

        while (_commandQueue.TryDequeue(out var command))
        {
            var tOne0 = enforceFrameBudget ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            try
            {
                command();
            }
            catch (Exception ex)
            {
                Log.Error(ex.ToString());
            }

            executed++;
            if (enforceFrameBudget)
            {
                var oneMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tOne0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (oneMs > LastSlowCmdMs)
                    LastSlowCmdMs = oneMs;
                if (executed >= 1 && System.Diagnostics.Stopwatch.GetTimestamp() >= deadlineTicks)
                    break;
            }
        }
    }

    public float CurrentFps { get; private set; }
    public double LiveLow1PctFps { get; private set; }
    public double LiveP99FrameMs { get; private set; }
    public double LiveMaxFrameMs { get; private set; }
    public double LastGpuFrameMs { get; private set; }
    public double LastSceneUpdateMs { get; private set; }
    public double LastProcessCmdMs { get; private set; }
    public double LastFenceWaitMs { get; private set; }
    public double LastSwapMs { get; private set; }
    public double LastPaceWaitMs { get; private set; }
    public double LastInspectHoverMs { get; private set; }
    public double LastPostProcessMs { get; private set; }
    public double LastProfilerMs { get; private set; }
    public double LastSlowCmdMs { get; private set; }
    public double LastFrameGcPauseMs { get; private set; }
    public Action<Components.Rendering.CameraComponent, float>? PreUpdateCameraAction { get; set; }
    public int PendingCommandCount => _commandQueue.Count;
    public bool WasJustResumed => _justResumed;
    public event Action<float>? FpsUpdated;

    private readonly int[] _gpuTimerQueries = new int[4];
    private readonly bool[] _gpuTimerInFlight = new bool[4];
    private int _gpuTimerWriteIdx;
    private bool _gpuTimersReady;

    private readonly object _perfLock = new();
    private readonly List<double> _recordedFrameMs = new(512);
    private volatile bool _recordingFrames;
    private volatile bool _justResumed;
    private long _cameraActiveUntilTs;
    private Vector3 _lastCamPosCheck;
    private bool _cachedFgThisFrame;
    private readonly double[] _liveFrameMsRing = new double[240];
    private readonly double[] _liveFrameSortBuf = new double[240];
    private int _liveRingWriteIdx;
    private int _liveRingCount;
    private double _smoothedDeltaSec;

    // Advanced camera & frame pacing smoothness profiler (0 cost when GpuStatsLevel < 2)
    private double _prevRawFrameMs;
    private double _emaFrameMs;
    private double _emaJitterMs;
    private readonly long[] _stutterTicks = new long[32];
    private int _stutterWriteIdx;
    private bool _hasPrevCamSample;
    private Vector3 _prevCamSamplePos;
    private float _prevCamSampleYaw;
    private float _prevCamSamplePitch;
    private float _emaCamSpeedMps;
    private float _emaCamRotDps;
    private long _lastCamMoveTick;
    private float _lastCamStepM;
    private float _lastCamRotDeg;
    private float _peakCamJumpRatio;
    private long _peakJumpDecayTick;
    private int _lastStutterCount3s;
    private int _lastSmoothnessPct = 100;
    private int _minSmoothnessPctWindow = 100;
    private double _lastVBlankMissPct;
    private const int SmoothRingCap = 512;
    private readonly double[] _smoothRingMs = new double[SmoothRingCap];
    private readonly long[] _smoothRingTs = new long[SmoothRingCap];
    private readonly double[] _smoothSortBuf = new double[SmoothRingCap];
    private int _smoothRingWrite;
    private int _smoothRingCount;
    private int _prevSpikeGc0;
    private int _prevSpikeGc1;
    private int _prevSpikeGc2;
    private TimeSpan _prevSpikeGcPause;
    public Action<string>? FrameSpikeLogSink { get; set; }

    public void ResetSmoothnessWindow()
    {
        _minSmoothnessPctWindow = 100;
        _peakCamJumpRatio = 1.0f;
        _hasPrevCamSample = false;
        _emaCamSpeedMps = 0f;
        _emaCamRotDps = 0f;
        _lastCamMoveTick = 0;
        Array.Clear(_stutterTicks, 0, _stutterTicks.Length);
        Array.Clear(_smoothRingMs, 0, _smoothRingMs.Length);
        Array.Clear(_smoothRingTs, 0, _smoothRingTs.Length);
        _smoothRingWrite = 0;
        _smoothRingCount = 0;
        _lastVBlankMissPct = 0.0;
        _lastStutterCount3s = 0;
        _emaJitterMs = 0.0;
        _prevRawFrameMs = 0.0;
        _emaFrameMs = 0.0;
        _lastSmoothnessPct = 100;
        LastSlowCmdMs = 0.0;
        _prevSpikeGc0 = GC.CollectionCount(0);
        _prevSpikeGc1 = GC.CollectionCount(1);
        _prevSpikeGc2 = GC.CollectionCount(2);
        _prevSpikeGcPause = GC.GetTotalPauseDuration();
    }

    public (int SmoothPct, int MinSmoothPct, int Stut3s, double JitterMs, float CamJump) ReadSmoothnessWindow() =>
        (_lastSmoothnessPct, _minSmoothnessPctWindow, _lastStutterCount3s, _emaJitterMs, _peakCamJumpRatio);

    public int LastRenderedFrameSmoothness => _lastSmoothnessPct;

    private void RecordSmoothnessSample(double rawFrameMs, long nowTs)
    {
        // Never silently discard multi-second freezes while focused — clamp to 5000ms and count as severe hitch!
        if (rawFrameMs <= 0.1) return;
        var sampleMs = Math.Min(rawFrameMs, 5000.0);

        if (_emaFrameMs <= 0.01) _emaFrameMs = sampleMs;
        var fpsModeNow = _scene.RenderSettings.TargetFpsMode;
        var targetNominalMs = (fpsModeNow == 0 && DetectedMonitorHz >= 30)
            ? (1000.0 / DetectedMonitorHz)
            : (fpsModeNow == 6 ? (1000.0 / 144.0) : _emaFrameMs);
        // Realistic stutter thresholds relative to target budget (120Hz=8.33ms -> minor >11.2ms, major >15.0ms!)
        var minorHitchThresh = Math.Max(targetNominalMs * 1.35, targetNominalMs + 2.5);
        var majorStutThresh = Math.Max(targetNominalMs * 1.80, targetNominalMs + 5.5);
        var isStutter = sampleMs > majorStutThresh;
        if (isStutter)
        {
            _stutterTicks[_stutterWriteIdx] = nowTs;
            _stutterWriteIdx = (_stutterWriteIdx + 1) % _stutterTicks.Length;
        }
        _emaFrameMs = _emaFrameMs * 0.90 + Math.Min(sampleMs, 250.0) * 0.10;

        _smoothRingMs[_smoothRingWrite] = sampleMs;
        _smoothRingTs[_smoothRingWrite] = nowTs;
        _smoothRingWrite = (_smoothRingWrite + 1) % SmoothRingCap;
        if (_smoothRingCount < SmoothRingCap) _smoothRingCount++;

        if (_prevRawFrameMs > 0.01)
        {
            var jitter = Math.Abs(Math.Min(sampleMs, 250.0) - _prevRawFrameMs);
            _emaJitterMs = _emaJitterMs * 0.90 + jitter * 0.10;
        }
        _prevRawFrameMs = Math.Min(sampleMs, 250.0);

        var threeSecTicks = System.Diagnostics.Stopwatch.Frequency * 3L;
        var stutCount = 0;
        for (var i = 0; i < _stutterTicks.Length; i++)
        {
            if (_stutterTicks[i] != 0 && nowTs - _stutterTicks[i] <= threeSecTicks)
                stutCount++;
        }
        _lastStutterCount3s = stutCount;

        // Compute truthful 3-second rolling window percentiles & VBlank-miss rate (zero EMA washout!)
        var wCount = 0;
        var missCount = 0;
        var minorCount = 0;
        var missThresh = Math.Max(targetNominalMs * 1.18, targetNominalMs + 1.4);
        for (var i = 0; i < _smoothRingCount; i++)
        {
            if (_smoothRingTs[i] != 0 && nowTs - _smoothRingTs[i] <= threeSecTicks)
            {
                var ms = _smoothRingMs[i];
                _smoothSortBuf[wCount++] = ms;
                if (ms > missThresh) missCount++;
                if (ms > minorHitchThresh) minorCount++;
            }
        }
        var p50 = targetNominalMs;
        var p95 = targetNominalMs;
        var p99 = targetNominalMs;
        var missPct = 0.0;
        if (wCount >= 4)
        {
            Array.Sort(_smoothSortBuf, 0, wCount);
            p50 = _smoothSortBuf[wCount / 2];
            p95 = _smoothSortBuf[Math.Min(wCount - 1, (int)(wCount * 0.95))];
            p99 = _smoothSortBuf[Math.Min(wCount - 1, (int)(wCount * 0.99))];
            missPct = missCount * 100.0 / wCount;
        }
        _lastVBlankMissPct = missPct;

        var curGc0 = GC.CollectionCount(0);
        var curGc1 = GC.CollectionCount(1);
        var curGc2 = GC.CollectionCount(2);
        var curGcPause = GC.GetTotalPauseDuration();
        var dGc0 = curGc0 - _prevSpikeGc0;
        var dGc1 = curGc1 - _prevSpikeGc1;
        var dGc2 = curGc2 - _prevSpikeGc2;
        var dGcPauseMs = Math.Max(0.0, (curGcPause - _prevSpikeGcPause).TotalMilliseconds);
        _prevSpikeGc0 = curGc0;
        _prevSpikeGc1 = curGc1;
        _prevSpikeGc2 = curGc2;
        _prevSpikeGcPause = curGcPause;
        LastFrameGcPauseMs = dGcPauseMs;

        if (_scene.ActiveCamera is { } cam)
        {
            var p = cam.WorldPosition;
            var yaw = cam.YawDegrees;
            var pitch = cam.PitchDegrees;
            if (_hasPrevCamSample)
            {
                var moveStep = (p - _prevCamSamplePos).Length;
                var dyaw = yaw - _prevCamSampleYaw;
                while (dyaw > 180f) dyaw -= 360f;
                while (dyaw < -180f) dyaw += 360f;
                var rotStep = MathF.Abs(dyaw) + MathF.Abs(pitch - _prevCamSamplePitch);
                _lastCamStepM = moveStep;
                _lastCamRotDeg = rotStep;

                // Normalize camera motion by actual frame dt so frame-rate variations and brief mouse-count
                // pauses (0px frames at 120Hz+) never trigger false jump ratios, while true hitches/teleports always do!
                var dtSec = (float)Math.Max(rawFrameMs * 0.001, 0.0005);
                var movedNow = moveStep > 0.002f || rotStep > 0.05f;
                if (movedNow)
                {
                    var idleGapTicks = _lastCamMoveTick > 0 ? (nowTs - _lastCamMoveTick) : 0L;
                    if (idleGapTicks > System.Diagnostics.Stopwatch.Frequency / 8L)
                    {
                        _emaCamSpeedMps = 0f;
                        _emaCamRotDps = 0f;
                    }
                    _lastCamMoveTick = nowTs;

                    var speedMps = moveStep / dtSec;
                    var rotDps = rotStep / dtSec;
                    var jumpRatio = 1.0f;
                    if (_emaCamSpeedMps > 0.5f && speedMps > _emaCamSpeedMps + 3.0f)
                        jumpRatio = MathF.Max(jumpRatio, speedMps / _emaCamSpeedMps);
                    if (_emaCamRotDps > 8.0f && rotDps > _emaCamRotDps + 35.0f)
                        jumpRatio = MathF.Max(jumpRatio, rotDps / _emaCamRotDps);

                    if (jumpRatio >= _peakCamJumpRatio || nowTs - _peakJumpDecayTick > System.Diagnostics.Stopwatch.Frequency * 2L)
                    {
                        _peakCamJumpRatio = Math.Clamp(jumpRatio, 1.0f, 99.0f);
                        _peakJumpDecayTick = nowTs;
                    }
                    else
                    {
                        _peakCamJumpRatio = MathF.Max(1.0f, _peakCamJumpRatio * 0.96f);
                    }

                    if (moveStep > 0.002f)
                        _emaCamSpeedMps = _emaCamSpeedMps <= 0.1f ? speedMps : _emaCamSpeedMps * 0.85f + speedMps * 0.15f;
                    if (rotStep > 0.05f)
                        _emaCamRotDps = _emaCamRotDps <= 1.0f ? rotDps : _emaCamRotDps * 0.85f + rotDps * 0.15f;
                }
                else
                {
                    _peakCamJumpRatio = MathF.Max(1.0f, _peakCamJumpRatio * 0.96f);
                }
            }
            _prevCamSamplePos = p;
            _prevCamSampleYaw = yaw;
            _prevCamSamplePitch = pitch;
            _hasPrevCamSample = true;
        }

        // Truthful rolling 3-second pacing score: captures tail latency (P99/P50), VBlank misses, minor hitches,
        // major stutters, target-Hz deficit (so a steady 30 FPS slideshow on 120Hz never reads 100%!), and camera jumps!
        // For uncapped ultra-high-FPS frames (<4ms), floor denominator at 4ms so sub-ms OS noise at 750 FPS stays high
        // while genuine visible hitches (e.g. 2.4 -> 9.7ms or 120Hz 8.3 -> 16.6ms) still drop sharply.
        var p99Denom = (fpsModeNow == 3) ? Math.Max(p50, 4.0) : Math.Max(p50, 0.2);
        var p99Excess = p50 > 0.2 ? Math.Max(0.0, (p99 - p50) / p99Denom) : 0.0;
        var targetDeficit = (fpsModeNow == 0 && DetectedMonitorHz >= 30 && p50 > targetNominalMs * 1.15)
            ? Math.Clamp(((p50 / targetNominalMs) - 1.0) * 35.0, 0.0, 45.0)
            : 0.0;
        var minorRatePct = wCount > 0 ? (minorCount * 100.0 / wCount) : 0.0;
        var penalty = Math.Clamp(p99Excess * 38.0, 0.0, 45.0)
                    + Math.Clamp(missPct * 0.85, 0.0, 38.0)
                    + Math.Clamp(minorRatePct * 0.65, 0.0, 25.0)
                    + Math.Clamp(stutCount * 10.0, 0.0, 48.0)
                    + targetDeficit
                    + Math.Clamp((_peakCamJumpRatio - 1.35) * 14.0, 0.0, 35.0);
        _lastSmoothnessPct = (int)Math.Clamp(Math.Round(100.0 - penalty), 0.0, 100.0);
        if (_lastSmoothnessPct < _minSmoothnessPctWindow)
            _minSmoothnessPctWindow = _lastSmoothnessPct;

        if (FrameSpikeLogSink is { } sink && (isStutter || (rawFrameMs > 4.5 && _emaFrameMs > 0.5 && rawFrameMs > _emaFrameMs * 1.65)))
        {
            var ms = _scene.ActorManager.GetSystem<Systems.MeshRenderSystem>();
            sink($"SPIKE frame={rawFrameMs:0.00}ms ema={_emaFrameMs:0.00}ms gpu={LastGpuFrameMs:0.00}ms shMask={ms?.LastShadowCascadeMask ?? 0} shMs={ms?.LastShadowMs ?? 0:0.00} cull={ms?.LastCullMs ?? 0:0.00} batch={ms?.LastBatchMs ?? 0:0.00} draw={ms?.LastDrawMs ?? 0:0.00} fxaa={LastPostProcessMs:0.00} prof={LastProfilerMs:0.00} tz={ms?.LastTerrainZMs ?? 0:0.00} oz={ms?.LastOpaqueZMs ?? 0:0.00} tc={ms?.LastTerrainColorMs ?? 0:0.00} opq={ms?.LastOpaqueMdiMs ?? 0:0.00} msk={ms?.LastMaskedMdiMs ?? 0:0.00} fol={ms?.LastFoliageMs ?? 0:0.00} wat={ms?.LastWaterMs ?? 0:0.00} tr={ms?.LastTransMs ?? 0:0.00} upd={LastSceneUpdateMs:0.00} cmd={LastProcessCmdMs:0.00}(max {LastSlowCmdMs:0.00}) fnc={LastFenceWaitMs:0.00} swp={LastSwapMs:0.00} pce={LastPaceWaitMs:0.00} dGc={dGc0}/{dGc1}/{dGc2} gcp={dGcPauseMs:0.00}ms jmp={_peakCamJumpRatio:0.0}x sm={_lastSmoothnessPct}%");
        }
        LastSlowCmdMs = 0.0;
    }

    private void PushLiveFrameSample(double frameMs)
    {
        if (frameMs <= 0.1 || frameMs > 2000.0) return;
        _liveFrameMsRing[_liveRingWriteIdx] = frameMs;
        _liveRingWriteIdx = (_liveRingWriteIdx + 1) % _liveFrameMsRing.Length;
        if (_liveRingCount < _liveFrameMsRing.Length) _liveRingCount++;
    }

    private void RecomputeLiveFrameStats()
    {
        var n = _liveRingCount;
        if (n < 8)
        {
            LiveLow1PctFps = CurrentFps;
            LiveP99FrameMs = CurrentFps > 0f ? 1000.0 / CurrentFps : 0.0;
            LiveMaxFrameMs = LiveP99FrameMs;
            return;
        }
        Array.Copy(_liveFrameMsRing, _liveFrameSortBuf, n);
        Array.Sort(_liveFrameSortBuf, 0, n);
        var worstCount = Math.Max(1, (int)Math.Ceiling(n * 0.01));
        double worstSum = 0.0;
        for (var i = n - worstCount; i < n; i++) worstSum += _liveFrameSortBuf[i];
        var onePctMs = worstSum / worstCount;
        LiveLow1PctFps = 1000.0 / Math.Max(onePctMs, 0.01);
        LiveP99FrameMs = _liveFrameSortBuf[Math.Clamp((int)(n * 0.99), 0, n - 1)];
        LiveMaxFrameMs = _liveFrameSortBuf[n - 1];
    }

    public void StartFrameTimeRecording()
    {
        lock (_perfLock)
        {
            _recordedFrameMs.Clear();
            _recordingFrames = true;
        }
    }

    public (int Frames, double AvgFps, double OnePercentLowFps, double P95Ms, double MaxMs) StopFrameTimeRecording()
    {
        double[] samples;
        lock (_perfLock)
        {
            _recordingFrames = false;
            samples = _recordedFrameMs.ToArray();
            _recordedFrameMs.Clear();
        }
        if (samples.Length == 0)
            return (0, 0, 0, 0, 0);

        Array.Sort(samples);
        var avgMs = samples.Average();
        var worstCount = Math.Max(1, (int)Math.Ceiling(samples.Length * 0.01));
        double worstSum = 0;
        for (var i = samples.Length - worstCount; i < samples.Length; i++)
            worstSum += samples[i];
        var onePctMs = worstSum / worstCount;
        var p95Ms = samples[Math.Clamp((int)(samples.Length * 0.95), 0, samples.Length - 1)];
        var maxMs = samples[^1];
        return (samples.Length, 1000.0 / Math.Max(avgMs, 0.01), 1000.0 / Math.Max(onePctMs, 0.01), p95Ms, maxMs);
    }

    private void RenderLoop()
    {
        MakeCurrent();

        var timerRaised = false;
        var highResPacingTimer = IntPtr.Zero;
        if (OperatingSystem.IsWindows())
        {
            try { timerRaised = TimeBeginPeriod(1) == 0; } catch { }
            try { highResPacingTimer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CreateWaitableTimerHighResolution, TimerAllAccess); } catch { }
            _rawMouse = Core.RawMouseInput.TryCreate();
        }

        _isRunning = true;
        DetectedMonitorHz = DetectMonitorRefreshRateHz();

        // Keep WGL swap interval OFF on Windows embedded WS_CHILD windows (where NVIDIA ignores wglSwapIntervalEXT(-1/1)
        // or causes double-wait stalls) and drive presentation with Render -> GL.Flush -> Phase-Lock -> SwapBuffers().
        var activeVSync = OperatingSystem.IsWindows() ? VSyncMode.Off : VSyncMode.On;
        VSync = activeVSync;

        GL.Enable(EnableCap.Blend);
        GL.Enable(EnableCap.CullFace);
        GL.Enable(EnableCap.DepthTest);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

        IsVisible = true;
        
        var freq = (double)System.Diagnostics.Stopwatch.Frequency;
        var freqInv = 1.0 / freq;
        var prevAfterSwapTs = System.Diagnostics.Stopwatch.GetTimestamp();
        var fpsWindowStart = prevAfterSwapTs;
        var lastPoseEmitTs = prevAfterSwapTs;
        var fpsFrames = 0;
        var lastPacedMode = -1;
        long nextFrameDeadlineTicks = 0;
        var fenceRing = new OpenTK.Graphics.GLSync?[3];
        var fenceWriteIdx = 0;
        var nextDeltaSec = 1.0 / Math.Clamp(DetectedMonitorHz, 30, 500);

        try
        {
            while (_isRunning)
            {
                var minimizedPaused = _scene.RenderSettings.PauseWhenMinimized && _scene.RenderSettings.IsWindowMinimized;
                if (_isPaused || minimizedPaused)
                {
                    // Unregister RIDEV_INPUTSINK and drain queued WM_INPUT handles whenever paused/minimized
                    // so high-polling mice never accumulate HRAWINPUT USER handles during long loads.
                    _rawMouse?.SetEnabled(false);
                    for (var fi = 0; fi < fenceRing.Length; fi++)
                    {
                        if (fenceRing[fi] is { } pausedFence)
                        {
                            GL.DeleteSync(pausedFence);
                            fenceRing[fi] = null;
                        }
                    }
                    _commandSignal.Reset();
                    ProcessCommands(enforceFrameBudget: false);
                    if (minimizedPaused && CurrentFps != 0f)
                    {
                        CurrentFps = 0f;
                        FpsUpdated?.Invoke(0f);
                    }
                    if (_commandQueue.IsEmpty && (_isPaused || (_scene.RenderSettings.PauseWhenMinimized && _scene.RenderSettings.IsWindowMinimized)) && _isRunning)
                        _commandSignal.Wait(minimizedPaused ? 50 : 25);
                    prevAfterSwapTs = System.Diagnostics.Stopwatch.GetTimestamp();
                    fpsWindowStart = prevAfterSwapTs;
                    fpsFrames = 0;
                    nextFrameDeadlineTicks = 0;
                    _smoothedDeltaSec = 0.0;
                    continue;
                }

                // TargetFpsMode:
                // 0 = Native Monitor VSync (DWM fractional qpcVBlank phase-lock BEFORE SwapBuffers)
                // 1 = 120 FPS, 2 = 240 FPS, 3 = Unlimited (max GPU, 2-frame fence caps queue depth!), 4 = 60, 5 = 30, 6 = 144
                var fpsMode = _scene.RenderSettings.TargetFpsMode;
                var desiredVSync = (!OperatingSystem.IsWindows() && fpsMode == 0) ? VSyncMode.On : VSyncMode.Off;
                if (activeVSync != desiredVSync)
                {
                    activeVSync = desiredVSync;
                    VSync = activeVSync;
                }

                if (fpsMode != lastPacedMode)
                {
                    lastPacedMode = fpsMode;
                    nextFrameDeadlineTicks = 0;
                    _smoothedDeltaSec = 0.0;
                }

                var nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_justResumed)
                {
                    _justResumed = false;
                    prevAfterSwapTs = nowTs;
                    fpsWindowStart = nowTs;
                    fpsFrames = 0;
                    nextFrameDeadlineTicks = 0;
                    _smoothedDeltaSec = 0.0;
                }
                var deltaTime = (float)Math.Clamp(nextDeltaSec, 0.0005, 0.05);
                _cachedFgThisFrame = !OperatingSystem.IsWindows() || IsViewportWindowForeground() || _scene.RenderSettings.IsWindowFocused;

                // 3-frame async fence ring (triple-buffered CPU/GPU/DWM overlap in ALL modes, incl. uncapped mode 3):
                // Full uncapped throughput with zero pipeline bubbles, while still capping max queued frames <=3
                // so close-ups and HLOD transitions never pile up unbounded driver lag!
                var tFence0 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (fenceRing[fenceWriteIdx] is { } waitFence)
                {
                    GL.ClientWaitSync(waitFence, SyncObjectMask.SyncFlushCommandsBit, 25_000_000UL);
                    GL.DeleteSync(waitFence);
                    fenceRing[fenceWriteIdx] = null;
                }
                var tCmd0 = System.Diagnostics.Stopwatch.GetTimestamp();
                LastFenceWaitMs = (tCmd0 - tFence0) * freqInv * 1000.0;

                ProcessCommands(enforceFrameBudget: true);
                var tUpd0 = System.Diagnostics.Stopwatch.GetTimestamp();
                LastProcessCmdMs = (tCmd0 != 0 ? (tUpd0 - tCmd0) : 0) * freqInv * 1000.0;
                Update(deltaTime);
                LastSceneUpdateMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tUpd0) * freqInv * 1000.0;
                Render(swapBuffers: false);

                var isForeground = _cachedFgThisFrame;
                var bgThrottled = _scene.RenderSettings.LimitBackgroundFps
                    && !isForeground
                    && !_isLooking
                    && !_recordingFrames;

                // Kick the GPU immediately BEFORE sleeping ONLY in paced modes so Frame N renders in parallel
                // while CPU waits for the exact swap slot (uncapped mode 3 calls SwapBuffers immediately, no redundant flush!).
                if (bgThrottled || fpsMode != 3)
                    GL.Flush();

                // Phase-lock RIGHT BEFORE SwapBuffers() so light frames (Textures=OFF, 0.5 ms),
                // heavy frames (Textures+Terrain=ON, 3.5 ms), close-ups, and CSM shadow rebuilds (+2 ms)
                // ALL hit the EXACT SAME safe hardware VBlank slot (never drifting onto DWM's compose edge!).
                var tPace0 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (bgThrottled)
                {
                    var targetTicks = (long)(freq / 15.0);
                    PaceToDeadlineBeforeSwap(targetTicks, freqInv, ref nextFrameDeadlineTicks, highResPacingTimer);
                }
                else if (fpsMode == 0 && OperatingSystem.IsWindows())
                {
                    PollDwmTimingInfo(tPace0);
                    if (_dwmQpcRefreshPeriod > 0 && _dwmQpcVBlank > 0)
                    {
                        var leadTicks = Math.Min((long)(freq * 0.0035), (_dwmQpcRefreshPeriod * 42) / 100);
                        PaceBeforeSwapToVBlank(_dwmQpcVBlank, _dwmQpcRefreshPeriod, leadTicks, freqInv, ref nextFrameDeadlineTicks, highResPacingTimer);
                    }
                    else
                    {
                        var targetTicks = (long)(freq / Math.Clamp(DetectedMonitorHz, 30, 500));
                        PaceToDeadlineBeforeSwap(targetTicks, freqInv, ref nextFrameDeadlineTicks, highResPacingTimer);
                    }
                }
                else if (fpsMode is 1 or 2 or 4 or 5 or 6)
                {
                    var targetHz = fpsMode switch
                    {
                        1 => 120.0,
                        2 => 240.0,
                        5 => 30.0,
                        6 => 144.0,
                        _ => 60.0
                    };
                    var targetTicks = (long)(freq / targetHz);
                    PaceToDeadlineBeforeSwap(targetTicks, freqInv, ref nextFrameDeadlineTicks, highResPacingTimer);
                }
                LastPaceWaitMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tPace0) * freqInv * 1000.0;

                var tSwap0 = System.Diagnostics.Stopwatch.GetTimestamp();
                SwapBuffers();
                var afterSwapTs = System.Diagnostics.Stopwatch.GetTimestamp();
                LastSwapMs = (afterSwapTs - tSwap0) * freqInv * 1000.0;

                // Insert GPU completion fence into current ring slot (all modes -> bounds queue depth <=2 frames).
                if (fenceRing[fenceWriteIdx] is { } oldFence)
                    GL.DeleteSync(oldFence);
                fenceRing[fenceWriteIdx] = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, SyncBehaviorFlags.None);
                fenceWriteIdx = (fenceWriteIdx + 1) % fenceRing.Length;

                // Measure REAL SwapBuffers() presentation interval (never deceptive CPU loop-start time!).
                var swapIntervalSec = (afterSwapTs - prevAfterSwapTs) * freqInv;
                prevAfterSwapTs = afterSwapTs;
                if (_dwmQpcRefreshPeriod > 0 && _dwmQpcVBlank > 0)
                {
                    var rem = (afterSwapTs - _dwmQpcVBlank) % _dwmQpcRefreshPeriod;
                    if (rem < 0) rem += _dwmQpcRefreshPeriod;
                    _lastSwapPhaseMs = rem * freqInv * 1000.0;
                }

                var clampedSec = Math.Clamp(swapIntervalSec, 0.0005, 0.05);
                if (fpsMode == 3)
                {
                    nextDeltaSec = clampedSec;
                    _smoothedDeltaSec = clampedSec;
                }
                else
                {
                    _smoothedDeltaSec = _smoothedDeltaSec <= 0.0 ? clampedSec : (_smoothedDeltaSec * 0.15 + clampedSec * 0.85);
                    nextDeltaSec = _smoothedDeltaSec;
                }

                var bgFrame = _scene.RenderSettings.LimitBackgroundFps && !_cachedFgThisFrame && !_isLooking;
                if (!bgFrame && swapIntervalSec > 0.0001)
                {
                    PushLiveFrameSample(Math.Min(swapIntervalSec * 1000.0, 5000.0));
                    if (_scene.RenderSettings.GpuStatsLevel >= 1)
                        RecordSmoothnessSample(swapIntervalSec * 1000.0, afterSwapTs);
                }

                if (_recordingFrames && swapIntervalSec > 0.0001 && swapIntervalSec < 1.0)
                {
                    lock (_perfLock)
                    {
                        if (_recordingFrames)
                            _recordedFrameMs.Add(swapIntervalSec * 1000.0);
                    }
                }

                fpsFrames++;
                var fpsElapsed = (afterSwapTs - fpsWindowStart) * freqInv;
                if (fpsElapsed >= 0.50)
                {
                    CurrentFps = (float)(fpsFrames / fpsElapsed);
                    RecomputeLiveFrameStats();
                    FpsUpdated?.Invoke(CurrentFps);
                    fpsWindowStart = afterSwapTs;
                    fpsFrames = 0;
                }

                // Throttle pose HUD updates to 4 Hz (0.25s) so Avalonia WinUIComposition never fights DWM presentation during flight!
                if ((afterSwapTs - lastPoseEmitTs) * freqInv >= 0.25 && _scene.ActiveCamera is { } camForPose)
                {
                    lastPoseEmitTs = afterSwapTs;
                    CameraPoseUpdated?.Invoke(camForPose.WorldPosition, camForPose.YawDegrees, camForPose.PitchDegrees, camForPose.RollDegrees);
                }
            }
        }
        finally
        {
            for (var fi = 0; fi < fenceRing.Length; fi++)
            {
                if (fenceRing[fi] is { } cleanupFence)
                {
                    GL.DeleteSync(cleanupFence);
                    fenceRing[fi] = null;
                }
            }
            if (_gpuTimersReady)
            {
                GL.DeleteQueries(_gpuTimerQueries.Length, _gpuTimerQueries);
                _gpuTimersReady = false;
                Array.Clear(_gpuTimerInFlight, 0, _gpuTimerInFlight.Length);
                _gpuTimerWriteIdx = 0;
            }
            GpuProfiler.Destroy();
            Scene.ActiveSceneFramebuffer = null;
            _sceneFbo.Destroy();
            Scene.DestroyBakedRvt();
            AtmosphereUbo.Destroy();
            _scene.Destroy();
            _scene.ActorManager.GetSystem<Systems.MeshRenderSystem>()?.ReleaseMemory();
            Cache.BindlessTextureManager.ResetMaterials();
            Cache.MaterialCache.Clear();
            Materials.Ue5MaterialAnalyzer.ClearCache();
            Cache.StaticMeshGeometryCache.Clear();
            Cache.TextureCache.Clear();
            Renderers.StaticMeshRenderer.ResetSharedDefaultMaterial();
            Materials.Material.ResetDefaultTextures();
            Data.Textures.Texture.ResetUnitBindCache();
            Data.Programs.ShaderProgram.ClearCache();
            Context.MakeNoneCurrent();
            if (_rawMouse is not null)
            {
                _rawMouse.Dispose();
                _rawMouse = null;
            }
            if (highResPacingTimer != IntPtr.Zero)
            {
                try { CloseHandle(highResPacingTimer); } catch { }
                highResPacingTimer = IntPtr.Zero;
            }
            if (timerRaised)
            {
                try { TimeEndPeriod(1); } catch { }
            }
        }
    }

    private static void WaitUntilTicks(long target, double freqInv, IntPtr highResTimer)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var remainingSec = (target - now) * freqInv;
        if (remainingSec <= 0.0) return;

        if (remainingSec > 0.0012)
        {
            if (highResTimer != IntPtr.Zero)
            {
                var sleepSec = remainingSec - 0.0008;
                if (sleepSec > 0.0004)
                {
                    var dueTime100ns = -(long)(sleepSec * 10_000_000.0);
                    if (SetWaitableTimer(highResTimer, ref dueTime100ns, 0, IntPtr.Zero, IntPtr.Zero, false))
                        WaitForSingleObject(highResTimer, 100);
                }
            }
            else
            {
                var sleepMs = (int)((remainingSec - 0.0007) * 1000.0);
                if (sleepMs >= 1)
                    Thread.Sleep(sleepMs);
            }
        }
        while (System.Diagnostics.Stopwatch.GetTimestamp() < target)
        {
            Thread.SpinWait(32);
        }
    }

    private static void PaceBeforeSwapToVBlank(long anchorVBlank, long periodTicks, long leadTicks, double freqInv, ref long nextDeadlineTicks, IntPtr highResTimer)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var basePhase = anchorVBlank - leadTicks;
        // Anchor cleanly at `now` if we fell behind by > 0.5 period (e.g. GC pause or cold shadow pass)
        // so the next 2-3 frames never fire back-to-back catch-up bursts above monitor Hz!
        var minTarget = (nextDeadlineTicks == 0 || now > nextDeadlineTicks + (periodTicks / 2))
            ? now
            : nextDeadlineTicks + (periodTicks * 3) / 4;
        long target;
        if (minTarget <= basePhase)
        {
            var stepsBack = (basePhase - minTarget) / periodTicks;
            target = basePhase - stepsBack * periodTicks;
        }
        else
        {
            var stepsFwd = ((minTarget - basePhase) + periodTicks - 1) / periodTicks;
            target = basePhase + stepsFwd * periodTicks;
        }
        if (target - now > periodTicks * 2)
            target = now;
        nextDeadlineTicks = target;
        if (target > now)
            WaitUntilTicks(target, freqInv, highResTimer);
    }

    private static void PaceToDeadlineBeforeSwap(long targetTicks, double freqInv, ref long nextDeadlineTicks, IntPtr highResTimer)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (nextDeadlineTicks == 0 || now > nextDeadlineTicks + targetTicks)
            nextDeadlineTicks = now + targetTicks;
        else
            nextDeadlineTicks += targetTicks;

        if (nextDeadlineTicks > now)
            WaitUntilTicks(nextDeadlineTicks, freqInv, highResTimer);
    }

    public IntPtr OwnedOverlayHwnd { get; set; }

    private unsafe bool IsViewportWindowForeground()
    {
        if (!OperatingSystem.IsWindows() || WindowPtr == null) return false;
        if (_isLooking || IsFocused) return true;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        // Treat owned transparent Lobby UI overlay HWND as foreground so interacting with UI never drops to 15 FPS!
        var overlay = OwnedOverlayHwnd;
        if (overlay != IntPtr.Zero && (fg == overlay || GetAncestor(fg, 2 /* GA_ROOT */) == overlay))
            return true;
        var child = GLFW.GetWin32Window(WindowPtr);
        if (child == IntPtr.Zero) return false;
        // Never cache GA_ROOT because Avalonia NativeControlHost reparents the GLFW child HWND after creation!
        var root = GetAncestor(child, 2 /* GA_ROOT */);
        return fg == child || (root != IntPtr.Zero && fg == root);
    }

    private void Update(float deltaTime)
    {
        if (_scene.ActiveCamera is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                var leftHeld = IsKeyPressedWin32(0x01 /* VK_LBUTTON */);
                var rightHeld = IsKeyPressedWin32(0x02 /* VK_RBUTTON */);
                if (_isCharacterDragging && _scene.RenderSettings.CharacterDragMode && leftHeld && !rightHeld && IsViewportWindowForeground())
                {
                    _rawMouse?.SetEnabled(false);
                    if (GetCursorPos(out var dragPt))
                    {
                        var dx = dragPt.X - _lastDragCursorX;
                        var dy = dragPt.Y - _lastDragCursorY;
                        _lastDragCursorX = dragPt.X;
                        _lastDragCursorY = dragPt.Y;
                        if (dx != 0 || dy != 0)
                        {
                            var shiftHeld = IsKeyPressedWin32(0x10 /* VK_SHIFT */);
                            if (shiftHeld)
                            {
                                CharacterDragged?.Invoke(Vector3.Zero, dx * 0.45f);
                            }
                            else
                            {
                                var cam = _scene.ActiveCamera;
                                var camRight = cam.Right;
                                var camUp = cam.Up;
                                var scale = Math.Clamp(cam.WorldPosition.Length, 1.5f, 15f) * 0.0022f;
                                var worldDelta = (camRight * dx - camUp * dy) * scale;
                                CharacterDragged?.Invoke(worldDelta, 0f);
                            }
                        }
                    }
                }
                else
                {
                    _isCharacterDragging = false;
                    var buttonHeld = leftHeld || rightHeld;
                    var wantsLook = _mouseButtonStartedInViewport && buttonHeld && IsViewportWindowForeground();
                    var useRaw = wantsLook && _rawMouse is { IsActive: true } && _rawMouse.SetEnabled(true);
                    if (wantsLook)
                    {
                        var rawDx = 0;
                        var rawDy = 0;
                        if (useRaw)
                            _rawMouse!.PumpAndConsume(out rawDx, out rawDy);

                        if (useRaw)
                        {
                            if (!_isLooking)
                            {
                                _isLooking = true;
                                _rawMouse!.ClearDelta();
                                if (GetCursorPos(out var lockPt))
                                {
                                    _lockCursorX = lockPt.X;
                                    _lockCursorY = lockPt.Y;
                                }
                            }
                            else
                            {
                                if (rawDx != 0 || rawDy != 0)
                                    _scene.ActiveCamera.UpdateDirection(rawDx, rawDy);
                                // Softly keep the hidden pointer inside the viewport without racing every packet!
                                if (GetCursorPos(out var curPt)
                                    && (Math.Abs(curPt.X - _lockCursorX) > 40 || Math.Abs(curPt.Y - _lockCursorY) > 40))
                                    SetCursorPos(_lockCursorX, _lockCursorY);
                            }
                        }
                        else if (GetCursorPos(out var pt))
                        {
                            if (!_isLooking)
                            {
                                _lockCursorX = pt.X;
                                _lockCursorY = pt.Y;
                                _isLooking = true;
                            }
                            else
                            {
                                var dx = pt.X - _lockCursorX;
                                var dy = pt.Y - _lockCursorY;
                                if (dx != 0 || dy != 0)
                                {
                                    SetCursorPos(_lockCursorX, _lockCursorY);
                                    _scene.ActiveCamera.UpdateDirection(dx, dy);
                                }
                            }
                        }
                    }
                    else
                    {
                        _rawMouse?.SetEnabled(false);
                        if (_isLooking)
                        {
                            _isLooking = false;
                            _mouseButtonStartedInViewport = false;
                        }
                    }
                }
            }
            else
            {
                float stepLookX = 0f, stepLookY = 0f;
                lock (_lookLock)
                {
                    stepLookX = _pendingLookDeltaX;
                    stepLookY = _pendingLookDeltaY;
                    _pendingLookDeltaX = 0f;
                    _pendingLookDeltaY = 0f;
                }
                if (stepLookX != 0f || stepLookY != 0f)
                {
                    _scene.ActiveCamera.UpdateDirection(stepLookX, stepLookY);
                }
            }
        }

        _scene.Update(deltaTime);

        if (_scene.ActiveCamera is not null)
        {
            PreUpdateCameraAction?.Invoke(_scene.ActiveCamera, deltaTime);
            if (!_scene.RenderSettings.IsLobbyUiVisible)
            {
                if (OperatingSystem.IsWindows())
                {
                    if (_cachedFgThisFrame)
                    {
                        _scene.ActiveCamera.UpdateMovement(
                            w: IsKeyPressedWin32(0x57) || KeyboardState.IsKeyDown(Keys.W),
                            s: IsKeyPressedWin32(0x53) || KeyboardState.IsKeyDown(Keys.S),
                            a: IsKeyPressedWin32(0x41) || KeyboardState.IsKeyDown(Keys.A),
                            d: IsKeyPressedWin32(0x44) || KeyboardState.IsKeyDown(Keys.D),
                            e: IsKeyPressedWin32(0x45) || KeyboardState.IsKeyDown(Keys.E),
                            q: IsKeyPressedWin32(0x51) || KeyboardState.IsKeyDown(Keys.Q),
                            shift: IsKeyPressedWin32(0x10) || KeyboardState.IsKeyDown(Keys.LeftShift) || KeyboardState.IsKeyDown(Keys.RightShift),
                            ctrl: IsKeyPressedWin32(0x11) || KeyboardState.IsKeyDown(Keys.LeftControl) || KeyboardState.IsKeyDown(Keys.RightControl),
                            deltaTime: deltaTime);
                    }
                }
                else
                {
                    _scene.ActiveCamera.UpdateMovement(KeyboardState, deltaTime);
                }
            }
            var curCamPos = _scene.ActiveCamera.WorldPosition;
            if ((curCamPos - _lastCamPosCheck).LengthSquared > 0.01f)
            {
                _lastCamPosCheck = curCamPos;
                _cameraActiveUntilTs = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.25);
            }
        }
        
        if (_sizeChanged)
        {
            GL.Viewport(0, 0, _width, _height);
            _sizeChanged = false;
        }
    }
    
    private void Render(bool swapBuffers = true)
    {
        if (!_gpuTimersReady)
        {
            GL.GenQueries(_gpuTimerQueries.Length, _gpuTimerQueries);
            _gpuTimersReady = true;
        }

        // Drain any completed GPU timer queries non-blocking (4-slot ring avoids overwriting in-flight queries at 1000+ FPS!)
        for (var qi = 0; qi < _gpuTimerQueries.Length; qi++)
        {
            var idx = (_gpuTimerWriteIdx + qi) % _gpuTimerQueries.Length;
            if (!_gpuTimerInFlight[idx]) continue;
            GL.GetQueryObjecti(_gpuTimerQueries[idx], QueryObjectParameterName.QueryResultAvailable, out var avail);
            if (avail == 0) continue;
            GL.GetQueryObjectui64(_gpuTimerQueries[idx], QueryObjectParameterName.QueryResult, out var ns);
            _gpuTimerInFlight[idx] = false;
            var ms = ns * 1e-6;
            if (ms > 0.0 && ms < 1000.0)
                LastGpuFrameMs = LastGpuFrameMs <= 0.001 ? ms : (LastGpuFrameMs * 0.80 + ms * 0.20);
        }

        var bg = _scene.RenderSettings.ViewMode == ERenderViewMode.Overdraw
            ? Vector3.Zero
            : _scene.RenderSettings.BackgroundColor;
        var w = Math.Max(1, _width > 0 ? _width : ClientSize.X);
        var h = Math.Max(1, _height > 0 ? _height : ClientSize.Y);

        var tInsp0 = _scene.RenderSettings.ShowGpuStats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        UpdateInspectHoverOnRenderThread(w, h);
        if (tInsp0 != 0L)
            LastInspectHoverMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tInsp0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        var activeQuerySlot = -1;
        if (!_gpuTimerInFlight[_gpuTimerWriteIdx])
        {
            activeQuerySlot = _gpuTimerWriteIdx;
            GL.BeginQuery(QueryTarget.TimeElapsed, _gpuTimerQueries[activeQuerySlot]);
        }

        var showGpuStats = _scene.RenderSettings.ShowGpuStats;
        GpuProfiler.BeginFrame(showGpuStats);

        var usingOffscreen = _sceneFbo.BeginScenePass(bg, w, h);
        Scene.ActiveSceneFramebuffer = usingOffscreen ? _sceneFbo : null;

        _scene.Render();

        if (usingOffscreen)
        {
            var tFx0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _sceneFbo.EndScenePassWithFxaa(w, h);
            LastPostProcessMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tFx0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }
        else
        {
            LastPostProcessMs = 0.0;
        }

        if (showGpuStats)
        {
            var tPr0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var ms = _scene.ActorManager.GetSystem<Systems.MeshRenderSystem>();
            var rs = _scene.RenderSettings;
            var profLevel = rs.GpuStatsLevel > 0 ? rs.GpuStatsLevel : 1;
            var wsMb = (int)(Environment.WorkingSet / (1024L * 1024L));
            var flags = profLevel >= 2
                ? $"Tex={(rs.UseTextures ? "ON" : "OFF")} Shd={(rs.EnableShadows ? "ON" : "OFF")} AO={(rs.EnableAmbientOcclusion ? "ON" : "OFF")}({(rs.EnableFoliageAmbientOcclusion ? "T" : "-")}{(rs.EnableGrassAmbientOcclusion ? "G" : "-")}{(rs.EnableCropAmbientOcclusion ? "C" : "-")}) Cel={(rs.EnableCelShading ? "ON" : "OFF")} WPO={(rs.EnableFoliageWpo ? "G" : "-")}{(rs.EnableTreeWpo ? "T" : "-")} SSR={(rs.EnableWaterSsr ? "ON" : "OFF")} Post={(rs.EnablePostProcess ? "ON" : "OFF")}"
                : string.Empty;
            GpuProfiler.EndFrame(new FrameProfilerSnapshot
            {
                ProfilerLevel = profLevel,
                Fps = CurrentFps,
                Low1PctFps = LiveLow1PctFps,
                P99FrameMs = LiveP99FrameMs,
                MaxFrameMs = LiveMaxFrameMs,
                TotalFrameGpuMs = LastGpuFrameMs,
                SceneUpdateMs = LastSceneUpdateMs,
                ProcessCmdMs = LastProcessCmdMs,
                CmdQueueDepth = PendingCommandCount,
                FenceWaitMs = LastFenceWaitMs,
                SwapMs = LastSwapMs,
                PaceWaitMs = LastPaceWaitMs,
                InspectHoverMs = LastInspectHoverMs,
                CullMs = ms?.LastCullMs ?? 0.0,
                BatchMs = ms?.LastBatchMs ?? 0.0,
                DrawCpuMs = ms?.LastDrawMs ?? 0.0,
                TerrainZCpuMs = ms?.LastTerrainZMs ?? 0.0,
                OpaqueZCpuMs = ms?.LastOpaqueZMs ?? 0.0,
                TerrainColorCpuMs = ms?.LastTerrainColorMs ?? 0.0,
                OpaqueMdiCpuMs = ms?.LastOpaqueMdiMs ?? 0.0,
                MaskedMdiCpuMs = ms?.LastMaskedMdiMs ?? 0.0,
                FoliageCpuMs = ms?.LastFoliageMs ?? 0.0,
                WaterCpuMs = ms?.LastWaterMs ?? 0.0,
                TransCpuMs = ms?.LastTransMs ?? 0.0,
                ShadowCpuMs = ms?.LastShadowMs ?? 0.0,
                TotalDrawCalls = ms?.LastTotalDrawCalls ?? 0,
                ZPrepassDrawCalls = ms?.LastZPrepassDrawCalls ?? 0,
                ShadowDrawCalls = ms?.LastShadowDrawCalls ?? 0,
                TerrainTileDraws = ms?.LastTerrainTileDraws ?? 0,
                FoliageDrawCalls = ms?.LastFoliageDrawCalls ?? 0,
                ScatterDrawCalls = ms?.LastScatterDrawCalls ?? 0,
                VisibleFoliageTiles = ms?.LastVisibleFoliageTiles ?? 0,
                WaterDrawCalls = ms?.LastWaterDrawCalls ?? 0,
                WaterBodiesVisible = ms?.LastWaterBodiesVisible ?? 0,
                WaterStaticVisible = ms?.LastWaterStaticVisible ?? 0,
                TranslucentDrawCalls = ms?.LastTranslucentDrawCalls ?? 0,
                VfxDrawCalls = ms?.LastVfxDrawCalls ?? 0,
                ObjectsVisible = ms?.LastObjectsOnScreen ?? 0,
                ObjectsTotal = ms?.TotalMeshEntryCount ?? 0,
                SwOccludedCount = ms?.LastSoftwareOccludedCount ?? 0,
                SmallCulledCount = ms?.LastSmallCulledCount ?? 0,
                HiZCulledInstances = ms?.LastHiZCulledInstances ?? 0,
                HiZFrustumCulledInstances = ms?.LastHiZFrustumCulledInstances ?? 0,
                HiZCulledTris = ms?.LastHiZCulledTris ?? 0,
                TotalSceneTris = ms?.TotalSceneTriangles ?? 0,
                RenderedTris = ms?.LastRenderedTriangles ?? 0,
                CulledTris = ms?.LastCulledTriangles ?? 0,
                TerrainTris = ms?.LastTerrainTriangles ?? 0,
                FoliageTris = ms?.LastFoliageTriangles ?? 0,
                WaterTris = ms?.LastWaterTriangles ?? 0,
                TranslucentTris = ms?.LastTranslucentTriangles ?? 0,
                ViewModeName = rs.ViewMode.ToString(),
                RenderPath = ms?.LastRenderPath ?? "Legacy",
                CullerEngine = Systems.MeshRenderSystem.CullerEngine,
                FeatureFlags = flags,
                TargetFpsMode = rs.TargetFpsMode,
                DetectedMonitorHz = DetectedMonitorHz,
                ViewportWidth = w,
                ViewportHeight = h,
                TextureMipMode = rs.TextureMipMode,
                WorkingSetMb = wsMb,
                PrivateCommitMb = GpuProfiler.LastPrivateCommitMb,
                SysRamUsedGb = GpuProfiler.LastSysRamUsedGb,
                SysRamTotalGb = GpuProfiler.LastSysRamTotalGb,
                StatsPollMs = GpuProfiler.LastStatsPollMs,
                UiApplyMs = GpuProfiler.LastUiApplyMs,
                OverlaySyncMs = GpuProfiler.LastOverlaySyncMs,
                FrameJitterMs = _emaJitterMs,
                StutterCount3s = _lastStutterCount3s,
                CamStepM = _lastCamStepM,
                CamRotStepDeg = _lastCamRotDeg,
                CamJumpRatio = _peakCamJumpRatio,
                SmoothnessPct = _lastSmoothnessPct,
                SmoothnessMinPct = _minSmoothnessPctWindow,
                VBlankMissPct = _lastVBlankMissPct,
                DwmMissed3s = _dwmMissed3s,
                ActualRefreshHz = _actualRefreshHz,
                SwapPhaseMs = _lastSwapPhaseMs
            });
            LastProfilerMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tPr0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }
        else
        {
            LastProfilerMs = 0.0;
        }

        if (activeQuerySlot >= 0)
        {
            GL.EndQuery(QueryTarget.TimeElapsed);
            _gpuTimerInFlight[activeQuerySlot] = true;
            _gpuTimerWriteIdx = (activeQuerySlot + 1) % _gpuTimerQueries.Length;
        }

        if (swapBuffers)
        {
            var tSwap0 = System.Diagnostics.Stopwatch.GetTimestamp();
            SwapBuffers();
            LastSwapMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tSwap0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }
    }
    
    protected override void OnLoad()
    {
        Context.MakeNoneCurrent();

        _renderThread = new Thread(RenderLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "RenderingX"
        };
        _renderThread.Start();
    }

    protected override void OnUnload()
    {
        _isRunning = false;
        _renderThread?.Join();
        Dispose();
    }

    private bool _wasObjectInspectMode;
    private float _lastHoverPickX = -1f;
    private float _lastHoverPickY = -1f;
    private long _lastHoverPickTicks;
    private string? _lastHoverInspectInfo;

    private unsafe void UpdateInspectHoverOnRenderThread(int viewportW, int viewportH)
    {
        var inspectOn = _scene.RenderSettings.ObjectInspectMode;
        var meshSys = _scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        if (!inspectOn)
        {
            if (_wasObjectInspectMode)
            {
                _wasObjectInspectMode = false;
                _lastHoverInspectInfo = null;
                meshSys?.ClearInspectSelection();
                ObjectInspected?.Invoke(null);
            }
            return;
        }
        _wasObjectInspectMode = true;

        var cam = _scene.ActiveCamera;
        if (cam is null || meshSys is null || _isLooking || _isCharacterDragging
            || System.Diagnostics.Stopwatch.GetTimestamp() < _cameraActiveUntilTs)
            return;

        float mx, my;
        if (WindowPtr != null)
        {
            GLFW.GetCursorPos(WindowPtr, out var cx, out var cy);
            mx = (float)cx;
            my = (float)cy;
        }
        else
        {
            mx = MousePosition.X;
            my = MousePosition.Y;
        }

        if (mx < 0f || my < 0f || mx >= viewportW || my >= viewportH)
        {
            if (meshSys.HoveredInspectEntryIndex >= 0)
                meshSys.ClearInspectHover();
            return;
        }

        var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        var elapsedMs = (nowTicks - _lastHoverPickTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var movedSq = (mx - _lastHoverPickX) * (mx - _lastHoverPickX) + (my - _lastHoverPickY) * (my - _lastHoverPickY);
        if (movedSq < 9.0f || elapsedMs < 100.0)
            return;

        _lastHoverPickX = mx;
        _lastHoverPickY = my;
        _lastHoverPickTicks = nowTicks;

        var hoverInfo = meshSys.UpdateHoverAtPixel(cam, mx, my, viewportW, viewportH);
        if (meshSys.SelectedInspectEntryIndex < 0 && !string.Equals(hoverInfo, _lastHoverInspectInfo, StringComparison.Ordinal))
        {
            _lastHoverInspectInfo = hoverInfo;
            ObjectInspected?.Invoke(hoverInfo);
        }
    }

    private void TryInspectObjectAtMouse()
    {
        double gx = MousePosition.X, gy = MousePosition.Y;
        unsafe
        {
            if (WindowPtr != null)
                GLFW.GetCursorPos(WindowPtr, out gx, out gy);
        }
        var mx = (float)gx;
        var my = (float)gy;
        var w = Math.Max(_width > 0 ? _width : ClientSize.X, 1);
        var h = Math.Max(_height > 0 ? _height : ClientSize.Y, 1);
        EnqueueCommand(() =>
        {
            var cam = _scene.ActiveCamera;
            var meshSys = _scene.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
            if (cam is null || meshSys is null) return;

            var info = meshSys.SelectAtPixel(cam, mx, my, w, h);
            if (info is null)
                info = meshSys.UpdateHoverAtPixel(cam, mx, my, w, h);
            _lastHoverInspectInfo = info;
            ObjectInspected?.Invoke(info);
        });
    }

}