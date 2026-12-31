using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FortnitePorting.Controls;

namespace FortnitePorting.Windows;

/// <summary>
/// Borderless transparent owned overlay window locked pixel-for-pixel above the native Win32 OpenGL HWND
/// (RenderingXControl : NativeControlHost) via a single atomic Win32 SetWindowPos call — eliminates
/// Win32 airspace occlusion, DPI drift, and multi-call move/resize jumping.
/// </summary>
public sealed class LobbyUiOverlayWindow : Window
{
    public LobbyUiOverlay Overlay { get; }
    private readonly Grid _rootGrid;
    private PixelRect _lastPhysRect = new(int.MinValue, int.MinValue, -1, -1);
    private bool _isClickThrough;
    private bool _exStyleApplied;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoCopyBits = 0x0100;

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExLayered = 0x00080000L;
    private const long WsExNoActivate = 0x08000000L;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter,
        int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    private static long GetWindowExStyle(IntPtr hWnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, GwlExStyle).ToInt64() : GetWindowLong32(hWnd, GwlExStyle);

    private static void SetWindowExStyle(IntPtr hWnd, long style)
    {
        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hWnd, GwlExStyle, new IntPtr(style));
        else
            SetWindowLong32(hWnd, GwlExStyle, (int)style);
    }

    public IntPtr PlatformHwnd => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
    public bool IsClickThrough => _isClickThrough;
    public bool HasWin32TransparentExStyle => OperatingSystem.IsWindows() && PlatformHwnd != IntPtr.Zero && (GetWindowExStyle(PlatformHwnd) & WsExTransparent) != 0;

    public LobbyUiOverlayWindow(object dataContext)
    {
        DataContext = dataContext;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        UseLayoutRounding = true;
        RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);
        Title = "Lobby UI Overlay";
        Overlay = new LobbyUiOverlay { DataContext = dataContext };

        _rootGrid = new Grid
        {
            Background = Brushes.Transparent,
            Children = { Overlay }
        };
        Content = _rootGrid;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _exStyleApplied = false;
        SetClickThrough(_isClickThrough);
    }

    public void SetClickThrough(bool clickThrough)
    {
        _rootGrid.IsHitTestVisible = !clickThrough;
        Overlay.IsHitTestVisible = !clickThrough;
        ShowActivated = !clickThrough;
        _rootGrid.Background = clickThrough ? null : Brushes.Transparent;

        if (_exStyleApplied && _isClickThrough == clickThrough)
            return;

        _isClickThrough = clickThrough;
        if (!OperatingSystem.IsWindows())
            return;

        var hwnd = PlatformHwnd;
        if (hwnd == IntPtr.Zero)
            return;

        var style = GetWindowExStyle(hwnd);
        if (clickThrough)
            style |= WsExLayered | WsExTransparent | WsExNoActivate;
        else
            style &= ~(WsExTransparent | WsExNoActivate);

        SetWindowExStyle(hwnd, style);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        _exStyleApplied = true;
    }

    public void SyncToViewport(Control viewportHost, Window owner, bool clickThrough)
    {
        var tSync0 = FortnitePorting.Rendering.Core.Scene.CurrentRenderSettings.GpuStatsLevel > 0
            ? System.Diagnostics.Stopwatch.GetTimestamp()
            : 0L;
        if (!owner.IsVisible || owner.WindowState == WindowState.Minimized)
        {
            SetClickThrough(clickThrough);
            if (IsVisible) Hide();
            return;
        }
        var bw = viewportHost.Bounds.Width;
        var bh = viewportHost.Bounds.Height;
        if (bw < 32 || bh < 32) return;

        var scale = TopLevel.GetTopLevel(viewportHost)?.RenderScaling ?? owner.RenderScaling;
        if (scale <= 0.1) scale = 1.0;

        var tl = viewportHost.PointToScreen(new Point(0, 0));
        var br = viewportHost.PointToScreen(new Point(bw, bh));
        var pw = Math.Max(32, br.X - tl.X);
        var ph = Math.Max(32, br.Y - tl.Y);
        var targetRect = new PixelRect(tl.X, tl.Y, pw, ph);

        var needsShow = !IsVisible;
        if (needsShow)
        {
            ShowActivated = !clickThrough;
            Position = new PixelPoint(tl.X, tl.Y);
            Width = pw / scale;
            Height = ph / scale;
            Show(owner);
            _exStyleApplied = false;
            SetClickThrough(clickThrough);
            _lastPhysRect = targetRect;
            if (tSync0 != 0L)
                FortnitePorting.Rendering.Core.GpuProfiler.LastOverlaySyncMs =
                    (System.Diagnostics.Stopwatch.GetTimestamp() - tSync0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return;
        }

        SetClickThrough(clickThrough);
        if (targetRect == _lastPhysRect)
        {
            if (tSync0 != 0L)
                FortnitePorting.Rendering.Core.GpuProfiler.LastOverlaySyncMs =
                    (System.Diagnostics.Stopwatch.GetTimestamp() - tSync0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return;
        }
        _lastPhysRect = targetRect;

        // Single atomic Win32 move+resize in physical screen pixels prevents separate Position/Width/Height lag & jumping!
        var hwnd = PlatformHwnd;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, IntPtr.Zero, tl.X, tl.Y, pw, ph, SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
        }
        else
        {
            Position = new PixelPoint(tl.X, tl.Y);
            Width = pw / scale;
            Height = ph / scale;
        }
        if (tSync0 != 0L)
            FortnitePorting.Rendering.Core.GpuProfiler.LastOverlaySyncMs =
                (System.Diagnostics.Stopwatch.GetTimestamp() - tSync0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }
}
