using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using AwgTunnels.UI.ViewModels;
using AwgTunnels.UI.Views;

namespace AwgTunnels.UI;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var db = new AppDatabase();
            var serverRepo = new ServerRepository(db);
            var settingsRepo = new SettingsRepository(db);
            var tunnelRepo = new TunnelRepository(db);
            var ingressRepo = new IngressRepository(db);
            var routeChainRepo = new RouteChainRepository(db);
            var benchmarkRepo = new BenchmarkRepository(db);
            var transferService = new WorkspaceTransferService(serverRepo, settingsRepo, tunnelRepo, ingressRepo, routeChainRepo);
            var sshClient = new SshMasterClient();
            var tunnelOrchestrator = new TunnelOrchestrator(sshClient, serverRepo, tunnelRepo);
            var ingressOrchestrator = new IngressOrchestrator(sshClient, serverRepo, ingressRepo, routeChainRepo);
            var routingOrchestrator = new RoutingOrchestrator(sshClient, serverRepo, tunnelRepo, ingressRepo, routeChainRepo);
            var benchmarkOrchestrator = new BenchmarkOrchestrator(sshClient, benchmarkRepo);

            var vm = new MainWindowViewModel(
                db,
                serverRepo,
                settingsRepo,
                tunnelRepo,
                ingressRepo,
                routeChainRepo,
                benchmarkRepo,
                transferService,
                sshClient,
                tunnelOrchestrator,
                ingressOrchestrator,
                routingOrchestrator,
                benchmarkOrchestrator,
                ApplyTheme);

            var mainWindow = new MainWindow
            {
                DataContext = vm
            };

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) => sshClient.Dispose();
            mainWindow.Opened += async (_, _) => await vm.LoadAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme(string themeName)
    {
        RequestedThemeVariant = string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase)
            ? ThemeVariant.Light
            : ThemeVariant.Dark;
    }
}
