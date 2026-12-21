using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class IngressNodeItemViewModel : ObservableObject
{
    public IngressNode Model { get; private set; }

    [ObservableProperty] private TunnelLiveState _state = TunnelLiveState.Unknown;
    [ObservableProperty] private string _serverSlug = string.Empty;
    [ObservableProperty] private string _serverEndpointDisplay = "—";
    [ObservableProperty] private string _interfaceName = string.Empty;
    [ObservableProperty] private string _protocolDisplay = "WG";
    [ObservableProperty] private int _listenPort;
    [ObservableProperty] private string _portDisplay = "—";
    [ObservableProperty] private string _subnetsDisplay = string.Empty;
    [ObservableProperty] private string _dnsDisplay = string.Empty;
    [ObservableProperty] private string _clientsCountDisplay = "0 / 0";
    [ObservableProperty] private string _routeSummary = "—";
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string? _lastError;

    public Guid Id => Model.Id;
    public Guid ServerId => Model.ServerId;
    public bool IsOutbound => Model.Direction == IngressDirection.OutboundInitiator;

    public string StatusSymbol => !IsEnabled ? "○" : State switch
    {
        TunnelLiveState.Up => "●",
        TunnelLiveState.Stale => "●",
        TunnelLiveState.Checking => "◐",
        TunnelLiveState.Down => "●",
        TunnelLiveState.Error => "●",
        _ => "○"
    };

    public string StatusText => !IsEnabled ? "OFF" : State switch
    {
        TunnelLiveState.Up => "UP",
        TunnelLiveState.Stale => "STALE",
        TunnelLiveState.Checking => "CHECK…",
        TunnelLiveState.Down => "DOWN",
        TunnelLiveState.Error => "ERR",
        _ => "READY"
    };

    public string StatusColor => !IsEnabled ? "#94A3B8" : State switch
    {
        TunnelLiveState.Up => "#4ADE80",
        TunnelLiveState.Stale => "#FACC15",
        TunnelLiveState.Checking => "#FACC15",
        TunnelLiveState.Down => "#F87171",
        TunnelLiveState.Error => "#F87171",
        _ => "#94A3B8"
    };

    public IngressNodeItemViewModel(IngressNode model, Server? server, int totalClients, int activeClients, string? outboundPeerEndpoint = null)
    {
        Model = model;
        UpdateFromModel(model, server, totalClients, activeClients, outboundPeerEndpoint);
    }

    partial void OnStateChanged(TunnelLiveState value) => NotifyStatusChanged();
    partial void OnIsEnabledChanged(bool value) => NotifyStatusChanged();

    private void NotifyStatusChanged()
    {
        OnPropertyChanged(nameof(StatusSymbol));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColor));
    }

    public void UpdateFromModel(IngressNode model, Server? server, int totalClients, int activeClients, string? outboundPeerEndpoint = null)
    {
        Model = model;
        IsEnabled = model.IsEnabled;
        InterfaceName = model.InterfaceName;
        var baseProto = model.Protocol == TunnelProtocol.AmneziaWg
            ? (AwgObfuscationParams.TryParse(model.AwgParamsJson)?.Version == AwgVersion.V2_0 ? "AWG 2.0" : "AWG 3.1")
            : "WG";
        var isOutbound = model.Direction == IngressDirection.OutboundInitiator;
        ProtocolDisplay = isOutbound ? $"{baseProto} →" : baseProto;
        ListenPort = model.ListenPort;
        PortDisplay = isOutbound ? "—" : (model.ListenPort > 0 ? model.ListenPort.ToString() : "—");
        ServerSlug = server?.Slug ?? "?";

        if (isOutbound)
        {
            ServerEndpointDisplay = string.IsNullOrWhiteSpace(outboundPeerEndpoint)
                ? "— (пир не добавлен)"
                : outboundPeerEndpoint.Trim();
        }
        else if (server is not null)
        {
            var host = TunnelOrchestrator.ResolveOuterHost(server, model.EndpointFamily);
            ServerEndpointDisplay = host is not null
                ? TunnelOrchestrator.FormatEndpoint(host, model.ListenPort)
                : $"({TunnelOrchestrator.GetTransportDisplayName(model.EndpointFamily)} не задан)";
        }
        else
        {
            ServerEndpointDisplay = "—";
        }

        SubnetsDisplay = $"{model.Ipv4Subnet} · {model.Ipv6Subnet}";
        var dns = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(model.DnsV4)) dns.Add(model.DnsV4);
        if (!string.IsNullOrWhiteSpace(model.DnsV6)) dns.Add(model.DnsV6);
        DnsDisplay = dns.Count > 0 ? string.Join(", ", dns) : "—";
        ClientsCountDisplay = $"{activeClients} / {totalClients}";
    }

    public void UpdateOutboundPeerEndpoint(string? remoteEndpoint)
    {
        if (Model.Direction != IngressDirection.OutboundInitiator)
            return;
        ServerEndpointDisplay = string.IsNullOrWhiteSpace(remoteEndpoint)
            ? "— (пир не добавлен)"
            : remoteEndpoint.Trim();
    }

    public void UpdateClientsCount(int totalClients, int activeClients)
    {
        ClientsCountDisplay = $"{activeClients} / {totalClients}";
    }

    public void ApplyLiveStatus(WgInterfaceStatus? ifaceStatus, int totalClients, int activeClients)
    {
        UpdateClientsCount(totalClients, activeClients);
        LastError = null;

        if (!Model.IsEnabled)
        {
            State = TunnelLiveState.Unknown;
            return;
        }

        if (ifaceStatus is null)
        {
            State = TunnelLiveState.Down;
            return;
        }

        var latestHs = ifaceStatus.Peers.Count > 0
            ? ifaceStatus.Peers.Max(p => p.LatestHandshakeUnix)
            : 0;

        if (latestHs <= 0)
        {
            State = TunnelLiveState.Up;
            return;
        }

        var ageSec = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - latestHs);
        State = ageSec <= 180 ? TunnelLiveState.Up : TunnelLiveState.Stale;
    }
}
