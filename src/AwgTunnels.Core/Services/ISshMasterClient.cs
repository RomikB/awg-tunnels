using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public interface ISshMasterClient
{
    event Action<CommandLogEntry>? CommandLogged;

    Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<SelfUpdateResult> SelfUpdateAsync(Server server, AppSettings settings, string? refName = null, CancellationToken ct = default);
    Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<WgCreateResult> CreateWgInterfaceAsync(Server server, AppSettings settings, WgCreateRequest request, CancellationToken ct = default);
    Task<WgSetPeerResult> SetWgPeerAsync(Server server, AppSettings settings, WgSetPeerRequest request, CancellationToken ct = default);
    Task<WgSetTransitResult> SetWgTransitAsync(Server server, AppSettings settings, string interfaceName, bool enabled, string? peerIpv4Allowed = null, string? peerIpv6Allowed = null, CancellationToken ct = default);
    Task<WgIngressSyncResult> SyncWgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default);
    Task<WgDeleteResult> DeleteWgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default);
    Task<WgStatusResult> GetWgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<WgKeyEnsureResult> EnsureAwgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<WgIngressSyncResult> SyncAwgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default);
    Task<WgDeleteResult> DeleteAwgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default);
    Task<AwgStatusResult> GetAwgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<RouteSyncResult> SyncRoutesAsync(Server server, AppSettings settings, string manifest, CancellationToken ct = default);
    Task<RouteStatusResult> GetRouteStatusAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<RouteClearResult> ClearRoutesAsync(Server server, AppSettings settings, CancellationToken ct = default);
    Task<PingResult> PingAsync(Server server, AppSettings settings, string targetIp, int count = 2, CancellationToken ct = default);
    Task<Iperf3ServerStartResult> StartIperf3ServerAsync(Server server, AppSettings settings, string bindIp, int port, int timeoutSec, CancellationToken ct = default);
    Task<string> RunIperf3ClientAsync(Server server, AppSettings settings, Iperf3ClientRequest request, CancellationToken ct = default);
}
