using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class BenchmarkTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly ServerRepository _serverRepo;
    private readonly TunnelRepository _tunnelRepo;
    private readonly BenchmarkRepository _benchmarkRepo;

    public BenchmarkTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"awg-tunnels-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _db = new AppDatabase(Path.Combine(_tempDir, "test.db"));
        _serverRepo = new ServerRepository(_db);
        _tunnelRepo = new TunnelRepository(_db);
        _benchmarkRepo = new BenchmarkRepository(_db);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public void Iperf3JsonParser_TcpForwardAndReverse_ParsesBitrateAndRetransmits()
    {
        const string tcpJson = """
            {
              "start": {},
              "end": {
                "sum_sent": { "bits_per_second": 910000000.0, "retransmits": 12 },
                "sum_received": { "bits_per_second": 895500000.0 }
              }
            }
            """;

        var fwd = Iperf3JsonParser.Parse(tcpJson, BenchmarkProtocol.Tcp, "forward");
        Assert.Equal(895500000.0, fwd.BitrateBps);
        Assert.Equal(12, fwd.Retransmits);
        Assert.Null(fwd.JitterMs);
        Assert.Null(fwd.LossPercent);

        var rev = Iperf3JsonParser.Parse(tcpJson, BenchmarkProtocol.Tcp, "reverse");
        Assert.Equal(895500000.0, rev.BitrateBps);
        Assert.Equal(12, rev.Retransmits);
    }

    [Fact]
    public void Iperf3JsonParser_UdpForward_ParsesJitterAndLoss()
    {
        const string udpJson = """
            {
              "end": {
                "sum": {
                  "bits_per_second": 99400000.0,
                  "jitter_ms": 0.42,
                  "lost_percent": 0.25
                }
              }
            }
            """;

        var res = Iperf3JsonParser.Parse(udpJson, BenchmarkProtocol.Udp, "forward");
        Assert.Equal(99400000.0, res.BitrateBps);
        Assert.Equal(0.42, res.JitterMs);
        Assert.Equal(0.25, res.LossPercent);
        Assert.Null(res.Retransmits);
    }

    [Fact]
    public void Iperf3JsonParser_WithWarningPrefix_ExtractsJsonAndParses()
    {
        const string noisyUdpOutput = """
            warning: UDP block size 1380 exceeds TCP MSS 1368, may result in fragmentation / drops
            {
              "end": {
                "sum": {
                  "bits_per_second": 19900000.0,
                  "jitter_ms": 0.31,
                  "lost_percent": 0.0
                }
              }
            }
            """;

        var res = Iperf3JsonParser.Parse(noisyUdpOutput, BenchmarkProtocol.Udp, "forward");
        Assert.Equal(19900000.0, res.BitrateBps);
        Assert.Equal(0.31, res.JitterMs);
        Assert.Equal(0.0, res.LossPercent);
    }

    [Fact]
    public void Iperf3JsonParser_TcpBidir_SumsBothDirections()
    {
        const string bidirJson = """
            {
              "end": {
                "sum_sent": { "bits_per_second": 500000000.0, "retransmits": 3 },
                "sum_received": { "bits_per_second": 490000000.0 },
                "sum_sent_bidir_reverse": { "bits_per_second": 480000000.0, "retransmits": 5 },
                "sum_received_bidir_reverse": { "bits_per_second": 470000000.0 }
              }
            }
            """;

        var res = Iperf3JsonParser.Parse(bidirJson, BenchmarkProtocol.Tcp, "bidir");
        Assert.Equal(960000000.0, res.BitrateBps);
        Assert.Equal(8, res.Retransmits);
    }

    [Fact]
    public void Iperf3JsonParser_ErrorPayload_ThrowsInvalidOperationException()
    {
        const string errJson = """{"error":"unable to connect to server: Connection refused"}""";
        var ex = Assert.Throws<InvalidOperationException>(() =>
            Iperf3JsonParser.Parse(errJson, BenchmarkProtocol.Tcp, "forward"));
        Assert.Contains("Connection refused", ex.Message);
    }

    [Fact]
    public async Task BenchmarkRepo_AndOrchestratorMatrix_RunsAndPersistsAllSteps()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1" };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2" };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var tunnel = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, new AppSettings(), []);
        await _tunnelRepo.UpsertAsync(tunnel);

        var fake = new FakeBenchmarkSshClient();
        var orch = new BenchmarkOrchestrator(fake, _benchmarkRepo);
        var request = new BenchmarkMatrixRequest
        {
            Tunnel = tunnel,
            DirectionMode = BenchmarkDirectionMode.BothSequential,
            Protocol = BenchmarkProtocol.Tcp,
            AddressFamily = BenchmarkAddressFamily.Ipv4,
            DurationSeconds = 2,
            PacketLengths = BenchmarkOrchestrator.ParseTokenList("512, 1400"),
            TargetBitrates = [null]
        };

        var runs = await orch.RunMatrixAsync(request, sA, sB, new AppSettings());

        Assert.Equal(4, runs.Count);
        Assert.Equal(4, fake.ServerCalls.Count);
        Assert.Equal(4, fake.ClientCalls.Count);

        // Server always started on B bound to B's tunnel IPv4 with unique ports
        Assert.All(fake.ServerCalls, c =>
        {
            Assert.Equal("nl1", c.Slug);
            Assert.Equal(tunnel.Ipv4BHost, c.BindIp);
        });
        Assert.Equal(4, fake.ServerCalls.Select(c => c.Port).Distinct().Count());

        // Client always executed on A bound to A's tunnel IPv4 targeting B
        Assert.All(fake.ClientCalls, c =>
        {
            Assert.Equal("de1", c.Slug);
            Assert.Equal(tunnel.Ipv4AHost, c.Request.BindIp);
            Assert.Equal(tunnel.Ipv4BHost, c.Request.TargetIp);
        });

        var latestMap = await _benchmarkRepo.GetLatestByTunnelMapAsync();
        Assert.True(latestMap.ContainsKey(tunnel.Id));
        Assert.Equal(4, (await _benchmarkRepo.GetRecentAsync()).Count);
    }

    [Fact]
    public async Task Orchestrator_SwapClientServer_StartsServerOnAAndNormalizesDirection()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1" };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2" };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var tunnel = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, new AppSettings(), []);
        await _tunnelRepo.UpsertAsync(tunnel);

        var fake = new FakeBenchmarkSshClient();
        var orch = new BenchmarkOrchestrator(fake, _benchmarkRepo);
        var request = new BenchmarkMatrixRequest
        {
            Tunnel = tunnel,
            DirectionMode = BenchmarkDirectionMode.BothSequential,
            Protocol = BenchmarkProtocol.Tcp,
            AddressFamily = BenchmarkAddressFamily.Ipv4,
            SwapClientServer = true,
            DurationSeconds = 2,
            PacketLengths = [null],
            TargetBitrates = [null]
        };

        var runs = await orch.RunMatrixAsync(request, sA, sB, new AppSettings());

        Assert.Equal(2, runs.Count);
        Assert.All(fake.ServerCalls, c =>
        {
            Assert.Equal("de1", c.Slug);
            Assert.Equal(tunnel.Ipv4AHost, c.BindIp);
        });
        Assert.All(fake.ClientCalls, c =>
        {
            Assert.Equal("nl1", c.Slug);
            Assert.Equal(tunnel.Ipv4BHost, c.Request.BindIp);
            Assert.Equal(tunnel.Ipv4AHost, c.Request.TargetIp);
        });

        // Swapped iperf3 forward (nl1->de1) is stored as "reverse" relative to (A=de1, B=nl1)
        Assert.Equal("reverse", runs[0].Direction);
        Assert.Equal("forward", runs[1].Direction);
    }

    [Fact]
    public async Task Orchestrator_MikroTikA_LinuxB_ForcesMikroTikAsClientEvenWhenSwapped()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "mt1", Name = "MikroTik", Ipv4Address = "1.1.1.1", Backend = ServerBackend.MikroTik };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2", Backend = ServerBackend.Linux };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var tunnel = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, new AppSettings(), []);
        await _tunnelRepo.UpsertAsync(tunnel);

        var fake = new FakeBenchmarkSshClient();
        var orch = new BenchmarkOrchestrator(fake, _benchmarkRepo);
        var request = new BenchmarkMatrixRequest
        {
            Tunnel = tunnel,
            DirectionMode = BenchmarkDirectionMode.BothSequential,
            Protocol = BenchmarkProtocol.Tcp,
            AddressFamily = BenchmarkAddressFamily.Ipv4,
            SwapClientServer = true,
            DurationSeconds = 2,
            PacketLengths = [null],
            TargetBitrates = [null]
        };

        var runs = await orch.RunMatrixAsync(request, sA, sB, new AppSettings());

        Assert.Equal(2, runs.Count);
        Assert.All(fake.ServerCalls, c =>
        {
            Assert.Equal("nl1", c.Slug);
            Assert.Equal(tunnel.Ipv4BHost, c.BindIp);
        });
        Assert.All(fake.ClientCalls, c =>
        {
            Assert.Equal("mt1", c.Slug);
            Assert.Equal(tunnel.Ipv4AHost, c.Request.BindIp);
            Assert.Equal(tunnel.Ipv4BHost, c.Request.TargetIp);
        });
        Assert.Equal("forward", runs[0].Direction);
        Assert.Equal("reverse", runs[1].Direction);
    }

    [Fact]
    public async Task Orchestrator_LinuxA_MikroTikB_ForcesMikroTikAsClientAndNormalizesDirection()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1", Backend = ServerBackend.Linux };
        var sB = new Server { Slug = "mt1", Name = "MikroTik", Ipv4Address = "2.2.2.2", Backend = ServerBackend.MikroTik };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var tunnel = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, new AppSettings(), []);
        await _tunnelRepo.UpsertAsync(tunnel);

        var fake = new FakeBenchmarkSshClient();
        var orch = new BenchmarkOrchestrator(fake, _benchmarkRepo);
        var request = new BenchmarkMatrixRequest
        {
            Tunnel = tunnel,
            DirectionMode = BenchmarkDirectionMode.BothSequential,
            Protocol = BenchmarkProtocol.Tcp,
            AddressFamily = BenchmarkAddressFamily.Ipv4,
            SwapClientServer = false,
            DurationSeconds = 2,
            PacketLengths = [null],
            TargetBitrates = [null]
        };

        var runs = await orch.RunMatrixAsync(request, sA, sB, new AppSettings());

        Assert.Equal(2, runs.Count);
        Assert.All(fake.ServerCalls, c =>
        {
            Assert.Equal("de1", c.Slug);
            Assert.Equal(tunnel.Ipv4AHost, c.BindIp);
        });
        Assert.All(fake.ClientCalls, c =>
        {
            Assert.Equal("mt1", c.Slug);
            Assert.Equal(tunnel.Ipv4BHost, c.Request.BindIp);
            Assert.Equal(tunnel.Ipv4AHost, c.Request.TargetIp);
        });
        Assert.Equal("reverse", runs[0].Direction);
        Assert.Equal("forward", runs[1].Direction);
    }

    [Fact]
    public async Task Orchestrator_MikroTikTunnel_Ipv6_ThrowsInvalidOperationException()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "mt1", Name = "MikroTik", Ipv4Address = "1.1.1.1", Backend = ServerBackend.MikroTik };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2", Backend = ServerBackend.Linux };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var tunnel = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, new AppSettings(), []);
        await _tunnelRepo.UpsertAsync(tunnel);

        var fake = new FakeBenchmarkSshClient();
        var orch = new BenchmarkOrchestrator(fake, _benchmarkRepo);
        var request = new BenchmarkMatrixRequest
        {
            Tunnel = tunnel,
            DirectionMode = BenchmarkDirectionMode.Forward,
            Protocol = BenchmarkProtocol.Tcp,
            AddressFamily = BenchmarkAddressFamily.Ipv6,
            DurationSeconds = 2
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            orch.RunMatrixAsync(request, sA, sB, new AppSettings()));
    }

    [Fact]
    public async Task Orchestrator_BothMikroTik_ThrowsInvalidOperationException()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "mt1", Name = "MT1", Ipv4Address = "1.1.1.1", Backend = ServerBackend.MikroTik };
        var sB = new Server { Slug = "mt2", Name = "MT2", Ipv4Address = "2.2.2.2", Backend = ServerBackend.MikroTik };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var tunnel = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, new AppSettings(), []);
        await _tunnelRepo.UpsertAsync(tunnel);

        var fake = new FakeBenchmarkSshClient();
        var orch = new BenchmarkOrchestrator(fake, _benchmarkRepo);
        var request = new BenchmarkMatrixRequest
        {
            Tunnel = tunnel,
            DirectionMode = BenchmarkDirectionMode.Forward,
            Protocol = BenchmarkProtocol.Tcp,
            AddressFamily = BenchmarkAddressFamily.Ipv4,
            DurationSeconds = 2
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            orch.RunMatrixAsync(request, sA, sB, new AppSettings()));
    }

    [Fact]
    public void BenchmarkPresets_ContainsSixValidDiagnosticPresets()
    {
        Assert.Equal(6, BenchmarkPresets.All.Count);
        Assert.All(BenchmarkPresets.All, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Id));
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.False(string.IsNullOrWhiteSpace(p.Description));
            Assert.InRange(p.DurationSeconds, 1, 60);
            Assert.InRange(p.ParallelStreams, 1, 16);
        });
    }

    private sealed class FakeBenchmarkSshClient : ISshMasterClient
    {
        public event Action<CommandLogEntry>? CommandLogged { add { } remove { } }
        public List<(string Slug, string BindIp, int Port)> ServerCalls { get; } = [];
        public List<(string Slug, Iperf3ClientRequest Request)> ClientCalls { get; } = [];

        public Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<SelfUpdateResult> SelfUpdateAsync(Server server, AppSettings settings, string? refName = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgCreateResult> CreateWgInterfaceAsync(Server server, AppSettings settings, WgCreateRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgSetPeerResult> SetWgPeerAsync(Server server, AppSettings settings, WgSetPeerRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgDeleteResult> DeleteWgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgStatusResult> GetWgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgKeyEnsureResult> EnsureAwgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgIngressSyncResult> SyncAwgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgDeleteResult> DeleteAwgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<AwgStatusResult> GetAwgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgSetTransitResult> SetWgTransitAsync(Server server, AppSettings settings, string interfaceName, bool enabled, string? peerIpv4Allowed = null, string? peerIpv6Allowed = null, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<WgIngressSyncResult> SyncWgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<RouteSyncResult> SyncRoutesAsync(Server server, AppSettings settings, string manifest, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<RouteStatusResult> GetRouteStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<RouteClearResult> ClearRoutesAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<PingResult> PingAsync(Server server, AppSettings settings, string targetIp, int count = 2, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<Iperf3ServerStartResult> StartIperf3ServerAsync(Server server, AppSettings settings, string bindIp, int port, int timeoutSec, CancellationToken ct = default)
        {
            ServerCalls.Add((server.Slug, bindIp, port));
            return Task.FromResult(new Iperf3ServerStartResult { Ok = true, Pid = 1000, Bind = bindIp, Port = port, TimeoutSec = timeoutSec });
        }

        public Task<string> RunIperf3ClientAsync(Server server, AppSettings settings, Iperf3ClientRequest request, CancellationToken ct = default)
        {
            ClientCalls.Add((server.Slug, request));
            return Task.FromResult("""{"end":{"sum_sent":{"bits_per_second":500000000,"retransmits":1},"sum_received":{"bits_per_second":495000000}}}""");
        }
    }
}
