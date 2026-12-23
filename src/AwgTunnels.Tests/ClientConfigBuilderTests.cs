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

    [Fact]
    public void Build_AmneziaWg31_IncludesRandomTrailersAndContentPaddingButNotDisableCookies()
    {
        var server = new Server
        {
            Slug = "s1",
            Ipv4Address = "1.2.3.4",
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
            RandomTrailers = true,
            DisableCookies = true,
            ContentPaddingAddition = "10-100"
        };
        var node = new IngressNode
        {
            Protocol = TunnelProtocol.AmneziaWg,
            AwgParamsJson = awgParams.ToJson(),
            EndpointFamily = TransportAddressFamily.Ipv4,
            ListenPort = 51853
        };
        var client = new IngressClient
        {
            Name = "phone",
            PrivateKey = "cliPriv=",
            Ipv4Address = "10.210.4.2/32",
            Ipv6Address = "fd42::8004::2/128"
        };

        var conf = ClientConfigBuilder.Build(node, client, server);

        Assert.Contains("RandomTrailers = on", conf);
        Assert.Contains("ContentPaddingAddition = 10-100", conf);
        Assert.DoesNotContain("DisableCookies", conf);
    }

    [Fact]
    public void Build_AmneziaWg31_AppliesClientOverridesAndOmitsJunkWhenJcIsZero()
    {
        var server = new Server
        {
            Slug = "s1",
            Ipv4Address = "1.2.3.4",
            AwgPublicKey = "srvAwgPub="
        };
        var awgParams = new AwgObfuscationParams
        {
            Version = AwgVersion.V3_1,
            Jc = 5,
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
            ContentPaddingAddition = "10-50",
            I1 = AwgObfuscationParams.PresetQuicI1
        };
        var node = new IngressNode
        {
            Protocol = TunnelProtocol.AmneziaWg,
            AwgParamsJson = awgParams.ToJson(),
            EndpointFamily = TransportAddressFamily.Ipv4,
            ListenPort = 51854
        };

        var clientCustom = new IngressClient
        {
            Name = "router",
            PrivateKey = "cliPriv=",
            Ipv4Address = "10.210.5.2/32",
            Ipv6Address = "fd42::8005::2/128",
            AwgClientOverridesJson = new AwgClientOverrides
            {
                Jc = 2,
                Jmin = 60,
                Jmax = 140,
                I1 = AwgObfuscationParams.PresetDnsI1,
                ContentPaddingAddition = "20-80"
            }.ToJson()
        };

        var confCustom = ClientConfigBuilder.Build(node, clientCustom, server);
        Assert.Contains("Jc = 2", confCustom);
        Assert.Contains("Jmin = 60", confCustom);
        Assert.Contains("Jmax = 140", confCustom);
        Assert.Contains($"I1 = {AwgObfuscationParams.PresetDnsI1}", confCustom);
        Assert.DoesNotContain(AwgObfuscationParams.PresetQuicI1, confCustom);
        Assert.Contains("ContentPaddingAddition = 20-80", confCustom);

        var clientNoJunk = new IngressClient
        {
            Name = "clean",
            PrivateKey = "cliPriv=",
            Ipv4Address = "10.210.5.3/32",
            Ipv6Address = "fd42::8005::3/128",
            AwgClientOverridesJson = new AwgClientOverrides
            {
                Jc = 0,
                I1 = null,
                ContentPaddingAddition = null
            }.ToJson()
        };

        var confNoJunk = ClientConfigBuilder.Build(node, clientNoJunk, server);
        Assert.DoesNotContain("Jc = ", confNoJunk);
        Assert.DoesNotContain("Jmin = ", confNoJunk);
        Assert.DoesNotContain("Jmax = ", confNoJunk);
        Assert.DoesNotContain("I1 = ", confNoJunk);
        Assert.DoesNotContain("ContentPaddingAddition = ", confNoJunk);
    }

    [Fact]
    public void Build_IncludesPresharedKeyOnlyWhenSet()
    {
        var server = new Server { Slug = "s1", Ipv4Address = "1.2.3.4", WgPublicKey = "srvWgPub=" };
        var node = new IngressNode { Protocol = TunnelProtocol.WireGuard, EndpointFamily = TransportAddressFamily.Ipv4, ListenPort = 51850 };

        var withoutPsk = new IngressClient { Name = "no-psk", PrivateKey = "cliPriv=", Ipv4Address = "10.210.1.2/32", Ipv6Address = "fd42::2/128" };
        Assert.DoesNotContain("PresharedKey", ClientConfigBuilder.Build(node, withoutPsk, server));

        var psk = WgKeyGenerator.GeneratePresharedKey();
        Assert.True(WgKeyGenerator.IsValidKey32(psk));
        Assert.False(WgKeyGenerator.IsValidKey32("not-a-valid-key"));

        var withPsk = new IngressClient { Name = "with-psk", PrivateKey = "cliPriv=", PresharedKey = psk, Ipv4Address = "10.210.1.3/32", Ipv6Address = "fd42::3/128" };
        Assert.Contains($"PresharedKey = {psk}", ClientConfigBuilder.Build(node, withPsk, server));
    }

    [Fact]
    public void Build_UsesCustomEndpointHostOverServerAddresses()
    {
        var server = new Server { Slug = "mt1", Ipv4Address = "203.0.113.10", Domain = "pub.example.com", WgPublicKey = "srvWgPub=" };
        var client = new IngressClient { Name = "lan-pc", PrivateKey = "cliPriv=", Ipv4Address = "10.210.1.2/32", Ipv6Address = "fd42::2/128" };

        var nodeLanIp = new IngressNode { Protocol = TunnelProtocol.WireGuard, EndpointFamily = TransportAddressFamily.Ipv4, CustomEndpointHost = "192.168.88.1", ListenPort = 51850 };
        Assert.Contains("Endpoint = 192.168.88.1:51850", ClientConfigBuilder.Build(nodeLanIp, client, server));

        var nodeLanDomain = new IngressNode { Protocol = TunnelProtocol.WireGuard, EndpointFamily = TransportAddressFamily.Ipv4, CustomEndpointHost = "router.lan", ListenPort = 51851 };
        Assert.Contains("Endpoint = router.lan:51851", ClientConfigBuilder.Build(nodeLanDomain, client, server));

        var nodeLanV6 = new IngressNode { Protocol = TunnelProtocol.WireGuard, EndpointFamily = TransportAddressFamily.Ipv4, CustomEndpointHost = "fd00:1::1", ListenPort = 51852 };
        Assert.Contains("Endpoint = [fd00:1::1]:51852", ClientConfigBuilder.Build(nodeLanV6, client, server));
    }

    [Theory]
    [InlineData("192.168.88.1", true)]
    [InlineData("203.0.113.5", true)]
    [InlineData("fd00::1", true)]
    [InlineData("router.lan", true)]
    [InlineData("hap.local", true)]
    [InlineData("mikrotik", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("192.168.88.1:51850", false)]
    [InlineData("http://router.lan", false)]
    [InlineData("router lan", false)]
    [InlineData("999.999.999.999", false)]
    [InlineData("fe80::1%eth0", false)]
    [InlineData("-bad.lan", false)]
    public void IsValidHostOrDomain_ValidatesAddressesAndDomains(string input, bool expected)
    {
        Assert.Equal(expected, TunnelOrchestrator.IsValidHostOrDomain(input));
    }
}
