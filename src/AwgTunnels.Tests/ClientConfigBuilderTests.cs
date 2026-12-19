using System.Text.Json;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class ClientConfigBuilderTests
{
    [Fact]
    public void Build_WireGuardDualStackIpv6Endpoint_FormatsCorrectly()
    {
        var server = new Server
        {
            Slug = "s1",
            Ipv6Address = "2001:db8::1",
            WgPublicKey = "srvWgPub="
        };
        var node = new IngressNode
        {
            Protocol = TunnelProtocol.WireGuard,
            EndpointFamily = TransportAddressFamily.Ipv6,
            ListenPort = 51850,
            DnsV4 = "1.1.1.1",
            DnsV6 = "2606:4700:4700::1111",
            Mtu = 1380
        };
        var client = new IngressClient
        {
            Name = "phone",
            PrivateKey = "cliPriv=",
            Ipv4Address = "10.210.1.2/32",
            Ipv6Address = "fd42::8001::2/128"
        };

        var conf = ClientConfigBuilder.Build(node, client, server);

        Assert.Contains("PrivateKey = cliPriv=", conf);
        Assert.Contains("Address = 10.210.1.2/32, fd42::8001::2/128", conf);
        Assert.Contains("DNS = 1.1.1.1, 2606:4700:4700::1111", conf);
        Assert.Contains("MTU = 1380", conf);
        Assert.Contains("PublicKey = srvWgPub=", conf);
        Assert.Contains("AllowedIPs = 0.0.0.0/0, ::/0", conf);
        Assert.Contains("Endpoint = [2001:db8::1]:51850", conf);
        Assert.Contains("PersistentKeepalive = 25", conf);
    }

    [Fact]
    public void Build_AmneziaWg_IncludesObfuscationParamsAndAwgKey()
    {
        var server = new Server
        {
            Slug = "s1",
            Domain = "vpn.example.com",
            AwgPublicKey = "srvAwgPub="
        };
        var awgParams = new AwgObfuscationParams
        {
            Jc = 4,
            Jmin = 40,
            Jmax = 70,
            S1 = 15,
            S2 = 25,
            H1 = 101,
            H2 = 102,
            H3 = 103,
            H4 = 104
        };
        var node = new IngressNode
        {
            Protocol = TunnelProtocol.AmneziaWg,
            AwgParamsJson = JsonSerializer.Serialize(awgParams),
            EndpointFamily = TransportAddressFamily.Domain,
            ListenPort = 51851,
            DnsV4 = "1.1.1.1",
            DnsV6 = "2606:4700:4700::1111"
        };
        var client = new IngressClient
        {
            Name = "laptop",
            PrivateKey = "cliPriv=",
            Ipv4Address = "10.210.2.2/32",
            Ipv6Address = "fd42::8002::2/128"
        };

        var conf = ClientConfigBuilder.Build(node, client, server);

        Assert.Contains("Jc = 4", conf);
        Assert.Contains("Jmin = 40", conf);
        Assert.Contains("Jmax = 70", conf);
        Assert.Contains("S1 = 15", conf);
        Assert.Contains("S2 = 25", conf);
        Assert.Contains("H1 = 101", conf);
        Assert.Contains("H4 = 104", conf);
        Assert.Contains("PublicKey = srvAwgPub=", conf);
        Assert.Contains("Endpoint = vpn.example.com:51851", conf);
    }
}
