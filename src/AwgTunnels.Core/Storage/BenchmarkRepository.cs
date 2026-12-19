using AwgTunnels.Core.Models;
using Microsoft.Data.Sqlite;

namespace AwgTunnels.Core.Storage;

public sealed class BenchmarkRepository(AppDatabase db)
{
    public async Task InsertAsync(BenchmarkRun run, CancellationToken ct = default)
    {
        if (run.Id == Guid.Empty)
            run.Id = Guid.NewGuid();
        if (run.CreatedUtc == default)
            run.CreatedUtc = DateTimeOffset.UtcNow;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO benchmark_runs (
                id, tunnel_id, direction, protocol, address_family,
                packet_size, target_rate, bitrate_bps,
                retransmits, jitter_ms, loss_percent, raw_json, created_utc
            ) VALUES (
                $id, $tunnel_id, $direction, $protocol, $address_family,
                $packet_size, $target_rate, $bitrate_bps,
                $retransmits, $jitter_ms, $loss_percent, $raw_json, $created_utc
            );
            """;

        cmd.Parameters.AddWithValue("$id", run.Id.ToString());
        cmd.Parameters.AddWithValue("$tunnel_id", run.TunnelId.ToString());
        cmd.Parameters.AddWithValue("$direction", run.Direction);
        cmd.Parameters.AddWithValue("$protocol", run.Protocol);
        cmd.Parameters.AddWithValue("$address_family", run.AddressFamily);
        cmd.Parameters.AddWithValue("$packet_size", string.IsNullOrWhiteSpace(run.PacketSize) ? DBNull.Value : run.PacketSize.Trim());
        cmd.Parameters.AddWithValue("$target_rate", string.IsNullOrWhiteSpace(run.TargetRate) ? DBNull.Value : run.TargetRate.Trim());
        cmd.Parameters.AddWithValue("$bitrate_bps", run.BitrateBps.HasValue ? run.BitrateBps.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$retransmits", run.Retransmits.HasValue ? run.Retransmits.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$jitter_ms", run.JitterMs.HasValue ? run.JitterMs.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$loss_percent", run.LossPercent.HasValue ? run.LossPercent.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$raw_json", string.IsNullOrWhiteSpace(run.RawJson) ? DBNull.Value : run.RawJson);
        cmd.Parameters.AddWithValue("$created_utc", run.CreatedUtc.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<BenchmarkRun>> GetRecentAsync(int limit = 200, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM benchmark_runs ORDER BY created_utc DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 2000));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<BenchmarkRun>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadRun(reader));
        return list;
    }

    public async Task<List<BenchmarkRun>> GetByTunnelAsync(Guid tunnelId, int limit = 100, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM benchmark_runs WHERE tunnel_id = $tid ORDER BY created_utc DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$tid", tunnelId.ToString());
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<BenchmarkRun>();
        while (await reader.ReadAsync(ct))
            list.Add(ReadRun(reader));
        return list;
    }

    public async Task<Dictionary<Guid, BenchmarkRun>> GetLatestByTunnelMapAsync(CancellationToken ct = default)
    {
        var recent = await GetRecentAsync(1000, ct);
        var map = new Dictionary<Guid, BenchmarkRun>();
        foreach (var run in recent)
        {
            if (!map.ContainsKey(run.TunnelId))
                map[run.TunnelId] = run;
        }
        return map;
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM benchmark_runs;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static BenchmarkRun ReadRun(SqliteDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        TunnelId = Guid.Parse(r.GetString(r.GetOrdinal("tunnel_id"))),
        Direction = r.GetString(r.GetOrdinal("direction")),
        Protocol = r.GetString(r.GetOrdinal("protocol")),
        AddressFamily = r.GetString(r.GetOrdinal("address_family")),
        PacketSize = GetNullableString(r, "packet_size"),
        TargetRate = GetNullableString(r, "target_rate"),
        BitrateBps = GetNullableDouble(r, "bitrate_bps"),
        Retransmits = GetNullableInt(r, "retransmits"),
        JitterMs = GetNullableDouble(r, "jitter_ms"),
        LossPercent = GetNullableDouble(r, "loss_percent"),
        RawJson = GetNullableString(r, "raw_json"),
        CreatedUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_utc")))
    };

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

    private static int? GetNullableInt(SqliteDataReader r, string name)
    {
        var ord = r.GetOrdinal(name);
        return r.IsDBNull(ord) ? null : r.GetInt32(ord);
    }
}
