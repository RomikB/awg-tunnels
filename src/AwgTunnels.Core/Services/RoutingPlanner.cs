using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static class RoutingPlanner
{
    public const int BaseForwardTableId = 200;
    public const int MaxForwardTableId = 299;
    public const int BaseForwardPriority = 10100;
    public const int MaxForwardPriority = 10999;

    public static List<string> ValidateChain(
        RouteChain chain,
        IReadOnlyDictionary<Guid, Server> serversById,
        IReadOnlyDictionary<Guid, Tunnel> tunnelsById,
        IReadOnlyDictionary<Guid, IngressNode> ingressById)
    {
        var errors = new List<string>();

        if (!ingressById.TryGetValue(chain.IngressNodeId, out var ingress))
        {
            errors.Add("Выбранный входной узел не найден.");
            return errors;
        }

        if (!serversById.ContainsKey(ingress.ServerId))
        {
            errors.Add("Сервер входного узла не найден.");
            return errors;
        }

        var orderedHops = chain.Hops.OrderBy(h => h.HopOrder).ToList();
        var visitedServers = new HashSet<Guid> { ingress.ServerId };
        var currentServerId = ingress.ServerId;

        for (var i = 0; i < orderedHops.Count; i++)
        {
            var hop = orderedHops[i];
            if (!tunnelsById.TryGetValue(hop.TunnelId, out var tunnel))
            {
                errors.Add($"Хоп #{i + 1}: туннель не найден.");
                continue;
            }

            if (hop.FromServerId != currentServerId)
            {
                errors.Add($"Хоп #{i + 1}: нарушение связности цепочки (ожидался другой исходный сервер).");
                return errors;
            }

            var matchesEndpoints =
                (tunnel.ServerAId == hop.FromServerId && tunnel.ServerBId == hop.ToServerId) ||
                (tunnel.ServerBId == hop.FromServerId && tunnel.ServerAId == hop.ToServerId);
            if (!matchesEndpoints)
            {
                errors.Add($"Хоп #{i + 1}: выбранный туннель не соединяет указанную пару серверов.");
                return errors;
            }

            if (!visitedServers.Add(hop.ToServerId))
            {
                errors.Add($"Хоп #{i + 1}: обнаружен цикл в маршруте.");
                return errors;
            }

            currentServerId = hop.ToServerId;
        }

        return errors;
    }

    public static Dictionary<Guid, ServerRoutingPlan> BuildServerPlans(
        IReadOnlyList<Server> servers,
        IReadOnlyList<Tunnel> tunnels,
        IReadOnlyList<IngressNode> ingressNodes,
        IReadOnlyList<RouteChain> routeChains,
        bool mssEnabled = true)
    {
        var serversById = servers.ToDictionary(s => s.Id);
        var tunnelsById = tunnels.ToDictionary(t => t.Id);
        var ingressById = ingressNodes.ToDictionary(n => n.Id);

        var plans = servers.ToDictionary(
            s => s.Id,
            s => new ServerRoutingPlan
            {
                ServerId = s.Id,
                ServerSlug = s.Slug,
                MssEnabled = mssEnabled
            });

        var activeChains = routeChains
            .Where(c => c.IsEnabled)
            .OrderBy(c => c.CreatedUtc)
            .ThenBy(c => c.Id)
            .ToList();

        var tableOffset = 0;
        var seenDefaultIngress = new HashSet<Guid>();

        foreach (var chain in activeChains)
        {
            if (!ingressById.TryGetValue(chain.IngressNodeId, out var ingress) || !ingress.IsEnabled)
                continue;

            var validationErrors = ValidateChain(chain, serversById, tunnelsById, ingressById);
            if (validationErrors.Count > 0)
                throw new InvalidOperationException($"Маршрут '{chain.Name}': {string.Join(" ", validationErrors)}");

            if (chain.IsDefault && !seenDefaultIngress.Add(ingress.Id))
                throw new InvalidOperationException($"Для входного узла '{ingress.InterfaceName}' задано более одного активного маршрута по умолчанию.");

            var v4Cidr = ingress.Ipv4Subnet.Trim();
            var v6Cidr = ingress.Ipv6Subnet.Trim();
            var orderedHops = chain.Hops.OrderBy(h => h.HopOrder).ToList();

            if (orderedHops.Count == 0)
            {
                var exitPlan = plans[ingress.ServerId];
                AddUniqueReturn(exitPlan, v4Cidr, ingress.InterfaceName);
                AddUniqueReturn(exitPlan, v6Cidr, ingress.InterfaceName);
                AddUniqueExit(exitPlan, v4Cidr);
                if (chain.ExitIpv6Enabled)
                    AddUniqueExit(exitPlan, v6Cidr);
                continue;
            }

            var tableId = BaseForwardTableId + tableOffset;
            var priority = BaseForwardPriority + tableOffset;
            if (tableId > MaxForwardTableId || priority > MaxForwardPriority)
                throw new InvalidOperationException("Превышен лимит активных таблиц маршрутизации (максимум 100 цепочек).");
            tableOffset++;

            for (var i = 0; i < orderedHops.Count; i++)
            {
                var hop = orderedHops[i];
                var tunnel = tunnelsById[hop.TunnelId];
                var fromIface = GetInterfaceOnServer(tunnel, hop.FromServerId);
                var toIface = GetInterfaceOnServer(tunnel, hop.ToServerId);

                var fromPlan = plans[hop.FromServerId];
                var returnIfaceOnFrom = i == 0
                    ? ingress.InterfaceName
                    : GetInterfaceOnServer(tunnelsById[orderedHops[i - 1].TunnelId], hop.FromServerId);

                AddUniqueReturn(fromPlan, v4Cidr, returnIfaceOnFrom);
                AddUniqueReturn(fromPlan, v6Cidr, returnIfaceOnFrom);
                fromPlan.ForwardRoutes.Add(new RouteForwardEntry(v4Cidr, fromIface, tableId, priority));
                fromPlan.ForwardRoutes.Add(new RouteForwardEntry(v6Cidr, fromIface, tableId, priority));
                fromPlan.RequiredTransitTunnelIds.Add(tunnel.Id);

                var toPlan = plans[hop.ToServerId];
                toPlan.RequiredTransitTunnelIds.Add(tunnel.Id);

                if (i == orderedHops.Count - 1)
                {
                    AddUniqueReturn(toPlan, v4Cidr, toIface);
                    AddUniqueReturn(toPlan, v6Cidr, toIface);
                    AddUniqueExit(toPlan, v4Cidr);
                    if (chain.ExitIpv6Enabled)
                        AddUniqueExit(toPlan, v6Cidr);
                }
            }
        }

        return plans;
    }

    public static string GetInterfaceOnServer(Tunnel tunnel, Guid serverId)
    {
        if (tunnel.ServerAId == serverId) return tunnel.InterfaceA;
        if (tunnel.ServerBId == serverId) return tunnel.InterfaceB;
        throw new InvalidOperationException($"Туннель '{tunnel.InterfaceA}/{tunnel.InterfaceB}' не принадлежит серверу {serverId}.");
    }

    private static void AddUniqueReturn(ServerRoutingPlan plan, string cidr, string iface)
    {
        if (!plan.ReturnRoutes.Any(r =>
                string.Equals(r.Cidr, cidr, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.InterfaceName, iface, StringComparison.OrdinalIgnoreCase)))
        {
            plan.ReturnRoutes.Add(new RouteReturnEntry(cidr, iface));
        }
    }

    private static void AddUniqueExit(ServerRoutingPlan plan, string cidr, string wan = "auto")
    {
        if (!plan.ExitRules.Any(e =>
                string.Equals(e.Cidr, cidr, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.WanInterface, wan, StringComparison.OrdinalIgnoreCase)))
        {
            plan.ExitRules.Add(new RouteExitEntry(cidr, wan));
        }
    }
}
