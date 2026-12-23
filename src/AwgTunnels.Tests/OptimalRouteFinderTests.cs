using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class OptimalRouteFinderTests
{
    private static Tunnel MakeTunnel(
        Guid a,
        Guid b,
        double? v4 = null,
        double? v6 = null,
        int subnetIndex = 0,
        bool isTransit = false) => new()
    {
        Id = Guid.NewGuid(),
        ServerAId = a,
        ServerBId = b,
        LastPingV4Ms = v4,
        LastPingV6Ms = v6,
        SubnetIndex = subnetIndex,
        IsTransit = isTransit
    };

    [Fact]
    public void ComputeAveragePingMs_HandlesBothSingleAndMissing()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        Assert.Equal(20.0, OptimalRouteFinder.ComputeAveragePingMs(MakeTunnel(a, b, 15.0, 25.0)));
        Assert.Equal(12.5, OptimalRouteFinder.ComputeAveragePingMs(MakeTunnel(a, b, 12.5, null)));
        Assert.Equal(30.0, OptimalRouteFinder.ComputeAveragePingMs(MakeTunnel(a, b, null, 30.0)));
        Assert.Null(OptimalRouteFinder.ComputeAveragePingMs(MakeTunnel(a, b, null, null)));
    }

    [Fact]
    public void FindTopRoutes_ReturnsSameEndpointsFlag()
    {
        var a = Guid.NewGuid();
        var res = OptimalRouteFinder.FindTopRoutes([], a, a);

        Assert.True(res.SameEndpoints);
        Assert.Empty(res.Routes);
    }

    [Fact]
    public void FindTopRoutes_SelectsSingleBestParallelTunnelByAveragePing()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        var slow = MakeTunnel(a, b, 30, 40, subnetIndex: 0);       // avg 35
        var best = MakeTunnel(a, b, 10, 14, subnetIndex: 1);       // avg 12
        var singleV6 = MakeTunnel(a, b, null, 15, subnetIndex: 2); // avg 15
        var noPing = MakeTunnel(a, b, null, null, subnetIndex: 3); // ignored

        var res = OptimalRouteFinder.FindTopRoutes([slow, best, singleV6, noPing], a, b, maxRoutes: 3);

        Assert.False(res.SameEndpoints);
        Assert.Equal(1, res.IgnoredTunnelsWithoutPing);
        Assert.Single(res.Routes);
        Assert.Single(res.Routes[0].Hops);
        Assert.Equal(best.Id, res.Routes[0].Hops[0].TunnelId);
        Assert.Equal(12.0, res.Routes[0].TotalPingMs);
    }

    [Fact]
    public void FindTopRoutes_ReturnsUpToFourLooplessPathsSortedByTotalPing()
    {
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        var s3 = Guid.NewGuid();
        var s4 = Guid.NewGuid();
        var s5 = Guid.NewGuid();

        // Direct path: s1 -> s5 (50ms)
        var tDirect = MakeTunnel(s1, s5, 48, 52, subnetIndex: 0, isTransit: false);
        // Via s2: s1 -> s2 (10) -> s5 (15) = 25ms
        var t12 = MakeTunnel(s1, s2, 10, 10, subnetIndex: 1, isTransit: false);
        var t25 = MakeTunnel(s2, s5, 14, 16, subnetIndex: 2, isTransit: true);
        // Via s3: s1 -> s3 (20) -> s5 (20) = 40ms
        var t13 = MakeTunnel(s1, s3, 20, 20, subnetIndex: 3);
        var t35 = MakeTunnel(s3, s5, 20, 20, subnetIndex: 4);
        // Via s4: s1 -> s4 (30) -> s5 (35) = 65ms
        var t14 = MakeTunnel(s1, s4, 30, 30, subnetIndex: 5);
        var t45 = MakeTunnel(s4, s5, 35, 35, subnetIndex: 6);
        // Cross link: s2 -> s3 (100) — 5th path (130ms), should not be returned
        var t23 = MakeTunnel(s2, s3, 100, 100, subnetIndex: 7);

        var res = OptimalRouteFinder.FindTopRoutes(
            [tDirect, t12, t25, t13, t35, t14, t45, t23],
            s1,
            s5);

        Assert.Equal(4, res.Routes.Count);
        Assert.Equal(25.0, res.Routes[0].TotalPingMs);
        Assert.Equal([t12.Id, t25.Id], res.Routes[0].Hops.Select(h => h.TunnelId).ToArray());

        Assert.Equal(40.0, res.Routes[1].TotalPingMs);
        Assert.Equal([t13.Id, t35.Id], res.Routes[1].Hops.Select(h => h.TunnelId).ToArray());

        Assert.Equal(50.0, res.Routes[2].TotalPingMs);
        Assert.Equal([tDirect.Id], res.Routes[2].Hops.Select(h => h.TunnelId).ToArray());

        Assert.Equal(65.0, res.Routes[3].TotalPingMs);
        Assert.Equal([t14.Id, t45.Id], res.Routes[3].Hops.Select(h => h.TunnelId).ToArray());
    }

    [Fact]
    public void FindTopRoutes_ExcludesTunnelsWithoutPingAndReturnsAvailableCount()
    {
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        var s3 = Guid.NewGuid();

        var t12 = MakeTunnel(s1, s2, 10, null);      // has only v4 ping -> valid (10ms)
        var t23NoPing = MakeTunnel(s2, s3, null, null); // no ping -> ignored
        var t13 = MakeTunnel(s1, s3, 25, 35);        // valid (30ms)

        var res = OptimalRouteFinder.FindTopRoutes([t12, t23NoPing, t13], s1, s3, maxRoutes: 3);

        Assert.Equal(1, res.IgnoredTunnelsWithoutPing);
        Assert.Single(res.Routes);
        Assert.Equal(30.0, res.Routes[0].TotalPingMs);
        Assert.Equal(t13.Id, res.Routes[0].Hops[0].TunnelId);
    }

    [Fact]
    public void FindTopRoutes_RespectsReverseDirectionOfTunnelsAndAvoidsCycles()
    {
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        var s3 = Guid.NewGuid();

        // Oriented backwards relative to s1 -> s3
        var t32 = MakeTunnel(s3, s2, 5, 5);
        var t21 = MakeTunnel(s2, s1, 7, 7);

        var res = OptimalRouteFinder.FindTopRoutes([t32, t21], s1, s3, maxRoutes: 3);

        Assert.Single(res.Routes);
        Assert.Equal(12.0, res.Routes[0].TotalPingMs);
        Assert.Equal(s1, res.Routes[0].Hops[0].FromServerId);
        Assert.Equal(s2, res.Routes[0].Hops[0].ToServerId);
        Assert.Equal(s2, res.Routes[0].Hops[1].FromServerId);
        Assert.Equal(s3, res.Routes[0].Hops[1].ToServerId);
    }

    [Fact]
    public void FindTopRoutes_ReturnsEmptyWhenUnreachable()
    {
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        var s3 = Guid.NewGuid();
        var s4 = Guid.NewGuid();

        var t12 = MakeTunnel(s1, s2, 10, 10);
        var t34 = MakeTunnel(s3, s4, 15, 15);

        var res = OptimalRouteFinder.FindTopRoutes([t12, t34], s1, s4, maxRoutes: 3);

        Assert.False(res.SameEndpoints);
        Assert.Empty(res.Routes);
    }
}
