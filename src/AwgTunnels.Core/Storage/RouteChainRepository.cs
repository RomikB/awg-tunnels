using AwgTunnels.Core.Models;
using Microsoft.Data.Sqlite;

namespace AwgTunnels.Core.Storage;

public sealed class RouteChainRepository(AppDatabase db)
{
    public async Task<List<RouteChain>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var chains = new List<RouteChain>();
        var byId = new Dictionary<Guid, RouteChain>();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT * FROM route_chains ORDER BY created_utc ASC, name COLLATE NOCASE ASC;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var chain = ReadChain(reader);
                chains.Add(chain);
                byId[chain.Id] = chain;
            }
        }

        if (chains.Count == 0)
            return chains;

        await using (var hopCmd = conn.CreateCommand())
        {
            hopCmd.CommandText = "SELECT * FROM route_hops ORDER BY hop_order ASC;";
            await using var reader = await hopCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var hop = ReadHop(reader);
                if (byId.TryGetValue(hop.RouteChainId, out var chain))
                    chain.Hops.Add(hop);
            }
        }

        return chains;
    }

    public async Task<RouteChain?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        RouteChain? chain = null;

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT * FROM route_chains WHERE id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", id.ToString());
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
                chain = ReadChain(reader);
        }

        if (chain is null)
            return null;

        await using (var hopCmd = conn.CreateCommand())
        {
            hopCmd.CommandText = "SELECT * FROM route_hops WHERE route_chain_id = $chain_id ORDER BY hop_order ASC;";
            hopCmd.Parameters.AddWithValue("$chain_id", id.ToString());
            await using var reader = await hopCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                chain.Hops.Add(ReadHop(reader));
        }

        return chain;
    }

    public async Task<List<RouteChain>> GetByIngressNodeAsync(Guid ingressNodeId, CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct);
        return all.Where(c => c.IngressNodeId == ingressNodeId).ToList();
    }

    public async Task UpsertAsync(RouteChain chain, CancellationToken ct = default)
    {
        if (chain.Id == Guid.Empty)
            chain.Id = Guid.NewGuid();
        if (chain.CreatedUtc == default)
            chain.CreatedUtc = DateTimeOffset.UtcNow;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO route_chains (
                    id, ingress_node_id, name, is_default, exit_ipv6_enabled,
                    is_enabled, last_applied_utc, comment, created_utc
                ) VALUES (
                    $id, $ingress_node_id, $name, $is_default, $exit_ipv6_enabled,
                    $is_enabled, $last_applied_utc, $comment, $created_utc
                )
                ON CONFLICT(id) DO UPDATE SET
                    ingress_node_id = excluded.ingress_node_id,
                    name = excluded.name,
                    is_default = excluded.is_default,
                    exit_ipv6_enabled = excluded.exit_ipv6_enabled,
                    is_enabled = excluded.is_enabled,
                    last_applied_utc = excluded.last_applied_utc,
                    comment = excluded.comment;
                """;
            cmd.Parameters.AddWithValue("$id", chain.Id.ToString());
            cmd.Parameters.AddWithValue("$ingress_node_id", chain.IngressNodeId.ToString());
            cmd.Parameters.AddWithValue("$name", chain.Name.Trim());
            cmd.Parameters.AddWithValue("$is_default", chain.IsDefault ? 1 : 0);
            cmd.Parameters.AddWithValue("$exit_ipv6_enabled", chain.ExitIpv6Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$is_enabled", chain.IsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$last_applied_utc", chain.LastAppliedUtc?.ToString("O") ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$comment", string.IsNullOrWhiteSpace(chain.Comment) ? DBNull.Value : chain.Comment.Trim());
            cmd.Parameters.AddWithValue("$created_utc", chain.CreatedUtc.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM route_hops WHERE route_chain_id = $chain_id;";
            delCmd.Parameters.AddWithValue("$chain_id", chain.Id.ToString());
            await delCmd.ExecuteNonQueryAsync(ct);
        }

        for (var i = 0; i < chain.Hops.Count; i++)
        {
            var hop = chain.Hops[i];
            if (hop.Id == Guid.Empty)
                hop.Id = Guid.NewGuid();
            hop.RouteChainId = chain.Id;
            hop.HopOrder = i;

            await using var insCmd = conn.CreateCommand();
            insCmd.Transaction = tx;
            insCmd.CommandText = """
                INSERT INTO route_hops (
                    id, route_chain_id, hop_order, tunnel_id, from_server_id, to_server_id
                ) VALUES (
                    $id, $route_chain_id, $hop_order, $tunnel_id, $from_server_id, $to_server_id
                );
                """;
            insCmd.Parameters.AddWithValue("$id", hop.Id.ToString());
            insCmd.Parameters.AddWithValue("$route_chain_id", hop.RouteChainId.ToString());
            insCmd.Parameters.AddWithValue("$hop_order", hop.HopOrder);
            insCmd.Parameters.AddWithValue("$tunnel_id", hop.TunnelId.ToString());
            insCmd.Parameters.AddWithValue("$from_server_id", hop.FromServerId.ToString());
            insCmd.Parameters.AddWithValue("$to_server_id", hop.ToServerId.ToString());
            await insCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM route_chains WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateLastAppliedAsync(IEnumerable<Guid> chainIds, DateTimeOffset appliedUtc, CancellationToken ct = default)
    {
        var ids = chainIds.Distinct().ToList();
        if (ids.Count == 0)
            return;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        var formatted = appliedUtc.ToString("O");

        foreach (var id in ids)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE route_chains SET last_applied_utc = $ts WHERE id = $id;";
            cmd.Parameters.AddWithValue("$ts", formatted);
            cmd.Parameters.AddWithValue("$id", id.ToString());
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<int> ClearLastAppliedByIngressNodeAsync(Guid ingressNodeId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE route_chains SET last_applied_utc = NULL WHERE ingress_node_id = $node_id AND last_applied_utc IS NOT NULL;";
        cmd.Parameters.AddWithValue("$node_id", ingressNodeId.ToString());
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static RouteChain ReadChain(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        IngressNodeId = Guid.Parse(r.GetString(r.GetOrdinal("ingress_node_id"))),
        Name = r.GetString(r.GetOrdinal("name")),
        IsDefault = r.GetInt32(r.GetOrdinal("is_default")) != 0,
        ExitIpv6Enabled = r.GetInt32(r.GetOrdinal("exit_ipv6_enabled")) != 0,
        IsEnabled = r.GetInt32(r.GetOrdinal("is_enabled")) != 0,
        LastAppliedUtc = GetNullableDate(r, "last_applied_utc"),
        Comment = GetNullableString(r, "comment"),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")))
    };

    private static RouteHop ReadHop(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        RouteChainId = Guid.Parse(r.GetString(r.GetOrdinal("route_chain_id"))),
        HopOrder = r.GetInt32(r.GetOrdinal("hop_order")),
        TunnelId = Guid.Parse(r.GetString(r.GetOrdinal("tunnel_id"))),
        FromServerId = Guid.Parse(r.GetString(r.GetOrdinal("from_server_id"))),
        ToServerId = Guid.Parse(r.GetString(r.GetOrdinal("to_server_id")))
    };

    private static string? GetNullableString(SqliteDataReader r, string name)
    {
        var ord = r.GetOrdinal(name);
        return r.IsDBNull(ord) ? null : r.GetString(ord);
    }

    private static DateTimeOffset? GetNullableDate(SqliteDataReader r, string name)
    {
        var raw = GetNullableString(r, name);
        return string.IsNullOrWhiteSpace(raw) ? null : DateTimeOffset.Parse(raw);
    }
}
