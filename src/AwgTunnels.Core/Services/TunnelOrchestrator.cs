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

    public static string? ResolveIngressEndpointHost(IngressNode node, Server server) =>
        !string.IsNullOrWhiteSpace(node.CustomEndpointHost)
            ? node.CustomEndpointHost.Trim()
            : ResolveOuterHost(server, node.EndpointFamily);

    public static bool IsValidHostOrDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.Any(char.IsWhiteSpace) || trimmed.Contains('%') || trimmed.Contains('/') || trimmed.Contains('[') || trimmed.Contains(']') || trimmed.Contains('?') || trimmed.Contains('#'))
            return false;

        if (IPAddress.TryParse(trimmed, out _))
            return true;

        if (trimmed.Contains(':'))
            return false;

        if (trimmed.Length > 253 || trimmed.StartsWith('.') || trimmed.EndsWith('.'))
            return false;

        var hasNonDigit = false;
        var labels = trimmed.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
                return false;
            if (label[0] == '-' || label[^1] == '-')
                return false;
            foreach (var ch in label)
            {
                if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-')
                    hasNonDigit = true;
                else if (ch is not (>= '0' and <= '9'))
                    return false;
            }
        }

        return hasNonDigit;
    }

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

        // Two-phase creation (works uniformly on Linux shared-key and MikroTik per-interface-key backends):
        // Phase 1: create [Interface] on both sides (listener first) and collect each interface's real public key.
        var createA = new WgCreateRequest
        {
            InterfaceName = tunnel.InterfaceA,
            LocalIpv4Cidr = tunnel.Ipv4A,
            LocalIpv6Cidr = tunnel.Ipv6A,
            ListenPort = portOnA
        };

        var createB = new WgCreateRequest
        {
            InterfaceName = tunnel.InterfaceB,
            LocalIpv4Cidr = tunnel.Ipv4B,
            LocalIpv6Cidr = tunnel.Ipv6B,
            ListenPort = portOnB
        };

        var peerA = new WgSetPeerRequest
        {
            InterfaceName = tunnel.InterfaceA,
            PeerPublicKey = string.Empty, // populated from Phase 1
            PeerIpv4Allowed = $"{tunnel.Ipv4BHost}/32",
            PeerIpv6Allowed = $"{tunnel.Ipv6BHost}/128",
            Endpoint = endpointForA,
            KeepaliveSeconds = endpointForA is not null ? 25 : 0
        };

        var peerB = new WgSetPeerRequest
        {
            InterfaceName = tunnel.InterfaceB,
            PeerPublicKey = string.Empty, // populated from Phase 1
            PeerIpv4Allowed = $"{tunnel.Ipv4AHost}/32",
            PeerIpv6Allowed = $"{tunnel.Ipv6AHost}/128",
            Endpoint = endpointForB,
            KeepaliveSeconds = endpointForB is not null ? 25 : 0
        };

        // Always create listener side first, then initiator side
        Server firstServer, secondServer;
        WgCreateRequest firstCreate, secondCreate;
        WgSetPeerRequest firstPeerTemplate, secondPeerTemplate;
        if (tunnel.Direction == TunnelDirection.BToA)
        {
            firstServer = serverA; firstCreate = createA; firstPeerTemplate = peerA;
            secondServer = serverB; secondCreate = createB; secondPeerTemplate = peerB;
        }
        else
        {
            firstServer = serverB; firstCreate = createB; firstPeerTemplate = peerB;
            secondServer = serverA; secondCreate = createA; secondPeerTemplate = peerA;
        }

        var resFirst = await sshClient.CreateWgInterfaceAsync(firstServer, settings, firstCreate, ct);
        if (string.IsNullOrWhiteSpace(resFirst.PublicKey))
        {
            await TryDeleteInterfaceAsync(firstServer, settings, firstCreate.InterfaceName);
            throw new InvalidOperationException($"Сервер '{firstServer.Slug}' не вернул публичный ключ интерфейса '{firstCreate.InterfaceName}'.");
        }

        WgCreateResult resSecond;
        try
        {
            resSecond = await sshClient.CreateWgInterfaceAsync(secondServer, settings, secondCreate, ct);
            if (string.IsNullOrWhiteSpace(resSecond.PublicKey))
                throw new InvalidOperationException($"Сервер '{secondServer.Slug}' не вернул публичный ключ интерфейса '{secondCreate.InterfaceName}'.");
        }
        catch (Exception createEx)
        {
            await RollbackInterfacesAsync(createEx, secondServer, firstServer, settings, (firstServer, firstCreate.InterfaceName), (secondServer, secondCreate.InterfaceName));
            throw;
        }

        // Phase 2: attach peer on both sides using the real interface public keys from Phase 1
        var firstPeer = new WgSetPeerRequest
        {
            InterfaceName = firstPeerTemplate.InterfaceName,
            PeerPublicKey = resSecond.PublicKey!,
            PeerIpv4Allowed = firstPeerTemplate.PeerIpv4Allowed,
            PeerIpv6Allowed = firstPeerTemplate.PeerIpv6Allowed,
            Endpoint = firstPeerTemplate.Endpoint,
            KeepaliveSeconds = firstPeerTemplate.KeepaliveSeconds,
            Transit = firstPeerTemplate.Transit
        };
        var secondPeer = new WgSetPeerRequest
        {
            InterfaceName = secondPeerTemplate.InterfaceName,
            PeerPublicKey = resFirst.PublicKey!,
            PeerIpv4Allowed = secondPeerTemplate.PeerIpv4Allowed,
            PeerIpv6Allowed = secondPeerTemplate.PeerIpv6Allowed,
            Endpoint = secondPeerTemplate.Endpoint,
            KeepaliveSeconds = secondPeerTemplate.KeepaliveSeconds,
            Transit = secondPeerTemplate.Transit
        };

        try
        {
            await sshClient.SetWgPeerAsync(firstServer, settings, firstPeer, ct);
        }
        catch (Exception peerEx)
        {
            await RollbackInterfacesAsync(peerEx, firstServer, secondServer, settings, (firstServer, firstCreate.InterfaceName), (secondServer, secondCreate.InterfaceName));
            throw;
        }

        try
        {
            await sshClient.SetWgPeerAsync(secondServer, settings, secondPeer, ct);
        }
        catch (Exception peerEx)
        {
            await RollbackInterfacesAsync(peerEx, secondServer, firstServer, settings, (firstServer, firstCreate.InterfaceName), (secondServer, secondCreate.InterfaceName));
            throw;
        }

        await UpdateLinuxServerWgPublicKeyAsync(firstServer, resFirst.PublicKey!, ct);
        await UpdateLinuxServerWgPublicKeyAsync(secondServer, resSecond.PublicKey!, ct);

        await tunnelRepo.UpsertAsync(tunnel, ct);
    }

    private async Task TryDeleteInterfaceAsync(Server server, AppSettings settings, string ifaceName)
    {
        try
        {
            await sshClient.DeleteWgInterfaceAsync(server, settings, ifaceName, CancellationToken.None);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private async Task RollbackInterfacesAsync(
        Exception originalEx,
        Server failedServer,
        Server otherServer,
        AppSettings settings,
        params (Server Server, string InterfaceName)[] toDelete)
    {
        var rollbackErrors = new List<string>();
        foreach (var (srv, iface) in toDelete)
        {
            try
            {
                await sshClient.DeleteWgInterfaceAsync(srv, settings, iface, CancellationToken.None);
            }
            catch (Exception rollbackEx)
            {
                rollbackErrors.Add($"{srv.Slug}:{iface} ({rollbackEx.Message})");
            }
        }

        if (rollbackErrors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Ошибка на '{failedServer.Slug}': {originalEx.Message}. Откат также не удался ({string.Join(", ", rollbackErrors)}).",
                originalEx);
        }

        throw new InvalidOperationException(
            $"Ошибка на '{failedServer.Slug}': {originalEx.Message}. Изменения на '{otherServer.Slug}' автоматически откачены.",
            originalEx);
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

    private async Task UpdateLinuxServerWgPublicKeyAsync(Server server, string publicKey, CancellationToken ct)
    {
        if (server.Backend != ServerBackend.Linux || string.IsNullOrWhiteSpace(publicKey))
            return;

        var trimmed = publicKey.Trim();
        if (!string.Equals(server.WgPublicKey, trimmed, StringComparison.Ordinal))
        {
            server.WgPublicKey = trimmed;
            await serverRepo.UpdateWgPublicKeyAsync(server.Id, trimmed, ct);
        }
    }
}
