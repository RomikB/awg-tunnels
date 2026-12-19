using System.Text.Json.Serialization;

namespace AwgTunnels.Core.Models;

public enum BenchmarkProtocol
{
    Tcp = 0,
    Udp = 1
}

public enum BenchmarkDirectionMode
{
    Forward = 0,
    Reverse = 1,
    BothSequential = 2,
    Bidir = 3
}

public enum BenchmarkAddressFamily
{
    Ipv4 = 0,
    Ipv6 = 1
}

public sealed class Iperf3ServerStartResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("pid")]
    public int Pid { get; set; }

    [JsonPropertyName("bind")]
    public string? Bind { get; set; }

    [JsonPropertyName("port")]
    public int Port { get; set; }

    [JsonPropertyName("timeout_sec")]
    public int TimeoutSec { get; set; }
}

public sealed class Iperf3ClientRequest
{
    public required string TargetIp { get; init; }
    public string? BindIp { get; init; }
    public int Port { get; init; } = 5201;
    public BenchmarkProtocol Protocol { get; init; } = BenchmarkProtocol.Tcp;
    public string Direction { get; init; } = "forward"; // "forward" | "reverse" | "bidir"
    public int DurationSeconds { get; init; } = 5;
    public int ParallelStreams { get; init; } = 1;
    public string? PacketLength { get; init; }
    public string? TargetBitrate { get; init; }
}

public sealed class BenchmarkMatrixRequest
{
    public required Tunnel Tunnel { get; init; }
    public BenchmarkDirectionMode DirectionMode { get; init; } = BenchmarkDirectionMode.BothSequential;
    public BenchmarkProtocol Protocol { get; init; } = BenchmarkProtocol.Tcp;
    public BenchmarkAddressFamily AddressFamily { get; init; } = BenchmarkAddressFamily.Ipv4;
    public bool SwapClientServer { get; init; }
    public int DurationSeconds { get; init; } = 5;
    public int ParallelStreams { get; init; } = 1;
    public List<string?> PacketLengths { get; init; } = [null];
    public List<string?> TargetBitrates { get; init; } = [null];
}

public sealed record BenchmarkPreset(
    string Id,
    string Name,
    string Description,
    BenchmarkProtocol Protocol,
    BenchmarkDirectionMode DirectionMode,
    int DurationSeconds,
    int ParallelStreams,
    string PacketSizesText,
    string TargetBitratesText);

public static class BenchmarkPresets
{
    public static IReadOnlyList<BenchmarkPreset> All { get; } =
    [
        new(
            "tcp-quick",
            "1. Быстрый TCP (1 поток)",
            "Базовая скорость одного соединения (как обычный веб/прокси) и ретрансмиты.",
            BenchmarkProtocol.Tcp,
            BenchmarkDirectionMode.BothSequential,
            5,
            1,
            string.Empty,
            string.Empty),
        new(
            "tcp-ceiling",
            "2. Потолок канала (TCP ×4)",
            "Реальная полоса канала при высоком RTT или per-flow лимите в 4 параллельных потока.",
            BenchmarkProtocol.Tcp,
            BenchmarkDirectionMode.BothSequential,
            5,
            4,
            string.Empty,
            string.Empty),
        new(
            "tcp-bidir",
            "3. Полный дуплекс (Bidir)",
            "Одновременная загрузка и отдача (симметрия канала и нагрузка на CPU шифрования).",
            BenchmarkProtocol.Tcp,
            BenchmarkDirectionMode.Bidir,
            10,
            2,
            string.Empty,
            string.Empty),
        new(
            "udp-mtu-pps",
            "4. Проверка MTU и PPS (UDP пакеты)",
            "Ловит PMTU blackhole/фрагментацию (1280 vs 1380–1400) и предел PPS на мелких пакетах (128B).",
            BenchmarkProtocol.Udp,
            BenchmarkDirectionMode.BothSequential,
            5,
            1,
            "128, 512, 1200, 1280, 1380, 1400",
            "20M"),
        new(
            "udp-rate-ladder",
            "5. Порог потерь UDP (лесенка скоростей)",
            "Определяет порог шейпера/полисера провайдера по резкому росту потерь (%) и джиттера.",
            BenchmarkProtocol.Udp,
            BenchmarkDirectionMode.BothSequential,
            5,
            1,
            "1200",
            "10M, 50M, 100M, 250M, 500M"),
        new(
            "tcp-burst-30s",
            "6. Проверка burst-шейпинга (30s)",
            "Выявляет урезание скорости у VPS-провайдеров после первых 5–10 секунд высокой нагрузки.",
            BenchmarkProtocol.Tcp,
            BenchmarkDirectionMode.BothSequential,
            30,
            4,
            string.Empty,
            string.Empty)
    ];
}

public sealed class BenchmarkRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TunnelId { get; set; }
    public string Direction { get; set; } = "forward"; // "forward" | "reverse" | "bidir"
    public string Protocol { get; set; } = "tcp"; // "tcp" | "udp"
    public string AddressFamily { get; set; } = "v4"; // "v4" | "v6"
    public string? PacketSize { get; set; }
    public string? TargetRate { get; set; }
    public double? BitrateBps { get; set; }
    public int? Retransmits { get; set; }
    public double? JitterMs { get; set; }
    public double? LossPercent { get; set; }
    public string? RawJson { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public double? BitrateMbps => BitrateBps.HasValue ? BitrateBps.Value / 1_000_000.0 : null;

    public string ShortSummary
    {
        get
        {
            var speed = BitrateMbps.HasValue ? $"{BitrateMbps.Value:0.#} Mbps" : "—";
            var proto = Protocol.ToUpperInvariant();
            if (string.Equals(Protocol, "udp", StringComparison.OrdinalIgnoreCase) && LossPercent.HasValue)
                return $"{speed} · {LossPercent.Value:0.#}% ({proto} {AddressFamily})";
            return $"{speed} ({proto} {AddressFamily})";
        }
    }
}
