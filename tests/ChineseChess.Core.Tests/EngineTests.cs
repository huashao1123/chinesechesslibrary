using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Tests;

/// <summary>AI 引擎测试。重点是「搜索是否真的找到了好棋」和「难度档位是否真的不同」。</summary>
[TestClass]
public sealed class EngineTests
{
    // ============================================================
    // 评估
    // ============================================================

    /// <summary>初始局面完全对称，红黑视角分数之和应为 0。</summary>
    [TestMethod]
    public void Evaluation_InitialPosition_IsSymmetric()
    {
        var board = Board.CreateInitial();

        var red = Evaluation.Evaluate(board, Side.Red);
        var black = Evaluation.Evaluate(board, Side.Black);

        Assert.AreEqual(0, red + black, "红黑视角分数应互为相反数");
    }

    /// <summary>吃掉对方一个车后，己方评估应显著上升。</summary>
    [TestMethod]
    public void Evaluation_LosingARook_DropsScore()
    {
        var board = Fen.Parse("4k4/9/9/9/9/9/9/9/9/3K5 w - - 0 1");
        var withRook = board.Clone();
        withRook[5, 4] = 5;   // 红车

        var withoutRook = Evaluation.Evaluate(board, Side.Red);
        var withRookScore = Evaluation.Evaluate(withRook, Side.Red);

        Assert.IsTrue(withRookScore > withoutRook + 800, "多一个车应至少多 800 分");
    }

    // ============================================================
    // 搜索
    // ============================================================

    /// <summary>搜索不能修改调用方的棋盘。</summary>
    [TestMethod]
    public void Search_DoesNotMutateCallerBoard()
    {
        var board = Board.CreateInitial();
        var before = board.ToAscii();

        var engine = new Search(seed: 1);
        engine.FindBestMove(board, Side.Red, AiLevel.Classmate);

        Assert.AreEqual(before, board.ToAscii(), "搜索结束后调用方棋盘必须原样");
    }

    /// <summary>
    /// 一步杀：搜索必须找到「走完对方就被将死」的着法。
    /// <para>不断言具体走法——这个局面存在多个杀法（对脸将封住了一路逃生格），断言唯一解会很脆。</para>
    /// </summary>
    [TestMethod]
    [Timeout(30_000)]
    public void Search_FindsMateInOne()
    {
        // 黑将 (0,4)；红车 (1,0) 封住 row 1；红车 (9,8) 可横移到 row 0 将死
        var board = Fen.Parse("4k4/R8/9/9/9/9/9/9/9/5K2R w - - 0 1");

        var engine = new Search(seed: 7);
        var result = engine.FindBestMove(board, Side.Red, AiLevel.Master);

        Assert.IsTrue(result.Score > Search.MateScore - 100,
            $"应识别为杀棋，实际分数 {result.Score}，走了 {result.BestMove}");

        var after = board.Clone();
        MoveGenerator.MakeMove(after, result.BestMove);
        var status = Referee.Evaluate(after, Side.Black);

        Assert.AreEqual(GameResult.RedWin, status.Result,
            $"走的 {result.BestMove} 之后黑方并没有输（实际 {status.Reason}）");
    }

    /// <summary>白吃一个车：黑方没有任何子能反吃。</summary>
    [TestMethod]
    [Timeout(30_000)]
    public void Search_TakesFreeRook()
    {
        // 红车 (5,4)、黑车 (5,0)，同一行中间无子；黑方只有将
        var board = Fen.Parse("4k4/9/9/9/9/r2R5/9/9/9/3K5 w - - 0 1");

        var engine = new Search(seed: 3);
        var result = engine.FindBestMove(board, Side.Red, AiLevel.Master);

        Assert.AreEqual(Move.Create(5, 3, 5, 0), result.BestMove, "应吃掉 (5,0) 的黑车");
        Assert.IsTrue(result.Score > 800, $"吃车后应大幅领先，实际 {result.Score}");
    }

    /// <summary>没有合法走法时返回默认值，不抛异常。</summary>
    [TestMethod]
    public void Search_NoLegalMoves_ReturnsDefault()
    {
        // 黑将已被将死，轮黑方走
        var board = Fen.Parse("R3k4/8R/9/9/9/9/9/9/9/3K5 b - - 0 1");

        var engine = new Search(seed: 5);
        var result = engine.FindBestMove(board, Side.Black, AiLevel.Master);

        Assert.AreEqual(0, result.RootMoves.Count);
        Assert.IsTrue(result.Score <= -Search.MateScore + 100, "应将死判为负分");
    }

    /// <summary>取消令牌应立即返回，不卡住。</summary>
    [TestMethod]
    [Timeout(10_000)]
    public void Search_Cancellation_ReturnsQuickly()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var engine = new Search(seed: 9);
        var board = Board.CreateInitial();

        var result = engine.FindBestMove(board, Side.Red, AiLevel.Master, cts.Token);

        Assert.IsTrue(result.TimedOut, "已取消的搜索应标记 TimedOut");
    }

    // ============================================================
    // 难度
    // ============================================================

    /// <summary>四档配置必须单调：越强，深度越高、噪声越小、失误率越低。</summary>
    [TestMethod]
    public void AiLevels_AreMonotonic()
    {
        var levels = AiLevel.All;

        for (var i = 1; i < levels.Length; i++)
        {
            Assert.IsTrue(levels[i].MaxDepth >= levels[i - 1].MaxDepth, $"{levels[i].Name} 深度不应低于前一档");
            Assert.IsTrue(levels[i].Noise <= levels[i - 1].Noise, $"{levels[i].Name} 噪声不应高于前一档");
            Assert.IsTrue(levels[i].BlunderRate <= levels[i - 1].BlunderRate, $"{levels[i].Name} 失误率不应高于前一档");
        }

        Assert.AreEqual(0.0, AiLevel.Master.BlunderRate, "最强档不应注入失误");
    }

    /// <summary>最弱档必须真的会走不同的棋——否则四档只是四个名字。</summary>
    [TestMethod]
    [Timeout(120_000)]
    public void BeginnerLevel_ActuallyBlunders()
    {
        // 用初始局面：各走法分数接近，L1 的失误注入才有发挥空间
        var board = Board.CreateInitial();
        var distinct = new HashSet<Move>();
        const int trials = 30;

        for (var seed = 0; seed < trials; seed++)
        {
            var engine = new Search(seed);
            var result = engine.FindBestMove(board, Side.Red, AiLevel.Beginner);
            distinct.Add(result.BestMove);
        }

        Assert.IsTrue(distinct.Count > 1,
            $"L1 在 {trials} 次搜索中只走了 {distinct.Count} 种着法——失误注入没生效");
    }

    /// <summary>最强档必须稳定走最优，不能有随机性。</summary>
    [TestMethod]
    [Timeout(60_000)]
    public void MasterLevel_IsDeterministic()
    {
        var board = Fen.Parse("4k4/9/9/9/9/r2R5/9/9/9/3K5 w - - 0 1");
        var best = Move.Create(5, 3, 5, 0);

        for (var seed = 0; seed < 5; seed++)
        {
            var engine = new Search(seed);
            var result = engine.FindBestMove(board, Side.Red, AiLevel.Master);
            Assert.AreEqual(best, result.BestMove, "最强档应每次走同一最优着法");
        }
    }

    /// <summary>四档在初始局面的实际耗时。只报告，不断言——用来确认 AI 思考时间在可接受范围。</summary>
    [TestMethod]
    [Timeout(180_000)]
    public void Performance_AllLevels_OnInitialPosition()
    {
        var board = Board.CreateInitial();

        foreach (var level in AiLevel.All)
        {
            var engine = new Search(seed: 1);
            var result = engine.FindBestMove(board, Side.Red, level);

            Console.WriteLine($"{level.Name,-6} 深度 {result.Depth}  " +
                              $"{result.Elapsed.TotalMilliseconds,7:0} ms  " +
                              $"节点 {result.Nodes,9:N0}  " +
                              $"{(result.TimedOut ? "超时" : "完成")}  走了 {result.BestMove}");
        }
    }
}
