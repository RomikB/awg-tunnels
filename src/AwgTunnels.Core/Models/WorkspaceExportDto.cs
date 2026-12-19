namespace AwgTunnels.Core.Models;

public sealed class WorkspaceExportDto
{
    public int SchemaVersion { get; set; } = 2;
    public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;
    public AppSettings Settings { get; set; } = new();
    public List<Server> Servers { get; set; } = [];
    public List<Tunnel> Tunnels { get; set; } = [];
    public List<IngressNode> IngressNodes { get; set; } = [];
    public List<IngressClient> IngressClients { get; set; } = [];
    public List<RouteChain> RouteChains { get; set; } = [];
}

public sealed class ImportSummary
{
    public int ServersAdded { get; set; }
    public int ServersUpdated { get; set; }
    public int TunnelsAdded { get; set; }
    public int TunnelsUpdated { get; set; }
    public int IngressNodesAdded { get; set; }
    public int IngressNodesUpdated { get; set; }
    public int IngressClientsAdded { get; set; }
    public int IngressClientsUpdated { get; set; }
    public int RouteChainsAdded { get; set; }
    public int RouteChainsUpdated { get; set; }
    public bool SettingsUpdated { get; set; }
    public int SkippedInvalid { get; set; }
}
