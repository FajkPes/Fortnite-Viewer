using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using FortnitePorting.Rendering;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FortnitePorting.Models.Rendering;

public class RenderingXControl(RenderingXContext context) : NativeControlHost
{
    private readonly RenderingXContext Context = context;
    private PlatformHandle? Handle;
    // 4ms (~250 Hz) at Render priority: silky-smooth 120/240 FPS mouse-look without starving Avalonia's UI/Input dispatcher
    // when Win32 timeBeginPeriod(1) is active!
    private readonly DispatcherTimer _eventTimer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(4)
    };

    protected override unsafe IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        Handle = new PlatformHandle(GLFW.GetWin32Window(Context.WindowPtr), "RenderingX");
        return Handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        // ignore, owned by context
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        Context.StartEmbedded();
        Context.Resume();

        _eventTimer.Tick -= OnEventTick;
        _eventTimer.Tick += OnEventTick;
        if (!_eventTimer.IsEnabled)
            _eventTimer.Start();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        _eventTimer.Stop();
        _eventTimer.Tick -= OnEventTick;
        Context.Pause();
        base.OnUnloaded(e);
    }

    private void OnEventTick(object? sender, EventArgs e)
    {
        Context.ProcessEvents();
    }
}
