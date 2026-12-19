namespace AwgTunnels.Core.Services;

public readonly record struct LayoutPoint(double X, double Y);

public static class TopologyLayoutHelper
{
    public static Dictionary<Guid, LayoutPoint> ComputeAutoLayout(
        IReadOnlyList<Guid> serverIds,
        double width,
        double height)
    {
        var result = new Dictionary<Guid, LayoutPoint>(serverIds.Count);
        if (serverIds.Count == 0)
            return result;

        var safeW = Math.Max(width, 640);
        var safeH = Math.Max(height, 420);
        var cx = safeW / 2.0;
        var cy = safeH / 2.0;

        if (serverIds.Count == 1)
        {
            result[serverIds[0]] = new LayoutPoint(cx, cy);
            return result;
        }

        if (serverIds.Count <= 12)
        {
            var rx = Math.Max(220, safeW * 0.34);
            var ry = Math.Max(150, safeH * 0.34);
            var count = serverIds.Count;
            for (var i = 0; i < count; i++)
            {
                var angle = -Math.PI / 2.0 + (2.0 * Math.PI * i / count);
                result[serverIds[i]] = new LayoutPoint(
                    cx + rx * Math.Cos(angle),
                    cy + ry * Math.Sin(angle));
            }
            return result;
        }

        // Concentric rings for large topologies (13..100+ servers)
        var placed = 0;
        var ring = 0;
        var baseRadiusX = Math.Max(220, safeW * 0.28);
        var baseRadiusY = Math.Max(170, safeH * 0.28);

        while (placed < serverIds.Count)
        {
            var capacity = 12 + ring * 8;
            var remaining = serverIds.Count - placed;
            var ringCount = Math.Min(capacity, remaining);
            var rx = baseRadiusX + ring * 185.0;
            var ry = baseRadiusY + ring * 145.0;
            var angleOffset = ring * (Math.PI / Math.Max(1, capacity));

            for (var i = 0; i < ringCount; i++)
            {
                var angle = -Math.PI / 2.0 + angleOffset + (2.0 * Math.PI * i / ringCount);
                result[serverIds[placed + i]] = new LayoutPoint(
                    cx + rx * Math.Cos(angle),
                    cy + ry * Math.Sin(angle));
            }

            placed += ringCount;
            ring++;
        }

        return result;
    }

    public static double[] ComputeParallelEdgeOffsets(int count, double spacing = 48.0)
    {
        if (count <= 0)
            return [];

        if (count == 1)
            return [0.0];

        var offsets = new double[count];
        var center = (count - 1) / 2.0;
        for (var i = 0; i < count; i++)
            offsets[i] = (i - center) * spacing;
        return offsets;
    }
}
