using System.Text.Json.Serialization;

namespace AwgTunnels.Core.Models;

public sealed class ToolAvailability
{
    [JsonPropertyName("wg")]
    public bool Wg { get; set; }

    [JsonPropertyName("wg_quick")]
    public bool WgQuick { get; set; }

    [JsonPropertyName("awg")]
    public bool Awg { get; set; }

    [JsonPropertyName("iperf3")]
    public bool Iperf3 { get; set; }
}

public sealed class ServerInfoResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("hostname")]
    public string? Hostname { get; set; }

    [JsonPropertyName("os")]
    public string? Os { get; set; }

    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    [JsonPropertyName("tools")]
    public ToolAvailability? Tools { get; set; }

    [JsonPropertyName("wg_public_key")]
    public string? WgPublicKey { get; set; }
}

public sealed class WgKeyEnsureResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("created")]
    public bool Created { get; set; }

    [JsonPropertyName("public_key")]
    public string? PublicKey { get; set; }
}

public sealed class CommandLogEntry
{
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ServerSlug { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public bool Success { get; init; }
    public int? ExitCode { get; init; }
    public string Output { get; init; } = string.Empty;
    public long DurationMs { get; init; }

    public string FormattedLine =>
        $"[{TimestampUtc.ToLocalTime():HH:mm:ss}] [{ServerSlug}] {(Success ? "OK" : "ERR")} ({DurationMs}ms) $ {Command}";
}
