using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class TunnelOrchestratorAndRepoTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly ServerRepository _serverRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly TunnelRepository _tunnelRepo;
    private readonly WorkspaceTransferService _transfer;

    public TunnelOrchestratorAndRepoTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"awg-tunnels-orch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _db = new AppDatabase(Path.Combine(_tempDir, "test.db"));
        _serverRepo = new ServerRepository(_db);
        _settingsRepo = new SettingsRepository(_db);
        _tunnelRepo = new TunnelRepository(_db);
        _transfer = new WorkspaceTransferService(_serverRepo, _settingsRepo, _tunnelRepo);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public void FormatEndpoint_BracketsIpv6Only()
    {
        Assert.Equal("203.0.113.10:51820", TunnelOrchestrator.FormatEndpoint("203.0.113.10", 51820));
        Assert.Equal("de1.example.com:51820", TunnelOrchestrator.FormatEndpoint("de1.example.com", 51820));
        Assert.Equal("[2001:db8::1]:51820", TunnelOrchestrator.FormatEndpoint("2001:db8::1", 51820));
    }

    [Fact]
    public void ResolveOuterHost_StrictlyMatchesSelectedTransportWithoutFallback()
    {
        var domainOnly = new Server { Slug = "de1", Name = "DE", Domain = "de1.example.com" };
        Assert.Null(TunnelOrchestrator.ResolveOuterHost(domainOnly, TransportAddressFamily.Ipv4));
        Assert.Null(TunnelOrchestrator.ResolveOuterHost(domainOnly, TransportAddressFamily.Ipv6));
        Assert.Equal("de1.example.com", TunnelOrchestrator.ResolveOuterHost(domainOnly, TransportAddressFamily.Domain));

        var allSet = new Server
        {
            Slug = "nl1",
            Name = "NL",
            Domain = "nl1.example.com",
            Ipv4Address = "203.0.113.20",
            Ipv6Address = "2001:db8::20"
        };
        Assert.Equal("203.0.113.20", TunnelOrchestrator.ResolveOuterHost(allSet, TransportAddressFamily.Ipv4));
        Assert.Equal("2001:db8::20", TunnelOrchestrator.ResolveOuterHost(allSet, TransportAddressFamily.Ipv6));
        Assert.Equal("nl1.example.com", TunnelOrchestrator.ResolveOuterHost(allSet, TransportAddressFamily.Domain));
    }

    [Fact]
    public async Task TunnelRepo_AndTransferRoundTrip_PersistCorrectly()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1", Ipv6Address = "2001:db8::1" };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2", Ipv6Address = "2001:db8::2" };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var settings = await _settingsRepo.GetAsync();
        var draft = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, settings, []);
        await _tunnelRepo.UpsertAsync(draft);

        Assert.Contains(draft.SubnetIndex, await _tunnelRepo.GetUsedSubnetIndicesAsync());
        Assert.Contains(draft.InterfaceA, await _tunnelRepo.GetUsedInterfacesForServerAsync(sA.Id));
        Assert.Contains(draft.ListenPort, await _tunnelRepo.GetUsedPortsForServerAsync(sB.Id));
        Assert.Empty(await _tunnelRepo.GetUsedPortsForServerAsync(sA.Id));

        var json = await _transfer.ExportToJsonAsync();
        Assert.Contains(draft.InterfaceA, json);

        await _tunnelRepo.DeleteAsync(draft.Id);
        Assert.Empty(await _tunnelRepo.GetAllAsync());

        var summary = await _transfer.ImportFromJsonAsync(json);
        Assert.Equal(1, summary.TunnelsAdded);
        Assert.Single(await _tunnelRepo.GetAllAsync());
    }

    [Fact]
    public async Task CreateTunnelAsync_AToB_CreatesListenerFirstAndPersists()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1" };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2" };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeSshMasterClient();
        var orch = new TunnelOrchestrator(fake, _serverRepo, _tunnelRepo);
        var draft = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, settings, []);

        await orch.CreateTunnelAsync(draft, sA, sB, settings);

        Assert.Equal(2, fake.CreatedCalls.Count);
        Assert.Equal("nl1", fake.CreatedCalls[0].Slug); // listener interface first (no peer yet)
        Assert.Equal(draft.ListenPort, fake.CreatedCalls[0].Request.ListenPort);
        Assert.Null(fake.CreatedCalls[0].Request.PeerPublicKey);
        Assert.Null(fake.CreatedCalls[0].Request.Endpoint);

        Assert.Equal("de1", fake.CreatedCalls[1].Slug); // initiator interface second (no peer yet)
        Assert.Null(fake.CreatedCalls[1].Request.ListenPort);
        Assert.Null(fake.CreatedCalls[1].Request.PeerPublicKey);

        Assert.Equal(2, fake.SetPeerCalls.Count);
        Assert.Equal("nl1", fake.SetPeerCalls[0].Slug);
        Assert.Equal("pub-de1-wg-nl1-4o1=", fake.SetPeerCalls[0].Request.PeerPublicKey);
        Assert.Equal($"{draft.Ipv4AHost}/32", fake.SetPeerCalls[0].Request.PeerIpv4Allowed);
        Assert.Equal($"{draft.Ipv6AHost}/128", fake.SetPeerCalls[0].Request.PeerIpv6Allowed);
        Assert.Null(fake.SetPeerCalls[0].Request.Endpoint);

        Assert.Equal("de1", fake.SetPeerCalls[1].Slug);
        Assert.Equal("pub-nl1-wg-de1-4i1=", fake.SetPeerCalls[1].Request.PeerPublicKey);
        Assert.Equal($"2.2.2.2:{draft.ListenPort}", fake.SetPeerCalls[1].Request.Endpoint);
        Assert.Equal($"{draft.Ipv4BHost}/32", fake.SetPeerCalls[1].Request.PeerIpv4Allowed);
        Assert.Equal($"{draft.Ipv6BHost}/128", fake.SetPeerCalls[1].Request.PeerIpv6Allowed);

        Assert.Single(await _tunnelRepo.GetAllAsync());
        Assert.Empty(fake.DeletedCalls);
    }

    [Fact]
    public async Task CreateTunnelAsync_SecondSideFails_RollsBackFirstSide()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1" };
        var sB = new Server { Slug = "nl1", Name = "NL", Ipv4Address = "2.2.2.2" };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeSshMasterClient { FailCreateOnSlug = "de1" };
        var orch = new TunnelOrchestrator(fake, _serverRepo, _tunnelRepo);
        var draft = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, settings, []);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            orch.CreateTunnelAsync(draft, sA, sB, settings));

        Assert.Contains("откачены", ex.Message);
        Assert.Contains(fake.DeletedCalls, d => d.Slug == "nl1" && d.Iface == draft.InterfaceB);
        Assert.Empty(await _tunnelRepo.GetAllAsync());
    }

    [Fact]
    public async Task CreateTunnelAsync_SetPeerFails_RollsBackBothSides()
    {
        await _db.InitializeAsync();
        var sA = new Server { Slug = "de1", Name = "DE", Ipv4Address = "1.1.1.1" };
        var sB = new Server { Slug = "mt1", Name = "MT", Ipv4Address = "2.2.2.2", SshHost = "1.1.1.1", Backend = ServerBackend.MikroTik };
        await _serverRepo.UpsertAsync(sA);
        await _serverRepo.UpsertAsync(sB);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeSshMasterClient { FailSetPeerOnSlug = "de1" };
        var orch = new TunnelOrchestrator(fake, _serverRepo, _tunnelRepo);
        var draft = TunnelOrchestrator.BuildDraft(sA, sB, TunnelDirection.AToB, TransportAddressFamily.Ipv4, settings, []);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            orch.CreateTunnelAsync(draft, sA, sB, settings));

        Assert.Contains("откачены", ex.Message);
        Assert.Contains(fake.DeletedCalls, d => d.Slug == "mt1" && d.Iface == draft.InterfaceB);
        Assert.Contains(fake.DeletedCalls, d => d.Slug == "de1" && d.Iface == draft.InterfaceA);
        Assert.Empty(await _tunnelRepo.GetAllAsync());
    }

    private sealed class FakeSshMasterClient : ISshMasterClient
    {
        public event Action<CommandLogEntry>? CommandLogged { add { } remove { } }

        public string? FailCreateOnSlug { get; set; }
        public string? FailSetPeerOnSlug { get; set; }
        public List<(string Slug, WgCreateRequest Request)> CreatedCalls { get; } = [];
        public List<(string Slug, WgSetPeerRequest Request)> SetPeerCalls { get; } = [];
        public List<(string Slug, string Iface)> DeletedCalls { get; } = [];

        public Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ServerInfoResult { Ok = true, Version = "0.3.0" });

        public Task<SelfUpdateResult> SelfUpdateAsync(Server server, AppSettings settings, string? refName = null, CancellationToken ct = default) =>
            Task.FromResult(new SelfUpdateResult { Ok = true, PreviousVersion = "0.2.0", NewVersion = "0.3.0" });

        public Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgKeyEnsureResult { Ok = true, Created = true, PublicKey = $"pub-{server.Slug}=" });

        public Task<WgCreateResult> CreateWgInterfaceAsync(Server server, AppSettings settings, WgCreateRequest request, CancellationToken ct = default)
        {
            CreatedCalls.Add((server.Slug, request));
            if (server.Slug == FailCreateOnSlug)
                throw new InvalidOperationException("simulated wg-quick failure");

            return Task.FromResult(new WgCreateResult
            {
                Ok = true,
                InterfaceName = request.InterfaceName,
                ListenPort = request.ListenPort ?? 0,
                PublicKey = $"pub-{server.Slug}-{request.InterfaceName}="
            });
        }

        public Task<WgSetPeerResult> SetWgPeerAsync(Server server, AppSettings settings, WgSetPeerRequest request, CancellationToken ct = default)
        {
            SetPeerCalls.Add((server.Slug, request));
            if (server.Slug == FailSetPeerOnSlug)
                throw new InvalidOperationException("simulated set-peer failure");

            return Task.FromResult(new WgSetPeerResult
            {
                Ok = true,
                InterfaceName = request.InterfaceName,
                PeerPublicKey = request.PeerPublicKey,
                ReloadedLive = true
            });
        }

        public Task<WgDeleteResult> DeleteWgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default)
        {
            DeletedCalls.Add((server.Slug, interfaceName));
            return Task.FromResult(new WgDeleteResult { Ok = true, InterfaceName = interfaceName, Deleted = true });
        }

        public Task<WgStatusResult> GetWgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgStatusResult { Ok = true, WgInstalled = true, Interfaces = [] });

        public Task<WgKeyEnsureResult> EnsureAwgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgKeyEnsureResult { Ok = true, Created = true, PublicKey = $"awg-pub-{server.Slug}=" });

        public Task<WgIngressSyncResult> SyncAwgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default) =>
            Task.FromResult(new WgIngressSyncResult { Ok = true, InterfaceName = request.InterfaceName, ListenPort = request.ListenPort, PeerCount = request.Peers.Count });

        public Task<WgDeleteResult> DeleteAwgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default) =>
            Task.FromResult(new WgDeleteResult { Ok = true, InterfaceName = interfaceName, Deleted = true });

        public Task<AwgStatusResult> GetAwgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new AwgStatusResult { Ok = true, AwgInstalled = true, Interfaces = [] });

        public Task<WgSetTransitResult> SetWgTransitAsync(Server server, AppSettings settings, string interfaceName, bool enabled, string? peerIpv4Allowed = null, string? peerIpv6Allowed = null, CancellationToken ct = default) =>
            Task.FromResult(new WgSetTransitResult { Ok = true, InterfaceName = interfaceName, Transit = enabled, Changed = true });

        public Task<WgIngressSyncResult> SyncWgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default) =>
            Task.FromResult(new WgIngressSyncResult { Ok = true, InterfaceName = request.InterfaceName, ListenPort = request.ListenPort, PeerCount = request.Peers.Count });

        public Task<RouteSyncResult> SyncRoutesAsync(Server server, AppSettings settings, string manifest, CancellationToken ct = default) =>
            Task.FromResult(new RouteSyncResult { Ok = true });

        public Task<RouteStatusResult> GetRouteStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new RouteStatusResult { Ok = true });

        public Task<RouteClearResult> ClearRoutesAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new RouteClearResult { Ok = true, Cleared = true });

        public Task<PingResult> PingAsync(Server server, AppSettings settings, string targetIp, int count = 2, CancellationToken ct = default) =>
            Task.FromResult(new PingResult { Ok = true, Target = targetIp, Reachable = true, AvgRttMs = 15.2, PacketLossPct = 0 });

        public Task<Iperf3ServerStartResult> StartIperf3ServerAsync(Server server, AppSettings settings, string bindIp, int port, int timeoutSec, CancellationToken ct = default) =>
            Task.FromResult(new Iperf3ServerStartResult { Ok = true, Pid = 123, Bind = bindIp, Port = port, TimeoutSec = timeoutSec });

        public Task<string> RunIperf3ClientAsync(Server server, AppSettings settings, Iperf3ClientRequest request, CancellationToken ct = default) =>
            Task.FromResult("""{"end":{"sum_received":{"bits_per_second":500000000},"sum_sent":{"retransmits":0}}}""");
    }
}
