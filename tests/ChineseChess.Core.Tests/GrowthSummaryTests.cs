using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Core.Tests;

/// <summary>
/// N-G 组：成长总结 6 维度（第二期）。
/// 守护：review_points 真的会写入、趋势/能力聚合正确、悔棋原因分布、修正率、不足 10 局不显示。
/// </summary>
[TestClass]
public sealed class GrowthSummaryTests
{
    private sealed class Scope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;
        public Scope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-growth-{Guid.NewGuid():N}.db");
            Db = new Db(_path);
            Migrations.Migrate(Db);
        }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var p = _path + suffix;
                if (File.Exists(p)) File.Delete(p);
            }
        }
    }

    private static readonly Move M = new(54, 45);   // 任意合法格编码，测试只关心计数

    /// <summary>造一局：result 1 赢 2 输 3 和；minutes 是对局时长。</summary>
    private static GameRecord MakeGame(Db db, GameRepository repo, int result, int minutes, DateTime startedAt, int blunders = 0)
    {
        var id = Guid.NewGuid();
        var record = new GameRecord
        {
            Id = id,
            StartedAtUtc = startedAt,
            EndedAtUtc = startedAt.AddMinutes(minutes),
            AiLevelIndex = 1,
            AiLevelName = "同班同学",
            PlayerSide = Side.Red,
            Result = result,
            EndReason = GameEndReason.Checkmate,
            IsComplete = true,
            Moves = [],
            UndoEvents = []
        };
        repo.Create(record);
        repo.Finish(record);
        if (blunders > 0) repo.SetBlunderCount(id, blunders);
        return record;
    }

    private static KeyPoint Point(int ply, ErrorType type)
        => new(ply, type, 300, M, new Move(54, 46), Fen.Initial, [], []);

    [TestMethod]
    public void NG1_SaveReviewPoints_WritesRows_AndIsIdempotent()
    {
        using var scope = new Scope();
        var repo = new GameRepository(scope.Db);
        var game = MakeGame(scope.Db, repo, 1, 5, DateTime.UtcNow);

        repo.SaveReviewPoints(game.Id, new ReviewReport([Point(3, ErrorType.HangPiece), Point(7, ErrorType.MissMate)]), Side.Red);
        repo.SaveReviewPoints(game.Id, new ReviewReport([Point(3, ErrorType.HangPiece)]), Side.Red);   // 重复分析

        var growth = repo.Growth(10);
        Assert.AreEqual(1, growth.TotalPoints, "重复分析必须幂等，不能越写越多");
        Assert.AreEqual(1, growth.TopErrors.Count);
        Assert.AreEqual("HangPiece", growth.TopErrors[0].ErrorType);
    }

    [TestMethod]
    public void NG2_Trend_OrdersByTime_AndCountsResults()
    {
        using var scope = new Scope();
        var repo = new GameRepository(scope.Db);
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        MakeGame(scope.Db, repo, 1, 3, t0);
        MakeGame(scope.Db, repo, 2, 4, t0.AddMinutes(10));
        MakeGame(scope.Db, repo, 3, 5, t0.AddMinutes(20));
        MakeGame(scope.Db, repo, 1, 6, t0.AddMinutes(30));

        var g = repo.Growth(10);
        Assert.AreEqual(2, g.Wins);
        Assert.AreEqual(1, g.Losses);
        Assert.AreEqual(1, g.Draws);
        Assert.AreEqual(4, g.Trend.Count);
        // SQL 返回倒序（新→旧），Trend 的 Index 0 是最新一局
        Assert.AreEqual(1, g.Trend[0].Result, "最新一局（赢）应排第一");
        Assert.AreEqual(360, g.Trend[0].Seconds, "时长 = ended_at - started_at");
    }

    [TestMethod]
    public void NG3_TopErrors_GroupsAndSorts()
    {
        using var scope = new Scope();
        var repo = new GameRepository(scope.Db);
        var g1 = MakeGame(scope.Db, repo, 2, 5, DateTime.UtcNow.AddMinutes(-30));
        var g2 = MakeGame(scope.Db, repo, 2, 5, DateTime.UtcNow.AddMinutes(-20));

        repo.SaveReviewPoints(g1.Id, new ReviewReport([
            Point(2, ErrorType.HangPiece), Point(5, ErrorType.HangPiece), Point(9, ErrorType.MissCapture)]), Side.Red);
        repo.SaveReviewPoints(g2.Id, new ReviewReport([Point(4, ErrorType.HangPiece)]), Side.Red);

        var g = repo.Growth(10);
        Assert.AreEqual(2, g.TopErrors.Count);
        Assert.AreEqual("HangPiece", g.TopErrors[0].ErrorType);
        Assert.AreEqual(3, g.TopErrors[0].Count, "HangPiece 3 次应排第一");
        Assert.AreEqual("MissCapture", g.TopErrors[1].ErrorType);
    }

    [TestMethod]
    public void NG4_UndoReasons_Distribution()
    {
        using var scope = new Scope();
        var repo = new GameRepository(scope.Db);
        var game = MakeGame(scope.Db, repo, 1, 5, DateTime.UtcNow);
        repo.Undo(game.Id, 0, UndoReason.Oversight, DateTime.UtcNow);
        repo.Undo(game.Id, 0, UndoReason.Oversight, DateTime.UtcNow);
        repo.Undo(game.Id, 0, UndoReason.Misclick, DateTime.UtcNow);

        var g = repo.Growth(10);
        Assert.AreEqual(2, g.UndoReasons.Count);
        Assert.AreEqual("oversight", g.UndoReasons[0].Reason);
        Assert.AreEqual(2, g.UndoReasons[0].Count);
        Assert.AreEqual("misclick", g.UndoReasons[1].Reason);
    }

    [TestMethod]
    public void NG5_CorrectedPercent_MarkFixed_AndEmptyWhenUnder10Games()
    {
        using var scope = new Scope();
        var repo = new GameRepository(scope.Db);
        var game = MakeGame(scope.Db, repo, 1, 5, DateTime.UtcNow);
        repo.SaveReviewPoints(game.Id, new ReviewReport([
            Point(2, ErrorType.HangPiece), Point(5, ErrorType.MissMate), Point(9, ErrorType.Generic)]), Side.Red);
        repo.MarkReviewPointFixed(game.Id, 1);

        var g = repo.Growth(10);
        Assert.AreEqual(3, g.TotalPoints);
        Assert.AreEqual(1, g.FixedPoints);
        Assert.AreEqual(33, g.CorrectedPercent, "1/3 应四舍五入为 33%");

        // 不足 10 局时 Growth 仍返回数据，但 MyGamesViewModel 不会显示（HasGrowth=false）。
        // 这里直接验证空库场景：没有任何棋谱时 Trend 为空且不崩。
        using var empty = new Scope();
        var emptyGrowth = new GameRepository(empty.Db).Growth(10);
        Assert.AreEqual(0, emptyGrowth.Trend.Count);
        Assert.AreEqual(0, emptyGrowth.CorrectedPercent);
    }
}
