using System;
using System.Reflection;
using System.Runtime.InteropServices;
using ChineseChess.App.Services;
using ChineseChess.App.ViewModels;

namespace ChineseChess.Core.Tests;

/// <summary>F1-F3 修复的自动化回归：P/Invoke 入口、倒计时文案、导航时释放旧 VM。</summary>
[TestClass]
public sealed class AppFixRegressionTests
{
    private sealed class CountingViewModel : ViewModelBase
    {
        public int DisposeCount { get; private set; }
        public override void Dispose()
        {
            DisposeCount++;
            base.Dispose();
        }
    }

    [TestMethod]
    public void SoundService_Win32Beep_DeclaresBeepEntryPoint()
    {
        var method = typeof(SoundService).GetMethod("BeepWin32", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.IsNotNull(method, "应保留独立的 P/Invoke 方法供入口点断言");
        var attribute = method!.GetCustomAttribute<DllImportAttribute>();
        Assert.IsNotNull(attribute);
        Assert.AreEqual("kernel32.dll", attribute!.Value);
        Assert.AreEqual("Beep", attribute.EntryPoint, "方法名是 BeepWin32，必须显式指定 kernel32 的导出名 Beep");
    }

    [TestMethod]
    public void RestCountdown_ShowsNumericClock()
    {
        Assert.AreEqual("10:00", RestViewModel.FormatClock(600_000));
        Assert.AreEqual("09:59", RestViewModel.FormatClock(599_000));
        Assert.AreEqual("00:59", RestViewModel.FormatClock(59_000));
        Assert.AreEqual("00:00", RestViewModel.FormatClock(0));
        Assert.AreEqual("00:00", RestViewModel.FormatClock(-5_000), "归零或超时都不能显示负数");
        Assert.AreEqual("10:00", RestViewModel.FormatClock(599_001), "不足一秒按一秒向上取整");
        Assert.AreEqual("100:05", RestViewModel.FormatClock(6_005_000), "超过一小时分钟位照常增长");
    }

    [TestMethod]
    public void RestGameList_UnfinishedGameIsNotShownAsDraw()
    {
        // 回归 M-9：result=0（进行中/被放弃）不能显示成「和」。
        Assert.AreEqual("赢", RestViewModel.ResultLabel(1));
        Assert.AreEqual("输", RestViewModel.ResultLabel(2));
        Assert.AreEqual("和", RestViewModel.ResultLabel(3));
        Assert.AreEqual("没下完", RestViewModel.ResultLabel(0));
        Assert.AreEqual("没下完", RestViewModel.ResultLabel(-1));
    }

    [TestMethod]
    public void RestCountdown_HintKeepsMinutesAndSecondsUnits()
    {
        Assert.AreEqual("还要休息 10 分 0 秒，时间到了就能继续下棋", RestViewModel.FormatHint(600_000));
        Assert.AreEqual("还要休息 9 分 59 秒，时间到了就能继续下棋", RestViewModel.FormatHint(599_000));
        Assert.AreEqual("还要休息 59 秒，时间到了就能继续下棋", RestViewModel.FormatHint(59_000));
        Assert.AreEqual("可以了，继续下棋吧", RestViewModel.FormatHint(0));
        Assert.AreEqual("可以了，继续下棋吧", RestViewModel.FormatHint(-1), "超时也算归零");

        // 主数字与说明始终来自同一个剩余时间、同一种取整口径。
        foreach (var ms in new long[] { 600_000, 599_000, 90_000, 60_000, 59_000, 1_000, 1 })
        {
            var seconds = Math.Max(0, ms + 999) / 1000;
            StringAssert.Contains(RestViewModel.FormatHint(ms),
                seconds >= 60 ? $"{seconds / 60} 分 {seconds % 60} 秒" : $"{seconds} 秒");
        }
        StringAssert.StartsWith(RestViewModel.FormatClock(59_000), "00:", "不足一分钟时分钟位为 00");
    }

    [TestMethod]
    public void MainViewModel_SetCurrent_DisposesPreviousViewModel()
    {
        var main = CreateMain();
        var first = new CountingViewModel();
        var second = new CountingViewModel();

        main.SetCurrent(first);
        main.SetCurrent(second);

        Assert.AreEqual(1, first.DisposeCount, "换页时必须释放上一屏，否则旧计时器/后台任务会串页");
        Assert.AreEqual(0, second.DisposeCount, "当前屏不能提前释放");
        Assert.AreSame(second, main.Current);

        main.Dispose();
        Assert.AreEqual(1, second.DisposeCount, "应用退出时也要释放当前屏");
    }

    [TestMethod]
    public void GameClock_FormatsElapsed()
    {
        Assert.AreEqual("00:00", GameViewModel.FormatElapsed(TimeSpan.Zero));
        Assert.AreEqual("00:09", GameViewModel.FormatElapsed(TimeSpan.FromSeconds(9)));
        Assert.AreEqual("09:59", GameViewModel.FormatElapsed(TimeSpan.FromSeconds(599)));
        Assert.AreEqual("59:59", GameViewModel.FormatElapsed(TimeSpan.FromSeconds(3599)));
        Assert.AreEqual("01:00:00", GameViewModel.FormatElapsed(TimeSpan.FromHours(1)));
        Assert.AreEqual("00:00", GameViewModel.FormatElapsed(TimeSpan.FromSeconds(-5)), "不能显示负数");
    }

    /// <summary>
    /// 复盘第三屏「给点提示」：必须逐级推进、与走错共用级别、3 级演示后禁用。
    /// 这里用真实 MainViewModel + 复盘 VM 驱动（分析在后台线程，等它就绪后再断言）。
    /// </summary>
    [TestMethod]
    [Timeout(60_000)]
    public async Task ReviewHint_AdvancesLevels_AndDisablesAfterDemo()
    {
        var main = CreateMain();
        var (db, games) = OpenRepo();
        try
        {
            // 构造一个含真实失误的棋谱：红车送吃（与 ReviewAccuracyTests 同一局面）。
            const string fen = "3k5/9/r8/9/9/4R4/9/9/9/4K4 w - - 0 1";
            var board = Core.Fen.Parse(fen);
            var move = Core.Move.Create(5, 4, 2, 4);
            var captured = Core.MoveGenerator.MakeMove(board, move);
            var record = new Core.GameRecord
            {
                Id = Guid.NewGuid(), StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 1,
                AiLevelName = "同班同学", PlayerSide = Core.Side.Red, Result = 2, IsComplete = true,
                InitialFen = fen,
                Moves = [new Core.MoveRecord(0, move, captured, false, 0, 0, Core.Side.Red)],
                UndoEvents = []
            };
            games.Create(record);
            games.Finish(record);

            var vm = new ReviewViewModel(main, record, games, new ContentProvider());
            await WaitUntilAsync(() => !vm.IsAnalyzing, TimeSpan.FromSeconds(30));
            Assert.IsTrue(vm.PointLines.Count > 0, "该棋谱应产生至少一个关键点");

            vm.SelectPointCommand.Execute(0);   // 进入第二屏
            vm.TryItCommand.Execute(null);      // 进入第三屏
            Assert.AreEqual(0, vm.HintLevel);
            Assert.IsTrue(vm.CanGiveHint, "刚进入第三屏应可点提示");
            var initialHintText = vm.HintButtonText;

            vm.GiveHintCommand.Execute(null);
            Assert.AreEqual(1, vm.HintLevel, "第 1 次提示应到 1 级（威胁格）");
            Assert.IsTrue(vm.CanGiveHint);

            vm.GiveHintCommand.Execute(null);
            Assert.AreEqual(2, vm.HintLevel, "第 2 次提示应到 2 级（建议着法）");
            Assert.IsTrue(vm.CanGiveHint);

            vm.GiveHintCommand.Execute(null);
            Assert.AreEqual(3, vm.HintLevel, "第 3 次提示应演示正确着法");
            Assert.IsFalse(vm.CanGiveHint, "演示后不能再点提示");
            // 文案由 ContentProvider 提供；不同环境（内置资源 / 本地旧副本 / key 回退）
            // 文本可能不同，这里只断言「按钮已切换到完成态、不再显示初始文案」。
            Assert.AreNotEqual(initialHintText, vm.HintButtonText, "演示后按钮文案应切换为完成态");
            Assert.IsTrue(vm.UsedHint, "用过提示应被记录（不惩罚、不计入失误数）");
        }
        finally
        {
            main.Dispose();
        }
    }

    /// <summary>「走错」也应推进提示级别（与点提示共用）。</summary>
    [TestMethod]
    [Timeout(60_000)]
    public async Task ReviewHint_WrongMoveAdvancesLevel_SharedWithHint()
    {
        var main = CreateMain();
        var (_, games) = OpenRepo();
        try
        {
            const string fen = "3k5/9/r8/9/9/4R4/9/9/9/4K4 w - - 0 1";
            var board = Core.Fen.Parse(fen);
            var move = Core.Move.Create(5, 4, 2, 4);
            var captured = Core.MoveGenerator.MakeMove(board, move);
            var record = new Core.GameRecord
            {
                Id = Guid.NewGuid(), StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 1,
                AiLevelName = "同班同学", PlayerSide = Core.Side.Red, Result = 2, IsComplete = true,
                InitialFen = fen,
                Moves = [new Core.MoveRecord(0, move, captured, false, 0, 0, Core.Side.Red)],
                UndoEvents = []
            };
            games.Create(record);
            games.Finish(record);

            var vm = new ReviewViewModel(main, record, games, new ContentProvider());
            await WaitUntilAsync(() => !vm.IsAnalyzing, TimeSpan.FromSeconds(30));

            vm.SelectPointCommand.Execute(0);
            vm.TryItCommand.Execute(null);

            // 选中红帅并走到合法格（不是最佳着法），模拟「走错」。
            vm.OnCellClicked(Core.Board.Index(9, 4));   // 选帅
            vm.OnCellClicked(Core.Board.Index(9, 5));   // 走到 f9（错）
            Assert.AreEqual(1, vm.HintLevel, "走错一次应推进到 1 级，与点提示共用");
        }
        finally
        {
            main.Dispose();
        }
    }

    private static (Storage.Db Db, Storage.GameRepository Games) OpenRepo()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"cc-appfix-{Guid.NewGuid():N}.db");
        var db = new Storage.Db(dbPath);
        Storage.Migrations.Migrate(db);
        return (db, new Storage.GameRepository(db));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("等待条件超时");
            await Task.Delay(50);
        }
    }

    // ============================================================
    // 强制休息：会话累计（SettleGame）
    // ============================================================

    [TestMethod]
    public void SettleGame_SameGameTwice_CountsOnce()
    {
        var main = CreateMain();
        var id = Guid.NewGuid();

        main.SettleGame(id, 120, completed: true);
        main.SettleGame(id, 120, completed: true);   // 幂等

        Assert.AreEqual(1, main.SessionGames, "同一局重复结算只能计一次");
        Assert.AreEqual(120, main.SessionSeconds);
    }

    [TestMethod]
    public void SettleGame_AbandonedGame_DoesNotCountAsGameNorConsumeExemption()
    {
        var main = CreateMain();
        Assert.IsTrue(main.FirstGameRestExempt, "初始应处于首局豁免");

        main.SettleGame(Guid.NewGuid(), 60, completed: false);

        Assert.AreEqual(0, main.SessionGames, "短局不计局数");
        Assert.AreEqual(60, main.SessionSeconds, "短局仍累计时长");
        Assert.IsTrue(main.FirstGameRestExempt, "短局不应消耗首局豁免");
    }

    [TestMethod]
    public void SettleGame_TenCompletedGames_TriggersRestAfterReview()
    {
        var main = CreateMain();
        main.SettleGame(Guid.NewGuid(), 0, completed: true);   // 首局：解除豁免

        for (var i = 0; i < 9; i++)
            main.SettleGame(Guid.NewGuid(), 0, completed: true);

        Assert.IsTrue(main.PendingRest, "累计 10 局应进入待休息状态");
        Assert.IsTrue(main.WillRestAfterReview(Guid.NewGuid(), 0));

        main.EndReview(Guid.NewGuid(), skipped: false);

        Assert.IsTrue(main.RestGuard.IsResting, "复盘结束后应进入休息");
        Assert.AreEqual(0, main.SessionGames, "进入休息后会话计数应清零");
    }

    private static MainViewModel CreateMain()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"cc-appfix-{Guid.NewGuid():N}.db");
        var db = new Storage.Db(dbPath);
        Storage.Migrations.Migrate(db);
        var settings = new Storage.SettingsRepository(db);
        var content = new ContentProvider();
        var guard = new Core.RestGuard(new SystemClock(), new Storage.RestStateStore(db));
        return new MainViewModel(db, settings, content, guard);
    }
}