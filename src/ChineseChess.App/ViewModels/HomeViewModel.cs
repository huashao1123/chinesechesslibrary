using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S1 首页：继续上次对局 / 选难度开新局 / 三个入口。</summary>
public sealed partial class HomeViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameRepository _games;
    private readonly SettingsRepository _settings;
    private readonly ContentProvider _content;
    private readonly PuzzleRepository _puzzles;

    [ObservableProperty] private bool _hasUnfinished;
    [ObservableProperty] private string _mainTitle = "开始第一局";
    [ObservableProperty] private string _mainSubtitle = "先选个对手";
    [ObservableProperty] private bool _showLevelPicker;
    [ObservableProperty] private bool _dbAvailable = App.DbAvailable;
    [ObservableProperty] private string _puzzleProgress = "";
    /// <summary>一次性提示（如「首局免休息」说明），进入首页时由 MainViewModel 设置。</summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>是否显示提示条（与 Notice 同步刷新绑定）。</summary>
    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    partial void OnNoticeChanged(string value) => OnPropertyChanged(nameof(HasNotice));

    public IReadOnlyList<string> LevelNames => AiLevel.All.Select(l => l.Name).ToArray();
    public IReadOnlyList<string> LevelSubtitles => ["刚学棋，会漏看", "和你差不多", "有点强，要认真想", "很强，输了不丢人"];

    public HomeViewModel(MainViewModel main, GameRepository games, SettingsRepository settings, ContentProvider content, PuzzleRepository puzzles)
    {
        _main = main;
        _games = games;
        _settings = settings;
        _content = content;
        _puzzles = puzzles;

        var unfinished = games.ResumeUnfinished();
        HasUnfinished = unfinished is not null;
        if (unfinished is not null)
        {
            MainTitle = "继续上次对局";
            MainSubtitle = $"{unfinished.AiLevelName} · 第 {unfinished.MoveCount} 手";
        }
        else if (_settings.Get("first_run", "1") == "1")
            MainTitle = "开始第一局";
        else
            MainTitle = "开始新的一局";

        RefreshPuzzleProgress();
    }

    /// <summary>
    /// 重新读取闯关进度。进度来自 puzzle_attempts，解题后回到首页必须重新查询，
    /// 所以每次进入首页（ShowHome）都会调用，而不是只在构造时算一次。
    /// 降级模式下给出可见说明而不是留空。
    /// </summary>
    public void RefreshPuzzleProgress()
    {
        if (!DbAvailable)
        {
            PuzzleProgress = "记录不可用，闯关暂不可用";
            return;
        }
        var puzzleList = _puzzles.ListPuzzles();
        PuzzleProgress = $"{puzzleList.Count(p => p.Stars > 0)} / {puzzleList.Count} 关";
    }

    [RelayCommand]
    private void MainCard()
    {
        if (!DbAvailable) return;
        if (HasUnfinished) { _main.ResumeGame(); return; }
        ShowLevelPicker = !ShowLevelPicker;
    }

    [RelayCommand]
    private void PickLevel(string index)
    {
        if (!DbAvailable) return;
        if (!int.TryParse(index, out var i) || i is < 0 or > 3) return;
        _settings.SetInt("difficulty", i);
        _settings.Set("difficulty_manual_override", "1");
        _settings.Set("first_run", "0");
        _main.StartNewGame(i);
    }

    [RelayCommand] private void MyGames() { if (DbAvailable) _main.ShowMyGames(); }
    [RelayCommand] private void Puzzles() { if (DbAvailable) _main.ShowPuzzles(); }
    [RelayCommand] private void Settings() => _main.ShowSettings();
    [RelayCommand] private void Retry() => _main.ShowHome();
}
