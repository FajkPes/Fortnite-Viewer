using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FortnitePorting.Windows;

/// <summary>
/// Dedicated permanently click-through overlay window for STAT GPU telemetry.
/// Completely decoupled from LobbyUiOverlayWindow so toggling Show Lobby UI,
/// clicking Lobby buttons, or changing focus never hides, flickers, or alters STAT GPU.
/// </summary>
public sealed class StatGpuOverlayWindow : Window
{
    private readonly Border _statsPanel;
    private PixelRect _lastPhysRect = new(int.MinValue, int.MinValue, -1, -1);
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
    public bool HasWin32TransparentExStyle =>
        OperatingSystem.IsWindows() && PlatformHwnd != IntPtr.Zero && (GetWindowExStyle(PlatformHwnd) & WsExTransparent) != 0;
    public Control StatsRoot => _statsPanel;

    public StatGpuOverlayWindow(object dataContext)
    {
        DataContext = dataContext;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);
        Title = "STAT GPU Overlay";

        var statsText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
            FontSize = 10.5,
            LineHeight = 13.0,
            Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xFF, 0x4A)),
            IsHitTestVisible = false
        };
        statsText.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("GpuStatsOverlayText"));

        _statsPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC2, 0x05, 0x0C, 0x07)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x38, 0xFF, 0x4A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5),
            Margin = new Thickness(10, 44, 0, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = statsText
        };
        Content = new Grid
        {
            Background = null,
            IsHitTestVisible = false,
            Children = { _statsPanel }
        };
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _exStyleApplied = false;
        EnsureClickThroughStyle();
    }

    private void EnsureClickThroughStyle()
    {
        if (_exStyleApplied || !OperatingSystem.IsWindows()) return;
        var hwnd = PlatformHwnd;
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowExStyle(hwnd) | WsExLayered | WsExTransparent | WsExNoActivate;
        SetWindowExStyle(hwnd, style);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        _exStyleApplied = true;
    }

    public void SyncToViewport(Control viewportHost, Window owner)
    {
        if (!owner.IsVisible || owner.WindowState == WindowState.Minimized)
        {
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

        if (!IsVisible)
        {
            ShowActivated = false;
            Position = new PixelPoint(tl.X, tl.Y);
            Width = pw / scale;
            Height = ph / scale;
            Show(owner);
            _exStyleApplied = false;
            EnsureClickThroughStyle();
            _lastPhysRect = targetRect;
            return;
        }

        EnsureClickThroughStyle();
        if (targetRect == _lastPhysRect) return;
        _lastPhysRect = targetRect;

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
    }
}
