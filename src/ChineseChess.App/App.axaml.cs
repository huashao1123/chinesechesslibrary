using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ChineseChess.App.Services;
using ChineseChess.App.ViewModels;
using ChineseChess.App.Views;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App;

public partial class App : Application
{
    public static Db Db { get; private set; } = null!;
    public static ContentProvider Content { get; private set; } = null!;
    public static MainViewModel Main { get; private set; } = null!;
    public static bool DbAvailable { get; private set; }
    public static RestGuard RestGuard { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // 数据库启动：迁移 + 自动备份；失败时全局 DbAvailable=false（禁开新局，防绕过硬锁）。
        try
        {
            Db = new Db();
            Migrations.Migrate(Db);
            new BackupService(Db).AutoBackup();
            Content = new ContentProvider();   // 首启复制 content 与 puzzles 到 LocalAppData
            new PuzzleRepository(Db).ImportBuiltin(Path.Combine(Db.DatabaseDirectory, "puzzles", "builtin.json"));
            DbAvailable = true;
        }
        catch
        {
            DbAvailable = false;
            // 降级到临时库后必须跑迁移，否则后续仓储查询 settings/rest_state 会报 no such table。
            Db = new Db(Path.Combine(Path.GetTempPath(), "chinesechess-memory.db"));
            try { Migrations.Migrate(Db); }
            catch { /* 临时库也不可用时只能让上层按 DbAvailable=false 处理 */ }
        }

        Content ??= new ContentProvider();
        var settings = new SettingsRepository(Db);
        var restStore = new RestStateStore(Db);
        RestGuard = new RestGuard(new SystemClock(), restStore);
        RestGuard.ResumeOnStartup();

        var main = new MainViewModel(Db, settings, Content, RestGuard);
        Main = main;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { DataContext = main };
            desktop.MainWindow = window;

            // 休息未结束：不渲染首页，直接进 S4。
            if (RestGuard.IsResting) main.ShowRest();
            else main.ShowHome();

            desktop.Exit += (_, _) =>
            {
                RestGuard.Checkpoint();
                main.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
