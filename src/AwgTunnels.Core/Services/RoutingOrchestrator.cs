using AwgTunnels.Core.Models;
using AwgTunnels.Core.Storage;

namespace AwgTunnels.Core.Services;

public sealed class RoutingOrchestrator(
    ISshMasterClient sshClient,
    ServerRepository serverRepo,
    TunnelRepository tunnelRepo,
    IngressRepository ingressRepo,
    RouteChainRepository routeChainRepo)
{
    public async Task<RouteApplySummary> ApplyAllRoutesAsync(
        AppSettings settings,
        ISet<Guid>? extraServerIdsToSync = null,
        CancellationToken ct = default)
    {
        var servers = await serverRepo.GetAllAsync(ct);
        var tunnels = await tunnelRepo.GetAllAsync(ct);
        var ingressNodes = await ingressRepo.GetAllNodesAsync(ct);
        var routeChains = await routeChainRepo.GetAllAsync(ct);

        var serversById = servers.ToDictionary(s => s.Id);
        var tunnelsById = tunnels.ToDictionary(t => t.Id);

        var plans = RoutingPlanner.BuildServerPlans(servers, tunnels, ingressNodes, routeChains);
        var summary = new RouteApplySummary();

        // 1. Ensure all tunnels participating in active routes have transit mode enabled (Table=off, AllowedIPs=0.0.0.0/0, ::/0).
        var requiredTransitIds = plans.Values
            .SelectMany(p => p.RequiredTransitTunnelIds)
            .Distinct()
            .ToList();

        foreach (var tunnelId in requiredTransitIds)
        {
            if (!tunnelsById.TryGetValue(tunnelId, out var tunnel) || tunnel.IsTransit)
                continue;

            if (!serversById.TryGetValue(tunnel.ServerAId, out var serverA) ||
                !serversById.TryGetValue(tunnel.ServerBId, out var serverB))
            {
                continue;
            }

            await sshClient.SetWgTransitAsync(serverA, settings, tunnel.InterfaceA, enabled: true, ct: ct);
            try
            {
                await sshClient.SetWgTransitAsync(serverB, settings, tunnel.InterfaceB, enabled: true, ct: ct);
            }
            catch (Exception ex)
            {
                try
                {
                    await sshClient.SetWgTransitAsync(
                        serverA, settings, tunnel.InterfaceA, enabled: false,
                        $"{tunnel.Ipv4BHost}/32", $"{tunnel.Ipv6BHost}/128", CancellationToken.None);
                }
                catch
                {
                    // Best-effort rollback on serverA
                }
                throw new InvalidOperationException(
                    $"Ошибка перевода туннеля '{tunnel.InterfaceB}' на '{serverB.Slug}' в транзитный режим: {ex.Message}", ex);
            }

            tunnel.IsTransit = true;
            await tunnelRepo.UpdateTransitAsync(tunnel.Id, true, ct);
            summary.TransitTunnelsEnabled++;
        }

        // 2. Sync routing manifests on all servers with active plans (plus explicitly requested servers to clear stale rules).
        var targetServerIds = plans.Values
            .Where(p => !p.IsEmpty)
            .Select(p => p.ServerId)
            .ToHashSet();

        if (extraServerIdsToSync is not null)
        {
            foreach (var id in extraServerIdsToSync)
            {
                if (serversById.ContainsKey(id))
                    targetServerIds.Add(id);
            }
        }

        var appliedChainIds = routeChains
            .Where(c => c.IsEnabled)
            .Select(c => c.Id)
            .ToList();

        foreach (var serverId in targetServerIds)
        {
            var server = serversById[serverId];
            var plan = plans[serverId];
            var manifest = plan.ToManifest();

            var result = await sshClient.SyncRoutesAsync(server, settings, manifest, ct);
            summary.AppliedServers++;

            if (result.Warnings.Count > 0)
                summary.WarningsByServer[server.Slug] = result.Warnings.ToList();
        }

        if (appliedChainIds.Count > 0)
            await routeChainRepo.UpdateLastAppliedAsync(appliedChainIds, DateTimeOffset.UtcNow, ct);

        return summary;
    }
}
