using ChineseChess.App.Services;
using ChineseChess.App.ViewModels;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 返回主页保留对局、续局、放弃旧局开新局（K-R 组）。
/// <para>背景：以前点「返回主页」会直接结束对局（≥10 手记认输、&lt;10 手删掉），所以回首页后只能重新开始。</para>
/// <para>守护的口径：</para>
/// <list type="bullet">
/// <item>返回主页：对局原样保留，不计局数、不判负；首页可以「继续上次对局」，手数完全恢复。</item>
/// <item>已用时长跨「返回 → 继续」接续，不能靠反复进出绕过 45 分钟休息阈值。</item>
/// <item>有未下完的局时仍可开新局，但要先确认；取消则旧局保持可续。</item>
/// <item>确认后旧局按手数结算：≥10 手记认输（进棋谱、计一局）；&lt;10 手不留记录、只累计时长。</item>
/// <item>结算后若达到休息阈值 → 进休息页，不开新局。</item>
/// </list>
/// <para>
/// 本组测试<b>不能并行</b>：它们要临时改写进程级的静态标志 <c>App.DbAvailable</c>（开新局 / 续局以它为守卫），
/// 而测试项目默认是方法级并行，多个测试同时改它会互相覆盖——表现为「单独跑全过、一起跑随机失败」。
/// </para>
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ResumeGameTests
{
    private sealed class Scope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;
        public Scope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-resume-{Guid.NewGuid():N}.db");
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

    /// <summary>一次性应用环境：临时数据库 + 主 VM。Dispose 时恢复静态的 DbAvailable，避免污染其它测试。</summary>
    private sealed class App : IDisposable
    {
        public Scope Scope { get; } = new();
        public MainViewModel Main { get; }
        public GameRepository Games { get; }
        public ContentProvider Content { get; }
        public SettingsRepository Settings { get; }
        private readonly IDisposable _dbFlag;

        public App()
        {
            var db = Scope.Db;
            Settings = new SettingsRepository(db);
            Content = new ContentProvider();
            var guard = new RestGuard(new SystemClock(), new RestStateStore(db));
            Main = new MainViewModel(db, Settings, Content, guard);
            Games = new GameRepository(db);
            // StartNewGame / ResumeGame 以 App.DbAvailable 为守卫；测试宿主里它默认是 false。
            _dbFlag = ChineseChess.App.App.OverrideDbAvailableForTest(true);
            Main.ShowHome();
        }

        public void Dispose()
        {
            _dbFlag.Dispose();
            Scope.Dispose();
        }

        public GameViewModel Open(int levelIndex = 0)
        {
            Assert.IsTrue(Main.StartNewGame(levelIndex), "应能开新局");
            return (GameViewModel)Main.Current!;
        }

        public HomeViewModel Home() => (HomeViewModel)Main.Current!;

        public int CountRows(string sql)
        {
            using var c = Scope.Db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        /// <summary>settings 表里「对局时长」记录的条数：对局结束后不应留下孤儿记录。</summary>
        public int PlayedSecondsRecordCount()
            => CountRows("SELECT COUNT(*) FROM settings WHERE key LIKE 'game_played_seconds:%';");
    }

    private static int Sq(int row, int col) => Board.Index(row, col);

    /// <summary>红兵 (6,0) 前进一格：初始局面下确定合法。</summary>
    private static void PlayPawnMove(GameViewModel vm) { vm.OnCellClicked(Sq(6, 0)); vm.OnCellClicked(Sq(5, 0)); }

    /// <summary>等 AI 把它那一手走完（小棋王档最多约 2.5 秒 + 至少 1 秒的「假装在想」）。</summary>
    private static void WaitForAi(GameSession session)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (session.MoveCount < 2 && !session.IsOver && sw.ElapsedMilliseconds < 15_000) Thread.Sleep(20);
        Assert.IsTrue(session.MoveCount >= 2 || session.IsOver, "AI 应在超时前走完");
        Thread.Sleep(150);
    }

    /// <summary>让对局走到至少 <paramref name="moves"/> 手：轮到玩家时用第一手合法着法，然后等 AI。</summary>
    private static void PlayUpTo(GameViewModel vm, int moves)
    {
        var s = vm.Session;
        while (s.MoveCount < moves && !s.IsOver)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (vm.IsThinking && sw.ElapsedMilliseconds < 15_000) Thread.Sleep(20);
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(s.Board, Side.Red, legal);
            if (legal.Count == 0) break;
            vm.OnCellClicked(legal[0].From);
            vm.OnCellClicked(legal[0].To);
            WaitForAi(s);
        }
    }

    // ==================== 返回主页：保留 ====================

    [TestMethod]
    public void KR1_ExitToHome_KeepsGameResumable()
    {
        using var app = new App();
        var vm = app.Open();
        PlayPawnMove(vm);
        WaitForAi(vm.Session);
        var id = vm.Session.Id;

        vm.ExitGameCommand.Execute(null);

        Assert.AreEqual(AppState.Idle, app.Main.State, "回到首页");
        Assert.IsInstanceOfType<HomeViewModel>(app.Main.Current, "应显示首页");
        Assert.IsTrue(app.Home().HasUnfinished, "首页应知道有一盘没下完");
        Assert.AreEqual("继续对局", app.Home().MainActionText, "主卡片应变成「继续对局」");

        var kept = app.Games.ResumeUnfinished();
        Assert.IsNotNull(kept, "对局记录应原样保留");
        Assert.AreEqual(id, kept!.Id);
        Assert.AreEqual(2, kept.MoveCount, "既没被判负，也没被删除");
    }

    [TestMethod]
    public void KR2_Resume_RestoresMovesAndContinuesPlaying()
    {
        using var app = new App();
        var vm = app.Open();
        PlayPawnMove(vm);
        WaitForAi(vm.Session);
        var movesBefore = vm.Session.MoveCount;
        vm.ExitGameCommand.Execute(null);

        app.Home().MainCardCommand.Execute(null);      // 继续上次对局

        Assert.AreEqual(AppState.Playing, app.Main.State);
        var resumed = (GameViewModel)app.Main.Current!;
        Assert.AreEqual(movesBefore, resumed.Session.MoveCount, "续局后手数应恢复");
        Assert.AreEqual(Side.Red, resumed.Session.SideToMove, "轮到玩家走");
        Assert.IsFalse(resumed.Session.IsOver);
    }

    [TestMethod]
    public void KR3_ExitToHome_DoesNotCountAsGameOrLoss()
    {
        using var app = new App();
        var vm = app.Open();
        PlayPawnMove(vm);
        var gamesBefore = app.Main.SessionGames;
        var finishedBefore = app.CountRows("SELECT COUNT(*) FROM games WHERE result <> 0;");

        vm.ExitGameCommand.Execute(null);

        Assert.AreEqual(gamesBefore, app.Main.SessionGames, "返回主页不算一局");
        Assert.AreEqual(finishedBefore, app.CountRows("SELECT COUNT(*) FROM games WHERE result <> 0;"), "棋谱里不应多出这一盘");
        Assert.IsFalse(app.Main.PendingRest, "返回主页本身不结算、不触发休息");
    }

    [TestMethod]
    public void KR4_Exit_StillWorksWithTenOrMoreMoves()
    {
        // 以前 ≥10 手点返回主页会被直接判认输，这是用户报告的那个场景。
        using var app = new App();
        var vm = app.Open(3);
        PlayUpTo(vm, 10);
        Assert.IsTrue(vm.Session.MoveCount >= 10, $"前置：应 ≥10 手，实际 {vm.Session.MoveCount}");
        var id = vm.Session.Id;

        vm.ExitGameCommand.Execute(null);

        var kept = app.Games.ResumeUnfinished();
        Assert.IsNotNull(kept, "≥10 手的对局也应保留");
        Assert.AreEqual(id, kept!.Id);
        Assert.IsTrue(kept.MoveCount >= 10);
        Assert.AreEqual(0, app.CountRows($"SELECT COUNT(*) FROM games WHERE id = '{id}' AND result <> 0;"),
            "不能被记成认输");
    }

    // ==================== 时长接续（防绕过休息） ====================

    [TestMethod]
    public void KR5_PlayedSeconds_PersistInDatabase_AcrossGameViewModels()
    {
        // 时长必须真的落库：每个 GameViewModel 都有自己的内存计时器，跨实例只能靠数据库。
        using var app = new App();
        var vm = app.Open();
        var id = vm.Session.Id;

        app.Main.LeaveGameKeepingResumable(id, 44 * 60);   // 模拟已经下了 44 分钟后返回

        Assert.AreEqual(44 * 60, app.Main.PlayedSecondsOfGame(id), "离开时应记下已用时长");
        Assert.AreEqual(1, app.CountRows($"SELECT COUNT(*) FROM settings WHERE key = 'game_played_seconds:{id:N}' AND value = '{44 * 60}';"),
            "时长应以对局 id 为键写进数据库");
    }

    [TestMethod]
    public void KR6_ResumedGameTimer_StartsFromSavedSeconds()
    {
        using var app = new App();
        var vm = app.Open();
        var id = vm.Session.Id;
        app.Main.LeaveGameKeepingResumable(id, 40 * 60);
        vm.ExitGameCommand.Execute(null);

        app.Home().MainCardCommand.Execute(null);            // 续局
        var resumed = (GameViewModel)app.Main.Current!;

        StringAssert.StartsWith(resumed.ElapsedText, "40:", "续局后的对局时间应从 40 分钟接着走，而不是从 00:00 重新开始");
    }

    [TestMethod]
    public void KR7_LeavingAgain_DoesNotReducePlayedSeconds()
    {
        using var app = new App();
        var vm = app.Open();
        var id = vm.Session.Id;

        app.Main.LeaveGameKeepingResumable(id, 20 * 60);
        app.Main.LeaveGameKeepingResumable(id, 25 * 60);    // 又下了 5 分钟后再次返回
        Assert.AreEqual(25 * 60, app.Main.PlayedSecondsOfGame(id));

        // 模拟时钟异常 / 重复调用导致的「倒退」值：已累计的时间不能被改小。
        app.Main.LeaveGameKeepingResumable(id, 3);
        Assert.AreEqual(25 * 60, app.Main.PlayedSecondsOfGame(id), "已用时长只能增加，不能被改小");
    }

    [TestMethod]
    public void KR8_WhenGameFinallyEnds_TotalTimeTriggersRestAndRecordIsCleared()
    {
        using var app = new App();
        var vm = app.Open();
        var id = vm.Session.Id;
        // 之前已经花了 44 分 59 秒；续局后再花 2 秒结束 → 总时长跨过 45 分钟阈值。
        app.Main.LeaveGameKeepingResumable(id, 45 * 60 - 1);
        Assert.AreEqual(1, app.PlayedSecondsRecordCount());

        app.Main.SettleGame(id, 45 * 60 + 1, completed: true);   // 对局结束时用总时长结算

        Assert.IsTrue(app.Main.PendingRest, "总时长达到 45 分钟，应触发休息");
        Assert.AreEqual(0, app.PlayedSecondsRecordCount(), "对局结束后时长记录应清掉，不留孤儿");
    }

    [TestMethod]
    public void KR9_AbandonedShortGame_ClearsItsRecordToo()
    {
        using var app = new App();
        var vm = app.Open();
        var id = vm.Session.Id;
        app.Main.LeaveGameKeepingResumable(id, 60);
        Assert.AreEqual(1, app.PlayedSecondsRecordCount());

        app.Main.SettleGame(id, 60, completed: false);

        Assert.AreEqual(0, app.PlayedSecondsRecordCount(), "被放弃的短局也要清掉记录");
    }

    // ==================== 换个对手：确认与结算 ====================

    [TestMethod]
    public void KR10_SwitchOpponent_WithUnfinishedGame_AsksFirst()
    {
        using var app = new App();
        var vm = app.Open();
        PlayPawnMove(vm);
        vm.ExitGameCommand.Execute(null);
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        Assert.IsTrue(home.ShowLevelPicker, "「换个对手」应展开难度选择");
        home.SelectedLevelIndex = 2;

        Assert.IsTrue(home.ShowDiscardConfirm, "有未下完的局，选难度后必须先确认");
        Assert.AreEqual(AppState.Idle, app.Main.State, "确认前不能开新局");
    }

    [TestMethod]
    public void KR11_ConfirmBody_ExplainsOutcomeByMoveCount()
    {
        using var app = new App();
        var vm = app.Open(3);
        PlayUpTo(vm, 10);
        vm.ExitGameCommand.Execute(null);
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        home.SelectedLevelIndex = 0;
        var longBody = home.DiscardConfirmBody;
        home.CancelDiscardCommand.Execute(null);

        // ≥10 手的正文必须说「会记成认输」。文案 key 在测试宿主里可能回退成 key 本身，
        // 所以断言的是「用了 long 那条 key」以及「包含对手名与手数」。
        Assert.AreEqual(string.Format(app.Content.Get("home_discard_body_long"),
            string.Format(app.Content.Get("home_discard_who"), "小棋王", vm.Session.MoveCount)), longBody);
    }

    [TestMethod]
    public void KR12_Cancel_KeepsOldGameResumable()
    {
        using var app = new App();
        var vm = app.Open();
        PlayPawnMove(vm);
        var oldId = vm.Session.Id;
        vm.ExitGameCommand.Execute(null);
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        home.SelectedLevelIndex = 1;
        home.CancelDiscardCommand.Execute(null);

        Assert.IsFalse(home.ShowDiscardConfirm);
        Assert.AreEqual(AppState.Idle, app.Main.State, "取消后不应开新局");
        Assert.AreEqual(oldId, app.Games.ResumeUnfinished()!.Id, "旧局应原样保留");
    }

    [TestMethod]
    public void KR13_Confirm_ShortOldGame_NotKept_OnlyTimeCounted()
    {
        using var app = new App();
        var vm = app.Open();
        PlayPawnMove(vm);
        var oldId = vm.Session.Id;
        app.Main.LeaveGameKeepingResumable(oldId, 120);        // 旧局已经花了 2 分钟
        vm.ExitGameCommand.Execute(null);
        var gamesBefore = app.Main.SessionGames;
        var secondsBefore = app.Main.SessionSeconds;
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        home.SelectedLevelIndex = 1;
        home.ConfirmStartNewCommand.Execute(null);

        Assert.AreEqual(AppState.Playing, app.Main.State, "确认后应开新局");
        Assert.AreNotEqual(oldId, ((GameViewModel)app.Main.Current!).Session.Id, "应是一局新的对局");
        Assert.AreEqual(0, app.CountRows($"SELECT COUNT(*) FROM games WHERE id = '{oldId}';"), "不足 10 手的旧局不应保留");
        Assert.AreEqual(gamesBefore, app.Main.SessionGames, "不足 10 手不算一局");
        Assert.AreEqual(secondsBefore + 120, app.Main.SessionSeconds, "旧局花掉的 2 分钟应累计到休息时长");
    }

    [TestMethod]
    public void KR14_Confirm_LongOldGame_RecordedAsResign_CountsAsOneGame()
    {
        using var app = new App();
        var vm = app.Open(3);
        PlayUpTo(vm, 10);
        var oldId = vm.Session.Id;
        var oldMoves = vm.Session.MoveCount;
        app.Main.LeaveGameKeepingResumable(oldId, 300);
        vm.ExitGameCommand.Execute(null);
        var gamesBefore = app.Main.SessionGames;
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        home.SelectedLevelIndex = 0;
        home.ConfirmStartNewCommand.Execute(null);

        Assert.AreEqual(AppState.Playing, app.Main.State);
        Assert.AreEqual(gamesBefore + 1, app.Main.SessionGames, "≥10 手的旧局按认输记，计一局");
        var old = app.Games.Load(oldId);
        Assert.IsNotNull(old, "旧局应出现在棋谱里");
        Assert.AreEqual(2, old!.Result, "按认输记：玩家负");
        Assert.AreEqual(GameEndReason.Resign, old.EndReason);
        Assert.AreEqual(oldMoves, old.MoveCount, "着法记录应完整保留");
    }

    [TestMethod]
    public void KR15_Confirm_WhenRestThresholdReached_GoesToRestInsteadOfNewGame()
    {
        using var app = new App();
        var vm = app.Open();
        var oldId = vm.Session.Id;
        app.Main.LeaveGameKeepingResumable(oldId, 45 * 60);     // 旧局已经下了很久
        vm.ExitGameCommand.Execute(null);
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        home.SelectedLevelIndex = 0;
        home.ConfirmStartNewCommand.Execute(null);

        Assert.AreEqual(AppState.Resting, app.Main.State, "达到休息阈值应先进休息页，而不是直接开新局");
        Assert.IsNull(app.Games.ResumeUnfinished(), "旧局已结算，不应再被捡到");
    }

    [TestMethod]
    public void KR16_NoUnfinishedGame_StartsDirectly_WithoutConfirmation()
    {
        using var app = new App();
        app.Main.ShowHome();
        var home = app.Home();

        home.NewGameAnywayCommand.Execute(null);
        home.SelectedLevelIndex = 0;

        Assert.IsFalse(home.ShowDiscardConfirm, "没有未下完的局时不需要确认");
        Assert.AreEqual(AppState.Playing, app.Main.State, "应直接开新局");
    }

    [TestMethod]
    public void KR17_RestartButton_Resigns_DoesNotKeepGame()
    {
        // 「结束并重新开局」是明确放弃这一盘：按认输结束，而不是像返回主页那样保留。
        using var app = new App();
        var vm = app.Open();
        var id = vm.Session.Id;
        PlayPawnMove(vm);

        vm.RestartCommand.Execute(null);

        var record = app.Games.Load(id);
        Assert.IsNotNull(record);
        Assert.AreEqual(GameEndReason.Resign, record!.EndReason, "结束并重新开局应记成认输");
        Assert.IsNull(app.Games.ResumeUnfinished(), "这一盘已结束，不能再续");
    }

    [TestMethod]
    public void KR18_SettingsRepository_Remove_DeletesKeyAndIsIdempotent()
    {
        using var app = new App();
        app.Settings.SetInt("game_played_seconds:abc", 5);
        Assert.AreEqual(5, app.Settings.GetInt("game_played_seconds:abc", 0));

        app.Settings.Remove("game_played_seconds:abc");
        app.Settings.Remove("game_played_seconds:abc");     // 再删一次不应抛异常

        Assert.AreEqual(0, app.Settings.GetInt("game_played_seconds:abc", 0));
        Assert.AreEqual(0, app.CountRows("SELECT COUNT(*) FROM settings WHERE key = 'game_played_seconds:abc';"), "行应真的被删掉，而不是留空值");
    }
}
