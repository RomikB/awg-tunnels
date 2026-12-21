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
        string ipv6PoolPrefix,
        ISet<int> usedIndices,
        IEnumerable<string>? existingIpv4Subnets = null,
        IEnumerable<string>? existingIpv6Subnets = null)
    {
        var (baseV4, prefixV4) = ParseCidr(ipv4PoolCidr, AddressFamily.InterNetwork);
        if (prefixV4 > 30)
            throw new ArgumentException("IPv4 pool prefix must be /30 or larger.", nameof(ipv4PoolCidr));

        var maxV4Subnets = 1L << (30 - prefixV4);

        var (baseV6, prefixV6) = ParseCidr(ipv6PoolPrefix, AddressFamily.InterNetworkV6);
        if (prefixV6 > 56)
            throw new ArgumentException("IPv6 internal pool prefix must be /56 or larger (e.g. fdXX:XXXX:XXXX:XX00::/56 or /52).", nameof(ipv6PoolPrefix));

        var maxV6Subnets = 1L << (64 - prefixV6);

        var baseV4Uint = ToUInt32(baseV4) & (prefixV4 == 0 ? 0u : ~((1u << (32 - prefixV4)) - 1));
        var baseV6Bytes = MaskBytes(baseV6.GetAddressBytes(), prefixV6);
        var usedV4List = existingIpv4Subnets?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];
        var usedV6List = existingIpv6Subnets?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];

        var idx = 0;
        while (true)
        {
            if (idx >= maxV4Subnets)
                throw new InvalidOperationException("IPv4 tunnel subnet pool is exhausted.");
            if (idx >= maxV6Subnets)
                throw new InvalidOperationException($"IPv6 internal tunnel pool (/{prefixV6}) is exhausted (max {maxV6Subnets} /64 subnets). Expand the pool to /52.");

            if (usedIndices.Contains(idx))
            {
                idx++;
                continue;
            }

            var netV4 = baseV4Uint + (uint)(idx * 4);
            var ipv4Subnet = $"{FromUInt32(netV4)}/30";

            // Option B: 1 dedicated /64 per inter-server tunnel (with ::1/126 and ::2/126 endpoints)
            var netV6Bytes = AddToSubnet64(baseV6Bytes, (ulong)idx);
            var ipv6Subnet64 = $"{new IPAddress(netV6Bytes)}/64";

            var collidesV4 = usedV4List.Any(u => CidrsOverlap(ipv4Subnet, u));
            var collidesV6 = usedV6List.Any(u => CidrsOverlap(ipv6Subnet64, u));
            if (collidesV4 || collidesV6)
            {
                idx++;
                continue;
            }

            var ipv4A = $"{FromUInt32(netV4 + 1)}/30";
            var ipv4B = $"{FromUInt32(netV4 + 2)}/30";

            var ipv6Subnet = $"{new IPAddress(netV6Bytes)}/126";

            var addrABytes = (byte[])netV6Bytes.Clone();
            addrABytes[15] = 1;
            var ipv6A = $"{new IPAddress(addrABytes)}/126";

            var addrBBytes = (byte[])netV6Bytes.Clone();
            addrBBytes[15] = 2;
            var ipv6B = $"{new IPAddress(addrBBytes)}/126";

            return new DualStackAllocation(idx, ipv4Subnet, ipv4A, ipv4B, ipv6Subnet, ipv6A, ipv6B);
        }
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

    internal static (IPAddress Address, int Prefix) ParseCidr(string cidr, AddressFamily expectedFamily)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0], out var address) ||
            address.AddressFamily != expectedFamily ||
            !int.TryParse(parts[1], out var prefix) ||
            prefix < 0 ||
            prefix > (expectedFamily == AddressFamily.InterNetwork ? 32 : 128))
        {
            throw new ArgumentException($"Invalid CIDR: {cidr}", nameof(cidr));
        }
        return (address, prefix);
    }

    internal static bool TryParseCidr(string? raw, AddressFamily expectedFamily, out IPAddress address, out int prefix)
    {
        address = IPAddress.None;
        prefix = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var parts = raw.Trim().Split('/');
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0].Trim(), out var parsed) ||
            parsed.AddressFamily != expectedFamily ||
            !int.TryParse(parts[1].Trim(), out var p))
            return false;

        var maxPrefix = expectedFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (p < 0 || p > maxPrefix)
            return false;

        address = parsed;
        prefix = p;
        return true;
    }

    internal static bool TryParseAddressOrCidr(
        string? raw,
        AddressFamily expectedFamily,
        int? requiredPrefixIfPresent,
        out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        var slash = trimmed.IndexOf('/');
        if (slash < 0)
        {
            if (!IPAddress.TryParse(trimmed, out var bare) || bare.AddressFamily != expectedFamily)
                return false;
            address = bare;
            return true;
        }

        if (!TryParseCidr(trimmed, expectedFamily, out var parsed, out var p))
            return false;
        if (requiredPrefixIfPresent.HasValue && p != requiredPrefixIfPresent.Value)
            return false;

        address = parsed;
        return true;
    }

    internal static byte[] MaskBytes(byte[] bytes, int prefixBits)
    {
        var result = (byte[])bytes.Clone();
        var fullBytes = prefixBits / 8;
        var remBits = prefixBits % 8;

        if (fullBytes < result.Length && remBits > 0)
        {
            var mask = (byte)(0xFF << (8 - remBits));
            result[fullBytes] &= mask;
            fullBytes++;
        }

        for (var i = fullBytes; i < result.Length; i++)
            result[i] = 0;

        return result;
    }

    internal static bool HasNonZeroHostBits(byte[] bytes, int prefixBits)
    {
        var masked = MaskBytes(bytes, prefixBits);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != masked[i])
                return true;
        }
        return false;
    }

    internal static byte[] AddToSubnet64(byte[] maskedPrefix, ulong offset)
    {
        var result = (byte[])maskedPrefix.Clone();
        var carry = offset;
        for (var i = 7; i >= 0 && carry > 0; i--)
        {
            var sum = result[i] + (carry & 0xFF);
            result[i] = (byte)(sum & 0xFF);
            carry = (carry >> 8) + (sum >> 8);
        }
        for (var i = 8; i < 16; i++)
            result[i] = 0;
        return result;
    }

    internal static bool IsAddressInSubnet(IPAddress address, IPAddress subnetNetwork, int prefixBits)
    {
        if (address.AddressFamily != subnetNetwork.AddressFamily)
            return false;

        var addrBytes = MaskBytes(address.GetAddressBytes(), prefixBits);
        var netBytes = MaskBytes(subnetNetwork.GetAddressBytes(), prefixBits);
        return addrBytes.AsSpan().SequenceEqual(netBytes);
    }

    internal static bool CidrsOverlap(string cidrA, string cidrB)
    {
        var partsA = cidrA.Trim().Split('/');
        var partsB = cidrB.Trim().Split('/');
        if (partsA.Length != 2 || partsB.Length != 2)
            return false;
        if (!IPAddress.TryParse(partsA[0], out var ipA) || !IPAddress.TryParse(partsB[0], out var ipB))
            return false;
        if (ipA.AddressFamily != ipB.AddressFamily)
            return false;
        if (!int.TryParse(partsA[1], out var pA) || !int.TryParse(partsB[1], out var pB))
            return false;

        var minPrefix = Math.Min(pA, pB);
        var maskedA = MaskBytes(ipA.GetAddressBytes(), minPrefix);
        var maskedB = MaskBytes(ipB.GetAddressBytes(), minPrefix);
        return maskedA.AsSpan().SequenceEqual(maskedB);
    }

    internal static uint ToUInt32(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    internal static IPAddress FromUInt32(uint value) =>
        new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}
