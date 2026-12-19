using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel vm) return;

        vm.OpenServerEditorAsync = OpenServerEditorAsync;
        vm.OpenTunnelEditorAsync = OpenTunnelEditorAsync;
        vm.ConfirmDeleteAsync = ConfirmDeleteAsync;
        vm.CopyToClipboardAsync = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        vm.PickSaveJsonPathAsync = PickSaveJsonPathAsync;
        vm.PickOpenJsonPathAsync = PickOpenJsonPathAsync;
        vm.PickOpenKeyPathAsync = PickOpenKeyPathAsync;
        vm.PickSaveKeyPathAsync = PickSaveKeyPathAsync;

        TopologyCanvasControl.ServerClicked += s => vm.FocusTopologyServer(s);
        TopologyCanvasControl.TunnelClicked += t => vm.FocusTopologyTunnel(t);
    }

    private async Task<Server?> OpenServerEditorAsync(Server server, bool isNew, AppSettings settings)
    {
        var sshClient = (DataContext as MainWindowViewModel)?.SshClient ?? new SshMasterClient();
        var editorVm = new ServerEditorViewModel(server, isNew, settings, sshClient);
        var dialog = new ServerEditorWindow { DataContext = editorVm };
        return await dialog.ShowDialog<Server?>(this);
    }

    private async Task<Tunnel?> OpenTunnelEditorAsync(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> existingTunnels,
        AppSettings settings)
    {
        TunnelOrchestrator orchestrator;
        if (DataContext is MainWindowViewModel mainVm)
        {
            orchestrator = mainVm.TunnelOrchestrator;
        }
        else
        {
            var db = new AppDatabase();
            orchestrator = new TunnelOrchestrator(new SshMasterClient(), new ServerRepository(db), new TunnelRepository(db));
        }

        var editorVm = new TunnelEditorViewModel(servers, existingTunnels, settings, orchestrator);
        var dialog = new TunnelEditorWindow { DataContext = editorVm };
        return await dialog.ShowDialog<Tunnel?>(this);
    }

    private async Task<bool> ConfirmDeleteAsync(string message)
    {
        var dialog = new Window
        {
            Title = "Подтверждение",
            Width = 400,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };

        var confirmBtn = new Button { Content = "Удалить", Margin = new(8, 0, 0, 0) };
        var cancelBtn = new Button { Content = "Отмена" };
        confirmBtn.Click += (_, _) => dialog.Close(true);
        cancelBtn.Click += (_, _) => dialog.Close(false);

        dialog.Content = new StackPanel
        {
            Margin = new(16),
            Spacing = 16,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancelBtn, confirmBtn }
                }
            }
        };

        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<string?> PickSaveJsonPathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт базы в JSON",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] }
            ]
        });
        return file?.Path.LocalPath;
    }

    private async Task<string?> PickOpenJsonPathAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Импорт базы из JSON",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] }
            ]
        });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    private async Task<string?> PickOpenKeyPathAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите приватный SSH-ключ",
            AllowMultiple = false
        });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    private async Task<string?> PickSaveKeyPathAsync(string suggestedName)
    {
        var options = new FilePickerSaveOptions
        {
            Title = "Куда сохранить новый приватный SSH-ключ (рядом создастся .pub)",
            SuggestedFileName = suggestedName,
            ShowOverwritePrompt = true
        };

        var sshDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".ssh");
        if (Directory.Exists(sshDir))
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(sshDir);

        var file = await StorageProvider.SaveFilePickerAsync(options);
        return file?.Path.LocalPath;
    }

    private void OnServersGridTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.SelectedServer is not null)
            vm.InspectorTabIndex = 0;
    }

    private void OnTunnelsGridTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.SelectedTunnel is not null)
            vm.InspectorTabIndex = 1;
    }

    private void OnResetTopologyLayoutClick(object? sender, RoutedEventArgs e)
    {
        TopologyCanvasControl.ResetAutoLayout();
    }
}
