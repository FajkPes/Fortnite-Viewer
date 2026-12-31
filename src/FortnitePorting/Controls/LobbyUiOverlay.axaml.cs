using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FortnitePorting.WindowModels;

namespace FortnitePorting.Controls;

public partial class LobbyUiOverlay : UserControl
{
    private readonly ScaleTransform _uiScaleTransform = new(1.0, 1.0);

    public LobbyUiOverlay()
    {
        InitializeComponent();
        if (this.FindControl<LayoutTransformControl>("UiScaleHost") is { } host)
            host.LayoutTransform = _uiScaleTransform;

        SizeChanged += (_, e) => ApplyScaleForSize(e.NewSize.Width, e.NewSize.Height);
        Loaded += (_, _) => ApplyScaleForSize(Bounds.Width, Bounds.Height);
        KeyDown += OnOverlayKeyDown;
    }

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ModelPreviewWindowModel vm || !vm.ShowLobbyUi) return;

        if (e.Key == Key.Escape)
        {
            vm.CloseTopModalCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ignore shortcuts while typing inside a Search / Chat TextBox
        if (e.Source is TextBox) return;

        if (e.Key == Key.B && !vm.IsLockerTab)
        {
            vm.ToggleEmoteWheelCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (vm.IsEmoteWheelOpen)
        {
            if (e.Key == Key.R)
            {
                vm.OpenEmoteCollectionFromWheelCommand.Execute(null);
                e.Handled = true;
                return;
            }
            var slotIdx = e.Key switch
            {
                Key.D1 or Key.NumPad1 => 0,
                Key.D2 or Key.NumPad2 => 1,
                Key.D3 or Key.NumPad3 => 2,
                Key.D4 or Key.NumPad4 => 3,
                Key.D5 or Key.NumPad5 => 4,
                Key.D6 or Key.NumPad6 => 5,
                Key.D7 or Key.NumPad7 => 6,
                Key.D8 or Key.NumPad8 => 7,
                _ => -1
            };
            if (slotIdx >= 0)
            {
                _ = vm.TriggerEmoteSlotByIndexAsync(slotIdx);
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// Uniform 1280x720-baseline vector scaling across preview panes (~1.0x), 1080p (1.5x), 1440p (2.0x), and 4K (2.2x).
    /// </summary>
    public void ApplyScaleForSize(double width, double height)
    {
        if (width < 32 || height < 32) return;
        // Keep scale >= 1.0 (Avalonia LayoutTransformControl drops edge glyph layers in RenderTargetBitmap at < 1.0).
        var scale = Math.Clamp(Math.Min(width / 1280.0, height / 720.0), 1.0, 2.2);
        _uiScaleTransform.ScaleX = scale;
        _uiScaleTransform.ScaleY = scale;
    }
}
