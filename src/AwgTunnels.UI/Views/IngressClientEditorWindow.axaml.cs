using Avalonia.Controls;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class IngressClientEditorWindow : Window
{
    public IngressClientEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is IngressClientEditorViewModel vm)
            vm.CloseRequested += client => Close(client);
    }
}
