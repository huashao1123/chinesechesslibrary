namespace ChineseChess.App.Services;

/// <summary>
/// 轻量文件日志：%LocalAppData%\ChineseChess\app.log，单文件 1 MB、保留 2 份滚动。
/// <para>
/// 只用于诊断（启动失败、未处理异常、托盘问题、落库失败），不引入 Serilog/NLog 等第三方依赖。
/// 写日志本身绝不能抛异常：任何 IO 失败都静默吞掉，日志不能反过来拖垮主流程。
/// </para>
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 1024 * 1024;      // 1 MB
    private const int KeepFiles = 2;
    private static readonly object Gate = new();

    private static string LogDirectory
    {
        get
        {
            try { return Storage.Db.DatabaseDirectory; }
            catch { return Path.GetTempPath(); }
        }
    }

    public static string LogPath => Path.Combine(LogDirectory, "app.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message) => Write("ERROR", message);
    public static void Error(Exception ex, string? context = null)
        => Write("ERROR", $"{(string.IsNullOrEmpty(context) ? "" : context + "：")}{ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var dir = LogDirectory;
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "app.log");
                RollIfNeeded(path);
                File.AppendAllText(path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不影响主流程（磁盘满 / 无权限 / 目录不可用）。
        }
    }

    /// <summary>超过 MaxBytes 就滚动：app.log → app.1.log → app.2.log，最旧的丢弃。</summary>
    private static void RollIfNeeded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < MaxBytes) return;

        for (var i = KeepFiles - 1; i >= 1; i--)
        {
            var src = Path.Combine(Path.GetDirectoryName(path)!, $"app.{i}.log");
            var dst = Path.Combine(Path.GetDirectoryName(path)!, $"app.{i + 1}.log");
            if (File.Exists(src))
            {
                if (i + 1 > KeepFiles) File.Delete(src);
                else File.Move(src, dst, overwrite: true);
            }
        }
        File.Move(path, Path.Combine(Path.GetDirectoryName(path)!, "app.1.log"), overwrite: true);
    }
}
