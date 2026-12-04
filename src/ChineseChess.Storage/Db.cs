using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>SQLite 连接工厂。位置 %LocalAppData%\ChineseChess\chess.db，每次连接设 WAL 等 PRAGMA。</summary>
public sealed class Db
{
    public static string DatabaseDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChineseChess");

    public static string DatabasePath => Path.Combine(DatabaseDirectory, "chess.db");

    private readonly string _connectionString;

    public Db(string? path = null)
    {
        var fullPath = path ?? DatabasePath;
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);   // 允许传入裸文件名
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 3000;
            PRAGMA synchronous = NORMAL;
            """;
        cmd.ExecuteNonQuery();
        return connection;
    }
}
