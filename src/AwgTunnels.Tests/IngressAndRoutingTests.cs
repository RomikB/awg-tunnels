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

    [Fact]
    public async Task AwgObfuscationParams_ValidatesV31AndV20_AndSettingsRoundTrip()
    {
        var customSettings = new AppSettings
        {
            DefaultAwgVersion = AwgVersion.V2_0,
            AwgJcMin = 4,
            AwgJcMax = 7,
            AwgJminMin = 30,
            AwgJminMax = 60,
            AwgJmaxMin = 150,
            AwgJmaxMax = 250,
            AwgSPaddingMin = 20,
            AwgSPaddingMax = 50,
            AwgS4Min = 14,
            AwgS4Max = 22,
            DefaultAwgMtu = 1340,
            AwgDefaultI1 = AwgObfuscationParams.PresetDnsI1
        };
        await _settingsRepo.SaveAsync(customSettings);
        var loaded = await _settingsRepo.GetAsync();
        Assert.Equal(AwgVersion.V2_0, loaded.DefaultAwgVersion);
        Assert.Equal(4, loaded.AwgJcMin);
        Assert.Equal(1340, loaded.DefaultAwgMtu);
        Assert.Equal(AwgObfuscationParams.PresetDnsI1, loaded.AwgDefaultI1);

        // Random generation for both 3.1 (default) and 2.0 must always pass validation
        for (var i = 0; i < 15; i++)
        {
            var p31 = AwgObfuscationParams.GenerateRandom(AwgVersion.V3_1);
            Assert.Equal(AwgVersion.V3_1, p31.Version);
            Assert.NotNull(p31.HeaderProtectionKey);
            Assert.Equal("1", p31.H1);
            Assert.Equal("4", p31.H4);
            Assert.True(p31.S1 >= 12 && p31.S2 >= 12 && p31.S3 >= 12 && p31.S4 >= 12);
            Assert.Empty(p31.Validate());

            var p20 = AwgObfuscationParams.GenerateRandom(AwgVersion.V2_0, loaded);
            Assert.Equal(AwgVersion.V2_0, p20.Version);
            Assert.Null(p20.HeaderProtectionKey);
            Assert.Contains('-', p20.H1);
            Assert.Equal(AwgObfuscationParams.PresetDnsI1, p20.I1);
            Assert.Empty(p20.Validate());
        }

        var invalidV31 = new AwgObfuscationParams
        {
            Version = AwgVersion.V3_1,
            Jc = 4,
            Jmin = 40,
            Jmax = 120,
            S1 = 20,
            S2 = 76, // S1 + 56 == S2
            S3 = 16,
            S4 = 8,  // < 12 forbidden with HeaderProtectionKey
            H1 = "1",
            H2 = "2",
            H3 = "3",
            H4 = "4",
            HeaderProtectionKey = null
        };
        var e31 = invalidV31.Validate();
        Assert.Contains(e31, e => e.Contains("HeaderProtectionKey"));
        Assert.Contains(e31, e => e.Contains("не менее 12"));
        Assert.Contains(e31, e => e.Contains("S1 + 56"));

        var invalidV20 = new AwgObfuscationParams
        {
            Version = AwgVersion.V2_0,
            Jc = 4,
            Jmin = 100,
            Jmax = 50,
            S1 = 20,
            S2 = 30,
            S3 = 16,
            S4 = 12,
            H1 = "1000-2000",
            H2 = "1500-2500", // overlaps H1
            H3 = "3",         // < 5 forbidden in 2.0
            H4 = "4000-5000"
        };
        var e20 = invalidV20.Validate();
        Assert.Contains(e20, e => e.Contains("Jmax"));
        Assert.Contains(e20, e => e.Contains("пересекаться"));
        Assert.Contains(e20, e => e.Contains("H3"));
    }

    [Fact]
    public async Task AmneziaWgIngress_SyncsWithParamsBuildsConfigAndRoutesOverWgTunnel()
    {
        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1", HasWg = true, HasWgQuick = true, HasAwg = true, HasAwgQuick = true, HasNft = true };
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
            ListenPort = 51820
        };
        await _tunnelRepo.UpsertAsync(t12);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo);
        var routeOrch = new RoutingOrchestrator(fake, _serverRepo, _tunnelRepo, _ingressRepo, _routeRepo);

        var awgNode = IngressOrchestrator.BuildNodeDraft(s1, TunnelProtocol.AmneziaWg, TransportAddressFamily.Ipv4, settings, [t12], []);
        Assert.StartsWith("awg-in-", awgNode.InterfaceName);
        Assert.NotNull(awgNode.AwgParamsJson);

        await ingOrch.SyncNodeAsync(awgNode, s1, settings);
        Assert.Equal("awg-pub-s1=", s1.AwgPublicKey);

        var client = IngressOrchestrator.BuildClientDraft(awgNode, "awg-phone", []);
        await ingOrch.SaveClientAndSyncAsync(awgNode, client, s1, settings);

        Assert.Equal(2, fake.AwgIngressSyncCalls.Count);
        Assert.NotNull(fake.AwgIngressSyncCalls[1].AwgParams);
        Assert.Single(fake.AwgIngressSyncCalls[1].Peers);

        var conf = ClientConfigBuilder.Build(awgNode, client, s1);
        Assert.Contains("PublicKey = awg-pub-s1=", conf);
        Assert.Contains("Jc = ", conf);
        Assert.Contains("H4 = ", conf);

        await _routeRepo.UpsertAsync(new RouteChain
        {
            IngressNodeId = awgNode.Id,
            Name = "AWG->WG->S2",
            ExitIpv6Enabled = true,
            Hops = [new RouteHop { HopOrder = 0, TunnelId = t12.Id, FromServerId = s1.Id, ToServerId = s2.Id }]
        });

        var summary = await routeOrch.ApplyAllRoutesAsync(settings);
        Assert.Equal(2, summary.AppliedServers);
        Assert.Contains(fake.RouteSyncCalls, c => c.Slug == "s1" && c.Manifest.Contains(awgNode.InterfaceName));
        Assert.Contains(fake.RouteSyncCalls, c => c.Slug == "s2" && c.Manifest.Contains("EXIT"));
    }

    [Fact]
    public void BuildAwgIngressSyncArgs_OmitsClientOnlyJunkAndIncludesAwg31Flags()
    {
        var req = new WgIngressSyncRequest
        {
            InterfaceName = "awg-in-1",
            GatewayIpv4Cidr = "10.210.1.1/24",
            GatewayIpv6Cidr = "fd42::8001::1/64",
            ListenPort = 51855,
            AwgParams = new AwgObfuscationParams
            {
                Version = AwgVersion.V3_1,
                Jc = 4,
                Jmin = 40,
                Jmax = 180,
                S1 = 20,
                S2 = 30,
                S3 = 18,
                S4 = 14,
                H1 = "1",
                H2 = "2",
                H3 = "3",
                H4 = "4",
                HeaderProtectionKey = AwgObfuscationParams.GenerateHeaderProtectionKey(),
                RandomTrailers = true,
                DisableCookies = true,
                ContentPaddingAddition = "10-100",
                I1 = AwgObfuscationParams.PresetQuicI1
            }
        };

        var args = SshMasterClient.BuildAwgIngressSyncArgs(req);

        Assert.DoesNotContain("--jc", args);
        Assert.DoesNotContain("--jmin", args);
        Assert.DoesNotContain("--jmax", args);
        Assert.DoesNotContain("--i1", args);
        Assert.Contains("--random-trailers on", args);
        Assert.Contains("--disable-cookies on", args);
        Assert.Contains("--content-padding-addition '10-100'", args);
        Assert.Contains("--header-protection-key", args);
    }

    [Fact]
    public async Task Awg31OptionsAndClientOverrides_ValidateAndPersistInSqlite()
    {
        var badV20 = new AwgObfuscationParams
        {
            Version = AwgVersion.V2_0,
            Jc = 0,
            S1 = 20,
            S2 = 30,
            S3 = 18,
            S4 = 14,
            H1 = "1000-2000",
            H2 = "3000-4000",
            H3 = "5000-6000",
            H4 = "7000-8000",
            RandomTrailers = true,
            DisableCookies = true,
            ContentPaddingAddition = "10-50"
        };
        Assert.Contains(badV20.Validate(), e => e.Contains("RandomTrailers"));

        var badPadding = AwgObfuscationParams.GenerateRandom(AwgVersion.V3_1);
        badPadding.ContentPaddingAddition = "200-100";
        Assert.Contains(badPadding.Validate(), e => e.Contains("ContentPaddingAddition"));

        badPadding.ContentPaddingAddition = "2000";
        Assert.Contains(badPadding.Validate(), e => e.Contains("ContentPaddingAddition"));

        var badOverride = new AwgClientOverrides { Jc = 3, Jmin = 200, Jmax = 100 };
        Assert.Contains(badOverride.Validate(AwgVersion.V3_1), e => e.Contains("Jmax"));

        var settings = await _settingsRepo.GetAsync();
        settings.AwgDefaultRandomTrailers = true;
        settings.AwgDefaultDisableCookies = true;
        settings.AwgDefaultContentPaddingAddition = "16-64";
        await _settingsRepo.SaveAsync(settings);

        var loadedSettings = await _settingsRepo.GetAsync();
        Assert.True(loadedSettings.AwgDefaultRandomTrailers);
        Assert.True(loadedSettings.AwgDefaultDisableCookies);
        Assert.Equal("16-64", loadedSettings.AwgDefaultContentPaddingAddition);

        var generated = AwgObfuscationParams.GenerateRandom(AwgVersion.V3_1, loadedSettings);
        Assert.True(generated.RandomTrailers);
        Assert.True(generated.DisableCookies);
        Assert.Equal("16-64", generated.ContentPaddingAddition);
        Assert.Empty(generated.Validate());

        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1" };
        await _serverRepo.UpsertAsync(s1);
        var node = IngressOrchestrator.BuildNodeDraft(s1, TunnelProtocol.AmneziaWg, TransportAddressFamily.Ipv4, loadedSettings, [], []);
        await _ingressRepo.UpsertNodeAsync(node);

        var ovJson = new AwgClientOverrides { Jc = 0, I1 = AwgObfuscationParams.PresetDnsI1, ContentPaddingAddition = "32-96" }.ToJson();
        var client = IngressOrchestrator.BuildClientDraft(node, "custom-dev", []);
        client.AwgClientOverridesJson = ovJson;
        await _ingressRepo.UpsertClientAsync(client);

        var reloaded = await _ingressRepo.GetClientByIdAsync(client.Id);
        Assert.NotNull(reloaded);
        var parsedOv = AwgClientOverrides.TryParse(reloaded!.AwgClientOverridesJson);
        Assert.NotNull(parsedOv);
        Assert.Equal(0, parsedOv!.Jc);
        Assert.Equal(AwgObfuscationParams.PresetDnsI1, parsedOv.I1);
        Assert.Equal("32-96", parsedOv.ContentPaddingAddition);
    }

    [Fact]
    public async Task SyncNodeAndRecalculateAsync_UpdatesClientsAndMarksRoutesPendingOnSubnetChange()
    {
        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1", HasWg = true, HasWgQuick = true };
        await _serverRepo.UpsertAsync(s1);

        var settings = await _settingsRepo.GetAsync();
        settings.Ipv6PoolPrefix = "fd42:aaaa:bbbb:0100::/56";
        settings.IngressIpv6PoolPrefix = "fd42:aaaa:bbbb:0200::/56";
        await _settingsRepo.SaveAsync(settings);

        var loadedSettings = await _settingsRepo.GetAsync();
        Assert.Equal("fd42:aaaa:bbbb:0100::/56", loadedSettings.Ipv6PoolPrefix);
        Assert.Equal("fd42:aaaa:bbbb:0200::/56", loadedSettings.IngressIpv6PoolPrefix);

        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo, _routeRepo);

        var node = IngressOrchestrator.BuildNodeDraft(s1, TunnelProtocol.WireGuard, TransportAddressFamily.Ipv4, loadedSettings, [], []);
        await ingOrch.SyncNodeAndRecalculateAsync(node, s1, loadedSettings);

        var client = IngressOrchestrator.BuildClientDraft(node, "phone", []);
        client.Ipv6Address = "fd42:aaaa:bbbb:201::beef/128";
        await ingOrch.SaveClientAndSyncAsync(node, client, s1, loadedSettings);

        var chain = new RouteChain
        {
            IngressNodeId = node.Id,
            Name = "Direct",
            IsEnabled = true,
            LastAppliedUtc = DateTimeOffset.UtcNow
        };
        await _routeRepo.UpsertAsync(chain);

        // Change node subnet (both IPv4 and IPv6)
        var edited = node.Clone();
        edited.Ipv4Subnet = "10.210.20.0/24";
        edited.Ipv4Gateway = "10.210.20.1/24";
        edited.Ipv6Subnet = "fd42:cccc:dddd:ee05::/64";
        edited.Ipv6Gateway = "fd42:cccc:dddd:ee05::1/64";

        var outcome = await ingOrch.SyncNodeAndRecalculateAsync(edited, s1, loadedSettings, recalculateClientsOnSubnetChange: true);

        Assert.True(outcome.SubnetChanged);
        Assert.Single(outcome.UpdatedClients);
        Assert.Equal(1, outcome.RoutesMarkedPending);

        // Server received the recalculated peer addresses immediately in the same sync call
        var pushed = fake.IngressSyncCalls[^1];
        Assert.Equal("10.210.20.1/24", pushed.GatewayIpv4Cidr);
        Assert.Equal("fd42:cccc:dddd:ee05::1/64", pushed.GatewayIpv6Cidr);
        Assert.Single(pushed.Peers);
        Assert.Equal("10.210.20.2/32", pushed.Peers[0].Ipv4Allowed);
        Assert.Equal("fd42:cccc:dddd:ee05::beef/128", pushed.Peers[0].Ipv6Allowed);

        // DB persisted updated client & marked route chain pending
        var reloadedClient = await _ingressRepo.GetClientByIdAsync(client.Id);
        Assert.Equal("10.210.20.2/32", reloadedClient!.Ipv4Address);
        Assert.Equal("fd42:cccc:dddd:ee05::beef/128", reloadedClient.Ipv6Address);

        var reloadedChain = await _routeRepo.GetByIdAsync(chain.Id);
        Assert.Null(reloadedChain!.LastAppliedUtc);
    }

    [Fact]
    public async Task IngressPresharedKey_GeneratedWhenEnabledPersistedExportedAndSentInPayload()
    {
        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1", HasWg = true, HasWgQuick = true };
        await _serverRepo.UpsertAsync(s1);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo, _routeRepo);

        var node = IngressOrchestrator.BuildNodeDraft(s1, TunnelProtocol.WireGuard, TransportAddressFamily.Ipv4, settings, [], []);
        node.UsePresharedKeys = true;
        await ingOrch.SyncNodeAndRecalculateAsync(node, s1, settings);

        var reloadedNode = await _ingressRepo.GetNodeByIdAsync(node.Id);
        Assert.True(reloadedNode!.UsePresharedKeys);

        var client = IngressOrchestrator.BuildClientDraft(reloadedNode, "secure-phone", []);
        Assert.True(WgKeyGenerator.IsValidKey32(client.PresharedKey));

        await ingOrch.SaveClientAndSyncAsync(reloadedNode, client, s1, settings);
        Assert.Equal(client.PresharedKey, fake.IngressSyncCalls[^1].Peers[0].PresharedKey);

        var payload = SshMasterClient.BuildIngressPeersPayload(fake.IngressSyncCalls[^1].Peers);
        Assert.Contains($" psk={client.PresharedKey}", payload);

        // Export without secrets strips PSK; re-import preserves local PSK
        var transfer = new WorkspaceTransferService(_serverRepo, _settingsRepo, _tunnelRepo, _ingressRepo, _routeRepo);
        var jsonNoSecrets = await transfer.ExportToJsonAsync(includeSecrets: false);
        Assert.DoesNotContain(client.PresharedKey!, jsonNoSecrets);

        await transfer.ImportFromJsonAsync(jsonNoSecrets);
        var reloadedClient = await _ingressRepo.GetClientByIdAsync(client.Id);
        Assert.Equal(client.PresharedKey, reloadedClient!.PresharedKey);
    }

    [Fact]
    public async Task TunnelLastPing_PersistsAndFormatsCorrectly()
    {
        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1" };
        var s2 = new Server { Slug = "s2", Name = "S2", Ipv4Address = "2.2.2.2" };
        await _serverRepo.UpsertAsync(s1);
        await _serverRepo.UpsertAsync(s2);

        var t = new Tunnel
        {
            ServerAId = s1.Id,
            ServerBId = s2.Id,
            InterfaceA = "wg-s2-4o1",
            InterfaceB = "wg-s1-4i1",
            SubnetIndex = 0,
            Ipv4Subnet = "10.200.0.0/30",
            Ipv4A = "10.200.0.1/30",
            Ipv4B = "10.200.0.2/30",
            Ipv6Subnet = "fd42::/126",
            Ipv6A = "fd42::1/126",
            Ipv6B = "fd42::2/126",
            ListenPort = 51820
        };
        await _tunnelRepo.UpsertAsync(t);
        Assert.Null((await _tunnelRepo.GetByIdAsync(t.Id))!.FormatLastPing());

        var ts = DateTimeOffset.UtcNow;
        await _tunnelRepo.UpdateLastPingAsync(t.Id, 18.4, null, ts);

        var reloaded = await _tunnelRepo.GetByIdAsync(t.Id);
        Assert.Equal(18.4, reloaded!.LastPingV4Ms);
        Assert.Null(reloaded.LastPingV6Ms);
        Assert.Equal("v4:18.4ms · v6:fail", reloaded.FormatLastPing());
    }

    [Fact]
    public async Task OutboundInitiatorIngress_SupportsWgAndAwgWithoutLocalPortAndSendsInitiatorObfuscation()
    {
        var s1 = new Server { Slug = "s1", Name = "S1", Ipv4Address = "1.1.1.1", HasWg = true, HasWgQuick = true, HasAwg = true, HasAwgQuick = true };
        await _serverRepo.UpsertAsync(s1);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo, _routeRepo);

        var awgOutbound = IngressOrchestrator.BuildNodeDraft(
            s1,
            TunnelProtocol.AmneziaWg,
            TransportAddressFamily.Ipv4,
            settings,
            [],
            [],
            IngressDirection.OutboundInitiator);

        Assert.Equal(IngressDirection.OutboundInitiator, awgOutbound.Direction);
        Assert.Equal(0, awgOutbound.ListenPort);
        Assert.StartsWith("awg-in-", awgOutbound.InterfaceName);

        var awgParams = AwgObfuscationParams.TryParse(awgOutbound.AwgParamsJson)!;
        awgParams.Jc = 4;
        awgParams.Jmin = 40;
        awgParams.Jmax = 120;
        awgParams.I1 = AwgObfuscationParams.PresetQuicI1;
        awgParams.DisableCookies = true;
        awgOutbound.AwgParamsJson = awgParams.ToJson();

        await ingOrch.SyncNodeAndRecalculateAsync(awgOutbound, s1, settings);

        var peer = IngressOrchestrator.BuildClientDraft(awgOutbound, "ext-srv", []);
        Assert.Equal(string.Empty, peer.PrivateKey);
        Assert.Equal(string.Empty, peer.PublicKey);
        Assert.Equal(25, peer.KeepaliveSeconds);

        var (_, extPub) = WgKeyGenerator.GenerateKeyPair();
        peer.PublicKey = extPub;
        peer.RemoteEndpoint = "home.example.com:51820";
        peer.ExtraAllowedIps = "192.168.10.0/24";

        await ingOrch.SaveClientAndSyncAsync(awgOutbound, peer, s1, settings);

        var syncReq = fake.AwgIngressSyncCalls[^1];
        Assert.True(syncReq.IsOutboundInitiator);
        Assert.Equal(0, syncReq.ListenPort);

        var args = SshMasterClient.BuildAwgIngressSyncArgs(syncReq);
        Assert.Contains("--listen-port 0", args);
        Assert.Contains("--jc 4", args);
        Assert.Contains("--jmin 40", args);
        Assert.Contains("--jmax 120", args);
        Assert.Contains("--i1 ", args);
        Assert.DoesNotContain("--disable-cookies", args);

        var payload = SshMasterClient.BuildIngressPeersPayload(syncReq.Peers);
        Assert.Contains($"endpoint=home.example.com:51820", payload);
        Assert.Contains("keepalive=25", payload);
        Assert.Contains("extra_allowed=192.168.10.0/24", payload);

        Assert.Throws<InvalidOperationException>(() => ClientConfigBuilder.Build(awgOutbound, peer, s1));

        // Endpoint and extra_allowed validators
        Assert.True(IngressAllocator.IsValidRemoteEndpoint("1.2.3.4:51820"));
        Assert.True(IngressAllocator.IsValidRemoteEndpoint("[2001:db8::1]:51820"));
        Assert.True(IngressAllocator.IsValidRemoteEndpoint("vpn.example.com:51820"));
        Assert.False(IngressAllocator.IsValidRemoteEndpoint("1.2.3.4:99999"));
        Assert.False(IngressAllocator.IsValidRemoteEndpoint("1.2.3.4 :51820"));
        Assert.True(IngressAllocator.IsValidExtraAllowedIps("192.168.1.0/24, 10.50.0.0/16", out var norm));
        Assert.Equal("192.168.1.0/24,10.50.0.0/16", norm);
        Assert.False(IngressAllocator.IsValidExtraAllowedIps("not-a-cidr", out _));
    }

    [Fact]
    public async Task MikroTikBackend_PersistsSelectsRelayScriptAndBuildsGentooInitCommand()
    {
        var linux = new Server { Slug = "lx1", Name = "Linux", Ipv4Address = "1.1.1.1", Backend = ServerBackend.Linux };
        var mt = new Server { Slug = "mt1", Name = "MikroTik", Ipv4Address = "2.2.2.2", SshHost = "1.1.1.1", Backend = ServerBackend.MikroTik };
        await _serverRepo.UpsertAsync(linux);
        await _serverRepo.UpsertAsync(mt);

        var reloadedMt = await _serverRepo.GetByIdAsync(mt.Id);
        Assert.Equal(ServerBackend.MikroTik, reloadedMt!.Backend);
        Assert.Equal(ServerBackend.Linux, (await _serverRepo.GetByIdAsync(linux.Id))!.Backend);

        Assert.Equal("sudo -n '/usr/local/sbin/awg-master' info --json", SshMasterClient.BuildMasterCommand(linux, "info --json"));
        Assert.Equal("sudo -n '/usr/local/sbin/awg-master-mikrotik' info --json", SshMasterClient.BuildMasterCommand(mt, "info --json"));

        var settings = new AppSettings { SshUsername = "awg-agent" };
        var cmd = BootstrapCommandBuilder.BuildInitCommand(settings, "ssh-ed25519 AAAATEST", ServerBackend.MikroTik);
        Assert.Contains("scripts/init-mikrotik.sh", cmd);
        Assert.Contains("--pubkey \"ssh-ed25519 AAAATEST\"", cmd);
    }

    [Fact]
    public async Task IngressNodePublicKey_PersistedFromSyncAndPreferredOverServerKey()
    {
        var mt = new Server
        {
            Slug = "mt1",
            Name = "MikroTik",
            Ipv4Address = "2.2.2.2",
            SshHost = "1.1.1.1",
            Backend = ServerBackend.MikroTik,
            WgPublicKey = "old-server-key="
        };
        await _serverRepo.UpsertAsync(mt);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo, _routeRepo);

        var node = IngressOrchestrator.BuildNodeDraft(mt, TunnelProtocol.WireGuard, TransportAddressFamily.Ipv4, settings, [], []);
        await ingOrch.SyncNodeAndRecalculateAsync(node, mt, settings);

        var reloadedNode = await _ingressRepo.GetNodeByIdAsync(node.Id);
        Assert.Equal($"pub-mt1-{node.InterfaceName}=", reloadedNode!.PublicKey);
        // Server.WgPublicKey is not overwritten on MikroTik (keys are per-interface)
        Assert.Equal("old-server-key=", mt.WgPublicKey);

        var client = IngressOrchestrator.BuildClientDraft(reloadedNode, "mt-phone", []);
        var conf = ClientConfigBuilder.Build(reloadedNode, client, mt);
        Assert.Contains($"PublicKey = pub-mt1-{node.InterfaceName}=", conf);
        Assert.DoesNotContain("old-server-key=", conf);
    }

    [Fact]
    public async Task MikroTikLocalIngress_PersistsCustomEndpointAndSkipFirewallFlag()
    {
        var mt = new Server
        {
            Slug = "mt1",
            Name = "MikroTik",
            Ipv4Address = "203.0.113.2",
            SshHost = "10.0.0.1",
            Backend = ServerBackend.MikroTik
        };
        await _serverRepo.UpsertAsync(mt);

        var settings = await _settingsRepo.GetAsync();
        var fake = new FakeRoutingSshClient();
        var ingOrch = new IngressOrchestrator(fake, _serverRepo, _ingressRepo, _routeRepo);

        var node = IngressOrchestrator.BuildNodeDraft(mt, TunnelProtocol.WireGuard, TransportAddressFamily.Ipv4, settings, [], []);
        node.CustomEndpointHost = "router.lan";
        node.SkipFirewall = true;

        await ingOrch.SyncNodeAndRecalculateAsync(node, mt, settings);

        Assert.Single(fake.IngressSyncCalls);
        Assert.True(fake.IngressSyncCalls[0].SkipFirewall);

        var reloaded = await _ingressRepo.GetNodeByIdAsync(node.Id);
        Assert.NotNull(reloaded);
        Assert.Equal("router.lan", reloaded!.CustomEndpointHost);
        Assert.True(reloaded.SkipFirewall);

        // Linux never passes SkipFirewall even if accidentally set on the model
        var linux = new Server
        {
            Slug = "lnx1",
            Name = "Linux",
            Ipv4Address = "203.0.113.3",
            Backend = ServerBackend.Linux
        };
        await _serverRepo.UpsertAsync(linux);
        var linuxNode = IngressOrchestrator.BuildNodeDraft(linux, TunnelProtocol.WireGuard, TransportAddressFamily.Ipv4, settings, [], [reloaded]);
        linuxNode.SkipFirewall = true;
        await ingOrch.SyncNodeAndRecalculateAsync(linuxNode, linux, settings);
        Assert.False(fake.IngressSyncCalls[1].SkipFirewall);
    }

    private sealed class FakeRoutingSshClient : ISshMasterClient
    {
        public event Action<CommandLogEntry>? CommandLogged { add { } remove { } }
        public List<WgIngressSyncRequest> IngressSyncCalls { get; } = [];
        public List<WgIngressSyncRequest> AwgIngressSyncCalls { get; } = [];
        public List<(string Slug, string Iface, bool Enabled)> TransitCalls { get; } = [];
        public List<(string Slug, string Manifest)> RouteSyncCalls { get; } = [];

        public Task<ServerInfoResult> ProbeServerAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ServerInfoResult { Ok = true, Version = "0.5.0" });
        public Task<SelfUpdateResult> SelfUpdateAsync(Server server, AppSettings settings, string? refName = null, CancellationToken ct = default) =>
            Task.FromResult(new SelfUpdateResult { Ok = true });
        public Task<WgKeyEnsureResult> EnsureWgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgKeyEnsureResult { Ok = true, Created = true, PublicKey = $"pub-{server.Slug}=" });
        public Task<WgCreateResult> CreateWgInterfaceAsync(Server server, AppSettings settings, WgCreateRequest request, CancellationToken ct = default) =>
            Task.FromResult(new WgCreateResult { Ok = true, InterfaceName = request.InterfaceName, PublicKey = $"pub-{server.Slug}-{request.InterfaceName}=" });
        public Task<WgSetPeerResult> SetWgPeerAsync(Server server, AppSettings settings, WgSetPeerRequest request, CancellationToken ct = default) =>
            Task.FromResult(new WgSetPeerResult { Ok = true, InterfaceName = request.InterfaceName, PeerPublicKey = request.PeerPublicKey, ReloadedLive = true });
        public Task<WgSetTransitResult> SetWgTransitAsync(Server server, AppSettings settings, string interfaceName, bool enabled, string? peerIpv4Allowed = null, string? peerIpv6Allowed = null, CancellationToken ct = default)
        {
            TransitCalls.Add((server.Slug, interfaceName, enabled));
            return Task.FromResult(new WgSetTransitResult { Ok = true, InterfaceName = interfaceName, Transit = enabled, Changed = true });
        }
        public Task<WgIngressSyncResult> SyncWgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default)
        {
            IngressSyncCalls.Add(request);
            return Task.FromResult(new WgIngressSyncResult { Ok = true, InterfaceName = request.InterfaceName, ListenPort = request.ListenPort, PublicKey = $"pub-{server.Slug}-{request.InterfaceName}=", PeerCount = request.Peers.Count });
        }
        public Task<WgDeleteResult> DeleteWgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default) =>
            Task.FromResult(new WgDeleteResult { Ok = true, InterfaceName = interfaceName, Deleted = true });
        public Task<WgStatusResult> GetWgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgStatusResult { Ok = true, WgInstalled = true });
        public Task<WgKeyEnsureResult> EnsureAwgKeyAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new WgKeyEnsureResult { Ok = true, Created = true, PublicKey = $"awg-pub-{server.Slug}=" });
        public Task<WgIngressSyncResult> SyncAwgIngressAsync(Server server, AppSettings settings, WgIngressSyncRequest request, CancellationToken ct = default)
        {
            AwgIngressSyncCalls.Add(request);
            return Task.FromResult(new WgIngressSyncResult { Ok = true, InterfaceName = request.InterfaceName, ListenPort = request.ListenPort, PublicKey = $"awg-pub-{server.Slug}=", PeerCount = request.Peers.Count });
        }
        public Task<WgDeleteResult> DeleteAwgInterfaceAsync(Server server, AppSettings settings, string interfaceName, CancellationToken ct = default) =>
            Task.FromResult(new WgDeleteResult { Ok = true, InterfaceName = interfaceName, Deleted = true });
        public Task<AwgStatusResult> GetAwgStatusAsync(Server server, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new AwgStatusResult { Ok = true, AwgInstalled = true });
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
