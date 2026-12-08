using ChineseChess.Core;
using ChineseChess.Core.Engine;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>按 id 加载完整棋谱（回放用）。</summary>
public sealed partial class GameRepository
{
    public GameRecord? Load(Guid gameId)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT started_at, ended_at, ai_level, player_side, result, end_reason,
                   blunder_count, fixed_count, review_skipped, is_complete, final_fen
            FROM games WHERE id = $gid;
            """;
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        var levelIndex = reader.GetInt32(2) - 1;
        var level = AiLevel.FromIndex(levelIndex);
        var moves = new List<MoveRecord>();
        using (var cmd2 = connection.CreateCommand())
        {
            cmd2.CommandText = """
                SELECT ply, from_sq, to_sq, captured, is_check, eval_before_cp, eval_after_cp
                FROM moves WHERE game_id = $gid ORDER BY ply;
                """;
            cmd2.Parameters.AddWithValue("$gid", gameId.ToString());
            using var r2 = cmd2.ExecuteReader();
            while (r2.Read())
            {
                var ply = r2.GetInt32(0);
                moves.Add(new MoveRecord(
                    ply,
                    new Move((byte)r2.GetInt32(1), (byte)r2.GetInt32(2)),
                    r2.IsDBNull(3) ? (sbyte)0 : ParseCaptured(r2.GetString(3)),
                    r2.GetInt32(4) != 0,
                    r2.IsDBNull(5) ? 0 : r2.GetInt32(5),
                    r2.IsDBNull(6) ? 0 : r2.GetInt32(6),
                    MoverOfPly(ply)));
            }
        }

        var undos = new List<UndoEvent>();
        using (var cmd3 = connection.CreateCommand())
        {
            cmd3.CommandText = "SELECT ply, reason, at FROM undo_events WHERE game_id = $gid ORDER BY id;";
            cmd3.Parameters.AddWithValue("$gid", gameId.ToString());
            using var r3 = cmd3.ExecuteReader();
            while (r3.Read())
                undos.Add(new UndoEvent(
                    r3.GetInt32(0), UndoReasons.Parse(r3.GetString(1)), TimeText.ParseUtcRoundtrip(r3.GetString(2))));
        }

        return new GameRecord
        {
            Id = gameId,
            StartedAtUtc = TimeText.ParseUtcRoundtrip(reader.GetString(0)),
            EndedAtUtc = reader.IsDBNull(1) ? null : TimeText.ParseUtcRoundtrip(reader.GetString(1)),
            AiLevelIndex = levelIndex,
            AiLevelName = level.Name,
            PlayerSide = (Side)reader.GetInt32(3),
            Result = reader.GetInt32(4),
            EndReason = reader.IsDBNull(5) ? GameEndReason.None : GameResultMapper.ParseEndReasonString(reader.GetString(5)),
            BlunderCount = reader.IsDBNull(6) ? null : reader.GetInt32(6),
            FixedCount = reader.IsDBNull(7) ? null : reader.GetInt32(7),
            ReviewSkipped = reader.GetInt32(8) != 0,
            IsComplete = reader.GetInt32(9) != 0,
            FinalFen = reader.IsDBNull(10) ? null : reader.GetString(10),
            Moves = moves,
            UndoEvents = undos
        };
    }

    /// <summary>
    /// moves.captured 列存的是棋盘编码（带符号的 sbyte 文本）。坏数据不能让整盘棋谱读不出来：
    /// 解析失败按「无吃子」处理，而不是抛异常炸掉回放/复盘。
    /// </summary>
    private static sbyte ParseCaptured(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return sbyte.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : (sbyte)0;
    }
}
