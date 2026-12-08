using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Core.Tests;

/// <summary>SQLite 仓储测试：迁移、事务、断点续局、外键、备份。每个测试独立临时文件 DB。</summary>
[TestClass]
public sealed class DbTests
{
    private static string NewDbPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "chinesechess-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "chess.db");
    }

    [TestMethod]
    public void Migration_CreatesSchemaAndIsIdempotent()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        Migrations.Migrate(db);

        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.AreEqual(Migrations.CurrentVersion, Convert.ToInt32(cmd.ExecuteScalar()));

        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table';";
        Assert.IsTrue(Convert.ToInt32(cmd.ExecuteScalar()) >= 10);

        // v5 新增列：迁移后必须存在且默认 0。
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('games') WHERE name='hint_used';";
        Assert.AreEqual(1, Convert.ToInt32(cmd.ExecuteScalar()), "games 应有 hint_used 列");
    }

    [TestMethod]
    public void SetHintUsed_RoundTrips()
    {
        var db = new Db(NewDbPath());
        Migrations.Migrate(db);
        var repo = new GameRepository(db);
        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 0,
            AiLevelName = "小师弟", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });

        Assert.IsFalse(ReadHintUsed(db, id), "新对局默认未用提示");
        repo.SetHintUsed(id, true);
        Assert.IsTrue(ReadHintUsed(db, id));
    }

    private static bool ReadHintUsed(Db db, Guid id)
    {
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT hint_used FROM games WHERE id = $gid;";
        cmd.Parameters.AddWithValue("$gid", id.ToString());
        return Convert.ToInt32(cmd.ExecuteScalar()) != 0;
    }

    [TestMethod]
    public void ImportBuiltin_ReplacesOldPuzzleContentAndKeepsIdsNotInNewFile()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var repo = new PuzzleRepository(db);
        var jsonPath = Path.Combine(Path.GetDirectoryName(path)!, "builtin.json");

        File.WriteAllText(jsonPath, """
            [{"id":"P01","category":"一步杀","fen":"old","side_to_move":1,"mate_in":1,"solution":"a1e1","difficulty":1}]
            """);
        Assert.AreEqual(1, repo.ImportBuiltin(jsonPath));
        Assert.AreEqual(("old", 1, 1, "a1e1"), repo.GetPuzzle("P01"));

        File.WriteAllText(jsonPath, """
            [{"id":"P01","category":"一步杀","fen":"new","side_to_move":1,"mate_in":1,"solution":"b2b0","difficulty":1},
             {"id":"P02","category":"一步杀","fen":"new2","side_to_move":1,"mate_in":1,"solution":"c2c0","difficulty":1}]
            """);
        Assert.AreEqual(2, repo.ImportBuiltin(jsonPath));
        Assert.AreEqual(("new", 1, 1, "b2b0"), repo.GetPuzzle("P01"));
        Assert.AreEqual(("new2", 1, 1, "c2c0"), repo.GetPuzzle("P02"));
        CollectionAssert.AreEqual(new[] { "P01", "P02" }, repo.ListPuzzles().Select(p => p.Id).ToArray());
    }

    [TestMethod]
    public void ImportBuiltin_SameContent_IsSkipped()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var repo = new PuzzleRepository(db);
        var jsonPath = Path.Combine(Path.GetDirectoryName(path)!, "builtin.json");
        var json = """
            [{"id":"P01","category":"一步杀","fen":"ok","side_to_move":1,"mate_in":1,"solution":"a1e1","difficulty":1}]
            """;
        File.WriteAllText(jsonPath, json);
        Assert.AreEqual(1, repo.ImportBuiltin(jsonPath));
        Assert.AreEqual(0, repo.ImportBuiltin(jsonPath));
    }

    [TestMethod]
    public void Pragma_WalAndForeignKeys_AreOn()
    {
        var db = new Db(NewDbPath());
        Migrations.Migrate(db);
        using var connection = db.Open();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        Assert.AreEqual("wal", cmd.ExecuteScalar() as string);
        cmd.CommandText = "PRAGMA foreign_keys;";
        Assert.AreEqual(1L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [TestMethod]
    public void ForeignKey_RejectsOrphanMove()
    {
        var db = new Db(NewDbPath());
        Migrations.Migrate(db);
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO moves (game_id, ply, from_sq, to_sq) VALUES ('missing', 0, 76, 68);";
        Throws<SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [TestMethod]
    public void AppendMove_Finish_ResumeUnfinished()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var repo = new GameRepository(db);

        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id,
            StartedAtUtc = DateTime.UtcNow,
            AiLevelIndex = 0,
            AiLevelName = "小师弟",
            PlayerSide = Side.Red,
            Moves = [],
            UndoEvents = []
        });

        var move = new MoveRecord(0, Move.Create(9, 4, 8, 4), 0, false, 0, 0);
        repo.AppendMove(id, move);

        var resumed = repo.ResumeUnfinished();
        Assert.IsNotNull(resumed);
        Assert.AreEqual(id, resumed.Id);
        Assert.AreEqual(1, resumed.Moves.Count);
        Assert.AreEqual("e9e8", Notation.ToIccs(resumed.Moves[0].Move));

        repo.Finish(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, EndedAtUtc = DateTime.UtcNow,
            AiLevelIndex = 0, AiLevelName = "小师弟", PlayerSide = Side.Red,
            Result = 1, EndReason = GameEndReason.Checkmate, IsComplete = false,
            Moves = [], UndoEvents = []
        });
        Assert.IsNull(repo.ResumeUnfinished());
    }

    [TestMethod]
    public void AppendMove_Load_PreservesMoverByPlyParity()
    {
        // 回归 C1：曾经用 (Side)(ply % 2) 推导走子方 → 偶数手 None、奇数手 Red，黑方永不出现。
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var repo = new GameRepository(db);

        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 1,
            AiLevelName = "同班同学", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });
        var moves = new[]
        {
            Move.Create(9, 4, 8, 4),
            Move.Create(0, 4, 1, 4),
            Move.Create(8, 4, 7, 4),
            Move.Create(1, 4, 2, 4)
        };
        for (var ply = 0; ply < moves.Length; ply++)
            repo.AppendMove(id, new MoveRecord(ply, moves[ply], 0, false, 0, 0));

        var loaded = repo.Load(id);
        Assert.IsNotNull(loaded);
        CollectionAssert.AreEqual(
            new[] { Side.Red, Side.Black, Side.Red, Side.Black },
            loaded.Moves.Select(m => m.Mover).ToArray(),
            "走子方必须按红先交替；黑方不能变成 None 或 Red");

        var resumed = repo.ResumeUnfinished();
        Assert.IsNotNull(resumed);
        CollectionAssert.AreEqual(
            new[] { Side.Red, Side.Black, Side.Red, Side.Black },
            resumed.Moves.Select(m => m.Mover).ToArray(),
            "断点续局加载的走子方同样必须正确");
    }

    [TestMethod]
    public void Db_BareFileName_IsNormalizedToAbsolutePath()
    {
        // 回归 L-5：DatabasePath 必须是绝对路径，BackupService 的「活动库保护」依赖它做相等比较。
        var name = $"cc-abs-{Guid.NewGuid():N}.db";
        try
        {
            var db = new Db(name);
            Assert.IsTrue(Path.IsPathFullyQualified(db.DatabasePath), $"DatabasePath 应为绝对路径：{db.DatabasePath}");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(name + suffix)) File.Delete(name + suffix);
        }
    }

    [TestMethod]
    public void Settings_IntRoundTrips_UnderTurkishCulture()
    {
        // 回归 L-9：tr-TR 等文化下 int.ToString/TryParse 可能异常或产生不一致的文本。
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            var db = new Db(NewDbPath());
            Migrations.Migrate(db);
            var repo = new SettingsRepository(db);
            repo.SetInt("n", 12345);
            Assert.AreEqual(12345, repo.GetInt("n", -1));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void Delete_RemovesUnfinishedGameAndCascadesMoves()
    {
        // 回归 H3：短局退出删除该局后，首页不能再把它当成「未完成对局」。
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var repo = new GameRepository(db);

        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 0,
            AiLevelName = "小师弟", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });
        repo.AppendMove(id, new MoveRecord(0, Move.Create(9, 4, 8, 4), 0, false, 0, 0));
        Assert.IsNotNull(repo.ResumeUnfinished());

        repo.Delete(id);
        Assert.IsNull(repo.ResumeUnfinished(), "删除后不能再被续局查询捡到");

        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM moves WHERE game_id = $gid;";
        cmd.Parameters.AddWithValue("$gid", id.ToString());
        Assert.AreEqual(0, Convert.ToInt32(cmd.ExecuteScalar()), "外键级联应删除该局的所有着法");
    }

    [TestMethod]
    public void Finish_Load_EndReasonSnakeCase_RoundTrips()
    {
        var db = new Db(NewDbPath());
        Migrations.Migrate(db);
        var repo = new GameRepository(db);
        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 0,
            AiLevelName = "小师弟", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });

        foreach (var reason in new[]
        {
            GameEndReason.LongCheck, GameEndReason.SixtyMoves, GameEndReason.InsufficientMaterial,
            GameEndReason.DrawAgreed, GameEndReason.Checkmate, GameEndReason.Resign
        })
        {
            repo.Finish(new GameRecord
            {
                Id = id, StartedAtUtc = DateTime.UtcNow, EndedAtUtc = DateTime.UtcNow,
                AiLevelIndex = 0, AiLevelName = "小师弟", PlayerSide = Side.Red,
                Result = 1, EndReason = reason, IsComplete = true, Moves = [], UndoEvents = []
            });
            var loaded = repo.Load(id);
            Assert.IsNotNull(loaded);
            Assert.AreEqual(reason, loaded.EndReason, $"终局原因读回失败：{reason}");
        }
    }

    [TestMethod]
    public void Undo_DeletesMovesAndLogsReason()
    {
        var db = new Db(NewDbPath());
        Migrations.Migrate(db);
        var repo = new GameRepository(db);
        var id = Guid.NewGuid();
        repo.Create(new GameRecord
        {
            Id = id, StartedAtUtc = DateTime.UtcNow, AiLevelIndex = 0,
            AiLevelName = "小师弟", PlayerSide = Side.Red, Moves = [], UndoEvents = []
        });
        repo.AppendMove(id, new MoveRecord(0, Move.Create(9, 4, 8, 4), 0, false, 0, 0));
        repo.AppendMove(id, new MoveRecord(1, Move.Create(0, 4, 1, 4), 0, false, 0, 0));
        repo.Undo(id, 0, UndoReason.Oversight, DateTime.UtcNow);

        var resumed = repo.ResumeUnfinished();
        Assert.IsNotNull(resumed);
        Assert.AreEqual(0, resumed.Moves.Count);
        Assert.AreEqual(1, resumed.UndoEvents.Count);
        Assert.AreEqual(UndoReason.Oversight, resumed.UndoEvents[0].Reason);
    }

    [TestMethod]
    public void Backup_VacuumInto_ProducesReadableSnapshot()
    {
        var path = NewDbPath();
        var db = new Db(path);
        Migrations.Migrate(db);
        var backup = new BackupService(db);
        var target = Path.Combine(Path.GetDirectoryName(path)!, "export.db");
        backup.Export(target);

        Assert.IsTrue(File.Exists(target));
        using var snapshot = new SqliteConnection($"Data Source={target}");
        snapshot.Open();
        using var cmd = snapshot.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table';";
        Assert.IsTrue(Convert.ToInt32(cmd.ExecuteScalar()) >= 10);
    }

    [TestMethod]
    public void RestStateStore_RoundTrip()
    {
        var db = new Db(NewDbPath());
        Migrations.Migrate(db);
        var store = new RestStateStore(db);
        var state = store.Load();
        Assert.IsFalse(state.IsResting);
        Assert.IsFalse(state.FirstGameDone);

        state.IsResting = true;
        state.RemainingMs = 300_000;
        state.FirstGameDone = true;
        state.WallAnchorUtc = DateTime.UtcNow;
        store.Save(state);

        var loaded = store.Load();
        Assert.IsTrue(loaded.IsResting);
        Assert.AreEqual(300_000, loaded.RemainingMs);
        Assert.IsTrue(loaded.FirstGameDone);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        Assert.Fail($"期望抛出 {typeof(T).Name}");
    }
}
