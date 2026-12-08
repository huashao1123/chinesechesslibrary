using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 点击判定与闯关步数口径的回归测试。
/// 背景：点击判定曾把「点到空格」当成取消选中，导致所有走向空格的着法都落不了子；
/// 这些用例在 Core 层直接驱动与 UI 相同的判定逻辑，避免再被 UI 盲区放过。
/// </summary>
[TestClass]
public sealed class ClickRegressionTests
{
    private const string MateInOneFen = "4k4/R8/9/9/9/9/9/9/9/3K4R w - - 0 1";
    private const string MateInTwoFen = "4k4/9/RR7/9/9/9/9/9/9/3K5 w - - 0 1";

    private static Move M(string iccs) => Notation.TryParseIccs(iccs, out var m) ? m : throw new AssertFailedException(iccs);

    /// <summary>模拟 UI 的点击流程：选中 → 点落点 → 断言棋子真的从 from 移到 to。</summary>
    private static void ClickSelectThenMove(Board board, Side side, int from, int to)
    {
        var first = BoardClickResolver.Resolve(board, side, -1, [], from);
        Assert.AreEqual(BoardClickAction.Select, first.Action, $"点 ({from}) 应选中该子");
        Assert.IsTrue(first.LegalTargets!.Contains(to), $"({to}) 应是 ({from}) 的合法落点");

        var second = BoardClickResolver.Resolve(board, side, from, first.LegalTargets, to);
        Assert.AreEqual(BoardClickAction.Move, second.Action,
            $"已选中 ({from}) 后点合法落点 ({to})（格上值 {board[to]}）必须落子，不能当成取消选中");
        Assert.AreEqual(new Move((byte)from, (byte)to), second.Move);

        var mover = board[from];
        MoveGenerator.MakeMove(board, second.Move!.Value);
        Assert.AreEqual(0, board[from], "起点应已清空");
        Assert.AreEqual(mover, board[to], "棋子必须真的出现在落点上");
    }

    [TestMethod]
    [DataRow(6, 0, 5, 0, "兵前进到空格")]
    [DataRow(7, 1, 7, 2, "炮平移到空格")]
    [DataRow(9, 1, 7, 2, "马跳到空格")]
    [DataRow(9, 0, 8, 0, "车进一格到空格")]
    [DataRow(9, 4, 8, 4, "帅上一步到空格")]
    [DataRow(7, 1, 4, 1, "炮直线到空格")]
    public void Click_PieceToEmptySquare_ActuallyMoves(int fromRow, int fromCol, int toRow, int toCol, string label)
    {
        var board = Board.CreateInitial();
        var from = Board.Index(fromRow, fromCol);
        var to = Board.Index(toRow, toCol);
        Assert.AreEqual(0, board[to], $"{label}：目标格应为空格");
        ClickSelectThenMove(board.Clone(), Side.Red, from, to);
    }

    [TestMethod]
    public void Click_CaptureEnemy_StillMoves()
    {
        // 红车 (5,3) 吃黑车 (5,0)
        var board = Fen.Parse("4k4/9/9/9/9/r2R5/9/9/9/3K5 w - - 0 1");
        var from = Board.Index(5, 3);
        var to = Board.Index(5, 0);
        Assert.AreEqual((sbyte)-5, board[to]);
        ClickSelectThenMove(board, Side.Red, from, to);
        Assert.AreEqual((sbyte)5, board[to], "吃子后落点应是红车");
    }

    /// <summary>穷举：初始局面红方每一个合法着法（含全部走向空格的）都必须能通过点击落子。</summary>
    [TestMethod]
    public void Click_EveryLegalMoveFromInitial_IsPlayable()
    {
        var board = Board.CreateInitial();
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, Side.Red, legal);

        var toEmpty = 0;
        foreach (var move in legal)
        {
            if (board[move.To] == 0) toEmpty++;
            var work = board.Clone();
            ClickSelectThenMove(work, Side.Red, move.From, move.To);
            var expected = board.Clone();
            MoveGenerator.MakeMove(expected, move);
            CollectionAssert.AreEqual(
                Enumerable.Range(0, Board.Size).Select(i => expected[i]).ToArray(),
                Enumerable.Range(0, Board.Size).Select(i => work[i]).ToArray(), $"{move}");
        }
        Assert.IsTrue(toEmpty > 30, $"初始局面绝大多数着法走向空格，实际 {toEmpty} 个");
    }

    [TestMethod]
    public void Click_SwitchSelection_ThenMoveNewPiece()
    {
        var board = Board.CreateInitial();
        var cannon = Board.Index(7, 1);
        var knight = Board.Index(9, 1);
        var knightTarget = Board.Index(7, 2);

        var selectCannon = BoardClickResolver.Resolve(board, Side.Red, -1, [], cannon);
        Assert.AreEqual(BoardClickAction.Select, selectCannon.Action);
        var switched = BoardClickResolver.Resolve(board, Side.Red, cannon, selectCannon.LegalTargets, knight);
        Assert.AreEqual(BoardClickAction.Select, switched.Action, "点另一枚己方子应切换选中");
        Assert.IsTrue(switched.LegalTargets!.Contains(knightTarget));

        var moved = BoardClickResolver.Resolve(board, Side.Red, knight, switched.LegalTargets, knightTarget);
        Assert.AreEqual(BoardClickAction.Move, moved.Action);
        Assert.AreEqual(new Move((byte)knight, (byte)knightTarget), moved.Move);
        MoveGenerator.MakeMove(board, moved.Move!.Value);
        Assert.AreEqual((sbyte)4, board[knightTarget], "切换后走的是新选中的马");
        Assert.AreEqual((sbyte)6, board[cannon], "原来选中的炮原地不动");
    }

    [TestMethod]
    public void Click_CancelAndReject()
    {
        var board = Board.CreateInitial();
        var cannon = Board.Index(7, 1);
        var select = BoardClickResolver.Resolve(board, Side.Red, -1, [], cannon);
        var targets = select.LegalTargets!;

        // 点回同一子 → 取消
        Assert.AreEqual(BoardClickAction.Deselect, BoardClickResolver.Resolve(board, Side.Red, cannon, targets, cannon).Action);
        // 点合法落点之外的空格 → 取消
        var farEmpty = Board.Index(4, 4);
        Assert.AreEqual(0, board[farEmpty]);
        Assert.IsFalse(targets.Contains(farEmpty));
        Assert.AreEqual(BoardClickAction.Deselect, BoardClickResolver.Resolve(board, Side.Red, cannon, targets, farEmpty).Action);
        // 合法落点内的空格 → 落子，而不是取消
        var legalEmpty = targets.First(t => board[t] == 0);
        Assert.AreEqual(BoardClickAction.Move, BoardClickResolver.Resolve(board, Side.Red, cannon, targets, legalEmpty).Action);
        // 无选中时点空格 / 点对方棋子 → 拒绝
        Assert.AreEqual(BoardClickAction.Rejected, BoardClickResolver.Resolve(board, Side.Red, -1, [], farEmpty).Action);
        Assert.AreEqual(BoardClickAction.Rejected, BoardClickResolver.Resolve(board, Side.Red, -1, [], Board.Index(0, 0)).Action);
        // 点吃不到的对方棋子 → 拒绝
        Assert.AreEqual(BoardClickAction.Rejected, BoardClickResolver.Resolve(board, Side.Red, cannon, targets, Board.Index(2, 1)).Action);
    }

    /// <summary>闯关首题的解 b2b0 落点是空格：选子 → 点空格必须能走，并形成将死。</summary>
    [TestMethod]
    public void Click_BuiltinFirstPuzzleSolutionToEmptySquare_Works()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../puzzles/builtin.json"));
        Assert.IsTrue(File.Exists(path), $"找不到题库 {path}");
        var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)).RootElement[0];
        var fen = json.GetProperty("Fen").GetString()!;
        var solution = Notation.ParseIccsSequence(json.GetProperty("Solution").GetString()!);

        var board = Fen.Parse(fen);
        foreach (var move in solution)
        {
            Assert.AreEqual(0, board[move.To], "首题解法的落点应为空格");
            ClickSelectThenMove(board, Side.Red, move.From, move.To);
        }
        var status = Referee.Evaluate(board, Side.Black);
        Assert.AreEqual(GameEndReason.Checkmate, status.Reason);
    }

    // ---------- 闯关步数口径：按攻方手数 ----------

    [TestMethod]
    public void PuzzleSession_OneStepMate_SolvesOnFirstAttackerMove()
    {
        var s = new PuzzleSession(MateInOneFen, Side.Red, 1, [M("i9i0")]);
        Assert.AreEqual(PuzzleStepOutcome.Solved, s.TryAttackerMove(M("i9i0")));
        Assert.IsTrue(s.Solved && s.IsFinished);
        Assert.AreEqual(1, s.AttackerMoves, "1 步杀只数攻方 1 手");
    }

    [TestMethod]
    public void PuzzleSession_TwoStepMate_CountsOnlyAttackerMoves()
    {
        // 防守方自动应招 e0f0 不能计入步数，否则 2 步杀会被误判。
        var s = new PuzzleSession(MateInTwoFen, Side.Red, 2, [M("a2a1"), M("e0f0"), M("b2b0")]);
        Assert.AreEqual(0, s.AttackerMoves);
        var first = s.TryAttackerMove(M("a2a1"));
        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, first);
        Assert.AreEqual(1, s.AttackerMoves, "攻方 1 手 + 防守方自动应招，攻方手数仍是 1");
        Assert.IsFalse(s.IsFinished);
        Assert.AreEqual(M("b2b0"), s.NextExpected);

        var second = s.TryAttackerMove(M("b2b0"));
        Assert.AreEqual(PuzzleStepOutcome.Solved, second);
        Assert.AreEqual(2, s.AttackerMoves, "2 步杀 = 攻方 2 手");
    }

    [TestMethod]
    public void PuzzleSession_TwoStepMate_WrongFirstMoveDoesNotAdvance()
    {
        var s = new PuzzleSession(MateInTwoFen, Side.Red, 2, [M("a2a1"), M("e0f0"), M("b2b0")]);
        var wrong = s.TryAttackerMove(M("a2a3"));   // 合法但不是解法
        Assert.AreEqual(PuzzleStepOutcome.WrongMove, wrong);
        Assert.AreEqual(0, s.AttackerMoves);
        Assert.AreEqual(1, s.Mistakes);
        Assert.AreEqual(M("a2a1"), s.NextExpected, "走错不推进，仍是第 1 手");
        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, s.TryAttackerMove(M("a2a1")));
    }

    [TestMethod]
    public void PuzzleSession_InvalidSolution_IsFlaggedAndFailsSafely()
    {
        // 回归 M-10：题面解法含非法着法时，不能照单执行（会移动空格上的棋子），必须标记并判失败。
        var s = new PuzzleSession(Fen.Initial, Side.Red, 1, [M("a5a4")]);   // 初始局面 row 5 是空格
        Assert.IsTrue(s.InvalidSolution);

        var outcome = s.TryAttackerMove(M("a5a4"));
        Assert.AreEqual(PuzzleStepOutcome.Failed, outcome);
        Assert.IsTrue(s.IsFinished && s.Failed);
    }

    [TestMethod]
    public void PuzzleSession_ValidBuiltinSolutions_AreNotFlagged()
    {
        // 内置题库的解法应当全部合法；任何一道被标成 InvalidSolution 都说明题库/校验口径出了问题。
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "puzzles", "builtin.json")))
            root = Path.GetDirectoryName(root);
        Assert.IsNotNull(root, "找不到仓库 puzzles/builtin.json");

        using var doc = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "puzzles", "builtin.json")));
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var id = e.GetProperty("Id").GetString();
            var fen = e.GetProperty("Fen").GetString()!;
            var side = e.GetProperty("SideToMove").GetInt32() == 1 ? Side.Red : Side.Black;
            var mateIn = e.GetProperty("MateIn").GetInt32();
            var solution = Notation.ParseIccsSequence(e.GetProperty("Solution").GetString()!);
            var s = new PuzzleSession(fen, side, mateIn, solution);
            Assert.IsFalse(s.InvalidSolution, $"{id} 的解法被判定为非法");
        }
    }

    [TestMethod]
    public void PuzzleSession_OutOfMovesWithoutMate_FailsInsteadOfSoftLock()
    {
        // 1 步杀的题却只走了一手普通着法：攻方手数到 1 且未取胜 → 判失败，不再接受走子。
        var s = new PuzzleSession(Fen.Initial, Side.Red, 1, [M("a6a5")]);
        Assert.AreEqual(PuzzleStepOutcome.Failed, s.TryAttackerMove(M("a6a5")));
        Assert.IsTrue(s.Failed && s.IsFinished);
        Assert.AreEqual(1, s.AttackerMoves);
        Assert.AreEqual(PuzzleStepOutcome.Failed, s.TryAttackerMove(M("a6a5")), "已失败后不能再走子");
    }

    // ---------- 复盘失误数只数玩家自己的关键点 ----------

    [TestMethod]
    public void CountPlayerKeyPoints_OnlyCountsPlayersOwnMoves()
    {
        KeyPoint K(int ply) => new(ply, ErrorType.Generic, 100, default, default, Fen.Initial, [], []);
        var report = new ReviewReport([K(0), K(1), K(3)]);
        Assert.AreEqual(1, ReviewAnalyzer.CountPlayerKeyPoints(report, Side.Red), "第 0 手是红方走的");
        Assert.AreEqual(2, ReviewAnalyzer.CountPlayerKeyPoints(report, Side.Black), "第 1、3 手是黑方走的");
        Assert.AreEqual(0, ReviewAnalyzer.CountPlayerKeyPoints(new ReviewReport([]), Side.Red));
    }

    // ---------- 闯关进度即时刷新（解题后回首页要看到新进度） ----------

    [TestMethod]
    public void ListPuzzles_ReflectsNewAttemptImmediately()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../puzzles/builtin.json"));
        using var scope = new TempDbScope();
        var repo = new PuzzleRepository(scope.Db);
        var imported = repo.ImportBuiltin(path);
        Assert.IsTrue(imported > 0, "内置题库应导入成功");

        var before = repo.ListPuzzles();
        Assert.IsTrue(before.All(p => p.Stars == 0));
        var firstId = before[0].Id;

        repo.RecordAttempt(firstId, DateTime.UtcNow, true, 3, 1, 1000);
        var after = repo.ListPuzzles();   // 与首页重新进入时一样，新开连接查询
        Assert.AreEqual(3, after.Single(p => p.Id == firstId).Stars);
        Assert.AreEqual(1, after.Count(p => p.Stars > 0));
    }

    private sealed class TempDbScope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;

        public TempDbScope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-click-{Guid.NewGuid():N}.db");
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
