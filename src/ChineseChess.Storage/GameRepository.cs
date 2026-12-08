using ChineseChess.Core;
using ChineseChess.Core.Engine;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>对局仓储。每手一事务（INSERT moves + UPDATE games），断点续局、悔棋、终局、棋谱列表。</summary>
public sealed partial class GameRepository
{
    private readonly Db _db;

    public GameRepository(Db db) => _db = db;

    /// <summary>
    /// 从 ply 推导走子方。当前所有对局都从标准初始局面开始（红先），因此偶数手是红、奇数手是黑。
    /// <para>
    /// 不能写 <c>(Side)(ply % 2)</c>：<see cref="Side"/> 的取值是 Red=1 / Black=-1 / None=0，
    /// 偶数手会得到 None、奇数手会得到 Red，黑方永远不出现，复盘会把 AI 的着法当成玩家的。
    /// </para>
    /// </summary>
    private static Side MoverOfPly(int ply) => ply % 2 == 0 ? Side.Red : Side.Black;

    /// <summary>开新局：插 games 一行（单事务）。</summary>
    public void Create(GameRecord record)
    {
        using var connection = _db.Open();
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO games (id, started_at, ai_level, player_side, result, move_count, undo_count,
                               is_complete, review_skipped)
            VALUES ($id, $started, $level, $side, 0, 0, 0, 0, 0);
            """;
        cmd.Parameters.AddWithValue("$id", record.Id.ToString());
        cmd.Parameters.AddWithValue("$started", record.StartedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$level", record.AiLevelIndex + 1);
        cmd.Parameters.AddWithValue("$side", (int)record.PlayerSide);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>每手一事务：INSERT moves + UPDATE games.move_count（原子）。</summary>
    public void AppendMove(Guid gameId, MoveRecord move)
    {
        using var connection = _db.Open();
        using var tx = connection.BeginTransaction();

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO moves (game_id, ply, from_sq, to_sq, captured, is_check, eval_cp, eval_before_cp, eval_after_cp)
                VALUES ($gid, $ply, $from, $to, $captured, $check, $evalAfter, $evalBefore, $evalAfter);
                """;
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.Parameters.AddWithValue("$ply", move.Ply);
            cmd.Parameters.AddWithValue("$from", move.Move.From);
            cmd.Parameters.AddWithValue("$to", move.Move.To);
            cmd.Parameters.AddWithValue("$captured", move.Captured == 0 ? (object)DBNull.Value : ((int)move.Captured).ToString());
            cmd.Parameters.AddWithValue("$check", move.IsCheck ? 1 : 0);
            cmd.Parameters.AddWithValue("$evalAfter", move.EvalAfterCp);
            cmd.Parameters.AddWithValue("$evalBefore", move.EvalBeforeCp);
            cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE games SET move_count = $ply + 1 WHERE id = $gid;";
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.Parameters.AddWithValue("$ply", move.Ply);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>悔棋：删 ply≥n 的走法 + 记 undo_events + 更新计数（单事务）。</summary>
    public void Undo(Guid gameId, int fromPly, UndoReason reason, DateTime reasonAtUtc)
    {
        using var connection = _db.Open();
        using var tx = connection.BeginTransaction();

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM moves WHERE game_id = $gid AND ply >= $ply;";
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.Parameters.AddWithValue("$ply", fromPly);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO undo_events (game_id, ply, reason, at) VALUES ($gid, $ply, $reason, $at);";
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.Parameters.AddWithValue("$ply", fromPly);
            cmd.Parameters.AddWithValue("$reason", UndoReasons.ToString(reason));
            cmd.Parameters.AddWithValue("$at", reasonAtUtc.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE games SET move_count = $ply, undo_count = undo_count + 1 WHERE id = $gid;";
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.Parameters.AddWithValue("$ply", fromPly);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>终局落库（单事务）。</summary>
    public void Finish(GameRecord record)
    {
        using var connection = _db.Open();
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE games SET ended_at = $ended, result = $result, end_reason = $reason,
                             is_complete = $complete, final_fen = $fen
            WHERE id = $gid;
            """;
        cmd.Parameters.AddWithValue("$gid", record.Id.ToString());
        cmd.Parameters.AddWithValue("$ended", (record.EndedAtUtc ?? DateTime.UtcNow).ToString("O"));
        cmd.Parameters.AddWithValue("$result", record.Result);
        cmd.Parameters.AddWithValue("$reason", GameResultMapper.ToEndReasonString(record.EndReason));
        cmd.Parameters.AddWithValue("$complete", record.IsComplete ? 1 : 0);
        cmd.Parameters.AddWithValue("$fen", record.FinalFen ?? (object)DBNull.Value);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>断点续局：查未完成的对局（一条 SQL）。</summary>
    public GameRecord? ResumeUnfinished()
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, started_at, ai_level, player_side FROM games WHERE result = 0 ORDER BY started_at DESC LIMIT 1;";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        var id = reader.GetString(0);
        var started = TimeText.ParseUtcRoundtrip(reader.GetString(1));
        var levelIndex = reader.GetInt32(2) - 1;
        var side = (Side)reader.GetInt32(3);
        var level = AiLevel.FromIndex(levelIndex);

        var moves = new List<MoveRecord>();
        using var cmd2 = connection.CreateCommand();
        cmd2.CommandText = """
            SELECT ply, from_sq, to_sq, captured, is_check, eval_cp, eval_before_cp, eval_after_cp
            FROM moves WHERE game_id = $gid ORDER BY ply;
            """;
        cmd2.Parameters.AddWithValue("$gid", id);
        using var reader2 = cmd2.ExecuteReader();
            while (reader2.Read())
            {
                var ply = reader2.GetInt32(0);
                moves.Add(new MoveRecord(
                    ply,
                    new Move((byte)reader2.GetInt32(1), (byte)reader2.GetInt32(2)),
                    reader2.IsDBNull(3) ? (sbyte)0 : ParseCaptured(reader2.GetString(3)),
                    reader2.GetInt32(4) != 0,
                    reader2.IsDBNull(6) ? 0 : reader2.GetInt32(6),
                    reader2.IsDBNull(5) ? 0 : reader2.GetInt32(5),
                    MoverOfPly(ply)));
            }

        var undos = new List<UndoEvent>();
        using var cmd3 = connection.CreateCommand();
        cmd3.CommandText = "SELECT ply, reason, at FROM undo_events WHERE game_id = $gid ORDER BY id;";
        cmd3.Parameters.AddWithValue("$gid", id);
        using var reader3 = cmd3.ExecuteReader();
        while (reader3.Read())
            undos.Add(new UndoEvent(reader3.GetInt32(0), UndoReasons.Parse(reader3.GetString(1)), TimeText.ParseUtcRoundtrip(reader3.GetString(2))));

        return new GameRecord
        {
            Id = Guid.Parse(id),
            StartedAtUtc = started,
            AiLevelIndex = levelIndex,
            AiLevelName = level.Name,
            PlayerSide = side,
            Moves = moves,
            UndoEvents = undos
        };
    }

    /// <summary>
    /// 棋谱列表：分页只查索引字段（1000 局 ≤200 ms）。
    /// <paramref name="result"/> 为 null 表示不按结果筛选；1=玩家胜 2=玩家负 3=和。
    /// </summary>
    public IReadOnlyList<GameRecord> ListGames(int page, int pageSize = 50, int? result = null)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, started_at, ai_level, player_side, result, blunder_count, review_skipped,
                   move_count, undo_count
            FROM games WHERE ($result IS NULL OR result = $result)
            ORDER BY started_at DESC LIMIT $limit OFFSET $offset;
            """;
        cmd.Parameters.AddWithValue("$result", (object?)result ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$limit", pageSize);
        cmd.Parameters.AddWithValue("$offset", page * pageSize);
        using var reader = cmd.ExecuteReader();
        var list = new List<GameRecord>();
        while (reader.Read())
        {
            list.Add(new GameRecord
            {
                Id = Guid.Parse(reader.GetString(0)),
                StartedAtUtc = TimeText.ParseUtcRoundtrip(reader.GetString(1)),
                AiLevelIndex = reader.GetInt32(2) - 1,
                AiLevelName = AiLevel.FromIndex(reader.GetInt32(2) - 1).Name,
                PlayerSide = (Side)reader.GetInt32(3),
                Result = reader.GetInt32(4),
                BlunderCount = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                ReviewSkipped = reader.GetInt32(6) != 0,
                RecordedMoveCount = reader.GetInt32(7),
                RecordedUndoCount = reader.GetInt32(8),
                Moves = [],
                UndoEvents = []
            });
        }
        return list;
    }

    /// <summary>棋谱总数（可按结果筛选），供列表分页算总页数。</summary>
    public int CountGames(int? result = null)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM games WHERE ($result IS NULL OR result = $result);";
        cmd.Parameters.AddWithValue("$result", (object?)result ?? DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>难度自适应窗口：最近 5 局完整对局且未跳过复盘（按时间从新到旧）。</summary>
    public IReadOnlyList<GameSummary> RecentSummaries()
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT result, blunder_count FROM games
            WHERE is_complete = 1 AND review_skipped = 0
            ORDER BY started_at DESC LIMIT 5;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<GameSummary>();
        while (reader.Read())
        {
            var result = reader.GetInt32(0);   // 1=玩家胜 2=玩家负 3=和
            var blunders = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
            list.Add(new GameSummary(result == 1, result == 2, blunders));
        }
        return list;
    }

    public void Delete(Guid gameId)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM games WHERE id = $gid;";
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        cmd.ExecuteNonQuery();
    }

    /// <summary>记录复盘分析产出的失误数（供难度自适应使用）。</summary>
    public void SetBlunderCount(Guid gameId, int count)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE games SET blunder_count = $n WHERE id = $gid;";
        cmd.Parameters.AddWithValue("$n", count);
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 记录复盘时是否用过提示。只统计、不惩罚：不参与 blunder_count 与难度自适应。
    /// </summary>
    public void SetHintUsed(Guid gameId, bool used)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE games SET hint_used = $v WHERE id = $gid;";
        cmd.Parameters.AddWithValue("$v", used ? 1 : 0);
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        cmd.ExecuteNonQuery();
    }
}
