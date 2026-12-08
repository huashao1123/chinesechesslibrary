using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Views;
using ChineseChess.Core;

namespace ChineseChess.App.ViewModels;

/// <summary>通用回放 ViewModel（复盘 / 我的棋谱复用）。输入只有棋谱，不写死复盘逻辑。</summary>
public sealed partial class ReplayViewModel : ViewModelBase
{
    /// <summary>播放间隔（毫秒），下标与「慢 / 正常 / 快」三档对应。</summary>
    private static readonly int[] SpeedIntervalsMs = [1200, 600, 300];

    private readonly ReplayCursor _cursor;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _timer;
    private readonly IReadOnlyList<MoveRecord> _moves;
    /// <summary>Refresh() 内部写属性时置位，避免双向绑定回写又触发一次 Seek。</summary>
    private bool _syncing;

    [ObservableProperty] private BoardRenderState _board = new();
    [ObservableProperty] private int _currentPly;
    [ObservableProperty] private int _maxPly;
    [ObservableProperty] private string _positionText = "";
    [ObservableProperty] private string _currentMoveText = "";
    [ObservableProperty] private int _selectedMoveIndex = -1;
    [ObservableProperty] private int _speedIndex = 1;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _canNext;
    [ObservableProperty] private bool _canPrevious;
    [ObservableProperty] private IReadOnlyList<MoveLine> _moveLines = [];

    /// <summary>对手档位名。</summary>
    public string OpponentName { get; }

    /// <summary>结果文案：赢 / 输 / 和 / 没下完。</summary>
    public string ResultText { get; }

    /// <summary>开局时间，与「我的棋谱」列表同一格式。</summary>
    public string StartedText { get; }

    /// <summary>玩家执方。</summary>
    public string PlayerSideText { get; }

    /// <summary>手数与悔棋次数的汇总行。</summary>
    public string MetaText { get; }

    public bool HasMoves => MaxPly > 0;

    public string PlayButtonText => IsPlaying ? "暂停" : "播放";

    private readonly bool _fromRest;

    /// <summary>返回按钮文案：从休息页进来时显示「返回休息」，避免误导孩子硬锁已解除。</summary>
    public string BackButtonText => _fromRest ? "← 返回休息" : "← 返回首页";

    public ReplayViewModel(MainViewModel main, GameRecord record, bool fromRest = false)
    {
        _main = main;
        _fromRest = fromRest;
        _moves = record.Moves;
        _cursor = new ReplayCursor(record.Moves, record.InitialFen);
        MaxPly = record.Moves.Count;
        MoveLines = BuildMoveLines(record.Moves, record.InitialFen);

        OpponentName = record.AiLevelName;
        ResultText = record.Result switch
        {
            1 => "赢",
            2 => "输",
            3 => "和",
            _ => "没下完"
        };
        StartedText = record.StartedAtUtc.ToLocalTime().ToString("MM月dd日 HH:mm");
        PlayerSideText = record.PlayerSide == Side.Red ? "红方" : "黑方";
        MetaText = $"共 {record.Moves.Count} 手 · 悔 {record.UndoCount} 次";
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SpeedIntervalsMs[SpeedIndex]) };
        _timer.Tick += OnTick;
        _cursor.Pause();
        Refresh();
    }

    /// <summary>着法列表文案：第 n 手 · 执方 · 棋子 · 吃子 · 将军。逐手重放一遍取走子方棋子名。</summary>
    private static IReadOnlyList<MoveLine> BuildMoveLines(IReadOnlyList<MoveRecord> moves, string? initialFen)
    {
        var board = Fen.Parse(initialFen ?? Fen.Initial);
        var lines = new MoveLine[moves.Count];
        for (var i = 0; i < moves.Count; i++)
        {
            var move = moves[i];
            var piece = Piece.NameOf(board[move.Move.From]);
            var side = move.Mover == Side.Red ? "红方" : "黑方";
            MoveGenerator.MakeMove(board, move.Move);

            var parts = new List<string>(5) { $"第 {i + 1} 手", side, piece };
            if (move.Captured != 0) parts.Add($"吃{Piece.NameOf(move.Captured)}");
            if (move.IsCheck) parts.Add("将军");
            lines[i] = new MoveLine(i, string.Join(" · ", parts));
        }
        return lines;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_cursor.CanNext) { StopPlay(); return; }
        _cursor.Next();
        Refresh();
    }

    private void StopPlay()
    {
        _cursor.Pause();
        _timer.Stop();
        IsPlaying = false;
    }

    /// <summary>把游标状态一次性同步到所有绑定属性（棋盘 / 手数 / 按钮可用态 / 列表选中项）。</summary>
    private void Refresh()
    {
        _syncing = true;
        try
        {
            var board = _cursor.BuildBoard();
            var ply = _cursor.Ply;
            // 初始局面红先，之后红黑交替；ply 步走完后轮到的一方即「当前被将军」的可能方。
            var sideToMove = ply % 2 == 0 ? Side.Red : Side.Black;
            var inCheck = MoveGenerator.IsInCheck(board, sideToMove);

            Board = new BoardRenderState
            {
                Cells = ToCells(board),
                IsInteractive = false,
                LastMove = ply > 0 ? _moves[ply - 1].Move : null,
                CheckedKing = inCheck ? MoveGenerator.FindKing(board, sideToMove) : -1
            };
            CurrentPly = ply;
            PositionText = $"第 {ply} 手 / 共 {_cursor.Count} 手";
            CurrentMoveText = ply > 0 ? MoveLines[ply - 1].Text : "开局";
            SelectedMoveIndex = ply - 1;
            CanNext = _cursor.CanNext;
            CanPrevious = _cursor.CanPrevious;
            IsPlaying = _cursor.IsPlaying;
        }
        finally
        {
            _syncing = false;
        }
    }

    private static sbyte[] ToCells(Board board)
    {
        var cells = new sbyte[global::ChineseChess.Core.Board.Size];
        for (var i = 0; i < cells.Length; i++) cells[i] = board[i];
        return cells;
    }

    /// <summary>玩家手动定位（按钮 / 滑块 / 点着法列表）：先停掉自动播放，避免定时器马上覆盖这次操作。</summary>
    private void SeekManual(int ply)
    {
        StopPlay();
        _cursor.Seek(ply);
        Refresh();
    }

    /// <summary>滑块拖动：Seek 到指定半回合并立刻重建棋盘。</summary>
    public void SeekTo(int ply) => SeekManual(ply);

    [RelayCommand] private void Previous() { if (_cursor.CanPrevious) SeekManual(_cursor.Ply - 1); }
    [RelayCommand] private void Next() { if (_cursor.CanNext) SeekManual(_cursor.Ply + 1); }
    [RelayCommand] private void First() => SeekManual(0);
    [RelayCommand] private void Last() => SeekManual(_cursor.Count);

    [RelayCommand]
    private void TogglePlay()
    {
        if (_cursor.IsPlaying)
        {
            StopPlay();
            return;
        }

        if (!_cursor.CanNext) _cursor.Seek(0);   // 播完后再点播放从头开始
        _cursor.Play();
        _timer.Start();
        Refresh();
    }

    partial void OnCurrentPlyChanged(int value)
    {
        if (_syncing || _cursor.Ply == value) return;
        SeekManual(value);
    }

    partial void OnSelectedMoveIndexChanged(int value)
    {
        if (_syncing || value < 0 || value + 1 == _cursor.Ply) return;
        SeekManual(value + 1);
    }

    partial void OnSpeedIndexChanged(int value)
        => _timer.Interval = TimeSpan.FromMilliseconds(SpeedIntervalsMs[Math.Clamp(value, 0, SpeedIntervalsMs.Length - 1)]);

    partial void OnMaxPlyChanged(int value) => OnPropertyChanged(nameof(HasMoves));

    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayButtonText));

    [RelayCommand]
    private void Back()
    {
        StopPlay();
        if (_fromRest) _main.ShowRest();
        else _main.ShowHome();
    }

    public override void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        base.Dispose();
    }

    /// <summary>着法列表的一行：Index 为 0 基下标，对应第 Index+1 手。</summary>
    public sealed record MoveLine(int Index, string Text);
}
