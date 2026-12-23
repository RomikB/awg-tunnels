using System.Text.Json.Serialization;

namespace AwgTunnels.Core.Models;

public sealed class ToolAvailability
{
    [JsonPropertyName("wg")]
    public bool Wg { get; set; }

    [JsonPropertyName("wg_quick")]
    public bool WgQuick { get; set; }

    [JsonPropertyName("awg")]
    public bool Awg { get; set; }

    [JsonPropertyName("awg_quick")]
    public bool AwgQuick { get; set; }

    [JsonPropertyName("iperf3")]
    public bool Iperf3 { get; set; }

    [JsonPropertyName("nft")]
    public bool Nft { get; set; }

    [JsonPropertyName("ip")]
    public bool Ip { get; set; }
}

public sealed class ServerInfoResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("platform")]
    public string? Platform { get; set; }

    [JsonPropertyName("hostname")]
    public string? Hostname { get; set; }

    [JsonPropertyName("os")]
    public string? Os { get; set; }

    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    [JsonPropertyName("tools")]
    public ToolAvailability? Tools { get; set; }

    [JsonPropertyName("wg_public_key")]
    public string? WgPublicKey { get; set; }

    [JsonPropertyName("awg_public_key")]
    public string? AwgPublicKey { get; set; }

    [JsonPropertyName("awg_version")]
    public string? AwgVersion { get; set; }

    [JsonPropertyName("default_wan_v4")]
    public string? DefaultWanV4 { get; set; }

    [JsonPropertyName("default_wan_v6")]
    public string? DefaultWanV6 { get; set; }
}

public sealed class SelfUpdateResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("previous_version")]
    public string? PreviousVersion { get; set; }

    [JsonPropertyName("new_version")]
    public string? NewVersion { get; set; }
}

public sealed class WgKeyEnsureResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("created")]
    public bool Created { get; set; }

    [JsonPropertyName("public_key")]
    public string? PublicKey { get; set; }
}

public sealed class WgCreateRequest
{
    public required string InterfaceName { get; init; }
    public required string LocalIpv4Cidr { get; init; }
    public required string LocalIpv6Cidr { get; init; }
    public string? PeerPublicKey { get; init; }
    public string? PeerIpv4Allowed { get; init; }
    public string? PeerIpv6Allowed { get; init; }
    public int? ListenPort { get; init; }
    public string? Endpoint { get; init; }
    public int KeepaliveSeconds { get; init; } = 25;
    public bool Transit { get; init; }
    public bool Force { get; init; }
}

public sealed class WgSetPeerRequest
{
    public required string InterfaceName { get; init; }
    public required string PeerPublicKey { get; init; }
    public string? PeerIpv4Allowed { get; init; }
    public string? PeerIpv6Allowed { get; init; }
    public string? Endpoint { get; init; }
    public int KeepaliveSeconds { get; init; }
    public bool Transit { get; init; }
}

public sealed class WgSetPeerResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("iface")]
    public string? InterfaceName { get; set; }

    [JsonPropertyName("peer_public_key")]
    public string? PeerPublicKey { get; set; }

    [JsonPropertyName("reloaded_live")]
    public bool ReloadedLive { get; set; }
}

public sealed class WgCreateResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("iface")]
    public string? InterfaceName { get; set; }

    [JsonPropertyName("listen_port")]
    public int ListenPort { get; set; }

    [JsonPropertyName("public_key")]
    public string? PublicKey { get; set; }

    [JsonPropertyName("transit")]
    public bool Transit { get; set; }
}

public sealed class WgSetTransitResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("iface")]
    public string? InterfaceName { get; set; }

    [JsonPropertyName("transit")]
    public bool Transit { get; set; }

    [JsonPropertyName("changed")]
    public bool Changed { get; set; }
}

public sealed class WgIngressPeerSpec
{
    public required string PublicKey { get; init; }
    public required string Ipv4Allowed { get; init; }
    public required string Ipv6Allowed { get; init; }
    public string? Endpoint { get; init; }
    public int? KeepaliveSeconds { get; init; }
    public string? ExtraAllowedIps { get; init; }
    public string? PresharedKey { get; init; }
}

public sealed class WgIngressSyncRequest
{
    public required string InterfaceName { get; init; }
    public required string GatewayIpv4Cidr { get; init; }
    public required string GatewayIpv6Cidr { get; init; }
    public int ListenPort { get; init; }
    public bool IsOutboundInitiator { get; init; }
    public bool SkipFirewall { get; init; }
    public AwgObfuscationParams? AwgParams { get; init; }
    public IReadOnlyList<WgIngressPeerSpec> Peers { get; init; } = [];
}

public sealed class WgIngressSyncResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("iface")]
    public string? InterfaceName { get; set; }

    [JsonPropertyName("listen_port")]
    public int ListenPort { get; set; }

    [JsonPropertyName("public_key")]
    public string? PublicKey { get; set; }

    [JsonPropertyName("peer_count")]
    public int PeerCount { get; set; }

    [JsonPropertyName("reloaded_live")]
    public bool ReloadedLive { get; set; }
}

public sealed class RouteSyncResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("return_count")]
    public int ReturnCount { get; set; }

    [JsonPropertyName("forward_count")]
    public int ForwardCount { get; set; }

    [JsonPropertyName("exit_count")]
    public int ExitCount { get; set; }

    [JsonPropertyName("mss")]
    public bool Mss { get; set; }

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = [];
}

public sealed class RouteStatusResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("has_config")]
    public bool HasConfig { get; set; }

    [JsonPropertyName("ip_forward_v4")]
    public bool IpForwardV4 { get; set; }

    [JsonPropertyName("ip_forward_v6")]
    public bool IpForwardV6 { get; set; }

    [JsonPropertyName("nft_table_present")]
    public bool NftTablePresent { get; set; }

    [JsonPropertyName("service_enabled")]
    public bool ServiceEnabled { get; set; }

    [JsonPropertyName("rule_count_v4")]
    public int RuleCountV4 { get; set; }

    [JsonPropertyName("rule_count_v6")]
    public int RuleCountV6 { get; set; }

    [JsonPropertyName("default_wan_v4")]
    public string? DefaultWanV4 { get; set; }

    [JsonPropertyName("default_wan_v6")]
    public string? DefaultWanV6 { get; set; }

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = [];
}

public sealed class RouteClearResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("cleared")]
    public bool Cleared { get; set; }
}

public sealed class WgDeleteResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("iface")]
    public string? InterfaceName { get; set; }

    [JsonPropertyName("deleted")]
    public bool Deleted { get; set; }
}

public sealed class WgPeerStatus
{
    [JsonPropertyName("public_key")]
    public string PublicKey { get; set; } = string.Empty;

    [JsonPropertyName("endpoint")]
    public string? Endpoint { get; set; }

    [JsonPropertyName("allowed_ips")]
    public string AllowedIps { get; set; } = string.Empty;

    [JsonPropertyName("latest_handshake_unix")]
    public long LatestHandshakeUnix { get; set; }

    [JsonPropertyName("rx_bytes")]
    public long RxBytes { get; set; }

    [JsonPropertyName("tx_bytes")]
    public long TxBytes { get; set; }

    [JsonPropertyName("keepalive")]
    public int Keepalive { get; set; }
}

public sealed class WgInterfaceStatus
{
    [JsonPropertyName("iface")]
    public string InterfaceName { get; set; } = string.Empty;

    [JsonPropertyName("public_key")]
    public string PublicKey { get; set; } = string.Empty;

    [JsonPropertyName("listen_port")]
    public int ListenPort { get; set; }

    [JsonPropertyName("peers")]
    public List<WgPeerStatus> Peers { get; set; } = [];
}

public sealed class WgStatusResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("wg_installed")]
    public bool WgInstalled { get; set; }

    [JsonPropertyName("interfaces")]
    public List<WgInterfaceStatus> Interfaces { get; set; } = [];
}

public sealed class AwgStatusResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("awg_installed")]
    public bool AwgInstalled { get; set; }

    [JsonPropertyName("interfaces")]
    public List<WgInterfaceStatus> Interfaces { get; set; } = [];
}

public sealed class PingResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("target")]
    public string Target { get; set; } = string.Empty;

    [JsonPropertyName("reachable")]
    public bool Reachable { get; set; }

    [JsonPropertyName("avg_rtt_ms")]
    public double? AvgRttMs { get; set; }

    [JsonPropertyName("packet_loss_pct")]
    public double PacketLossPct { get; set; }
}

public sealed class CommandLogEntry
{
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ServerSlug { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public bool Success { get; init; }
    public int? ExitCode { get; init; }
    public string Output { get; init; } = string.Empty;
    public long DurationMs { get; init; }

    public string FormattedLine =>
        $"[{TimestampUtc.ToLocalTime():HH:mm:ss}] [{ServerSlug}] {(Success ? "OK" : "ERR")} ({DurationMs}ms) $ {Command}";
}
