using System.Runtime.InteropServices;

namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Lightweight Win32 Raw Input (WM_INPUT) mouse accumulator using a dedicated message-only HWND.
/// Avoids SetCursorPos/GetCursorPos race conditions, 1000-8000 Hz polling aliasing, and Windows pointer acceleration
/// without subclassing GLFW or Avalonia windows. Falls back cleanly if unavailable.
/// </summary>
internal sealed class RawMouseInput : IDisposable
{
    private const uint WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const ushort MouseMoveAbsolute = 0x0001;
    private const uint PmRemove = 0x0001;
    private static readonly IntPtr HwndMessage = new(-3);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinMsg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassW
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WndClassW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PeekMessageW(out WinMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref WinMsg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref WinMsg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private readonly string _className;
    private readonly WndProcDelegate _wndProc;
    private readonly IntPtr _hInstance;
    private readonly IntPtr _hwnd;
    private readonly byte[] _rawBuf = new byte[128];
    private int _accumX;
    private int _accumY;
    private bool _isRegistered;
    private bool _disposed;

    public bool IsActive => _hwnd != IntPtr.Zero && !_disposed;
    public bool IsRegistered => _isRegistered;

    private RawMouseInput(string className, WndProcDelegate wndProc, IntPtr hInstance, IntPtr hwnd)
    {
        _className = className;
        _wndProc = wndProc;
        _hInstance = hInstance;
        _hwnd = hwnd;
    }

    public static RawMouseInput? TryCreate()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var hInst = GetModuleHandleW(null);
            var cls = $"FP_RawMouse_{Environment.ProcessId}_{Environment.CurrentManagedThreadId}";
            RawMouseInput? self = null;
            WndProcDelegate proc = (hWnd, msg, wParam, lParam) =>
            {
                if (msg == WmInput && self is not null)
                    self.HandleRawInput(lParam);
                return DefWindowProcW(hWnd, msg, wParam, lParam);
            };
            var wc = new WndClassW
            {
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
                hInstance = hInst,
                lpszClassName = cls
            };
            if (RegisterClassW(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* ERROR_CLASS_ALREADY_EXISTS */)
                return null;

            // Create the message-only HWND unregistered — registering RIDEV_INPUTSINK unconditionally leaks
            // one kernel HRAWINPUT USER handle per mouse packet whenever the render thread pauses or blocks
            // on a long load (exhausting Windows' 10,000 USER object limit -> Win32Exception 1158!).
            var hwnd = CreateWindowExW(0, cls, string.Empty, 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, hInst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                UnregisterClassW(cls, hInst);
                return null;
            }

            self = new RawMouseInput(cls, proc, hInst, hwnd);
            return self;
        }
        catch
        {
            return null;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        if (!IsActive) return false;
        if (_isRegistered == enabled) return enabled;
        try
        {
            var dev = new[]
            {
                new RawInputDevice
                {
                    usUsagePage = 0x01, // Generic Desktop Controls
                    usUsage = 0x02,     // Mouse
                    dwFlags = enabled ? RidevInputSink : RidevRemove,
                    hwndTarget = enabled ? _hwnd : IntPtr.Zero
                }
            };
            var ok = RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf<RawInputDevice>());
            if (enabled)
            {
                _isRegistered = ok;
                if (ok) ClearDelta();
                return ok;
            }
            _isRegistered = false;
            ClearDelta();
            return true;
        }
        catch
        {
            _isRegistered = false;
            return false;
        }
    }

    private unsafe void HandleRawInput(IntPtr hRawInput)
    {
        var headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        uint sz = 0;
        if (GetRawInputData(hRawInput, RidInput, IntPtr.Zero, ref sz, headerSize) != 0 || sz == 0 || sz > _rawBuf.Length)
            return;

        fixed (byte* pBuf = _rawBuf)
        {
            var read = GetRawInputData(hRawInput, RidInput, (IntPtr)pBuf, ref sz, headerSize);
            if (read != sz || read < headerSize + 24)
                return;

            var hdr = *(RawInputHeader*)pBuf;
            if (hdr.dwType != RimTypeMouse)
                return;

            // RAWMOUSE layout immediately after RAWINPUTHEADER:
            // +0: ushort usFlags, +4: uint ulButtons, +8: uint ulRawButtons, +12: int lLastX, +16: int lLastY
            var pMouse = pBuf + headerSize;
            var usFlags = *(ushort*)pMouse;
            if ((usFlags & MouseMoveAbsolute) != 0)
                return;

            _accumX += *(int*)(pMouse + 12);
            _accumY += *(int*)(pMouse + 16);
        }
    }

    public void PumpAndConsume(out int dx, out int dy)
    {
        if (!IsActive)
        {
            dx = 0;
            dy = 0;
            return;
        }
        while (PeekMessageW(out var msg, _hwnd, WmInput, WmInput, PmRemove))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        dx = _accumX;
        dy = _accumY;
        _accumX = 0;
        _accumY = 0;
    }

    public void ClearDelta()
    {
        PumpAndConsume(out _, out _);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            var dev = new[]
            {
                new RawInputDevice
                {
                    usUsagePage = 0x01,
                    usUsage = 0x02,
                    dwFlags = RidevRemove,
                    hwndTarget = IntPtr.Zero
                }
            };
            RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf<RawInputDevice>());
        }
        catch { }
        try { if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd); } catch { }
        try { UnregisterClassW(_className, _hInstance); } catch { }
        GC.KeepAlive(_wndProc);
    }
}
