using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class TunnelItemViewModel : ObservableObject
{
    public Tunnel Model { get; private set; }

    [ObservableProperty] private TunnelLiveState _state = TunnelLiveState.Unknown;
    [ObservableProperty] private string _serverASlug = "?";
    [ObservableProperty] private string _serverBSlug = "?";
    [ObservableProperty] private string _handshakeDisplay = "—";
    [ObservableProperty] private string _trafficDisplay = "—";
    [ObservableProperty] private string _rttDisplay = "—";
    [ObservableProperty] private string _lastBenchmarkDisplay = "—";
    [ObservableProperty] private string _sideAStatusSummary = "—";
    [ObservableProperty] private string _sideBStatusSummary = "—";
    [ObservableProperty] private string? _lastError;

    public Guid Id => Model.Id;
    public string InterfacePair => $"{Model.InterfaceA} ↔ {Model.InterfaceB}";
    public string SubnetsDisplay => $"{Model.Ipv4Subnet} · {Model.Ipv6Subnet}";
    public string ProtocolTransportDisplay
    {
        get
        {
            var proto = Model.Protocol == TunnelProtocol.AmneziaWg ? "AWG" : "WG";
            var transport = Model.TransportFamily switch
            {
                TransportAddressFamily.Ipv6 => "v6",
                TransportAddressFamily.Domain => "DNS",
                _ => "v4"
            };
            return $"{proto} {transport}";
        }
    }

    public string DirectionDisplay => Model.Direction switch
    {
        TunnelDirection.AToB => $"{ServerASlug} → {ServerBSlug}",
        TunnelDirection.BToA => $"{ServerBSlug} → {ServerASlug}",
        _ => $"{ServerASlug} ↔ {ServerBSlug}"
    };

    public string PortDisplay => Model.ListenPort > 0 ? Model.ListenPort.ToString() : "—";
    public string InnerAddressesA => $"{Model.Ipv4A}, {Model.Ipv6A}";
    public string InnerAddressesB => $"{Model.Ipv4B}, {Model.Ipv6B}";
    public string CommentDisplay => string.IsNullOrWhiteSpace(Model.Comment) ? "—" : Model.Comment;

    public string StatusSymbol => State switch
    {
        TunnelLiveState.Up => "●",
        TunnelLiveState.Stale => "●",
        TunnelLiveState.Checking => "◐",
        TunnelLiveState.Down => "●",
        TunnelLiveState.Error => "●",
        _ => "○"
    };

    public string StatusText => State switch
    {
        TunnelLiveState.Up => "UP",
        TunnelLiveState.Stale => "STALE",
        TunnelLiveState.Checking => "CHECK…",
        TunnelLiveState.Down => "DOWN",
        TunnelLiveState.Error => "ERROR",
        _ => "UNKNOWN"
    };

    public string StatusColor => State switch
    {
        TunnelLiveState.Up => "#4ADE80",
        TunnelLiveState.Stale => "#FACC15",
        TunnelLiveState.Checking => "#60A5FA",
        TunnelLiveState.Down => "#F87171",
        TunnelLiveState.Error => "#F87171",
        _ => "#94A3B8"
    };

    public TunnelItemViewModel(Tunnel model, string serverASlug, string serverBSlug)
    {
        Model = model;
        ServerASlug = serverASlug;
        ServerBSlug = serverBSlug;
        RttDisplay = model.FormatLastPing() ?? "—";
    }

    public void UpdateServerSlugs(string slugA, string slugB)
    {
        ServerASlug = slugA;
        ServerBSlug = slugB;
        OnPropertyChanged(nameof(DirectionDisplay));
    }

    partial void OnStateChanged(TunnelLiveState value)
    {
        OnPropertyChanged(nameof(StatusSymbol));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColor));
    }

    public void ApplyLiveStatus(WgInterfaceStatus? sideA, WgInterfaceStatus? sideB)
    {
        SideAStatusSummary = FormatInterfaceSummary(sideA);
        SideBStatusSummary = FormatInterfaceSummary(sideB);

        if (sideA is null && sideB is null)
        {
            State = TunnelLiveState.Down;
            HandshakeDisplay = "never";
            TrafficDisplay = "—";
            return;
        }

        var peerA = sideA?.Peers.FirstOrDefault();
        var peerB = sideB?.Peers.FirstOrDefault();

        var latestHs = Math.Max(peerA?.LatestHandshakeUnix ?? 0, peerB?.LatestHandshakeUnix ?? 0);
        HandshakeDisplay = FormatHandshakeAgo(latestHs);

        var rx = peerA?.RxBytes ?? peerB?.RxBytes ?? 0;
        var tx = peerA?.TxBytes ?? peerB?.TxBytes ?? 0;
        TrafficDisplay = $"{FormatBytes(rx)} / {FormatBytes(tx)}";

        if (sideA is null || sideB is null)
        {
            State = TunnelLiveState.Down;
            return;
        }

        if (latestHs <= 0)
        {
            State = TunnelLiveState.Down;
            return;
        }

        var ageSec = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - latestHs);
        State = ageSec <= 180 ? TunnelLiveState.Up : TunnelLiveState.Stale;
    }

    public void ApplyPingSummary(TunnelPingSummary ping, DateTimeOffset? measuredUtc = null)
    {
        Model.LastPingV4Ms = ping.Ipv4?.Reachable == true && ping.Ipv4.AvgRttMs.HasValue
            ? ping.Ipv4.AvgRttMs.Value
            : null;
        Model.LastPingV6Ms = ping.Ipv6?.Reachable == true && ping.Ipv6.AvgRttMs.HasValue
            ? ping.Ipv6.AvgRttMs.Value
            : null;
        Model.LastPingUtc = measuredUtc ?? DateTimeOffset.UtcNow;
        RttDisplay = Model.FormatLastPing() ?? "—";
    }

    public void ApplyLatestBenchmark(BenchmarkRun? run)
    {
        LastBenchmarkDisplay = run is null ? "—" : run.ShortSummary;
    }

    private static string FormatInterfaceSummary(WgInterfaceStatus? iface)
    {
        if (iface is null)
            return "интерфейс отсутствует";

        var peer = iface.Peers.FirstOrDefault();
        var hs = peer is null ? "no peer" : FormatHandshakeAgo(peer.LatestHandshakeUnix);
        var rxTx = peer is null ? "—" : $"↓{FormatBytes(peer.RxBytes)} ↑{FormatBytes(peer.TxBytes)}";
        var ep = string.IsNullOrWhiteSpace(peer?.Endpoint) ? "—" : peer.Endpoint;
        return $"port:{iface.ListenPort} | ep:{ep} | hs:{hs} | {rxTx}";
    }

    private static string FormatHandshakeAgo(long unixSeconds)
    {
        if (unixSeconds <= 0) return "never";
        var age = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unixSeconds);
        if (age < 60) return $"{age}s ago";
        if (age < 3600) return $"{age / 60}m ago";
        return $"{age / 3600}h ago";
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        var idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return idx == 0 ? $"{value:0} {units[idx]}" : $"{value:0.#} {units[idx]}";
    }
}
