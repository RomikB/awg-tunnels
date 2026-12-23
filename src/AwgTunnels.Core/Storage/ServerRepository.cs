using AwgTunnels.Core.Models;
using Microsoft.Data.Sqlite;

namespace AwgTunnels.Core.Storage;

public sealed class ServerRepository(AppDatabase db)
{
    public async Task<List<Server>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM servers ORDER BY slug COLLATE NOCASE ASC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<Server>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadServer(reader));
        return list;
    }

    public async Task<Server?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM servers WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadServer(reader) : null;
    }

    public async Task<Server?> GetBySlugAsync(string slug, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM servers WHERE slug = $slug COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$slug", slug.Trim());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadServer(reader) : null;
    }

    public async Task UpsertAsync(Server server, CancellationToken ct = default)
    {
        if (server.Id == Guid.Empty)
            server.Id = Guid.NewGuid();
        if (server.CreatedUtc == default)
            server.CreatedUtc = DateTimeOffset.UtcNow;

        server.Slug = server.Slug.Trim().ToLowerInvariant();
        server.Name = server.Name.Trim();

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO servers (
                id, slug, name, domain, ipv4_address, ipv6_address,
                ssh_host, ssh_port, backend,
                wg_public_key, awg_public_key,
                master_version, os_name, kernel_version,
                has_wg, has_wg_quick, has_awg, has_awg_quick, has_iperf3, has_nft,
                notes, topology_x, topology_y, last_checked_utc, created_utc
            ) VALUES (
                $id, $slug, $name, $domain, $ipv4, $ipv6,
                $ssh_host, $ssh_port, $backend,
                $wg_pub, $awg_pub,
                $master_version, $os_name, $kernel_version,
                $has_wg, $has_wg_quick, $has_awg, $has_awg_quick, $has_iperf3, $has_nft,
                $notes, $topology_x, $topology_y, $last_checked, $created
            )
            ON CONFLICT(id) DO UPDATE SET
                slug = excluded.slug,
                name = excluded.name,
                domain = excluded.domain,
                ipv4_address = excluded.ipv4_address,
                ipv6_address = excluded.ipv6_address,
                ssh_host = excluded.ssh_host,
                ssh_port = excluded.ssh_port,
                backend = excluded.backend,
                wg_public_key = excluded.wg_public_key,
                awg_public_key = excluded.awg_public_key,
                master_version = excluded.master_version,
                os_name = excluded.os_name,
                kernel_version = excluded.kernel_version,
                has_wg = excluded.has_wg,
                has_wg_quick = excluded.has_wg_quick,
                has_awg = excluded.has_awg,
                has_awg_quick = excluded.has_awg_quick,
                has_iperf3 = excluded.has_iperf3,
                has_nft = excluded.has_nft,
                notes = excluded.notes,
                topology_x = excluded.topology_x,
                topology_y = excluded.topology_y,
                last_checked_utc = excluded.last_checked_utc;
            """;

        cmd.Parameters.AddWithValue("$id", server.Id.ToString());
        cmd.Parameters.AddWithValue("$slug", server.Slug);
        cmd.Parameters.AddWithValue("$name", server.Name);
        cmd.Parameters.AddWithValue("$domain", ToDbNull(server.Domain));
        cmd.Parameters.AddWithValue("$ipv4", ToDbNull(server.Ipv4Address));
        cmd.Parameters.AddWithValue("$ipv6", ToDbNull(server.Ipv6Address));
        cmd.Parameters.AddWithValue("$ssh_host", ToDbNull(server.SshHost));
        cmd.Parameters.AddWithValue("$ssh_port", server.SshPort);
        cmd.Parameters.AddWithValue("$backend", (int)server.Backend);
        cmd.Parameters.AddWithValue("$wg_pub", ToDbNull(server.WgPublicKey));
        cmd.Parameters.AddWithValue("$awg_pub", ToDbNull(server.AwgPublicKey));
        cmd.Parameters.AddWithValue("$master_version", ToDbNull(server.MasterVersion));
        cmd.Parameters.AddWithValue("$os_name", ToDbNull(server.OsName));
        cmd.Parameters.AddWithValue("$kernel_version", ToDbNull(server.KernelVersion));
        cmd.Parameters.AddWithValue("$has_wg", server.HasWg ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_wg_quick", server.HasWgQuick ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_awg", server.HasAwg ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_awg_quick", server.HasAwgQuick ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_iperf3", server.HasIperf3 ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_nft", server.HasNft ? 1 : 0);
        cmd.Parameters.AddWithValue("$notes", ToDbNull(server.Notes));
        cmd.Parameters.AddWithValue("$topology_x", server.TopologyX.HasValue ? server.TopologyX.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$topology_y", server.TopologyY.HasValue ? server.TopologyY.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$last_checked", server.LastCheckedUtc?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$created", server.CreatedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM servers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateProbeInfoAsync(Guid id, ServerInfoResult info, DateTimeOffset checkedUtc, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE servers SET
                master_version = $version,
                os_name = $os,
                kernel_version = $kernel,
                has_wg = $has_wg,
                has_wg_quick = $has_wg_quick,
                has_awg = $has_awg,
                has_awg_quick = $has_awg_quick,
                has_iperf3 = $has_iperf3,
                has_nft = $has_nft,
                wg_public_key = COALESCE($wg_pub, wg_public_key),
                awg_public_key = COALESCE($awg_pub, awg_public_key),
                last_checked_utc = $checked
            WHERE id = $id;
            """;

        cmd.Parameters.AddWithValue("$id", id.ToString());
        cmd.Parameters.AddWithValue("$version", ToDbNull(info.Version));
        cmd.Parameters.AddWithValue("$os", ToDbNull(info.Os));
        cmd.Parameters.AddWithValue("$kernel", ToDbNull(info.Kernel));
        cmd.Parameters.AddWithValue("$has_wg", info.Tools?.Wg == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_wg_quick", info.Tools?.WgQuick == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_awg", info.Tools?.Awg == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_awg_quick", info.Tools?.AwgQuick == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_iperf3", info.Tools?.Iperf3 == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$has_nft", info.Tools?.Nft == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$wg_pub", ToDbNull(info.WgPublicKey));
        cmd.Parameters.AddWithValue("$awg_pub", ToDbNull(info.AwgPublicKey));
        cmd.Parameters.AddWithValue("$checked", checkedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateWgPublicKeyAsync(Guid id, string publicKey, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE servers SET wg_public_key = $pub WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        cmd.Parameters.AddWithValue("$pub", publicKey);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateAwgPublicKeyAsync(Guid id, string publicKey, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE servers SET awg_public_key = $pub WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        cmd.Parameters.AddWithValue("$pub", publicKey);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateTopologyPositionAsync(Guid id, double? x, double? y, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE servers SET topology_x = $x, topology_y = $y WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        cmd.Parameters.AddWithValue("$x", x.HasValue ? x.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$y", y.HasValue ? y.Value : DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task ClearAllTopologyPositionsAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE servers SET topology_x = NULL, topology_y = NULL;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Server ReadServer(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        Slug = r.GetString(r.GetOrdinal("slug")),
        Name = r.GetString(r.GetOrdinal("name")),
        Domain = GetNullableString(r, "domain"),
        Ipv4Address = GetNullableString(r, "ipv4_address"),
        Ipv6Address = GetNullableString(r, "ipv6_address"),
        SshHost = GetNullableString(r, "ssh_host"),
        SshPort = r.GetInt32(r.GetOrdinal("ssh_port")),
        Backend = (ServerBackend)r.GetInt32(r.GetOrdinal("backend")),
        WgPublicKey = GetNullableString(r, "wg_public_key"),
        AwgPublicKey = GetNullableString(r, "awg_public_key"),
        MasterVersion = GetNullableString(r, "master_version"),
        OsName = GetNullableString(r, "os_name"),
        KernelVersion = GetNullableString(r, "kernel_version"),
        HasWg = r.GetInt32(r.GetOrdinal("has_wg")) != 0,
        HasWgQuick = r.GetInt32(r.GetOrdinal("has_wg_quick")) != 0,
        HasAwg = r.GetInt32(r.GetOrdinal("has_awg")) != 0,
        HasAwgQuick = r.GetInt32(r.GetOrdinal("has_awg_quick")) != 0,
        HasIperf3 = r.GetInt32(r.GetOrdinal("has_iperf3")) != 0,
        HasNft = r.GetInt32(r.GetOrdinal("has_nft")) != 0,
        Notes = GetNullableString(r, "notes"),
        TopologyX = GetNullableDouble(r, "topology_x"),
        TopologyY = GetNullableDouble(r, "topology_y"),
        LastCheckedUtc = ParseNullableDate(GetNullableString(r, "last_checked_utc")),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")))
    };

    private static object ToDbNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static string? GetNullableString(SqliteDataReader r, string name)
    {
        var ord = r.GetOrdinal(name);
        return r.IsDBNull(ord) ? null : r.GetString(ord);
    }

    private static double? GetNullableDouble(SqliteDataReader r, string name)
    {
        var ord = r.GetOrdinal(name);
        return r.IsDBNull(ord) ? null : r.GetDouble(ord);
    }

    private static DateTimeOffset? ParseNullableDate(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : DateTimeOffset.Parse(raw);
}
