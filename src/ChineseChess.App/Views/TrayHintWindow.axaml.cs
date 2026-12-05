using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace ChineseChess.App.Views;

/// <summary>缩小到托盘后的一次性提示：告诉孩子去哪里找图标，并提供直接回来的按钮。</summary>
public partial class TrayHintWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(8) };

    public TrayHintWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => { _timer.Stop(); Close(); };
        _timer.Start();
    }

    private void OnDismiss(object? sender, RoutedEventArgs e) => Close();

    private void OnRestore(object? sender, RoutedEventArgs e)
    {
        _timer.Stop();
        Close();
        App.RestoreWindow();
    }
}
