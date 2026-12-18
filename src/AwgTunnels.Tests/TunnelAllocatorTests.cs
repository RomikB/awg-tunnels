using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class TunnelAllocatorTests
{
    [Fact]
    public void GenerateInterfaceNames_WireGuardIpv4AToB_MatchesConvention()
    {
        var (a, b) = TunnelAllocator.GenerateInterfaceNames(
            TunnelProtocol.WireGuard,
            "de1",
            "nl1",
            TransportAddressFamily.Ipv4,
            TunnelDirection.AToB);

        Assert.Equal("wg-nl1-4o1", a);
        Assert.Equal("wg-de1-4i1", b);
        Assert.True(a.Length <= TunnelAllocator.MaxLinuxInterfaceLength);
        Assert.True(b.Length <= TunnelAllocator.MaxLinuxInterfaceLength);
    }

    [Fact]
    public void GenerateInterfaceNames_WireGuardDomainAToB_UsesDSuffix()
    {
        var (a, b) = TunnelAllocator.GenerateInterfaceNames(
            TunnelProtocol.WireGuard,
            "de1",
            "nl1",
            TransportAddressFamily.Domain,
            TunnelDirection.AToB);

        Assert.Equal("wg-nl1-do1", a);
        Assert.Equal("wg-de1-di1", b);
        Assert.True(a.Length <= TunnelAllocator.MaxLinuxInterfaceLength);
        Assert.True(b.Length <= TunnelAllocator.MaxLinuxInterfaceLength);
    }

    [Fact]
    public void GenerateInterfaceNames_DuplicateExists_IncrementsIndex()
    {
        var existingA = new HashSet<string> { "wg-nl1-4o1" };
        var existingB = new HashSet<string> { "wg-de1-4i1" };

        var (a, b) = TunnelAllocator.GenerateInterfaceNames(
            TunnelProtocol.WireGuard,
            "de1",
            "nl1",
            TransportAddressFamily.Ipv4,
            TunnelDirection.AToB,
            existingA,
            existingB);

        Assert.Equal("wg-nl1-4o2", a);
        Assert.Equal("wg-de1-4i2", b);
    }

    [Fact]
    public void GenerateInterfaceNames_AmneziaLongSlug_StaysWithin15Chars()
    {
        var (a, b) = TunnelAllocator.GenerateInterfaceNames(
            TunnelProtocol.AmneziaWg,
            "s0105",
            "s0299",
            TransportAddressFamily.Ipv6,
            TunnelDirection.Bidirectional,
            new HashSet<string> { "awg-s0299-6b1" });

        Assert.True(a.Length <= 15, $"a='{a}' len={a.Length}");
        Assert.True(b.Length <= 15, $"b='{b}' len={b.Length}");
        Assert.EndsWith("6b2", a);
        Assert.EndsWith("6b2", b);
    }

    [Fact]
    public void AllocateDualStackSubnets_ZeroAndHighIndex_ComputesCorrectCidrs()
    {
        var first = TunnelAllocator.AllocateDualStackSubnets(
            "10.200.0.0/16",
            "fd42:1a2b:3c4d::/48",
            new HashSet<int>());

        Assert.Equal(0, first.SubnetIndex);
        Assert.Equal("10.200.0.0/30", first.Ipv4Subnet);
        Assert.Equal("10.200.0.1/30", first.Ipv4A);
        Assert.Equal("10.200.0.2/30", first.Ipv4B);
        Assert.Equal("fd42:1a2b:3c4d:1::/126", first.Ipv6Subnet);
        Assert.Equal("fd42:1a2b:3c4d:1::1/126", first.Ipv6A);
        Assert.Equal("fd42:1a2b:3c4d:1::2/126", first.Ipv6B);

        var used = new HashSet<int>(Enumerable.Range(0, 305));
        var high = TunnelAllocator.AllocateDualStackSubnets(
            "10.200.0.0/16",
            "fd42:1a2b:3c4d::/48",
            used);

        Assert.Equal(305, high.SubnetIndex);
        // 305 * 4 = 1220 -> 4*256 + 196 -> 10.200.4.196/30
        Assert.Equal("10.200.4.196/30", high.Ipv4Subnet);
        Assert.Equal("10.200.4.197/30", high.Ipv4A);
        Assert.Equal("10.200.4.198/30", high.Ipv4B);
        // 305 + 1 = 306 = 0x132
        Assert.Equal("fd42:1a2b:3c4d:132::/126", high.Ipv6Subnet);
        Assert.Equal("fd42:1a2b:3c4d:132::1/126", high.Ipv6A);
        Assert.Equal("fd42:1a2b:3c4d:132::2/126", high.Ipv6B);
    }

    [Fact]
    public void AllocatePort_ReturnsLowestFreePort()
    {
        var port = TunnelAllocator.AllocatePort(51820, 51825, new HashSet<int> { 51820, 51821, 51823 });
        Assert.Equal(51822, port);
    }

    [Fact]
    public void AllocateRandomPort_AvoidsUsedAndExcludedPorts()
    {
        var used = new HashSet<int> { 51820, 51822 };
        var port = TunnelAllocator.AllocateRandomPort(51820, 51823, used, excludePort: 51821);
        Assert.Equal(51823, port);

        Assert.Throws<InvalidOperationException>(() =>
            TunnelAllocator.AllocateRandomPort(51820, 51821, new HashSet<int> { 51820, 51821 }));
    }
}
