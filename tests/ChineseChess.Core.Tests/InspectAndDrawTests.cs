using ChineseChess.App.Services;
using ChineseChess.App.ViewModels;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 第三期：查看对方走法（C-I 组）与协议和棋（K-D / L-D 组）。
/// <para>守护的口径：</para>
/// <list type="bullet">
/// <item>点对方棋子只显示走法、绝不落子；已选中己方子时点可吃的对方子仍然是吃子（C-I）。</item>
/// <item>查看落点画在独立高亮层，不混进玩家的 LegalTargets（C-I）。</item>
/// <item>闯关 / 复盘重下不启用查看，点对方棋子仍然拒绝（C-I）。</item>
/// <item>和棋只在局面均衡（评估差 ≤ 300 厘兵）时被同意，否则对局继续（K-D）。</item>
/// <item>和棋算一局：落库 result=3、end_reason=draw_agreed，并计入休息累计（L-D）。</item>
/// </list>
/// </summary>
[TestClass]
public sealed class InspectAndDrawTests
{
    private sealed class Scope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;
        public Scope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-inspect-{Guid.NewGuid():N}.db");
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

    /// <summary>红车在 (5,3)，可直线吃黑车 (5,0)；其余子力对称，评估差只来自这两个车。</summary>
    private const string RedRookAndBlackRookFen = "4k4/9/9/9/9/r2R5/9/9/9/3K5 w - - 0 1";

    /// <summary>红方比黑方多一个车：评估差约 900 厘兵，远超和棋阈值。</summary>
    private const string RedUpARookFen = "4k4/9/9/9/9/9/9/9/R8/3K5 w - - 0 1";

    /// <summary>
    /// 建一个对局页 VM，并把状态机推到 Playing（FinishGame 要求当前状态是 Playing，否则会跳过落库与结算）。
    /// <para>
    /// <b>文案断言要与 <c>content.Get(key)</c> 比，不能写死 key、也不能写死中文。</b>
    /// 测试宿主没有 Avalonia 应用、<c>AssetLoader</c> 未注册，<c>ContentProvider.TryLoadEmbedded</c> 会静默失败，
    /// 字典只来自 <c>%LocalAppData%\ChineseChess\content\strings.json</c> 这份<b>本机本地副本</b>：
    /// 副本里有旧 key 就返回中文，新增的 key 则回退成 key 本身——结果取决于这台机器的副本是哪一版。
    /// </para>
    /// </summary>
    private static (GameViewModel vm, GameSession session, MainViewModel main, GameRepository games, ContentProvider content) Create(
        string fen = Fen.Initial, Side playerSide = Side.Red)
    {
        var scope = new Scope();
        var db = scope.Db;
        var settings = new SettingsRepository(db);
        var content = new ContentProvider();
        var guard = new RestGuard(new SystemClock(), new RestStateStore(db));
        var main = new MainViewModel(db, settings, content, guard);
        var games = new GameRepository(db);
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, playerSide, DateTime.UtcNow, fen);
        games.Create(session.ToGameRecord(AiLevel.Master.Name));
        main.Machine.TransitionTo(AppState.Playing);
        var vm = new GameViewModel(main, session, new EngineService(), games, content, new SoundService());
        return (vm, session, main, games, content);
    }

    private static int Sq(int row, int col) => Board.Index(row, col);

    private static sbyte[] Cells(Board b) => Enumerable.Range(0, Board.Size).Select(i => b[i]).ToArray();

    // ==================== C-I：查看对方走法 ====================

    [TestMethod]
    public void CI1_InspectEnemyPiece_ReturnsInspect_WithItsOwnLegalTargets()
    {
        var board = Board.CreateInitial();
        var blackCannon = Sq(2, 1);   // 黑炮，初始局面可平移

        var click = BoardClickResolver.Resolve(board, Side.Red, -1, [], blackCannon, allowInspect: true);

        Assert.AreEqual(BoardClickAction.Inspect, click.Action, "点对方棋子应返回「查看」");
        Assert.IsNull(click.Move, "查看不能带着法，否则会被当成落子");
        Assert.IsTrue(click.LegalTargets!.Length > 0, "黑炮初始局面应有合法走法");
        CollectionAssert.AreEqual(
            BoardClickResolver.LegalTargetsFrom(board, Side.Black, blackCannon),
            click.LegalTargets,
            "落点必须按对方自己走算，不是玩家的可走点");
    }

    [TestMethod]
    public void CI2_Inspect_NeverMoves_RealBoardUntouched()
    {
        var (vm, session, _, _, _) = Create();
        var before = session.Board.Clone();

        vm.OnCellClicked(Sq(2, 1));   // 点黑炮

        Assert.AreEqual(0, session.MoveCount, "查看走法绝不能走子");
        Assert.AreEqual(Side.Red, session.SideToMove);
        CollectionAssert.AreEqual(Cells(before), Cells(session.Board), "真实局面必须逐格不变");
    }

    [TestMethod]
    public void CI3_Inspect_RendersOnInspectLayer_NotPlayerLegalTargets()
    {
        var (vm, _, _, _, _) = Create();
        var blackCannon = Sq(2, 1);

        vm.OnCellClicked(blackCannon);

        Assert.AreEqual(blackCannon, vm.Board.Inspected);
        Assert.IsTrue(vm.Board.InspectTargets.Length > 0, "查看落点要显示出来");
        Assert.AreEqual(-1, vm.Board.Selected, "查看对方子时己方不能有选中");
        Assert.AreEqual(0, vm.Board.LegalTargets.Length,
            "查看落点绝不能混进玩家的 LegalTargets，否则下一次点击会被判成落子");
    }

    [TestMethod]
    public void CI4_SelectedOwnPiece_CapturableEnemy_StillCaptures()
    {
        var (vm, session, _, _, _) = Create(RedRookAndBlackRookFen);
        var redRook = Sq(5, 3);
        var blackRook = Sq(5, 0);

        vm.OnCellClicked(redRook);     // 选中红车
        Assert.AreEqual(redRook, vm.Board.Selected);

        vm.OnCellClicked(blackRook);   // 点可吃的黑车
        Assert.AreEqual(1, session.MoveCount,
            "已选中己方子时点可吃的对方子必须是吃子，不能被「查看」抢走");
        Assert.AreEqual(new Move((byte)redRook, (byte)blackRook), session.Moves[0].Move);
    }

    [TestMethod]
    public void CI5_SelectedOwnPiece_UncapturableEnemy_InspectsAndClearsSelection()
    {
        var (vm, session, _, _, _) = Create();

        vm.OnCellClicked(Sq(9, 0));    // 选中红车
        Assert.IsTrue(vm.Board.Selected >= 0, "红车应被选中");

        vm.OnCellClicked(Sq(0, 0));    // 点吃不到的黑车（中间隔着一整列己方兵）
        Assert.AreEqual(0, session.MoveCount, "吃不到的对方子不能落子");
        Assert.AreEqual(Sq(0, 0), vm.Board.Inspected, "应转为查看对方走法");
        Assert.AreEqual(-1, vm.Board.Selected, "转为查看时己方选中要取消，两种高亮不能并存");
    }

    [TestMethod]
    public void CI6_SelectingOwnPiece_ClearsInspect()
    {
        var (vm, _, _, _, _) = Create();

        vm.OnCellClicked(Sq(2, 1));    // 查看黑炮
        Assert.IsTrue(vm.Board.Inspected >= 0);

        vm.OnCellClicked(Sq(9, 0));    // 改选己方红车
        Assert.AreEqual(-1, vm.Board.Inspected, "选中己方子后查看标记要清掉");
        Assert.AreEqual(Sq(9, 0), vm.Board.Selected);
    }

    [TestMethod]
    public void CI7_ClickInspectTarget_DoesNotMove()
    {
        // 关键回归：查看落点后点其中一个落点格——那是「对方」的落点，不能被当成玩家落子。
        var (vm, session, _, _, _) = Create();
        vm.OnCellClicked(Sq(2, 1));
        var target = vm.Board.InspectTargets[0];

        vm.OnCellClicked(target);

        Assert.AreEqual(0, session.MoveCount, "点查看落点不能走子");
        Assert.AreEqual(-1, vm.Board.Inspected, "点空格应取消查看");
    }

    [TestMethod]
    public void CI8_Inspect_DisabledByDefault_ForPuzzleAndReviewRetry()
    {
        var board = Board.CreateInitial();

        var click = BoardClickResolver.Resolve(board, Side.Red, -1, [], Sq(2, 1));

        Assert.AreEqual(BoardClickAction.Rejected, click.Action,
            "闯关 / 复盘重下必须自己算，默认重载不能启用查看");
    }

    [TestMethod]
    public void CI9_Inspect_BlockedInTrialMode()
    {
        var (vm, _, _, _, _) = Create();
        vm.EnterTrialCommand.Execute(null);

        vm.OnCellClicked(Sq(2, 1));    // 推演中点黑炮

        Assert.AreEqual(-1, vm.Board.Inspected, "推演中不能查看，避免和试走落点混淆");
    }

    // ==================== K-D：协议和棋 ====================

    [TestMethod]
    public void KD1_BalancedPosition_OfferDraw_Accepted()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow);

        Assert.IsTrue(session.IsDrawOfferAllowed, "初始局面双方对称，应允许和棋");
        Assert.AreEqual(GameSession.DrawOfferResult.Accepted, session.OfferDraw());
        Assert.AreEqual(GameResult.Draw, session.Status.Result);
        Assert.AreEqual(GameEndReason.DrawAgreed, session.Status.Reason);
        Assert.IsTrue(session.IsOver);
    }

    [TestMethod]
    public void KD2_UnbalancedPosition_OfferDraw_Declined_GameContinues()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow, RedUpARookFen);

        Assert.IsFalse(session.IsDrawOfferAllowed, "红方多一个车，不应允许和棋");
        Assert.AreEqual(GameSession.DrawOfferResult.Declined, session.OfferDraw());
        Assert.IsFalse(session.IsOver, "被拒绝后对局必须继续");
        Assert.AreEqual(GameResult.Ongoing, session.Status.Result);
        Assert.AreEqual(GameEndReason.None, session.Status.Reason);
    }

    /// <summary>红方多一个仕（200 厘兵）+ 一个未过河兵（100 厘兵，row≥6 无位置加成）= 恰好 300。</summary>
    private const string RedPlus300Fen = "4k4/9/9/9/9/9/9/9/P8/3KA4 w - - 0 1";

    /// <summary>红方多两个仕 = 400 厘兵，恰好越过阈值。</summary>
    private const string RedPlus400Fen = "4k4/9/9/9/9/9/9/9/9/3KAB3 w - - 0 1";

    [TestMethod]
    public void KD3_Threshold_Inclusive_Exactly300Allowed_400Declined()
    {
        // 阈值是产品口径（约一匹马）。用行为锁定边界，而不是断言常量本身——
        // 常量是 const，Assert.AreEqual(300, 常量) 在编译期恒真，没有守护价值。
        var exact = Fen.Parse(RedPlus300Fen);
        Assert.AreEqual(300, Evaluation.Evaluate(exact, Side.Red), "探针局面应恰好评估为 300 厘兵");
        var session300 = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow, RedPlus300Fen);
        Assert.IsTrue(session300.IsDrawOfferAllowed, "恰好 300 应允许和棋（闭区间）");
        Assert.AreEqual(GameSession.DrawOfferResult.Accepted, session300.OfferDraw());

        var over = Fen.Parse(RedPlus400Fen);
        Assert.AreEqual(400, Evaluation.Evaluate(over, Side.Red), "探针局面应恰好评估为 400 厘兵");
        var session400 = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow, RedPlus400Fen);
        Assert.IsFalse(session400.IsDrawOfferAllowed, "400 超过阈值，不应允许和棋");
        Assert.AreEqual(GameSession.DrawOfferResult.Declined, session400.OfferDraw());
    }

    [TestMethod]
    public void KD4_AfterGameOver_OfferDraw_IsNotApplicable()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow);
        session.Resign();

        Assert.AreEqual(GameSession.DrawOfferResult.NotApplicable, session.OfferDraw());
        Assert.AreEqual(GameEndReason.Resign, session.Status.Reason, "不能覆盖已有的终局原因");
    }

    [TestMethod]
    public void KD5_UnbalancedDeclined_ShowsHint_AndPlayerCanStillMove()
    {
        // RedUpARookFen 里红车在 (8,0)（FEN 从 row 0 黑方底线写起，R8 是倒数第二段）。
        // (8,1) 是空格；黑方只有将，平移后红帅不会被将军，也不会对脸。
        var (vm, session, _, _, content) = Create(RedUpARookFen);

        vm.OfferDrawCommand.Execute(null);
        Assert.IsFalse(session.IsOver, "和棋被拒后对局继续");
        Assert.AreEqual(content.Get("s2_draw_declined"), vm.Hint, "被拒绝时必须在面板内提示，且用对文案，不能静默");

        vm.OnCellClicked(Sq(8, 0));    // 选中红车
        vm.OnCellClicked(Sq(8, 1));    // 平移到空格
        Assert.AreEqual(1, session.MoveCount, "和棋被拒后玩家仍能正常走子");
    }

    [TestMethod]
    public void KD6_DrawOffer_BlockedInTrialMode()
    {
        var (vm, session, _, _, content) = Create();
        vm.EnterTrialCommand.Execute(null);

        vm.OfferDrawCommand.Execute(null);

        Assert.IsFalse(session.IsOver, "推演中不能求和");
        Assert.AreEqual(content.Get("s2_trial_blocked"), vm.Hint, "应提示先退出推演");
    }

    [TestMethod]
    public void KD7_BalancedPosition_OfferDraw_Accepted_RegardlessOfPlayerSide()
    {
        // 均衡判定按红方视角取绝对值，与玩家执哪方无关。直接在 Core 层验证，绕开「执黑时轮到 AI 先走」的回合守卫。
        var red = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow);
        var black = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Black, DateTime.UtcNow);

        Assert.IsTrue(red.IsDrawOfferAllowed);
        Assert.IsTrue(black.IsDrawOfferAllowed, "同一局面，执黑也应允许和棋");
        Assert.AreEqual(GameSession.DrawOfferResult.Accepted, black.OfferDraw());

        // 反过来：红方占优的局面，无论玩家执哪方都不允许（判定对双方一致）。
        var redUpAsBlack = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Black, DateTime.UtcNow, RedUpARookFen);
        Assert.IsFalse(redUpAsBlack.IsDrawOfferAllowed, "玩家执黑且红方占优：对玩家是逆风，不允许和棋逃掉");
    }

    // ==================== L-D：和棋落库与计一局 ====================

    [TestMethod]
    public void LD1_AgreedDraw_PersistedAsDraw_WithDrawAgreedReason()
    {
        var (vm, session, _, games, _) = Create();

        vm.OfferDrawCommand.Execute(null);

        Assert.IsTrue(session.IsOver);
        var record = games.Load(session.Id);
        Assert.IsNotNull(record);
        Assert.AreEqual(3, record.Result, "和棋落库 result 必须是 3");
        Assert.AreEqual(GameEndReason.DrawAgreed, record.EndReason);
        Assert.AreEqual("draw_agreed", GameResultMapper.ToEndReasonString(record.EndReason));
    }

    [TestMethod]
    public void LD2_AgreedDraw_CountsAsOneGame_ForRestAccumulation()
    {
        // 「和棋也算一局」：对局一结束就结算，休息累计的局数必须 +1。
        // 初始局面 0 手即和，IsComplete=false；但休息计局不看 IsComplete，仍然要计。
        var (vm, _, main, _, _) = Create();
        Assert.AreEqual(0, main.SessionGames);

        vm.OfferDrawCommand.Execute(null);

        Assert.AreEqual(1, main.SessionGames, "和棋必须计入休息累计的一局");
    }

    [TestMethod]
    public void LD3_DrawSummary_NeitherWinNorLoss_DoesNotTriggerDifficultyChange()
    {
        // 和棋既不是赢也不是输：连续多盘和棋不能触发升档（需连赢）也不能触发降档（需连输）。
        var draws = Enumerable.Range(0, 5)
            .Select(_ => new GameSummary(IsWin: false, IsLoss: false, Blunders: 0))
            .ToArray();

        Assert.AreEqual(1, DifficultyRules.Evaluate(draws, currentLevelIndex: 1, manualOverride: false).LevelIndex,
            "五盘和棋后档位应保持不变");
    }

    [TestMethod]
    public void LD4_ShortAgreedDraw_IsNotCountedAsCompleteGame()
    {
        // 与现有「不足 10 手不算完整对局」口径一致：0 手和棋落库后 is_complete=0，
        // 不进入难度自适应窗口（它只看完整对局）。但休息累计仍然计一局（见 LD2）。
        var (vm, session, _, games, _) = Create();
        vm.OfferDrawCommand.Execute(null);

        var record = games.Load(session.Id);
        Assert.IsNotNull(record);
        Assert.IsFalse(record.IsComplete, "0 手和棋不是完整对局");
        Assert.AreEqual(0, games.RecentSummaries().Count, "不应进入难度自适应窗口");
    }
}
