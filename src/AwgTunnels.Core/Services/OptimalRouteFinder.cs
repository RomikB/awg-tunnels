using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public sealed record OptimalRouteHop(
    Guid TunnelId,
    Guid FromServerId,
    Guid ToServerId,
    double AveragePingMs);

public sealed record OptimalRouteCandidate(
    IReadOnlyList<OptimalRouteHop> Hops,
    double TotalPingMs);

public sealed record OptimalRouteSearchResult(
    IReadOnlyList<OptimalRouteCandidate> Routes,
    int IgnoredTunnelsWithoutPing,
    bool SameEndpoints);

public static class OptimalRouteFinder
{
    public static double? ComputeAveragePingMs(Tunnel tunnel)
    {
        var hasV4 = tunnel.LastPingV4Ms.HasValue;
        var hasV6 = tunnel.LastPingV6Ms.HasValue;
        if (hasV4 && hasV6)
            return (tunnel.LastPingV4Ms!.Value + tunnel.LastPingV6Ms!.Value) / 2.0;
        if (hasV4)
            return tunnel.LastPingV4Ms!.Value;
        if (hasV6)
            return tunnel.LastPingV6Ms!.Value;
        return null;
    }

    public static OptimalRouteSearchResult FindTopRoutes(
        IReadOnlyList<Tunnel> tunnels,
        Guid startServerId,
        Guid endServerId,
        int maxRoutes = 4)
    {
        if (startServerId == endServerId)
            return new OptimalRouteSearchResult([], 0, SameEndpoints: true);

        if (maxRoutes <= 0 || tunnels.Count == 0)
            return new OptimalRouteSearchResult([], 0, SameEndpoints: false);

        var bestByPair = new Dictionary<UnorderedPair, BestEdge>();
        var ignoredWithoutPing = 0;

        foreach (var tunnel in tunnels)
        {
            var avgPing = ComputeAveragePingMs(tunnel);
            if (!avgPing.HasValue)
            {
                ignoredWithoutPing++;
                continue;
            }

            if (tunnel.ServerAId == tunnel.ServerBId)
                continue;

            var pair = UnorderedPair.Create(tunnel.ServerAId, tunnel.ServerBId);
            var candidate = new BestEdge(tunnel, avgPing.Value);

            if (!bestByPair.TryGetValue(pair, out var existing) || IsBetterEdge(candidate, existing))
                bestByPair[pair] = candidate;
        }

        if (bestByPair.Count == 0)
            return new OptimalRouteSearchResult([], ignoredWithoutPing, SameEndpoints: false);

        var adjacency = new Dictionary<Guid, List<DirectedEdge>>();
        foreach (var (pair, best) in bestByPair)
        {
            AddDirectedEdge(adjacency, best.Tunnel.ServerAId, best.Tunnel.ServerBId, best.Tunnel.Id, best.AveragePingMs, pair);
            AddDirectedEdge(adjacency, best.Tunnel.ServerBId, best.Tunnel.ServerAId, best.Tunnel.Id, best.AveragePingMs, pair);
        }

        if (!adjacency.ContainsKey(startServerId) || !adjacency.ContainsKey(endServerId))
            return new OptimalRouteSearchResult([], ignoredWithoutPing, SameEndpoints: false);

        var firstPath = FindShortestPath(adjacency, startServerId, endServerId, blockedNodes: null, blockedPairs: null);
        if (firstPath is null)
            return new OptimalRouteSearchResult([], ignoredWithoutPing, SameEndpoints: false);

        var shortestPaths = new List<OptimalRouteCandidate> { firstPath };
        var candidatePaths = new Dictionary<string, OptimalRouteCandidate>(StringComparer.Ordinal);

        for (var k = 1; k < maxRoutes; k++)
        {
            var prevPath = shortestPaths[k - 1];

            for (var i = 0; i < prevPath.Hops.Count; i++)
            {
                var spurNode = prevPath.Hops[i].FromServerId;
                var rootHops = prevPath.Hops.Take(i).ToList();

                var blockedNodes = new HashSet<Guid>();
                foreach (var rootHop in rootHops)
                    blockedNodes.Add(rootHop.FromServerId);

                var blockedPairs = new HashSet<UnorderedPair>();
                foreach (var existingPath in shortestPaths)
                {
                    if (existingPath.Hops.Count <= i)
                        continue;

                    if (!HasSamePrefix(existingPath.Hops, rootHops))
                        continue;

                    var nextHop = existingPath.Hops[i];
                    blockedPairs.Add(UnorderedPair.Create(nextHop.FromServerId, nextHop.ToServerId));
                }

                var spurPath = FindShortestPath(adjacency, spurNode, endServerId, blockedNodes, blockedPairs);
                if (spurPath is null)
                    continue;

                var combinedHops = new List<OptimalRouteHop>(rootHops.Count + spurPath.Hops.Count);
                combinedHops.AddRange(rootHops);
                combinedHops.AddRange(spurPath.Hops);

                var totalPing = 0.0;
                foreach (var hop in combinedHops)
                    totalPing += hop.AveragePingMs;

                var combined = new OptimalRouteCandidate(combinedHops, totalPing);
                var key = BuildPathKey(startServerId, combinedHops);
                if (!candidatePaths.ContainsKey(key) && shortestPaths.All(p => BuildPathKey(startServerId, p.Hops) != key))
                    candidatePaths[key] = combined;
            }

            if (candidatePaths.Count == 0)
                break;

            var bestCandidate = candidatePaths
                .OrderBy(kv => kv.Value.TotalPingMs)
                .ThenBy(kv => kv.Value.Hops.Count)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .First();

            candidatePaths.Remove(bestCandidate.Key);
            shortestPaths.Add(bestCandidate.Value);
        }

        return new OptimalRouteSearchResult(shortestPaths, ignoredWithoutPing, SameEndpoints: false);
    }

    private static bool IsBetterEdge(BestEdge candidate, BestEdge existing)
    {
        var cmp = candidate.AveragePingMs.CompareTo(existing.AveragePingMs);
        if (cmp != 0) return cmp < 0;

        cmp = candidate.Tunnel.SubnetIndex.CompareTo(existing.Tunnel.SubnetIndex);
        if (cmp != 0) return cmp < 0;

        return candidate.Tunnel.Id.CompareTo(existing.Tunnel.Id) < 0;
    }

    private static void AddDirectedEdge(
        Dictionary<Guid, List<DirectedEdge>> adjacency,
        Guid fromServerId,
        Guid toServerId,
        Guid tunnelId,
        double averagePingMs,
        UnorderedPair pair)
    {
        if (!adjacency.TryGetValue(fromServerId, out var list))
        {
            list = [];
            adjacency[fromServerId] = list;
        }
        list.Add(new DirectedEdge(tunnelId, fromServerId, toServerId, averagePingMs, pair));
    }

    private static bool HasSamePrefix(IReadOnlyList<OptimalRouteHop> path, IReadOnlyList<OptimalRouteHop> prefix)
    {
        for (var j = 0; j < prefix.Count; j++)
        {
            if (path[j].TunnelId != prefix[j].TunnelId ||
                path[j].FromServerId != prefix[j].FromServerId ||
                path[j].ToServerId != prefix[j].ToServerId)
                return false;
        }
        return true;
    }

    private static string BuildPathKey(Guid startServerId, IReadOnlyList<OptimalRouteHop> hops)
    {
        var ids = new string[hops.Count + 1];
        ids[0] = startServerId.ToString("N");
        for (var i = 0; i < hops.Count; i++)
            ids[i + 1] = hops[i].ToServerId.ToString("N");
        return string.Join(">", ids);
    }

    private static OptimalRouteCandidate? FindShortestPath(
        IReadOnlyDictionary<Guid, List<DirectedEdge>> adjacency,
        Guid source,
        Guid target,
        IReadOnlySet<Guid>? blockedNodes,
        IReadOnlySet<UnorderedPair>? blockedPairs)
    {
        if (blockedNodes is not null && (blockedNodes.Contains(source) || blockedNodes.Contains(target)))
            return null;

        var dist = new Dictionary<Guid, double> { [source] = 0.0 };
        var prev = new Dictionary<Guid, DirectedEdge>();
        var settled = new HashSet<Guid>();
        var queue = new PriorityQueue<Guid, double>();
        queue.Enqueue(source, 0.0);

        while (queue.TryDequeue(out var current, out var currentDist))
        {
            if (!settled.Add(current))
                continue;

            if (current == target)
                break;

            if (!adjacency.TryGetValue(current, out var edges))
                continue;

            foreach (var edge in edges)
            {
                if (blockedNodes is not null && blockedNodes.Contains(edge.ToServerId))
                    continue;
                if (blockedPairs is not null && blockedPairs.Contains(edge.Pair))
                    continue;
                if (settled.Contains(edge.ToServerId))
                    continue;

                var nextDist = currentDist + edge.AveragePingMs;
                if (!dist.TryGetValue(edge.ToServerId, out var knownDist) || nextDist < knownDist)
                {
                    dist[edge.ToServerId] = nextDist;
                    prev[edge.ToServerId] = edge;
                    queue.Enqueue(edge.ToServerId, nextDist);
                }
            }
        }

        if (!settled.Contains(target))
            return null;

        var hops = new List<OptimalRouteHop>();
        var node = target;
        while (node != source)
        {
            var edge = prev[node];
            hops.Add(new OptimalRouteHop(edge.TunnelId, edge.FromServerId, edge.ToServerId, edge.AveragePingMs));
            node = edge.FromServerId;
        }
        hops.Reverse();

        return new OptimalRouteCandidate(hops, dist[target]);
    }

    private readonly record struct BestEdge(Tunnel Tunnel, double AveragePingMs);

    private readonly record struct DirectedEdge(
        Guid TunnelId,
        Guid FromServerId,
        Guid ToServerId,
        double AveragePingMs,
        UnorderedPair Pair);

    private readonly record struct UnorderedPair(Guid First, Guid Second)
    {
        public static UnorderedPair Create(Guid a, Guid b) =>
            a.CompareTo(b) <= 0 ? new UnorderedPair(a, b) : new UnorderedPair(b, a);
    }
}
