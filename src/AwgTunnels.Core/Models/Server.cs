namespace AwgTunnels.Core.Models;

public sealed class Server
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Domain { get; set; }
    public string? Ipv4Address { get; set; }
    public string? Ipv6Address { get; set; }
    public string? SshHost { get; set; }
    public int SshPort { get; set; } = 22;
    public ServerBackend Backend { get; set; } = ServerBackend.Linux;
    public string? WgPublicKey { get; set; }
    public string? AwgPublicKey { get; set; }
    public string? MasterVersion { get; set; }
    public string? OsName { get; set; }
    public string? KernelVersion { get; set; }
    public bool HasWg { get; set; }
    public bool HasWgQuick { get; set; }
    public bool HasAwg { get; set; }
    public bool HasAwgQuick { get; set; }
    public bool HasIperf3 { get; set; }
    public bool HasNft { get; set; }
    public string? Notes { get; set; }
    public double? TopologyX { get; set; }
    public double? TopologyY { get; set; }
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public string EffectiveSshHost =>
        FirstNonEmpty(SshHost, Domain, Ipv4Address, Ipv6Address) ?? string.Empty;

    public string DisplayAddresses
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(Domain)) parts.Add(Domain.Trim());
            if (!string.IsNullOrWhiteSpace(Ipv4Address)) parts.Add(Ipv4Address.Trim());
            if (!string.IsNullOrWhiteSpace(Ipv6Address)) parts.Add(Ipv6Address.Trim());
            return parts.Count > 0 ? string.Join(" · ", parts) : "—";
        }
    }

    public Server Clone() => new()
    {
        Id = Id,
        Slug = Slug,
        Name = Name,
        Domain = Domain,
        Ipv4Address = Ipv4Address,
        Ipv6Address = Ipv6Address,
        SshHost = SshHost,
        SshPort = SshPort,
        Backend = Backend,
        WgPublicKey = WgPublicKey,
        AwgPublicKey = AwgPublicKey,
        MasterVersion = MasterVersion,
        OsName = OsName,
        KernelVersion = KernelVersion,
        HasWg = HasWg,
        HasWgQuick = HasWgQuick,
        HasAwg = HasAwg,
        HasAwgQuick = HasAwgQuick,
        HasIperf3 = HasIperf3,
        HasNft = HasNft,
        Notes = Notes,
        TopologyX = TopologyX,
        TopologyY = TopologyY,
        LastCheckedUtc = LastCheckedUtc,
        CreatedUtc = CreatedUtc
    };

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                return v.Trim();
        }
        return null;
    }
}
