using Avalonia.Controls;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class RouteChainEditorWindow : Window
{
    public RouteChainEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is RouteChainEditorViewModel vm)
            vm.CloseRequested += chain => Close(chain);
    }
}
