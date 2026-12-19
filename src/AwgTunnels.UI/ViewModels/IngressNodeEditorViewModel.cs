using System.Collections.ObjectModel;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class IngressNodeEditorViewModel : ObservableObject
{
    private readonly IReadOnlyList<Tunnel> _existingTunnels;
    private readonly IReadOnlyList<IngressNode> _existingNodes;
    private readonly AppSettings _settings;
    private readonly IngressOrchestrator _orchestrator;
    private readonly IngressNode? _editingOriginal;
    private IngressNode? _draft;

    public bool IsNew => _editingOriginal is null;
    public bool CanSelectServer => IsNew;
    public string WindowTitle => IsNew ? "Создать входной узел (Ingress)" : $"Редактировать {InterfaceName}";
    public string SaveButtonText => IsNew ? "Создать узел" : "Сохранить и применить";

    public ObservableCollection<Server> AvailableServers { get; } = [];

    [ObservableProperty] private Server? _selectedServer;
    [ObservableProperty] private string _interfaceName = string.Empty;
    [ObservableProperty] private int _endpointFamilyIndex; // 0: IPv4, 1: IPv6, 2: Domain
    [ObservableProperty] private int _listenPort = 51850;
    [ObservableProperty] private string _dnsV4 = "1.1.1.1";
    [ObservableProperty] private string _dnsV6 = "2606:4700:4700::1111";
    [ObservableProperty] private string _mtuText = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _comment = string.Empty;
    [ObservableProperty] private string _ipv4SubnetPreview = "—";
    [ObservableProperty] private string _ipv6SubnetPreview = "—";
    [ObservableProperty] private string _endpointPreview = "—";
    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private bool _isSaving;

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);
    public event Action<IngressNode?>? CloseRequested;

    public IngressNodeEditorViewModel(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> existingTunnels,
        IReadOnlyList<IngressNode> existingNodes,
        AppSettings settings,
        IngressOrchestrator orchestrator,
        IngressNode? editingNode = null)
    {
        _existingTunnels = existingTunnels;
        _existingNodes = existingNodes;
        _settings = settings;
        _orchestrator = orchestrator;
        _editingOriginal = editingNode;

        foreach (var s in servers)
            AvailableServers.Add(s);

        if (editingNode is not null)
        {
            _draft = editingNode.Clone();
            SelectedServer = AvailableServers.FirstOrDefault(s => s.Id == editingNode.ServerId);
            InterfaceName = editingNode.InterfaceName;
            EndpointFamilyIndex = (int)editingNode.EndpointFamily;
            ListenPort = editingNode.ListenPort;
            DnsV4 = editingNode.DnsV4;
            DnsV6 = editingNode.DnsV6;
            MtuText = editingNode.Mtu?.ToString() ?? string.Empty;
            IsEnabled = editingNode.IsEnabled;
            Comment = editingNode.Comment ?? string.Empty;
            Ipv4SubnetPreview = $"{editingNode.Ipv4Subnet} (шлюз {editingNode.Ipv4Gateway})";
            Ipv6SubnetPreview = $"{editingNode.Ipv6Subnet} (шлюз {editingNode.Ipv6Gateway})";
            UpdateEndpointPreview();
        }
        else
        {
            DnsV4 = settings.DefaultClientDnsV4;
            DnsV6 = settings.DefaultClientDnsV6;
            SelectedServer = AvailableServers.FirstOrDefault();
            RebuildDraftForNewServer();
        }
    }

    partial void OnSelectedServerChanged(Server? value)
    {
        if (IsNew)
            RebuildDraftForNewServer();
        else
            UpdateEndpointPreview();
    }

    partial void OnEndpointFamilyIndexChanged(int value) => UpdateEndpointPreview();
    partial void OnListenPortChanged(int value) => UpdateEndpointPreview();
    partial void OnValidationMessageChanged(string value) => OnPropertyChanged(nameof(HasValidationMessage));

    private TransportAddressFamily CurrentEndpointFamily => EndpointFamilyIndex switch
    {
        1 => TransportAddressFamily.Ipv6,
        2 => TransportAddressFamily.Domain,
        _ => TransportAddressFamily.Ipv4
    };

    private void RebuildDraftForNewServer()
    {
        ValidationMessage = string.Empty;
        if (SelectedServer is null)
        {
            _draft = null;
            return;
        }

        try
        {
            _draft = IngressOrchestrator.BuildNodeDraft(
                SelectedServer,
                TunnelProtocol.WireGuard,
                CurrentEndpointFamily,
                _settings,
                _existingTunnels,
                _existingNodes);

            InterfaceName = _draft.InterfaceName;
            ListenPort = _draft.ListenPort;
            Ipv4SubnetPreview = $"{_draft.Ipv4Subnet} (шлюз {_draft.Ipv4Gateway})";
            Ipv6SubnetPreview = $"{_draft.Ipv6Subnet} (шлюз {_draft.Ipv6Gateway})";
            UpdateEndpointPreview();
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
    }

    private void UpdateEndpointPreview()
    {
        if (SelectedServer is null)
        {
            EndpointPreview = "—";
            return;
        }

        var family = CurrentEndpointFamily;
        var host = TunnelOrchestrator.ResolveOuterHost(SelectedServer, family);
        EndpointPreview = host is not null
            ? TunnelOrchestrator.FormatEndpoint(host, ListenPort)
            : $"У сервера '{SelectedServer.Slug}' не задан {TunnelOrchestrator.GetTransportDisplayName(family)}!";
    }

    [RelayCommand]
    private void RandomizePort()
    {
        if (SelectedServer is null) return;
        try
        {
            var otherNodes = _editingOriginal is null
                ? _existingNodes
                : _existingNodes.Where(n => n.Id != _editingOriginal.Id).ToList();
            var used = IngressAllocator.GetUsedPortsOnServer(SelectedServer.Id, _existingTunnels, otherNodes);
            ListenPort = TunnelAllocator.AllocateRandomPort(_settings.PortRangeStart, _settings.PortRangeEnd, used, ListenPort);
            ValidationMessage = string.Empty;
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        ValidationMessage = string.Empty;
        if (SelectedServer is null)
        {
            ValidationMessage = "Выберите сервер.";
            return;
        }

        var iface = InterfaceName.Trim();
        if (string.IsNullOrWhiteSpace(iface) || iface.Length > TunnelAllocator.MaxLinuxInterfaceLength)
        {
            ValidationMessage = "Имя интерфейса должно быть длиной 1–15 символов.";
            return;
        }

        if (ListenPort is < 1 or > 65535)
        {
            ValidationMessage = "Порт должен быть в диапазоне 1–65535.";
            return;
        }

        int? mtu = null;
        if (!string.IsNullOrWhiteSpace(MtuText))
        {
            if (!int.TryParse(MtuText.Trim(), out var parsedMtu) || parsedMtu < 1200 || parsedMtu > 1500)
            {
                ValidationMessage = "MTU должен быть числом от 1200 до 1500 (или оставьте поле пустым).";
                return;
            }
            mtu = parsedMtu;
        }

        if (TunnelOrchestrator.ResolveOuterHost(SelectedServer, CurrentEndpointFamily) is null)
        {
            ValidationMessage = $"У сервера '{SelectedServer.Slug}' не задан {TunnelOrchestrator.GetTransportDisplayName(CurrentEndpointFamily)}.";
            return;
        }

        if (_draft is null)
        {
            ValidationMessage = "Не удалось подготовить параметры входного узла.";
            return;
        }

        _draft.InterfaceName = iface;
        _draft.EndpointFamily = CurrentEndpointFamily;
        _draft.ListenPort = ListenPort;
        _draft.DnsV4 = DnsV4.Trim();
        _draft.DnsV6 = DnsV6.Trim();
        _draft.Mtu = mtu;
        _draft.IsEnabled = IsEnabled;
        _draft.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();

        IsSaving = true;
        try
        {
            await _orchestrator.SyncNodeAsync(_draft, SelectedServer, _settings);
            CloseRequested?.Invoke(_draft);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
