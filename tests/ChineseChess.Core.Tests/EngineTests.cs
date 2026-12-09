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

    /// <summary>
    /// 回归 H-1：静态搜索曾跨层复用同一份 captures 列表，递归返回后父层会用子局面的着法在父局面上走子，
    /// 导致搜索分数被污染。
    /// <para>
    /// 必须用「固定深度、无时间限制」的档位（TimeLimitMs=0），否则 CI 机器较慢时会在更浅的深度超时，
    /// 分数随深度变化（实测局面 1：深度 5 得 787、深度 6 得 1192），测试就会因机器性能而偶发失败。
    /// </para>
    /// </summary>
    [TestMethod]
    [Timeout(180_000)]
    public void Search_QuiescenceBuffersArePerDepth_ScoresAreNotCorrupted()
    {
        // 固定深度 6、无时限：结果只取决于搜索算法，与机器速度无关。
        var fixedDepth = new AiLevel("test-fixed", MaxDepth: 6, Noise: 0,
            BlunderRate: 0, MinBlunderLoss: 0, MaxBlunderLoss: 0, TimeLimitMs: 0);

        // 局面 1：黑方双马贴脸，红方双车。
        var b1 = Fen.Parse("4k4/4a4/9/9/9/2n1n4/9/9/2R1R4/4K4 w - - 0 1");
        var r1 = new Search(seed: 3).FindBestMove(b1, Side.Red, fixedDepth);
        Assert.IsFalse(r1.TimedOut, "固定深度不应超时");
        Assert.AreEqual(6, r1.Depth, "应完整搜到深度 6，否则分数不可比");
        Assert.AreEqual("e9f9", r1.BestMove.ToString());
        Assert.IsTrue(r1.Score > 1000, $"修复后该局面红方应明显占优，实际 {r1.Score}");

        // 局面 2：仕相全的中局，静态搜索需要延伸多手吃子链。
        var b2 = Fen.Parse("2bak4/9/2n1b4/p1p1p1p1p/9/9/P1P1P1P1P/1C2B1C1P/9/RNBAKABNR w - - 0 1");
        var r2 = new Search(seed: 3).FindBestMove(b2, Side.Red, fixedDepth);
        Assert.IsFalse(r2.TimedOut, "固定深度不应超时");
        Assert.AreEqual(6, r2.Depth, "应完整搜到深度 6，否则分数不可比");
        Assert.AreEqual("g7g3", r2.BestMove.ToString());
        Assert.IsTrue(r2.Score > 3700, $"修复后分数应高于修复前的 3689，实际 {r2.Score}");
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

    /// <summary>
    /// 回归 H-2：提示档必须无噪声、无失误注入；四档难度列表不能被它污染。
    /// </summary>
    [TestMethod]
    public void HintLevel_HasNoNoiseOrBlunder_AndIsNotInAllLevels()
    {
        Assert.AreEqual(0, AiLevel.Hint.Noise);
        Assert.AreEqual(0.0, AiLevel.Hint.BlunderRate);
        Assert.AreEqual(0, AiLevel.Hint.MinBlunderLoss, "MinBlunderLoss 必须为 0，否则失误注入会失效");
        Assert.AreEqual(4, AiLevel.All.Length, "提示档不属于四档难度，不能进 All");
        Assert.IsFalse(AiLevel.All.Contains(AiLevel.Hint));
    }

    /// <summary>提示档在「白吃车」局面必须稳定吃车，不能因失误注入而走别的。</summary>
    [TestMethod]
    [Timeout(30_000)]
    public void HintLevel_AlwaysTakesFreeRook()
    {
        var board = Fen.Parse("4k4/9/9/9/9/r2R5/9/9/9/3K5 w - - 0 1");
        var best = Move.Create(5, 3, 5, 0);

        for (var seed = 0; seed < 10; seed++)
        {
            var result = new Search(seed).FindBestMove(board, Side.Red, AiLevel.Hint);
            Assert.AreEqual(best, result.BestMove, $"seed={seed}：提示档不应注入失误");
        }
    }

    // ============================================================
    // 搜索路径：重复局面 / 长将（M-1）
    // ============================================================

    private static Search.PathPly P(ulong key, Side mover, bool check) => new(key, mover, check);

    /// <summary>本方段内每一手都将军 → 长将成立。</summary>
    [TestMethod]
    public void SearchPath_LongCheck_AllMovesCheck_IsLongCheck()
    {
        // 0:根 1:红将军 2:黑应 3:红将军（当前手，局面回到 key=1）
        var path = new List<Search.PathPly>
        {
            P(0, Side.None, false), P(1, Side.Red, true),
            P(2, Side.Black, false), P(1, Side.Red, true)
        };
        Assert.IsTrue(Search.SearchPath.IsLongCheck(path, lastSeen: 1, currentIndex: 3, Side.Red, currentGivesCheck: true));
    }

    /// <summary>段内夹了一手非将军 → 不是长将。</summary>
    [TestMethod]
    public void SearchPath_LongCheck_NonCheckInBetween_IsNotLongCheck()
    {
        var path = new List<Search.PathPly>
        {
            P(0, Side.None, false), P(1, Side.Red, true),
            P(2, Side.Black, false), P(1, Side.Red, false)
        };
        Assert.IsFalse(Search.SearchPath.IsLongCheck(path, lastSeen: 1, currentIndex: 3, Side.Red, currentGivesCheck: true));
    }

    /// <summary>只有区间外（lastSeen 之前）的将军，不能算作本段长将。</summary>
    [TestMethod]
    public void SearchPath_LongCheck_ChecksBeforeLastSeen_DoNotCount()
    {
        // 0 之前的将军不该影响 lastSeen=2 之后的判定
        var path = new List<Search.PathPly>
        {
            P(0, Side.None, false), P(9, Side.Red, true), P(1, Side.Black, false),
            P(2, Side.Red, false), P(1, Side.Black, false)
        };
        Assert.IsFalse(Search.SearchPath.IsLongCheck(path, lastSeen: 2, currentIndex: 4, Side.Black, currentGivesCheck: false));
    }

    /// <summary>当前这一手必须计入判定（旧实现漏掉 currentIndex，会少看一手）。</summary>
    [TestMethod]
    public void SearchPath_LongCheck_IncludesCurrentMove()
    {
        // 只有当前这一手是将军，段内没有更早的本方手 → 应判定为本方在将军
        var path = new List<Search.PathPly>
        {
            P(0, Side.None, false), P(1, Side.Red, true)
        };
        Assert.IsTrue(Search.SearchPath.IsLongCheck(path, lastSeen: 0, currentIndex: 1, Side.Red, currentGivesCheck: true),
            "当前这一手若被漏掉，sawMoverPly 会为 false");
    }

    /// <summary>
    /// 回归：搜索在「当前手还没压栈」时调用 IsLongCheck，currentIndex 等于 path.Count。
    /// 旧实现直接 path[currentIndex] 会抛 ArgumentOutOfRangeException（复盘/对局时 AI 搜索触发）。
    /// </summary>
    [TestMethod]
    public void SearchPath_LongCheck_CurrentIndexEqualToCount_DoesNotThrow()
    {
        // 根 + 红将军 + 黑应；当前手（红将军）尚未压栈。
        var path = new List<Search.PathPly>
        {
            P(0, Side.None, false), P(1, Side.Red, true), P(2, Side.Black, false)
        };

        var result = Search.SearchPath.IsLongCheck(
            path, lastSeen: 1, currentIndex: path.Count, Side.Red, currentGivesCheck: true);

        Assert.IsTrue(result, "当前手由 currentGivesCheck 提供，必须计入且不越界");
    }

    /// <summary>同样不越界，但当前手不是将军时应判定为非长将。</summary>
    [TestMethod]
    public void SearchPath_LongCheck_CurrentIndexEqualToCount_NonCheckIsNotLongCheck()
    {
        var path = new List<Search.PathPly>
        {
            P(0, Side.None, false), P(1, Side.Red, true), P(2, Side.Black, false)
        };

        Assert.IsFalse(Search.SearchPath.IsLongCheck(
            path, lastSeen: 1, currentIndex: path.Count, Side.Red, currentGivesCheck: false));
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
