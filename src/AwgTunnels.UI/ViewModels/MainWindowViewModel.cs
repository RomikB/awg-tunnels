using System.Collections.ObjectModel;
using Avalonia.Threading;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public enum AppSection
{
    Dashboard,
    Topology,
    Clients,
    Routes,
    Benchmarks,
    Settings
}

public sealed partial class BenchmarkDirectionOption : ObservableObject
{
    public BenchmarkDirectionMode Mode { get; }

    [ObservableProperty]
    private string _label = string.Empty;

    public BenchmarkDirectionOption(BenchmarkDirectionMode mode, string label)
    {
        Mode = mode;
        _label = label;
    }
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppDatabase _db;
    private readonly ServerRepository _serverRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly TunnelRepository _tunnelRepo;
    private readonly IngressRepository _ingressRepo;
    private readonly RouteChainRepository _routeChainRepo;
    private readonly BenchmarkRepository _benchmarkRepo;
    private readonly WorkspaceTransferService _transferService;
    private readonly ISshMasterClient _sshClient;
    private readonly TunnelOrchestrator _tunnelOrchestrator;
    private readonly IngressOrchestrator _ingressOrchestrator;
    private readonly RoutingOrchestrator _routingOrchestrator;
    private readonly BenchmarkOrchestrator _benchmarkOrchestrator;
    private readonly Action<string> _applyTheme;

    private readonly List<ServerItemViewModel> _allServers = [];
    private readonly List<TunnelItemViewModel> _allTunnels = [];
    private readonly List<IngressNodeItemViewModel> _allIngressNodes = [];
    private readonly List<IngressClient> _allIngressClients = [];
    private readonly List<RouteChain> _allRouteChains = [];
    private readonly List<BenchmarkRunItemViewModel> _allBenchmarks = [];
    private readonly Dictionary<Guid, Dictionary<string, WgInterfaceStatus>> _lastIngressIfacesByServer = [];
    private readonly HashSet<Guid> _pendingClearServerIds = [];
    private CancellationTokenSource? _benchmarkCts;
    private bool _isFiltering;

    [ObservableProperty] private AppSection _activeSection = AppSection.Dashboard;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private ServerItemViewModel? _selectedServer;
    [ObservableProperty] private TunnelItemViewModel? _selectedTunnel;
    [ObservableProperty] private int _inspectorTabIndex;
    [ObservableProperty] private bool _topologySelectionIsTunnel;
    [ObservableProperty] private string _statusBanner = "Готово";
    [ObservableProperty] private bool _isBusy;

    // Global SSH settings
    [ObservableProperty] private string _sshUsername = "awg-agent";
    [ObservableProperty] private int _sshAuthModeIndex;
    [ObservableProperty] private string _sshPrivateKeyPath = string.Empty;
    [ObservableProperty] private string _sshPrivateKeyText = string.Empty;
    [ObservableProperty] private string _sshKeyPassphrase = string.Empty;
    [ObservableProperty] private string _sshPublicKeyPreview = string.Empty;
    [ObservableProperty] private bool _hasSshPublicKey;

    // Pools & Theme
    [ObservableProperty] private string _ipv4PoolCidr = "10.200.0.0/16";
    [ObservableProperty] private string _ingressIpv4PoolCidr = "10.210.0.0/16";
    [ObservableProperty] private string _ipv6PoolPrefix = string.Empty;
    [ObservableProperty] private string _ingressIpv6PoolPrefix = string.Empty;
    [ObservableProperty] private string _defaultClientDnsV4 = "1.1.1.1";
    [ObservableProperty] private string _defaultClientDnsV6 = "2606:4700:4700::1111";
    [ObservableProperty] private int _portRangeStart = 51820;
    [ObservableProperty] private int _portRangeEnd = 52820;
    [ObservableProperty] private int _themeIndex;
    [ObservableProperty] private bool _includeSecretsInExport;

    // AmneziaWG generation settings
    [ObservableProperty] private int _defaultAwgVersionIndex; // 0: 3.1 (default), 1: 2.0
    [ObservableProperty] private int _awgJcMin = 3;
    [ObservableProperty] private int _awgJcMax = 6;
    [ObservableProperty] private int _awgJminMin = 40;
    [ObservableProperty] private int _awgJminMax = 80;
    [ObservableProperty] private int _awgJmaxMin = 120;
    [ObservableProperty] private int _awgJmaxMax = 300;
    [ObservableProperty] private int _awgSPaddingMin = 15;
    [ObservableProperty] private int _awgSPaddingMax = 64;
    [ObservableProperty] private int _awgS4Min = 12;
    [ObservableProperty] private int _awgS4Max = 28;
    [ObservableProperty] private string _defaultAwgMtuText = "1360";
    [ObservableProperty] private string _awgDefaultI1 = string.Empty;
    [ObservableProperty] private bool _awgDefaultRandomTrailers;
    [ObservableProperty] private bool _awgDefaultDisableCookies;
    [ObservableProperty] private string _awgDefaultContentPaddingAddition = string.Empty;

    // Ingress & Clients (Phase 3)
    [ObservableProperty] private IngressNodeItemViewModel? _selectedIngressNode;
    [ObservableProperty] private string _ingressServerFilter = "Все серверы";
    [ObservableProperty] private string _selectedIngressNodeSummary = "Выберите входной узел выше.";

    // Routes & Topology Highlights (Phase 4)
    [ObservableProperty] private RouteChainItemViewModel? _selectedRouteChain;
    [ObservableProperty] private TopologyRouteHighlightOption? _selectedTopologyRouteHighlight;
    [ObservableProperty] private RouteChainHighlight? _highlightedTopologyRoute;
    [ObservableProperty] private IReadOnlySet<Guid> _ingressServerIds = new HashSet<Guid>();
    [ObservableProperty] private IReadOnlySet<Guid> _exitServerIds = new HashSet<Guid>();
    [ObservableProperty] private bool _hasPendingRouteChanges;
    [ObservableProperty] private string _routeWarningsText = string.Empty;
    public bool HasRouteWarnings => !string.IsNullOrWhiteSpace(RouteWarningsText);

    // Benchmarks (Stage 4: iperf3)
    [ObservableProperty] private TunnelItemViewModel? _selectedBenchmarkTunnel;
    [ObservableProperty] private BenchmarkPreset? _selectedBenchmarkPreset;
    [ObservableProperty] private string _selectedPresetDescription = string.Empty;
    [ObservableProperty] private bool _swapBenchmarkRoles;
    [ObservableProperty] private bool _canSwapBenchmarkRoles = true;
    [ObservableProperty] private string _benchmarkRolesSummary = "Выберите туннель.";
    [ObservableProperty] private int _benchmarkAddressFamilyIndex; // 0: v4, 1: v6
    [ObservableProperty] private BenchmarkDirectionOption _selectedBenchmarkDirection;
    [ObservableProperty] private int _benchmarkProtocolIndex; // 0: TCP, 1: UDP
    [ObservableProperty] private int _benchmarkDurationSeconds = 5;
    [ObservableProperty] private int _benchmarkParallelStreams = 1;
    [ObservableProperty] private string _benchmarkPacketSizesText = string.Empty;
    [ObservableProperty] private string _benchmarkTargetBitratesText = string.Empty;
    [ObservableProperty] private bool _filterBenchmarksBySelectedTunnel;
    [ObservableProperty] private bool _isBenchmarkRunning;
    [ObservableProperty] private string _benchmarkProgressText = "Готово к запуску";
    [ObservableProperty] private string _benchmarkErrorText = string.Empty;

    public IReadOnlyList<BenchmarkPreset> BenchmarkPresetList { get; } = BenchmarkPresets.All;
    public ObservableCollection<BenchmarkDirectionOption> BenchmarkDirectionOptions { get; } =
    [
        new(BenchmarkDirectionMode.Forward, "A → B (от клиента к серверу)"),
        new(BenchmarkDirectionMode.Reverse, "B → A (reverse -R)"),
        new(BenchmarkDirectionMode.BothSequential, "Обе стороны по очереди"),
        new(BenchmarkDirectionMode.Bidir, "Одновременно (bidir)")
    ];
    public ObservableCollection<ServerItemViewModel> Servers { get; } = [];
    public ObservableCollection<TunnelItemViewModel> Tunnels { get; } = [];
    public ObservableCollection<IngressNodeItemViewModel> IngressNodes { get; } = [];
    public ObservableCollection<IngressClientItemViewModel> SelectedNodeClients { get; } = [];
    public ObservableCollection<string> IngressServerFilterOptions { get; } = ["Все серверы"];
    public ObservableCollection<RouteChainItemViewModel> RouteChains { get; } = [];
    public ObservableCollection<TopologyRouteHighlightOption> TopologyRouteHighlightOptions { get; } = [new("Без подсветки", null)];
    public ObservableCollection<BenchmarkRunItemViewModel> BenchmarkRuns { get; } = [];
    public ObservableCollection<CommandLogEntry> CommandLogs { get; } = [];

    public bool HasBenchmarkError => !string.IsNullOrWhiteSpace(BenchmarkErrorText);
    public bool HasPresetDescription => !string.IsNullOrWhiteSpace(SelectedPresetDescription);

    public int TotalServersCount => _allServers.Count;
    public int OnlineServersCount => _allServers.Count(s => s.Status == ServerStatus.Online);
    public int ErrorServersCount => _allServers.Count(s => s.Status == ServerStatus.Error);
    public int TotalTunnelsCount => _allTunnels.Count;
    public int UpTunnelsCount => _allTunnels.Count(t => t.State == TunnelLiveState.Up);
    public string DatabasePath => _db.DbPath;
    public string ManualKeygenCommand => SshKeyService.ManualKeygenCommand;

    public bool IsSshKeyFileMode => SshAuthModeIndex == 0;
    public bool IsSshInlineKeyMode => SshAuthModeIndex == 1;

    public bool IsDashboardActive => ActiveSection == AppSection.Dashboard;
    public bool IsTopologyActive => ActiveSection == AppSection.Topology;
    public bool IsClientsActive => ActiveSection == AppSection.Clients;
    public bool IsRoutesActive => ActiveSection == AppSection.Routes;
    public bool IsBenchmarksActive => ActiveSection == AppSection.Benchmarks;
    public bool IsSettingsActive => ActiveSection == AppSection.Settings;
    public bool HasSelectedServer => SelectedServer is not null;
    public bool HasSelectedTunnel => SelectedTunnel is not null;
    public bool HasSelectedIngressNode => SelectedIngressNode is not null;
    public bool CanAddIngressClient =>
        SelectedIngressNode is not null &&
        (SelectedIngressNode.Model.Direction != IngressDirection.OutboundInitiator ||
         !_allIngressClients.Any(c => c.IngressNodeId == SelectedIngressNode.Id));
    public bool ShowTopologyServerDetails => !TopologySelectionIsTunnel && SelectedServer is not null;
    public bool ShowTopologyTunnelDetails => TopologySelectionIsTunnel && SelectedTunnel is not null;
    public bool ShowTopologyEmptyDetails => !ShowTopologyServerDetails && !ShowTopologyTunnelDetails;

    public ISshMasterClient SshClient => _sshClient;
    public TunnelOrchestrator TunnelOrchestrator => _tunnelOrchestrator;
    public IngressOrchestrator IngressOrchestrator => _ingressOrchestrator;
    public RoutingOrchestrator RoutingOrchestrator => _routingOrchestrator;
    public RouteChainRepository RouteChainRepo => _routeChainRepo;

    // UI dialog/clipboard hooks wired by MainWindow code-behind
    public Func<Server, bool, AppSettings, Task<Server?>>? OpenServerEditorAsync { get; set; }
    public Func<IReadOnlyList<Server>, IReadOnlyList<Tunnel>, AppSettings, Task<Tunnel?>>? OpenTunnelEditorAsync { get; set; }
    public Func<IReadOnlyList<Server>, IReadOnlyList<Tunnel>, IReadOnlyList<IngressNode>, AppSettings, IngressNode?, Task<IngressNode?>>? OpenIngressNodeEditorAsync { get; set; }
    public Func<IngressNode, Server, IReadOnlyList<IngressClient>, AppSettings, IngressClient?, Task<IngressClient?>>? OpenIngressClientEditorAsync { get; set; }
    public Func<IReadOnlyList<Server>, IReadOnlyList<Tunnel>, IReadOnlyList<IngressNode>, RouteChain?, RouteFinderSelection?, Task<RouteChain?>>? OpenRouteChainEditorAsync { get; set; }
    public Func<IReadOnlyList<Server>, IReadOnlyList<Tunnel>, IReadOnlyList<IngressNode>, IReadOnlyCollection<Guid>, Guid?, Guid?, Task<RouteFinderSelection?>>? OpenRouteFinderAsync { get; set; }
    public Func<string, string, string, string, Task>? OpenClientQrWindowAsync { get; set; }
    public Func<string, Task<bool>>? ConfirmDeleteAsync { get; set; }
    public Func<string, Task>? CopyToClipboardAsync { get; set; }
    public Func<string, Task<string?>>? PickSaveJsonPathAsync { get; set; }
    public Func<Task<string?>>? PickOpenJsonPathAsync { get; set; }
    public Func<Task<string?>>? PickOpenKeyPathAsync { get; set; }
    public Func<string, Task<string?>>? PickSaveKeyPathAsync { get; set; }
    public Func<string, Task<string?>>? PickSaveConfPathAsync { get; set; }

    public MainWindowViewModel(
        AppDatabase db,
        ServerRepository serverRepo,
        SettingsRepository settingsRepo,
        TunnelRepository tunnelRepo,
        IngressRepository ingressRepo,
        RouteChainRepository routeChainRepo,
        BenchmarkRepository benchmarkRepo,
        WorkspaceTransferService transferService,
        ISshMasterClient sshClient,
        TunnelOrchestrator tunnelOrchestrator,
        IngressOrchestrator ingressOrchestrator,
        RoutingOrchestrator routingOrchestrator,
        BenchmarkOrchestrator benchmarkOrchestrator,
        Action<string> applyTheme)
    {
        _db = db;
        _serverRepo = serverRepo;
        _settingsRepo = settingsRepo;
        _tunnelRepo = tunnelRepo;
        _ingressRepo = ingressRepo;
        _routeChainRepo = routeChainRepo;
        _benchmarkRepo = benchmarkRepo;
        _transferService = transferService;
        _sshClient = sshClient;
        _tunnelOrchestrator = tunnelOrchestrator;
        _ingressOrchestrator = ingressOrchestrator;
        _routingOrchestrator = routingOrchestrator;
        _benchmarkOrchestrator = benchmarkOrchestrator;
        _applyTheme = applyTheme;
        _selectedBenchmarkDirection = BenchmarkDirectionOptions[2];

        _sshClient.CommandLogged += OnCommandLogged;
    }

    partial void OnActiveSectionChanged(AppSection value)
    {
        OnPropertyChanged(nameof(IsDashboardActive));
        OnPropertyChanged(nameof(IsTopologyActive));
        OnPropertyChanged(nameof(IsClientsActive));
        OnPropertyChanged(nameof(IsRoutesActive));
        OnPropertyChanged(nameof(IsBenchmarksActive));
        OnPropertyChanged(nameof(IsSettingsActive));
    }

    partial void OnSelectedTopologyRouteHighlightChanged(TopologyRouteHighlightOption? value)
    {
        HighlightedTopologyRoute = value?.Highlight;
    }

    partial void OnRouteWarningsTextChanged(string value) =>
        OnPropertyChanged(nameof(HasRouteWarnings));

    partial void OnSelectedIngressNodeChanged(IngressNodeItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedIngressNode));
        OnPropertyChanged(nameof(CanAddIngressClient));
        RefreshSelectedNodeClients();
    }

    partial void OnIngressServerFilterChanged(string value)
    {
        if (!_isFiltering)
            ApplyIngressFilter();
    }

    partial void OnSshAuthModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsSshKeyFileMode));
        OnPropertyChanged(nameof(IsSshInlineKeyMode));
        RefreshPublicKeyPreview();
    }

    partial void OnSshPrivateKeyPathChanged(string value) => RefreshPublicKeyPreview();
    partial void OnSshPrivateKeyTextChanged(string value) => RefreshPublicKeyPreview();
    partial void OnSshKeyPassphraseChanged(string value) => RefreshPublicKeyPreview();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedServerChanged(ServerItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedServer));
        if (!_isFiltering && value is not null)
        {
            TopologySelectionIsTunnel = false;
            if (InspectorTabIndex != 0)
                InspectorTabIndex = 0;
        }
        NotifyTopologySelectionFlags();
    }

    partial void OnSelectedTunnelChanged(TunnelItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedTunnel));
        if (!_isFiltering && value is not null)
        {
            TopologySelectionIsTunnel = true;
            if (InspectorTabIndex != 1)
                InspectorTabIndex = 1;
        }
        NotifyTopologySelectionFlags();
    }

    partial void OnTopologySelectionIsTunnelChanged(bool value) =>
        NotifyTopologySelectionFlags();

    public void FocusTopologyServer(ServerItemViewModel? server)
    {
        if (server is null) return;
        SelectedServer = server;
        TopologySelectionIsTunnel = false;
    }

    public void FocusTopologyTunnel(TunnelItemViewModel? tunnel)
    {
        if (tunnel is null) return;
        SelectedTunnel = tunnel;
        TopologySelectionIsTunnel = true;
    }

    public async Task SaveTopologyNodePositionAsync(ServerItemViewModel server, double x, double y)
    {
        server.Model.TopologyX = x;
        server.Model.TopologyY = y;
        try
        {
            await _serverRepo.UpdateTopologyPositionAsync(server.Id, x, y);
        }
        catch (Exception ex)
        {
            StatusBanner = $"Не удалось сохранить позицию '{server.Slug}': {ex.Message}";
        }
    }

    public async Task ResetTopologyPositionsAsync()
    {
        foreach (var s in _allServers)
        {
            s.Model.TopologyX = null;
            s.Model.TopologyY = null;
        }

        try
        {
            await _serverRepo.ClearAllTopologyPositionsAsync();
        }
        catch (Exception ex)
        {
            StatusBanner = $"Не удалось сбросить сохранённые позиции: {ex.Message}";
        }
    }

    private void NotifyTopologySelectionFlags()
    {
        OnPropertyChanged(nameof(ShowTopologyServerDetails));
        OnPropertyChanged(nameof(ShowTopologyTunnelDetails));
        OnPropertyChanged(nameof(ShowTopologyEmptyDetails));
    }

    partial void OnBenchmarkErrorTextChanged(string value) =>
        OnPropertyChanged(nameof(HasBenchmarkError));

    partial void OnSelectedPresetDescriptionChanged(string value) =>
        OnPropertyChanged(nameof(HasPresetDescription));

    partial void OnSelectedBenchmarkPresetChanged(BenchmarkPreset? value)
    {
        if (value is null)
        {
            SelectedPresetDescription = string.Empty;
            return;
        }

        SelectedPresetDescription = value.Description;
        BenchmarkProtocolIndex = value.Protocol == BenchmarkProtocol.Udp ? 1 : 0;
        SelectedBenchmarkDirection = BenchmarkDirectionOptions.First(o => o.Mode == value.DirectionMode);
        BenchmarkDurationSeconds = value.DurationSeconds;
        BenchmarkParallelStreams = value.ParallelStreams;
        BenchmarkPacketSizesText = value.PacketSizesText;
        BenchmarkTargetBitratesText = value.TargetBitratesText;
    }

    partial void OnSelectedBenchmarkTunnelChanged(TunnelItemViewModel? value)
    {
        RefreshBenchmarkRoleAndDirectionLabels();
        if (FilterBenchmarksBySelectedTunnel)
            ApplyBenchmarkFilter();
    }

    partial void OnBenchmarkAddressFamilyIndexChanged(int value) =>
        RefreshBenchmarkRoleAndDirectionLabels();

    partial void OnSwapBenchmarkRolesChanged(bool value) =>
        RefreshBenchmarkRoleAndDirectionLabels();

    partial void OnFilterBenchmarksBySelectedTunnelChanged(bool value) =>
        ApplyBenchmarkFilter();

    [RelayCommand]
    private void Navigate(string section)
    {
        ActiveSection = section switch
        {
            "Topology" => AppSection.Topology,
            "Clients" => AppSection.Clients,
            "Routes" => AppSection.Routes,
            "Benchmarks" => AppSection.Benchmarks,
            "Settings" => AppSection.Settings,
            _ => AppSection.Dashboard
        };
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            await _db.InitializeAsync();
            var settings = await _settingsRepo.GetAsync();
            LoadSettingsToVm(settings);
            _applyTheme(settings.ThemeVariant);

            var dbServers = await _serverRepo.GetAllAsync();
            _allServers.Clear();
            foreach (var s in dbServers)
                _allServers.Add(new ServerItemViewModel(s, settings.SshUsername));

            var dbTunnels = await _tunnelRepo.GetAllAsync();
            var latestBenchmarks = await _benchmarkRepo.GetLatestByTunnelMapAsync();
            _allTunnels.Clear();
            foreach (var t in dbTunnels)
            {
                var (slugA, slugB) = ResolveSlugs(t);
                var tvm = new TunnelItemViewModel(t, slugA, slugB);
                if (latestBenchmarks.TryGetValue(t.Id, out var latest))
                    tvm.ApplyLatestBenchmark(latest);
                _allTunnels.Add(tvm);
            }

            var recentRuns = await _benchmarkRepo.GetRecentAsync(200);
            _allBenchmarks.Clear();
            foreach (var run in recentRuns)
            {
                var (slugA, slugB) = ResolveTunnelServerSlugs(run.TunnelId);
                _allBenchmarks.Add(new BenchmarkRunItemViewModel(run, ResolveTunnelLabel(run.TunnelId), slugA, slugB));
            }

            _allIngressClients.Clear();
            _allIngressClients.AddRange(await _ingressRepo.GetAllClientsAsync());
            _allRouteChains.Clear();
            _allRouteChains.AddRange(await _routeChainRepo.GetAllAsync());

            var dbIngressNodes = await _ingressRepo.GetAllNodesAsync();
            _allIngressNodes.Clear();
            foreach (var node in dbIngressNodes)
            {
                var server = _allServers.FirstOrDefault(s => s.Id == node.ServerId)?.Model;
                var total = _allIngressClients.Count(c => c.IngressNodeId == node.Id);
                var active = _allIngressClients.Count(c => c.IngressNodeId == node.Id && c.IsEnabled);
                var peerEp = _allIngressClients.FirstOrDefault(c => c.IngressNodeId == node.Id)?.RemoteEndpoint;
                var nodeVm = new IngressNodeItemViewModel(node, server, total, active, peerEp);
                nodeVm.RouteSummary = FormatRouteSummaryForNode(node.Id);
                _allIngressNodes.Add(nodeVm);
            }

            ApplyFilter();
            RefreshIngressServerFilterOptions();
            ApplyIngressFilter();
            RebuildRouteChainsViewModels();
            RefreshBenchmarkRoleAndDirectionLabels();
            ApplyBenchmarkFilter();
            UpdateCounts();
            StatusBanner = $"Загружено серверов: {_allServers.Count}, туннелей: {_allTunnels.Count}, входных узлов: {_allIngressNodes.Count}, маршрутов: {_allRouteChains.Count}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка загрузки БД: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task AddServerAsync()
    {
        if (OpenServerEditorAsync is null) return;

        var template = new Server();
        var saved = await OpenServerEditorAsync(template, true, BuildCurrentSettings());
        if (saved is null) return;

        try
        {
            await _serverRepo.UpsertAsync(saved);
            var vm = new ServerItemViewModel(saved, SshUsername);
            if (saved.LastCheckedUtc.HasValue && !string.IsNullOrWhiteSpace(saved.MasterVersion))
                vm.Status = ServerStatus.Online;

            _allServers.Add(vm);
            ApplyFilter();
            SelectedServer = vm;
            UpdateCounts();
            StatusBanner = $"Сервер '{saved.Slug}' добавлен.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка сохранения: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task EditServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null || OpenServerEditorAsync is null) return;

        var updated = await OpenServerEditorAsync(item.Model, false, BuildCurrentSettings());
        if (updated is null) return;

        try
        {
            await _serverRepo.UpsertAsync(updated);
            item.UpdateModel(updated, SshUsername);
            RefreshTunnelSlugs();
            ApplyFilter();
            UpdateCounts();
            StatusBanner = $"Сервер '{updated.Slug}' обновлён.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка обновления: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null) return;

        if (ConfirmDeleteAsync is not null)
        {
            var confirmed = await ConfirmDeleteAsync($"Удалить сервер '{item.Slug}' ({item.Name})? Связанные записи туннелей в локальной БД тоже будут удалены.");
            if (!confirmed) return;
        }

        try
        {
            await _serverRepo.DeleteAsync(item.Id);
            _allServers.Remove(item);
            var removedTunnelIds = _allTunnels
                .Where(t => t.Model.ServerAId == item.Id || t.Model.ServerBId == item.Id)
                .Select(t => t.Id)
                .ToHashSet();
            _allTunnels.RemoveAll(t => removedTunnelIds.Contains(t.Id));
            _allBenchmarks.RemoveAll(b => removedTunnelIds.Contains(b.Model.TunnelId));
            var removedNodeIds = _allIngressNodes
                .Where(n => n.ServerId == item.Id)
                .Select(n => n.Id)
                .ToHashSet();
            _allIngressNodes.RemoveAll(n => removedNodeIds.Contains(n.Id));
            _allIngressClients.RemoveAll(c => removedNodeIds.Contains(c.IngressNodeId));
            _allRouteChains.RemoveAll(rc => removedNodeIds.Contains(rc.IngressNodeId));
            _lastIngressIfacesByServer.Remove(item.Id);
            ApplyFilter();
            RefreshIngressServerFilterOptions();
            ApplyIngressFilter();
            RebuildRouteChainsViewModels();
            ApplyBenchmarkFilter();
            UpdateCounts();
            StatusBanner = $"Сервер '{item.Slug}' удалён.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка удаления: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ProbeServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null || item.Status == ServerStatus.Checking) return;

        var settings = BuildCurrentSettings();
        var sshErrors = ServerValidator.ValidateSshSettings(settings);
        if (sshErrors.Count > 0)
        {
            item.Status = ServerStatus.Error;
            item.LastError = string.Join(" ", sshErrors);
            StatusBanner = item.LastError;
            UpdateCounts();
            return;
        }

        item.Status = ServerStatus.Checking;
        item.LastError = null;
        UpdateCounts();

        try
        {
            var info = await _sshClient.ProbeServerAsync(item.Model, settings);
            var now = DateTimeOffset.UtcNow;
            await _serverRepo.UpdateProbeInfoAsync(item.Id, info, now);

            item.Model.MasterVersion = info.Version;
            item.Model.OsName = info.Os;
            item.Model.KernelVersion = info.Kernel;
            item.Model.HasWg = info.Tools?.Wg == true;
            item.Model.HasWgQuick = info.Tools?.WgQuick == true;
            item.Model.HasAwg = info.Tools?.Awg == true;
            item.Model.HasAwgQuick = info.Tools?.AwgQuick == true;
            item.Model.HasIperf3 = info.Tools?.Iperf3 == true;
            item.Model.HasNft = info.Tools?.Nft == true;
            if (!string.IsNullOrWhiteSpace(info.WgPublicKey))
                item.Model.WgPublicKey = info.WgPublicKey;
            if (!string.IsNullOrWhiteSpace(info.AwgPublicKey))
                item.Model.AwgPublicKey = info.AwgPublicKey;
            item.Model.LastCheckedUtc = now;

            item.RefreshFromModel(settings.SshUsername);
            item.Status = ServerStatus.Online;
            StatusBanner = $"[{item.Slug}] ONLINE — awg-master {info.Version}";
        }
        catch (Exception ex)
        {
            item.Status = ServerStatus.Error;
            item.LastError = ex.Message;
            StatusBanner = $"[{item.Slug}] Ошибка: {ex.Message}";
        }
        finally
        {
            UpdateCounts();
        }
    }

    [RelayCommand]
    private async Task ProbeAllServersAsync()
    {
        if (_allServers.Count == 0) return;

        IsBusy = true;
        StatusBanner = $"Опрос {_allServers.Count} серверов...";
        try
        {
            await Task.WhenAll(_allServers.Select(ProbeServerAsync));
            if (_allTunnels.Count > 0)
                await RefreshAllTunnelsCoreAsync();
            StatusBanner = $"Опрос завершён: серверы {OnlineServersCount}/{TotalServersCount}, туннели {UpTunnelsCount}/{TotalTunnelsCount} UP.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SelfUpdateServerAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null) return;

        var settings = BuildCurrentSettings();
        var sshErrors = ServerValidator.ValidateSshSettings(settings);
        if (sshErrors.Count > 0)
        {
            item.LastError = string.Join(" ", sshErrors);
            StatusBanner = item.LastError;
            return;
        }

        try
        {
            StatusBanner = $"[{item.Slug}] Обновление awg-master...";
            var res = await _sshClient.SelfUpdateAsync(item.Model, settings);
            await ProbeServerAsync(item);
            StatusBanner = $"[{item.Slug}] awg-master обновлён: {res.PreviousVersion} → {res.NewVersion}";
        }
        catch (Exception ex)
        {
            item.LastError = ex.Message;
            StatusBanner = $"[{item.Slug}] Ошибка self-update: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SelfUpdateAllServersAsync()
    {
        if (_allServers.Count == 0) return;
        IsBusy = true;
        StatusBanner = $"Обновление awg-master на {_allServers.Count} серверах...";
        try
        {
            await Task.WhenAll(_allServers.Select(SelfUpdateServerAsync));
            StatusBanner = "Обновление awg-master завершено (проверьте лог команд).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EnsureWgKeyAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null) return;

        var settings = BuildCurrentSettings();
        var sshErrors = ServerValidator.ValidateSshSettings(settings);
        if (sshErrors.Count > 0)
        {
            item.LastError = string.Join(" ", sshErrors);
            StatusBanner = item.LastError;
            return;
        }

        try
        {
            StatusBanner = $"[{item.Slug}] Проверка/генерация WG-ключа...";
            var res = await _sshClient.EnsureWgKeyAsync(item.Model, settings);
            if (!string.IsNullOrWhiteSpace(res.PublicKey))
            {
                await _serverRepo.UpdateWgPublicKeyAsync(item.Id, res.PublicKey);
                item.Model.WgPublicKey = res.PublicKey;
                item.RefreshFromModel(settings.SshUsername);
                StatusBanner = res.Created
                    ? $"[{item.Slug}] Создан новый WG-ключ сервера."
                    : $"[{item.Slug}] WG-ключ уже существовал, публичный ключ обновлён.";
            }
        }
        catch (Exception ex)
        {
            item.LastError = ex.Message;
            StatusBanner = $"[{item.Slug}] Ошибка WG-ключа: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task AddTunnelAsync()
    {
        if (OpenTunnelEditorAsync is null) return;
        if (_allServers.Count < 2)
        {
            StatusBanner = "Для создания туннеля нужно минимум 2 сервера.";
            return;
        }

        var servers = _allServers.Select(s => s.Model).ToList();
        var tunnels = _allTunnels.Select(t => t.Model).ToList();
        var created = await OpenTunnelEditorAsync(servers, tunnels, BuildCurrentSettings());
        if (created is null) return;

        var (slugA, slugB) = ResolveSlugs(created);
        var vm = new TunnelItemViewModel(created, slugA, slugB);
        _allTunnels.Add(vm);
        ApplyFilter();
        SelectedTunnel = vm;
        InspectorTabIndex = 1;
        UpdateCounts();
        StatusBanner = $"Туннель {vm.DirectionDisplay} ({vm.InterfacePair}) создан.";

        await RefreshTunnelAsync(vm);
    }

    [RelayCommand]
    private async Task RefreshTunnelAsync(TunnelItemViewModel? item)
    {
        item ??= SelectedTunnel;
        if (item is null || item.State == TunnelLiveState.Checking) return;

        var serverA = _allServers.FirstOrDefault(s => s.Id == item.Model.ServerAId)?.Model;
        var serverB = _allServers.FirstOrDefault(s => s.Id == item.Model.ServerBId)?.Model;
        if (serverA is null || serverB is null)
        {
            item.State = TunnelLiveState.Error;
            item.LastError = "Один из серверов туннеля не найден.";
            UpdateCounts();
            return;
        }

        var settings = BuildCurrentSettings();
        item.State = TunnelLiveState.Checking;
        item.LastError = null;
        UpdateCounts();

        try
        {
            var taskA = _sshClient.GetWgStatusAsync(serverA, settings);
            var taskB = _sshClient.GetWgStatusAsync(serverB, settings);
            await Task.WhenAll(taskA, taskB);

            var ifaceA = taskA.Result.Interfaces.FirstOrDefault(i => i.InterfaceName == item.Model.InterfaceA);
            var ifaceB = taskB.Result.Interfaces.FirstOrDefault(i => i.InterfaceName == item.Model.InterfaceB);
            item.ApplyLiveStatus(ifaceA, ifaceB);

            StatusBanner = $"[{item.DirectionDisplay}] {item.StatusText}";
        }
        catch (Exception ex)
        {
            item.State = TunnelLiveState.Error;
            item.LastError = ex.Message;
            StatusBanner = $"[{item.DirectionDisplay}] Ошибка опроса: {ex.Message}";
        }
        finally
        {
            UpdateCounts();
        }
    }

    [RelayCommand]
    private async Task PingTunnelAsync(TunnelItemViewModel? item)
    {
        item ??= SelectedTunnel;
        if (item is null) return;

        var serverA = _allServers.FirstOrDefault(s => s.Id == item.Model.ServerAId)?.Model;
        if (serverA is null) return;

        try
        {
            StatusBanner = $"[{item.DirectionDisplay}] Пинг IPv4/IPv6...";
            var ping = await _tunnelOrchestrator.PingTunnelAsync(item.Model, serverA, BuildCurrentSettings());
            var measuredUtc = DateTimeOffset.UtcNow;
            item.ApplyPingSummary(ping, measuredUtc);
            await _tunnelRepo.UpdateLastPingAsync(item.Id, item.Model.LastPingV4Ms, item.Model.LastPingV6Ms, measuredUtc);
            if (ping.Ipv4?.Reachable == true || ping.Ipv6?.Reachable == true)
                UpdateCounts();
            StatusBanner = $"[{item.DirectionDisplay}] RTT: {item.RttDisplay}";
        }
        catch (Exception ex)
        {
            item.LastError = ex.Message;
            StatusBanner = $"[{item.DirectionDisplay}] Ошибка пинга: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteTunnelAsync(TunnelItemViewModel? item)
    {
        item ??= SelectedTunnel;
        if (item is null) return;

        if (ConfirmDeleteAsync is not null)
        {
            var confirmed = await ConfirmDeleteAsync($"Удалить туннель {item.DirectionDisplay} ({item.InterfacePair}) с обоих серверов?");
            if (!confirmed) return;
        }

        var serverA = _allServers.FirstOrDefault(s => s.Id == item.Model.ServerAId)?.Model;
        var serverB = _allServers.FirstOrDefault(s => s.Id == item.Model.ServerBId)?.Model;

        try
        {
            var warnings = await _tunnelOrchestrator.DeleteTunnelAsync(item.Model, serverA, serverB, BuildCurrentSettings());
            _allTunnels.Remove(item);
            _allBenchmarks.RemoveAll(b => b.Model.TunnelId == item.Id);
            ApplyFilter();
            ApplyBenchmarkFilter();
            UpdateCounts();

            StatusBanner = warnings.Count == 0
                ? $"Туннель {item.InterfacePair} удалён."
                : $"Туннель удалён из БД с предупреждениями: {string.Join("; ", warnings)}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка удаления туннеля: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task PingAllTunnelsAsync()
    {
        if (_allTunnels.Count == 0) return;
        IsBusy = true;
        StatusBanner = $"Пинг {_allTunnels.Count} туннелей...";
        try
        {
            await Task.WhenAll(_allTunnels.Select(PingTunnelAsync));
            StatusBanner = "Пинг всех туннелей завершён.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAllTunnelsAsync()
    {
        if (_allTunnels.Count == 0) return;
        IsBusy = true;
        try
        {
            await RefreshAllTunnelsCoreAsync();
            StatusBanner = $"Туннели обновлены: {UpTunnelsCount}/{TotalTunnelsCount} UP.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshAllTunnelsCoreAsync()
    {
        var settings = BuildCurrentSettings();
        var serverIds = _allTunnels
            .SelectMany(t => new[] { t.Model.ServerAId, t.Model.ServerBId })
            .Distinct()
            .ToList();

        var statusByServer = new Dictionary<Guid, WgStatusResult>();
        var errorsByServer = new Dictionary<Guid, string>();

        await Task.WhenAll(serverIds.Select(async id =>
        {
            var srv = _allServers.FirstOrDefault(s => s.Id == id)?.Model;
            if (srv is null) return;
            try
            {
                var st = await _sshClient.GetWgStatusAsync(srv, settings);
                lock (statusByServer) statusByServer[id] = st;
            }
            catch (Exception ex)
            {
                lock (errorsByServer) errorsByServer[id] = ex.Message;
            }
        }));

        foreach (var t in _allTunnels)
        {
            if (errorsByServer.TryGetValue(t.Model.ServerAId, out var errA))
            {
                t.State = TunnelLiveState.Error;
                t.LastError = errA;
                continue;
            }
            if (errorsByServer.TryGetValue(t.Model.ServerBId, out var errB))
            {
                t.State = TunnelLiveState.Error;
                t.LastError = errB;
                continue;
            }

            WgInterfaceStatus? ifaceA = null;
            WgInterfaceStatus? ifaceB = null;
            if (statusByServer.TryGetValue(t.Model.ServerAId, out var stA))
                ifaceA = stA.Interfaces.FirstOrDefault(i => i.InterfaceName == t.Model.InterfaceA);
            if (statusByServer.TryGetValue(t.Model.ServerBId, out var stB))
                ifaceB = stB.Interfaces.FirstOrDefault(i => i.InterfaceName == t.Model.InterfaceB);

            t.LastError = null;
            t.ApplyLiveStatus(ifaceA, ifaceB);
        }

        UpdateCounts();
    }

    [RelayCommand]
    private async Task CopyWgPublicKeyAsync(ServerItemViewModel? item)
    {
        item ??= SelectedServer;
        if (item is null || !item.HasWgPublicKey || CopyToClipboardAsync is null) return;

        await CopyToClipboardAsync(item.Model.WgPublicKey!);
        StatusBanner = $"[{item.Slug}] WG PublicKey скопирован в буфер обмена.";
    }

    [RelayCommand]
    private async Task BrowseSshKeyAsync()
    {
        if (PickOpenKeyPathAsync is null) return;
        var path = await PickOpenKeyPathAsync();
        if (!string.IsNullOrWhiteSpace(path))
            SshPrivateKeyPath = path;
    }

    [RelayCommand]
    private async Task GenerateSshKeyAsync()
    {
        try
        {
            var passphrase = string.IsNullOrEmpty(SshKeyPassphrase) ? null : SshKeyPassphrase;

            if (IsSshKeyFileMode)
            {
                if (PickSaveKeyPathAsync is null) return;
                var targetPath = await PickSaveKeyPathAsync("awg_tunnels_ed25519");
                if (string.IsNullOrWhiteSpace(targetPath)) return;

                StatusBanner = "Генерация ed25519 ключа через ssh-keygen...";
                var generated = await SshKeyService.GenerateEd25519KeyFileAsync(targetPath, passphrase);
                SshPrivateKeyPath = generated.PrivateKeyPath;
                SshPublicKeyPreview = generated.PublicKey;
                HasSshPublicKey = true;

                await _settingsRepo.SaveAsync(BuildCurrentSettings());
                StatusBanner = $"Ключ создан и сохранён: {Path.GetFileName(generated.PrivateKeyPath)} (+ .pub)";
            }
            else
            {
                StatusBanner = "Генерация ed25519 ключа через ssh-keygen...";
                var generated = await SshKeyService.GenerateEd25519InlineAsync(passphrase);
                SshPrivateKeyText = generated.PrivateKeyText;
                SshPublicKeyPreview = generated.PublicKey;
                HasSshPublicKey = true;

                await _settingsRepo.SaveAsync(BuildCurrentSettings());
                StatusBanner = "Inline ed25519 ключ создан и сохранён в настройках.";
            }
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка ssh-keygen: {ex.Message} (можно использовать кнопку «Копировать команду ssh-keygen»).";
        }
    }

    [RelayCommand]
    private async Task CopyKeygenCommandAsync()
    {
        if (CopyToClipboardAsync is null) return;
        await CopyToClipboardAsync(SshKeyService.ManualKeygenCommand);
        StatusBanner = "Команда ssh-keygen скопирована в буфер обмена.";
    }

    [RelayCommand]
    private async Task CopySshPublicKeyAsync()
    {
        if (!HasSshPublicKey || CopyToClipboardAsync is null) return;
        await CopyToClipboardAsync(SshPublicKeyPreview);
        StatusBanner = "Публичный SSH-ключ скопирован в буфер обмена.";
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        var settings = BuildCurrentSettings();
        if (string.IsNullOrWhiteSpace(settings.SshUsername))
            settings.SshUsername = "awg-agent";

        await _settingsRepo.SaveAsync(settings);
        _applyTheme(settings.ThemeVariant);
        RefreshPublicKeyPreview();
        foreach (var s in _allServers)
            s.RefreshFromModel(settings.SshUsername);

        StatusBanner = "Настройки сохранены.";
    }

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        if (PickSaveJsonPathAsync is null) return;
        var path = await PickSaveJsonPathAsync("awg-tunnels-export.json");
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var json = await _transferService.ExportToJsonAsync(IncludeSecretsInExport);
            await File.WriteAllTextAsync(path, json);
            StatusBanner = $"Экспортировано в {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка экспорта: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportJsonAsync()
    {
        if (PickOpenJsonPathAsync is null) return;
        var path = await PickOpenJsonPathAsync();
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var json = await File.ReadAllTextAsync(path);
            var summary = await _transferService.ImportFromJsonAsync(json);
            await LoadAsync();
            StatusBanner = $"Импорт: +{summary.ServersAdded}/{summary.ServersUpdated} серверов, +{summary.TunnelsAdded}/{summary.TunnelsUpdated} туннелей, {summary.SkippedInvalid} пропущено.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка импорта: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenTunnelBenchmarks(TunnelItemViewModel? item)
    {
        item ??= SelectedTunnel;
        if (item is not null)
            SelectedBenchmarkTunnel = item;
        ActiveSection = AppSection.Benchmarks;
    }

    [RelayCommand]
    private void ToggleSwapBenchmarkRoles()
    {
        if (!CanSwapBenchmarkRoles)
            return;
        SwapBenchmarkRoles = !SwapBenchmarkRoles;
    }

    [RelayCommand]
    private async Task RunBenchmarkAsync()
    {
        BenchmarkErrorText = string.Empty;

        var targetTunnel = SelectedBenchmarkTunnel;
        if (targetTunnel is null)
        {
            BenchmarkErrorText = "Выберите туннель для тестирования.";
            return;
        }

        var serverA = _allServers.FirstOrDefault(s => s.Id == targetTunnel.Model.ServerAId)?.Model;
        var serverB = _allServers.FirstOrDefault(s => s.Id == targetTunnel.Model.ServerBId)?.Model;
        if (serverA is null || serverB is null)
        {
            BenchmarkErrorText = "Один из серверов выбранного туннеля не найден.";
            return;
        }

        var settings = BuildCurrentSettings();
        var sshErrors = ServerValidator.ValidateSshSettings(settings);
        if (sshErrors.Count > 0)
        {
            BenchmarkErrorText = string.Join(" ", sshErrors);
            return;
        }

        var protocol = BenchmarkProtocolIndex == 1 ? BenchmarkProtocol.Udp : BenchmarkProtocol.Tcp;
        var directionMode = SelectedBenchmarkDirection.Mode;
        var af = BenchmarkAddressFamilyIndex == 1 ? BenchmarkAddressFamily.Ipv6 : BenchmarkAddressFamily.Ipv4;

        var request = new BenchmarkMatrixRequest
        {
            Tunnel = targetTunnel.Model,
            DirectionMode = directionMode,
            Protocol = protocol,
            AddressFamily = af,
            SwapClientServer = SwapBenchmarkRoles,
            DurationSeconds = Math.Clamp(BenchmarkDurationSeconds, 1, 60),
            ParallelStreams = Math.Clamp(BenchmarkParallelStreams, 1, 16),
            PacketLengths = BenchmarkOrchestrator.ParseTokenList(BenchmarkPacketSizesText),
            TargetBitrates = BenchmarkOrchestrator.ParseTokenList(BenchmarkTargetBitratesText)
        };

        var totalSteps = BenchmarkOrchestrator.ExpandMatrix(request).Count;
        _benchmarkCts = new CancellationTokenSource();
        IsBenchmarkRunning = true;
        BenchmarkProgressText = $"Подготовка ({totalSteps} прогон(ов))...";

        var progress = new Progress<string>(msg =>
        {
            BenchmarkProgressText = msg;
            StatusBanner = msg;
        });

        try
        {
            var completed = await _benchmarkOrchestrator.RunMatrixAsync(
                request,
                serverA,
                serverB,
                settings,
                progress,
                run => Dispatcher.UIThread.Post(() =>
                {
                    var label = ResolveTunnelLabel(run.TunnelId);
                    var (slugA, slugB) = ResolveTunnelServerSlugs(run.TunnelId);
                    _allBenchmarks.Insert(0, new BenchmarkRunItemViewModel(run, label, slugA, slugB));
                    targetTunnel.ApplyLatestBenchmark(run);
                    ApplyBenchmarkFilter();
                }),
                _benchmarkCts.Token);

            BenchmarkProgressText = $"Завершено: {completed.Count}/{totalSteps} прогон(ов).";
            StatusBanner = $"iperf3 завершён ({completed.Count}/{totalSteps}).";
        }
        catch (OperationCanceledException)
        {
            BenchmarkProgressText = "Остановлено пользователем.";
            StatusBanner = "iperf3 тест отменён.";
        }
        catch (Exception ex)
        {
            BenchmarkErrorText = ex.Message;
            BenchmarkProgressText = "Ошибка выполнения.";
            StatusBanner = $"iperf3 ошибка: {ex.Message}";
        }
        finally
        {
            _benchmarkCts.Dispose();
            _benchmarkCts = null;
            IsBenchmarkRunning = false;
        }
    }

    [RelayCommand]
    private void CancelBenchmark() => _benchmarkCts?.Cancel();

    [RelayCommand]
    private async Task ClearBenchmarkHistoryAsync()
    {
        if (ConfirmDeleteAsync is not null)
        {
            var ok = await ConfirmDeleteAsync("Очистить всю историю замеров iperf3?");
            if (!ok) return;
        }

        await _benchmarkRepo.ClearAllAsync();
        _allBenchmarks.Clear();
        foreach (var t in _allTunnels)
            t.ApplyLatestBenchmark(null);
        ApplyBenchmarkFilter();
        StatusBanner = "История iperf3 очищена.";
    }

    [RelayCommand]
    private void ClearLogs() => CommandLogs.Clear();

    [RelayCommand]
    private void SetDefaultAwgI1Preset(string preset)
    {
        AwgDefaultI1 = preset switch
        {
            "QUIC" => AwgObfuscationParams.PresetQuicI1,
            "DNS" => AwgObfuscationParams.PresetDnsI1,
            _ => string.Empty
        };
    }

    private AppSettings BuildCurrentSettings() => new()
    {
        SshUsername = SshUsername.Trim(),
        SshAuthMode = SshAuthModeIndex == 1 ? SshAuthMode.InlinePrivateKey : SshAuthMode.KeyFile,
        SshPrivateKeyPath = string.IsNullOrWhiteSpace(SshPrivateKeyPath) ? null : SshPrivateKeyPath.Trim(),
        SshPrivateKeyText = string.IsNullOrWhiteSpace(SshPrivateKeyText) ? null : SshPrivateKeyText.Trim(),
        SshKeyPassphrase = string.IsNullOrEmpty(SshKeyPassphrase) ? null : SshKeyPassphrase,
        Ipv4PoolCidr = Ipv4PoolCidr.Trim(),
        IngressIpv4PoolCidr = IngressIpv4PoolCidr.Trim(),
        Ipv6PoolPrefix = Ipv6PoolPrefix.Trim(),
        IngressIpv6PoolPrefix = IngressIpv6PoolPrefix.Trim(),
        DefaultClientDnsV4 = DefaultClientDnsV4.Trim(),
        DefaultClientDnsV6 = DefaultClientDnsV6.Trim(),
        PortRangeStart = PortRangeStart,
        PortRangeEnd = PortRangeEnd,
        ThemeVariant = ThemeIndex == 1 ? "Light" : "Dark",
        DefaultAwgVersion = DefaultAwgVersionIndex == 1 ? AwgVersion.V2_0 : AwgVersion.V3_1,
        AwgJcMin = Math.Clamp(AwgJcMin, 0, 128),
        AwgJcMax = Math.Clamp(Math.Max(AwgJcMin, AwgJcMax), 0, 128),
        AwgJminMin = Math.Clamp(AwgJminMin, 1, 1278),
        AwgJminMax = Math.Clamp(Math.Max(AwgJminMin, AwgJminMax), 1, 1278),
        AwgJmaxMin = Math.Clamp(AwgJmaxMin, 2, 1280),
        AwgJmaxMax = Math.Clamp(Math.Max(AwgJmaxMin, AwgJmaxMax), 2, 1280),
        AwgSPaddingMin = Math.Clamp(AwgSPaddingMin, 0, 1132),
        AwgSPaddingMax = Math.Clamp(Math.Max(AwgSPaddingMin, AwgSPaddingMax), 0, 1132),
        AwgS4Min = Math.Clamp(AwgS4Min, 0, 1188),
        AwgS4Max = Math.Clamp(Math.Max(AwgS4Min, AwgS4Max), 0, 1188),
        DefaultAwgMtu = int.TryParse(DefaultAwgMtuText.Trim(), out var mtu) && mtu is >= 1200 and <= 1500 ? mtu : null,
        AwgDefaultI1 = string.IsNullOrWhiteSpace(AwgDefaultI1) ? null : AwgDefaultI1.Trim(),
        AwgDefaultRandomTrailers = AwgDefaultRandomTrailers,
        AwgDefaultDisableCookies = AwgDefaultDisableCookies,
        AwgDefaultContentPaddingAddition = string.IsNullOrWhiteSpace(AwgDefaultContentPaddingAddition) ? null : AwgDefaultContentPaddingAddition.Trim()
    };

    private void LoadSettingsToVm(AppSettings s)
    {
        SshUsername = s.SshUsername;
        SshAuthModeIndex = s.SshAuthMode == SshAuthMode.InlinePrivateKey ? 1 : 0;
        SshPrivateKeyPath = s.SshPrivateKeyPath ?? string.Empty;
        SshPrivateKeyText = s.SshPrivateKeyText ?? string.Empty;
        SshKeyPassphrase = s.SshKeyPassphrase ?? string.Empty;

        Ipv4PoolCidr = s.Ipv4PoolCidr;
        IngressIpv4PoolCidr = s.IngressIpv4PoolCidr;
        Ipv6PoolPrefix = s.Ipv6PoolPrefix;
        IngressIpv6PoolPrefix = s.IngressIpv6PoolPrefix;
        DefaultClientDnsV4 = s.DefaultClientDnsV4;
        DefaultClientDnsV6 = s.DefaultClientDnsV6;
        PortRangeStart = s.PortRangeStart;
        PortRangeEnd = s.PortRangeEnd;
        ThemeIndex = string.Equals(s.ThemeVariant, "Light", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        DefaultAwgVersionIndex = s.DefaultAwgVersion == AwgVersion.V2_0 ? 1 : 0;
        AwgJcMin = s.AwgJcMin;
        AwgJcMax = s.AwgJcMax;
        AwgJminMin = s.AwgJminMin;
        AwgJminMax = s.AwgJminMax;
        AwgJmaxMin = s.AwgJmaxMin;
        AwgJmaxMax = s.AwgJmaxMax;
        AwgSPaddingMin = s.AwgSPaddingMin;
        AwgSPaddingMax = s.AwgSPaddingMax;
        AwgS4Min = s.AwgS4Min;
        AwgS4Max = s.AwgS4Max;
        DefaultAwgMtuText = s.DefaultAwgMtu?.ToString() ?? string.Empty;
        AwgDefaultI1 = s.AwgDefaultI1 ?? string.Empty;
        AwgDefaultRandomTrailers = s.AwgDefaultRandomTrailers;
        AwgDefaultDisableCookies = s.AwgDefaultDisableCookies;
        AwgDefaultContentPaddingAddition = s.AwgDefaultContentPaddingAddition ?? string.Empty;
        RefreshPublicKeyPreview();
    }

    private void RefreshPublicKeyPreview()
    {
        var pub = SshKeyService.TryExtractPublicKey(BuildCurrentSettings(), out var error);
        if (!string.IsNullOrWhiteSpace(pub))
        {
            SshPublicKeyPreview = pub;
            HasSshPublicKey = true;
        }
        else
        {
            SshPublicKeyPreview = !string.IsNullOrWhiteSpace(error)
                ? $"не удалось извлечь: {error}"
                : "ключ не задан";
            HasSshPublicKey = false;
        }
    }

    private (string SlugA, string SlugB) ResolveSlugs(Tunnel t)
    {
        var slugA = _allServers.FirstOrDefault(s => s.Id == t.ServerAId)?.Slug ?? "?";
        var slugB = _allServers.FirstOrDefault(s => s.Id == t.ServerBId)?.Slug ?? "?";
        return (slugA, slugB);
    }

    private void RefreshTunnelSlugs()
    {
        foreach (var t in _allTunnels)
        {
            var (a, b) = ResolveSlugs(t.Model);
            t.UpdateServerSlugs(a, b);
        }
    }

    private void ApplyFilter()
    {
        _isFiltering = true;
        try
        {
            var selectedServerId = SelectedServer?.Id;
            var selectedTunnelId = SelectedTunnel?.Id;
            var query = SearchText.Trim();

            Servers.Clear();
            foreach (var s in _allServers.OrderBy(x => x.Slug, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(query) ||
                    s.Slug.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Addresses.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    Servers.Add(s);
                }
            }

            Tunnels.Clear();
            foreach (var t in _allTunnels.OrderBy(x => x.Model.SubnetIndex))
            {
                if (string.IsNullOrEmpty(query) ||
                    t.DirectionDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    t.InterfacePair.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    t.SubnetsDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    t.CommentDisplay.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    Tunnels.Add(t);
                }
            }

            SelectedServer = selectedServerId.HasValue
                ? Servers.FirstOrDefault(x => x.Id == selectedServerId.Value) ?? Servers.FirstOrDefault()
                : Servers.FirstOrDefault();

            SelectedTunnel = selectedTunnelId.HasValue
                ? Tunnels.FirstOrDefault(x => x.Id == selectedTunnelId.Value) ?? Tunnels.FirstOrDefault()
                : Tunnels.FirstOrDefault();

            var selectedBenchId = SelectedBenchmarkTunnel?.Id;
            SelectedBenchmarkTunnel = selectedBenchId.HasValue
                ? _allTunnels.FirstOrDefault(x => x.Id == selectedBenchId.Value) ?? _allTunnels.FirstOrDefault()
                : _allTunnels.FirstOrDefault();
        }
        finally
        {
            _isFiltering = false;
        }
    }

    private void ApplyBenchmarkFilter()
    {
        BenchmarkRuns.Clear();
        var filterId = FilterBenchmarksBySelectedTunnel ? SelectedBenchmarkTunnel?.Id : null;
        foreach (var item in _allBenchmarks)
        {
            if (filterId is null || item.Model.TunnelId == filterId.Value)
                BenchmarkRuns.Add(item);
        }
    }

    private string ResolveTunnelLabel(Guid tunnelId)
    {
        var t = _allTunnels.FirstOrDefault(x => x.Id == tunnelId);
        return t is null ? "?" : $"{t.DirectionDisplay} ({t.ProtocolTransportDisplay})";
    }

    private (string SlugA, string SlugB) ResolveTunnelServerSlugs(Guid tunnelId)
    {
        var t = _allTunnels.FirstOrDefault(x => x.Id == tunnelId);
        return t is null ? ("A", "B") : (t.ServerASlug, t.ServerBSlug);
    }

    private void RefreshBenchmarkRoleAndDirectionLabels()
    {
        var t = SelectedBenchmarkTunnel;
        if (t is null)
        {
            CanSwapBenchmarkRoles = true;
            BenchmarkRolesSummary = "Выберите туннель.";
            BenchmarkDirectionOptions[0].Label = "A → B (от клиента к серверу)";
            BenchmarkDirectionOptions[1].Label = "B → A (reverse -R)";
            BenchmarkDirectionOptions[2].Label = "Обе стороны по очереди";
            BenchmarkDirectionOptions[3].Label = "Одновременно (bidir)";
            return;
        }

        var serverA = _allServers.FirstOrDefault(s => s.Id == t.Model.ServerAId)?.Model;
        var serverB = _allServers.FirstOrDefault(s => s.Id == t.Model.ServerBId)?.Model;
        var aIsMikroTik = serverA?.Backend == ServerBackend.MikroTik;
        var bIsMikroTik = serverB?.Backend == ServerBackend.MikroTik;

        if (aIsMikroTik && bIsMikroTik)
        {
            CanSwapBenchmarkRoles = false;
            BenchmarkRolesSummary = "Тестирование iperf3 между двумя MikroTik не поддерживается.";
            BenchmarkDirectionOptions[0].Label = $"{t.ServerASlug} → {t.ServerBSlug}";
            BenchmarkDirectionOptions[1].Label = $"{t.ServerBSlug} → {t.ServerASlug}";
            BenchmarkDirectionOptions[2].Label = "Обе стороны по очереди";
            BenchmarkDirectionOptions[3].Label = "Одновременно (bidir)";
            return;
        }

        var effectiveSwap = SwapBenchmarkRoles;
        var isMikroTikForced = false;
        if (serverA is not null && serverB is not null)
        {
            var roles = BenchmarkOrchestrator.ResolveRoles(serverA, serverB, SwapBenchmarkRoles);
            effectiveSwap = roles.EffectiveSwap;
            isMikroTikForced = roles.IsMikroTikForced;
        }

        CanSwapBenchmarkRoles = !isMikroTikForced;
        if (isMikroTikForced && BenchmarkAddressFamilyIndex == 1)
        {
            BenchmarkAddressFamilyIndex = 0;
            return;
        }

        var useV6 = BenchmarkAddressFamilyIndex == 1;
        var clientSlug = effectiveSwap ? t.ServerBSlug : t.ServerASlug;
        var serverSlug = effectiveSwap ? t.ServerASlug : t.ServerBSlug;
        var clientIp = effectiveSwap
            ? (useV6 ? t.Model.Ipv6BHost : t.Model.Ipv4BHost)
            : (useV6 ? t.Model.Ipv6AHost : t.Model.Ipv4AHost);
        var serverIp = effectiveSwap
            ? (useV6 ? t.Model.Ipv6AHost : t.Model.Ipv4AHost)
            : (useV6 ? t.Model.Ipv6BHost : t.Model.Ipv4BHost);
        var relayHint = isMikroTikForced ? " [relay, только IPv4]" : string.Empty;

        BenchmarkRolesSummary = $"Клиент iperf3 (-c): {clientSlug}{relayHint} ({clientIp})   ⇄   Сервер iperf3 (-s): {serverSlug} ({serverIp})";

        BenchmarkDirectionOptions[0].Label = $"{clientSlug} → {serverSlug} (от клиента к серверу)";
        BenchmarkDirectionOptions[1].Label = $"{serverSlug} → {clientSlug} (reverse -R)";
        BenchmarkDirectionOptions[2].Label = $"Обе стороны ({clientSlug}→{serverSlug}, затем {serverSlug}→{clientSlug})";
        BenchmarkDirectionOptions[3].Label = $"Одновременно ({clientSlug} ↔ {serverSlug}, bidir)";
    }

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(TotalServersCount));
        OnPropertyChanged(nameof(OnlineServersCount));
        OnPropertyChanged(nameof(ErrorServersCount));
        OnPropertyChanged(nameof(TotalTunnelsCount));
        OnPropertyChanged(nameof(UpTunnelsCount));
    }

    [RelayCommand]
    private async Task AddIngressNodeAsync()
    {
        if (OpenIngressNodeEditorAsync is null) return;
        if (_allServers.Count == 0)
        {
            StatusBanner = "Сначала добавьте хотя бы один сервер.";
            return;
        }

        var servers = _allServers.Select(s => s.Model).ToList();
        var tunnels = _allTunnels.Select(t => t.Model).ToList();
        var nodes = _allIngressNodes.Select(n => n.Model).ToList();

        var created = await OpenIngressNodeEditorAsync(servers, tunnels, nodes, BuildCurrentSettings(), null);
        if (created is null) return;

        var server = _allServers.FirstOrDefault(s => s.Id == created.ServerId)?.Model;
        var vm = new IngressNodeItemViewModel(created, server, 0, 0)
        {
            RouteSummary = FormatRouteSummaryForNode(created.Id)
        };
        _allIngressNodes.Add(vm);
        RefreshIngressServerFilterOptions();
        ApplyIngressFilter();
        SelectedIngressNode = vm;
        StatusBanner = $"Входной узел '{created.InterfaceName}' на {vm.ServerSlug} создан.";
        await SyncIngressNodeAsync(vm);
    }

    [RelayCommand]
    private async Task EditIngressNodeAsync(IngressNodeItemViewModel? item)
    {
        item ??= SelectedIngressNode;
        if (item is null || OpenIngressNodeEditorAsync is null) return;

        var servers = _allServers.Select(s => s.Model).ToList();
        var tunnels = _allTunnels.Select(t => t.Model).ToList();
        var nodes = _allIngressNodes.Select(n => n.Model).ToList();

        var previousV4Subnet = item.Model.Ipv4Subnet;
        var previousV6Subnet = item.Model.Ipv6Subnet;

        var updated = await OpenIngressNodeEditorAsync(servers, tunnels, nodes, BuildCurrentSettings(), item.Model);
        if (updated is null) return;

        var subnetChanged =
            !string.Equals(previousV4Subnet.Trim(), updated.Ipv4Subnet.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previousV6Subnet.Trim(), updated.Ipv6Subnet.Trim(), StringComparison.OrdinalIgnoreCase);

        // Reload node's clients (they may have been recalculated immediately on subnet/gateway change)
        var reloadedClients = await _ingressRepo.GetClientsByNodeAsync(updated.Id);
        _allIngressClients.RemoveAll(c => c.IngressNodeId == updated.Id);
        _allIngressClients.AddRange(reloadedClients);

        var server = _allServers.FirstOrDefault(s => s.Id == updated.ServerId)?.Model;
        var total = reloadedClients.Count;
        var active = reloadedClients.Count(c => c.IsEnabled);
        var peerEp = reloadedClients.FirstOrDefault()?.RemoteEndpoint;
        item.UpdateFromModel(updated, server, total, active, peerEp);

        var markedRoutes = 0;
        if (subnetChanged)
        {
            foreach (var rc in _allRouteChains.Where(c => c.IngressNodeId == updated.Id && c.LastAppliedUtc.HasValue))
            {
                rc.LastAppliedUtc = null;
                markedRoutes++;
            }
            RebuildRouteChainsViewModels();
        }

        ApplyIngressFilter();
        RefreshSelectedNodeClients();

        StatusBanner = subnetChanged
            ? $"Входной узел '{updated.InterfaceName}' обновлён (адреса устройств пересчитаны: {reloadedClients.Count}, маршрутов к перезаливке: {markedRoutes})."
            : $"Входной узел '{updated.InterfaceName}' обновлён.";
    }

    [RelayCommand]
    private async Task SyncIngressNodeAsync(IngressNodeItemViewModel? item)
    {
        item ??= SelectedIngressNode;
        if (item is null) return;

        var server = _allServers.FirstOrDefault(s => s.Id == item.ServerId)?.Model;
        if (server is null)
        {
            StatusBanner = $"Сервер для узла '{item.InterfaceName}' не найден.";
            return;
        }

        item.State = TunnelLiveState.Checking;
        try
        {
            var settings = BuildCurrentSettings();
            var res = await _ingressOrchestrator.SyncNodeAsync(item.Model, server, settings);
            var isAwg = item.Model.Protocol == TunnelProtocol.AmneziaWg;
            List<WgInterfaceStatus> fetched = isAwg
                ? (await _sshClient.GetAwgStatusAsync(server, settings)).Interfaces
                : (await _sshClient.GetWgStatusAsync(server, settings)).Interfaces;

            MergeIngressIfaces(server.Id, fetched, isAwg);
            ApplyCachedIfacesToIngressServer(server.Id);

            var mode = res?.ReloadedLive == true ? "live syncconf" : (isAwg ? "awg-quick" : "wg-quick");
            StatusBanner = item.Model.IsEnabled
                ? $"[{server.Slug}] Узел '{item.InterfaceName}' синхронизирован ({mode}, устройств: {res?.PeerCount ?? 0})."
                : $"[{server.Slug}] Узел '{item.InterfaceName}' отключён.";
        }
        catch (Exception ex)
        {
            item.State = TunnelLiveState.Error;
            item.LastError = ex.Message;
            StatusBanner = $"[{server.Slug}] Ошибка синхронизации '{item.InterfaceName}': {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteIngressNodeAsync(IngressNodeItemViewModel? item)
    {
        item ??= SelectedIngressNode;
        if (item is null) return;

        if (ConfirmDeleteAsync is not null)
        {
            var ok = await ConfirmDeleteAsync($"Удалить входной узел '{item.InterfaceName}' на {item.ServerSlug} вместе со всеми устройствами и привязанными маршрутами?");
            if (!ok) return;
        }

        var server = _allServers.FirstOrDefault(s => s.Id == item.ServerId)?.Model;
        var warnings = await _ingressOrchestrator.DeleteNodeAsync(item.Model, server, BuildCurrentSettings());
        _allIngressNodes.Remove(item);
        _allIngressClients.RemoveAll(c => c.IngressNodeId == item.Id);
        foreach (var removed in _allRouteChains.Where(rc => rc.IngressNodeId == item.Id))
        {
            _pendingClearServerIds.Add(item.ServerId);
            foreach (var h in removed.Hops)
            {
                _pendingClearServerIds.Add(h.FromServerId);
                _pendingClearServerIds.Add(h.ToServerId);
            }
        }
        _allRouteChains.RemoveAll(rc => rc.IngressNodeId == item.Id);
        RefreshIngressServerFilterOptions();
        ApplyIngressFilter();
        RebuildRouteChainsViewModels();
        StatusBanner = warnings.Count == 0
            ? $"Входной узел '{item.InterfaceName}' удалён."
            : $"Входной узел удалён с предупреждениями: {string.Join("; ", warnings)}";
    }

    [RelayCommand]
    private async Task RefreshIngressStatusesAsync()
    {
        var serverIds = _allIngressNodes.Select(n => n.ServerId).Distinct().ToList();
        if (serverIds.Count == 0)
        {
            StatusBanner = "Нет входных узлов для обновления.";
            return;
        }

        IsBusy = true;
        var settings = BuildCurrentSettings();
        var okCount = 0;
        var errCount = 0;
        try
        {
            foreach (var sid in serverIds)
            {
                var server = _allServers.FirstOrDefault(s => s.Id == sid)?.Model;
                if (server is null) continue;

                try
                {
                    var serverNodes = _allIngressNodes.Where(n => n.ServerId == sid).ToList();
                    if (serverNodes.Any(n => n.Model.Protocol == TunnelProtocol.WireGuard))
                    {
                        var wgStatus = await _sshClient.GetWgStatusAsync(server, settings);
                        MergeIngressIfaces(sid, wgStatus.Interfaces, isAwg: false);
                    }
                    if (serverNodes.Any(n => n.Model.Protocol == TunnelProtocol.AmneziaWg))
                    {
                        var awgStatus = await _sshClient.GetAwgStatusAsync(server, settings);
                        MergeIngressIfaces(sid, awgStatus.Interfaces, isAwg: true);
                    }
                    ApplyCachedIfacesToIngressServer(sid);
                    okCount++;
                }
                catch (Exception ex)
                {
                    errCount++;
                    foreach (var n in _allIngressNodes.Where(n => n.ServerId == sid))
                    {
                        n.State = TunnelLiveState.Error;
                        n.LastError = ex.Message;
                    }
                }
            }

            StatusBanner = errCount == 0
                ? $"Статусы входных узлов обновлены (серверов: {okCount})."
                : $"Статусы обновлены: OK {okCount}, ошибок {errCount}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task AddIngressClientAsync()
    {
        if (SelectedIngressNode is null || OpenIngressClientEditorAsync is null) return;
        if (!CanAddIngressClient)
        {
            StatusBanner = "Для обратной входной ноды (1-к-1) допускается только один пир.";
            return;
        }
        var server = _allServers.FirstOrDefault(s => s.Id == SelectedIngressNode.ServerId)?.Model;
        if (server is null) return;

        var existingClients = _allIngressClients.Where(c => c.IngressNodeId == SelectedIngressNode.Id).ToList();
        var saved = await OpenIngressClientEditorAsync(SelectedIngressNode.Model, server, existingClients, BuildCurrentSettings(), null);
        if (saved is null) return;

        _allIngressClients.Add(saved);
        UpdateNodeClientCounts(SelectedIngressNode);
        RefreshSelectedNodeClients();
        StatusBanner = $"Устройство '{saved.Name}' добавлено в {SelectedIngressNode.InterfaceName}.";
    }

    [RelayCommand]
    private async Task EditIngressClientAsync(IngressClientItemViewModel? item)
    {
        if (item is null || SelectedIngressNode is null || OpenIngressClientEditorAsync is null) return;
        var server = _allServers.FirstOrDefault(s => s.Id == SelectedIngressNode.ServerId)?.Model;
        if (server is null) return;

        var existingClients = _allIngressClients.Where(c => c.IngressNodeId == SelectedIngressNode.Id).ToList();
        var saved = await OpenIngressClientEditorAsync(SelectedIngressNode.Model, server, existingClients, BuildCurrentSettings(), item.Model);
        if (saved is null) return;

        var idx = _allIngressClients.FindIndex(c => c.Id == saved.Id);
        if (idx >= 0) _allIngressClients[idx] = saved;
        UpdateNodeClientCounts(SelectedIngressNode);
        RefreshSelectedNodeClients();
        StatusBanner = $"Устройство '{saved.Name}' обновлено.";
    }

    [RelayCommand]
    private async Task ToggleIngressClientAsync(IngressClientItemViewModel? item)
    {
        if (item is null || SelectedIngressNode is null) return;
        var server = _allServers.FirstOrDefault(s => s.Id == SelectedIngressNode.ServerId)?.Model;
        if (server is null) return;

        var updated = item.Model.Clone();
        updated.IsEnabled = !updated.IsEnabled;

        try
        {
            await _ingressOrchestrator.SaveClientAndSyncAsync(SelectedIngressNode.Model, updated, server, BuildCurrentSettings());
            var idx = _allIngressClients.FindIndex(c => c.Id == updated.Id);
            if (idx >= 0) _allIngressClients[idx] = updated;
            UpdateNodeClientCounts(SelectedIngressNode);
            RefreshSelectedNodeClients();
            StatusBanner = updated.IsEnabled
                ? $"Устройство '{updated.Name}' включено."
                : $"Устройство '{updated.Name}' отключено.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка переключения устройства '{item.Name}': {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteIngressClientAsync(IngressClientItemViewModel? item)
    {
        if (item is null || SelectedIngressNode is null) return;
        var server = _allServers.FirstOrDefault(s => s.Id == SelectedIngressNode.ServerId)?.Model;
        if (server is null) return;

        if (ConfirmDeleteAsync is not null)
        {
            var ok = await ConfirmDeleteAsync($"Удалить устройство '{item.Name}' из '{SelectedIngressNode.InterfaceName}'?");
            if (!ok) return;
        }

        try
        {
            await _ingressOrchestrator.DeleteClientAndSyncAsync(SelectedIngressNode.Model, item.Model, server, BuildCurrentSettings());
            _allIngressClients.RemoveAll(c => c.Id == item.Id);
            UpdateNodeClientCounts(SelectedIngressNode);
            RefreshSelectedNodeClients();
            StatusBanner = $"Устройство '{item.Name}' удалено.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Ошибка удаления устройства '{item.Name}': {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CopyIngressClientConfigAsync(IngressClientItemViewModel? item)
    {
        if (item is null || SelectedIngressNode is null || CopyToClipboardAsync is null) return;
        var server = _allServers.FirstOrDefault(s => s.Id == SelectedIngressNode.ServerId)?.Model;
        if (server is null) return;

        try
        {
            var conf = ClientConfigBuilder.Build(SelectedIngressNode.Model, item.Model, server);
            await CopyToClipboardAsync(conf);
            StatusBanner = $"Конфигурация '{item.Name}' скопирована в буфер обмена.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Не удалось собрать конфиг: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ShowIngressClientQrAsync(IngressClientItemViewModel? item)
    {
        if (item is null || SelectedIngressNode is null || OpenClientQrWindowAsync is null) return;
        var server = _allServers.FirstOrDefault(s => s.Id == SelectedIngressNode.ServerId)?.Model;
        if (server is null) return;

        try
        {
            var conf = ClientConfigBuilder.Build(SelectedIngressNode.Model, item.Model, server);
            await OpenClientQrWindowAsync(item.Name, SelectedIngressNode.InterfaceName, server.Slug, conf);
        }
        catch (Exception ex)
        {
            StatusBanner = $"Не удалось сформировать QR-код: {ex.Message}";
        }
    }

    private void RefreshIngressServerFilterOptions()
    {
        var previous = IngressServerFilter;
        _isFiltering = true;
        try
        {
            IngressServerFilterOptions.Clear();
            IngressServerFilterOptions.Add("Все серверы");
            foreach (var slug in _allServers.Select(s => s.Slug).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                IngressServerFilterOptions.Add(slug);

            IngressServerFilter = IngressServerFilterOptions.Contains(previous) ? previous : "Все серверы";
        }
        finally
        {
            _isFiltering = false;
        }
    }

    private void ApplyIngressFilter()
    {
        var selectedId = SelectedIngressNode?.Id;
        var filterSlug = IngressServerFilter;
        var showAll = string.IsNullOrWhiteSpace(filterSlug) || filterSlug == "Все серверы";

        IngressNodes.Clear();
        foreach (var node in _allIngressNodes.OrderBy(n => n.ServerSlug, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.Model.SubnetIndex))
        {
            if (showAll || string.Equals(node.ServerSlug, filterSlug, StringComparison.OrdinalIgnoreCase))
                IngressNodes.Add(node);
        }

        SelectedIngressNode = selectedId.HasValue
            ? IngressNodes.FirstOrDefault(n => n.Id == selectedId.Value) ?? IngressNodes.FirstOrDefault()
            : IngressNodes.FirstOrDefault();

        RefreshSelectedNodeClients();
    }

    private void RefreshSelectedNodeClients()
    {
        SelectedNodeClients.Clear();
        var node = SelectedIngressNode;
        if (node is null)
        {
            SelectedIngressNodeSummary = "Выберите входной узел выше.";
            return;
        }

        var clients = _allIngressClients
            .Where(c => c.IngressNodeId == node.Id)
            .OrderBy(c => c.HostIndex)
            .ToList();

        WgInterfaceStatus? ifaceStatus = null;
        if (_lastIngressIfacesByServer.TryGetValue(node.ServerId, out var ifaces))
            ifaces.TryGetValue(node.InterfaceName, out ifaceStatus);

        foreach (var c in clients)
        {
            var cvm = new IngressClientItemViewModel(c);
            if (ifaceStatus is not null)
            {
                var peer = ifaceStatus.Peers.FirstOrDefault(p => string.Equals(p.PublicKey, c.PublicKey, StringComparison.Ordinal));
                cvm.ApplyLivePeerStatus(peer);
            }
            SelectedNodeClients.Add(cvm);
        }

        var activeCount = clients.Count(c => c.IsEnabled);
        SelectedIngressNodeSummary = $"{node.ServerSlug} · {node.InterfaceName} · {node.Model.Ipv4Subnet} · {node.Model.Ipv6Subnet} · устройств: {activeCount}/{clients.Count}";
    }

    private void UpdateNodeClientCounts(IngressNodeItemViewModel node)
    {
        var total = _allIngressClients.Count(c => c.IngressNodeId == node.Id);
        var active = _allIngressClients.Count(c => c.IngressNodeId == node.Id && c.IsEnabled);
        node.UpdateClientsCount(total, active);
        node.UpdateOutboundPeerEndpoint(_allIngressClients.FirstOrDefault(c => c.IngressNodeId == node.Id)?.RemoteEndpoint);
        OnPropertyChanged(nameof(CanAddIngressClient));
    }

    private void MergeIngressIfaces(Guid serverId, IReadOnlyList<WgInterfaceStatus> fetched, bool isAwg)
    {
        if (!_lastIngressIfacesByServer.TryGetValue(serverId, out var map))
        {
            map = new Dictionary<string, WgInterfaceStatus>(StringComparer.OrdinalIgnoreCase);
            _lastIngressIfacesByServer[serverId] = map;
        }

        var targetProtocol = isAwg ? TunnelProtocol.AmneziaWg : TunnelProtocol.WireGuard;
        foreach (var node in _allIngressNodes.Where(n => n.ServerId == serverId && n.Model.Protocol == targetProtocol))
            map.Remove(node.InterfaceName);

        foreach (var iface in fetched)
            map[iface.InterfaceName] = iface;
    }

    private void ApplyCachedIfacesToIngressServer(Guid serverId)
    {
        _lastIngressIfacesByServer.TryGetValue(serverId, out var map);
        foreach (var node in _allIngressNodes.Where(n => n.ServerId == serverId))
        {
            WgInterfaceStatus? ifaceStatus = null;
            map?.TryGetValue(node.InterfaceName, out ifaceStatus);
            var total = _allIngressClients.Count(c => c.IngressNodeId == node.Id);
            var active = _allIngressClients.Count(c => c.IngressNodeId == node.Id && c.IsEnabled);
            node.ApplyLiveStatus(ifaceStatus, total, active);
        }

        if (SelectedIngressNode?.ServerId == serverId)
            RefreshSelectedNodeClients();
    }

    private string FormatRouteSummaryForNode(Guid ingressNodeId)
    {
        var chain = _allRouteChains.FirstOrDefault(c => c.IngressNodeId == ingressNodeId && c.IsDefault)
                    ?? _allRouteChains.FirstOrDefault(c => c.IngressNodeId == ingressNodeId);
        return chain is null ? "—" : chain.Name;
    }

    [RelayCommand]
    private async Task ShowRouteFinderAsync()
    {
        if (OpenRouteFinderAsync is null) return;
        if (_allServers.Count < 2)
        {
            StatusBanner = "Для поиска оптимального маршрута нужно минимум два сервера.";
            return;
        }

        Guid? initialStart = SelectedRouteChain?.EntryServerId is { } startId && startId != Guid.Empty ? startId : null;
        Guid? initialEnd = SelectedRouteChain?.ExitServerId is { } endId && endId != Guid.Empty && endId != initialStart ? endId : null;

        var servers = _allServers.Select(s => s.Model).ToList();
        var tunnels = _allTunnels.Select(t => t.Model).ToList();
        var ingressNodes = _allIngressNodes.Select(n => n.Model).ToList();
        var occupiedIngressNodeIds = _allRouteChains.Select(rc => rc.IngressNodeId).ToHashSet();

        var selection = await OpenRouteFinderAsync(servers, tunnels, ingressNodes, occupiedIngressNodeIds, initialStart, initialEnd);
        if (selection is null || OpenRouteChainEditorAsync is null) return;

        var saved = await OpenRouteChainEditorAsync(servers, tunnels, ingressNodes, null, selection);
        if (saved is null) return;

        _allRouteChains.Add(saved);
        RebuildRouteChainsViewModels();
        SelectedRouteChain = RouteChains.FirstOrDefault(r => r.Id == saved.Id);
        StatusBanner = $"Маршрут '{saved.Name}' сохранён. Нажмите «Применить маршруты» для активации на серверах.";
    }

    [RelayCommand]
    private async Task AddRouteChainAsync()
    {
        if (OpenRouteChainEditorAsync is null) return;
        if (_allIngressNodes.Count == 0)
        {
            StatusBanner = "Сначала создайте входной узел в разделе «Клиенты».";
            return;
        }

        var saved = await OpenRouteChainEditorAsync(
            _allServers.Select(s => s.Model).ToList(),
            _allTunnels.Select(t => t.Model).ToList(),
            _allIngressNodes.Select(n => n.Model).ToList(),
            null,
            null);
        if (saved is null) return;

        _allRouteChains.Add(saved);
        RebuildRouteChainsViewModels();
        SelectedRouteChain = RouteChains.FirstOrDefault(r => r.Id == saved.Id);
        StatusBanner = $"Маршрут '{saved.Name}' сохранён. Нажмите «Применить маршруты» для активации на серверах.";
    }

    [RelayCommand]
    private async Task EditRouteChainAsync(RouteChainItemViewModel? item)
    {
        item ??= SelectedRouteChain;
        if (item is null || OpenRouteChainEditorAsync is null) return;

        var oldServerIds = item.GetInvolvedServerIds();
        var saved = await OpenRouteChainEditorAsync(
            _allServers.Select(s => s.Model).ToList(),
            _allTunnels.Select(t => t.Model).ToList(),
            _allIngressNodes.Select(n => n.Model).ToList(),
            item.Model,
            null);
        if (saved is null) return;

        foreach (var sid in oldServerIds)
            _pendingClearServerIds.Add(sid);

        var idx = _allRouteChains.FindIndex(c => c.Id == saved.Id);
        if (idx >= 0) _allRouteChains[idx] = saved;
        RebuildRouteChainsViewModels();
        SelectedRouteChain = RouteChains.FirstOrDefault(r => r.Id == saved.Id);
        StatusBanner = $"Маршрут '{saved.Name}' обновлён. Нажмите «Применить маршруты».";
    }

    [RelayCommand]
    private async Task ToggleRouteChainAsync(RouteChainItemViewModel? item)
    {
        item ??= SelectedRouteChain;
        if (item is null) return;

        var oldServerIds = item.GetInvolvedServerIds();
        var updated = item.Model.Clone();
        updated.IsEnabled = !updated.IsEnabled;
        updated.LastAppliedUtc = null;

        await _routeChainRepo.UpsertAsync(updated);
        foreach (var sid in oldServerIds)
            _pendingClearServerIds.Add(sid);

        var idx = _allRouteChains.FindIndex(c => c.Id == updated.Id);
        if (idx >= 0) _allRouteChains[idx] = updated;
        RebuildRouteChainsViewModels();
        StatusBanner = updated.IsEnabled
            ? $"Маршрут '{updated.Name}' включён (требуется «Применить маршруты»)."
            : $"Маршрут '{updated.Name}' отключён (требуется «Применить маршруты» для снятия правил).";
    }

    [RelayCommand]
    private async Task DeleteRouteChainAsync(RouteChainItemViewModel? item)
    {
        item ??= SelectedRouteChain;
        if (item is null) return;

        if (ConfirmDeleteAsync is not null)
        {
            var ok = await ConfirmDeleteAsync($"Удалить маршрут '{item.Name}'? (Для снятия правил на серверах затем нажмите «Применить маршруты».)");
            if (!ok) return;
        }

        foreach (var sid in item.GetInvolvedServerIds())
            _pendingClearServerIds.Add(sid);

        await _routeChainRepo.DeleteAsync(item.Id);
        _allRouteChains.RemoveAll(c => c.Id == item.Id);
        RebuildRouteChainsViewModels();
        StatusBanner = $"Маршрут '{item.Name}' удалён. Нажмите «Применить маршруты», чтобы очистить правила на серверах.";
    }

    [RelayCommand]
    private async Task ApplyAllRoutesAsync()
    {
        IsBusy = true;
        RouteWarningsText = string.Empty;
        StatusBanner = "Применение маршрутов на серверах...";
        try
        {
            var summary = await _routingOrchestrator.ApplyAllRoutesAsync(
                BuildCurrentSettings(),
                _pendingClearServerIds.Count > 0 ? _pendingClearServerIds : null);

            _pendingClearServerIds.Clear();

            // Reload tunnels and chains to reflect updated IsTransit / LastAppliedUtc
            var dbTunnels = await _tunnelRepo.GetAllAsync();
            foreach (var t in dbTunnels)
            {
                var tvm = _allTunnels.FirstOrDefault(x => x.Id == t.Id);
                if (tvm is not null)
                    tvm.Model.IsTransit = t.IsTransit;
            }

            _allRouteChains.Clear();
            _allRouteChains.AddRange(await _routeChainRepo.GetAllAsync());
            RebuildRouteChainsViewModels();

            if (summary.WarningsByServer.Count > 0)
            {
                RouteWarningsText = string.Join(
                    " | ",
                    summary.WarningsByServer.Select(kv => $"[{kv.Key}] {string.Join("; ", kv.Value)}"));
            }

            StatusBanner = summary.WarningsByServer.Count == 0
                ? $"Маршруты применены: серверов {summary.AppliedServers}, переведено в transit {summary.TransitTunnelsEnabled}."
                : $"Маршруты применены ({summary.AppliedServers} серв.) с предупреждениями — см. баннер выше и «Лог команд».";
        }
        catch (Exception ex)
        {
            RouteWarningsText = ex.Message;
            StatusBanner = $"Ошибка применения маршрутов: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CheckRouteStatusesAsync()
    {
        var serverIds = RouteChains
            .SelectMany(r => r.GetInvolvedServerIds())
            .Union(_pendingClearServerIds)
            .Distinct()
            .ToList();
        if (serverIds.Count == 0)
        {
            StatusBanner = "Нет серверов, участвующих в маршрутах.";
            return;
        }

        IsBusy = true;
        var settings = BuildCurrentSettings();
        var warnings = new List<string>();
        var okCount = 0;
        var errCount = 0;
        try
        {
            foreach (var sid in serverIds)
            {
                var server = _allServers.FirstOrDefault(s => s.Id == sid)?.Model;
                if (server is null) continue;
                try
                {
                    var st = await _sshClient.GetRouteStatusAsync(server, settings);
                    okCount++;
                    if (st.Warnings.Count > 0)
                        warnings.Add($"[{server.Slug}] {string.Join("; ", st.Warnings)}");
                }
                catch (Exception ex)
                {
                    errCount++;
                    warnings.Add($"[{server.Slug}] {ex.Message}");
                }
            }

            RouteWarningsText = warnings.Count > 0 ? string.Join(" | ", warnings) : string.Empty;
            StatusBanner = errCount == 0
                ? $"Статус маршрутизации проверен (серверов: {okCount}, предупреждений: {warnings.Count})."
                : $"Проверка маршрутизации: OK {okCount}, ошибок {errCount}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void HighlightRouteInTopology(RouteChainItemViewModel? item)
    {
        item ??= SelectedRouteChain;
        if (item is null) return;

        var opt = TopologyRouteHighlightOptions.FirstOrDefault(o => o.Highlight?.ChainId == item.Id);
        if (opt is not null)
            SelectedTopologyRouteHighlight = opt;
        ActiveSection = AppSection.Topology;
    }

    private void RebuildRouteChainsViewModels()
    {
        var serversById = _allServers.ToDictionary(s => s.Id, s => s.Model);
        var ingressById = _allIngressNodes.ToDictionary(n => n.Id, n => n.Model);
        var prevSelectedId = SelectedRouteChain?.Id;
        var prevHighlightChainId = SelectedTopologyRouteHighlight?.Highlight?.ChainId;

        RouteChains.Clear();
        foreach (var rc in _allRouteChains.OrderBy(c => c.CreatedUtc).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            RouteChains.Add(new RouteChainItemViewModel(rc, serversById, ingressById));

        SelectedRouteChain = prevSelectedId.HasValue
            ? RouteChains.FirstOrDefault(r => r.Id == prevSelectedId.Value) ?? RouteChains.FirstOrDefault()
            : RouteChains.FirstOrDefault();

        foreach (var node in _allIngressNodes)
            node.RouteSummary = FormatRouteSummaryForNode(node.Id);

        IngressServerIds = _allIngressNodes
            .Where(n => n.Model.IsEnabled)
            .Select(n => n.ServerId)
            .ToHashSet();

        ExitServerIds = RouteChains
            .Where(r => r.IsEnabled && r.ExitServerId != Guid.Empty)
            .Select(r => r.ExitServerId)
            .ToHashSet();

        HasPendingRouteChanges = _pendingClearServerIds.Count > 0 || RouteChains.Any(r => r.IsPending);

        TopologyRouteHighlightOptions.Clear();
        TopologyRouteHighlightOptions.Add(new TopologyRouteHighlightOption("Без подсветки", null));
        foreach (var rc in RouteChains)
        {
            var hl = rc.ToHighlight();
            if (hl is not null)
                TopologyRouteHighlightOptions.Add(new TopologyRouteHighlightOption(rc.Name, hl));
        }

        SelectedTopologyRouteHighlight = prevHighlightChainId.HasValue
            ? TopologyRouteHighlightOptions.FirstOrDefault(o => o.Highlight?.ChainId == prevHighlightChainId.Value)
              ?? TopologyRouteHighlightOptions[0]
            : TopologyRouteHighlightOptions[0];
    }

    private void OnCommandLogged(CommandLogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            CommandLogs.Insert(0, entry);
            while (CommandLogs.Count > 200)
                CommandLogs.RemoveAt(CommandLogs.Count - 1);
        });
    }
}
