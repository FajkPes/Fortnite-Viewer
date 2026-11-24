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

    private bool _isRunning;
    private bool _embeddedStarted;
    private volatile bool _isPaused;
    
    private bool _sizeChanged;
    private int _width;
    private int _height;

    private volatile bool _mouseButtonStartedInViewport;
    private bool _isLooking;
    private int _lockCursorX;
    private int _lockCursorY;
    private bool _skipNextMouseDelta;
    private readonly object _lookLock = new();
    private float _pendingLookDeltaX;
    private float _pendingLookDeltaY;
    
    private readonly ConcurrentQueue<Action> _commandQueue = new();

    public event Action<float>? CameraSpeedChanged;
    public event Action<Vector3, float, float, float>? CameraPoseUpdated;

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
            unsafe
            {
                if (WindowPtr != null)
                    GLFW.FocusWindow(WindowPtr);
            }
            if (args.Button is MouseButton.Left or MouseButton.Right)
            {
                _mouseButtonStartedInViewport = true;
                SetWindowsCursorHidden(true);
            }
        };

        MouseUp += delegate(MouseButtonEventArgs args)
        {
            if (args.Button is MouseButton.Left or MouseButton.Right
                && !MouseState[MouseButton.Left] && !MouseState[MouseButton.Right])
            {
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

                var delta = args.Delta * _scene.ActiveCamera.Sensitivity;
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
            _sizeChanged = true;
            _width = args.Width;
            _height = args.Height;
            
            _scene.ActiveCamera?.AspectRatio = (float) args.Width / args.Height;
        };
    }
    
    public void EnqueueCommand(Action command)
    {
        _commandQueue.Enqueue(command);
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
        _renderThread?.Join();
        _embeddedStarted = false;
    }

    public void Pause() => _isPaused = true;

    public void Resume() => _isPaused = false;
    
    private void ProcessCommands()
    {
        while (_commandQueue.TryDequeue(out var command))
        {
            try
            {
                command();
            }
            catch (Exception ex)
            {
                Log.Error(ex.ToString());
            }
        }
        
    }

    public float CurrentFps { get; private set; }
    public event Action<float>? FpsUpdated;

    private readonly object _perfLock = new();
    private readonly List<double> _recordedFrameMs = new(512);
    private volatile bool _recordingFrames;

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
        if (OperatingSystem.IsWindows())
        {
            try { timerRaised = TimeBeginPeriod(1) == 0; } catch { }
        }

        _isRunning = true;
        DetectedMonitorHz = DetectMonitorRefreshRateHz();

        // Keep WGL swap interval OFF on Windows embedded WS_CHILD windows (where NVIDIA ignores wglSwapIntervalEXT(-1/1)
        // or causes double-wait stalls) and drive Mode 0 directly with hardware DwmFlush()!
        var activeVSync = OperatingSystem.IsWindows() ? VSyncMode.Off : VSyncMode.On;
        VSync = activeVSync;
        var dwmEnabled = false;
        if (OperatingSystem.IsWindows())
        {
            try { dwmEnabled = DwmIsCompositionEnabled(out var en) == 0 && en; } catch { }
        }

        GL.Enable(EnableCap.Blend);
        GL.Enable(EnableCap.CullFace);
        GL.Enable(EnableCap.DepthTest);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

        IsVisible = true;
        
        var freq = (double)System.Diagnostics.Stopwatch.Frequency;
        var freqInv = 1.0 / freq;
        var lastTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        var fpsWindowStart = lastTimestamp;
        var lastPoseEmitTs = lastTimestamp;
        var fpsFrames = 0;
        var lastPacedMode = -1;
        long nextFrameDeadlineTicks = 0;
        OpenTK.Graphics.GLSync? prevFrameFence = null;

        try
        {
            while (_isRunning)
            {
                if (_isPaused)
                {
                    if (prevFrameFence is { } pausedFence)
                    {
                        GL.DeleteSync(pausedFence);
                        prevFrameFence = null;
                    }
                    ProcessCommands();
                    Thread.Sleep(25);
                    lastTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    fpsWindowStart = lastTimestamp;
                    fpsFrames = 0;
                    nextFrameDeadlineTicks = 0;
                    continue;
                }

                // TargetFpsMode:
                // 0 = Native Monitor VSync (Windows DwmFlush() exact hardware VBlank -> rock-solid 60/120/144/165/240 Hz!)
                // 1 = 120 FPS drift-free cap, 2 = 240 FPS cap, 3 = Unlimited (max GPU, zero fence stall), 4 = 60 FPS cap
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
                }

                var nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
                var rawDeltaSec = (nowTs - lastTimestamp) * freqInv;
                var deltaTime = Math.Clamp((float)rawDeltaSec, 0.0005f, 0.05f);
                // When locked 1:1 to Native Monitor VSync, quantize nominal frame deltas to exact 1/Hz
                // to eliminate +/-15% camera step-size micro-judder caused by DwmFlush wakeup jitter!
                if (fpsMode == 0 && DetectedMonitorHz >= 30)
                {
                    var nominalSec = 1.0 / DetectedMonitorHz;
                    if (rawDeltaSec >= nominalSec * 0.60 && rawDeltaSec <= nominalSec * 1.40)
                        deltaTime = (float)nominalSec;
                }
                lastTimestamp = nowTs;

                if (_recordingFrames && rawDeltaSec > 0.0001 && rawDeltaSec < 1.0)
                {
                    lock (_perfLock)
                    {
                        if (_recordingFrames)
                            _recordedFrameMs.Add(rawDeltaSec * 1000.0);
                    }
                }
                
                ProcessCommands();
                Update(deltaTime);
                Render();

                // 1-frame in-flight GPU fence (in paced modes 0/1/2/4): prevents NVIDIA OpenGL driver from buffering 2-3 frames
                // ahead into the DWM swapchain queue (eliminates frame-pacing oscillation & pre-minimize stutter!).
                if (fpsMode != 3)
                {
                    if (prevFrameFence is { } waitFence)
                    {
                        GL.ClientWaitSync(waitFence, SyncObjectMask.SyncFlushCommandsBit, 25_000_000UL);
                        GL.DeleteSync(waitFence);
                        prevFrameFence = null;
                    }
                    prevFrameFence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, SyncBehaviorFlags.None);
                    GL.Flush();
                }
                else if (prevFrameFence is { } dropFence)
                {
                    GL.DeleteSync(dropFence);
                    prevFrameFence = null;
                }

                fpsFrames++;
                var afterRenderTs = System.Diagnostics.Stopwatch.GetTimestamp();
                var fpsElapsed = (afterRenderTs - fpsWindowStart) * freqInv;
                if (fpsElapsed >= 0.50)
                {
                    CurrentFps = (float)(fpsFrames / fpsElapsed);
                    FpsUpdated?.Invoke(CurrentFps);
                    fpsWindowStart = afterRenderTs;
                    fpsFrames = 0;
                }

                // Throttle pose HUD updates to 4 Hz (0.25s) so Avalonia WinUIComposition never fights DWM presentation during flight!
                if ((afterRenderTs - lastPoseEmitTs) * freqInv >= 0.25 && _scene.ActiveCamera is { } camForPose)
                {
                    lastPoseEmitTs = afterRenderTs;
                    CameraPoseUpdated?.Invoke(camForPose.WorldPosition, camForPose.YawDegrees, camForPose.PitchDegrees, camForPose.RollDegrees);
                }

                // Exact pacing:
                // - Mode 0 on Windows: DwmFlush() locks 1:1 to exact desktop compositor VBlank (120.00 Hz on 120 Hz monitor!),
                //   with automatic fallback to DetectedMonitorHz drift-free pacer if DwmFlush is unavailable.
                // - Modes 1 / 2 / 4: drift-free cumulative deadline Sleep + SpinWait pacer.
                // - Mode 3: Unlimited (zero wait, full CPU+GPU throughput).
                if (fpsMode == 0 && OperatingSystem.IsWindows())
                {
                    var pacedByDwm = false;
                    if (dwmEnabled)
                    {
                        var beforeFlush = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (DwmFlush() == 0)
                        {
                            // Verify DwmFlush actually synchronized (in headless/RDP sessions DwmFlush can return immediately)
                            var afterFlush = System.Diagnostics.Stopwatch.GetTimestamp();
                            var totalFrameMs = (afterFlush - nowTs) * freqInv * 1000.0;
                            var expectedMinMs = 1000.0 / Math.Max(DetectedMonitorHz * 1.4, 60.0);
                            if (totalFrameMs >= expectedMinMs)
                                pacedByDwm = true;
                        }
                    }

                    if (!pacedByDwm)
                    {
                        var targetTicks = (long)(freq / Math.Clamp(DetectedMonitorHz, 30, 500));
                        PaceToDeadline(nowTs, targetTicks, freqInv, ref nextFrameDeadlineTicks);
                    }
                }
                else if (fpsMode is 1 or 2 or 4)
                {
                    var targetHz = fpsMode switch
                    {
                        1 => 120.0,
                        2 => 240.0,
                        _ => 60.0
                    };
                    var targetTicks = (long)(freq / targetHz);
                    PaceToDeadline(nowTs, targetTicks, freqInv, ref nextFrameDeadlineTicks);
                }
            }
        }
        finally
        {
            if (prevFrameFence is { } cleanupFence)
            {
                GL.DeleteSync(cleanupFence);
                prevFrameFence = null;
            }
            Scene.ActiveSceneFramebuffer = null;
            _sceneFbo.Destroy();
            _scene.Destroy();
            Context.MakeNoneCurrent();
            if (timerRaised)
            {
                try { TimeEndPeriod(1); } catch { }
            }
        }
    }

    private static void PaceToDeadline(long frameStartTs, long targetTicks, double freqInv, ref long nextDeadlineTicks)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (nextDeadlineTicks == 0 || now > nextDeadlineTicks + targetTicks)
            nextDeadlineTicks = frameStartTs + targetTicks;
        else
            nextDeadlineTicks += targetTicks;

        var remainingSec = (nextDeadlineTicks - now) * freqInv;
        if (remainingSec > 0.0022)
        {
            var sleepMs = (int)((remainingSec - 0.0018) * 1000.0);
            if (sleepMs >= 1)
                Thread.Sleep(sleepMs);
        }
        while (System.Diagnostics.Stopwatch.GetTimestamp() < nextDeadlineTicks)
        {
            Thread.SpinWait(32);
        }
    }

    private unsafe bool IsViewportWindowForeground()
    {
        if (!OperatingSystem.IsWindows() || WindowPtr == null) return false;
        if (_isLooking || IsFocused) return true;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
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
                // Direct render-thread raw Win32 mouse polling: 1:1 locked to every rendered frame (120/144/165/240Hz),
                // completely eliminating 64Hz Avalonia DispatcherTimer / WM_MOUSEMOVE burst judder and lag!
                var buttonHeld = IsKeyPressedWin32(0x01 /* VK_LBUTTON */) || IsKeyPressedWin32(0x02 /* VK_RBUTTON */);
                if (_mouseButtonStartedInViewport && buttonHeld && IsViewportWindowForeground())
                {
                    if (GetCursorPos(out var pt))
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
                                var sens = _scene.ActiveCamera.Sensitivity;
                                _scene.ActiveCamera.UpdateDirection(dx * sens, dy * sens);
                            }
                        }
                    }
                }
                else if (_isLooking)
                {
                    _isLooking = false;
                    _mouseButtonStartedInViewport = false;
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
            if (OperatingSystem.IsWindows())
            {
                if (IsViewportWindowForeground())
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
        
        if (_sizeChanged)
        {
            GL.Viewport(0, 0, _width, _height);
            _sizeChanged = false;
        }
    }
    
    private void Render(bool swapBuffers = true)
    {
        var bg = _scene.RenderSettings.ViewMode == ERenderViewMode.Overdraw
            ? Vector3.Zero
            : _scene.RenderSettings.BackgroundColor;
        var w = Math.Max(1, _width > 0 ? _width : ClientSize.X);
        var h = Math.Max(1, _height > 0 ? _height : ClientSize.Y);

        var usingOffscreen = _sceneFbo.BeginScenePass(bg, w, h);
        Scene.ActiveSceneFramebuffer = usingOffscreen ? _sceneFbo : null;

        _scene.Render();

        if (usingOffscreen)
        {
            _sceneFbo.EndScenePassWithFxaa(w, h);
        }

        if (swapBuffers)
        {
            SwapBuffers();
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

}