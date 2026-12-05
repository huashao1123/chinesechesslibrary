using Avalonia.Controls;
using Avalonia.Interactivity;
using ChineseChess.Core;

namespace ChineseChess.App.Views;

/// <summary>关窗弹窗的返回结果。null 表示「取消」。</summary>
public sealed record CloseChoiceResult(CloseBehavior Behavior, bool Remember);

public partial class CloseChoiceWindow : Window
{
    public CloseChoiceWindow() => InitializeComponent();

    private bool Remember => RememberBox.IsChecked == true;

    private void OnExit(object? sender, RoutedEventArgs e) => Close(new CloseChoiceResult(CloseBehavior.Exit, Remember));

    private void OnTray(object? sender, RoutedEventArgs e) => Close(new CloseChoiceResult(CloseBehavior.Tray, Remember));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
