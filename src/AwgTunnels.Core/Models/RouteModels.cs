using System.Text;

namespace AwgTunnels.Core.Models;

public sealed class RouteHop
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RouteChainId { get; set; }
    public int HopOrder { get; set; }
    public Guid TunnelId { get; set; }
    public Guid FromServerId { get; set; }
    public Guid ToServerId { get; set; }

    public RouteHop Clone() => new()
    {
        Id = Id,
        RouteChainId = RouteChainId,
        HopOrder = HopOrder,
        TunnelId = TunnelId,
        FromServerId = FromServerId,
        ToServerId = ToServerId
    };
}

public sealed class RouteChain
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IngressNodeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsDefault { get; set; } = true;
    public bool ExitIpv6Enabled { get; set; } = true;
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset? LastAppliedUtc { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<RouteHop> Hops { get; set; } = [];

    public RouteChain Clone() => new()
    {
        Id = Id,
        IngressNodeId = IngressNodeId,
        Name = Name,
        IsDefault = IsDefault,
        ExitIpv6Enabled = ExitIpv6Enabled,
        IsEnabled = IsEnabled,
        LastAppliedUtc = LastAppliedUtc,
        Comment = Comment,
        CreatedUtc = CreatedUtc,
        Hops = Hops.Select(h => h.Clone()).ToList()
    };
}

public sealed record RouteReturnEntry(string Cidr, string InterfaceName);

public sealed record RouteForwardEntry(string Cidr, string NextInterfaceName, int TableId, int Priority);

public sealed record RouteExitEntry(string Cidr, string WanInterface = "auto");

public sealed class ServerRoutingPlan
{
    public Guid ServerId { get; init; }
    public string ServerSlug { get; init; } = string.Empty;
    public List<RouteReturnEntry> ReturnRoutes { get; init; } = [];
    public List<RouteForwardEntry> ForwardRoutes { get; init; } = [];
    public List<RouteExitEntry> ExitRules { get; init; } = [];
    public bool MssEnabled { get; init; } = true;
    public HashSet<Guid> RequiredTransitTunnelIds { get; init; } = [];

    public bool IsEmpty => ReturnRoutes.Count == 0 && ForwardRoutes.Count == 0 && ExitRules.Count == 0;

    public string ToManifest()
    {
        if (IsEmpty)
            return string.Empty;

        var sb = new StringBuilder();
        foreach (var r in ReturnRoutes)
            sb.Append("RETURN ").Append(r.Cidr).Append(' ').Append(r.InterfaceName).Append('\n');
        foreach (var f in ForwardRoutes)
            sb.Append("FORWARD ").Append(f.Cidr).Append(' ').Append(f.NextInterfaceName)
              .Append(' ').Append(f.TableId).Append(' ').Append(f.Priority).Append('\n');
        foreach (var e in ExitRules)
            sb.Append("EXIT ").Append(e.Cidr).Append(' ').Append(e.WanInterface).Append('\n');
        sb.Append("MSS ").Append(MssEnabled ? "on" : "off").Append('\n');
        return sb.ToString();
    }
}

public sealed class RouteApplySummary
{
    public int AppliedServers { get; set; }
    public int TransitTunnelsEnabled { get; set; }
    public Dictionary<string, List<string>> WarningsByServer { get; } = new(StringComparer.OrdinalIgnoreCase);
}
