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

    /// <summary>
    /// 仅供测试：临时覆盖 <see cref="DbAvailable"/>，返回一个把值恢复原状的句柄。
    /// <para>
    /// 这个标志只在应用启动时赋值，而 <c>StartNewGame</c> / <c>ResumeGame</c> 以它为守卫。
    /// 测试宿主不经过应用启动，默认是 false，会导致所有「开新局」路径无法被测到。
    /// 静态状态会跨测试残留，所以必须在 using 结束时恢复。
    /// </para>
    /// </summary>
    internal static IDisposable OverrideDbAvailableForTest(bool value)
    {
        var original = DbAvailable;
        DbAvailable = value;
        return new Restore(() => DbAvailable = original);
    }

    private sealed class Restore(Action action) : IDisposable
    {
        private Action? _action = action;
        public void Dispose() { _action?.Invoke(); _action = null; }
    }
    public static RestGuard RestGuard { get; private set; } = null!;
    public static CloseBehaviorService CloseBehavior { get; private set; } = null!;
    /// <summary>浅色 / 深色 / 跟随系统主题服务（基于 Arc 主题机制，不自建资源字典）。</summary>
    public static ThemeService Theme { get; private set; } = null!;

    /// <summary>托盘图标；仅在桌面生命周期里创建。窗口隐藏到托盘后才可见。</summary>
    private static Avalonia.Controls.TrayIcon? Tray { get; set; }

    /// <summary>已决定退出：关窗确认弹窗与托盘退出都置位，避免 Shutdown 时重复询问。</summary>
    public static bool Exiting { get; private set; }

    /// <summary>统一退出入口：必须走 Shutdown，才能触发 desktop.Exit 里的 Checkpoint / Dispose。</summary>
    public static void RequestExit()
    {
        if (Exiting) return;
        Exiting = true;
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    /// <summary>
    /// 恢复并显示主窗口：无论它是最小化、隐藏到托盘，还是被其他窗口遮挡。
    /// 托盘菜单与第二实例唤回都走这里，保证行为一致。
    /// </summary>
    public static void RestoreWindow()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        if (desktop.MainWindow is not { } window) return;
        if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
            window.WindowState = Avalonia.Controls.WindowState.Normal;
        window.Show();
        window.ShowInTaskbar = true;
        window.Activate();
        if (Tray is not null) Tray.IsVisible = false;
    }

    /// <summary>窗口隐藏到托盘时显示托盘图标。</summary>
    public static bool ShowTray()
    {
        LogTray("ShowTray called");
        if (Tray is null)
        {
            LogTray("FAILED: tray icon was never created");
            return false;
        }
        try
        {
            Tray.IsVisible = true;
            LogTray("OK: tray icon set visible");
            return true;
        }
        catch (Exception ex)
        {
            LogTray($"FAILED: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>托盘问题的诊断日志：写文件而不是弹窗，避免打扰孩子；排查时可拿来定位。</summary>
    internal static void LogTray(string message)
    {
        try
        {
            AppLog.Info($"[tray] {message}");
        }
        catch { /* 日志失败不影响主流程 */ }
    }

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
        catch (Exception ex)
        {
            DbAvailable = false;
            AppLog.Error(ex, "主数据库启动失败，已降级到临时库");
            // 降级到临时库后必须跑迁移，否则后续仓储查询 settings/rest_state 会报 no such table。
            Db = new Db(Path.Combine(Path.GetTempPath(), "chinesechess-memory.db"));
            try { Migrations.Migrate(Db); }
            catch (Exception ex2) { AppLog.Error(ex2, "临时库也不可用，只能按 DbAvailable=false 处理"); }
        }

        Content ??= new ContentProvider();
        var settings = new SettingsRepository(Db);
        CloseBehavior = new CloseBehaviorService(settings);
        Theme = new ThemeService(settings);
        Theme.ApplyStartup();
        var restStore = new RestStateStore(Db);
        RestGuard = new RestGuard(new SystemClock(), restStore);
        RestGuard.ResumeOnStartup();

        MainViewModel main;
        try
        {
            main = new MainViewModel(Db, settings, Content, RestGuard);
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "主界面初始化失败");
            // 连主 VM 都建不出来：退到临时库再试一次，保证窗口能起来而不是静默退出。
            DbAvailable = false;
            Db = new Db(Path.Combine(Path.GetTempPath(), "chinesechess-memory.db"));
            try { Migrations.Migrate(Db); }
            catch (Exception ex2) { AppLog.Error(ex2, "回退临时库迁移失败"); }
            settings = new SettingsRepository(Db);
            Content ??= new ContentProvider();
            RestGuard = new RestGuard(new SystemClock(), new RestStateStore(Db));
            main = new MainViewModel(Db, settings, Content, RestGuard);
        }

        // 未处理异常兜底：写日志而不是静默消失，便于排查「点了没反应 / 突然退出」。
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "unknown"), "AppDomain 未处理异常");
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            AppLog.Error(e.Exception, "UI 线程未处理异常");
            e.Handled = true;   // 记录但不让单个页面的异常把整个应用带走
        };
        Main = main;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 托盘图标在 App.axaml 的 TrayIcon.Icons 里声明；DataContext 提供它的菜单命令。
            DataContext = new TrayActions();
            var window = new MainWindow { DataContext = main };
            desktop.MainWindow = window;
            Tray = Avalonia.Controls.TrayIcon.GetIcons(this)?
                .OfType<Avalonia.Controls.TrayIcon>().FirstOrDefault();
            LogTray(Tray is null ? "FAILED: XAML tray icon not found" : "OK: XAML tray icon found");

            try
            {
                // 先 Tick 一次：若剩余时间已归零（异常写盘等），IsResting 会被清掉，避免闪一下休息页。
                var remaining = RestGuard.Tick();
                if (remaining > 0) main.ShowRest();
                else main.ShowHome();
            }
            catch (Exception ex)
            {
                AppLog.Error(ex, "首屏加载失败");
            }
            desktop.Exit += (_, _) =>
            {
                RestGuard.Checkpoint();
                main.PersistSession();   // 刷新最后活动时间，保证秒开重启能续上累计
                main.Dispose();
                Tray?.Dispose();
                Tray = null;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

}

/// <summary>托盘图标的菜单命令；只挂在 Application.DataContext 上，不干扰各页 ViewModel。</summary>
public sealed class TrayActions
{
    public System.Windows.Input.ICommand RestoreWindowCommand { get; } =
        new CommunityToolkit.Mvvm.Input.RelayCommand(App.RestoreWindow);

    public System.Windows.Input.ICommand ExitCommand { get; } =
        new CommunityToolkit.Mvvm.Input.RelayCommand(App.RequestExit);
}
