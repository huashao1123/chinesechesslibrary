using ChineseChess.Core;

namespace ChineseChess.Core.Tests;

/// <summary>闯关 / 对局反馈提示的回归测试：通关结算、将军 / 吃子 / 上一步数据、将军提示去重。</summary>
[TestClass]
public sealed class FeedbackRegressionTests
{
    private const string MateInOneFen = "4k4/R8/9/9/9/9/9/9/9/3K4R w - - 0 1";
    private const string MateInTwoFen = "4k4/9/RR7/9/9/9/9/9/9/3K5 w - - 0 1";

    private static Move M(string iccs) => Notation.TryParseIccs(iccs, out var m) ? m : throw new AssertFailedException(iccs);

    private static PuzzleSession SolvedOneStep()
    {
        var s = new PuzzleSession(MateInOneFen, Side.Red, 1, [M("i9i0")]);
        Assert.AreEqual(PuzzleStepOutcome.Solved, s.TryAttackerMove(M("i9i0")));
        return s;
    }

    // ---------- 问题 1：通关即「有结果」 ----------

    [TestMethod]
    public void Puzzle_Solved_ReportsFinishedSoResultIsShown()
    {
        var s = SolvedOneStep();
        Assert.IsTrue(s.IsFinished, "界面以 IsFinished 决定 HasResult：通关后必须为 true，结算文案才可见");
        Assert.IsTrue(s.Solved);
        Assert.IsFalse(s.Failed);
        Assert.AreEqual(1, s.AttackerMoves, "星级文案用到的攻方手数");
    }

    [TestMethod]
    public void Puzzle_InProgressAndWrongMove_ReportsNotFinished()
    {
        var s = new PuzzleSession(MateInTwoFen, Side.Red, 2, [M("a2a1"), M("e0f0"), M("b2b0")]);
        Assert.IsFalse(s.IsFinished, "开局还没结果，不应显示结算");
        Assert.AreEqual(PuzzleStepOutcome.WrongMove, s.TryAttackerMove(M("a2a3")));
        Assert.IsFalse(s.IsFinished, "走错只记失误，不应显示结算");
        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, s.TryAttackerMove(M("a2a1")));
        Assert.IsFalse(s.IsFinished, "中途还没结果，不应显示结算");
    }

    [TestMethod]
    public void Puzzle_FailedAlsoReportsFinished()
    {
        var s = new PuzzleSession(Fen.Initial, Side.Red, 1, [M("a6a5")]);
        Assert.AreEqual(PuzzleStepOutcome.Failed, s.TryAttackerMove(M("a6a5")));
        Assert.IsTrue(s.IsFinished);
        Assert.IsTrue(s.Failed && !s.Solved);
    }

    // ---------- 问题 2：将军 / 吃子 / 上一步 ----------

    [TestMethod]
    public void Puzzle_CheckingMove_ExposesGivesCheckAndCheckedKing()
    {
        // i9i0 后黑将 (0,4) 被将军并被将死。
        var s = SolvedOneStep();

        Assert.AreEqual(1, s.LastTurnPlies.Count);
        var ply = s.LastTurnPlies[0];
        Assert.IsTrue(ply.GivesCheck, "走出一手将军后应报告 GivesCheck");
        Assert.IsTrue(ply.ByAttacker);
        Assert.AreEqual((sbyte)0, ply.Captured);
        Assert.AreEqual(M("i9i0"), ply.Move);

        Assert.AreEqual(Board.Index(0, 4), s.CheckedKing, "被将军的将所在格索引，供棋盘标红");
        Assert.IsTrue(s.LastMoveGivesCheck);
        Assert.AreEqual(M("i9i0"), s.LastMove, "上一步框用");
    }

    [TestMethod]
    public void Puzzle_Capture_ExposesCapturedPiece()
    {
        // 4k3r：黑车在 (0,8)；红车 i9i0 吃掉它并将军，黑方只能应 e0e1。
        var fen = "4k3r/9/9/9/9/9/9/9/9/3K4R w - - 0 1";
        var s = new PuzzleSession(fen, Side.Red, 2, [M("i9i0"), M("e0e1"), M("i0i1")]);

        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, s.TryAttackerMove(M("i9i0")));
        var attackerPly = s.LastTurnPlies[0];
        Assert.AreEqual((sbyte)-5, attackerPly.Captured, "被吃的是黑车（带符号的棋盘编码）");
        Assert.AreEqual(PieceType.Rook, Piece.TypeOf(attackerPly.Captured));
        Assert.AreEqual("车", Piece.NameOf(attackerPly.Captured));
        Assert.IsTrue(attackerPly.GivesCheck, "吃车的同时将军");
        Assert.IsTrue(s.AnyCaptureInLastTurn);

        Assert.AreEqual(2, s.LastTurnPlies.Count, "防守方的自动应招也在这一轮里，界面才给得出应招反馈");
        var reply = s.LastTurnPlies[1];
        Assert.IsFalse(reply.ByAttacker);
        Assert.AreEqual(M("e0e1"), reply.Move);
        Assert.AreEqual((sbyte)0, reply.Captured);
        Assert.IsFalse(reply.GivesCheck, "应招后解除了将军");

        Assert.AreEqual(M("e0e1"), s.LastMove, "上一步框落在防守方的应招上");
        Assert.AreEqual(-1, s.CheckedKing, "将军已解除：不再标红");
        Assert.IsFalse(s.LastMoveGivesCheck);
        Assert.IsTrue(s.AnyCheckInLastTurn, "虽然已解除，这一轮里发生过将军，文案要说");
    }

    [TestMethod]
    public void Puzzle_QuietMove_HasNoCheckOrCapture()
    {
        var s = new PuzzleSession(MateInTwoFen, Side.Red, 2, [M("a2a1"), M("e0f0"), M("b2b0")]);
        Assert.IsNull(s.LastMove, "尚未走子：没有上一步框");
        Assert.AreEqual(-1, s.CheckedKing);

        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, s.TryAttackerMove(M("a2a1")));
        Assert.IsFalse(s.AnyCheckInLastTurn);
        Assert.IsFalse(s.AnyCaptureInLastTurn);
        Assert.AreEqual(M("e0f0"), s.LastMove);
        Assert.AreEqual(-1, s.CheckedKing);

        // 第二手 b2b0：将军并将死，CheckedKing 落在黑将上。
        Assert.AreEqual(PuzzleStepOutcome.Solved, s.TryAttackerMove(M("b2b0")));
        Assert.IsTrue(s.LastMoveGivesCheck);
        Assert.AreEqual(Board.Index(0, 5), s.CheckedKing, "黑将已应到 (0,5)");
        Assert.AreEqual(M("b2b0"), s.LastMove);
    }

    [TestMethod]
    public void Puzzle_WrongMove_KeepsPreviousLastMove()
    {
        var s = new PuzzleSession(MateInTwoFen, Side.Red, 2, [M("a2a1"), M("e0f0"), M("b2b0")]);
        s.TryAttackerMove(M("a2a1"));
        Assert.AreEqual(PuzzleStepOutcome.WrongMove, s.TryAttackerMove(M("b2c2")));
        Assert.AreEqual(2, s.LastTurnPlies.Count, "走错不产生新的半回合，上一轮记录原样保留");
        Assert.AreEqual(M("e0f0"), s.LastMove, "上一步框仍停在之前那一手上");
        Assert.AreEqual(1, s.AttackerMoves, "局面与步数都没变");
    }

    // ---------- 问题 4：将军提示只在切换时响一次 ----------

    [TestMethod]
    public void CheckAlert_FiresOncePerTransition()
    {
        var t = new CheckAlertTracker();
        Assert.IsFalse(t.ShouldAlert(false), "没被将军不提示");

        Assert.IsTrue(t.ShouldAlert(true), "第一次被将军：提示");
        Assert.IsFalse(t.ShouldAlert(true), "仍被将军、刷新棋盘：不再提示");
        Assert.IsFalse(t.ShouldAlert(true));
        Assert.IsFalse(t.ShouldAlert(false), "解除将军：不提示");

        Assert.IsTrue(t.ShouldAlert(true), "再次被将军：再提示一次");
        Assert.IsFalse(t.ShouldAlert(true));
    }

    [TestMethod]
    public void CheckAlert_SilentWhenGameIsOver()
    {
        var t = new CheckAlertTracker();
        Assert.IsFalse(t.ShouldAlert(true, gameOver: true), "被将死时由胜负音效提示，不叠一声将军");
        Assert.IsFalse(t.ShouldAlert(true, gameOver: true));
        Assert.IsFalse(t.ShouldAlert(true), "终局后再刷新仍是同一状态，不补响");
        t.Reset();
        Assert.IsTrue(t.ShouldAlert(true), "悔棋回到被将军局面：重新判断并提示");
    }

    [TestMethod]
    public void CheckAlert_SurvivesStructCopySemantics()
    {
        // 作为字段使用（对局页 / 闯关页），重置后状态清零。
        var t = new CheckAlertTracker();
        t.ShouldAlert(true);
        t.Reset();
        Assert.IsFalse(t.IsInCheck);
        Assert.IsTrue(t.ShouldAlert(true));
    }
}
