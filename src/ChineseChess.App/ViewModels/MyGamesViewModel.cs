using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S5 我的棋谱：列表 + ≥10 局成长总结 + 点行进通用回放。支持按结果筛选与分页。</summary>
public sealed partial class MyGamesViewModel : ViewModelBase
{
    /// <summary>每页条数：一屏刚好放得下，不用在列表里再滚一次。</summary>
    private const int PageSize = 10;

    private readonly MainViewModel _main;
    private readonly GameRepository _games;
    /// <summary>当前页的棋谱；<see cref="GameLine.Index"/> 是这里面的下标。</summary>
    private List<GameRecord> _records = [];

    [ObservableProperty] private IReadOnlyList<GameLine> _gameLines = [];
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _hint = "";
    /// <summary>绑定 IsVisible 必须是 bool，不能把 int（字符串长度）直接绑上去。</summary>
    public bool HasSummary => !string.IsNullOrEmpty(Summary);
    public bool HasHint => !string.IsNullOrEmpty(Hint);
    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasSummary));
    partial void OnHintChanged(string value) => OnPropertyChanged(nameof(HasHint));
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private bool _hasError;
    /// <summary>筛选档位：0=全部 1=赢 2=输 3=和。</summary>
    [ObservableProperty] private int _filterIndex;
    [ObservableProperty] private int _pageIndex;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private bool _hasPreviousPage;
    [ObservableProperty] private bool _hasNextPage;
    [ObservableProperty] private string _pageText = "";

    public MyGamesViewModel(MainViewModel main, GameRepository games, ContentProvider content)
    {
        _main = main;
        _games = games;
        Refresh(loadSummary: true);
    }

    /// <summary>筛选档位 → games.result；0 档与越界值都表示不筛选。</summary>
    private static int? ResultFilter(int filterIndex) => filterIndex switch
    {
        1 => 1,
        2 => 2,
        3 => 3,
        _ => null
    };

    private void Refresh(bool loadSummary = false)
    {
        try
        {
            if (loadSummary) LoadSummary();

            var result = ResultFilter(FilterIndex);
            TotalCount = _games.CountGames(result);
            var pageCount = Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
            PageIndex = Math.Clamp(PageIndex, 0, pageCount - 1);

            _records = _games.ListGames(PageIndex, PageSize, result).ToList();
            GameLines = _records.Select((r, i) => new GameLine(i, Format(r))).ToArray();

            HasPreviousPage = PageIndex > 0;
            HasNextPage = PageIndex < pageCount - 1;
            PageText = $"第 {PageIndex + 1} / {pageCount} 页 · 共 {TotalCount} 盘";
            HasError = false;
            ErrorText = "";
        }
        catch (Exception)
        {
            // 本地记录读不出来时给一句人话，不让页面空着或崩掉。
            _records = [];
            GameLines = [];
            TotalCount = 0;
            HasPreviousPage = false;
            HasNextPage = false;
            PageText = "";
            HasError = true;
            ErrorText = "棋谱读不出来，关掉再打开试试。";
        }

        UpdateHint();
    }

    /// <summary>最近 10 盘的成长总结；与筛选、分页无关，只在进页面时算一次。</summary>
    private void LoadSummary()
    {
        var recent = _games.ListGames(0, 10);
        if (recent.Count >= 10)
            Summary = $"最近 10 盘：赢 {recent.Count(g => g.Result == 1)} 输 {recent.Count(g => g.Result == 2)} 和 {recent.Count(g => g.Result == 3)}。";
    }

    private void UpdateHint()
    {
        if (HasError || TotalCount > 0) { Hint = ""; return; }
        Hint = FilterIndex is 1 or 2 or 3 ? "这个筛选下还没有棋谱。" : "还没有棋谱。下一盘，这里就有记录了。";
    }

    /// <summary>一行摘要。result=0 是没下完的对局，原实现会把它显示成「和」。</summary>
    private static string Format(GameRecord r) =>
        $"{r.StartedAtUtc.ToLocalTime():MM月dd日 HH:mm} · {ResultText(r.Result)} · {r.AiLevelName} · {r.MoveCount} 手 · 悔 {r.UndoCount} 次";

    private static string ResultText(int result) => result switch
    {
        1 => "赢",
        2 => "输",
        3 => "和",
        _ => "没下完"
    };

    partial void OnFilterIndexChanged(int value)
    {
        PageIndex = 0;   // 换筛选回到第一页，否则会停在筛选后不存在的页码上
        Refresh();
    }

    [RelayCommand] private void Back() => _main.ShowHome();

    [RelayCommand]
    private void PreviousPage()
    {
        if (PageIndex <= 0) return;
        PageIndex--;
        Refresh();
    }

    [RelayCommand]
    private void NextPage()
    {
        if (!HasNextPage) return;
        PageIndex++;
        Refresh();
    }

    public sealed record GameLine(int Index, string Text);

    [RelayCommand]
    private void OpenGame(int index)
    {
        if (index < 0 || index >= _records.Count) return;

        GameRecord? full;
        try { full = _games.Load(_records[index].Id); }
        catch (Exception) { full = null; }

        if (full is null)
        {
            // 原来这里直接 return，点不动也没任何提示。
            HasError = true;
            ErrorText = "这盘棋谱读不出来，换一盘试试。";
            return;
        }

        HasError = false;
        ErrorText = "";
        _main.ShowReplay(full);
    }
}
