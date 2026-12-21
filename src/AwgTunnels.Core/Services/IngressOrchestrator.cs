using AwgTunnels.Core.Models;
using AwgTunnels.Core.Storage;

namespace AwgTunnels.Core.Services;

public sealed record IngressNodeSyncOutcome(
    WgIngressSyncResult? SyncResult,
    IReadOnlyList<IngressClient> UpdatedClients,
    bool SubnetChanged,
    int RoutesMarkedPending);

public sealed class IngressOrchestrator(
    ISshMasterClient sshClient,
    ServerRepository serverRepo,
    IngressRepository ingressRepo,
    RouteChainRepository? routeChainRepo = null)
{
    public static IngressNode BuildNodeDraft(
        Server server,
        TunnelProtocol protocol,
        TransportAddressFamily endpointFamily,
        AppSettings settings,
        IReadOnlyList<Tunnel> existingTunnels,
        IReadOnlyList<IngressNode> existingNodes,
        IngressDirection direction = IngressDirection.InboundListener)
    {
        var usedIndices = existingNodes.Select(n => n.SubnetIndex).ToHashSet();
        var usedIfaces = existingNodes
            .Where(n => n.ServerId == server.Id)
            .Select(n => n.InterfaceName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ifaceName = IngressAllocator.GenerateInterfaceName(protocol, usedIfaces);
        var subnet = IngressAllocator.AllocateDualStackSubnet(
            settings.IngressIpv4PoolCidr,
            settings.IngressIpv6PoolPrefix,
            usedIndices,
            existingNodes.Select(n => n.Ipv4Subnet),
            existingNodes.Select(n => n.Ipv6Subnet));

        var listenPort = 0;
        if (direction == IngressDirection.InboundListener)
        {
            var usedPorts = IngressAllocator.GetUsedPortsOnServer(server.Id, existingTunnels, existingNodes);
            listenPort = TunnelAllocator.AllocatePort(settings.PortRangeStart, settings.PortRangeEnd, usedPorts);
        }

        return new IngressNode
        {
            Id = Guid.NewGuid(),
            ServerId = server.Id,
            InterfaceName = ifaceName,
            Protocol = protocol,
            AwgParamsJson = protocol == TunnelProtocol.AmneziaWg
                ? AwgObfuscationParams.GenerateRandom(settings.DefaultAwgVersion, settings).ToJson()
                : null,
            Mtu = protocol == TunnelProtocol.AmneziaWg ? settings.DefaultAwgMtu : null,
            Direction = direction,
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
        var isOutbound = node.Direction == IngressDirection.OutboundInitiator;
        var (privateKey, publicKey) = isOutbound ? (string.Empty, string.Empty) : WgKeyGenerator.GenerateKeyPair();

        return new IngressClient
        {
            Id = Guid.NewGuid(),
            IngressNodeId = node.Id,
            Name = name.Trim(),
            PrivateKey = privateKey,
            PublicKey = publicKey,
            PresharedKey = node.UsePresharedKeys ? WgKeyGenerator.GeneratePresharedKey() : null,
            HostIndex = addresses.HostIndex,
            Ipv4Address = addresses.Ipv4Cidr,
            Ipv6Address = addresses.Ipv6Cidr,
            KeepaliveSeconds = isOutbound ? 25 : null,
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
        var outcome = await SyncNodeAndRecalculateAsync(node, server, settings, recalculateClientsOnSubnetChange: false, ct);
        return outcome.SyncResult;
    }

    public async Task<IngressNodeSyncOutcome> SyncNodeAndRecalculateAsync(
        IngressNode node,
        Server server,
        AppSettings settings,
        bool recalculateClientsOnSubnetChange = true,
        CancellationToken ct = default)
    {
        var previous = await ingressRepo.GetNodeByIdAsync(node.Id, ct);
        var subnetChanged = previous is not null && (
            !string.Equals(previous.Ipv4Subnet.Trim(), node.Ipv4Subnet.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Ipv6Subnet.Trim(), node.Ipv6Subnet.Trim(), StringComparison.OrdinalIgnoreCase));

        var clients = await ingressRepo.GetClientsByNodeAsync(node.Id, ct);
        var gatewayCollision = previous is not null && !subnetChanged && clients.Any(c =>
            string.Equals(Tunnel.StripCidr(c.Ipv4Address), node.Ipv4GatewayHost, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Tunnel.StripCidr(c.Ipv6Address), node.Ipv6GatewayHost, StringComparison.OrdinalIgnoreCase));

        var clientsToPush = clients;
        var updatedClients = new List<IngressClient>();
        if (recalculateClientsOnSubnetChange && (subnetChanged || gatewayCollision) && clients.Count > 0)
        {
            var recalculated = IngressAllocator.RecalculateClientsForNodeSubnet(node, clients);
            clientsToPush = recalculated;
            updatedClients = recalculated;
        }

        WgIngressSyncResult? syncResult = null;
        if (node.IsEnabled)
        {
            await EnsureServerKeyAsync(node.Protocol, server, settings, ct);
            syncResult = await PushNodeConfigAsync(node, clientsToPush, server, settings, ct);
        }
        else
        {
            await DeleteInterfaceAsync(node.Protocol, server, settings, node.InterfaceName, ct);
        }

        await ingressRepo.UpsertNodeAsync(node, ct);
        foreach (var updatedClient in updatedClients)
            await ingressRepo.UpsertClientAsync(updatedClient, ct);

        var routesMarkedPending = 0;
        if (subnetChanged && routeChainRepo is not null)
            routesMarkedPending = await routeChainRepo.ClearLastAppliedByIngressNodeAsync(node.Id, ct);

        return new IngressNodeSyncOutcome(syncResult, updatedClients, subnetChanged, routesMarkedPending);
    }

    public async Task<WgIngressSyncResult?> SaveClientAndSyncAsync(
        IngressNode node,
        IngressClient client,
        Server server,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var previous = await ingressRepo.GetClientByIdAsync(client.Id, ct);
        await ingressRepo.UpsertClientAsync(client, ct);

        if (!node.IsEnabled)
            return null;

        try
        {
            await EnsureServerKeyAsync(node.Protocol, server, settings, ct);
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
                await DeleteInterfaceAsync(node.Protocol, server, settings, node.InterfaceName, ct);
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
                ExtraAllowedIps = c.ExtraAllowedIps,
                PresharedKey = c.PresharedKey
            })
            .ToList();

        AwgObfuscationParams? awgParams = null;
        if (node.Protocol == TunnelProtocol.AmneziaWg)
        {
            awgParams = AwgObfuscationParams.TryParse(node.AwgParamsJson)
                ?? throw new InvalidOperationException($"У входного узла '{node.InterfaceName}' отсутствуют или повреждены параметры обфускации AmneziaWG.");
            var validationErrors = awgParams.Validate();
            if (validationErrors.Count > 0)
                throw new InvalidOperationException(string.Join(" ", validationErrors));
        }

        var isOutbound = node.Direction == IngressDirection.OutboundInitiator;
        var req = new WgIngressSyncRequest
        {
            InterfaceName = node.InterfaceName,
            GatewayIpv4Cidr = node.Ipv4Gateway,
            GatewayIpv6Cidr = node.Ipv6Gateway,
            ListenPort = isOutbound ? 0 : node.ListenPort,
            IsOutboundInitiator = isOutbound,
            AwgParams = awgParams,
            Peers = peers
        };

        return node.Protocol == TunnelProtocol.AmneziaWg
            ? await sshClient.SyncAwgIngressAsync(server, settings, req, ct)
            : await sshClient.SyncWgIngressAsync(server, settings, req, ct);
    }

    private Task DeleteInterfaceAsync(
        TunnelProtocol protocol,
        Server server,
        AppSettings settings,
        string ifaceName,
        CancellationToken ct) =>
        protocol == TunnelProtocol.AmneziaWg
            ? sshClient.DeleteAwgInterfaceAsync(server, settings, ifaceName, ct)
            : sshClient.DeleteWgInterfaceAsync(server, settings, ifaceName, ct);

    private async Task<string> EnsureServerKeyAsync(
        TunnelProtocol protocol,
        Server server,
        AppSettings settings,
        CancellationToken ct)
    {
        if (protocol == TunnelProtocol.AmneziaWg)
        {
            var ensured = await sshClient.EnsureAwgKeyAsync(server, settings, ct);
            if (string.IsNullOrWhiteSpace(ensured.PublicKey))
                throw new InvalidOperationException($"Сервер '{server.Slug}' не вернул публичный AmneziaWG-ключ.");

            if (!string.Equals(server.AwgPublicKey, ensured.PublicKey, StringComparison.Ordinal))
            {
                server.AwgPublicKey = ensured.PublicKey;
                await serverRepo.UpdateAwgPublicKeyAsync(server.Id, ensured.PublicKey, ct);
            }
            return ensured.PublicKey;
        }
        else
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
}
