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
        Comment = Comment,
        CreatedUtc = CreatedUtc
    };

    public static string StripCidr(string cidr)
    {
        var slash = cidr.IndexOf('/');
        return slash > 0 ? cidr[..slash].Trim() : cidr.Trim();
    }
}
