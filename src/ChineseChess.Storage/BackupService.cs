using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>备份与导出：VACUUM INTO 生成单文件快照；启动保留最近 3 份。</summary>
public sealed class BackupService
{
    private readonly Db _db;

    public BackupService(Db db) => _db = db;

    public string BackupDirectory => Path.Combine(Db.DatabaseDirectory, "backups");

    /// <summary>导出快照到指定路径（设置页「导出数据」）。</summary>
    public void Export(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) throw new ArgumentException("导出路径不能为空", nameof(targetPath));
        // VACUUM INTO 不支持 SQL 参数绑定；先把路径规范化为绝对路径，再严格转义单引号。
        // 绝对路径 + 单引号翻倍可阻断注入，同时保证写入位置可预期。
        var fullPath = Path.GetFullPath(targetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        if (File.Exists(fullPath)) File.Delete(fullPath);   // VACUUM INTO 要求目标不存在
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"VACUUM INTO '{Escape(fullPath)}';";
        cmd.ExecuteNonQuery();
    }

    /// <summary>启动自动备份：chess-YYYYMMDD-HHmm.db，保留最近 3 份。</summary>
    public string? AutoBackup()
    {
        Directory.CreateDirectory(BackupDirectory);
        var name = $"chess-{DateTime.Now:yyyyMMdd-HHmm}.db";
        var path = Path.Combine(BackupDirectory, name);
        if (File.Exists(path)) return path;
        Export(path);

        var old = Directory.GetFiles(BackupDirectory, "chess-*.db")
            .OrderByDescending(f => f)
            .Skip(3);
        foreach (var file in old)
        {
            try { File.Delete(file); } catch (IOException) { /* 备份清理失败不影响主流程 */ }
        }
        return path;
    }

    private static string Escape(string path) => path.Replace("'", "''");
}
