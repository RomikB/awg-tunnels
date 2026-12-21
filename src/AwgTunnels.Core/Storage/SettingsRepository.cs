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
    private const string KeyIngressIpv6Pool = "ingress_ipv6_pool_prefix";
    private const string KeyDefaultClientDnsV4 = "default_client_dns_v4";
    private const string KeyDefaultClientDnsV6 = "default_client_dns_v6";
    private const string KeyPortStart = "port_range_start";
    private const string KeyPortEnd = "port_range_end";
    private const string KeyTheme = "theme_variant";

    private const string KeyDefaultAwgVersion = "awg_default_version";
    private const string KeyAwgJcMin = "awg_jc_min";
    private const string KeyAwgJcMax = "awg_jc_max";
    private const string KeyAwgJminMin = "awg_jmin_min";
    private const string KeyAwgJminMax = "awg_jmin_max";
    private const string KeyAwgJmaxMin = "awg_jmax_min";
    private const string KeyAwgJmaxMax = "awg_jmax_max";
    private const string KeyAwgSPaddingMin = "awg_s_padding_min";
    private const string KeyAwgSPaddingMax = "awg_s_padding_max";
    private const string KeyAwgS4Min = "awg_s4_min";
    private const string KeyAwgS4Max = "awg_s4_max";
    private const string KeyDefaultAwgMtu = "awg_default_mtu";
    private const string KeyAwgDefaultI1 = "awg_default_i1";
    private const string KeyAwgDefaultRandomTrailers = "awg_default_random_trailers";
    private const string KeyAwgDefaultDisableCookies = "awg_default_disable_cookies";
    private const string KeyAwgDefaultContentPaddingAddition = "awg_default_content_padding_addition";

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

        if (dict.TryGetValue(KeyIngressIpv6Pool, out var ingV6) && !string.IsNullOrWhiteSpace(ingV6))
            settings.IngressIpv6PoolPrefix = ingV6;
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

        if (dict.TryGetValue(KeyDefaultAwgVersion, out var awgVerStr) &&
            int.TryParse(awgVerStr, out var awgVerInt) &&
            Enum.IsDefined(typeof(AwgVersion), awgVerInt))
            settings.DefaultAwgVersion = (AwgVersion)awgVerInt;

        if (dict.TryGetValue(KeyAwgJcMin, out var v) && int.TryParse(v, out var n)) settings.AwgJcMin = n;
        if (dict.TryGetValue(KeyAwgJcMax, out v) && int.TryParse(v, out n)) settings.AwgJcMax = n;
        if (dict.TryGetValue(KeyAwgJminMin, out v) && int.TryParse(v, out n)) settings.AwgJminMin = n;
        if (dict.TryGetValue(KeyAwgJminMax, out v) && int.TryParse(v, out n)) settings.AwgJminMax = n;
        if (dict.TryGetValue(KeyAwgJmaxMin, out v) && int.TryParse(v, out n)) settings.AwgJmaxMin = n;
        if (dict.TryGetValue(KeyAwgJmaxMax, out v) && int.TryParse(v, out n)) settings.AwgJmaxMax = n;
        if (dict.TryGetValue(KeyAwgSPaddingMin, out v) && int.TryParse(v, out n)) settings.AwgSPaddingMin = n;
        if (dict.TryGetValue(KeyAwgSPaddingMax, out v) && int.TryParse(v, out n)) settings.AwgSPaddingMax = n;
        if (dict.TryGetValue(KeyAwgS4Min, out v) && int.TryParse(v, out n)) settings.AwgS4Min = n;
        if (dict.TryGetValue(KeyAwgS4Max, out v) && int.TryParse(v, out n)) settings.AwgS4Max = n;
        if (dict.TryGetValue(KeyDefaultAwgMtu, out v))
            settings.DefaultAwgMtu = int.TryParse(v, out n) && n > 0 ? n : null;
        if (dict.TryGetValue(KeyAwgDefaultI1, out var i1))
            settings.AwgDefaultI1 = string.IsNullOrWhiteSpace(i1) ? null : i1;
        if (dict.TryGetValue(KeyAwgDefaultRandomTrailers, out var rt))
            settings.AwgDefaultRandomTrailers = string.Equals(rt, "1", StringComparison.Ordinal) || string.Equals(rt, "true", StringComparison.OrdinalIgnoreCase);
        if (dict.TryGetValue(KeyAwgDefaultDisableCookies, out var dc))
            settings.AwgDefaultDisableCookies = string.Equals(dc, "1", StringComparison.Ordinal) || string.Equals(dc, "true", StringComparison.OrdinalIgnoreCase);
        if (dict.TryGetValue(KeyAwgDefaultContentPaddingAddition, out var cpa))
            settings.AwgDefaultContentPaddingAddition = string.IsNullOrWhiteSpace(cpa) ? null : cpa;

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
            (KeyIngressIpv6Pool, settings.IngressIpv6PoolPrefix.Trim()),
            (KeyDefaultClientDnsV4, settings.DefaultClientDnsV4.Trim()),
            (KeyDefaultClientDnsV6, settings.DefaultClientDnsV6.Trim()),
            (KeyPortStart, settings.PortRangeStart.ToString()),
            (KeyPortEnd, settings.PortRangeEnd.ToString()),
            (KeyTheme, settings.ThemeVariant.Trim()),
            (KeyDefaultAwgVersion, ((int)settings.DefaultAwgVersion).ToString()),
            (KeyAwgJcMin, settings.AwgJcMin.ToString()),
            (KeyAwgJcMax, settings.AwgJcMax.ToString()),
            (KeyAwgJminMin, settings.AwgJminMin.ToString()),
            (KeyAwgJminMax, settings.AwgJminMax.ToString()),
            (KeyAwgJmaxMin, settings.AwgJmaxMin.ToString()),
            (KeyAwgJmaxMax, settings.AwgJmaxMax.ToString()),
            (KeyAwgSPaddingMin, settings.AwgSPaddingMin.ToString()),
            (KeyAwgSPaddingMax, settings.AwgSPaddingMax.ToString()),
            (KeyAwgS4Min, settings.AwgS4Min.ToString()),
            (KeyAwgS4Max, settings.AwgS4Max.ToString()),
            (KeyDefaultAwgMtu, settings.DefaultAwgMtu?.ToString() ?? string.Empty),
            (KeyAwgDefaultI1, settings.AwgDefaultI1?.Trim() ?? string.Empty),
            (KeyAwgDefaultRandomTrailers, settings.AwgDefaultRandomTrailers ? "1" : "0"),
            (KeyAwgDefaultDisableCookies, settings.AwgDefaultDisableCookies ? "1" : "0"),
            (KeyAwgDefaultContentPaddingAddition, settings.AwgDefaultContentPaddingAddition?.Trim() ?? string.Empty)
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
