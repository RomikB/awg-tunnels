using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class TopologyLayoutHelperTests
{
    [Fact]
    public void ComputeAutoLayout_HandlesEmptyAndSingleServer()
    {
        Assert.Empty(TopologyLayoutHelper.ComputeAutoLayout([], 800, 600));

        var id = Guid.NewGuid();
        var single = TopologyLayoutHelper.ComputeAutoLayout([id], 800, 600);
        Assert.Single(single);
        Assert.Equal(400, single[id].X);
        Assert.Equal(300, single[id].Y);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(120)]
    public void ComputeAutoLayout_ProducesDistinctFinitePositions(int count)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();
        var layout = TopologyLayoutHelper.ComputeAutoLayout(ids, 1000, 700);

        Assert.Equal(count, layout.Count);
        foreach (var pt in layout.Values)
        {
            Assert.True(double.IsFinite(pt.X));
            Assert.True(double.IsFinite(pt.Y));
        }

        // No two nodes share the exact same coordinates
        var rounded = layout.Values
            .Select(p => (Math.Round(p.X, 1), Math.Round(p.Y, 1)))
            .ToHashSet();
        Assert.Equal(count, rounded.Count);
    }

    [Fact]
    public void ComputeParallelEdgeOffsets_IsSymmetricWithExactSpacing()
    {
        Assert.Empty(TopologyLayoutHelper.ComputeParallelEdgeOffsets(0));
        Assert.Equal([0.0], TopologyLayoutHelper.ComputeParallelEdgeOffsets(1));
        Assert.Equal([-24.0, 24.0], TopologyLayoutHelper.ComputeParallelEdgeOffsets(2, 48.0));
        Assert.Equal([-48.0, 0.0, 48.0], TopologyLayoutHelper.ComputeParallelEdgeOffsets(3, 48.0));
        Assert.Equal([-75.0, -25.0, 25.0, 75.0], TopologyLayoutHelper.ComputeParallelEdgeOffsets(4, 50.0));
    }
}
