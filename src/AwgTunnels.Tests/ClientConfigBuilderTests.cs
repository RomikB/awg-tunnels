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
    public void Build_AmneziaWg31_IncludesHeaderProtectionKeyS3S4AndI1()
    {
        var server = new Server
        {
            Slug = "s1",
            Domain = "vpn.example.com",
            AwgPublicKey = "srvAwgPub="
        };
        var awgParams = new AwgObfuscationParams
        {
            Version = AwgVersion.V3_1,
            Jc = 4,
            Jmin = 40,
            Jmax = 180,
            S1 = 20,
            S2 = 30,
            S3 = 18,
            S4 = 14,
            H1 = "1",
            H2 = "2",
            H3 = "3",
            H4 = "4",
            HeaderProtectionKey = AwgObfuscationParams.GenerateHeaderProtectionKey(),
            I1 = AwgObfuscationParams.PresetQuicI1
        };
        var node = new IngressNode
        {
            Protocol = TunnelProtocol.AmneziaWg,
            AwgParamsJson = awgParams.ToJson(),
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
        Assert.Contains("S1 = 20", conf);
        Assert.Contains("S3 = 18", conf);
        Assert.Contains("S4 = 14", conf);
        Assert.Contains("H1 = 1", conf);
        Assert.Contains("H4 = 4", conf);
        Assert.Contains($"HeaderProtectionKey = {awgParams.HeaderProtectionKey}", conf);
        Assert.Contains($"I1 = {AwgObfuscationParams.PresetQuicI1}", conf);
        Assert.Contains("PublicKey = srvAwgPub=", conf);
        Assert.Contains("Endpoint = vpn.example.com:51851", conf);
    }

    [Fact]
    public void Build_AmneziaWg20_IncludesHeaderRangesWithoutHeaderProtectionKey()
    {
        var server = new Server
        {
            Slug = "s1",
            Ipv4Address = "1.2.3.4",
            AwgPublicKey = "srvAwgPub="
        };
        var awgParams = new AwgObfuscationParams
        {
            Version = AwgVersion.V2_0,
            Jc = 5,
            Jmin = 40,
            Jmax = 200,
            S1 = 25,
            S2 = 35,
            S3 = 20,
            S4 = 16,
            H1 = "100000-200000",
            H2 = "300000-400000",
            H3 = "500000-600000",
            H4 = "700000-800000"
        };
        var node = new IngressNode
        {
            Protocol = TunnelProtocol.AmneziaWg,
            AwgParamsJson = awgParams.ToJson(),
            EndpointFamily = TransportAddressFamily.Ipv4,
            ListenPort = 51852,
            DnsV4 = "1.1.1.1",
            DnsV6 = "2606:4700:4700::1111"
        };
        var client = new IngressClient
        {
            Name = "tablet",
            PrivateKey = "cliPriv=",
            Ipv4Address = "10.210.3.2/32",
            Ipv6Address = "fd42::8003::2/128"
        };

        var conf = ClientConfigBuilder.Build(node, client, server);

        Assert.Contains("S3 = 20", conf);
        Assert.Contains("S4 = 16", conf);
        Assert.Contains("H1 = 100000-200000", conf);
        Assert.Contains("H4 = 700000-800000", conf);
        Assert.DoesNotContain("HeaderProtectionKey", conf);
    }
}
