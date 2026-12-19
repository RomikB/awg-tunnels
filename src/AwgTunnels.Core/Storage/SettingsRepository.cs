using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Storage;

public sealed class SettingsRepository(AppDatabase db)
{
    private const string KeySshUsername = "ssh_username";
    private const string KeySshAuthMode = "ssh_auth_mode";
    private const string KeySshKeyPath = "ssh_private_key_path";
    private const string KeySshKeyText = "ssh_private_key_text";
    private const string KeySshKeyPassphrase = "ssh_key_passphrase";

    private const string KeyIpv4Pool = "ipv4_pool_cidr";
    private const string KeyIngressIpv4Pool = "ingress_ipv4_pool_cidr";
    private const string KeyIpv6Pool = "ipv6_pool_prefix";
    private const string KeyDefaultClientDnsV4 = "default_client_dns_v4";
    private const string KeyDefaultClientDnsV6 = "default_client_dns_v6";
    private const string KeyPortStart = "port_range_start";
    private const string KeyPortEnd = "port_range_end";
    private const string KeyTheme = "theme_variant";

    public async Task<AppSettings> GetAsync(CancellationToken ct = default)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT key, value FROM settings;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                dict[reader.GetString(0)] = reader.GetString(1);
        }

        var settings = new AppSettings();
        var needsPersist = false;

        if (dict.TryGetValue(KeySshUsername, out var sshUser) && !string.IsNullOrWhiteSpace(sshUser))
            settings.SshUsername = sshUser;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeySshAuthMode, out var authModeStr) &&
            int.TryParse(authModeStr, out var authModeInt) &&
            Enum.IsDefined(typeof(SshAuthMode), authModeInt))
            settings.SshAuthMode = (SshAuthMode)authModeInt;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeySshKeyPath, out var keyPath))
            settings.SshPrivateKeyPath = string.IsNullOrWhiteSpace(keyPath) ? null : keyPath;

        if (dict.TryGetValue(KeySshKeyText, out var keyText))
            settings.SshPrivateKeyText = string.IsNullOrWhiteSpace(keyText) ? null : keyText;

        if (dict.TryGetValue(KeySshKeyPassphrase, out var keyPass))
            settings.SshKeyPassphrase = string.IsNullOrEmpty(keyPass) ? null : keyPass;

        if (dict.TryGetValue(KeyIpv4Pool, out var v4) && !string.IsNullOrWhiteSpace(v4))
            settings.Ipv4PoolCidr = v4;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyIngressIpv4Pool, out var ingV4) && !string.IsNullOrWhiteSpace(ingV4))
            settings.IngressIpv4PoolCidr = ingV4;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyIpv6Pool, out var v6) && !string.IsNullOrWhiteSpace(v6))
            settings.Ipv6PoolPrefix = v6;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyDefaultClientDnsV4, out var dnsV4) && !string.IsNullOrWhiteSpace(dnsV4))
            settings.DefaultClientDnsV4 = dnsV4;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyDefaultClientDnsV6, out var dnsV6) && !string.IsNullOrWhiteSpace(dnsV6))
            settings.DefaultClientDnsV6 = dnsV6;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyPortStart, out var ps) && int.TryParse(ps, out var portStart))
            settings.PortRangeStart = portStart;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyPortEnd, out var pe) && int.TryParse(pe, out var portEnd))
            settings.PortRangeEnd = portEnd;
        else
            needsPersist = true;

        if (dict.TryGetValue(KeyTheme, out var theme) && !string.IsNullOrWhiteSpace(theme))
            settings.ThemeVariant = theme;
        else
            needsPersist = true;

        if (needsPersist)
            await SaveAsync(settings, ct);

        return settings;
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = (Microsoft.Data.Sqlite.SqliteTransaction)await conn.BeginTransactionAsync(ct);

        var pairs = new (string Key, string Value)[]
        {
            (KeySshUsername, settings.SshUsername.Trim()),
            (KeySshAuthMode, ((int)settings.SshAuthMode).ToString()),
            (KeySshKeyPath, settings.SshPrivateKeyPath?.Trim() ?? string.Empty),
            (KeySshKeyText, settings.SshPrivateKeyText?.Trim() ?? string.Empty),
            (KeySshKeyPassphrase, settings.SshKeyPassphrase ?? string.Empty),
            (KeyIpv4Pool, settings.Ipv4PoolCidr.Trim()),
            (KeyIngressIpv4Pool, settings.IngressIpv4PoolCidr.Trim()),
            (KeyIpv6Pool, settings.Ipv6PoolPrefix.Trim()),
            (KeyDefaultClientDnsV4, settings.DefaultClientDnsV4.Trim()),
            (KeyDefaultClientDnsV6, settings.DefaultClientDnsV6.Trim()),
            (KeyPortStart, settings.PortRangeStart.ToString()),
            (KeyPortEnd, settings.PortRangeEnd.ToString()),
            (KeyTheme, settings.ThemeVariant.Trim())
        };

        foreach (var (key, value) in pairs)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO settings (key, value) VALUES ($k, $v)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
