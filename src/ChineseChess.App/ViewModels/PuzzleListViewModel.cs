using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>闯关列表项：真实 id 与显示文本分开保存，避免从显示字符串反解 id 出错。</summary>
/// <param name="Id">关卡 id。</param>
/// <param name="Display">显示文本。</param>
/// <param name="IsUnlocked">是否已解锁；未解锁项不可点。</param>
public sealed record PuzzleListItem(string Id, string Display, bool IsUnlocked)
{
    /// <summary>未解锁时前置锁标识，与文档「灰色 + 锁图标」一致。</summary>
    public string Label => IsUnlocked ? Display : $"🔒 {Display}";
}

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

            // 组内顺序解锁：同分类内只有第一关和「上一关已通关」的关卡可点，分类之间互不影响。
            var unlocked = PuzzleUnlock.Evaluate(list.Select(p => new PuzzleLockEntry(
                p.Id, p.Category, ParseOrder(p.Id), p.Stars > 0)));

            Lines = list.Select(p =>
            {
                var stars = Math.Clamp(p.Stars, 0, 3);
                var starText = new string('★', stars) + new string('☆', 3 - stars);
                var isUnlocked = unlocked.TryGetValue(p.Id, out var ok) && ok;
                var text = isUnlocked
                    ? $"{p.Category} · {p.Id} · {starText}"
                    : $"{p.Category} · {p.Id} · 未解锁";
                return new PuzzleListItem(p.Id, text, isUnlocked);
            }).ToArray();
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

    /// <summary>从 id 中解析关卡序号（P01 → 1），用于组内排序；解析失败排到最后。</summary>
    private static int ParseOrder(string id)
    {
        var i = 0;
        while (i < id.Length && !char.IsDigit(id[i])) i++;
        var start = i;
        while (i < id.Length && char.IsDigit(id[i])) i++;
        return start < i && int.TryParse(id[start..i], out var n) ? n : int.MaxValue;
    }

    [RelayCommand]
    private void OpenPuzzle(PuzzleListItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Id)) return;
        if (!item.IsUnlocked) return;   // 未解锁的关卡即使被程序触发也不能进
        if (_puzzles.GetPuzzle(item.Id) is { } puzzle)
            _main.ShowPuzzleSolve(item.Id, puzzle);
    }
}
