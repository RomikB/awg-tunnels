using Avalonia.Controls;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class ServerEditorWindow : Window
{
    public ServerEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ServerEditorViewModel vm)
        {
            vm.CopyToClipboardAsync = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
            vm.CloseRequested += result => Close(result);
        }
    }
}
