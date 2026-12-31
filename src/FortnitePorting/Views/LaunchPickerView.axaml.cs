using Avalonia.Input;
using FortnitePorting.Framework;
using FortnitePorting.ViewModels;

namespace FortnitePorting.Views;

public partial class LaunchPickerView : ViewBase<LaunchPickerViewModel>
{
    public LaunchPickerViewModel PickerViewModel => ViewModel;

    public LaunchPickerView()
    {
        InitializeComponent();
    }

    private void OnProfileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel.CanLaunchSelected)
        {
            _ = ViewModel.LaunchSelectedCommand.ExecuteAsync(null);
        }
    }

    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel.CanCancel)
        {
            ViewModel.CancelCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && e.Source is not Avalonia.Controls.TextBox && ViewModel.CanLaunchSelected)
        {
            _ = ViewModel.LaunchSelectedCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }
}
