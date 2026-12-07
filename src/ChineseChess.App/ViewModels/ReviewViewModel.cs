using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.App.Views;
using ChineseChess.Core;
using ChineseChess.Core.Analysis;
using ChineseChess.Storage;
using System.Text.Json;

namespace ChineseChess.App.ViewModels;

/// <summary>复盘第一屏的失误列表项：索引用于点选，显示文本单独存。</summary>
public sealed record ReviewPointItem(int Index, string Display);

/// <summary>S3 复盘三屏：看哪里 → 为什么 → 重下一次。覆盖在 S2 上，不跳页。</summary>
public sealed partial class ReviewViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameRepository _games;
    private readonly ContentProvider _content;
    private readonly Guid _gameId;
    private readonly CancellationTokenSource _analysisCts = new();
    private ReviewReport _report = new([]);
    private bool _disposed;

    // 第三屏重下时用的可交互工作棋盘（从 KeyPoint.BeforeFen 还原）。
    private Board _retryBoard = new();
    private Side _retryMover = Side.Red;
    private int _retrySelected = -1;
    private int[] _retryLegalTargets = [];
    // 走错后先把这一手画在棋盘上给即时反馈，稍后自动摆回关键点的起始局面让玩家重试。
    private readonly DispatcherTimer _resetTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    [ObservableProperty] private int _screen = 1;
    [ObservableProperty] private string _title = "正在看这盘棋…";
    [ObservableProperty] private IReadOnlyList<ReviewPointItem> _pointLines = [];
    [ObservableProperty] private string _tipTitle = "";
    [ObservableProperty] private string _tipBody = "";
    [ObservableProperty] private string _tipNext = "";
    [ObservableProperty] private string _retryHint = "";
    [ObservableProperty] private int _retryCount;
    [ObservableProperty] private BoardRenderState _board = new();
    [ObservableProperty] private bool _isAnalyzing = true;
    /// <summary>第一屏当前选中的失误点下标，决定「看看为什么」显示哪一手。</summary>
    [ObservableProperty] private int _selectedPointIndex;

    /// <summary>
    /// 按钮文案必须与 EndReview 的真实去向一致：达到休息阈值才写「去休息」，
    /// 否则写「回首页」，避免点了却没出现休息页让人困惑。
    /// </summary>
    public string RestButtonText => _main.WillRestAfterReview(_gameId, _main.LastGamePlayedSeconds)
        ? _content.Get("review_gorest_10min")
        : _content.Get("review_backhome");

    public bool IsScreen1 => Screen == 1;
    public bool IsScreen2 => Screen == 2;
    public bool IsScreen3 => Screen == 3;

    public ReviewViewModel(MainViewModel main, GameRecord record, GameRepository games, ContentProvider content)
    {
        _main = main;
        _games = games;
        _content = content;
        _gameId = record.Id;

        _resetTimer.Tick += (_, _) =>
        {
            _resetTimer.Stop();
            ResetRetryBoard();
            RetryHint = "再来一次，换个子试试";
        };

        // 分析是 CPU 密集任务，放到线程池；IsAnalyzing 在首帧就能显示进度。
        _ = AnalyzeAsync(record);
    }

    private async Task AnalyzeAsync(GameRecord record)
    {
        ReviewReport report;
        try
        {
            report = await Task.Run(() =>
                new ReviewAnalyzer().Analyze(record, new AnalysisOptions(), _analysisCts.Token));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception)
        {
            report = new ReviewReport([]);
        }

        if (_disposed) return;
        _report = report;
        IsAnalyzing = false;
        Title = report.Points.Count == 0 ? "这盘下得很稳，没什么可挑的"
            : $"这盘有 {report.Points.Count} 个地方值得看看";
        // KeyPoint.Ply 是 0-based 着法下标（ReviewAnalyzer 用 idx），显示给用户要 +1，
        // 否则第 1 手失误会写成「第 0 手」。
        PointLines = report.Points.Select((p, i) =>
            new ReviewPointItem(i, $"第 {p.Ply + 1} 手　{Label(p.ErrorType)}")).ToArray();

        if (report.Points.Count > 0) ShowPoint(0);
        else Board = new BoardRenderState();

        // 用注入的仓储写入，避免 new Db() 绕过配置写到错误数据库。
        _games.SetBlunderCount(record.Id, ReviewAnalyzer.CountPlayerKeyPoints(report, record.PlayerSide));
    }

    /// <summary>把第三屏棋盘摆回当前关键点的起始局面（保持可交互）。</summary>
    private void ResetRetryBoard()
    {
        if (_disposed || _report.Points.Count == 0) return;
        _retryBoard = Fen.Parse(_report.Points[Math.Clamp(_retryPoint, 0, _report.Points.Count - 1)].BeforeFen);
        _retrySelected = -1;
        _retryLegalTargets = [];
        if (Screen == 3) RefreshRetryBoard(interactive: true, null);
    }

    private static string Label(ErrorType type) => type switch
    {
        ErrorType.HangPiece => "你的子被吃了",
        ErrorType.MissMate => "没看到他要将死你",
        ErrorType.MissCapture => "该吃子的时候没吃",
        _ => "这一步亏了"
    };

    /// <summary>复盘文案模板：按失误类型从 content/templates.json 取；按 Ply 轮换避免同一类型全是同一句。</summary>
    private ReviewTemplate? TemplateFor(ErrorType type)
    {
        var key = type switch
        {
            ErrorType.HangPiece => "hang_piece",
            ErrorType.MissMate => "miss_mate",
            ErrorType.MissCapture => "miss_capture",
            _ => "generic"
        };
        if (!_content.Templates.TryGetValue(key, out var group) || group.ValueKind != JsonValueKind.Array) return null;
        var count = group.GetArrayLength();
        if (count == 0) return null;
        var item = group.EnumerateArray().ElementAt(_retryPoint % count);
        if (item.ValueKind != JsonValueKind.Object) return null;
        return new ReviewTemplate(
            item.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString() : null,
            item.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null,
            item.TryGetProperty("tip", out var tip) && tip.ValueKind == JsonValueKind.String ? tip.GetString() : null);
    }

    private sealed record ReviewTemplate(string? Title, string? Body, string? Tip);

    private static string HintFor(int count) => count switch
    {
        <= 1 => "再想想，他有个子正盯着你。",
        2 => "看这几格，他的子能打到。",
        _ => "没关系，记住这个走法。"
    };

    private void ShowPoint(int idx)
    {
        if (idx < 0 || idx >= _report.Points.Count) return;
        _resetTimer.Stop();
        _retryPoint = idx;
        var p = _report.Points[idx];
        var template = TemplateFor(p.ErrorType);
        TipTitle = template?.Title ?? Label(p.ErrorType);
        TipBody = template?.Body ?? (p.ErrorType == ErrorType.Generic ? "看看绿色虚影，那是更好的走法。" : "这一步让你的形势变差了。");
        TipNext = template?.Tip ?? "走之前，先想想他下一步想干什么。";

        _retryBoard = Fen.Parse(p.BeforeFen);
        _retryMover = Fen.ParseSideToMove(p.BeforeFen);
        _retrySelected = -1;
        _retryLegalTargets = [];
        RetryCount = 0;
        RetryHint = "换你走，试试看";
        RefreshRetryBoard(interactive: false, null);
    }

    /// <summary>重建第三屏棋盘状态。BoardRenderState 无通知机制，必须整体替换 Board 触发绑定。</summary>
    private void RefreshRetryBoard(bool interactive, Move? lastMove, int selected = -1, int[]? targets = null)
    {
        var cells = new sbyte[global::ChineseChess.Core.Board.Size];
        for (var i = 0; i < cells.Length; i++) cells[i] = _retryBoard[i];

        KeyPoint? p = _retryPoint >= 0 && _retryPoint < _report.Points.Count
            ? _report.Points[_retryPoint] : null;

        Board = new BoardRenderState
        {
            Cells = cells,
            IsInteractive = interactive,
            LastMove = lastMove,
            Selected = selected,
            LegalTargets = targets ?? [],
            ThreatSquares = p?.ThreatSquares.ToArray() ?? [],
            SuggestedSquares = p?.SuggestedSquares.ToArray() ?? []
        };
    }

    partial void OnScreenChanged(int value)
    {
        OnPropertyChanged(nameof(IsScreen1));
        OnPropertyChanged(nameof(IsScreen2));
        OnPropertyChanged(nameof(IsScreen3));
    }

    /// <summary>第一屏点某一行失误：先摆好该关键点的棋盘与文案，再进入「为什么」屏。</summary>
    [RelayCommand]
    private void SelectPoint(int index)
    {
        if (IsAnalyzing || index < 0 || index >= _report.Points.Count) return;
        SelectedPointIndex = index;
        ShowPoint(index);
        Screen = 2;
    }

    /// <summary>「看看为什么」：以第一屏选中的失误点为准（默认第 0 个）。</summary>
    [RelayCommand]
    private void Why()
    {
        if (IsAnalyzing || _report.Points.Count == 0) return;
        ShowPoint(Math.Clamp(SelectedPointIndex, 0, _report.Points.Count - 1));
        Screen = 2;
    }

    [RelayCommand]
    private void TryIt()
    {
        if (IsAnalyzing || _report.Points.Count == 0) return;
        _resetTimer.Stop();
        Screen = 3;
        RetryCount = 0;
        RetryHint = "换你走，试试看";
        ResetRetryBoard();   // 每次进入第三屏都从关键点的起始局面开始
    }

    [RelayCommand]
    private void GiveHint()
    {
        RetryCount++;
        RetryHint = HintFor(RetryCount);
    }

    /// <summary>
    /// 复盘第三屏：玩家真实走子。点到合法落点一律落子并刷新棋盘；走对走错都给即时反馈。
    /// 点击判定复用 <see cref="BoardClickResolver"/>（Core 层，有回归测试）。
    /// </summary>
    public void OnCellClicked(int index)
    {
        if (Screen != 3 || IsAnalyzing || !Board.IsInteractive || _report.Points.Count == 0) return;
        var point = _report.Points[Math.Clamp(_retryPoint, 0, _report.Points.Count - 1)];

        // 上一步走错后棋盘还停在那手棋上：先摆回起始局面，再把这次点击当作全新操作。
        if (_resetTimer.IsEnabled)
        {
            _resetTimer.Stop();
            ResetRetryBoard();
        }

        var click = BoardClickResolver.Resolve(_retryBoard, _retryMover, _retrySelected, _retryLegalTargets, index);
        switch (click.Action)
        {
            case BoardClickAction.Select:
                if (click.LegalTargets!.Length == 0) { RetryHint = "这个子走不了"; return; }
                _retrySelected = index;
                _retryLegalTargets = click.LegalTargets;
                RefreshRetryBoard(interactive: true, null, selected: index, targets: click.LegalTargets);
                return;
            case BoardClickAction.Deselect:
                _retrySelected = -1;
                _retryLegalTargets = [];
                RefreshRetryBoard(interactive: true, null);
                return;
            case BoardClickAction.Rejected:
                RetryHint = "先选你自己的子";
                return;
        }

        // 落子：无论对错都真实走出来。
        var move = click.Move!.Value;
        MoveGenerator.MakeMove(_retryBoard, move);
        _retrySelected = -1;
        _retryLegalTargets = [];

        // 判定用 KeyPoint.BestMove（分析器保证它 ≠ 玩家实际走法）。
        // 原来错用 SuggestedSquares（只是高亮数组，且 best 会回退成原错棋），
        // 会把「重走一遍错棋」判成「对了」。
        if (move == point.BestMove)
        {
            RefreshRetryBoard(interactive: false, move);   // 走对了：棋盘停在这一手上
            RetryHint = "对了！就是这个位置。下次记住这个思路。";
        }
        else
        {
            RetryCount++;
            RetryHint = "这样走不行，再试试。";
            RefreshRetryBoard(interactive: false, move);   // 先把这手错棋画出来，稍后自动摆回
            _resetTimer.Start();
        }
    }

    private int _retryPoint;

    /// <summary>跳过当前关键点并推进到下一个。最后一个之后停在第一屏，由玩家自己点「去休息」。</summary>
    [RelayCommand]
    private void SkipPoint()
    {
        _resetTimer.Stop();
        Screen = 1;
        if (_retryPoint + 1 < _report.Points.Count)
        {
            SelectedPointIndex = _retryPoint + 1;
            ShowPoint(_retryPoint + 1);
        }
        else
        {
            Title = "关键点都看完了，点「去休息」歇一会儿吧";
            RetryHint = "";
        }
    }

    [RelayCommand] private void GoRest() => _main.EndReview(_gameId, false, _main.LastGamePlayedSeconds);
    [RelayCommand] private void SkipAll() => _main.EndReview(_gameId, true, _main.LastGamePlayedSeconds);

    public override void Dispose()
    {
        _disposed = true;
        _resetTimer.Stop();
        _analysisCts.Cancel();
        _analysisCts.Dispose();
        base.Dispose();
    }
}
