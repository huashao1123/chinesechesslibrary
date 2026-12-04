using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S5 我的棋谱：列表 + ≥10 局成长总结 + 点行进通用回放。</summary>
public sealed partial class MyGamesViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameRepository _games;
    private List<GameRecord> _records = [];

    [ObservableProperty] private IReadOnlyList<GameLine> _gameLines = [];
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _hint = "";

    public MyGamesViewModel(MainViewModel main, GameRepository games, ContentProvider content)
    {
        _main = main;
        _games = games;
        Refresh();
    }

    private void Refresh()
    {
        _records = _games.ListGames(0, 100).ToList();
        GameLines = _records.Select((r, i) => new GameLine(i, $"{r.StartedAtUtc:MM月dd日 HH:mm} | {(r.Result == 1 ? "赢" : r.Result == 2 ? "输" : "和")} | {r.AiLevelName} | {r.MoveCount} 手 | 悔 {r.UndoCount} 次")).ToArray();
        if (_records.Count >= 10)
        {
            var recent = _records.Take(10).ToArray();
            Summary = $"最近 10 盘：赢 {recent.Count(g => g.Result == 1)} 输 {recent.Count(g => g.Result == 2)} 和 {recent.Count(g => g.Result == 3)}。";
        }
        if (_records.Count == 0) Hint = "还没有棋谱。下一盘，这里就有记录了。";
    }

    [RelayCommand] private void Back() => _main.ShowHome();

    public sealed record GameLine(int Index, string Text);

    [RelayCommand]
    private void OpenGame(int index)
    {
        if (index < 0 || index >= _records.Count) return;
        var full = _games.Load(_records[index].Id);
        if (full is not null) _main.ShowReplay(full);
    }
}
