using Avalonia.Controls;
using Avalonia.Input;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class RouteFinderWindow : Window
{
    public RouteFinderWindow()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is RouteFinderViewModel vm)
            vm.CloseRequested += selection => Close(selection);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close(null);
    }
}
