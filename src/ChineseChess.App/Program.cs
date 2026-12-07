using Avalonia;
using Avalonia.Threading;
using ChineseChess.App.Services;
using TKCode.Arc;

namespace ChineseChess.App;

internal static class Program
{
    // 全局命名 Mutex：保证同时只有一个「象棋小馆」进程。
    // 名称带 Global\ 前缀，跨会话也唯一。
    private const string SingleInstanceMutexName = @"Global\ChineseChess.App.SingleInstance";
    // 第二实例通过它通知第一实例「把我显示出来」。
    private const string ShowWindowEventName = @"Global\ChineseChess.App.ShowWindow";
    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _showWindowEvent;
    private static CancellationTokenSource? _listenerCts;

    [STAThread]
    public static void Main(string[] args)
    {
        if (!AcquireSingleInstance())
        {
            // 已有实例：通知它恢复窗口（最小化 / 托盘 / 被遮挡都适用），然后直接退出。
            SignalExistingInstance();
            return;
        }

        try
        {
            StartShowWindowListener();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            // 启动阶段的致命异常：写日志再退出。否则用户只看到「双击没反应」。
            AppLog.Error(ex, "应用启动失败");
            throw;
        }
        finally
        {
            _listenerCts?.Cancel();
            _listenerCts?.Dispose();
            _listenerCts = null;
            _showWindowEvent?.Dispose();
            _showWindowEvent = null;
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseArc(arc => arc.UseArcControls())
        .LogToTrace();

    /// <summary>
    /// 尝试获取单实例锁。命名 Mutex 被占用说明已有实例；异常时宁可放行也不要让应用起不来。
    /// </summary>
    private static bool AcquireSingleInstance()
    {
        if (!OperatingSystem.IsWindows()) return true;   // 目前只分发 Windows 桌面端
        try
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                // 没拿到就别占着句柄：立刻释放并置空，避免 finally 里 ReleaseMutex 作用在别人的锁上。
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }
            return createdNew;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"单实例 Mutex 创建失败，按非单实例继续：{ex.GetType().Name}: {ex.Message}");
            _singleInstanceMutex = null;
            return true;
        }
    }

    /// <summary>第一实例：开后台线程等「显示窗口」信号，收到后回到 UI 线程恢复窗口。</summary>
    private static void StartShowWindowListener()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            _listenerCts = new CancellationTokenSource();
            var token = _listenerCts.Token;
            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        // WaitOne 不能带取消令牌，用短超时轮询以便退出时能及时结束。
                        if (await Task.Run(() => _showWindowEvent!.WaitOne(500), token).ConfigureAwait(false))
                        {
                            Dispatcher.UIThread.Post(() => App.RestoreWindow());
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException) { break; }
                }
            }, token);
        }
        catch (Exception ex)
        {
            // 事件创建失败不影响主流程，只是「第二实例唤回窗口」失效。
            AppLog.Warn($"唤回窗口事件创建失败：{ex.GetType().Name}: {ex.Message}");
            _showWindowEvent?.Dispose();
            _showWindowEvent = null;
        }
    }

    /// <summary>
    /// 第二实例：打开第一实例创建的命名事件并触发它。
    /// <para>
    /// 用 TryOpenExisting 而不是 new：第一实例可能还没来得及建事件（启动竞态）或根本没建成功，
    /// 这时 new 会在系统里凭空造一个没人监听的事件对象，永远等不到释放。打不开就直接放弃，
    /// 用户再点一次图标即可（此时第一实例通常已经把事件建好）。
    /// </para>
    /// </summary>
    private static void SignalExistingInstance()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var evt))
            {
                AppLog.Warn("唤回窗口：第一实例的事件尚未创建，放弃本次通知");
                return;
            }
            using (evt) evt.Set();
        }
        catch (Exception ex)
        {
            // 通知失败也不启动第二个实例，保持单实例约束。
            AppLog.Warn($"唤回窗口失败：{ex.GetType().Name}: {ex.Message}");
        }
    }
}
