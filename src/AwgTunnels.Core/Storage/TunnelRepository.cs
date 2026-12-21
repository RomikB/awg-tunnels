using AwgTunnels.Core.Models;
using Microsoft.Data.Sqlite;

namespace AwgTunnels.Core.Storage;

public sealed class TunnelRepository(AppDatabase db)
{
    public async Task<List<Tunnel>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM tunnels ORDER BY subnet_index ASC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<Tunnel>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadTunnel(reader));
        return list;
    }

    public async Task<Tunnel?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM tunnels WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadTunnel(reader) : null;
    }

    public async Task UpsertAsync(Tunnel tunnel, CancellationToken ct = default)
    {
        if (tunnel.Id == Guid.Empty)
            tunnel.Id = Guid.NewGuid();
        if (tunnel.CreatedUtc == default)
            tunnel.CreatedUtc = DateTimeOffset.UtcNow;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tunnels (
                id, server_a_id, server_b_id, protocol, transport_family, direction,
                interface_a, interface_b, subnet_index,
                ipv4_subnet, ipv4_a, ipv4_b,
                ipv6_subnet, ipv6_a, ipv6_b,
                listen_port, is_transit, last_ping_v4_ms, last_ping_v6_ms, last_ping_utc, comment, created_utc
            ) VALUES (
                $id, $server_a_id, $server_b_id, $protocol, $transport_family, $direction,
                $interface_a, $interface_b, $subnet_index,
                $ipv4_subnet, $ipv4_a, $ipv4_b,
                $ipv6_subnet, $ipv6_a, $ipv6_b,
                $listen_port, $is_transit, $last_ping_v4_ms, $last_ping_v6_ms, $last_ping_utc, $comment, $created_utc
            )
            ON CONFLICT(id) DO UPDATE SET
                server_a_id = excluded.server_a_id,
                server_b_id = excluded.server_b_id,
                protocol = excluded.protocol,
                transport_family = excluded.transport_family,
                direction = excluded.direction,
                interface_a = excluded.interface_a,
                interface_b = excluded.interface_b,
                subnet_index = excluded.subnet_index,
                ipv4_subnet = excluded.ipv4_subnet,
                ipv4_a = excluded.ipv4_a,
                ipv4_b = excluded.ipv4_b,
                ipv6_subnet = excluded.ipv6_subnet,
                ipv6_a = excluded.ipv6_a,
                ipv6_b = excluded.ipv6_b,
                listen_port = excluded.listen_port,
                is_transit = excluded.is_transit,
                last_ping_v4_ms = excluded.last_ping_v4_ms,
                last_ping_v6_ms = excluded.last_ping_v6_ms,
                last_ping_utc = excluded.last_ping_utc,
                comment = excluded.comment;
            """;

        cmd.Parameters.AddWithValue("$id", tunnel.Id.ToString());
        cmd.Parameters.AddWithValue("$server_a_id", tunnel.ServerAId.ToString());
        cmd.Parameters.AddWithValue("$server_b_id", tunnel.ServerBId.ToString());
        cmd.Parameters.AddWithValue("$protocol", (int)tunnel.Protocol);
        cmd.Parameters.AddWithValue("$transport_family", (int)tunnel.TransportFamily);
        cmd.Parameters.AddWithValue("$direction", (int)tunnel.Direction);
        cmd.Parameters.AddWithValue("$interface_a", tunnel.InterfaceA.Trim());
        cmd.Parameters.AddWithValue("$interface_b", tunnel.InterfaceB.Trim());
        cmd.Parameters.AddWithValue("$subnet_index", tunnel.SubnetIndex);
        cmd.Parameters.AddWithValue("$ipv4_subnet", tunnel.Ipv4Subnet.Trim());
        cmd.Parameters.AddWithValue("$ipv4_a", tunnel.Ipv4A.Trim());
        cmd.Parameters.AddWithValue("$ipv4_b", tunnel.Ipv4B.Trim());
        cmd.Parameters.AddWithValue("$ipv6_subnet", tunnel.Ipv6Subnet.Trim());
        cmd.Parameters.AddWithValue("$ipv6_a", tunnel.Ipv6A.Trim());
        cmd.Parameters.AddWithValue("$ipv6_b", tunnel.Ipv6B.Trim());
        cmd.Parameters.AddWithValue("$listen_port", tunnel.ListenPort);
        cmd.Parameters.AddWithValue("$is_transit", tunnel.IsTransit ? 1 : 0);
        cmd.Parameters.AddWithValue("$last_ping_v4_ms", tunnel.LastPingV4Ms.HasValue ? tunnel.LastPingV4Ms.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$last_ping_v6_ms", tunnel.LastPingV6Ms.HasValue ? tunnel.LastPingV6Ms.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$last_ping_utc", tunnel.LastPingUtc.HasValue ? tunnel.LastPingUtc.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$comment", string.IsNullOrWhiteSpace(tunnel.Comment) ? DBNull.Value : tunnel.Comment.Trim());
        cmd.Parameters.AddWithValue("$created_utc", tunnel.CreatedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM tunnels WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateTransitAsync(Guid id, bool isTransit, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tunnels SET is_transit = $is_transit WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        cmd.Parameters.AddWithValue("$is_transit", isTransit ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateLastPingAsync(Guid id, double? v4Ms, double? v6Ms, DateTimeOffset measuredUtc, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tunnels
            SET last_ping_v4_ms = $v4,
                last_ping_v6_ms = $v6,
                last_ping_utc = $ts
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString());
        cmd.Parameters.AddWithValue("$v4", v4Ms.HasValue ? v4Ms.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$v6", v6Ms.HasValue ? v6Ms.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$ts", measuredUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<HashSet<int>> GetUsedSubnetIndicesAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT subnet_index FROM tunnels;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var set = new HashSet<int>();
        while (await reader.ReadAsync(ct))
            set.Add(reader.GetInt32(0));
        return set;
    }

    public async Task<HashSet<string>> GetUsedInterfacesForServerAsync(Guid serverId, CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in all)
        {
            if (t.ServerAId == serverId) set.Add(t.InterfaceA);
            if (t.ServerBId == serverId) set.Add(t.InterfaceB);
        }
        return set;
    }

    public async Task<HashSet<int>> GetUsedPortsForServerAsync(Guid serverId, CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct);
        var set = new HashSet<int>();
        foreach (var t in all)
        {
            if (t.ListenPort <= 0) continue;
            var listensOnA = t.Direction is TunnelDirection.BToA or TunnelDirection.Bidirectional;
            var listensOnB = t.Direction is TunnelDirection.AToB or TunnelDirection.Bidirectional;
            if ((t.ServerAId == serverId && listensOnA) || (t.ServerBId == serverId && listensOnB))
                set.Add(t.ListenPort);
        }
        return set;
    }

    private static Tunnel ReadTunnel(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        ServerAId = Guid.Parse(r.GetString(r.GetOrdinal("server_a_id"))),
        ServerBId = Guid.Parse(r.GetString(r.GetOrdinal("server_b_id"))),
        Protocol = (TunnelProtocol)r.GetInt32(r.GetOrdinal("protocol")),
        TransportFamily = (TransportAddressFamily)r.GetInt32(r.GetOrdinal("transport_family")),
        Direction = (TunnelDirection)r.GetInt32(r.GetOrdinal("direction")),
        InterfaceA = r.GetString(r.GetOrdinal("interface_a")),
        InterfaceB = r.GetString(r.GetOrdinal("interface_b")),
        SubnetIndex = r.GetInt32(r.GetOrdinal("subnet_index")),
        Ipv4Subnet = r.GetString(r.GetOrdinal("ipv4_subnet")),
        Ipv4A = r.GetString(r.GetOrdinal("ipv4_a")),
        Ipv4B = r.GetString(r.GetOrdinal("ipv4_b")),
        Ipv6Subnet = r.GetString(r.GetOrdinal("ipv6_subnet")),
        Ipv6A = r.GetString(r.GetOrdinal("ipv6_a")),
        Ipv6B = r.GetString(r.GetOrdinal("ipv6_b")),
        ListenPort = r.GetInt32(r.GetOrdinal("listen_port")),
        IsTransit = r.GetInt32(r.GetOrdinal("is_transit")) != 0,
        LastPingV4Ms = r.IsDBNull(r.GetOrdinal("last_ping_v4_ms")) ? null : r.GetDouble(r.GetOrdinal("last_ping_v4_ms")),
        LastPingV6Ms = r.IsDBNull(r.GetOrdinal("last_ping_v6_ms")) ? null : r.GetDouble(r.GetOrdinal("last_ping_v6_ms")),
        LastPingUtc = r.IsDBNull(r.GetOrdinal("last_ping_utc")) ? null : DateTimeOffset.Parse(r.GetString(r.GetOrdinal("last_ping_utc"))),
        Comment = r.IsDBNull(r.GetOrdinal("comment")) ? null : r.GetString(r.GetOrdinal("comment")),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")))
    };
}
