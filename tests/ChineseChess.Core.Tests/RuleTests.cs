using ChineseChess.Core;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 走法边界与终局判定的单元测试。
/// 每条对应 docs/测试用例矩阵.md 中的一个编号（N2 = 马蹩腿，C2 = 炮翻山 …）。
/// </summary>
[TestClass]
public sealed class RuleTests
{
    /// <summary>只取某个起点出发的合法走法，避免将帅自身的走法干扰计数。</summary>
    private static List<Move> MovesFrom(Board board, Side side, int row, int col)
    {
        var all = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, all);
        return all.Where(m => m.FromRow == row && m.FromCol == col).ToList();
    }

    // ============================================================
    // 马：蹩马腿（N2–N5）
    // ============================================================

    /// <summary>马 (5,4) 的上方马腿 (4,4) 被占，两个向上的走法应消失。</summary>
    [TestMethod]
    public void Knight_BlockedAbove_LosesTwoMoves()
    {
        var board = Fen.Parse("5k3/9/9/9/4P4/4H4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.AreEqual(6, moves.Count, "上方蹩腿后应剩 6 步");
        Assert.IsFalse(moves.Any(m => m.ToRow == 3 && m.ToCol == 3), "不应能走到 (3,3)");
        Assert.IsFalse(moves.Any(m => m.ToRow == 3 && m.ToCol == 5), "不应能走到 (3,5)");
    }

    /// <summary>空盘中央的马有 8 步。</summary>
    [TestMethod]
    public void Knight_Center_FreeHasEightMoves()
    {
        var board = Fen.Parse("5k3/9/9/9/9/4H4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.AreEqual(8, moves.Count);
    }

    /// <summary>蹩腿子是对手的同样蹩腿（N8）。</summary>
    [TestMethod]
    public void Knight_BlockedByEnemy_StillBlocked()
    {
        var board = Fen.Parse("5k3/9/9/9/4p4/4H4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.AreEqual(6, moves.Count);
    }

    // ============================================================
    // 炮：翻山吃子（C2–C5）
    // ============================================================

    /// <summary>炮隔一个炮架可吃子；不吃子时不能越过炮架。</summary>
    [TestMethod]
    public void Cannon_CanCaptureOverExactlyOneScreen()
    {
        var board = Fen.Parse("9/9/9/9/9/1p1PC4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.IsTrue(moves.Any(m => m.ToRow == 5 && m.ToCol == 1), "应能吃掉 (5,1) 的卒");
        Assert.IsFalse(moves.Any(m => m.ToRow == 5 && m.ToCol == 2), "不能停在炮架后的空格");
        Assert.IsFalse(moves.Any(m => m.ToRow == 5 && m.ToCol == 0), "吃子后不能再往前");
    }

    /// <summary>没有炮架时炮不能吃子（C1）。</summary>
    [TestMethod]
    public void Cannon_CannotCaptureWithoutScreen()
    {
        var board = Fen.Parse("9/9/9/9/9/1p2C4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.IsFalse(moves.Any(m => m.ToRow == 5 && m.ToCol == 1), "没有炮架不应能吃掉 (5,1)");
        Assert.IsTrue(moves.Any(m => m.ToRow == 5 && m.ToCol == 2), "空位可以走过去");
    }

    /// <summary>两个炮架不能吃（C3）。</summary>
    [TestMethod]
    public void Cannon_TwoScreens_CannotCapture()
    {
        var board = Fen.Parse("9/9/9/9/9/1pPPC4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.IsFalse(moves.Any(m => m.ToRow == 5 && m.ToCol == 1), "两个炮架不应能吃 (5,1)");
    }

    // ============================================================
    // 相/象：塞象眼 + 不过河（B2、B4）
    // ============================================================

    /// <summary>塞象眼后该方向走法消失。</summary>
    [TestMethod]
    public void Bishop_BlockedEye_LosesThatDiagonal()
    {
        var board = Fen.Parse("5k3/9/9/9/9/9/3P5/4E4/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 7, 4);

        Assert.AreEqual(3, moves.Count, "塞住 (6,3) 象眼后应剩 3 步");
        Assert.IsFalse(moves.Any(m => m.ToRow == 5 && m.ToCol == 2), "不应能走到 (5,2)");
    }

    /// <summary>相不能过河：在河界上只能向己方后退。</summary>
    [TestMethod]
    public void Bishop_CannotCrossRiver()
    {
        var board = Fen.Parse("5k3/9/9/9/9/4E4/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 5, 4);

        Assert.AreEqual(2, moves.Count, "红相在河界只剩两个后退走法");
        Assert.IsTrue(moves.All(m => m.ToRow == 7), "所有走法都应留在己方河界内");
        Assert.IsFalse(moves.Any(m => m.ToRow == 3), "不应能过河");
    }

    // ============================================================
    // 兵/卒：过河才能横走（P1、P2、P8）
    // ============================================================

    /// <summary>未过河的兵只能前进。</summary>
    [TestMethod]
    public void Pawn_BeforeRiver_OnlyForward()
    {
        var board = Fen.Parse("5k3/9/9/9/9/9/4P4/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 6, 4);

        Assert.AreEqual(1, moves.Count);
        Assert.AreEqual(5, moves[0].ToRow);
    }

    /// <summary>过河后的兵可以横走，但不能后退。</summary>
    [TestMethod]
    public void Pawn_AfterRiver_CanMoveSideways()
    {
        var board = Fen.Parse("5k3/9/9/9/4P4/9/9/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 4, 4);

        Assert.AreEqual(3, moves.Count, "过河兵应有前、左、右三步");
        Assert.IsFalse(moves.Any(m => m.ToRow == 5), "不能后退");
    }

    /// <summary>被己方子挡住时兵无走法。</summary>
    [TestMethod]
    public void Pawn_BlockedByOwnPiece_HasNoMoves()
    {
        var board = Fen.Parse("5k3/9/9/9/9/4P4/4P4/9/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 6, 4);

        Assert.AreEqual(0, moves.Count);
    }

    // ============================================================
    // 仕/帅：九宫限制（A3、K3）
    // ============================================================

    /// <summary>仕不能走出九宫。</summary>
    [TestMethod]
    public void Advisor_CannotLeavePalace()
    {
        var board = Fen.Parse("5k3/9/9/9/9/9/9/3A5/9/3K5 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 7, 3);

        Assert.AreEqual(1, moves.Count, "仕在九宫左上角只能走中心");
        Assert.AreEqual(8, moves[0].ToRow);
        Assert.AreEqual(4, moves[0].ToCol);
    }

    /// <summary>帅不能走出九宫。</summary>
    [TestMethod]
    public void King_CannotLeavePalace()
    {
        var board = Fen.Parse("5k3/9/9/9/9/9/9/3K5/9/9 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 7, 3);

        Assert.AreEqual(2, moves.Count, "帅在九宫左上角只有下、右两步");
        Assert.IsFalse(moves.Any(m => m.ToRow == 6), "不能走出九宫上边");
        Assert.IsFalse(moves.Any(m => m.ToCol == 2), "不能走出九宫左边");
    }

    // ============================================================
    // 对脸将（L3、L4）
    // ============================================================

    /// <summary>移开中间的子会导致两将照面，该走法非法。</summary>
    [TestMethod]
    public void FacingKings_MovingBlockerSideways_IsIllegal()
    {
        var board = Fen.Parse("4k4/9/9/9/4P4/9/9/9/9/4K4 w - - 0 1");

        var moves = MovesFrom(board, Side.Red, 4, 4);

        Assert.AreEqual(1, moves.Count, "兵只能前进，横走会让两将照面");
        Assert.AreEqual(3, moves[0].ToRow);
        Assert.AreEqual(4, moves[0].ToCol);
    }

    /// <summary>两将同列且中间无子时，该局面被视为将军。</summary>
    [TestMethod]
    public void FacingKings_WithNoBlocker_CountsAsCheck()
    {
        var board = Fen.Parse("4k4/9/9/9/9/9/9/9/9/4K4 w - - 0 1");

        Assert.IsTrue(MoveGenerator.IsInCheck(board, Side.Red));
        Assert.IsTrue(MoveGenerator.IsInCheck(board, Side.Black));
    }

    // ============================================================
    // 终局判定（E1、E2）
    // ============================================================

    /// <summary>将死：被将军且无合法走法，红胜。</summary>
    [TestMethod]
    public void Checkmate_BlackKingTrapped_RedWins()
    {
        // 黑将 (0,4) 被红车 (0,0) 横向将军；红车 (1,8) 封住 (1,4)
        var board = Fen.Parse("R3k4/8R/9/9/9/9/9/9/9/3K5 b - - 0 1");

        Assert.IsTrue(MoveGenerator.IsInCheck(board, Side.Black), "前提：黑方应被将军");

        var status = Referee.Evaluate(board, Side.Black);

        Assert.AreEqual(GameResult.RedWin, status.Result);
        Assert.AreEqual(GameEndReason.Checkmate, status.Reason);
    }

    /// <summary>困毙：无合法走法但未被将军，中国象棋同样判负。</summary>
    [TestMethod]
    public void Stalemate_BlackHasNoMovesButNotInCheck_RedWins()
    {
        // 黑将 (0,4)：col 3、col 5 被红车控制，row 1 被红车控制，但 row 0 与 col 4 未受攻击
        var board = Fen.Parse("4k4/R8/3R1R3/9/9/9/9/9/9/3K5 b - - 0 1");

        Assert.IsFalse(MoveGenerator.IsInCheck(board, Side.Black), "前提：黑方未被将军");

        var status = Referee.Evaluate(board, Side.Black);

        Assert.AreEqual(GameResult.RedWin, status.Result);
        Assert.AreEqual(GameEndReason.Stalemate, status.Reason);
    }

    /// <summary>有合法走法时对局继续。</summary>
    [TestMethod]
    public void OngoingPosition_ReturnsOngoing()
    {
        var board = Board.CreateInitial();

        var status = Referee.Evaluate(board, Side.Red);

        Assert.AreEqual(GameResult.Ongoing, status.Result);
        Assert.IsFalse(status.IsOver);
    }

    // ============================================================
    // FEN 往返
    // ============================================================

    [TestMethod]
    public void Fen_RoundTripsInitialPosition()
    {
        var board = Fen.Parse(Fen.Initial);
        var text = Fen.ToFen(board);

        Assert.AreEqual(Fen.Initial, text);
    }

    [TestMethod]
    public void Fen_ParsedInitial_MatchesBoardCreateInitial()
    {
        Assert.AreEqual(
            Board.CreateInitial().ToAscii(),
            Fen.Parse(Fen.Initial).ToAscii());
    }
}
