using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>M1 复盘占位页：一行结果 + 去休息 / 跳过。M2 替换为完整三屏。</summary>
public sealed partial class ReviewPlaceholderViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameRepository _games;

    [ObservableProperty] private string _title;

    public ReviewPlaceholderViewModel(MainViewModel main, GameRecord record, GameRepository games, ContentProvider content)
    {
        _main = main;
        _games = games;
        _title = record.Result switch
        {
            1 => "你赢了",
            2 => "这盘没赢下来",
            3 => "和棋",
            _ => record.EndReason == GameEndReason.Stalemate ? "你没子可走了" : "这盘结束了"
        };
        GameId = record.Id;
    }

    public Guid GameId { get; }

    [RelayCommand] private void GoRest() => _main.EndReview(GameId, false);
    [RelayCommand] private void Skip() => _main.EndReview(GameId, true);
}
