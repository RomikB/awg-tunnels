using System.Net;
using System.Net.Sockets;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public sealed record IngressSubnetAllocation(
    int SubnetIndex,
    string Ipv4Subnet,
    string Ipv4Gateway,
    string Ipv6Subnet,
    string Ipv6Gateway);

public sealed record IngressClientAddressAllocation(
    int HostIndex,
    string Ipv4Cidr,
    string Ipv6Cidr);

public static class IngressAllocator
{
    public const int FirstIngressHextet = 0x8001;
    public const int MaxIngressSubnets = 0x7FFF; // 0x8001..0xFFFF

    public static string GenerateInterfaceName(TunnelProtocol protocol, ISet<string>? existingNames = null)
    {
        var proto = protocol == TunnelProtocol.AmneziaWg ? "awg" : "wg";
        var idx = 1;
        while (true)
        {
            var candidate = $"{proto}-in-{idx}";
            if (candidate.Length > TunnelAllocator.MaxLinuxInterfaceLength)
                throw new InvalidOperationException($"Generated ingress interface name '{candidate}' exceeds Linux limit.");

            if (existingNames?.Contains(candidate) != true)
                return candidate;

            idx++;
        }
    }

    public static IngressSubnetAllocation AllocateDualStackSubnet(
        string ipv4PoolCidr,
        string ipv6UlaPrefix,
        ISet<int> usedIndices)
    {
        var (baseV4, prefixV4) = ParseCidr(ipv4PoolCidr, AddressFamily.InterNetwork);
        if (prefixV4 > 24)
            throw new ArgumentException("Ingress IPv4 pool prefix must be /24 or larger (e.g. 10.210.0.0/16).", nameof(ipv4PoolCidr));

        var (baseV6, prefixV6) = ParseCidr(ipv6UlaPrefix, AddressFamily.InterNetworkV6);
        if (prefixV6 > 48)
            throw new ArgumentException("Ingress IPv6 pool prefix must be /48 or larger (e.g. fdXX:XXXX:XXXX::/48).", nameof(ipv6UlaPrefix));

        var mask = prefixV4 == 0 ? 0u : ~((1u << (32 - prefixV4)) - 1);
        var baseV4Uint = ToUInt32(baseV4) & mask;
        var totalSubnets = 1L << (24 - prefixV4);
        var startOffset = prefixV4 <= 23 ? 1 : 0; // Start at .1.0/24 inside /16../23 pools for readability
        var usableSubnets = totalSubnets - startOffset;

        var baseV6Bytes = baseV6.GetAddressBytes();
        for (var i = 6; i < 16; i++)
            baseV6Bytes[i] = 0;

        var idx = 0;
        while (usedIndices.Contains(idx))
            idx++;

        if (idx >= usableSubnets)
            throw new InvalidOperationException("Ingress IPv4 subnet pool is exhausted.");
        if (idx >= MaxIngressSubnets)
            throw new InvalidOperationException("Ingress IPv6 subnet pool (hextet 0x8001..0xFFFF) is exhausted.");

        var netV4 = baseV4Uint + (uint)((idx + startOffset) * 256);
        var ipv4Subnet = $"{FromUInt32(netV4)}/24";
        var ipv4Gateway = $"{FromUInt32(netV4 + 1)}/24";

        var hextet = FirstIngressHextet + idx;
        var netV6Bytes = (byte[])baseV6Bytes.Clone();
        netV6Bytes[6] = (byte)((hextet >> 8) & 0xFF);
        netV6Bytes[7] = (byte)(hextet & 0xFF);

        var ipv6Subnet = $"{new IPAddress(netV6Bytes)}/64";

        var gwV6Bytes = (byte[])netV6Bytes.Clone();
        gwV6Bytes[15] = 1;
        var ipv6Gateway = $"{new IPAddress(gwV6Bytes)}/64";

        return new IngressSubnetAllocation(idx, ipv4Subnet, ipv4Gateway, ipv6Subnet, ipv6Gateway);
    }

    public static IngressClientAddressAllocation AllocateClientAddresses(
        IngressNode node,
        ISet<int> usedHostIndices)
    {
        var (baseV4, prefixV4) = ParseCidr(node.Ipv4Subnet, AddressFamily.InterNetwork);
        if (prefixV4 != 24)
            throw new ArgumentException($"Ingress node IPv4 subnet must be /24, got '{node.Ipv4Subnet}'.", nameof(node));

        var (baseV6, prefixV6) = ParseCidr(node.Ipv6Subnet, AddressFamily.InterNetworkV6);
        if (prefixV6 != 64)
            throw new ArgumentException($"Ingress node IPv6 subnet must be /64, got '{node.Ipv6Subnet}'.", nameof(node));

        var hostIndex = 2;
        while (hostIndex <= 254 && usedHostIndices.Contains(hostIndex))
            hostIndex++;

        if (hostIndex > 254)
            throw new InvalidOperationException($"No free client addresses left in '{node.Ipv4Subnet}'.");

        var netV4 = ToUInt32(baseV4) & 0xFFFFFF00u;
        var clientV4 = $"{FromUInt32(netV4 + (uint)hostIndex)}/32";

        var netV6Bytes = baseV6.GetAddressBytes();
        for (var i = 8; i < 16; i++)
            netV6Bytes[i] = 0;
        netV6Bytes[15] = (byte)hostIndex;
        var clientV6 = $"{new IPAddress(netV6Bytes)}/128";

        return new IngressClientAddressAllocation(hostIndex, clientV4, clientV6);
    }

    public static HashSet<int> GetUsedPortsOnServer(
        Guid serverId,
        IReadOnlyList<Tunnel> tunnels,
        IReadOnlyList<IngressNode> ingressNodes)
    {
        var used = new HashSet<int>();

        foreach (var t in tunnels)
        {
            if (t.ListenPort <= 0) continue;
            var listensOnA = t.Direction is TunnelDirection.BToA or TunnelDirection.Bidirectional;
            var listensOnB = t.Direction is TunnelDirection.AToB or TunnelDirection.Bidirectional;
            if ((t.ServerAId == serverId && listensOnA) || (t.ServerBId == serverId && listensOnB))
                used.Add(t.ListenPort);
        }

        foreach (var node in ingressNodes)
        {
            if (node.ServerId == serverId && node.ListenPort > 0)
                used.Add(node.ListenPort);
        }

        return used;
    }

    private static (IPAddress Address, int Prefix) ParseCidr(string cidr, AddressFamily expectedFamily)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0], out var address) ||
            address.AddressFamily != expectedFamily ||
            !int.TryParse(parts[1], out var prefix))
        {
            throw new ArgumentException($"Invalid CIDR: '{cidr}'", nameof(cidr));
        }
        return (address, prefix);
    }

    private static uint ToUInt32(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    private static IPAddress FromUInt32(uint value) =>
        new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}
