using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Tests;

/// <summary>P0 缺陷回归测试：长将交替序列、MateSolver 假杀、搜索并发隔离、终局原因往返。</summary>
[TestClass]
public sealed class P0RegressionTests
{
    // ---------- P0-3 长将判定必须识别真实红黑交替序列 ----------
    [TestMethod]
    public void LongCheck_RealAlternatingSequence_IsDetected()
    {
        var tracker = new RepetitionTracker();
        // 同一局面键（含走子方）第 1 次出现：红走后将军。
        tracker.Push(100, Side.Red, true);
        // 第 2 次出现：中间黑应了一手（非将军），红再次将军。
        tracker.Push(100, Side.Black, false);
        tracker.Push(100, Side.Red, true);
        Assert.IsTrue(tracker.IsLongCheckBy(100, Side.Red),
            "红方两次出现之间自己每手都将军，应判长将");
        Assert.IsFalse(tracker.IsLongCheckBy(100, Side.Black));
    }

    [TestMethod]
    public void LongCheck_InterruptedByNonCheck_IsNotDetected()
    {
        var tracker = new RepetitionTracker();
        tracker.Push(200, Side.Red, true);
        tracker.Push(200, Side.Black, false);
        tracker.Push(200, Side.Red, false);  // 红中间夹了一手非将军
        Assert.IsFalse(tracker.IsLongCheckBy(200, Side.Red));
    }

    // ---------- P0-4 MateSolver 不得把「某分支有解」误判为强制杀 ----------
    [TestMethod]
    public void MateSolver_NoMateInPosition_ReturnsFalse()
    {
        // 初始局面红方不可能在 1 或 3 层内强制将死。
        var board = Board.CreateInitial();
        var solver = new MateSolver();
        Assert.IsFalse(solver.Solve(board, Side.Red, 1).Exists);
        Assert.IsFalse(solver.Solve(board, Side.Red, 3).Exists);
    }

    [TestMethod]
    public void MateSolver_BranchWithEscape_IsNotForcedMate()
    {
        // 黑将有多个逃生格，红方仅一车无法强制将死。
        var board = Fen.Parse("4k4/9/9/9/9/9/9/9/9/4R3K w - - 0 1");
        var solver = new MateSolver();
        Assert.IsFalse(solver.Solve(board, Side.Red, 3).Exists,
            "防守方有逃生路线时不能误判为强制杀");
    }

    [TestMethod]
    public void MateSolver_RealMateInOne_IsDetected()
    {
        var board = Fen.Parse("4k4/R8/9/9/9/9/9/9/9/5K2R w - - 0 1");
        var solver = new MateSolver();
        var result = solver.Solve(board, Side.Red, 1);
        Assert.IsTrue(result.Exists && result.MinPlies == 1 && result.SolutionCount > 0);
    }

    // ---------- P0-2 同一 Search 实例并发调用不得互相污染 ----------
    [TestMethod]
    [Timeout(60_000)]
    public void Search_ConcurrentCalls_ReturnLegalMovesForOwnBoard()
    {
        var engine = new Search(seed: 42);
        using var cts = new CancellationTokenSource();
        var boards = new[]
        {
            Fen.Parse("4k4/9/9/9/9/r2R5/9/9/9/3K5 w - - 0 1"),   // 红车可吃黑车
            Fen.Parse("4k4/R8/9/9/9/9/9/9/9/5K2R w - - 0 1"),    // 一步杀
            Board.CreateInitial()
        };
        var sides = new[] { Side.Red, Side.Red, Side.Red };

        Parallel.For(0, 30, i =>
        {
            // 每个线程用独立棋盘实例：GenerateLegalMoves / FindBestMove 都会 make/unmake，
            // 共享实例上的并发会被测试自身的检查逻辑污染，不能用来验证引擎隔离性。
            var b = boards[i % boards.Length].Clone();
            var result = engine.FindBestMove(b, sides[i % sides.Length], AiLevel.Beginner, cts.Token);
            var legal = new List<Move>(64);
            // GenerateLegalMoves 会在传入棋盘上 make/unmake；必须克隆，避免多个并行线程
            // 在同一共享 board 实例上互相看到临时中间局面。
            MoveGenerator.GenerateLegalMoves(b.Clone(), sides[i % sides.Length], legal);
            Assert.IsTrue(legal.Contains(result.BestMove),
                $"第 {i} 轮返回的着法 {result.BestMove} 不属于传入局面的合法着法");
        });
    }

    // ---------- P0-9 终局原因字符串往返 ----------
    [TestMethod]
    public void EndReason_AllValues_RoundTrip()
    {
        foreach (GameEndReason reason in Enum.GetValues<GameEndReason>())
        {
            var text = GameResultMapper.ToEndReasonString(reason);
            Assert.AreEqual(reason, GameResultMapper.ParseEndReasonString(text), $"往返失败：{reason}");
        }
        // 兼容历史数据：旧版直接写入枚举名。
        Assert.AreEqual(GameEndReason.LongCheck, GameResultMapper.ParseEndReasonString("LongCheck"));
        Assert.AreEqual(GameEndReason.SixtyMoves, GameResultMapper.ParseEndReasonString("SixtyMoves"));
    }
}
