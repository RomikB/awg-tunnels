using Avalonia.Controls;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class ClientQrWindow : Window
{
    public ClientQrWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ClientQrViewModel vm)
            vm.CloseRequested += Close;
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}
