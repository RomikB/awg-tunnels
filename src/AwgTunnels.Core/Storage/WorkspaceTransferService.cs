using System.Text.Json;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;

namespace AwgTunnels.Core.Storage;

public sealed class WorkspaceTransferService(
    ServerRepository serverRepo,
    SettingsRepository settingsRepo,
    TunnelRepository? tunnelRepo = null,
    IngressRepository? ingressRepo = null,
    RouteChainRepository? routeChainRepo = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public async Task<string> ExportToJsonAsync(bool includeSecrets = false, CancellationToken ct = default)
    {
        var settings = (await settingsRepo.GetAsync(ct)).Clone();
        if (!includeSecrets)
        {
            settings.SshPrivateKeyText = null;
            settings.SshKeyPassphrase = null;
        }

        var servers = await serverRepo.GetAllAsync(ct);
        var tunnels = tunnelRepo is not null ? await tunnelRepo.GetAllAsync(ct) : [];
        var ingressNodes = ingressRepo is not null ? await ingressRepo.GetAllNodesAsync(ct) : [];
        var ingressClients = ingressRepo is not null ? await ingressRepo.GetAllClientsAsync(ct) : [];
        var routeChains = routeChainRepo is not null ? await routeChainRepo.GetAllAsync(ct) : [];

        var dto = new WorkspaceExportDto
        {
            SchemaVersion = 2,
            ExportedUtc = DateTimeOffset.UtcNow,
            Settings = settings,
            Servers = servers.Select(s => s.Clone()).ToList(),
            Tunnels = tunnels.Select(t => t.Clone()).ToList(),
            IngressNodes = ingressNodes.Select(n => n.Clone()).ToList(),
            IngressClients = ingressClients.Select(c =>
            {
                var clone = c.Clone();
                if (!includeSecrets)
                {
                    clone.PrivateKey = string.Empty;
                    clone.PresharedKey = null;
                }
                return clone;
            }).ToList(),
            RouteChains = routeChains.Select(rc => rc.Clone()).ToList()
        };

        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    public async Task<ImportSummary> ImportFromJsonAsync(string json, CancellationToken ct = default)
    {
        var dto = JsonSerializer.Deserialize<WorkspaceExportDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("Invalid workspace JSON.");

        var summary = new ImportSummary();

        if (dto.Settings is not null &&
            !string.IsNullOrWhiteSpace(dto.Settings.Ipv4PoolCidr) &&
            !string.IsNullOrWhiteSpace(dto.Settings.Ipv6PoolPrefix))
        {
            var existingSettings = await settingsRepo.GetAsync(ct);
            var incomingSettings = dto.Settings.Clone();
            if (string.IsNullOrWhiteSpace(incomingSettings.SshPrivateKeyText))
                incomingSettings.SshPrivateKeyText = existingSettings.SshPrivateKeyText;
            if (string.IsNullOrEmpty(incomingSettings.SshKeyPassphrase))
                incomingSettings.SshKeyPassphrase = existingSettings.SshKeyPassphrase;
            if (string.IsNullOrWhiteSpace(incomingSettings.SshUsername))
                incomingSettings.SshUsername = existingSettings.SshUsername;

            await settingsRepo.SaveAsync(incomingSettings, ct);
            summary.SettingsUpdated = true;
        }

        var serverIdMap = new Dictionary<Guid, Guid>();

        if (dto.Servers is not null)
        {
            foreach (var incoming in dto.Servers)
            {
                var errors = ServerValidator.Validate(incoming);
                if (errors.Count > 0)
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                var originalId = incoming.Id;
                var existing = await serverRepo.GetBySlugAsync(incoming.Slug, ct);
                if (existing is not null)
                {
                    incoming.Id = existing.Id;
                    incoming.CreatedUtc = existing.CreatedUtc;
                    if (string.IsNullOrWhiteSpace(incoming.WgPublicKey))
                        incoming.WgPublicKey = existing.WgPublicKey;

                    await serverRepo.UpsertAsync(incoming, ct);
                    summary.ServersUpdated++;
                }
                else
                {
                    incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;
                    await serverRepo.UpsertAsync(incoming, ct);
                    summary.ServersAdded++;
                }

                if (originalId != Guid.Empty)
                    serverIdMap[originalId] = incoming.Id;
            }
        }

        var tunnelIdMap = new Dictionary<Guid, Guid>();
        if (tunnelRepo is not null && dto.Tunnels is not null)
        {
            var existingServerIds = (await serverRepo.GetAllAsync(ct)).Select(s => s.Id).ToHashSet();

            foreach (var incoming in dto.Tunnels)
            {
                var originalTunnelId = incoming.Id;
                var mappedA = serverIdMap.TryGetValue(incoming.ServerAId, out var a) ? a : incoming.ServerAId;
                var mappedB = serverIdMap.TryGetValue(incoming.ServerBId, out var b) ? b : incoming.ServerBId;

                if (mappedA == mappedB ||
                    !existingServerIds.Contains(mappedA) ||
                    !existingServerIds.Contains(mappedB) ||
                    string.IsNullOrWhiteSpace(incoming.InterfaceA) ||
                    string.IsNullOrWhiteSpace(incoming.InterfaceB))
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                incoming.ServerAId = mappedA;
                incoming.ServerBId = mappedB;
                incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;

                var existingTunnel = await tunnelRepo.GetByIdAsync(incoming.Id, ct);
                await tunnelRepo.UpsertAsync(incoming, ct);
                if (existingTunnel is not null)
                    summary.TunnelsUpdated++;
                else
                    summary.TunnelsAdded++;

                if (originalTunnelId != Guid.Empty)
                    tunnelIdMap[originalTunnelId] = incoming.Id;
            }
        }

        var ingressNodeIdMap = new Dictionary<Guid, Guid>();
        if (ingressRepo is not null && dto.IngressNodes is not null)
        {
            var existingServerIds = (await serverRepo.GetAllAsync(ct)).Select(s => s.Id).ToHashSet();
            foreach (var incoming in dto.IngressNodes)
            {
                var originalNodeId = incoming.Id;
                var mappedServerId = serverIdMap.TryGetValue(incoming.ServerId, out var sid) ? sid : incoming.ServerId;
                if (!existingServerIds.Contains(mappedServerId) || string.IsNullOrWhiteSpace(incoming.InterfaceName))
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                incoming.ServerId = mappedServerId;
                incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;

                var existingNode = await ingressRepo.GetNodeByIdAsync(incoming.Id, ct);
                await ingressRepo.UpsertNodeAsync(incoming, ct);
                if (existingNode is not null)
                    summary.IngressNodesUpdated++;
                else
                    summary.IngressNodesAdded++;

                if (originalNodeId != Guid.Empty)
                    ingressNodeIdMap[originalNodeId] = incoming.Id;
            }
        }

        if (ingressRepo is not null && dto.IngressClients is not null)
        {
            var existingNodes = (await ingressRepo.GetAllNodesAsync(ct)).Select(n => n.Id).ToHashSet();
            var existingClients = await ingressRepo.GetAllClientsAsync(ct);
            var existingById = existingClients.ToDictionary(c => c.Id);
            var existingByPub = existingClients
                .Where(c => !string.IsNullOrWhiteSpace(c.PublicKey))
                .GroupBy(c => c.PublicKey, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            foreach (var incoming in dto.IngressClients)
            {
                var mappedNodeId = ingressNodeIdMap.TryGetValue(incoming.IngressNodeId, out var nid) ? nid : incoming.IngressNodeId;
                if (!existingNodes.Contains(mappedNodeId) ||
                    string.IsNullOrWhiteSpace(incoming.Name) ||
                    string.IsNullOrWhiteSpace(incoming.PublicKey))
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                incoming.IngressNodeId = mappedNodeId;
                incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;

                IngressClient? existingClient = null;
                if (existingById.TryGetValue(incoming.Id, out var byId))
                    existingClient = byId;
                else if (existingByPub.TryGetValue(incoming.PublicKey, out var byPub))
                    existingClient = byPub;

                if (existingClient is not null)
                    incoming.Id = existingClient.Id;

                if (string.IsNullOrWhiteSpace(incoming.PrivateKey) && existingClient is not null)
                    incoming.PrivateKey = existingClient.PrivateKey;
                if (string.IsNullOrWhiteSpace(incoming.PresharedKey) && existingClient is not null)
                    incoming.PresharedKey = existingClient.PresharedKey;

                await ingressRepo.UpsertClientAsync(incoming, ct);
                if (existingClient is not null)
                    summary.IngressClientsUpdated++;
                else
                    summary.IngressClientsAdded++;
            }
        }

        if (routeChainRepo is not null && dto.RouteChains is not null)
        {
            var existingServerIds = (await serverRepo.GetAllAsync(ct)).Select(s => s.Id).ToHashSet();
            var existingTunnelIds = tunnelRepo is not null
                ? (await tunnelRepo.GetAllAsync(ct)).Select(t => t.Id).ToHashSet()
                : [];
            var existingNodeIds = ingressRepo is not null
                ? (await ingressRepo.GetAllNodesAsync(ct)).Select(n => n.Id).ToHashSet()
                : [];

            foreach (var incoming in dto.RouteChains)
            {
                var mappedNodeId = ingressNodeIdMap.TryGetValue(incoming.IngressNodeId, out var nid) ? nid : incoming.IngressNodeId;
                if (!existingNodeIds.Contains(mappedNodeId) || string.IsNullOrWhiteSpace(incoming.Name))
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                var validHops = new List<RouteHop>();
                var hopsValid = true;
                foreach (var hop in incoming.Hops.OrderBy(h => h.HopOrder))
                {
                    var mappedTunnelId = tunnelIdMap.TryGetValue(hop.TunnelId, out var tid) ? tid : hop.TunnelId;
                    var mappedFrom = serverIdMap.TryGetValue(hop.FromServerId, out var fs) ? fs : hop.FromServerId;
                    var mappedTo = serverIdMap.TryGetValue(hop.ToServerId, out var ts) ? ts : hop.ToServerId;

                    if (!existingTunnelIds.Contains(mappedTunnelId) ||
                        !existingServerIds.Contains(mappedFrom) ||
                        !existingServerIds.Contains(mappedTo))
                    {
                        hopsValid = false;
                        break;
                    }

                    validHops.Add(new RouteHop
                    {
                        Id = hop.Id == Guid.Empty ? Guid.NewGuid() : hop.Id,
                        TunnelId = mappedTunnelId,
                        FromServerId = mappedFrom,
                        ToServerId = mappedTo
                    });
                }

                if (!hopsValid)
                {
                    summary.SkippedInvalid++;
                    continue;
                }

                incoming.IngressNodeId = mappedNodeId;
                incoming.Id = incoming.Id == Guid.Empty ? Guid.NewGuid() : incoming.Id;
                incoming.Hops = validHops;

                var existingChain = await routeChainRepo.GetByIdAsync(incoming.Id, ct);
                await routeChainRepo.UpsertAsync(incoming, ct);
                if (existingChain is not null)
                    summary.RouteChainsUpdated++;
                else
                    summary.RouteChainsAdded++;
            }
        }

        return summary;
    }
}
