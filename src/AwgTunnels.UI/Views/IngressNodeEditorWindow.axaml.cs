using Avalonia.Controls;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class IngressNodeEditorWindow : Window
{
    public IngressNodeEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is IngressNodeEditorViewModel vm)
            vm.CloseRequested += node => Close(node);
    }
}
