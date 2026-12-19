using ChineseChess.App.Services;
using ChineseChess.App.ViewModels;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChineseChess.Core.Tests;

/// <summary>
/// S2 面板的常驻保存状态（L-S 组）。守护的口径：
/// <list type="bullet">
/// <item>每手自动落库，正常时始终显示「已保存 · 第 N 手」，N 是<b>真正写进库</b>的手数，不是内存手数。</item>
/// <item>某手没写进库 → 常驻小字变成「存不下来」，并<b>保持到对局结束</b>，不被之后的成功覆盖。</item>
/// <item>悔棋成功后已存手数跟着回退；悔棋落库失败同样进入失败态。</item>
/// </list>
/// <para>
/// 失败用 SQLite 触发器 <c>RAISE(ABORT, …)</c> 制造（写 moves / undo_events 时立即中止）。
/// 试过「另一个连接持有 EXCLUSIVE 锁」：确实会失败，但 <c>Db.Open()</c> 里的 PRAGMA 要重试约 31 秒，不能用于测试。
/// </para>
/// <para>
/// <b>文案断言为什么与 content.Get(...) 比，而不是写死中文或 key：</b>测试宿主没有 Avalonia 应用、
/// <c>AssetLoader</c> 未注册，<c>ContentProvider.TryLoadEmbedded</c> 会静默失败，字典只来自
/// <c>%LocalAppData%\ChineseChess\content\strings.json</c> 这份<b>本机本地副本</b>。
/// 于是旧 key（如 db_write_fail）能返回中文、新 key 则回退成 key 本身——结果取决于这台机器有没有运行过应用、副本是哪一版。
/// 写死任何一边都会让测试依赖机器状态；与同一个 content 实例的 Get() 比则只断言「走的是哪条文案」。
/// </para>
/// </summary>
[TestClass]
public sealed class SaveStatusTests
{
    private sealed class Scope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;
        public Scope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-savestatus-{Guid.NewGuid():N}.db");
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

    /// <summary>让对某张表的写入立即失败；Dispose 时移除。模拟磁盘满 / 约束冲突这类「写不进去」。</summary>
    private sealed class WriteFailure : IDisposable
    {
        private readonly Db _db;
        private readonly string _table;
        public WriteFailure(Db db, string table) { _db = db; _table = table; }
        public void Dispose()
        {
            using var c = _db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"DROP TRIGGER IF EXISTS test_fail_{_table};";
            cmd.ExecuteNonQuery();
        }
        public static WriteFailure OnMoves(Db db) => Install(db, "moves");
        public static WriteFailure OnUndoEvents(Db db) => Install(db, "undo_events");
        private static WriteFailure Install(Db db, string table)
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"""
                CREATE TRIGGER test_fail_{table} BEFORE INSERT ON {table}
                BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END;
                """;
            cmd.ExecuteNonQuery();
            return new WriteFailure(db, table);
        }
    }

    /// <summary>建一个对局页 VM 并推到 Playing。默认小棋王档（无失误注入）。</summary>
    /// <returns>content 一并返回：文案断言用它取期望值，不写死中文也不写死 key（见类注释）。</returns>
    private static (GameViewModel vm, GameSession session, Scope scope, ContentProvider content) Create()
    {
        var scope = new Scope();
        var db = scope.Db;
        var settings = new SettingsRepository(db);
        var content = new ContentProvider();
        var guard = new RestGuard(new SystemClock(), new RestStateStore(db));
        var main = new MainViewModel(db, settings, content, guard);
        var games = new GameRepository(db);
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Master, Side.Red, DateTime.UtcNow);
        games.Create(session.ToGameRecord(AiLevel.Master.Name));
        main.Machine.TransitionTo(AppState.Playing);
        var vm = new GameViewModel(main, session, new EngineService(), games, content, new SoundService());
        return (vm, session, scope, content);
    }

    /// <summary>
    /// 把「s2_saved_n」格式化成界面文案，与 GameViewModel.RefreshSaveStatus 里的写法一致。
    /// 测试宿主里 ContentProvider 可能读不到嵌入资源（没有 Avalonia AssetLoader），Get() 回退成 key；
    /// 这时 string.Format 得到的仍是 key 本身。所以断言一律与 content.Get(...) 比，不写死中文。
    /// </summary>
    private static string SavedLine(ContentProvider content, int n) => string.Format(content.Get("s2_saved_n"), n);

    private static int Sq(int row, int col) => Board.Index(row, col);

    /// <summary>红兵 (6,0) 前进一格到 (5,0)：初始局面下确定合法，且不会送将。</summary>
    private static void PlayPawnMove(GameViewModel vm)
    {
        vm.OnCellClicked(Sq(6, 0));
        vm.OnCellClicked(Sq(5, 0));
    }

    /// <summary>等 AI 把它那一手走完。引擎在小棋王档最多思考约 2.5 秒，再加至少 1 秒的「假装在想」。</summary>
    private static void WaitForAiMove(GameSession session)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (session.MoveCount < 2 && !session.IsOver && sw.ElapsedMilliseconds < 15_000)
            Thread.Sleep(20);
        Assert.IsTrue(session.MoveCount >= 2 || session.IsOver, "AI 应在超时前走完它那一手");
        // 再等 UI 线程上的收尾（IsThinking 复位、SyncBoard）——VM 没有 Dispatcher，这里用短轮询确认状态稳定。
        Thread.Sleep(150);
    }

    private static int StoredMoveCount(Scope scope, Guid gameId)
    {
        using var connection = scope.Db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT move_count FROM games WHERE id = $gid;";
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int StoredMoveRows(Scope scope, Guid gameId)
    {
        using var connection = scope.Db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM moves WHERE game_id = $gid;";
        cmd.Parameters.AddWithValue("$gid", gameId.ToString());
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    // ==================== 正常态 ====================

    [TestMethod]
    public void LS1_AtGameStart_ShowsAutoSaveHint()
    {
        var (vm, session, _, content) = Create();

        Assert.IsFalse(vm.SaveFailed);
        Assert.AreEqual(content.Get("s2_saved_none"), vm.SaveStatus, "开局 0 手时提示「会自动保存」，不显示「第 0 手」");
        Assert.AreEqual(0, session.MoveCount);
    }

    [TestMethod]
    public void LS2_AfterPlayerMove_ShowsSaved_WithRealPersistedCount()
    {
        var (vm, session, scope, content) = Create();

        PlayPawnMove(vm);

        Assert.IsFalse(vm.SaveFailed);
        Assert.AreEqual(SavedLine(content, 1), vm.SaveStatus, "走完一手应显示「已保存 · 第 1 手」");
        Assert.AreEqual(1, session.MoveCount);
        Assert.AreEqual(1, vm.PersistedMoveCountForTest, "显示的 N 必须等于真正写进库的手数");
        Assert.AreEqual(1, StoredMoveCount(scope, session.Id), "库里应真的存了 1 手");
    }

    [TestMethod]
    public void LS3_AfterAiMove_CountAdvancesToTwo()
    {
        var (vm, session, scope, content) = Create();

        PlayPawnMove(vm);
        WaitForAiMove(session);

        Assert.AreEqual(2, session.MoveCount, "玩家 + AI 各一手");
        Assert.IsFalse(vm.SaveFailed, "AI 那一手也应正常落库");
        Assert.AreEqual(SavedLine(content, 2), vm.SaveStatus);
        Assert.AreEqual(2, vm.PersistedMoveCountForTest);
        Assert.AreEqual(2, StoredMoveCount(scope, session.Id), "库里应存了 2 手");
    }

    // ==================== 失败态：粘性、且显示真实手数 ====================

    [TestMethod]
    public void LS4_WriteFails_EntersFailureState_RealCountStaysBehind()
    {
        var (vm, session, scope, content) = Create();

        using (WriteFailure.OnMoves(scope.Db))
        {
            PlayPawnMove(vm);                    // 内存走成了，但没写进库
        }

        Assert.AreEqual(1, session.MoveCount, "落库失败不能影响走子本身");
        Assert.IsTrue(vm.SaveFailed, "落库失败必须置位");
        Assert.AreEqual(content.Get("db_write_fail"), vm.SaveStatus, "常驻小字必须变成「存不下来」");
        Assert.AreEqual(0, vm.PersistedMoveCountForTest, "已存手数不推进：内存 1 手，库里 0 手");
        Assert.AreEqual(0, StoredMoveRows(scope, session.Id), "库里其实一手都没有");
        // 上一行已断言 SaveStatus 精确等于 db_write_fail，不可能同时声称「已保存 · 第 1 手」。
    }

    [TestMethod]
    public void LS5_FailureIsSticky_LaterSuccessfulWritesDoNotClearIt()
    {
        // 这是旧实现的核心缺陷：某手落库失败后再点「查看保存状态」，会被无条件覆盖成「已保存」。
        var (vm, session, scope, content) = Create();

        using (WriteFailure.OnMoves(scope.Db))
        {
            PlayPawnMove(vm);                    // 第 1 手：失败
        }
        Assert.IsTrue(vm.SaveFailed, "前置：第 1 手没写进库");

        // 之后恢复可写，让 AI 与玩家继续走、并且真的写成功。
        WaitForAiMove(session);
        Assert.IsFalse(vm.IsThinking, "前置：AI 已走完");
        if (!session.IsOver && session.SideToMove == Side.Red)
        {
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(session.Board, Side.Red, legal);
            Assert.IsTrue(legal.Count > 0, "前置：玩家应有棋可走");
            var m = legal[0];
            vm.OnCellClicked(m.From);
            vm.OnCellClicked(m.To);
        }

        var stored = StoredMoveRows(scope, session.Id);
        Assert.IsTrue(stored >= 1, $"之后的着法应写成功（库里现有 {stored} 手）——否则「失败后被成功覆盖」这个场景没被真正触发");
        // 第 1 手就丢了，所以「从头连续存到第几手」必须正好停在 0：后面的手即使写成功，库里也是缺了第一手的。
        // 精确断言而不是「小于」——「小于」抓不住「计数跟着往后走、只是少 1」这种缺陷。
        Assert.AreEqual(0, vm.PersistedMoveCountForTest,
            $"第 1 手没存上，已存手数应停在 0；实际 {vm.PersistedMoveCountForTest}（内存 {session.MoveCount} 手，库里 {stored} 行）");
        Assert.IsTrue(vm.SaveFailed, "中间丢掉的那一手不会因为后面写成功而补回来，失败态必须保持");
        Assert.AreEqual(content.Get("db_write_fail"), vm.SaveStatus, "不能被之后的成功覆盖成「已保存」");
    }

    [TestMethod]
    public void LS6_FailureStaysThroughGameOver()
    {
        // 终局时 Finish() 曾无条件写「已保存」，会把进行中的失败态盖掉。
        var (vm, session, scope, content) = Create();

        using (WriteFailure.OnMoves(scope.Db))
        {
            PlayPawnMove(vm);                    // 这一手没存上
        }
        Assert.IsTrue(vm.SaveFailed, "前置：已有失败");

        vm.ResignCommand.Execute(null);          // 终局（终局落库本身是成功的）

        Assert.IsTrue(session.IsOver);
        Assert.IsTrue(vm.ShowResult, "应显示结算面板");
        Assert.IsTrue(vm.SaveFailed, "终局落库成功不能抹掉「中间有一手没存上」的事实");
        Assert.AreEqual(content.Get("db_write_fail"), vm.SaveStatus);
    }

    // ==================== 悔棋 ====================

    [TestMethod]
    public void LS7_UndoSuccess_CountFollowsBackward_StillHealthy()
    {
        var (vm, session, scope, content) = Create();

        PlayPawnMove(vm);
        WaitForAiMove(session);
        Assert.AreEqual(2, session.MoveCount, "前置：已走 2 手");
        Assert.AreEqual(2, StoredMoveCount(scope, session.Id), "前置：库里也是 2 手");

        vm.RequestUndoCommand.Execute(null);
        vm.ConfirmUndoCommand.Execute("1");

        Assert.AreEqual(0, session.MoveCount, "悔棋回退 2 手");
        Assert.IsFalse(vm.SaveFailed, "悔棋成功不应进入失败态");
        Assert.AreEqual(0, StoredMoveCount(scope, session.Id), "库里的手数应同步回退");
        Assert.AreEqual(content.Get("s2_saved_none"), vm.SaveStatus, "回到 0 手，重新显示「会自动保存」");
    }

    [TestMethod]
    public void LS8_UndoWriteFails_EntersFailureState()
    {
        var (vm, session, scope, content) = Create();

        PlayPawnMove(vm);
        WaitForAiMove(session);
        Assert.IsFalse(vm.SaveFailed, "前置：前两手都正常落库");

        using (WriteFailure.OnUndoEvents(scope.Db))
        {
            vm.RequestUndoCommand.Execute(null);
            vm.ConfirmUndoCommand.Execute("1");  // 内存回退成功，落库失败
        }

        Assert.AreEqual(0, session.MoveCount, "内存已回退");
        Assert.IsTrue(vm.SaveFailed, "悔棋落库失败必须置位：从这一刻起库里与实际对局不一致");
        Assert.AreEqual(content.Get("db_write_fail"), vm.SaveStatus);
    }

    [TestMethod]
    public void LS9_GameOverAllSaved_ShowsFinalSavedLine()
    {
        var (vm, session, scope, content) = Create();

        PlayPawnMove(vm);
        WaitForAiMove(session);
        Assert.IsFalse(vm.SaveFailed, "前置：全程正常落库");

        vm.ResignCommand.Execute(null);

        Assert.IsTrue(session.IsOver);
        Assert.IsFalse(vm.SaveFailed);
        Assert.AreEqual(content.Get("s2_saved_final"), vm.SaveStatus, "终局后不再逐手计数，显示「棋谱已保存」");
        Assert.AreEqual(2, vm.PersistedMoveCountForTest, "终局不影响已存手数");
    }
}
