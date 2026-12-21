using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class IngressAllocatorTests
{
    [Fact]
    public void GenerateInterfaceName_SupportsWgAndAwgAndSkipsUsed()
    {
        Assert.Equal("wg-in-1", IngressAllocator.GenerateInterfaceName(TunnelProtocol.WireGuard));
        Assert.Equal("awg-in-1", IngressAllocator.GenerateInterfaceName(TunnelProtocol.AmneziaWg));

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wg-in-1", "wg-in-2" };
        Assert.Equal("wg-in-3", IngressAllocator.GenerateInterfaceName(TunnelProtocol.WireGuard, used));
    }

    [Fact]
    public void AllocateDualStackSubnet_UsesDedicatedSlash56PoolAndSkipsOccupiedCidrs()
    {
        var s0 = IngressAllocator.AllocateDualStackSubnet("10.210.0.0/16", "fd42:1122:3344:5500::/56", new HashSet<int>());
        Assert.Equal(0, s0.SubnetIndex);
        Assert.Equal("10.210.1.0/24", s0.Ipv4Subnet);
        Assert.Equal("10.210.1.1/24", s0.Ipv4Gateway);
        Assert.Equal("fd42:1122:3344:5501::/64", s0.Ipv6Subnet);
        Assert.Equal("fd42:1122:3344:5501::1/64", s0.Ipv6Gateway);

        var s1 = IngressAllocator.AllocateDualStackSubnet(
            "10.210.0.0/16",
            "fd42:1122:3344:5500::/56",
            new HashSet<int>(),
            existingIpv6Subnets: ["fd42:1122:3344:5501::/64"]);
        Assert.Equal(1, s1.SubnetIndex);
        Assert.Equal("10.210.2.0/24", s1.Ipv4Subnet);
        Assert.Equal("fd42:1122:3344:5502::/64", s1.Ipv6Subnet);
    }

    [Fact]
    public void ValidateNodeAndClientAddresses_ValidatesOverlapsAndAllowsCustomIpv6Iid()
    {
        var nodeErrors = IngressAllocator.ValidateAndNormalizeNodeAddresses(
            "10.210.10.0/24",
            "10.210.10.1",
            "fd42:1122:3344:550a::/64",
            "fd42:1122:3344:550a::1",
            ["10.210.1.0/24"],
            ["fd42:1122:3344:5501::/64"],
            out var normV4Sub,
            out var normV4Gw,
            out var normV6Sub,
            out var normV6Gw);

        Assert.Empty(nodeErrors);
        Assert.Equal("10.210.10.0/24", normV4Sub);
        Assert.Equal("10.210.10.1/24", normV4Gw);
        Assert.Equal("fd42:1122:3344:550a::/64", normV6Sub);
        Assert.Equal("fd42:1122:3344:550a::1/64", normV6Gw);

        var overlapErrors = IngressAllocator.ValidateAndNormalizeNodeAddresses(
            "10.210.1.0/24",
            "10.210.1.1/24",
            "fd42:1122:3344:5501::/64",
            "fd42:1122:3344:5501::1/64",
            ["10.210.1.0/24"],
            ["fd42:1122:3344:5501::/64"],
            out _, out _, out _, out _);
        Assert.Equal(2, overlapErrors.Count);

        var node = new IngressNode
        {
            Ipv4Subnet = normV4Sub,
            Ipv4Gateway = normV4Gw,
            Ipv6Subnet = normV6Sub,
            Ipv6Gateway = normV6Gw
        };
        var other = new List<IngressClient>
        {
            new() { HostIndex = 2, Ipv4Address = "10.210.10.2/32", Ipv6Address = "fd42:1122:3344:550a::2/128" }
        };

        // Custom IPv6 interface ID independent of IPv4 host octet
        var clientErrors = IngressAllocator.ValidateAndNormalizeClientAddresses(
            node,
            "10.210.10.50",
            "fd42:1122:3344:550a::cafe",
            other,
            out var hostIdx,
            out var cV4,
            out var cV6);
        Assert.Empty(clientErrors);
        Assert.Equal(50, hostIdx);
        Assert.Equal("10.210.10.50/32", cV4);
        Assert.Equal("fd42:1122:3344:550a::cafe/128", cV6);

        // Duplicate IPv6 rejected even with unique IPv4
        var dupV6Errors = IngressAllocator.ValidateAndNormalizeClientAddresses(
            node,
            "10.210.10.51/32",
            "fd42:1122:3344:550a::2/128",
            other,
            out _, out _, out _);
        Assert.Contains(dupV6Errors, e => e.Contains("IPv6"));
    }

    [Fact]
    public void RecalculateClientsForNodeSubnet_PreservesIidAndAvoidsNewGateway()
    {
        var updatedNode = new IngressNode
        {
            Ipv4Subnet = "10.210.50.0/24",
            Ipv4Gateway = "10.210.50.2/24",
            Ipv6Subnet = "fd42:9999:8888:7705::/64",
            Ipv6Gateway = "fd42:9999:8888:7705::1/64"
        };
        var clients = new List<IngressClient>
        {
            new() { HostIndex = 2, Ipv4Address = "10.210.1.2/32", Ipv6Address = "fd42:1122:3344:5501::cafe/128" },
            new() { HostIndex = 5, Ipv4Address = "10.210.1.5/32", Ipv6Address = "fd42:1122:3344:5501::5/128" }
        };

        var recalc = IngressAllocator.RecalculateClientsForNodeSubnet(updatedNode, clients);
        Assert.Equal(2, recalc.Count);
        // Host 2 collided with new gateway .2, so it shifted to .3; IPv6 ::cafe did not collide so IID is preserved
        Assert.Equal(3, recalc[0].HostIndex);
        Assert.Equal("10.210.50.3/32", recalc[0].Ipv4Address);
        Assert.Equal("fd42:9999:8888:7705::cafe/128", recalc[0].Ipv6Address);

        Assert.Equal(5, recalc[1].HostIndex);
        Assert.Equal("10.210.50.5/32", recalc[1].Ipv4Address);
        Assert.Equal("fd42:9999:8888:7705::5/128", recalc[1].Ipv6Address);
    }

    [Fact]
    public void AllocateClientAddresses_AllocatesSequentialHostAddresses()
    {
        var node = new IngressNode
        {
            Ipv4Subnet = "10.210.1.0/24",
            Ipv6Subnet = "fd42:1122:3344:8001::/64"
        };

        var c1 = IngressAllocator.AllocateClientAddresses(node, new HashSet<int>());
        Assert.Equal(2, c1.HostIndex);
        Assert.Equal("10.210.1.2/32", c1.Ipv4Cidr);
        Assert.Equal("fd42:1122:3344:8001::2/128", c1.Ipv6Cidr);

        var c2 = IngressAllocator.AllocateClientAddresses(node, new HashSet<int> { 2, 3 });
        Assert.Equal(4, c2.HostIndex);
        Assert.Equal("10.210.1.4/32", c2.Ipv4Cidr);
        Assert.Equal("fd42:1122:3344:8001::4/128", c2.Ipv6Cidr);
    }

    [Fact]
    public void GetUsedPortsOnServer_CombinesTunnelsAndIngressNodes()
    {
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();

        var tunnels = new List<Tunnel>
        {
            new() { ServerAId = s1, ServerBId = s2, Direction = TunnelDirection.AToB, ListenPort = 51820 }, // listens on s2
            new() { ServerAId = s1, ServerBId = s2, Direction = TunnelDirection.BToA, ListenPort = 51821 }, // listens on s1
            new() { ServerAId = s1, ServerBId = s2, Direction = TunnelDirection.Bidirectional, ListenPort = 51822 }
        };
        var ingress = new List<IngressNode>
        {
            new() { ServerId = s1, ListenPort = 51850 },
            new() { ServerId = s2, ListenPort = 51860 }
        };

        var usedS1 = IngressAllocator.GetUsedPortsOnServer(s1, tunnels, ingress);
        Assert.Equal(new HashSet<int> { 51821, 51822, 51850 }, usedS1);
    }
}
