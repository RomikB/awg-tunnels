using Microsoft.Data.Sqlite;

namespace AwgTunnels.Core.Storage;

public sealed class AppDatabase
{
    public string DbPath { get; }
    private readonly string _connectionString;

    public AppDatabase(string? dbPath = null)
    {
        DbPath = string.IsNullOrWhiteSpace(dbPath) ? GetDefaultDbPath() : dbPath;
        var dir = Path.GetDirectoryName(DbPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true
        }.ToString();
    }

    public static string GetDefaultDbPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AwgTunnels",
            "awg-tunnels.db");

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        await pragma.ExecuteNonQueryAsync(ct);
        return conn;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS servers (
                id TEXT PRIMARY KEY,
                slug TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                domain TEXT NULL,
                ipv4_address TEXT NULL,
                ipv6_address TEXT NULL,
                ssh_host TEXT NULL,
                ssh_port INTEGER NOT NULL DEFAULT 22,
                ssh_username TEXT NOT NULL DEFAULT 'awg-agent',
                ssh_auth_mode INTEGER NOT NULL DEFAULT 0,
                ssh_private_key_path TEXT NULL,
                ssh_private_key_text TEXT NULL,
                ssh_key_passphrase TEXT NULL,
                master_script_path TEXT NOT NULL DEFAULT '/usr/local/sbin/awg-master',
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

            CREATE TABLE IF NOT EXISTS tunnels (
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
                created_utc TEXT NOT NULL,
                FOREIGN KEY (server_a_id) REFERENCES servers(id) ON DELETE CASCADE,
                FOREIGN KEY (server_b_id) REFERENCES servers(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS benchmark_runs (
                id TEXT PRIMARY KEY,
                tunnel_id TEXT NOT NULL,
                direction TEXT NOT NULL,
                protocol TEXT NOT NULL,
                address_family TEXT NOT NULL,
                packet_size TEXT NULL,
                target_rate TEXT NULL,
                bitrate_bps REAL NULL,
                retransmits INTEGER NULL,
                jitter_ms REAL NULL,
                loss_percent REAL NULL,
                raw_json TEXT NULL,
                created_utc TEXT NOT NULL,
                FOREIGN KEY (tunnel_id) REFERENCES tunnels(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
