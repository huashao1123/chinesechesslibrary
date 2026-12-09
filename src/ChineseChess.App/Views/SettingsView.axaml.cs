using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ChineseChess.App.ViewModels;

namespace ChineseChess.App.Views;

/// <summary>
/// 设置页：休息时长按钮需要「长按 3 秒」才触发（防孩子误改），短按无反应。
/// 长按到点后只执行命令打开确认弹窗，真正写库由确认按钮完成。
/// </summary>
public partial class SettingsView : UserControl
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromSeconds(3);

    private readonly DispatcherTimer _holdTimer = new() { Interval = HoldDuration };
    private Control? _holdTarget;

    public SettingsView()
    {
        InitializeComponent();
        _holdTimer.Tick += OnHoldElapsed;
        Rest5Button.AddHandler(PointerPressedEvent, OnRestButtonPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Rest5Button.AddHandler(PointerReleasedEvent, OnRestButtonReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Rest10Button.AddHandler(PointerPressedEvent, OnRestButtonPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Rest10Button.AddHandler(PointerReleasedEvent, OnRestButtonReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Rest15Button.AddHandler(PointerPressedEvent, OnRestButtonPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Rest15Button.AddHandler(PointerReleasedEvent, OnRestButtonReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnRestButtonPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control target) return;
        _holdTarget = target;
        _holdTimer.Stop();
        _holdTimer.Start();
        // 吞掉点击：普通 Button 的短按不应立刻执行命令。
        e.Handled = true;
    }

    private void OnRestButtonReleased(object? sender, PointerReleasedEventArgs e)
    {
        _holdTimer.Stop();
        _holdTarget = null;
        e.Handled = true;
    }

    private void OnHoldElapsed(object? sender, EventArgs e)
    {
        _holdTimer.Stop();
        var target = _holdTarget;
        _holdTarget = null;
        if (target is null) return;

        var minutes = target.Tag?.ToString();
        if (DataContext is SettingsViewModel vm && vm.RequestRestDurationCommand.CanExecute(minutes))
            vm.RequestRestDurationCommand.Execute(minutes);
    }
}
