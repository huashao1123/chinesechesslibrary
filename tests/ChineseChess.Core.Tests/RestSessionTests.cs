using ChineseChess.Core;

namespace ChineseChess.Core.Tests;

/// <summary>「一次连续使用」累计计数器的行为测试。</summary>
[TestClass]
public sealed class RestSessionTests
{
    private static RestSessionCounter NewCounter() => new(maxGames: 10, maxSeconds: 45 * 60);

    [TestMethod]
    public void CompletedGames_Ten_TriggersRest()
    {
        var c = NewCounter();
        for (var i = 0; i < 9; i++)
            Assert.IsFalse(c.AddCompletedGame(0), $"第 {i + 1} 局不应触发");

        Assert.IsTrue(c.AddCompletedGame(0), "第 10 局应触发休息");
        Assert.AreEqual(10, c.Games);
    }

    [TestMethod]
    public void CompletedGames_Nine_DoesNotTrigger()
    {
        var c = NewCounter();
        for (var i = 0; i < 9; i++) c.AddCompletedGame(0);
        Assert.IsFalse(c.ReachedRest);
    }

    [TestMethod]
    public void Seconds_Reaching45Minutes_TriggersRest()
    {
        var c = NewCounter();
        Assert.IsFalse(c.AddCompletedGame(20 * 60));
        Assert.IsTrue(c.AddCompletedGame(25 * 60), "累计 45 分钟应触发");
    }

    [TestMethod]
    public void AbandonedGames_DoNotCountAsGames_ButCountSeconds()
    {
        var c = NewCounter();
        for (var i = 0; i < 12; i++) c.AddAbandonedGame(60);

        Assert.AreEqual(0, c.Games, "短局不计局数");
        Assert.AreEqual(12 * 60, c.Seconds, "短局仍累计时长");
        Assert.IsFalse(c.ReachedRest);
    }

    [TestMethod]
    public void AbandonedGames_ReachingTimeLimit_TriggersRest()
    {
        var c = NewCounter();
        Assert.IsTrue(c.AddAbandonedGame(45 * 60), "短局时长达到 45 分钟也应触发");
    }

    [TestMethod]
    public void SingleGameSeconds_AreClampedToLimit()
    {
        var c = NewCounter();
        Assert.IsTrue(c.AddCompletedGame(10_000_000), "异常大的时长只按阈值计，仍应触发");
        Assert.AreEqual(45 * 60, c.Seconds);
    }

    [TestMethod]
    public void Reset_ClearsCounters()
    {
        var c = NewCounter();
        c.AddCompletedGame(600);
        c.Reset();
        Assert.AreEqual(0, c.Games);
        Assert.AreEqual(0, c.Seconds);
        Assert.IsFalse(c.ReachedRest);
    }

    [TestMethod]
    public void Restore_KeepsAccumulatedState()
    {
        var c = NewCounter();
        c.Restore(games: 7, seconds: 1200);
        Assert.AreEqual(7, c.Games);
        Assert.AreEqual(1200, c.Seconds);
        Assert.IsFalse(c.ReachedRest);

        // 恢复后已 7 局：再完成 2 局到 9 局不触发，第 3 局到 10 局触发。
        Assert.IsFalse(c.AddCompletedGame(0));
        Assert.IsFalse(c.AddCompletedGame(0));
        Assert.IsTrue(c.AddCompletedGame(0), "恢复后累计到第 10 局应触发");
    }
}
