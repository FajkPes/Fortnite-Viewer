using Avalonia.Controls;
using FortnitePorting.Controls.WrapPanel;
using FortnitePorting.Services;
using FortnitePorting.WindowModels;

namespace FortnitePorting.Controls.Lobby;

public partial class LobbyCosmeticPicker : UserControl
{
    public LobbyCosmeticPicker() => InitializeComponent();

    private void OnItemRealized(object? sender, ItemRealizedEventArgs e)
    {
        if (e.Item is not LobbyCatalogOption { Icon: null } opt) return;
        if (DataContext is ModelPreviewWindowModel vm)
            vm.EnsureOptionIconLoaded(opt);
    }
}
