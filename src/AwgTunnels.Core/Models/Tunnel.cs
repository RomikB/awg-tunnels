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
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}
