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
    // 成长总结（第二期）：趋势 + 能力，全部可绑定。儿童语气：说「赢了几盘」，不写胜率 xx%。
    [ObservableProperty] private bool _hasGrowth;
    [ObservableProperty] private string _growthHeadline = "";
    [ObservableProperty] private string _abilityLine = "";
    /// <summary>趋势条形：每局一条，赢=绿 输=红 和=灰；宽度按该局失误数相对最大值缩放。</summary>
    [ObservableProperty] private IReadOnlyList<TrendBar> _trendBars = [];
    /// <summary>能力条形：最常犯的错 Top3。</summary>
    [ObservableProperty] private IReadOnlyList<AbilityBar> _abilityBars = [];
    [ObservableProperty] private string _undoLine = "";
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

    /// <summary>
    /// 成长总结 6 维度：趋势（胜负 / 失误数 / 时长）+ 能力（最常犯的错 / 悔棋原因 / 复盘修正率）。
    /// 与筛选、分页无关，只在进页面时算一次。累计 ≥10 局才显示，与产品方案 §5.6.3 一致。
    /// </summary>
    private void LoadSummary()
    {
        try
        {
            var growth = _games.Growth(10);
            var recent = _games.ListGames(0, 10);
            if (recent.Count < 10)
            {
                HasGrowth = false;
                Summary = "";
                return;
            }

            HasGrowth = true;
            Summary = $"最近 10 盘：赢 {growth.Wins} 输 {growth.Losses} 和 {growth.Draws}。";
            GrowthHeadline = growth.Wins >= growth.Losses
                ? $"最近下了 10 盘，赢了 {growth.Wins} 盘，真棒"
                : $"最近下了 10 盘，赢了 {growth.Wins} 盘，再练练就更稳了";

            // 趋势：按时间正序（旧 → 新），和「最近 10 盘」的直觉一致。
            var ordered = growth.Trend.OrderBy(t => t.Index).ToArray();
            var maxBlunders = ordered.Length == 0 ? 0 : Math.Max(1, ordered.Max(t => t.Blunders));
            TrendBars = ordered.Select(t => new TrendBar(
                t.Index, t.Result, t.Blunders,
                $"{ResultText(t.Result)} · {t.Blunders} 次失误 · {DurationText(t.Seconds)}",
                TrendBar.HeightOf(t.Blunders, maxBlunders))).ToArray();

            // 能力：最常犯的错 Top3。
            var top = growth.TopErrors.Take(3).ToArray();
            var maxCount = top.Length == 0 ? 1 : Math.Max(1, top.Max(e => e.Count));
            AbilityBars = top.Select(e => new AbilityBar(ErrorLabel(e.ErrorType), e.Count, AbilityBar.WidthOf(e.Count, maxCount))).ToArray();
            AbilityLine = top.Length == 0
                ? "复盘没发现明显的失误"
                : $"你最常犯的错是「{ErrorLabel(top[0].ErrorType)}」（{top[0].Count} 次）";

            UndoLine = growth.UndoReasons.Count == 0
                ? "这 10 盘没有悔棋"
                : "悔棋原因：" + string.Join("、", growth.UndoReasons.Select(u => $"{UndoLabel(u.Reason)} {u.Count} 次"));

            if (growth.TotalPoints > 0)
                AbilityLine += $"。复盘里改对了 {growth.CorrectedPercent}%";
        }
        catch (Exception ex)
        {
            // 成长总结是锦上添花，读不出来不能影响棋谱列表。
            AppLog.Error(ex, "成长总结读取失败");
            HasGrowth = false;
            Summary = "";
            TrendBars = [];
            AbilityBars = [];
        }
    }

    private static string ErrorLabel(string type) => type switch
    {
        "HangPiece" => "子被吃了",
        "MissMate" => "没看到他要将军",
        "MissCapture" => "该吃没吃",
        _ => "走亏了"
    };

    private static string UndoLabel(string reason) => reason switch
    {
        "oversight" => "看漏了",
        "miscalc" => "算错了",
        "misclick" => "点错了",
        _ => reason
    };

    private static string DurationText(int seconds)
    {
        if (seconds <= 0) return "用时不详";
        return seconds >= 3600 ? $"{seconds / 3600} 小时 {seconds % 3600 / 60} 分" : $"{seconds / 60} 分 {seconds % 60} 秒";
    }

    private void UpdateHint()
    {
        if (HasError || TotalCount > 0) { Hint = ""; return; }
        Hint = FilterIndex is 1 or 2 or 3 ? "这个筛选下还没有棋谱。" : "还没有棋谱。下一盘，这里就有记录了。";
    }

    /// <summary>成长总结趋势条的一格。Result：1 赢 2 输 3 和 0 没下完。</summary>
    public sealed record TrendBar(int Index, int Result, int Blunders, string Label, double BarHeight)
    {
        /// <summary>条形下方的小序号（旧 → 新：1–10）。</summary>
        public string IndexText => (Index + 1).ToString();
        /// <summary>6–36 px：0 次失误也给 6px 底座，否则看不出这一盘存在。</summary>
        public static double HeightOf(int blunders, int max) => max <= 0 ? 6 : 6 + 30.0 * blunders / max;
    }
    /// <summary>能力条的一格：错误类型 + 次数 + 相对宽度（0–100）。</summary>
    public sealed record AbilityBar(string Label, int Count, double BarWidth)
    {
        public string CountText => $"{Count} 次";
        public static double WidthOf(int count, int max, double full = 220) => max <= 0 ? 0 : Math.Max(8, full * count / max);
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
