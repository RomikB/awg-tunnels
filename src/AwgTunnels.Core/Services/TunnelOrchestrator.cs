using System.Net;
using System.Net.Sockets;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Storage;

namespace AwgTunnels.Core.Services;

public sealed record TunnelPingSummary(PingResult? Ipv4, PingResult? Ipv6);

public sealed class TunnelOrchestrator(
    ISshMasterClient sshClient,
    ServerRepository serverRepo,
    TunnelRepository tunnelRepo)
{
    public static string FormatEndpoint(string host, int port)
    {
        var trimmed = host.Trim();
        if (IPAddress.TryParse(trimmed, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            return $"[{ip}]:{port}";

        if (trimmed.Contains(':') && !trimmed.StartsWith('['))
            return $"[{trimmed}]:{port}";

        return $"{trimmed}:{port}";
    }

    public static string? ResolveOuterHost(Server server, TransportAddressFamily family) => family switch
    {
        TransportAddressFamily.Ipv6 => string.IsNullOrWhiteSpace(server.Ipv6Address) ? null : server.Ipv6Address.Trim(),
        TransportAddressFamily.Domain => string.IsNullOrWhiteSpace(server.Domain) ? null : server.Domain.Trim(),
        _ => string.IsNullOrWhiteSpace(server.Ipv4Address) ? null : server.Ipv4Address.Trim()
    };

    public static string GetTransportDisplayName(TransportAddressFamily family) => family switch
    {
        TransportAddressFamily.Ipv6 => "IPv6",
        TransportAddressFamily.Domain => "домен",
        _ => "IPv4"
    };

    public static HashSet<int> GetUsedListenerPorts(
        Server serverA,
        Server serverB,
        TunnelDirection direction,
        IReadOnlyList<Tunnel> existingTunnels)
    {
        var usedPortsOnListeners = new HashSet<int>();
        foreach (var t in existingTunnels)
        {
            var listensOnA = t.Direction is TunnelDirection.BToA or TunnelDirection.Bidirectional;
            var listensOnB = t.Direction is TunnelDirection.AToB or TunnelDirection.Bidirectional;

            if (direction is TunnelDirection.AToB or TunnelDirection.Bidirectional)
            {
                if ((t.ServerAId == serverB.Id && listensOnA) || (t.ServerBId == serverB.Id && listensOnB))
                    usedPortsOnListeners.Add(t.ListenPort);
            }
            if (direction is TunnelDirection.BToA or TunnelDirection.Bidirectional)
            {
                if ((t.ServerAId == serverA.Id && listensOnA) || (t.ServerBId == serverA.Id && listensOnB))
                    usedPortsOnListeners.Add(t.ListenPort);
            }
        }
        return usedPortsOnListeners;
    }

    public static Tunnel BuildDraft(
        Server serverA,
        Server serverB,
        TunnelDirection direction,
        TransportAddressFamily transportFamily,
        AppSettings settings,
        IReadOnlyList<Tunnel> existingTunnels)
    {
        var usedIndices = existingTunnels.Select(t => t.SubnetIndex).ToHashSet();
        var usedIfacesA = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedIfacesB = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in existingTunnels)
        {
            if (t.ServerAId == serverA.Id) usedIfacesA.Add(t.InterfaceA);
            if (t.ServerBId == serverA.Id) usedIfacesA.Add(t.InterfaceB);
            if (t.ServerAId == serverB.Id) usedIfacesB.Add(t.InterfaceA);
            if (t.ServerBId == serverB.Id) usedIfacesB.Add(t.InterfaceB);
        }

        var usedPortsOnListeners = GetUsedListenerPorts(serverA, serverB, direction, existingTunnels);

        var (ifaceA, ifaceB) = TunnelAllocator.GenerateInterfaceNames(
            TunnelProtocol.WireGuard,
            serverA.Slug,
            serverB.Slug,
            transportFamily,
            direction,
            usedIfacesA,
            usedIfacesB);

        var subnets = TunnelAllocator.AllocateDualStackSubnets(
            settings.Ipv4PoolCidr,
            settings.Ipv6PoolPrefix,
            usedIndices,
            existingTunnels.Select(t => t.Ipv4Subnet),
            existingTunnels.Select(t => t.Ipv6Subnet));

        var listenPort = TunnelAllocator.AllocatePort(
            settings.PortRangeStart,
            settings.PortRangeEnd,
            usedPortsOnListeners);

        return new Tunnel
        {
            Id = Guid.NewGuid(),
            ServerAId = serverA.Id,
            ServerBId = serverB.Id,
            Protocol = TunnelProtocol.WireGuard,
            TransportFamily = transportFamily,
            Direction = direction,
            InterfaceA = ifaceA,
            InterfaceB = ifaceB,
            SubnetIndex = subnets.SubnetIndex,
            Ipv4Subnet = subnets.Ipv4Subnet,
            Ipv4A = subnets.Ipv4A,
            Ipv4B = subnets.Ipv4B,
            Ipv6Subnet = subnets.Ipv6Subnet,
            Ipv6A = subnets.Ipv6A,
            Ipv6B = subnets.Ipv6B,
            ListenPort = listenPort,
            CreatedUtc = DateTimeOffset.UtcNow
        };
    }

    public async Task CreateTunnelAsync(
        Tunnel tunnel,
        Server serverA,
        Server serverB,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (serverA.Id == serverB.Id)
            throw new InvalidOperationException("Сервер A и сервер B должны отличаться.");

        // Validate outer endpoints for listening side(s) before making remote changes
        string? endpointForA = null;
        string? endpointForB = null;
        int? portOnA = null;
        int? portOnB = null;

        if (tunnel.Direction is TunnelDirection.AToB or TunnelDirection.Bidirectional)
        {
            var hostB = ResolveOuterHost(serverB, tunnel.TransportFamily)
                ?? throw new InvalidOperationException($"У сервера '{serverB.Slug}' не задан {GetTransportDisplayName(tunnel.TransportFamily)}.");
            portOnB = tunnel.ListenPort;
            endpointForA = FormatEndpoint(hostB, tunnel.ListenPort);
        }

        if (tunnel.Direction is TunnelDirection.BToA or TunnelDirection.Bidirectional)
        {
            var hostA = ResolveOuterHost(serverA, tunnel.TransportFamily)
                ?? throw new InvalidOperationException($"У сервера '{serverA.Slug}' не задан {GetTransportDisplayName(tunnel.TransportFamily)}.");
            portOnA = tunnel.ListenPort;
            endpointForB = FormatEndpoint(hostA, tunnel.ListenPort);
        }

        // Ensure WireGuard keys on both servers (single key per server)
        var pubA = await EnsureServerWgKeyAsync(serverA, settings, ct);
        var pubB = await EnsureServerWgKeyAsync(serverB, settings, ct);

        var reqA = new WgCreateRequest
        {
            InterfaceName = tunnel.InterfaceA,
            LocalIpv4Cidr = tunnel.Ipv4A,
            LocalIpv6Cidr = tunnel.Ipv6A,
            PeerPublicKey = pubB,
            PeerIpv4Allowed = $"{tunnel.Ipv4BHost}/32",
            PeerIpv6Allowed = $"{tunnel.Ipv6BHost}/128",
            ListenPort = portOnA,
            Endpoint = endpointForA,
            KeepaliveSeconds = endpointForA is not null ? 25 : 0
        };

        var reqB = new WgCreateRequest
        {
            InterfaceName = tunnel.InterfaceB,
            LocalIpv4Cidr = tunnel.Ipv4B,
            LocalIpv6Cidr = tunnel.Ipv6B,
            PeerPublicKey = pubA,
            PeerIpv4Allowed = $"{tunnel.Ipv4AHost}/32",
            PeerIpv6Allowed = $"{tunnel.Ipv6AHost}/128",
            ListenPort = portOnB,
            Endpoint = endpointForB,
            KeepaliveSeconds = endpointForB is not null ? 25 : 0
        };

        // Always create listener side first, then initiator side
        Server firstServer, secondServer;
        WgCreateRequest firstReq, secondReq;
        if (tunnel.Direction == TunnelDirection.BToA)
        {
            firstServer = serverA; firstReq = reqA;
            secondServer = serverB; secondReq = reqB;
        }
        else
        {
            firstServer = serverB; firstReq = reqB;
            secondServer = serverA; secondReq = reqA;
        }

        await sshClient.CreateWgInterfaceAsync(firstServer, settings, firstReq, ct);

        try
        {
            await sshClient.CreateWgInterfaceAsync(secondServer, settings, secondReq, ct);
        }
        catch (Exception createEx)
        {
            try
            {
                await sshClient.DeleteWgInterfaceAsync(firstServer, settings, firstReq.InterfaceName, CancellationToken.None);
            }
            catch (Exception rollbackEx)
            {
                throw new InvalidOperationException(
                    $"Ошибка на '{secondServer.Slug}': {createEx.Message}. Откат на '{firstServer.Slug}' также не удался: {rollbackEx.Message}",
                    createEx);
            }

            throw new InvalidOperationException(
                $"Ошибка на '{secondServer.Slug}': {createEx.Message}. Изменения на '{firstServer.Slug}' автоматически откачены.",
                createEx);
        }

        await tunnelRepo.UpsertAsync(tunnel, ct);
    }

    public async Task<List<string>> DeleteTunnelAsync(
        Tunnel tunnel,
        Server? serverA,
        Server? serverB,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var warnings = new List<string>();

        if (serverA is not null)
        {
            try
            {
                await sshClient.DeleteWgInterfaceAsync(serverA, settings, tunnel.InterfaceA, ct);
            }
            catch (Exception ex)
            {
                warnings.Add($"[{serverA.Slug}] {ex.Message}");
            }
        }

        if (serverB is not null)
        {
            try
            {
                await sshClient.DeleteWgInterfaceAsync(serverB, settings, tunnel.InterfaceB, ct);
            }
            catch (Exception ex)
            {
                warnings.Add($"[{serverB.Slug}] {ex.Message}");
            }
        }

        await tunnelRepo.DeleteAsync(tunnel.Id, ct);
        return warnings;
    }

    public async Task<TunnelPingSummary> PingTunnelAsync(
        Tunnel tunnel,
        Server serverA,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var taskV4 = sshClient.PingAsync(serverA, settings, tunnel.Ipv4BHost, 2, ct);
        var taskV6 = sshClient.PingAsync(serverA, settings, tunnel.Ipv6BHost, 2, ct);
        await Task.WhenAll(taskV4, taskV6);
        return new TunnelPingSummary(taskV4.Result, taskV6.Result);
    }

    private async Task<string> EnsureServerWgKeyAsync(Server server, AppSettings settings, CancellationToken ct)
    {
        var ensured = await sshClient.EnsureWgKeyAsync(server, settings, ct);
        if (string.IsNullOrWhiteSpace(ensured.PublicKey))
            throw new InvalidOperationException($"Сервер '{server.Slug}' не вернул публичный WireGuard-ключ.");

        if (!string.Equals(server.WgPublicKey, ensured.PublicKey, StringComparison.Ordinal))
        {
            server.WgPublicKey = ensured.PublicKey;
            await serverRepo.UpdateWgPublicKeyAsync(server.Id, ensured.PublicKey, ct);
        }

        return ensured.PublicKey;
    }
}
