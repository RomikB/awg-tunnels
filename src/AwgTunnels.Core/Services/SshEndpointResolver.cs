using System.Net;
using System.Net.Sockets;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static class SshEndpointResolver
{
    public static List<string> GetOrderedHostCandidates(Server server)
    {
        if (!string.IsNullOrWhiteSpace(server.SshHost))
            return [server.SshHost.Trim()];

        var list = new List<string>(3);
        AddIfUnique(list, server.Ipv4Address);
        AddIfUnique(list, server.Domain);
        AddIfUnique(list, server.Ipv6Address);
        return list;
    }

    public static List<IPAddress> OrderAddresses(IEnumerable<IPAddress> addresses)
    {
        var seen = new HashSet<IPAddress>();
        var v4 = new List<IPAddress>();
        var v6 = new List<IPAddress>();

        foreach (var addr in addresses)
        {
            if (!seen.Add(addr))
                continue;

            if (addr.AddressFamily == AddressFamily.InterNetwork)
                v4.Add(addr);
            else if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                v6.Add(addr);
        }

        v4.AddRange(v6);
        return v4;
    }

    public static async Task<List<IPAddress>> ResolveCandidateIpsAsync(Server server, CancellationToken ct = default)
    {
        var hostCandidates = GetOrderedHostCandidates(server);
        if (hostCandidates.Count == 0)
            throw new InvalidOperationException("No SSH host, domain, or IP address configured.");

        var result = new List<IPAddress>();
        var seen = new HashSet<IPAddress>();
        Exception? lastDnsError = null;

        foreach (var entry in hostCandidates)
        {
            if (IPAddress.TryParse(entry, out var literal))
            {
                if (seen.Add(literal))
                    result.Add(literal);
                continue;
            }

            try
            {
                var resolved = await Dns.GetHostAddressesAsync(entry, ct);
                foreach (var ip in OrderAddresses(resolved))
                {
                    if (seen.Add(ip))
                        result.Add(ip);
                }
            }
            catch (SocketException ex)
            {
                lastDnsError = ex;
            }
        }

        if (result.Count == 0)
        {
            var hosts = string.Join(", ", hostCandidates);
            throw lastDnsError is not null
                ? new InvalidOperationException($"Failed to resolve SSH host(s) ({hosts}): {lastDnsError.Message}", lastDnsError)
                : new InvalidOperationException($"No IP addresses resolved for SSH host(s): {hosts}");
        }

        return result;
    }

    private static void AddIfUnique(List<string> list, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var trimmed = value.Trim();
        if (!list.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            list.Add(trimmed);
    }
}
