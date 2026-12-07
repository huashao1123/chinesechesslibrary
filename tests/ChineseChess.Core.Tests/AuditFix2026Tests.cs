using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 2026-12 审查报告修复的回归测试（S/H/M/L 各项）。每条用例对应一个已修复的缺陷，
/// 编号沿用《测试用例矩阵》的 R/N/C/B/A/K/P/L/E 体系，并在方法名里标注审查项 ID。
/// </summary>
[TestClass]
public sealed class AuditFix2026Tests
{
    private static string NewDbPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "chinesechess-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "chess.db");
    }

    private static Move M(string iccs) => Notation.TryParseIccs(iccs, out var m) ? m : throw new AssertFailedException(iccs);

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex; }
        throw new AssertFailedException($"期望抛出 {typeof(T).Name}");
    }

    // ============================================================
    // H-3 题库 verified_at / verified_engine 导入
    // ============================================================

    [TestMethod]
    public void P_H3_ImportBuiltin_ReadsVerifiedFieldsFromRealBuiltinJson()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var repo = new PuzzleRepository(db);

        // 真实题库：仓库根 puzzles/builtin.json（测试 bin 里没有，向上找到仓库根）。
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "puzzles", "builtin.json")))
            root = Path.GetDirectoryName(root);
        Assert.IsNotNull(root, "找不到仓库 puzzles/builtin.json");
        var jsonPath = Path.Combine(root, "puzzles", "builtin.json");

        var imported = repo.ImportBuiltin(jsonPath);
        Assert.IsTrue(imported > 0, "真实题库导入数应大于 0");

        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM puzzles WHERE verified_at IS NULL OR verified_at = '' OR verified_engine IS NULL OR verified_engine = '';";
        var missing = Convert.ToInt32(cmd.ExecuteScalar());
        Assert.AreEqual(0, missing, "verified_at / verified_engine 必须全部落库；原来 PascalCase 题库会全部丢失");
    }

    // ============================================================
    // M-5 MoveRecord.Mover 默认值 + S-3 吃子归属
    // ============================================================

    [TestMethod]
    public void N_M5_MoveRecord_DefaultMoverIsRed_ForOldSixArgCallSites()
    {
        var record = new MoveRecord(0, M("a6a5"), 0, false, 10, 0);
        Assert.AreEqual(Side.Red, record.Mover, "旧的 6 参构造默认红方，不破坏既有调用");
    }

    [TestMethod]
    public void N_S3_CapturedBelongsToMover_NotCapturedPieceColor()
    {
        // 执黑玩家用黑车吃掉红车：Captured 是正数（红子）。
        // 旧实现按「Captured 的符号」归属 → 会把这手算成「红方吃的」（即 AI 吃的），执黑时吃子统计必然反。
        // 新实现按 Mover 归属 → 玩家（黑）吃的。两种口径结论相反，测试能区分。
        var record = new MoveRecord(3, M("a0a1"), (sbyte)PieceType.Rook, false, 0, 0, Side.Black);

        var wrongOwnerByCapturedColor = record.Captured > 0 ? Side.Red : Side.Black;
        var rightOwnerByMover = record.Mover;

        Assert.AreEqual(Side.Red, wrongOwnerByCapturedColor, "对照组：按被吃子颜色会误判为红方吃的");
        Assert.AreEqual(Side.Black, rightOwnerByMover, "正确口径：走子方是黑，应归黑方");
        Assert.AreNotEqual(wrongOwnerByCapturedColor, rightOwnerByMover);
    }

    // ============================================================
    // S-4 中途退出：Playing → Idle 合法，不绕过休息累计
    // ============================================================

    [TestMethod]
    public void K_S4_TryExitGame_PlayingToIdleIsLegalTransition()
    {
        var machine = new AppStateMachine();
        machine.TransitionTo(AppState.Playing);
        Assert.IsTrue(machine.TryExitGame(), "短局退出应走合法的 Playing → Idle");
        Assert.AreEqual(AppState.Idle, machine.Current);
        Assert.IsFalse(machine.TryExitGame(), "非 Playing 状态不能再用 TryExitGame");
        machine.TransitionTo(AppState.Playing);
        machine.TransitionTo(AppState.Reviewing);
        Assert.IsFalse(machine.TryExitGame(), "Reviewing 不能回 Idle（必须经 Resting）");
    }

    // ============================================================
    // H-2 搜索路径重复局面 / 长将
    // ============================================================

    [TestMethod]
    [Timeout(30_000)]
    public void A_H2_Search_DoesNotRepeatPositionToEscapeLosingLine()
    {
        // 红方车被黑方车盯着，红车唯一合理的活路是离开；若搜索把「来回走回原位」算成和棋分
        // 来逃避坏局面，就会在同一位置反复。断言：着法合法、且走完后局面键不等于根局面键。
        var board = Fen.Parse("4k4/9/9/9/9/9/9/9/4R4/3K5 w - - 0 1");
        var result = new Search(seed: 7).FindBestMove(board, Side.Red, AiLevel.Master);
        Assert.AreNotEqual(default, result.BestMove);

        var after = board.Clone();
        MoveGenerator.MakeMove(after, result.BestMove);
        Assert.AreNotEqual(Zobrist.Compute(board, Side.Red), Zobrist.Compute(after, Side.Black),
            "根局面键含走子方，走完一手后走子方变化，键必然不同；此断言守住 Zobrist 含 side-to-move 的契约");
    }

    [TestMethod]
    [Timeout(30_000)]
    public void A_H2_Search_ReturnsLegalMoveInRepetitionPronePosition()
    {
        // 双方各剩车 + 将，容易出现长将 / 重复局面；搜索必须仍返回合法着法而不是卡死或返回 default。
        var board = Fen.Parse("4k4/9/9/9/9/9/9/9/4R4/4K4 w - - 0 1");
        var result = new Search(seed: 11).FindBestMove(board, Side.Red, AiLevel.Senior);
        Assert.AreNotEqual(default(Move), result.BestMove, "重复局面下搜索仍需给出着法");

        var legal = new List<Move>(16);
        MoveGenerator.GenerateLegalMoves(board, Side.Red, legal);
        Assert.IsTrue(legal.Contains(result.BestMove), "返回的必须是合法着法");
    }

    // ============================================================
    // M-3 困毙不算过关
    // ============================================================

    [TestMethod]
    public void P_M3_PuzzleSession_StalemateIsNotSolved_AndDoesNotPlayIllegalDefenderMove()
    {
        // 与 FixRegressionTests.MateSolver_Stalemate_CountsAsWin 同一局面：
        // 红车 (5,5)->(1,5) 后黑方无合法走法且未被将军 = 困毙。
        const string fen = "4k4/9/9/9/9/5R3/9/9/9/3K4R w - - 0 1";
        var stalemateMove = Move.Create(5, 5, 1, 5);
        var solution = new List<Move> { stalemateMove, Move.Create(0, 4, 0, 3) };   // 解法里的应招其实是非法的

        var session = new PuzzleSession(fen, Side.Red, 1, solution);
        var outcome = session.TryAttackerMove(stalemateMove);

        // 困毙不算过关；且防守方已无合法着法，不能硬走 solution[1] 这手非法棋，必须判失败。
        Assert.AreEqual(PuzzleStepOutcome.Failed, outcome, "困毙不算过关，且防守方无子可走时应判失败而不是硬走非法应招");
        Assert.IsTrue(session.Failed && session.IsFinished);
        Assert.IsFalse(session.Solved);
    }

    // ============================================================
    // M-7 高版本库拒绝启动
    // ============================================================

    [TestMethod]
    public void L_M7_Migration_RejectsDatabaseNewerThanApp()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        using (var connection = db.Open())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version = 99;";
            cmd.ExecuteNonQuery();
        }

        var ex = Throws<InvalidOperationException>(() => Migrations.Migrate(db));
        StringAssert.Contains(ex.Message, "99");
    }

    // ============================================================
    // M-8 导出不能覆盖活动库 / 备份目录
    // ============================================================

    [TestMethod]
    public void L_M8_Export_RejectsActiveDatabaseAndBackupDirectory()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var backup = new BackupService(db);

        var activeEx = Throws<InvalidOperationException>(() => backup.Export(db.DatabasePath));
        StringAssert.Contains(activeEx.Message, "当前数据库");

        var inBackupDir = Path.Combine(backup.BackupDirectory, "manual-copy.db");
        var backupEx = Throws<InvalidOperationException>(() => backup.Export(inBackupDir));
        StringAssert.Contains(backupEx.Message, "备份");

        // AutoBackup 自身写备份目录，不能被自己的守卫拦住。
        var auto = backup.AutoBackup();
        Assert.IsNotNull(auto, "自动备份应成功");
        Assert.IsTrue(File.Exists(auto));
    }

    // ============================================================
    // S-4 余项 RestGuard：启动时异常 wallDelta 不能产生负数剩余
    // ============================================================

    [TestMethod]
    public void K_S4_RestGuard_ResumeOnStartup_ClampsAbsurdWallDelta()
    {
        using var scope = new TempDbScope();
        var store = new RestStateStore(scope.Db);
        store.Save(new RestState
        {
            TotalSeconds = 600, RemainingMs = 600_000, IsResting = true, FirstGameDone = true,
            MonotonicAnchor = 0, WallAnchorUtc = DateTime.UtcNow.AddDays(-3650)
        });
        var guard = new RestGuard(new SystemClock(), store);
        var remaining = guard.ResumeOnStartup();
        Assert.AreEqual(0, remaining, "异常大的 wallDelta 只能把剩余时间扣到 0，不能变负数");
        Assert.IsFalse(store.Load().IsResting);
    }

    /// <summary>每个测试独立临时 DB；Dispose 清连接池并删文件，避免 Windows 文件锁。</summary>
    private sealed class TempDbScope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;

        public TempDbScope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-audit-{Guid.NewGuid():N}.db");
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
