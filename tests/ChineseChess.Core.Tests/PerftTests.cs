using ChineseChess.Core;

namespace ChineseChess.Core.Tests;

/// <summary>
/// perft 基准测试。初始局面的公开基准值：
/// depth 1 = 44, depth 2 = 1920, depth 3 = 79666, depth 4 = 3290240。
/// 任一深度不匹配，说明走法生成或合法性过滤有漏洞。
/// </summary>
[TestClass]
public sealed class PerftTests
{
    [TestMethod]
    [DataRow(1, 44L)]
    [DataRow(2, 1920L)]
    [DataRow(3, 79666L)]
    public void InitialPosition_MatchesKnownBaseline(int depth, long expected)
    {
        var board = Board.CreateInitial();
        var actual = Perft.Count(board, Side.Red, depth);
        Assert.AreEqual(expected, actual, $"perft({depth}) 不匹配");
    }

    [TestMethod]
    [Timeout(120_000)]
    public void InitialPosition_Depth4_MatchesKnownBaseline()
    {
        var board = Board.CreateInitial();
        var actual = Perft.Count(board, Side.Red, 4);
        Assert.AreEqual(3290240L, actual, "perft(4) 不匹配");
    }

    /// <summary>走完一次 perft 后棋盘必须完全复原，否则 make/unmake 有 bug。</summary>
    [TestMethod]
    public void Perft_RestoresBoardExactly()
    {
        var board = Board.CreateInitial();
        var before = board.ToAscii();

        Perft.Count(board, Side.Red, 3);

        Assert.AreEqual(before, board.ToAscii(), "perft 结束后棋盘没有复原，make/unmake 有 bug");
    }

    /// <summary>压力测试：只报告数字与吞吐，不做断言（基准值待外部核实后再加断言）。</summary>
    [TestMethod]
    [Timeout(600_000)]
    public void InitialPosition_Depth5_Timing()
    {
        var board = Board.CreateInitial();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var nodes = Perft.Count(board, Side.Red, 5);
        sw.Stop();

        Console.WriteLine($"perft(5) = {nodes}  耗时 {sw.ElapsedMilliseconds} ms  " +
                          $"吞吐 {nodes * 1000.0 / Math.Max(sw.ElapsedMilliseconds, 1) / 1_000_000:0.00} Mnps");

        Assert.IsTrue(nodes > 0);
    }

    /// <summary>
    /// 中局局面（Chess Programming Wiki "Position 2"）。
    /// 初始局面子力多但结构简单，中局才能测到车马炮混战、将军与应将的边界。
    /// 基准值：38 / 1,128 / 43,929 / 1,339,047（depth 4 含 23 个将死）。
    /// </summary>
    private const string Position2 =
        "r1ea1a3/4kh3/2h1e4/pHp1p1p1p/4c4/6P2/P1P2R2P/1CcC5/9/2EAKAE2 w - - 0 1";

    [TestMethod]
    [DataRow(1, 38L)]
    [DataRow(2, 1128L)]
    [DataRow(3, 43929L)]
    [DataRow(4, 1339047L)]
    [Timeout(180_000)]
    public void MiddleGamePosition_MatchesKnownBaseline(int depth, long expected)
    {
        var board = Fen.Parse(Position2);
        var actual = Perft.Count(board, Fen.ParseSideToMove(Position2), depth);
        Assert.AreEqual(expected, actual, $"Position 2 perft({depth}) 不匹配");
    }
}
