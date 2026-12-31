using Avalonia;
using Avalonia.Controls;

namespace FortnitePorting.Controls.Lobby;

public partial class LobbyEmoteWheel : UserControl
{
    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<LobbyEmoteWheel, bool>(nameof(IsInteractive), true);

    public static readonly StyledProperty<bool> ShowOuterLabelsProperty =
        AvaloniaProperty.Register<LobbyEmoteWheel, bool>(nameof(ShowOuterLabels), false);

    public static readonly StyledProperty<bool> ShowCenterNumberProperty =
        AvaloniaProperty.Register<LobbyEmoteWheel, bool>(nameof(ShowCenterNumber), true);

    public static readonly StyledProperty<bool> UseDarkThemeProperty =
        AvaloniaProperty.Register<LobbyEmoteWheel, bool>(nameof(UseDarkTheme), false);

    public bool IsInteractive
    {
        get => GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    public bool ShowOuterLabels
    {
        get => GetValue(ShowOuterLabelsProperty);
        set => SetValue(ShowOuterLabelsProperty, value);
    }

    public bool ShowCenterNumber
    {
        get => GetValue(ShowCenterNumberProperty);
        set => SetValue(ShowCenterNumberProperty, value);
    }

    public bool UseDarkTheme
    {
        get => GetValue(UseDarkThemeProperty);
        set => SetValue(UseDarkThemeProperty, value);
    }

    public LobbyEmoteWheel()
    {
        InitializeComponent();
        ApplyVisualFlags();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsInteractiveProperty
            || change.Property == ShowOuterLabelsProperty
            || change.Property == ShowCenterNumberProperty
            || change.Property == UseDarkThemeProperty)
        {
            ApplyVisualFlags();
        }
    }

    private void ApplyVisualFlags()
    {
        if (this.FindControl<ItemsControl>("WedgesHost") is { } wedges)
            wedges.IsHitTestVisible = IsInteractive;
        if (this.FindControl<ItemsControl>("OuterLabelsHost") is { } labels)
            labels.IsVisible = ShowOuterLabels;
        if (this.FindControl<Control>("OuterHalo") is { } halo)
            halo.IsVisible = UseDarkTheme;
        if (this.FindControl<Control>("CenterDisc") is { } disc)
            disc.IsVisible = ShowCenterNumber && UseDarkTheme;
        if (this.FindControl<Control>("CenterNumberBare") is { } bare)
            bare.IsVisible = ShowCenterNumber && !UseDarkTheme;
    }

    private void OnWedgeDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (sender is Button { DataContext: FortnitePorting.WindowModels.LobbyEmoteWheelSlot slot }
            && DataContext is FortnitePorting.WindowModels.ModelPreviewWindowModel vm)
        {
            vm.EditEmoteSlot(slot);
            e.Handled = true;
        }
    }
}
