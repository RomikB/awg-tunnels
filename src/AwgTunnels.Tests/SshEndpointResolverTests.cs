using System.Net;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class SshEndpointResolverTests
{
    [Fact]
    public void GetOrderedHostCandidates_ExplicitSshHost_WinsAlone()
    {
        var server = new Server
        {
            Slug = "de1",
            Name = "DE",
            SshHost = "mgmt.example.com",
            Domain = "de1.example.com",
            Ipv4Address = "203.0.113.10",
            Ipv6Address = "2001:db8::1"
        };

        var candidates = SshEndpointResolver.GetOrderedHostCandidates(server);
        Assert.Equal(["mgmt.example.com"], candidates);
    }

    [Fact]
    public void GetOrderedHostCandidates_NoOverride_OrdersIpv4DomainIpv6WithoutDuplicates()
    {
        var server = new Server
        {
            Slug = "spb",
            Name = "SPB",
            Domain = "spb.example.com",
            Ipv4Address = "198.51.100.5",
            Ipv6Address = "2001:db8::5"
        };

        var candidates = SshEndpointResolver.GetOrderedHostCandidates(server);
        Assert.Equal(["198.51.100.5", "spb.example.com", "2001:db8::5"], candidates);
    }

    [Fact]
    public void OrderAddresses_PutsIpv4BeforeIpv6AndDeduplicates()
    {
        var v6 = IPAddress.Parse("2001:db8::1");
        var v4 = IPAddress.Parse("192.0.2.1");

        var ordered = SshEndpointResolver.OrderAddresses([v6, v4, v6, v4]);
        Assert.Equal([v4, v6], ordered);
    }

    [Fact]
    public async Task ResolveCandidateIpsAsync_LiteralIpv4AndIpv6_ReturnsOrderedList()
    {
        var server = new Server
        {
            Slug = "nl1",
            Name = "NL",
            Ipv4Address = "203.0.113.20",
            Ipv6Address = "2001:db8::20"
        };

        var ips = await SshEndpointResolver.ResolveCandidateIpsAsync(server);
        Assert.Equal([IPAddress.Parse("203.0.113.20"), IPAddress.Parse("2001:db8::20")], ips);
    }
}
