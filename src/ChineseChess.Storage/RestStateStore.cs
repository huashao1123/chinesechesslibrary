using ChineseChess.Core;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>休息状态存储（rest_state 单行表），实现 Core 的 IRestStateStore 端口。</summary>
public sealed class RestStateStore : IRestStateStore
{
    private readonly Db _db;

    public RestStateStore(Db db) => _db = db;

    public RestState Load()
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT total_seconds, remaining_ms, is_resting, monotonic_anchor, wall_anchor, first_game_done
            FROM rest_state WHERE id = 1;
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return new RestState();

        return new RestState
        {
            TotalSeconds = reader.GetInt32(0),
            RemainingMs = reader.GetInt64(1),
            IsResting = reader.GetInt32(2) != 0,
            MonotonicAnchor = reader.GetInt64(3),
            WallAnchorUtc = reader.IsDBNull(4) ? null : TimeText.ParseUtcRoundtrip(reader.GetString(4)),
            FirstGameDone = reader.GetInt32(5) != 0
        };
    }

    public void Save(RestState state)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO rest_state (id, total_seconds, remaining_ms, is_resting, monotonic_anchor, wall_anchor, first_game_done)
            VALUES (1, $total, $remaining, $resting, $mono, $wall, $first)
            ON CONFLICT(id) DO UPDATE SET
                total_seconds = excluded.total_seconds,
                remaining_ms = excluded.remaining_ms,
                is_resting = excluded.is_resting,
                monotonic_anchor = excluded.monotonic_anchor,
                wall_anchor = excluded.wall_anchor,
                first_game_done = excluded.first_game_done;
            """;
        cmd.Parameters.AddWithValue("$total", state.TotalSeconds);
        cmd.Parameters.AddWithValue("$remaining", state.RemainingMs);
        cmd.Parameters.AddWithValue("$resting", state.IsResting ? 1 : 0);
        cmd.Parameters.AddWithValue("$mono", state.MonotonicAnchor);
        cmd.Parameters.AddWithValue("$wall", state.WallAnchorUtc?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$first", state.FirstGameDone ? 1 : 0);
        cmd.ExecuteNonQuery();
    }
}
