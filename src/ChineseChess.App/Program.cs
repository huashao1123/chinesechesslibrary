using Avalonia;
using Avalonia.Threading;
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
            return createdNew;
        }
        catch (Exception)
        {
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
        catch (Exception)
        {
            // 事件创建失败不影响主流程，只是「第二实例唤回窗口」失效。
            _showWindowEvent?.Dispose();
            _showWindowEvent = null;
        }
    }

    /// <summary>第二实例：打开第一实例创建的命名事件并触发它。</summary>
    private static void SignalExistingInstance()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var evt = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            evt.Set();
        }
        catch (Exception)
        {
            // 通知失败也不启动第二个实例，保持单实例约束。
        }
    }
}
