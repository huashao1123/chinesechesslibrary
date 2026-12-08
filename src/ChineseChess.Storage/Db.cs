using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>SQLite 连接工厂。位置 %LocalAppData%\ChineseChess\chess.db，每次连接设 WAL 等 PRAGMA。</summary>
public sealed class Db
{
    public static string DatabaseDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChineseChess");

    /// <summary>默认数据库文件路径（静态）。实例实际路径见 <see cref="DatabasePath"/>。</summary>
    public static string DefaultDatabasePath => Path.Combine(DatabaseDirectory, "chess.db");

    private readonly string _connectionString;

    public Db(string? path = null)
    {
        // 统一成绝对路径：BackupService 用 Path.GetFullPath 做「活动库/备份目录」保护，
        // 若这里保留裸文件名，两边比较会不相等，保护形同虚设。
        var fullPath = Path.GetFullPath(path ?? DefaultDatabasePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);   // 允许传入裸文件名
        DatabasePath = fullPath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            // Private：每个连接独享页缓存。Shared 模式下多连接直接共享同一份页缓存，读写互相加锁，
            // 容易出现 SQLITE_LOCKED/"database table is locked"；WAL 已提供跨连接读写并发，不需要 Shared。
            Cache = SqliteCacheMode.Private,
            Pooling = true
        }.ToString();
    }

    /// <summary>实际打开的数据库文件绝对路径。备份导出时用它防止覆盖活动库。</summary>
    public string DatabasePath { get; }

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
