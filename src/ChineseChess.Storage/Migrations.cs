using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>数据库迁移：只加表/加列，不删列不改类型。PRAGMA user_version 0→1→2→3。</summary>
public static class Migrations
{
    public static void Migrate(Db db)
    {
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();

        var version = 0;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "PRAGMA user_version;";
            version = Convert.ToInt32(cmd.ExecuteScalar());
        }

        if (version < 1)
        {
            Execute(tx, connection, SchemaV1);
            version = 1;
        }
        if (version < 2)
        {
            Execute(tx, connection, """
                ALTER TABLE moves ADD COLUMN eval_before_cp INTEGER;
                ALTER TABLE moves ADD COLUMN eval_after_cp INTEGER;
                CREATE TABLE IF NOT EXISTS app_sessions (
                    id           TEXT PRIMARY KEY,
                    started_at   TEXT NOT NULL,
                    ended_at     TEXT,
                    app_version  TEXT
                );
                PRAGMA user_version = 2;
                """);
        }
        if (version < 3)
        {
            Execute(tx, connection, """
                CREATE TABLE IF NOT EXISTS app_meta (
                    key   TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                ALTER TABLE puzzles ADD COLUMN is_retired INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE puzzles ADD COLUMN content_version TEXT;
                PRAGMA user_version = 3;
                """);
        }

        tx.Commit();
    }

    private static void Execute(SqliteTransaction tx, SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private const string SchemaV1 = """
        CREATE TABLE IF NOT EXISTS games (
            id             TEXT    PRIMARY KEY,
            started_at     TEXT    NOT NULL,
            ended_at       TEXT,
            ai_level       INTEGER NOT NULL,
            player_side    INTEGER NOT NULL,
            result         INTEGER NOT NULL DEFAULT 0,
            end_reason     TEXT,
            move_count     INTEGER NOT NULL DEFAULT 0,
            undo_count     INTEGER NOT NULL DEFAULT 0,
            blunder_count  INTEGER,
            fixed_count    INTEGER,
            review_skipped INTEGER NOT NULL DEFAULT 0,
            is_complete    INTEGER NOT NULL DEFAULT 0,
            final_fen      TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_games_started ON games(started_at DESC);
        CREATE INDEX IF NOT EXISTS idx_games_unfinished ON games(result) WHERE result = 0;

        CREATE TABLE IF NOT EXISTS moves (
            game_id    TEXT    NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            ply        INTEGER NOT NULL,
            from_sq    INTEGER NOT NULL,
            to_sq      INTEGER NOT NULL,
            captured   TEXT,
            is_check   INTEGER NOT NULL DEFAULT 0,
            eval_cp    INTEGER,
            PRIMARY KEY (game_id, ply)
        );

        CREATE TABLE IF NOT EXISTS review_points (
            game_id    TEXT    NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            idx        INTEGER NOT NULL,
            ply        INTEGER NOT NULL,
            error_type TEXT    NOT NULL,
            loss_cp    INTEGER NOT NULL,
            played_move TEXT   NOT NULL,
            best_move  TEXT    NOT NULL,
            fixed      INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (game_id, idx)
        );

        CREATE TABLE IF NOT EXISTS undo_events (
            id      INTEGER PRIMARY KEY AUTOINCREMENT,
            game_id TEXT    NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            ply     INTEGER NOT NULL,
            reason  TEXT    NOT NULL,
            at      TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_undo_reason ON undo_events(reason);

        CREATE TABLE IF NOT EXISTS puzzles (
            id             TEXT    PRIMARY KEY,
            category       TEXT    NOT NULL,
            fen            TEXT    NOT NULL,
            side_to_move   INTEGER NOT NULL,
            mate_in        INTEGER NOT NULL,
            solution       TEXT    NOT NULL,
            difficulty     INTEGER NOT NULL,
            verified_at    TEXT,
            verified_engine TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_puzzles_category ON puzzles(category, difficulty);

        CREATE TABLE IF NOT EXISTS puzzle_attempts (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            puzzle_id  TEXT    NOT NULL REFERENCES puzzles(id),
            started_at TEXT    NOT NULL,
            solved     INTEGER NOT NULL,
            stars      INTEGER,
            moves_used INTEGER,
            duration_ms INTEGER
        );

        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS rest_state (
            id              INTEGER PRIMARY KEY CHECK (id = 1),
            total_seconds   INTEGER NOT NULL,
            remaining_ms    INTEGER NOT NULL,
            is_resting      INTEGER NOT NULL DEFAULT 0,
            monotonic_anchor INTEGER NOT NULL DEFAULT 0,
            wall_anchor      TEXT,
            first_game_done  INTEGER NOT NULL DEFAULT 0
        );

        PRAGMA user_version = 1;
        """;
}
