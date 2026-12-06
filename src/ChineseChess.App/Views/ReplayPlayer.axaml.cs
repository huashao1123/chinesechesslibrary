using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ChineseChess.App.ViewModels;

namespace ChineseChess.App.Views;

public partial class ReplayPlayer : UserControl
{
    public ReplayPlayer()
    {
        InitializeComponent();
        MoveList.SelectionChanged += OnMoveSelectionChanged;
    }

    /// <summary>进入页面即拿到焦点，键盘快捷键不用先点一下棋盘。</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Focus();
    }

    /// <summary>自动播放 / 跳到某手时，把选中项滚进可视区。</summary>
    private void OnMoveSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (MoveList.SelectedItem is { } item) MoveList.ScrollIntoView(item);
    }

    /// <summary>
    /// 键盘快捷键（UI 规格附录 C）：← / → 上下一步，空格播放 / 暂停。
    /// 只在焦点落在页面本身时处理，按钮和滑块拿到焦点时按键仍归它们自己。
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!ReferenceEquals(e.Source, this) || DataContext is not ReplayViewModel vm) return;

        switch (e.Key)
        {
            case Key.Left: vm.PreviousCommand.Execute(null); break;
            case Key.Right: vm.NextCommand.Execute(null); break;
            case Key.Space: vm.TogglePlayCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }
}
