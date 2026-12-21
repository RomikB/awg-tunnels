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
        string ingressIpv6PoolPrefix,
        ISet<int> usedIndices,
        IEnumerable<string>? existingIpv4Subnets = null,
        IEnumerable<string>? existingIpv6Subnets = null)
    {
        var (baseV4, prefixV4) = TunnelAllocator.ParseCidr(ipv4PoolCidr, AddressFamily.InterNetwork);
        if (prefixV4 > 24)
            throw new ArgumentException("Ingress IPv4 pool prefix must be /24 or larger (e.g. 10.210.0.0/16).", nameof(ipv4PoolCidr));

        var (baseV6, prefixV6) = TunnelAllocator.ParseCidr(ingressIpv6PoolPrefix, AddressFamily.InterNetworkV6);
        if (prefixV6 > 56)
            throw new ArgumentException("Ingress IPv6 pool prefix must be /56 or larger (e.g. fdXX:XXXX:XXXX:XX00::/56).", nameof(ingressIpv6PoolPrefix));

        var mask = prefixV4 == 0 ? 0u : ~((1u << (32 - prefixV4)) - 1);
        var baseV4Uint = TunnelAllocator.ToUInt32(baseV4) & mask;
        var totalSubnetsV4 = 1L << (24 - prefixV4);
        var startOffsetV4 = prefixV4 <= 23 ? 1 : 0; // Start at .1.0/24 inside /16../23 pools for readability
        var usableSubnetsV4 = totalSubnetsV4 - startOffsetV4;

        var baseV6Bytes = TunnelAllocator.MaskBytes(baseV6.GetAddressBytes(), prefixV6);
        var totalSubnetsV6 = 1L << (64 - prefixV6);
        var startOffsetV6 = prefixV6 <= 63 ? 1 : 0; // Start at :01::/64 inside /56 or larger pools for readability
        var usableSubnetsV6 = totalSubnetsV6 - startOffsetV6;

        var usedV4List = existingIpv4Subnets?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];
        var usedV6List = existingIpv6Subnets?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];

        var idx = 0;
        while (true)
        {
            if (idx >= usableSubnetsV4)
                throw new InvalidOperationException("Ingress IPv4 subnet pool is exhausted.");
            if (idx >= usableSubnetsV6)
                throw new InvalidOperationException($"Ingress IPv6 subnet pool (/{prefixV6}) is exhausted (max {usableSubnetsV6} /64 subnets).");

            if (usedIndices.Contains(idx))
            {
                idx++;
                continue;
            }

            var netV4 = baseV4Uint + (uint)((idx + startOffsetV4) * 256);
            var ipv4Subnet = $"{TunnelAllocator.FromUInt32(netV4)}/24";

            var netV6Bytes = TunnelAllocator.AddToSubnet64(baseV6Bytes, (ulong)(idx + startOffsetV6));
            var ipv6Subnet = $"{new IPAddress(netV6Bytes)}/64";

            var collidesV4 = usedV4List.Any(u => TunnelAllocator.CidrsOverlap(ipv4Subnet, u));
            var collidesV6 = usedV6List.Any(u => TunnelAllocator.CidrsOverlap(ipv6Subnet, u));
            if (collidesV4 || collidesV6)
            {
                idx++;
                continue;
            }

            var ipv4Gateway = $"{TunnelAllocator.FromUInt32(netV4 + 1)}/24";
            var gwV6Bytes = (byte[])netV6Bytes.Clone();
            gwV6Bytes[15] = 1;
            var ipv6Gateway = $"{new IPAddress(gwV6Bytes)}/64";

            return new IngressSubnetAllocation(idx, ipv4Subnet, ipv4Gateway, ipv6Subnet, ipv6Gateway);
        }
    }

    public static IngressClientAddressAllocation AllocateClientAddresses(
        IngressNode node,
        ISet<int> usedHostIndices)
    {
        var (baseV4, prefixV4) = TunnelAllocator.ParseCidr(node.Ipv4Subnet, AddressFamily.InterNetwork);
        if (prefixV4 != 24)
            throw new ArgumentException($"Ingress node IPv4 subnet must be /24, got '{node.Ipv4Subnet}'.", nameof(node));

        var (baseV6, prefixV6) = TunnelAllocator.ParseCidr(node.Ipv6Subnet, AddressFamily.InterNetworkV6);
        if (prefixV6 != 64)
            throw new ArgumentException($"Ingress node IPv6 subnet must be /64, got '{node.Ipv6Subnet}'.", nameof(node));

        var gwV4Octet = IPAddress.TryParse(node.Ipv4GatewayHost, out var gwV4) && gwV4.AddressFamily == AddressFamily.InterNetwork
            ? gwV4.GetAddressBytes()[3]
            : 1;

        var hostIndex = 2;
        while (hostIndex <= 254 && (usedHostIndices.Contains(hostIndex) || hostIndex == gwV4Octet))
            hostIndex++;

        if (hostIndex > 254)
            throw new InvalidOperationException($"No free client addresses left in '{node.Ipv4Subnet}'.");

        var netV4 = TunnelAllocator.ToUInt32(baseV4) & 0xFFFFFF00u;
        var clientV4 = $"{TunnelAllocator.FromUInt32(netV4 + (uint)hostIndex)}/32";

        var netV6Bytes = TunnelAllocator.MaskBytes(baseV6.GetAddressBytes(), 64);
        netV6Bytes[15] = (byte)hostIndex;
        var clientV6 = $"{new IPAddress(netV6Bytes)}/128";

        return new IngressClientAddressAllocation(hostIndex, clientV4, clientV6);
    }

    public static List<string> ValidateAndNormalizeNodeAddresses(
        string ipv4SubnetRaw,
        string ipv4GatewayRaw,
        string ipv6SubnetRaw,
        string ipv6GatewayRaw,
        IEnumerable<string> otherIpv4Subnets,
        IEnumerable<string> otherIpv6Subnets,
        out string normIpv4Subnet,
        out string normIpv4Gateway,
        out string normIpv6Subnet,
        out string normIpv6Gateway)
    {
        var errors = new List<string>();
        normIpv4Subnet = string.Empty;
        normIpv4Gateway = string.Empty;
        normIpv6Subnet = string.Empty;
        normIpv6Gateway = string.Empty;

        IPAddress? v4Net = null;
        if (!TunnelAllocator.TryParseCidr(ipv4SubnetRaw, AddressFamily.InterNetwork, out var parsedV4Net, out var p4) || p4 != 24)
        {
            errors.Add("IPv4 подсеть узла должна быть корректным CIDR /24 (например, 10.210.1.0/24).");
        }
        else if (TunnelAllocator.HasNonZeroHostBits(parsedV4Net.GetAddressBytes(), 24))
        {
            errors.Add("IPv4 подсеть /24 должна заканчиваться на .0/24 (нулевая хостовая часть).");
        }
        else
        {
            v4Net = parsedV4Net;
            var candidateV4Subnet = $"{parsedV4Net}/24";
            normIpv4Subnet = candidateV4Subnet;
            if (otherIpv4Subnets.Any(u => !string.IsNullOrWhiteSpace(u) && TunnelAllocator.CidrsOverlap(candidateV4Subnet, u)))
                errors.Add($"IPv4 подсеть '{candidateV4Subnet}' пересекается с существующим туннелем или входным узлом.");
        }

        if (!TunnelAllocator.TryParseAddressOrCidr(ipv4GatewayRaw, AddressFamily.InterNetwork, 24, out var parsedV4Gw))
        {
            errors.Add("IPv4 шлюз должен быть адресом или CIDR /24 (например, 10.210.1.1/24).");
        }
        else if (v4Net is not null)
        {
            var lastOctet = parsedV4Gw.GetAddressBytes()[3];
            if (!TunnelAllocator.IsAddressInSubnet(parsedV4Gw, v4Net, 24) || lastOctet is 0 or 255)
                errors.Add($"IPv4 шлюз '{parsedV4Gw}' должен входить в подсеть '{normIpv4Subnet}' (.1–.254).");
            else
                normIpv4Gateway = $"{parsedV4Gw}/24";
        }

        IPAddress? v6Net = null;
        if (!TunnelAllocator.TryParseCidr(ipv6SubnetRaw, AddressFamily.InterNetworkV6, out var parsedV6Net, out var p6) || p6 != 64)
        {
            errors.Add("IPv6 подсеть узла должна быть корректным CIDR /64 (например, fdXX:XXXX:XXXX:XX01::/64).");
        }
        else if (TunnelAllocator.HasNonZeroHostBits(parsedV6Net.GetAddressBytes(), 64))
        {
            errors.Add("IPv6 подсеть /64 должна иметь нулевую хостовую часть (::/64).");
        }
        else
        {
            v6Net = parsedV6Net;
            var candidateV6Subnet = $"{parsedV6Net}/64";
            normIpv6Subnet = candidateV6Subnet;
            if (otherIpv6Subnets.Any(u => !string.IsNullOrWhiteSpace(u) && TunnelAllocator.CidrsOverlap(candidateV6Subnet, u)))
                errors.Add($"IPv6 подсеть '{candidateV6Subnet}' пересекается с существующим туннелем или входным узлом.");
        }

        if (!TunnelAllocator.TryParseAddressOrCidr(ipv6GatewayRaw, AddressFamily.InterNetworkV6, 64, out var parsedV6Gw))
        {
            errors.Add("IPv6 шлюз должен быть адресом или CIDR /64 (например, fdXX:XXXX:XXXX:XX01::1/64).");
        }
        else if (v6Net is not null)
        {
            var isAnycastZero = parsedV6Gw.GetAddressBytes().AsSpan(8).IndexOfAnyExcept((byte)0) < 0;
            if (!TunnelAllocator.IsAddressInSubnet(parsedV6Gw, v6Net, 64) || isAnycastZero)
                errors.Add($"IPv6 шлюз '{parsedV6Gw}' должен входить в подсеть '{normIpv6Subnet}' и не быть нулевым (::).");
            else
                normIpv6Gateway = $"{parsedV6Gw}/64";
        }

        return errors;
    }

    public static List<string> ValidateAndNormalizeClientAddresses(
        IngressNode node,
        string ipv4Raw,
        string ipv6Raw,
        IReadOnlyList<IngressClient> otherClients,
        out int hostIndex,
        out string normIpv4Cidr,
        out string normIpv6Cidr)
    {
        var errors = new List<string>();
        hostIndex = 0;
        normIpv4Cidr = string.Empty;
        normIpv6Cidr = string.Empty;

        if (!TunnelAllocator.TryParseCidr(node.Ipv4Subnet, AddressFamily.InterNetwork, out var nodeV4Net, out var nodeP4) || nodeP4 != 24)
            errors.Add($"У узла некорректная IPv4 подсеть: '{node.Ipv4Subnet}'.");
        if (!TunnelAllocator.TryParseCidr(node.Ipv6Subnet, AddressFamily.InterNetworkV6, out var nodeV6Net, out var nodeP6) || nodeP6 != 64)
            errors.Add($"У узла некорректная IPv6 подсеть: '{node.Ipv6Subnet}'.");

        if (errors.Count > 0)
            return errors;

        IPAddress.TryParse(node.Ipv4GatewayHost, out var nodeV4Gw);
        IPAddress.TryParse(node.Ipv6GatewayHost, out var nodeV6Gw);

        if (!TunnelAllocator.TryParseAddressOrCidr(ipv4Raw, AddressFamily.InterNetwork, 32, out var clientV4))
        {
            errors.Add("IPv4 адрес клиента должен быть корректным адресом или CIDR /32.");
        }
        else
        {
            var lastOctet = clientV4.GetAddressBytes()[3];
            if (!TunnelAllocator.IsAddressInSubnet(clientV4, nodeV4Net, 24) || lastOctet is 0 or 255)
            {
                errors.Add($"IPv4 адрес '{clientV4}' должен входить в подсеть узла '{node.Ipv4Subnet}' (.1–.254).");
            }
            else if (nodeV4Gw is not null && clientV4.Equals(nodeV4Gw))
            {
                errors.Add($"IPv4 адрес '{clientV4}' совпадает со шлюзом узла.");
            }
            else
            {
                var candidateV4 = $"{clientV4}/32";
                var duplicate = otherClients.Any(c =>
                    c.HostIndex == lastOctet ||
                    string.Equals(Tunnel.StripCidr(c.Ipv4Address), clientV4.ToString(), StringComparison.OrdinalIgnoreCase));
                if (duplicate)
                {
                    errors.Add($"IPv4 адрес '{candidateV4}' уже занят другим устройством этого узла.");
                }
                else
                {
                    hostIndex = lastOctet;
                    normIpv4Cidr = candidateV4;
                }
            }
        }

        if (!TunnelAllocator.TryParseAddressOrCidr(ipv6Raw, AddressFamily.InterNetworkV6, 128, out var clientV6))
        {
            errors.Add("IPv6 адрес клиента должен быть корректным адресом или CIDR /128.");
        }
        else
        {
            var isAnycastZero = clientV6.GetAddressBytes().AsSpan(8).IndexOfAnyExcept((byte)0) < 0;
            if (!TunnelAllocator.IsAddressInSubnet(clientV6, nodeV6Net, 64) || isAnycastZero)
            {
                errors.Add($"IPv6 адрес '{clientV6}' должен входить в подсеть узла '{node.Ipv6Subnet}' и не быть нулевым (::).");
            }
            else if (nodeV6Gw is not null && clientV6.Equals(nodeV6Gw))
            {
                errors.Add($"IPv6 адрес '{clientV6}' совпадает со шлюзом узла.");
            }
            else
            {
                var duplicateV6 = otherClients.Any(c =>
                    IPAddress.TryParse(Tunnel.StripCidr(c.Ipv6Address), out var existingV6) &&
                    existingV6.Equals(clientV6));
                if (duplicateV6)
                    errors.Add($"IPv6 адрес '{clientV6}/128' уже занят другим устройством этого узла.");
                else
                    normIpv6Cidr = $"{clientV6}/128";
            }
        }

        return errors;
    }

    public static List<IngressClient> RecalculateClientsForNodeSubnet(
        IngressNode updatedNode,
        IReadOnlyList<IngressClient> clients)
    {
        if (clients.Count == 0)
            return [];

        var (netV4Ip, prefixV4) = TunnelAllocator.ParseCidr(updatedNode.Ipv4Subnet, AddressFamily.InterNetwork);
        if (prefixV4 != 24)
            throw new ArgumentException($"Ingress node IPv4 subnet must be /24, got '{updatedNode.Ipv4Subnet}'.", nameof(updatedNode));

        var (netV6Ip, prefixV6) = TunnelAllocator.ParseCidr(updatedNode.Ipv6Subnet, AddressFamily.InterNetworkV6);
        if (prefixV6 != 64)
            throw new ArgumentException($"Ingress node IPv6 subnet must be /64, got '{updatedNode.Ipv6Subnet}'.", nameof(updatedNode));

        var netV4 = TunnelAllocator.ToUInt32(netV4Ip) & 0xFFFFFF00u;
        var netV6Bytes = TunnelAllocator.MaskBytes(netV6Ip.GetAddressBytes(), 64);

        var gwV4Octet = IPAddress.TryParse(updatedNode.Ipv4GatewayHost, out var gwV4) && gwV4.AddressFamily == AddressFamily.InterNetwork
            ? gwV4.GetAddressBytes()[3]
            : -1;
        IPAddress.TryParse(updatedNode.Ipv6GatewayHost, out var gwV6);

        var usedHosts = new HashSet<int>();
        var usedV6 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<IngressClient>(clients.Count);

        foreach (var original in clients.OrderBy(c => c.HostIndex))
        {
            var clone = original.Clone();

            var hostIdx = clone.HostIndex is >= 1 and <= 254 ? clone.HostIndex : 2;
            if (hostIdx == gwV4Octet || usedHosts.Contains(hostIdx))
            {
                hostIdx = 2;
                while (hostIdx <= 254 && (hostIdx == gwV4Octet || usedHosts.Contains(hostIdx)))
                    hostIdx++;
                if (hostIdx > 254)
                    throw new InvalidOperationException($"В новой подсети '{updatedNode.Ipv4Subnet}' не хватает свободных адресов для всех устройств.");
            }
            usedHosts.Add(hostIdx);

            clone.HostIndex = hostIdx;
            clone.Ipv4Address = $"{TunnelAllocator.FromUInt32(netV4 + (uint)hostIdx)}/32";

            // Preserve the lower 64-bit interface ID from the existing client IPv6 address when possible
            var v6Bytes = (byte[])netV6Bytes.Clone();
            if (IPAddress.TryParse(Tunnel.StripCidr(original.Ipv6Address), out var oldV6) &&
                oldV6.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var oldBytes = oldV6.GetAddressBytes();
                var hasNonZeroIid = oldBytes.AsSpan(8).IndexOfAnyExcept((byte)0) >= 0;
                if (hasNonZeroIid)
                    Array.Copy(oldBytes, 8, v6Bytes, 8, 8);
                else
                    v6Bytes[15] = (byte)hostIdx;
            }
            else
            {
                v6Bytes[15] = (byte)hostIdx;
            }

            var candidateV6 = new IPAddress(v6Bytes);
            if ((gwV6 is not null && candidateV6.Equals(gwV6)) || usedV6.Contains(candidateV6.ToString()))
            {
                var fallbackBytes = (byte[])netV6Bytes.Clone();
                fallbackBytes[15] = (byte)hostIdx;
                candidateV6 = new IPAddress(fallbackBytes);
            }

            usedV6.Add(candidateV6.ToString());
            clone.Ipv6Address = $"{candidateV6}/128";
            result.Add(clone);
        }

        return result;
    }

    public static bool IsValidRemoteEndpoint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var ep = raw.Trim();
        if (ep.Any(char.IsWhiteSpace))
            return false;

        string hostPart;
        string portPart;
        if (ep.StartsWith('['))
        {
            var close = ep.IndexOf("]:", StringComparison.Ordinal);
            if (close < 2)
                return false;
            hostPart = ep[1..close];
            portPart = ep[(close + 2)..];
            if (!IPAddress.TryParse(hostPart, out var ip6) || ip6.AddressFamily != AddressFamily.InterNetworkV6)
                return false;
        }
        else
        {
            var colon = ep.LastIndexOf(':');
            if (colon <= 0 || colon == ep.Length - 1)
                return false;
            hostPart = ep[..colon];
            portPart = ep[(colon + 1)..];
            if (hostPart.Contains(':'))
                return false;
            var isIpv4 = IPAddress.TryParse(hostPart, out var ip4) && ip4.AddressFamily == AddressFamily.InterNetwork;
            var isDomain = !isIpv4 && Uri.CheckHostName(hostPart) == UriHostNameType.Dns;
            if (!isIpv4 && !isDomain)
                return false;
        }

        return int.TryParse(portPart, out var port) && port is >= 1 and <= 65535;
    }

    public static bool IsValidExtraAllowedIps(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var valid = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part.Any(char.IsWhiteSpace))
                return false;
            if (!TunnelAllocator.TryParseCidr(part, AddressFamily.InterNetwork, out _, out _) &&
                !TunnelAllocator.TryParseCidr(part, AddressFamily.InterNetworkV6, out _, out _))
                return false;
            valid.Add(part);
        }

        normalized = string.Join(",", valid);
        return true;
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
}
