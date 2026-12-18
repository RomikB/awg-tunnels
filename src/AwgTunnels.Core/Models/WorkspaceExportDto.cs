namespace AwgTunnels.Core.Models;

public sealed class WorkspaceExportDto
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;
    public AppSettings Settings { get; set; } = new();
    public List<Server> Servers { get; set; } = [];
    public List<Tunnel> Tunnels { get; set; } = [];
}

public sealed class ImportSummary
{
    public int ServersAdded { get; set; }
    public int ServersUpdated { get; set; }
    public int TunnelsAdded { get; set; }
    public int TunnelsUpdated { get; set; }
    public bool SettingsUpdated { get; set; }
    public int SkippedInvalid { get; set; }
}
