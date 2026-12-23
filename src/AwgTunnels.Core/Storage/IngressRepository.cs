using AwgTunnels.Core.Models;
using Microsoft.Data.Sqlite;

namespace AwgTunnels.Core.Storage;

public sealed class IngressRepository(AppDatabase db)
{
    public async Task<List<IngressNode>> GetAllNodesAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ingress_nodes ORDER BY subnet_index ASC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<IngressNode>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadNode(reader));
        return list;
    }

    public async Task<IngressNode?> GetNodeByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ingress_nodes WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadNode(reader) : null;
    }

    public async Task UpsertNodeAsync(IngressNode node, CancellationToken ct = default)
    {
        if (node.Id == Guid.Empty)
            node.Id = Guid.NewGuid();
        if (node.CreatedUtc == default)
            node.CreatedUtc = DateTimeOffset.UtcNow;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ingress_nodes (
                id, server_id, iface_name, public_key, protocol, awg_params_json, direction, endpoint_family,
                custom_endpoint_host, skip_firewall, listen_port, subnet_index,
                ipv4_subnet, ipv4_gateway, ipv6_subnet, ipv6_gateway,
                dns_v4, dns_v6, mtu, use_preshared_keys, is_enabled, comment, created_utc
            ) VALUES (
                $id, $server_id, $iface_name, $public_key, $protocol, $awg_params_json, $direction, $endpoint_family,
                $custom_endpoint_host, $skip_firewall, $listen_port, $subnet_index,
                $ipv4_subnet, $ipv4_gateway, $ipv6_subnet, $ipv6_gateway,
                $dns_v4, $dns_v6, $mtu, $use_preshared_keys, $is_enabled, $comment, $created_utc
            )
            ON CONFLICT(id) DO UPDATE SET
                server_id = excluded.server_id,
                iface_name = excluded.iface_name,
                public_key = excluded.public_key,
                protocol = excluded.protocol,
                awg_params_json = excluded.awg_params_json,
                direction = excluded.direction,
                endpoint_family = excluded.endpoint_family,
                custom_endpoint_host = excluded.custom_endpoint_host,
                skip_firewall = excluded.skip_firewall,
                listen_port = excluded.listen_port,
                subnet_index = excluded.subnet_index,
                ipv4_subnet = excluded.ipv4_subnet,
                ipv4_gateway = excluded.ipv4_gateway,
                ipv6_subnet = excluded.ipv6_subnet,
                ipv6_gateway = excluded.ipv6_gateway,
                dns_v4 = excluded.dns_v4,
                dns_v6 = excluded.dns_v6,
                mtu = excluded.mtu,
                use_preshared_keys = excluded.use_preshared_keys,
                is_enabled = excluded.is_enabled,
                comment = excluded.comment;
            """;

        cmd.Parameters.AddWithValue("$id", node.Id.ToString());
        cmd.Parameters.AddWithValue("$server_id", node.ServerId.ToString());
        cmd.Parameters.AddWithValue("$iface_name", node.InterfaceName.Trim());
        cmd.Parameters.AddWithValue("$public_key", ToDbNull(node.PublicKey));
        cmd.Parameters.AddWithValue("$protocol", (int)node.Protocol);
        cmd.Parameters.AddWithValue("$awg_params_json", ToDbNull(node.AwgParamsJson));
        cmd.Parameters.AddWithValue("$direction", (int)node.Direction);
        cmd.Parameters.AddWithValue("$endpoint_family", (int)node.EndpointFamily);
        cmd.Parameters.AddWithValue("$custom_endpoint_host", ToDbNull(node.CustomEndpointHost));
        cmd.Parameters.AddWithValue("$skip_firewall", node.SkipFirewall ? 1 : 0);
        cmd.Parameters.AddWithValue("$listen_port", node.ListenPort);
        cmd.Parameters.AddWithValue("$subnet_index", node.SubnetIndex);
        cmd.Parameters.AddWithValue("$ipv4_subnet", node.Ipv4Subnet.Trim());
        cmd.Parameters.AddWithValue("$ipv4_gateway", node.Ipv4Gateway.Trim());
        cmd.Parameters.AddWithValue("$ipv6_subnet", node.Ipv6Subnet.Trim());
        cmd.Parameters.AddWithValue("$ipv6_gateway", node.Ipv6Gateway.Trim());
        cmd.Parameters.AddWithValue("$dns_v4", node.DnsV4.Trim());
        cmd.Parameters.AddWithValue("$dns_v6", node.DnsV6.Trim());
        cmd.Parameters.AddWithValue("$mtu", node.Mtu.HasValue ? node.Mtu.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$use_preshared_keys", node.UsePresharedKeys ? 1 : 0);
        cmd.Parameters.AddWithValue("$is_enabled", node.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$comment", ToDbNull(node.Comment));
        cmd.Parameters.AddWithValue("$created_utc", node.CreatedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteNodeAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ingress_nodes WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<IngressClient>> GetAllClientsAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ingress_clients ORDER BY host_index ASC, name COLLATE NOCASE ASC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<IngressClient>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadClient(reader));
        return list;
    }

    public async Task<List<IngressClient>> GetClientsByNodeAsync(Guid ingressNodeId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ingress_clients WHERE ingress_node_id = $node_id ORDER BY host_index ASC, name COLLATE NOCASE ASC;";
        cmd.Parameters.AddWithValue("$node_id", ingressNodeId.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<IngressClient>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadClient(reader));
        return list;
    }

    public async Task<IngressClient?> GetClientByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ingress_clients WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadClient(reader) : null;
    }

    public async Task UpsertClientAsync(IngressClient client, CancellationToken ct = default)
    {
        if (client.Id == Guid.Empty)
            client.Id = Guid.NewGuid();
        if (client.CreatedUtc == default)
            client.CreatedUtc = DateTimeOffset.UtcNow;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ingress_clients (
                id, ingress_node_id, name, private_key, public_key, preshared_key, host_index,
                ipv4_address, ipv6_address, remote_endpoint, keepalive_seconds, extra_allowed_ips,
                awg_client_overrides_json, is_enabled, comment, created_utc
            ) VALUES (
                $id, $ingress_node_id, $name, $private_key, $public_key, $preshared_key, $host_index,
                $ipv4_address, $ipv6_address, $remote_endpoint, $keepalive_seconds, $extra_allowed_ips,
                $awg_client_overrides_json, $is_enabled, $comment, $created_utc
            )
            ON CONFLICT(id) DO UPDATE SET
                ingress_node_id = excluded.ingress_node_id,
                name = excluded.name,
                private_key = excluded.private_key,
                public_key = excluded.public_key,
                preshared_key = excluded.preshared_key,
                host_index = excluded.host_index,
                ipv4_address = excluded.ipv4_address,
                ipv6_address = excluded.ipv6_address,
                remote_endpoint = excluded.remote_endpoint,
                keepalive_seconds = excluded.keepalive_seconds,
                extra_allowed_ips = excluded.extra_allowed_ips,
                awg_client_overrides_json = excluded.awg_client_overrides_json,
                is_enabled = excluded.is_enabled,
                comment = excluded.comment;
            """;

        cmd.Parameters.AddWithValue("$id", client.Id.ToString());
        cmd.Parameters.AddWithValue("$ingress_node_id", client.IngressNodeId.ToString());
        cmd.Parameters.AddWithValue("$name", client.Name.Trim());
        cmd.Parameters.AddWithValue("$private_key", client.PrivateKey.Trim());
        cmd.Parameters.AddWithValue("$public_key", client.PublicKey.Trim());
        cmd.Parameters.AddWithValue("$preshared_key", ToDbNull(client.PresharedKey));
        cmd.Parameters.AddWithValue("$host_index", client.HostIndex);
        cmd.Parameters.AddWithValue("$ipv4_address", client.Ipv4Address.Trim());
        cmd.Parameters.AddWithValue("$ipv6_address", client.Ipv6Address.Trim());
        cmd.Parameters.AddWithValue("$remote_endpoint", ToDbNull(client.RemoteEndpoint));
        cmd.Parameters.AddWithValue("$keepalive_seconds", client.KeepaliveSeconds.HasValue ? client.KeepaliveSeconds.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$extra_allowed_ips", ToDbNull(client.ExtraAllowedIps));
        cmd.Parameters.AddWithValue("$awg_client_overrides_json", ToDbNull(client.AwgClientOverridesJson));
        cmd.Parameters.AddWithValue("$is_enabled", client.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$comment", ToDbNull(client.Comment));
        cmd.Parameters.AddWithValue("$created_utc", client.CreatedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteClientAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ingress_clients WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<HashSet<int>> GetUsedSubnetIndicesAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT subnet_index FROM ingress_nodes;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var set = new HashSet<int>();
        while (await reader.ReadAsync(ct))
            set.Add(reader.GetInt32(0));
        return set;
    }

    public async Task<HashSet<int>> GetUsedHostIndicesAsync(Guid ingressNodeId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT host_index FROM ingress_clients WHERE ingress_node_id = $node_id;";
        cmd.Parameters.AddWithValue("$node_id", ingressNodeId.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var set = new HashSet<int>();
        while (await reader.ReadAsync(ct))
            set.Add(reader.GetInt32(0));
        return set;
    }

    public async Task<HashSet<int>> GetUsedPortsForServerAsync(Guid serverId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT listen_port FROM ingress_nodes WHERE server_id = $server_id AND listen_port > 0;";
        cmd.Parameters.AddWithValue("$server_id", serverId.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var set = new HashSet<int>();
        while (await reader.ReadAsync(ct))
            set.Add(reader.GetInt32(0));
        return set;
    }

    public async Task<HashSet<string>> GetUsedInterfacesForServerAsync(Guid serverId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT iface_name FROM ingress_nodes WHERE server_id = $server_id;";
        cmd.Parameters.AddWithValue("$server_id", serverId.ToString());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct))
            set.Add(reader.GetString(0));
        return set;
    }

    private static IngressNode ReadNode(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        ServerId = Guid.Parse(r.GetString(r.GetOrdinal("server_id"))),
        InterfaceName = r.GetString(r.GetOrdinal("iface_name")),
        PublicKey = GetNullableString(r, "public_key"),
        Protocol = (TunnelProtocol)r.GetInt32(r.GetOrdinal("protocol")),
        AwgParamsJson = GetNullableString(r, "awg_params_json"),
        Direction = (IngressDirection)r.GetInt32(r.GetOrdinal("direction")),
        EndpointFamily = (TransportAddressFamily)r.GetInt32(r.GetOrdinal("endpoint_family")),
        CustomEndpointHost = GetNullableString(r, "custom_endpoint_host"),
        SkipFirewall = r.GetInt32(r.GetOrdinal("skip_firewall")) != 0,
        ListenPort = r.GetInt32(r.GetOrdinal("listen_port")),
        SubnetIndex = r.GetInt32(r.GetOrdinal("subnet_index")),
        Ipv4Subnet = r.GetString(r.GetOrdinal("ipv4_subnet")),
        Ipv4Gateway = r.GetString(r.GetOrdinal("ipv4_gateway")),
        Ipv6Subnet = r.GetString(r.GetOrdinal("ipv6_subnet")),
        Ipv6Gateway = r.GetString(r.GetOrdinal("ipv6_gateway")),
        DnsV4 = r.GetString(r.GetOrdinal("dns_v4")),
        DnsV6 = r.GetString(r.GetOrdinal("dns_v6")),
        Mtu = GetNullableInt(r, "mtu"),
        UsePresharedKeys = r.GetInt32(r.GetOrdinal("use_preshared_keys")) != 0,
        IsEnabled = r.GetInt32(r.GetOrdinal("is_enabled")) != 0,
        Comment = GetNullableString(r, "comment"),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")))
    };

    private static IngressClient ReadClient(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        IngressNodeId = Guid.Parse(r.GetString(r.GetOrdinal("ingress_node_id"))),
        Name = r.GetString(r.GetOrdinal("name")),
        PrivateKey = r.GetString(r.GetOrdinal("private_key")),
        PublicKey = r.GetString(r.GetOrdinal("public_key")),
        PresharedKey = GetNullableString(r, "preshared_key"),
        HostIndex = r.GetInt32(r.GetOrdinal("host_index")),
        Ipv4Address = r.GetString(r.GetOrdinal("ipv4_address")),
        Ipv6Address = r.GetString(r.GetOrdinal("ipv6_address")),
        RemoteEndpoint = GetNullableString(r, "remote_endpoint"),
        KeepaliveSeconds = GetNullableInt(r, "keepalive_seconds"),
        ExtraAllowedIps = GetNullableString(r, "extra_allowed_ips"),
        AwgClientOverridesJson = GetNullableString(r, "awg_client_overrides_json"),
        IsEnabled = r.GetInt32(r.GetOrdinal("is_enabled")) != 0,
        Comment = GetNullableString(r, "comment"),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")))
    };

    private static object ToDbNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static string? GetNullableString(SqliteDataReader r, string name)
    {
        var ord = r.GetOrdinal(name);
        return r.IsDBNull(ord) ? null : r.GetString(ord);
    }

    private static int? GetNullableInt(SqliteDataReader r, string name)
    {
        var ord = r.GetOrdinal(name);
        return r.IsDBNull(ord) ? null : r.GetInt32(ord);
    }
}
