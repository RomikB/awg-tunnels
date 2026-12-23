using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.Core.Storage;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class ServerRepositoryAndTransferTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly ServerRepository _serverRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly WorkspaceTransferService _transfer;

    public ServerRepositoryAndTransferTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"awg-tunnels-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _db = new AppDatabase(Path.Combine(_tempDir, "test.db"));
        _serverRepo = new ServerRepository(_db);
        _settingsRepo = new SettingsRepository(_db);
        _transfer = new WorkspaceTransferService(_serverRepo, _settingsRepo);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public void ServerValidator_RejectsBadSlugAndAcceptsValidServerAndSshSettings()
    {
        Assert.False(ServerValidator.IsValidSlug("1bad"));
        Assert.False(ServerValidator.IsValidSlug("toolongslug"));
        Assert.False(ServerValidator.IsValidSlug("a"));
        Assert.True(ServerValidator.IsValidSlug("de1"));
        Assert.True(ServerValidator.IsValidSlug("s105"));

        var valid = new Server
        {
            Slug = "de1",
            Name = "Germany 1",
            Ipv4Address = "203.0.113.10",
            Ipv6Address = "2001:db8::1"
        };

        Assert.Empty(ServerValidator.Validate(valid));

        var missingKey = new AppSettings { SshUsername = "awg-agent", SshAuthMode = SshAuthMode.KeyFile };
        Assert.NotEmpty(ServerValidator.ValidateSshSettings(missingKey));

        var validSsh = new AppSettings
        {
            SshUsername = "awg-agent",
            SshAuthMode = SshAuthMode.InlinePrivateKey,
            SshPrivateKeyText = "-----BEGIN OPENSSH PRIVATE KEY-----"
        };
        Assert.Empty(ServerValidator.ValidateSshSettings(validSsh));
    }

    [Fact]
    public async Task CrudAndProbeUpdate_PersistCorrectly()
    {
        await _db.InitializeAsync();

        var s = new Server
        {
            Slug = "de1",
            Name = "Frankfurt",
            Domain = "de1.example.com",
            Ipv4Address = "1.2.3.4"
        };

        await _serverRepo.UpsertAsync(s);
        var fetched = await _serverRepo.GetBySlugAsync("de1");
        Assert.NotNull(fetched);
        Assert.Equal("Frankfurt", fetched.Name);
        Assert.Equal("de1.example.com", fetched.EffectiveSshHost);

        var info = new ServerInfoResult
        {
            Ok = true,
            Version = "0.2.0",
            Os = "Ubuntu 24.04.5 LTS",
            Kernel = "6.8.0",
            Tools = new ToolAvailability { Wg = true, WgQuick = true, Iperf3 = true },
            WgPublicKey = "wg-pub-123"
        };

        await _serverRepo.UpdateProbeInfoAsync(fetched.Id, info, DateTimeOffset.UtcNow);

        var probed = await _serverRepo.GetByIdAsync(fetched.Id);
        Assert.NotNull(probed);
        Assert.Equal("0.2.0", probed.MasterVersion);
        Assert.True(probed.HasWg);
        Assert.True(probed.HasIperf3);
        Assert.Equal("wg-pub-123", probed.WgPublicKey);

        await _serverRepo.DeleteAsync(fetched.Id);
        Assert.Null(await _serverRepo.GetByIdAsync(fetched.Id));
    }

    [Fact]
    public async Task ExportImport_StripsGlobalSecretsWhenRequestedAndRoundTrips()
    {
        await _db.InitializeAsync();

        await _settingsRepo.SaveAsync(new AppSettings
        {
            SshUsername = "awg-custom",
            SshAuthMode = SshAuthMode.InlinePrivateKey,
            SshPrivateKeyText = "SECRET-KEY",
            SshKeyPassphrase = "SECRET-PASS",
            Ipv4PoolCidr = "10.200.0.0/16",
            Ipv6PoolPrefix = "fd42:1111:2222::/48"
        });

        var s = new Server
        {
            Slug = "nl1",
            Name = "Amsterdam",
            Ipv4Address = "5.6.7.8",
            WgPublicKey = "wg-nl1-pub"
        };
        await _serverRepo.UpsertAsync(s);

        var jsonNoSecrets = await _transfer.ExportToJsonAsync(includeSecrets: false);
        Assert.DoesNotContain("SECRET-KEY", jsonNoSecrets);
        Assert.DoesNotContain("SECRET-PASS", jsonNoSecrets);
        Assert.Contains("awg-custom", jsonNoSecrets);
        Assert.Contains("wg-nl1-pub", jsonNoSecrets);

        var jsonWithSecrets = await _transfer.ExportToJsonAsync(includeSecrets: true);
        Assert.Contains("SECRET-KEY", jsonWithSecrets);

        // Wipe server and settings secrets, then re-import with secrets
        await _serverRepo.DeleteAsync(s.Id);
        await _settingsRepo.SaveAsync(new AppSettings
        {
            SshUsername = "awg-agent",
            SshAuthMode = SshAuthMode.KeyFile
        });

        var summary = await _transfer.ImportFromJsonAsync(jsonWithSecrets);
        Assert.Equal(1, summary.ServersAdded);
        Assert.Equal(0, summary.SkippedInvalid);
        Assert.True(summary.SettingsUpdated);

        var restoredSettings = await _settingsRepo.GetAsync();
        Assert.Equal("awg-custom", restoredSettings.SshUsername);
        Assert.Equal(SshAuthMode.InlinePrivateKey, restoredSettings.SshAuthMode);
        Assert.Equal("SECRET-KEY", restoredSettings.SshPrivateKeyText);
        Assert.Equal("SECRET-PASS", restoredSettings.SshKeyPassphrase);

        var restored = await _serverRepo.GetBySlugAsync("nl1");
        Assert.NotNull(restored);
        Assert.Equal("wg-nl1-pub", restored.WgPublicKey);
    }

    [Fact]
    public async Task TopologyPositions_PersistUpdateClearAndExportCorrectly()
    {
        await _db.InitializeAsync();
        var s = new Server { Slug = "de1", Name = "DE1", Ipv4Address = "1.1.1.1" };
        await _serverRepo.UpsertAsync(s);

        await _serverRepo.UpdateTopologyPositionAsync(s.Id, 240.5, 180.25);
        var loaded = await _serverRepo.GetByIdAsync(s.Id);
        Assert.Equal(240.5, loaded!.TopologyX);
        Assert.Equal(180.25, loaded.TopologyY);

        // Editing server preserves topology coordinates when passed back via Upsert
        loaded.Name = "DE1 Renamed";
        await _serverRepo.UpsertAsync(loaded);
        var afterEdit = await _serverRepo.GetByIdAsync(s.Id);
        Assert.Equal(240.5, afterEdit!.TopologyX);
        Assert.Equal(180.25, afterEdit.TopologyY);

        await _serverRepo.ClearAllTopologyPositionsAsync();
        var afterClear = await _serverRepo.GetByIdAsync(s.Id);
        Assert.Null(afterClear!.TopologyX);
        Assert.Null(afterClear.TopologyY);
    }
}
