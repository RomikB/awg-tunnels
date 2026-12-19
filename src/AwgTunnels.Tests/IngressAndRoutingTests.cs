using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class IngressAndRoutingTests : IDisposable
{
    private readonly string _dbPath;
    private readonly AppDatabase _db;
    private readonly ServerRepository _serverRepo;
    private readonly TunnelRepository _tunnelRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly IngressRepository _ingressRepo;
    private readonly RouteChainRepository _routeRepo;

    public IngressAndRoutingTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"awg-test-ing-{Guid.NewGuid():N}.db");
        _db = new AppDatabase(_dbPath);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _serverRepo = new ServerRepository(_db);
        _tunnelRepo = new TunnelRepository(_db);
        _settingsRepo = new SettingsRepository(_db);
        _ingressRepo = new IngressRepository(_db);
        _routeRepo = new RouteChainRepository(_db);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Fact]
    public async Task InitializeAsync_MigratesLegacyDatabaseAddingNewColumnsAndTables()
    {
        var legacyPath = Path.Combine(Path.GetTempPath(), $"awg-test-legacy-{Guid.NewGuid():N}.db");
        try
        {
            var legacyDb = new AppDatabase(legacyPath);
            await using (var conn = await legacyDb.OpenConnectionAsync())
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE servers (
                        id TEXT PRIMARY KEY,
                        slug TEXT NOT NULL UNIQUE,
                        name TEXT NOT NULL,
                        domain TEXT NULL,
                        ipv4_address TEXT NULL,
                        ipv6_address TEXT NULL,
                        ssh_host TEXT NULL,
                        ssh_port INTEGER NOT NULL DEFAULT 22,
                        wg_public_key TEXT NULL,
                        awg_public_key TEXT NULL,
                        master_version TEXT NULL,
                        os_name TEXT NULL,
                        kernel_version TEXT NULL,
                        has_wg INTEGER NOT NULL DEFAULT 0,
                        has_wg_quick INTEGER NOT NULL DEFAULT 0,
                        has_awg INTEGER NOT NULL DEFAULT 0,
                        has_iperf3 INTEGER NOT NULL DEFAULT 0,
                        notes TEXT NULL,
                        last_checked_utc TEXT NULL,
                        created_utc TEXT NOT NULL
                    );
                    CREATE TABLE tunnels (
                        id TEXT PRIMARY KEY,
                        server_a_id TEXT NOT NULL,
                        server_b_id TEXT NOT NULL,
                        protocol INTEGER NOT NULL DEFAULT 0,
                        transport_family INTEGER NOT NULL DEFAULT 0,
                        direction INTEGER NOT NULL DEFAULT 0,
                        interface_a TEXT NOT NULL,
                        interface_b TEXT NOT NULL,
                        subnet_index INTEGER NOT NULL UNIQUE,
                        ipv4_subnet TEXT NOT NULL,
                        ipv4_a TEXT NOT NULL,
                        ipv4_b TEXT NOT NULL,
                        ipv6_subnet TEXT NOT NULL,
                        ipv6_a TEXT NOT NULL,
                        ipv6_b TEXT NOT NULL,
                        listen_port INTEGER NOT NULL DEFAULT 0,
                        comment TEXT NULL,
                        created_utc TEXT NOT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            await legacyDb.InitializeAsync();
            var sRepo = new ServerRepository(legacyDb);
            var tRepo = new TunnelRepository(legacyDb);
            Assert.Empty(await sRepo.GetAllAsync());
            Assert.Empty(await tRepo.GetAllAsync());
            Assert.Empty(await new IngressRepository(legacyDb).GetAllNodesAsync());
            Assert.Empty(await new RouteChainRepository(legacyDb).GetAllAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(legacyPath))
                File.Delete(legacyPath);
        }
    }

    [Fact]
    public async Task IngressAndRoutingOrchestrators_SyncPeersEnableTransitAndApplyManifest()
    {
        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1", HasWg = true, HasWgQuick = true, HasNft = true };
        var s2 = new Server { Slug = "s2", Name = "S2", Ipv4Address = "2.2.2.2", HasWg = true, HasWgQuick = true, HasNft = true };
        await _serverRepo.UpsertAsync(s1);
        await _serverRepo.UpsertAsync(s2);

        var t12 = new Tunnel
        {
            ServerAId = s1.Id,
            ServerBId = s2.Id,
            InterfaceA = "wg-s2-4o1",
            InterfaceB = "wg-s1-4i1",
            SubnetIndex = 0,
            Ipv4Subnet = "10.200.0.0/30",
            Ipv4A = "10.200.0.1/30",
            Ipv4B = "10.200.0.2/30",
            Ipv6Subnet = "fd42::1:0/126",
            Ipv6A = "fd42::1:1/126",
            Ipv6B = "fd42::1:2/126",
            ListenPort = 51820,
            IsTransit = false
        };
        await _tunnelRepo.UpsertAsync(t12);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo);
        var routeOrch = new RoutingOrchestrator(fake, _serverRepo, _tunnelRepo, _ingressRepo, _routeRepo);

        var node = IngressOrchestrator.BuildNodeDraft(s1, TunnelProtocol.WireGuard, TransportAddressFamily.Ipv4, settings, [t12], []);
        await ingOrch.SyncNodeAsync(node, s1, settings);

        var client = IngressOrchestrator.BuildClientDraft(node, "phone", []);
        await ingOrch.SaveClientAndSyncAsync(node, client, s1, settings);

        Assert.Equal(2, fake.IngressSyncCalls.Count);
        Assert.Empty(fake.IngressSyncCalls[0].Peers);
        Assert.Single(fake.IngressSyncCalls[1].Peers);
        Assert.Equal(client.PublicKey, fake.IngressSyncCalls[1].Peers[0].PublicKey);

        var chain = new RouteChain
        {
            IngressNodeId = node.Id,
            Name = "S1->S2",
            ExitIpv6Enabled = true,
            IsEnabled = true,
            Hops = [new RouteHop { HopOrder = 0, TunnelId = t12.Id, FromServerId = s1.Id, ToServerId = s2.Id }]
        };
        await _routeRepo.UpsertAsync(chain);

        var summary = await routeOrch.ApplyAllRoutesAsync(settings);
        Assert.Equal(1, summary.TransitTunnelsEnabled);
        Assert.Equal(2, summary.AppliedServers);
        Assert.Equal(2, fake.TransitCalls.Count);
        Assert.True((await _tunnelRepo.GetByIdAsync(t12.Id))!.IsTransit);
        Assert.Contains(fake.RouteSyncCalls, c => c.Slug == "s1" && c.Manifest.Contains("FORWARD"));
        Assert.Contains(fake.RouteSyncCalls, c => c.Slug == "s2" && c.Manifest.Contains("EXIT"));
    }

    [Fact]
    public async Task WorkspaceTransfer_ExportsV2WithoutSecretsAndImportsV1Cleanly()
    {
        var transfer = new WorkspaceTransferService(_serverRepo, _settingsRepo, _tunnelRepo, _ingressRepo, _routeRepo);

        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1" };
        await _serverRepo.UpsertAsync(s1);
        var node = new IngressNode
        {
            ServerId = s1.Id,
            InterfaceName = "wg-in-1",
            ListenPort = 51850,
            SubnetIndex = 0,
            Ipv4Subnet = "10.210.1.0/24",
            Ipv4Gateway = "10.210.1.1/24",
            Ipv6Subnet = "fd42:0:0:8001::/64",
            Ipv6Gateway = "fd42:0:0:8001::1/64"
        };
        await _ingressRepo.UpsertNodeAsync(node);
        var (priv, pub) = WgKeyGenerator.GenerateKeyPair();
        var client = new IngressClient
        {
            IngressNodeId = node.Id,
            Name = "laptop",
            PrivateKey = priv,
            PublicKey = pub,
            HostIndex = 2,
            Ipv4Address = "10.210.1.2/32",
            Ipv6Address = "fd42:0:0:8001::2/128"
        };
        await _ingressRepo.UpsertClientAsync(client);
        await _routeRepo.UpsertAsync(new RouteChain { IngressNodeId = node.Id, Name = "Direct" });

        // Export without secrets strips client private key
        var jsonNoSecrets = await transfer.ExportToJsonAsync(includeSecrets: false);
        Assert.Contains("\"schemaVersion\": 2", jsonNoSecrets);
        Assert.DoesNotContain(priv, jsonNoSecrets);

        // Re-importing without private key preserves existing local private key
        var summary = await transfer.ImportFromJsonAsync(jsonNoSecrets);
        Assert.Equal(1, summary.IngressNodesUpdated);
        Assert.Equal(1, summary.IngressClientsUpdated);
        Assert.Equal(1, summary.RouteChainsUpdated);
        Assert.Equal(priv, (await _ingressRepo.GetClientByIdAsync(client.Id))!.PrivateKey);

        // Legacy v1 JSON still imports cleanly
        var v1Json = """{"schemaVersion":1,"servers":[{"slug":"s2","name":"S2","ipv4Address":"2.2.2.2"}],"tunnels":[]}""";
        var v1Summary = await transfer.ImportFromJsonAsync(v1Json);
        Assert.Equal(1, v1Summary.ServersAdded);
    }

    private sealed class FakeRoutingSshClient : ISshMasterClient
    {
        public event Action<CommandLogEntry>? CommandLogged { add { } remove { } }
        public List<WgIngressSyncRequest> IngressSyncCalls { get; } = [];
        public List<(string Slug, string Iface, bool Enabled)> TransitCalls { get; } = [];
        public List<(string Slug, string Manifest)> RouteSyncCalls { get; } = [];

        public Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ServerInfoResult { Ok = true, Version = "0.5.0" });
        public Task<SelfUpdateResult> SelfUpdateAsync(Server server, AppSettings settings, string? refName = null, CancellationToken ct = default) =>
            Task.FromResult(new SelfUpdateResult { Ok = true });
        public Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgKeyEnsureResult { Ok = true, Created = true, PublicKey = $"pub-{server.Slug}=" });
        public Task<WgCreateResult> CreateWgInterfaceAsync(Server server, AppSettings settings, WgCreateRequest request, CancellationToken ct = default) =>
            Task.FromResult(new WgCreateResult { Ok = true, InterfaceName = request.InterfaceName });
        public Task<WgSetTransitResult> SetWgTransitAsync(Server server, AppSettings settings, string interfaceName, bool enabled, string? peerIpv4Allowed = null, string? peerIpv6Allowed = null, CancellationToken ct = default)
        {
            TransitCalls.Add((server.Slug, interfaceName, enabled));
            return Task.FromResult(new WgSetTransitResult { Ok = true, InterfaceName = interfaceName, Transit = enabled, Changed = true });
        }
        public Task<WgIngressSyncResult> SyncWgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default)
        {
            IngressSyncCalls.Add(request);
            return Task.FromResult(new WgIngressSyncResult { Ok = true, InterfaceName = request.InterfaceName, ListenPort = request.ListenPort, PeerCount = request.Peers.Count });
        }
        public Task<WgDeleteResult> DeleteWgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default) =>
            Task.FromResult(new WgDeleteResult { Ok = true, InterfaceName = interfaceName, Deleted = true });
        public Task<WgStatusResult> GetWgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgStatusResult { Ok = true, WgInstalled = true });
        public Task<RouteSyncResult> SyncRoutesAsync(Server server, AppSettings settings, string manifest, CancellationToken ct = default)
        {
            RouteSyncCalls.Add((server.Slug, manifest));
            return Task.FromResult(new RouteSyncResult { Ok = true });
        }
        public Task<RouteStatusResult> GetRouteStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new RouteStatusResult { Ok = true });
        public Task<RouteClearResult> ClearRoutesAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new RouteClearResult { Ok = true, Cleared = true });
        public Task<PingResult> PingAsync(Server server, AppSettings settings, string targetIp, int count = 2, CancellationToken ct = default) =>
            Task.FromResult(new PingResult { Ok = true, Target = targetIp, Reachable = true });
        public Task<Iperf3ServerStartResult> StartIperf3ServerAsync(Server server, AppSettings settings, string bindIp, int port, int timeoutSec, CancellationToken ct = default) =>
            Task.FromResult(new Iperf3ServerStartResult { Ok = true });
        public Task<string> RunIperf3ClientAsync(Server server, AppSettings settings, Iperf3ClientRequest request, CancellationToken ct = default) =>
            Task.FromResult("{}");
    }
}
