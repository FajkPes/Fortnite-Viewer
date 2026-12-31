using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Framework;
using FortnitePorting.Models.Viewers;
using FortnitePorting.WindowModels;

namespace FortnitePorting.Windows;

public partial class ModelPreviewWindow : PreviewWindowBase<ModelPreviewWindow, ModelPreviewWindowModel>
{
    private readonly Dictionary<Slider, double> _sliderDefaults = [];
    private Slider? _hoveredSlider;
    private bool _suppressAccordion;
    private bool _expandersWired;
    private LobbyUiOverlayWindow? _lobbyOverlayWin;
    private StatGpuOverlayWindow? _statGpuOverlayWin;
    public LobbyUiOverlayWindow? LobbyOverlayWindow => _lobbyOverlayWin;
    public StatGpuOverlayWindow? StatGpuOverlayWindow => _statGpuOverlayWin;

    public ModelPreviewWindow()
    {
        InitializeComponent();

        WindowModel.InitializeContext();

        ScrubSlider.AddHandler(PointerPressedEvent, OnScrubPointerPressed, RoutingStrategies.Tunnel);
        ScrubSlider.AddHandler(PointerReleasedEvent, OnScrubPointerReleased, RoutingStrategies.Tunnel);
        ScrubSlider.AddHandler(PointerCaptureLostEvent, OnScrubPointerCaptureLost, RoutingStrategies.Tunnel);

        // Fix Avalonia ToggleSwitch swallowing the first click when returning focus from the 3D viewport
        AddHandler(PointerPressedEvent, OnToggleSwitchPointerPressed, RoutingStrategies.Tunnel);

        // Capture canonical default values for every Slider (including inside collapsed sub-expanders)
        // and wire optional Accordion Auto-Focus on all sidebar Expanders!
        Loaded += (_, _) =>
        {
            CaptureSliderDefaults();
            WireAccordionExpanders();
            UpdateLifecycleFocusState();
            SyncLobbyOverlayWindow();
            SyncStatGpuOverlayWindow();
        };
        ViewportHost.SizeChanged += (_, _) => { SyncLobbyOverlayWindow(); SyncStatGpuOverlayWindow(); };
        ViewportHost.EffectiveViewportChanged += (_, _) => { SyncLobbyOverlayWindow(); SyncStatGpuOverlayWindow(); };
        ViewportHost.LayoutUpdated += (_, _) =>
        {
            if (WindowModel.ShowLobbyUi && !WindowModel.IsLoading)
            {
                if (_lobbyOverlayWin is { IsVisible: true })
                    _lobbyOverlayWin.SyncToViewport(ViewportHost, this, clickThrough: WindowModel.EnableObjectInspect);
                else if (IsVisible && WindowState != WindowState.Minimized && (IsActive || WindowModel.IsLobbySceneActive))
                    SyncLobbyOverlayWindow();
            }
            if (WindowModel.ShowGpuStats && !WindowModel.IsLoading && _statGpuOverlayWin is { IsVisible: true })
                _statGpuOverlayWin.SyncToViewport(ViewportHost, this);
        };
        PositionChanged += (_, _) => { SyncLobbyOverlayWindow(); SyncStatGpuOverlayWindow(); };
        SizeChanged += (_, _) => { SyncLobbyOverlayWindow(); SyncStatGpuOverlayWindow(); };
        Closed += (_, _) =>
        {
            if (WindowModel.Context is { } ctx) ctx.OwnedOverlayHwnd = IntPtr.Zero;
            _lobbyOverlayWin?.Close();
            _lobbyOverlayWin = null;
            _statGpuOverlayWin?.Close();
            _statGpuOverlayWin = null;
        };
        WindowModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ModelPreviewWindowModel.ShowLobbyUi)
                or nameof(ModelPreviewWindowModel.IsLoading))
                Dispatcher.UIThread.Post(SyncLobbyOverlayWindow);
            if (args.PropertyName is nameof(ModelPreviewWindowModel.ShowGpuStats)
                or nameof(ModelPreviewWindowModel.GpuStatsLevel)
                or nameof(ModelPreviewWindowModel.IsLoading))
                Dispatcher.UIThread.Post(SyncStatGpuOverlayWindow);
        };
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                UpdateLifecycleFocusState();
                SyncLobbyOverlayWindow();
                SyncStatGpuOverlayWindow();
            }
        };
        Activated += (_, _) => { UpdateLifecycleFocusState(); SyncLobbyOverlayWindow(); SyncStatGpuOverlayWindow(); };
        Deactivated += (_, _) =>
        {
            UpdateLifecycleFocusState();
            SyncStatGpuOverlayWindow();
            // Keep overlay visible when user clicks a button ON the overlay itself!
            if (_lobbyOverlayWin is { IsActive: true }) return;
            SyncLobbyOverlayWindow();
        };
        AddHandler(PointerMovedEvent, OnWindowPointerMovedForSliders, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDownForSliders, RoutingStrategies.Tunnel);
    }

    private void UpdateLifecycleFocusState()
    {
        var anyActive = IsActive || _lobbyOverlayWin is { IsActive: true };
        WindowModel.SetWindowLifecycleState(WindowState == WindowState.Minimized, anyActive);
    }

    private void SyncLobbyOverlayWindow()
    {
        if (!WindowModel.ShowLobbyUi || WindowModel.IsLoading || !IsVisible || WindowState == WindowState.Minimized)
        {
            if (_lobbyOverlayWin is { IsVisible: true }) _lobbyOverlayWin.Hide();
            if (WindowModel.Context is { } clearCtx) clearCtx.OwnedOverlayHwnd = IntPtr.Zero;
            UpdateLifecycleFocusState();
            return;
        }
        if (_lobbyOverlayWin is null)
        {
            _lobbyOverlayWin = new LobbyUiOverlayWindow(WindowModel);
            _lobbyOverlayWin.Activated += (_, _) => UpdateLifecycleFocusState();
            _lobbyOverlayWin.Deactivated += (_, _) =>
            {
                // Delay 1 UI tick so clicking between owner <-> overlay never flickers or drops to 15 FPS!
                Dispatcher.UIThread.Post(() =>
                {
                    UpdateLifecycleFocusState();
                    if (!IsActive && _lobbyOverlayWin is { IsVisible: true, IsActive: false })
                        _lobbyOverlayWin.Hide();
                }, DispatcherPriority.Background);
            };
        }
        if (!IsActive && !_lobbyOverlayWin.IsActive && !WindowModel.IsLobbySceneActive)
            return;
        // Make Lobby UI overlay click-through while Inspect Mode (I) is active so Lobby props can be clicked directly!
        _lobbyOverlayWin.SyncToViewport(ViewportHost, this, clickThrough: WindowModel.EnableObjectInspect);
        if (WindowModel.Context is { } ctx)
            ctx.OwnedOverlayHwnd = _lobbyOverlayWin.PlatformHwnd;
        UpdateLifecycleFocusState();
    }

    public void EnsureLobbyOverlayVisible()
    {
        Dispatcher.UIThread.Post(SyncLobbyOverlayWindow);
    }

    public async System.Threading.Tasks.Task<byte[]?> RenderOverlayPngBytesAsync(int w, int h)
    {
        byte[]? uiPngBytes = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var ui = _lobbyOverlayWin?.Overlay;
            var vm = WindowModel;
            if (vm.ShowLobbyUi && _lobbyOverlayWin is null)
            {
                _lobbyOverlayWin = new LobbyUiOverlayWindow(vm);
                ui = _lobbyOverlayWin.Overlay;
            }
            if (!vm.ShowLobbyUi && !vm.ShowGpuStats)
                return;

            var rw = w;
            var rh = h;
            if (vm.ShowLobbyUi && _lobbyOverlayWin is { } ovWin && ui is not null)
            {
                var vpw = ViewportHost.Bounds.Width > 10 ? ViewportHost.Bounds.Width : w;
                var vph = ViewportHost.Bounds.Height > 10 ? ViewportHost.Bounds.Height : h;
                ovWin.Position = ViewportHost.PointToScreen(new Point(0, 0));
                ovWin.Width = vpw;
                ovWin.Height = vph;
                if (!ovWin.IsVisible) ovWin.Show(this);
                ovWin.UpdateLayout();
                ui.ApplyScaleForSize(vpw, vph);
                ui.Measure(new Size(vpw, vph));
                ui.Arrange(new Rect(0, 0, vpw, vph));
                ui.IsVisible = true;
                ovWin.UpdateLayout();
                ui.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                rw = Math.Max(1, (int)Math.Round(vpw));
                rh = Math.Max(1, (int)Math.Round(vph));
            }
            else
            {
                if (ui is not null) ui.IsVisible = false;
                var vpw = ViewportHost.Bounds.Width > 10 ? ViewportHost.Bounds.Width : w;
                var vph = ViewportHost.Bounds.Height > 10 ? ViewportHost.Bounds.Height : h;
                rw = Math.Max(1, (int)Math.Round(vpw));
                rh = Math.Max(1, (int)Math.Round(vph));
            }

            var dpiX = 96.0 * (w / (double)rw);
            var dpiY = 96.0 * (h / (double)rh);
            byte[]? lobbyBytes = null;
            byte[]? statBytes = null;
            if (vm.ShowLobbyUi && ui is not null)
            {
                using var rtb1 = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(Math.Max(1, w), Math.Max(1, h)), new Vector(dpiX, dpiY));
                ui.Measure(new Size(rw, rh));
                ui.Arrange(new Rect(0, 0, rw, rh));
                ui.UpdateLayout();
                rtb1.Render(ui);
                using var ms1 = new System.IO.MemoryStream();
                rtb1.Save(ms1);
                lobbyBytes = ms1.ToArray();
            }
            if (vm.ShowGpuStats && _statGpuOverlayWin?.Content is Control statCtrl)
            {
                using var rtb2 = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(Math.Max(1, w), Math.Max(1, h)), new Vector(dpiX, dpiY));
                statCtrl.Measure(new Size(rw, rh));
                statCtrl.Arrange(new Rect(0, 0, rw, rh));
                statCtrl.UpdateLayout();
                rtb2.Render(statCtrl);
                using var ms2 = new System.IO.MemoryStream();
                rtb2.Save(ms2);
                statBytes = ms2.ToArray();
            }
            if (lobbyBytes is not null && statBytes is not null)
            {
                using var b1 = SkiaSharp.SKBitmap.Decode(lobbyBytes);
                using var b2 = SkiaSharp.SKBitmap.Decode(statBytes);
                if (b1 is not null && b2 is not null)
                {
                    using var canvas = new SkiaSharp.SKCanvas(b1);
                    canvas.DrawBitmap(b2, 0, 0);
                    using var img = SkiaSharp.SKImage.FromBitmap(b1);
                    using var enc = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                    uiPngBytes = enc.ToArray();
                    return;
                }
            }
            uiPngBytes = lobbyBytes ?? statBytes;
        });
        return uiPngBytes;
    }

    private void SyncStatGpuOverlayWindow()
    {
        if (!WindowModel.ShowGpuStats || WindowModel.IsLoading || !IsVisible || WindowState == WindowState.Minimized)
        {
            if (_statGpuOverlayWin is { IsVisible: true }) _statGpuOverlayWin.Hide();
            return;
        }
        _statGpuOverlayWin ??= new StatGpuOverlayWindow(WindowModel);
        _statGpuOverlayWin.SyncToViewport(ViewportHost, this);
    }

    private static bool TryParseSliderTagDefault(Slider slider, out double defVal)
    {
        if (slider.Tag is double d)
        {
            defVal = d;
            return true;
        }
        if (slider.Tag is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            defVal = parsed;
            return true;
        }
        defVal = 0;
        return false;
    }

    private void CaptureSliderDefaults()
    {
        foreach (var slider in this.GetLogicalDescendants().OfType<Slider>())
        {
            if (ReferenceEquals(slider, ScrubSlider)) continue;
            if (TryParseSliderTagDefault(slider, out var tagDef))
                _sliderDefaults[slider] = tagDef;
            else
                _sliderDefaults.TryAdd(slider, slider.Value);
        }
    }

    private void WireAccordionExpanders()
    {
        if (_expandersWired) return;
        _expandersWired = true;

        foreach (var exp in InspectorRootPanel.GetLogicalDescendants().OfType<Expander>())
        {
            exp.PropertyChanged += OnSidebarExpanderPropertyChanged;
        }
    }

    private void OnSidebarExpanderPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_suppressAccordion || e.Property != Expander.IsExpandedProperty)
            return;
        if (!WindowModel.AutoCollapsePanels)
            return;
        if (sender is not Expander expanded || !expanded.IsExpanded)
            return;

        if (expanded.Parent is Panel parentPanel)
        {
            _suppressAccordion = true;
            try
            {
                foreach (var child in parentPanel.Children)
                {
                    if (child is Expander sibling && !ReferenceEquals(sibling, expanded) && sibling.IsExpanded)
                        sibling.IsExpanded = false;
                }
            }
            finally
            {
                _suppressAccordion = false;
            }
        }

        Dispatcher.UIThread.Post(() => expanded.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void OnWindowPointerMovedForSliders(object? sender, PointerEventArgs e)
    {
        Slider? found = null;
        var current = e.Source as Avalonia.Visual;
        while (current is not null)
        {
            if (current is Slider s && !ReferenceEquals(s, ScrubSlider))
            {
                found = s;
                break;
            }
            // Also detect hovering the StackPanel containing the slider + its label/buttons right above it
            if (current is StackPanel sp && sp.Children.Count == 2 && sp.Children[1] is Slider childSlider && !ReferenceEquals(childSlider, ScrubSlider))
            {
                found = childSlider;
                break;
            }
            current = current.Parent as Avalonia.Visual;
        }
        _hoveredSlider = found;
        if (found is not null && !_sliderDefaults.ContainsKey(found))
        {
            _sliderDefaults[found] = TryParseSliderTagDefault(found, out var tagDef) ? tagDef : found.Value;
        }
    }

    private void OnWindowKeyDownForSliders(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Back) return;
        // Never hijack Backspace while typing inside a TextBox
        if (FocusManager?.GetFocusedElement() is TextBox) return;

        var target = _hoveredSlider;
        if (target is null || !target.IsVisible)
        {
            target = FocusManager?.GetFocusedElement() as Slider;
            if (ReferenceEquals(target, ScrubSlider)) target = null;
        }

        if (target is not null)
        {
            if (TryParseSliderTagDefault(target, out var tagDef))
            {
                target.Value = tagDef;
                e.Handled = true;
            }
            else if (_sliderDefaults.TryGetValue(target, out var defVal))
            {
                target.Value = defVal;
                e.Handled = true;
            }
        }
    }

    private void OnToggleSwitchPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var current = e.Source as Avalonia.Visual;
        while (current is not null)
        {
            if (current is ToggleSwitch toggle)
            {
                if (toggle.IsEnabled)
                {
                    toggle.IsChecked = !(toggle.IsChecked ?? false);
                    e.Handled = true;
                }
                return;
            }
            current = current.Parent as Avalonia.Visual;
        }
    }

    public static void Preview(IEnumerable<UObject> objects, UAnimationAsset? animation = null)
    {
        var window = WindowManager.GetOrShowPreview(() => new ModelPreviewWindow());
        window.WindowModel.LoadScene(objects, animation);
    }

    public static void PreviewExports(IEnumerable<MeshExport> exports)
    {
        var window = WindowManager.GetOrShowPreview(() => new ModelPreviewWindow());
        window.WindowModel.LoadExports(exports);
        window.BringToTop();
    }

    public static async System.Threading.Tasks.Task<ModelPreviewWindow> GetOrOpenForStreamingAsync()
    {
        ModelPreviewWindow? window = null;
        await FortnitePorting.Services.TaskService.RunDispatcherAsync(() =>
        {
            window = WindowManager.GetOrShowPreview(() => new ModelPreviewWindow());
            window.BringToTop();
        });
        return window!;
    }

    public static async System.Threading.Tasks.Task<(ModelPreviewWindow Window, bool CreatedHidden)> GetOrOpenHiddenForBackgroundRenderAsync()
    {
        ModelPreviewWindow? window = null;
        var createdHidden = false;
        await FortnitePorting.Services.TaskService.RunDispatcherAsync(() =>
        {
            var existing = WindowManager.FindOpen<ModelPreviewWindow>();
            if (existing is not null)
            {
                window = existing;
                return;
            }

            createdHidden = true;
            var owner = App.Lifetime?.MainWindow;
            window = new ModelPreviewWindow
            {
                Title = "Rendering Orthographic Minimap...",
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Width = 640,
                Height = 640
            };
            if (owner is not null)
                window.Show(owner);
            else
                window.Show();
        });
        return (window!, createdHidden);
    }

    public static bool TryApplyAnimation(UAnimationAsset animation)
    {
        var existing = WindowManager.FindOpen<ModelPreviewWindow>();
        if (existing?.WindowModel is not { HasSkeletalMesh: true })
            return false;

        existing.WindowModel.ApplyAnimation(animation);
        existing.BringToTop();
        return true;
    }

    private void OnScrubPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        WindowModel.BeginScrub();
    }

    private void OnScrubPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        WindowModel.EndScrub();
    }

    private void OnScrubPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        WindowModel.EndScrub();
    }

    private void OnScrubValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (sender is not Slider) return;
        WindowModel.ScrubTo((float) e.NewValue);
    }

    private void OnSectionSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: AnimSectionItem section })
            return;

        WindowModel.JumpToSection(section.Name);
    }
}
