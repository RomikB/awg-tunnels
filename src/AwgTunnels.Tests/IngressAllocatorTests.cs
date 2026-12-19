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
    public void AllocateDualStackSubnet_UsesNonOverlappingIngressRanges()
    {
        var s0 = IngressAllocator.AllocateDualStackSubnet("10.210.0.0/16", "fd42:1122:3344::/48", new HashSet<int>());
        Assert.Equal(0, s0.SubnetIndex);
        Assert.Equal("10.210.1.0/24", s0.Ipv4Subnet);
        Assert.Equal("10.210.1.1/24", s0.Ipv4Gateway);
        Assert.Equal("fd42:1122:3344:8001::/64", s0.Ipv6Subnet);
        Assert.Equal("fd42:1122:3344:8001::1/64", s0.Ipv6Gateway);

        var s1 = IngressAllocator.AllocateDualStackSubnet("10.210.0.0/16", "fd42:1122:3344::/48", new HashSet<int> { 0 });
        Assert.Equal(1, s1.SubnetIndex);
        Assert.Equal("10.210.2.0/24", s1.Ipv4Subnet);
        Assert.Equal("fd42:1122:3344:8002::/64", s1.Ipv6Subnet);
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
