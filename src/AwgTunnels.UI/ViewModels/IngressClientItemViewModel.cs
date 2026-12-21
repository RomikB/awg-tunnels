using AwgTunnels.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AwgTunnels.UI.ViewModels;

public sealed partial class IngressClientItemViewModel : ObservableObject
{
    public IngressClient Model { get; private set; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _ipv4Address = string.Empty;
    [ObservableProperty] private string _ipv6Address = string.Empty;
    [ObservableProperty] private string _addressesDisplay = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _handshakeDisplay = "—";
    [ObservableProperty] private string _trafficDisplay = "—";
    [ObservableProperty] private string _remoteEndpointDisplay = "—";
    [ObservableProperty] private string _statusText = "IDLE";
    [ObservableProperty] private string _statusSymbol = "○";
    [ObservableProperty] private string _statusColor = "#94A3B8";

    public Guid Id => Model.Id;
    public Guid IngressNodeId => Model.IngressNodeId;
    public bool CanExportConfig => !string.IsNullOrWhiteSpace(Model.PrivateKey);
    public string ToggleTooltip => IsEnabled ? "Отключить устройство" : "Включить устройство";
    public string ToggleIcon => IsEnabled ? "⏸" : "▶";

    public IngressClientItemViewModel(IngressClient model)
    {
        Model = model;
        UpdateFromModel(model);
    }

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ToggleTooltip));
        OnPropertyChanged(nameof(ToggleIcon));
    }

    public void UpdateFromModel(IngressClient model)
    {
        Model = model;
        Name = model.Name;
        Ipv4Address = model.Ipv4Address;
        Ipv6Address = model.Ipv6Address;
        AddressesDisplay = $"{model.Ipv4Host} · {model.Ipv6Host}";
        IsEnabled = model.IsEnabled;
        OnPropertyChanged(nameof(CanExportConfig));

        if (!model.IsEnabled)
        {
            StatusSymbol = "○";
            StatusText = "OFF";
            StatusColor = "#94A3B8";
            HandshakeDisplay = "disabled";
            TrafficDisplay = "—";
            RemoteEndpointDisplay = "—";
        }
        else if (StatusText == "OFF")
        {
            StatusSymbol = "○";
            StatusText = "IDLE";
            StatusColor = "#94A3B8";
            HandshakeDisplay = "—";
            TrafficDisplay = "—";
        }
    }

    public void ApplyLivePeerStatus(WgPeerStatus? peer)
    {
        if (!Model.IsEnabled)
        {
            StatusSymbol = "○";
            StatusText = "OFF";
            StatusColor = "#94A3B8";
            HandshakeDisplay = "disabled";
            TrafficDisplay = "—";
            RemoteEndpointDisplay = "—";
            return;
        }

        if (peer is null)
        {
            StatusSymbol = "○";
            StatusText = "IDLE";
            StatusColor = "#94A3B8";
            HandshakeDisplay = "never";
            TrafficDisplay = "—";
            RemoteEndpointDisplay = "—";
            return;
        }

        HandshakeDisplay = FormatHandshakeAgo(peer.LatestHandshakeUnix);
        TrafficDisplay = $"{FormatBytes(peer.RxBytes)} / {FormatBytes(peer.TxBytes)}";
        RemoteEndpointDisplay = string.IsNullOrWhiteSpace(peer.Endpoint)
            ? (string.IsNullOrWhiteSpace(Model.RemoteEndpoint) ? "—" : Model.RemoteEndpoint)
            : peer.Endpoint;

        if (peer.LatestHandshakeUnix <= 0)
        {
            StatusSymbol = "○";
            StatusText = "IDLE";
            StatusColor = "#94A3B8";
            return;
        }

        var ageSec = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - peer.LatestHandshakeUnix);
        if (ageSec <= 180)
        {
            StatusSymbol = "●";
            StatusText = "ACTIVE";
            StatusColor = "#4ADE80";
        }
        else
        {
            StatusSymbol = "●";
            StatusText = "STALE";
            StatusColor = "#FACC15";
        }
    }

    private static string FormatHandshakeAgo(long unixSeconds)
    {
        if (unixSeconds <= 0) return "never";
        var age = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unixSeconds);
        if (age < 60) return $"{age}s ago";
        if (age < 3600) return $"{age / 60}m {age % 60}s ago";
        if (age < 86400) return $"{age / 3600}h {(age % 3600) / 60}m ago";
        return $"{age / 86400}d ago";
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}
