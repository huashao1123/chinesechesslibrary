using Avalonia.Controls;
using Avalonia.Platform;
using ChineseChess.App.Services;
using ChineseChess.Core;

namespace ChineseChess.App;

public partial class MainWindow : Window
{
    private readonly CloseBehaviorService _closeBehavior = new(new Storage.SettingsRepository(App.Db));
    private bool _exiting;
    private bool _dialogOpen;

    public MainWindow() => InitializeComponent();

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (_exiting || App.Exiting)
        {
            // 已决定退出（或托盘菜单退出）：放行，触发 desktop.Exit 里的 Checkpoint。
            base.OnClosing(e);
            return;
        }

        // 先取消这次关闭，等用户选完再决定；不要直接 e.Cancel=true 后什么都不做。
        e.Cancel = true;
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var behavior = _closeBehavior.Get();
            if (behavior == CloseBehavior.Ask)
            {
                // ShowDialog 的 this 参数即设置对话框所有者；Owner 是 protected，不能在外部直接赋值。
                var choice = await new Views.CloseChoiceWindow().ShowDialog<Views.CloseChoiceResult?>(this);
                if (choice is null) return;   // 取消：继续下棋
                behavior = choice.Behavior;
                if (choice.Remember) _closeBehavior.Set(behavior);   // 只记 exit / tray
            }

            if (behavior == CloseBehavior.Exit)
            {
                _exiting = true;
                App.RequestExit();
                return;
            }

            // 最小化到托盘：窗口隐藏但 VM / 计时器继续运行，休息硬锁不绕过。
            // 托盘不可用时宁可取消关闭，也不要让窗口消失后无法恢复。
            if (!App.ShowTray()) return;
            Hide();
            ShowInTaskbar = false;
            // 托盘图标常被 Windows 收进「^」隐藏区；给一次明确提示，并提供「回到窗口」兜底。
            new Views.TrayHintWindow().Show();
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
