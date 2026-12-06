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