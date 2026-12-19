using AwgTunnels.Core.Models;
using AwgTunnels.Core.Storage;

namespace AwgTunnels.Core.Services;

public sealed class IngressOrchestrator(
    ISshMasterClient sshClient,
    ServerRepository serverRepo,
    IngressRepository ingressRepo)
{
    public static IngressNode BuildNodeDraft(
        Server server,
        TunnelProtocol protocol,
        TransportAddressFamily endpointFamily,
        AppSettings settings,
        IReadOnlyList<Tunnel> existingTunnels,
        IReadOnlyList<IngressNode> existingNodes)
    {
        var usedIndices = existingNodes.Select(n => n.SubnetIndex).ToHashSet();
        var usedIfaces = existingNodes
            .Where(n => n.ServerId == server.Id)
            .Select(n => n.InterfaceName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ifaceName = IngressAllocator.GenerateInterfaceName(protocol, usedIfaces);
        var subnet = IngressAllocator.AllocateDualStackSubnet(
            settings.IngressIpv4PoolCidr,
            settings.Ipv6PoolPrefix,
            usedIndices);

        var usedPorts = IngressAllocator.GetUsedPortsOnServer(server.Id, existingTunnels, existingNodes);
        var listenPort = TunnelAllocator.AllocatePort(settings.PortRangeStart, settings.PortRangeEnd, usedPorts);

        return new IngressNode
        {
            Id = Guid.NewGuid(),
            ServerId = server.Id,
            InterfaceName = ifaceName,
            Protocol = protocol,
            Direction = IngressDirection.InboundListener,
            EndpointFamily = endpointFamily,
            ListenPort = listenPort,
            SubnetIndex = subnet.SubnetIndex,
            Ipv4Subnet = subnet.Ipv4Subnet,
            Ipv4Gateway = subnet.Ipv4Gateway,
            Ipv6Subnet = subnet.Ipv6Subnet,
            Ipv6Gateway = subnet.Ipv6Gateway,
            DnsV4 = settings.DefaultClientDnsV4,
            DnsV6 = settings.DefaultClientDnsV6,
            IsEnabled = true,
            CreatedUtc = DateTimeOffset.UtcNow
        };
    }

    public static IngressClient BuildClientDraft(
        IngressNode node,
        string name,
        IReadOnlyList<IngressClient> existingClients)
    {
        var usedHosts = existingClients
            .Where(c => c.IngressNodeId == node.Id)
            .Select(c => c.HostIndex)
            .ToHashSet();

        var addresses = IngressAllocator.AllocateClientAddresses(node, usedHosts);
        var (privateKey, publicKey) = WgKeyGenerator.GenerateKeyPair();

        return new IngressClient
        {
            Id = Guid.NewGuid(),
            IngressNodeId = node.Id,
            Name = name.Trim(),
            PrivateKey = privateKey,
            PublicKey = publicKey,
            HostIndex = addresses.HostIndex,
            Ipv4Address = addresses.Ipv4Cidr,
            Ipv6Address = addresses.Ipv6Cidr,
            IsEnabled = true,
            CreatedUtc = DateTimeOffset.UtcNow
        };
    }

    public async Task<WgIngressSyncResult?> SyncNodeAsync(
        IngressNode node,
        Server server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (node.Protocol != TunnelProtocol.WireGuard)
            throw new NotSupportedException("Поддержка входных узлов AmneziaWG запланирована на следующий этап.");

        WgIngressSyncResult? syncResult = null;
        if (node.IsEnabled)
        {
            await EnsureServerWgKeyAsync(server, settings, ct);
            var clients = await ingressRepo.GetClientsByNodeAsync(node.Id, ct);
            syncResult = await PushNodeConfigAsync(node, clients, server, settings, ct);
        }
        else
        {
            await sshClient.DeleteWgInterfaceAsync(server, settings, node.InterfaceName, ct);
        }

        await ingressRepo.UpsertNodeAsync(node, ct);
        return syncResult;
    }

    public async Task<WgIngressSyncResult?> SaveClientAndSyncAsync(
        IngressNode node,
        IngressClient client,
        Server server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (node.Protocol != TunnelProtocol.WireGuard)
            throw new NotSupportedException("Поддержка входных узлов AmneziaWG запланирована на следующий этап.");

        var previous = await ingressRepo.GetClientByIdAsync(client.Id, ct);
        await ingressRepo.UpsertClientAsync(client, ct);

        if (!node.IsEnabled)
            return null;

        try
        {
            await EnsureServerWgKeyAsync(server, settings, ct);
            var clients = await ingressRepo.GetClientsByNodeAsync(node.Id, ct);
            return await PushNodeConfigAsync(node, clients, server, settings, ct);
        }
        catch
        {
            if (previous is not null)
                await ingressRepo.UpsertClientAsync(previous, CancellationToken.None);
            else
                await ingressRepo.DeleteClientAsync(client.Id, CancellationToken.None);
            throw;
        }
    }

    public async Task<WgIngressSyncResult?> DeleteClientAndSyncAsync(
        IngressNode node,
        IngressClient client,
        Server server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        await ingressRepo.DeleteClientAsync(client.Id, ct);

        if (!node.IsEnabled)
            return null;

        try
        {
            var clients = await ingressRepo.GetClientsByNodeAsync(node.Id, ct);
            return await PushNodeConfigAsync(node, clients, server, settings, ct);
        }
        catch
        {
            await ingressRepo.UpsertClientAsync(client, CancellationToken.None);
            throw;
        }
    }

    public async Task<List<string>> DeleteNodeAsync(
        IngressNode node,
        Server? server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var warnings = new List<string>();
        if (server is not null)
        {
            try
            {
                await sshClient.DeleteWgInterfaceAsync(server, settings, node.InterfaceName, ct);
            }
            catch (Exception ex)
            {
                warnings.Add($"[{server.Slug}] {ex.Message}");
            }
        }

        await ingressRepo.DeleteNodeAsync(node.Id, ct);
        return warnings;
    }

    private async Task<WgIngressSyncResult> PushNodeConfigAsync(
        IngressNode node,
        IReadOnlyList<IngressClient> allClients,
        Server server,
        AppSettings settings,
        CancellationToken ct)
    {
        // Only public keys and allowed IPs leave the local machine — client private keys stay local.
        var peers = allClients
            .Where(c => c.IsEnabled)
            .OrderBy(c => c.HostIndex)
            .Select(c => new WgIngressPeerSpec
            {
                PublicKey = c.PublicKey,
                Ipv4Allowed = c.Ipv4Address,
                Ipv6Allowed = c.Ipv6Address,
                Endpoint = c.RemoteEndpoint,
                KeepaliveSeconds = c.KeepaliveSeconds,
                ExtraAllowedIps = c.ExtraAllowedIps
            })
            .ToList();

        var req = new WgIngressSyncRequest
        {
            InterfaceName = node.InterfaceName,
            GatewayIpv4Cidr = node.Ipv4Gateway,
            GatewayIpv6Cidr = node.Ipv6Gateway,
            ListenPort = node.ListenPort,
            Peers = peers
        };

        return await sshClient.SyncWgIngressAsync(server, settings, req, ct);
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
