using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class TunnelEditorViewModel : ObservableObject
{
    private readonly TunnelOrchestrator _orchestrator;
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<Tunnel> _existingTunnels;
    private Tunnel? _draft;

    public ObservableCollection<Server> AvailableServers { get; }

    [ObservableProperty] private Server? _selectedServerA;
    [ObservableProperty] private Server? _selectedServerB;
    [ObservableProperty] private int _directionIndex; // 0: A->B, 1: B->A, 2: A<->B
    [ObservableProperty] private int _transportIndex; // 0: IPv4, 1: IPv6

    [ObservableProperty] private string _interfaceA = string.Empty;
    [ObservableProperty] private string _interfaceB = string.Empty;
    [ObservableProperty] private int _listenPort = 51820;
    [ObservableProperty] private string _comment = string.Empty;

    [ObservableProperty] private string _ipv4SubnetPreview = "—";
    [ObservableProperty] private string _ipv6SubnetPreview = "—";
    [ObservableProperty] private string _endpointPreview = "—";

    [ObservableProperty] private string _validationMessage = string.Empty;
    [ObservableProperty] private bool _isCreating;

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);

    public event Action<Tunnel?>? CloseRequested;

    public TunnelEditorViewModel(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> existingTunnels,
        AppSettings settings,
        TunnelOrchestrator orchestrator)
    {
        AvailableServers = new ObservableCollection<Server>(servers.OrderBy(s => s.Slug, StringComparer.OrdinalIgnoreCase));
        _existingTunnels = existingTunnels;
        _settings = settings.Clone();
        _orchestrator = orchestrator;

        if (AvailableServers.Count > 0) SelectedServerA = AvailableServers[0];
        if (AvailableServers.Count > 1) SelectedServerB = AvailableServers[1];

        RecalculateDraft();
    }

    partial void OnSelectedServerAChanged(Server? value) => RecalculateDraft();
    partial void OnSelectedServerBChanged(Server? value) => RecalculateDraft();
    partial void OnDirectionIndexChanged(int value) => RecalculateDraft();
    partial void OnTransportIndexChanged(int value) => RecalculateDraft();
    partial void OnListenPortChanged(int value) => UpdateEndpointPreview();

    partial void OnValidationMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasValidationMessage));

    private TunnelDirection CurrentDirection => DirectionIndex switch
    {
        1 => TunnelDirection.BToA,
        2 => TunnelDirection.Bidirectional,
        _ => TunnelDirection.AToB
    };

    private TransportAddressFamily CurrentTransport => TransportIndex switch
    {
        1 => TransportAddressFamily.Ipv6,
        2 => TransportAddressFamily.Domain,
        _ => TransportAddressFamily.Ipv4
    };

    private void RecalculateDraft()
    {
        ValidationMessage = string.Empty;
        if (SelectedServerA is null || SelectedServerB is null || SelectedServerA.Id == SelectedServerB.Id)
        {
            _draft = null;
            InterfaceA = string.Empty;
            InterfaceB = string.Empty;
            Ipv4SubnetPreview = "—";
            Ipv6SubnetPreview = "—";
            EndpointPreview = "Выберите два разных сервера.";
            return;
        }

        try
        {
            _draft = TunnelOrchestrator.BuildDraft(
                SelectedServerA,
                SelectedServerB,
                CurrentDirection,
                CurrentTransport,
                _settings,
                _existingTunnels);

            InterfaceA = _draft.InterfaceA;
            InterfaceB = _draft.InterfaceB;
            ListenPort = _draft.ListenPort;
            Ipv4SubnetPreview = $"{_draft.Ipv4Subnet}  (A: {_draft.Ipv4AHost}, B: {_draft.Ipv4BHost})";
            Ipv6SubnetPreview = $"{_draft.Ipv6Subnet}  (A: {_draft.Ipv6AHost}, B: {_draft.Ipv6BHost})";
            UpdateEndpointPreview();
        }
        catch (Exception ex)
        {
            _draft = null;
            ValidationMessage = ex.Message;
        }
    }

    private void UpdateEndpointPreview()
    {
        if (SelectedServerA is null || SelectedServerB is null || SelectedServerA.Id == SelectedServerB.Id)
        {
            EndpointPreview = "—";
            return;
        }

        var parts = new List<string>(2);
        var label = TunnelOrchestrator.GetTransportDisplayName(CurrentTransport);
        if (CurrentDirection is TunnelDirection.AToB or TunnelDirection.Bidirectional)
        {
            var hostB = TunnelOrchestrator.ResolveOuterHost(SelectedServerB, CurrentTransport);
            parts.Add($"{SelectedServerA.Slug} → {(hostB is null ? $"<не задан {label}>" : TunnelOrchestrator.FormatEndpoint(hostB, ListenPort))}");
        }
        if (CurrentDirection is TunnelDirection.BToA or TunnelDirection.Bidirectional)
        {
            var hostA = TunnelOrchestrator.ResolveOuterHost(SelectedServerA, CurrentTransport);
            parts.Add($"{SelectedServerB.Slug} → {(hostA is null ? $"<не задан {label}>" : TunnelOrchestrator.FormatEndpoint(hostA, ListenPort))}");
        }
        EndpointPreview = string.Join("  |  ", parts);
    }

    [RelayCommand]
    private void RandomizePort()
    {
        ValidationMessage = string.Empty;
        try
        {
            var used = (SelectedServerA is not null && SelectedServerB is not null && SelectedServerA.Id != SelectedServerB.Id)
                ? TunnelOrchestrator.GetUsedListenerPorts(SelectedServerA, SelectedServerB, CurrentDirection, _existingTunnels)
                : new HashSet<int>();

            ListenPort = TunnelAllocator.AllocateRandomPort(
                _settings.PortRangeStart,
                _settings.PortRangeEnd,
                used,
                excludePort: ListenPort);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        ValidationMessage = string.Empty;

        if (SelectedServerA is null || SelectedServerB is null || SelectedServerA.Id == SelectedServerB.Id)
        {
            ValidationMessage = "Выберите два разных сервера.";
            return;
        }

        if (_draft is null)
        {
            ValidationMessage = "Не удалось рассчитать параметры туннеля.";
            return;
        }

        var ifaceA = InterfaceA.Trim();
        var ifaceB = InterfaceB.Trim();
        if (!IfaceRegex().IsMatch(ifaceA) || !IfaceRegex().IsMatch(ifaceB))
        {
            ValidationMessage = "Имена интерфейсов должны содержать 1–15 символов: латиница, цифры, '_' или '-'.";
            return;
        }

        if (ListenPort is < 1 or > 65535)
        {
            ValidationMessage = "UDP-порт должен быть в диапазоне 1–65535.";
            return;
        }

        var sshErrors = ServerValidator.ValidateSshSettings(_settings);
        if (sshErrors.Count > 0)
        {
            ValidationMessage = string.Join("\n", sshErrors);
            return;
        }

        _draft.InterfaceA = ifaceA;
        _draft.InterfaceB = ifaceB;
        _draft.ListenPort = ListenPort;
        _draft.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim();

        IsCreating = true;
        try
        {
            await _orchestrator.CreateTunnelAsync(_draft, SelectedServerA, SelectedServerB, _settings);
            CloseRequested?.Invoke(_draft);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }
        finally
        {
            IsCreating = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,15}$", RegexOptions.Compiled)]
    private static partial Regex IfaceRegex();
}
