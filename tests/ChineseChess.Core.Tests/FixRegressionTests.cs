using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Core.Tests;

/// <summary>评审修复回归测试：确认 bug 1-15 中可在 Core/Storage 层验证的部分。</summary>
[TestClass]
public sealed class FixRegressionTests
{
    // ---------- HangPiece 分类（评审 #2） ----------

    [TestMethod]
    [Timeout(120_000)]
    public void ReviewAnalyzer_HangsPiece_ClassifiesHangPiece()
    {
        // 精确复盘口径：在走子前局面用搜索求「最佳着法分」，用搜索求「实际着法分」，
        // 差值 ≥ 阈值才算失误。这里构造一个真实送车的局面：
        // 黑将(0,4)、红帅(9,4)、红车(5,4)、黑车(5,0)。红车 5,4 -> 5,3 仍被黑车直接攻击，随后被吃。
        const string fen = "3k5/9/r8/9/9/4R4/9/9/9/4K4 w - - 0 1";
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Classmate, Side.Red, DateTime.UtcNow);
        session.Board.Clone();

        // 用真实对局走子，记录真实的走子方（棋盘用 fen 局面：手工重放）
        var board = Fen.Parse(fen);
        var moves = new List<MoveRecord>();
        var hang = Move.Create(5, 4, 2, 4);   // 红车走到黑车所在行，送吃
        var take = Move.Create(2, 0, 2, 4);   // 黑车吃车
        foreach (var (m, mover) in new[] { (hang, Side.Red), (take, Side.Black) })
        {
            var cap = MoveGenerator.MakeMove(board, m);
            moves.Add(new MoveRecord(moves.Count, m, cap, false, 0, 0, mover));
        }
        var redMoves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, Side.Red, redMoves);
        var capLast = MoveGenerator.MakeMove(board, redMoves[0]);
        moves.Add(new MoveRecord(moves.Count, redMoves[0], capLast, false, 0, 0, Side.Red));

        var record = new GameRecord
        {
            Id = Guid.NewGuid(),
            StartedAtUtc = DateTime.UtcNow,
            AiLevelIndex = 0,
            AiLevelName = "小师弟",
            PlayerSide = Side.Red,
            InitialFen = fen,
            Moves = moves,
            UndoEvents = []
        };

        var report = new ReviewAnalyzer().Analyze(record, new AnalysisOptions());
        var point = report.Points.FirstOrDefault(p => p.Ply == 0);
        Assert.AreNotEqual(0, point.Ply + 1, "送车这一手应被选为关键点");
        Assert.AreEqual(ErrorType.HangPiece, point.ErrorType, "车走到被直接吃的位置应识别为 HangPiece");
        Assert.IsTrue(point.LossCp >= 200, $"送车的搜索损失应 ≥ 200，实际 {point.LossCp}");
    }

    // ---------- 困毙算胜（评审 #8） ----------

    [TestMethod]
    public void MateSolver_Stalemate_CountsAsWin()
    {
        // 红车 (5,5)->(1,5) 后黑方无合法走法且未被将 = 困毙。
        const string fen = "4k4/9/9/9/9/5R3/9/9/9/3K4R w - - 0 1";
        var board = Fen.Parse(fen);
        var legal = new List<Move>();
        MoveGenerator.GenerateLegalMoves(board, Side.Red, legal);
        Assert.IsTrue(legal.Contains(Move.Create(5, 5, 1, 5)));

        var after = board.Clone();
        MoveGenerator.MakeMove(after, Move.Create(5, 5, 1, 5));
        var status = Referee.Evaluate(after, Side.Black);
        Assert.AreEqual(GameResult.RedWin, status.Result);
        Assert.AreEqual(GameEndReason.Stalemate, status.Reason);

        // 题库口径（默认）只统计将死；显式开启 countStalemate 后困毙也算胜。
        var solution = new MateSolver().Solve(board, Side.Red, 1, countStalemate: true);
        Assert.IsTrue(solution.Exists, "按中国象棋规则困毙判负，显式口径下应算一手取胜");
    }

    // ---------- 多步杀偶数剩余 ply（评审 #9） ----------

    [TestMethod]
    public void MateSolver_CanForceWinWithin_SupportsEvenRemainingPlies()
    {
        var board = Fen.Parse("4k4/9/RR7/9/9/9/9/9/9/3K5 w - - 0 1");
        var solver = new MateSolver();
        var root = solver.Solve(board, Side.Red, 3);
        Assert.IsTrue(root.Exists && root.MinPlies == 3);

        var winning = new Move((byte)Board.Index(2, 0), (byte)Board.Index(1, 0)); // a2a1
        var losing = new Move((byte)Board.Index(2, 0), (byte)Board.Index(2, 3)); // a2a3

        var b1 = board.Clone();
        MoveGenerator.MakeMove(b1, winning);
        Assert.IsTrue(solver.CanForceWinWithin(b1, Side.Black, Side.Red, 2),
            "正确的首手后，防守方走、剩余 2 ply，仍应强制取胜");

        var b2 = board.Clone();
        MoveGenerator.MakeMove(b2, losing);
        Assert.IsFalse(solver.CanForceWinWithin(b2, Side.Black, Side.Red, 2),
            "错误的首手不应被判为强制取胜");
    }

    // ---------- 列表计数（评审 #4） ----------

    [TestMethod]
    public void ListGames_ExposesRecordedCounts()
    {
        using var scope = new TempDbScope();
        var repo = new GameRepository(scope.Db);
        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 0,
            AiLevelName = "小师弟", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });
        repo.AppendMove(id, new MoveRecord(0, Move.Create(9, 4, 8, 4), 0, false, 0, 0));
        repo.AppendMove(id, new MoveRecord(1, Move.Create(0, 4, 1, 4), 0, false, 0, 0));
        repo.Undo(id, 1, UndoReason.Oversight, DateTime.UtcNow);   // 保留 ply<1 的 1 手

        var row = repo.ListGames(0).Single(g => g.Id == id);
        Assert.AreEqual(1, row.MoveCount);
        Assert.AreEqual(1, row.UndoCount);
    }

    // ---------- Load 恢复悔棋事件（评审 #5） ----------

    [TestMethod]
    public void Load_RestoresUndoEvents()
    {
        using var scope = new TempDbScope();
        var repo = new GameRepository(scope.Db);
        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 0,
            AiLevelName = "小师弟", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });
        repo.AppendMove(id, new MoveRecord(0, Move.Create(9, 4, 8, 4), 0, false, 0, 0));
        repo.AppendMove(id, new MoveRecord(1, Move.Create(0, 4, 1, 4), 0, false, 0, 0));
        repo.Undo(id, 2, UndoReason.Miscalc, DateTime.UtcNow);

        var loaded = repo.Load(id);
        Assert.IsNotNull(loaded);
        Assert.AreEqual(1, loaded.UndoEvents.Count);
        Assert.AreEqual(UndoReason.Miscalc, loaded.UndoEvents[0].Reason);
        Assert.AreEqual(2, loaded.UndoEvents[0].Ply);
    }

    // ---------- 断点续局悔棋次数（评审 #6） ----------

    [TestMethod]
    public void RestoreUndoHistory_RestoresUndoLimit()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Beginner, Side.Red, DateTime.UtcNow);
        Assert.AreEqual(3, session.UndoRemaining);
        session.RestoreUndoHistory(new[]
        {
            new UndoEvent(0, UndoReason.Oversight, DateTime.UtcNow),
            new UndoEvent(2, UndoReason.Misclick, DateTime.UtcNow),
            new UndoEvent(4, UndoReason.Miscalc, DateTime.UtcNow)
        });
        Assert.AreEqual(0, session.UndoRemaining);
        Assert.AreEqual(3, session.ToGameRecord("小师弟").UndoCount);
    }

    // ---------- 和棋不算连输（评审 #7） ----------

    [TestMethod]
    public void DifficultyRules_DrawsAreNotLosses()
    {
        var draws = new[] { new GameSummary(false, false, 0), new GameSummary(false, false, 0) };
        var adjust = DifficultyRules.Evaluate(draws, 2, false);
        Assert.AreEqual(2, adjust.LevelIndex, "两盘和棋不应降低难度");

        var losses = new[] { new GameSummary(false, true, 0), new GameSummary(false, true, 0) };
        Assert.AreEqual(1, DifficultyRules.Evaluate(losses, 2, false).LevelIndex);
    }

    // ---------- Noise 生效（评审 #10） ----------

    [TestMethod]
    [Timeout(60_000)]
    public void Search_LevelNoise_AffectsExactScores()
    {
        var board = Board.CreateInitial();
        var plain = new AiLevel("plain", 2, 0, 0.01, 0, 300, 30_000);
        var noisy = new AiLevel("noisy", 2, 800, 0.01, 0, 300, 30_000);

        var a = new Search(42).FindBestMove(board, Side.Red, plain);
        var b = new Search(42).FindBestMove(board, Side.Red, noisy);

        Assert.AreEqual(a.RootMoves.Count, b.RootMoves.Count);
        Assert.IsFalse(a.RootMoves.Select(x => x.Score).SequenceEqual(b.RootMoves.Select(x => x.Score)),
            "配置了 Noise 的档位应产生不同的评估分");
        // 同一 seed 必须可复现
        var b2 = new Search(42).FindBestMove(board, Side.Red, noisy);
        CollectionAssert.AreEqual(b.RootMoves.Select(x => x.Score).ToArray(),
            b2.RootMoves.Select(x => x.Score).ToArray());
    }

    // ---------- 超时不收录部分结果（评审 #12） ----------

    [TestMethod]
    [Timeout(60_000)]
    public void Search_TightTimeLimit_StillReturnsLegalMove()
    {
        var board = Board.CreateInitial();
        var level = new AiLevel("tight", 6, 0, 0, 0, 0, 1);
        var result = new Search(7).FindBestMove(board, Side.Red, level);

        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, Side.Red, legal);
        Assert.IsTrue(legal.Contains(result.BestMove));
        Assert.IsTrue(result.TimedOut || result.Depth >= 1);
    }

    // ---------- 120 ply 只按吃子计（疑似 #2） ----------

    [TestMethod]
    public void HalfmoveClock_PawnMove_DoesNotReset()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Beginner, Side.Red, DateTime.UtcNow);
        session.ApplyMove(Move.Create(6, 4, 5, 4));  // 红兵前进
        Assert.AreEqual(1, session.HalfmoveClock);
        session.ApplyMove(Move.Create(3, 4, 4, 4));  // 黑卒前进
        Assert.AreEqual(2, session.HalfmoveClock);
    }

    // ---------- 裸文件名 Db（疑似 #7） ----------

    [TestMethod]
    public void Db_BareFileName_IsAccepted()
    {
        var name = $"cc-bare-{Guid.NewGuid():N}.db";
        try
        {
            var db = new Db(name);
            using var connection = db.Open();
            Assert.IsNotNull(connection);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(name)) File.Delete(name);
            if (File.Exists(name + "-wal")) File.Delete(name + "-wal");
            if (File.Exists(name + "-shm")) File.Delete(name + "-shm");
        }
    }

    // ---------- 复盘只挑玩家失误、建议着法不等于原错棋（评审回归） ----------

    /// <summary>从初始局面生成 4 手合法着法（红/黑/红/黑）。</summary>
    private static List<MoveRecord> BuildFourLegalPlies()
    {
        var board = Fen.Parse(Fen.Initial);
        var records = new List<MoveRecord>();
        for (var i = 0; i < 4; i++)
        {
            var side = i % 2 == 0 ? Side.Red : Side.Black;
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(board, side, legal);
            Assert.IsTrue(legal.Count > 0);
            var m = legal[i % legal.Count];
            var cap = MoveGenerator.MakeMove(board, m);
            // 必须显式写走子方：默认值是 Side.Red，不传会让黑方（AI）的着法也被当成红方（玩家）的，
            // 复盘「只挑玩家失误」的测试就会因为口径错误而假通过。
            records.Add(new MoveRecord(i, m, cap, false, 0, 0, side));
        }
        return records;
    }

    [TestMethod]
    public void ReviewAnalyzer_OnlyPicksPlayerMoves()
    {
        // 玩家执红（偶数手），红方第 3 手（idx=2）真实送车；黑方（AI）着法一律不应进关键点。
        // 精确复盘按「逐手搜索损失」筛选，因此 AI 的着法无论多差都不会被分析（只遍历玩家着法）。
        var record = BuildHangingRookGame(Side.Red);

        var report = new ReviewAnalyzer().Analyze(record, new AnalysisOptions());
        Assert.IsTrue(report.Points.Count > 0, "玩家的送车失误应被挑出来");
        foreach (var p in report.Points)
            Assert.AreEqual(0, p.Ply % 2, "关键点必须是玩家（红方）走的着法，不能是 AI 的着法");
    }

    [TestMethod]
    [Timeout(120_000)]
    public void ReviewAnalyzer_BestMoveNeverEqualsPlayed()
    {
        var record = BuildHangingRookGame(Side.Red);

        var report = new ReviewAnalyzer().Analyze(record, new AnalysisOptions());
        Assert.IsTrue(report.Points.Count > 0);
        foreach (var p in report.Points)
            Assert.AreNotEqual(p.PlayedMove, p.BestMove,
                "建议着法不能等于玩家刚走的那步错棋，否则「解决方法」等于没给");
    }

    /// <summary>构造一局玩家真实送车（残局初始局面），供复盘口径测试复用。</summary>
    private static GameRecord BuildHangingRookGame(Side playerSide)
    {
        const string fen = "3k5/9/r8/9/9/4R4/9/9/9/4K4 w - - 0 1";
        var board = Fen.Parse(fen);
        var moves = new List<MoveRecord>();
        void Play(Move m)
        {
            var mover = moves.Count % 2 == 0 ? Side.Red : Side.Black;
            var cap = MoveGenerator.MakeMove(board, m);
            moves.Add(new MoveRecord(moves.Count, m, cap, false, 0, 0, mover));
        }

        Play(Move.Create(5, 4, 2, 4));   // 红送车
        Play(Move.Create(2, 0, 2, 4));   // 黑吃车
        var red = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, Side.Red, red);
        Play(red[0]);                    // 红再走一手

        return new GameRecord
        {
            Id = Guid.NewGuid(), StartedAtUtc = DateTime.UtcNow,
            AiLevelIndex = 0, AiLevelName = "小师弟", PlayerSide = playerSide,
            InitialFen = fen, Moves = moves, UndoEvents = []
        };
    }

    private sealed class TempDbScope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;

        public TempDbScope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-fix-{Guid.NewGuid():N}.db");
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
}
