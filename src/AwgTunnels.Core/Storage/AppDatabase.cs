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
                backend INTEGER NOT NULL DEFAULT 0,
                master_script_path TEXT NOT NULL DEFAULT '/usr/local/sbin/awg-master',
                wg_public_key TEXT NULL,
                awg_public_key TEXT NULL,
                master_version TEXT NULL,
                os_name TEXT NULL,
                kernel_version TEXT NULL,
                has_wg INTEGER NOT NULL DEFAULT 0,
                has_wg_quick INTEGER NOT NULL DEFAULT 0,
                has_awg INTEGER NOT NULL DEFAULT 0,
                has_awg_quick INTEGER NOT NULL DEFAULT 0,
                has_iperf3 INTEGER NOT NULL DEFAULT 0,
                has_nft INTEGER NOT NULL DEFAULT 0,
                notes TEXT NULL,
                topology_x REAL NULL,
                topology_y REAL NULL,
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
                is_transit INTEGER NOT NULL DEFAULT 0,
                last_ping_v4_ms REAL NULL,
                last_ping_v6_ms REAL NULL,
                last_ping_utc TEXT NULL,
                comment TEXT NULL,
                created_utc TEXT NOT NULL,
                FOREIGN KEY (server_a_id) REFERENCES servers(id) ON DELETE CASCADE,
                FOREIGN KEY (server_b_id) REFERENCES servers(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS ingress_nodes (
                id TEXT PRIMARY KEY,
                server_id TEXT NOT NULL,
                iface_name TEXT NOT NULL,
                public_key TEXT NULL,
                protocol INTEGER NOT NULL DEFAULT 0,
                awg_params_json TEXT NULL,
                direction INTEGER NOT NULL DEFAULT 0,
                endpoint_family INTEGER NOT NULL DEFAULT 0,
                custom_endpoint_host TEXT NULL,
                skip_firewall INTEGER NOT NULL DEFAULT 0,
                listen_port INTEGER NOT NULL DEFAULT 0,
                subnet_index INTEGER NOT NULL UNIQUE,
                ipv4_subnet TEXT NOT NULL,
                ipv4_gateway TEXT NOT NULL,
                ipv6_subnet TEXT NOT NULL,
                ipv6_gateway TEXT NOT NULL,
                dns_v4 TEXT NOT NULL DEFAULT '1.1.1.1',
                dns_v6 TEXT NOT NULL DEFAULT '2606:4700:4700::1111',
                mtu INTEGER NULL,
                use_preshared_keys INTEGER NOT NULL DEFAULT 0,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                comment TEXT NULL,
                created_utc TEXT NOT NULL,
                FOREIGN KEY (server_id) REFERENCES servers(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS ingress_clients (
                id TEXT PRIMARY KEY,
                ingress_node_id TEXT NOT NULL,
                name TEXT NOT NULL,
                private_key TEXT NOT NULL,
                public_key TEXT NOT NULL,
                preshared_key TEXT NULL,
                host_index INTEGER NOT NULL,
                ipv4_address TEXT NOT NULL,
                ipv6_address TEXT NOT NULL,
                remote_endpoint TEXT NULL,
                keepalive_seconds INTEGER NULL,
                extra_allowed_ips TEXT NULL,
                awg_client_overrides_json TEXT NULL,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                comment TEXT NULL,
                created_utc TEXT NOT NULL,
                UNIQUE (ingress_node_id, host_index),
                FOREIGN KEY (ingress_node_id) REFERENCES ingress_nodes(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS route_chains (
                id TEXT PRIMARY KEY,
                ingress_node_id TEXT NOT NULL,
                name TEXT NOT NULL,
                is_default INTEGER NOT NULL DEFAULT 1,
                exit_ipv6_enabled INTEGER NOT NULL DEFAULT 1,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                last_applied_utc TEXT NULL,
                comment TEXT NULL,
                created_utc TEXT NOT NULL,
                FOREIGN KEY (ingress_node_id) REFERENCES ingress_nodes(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS route_hops (
                id TEXT PRIMARY KEY,
                route_chain_id TEXT NOT NULL,
                hop_order INTEGER NOT NULL,
                tunnel_id TEXT NOT NULL,
                from_server_id TEXT NOT NULL,
                to_server_id TEXT NOT NULL,
                FOREIGN KEY (route_chain_id) REFERENCES route_chains(id) ON DELETE CASCADE,
                FOREIGN KEY (tunnel_id) REFERENCES tunnels(id) ON DELETE CASCADE,
                FOREIGN KEY (from_server_id) REFERENCES servers(id) ON DELETE CASCADE,
                FOREIGN KEY (to_server_id) REFERENCES servers(id) ON DELETE CASCADE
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

        await EnsureColumnExistsAsync(conn, "servers", "backend", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "servers", "has_awg_quick", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "servers", "has_nft", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "servers", "topology_x", "REAL NULL", ct);
        await EnsureColumnExistsAsync(conn, "servers", "topology_y", "REAL NULL", ct);
        await EnsureColumnExistsAsync(conn, "tunnels", "is_transit", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "tunnels", "last_ping_v4_ms", "REAL NULL", ct);
        await EnsureColumnExistsAsync(conn, "tunnels", "last_ping_v6_ms", "REAL NULL", ct);
        await EnsureColumnExistsAsync(conn, "tunnels", "last_ping_utc", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "ingress_nodes", "public_key", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "ingress_nodes", "use_preshared_keys", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "ingress_nodes", "custom_endpoint_host", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "ingress_nodes", "skip_firewall", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "ingress_clients", "preshared_key", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "ingress_clients", "awg_client_overrides_json", "TEXT NULL", ct);
    }

    private static async Task EnsureColumnExistsAsync(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken ct)
    {
        var exists = false;
        await using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.CommandText = $"PRAGMA table_info({tableName});";
            await using var reader = await infoCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (!exists)
        {
            await using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
            await alterCmd.ExecuteNonQueryAsync(ct);
        }
    }
}
