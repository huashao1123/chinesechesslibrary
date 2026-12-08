using ChineseChess.Core;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 休息倒计时必须每秒递减的回归测试。
/// 曾因 SQLite 往返把 UTC 时间读成本地时间，RestGuard.Tick 每次都误判「系统时间被回拨」，
/// 每拍都返回不变的剩余时间，倒计时看着像静态的。
/// </summary>
[TestClass]
public sealed class RestCountdownTests
{
    [TestMethod]
    public void RestStateStore_RoundTripsUtcAnchor()
    {
        using var scope = new TempDbScope();
        var store = new RestStateStore(scope.Db);
        var now = DateTime.UtcNow;
        store.Save(new RestState
        {
            TotalSeconds = 600, RemainingMs = 600_000, IsResting = true,
            MonotonicAnchor = 1234, WallAnchorUtc = now, FirstGameDone = true
        });

        var loaded = store.Load();
        Assert.AreEqual(DateTimeKind.Utc, loaded.WallAnchorUtc!.Value.Kind,
            "落库前是 UTC，读回来也必须还是 UTC，否则和 DateTime.UtcNow 相减会带上时区偏差");
        Assert.IsTrue(Math.Abs((loaded.WallAnchorUtc.Value - now).TotalSeconds) < 5, "读回的时间不能偏移一个时区");
    }

    [TestMethod]
    [Timeout(30_000)]
    public void RestGuard_WithRealSqliteStore_CountsDownEveryTick()
    {
        using var scope = new TempDbScope();
        var store = new RestStateStore(scope.Db);
        // 空库的第一局免休息；先标记「首局已下过」，Start 才会真正进入休息。
        store.Save(new RestState { TotalSeconds = 0, RemainingMs = 0, IsResting = false, FirstGameDone = true });
        var guard = new RestGuard(new SystemClock(), store);
        Assert.IsTrue(guard.Start(600), "非首局应进入休息");
        var guard2 = new RestGuard(new SystemClock(), new RestStateStore(scope.Db));

        var first = guard2.Tick();
        Thread.Sleep(1_300);
        var second = guard2.Tick();
        Thread.Sleep(1_300);
        var third = guard2.Tick();

        Assert.IsTrue(first is > 590_000 and <= 600_000, $"刚进休息应在 10 分钟附近，实际 {first}");
        Assert.IsTrue(second < first - 1_000, $"1.3 秒后必须减少至少 1 秒：{first} → {second}");
        Assert.IsTrue(third < second - 1_000, $"再过 1.3 秒还要继续减少：{second} → {third}");
    }

    [TestMethod]
    public void RestGuard_RollbackDetection_UsesSameKindAsClock()
    {
        // 锚点比当前时间早 1 小时且为 UTC：不是回拨，应抵扣流逝时间。
        using var scope = new TempDbScope();
        var store = new RestStateStore(scope.Db);
        store.Save(new RestState
        {
            TotalSeconds = 600, RemainingMs = 600_000, IsResting = true,
            MonotonicAnchor = 0, WallAnchorUtc = DateTime.UtcNow.AddHours(-1), FirstGameDone = true
        });
        var remaining = new RestGuard(new SystemClock(), store).Tick();
        Assert.IsTrue(remaining < 600_000, "锚点比现在早 1 小时应正常抵扣，不能被当成回拨");
    }

    [TestMethod]
    public void RestGuard_Sleep_CountsWallClockEvenIfMonotonicStalls()
    {
        // 休眠时 QPC 可能不推进：单调流逝为 0、墙上时钟前进 5 分钟，休息时间必须照扣。
        using var scope = new TempDbScope();
        var store = new RestStateStore(scope.Db);
        var clock = new FakeClock { Monotonic = 1_000, Wall = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        store.Save(new RestState
        {
            TotalSeconds = 600, RemainingMs = 600_000, IsResting = true, FirstGameDone = true,
            MonotonicAnchor = 1_000, WallAnchorUtc = clock.Wall
        });

        clock.Wall = clock.Wall.AddMinutes(5);   // 单调时钟不动
        var remaining = new RestGuard(clock, store).Tick();
        Assert.AreEqual(300_000, remaining, "休眠的 5 分钟必须从休息时间里扣除");
    }

    private sealed class FakeClock : IClock
    {
        public long Monotonic;
        public DateTime Wall;
        public long MonotonicMs => Monotonic;
        public DateTime WallUtcNow => Wall;
    }

    private sealed class TempDbScope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;

        public TempDbScope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-rest-{Guid.NewGuid():N}.db");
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
}
