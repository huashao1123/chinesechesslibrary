using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 复盘「失误计算」精度测试（精确搜索口径）。
/// <para>
/// 核心回归：旧实现用落库的静态评估分差，会把正常好棋算成损失、漏掉送子、对无失误对局报假关键点。
/// 新口径逐手搜索「最佳分 − 实际分」，损失 ≥ 200 厘兵才算失误。
/// </para>
/// <para>
/// 这里刻意用「只含玩家一手」的棋谱：复盘支持任意长度，单步棋谱能把分类逻辑与后续走子解耦，
/// 断言不会被后续着法（例如黑方随后制造杀棋）干扰。
/// </para>
/// </summary>
[TestClass]
public sealed class ReviewAccuracyTests
{
    private static readonly AnalysisOptions Options = new(Seed: 20261203, Depth: 4, BlunderThresholdCp: 200);

    private const string HangFen = "3k5/9/r8/9/9/4R4/9/9/9/4K4 w - - 0 1";
    private const string CaptureFen = "5k3/9/9/9/9/c3R4/9/9/9/3K5 w - - 0 1";
    private const string MateFen = "3k5/9/9/9/9/9/9/9/4R4/4K4 w - - 0 1";

    /// <summary>构造只含红方一手（ply=0）的棋谱。</summary>
    private static GameRecord OneRedMove(string fen, Move move)
    {
        var board = Fen.Parse(fen);
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, Side.Red, legal);
        Assert.IsTrue(legal.Contains(move), $"测试局面非法：{move} 不是红方合法着法");

        var captured = MoveGenerator.MakeMove(board, move);
        return new GameRecord
        {
            Id = Guid.NewGuid(), StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 1,
            AiLevelName = "同班同学", PlayerSide = Side.Red, Result = 3,
            InitialFen = fen,
            Moves = [new MoveRecord(0, move, captured, false, 0, 0, Side.Red)],
            UndoEvents = []
        };
    }

    [TestMethod]
    [Timeout(120_000)]
    public void HangingRook_IsDetectedAsHangPiece_WithLargeLoss()
    {
        // 红车 5,4 -> 2,4 走到黑车同一行，被黑车直接吃；而最佳着法 e5d5 是一步杀。
        var report = new ReviewAnalyzer().Analyze(OneRedMove(HangFen, Move.Create(5, 4, 2, 4)), Options);
        var point = report.Points.Single(p => p.Ply == 0);

        Assert.AreEqual(ErrorType.HangPiece, point.ErrorType, "车走到被直接吃的位置应识别为 HangPiece");
        Assert.IsTrue(point.LossCp >= 200, $"送车损失应 ≥ 200 厘兵，实际 {point.LossCp}");
    }

    [TestMethod]
    [Timeout(120_000)]
    public void QuietSafeMove_ProducesNoKeyPoints()
    {
        // CaptureFen 里红方没有杀棋，走帅 d9e9 是正常的安静着法（只是没去吃悬空的炮）。
        // 这里把阈值调到吃子价值之上，确认「没有达到阈值」时不报关键点。
        var report = new ReviewAnalyzer().Analyze(
            OneRedMove(CaptureFen, Move.Create(9, 3, 9, 4)),
            Options with { BlunderThresholdCp = 10_000 });
        Assert.AreEqual(0, report.Points.Count, "安全着法不应被报成失误");
    }

    [TestMethod]
    [Timeout(120_000)]
    public void MissedMate_IsDetectedAsMissMate()
    {
        // 红车 e8d8 一步将死黑将；玩家却走帅 e9f9。
        var report = new ReviewAnalyzer().Analyze(OneRedMove(MateFen, Move.Create(9, 4, 9, 5)), Options);
        var point = report.Points.Single(p => p.Ply == 0);

        Assert.AreEqual(ErrorType.MissMate, point.ErrorType, "有一着将死却没走，应识别为漏杀");
        Assert.IsTrue(point.LossCp >= 200);
    }

    [TestMethod]
    [Timeout(120_000)]
    public void MissedCapture_IsDetectedAsMissCapture()
    {
        // 黑炮 a5 无保护，红车 e5 可横吃；玩家却走帅 d9e9。
        var report = new ReviewAnalyzer().Analyze(OneRedMove(CaptureFen, Move.Create(9, 3, 9, 4)), Options);
        var point = report.Points.Single(p => p.Ply == 0);

        Assert.AreEqual(ErrorType.MissCapture, point.ErrorType, "白吃炮的机会没吃，应识别为漏吃");
        Assert.IsTrue(point.LossCp >= 200, $"漏吃损失应 ≥ 200 厘兵，实际 {point.LossCp}");
    }

    [TestMethod]
    [Timeout(120_000)]
    public void LossBelowThreshold_IsNotReported()
    {
        // 漏吃的损失约 453；阈值抬到 10_000 后不应再报。
        var report = new ReviewAnalyzer().Analyze(
            OneRedMove(CaptureFen, Move.Create(9, 3, 9, 4)),
            Options with { BlunderThresholdCp = 10_000 });
        Assert.AreEqual(0, report.Points.Count, "损失低于阈值不应报失误");
    }
}
