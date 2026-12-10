using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>最近一局的结果与耗时（趋势图用）。</summary>
public sealed record TrendPoint(int Index, int Result, int Blunders, int Seconds);

/// <summary>一类失误的次数（能力图用）。</summary>
public sealed record ErrorCount(string ErrorType, int Count);

/// <summary>一种悔棋原因的次数（能力图用）。</summary>
public sealed record UndoReasonCount(string Reason, int Count);

/// <summary>
/// 成长总结的 6 个维度（趋势 3 + 能力 3）。数据全部来自本地库，不改 schema：
/// 复盘分析完成后把关键点写入 review_points（此前只有 DDL、没有写入代码）。
/// </summary>
public sealed record GrowthSummary(
    IReadOnlyList<TrendPoint> Trend,
    int Wins, int Losses, int Draws,
    IReadOnlyList<ErrorCount> TopErrors,
    IReadOnlyList<UndoReasonCount> UndoReasons,
    int TotalPoints, int FixedPoints, int CorrectedPercent);

public sealed partial class GameRepository
{
    /// <summary>
    /// 复盘分析完成后写入关键点。同一局重复分析时先删后插，保证幂等。
    /// 不写 schema：review_points 表在 v1 迁移里就有，只是以前没有写入方。
    /// </summary>
    public void SaveReviewPoints(Guid gameId, ReviewReport report, Side playerSide)
    {
        using var connection = _db.Open();
        using var tx = connection.BeginTransaction();
        using (var del = connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM review_points WHERE game_id = $gid;";
            del.Parameters.AddWithValue("$gid", gameId.ToString());
            del.ExecuteNonQuery();
        }

        var idx = 0;
        foreach (var p in report.Points)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO review_points (game_id, idx, ply, error_type, loss_cp, played_move, best_move, fixed)
                VALUES ($gid, $idx, $ply, $etype, $loss, $played, $best, 0);
                """;
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.Parameters.AddWithValue("$idx", idx++);
            cmd.Parameters.AddWithValue("$ply", p.Ply);
            cmd.Parameters.AddWithValue("$etype", p.ErrorType.ToString());
            cmd.Parameters.AddWithValue("$loss", p.LossCp);
            cmd.Parameters.AddWithValue("$played", Notation.ToIccs(p.PlayedMove));
            cmd.Parameters.AddWithValue("$best", Notation.ToIccs(p.BestMove));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>第三屏走对后标记该关键点已修正。</summary>
    public void MarkReviewPointFixed(Guid gameId, int idx)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE review_points SET fixed = 1 WHERE game_id = $gid AND idx = $idx;";
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        cmd.Parameters.AddWithValue("$idx", idx);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 成长总结聚合：最近 10 局（按时间倒序）的胜负 / 失误 / 时长走势，
    /// 以及最近 10 局里最常犯的错、悔棋原因分布、复盘修正率。
    /// 没有棋谱时 Trend 为空、各项为 0，UI 自己隐藏卡片。
    /// </summary>
    public GrowthSummary Growth(int recentGames = 10)
    {
        using var connection = _db.Open();

        // 趋势：最近 10 局。ended_at 为空表示没下完，按 0 秒处理。
        var trend = new List<TrendPoint>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT result, COALESCE(blunder_count, 0),
                       CAST((julianday(COALESCE(ended_at, started_at)) - julianday(started_at)) * 86400 AS INTEGER)
                FROM games ORDER BY started_at DESC LIMIT $n;
                """;
            cmd.Parameters.AddWithValue("$n", recentGames);
            using var reader = cmd.ExecuteReader();
            var i = 0;
            while (reader.Read())
                trend.Add(new TrendPoint(i++, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));
        }

        // 能力：最常犯的错（review_points 按类型计数）
        var errors = new List<ErrorCount>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT rp.error_type, COUNT(*)
                FROM review_points rp
                JOIN games g ON g.id = rp.game_id
                WHERE g.id IN (SELECT id FROM games ORDER BY started_at DESC LIMIT $n)
                GROUP BY rp.error_type ORDER BY COUNT(*) DESC;
                """;
            cmd.Parameters.AddWithValue("$n", recentGames);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                errors.Add(new ErrorCount(reader.GetString(0), reader.GetInt32(1)));
        }

        // 悔棋原因分布
        var undos = new List<UndoReasonCount>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ue.reason, COUNT(*)
                FROM undo_events ue
                JOIN games g ON g.id = ue.game_id
                WHERE g.id IN (SELECT id FROM games ORDER BY started_at DESC LIMIT $n)
                GROUP BY ue.reason ORDER BY COUNT(*) DESC;
                """;
            cmd.Parameters.AddWithValue("$n", recentGames);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                undos.Add(new UndoReasonCount(reader.GetString(0), reader.GetInt32(1)));
        }

        // 复盘修正率：走对过的关键点 / 全部关键点
        var total = 0; var fixedCount = 0;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT COUNT(*), COALESCE(SUM(fixed), 0)
                FROM review_points WHERE game_id IN (SELECT id FROM games ORDER BY started_at DESC LIMIT $n);
                """;
            cmd.Parameters.AddWithValue("$n", recentGames);
            using var reader = cmd.ExecuteReader();
            if (reader.Read()) { total = reader.GetInt32(0); fixedCount = reader.GetInt32(1); }
        }

        var percent = total == 0 ? 0 : (int)Math.Round(fixedCount * 100.0 / total);
        return new GrowthSummary(
            trend,
            trend.Count(t => t.Result == 1), trend.Count(t => t.Result == 2), trend.Count(t => t.Result == 3),
            errors, undos, total, fixedCount, percent);
    }
}
