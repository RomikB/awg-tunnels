namespace AwgTunnels.Core.Models;

public sealed class Tunnel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ServerAId { get; set; }
    public Guid ServerBId { get; set; }
    public TunnelProtocol Protocol { get; set; } = TunnelProtocol.WireGuard;
    public TransportAddressFamily TransportFamily { get; set; } = TransportAddressFamily.Ipv4;
    public TunnelDirection Direction { get; set; } = TunnelDirection.AToB;
    public string InterfaceA { get; set; } = string.Empty;
    public string InterfaceB { get; set; } = string.Empty;
    public int SubnetIndex { get; set; }
    public string Ipv4Subnet { get; set; } = string.Empty;
    public string Ipv4A { get; set; } = string.Empty;
    public string Ipv4B { get; set; } = string.Empty;
    public string Ipv6Subnet { get; set; } = string.Empty;
    public string Ipv6A { get; set; } = string.Empty;
    public string Ipv6B { get; set; } = string.Empty;
    public int ListenPort { get; set; }
    public bool IsTransit { get; set; }
    public double? LastPingV4Ms { get; set; }
    public double? LastPingV6Ms { get; set; }
    public DateTimeOffset? LastPingUtc { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public string Ipv4AHost => StripCidr(Ipv4A);
    public string Ipv4BHost => StripCidr(Ipv4B);
    public string Ipv6AHost => StripCidr(Ipv6A);
    public string Ipv6BHost => StripCidr(Ipv6B);

    public Tunnel Clone() => new()
    {
        Id = Id,
        ServerAId = ServerAId,
        ServerBId = ServerBId,
        Protocol = Protocol,
        TransportFamily = TransportFamily,
        Direction = Direction,
        InterfaceA = InterfaceA,
        InterfaceB = InterfaceB,
        SubnetIndex = SubnetIndex,
        Ipv4Subnet = Ipv4Subnet,
        Ipv4A = Ipv4A,
        Ipv4B = Ipv4B,
        Ipv6Subnet = Ipv6Subnet,
        Ipv6A = Ipv6A,
        Ipv6B = Ipv6B,
        ListenPort = ListenPort,
        IsTransit = IsTransit,
        LastPingV4Ms = LastPingV4Ms,
        LastPingV6Ms = LastPingV6Ms,
        LastPingUtc = LastPingUtc,
        Comment = Comment,
        CreatedUtc = CreatedUtc
    };

    public string? FormatLastPing()
    {
        if (!LastPingUtc.HasValue && !LastPingV4Ms.HasValue && !LastPingV6Ms.HasValue)
            return null;

        var v4 = LastPingV4Ms.HasValue
            ? $"{LastPingV4Ms.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}ms"
            : "fail";
        var v6 = LastPingV6Ms.HasValue
            ? $"{LastPingV6Ms.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}ms"
            : "fail";
        return $"v4:{v4} · v6:{v6}";
    }

    public static string StripCidr(string cidr)
    {
        var slash = cidr.IndexOf('/');
        return slash > 0 ? cidr[..slash].Trim() : cidr.Trim();
    }
}
