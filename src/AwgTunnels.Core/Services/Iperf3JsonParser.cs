using System.Text.Json;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public sealed record ParsedIperf3Metrics(
    double? BitrateBps,
    int? Retransmits,
    double? JitterMs,
    double? LossPercent);

public static class Iperf3JsonParser
{
    public static string ExtractJsonDocument(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidDataException("iperf3 produced empty output.");

        var firstBrace = output.IndexOf('{');
        var lastBrace = output.LastIndexOf('}');
        if (firstBrace < 0 || lastBrace <= firstBrace)
            throw new InvalidDataException($"No JSON object found in iperf3 output: {output.Trim()}");

        return output[firstBrace..(lastBrace + 1)];
    }

    public static ParsedIperf3Metrics Parse(string output, BenchmarkProtocol protocol, string direction)
    {
        var json = ExtractJsonDocument(output);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(errProp.GetString() ?? "iperf3 reported an error.");

        if (!root.TryGetProperty("end", out var end))
            throw new InvalidDataException("iperf3 JSON is missing 'end' summary object.");

        var isUdp = protocol == BenchmarkProtocol.Udp;
        var isBidir = string.Equals(direction, "bidir", StringComparison.OrdinalIgnoreCase);

        if (isUdp)
            return ParseUdp(end, isBidir);

        return ParseTcp(end, isBidir);
    }

    private static ParsedIperf3Metrics ParseTcp(JsonElement end, bool isBidir)
    {
        if (isBidir)
        {
            var fwdBps = ReadDouble(end, "sum_received", "bits_per_second")
                         ?? ReadDouble(end, "sum_sent", "bits_per_second");
            var revBps = ReadDouble(end, "sum_received_bidir_reverse", "bits_per_second")
                         ?? ReadDouble(end, "sum_sent_bidir_reverse", "bits_per_second");

            double? totalBps = (fwdBps.HasValue || revBps.HasValue)
                ? (fwdBps ?? 0) + (revBps ?? 0)
                : null;

            var fwdRetr = ReadInt(end, "sum_sent", "retransmits");
            var revRetr = ReadInt(end, "sum_sent_bidir_reverse", "retransmits");
            int? totalRetr = (fwdRetr.HasValue || revRetr.HasValue)
                ? (fwdRetr ?? 0) + (revRetr ?? 0)
                : null;

            return new ParsedIperf3Metrics(totalBps, totalRetr, null, null);
        }

        var bps = ReadDouble(end, "sum_received", "bits_per_second")
                  ?? ReadDouble(end, "sum_sent", "bits_per_second");
        var retransmits = ReadInt(end, "sum_sent", "retransmits")
                          ?? ReadInt(end, "sum_received", "retransmits");

        return new ParsedIperf3Metrics(bps, retransmits, null, null);
    }

    private static ParsedIperf3Metrics ParseUdp(JsonElement end, bool isBidir)
    {
        if (isBidir)
        {
            var fwdBps = ReadDouble(end, "sum_received", "bits_per_second")
                         ?? ReadDouble(end, "sum", "bits_per_second")
                         ?? ReadDouble(end, "sum_sent", "bits_per_second");
            var revBps = ReadDouble(end, "sum_received_bidir_reverse", "bits_per_second")
                         ?? ReadDouble(end, "sum_bidir_reverse", "bits_per_second")
                         ?? ReadDouble(end, "sum_sent_bidir_reverse", "bits_per_second");

            double? totalBps = (fwdBps.HasValue || revBps.HasValue)
                ? (fwdBps ?? 0) + (revBps ?? 0)
                : null;

            var fwdJitter = ReadDouble(end, "sum_received", "jitter_ms") ?? ReadDouble(end, "sum", "jitter_ms");
            var revJitter = ReadDouble(end, "sum_received_bidir_reverse", "jitter_ms") ?? ReadDouble(end, "sum_bidir_reverse", "jitter_ms");
            double? jitter = MaxNullable(fwdJitter, revJitter);

            var fwdLoss = ReadDouble(end, "sum_received", "lost_percent") ?? ReadDouble(end, "sum", "lost_percent");
            var revLoss = ReadDouble(end, "sum_received_bidir_reverse", "lost_percent") ?? ReadDouble(end, "sum_bidir_reverse", "lost_percent");
            double? loss = MaxNullable(fwdLoss, revLoss);

            return new ParsedIperf3Metrics(totalBps, null, jitter, loss);
        }

        var bps = ReadDouble(end, "sum_received", "bits_per_second")
                  ?? ReadDouble(end, "sum", "bits_per_second")
                  ?? ReadDouble(end, "sum_sent", "bits_per_second");
        var j = ReadDouble(end, "sum_received", "jitter_ms")
                ?? ReadDouble(end, "sum", "jitter_ms");
        var l = ReadDouble(end, "sum_received", "lost_percent")
                ?? ReadDouble(end, "sum", "lost_percent");

        return new ParsedIperf3Metrics(bps, null, j, l);
    }

    private static double? MaxNullable(double? a, double? b)
    {
        if (a.HasValue && b.HasValue) return Math.Max(a.Value, b.Value);
        return a ?? b;
    }

    private static double? ReadDouble(JsonElement parent, string objName, string propName)
    {
        if (!parent.TryGetProperty(objName, out var obj) || obj.ValueKind != JsonValueKind.Object)
            return null;
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return null;
        return prop.TryGetDouble(out var v) ? v : null;
    }

    private static int? ReadInt(JsonElement parent, string objName, string propName)
    {
        if (!parent.TryGetProperty(objName, out var obj) || obj.ValueKind != JsonValueKind.Object)
            return null;
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return null;
        return prop.TryGetInt32(out var v) ? v : null;
    }
}
