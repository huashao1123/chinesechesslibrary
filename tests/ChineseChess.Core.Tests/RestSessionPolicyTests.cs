using ChineseChess.Core;

namespace ChineseChess.Core.Tests;

/// <summary>「一次连续使用」边界判定：空闲超时与跨日清零。</summary>
[TestClass]
public sealed class RestSessionPolicyTests
{
    private static readonly DateTime NowUtc = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NowLocal = new(2026, 12, 9, 20, 0, 0, DateTimeKind.Local);

    [TestMethod]
    public void NoRecord_IsNewSession()
    {
        Assert.IsTrue(RestSessionPolicy.ShouldStartNewSession(null, null, NowLocal, NowUtc));
    }

    [TestMethod]
    public void Within29Minutes_ContinuesSession()
    {
        var last = NowUtc.AddMinutes(-29);
        Assert.IsFalse(RestSessionPolicy.ShouldStartNewSession(last, NowLocal.Date, NowLocal, NowUtc));
    }

    [TestMethod]
    public void After31Minutes_StartsNewSession()
    {
        var last = NowUtc.AddMinutes(-31);
        Assert.IsTrue(RestSessionPolicy.ShouldStartNewSession(last, NowLocal.Date, NowLocal, NowUtc));
    }

    [TestMethod]
    public void CrossDay_EvenWithinIdleTimeout_StartsNewSession()
    {
        // 23:59 下到 00:01 再开：间隔仅 2 分钟，但跨了自然日。
        var local = new DateTime(2026, 12, 10, 0, 1, 0, DateTimeKind.Local);
        var utc = local.ToUniversalTime();
        var last = utc.AddMinutes(-2);
        var sessionDate = new DateTime(2026, 12, 9);

        Assert.IsTrue(RestSessionPolicy.ShouldStartNewSession(last, sessionDate, local, utc));
    }

    [TestMethod]
    public void SameDayAndRecent_Continues()
    {
        var local = new DateTime(2026, 12, 9, 20, 0, 0, DateTimeKind.Local);
        var utc = local.ToUniversalTime();
        var last = utc.AddMinutes(-5);

        Assert.IsFalse(RestSessionPolicy.ShouldStartNewSession(last, local.Date, local, utc));
    }
}
