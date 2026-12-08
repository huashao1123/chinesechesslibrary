using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 复盘链路的集成测试：真实落库 → Load → ReviewAnalyzer，覆盖「走子方归属」这一曾经出错的关键口径。
/// <para>回归 C1：存档 Mover 算错时，执红玩家的关键点会落在 AI 的着法上，执黑玩家的关键点恒为 0。</para>
/// </summary>
[TestClass]
public sealed class ReviewIntegrationTests
{
    private static string NewDbPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "chinesechess-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "chess.db");
    }

    /// <summary>落一局固定 6 手的棋（红黑交替），返回从数据库重新加载的棋谱。</summary>
    private static GameRecord PlayAndLoad(Side playerSide, out GameRepository repo, out string path)
    {
        path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        repo = new GameRepository(db);

        var id = Guid.NewGuid();
        var session = GameSession.StartNew(id, AiLevel.Classmate, playerSide, DateTime.UtcNow);
        repo.Create(session.ToGameRecord("同班同学"));

        // 每手取第一个合法着法，保证落库的是一盘真实可重放的棋。
        for (var ply = 0; ply < 6; ply++)
        {
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(session.Board, session.SideToMove, legal);
            var move = legal[0];
            var before = Evaluation.Evaluate(session.Board, Side.Red);
            var afterBoard = session.Board.Clone();
            MoveGenerator.MakeMove(afterBoard, move);
            var after = Evaluation.Evaluate(afterBoard, Side.Red);
            session.ApplyMove(move, before, after);
            repo.AppendMove(id, session.Moves[^1]);
        }

        var loaded = repo.Load(id);
        Assert.IsNotNull(loaded);
        return loaded;
    }

    [TestMethod]
    public void Review_PlayerRed_OnlyPicksRedMoves()
    {
        var record = PlayAndLoad(Side.Red, out var repo, out var path);
        try
        {
            // 修复前：Mover 为 None/Red，会把黑方（AI）着法当成玩家着法挑出来。
            CollectionAssert.AreEqual(
                new[] { Side.Red, Side.Black, Side.Red, Side.Black, Side.Red, Side.Black },
                record.Moves.Select(m => m.Mover).ToArray());

            var report = new ReviewAnalyzer().Analyze(record, new AnalysisOptions());
            foreach (var p in report.Points)
                Assert.AreEqual(0, p.Ply % 2, $"执红时关键点只能落在红方着法上，实际 ply={p.Ply}");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }

    [TestMethod]
    public void Review_PlayerBlack_CanProduceKeyPoints()
    {
        var record = PlayAndLoad(Side.Black, out var repo, out var path);
        try
        {
            // 修复前：Mover 永远不会等于 Black，关键点恒为 0，界面永远显示「这盘下得很稳」。
            Assert.IsTrue(record.Moves.Any(m => m.Mover == Side.Black), "执黑时黑方着法必须被正确标注");

            var report = new ReviewAnalyzer().Analyze(record, new AnalysisOptions());
            foreach (var p in report.Points)
                Assert.AreEqual(1, p.Ply % 2, $"执黑时关键点只能落在黑方着法上，实际 ply={p.Ply}");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }
}
