namespace AwgTunnels.Core.Models;

public enum SshAuthMode
{
    KeyFile = 0,
    InlinePrivateKey = 1
}

public enum ServerStatus
{
    Unknown = 0,
    Checking = 1,
    Online = 2,
    Error = 3
}

public enum TunnelProtocol
{
    WireGuard = 0,
    AmneziaWg = 1
}

public enum TransportAddressFamily
{
    Ipv4 = 0,
    Ipv6 = 1
}

public enum TunnelDirection
{
    AToB = 0,
    BToA = 1,
    Bidirectional = 2
}
