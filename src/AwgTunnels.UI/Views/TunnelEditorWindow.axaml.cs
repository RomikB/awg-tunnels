using Avalonia.Controls;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class TunnelEditorWindow : Window
{
    public TunnelEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is TunnelEditorViewModel vm)
            vm.CloseRequested += result => Close(result);
    }
}
