using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>闯关列表项：真实 id 与显示文本分开保存，避免从显示字符串反解 id 出错。</summary>
public sealed record PuzzleListItem(string Id, string Display);

/// <summary>S6 杀法闯关：关卡列表（按 6 分类分组、组内顺序解锁）。</summary>
public sealed partial class PuzzleListViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly PuzzleRepository _puzzles;

    [ObservableProperty] private IReadOnlyList<PuzzleListItem> _lines = [];
    [ObservableProperty] private string _progress = "";

    public PuzzleListViewModel(MainViewModel main, ContentProvider content, PuzzleRepository puzzles)
    {
        _main = main;
        _puzzles = puzzles;
        Refresh();
    }

    private void Refresh()
    {
        try
        {
            var list = _puzzles.ListPuzzles();
            Lines = list.Select(p => new PuzzleListItem(
            p.Id,
                $"{p.Category} · {p.Id} · {new string('★', Math.Clamp(p.Stars, 0, 3))}{new string('☆', 3 - Math.Clamp(p.Stars, 0, 3))}")).ToArray();
            Progress = $"{list.Count(p => p.Stars > 0)} / {list.Count} 关";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "关卡列表读取失败");
            Lines = [];
            Progress = "题库读不出来，稍后再试";
        }
    }

    [RelayCommand] private void Back() => _main.ShowHome();

    [RelayCommand]
    private void OpenPuzzle(PuzzleListItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Id)) return;
        if (_puzzles.GetPuzzle(item.Id) is { } puzzle)
            _main.ShowPuzzleSolve(item.Id, puzzle);
    }
}
