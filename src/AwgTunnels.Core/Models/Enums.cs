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
    Ipv6 = 1,
    Domain = 2
}

public enum TunnelDirection
{
    AToB = 0,
    BToA = 1,
    Bidirectional = 2
}

public enum TunnelLiveState
{
    Unknown = 0,
    Checking = 1,
    Up = 2,
    Stale = 3,
    Down = 4,
    Error = 5
}

public enum IngressDirection
{
    InboundListener = 0,
    OutboundInitiator = 1
}

public enum ServerBackend
{
    Linux = 0,
    MikroTik = 1
}

public enum AwgVersion
{
    V2_0 = 20,
    V3_1 = 31
}
