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
