using AwgTunnels.Core.Models;
using AwgTunnels.Core.Storage;

namespace AwgTunnels.Core.Services;

public sealed record BenchmarkMatrixStep(string Direction, string? PacketLength, string? TargetBitrate);

public sealed record ResolvedBenchmarkRoles(
    Server ClientServer,
    Server ListenerServer,
    bool EffectiveSwap,
    bool IsMikroTikForced);

public sealed class BenchmarkOrchestrator(
    ISshMasterClient sshClient,
    BenchmarkRepository benchmarkRepo)
{
    public static ResolvedBenchmarkRoles ResolveRoles(Server serverA, Server serverB, bool swapRequested)
    {
        var aIsMikroTik = serverA.Backend == ServerBackend.MikroTik;
        var bIsMikroTik = serverB.Backend == ServerBackend.MikroTik;

        if (aIsMikroTik && bIsMikroTik)
            throw new InvalidOperationException("Тестирование iperf3 между двумя MikroTik не поддерживается.");

        if (aIsMikroTik)
            return new ResolvedBenchmarkRoles(serverA, serverB, EffectiveSwap: false, IsMikroTikForced: true);

        if (bIsMikroTik)
            return new ResolvedBenchmarkRoles(serverB, serverA, EffectiveSwap: true, IsMikroTikForced: true);

        return swapRequested
            ? new ResolvedBenchmarkRoles(serverB, serverA, EffectiveSwap: true, IsMikroTikForced: false)
            : new ResolvedBenchmarkRoles(serverA, serverB, EffectiveSwap: false, IsMikroTikForced: false);
    }
    public static List<BenchmarkMatrixStep> ExpandMatrix(BenchmarkMatrixRequest request)
    {
        var directions = request.DirectionMode switch
        {
            BenchmarkDirectionMode.Reverse => new[] { "reverse" },
            BenchmarkDirectionMode.BothSequential => ["forward", "reverse"],
            BenchmarkDirectionMode.Bidir => ["bidir"],
            _ => ["forward"]
        };

        var lengths = request.PacketLengths.Count > 0 ? request.PacketLengths : [null];
        var rates = request.TargetBitrates.Count > 0 ? request.TargetBitrates : [null];

        var steps = new List<BenchmarkMatrixStep>(directions.Length * lengths.Count * rates.Count);
        foreach (var dir in directions)
        {
            foreach (var len in lengths)
            {
                foreach (var rate in rates)
                {
                    steps.Add(new BenchmarkMatrixStep(
                        dir,
                        string.IsNullOrWhiteSpace(len) ? null : len.Trim(),
                        string.IsNullOrWhiteSpace(rate) ? null : rate.Trim()));
                }
            }
        }
        return steps;
    }

    public static List<string?> ParseTokenList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [null];

        var tokens = text
            .Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Cast<string?>()
            .ToList();

        return tokens.Count > 0 ? tokens : [null];
    }

    public async Task<List<BenchmarkRun>> RunMatrixAsync(
        BenchmarkMatrixRequest request,
        Server serverA,
        Server serverB,
        AppSettings settings,
        IProgress<string>? progress = null,
        Action<BenchmarkRun>? onRunCompleted = null,
        CancellationToken ct = default)
    {
        var roles = ResolveRoles(serverA, serverB, request.SwapClientServer);
        var useIpv6 = request.AddressFamily == BenchmarkAddressFamily.Ipv6;
        if (roles.IsMikroTikForced && useIpv6)
            throw new InvalidOperationException("Для туннелей с MikroTik тестирование iperf3 поддерживается только по IPv4.");

        var steps = ExpandMatrix(request);
        var results = new List<BenchmarkRun>(steps.Count);

        var clientServer = roles.ClientServer;
        var listenerServer = roles.ListenerServer;
        var bindIp = roles.EffectiveSwap
            ? (useIpv6 ? request.Tunnel.Ipv6BHost : request.Tunnel.Ipv4BHost)
            : (useIpv6 ? request.Tunnel.Ipv6AHost : request.Tunnel.Ipv4AHost);
        var targetIp = roles.EffectiveSwap
            ? (useIpv6 ? request.Tunnel.Ipv6AHost : request.Tunnel.Ipv4AHost)
            : (useIpv6 ? request.Tunnel.Ipv6BHost : request.Tunnel.Ipv4BHost);
        var afLabel = useIpv6 ? "v6" : "v4";
        var protoLabel = request.Protocol == BenchmarkProtocol.Udp ? "udp" : "tcp";

        for (var i = 0; i < steps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[i];
            var port = 5201 + (i % 99);
            var serverTimeout = Math.Clamp(request.DurationSeconds + 25, 15, 300);

            var flowLabel = step.Direction switch
            {
                "reverse" => $"{listenerServer.Slug}→{clientServer.Slug}",
                "bidir" => $"{clientServer.Slug}↔{listenerServer.Slug}",
                _ => $"{clientServer.Slug}→{listenerServer.Slug}"
            };

            var desc = $"[{i + 1}/{steps.Count}] {flowLabel} {protoLabel.ToUpperInvariant()} {afLabel}" +
                       (step.PacketLength is not null ? $" -l {step.PacketLength}" : string.Empty) +
                       (step.TargetBitrate is not null ? $" -b {step.TargetBitrate}" : string.Empty);

            progress?.Report($"{desc}: запуск iperf3-сервера на {listenerServer.Slug} ({targetIp}:{port})...");
            await sshClient.StartIperf3ServerAsync(listenerServer, settings, targetIp, port, serverTimeout, ct);

            progress?.Report($"{desc}: тест {request.DurationSeconds}s (клиент: {clientServer.Slug})...");
            var rawJson = await sshClient.RunIperf3ClientAsync(
                clientServer,
                settings,
                new Iperf3ClientRequest
                {
                    TargetIp = targetIp,
                    BindIp = bindIp,
                    Port = port,
                    Protocol = request.Protocol,
                    Direction = step.Direction,
                    DurationSeconds = Math.Clamp(request.DurationSeconds, 1, 60),
                    ParallelStreams = Math.Clamp(request.ParallelStreams, 1, 16),
                    PacketLength = step.PacketLength,
                    TargetBitrate = step.TargetBitrate
                },
                ct);

            var metrics = Iperf3JsonParser.Parse(rawJson, request.Protocol, step.Direction);

            // Normalize stored direction relative to tunnel's (A, B) servers.
            var storedDirection = step.Direction;
            if (roles.EffectiveSwap)
            {
                storedDirection = step.Direction switch
                {
                    "forward" => "reverse",
                    "reverse" => "forward",
                    _ => "bidir"
                };
            }

            var run = new BenchmarkRun
            {
                Id = Guid.NewGuid(),
                TunnelId = request.Tunnel.Id,
                Direction = storedDirection,
                Protocol = protoLabel,
                AddressFamily = afLabel,
                PacketSize = step.PacketLength,
                TargetRate = step.TargetBitrate,
                BitrateBps = metrics.BitrateBps,
                Retransmits = metrics.Retransmits,
                JitterMs = metrics.JitterMs,
                LossPercent = metrics.LossPercent,
                RawJson = rawJson,
                CreatedUtc = DateTimeOffset.UtcNow
            };

            await benchmarkRepo.InsertAsync(run, ct);
            results.Add(run);
            onRunCompleted?.Invoke(run);
        }

        return results;
    }
}
