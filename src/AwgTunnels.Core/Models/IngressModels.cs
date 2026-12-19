namespace AwgTunnels.Core.Models;

public sealed class AwgObfuscationParams
{
    public int Jc { get; set; }
    public int Jmin { get; set; }
    public int Jmax { get; set; }
    public int S1 { get; set; }
    public int S2 { get; set; }
    public long H1 { get; set; }
    public long H2 { get; set; }
    public long H3 { get; set; }
    public long H4 { get; set; }

    // Reserved for AWG 1.5 / 2.0 extensions without DB schema migrations
    public int? S3 { get; set; }
    public int? S4 { get; set; }
    public string? I1 { get; set; }
    public string? I2 { get; set; }
    public string? I3 { get; set; }
    public string? I4 { get; set; }
    public string? I5 { get; set; }
}

public sealed class IngressNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ServerId { get; set; }
    public string InterfaceName { get; set; } = string.Empty;
    public TunnelProtocol Protocol { get; set; } = TunnelProtocol.WireGuard;
    public string? AwgParamsJson { get; set; }
    public IngressDirection Direction { get; set; } = IngressDirection.InboundListener;
    public TransportAddressFamily EndpointFamily { get; set; } = TransportAddressFamily.Ipv4;
    public int ListenPort { get; set; }
    public int SubnetIndex { get; set; }
    public string Ipv4Subnet { get; set; } = string.Empty;
    public string Ipv4Gateway { get; set; } = string.Empty;
    public string Ipv6Subnet { get; set; } = string.Empty;
    public string Ipv6Gateway { get; set; } = string.Empty;
    public string DnsV4 { get; set; } = "1.1.1.1";
    public string DnsV6 { get; set; } = "2606:4700:4700::1111";
    public int? Mtu { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public string Ipv4GatewayHost => Tunnel.StripCidr(Ipv4Gateway);
    public string Ipv6GatewayHost => Tunnel.StripCidr(Ipv6Gateway);

    public IngressNode Clone() => new()
    {
        Id = Id,
        ServerId = ServerId,
        InterfaceName = InterfaceName,
        Protocol = Protocol,
        AwgParamsJson = AwgParamsJson,
        Direction = Direction,
        EndpointFamily = EndpointFamily,
        ListenPort = ListenPort,
        SubnetIndex = SubnetIndex,
        Ipv4Subnet = Ipv4Subnet,
        Ipv4Gateway = Ipv4Gateway,
        Ipv6Subnet = Ipv6Subnet,
        Ipv6Gateway = Ipv6Gateway,
        DnsV4 = DnsV4,
        DnsV6 = DnsV6,
        Mtu = Mtu,
        IsEnabled = IsEnabled,
        Comment = Comment,
        CreatedUtc = CreatedUtc
    };
}

public sealed class IngressClient
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IngressNodeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public int HostIndex { get; set; }
    public string Ipv4Address { get; set; } = string.Empty;
    public string Ipv6Address { get; set; } = string.Empty;

    // Reserved for OutboundInitiator ingress nodes
    public string? RemoteEndpoint { get; set; }
    public int? KeepaliveSeconds { get; set; }
    public string? ExtraAllowedIps { get; set; }

    public bool IsEnabled { get; set; } = true;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public string Ipv4Host => Tunnel.StripCidr(Ipv4Address);
    public string Ipv6Host => Tunnel.StripCidr(Ipv6Address);

    public IngressClient Clone() => new()
    {
        Id = Id,
        IngressNodeId = IngressNodeId,
        Name = Name,
        PrivateKey = PrivateKey,
        PublicKey = PublicKey,
        HostIndex = HostIndex,
        Ipv4Address = Ipv4Address,
        Ipv6Address = Ipv6Address,
        RemoteEndpoint = RemoteEndpoint,
        KeepaliveSeconds = KeepaliveSeconds,
        ExtraAllowedIps = ExtraAllowedIps,
        IsEnabled = IsEnabled,
        Comment = Comment,
        CreatedUtc = CreatedUtc
    };
}
