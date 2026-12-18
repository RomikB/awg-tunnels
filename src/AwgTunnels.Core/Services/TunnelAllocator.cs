using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public sealed record DualStackAllocation(
    int SubnetIndex,
    string Ipv4Subnet,
    string Ipv4A,
    string Ipv4B,
    string Ipv6Subnet,
    string Ipv6A,
    string Ipv6B);

public static class TunnelAllocator
{
    public const int MaxLinuxInterfaceLength = 15;

    public static (string InterfaceA, string InterfaceB) GenerateInterfaceNames(
        TunnelProtocol protocol,
        string slugA,
        string slugB,
        TransportAddressFamily transportFamily,
        TunnelDirection direction,
        ISet<string>? existingNamesA = null,
        ISet<string>? existingNamesB = null)
    {
        var proto = protocol == TunnelProtocol.AmneziaWg ? "awg" : "wg";
        var af = transportFamily switch
        {
            TransportAddressFamily.Ipv6 => "6",
            TransportAddressFamily.Domain => "d",
            _ => "4"
        };
        var (dirA, dirB) = direction switch
        {
            TunnelDirection.AToB => ("o", "i"),
            TunnelDirection.BToA => ("i", "o"),
            _ => ("b", "b")
        };

        var peerForA = SanitizePeerSlug(slugB, proto.Length + af.Length + 1);
        var peerForB = SanitizePeerSlug(slugA, proto.Length + af.Length + 1);

        var idx = 1;
        while (true)
        {
            var idxStr = idx.ToString();
            var nameA = BuildTrimmedName(proto, peerForA, af, dirA, idxStr);
            var nameB = BuildTrimmedName(proto, peerForB, af, dirB, idxStr);

            var takenA = existingNamesA?.Contains(nameA) == true;
            var takenB = existingNamesB?.Contains(nameB) == true;
            if (!takenA && !takenB)
                return (nameA, nameB);

            idx++;
        }
    }

    public static DualStackAllocation AllocateDualStackSubnets(
        string ipv4PoolCidr,
        string ipv6UlaPrefix,
        ISet<int> usedIndices)
    {
        var (baseV4, prefixV4) = ParseCidr(ipv4PoolCidr, AddressFamily.InterNetwork);
        if (prefixV4 > 30)
            throw new ArgumentException("IPv4 pool prefix must be /30 or larger.", nameof(ipv4PoolCidr));

        var maxV4Subnets = 1L << (30 - prefixV4);

        var (baseV6, prefixV6) = ParseCidr(ipv6UlaPrefix, AddressFamily.InterNetworkV6);
        if (prefixV6 > 48)
            throw new ArgumentException("IPv6 pool prefix must be /48 or larger (e.g. fdXX:XXXX:XXXX::/48).", nameof(ipv6UlaPrefix));

        var baseV4Uint = ToUInt32(baseV4) & (prefixV4 == 0 ? 0u : ~((1u << (32 - prefixV4)) - 1));
        var baseV6Bytes = baseV6.GetAddressBytes();
        // Clear bytes after /48 (keep first 6 bytes)
        for (var i = 6; i < 16; i++)
            baseV6Bytes[i] = 0;

        var idx = 0;
        while (usedIndices.Contains(idx))
            idx++;

        if (idx >= maxV4Subnets)
            throw new InvalidOperationException("IPv4 tunnel subnet pool is exhausted.");
        if (idx >= 65535)
            throw new InvalidOperationException("IPv6 tunnel subnet pool is exhausted.");

        var netV4 = baseV4Uint + (uint)(idx * 4);
        var ipv4Subnet = $"{FromUInt32(netV4)}/30";
        var ipv4A = $"{FromUInt32(netV4 + 1)}/30";
        var ipv4B = $"{FromUInt32(netV4 + 2)}/30";

        // Hextet index starts at 1 for readability (subnet index 0 -> :0001::/126)
        var hextet = idx + 1;
        var netV6Bytes = (byte[])baseV6Bytes.Clone();
        netV6Bytes[6] = (byte)((hextet >> 8) & 0xFF);
        netV6Bytes[7] = (byte)(hextet & 0xFF);

        var ipv6Subnet = $"{new IPAddress(netV6Bytes)}/126";

        var addrABytes = (byte[])netV6Bytes.Clone();
        addrABytes[15] = 1;
        var ipv6A = $"{new IPAddress(addrABytes)}/126";

        var addrBBytes = (byte[])netV6Bytes.Clone();
        addrBBytes[15] = 2;
        var ipv6B = $"{new IPAddress(addrBBytes)}/126";

        return new DualStackAllocation(idx, ipv4Subnet, ipv4A, ipv4B, ipv6Subnet, ipv6A, ipv6B);
    }

    public static int AllocatePort(int rangeStart, int rangeEnd, ISet<int> usedPorts)
    {
        if (rangeStart < 1 || rangeEnd > 65535 || rangeStart > rangeEnd)
            throw new ArgumentException("Invalid UDP port range.");

        for (var port = rangeStart; port <= rangeEnd; port++)
        {
            if (!usedPorts.Contains(port))
                return port;
        }

        throw new InvalidOperationException($"No free ports left in range {rangeStart}-{rangeEnd}.");
    }

    public static int AllocateRandomPort(int rangeStart, int rangeEnd, ISet<int> usedPorts, int? excludePort = null)
    {
        if (rangeStart < 1 || rangeEnd > 65535 || rangeStart > rangeEnd)
            throw new ArgumentException("Invalid UDP port range.");

        var free = new List<int>();
        for (var port = rangeStart; port <= rangeEnd; port++)
        {
            if (!usedPorts.Contains(port))
                free.Add(port);
        }

        if (free.Count == 0)
            throw new InvalidOperationException($"No free ports left in range {rangeStart}-{rangeEnd}.");

        if (excludePort.HasValue && free.Count > 1)
            free.Remove(excludePort.Value);

        return free[RandomNumberGenerator.GetInt32(free.Count)];
    }

    private static string SanitizePeerSlug(string slug, int fixedNonIdxChars)
    {
        var clean = new string(slug.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        // Reserve 2 dashes + 1 char for idx minimum
        var maxPeerLen = Math.Max(1, MaxLinuxInterfaceLength - fixedNonIdxChars - 3);
        return clean.Length > maxPeerLen ? clean[..maxPeerLen] : clean;
    }

    private static string BuildTrimmedName(string proto, string peer, string af, string dir, string idx)
    {
        var maxPeer = MaxLinuxInterfaceLength - (proto.Length + 1 + 1 + af.Length + dir.Length + idx.Length);
        var trimmedPeer = peer.Length > maxPeer ? peer[..Math.Max(1, maxPeer)] : peer;
        return $"{proto}-{trimmedPeer}-{af}{dir}{idx}";
    }

    private static (IPAddress Address, int Prefix) ParseCidr(string cidr, AddressFamily expectedFamily)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0], out var address) ||
            address.AddressFamily != expectedFamily ||
            !int.TryParse(parts[1], out var prefix))
        {
            throw new ArgumentException($"Invalid CIDR: {cidr}", nameof(cidr));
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
