using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class RoutingPlannerTests
{
    [Fact]
    public void BuildServerPlans_ZeroHopDirectExit_ConfiguresReturnAndExitOnSameServer()
    {
        var s1 = new Server { Id = Guid.NewGuid(), Slug = "s1" };
        var in1 = new IngressNode
        {
            Id = Guid.NewGuid(),
            ServerId = s1.Id,
            InterfaceName = "wg-in-1",
            Ipv4Subnet = "10.210.1.0/24",
            Ipv6Subnet = "fd42:0:0:8001::/64",
            IsEnabled = true
        };
        var chain = new RouteChain
        {
            Id = Guid.NewGuid(),
            IngressNodeId = in1.Id,
            Name = "Direct S1",
            ExitIpv6Enabled = true,
            IsEnabled = true
        };

        var plans = RoutingPlanner.BuildServerPlans([s1], [], [in1], [chain]);
        var p1 = plans[s1.Id];

        Assert.Equal(2, p1.ReturnRoutes.Count);
        Assert.Empty(p1.ForwardRoutes);
        Assert.Equal(2, p1.ExitRules.Count);
        Assert.Empty(p1.RequiredTransitTunnelIds);

        var manifest = p1.ToManifest();
        Assert.Contains("RETURN 10.210.1.0/24 wg-in-1", manifest);
        Assert.Contains("RETURN fd42:0:0:8001::/64 wg-in-1", manifest);
        Assert.Contains("EXIT 10.210.1.0/24 auto", manifest);
        Assert.Contains("EXIT fd42:0:0:8001::/64 auto", manifest);
        Assert.Contains("MSS on", manifest);
    }

    [Fact]
    public void BuildServerPlans_BranchingViaSharedTunnel_RoutesCorrectlyToS3AndS4()
    {
        // S1(wg-in-1, wg-in-2) --T12--> S2 --T23--> S3 (Exit for wg-in-1)
        //                                 \--T24--> S4 (Exit for wg-in-2)
        var s1 = new Server { Id = Guid.NewGuid(), Slug = "s1" };
        var s2 = new Server { Id = Guid.NewGuid(), Slug = "s2" };
        var s3 = new Server { Id = Guid.NewGuid(), Slug = "s3" };
        var s4 = new Server { Id = Guid.NewGuid(), Slug = "s4" };

        var t12 = new Tunnel { Id = Guid.NewGuid(), ServerAId = s1.Id, ServerBId = s2.Id, InterfaceA = "wg-s2-4o1", InterfaceB = "wg-s1-4i1" };
        var t23 = new Tunnel { Id = Guid.NewGuid(), ServerAId = s2.Id, ServerBId = s3.Id, InterfaceA = "wg-s3-4o1", InterfaceB = "wg-s2-4i1" };
        var t24 = new Tunnel { Id = Guid.NewGuid(), ServerAId = s2.Id, ServerBId = s4.Id, InterfaceA = "wg-s4-4o1", InterfaceB = "wg-s2-4i2" };

        var in1 = new IngressNode
        {
            Id = Guid.NewGuid(),
            ServerId = s1.Id,
            InterfaceName = "wg-in-1",
            Ipv4Subnet = "10.210.1.0/24",
            Ipv6Subnet = "fd42:0:0:8001::/64",
            IsEnabled = true
        };
        var in2 = new IngressNode
        {
            Id = Guid.NewGuid(),
            ServerId = s1.Id,
            InterfaceName = "wg-in-2",
            Ipv4Subnet = "10.210.2.0/24",
            Ipv6Subnet = "fd42:0:0:8002::/64",
            IsEnabled = true
        };

        var c1 = new RouteChain
        {
            Id = Guid.NewGuid(),
            IngressNodeId = in1.Id,
            Name = "In1->S2->S3",
            ExitIpv6Enabled = true,
            CreatedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Hops =
            [
                new RouteHop { HopOrder = 0, TunnelId = t12.Id, FromServerId = s1.Id, ToServerId = s2.Id },
                new RouteHop { HopOrder = 1, TunnelId = t23.Id, FromServerId = s2.Id, ToServerId = s3.Id }
            ]
        };
        var c2 = new RouteChain
        {
            Id = Guid.NewGuid(),
            IngressNodeId = in2.Id,
            Name = "In2->S2->S4",
            ExitIpv6Enabled = false,
            CreatedUtc = new DateTimeOffset(2026, 1, 1, 0, 1, 0, TimeSpan.Zero),
            Hops =
            [
                new RouteHop { HopOrder = 0, TunnelId = t12.Id, FromServerId = s1.Id, ToServerId = s2.Id },
                new RouteHop { HopOrder = 1, TunnelId = t24.Id, FromServerId = s2.Id, ToServerId = s4.Id }
            ]
        };

        var plans = RoutingPlanner.BuildServerPlans([s1, s2, s3, s4], [t12, t23, t24], [in1, in2], [c1, c2]);

        // S1: both subnets return on wg-in-1 / wg-in-2 and forward on shared T12
        var p1 = plans[s1.Id];
        Assert.Contains(p1.ReturnRoutes, r => r.Cidr == "10.210.1.0/24" && r.InterfaceName == "wg-in-1");
        Assert.Contains(p1.ReturnRoutes, r => r.Cidr == "10.210.2.0/24" && r.InterfaceName == "wg-in-2");
        Assert.Contains(p1.ForwardRoutes, f => f.Cidr == "10.210.1.0/24" && f.NextInterfaceName == "wg-s2-4o1" && f.TableId == 200);
        Assert.Contains(p1.ForwardRoutes, f => f.Cidr == "10.210.2.0/24" && f.NextInterfaceName == "wg-s2-4o1" && f.TableId == 201);
        Assert.Empty(p1.ExitRules);

        // S2: both subnets return via T12, branch to T23 and T24 respectively
        var p2 = plans[s2.Id];
        Assert.Contains(p2.ReturnRoutes, r => r.Cidr == "10.210.1.0/24" && r.InterfaceName == "wg-s1-4i1");
        Assert.Contains(p2.ReturnRoutes, r => r.Cidr == "10.210.2.0/24" && r.InterfaceName == "wg-s1-4i1");
        Assert.Contains(p2.ForwardRoutes, f => f.Cidr == "10.210.1.0/24" && f.NextInterfaceName == "wg-s3-4o1" && f.TableId == 200);
        Assert.Contains(p2.ForwardRoutes, f => f.Cidr == "10.210.2.0/24" && f.NextInterfaceName == "wg-s4-4o1" && f.TableId == 201);
        Assert.Empty(p2.ExitRules);

        // S3: exit for wg-in-1 (v4 + v6)
        var p3 = plans[s3.Id];
        Assert.Contains(p3.ReturnRoutes, r => r.Cidr == "10.210.1.0/24" && r.InterfaceName == "wg-s2-4i1");
        Assert.Contains(p3.ExitRules, e => e.Cidr == "10.210.1.0/24");
        Assert.Contains(p3.ExitRules, e => e.Cidr == "fd42:0:0:8001::/64");
        Assert.Empty(p3.ForwardRoutes);

        // S4: exit for wg-in-2 (v4 only since ExitIpv6Enabled = false)
        var p4 = plans[s4.Id];
        Assert.Contains(p4.ReturnRoutes, r => r.Cidr == "10.210.2.0/24" && r.InterfaceName == "wg-s2-4i2");
        Assert.Contains(p4.ExitRules, e => e.Cidr == "10.210.2.0/24");
        Assert.DoesNotContain(p4.ExitRules, e => e.Cidr == "fd42:0:0:8002::/64");

        var allTransit = plans.Values.SelectMany(p => p.RequiredTransitTunnelIds).ToHashSet();
        Assert.Equal(new HashSet<Guid> { t12.Id, t23.Id, t24.Id }, allTransit);
    }

    [Fact]
    public void ValidateChain_RejectsCycleAndDisconnectedHop()
    {
        var s1 = new Server { Id = Guid.NewGuid(), Slug = "s1" };
        var s2 = new Server { Id = Guid.NewGuid(), Slug = "s2" };
        var s3 = new Server { Id = Guid.NewGuid(), Slug = "s3" };
        var t12 = new Tunnel { Id = Guid.NewGuid(), ServerAId = s1.Id, ServerBId = s2.Id, InterfaceA = "wg-s2-4o1", InterfaceB = "wg-s1-4i1" };
        var in1 = new IngressNode { Id = Guid.NewGuid(), ServerId = s1.Id, InterfaceName = "wg-in-1", Ipv4Subnet = "10.210.1.0/24", Ipv6Subnet = "fd42::8001::/64" };

        var serversById = new[] { s1, s2, s3 }.ToDictionary(s => s.Id);
        var tunnelsById = new[] { t12 }.ToDictionary(t => t.Id);
        var ingressById = new[] { in1 }.ToDictionary(i => i.Id);

        var cycle = new RouteChain
        {
            IngressNodeId = in1.Id,
            Name = "Cycle",
            Hops =
            [
                new RouteHop { HopOrder = 0, TunnelId = t12.Id, FromServerId = s1.Id, ToServerId = s2.Id },
                new RouteHop { HopOrder = 1, TunnelId = t12.Id, FromServerId = s2.Id, ToServerId = s1.Id }
            ]
        };
        Assert.Contains(RoutingPlanner.ValidateChain(cycle, serversById, tunnelsById, ingressById), e => e.Contains("цикл"));

        var disconnected = new RouteChain
        {
            IngressNodeId = in1.Id,
            Name = "Disconnected",
            Hops =
            [
                new RouteHop { HopOrder = 0, TunnelId = t12.Id, FromServerId = s3.Id, ToServerId = s2.Id }
            ]
        };
        Assert.Contains(RoutingPlanner.ValidateChain(disconnected, serversById, tunnelsById, ingressById), e => e.Contains("связности"));
    }
}
