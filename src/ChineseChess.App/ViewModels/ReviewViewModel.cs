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
    /// <summary>第三屏提示级别：0=未提示，1=威胁格，2=建议着法区域，3=演示正确着法。</summary>
    [ObservableProperty] private int _hintLevel;
    /// <summary>本题是否用过提示（只统计，不惩罚、不影响失误数）。</summary>
    public bool UsedHint => _usedHint;
    private bool _usedHint;
    /// <summary>本关键点是否已经走对或被演示完成。</summary>
    private bool _retryDone;
    private bool _hintRecorded;
    [ObservableProperty] private BoardRenderState _board = new();
    [ObservableProperty] private bool _isAnalyzing = true;
    /// <summary>分析进度文案，例如「正在分析第 2/3 个关键点…」。</summary>
    [ObservableProperty] private string _analysisProgress = "正在看这盘棋…";
    /// <summary>第一屏当前选中的失误点下标，决定「看看为什么」显示哪一手。</summary>
    [ObservableProperty] private int _selectedPointIndex;

    /// <summary>
    /// 按钮文案必须与 EndReview 的真实去向一致：达到休息阈值才写「去休息」，
    /// 否则写「回首页」，避免点了却没出现休息页让人困惑。
    /// </summary>
    public string RestButtonText => _main.WillRestAfterReview(_gameId, _main.LastGamePlayedSeconds)
        ? string.Format(_content.Get("review_gorest_minutes"), _main.RestDurationMinutes)
        : _content.Get("review_backhome");

    public bool IsScreen1 => Screen == 1;
    public bool IsScreen2 => Screen == 2;
    public bool IsScreen3 => Screen == 3;

    /// <summary>提示按钮文案：未给完时「给点提示」，给完/走对后显示「已给到答案」。</summary>
    public string HintButtonText => _retryDone || HintLevel >= 3
        ? _content.Get("review_hint_done")
        : _content.Get("review_hint");

    /// <summary>提示按钮可用性：走对、演示完成或已给到第三级后禁用。</summary>
    public bool CanGiveHint => !_retryDone && HintLevel < 3 && !IsAnalyzing;

    partial void OnHintLevelChanged(int value)
    {
        OnPropertyChanged(nameof(HintButtonText));
        OnPropertyChanged(nameof(CanGiveHint));
        OnPropertyChanged(nameof(RetryCountText));
    }

    /// <summary>「已经试了 n 次」的文案；到达第 3 级（已给答案）后不再提示次数。</summary>
    public string RetryCountText => _retryDone && HintLevel >= 3
        ? "已给到答案"
        : $"已经试了 {RetryCount} 次";

    partial void OnRetryCountChanged(int value) => OnPropertyChanged(nameof(RetryCountText));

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
                new ReviewAnalyzer().Analyze(record, new AnalysisOptions(), _analysisCts.Token,
                    (done, total) => Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed) AnalysisProgress = $"正在逐手分析 {done}/{total} 手…";
                    })));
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
        // 成长总结的数据源：此前 review_points 只有 DDL 没有写入方，导致「最常犯的错」永远为空。
        try { _games.SaveReviewPoints(record.Id, report, record.PlayerSide); }
        catch (Exception ex) { AppLog.Error(ex, "复盘关键点落库失败"); }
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

    /// <summary>第三屏分级提示：优先取模板里的 hints（按失误类型 + ply 轮换），缺失时回退通用文案。</summary>
    private string HintFor(int level)
    {
        var key = _report.Points.Count == 0 ? null : _report.Points[
            Math.Clamp(_retryPoint, 0, _report.Points.Count - 1)].ErrorType switch
        {
            ErrorType.HangPiece => "hang_piece",
            ErrorType.MissMate => "miss_mate",
            ErrorType.MissCapture => "miss_capture",
            _ => "generic"
        };

        if (key is not null && _content.Templates.TryGetValue(key, out var group)
            && group.ValueKind == JsonValueKind.Array)
        {
            var count = group.GetArrayLength();
            if (count > 0)
            {
                var item = group.EnumerateArray().ElementAt(_retryPoint % count);
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("hints", out var hints)
                    && hints.ValueKind == JsonValueKind.Array
                    && hints.GetArrayLength() >= level)
                {
                    var text = hints[level - 1];
                    if (text.ValueKind == JsonValueKind.String) return text.GetString()!;
                }
            }
        }

        // 模板缺失或格式不对：回退到通用三级文案（review_tip1/2/3）。
        return _content.Get(level switch { 1 => "review_tip1", 2 => "review_tip2", _ => "review_tip3" });
    }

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
        HintLevel = 0;
        _retryDone = false;
        RetryHint = "换你走，试试看";
        // 第二屏只展示实战着法，不提前泄露威胁格与建议着法；它们由第三屏按提示级别逐步揭示。
        RefreshRetryBoard(interactive: false, null, revealHints: false);
    }

    /// <summary>
    /// 重建第三屏棋盘状态。BoardRenderState 无通知机制，必须整体替换 Board 触发绑定。
    /// <para>
    /// <paramref name="revealHints"/> 为 false 时只画棋子与实战着法；
    /// 为 true 时按 <see cref="HintLevel"/> 揭示威胁格（1 级）与建议着法（2 级起）。
    /// </para>
    /// </summary>
    private void RefreshRetryBoard(bool interactive, Move? lastMove, int selected = -1, int[]? targets = null,
        bool revealHints = true)
    {
        var cells = new sbyte[global::ChineseChess.Core.Board.Size];
        for (var i = 0; i < cells.Length; i++) cells[i] = _retryBoard[i];

        KeyPoint? p = _retryPoint >= 0 && _retryPoint < _report.Points.Count
            ? _report.Points[_retryPoint] : null;

        var threats = revealHints && HintLevel >= 1
            ? p?.ThreatSquares.ToArray() ?? []
            : [];
        var suggested = revealHints && HintLevel >= 2
            ? p?.SuggestedSquares.ToArray() ?? []
            : [];

        Board = new BoardRenderState
        {
            Cells = cells,
            IsInteractive = interactive,
            LastMove = lastMove,
            Selected = selected,
            LegalTargets = targets ?? [],
            ThreatSquares = threats,
            SuggestedSquares = suggested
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
        HintLevel = 0;
        _retryDone = false;
        RetryHint = "换你走，试试看";
        ResetRetryBoard();   // 每次进入第三屏都从关键点的起始局面开始
        OnPropertyChanged(nameof(HintButtonText));
    }

    /// <summary>
    /// 第三屏「给点提示」：逐级揭示 → 1 级威胁格、2 级建议着法、3 级直接演示正确着法。
    /// 与「走错」共用同一个 <see cref="HintLevel"/>，避免靠乱走刷提示。
    /// </summary>
    [RelayCommand]
    private void GiveHint()
    {
        if (!CanGiveHint || _report.Points.Count == 0) return;

        MarkHintUsed();
        AdvanceHint();
        RetryHint = HintFor(HintLevel);
    }

    /// <summary>提示级别 +1，并刷新棋盘高亮；升到 3 级时直接演示正确着法。</summary>
    private void AdvanceHint()
    {
        var point = _report.Points[Math.Clamp(_retryPoint, 0, _report.Points.Count - 1)];
        HintLevel = Math.Min(HintLevel + 1, 3);

        if (HintLevel >= 3)
        {
            // 3 级：演示正确着法并停在结果局面，本关键点视为「已给出答案」。
            _resetTimer.Stop();
            _retryBoard = Fen.Parse(point.BeforeFen);
            _retrySelected = -1;
            _retryLegalTargets = [];
            MoveGenerator.MakeMove(_retryBoard, point.BestMove);
            _retryDone = true;
            RefreshRetryBoard(interactive: false, point.BestMove, revealHints: true);
            return;
        }

        RefreshRetryBoard(interactive: true, null, revealHints: true);
    }

    /// <summary>首次使用提示时落库（只统计，不惩罚）。</summary>
    private void MarkHintUsed()
    {
        _usedHint = true;
        if (_hintRecorded) return;
        _hintRecorded = true;
        try { _games.SetHintUsed(_gameId, true); }
        catch (Exception ex) { AppLog.Error(ex, "记录提示使用失败"); }
    }

    /// <summary>
    /// 复盘第三屏：玩家真实走子。点到合法落点一律落子并刷新棋盘；走对走错都给即时反馈。
    /// 点击判定复用 <see cref="BoardClickResolver"/>（Core 层，有回归测试）。
    /// </summary>
    public void OnCellClicked(int index)
    {
        if (Screen != 3 || IsAnalyzing || _retryDone || !Board.IsInteractive || _report.Points.Count == 0) return;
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
            _retryDone = true;
            try { _games.MarkReviewPointFixed(_gameId, _retryPoint); }
            catch (Exception ex) { AppLog.Error(ex, "标记关键点修正失败"); }
            RefreshRetryBoard(interactive: false, move);   // 走对了：棋盘停在这一手上
            RetryHint = _content.Get("review_correct");
            OnPropertyChanged(nameof(HintButtonText));
            OnPropertyChanged(nameof(CanGiveHint));
            OnPropertyChanged(nameof(RetryCountText));
        }
        else
        {
            // 走错也推进提示级别（与点提示共用），第 3 次走错自动演示正确着法。
            RetryCount++;
            AdvanceHint();
            RetryHint = HintLevel >= 3
                ? HintFor(HintLevel)
                : $"这样走不行，再试试。{HintFor(HintLevel)}";

            if (HintLevel < 3)
            {
                RefreshRetryBoard(interactive: false, move);   // 先把这手错棋画出来，稍后自动摆回
                _resetTimer.Start();
            }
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

    /// <summary>防抖：结束复盘只处理一次，避免重复点击重复结算/重复进休息。</summary>
    private bool _ending;

    [RelayCommand]
    private void GoRest()
    {
        if (_ending) return;
        _ending = true;
        _main.EndReview(_gameId, false);
    }

    [RelayCommand]
    private void SkipAll()
    {
        if (_ending) return;
        _ending = true;
        _main.EndReview(_gameId, true);
    }

    public override void Dispose()
    {
        _disposed = true;
        _resetTimer.Stop();
        _analysisCts.Cancel();
        _analysisCts.Dispose();
        base.Dispose();
    }
}
