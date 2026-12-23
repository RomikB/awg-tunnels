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
        vm.OpenIngressNodeEditorAsync = OpenIngressNodeEditorAsync;
        vm.OpenIngressClientEditorAsync = OpenIngressClientEditorAsync;
        vm.OpenRouteChainEditorAsync = OpenRouteChainEditorAsync;
        vm.OpenRouteFinderAsync = OpenRouteFinderAsync;
        vm.OpenClientQrWindowAsync = OpenClientQrWindowAsync;
        vm.ConfirmDeleteAsync = ConfirmDeleteAsync;
        vm.CopyToClipboardAsync = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        vm.PickSaveJsonPathAsync = PickSaveJsonPathAsync;
        vm.PickOpenJsonPathAsync = PickOpenJsonPathAsync;
        vm.PickOpenKeyPathAsync = PickOpenKeyPathAsync;
        vm.PickSaveKeyPathAsync = PickSaveKeyPathAsync;
        vm.PickSaveConfPathAsync = PickSaveConfPathAsync;

        TopologyCanvasControl.ServerClicked += s => vm.FocusTopologyServer(s);
        TopologyCanvasControl.TunnelClicked += t => vm.FocusTopologyTunnel(t);
        TopologyCanvasControl.NodePositionChanged += (s, x, y) => _ = vm.SaveTopologyNodePositionAsync(s, x, y);
        TopologyCanvasControl.LayoutResetRequested += () => _ = vm.ResetTopologyPositionsAsync();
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

    private async Task<IngressNode?> OpenIngressNodeEditorAsync(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> existingTunnels,
        IReadOnlyList<IngressNode> existingNodes,
        AppSettings settings,
        IngressNode? editingNode)
    {
        if (DataContext is not MainWindowViewModel mainVm) return null;
        var editorVm = new IngressNodeEditorViewModel(servers, existingTunnels, existingNodes, settings, mainVm.IngressOrchestrator, editingNode);
        var dialog = new IngressNodeEditorWindow { DataContext = editorVm };
        return await dialog.ShowDialog<IngressNode?>(this);
    }

    private async Task<IngressClient?> OpenIngressClientEditorAsync(
        IngressNode node,
        Server server,
        IReadOnlyList<IngressClient> existingClients,
        AppSettings settings,
        IngressClient? editingClient)
    {
        if (DataContext is not MainWindowViewModel mainVm) return null;
        var editorVm = new IngressClientEditorViewModel(node, server, existingClients, settings, mainVm.IngressOrchestrator, editingClient, mainVm.CopyToClipboardAsync);
        var dialog = new IngressClientEditorWindow { DataContext = editorVm };
        return await dialog.ShowDialog<IngressClient?>(this);
    }

    private async Task<RouteChain?> OpenRouteChainEditorAsync(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> tunnels,
        IReadOnlyList<IngressNode> ingressNodes,
        RouteChain? editingChain,
        RouteFinderSelection? initialSelection)
    {
        if (DataContext is not MainWindowViewModel mainVm) return null;
        var editorVm = new RouteChainEditorViewModel(servers, tunnels, ingressNodes, mainVm.RouteChainRepo, editingChain, initialSelection);
        var dialog = new RouteChainEditorWindow { DataContext = editorVm };
        return await dialog.ShowDialog<RouteChain?>(this);
    }

    private async Task<RouteFinderSelection?> OpenRouteFinderAsync(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> tunnels,
        IReadOnlyList<IngressNode> ingressNodes,
        IReadOnlyCollection<Guid> occupiedIngressNodeIds,
        Guid? initialStartServerId,
        Guid? initialEndServerId)
    {
        var finderVm = new RouteFinderViewModel(servers, tunnels, ingressNodes, occupiedIngressNodeIds, initialStartServerId, initialEndServerId);
        var dialog = new RouteFinderWindow { DataContext = finderVm };
        return await dialog.ShowDialog<RouteFinderSelection?>(this);
    }

    private async Task OpenClientQrWindowAsync(string clientName, string nodeInterfaceName, string serverSlug, string configText)
    {
        var qrVm = new ClientQrViewModel(
            clientName,
            nodeInterfaceName,
            serverSlug,
            configText,
            text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask,
            PickSaveConfPathAsync);
        var dialog = new ClientQrWindow { DataContext = qrVm };
        await dialog.ShowDialog(this);
    }

    private async Task<string?> PickSaveConfPathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить конфигурацию WireGuard",
            SuggestedFileName = suggestedName,
            DefaultExtension = "conf",
            FileTypeChoices =
            [
                new FilePickerFileType("WireGuard Config") { Patterns = ["*.conf"] }
            ]
        });
        return file?.Path.LocalPath;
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
