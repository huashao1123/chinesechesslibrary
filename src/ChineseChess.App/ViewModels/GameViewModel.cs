using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.App.Views;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S2 对局：选子/落点、AI 后台思考、悔棋、认输、终局。</summary>
public sealed partial class GameViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameSession _session;
    private readonly EngineService _engine;
    private readonly GameRepository _games;
    private readonly SettingsRepository _settings;
    private readonly ContentProvider _content;
    private readonly SoundService _sound;
    private CancellationTokenSource? _aiCts;
    private CancellationTokenSource? _slowCts;
    private bool _disposed;
    // 将军提示去重：只在「未被将 → 被将」的那一刻响一次，反复刷新棋盘不会重复响。
    private CheckAlertTracker _checkAlert;

    [ObservableProperty] private BoardRenderState _board = new();
    [ObservableProperty] private string _statusText = "轮到你走";
    [ObservableProperty] private int _moveNumber;
    [ObservableProperty] private int _undoRemaining;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _showUndoReason;
    [ObservableProperty] private bool _isThinking;
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private string _capturedByPlayer = "";
    [ObservableProperty] private string _capturedByAi = "";

    public GameViewModel(MainViewModel main, GameSession session, EngineService engine,
        GameRepository games, SettingsRepository settings, ContentProvider content, SoundService sound)
    {
        _main = main;
        _session = session;
        _engine = engine;
        _games = games;
        _settings = settings;
        _content = content;
        _sound = sound;
        SyncBoard();

        if (_session.SideToMove != _session.PlayerSide) _ = ThinkAndPlayAsync();
    }

    /// <summary>刷新棋盘与侧栏。selection：当前选中的棋子及其合法落点（不传表示未选中）。</summary>
    private void SyncBoard(int selected = -1, int[]? legalTargets = null)
    {
        var inCheck = MoveGenerator.IsInCheck(_session.Board, _session.PlayerSide);
        // 将军音效只在状态切换时触发一次；终局时让位给胜负音效。
        if (_checkAlert.ShouldAlert(inCheck, _session.IsOver)) _sound.Play(SoundService.Cue.Check);
        // 棋盘上把被将军的将/帅标红（CheckedKing 默认 -1 表示不标）。
        var king = inCheck ? MoveGenerator.FindKing(_session.Board, _session.PlayerSide) : -1;

        // BoardRenderState 不发通知，必须整体替换 Board 才会触发重绘。
        Board = new BoardRenderState
        {
            Cells = Enumerable.Range(0, global::ChineseChess.Core.Board.Size).Select(i => _session.Board[i]).ToArray(),
            Selected = selected,
            LegalTargets = legalTargets ?? [],
            LastMove = _session.Moves.Count > 0 ? _session.Moves[^1].Move : null,
            CheckedKing = king
        };
        MoveNumber = _session.MoveCount;
        UndoRemaining = _session.UndoRemaining;
        CanUndo = !IsThinking && !_session.IsOver && UndoRemaining > 0;
        StatusText = _session.IsOver ? ResultText() : inCheck ? "你被将军了" : IsThinking ? "他正在想…" : "轮到你走";
        CapturedByPlayer = string.Join(" ", _session.Moves.Where(m => m.Move.From >= 0 && m.Captured < 0).Select(m => Piece.NameOf(m.Captured)));
        CapturedByAi = string.Join(" ", _session.Moves.Where(m => m.Captured > 0).Select(m => Piece.NameOf(m.Captured)));
    }

    private string ResultText() => _session.Status.Result switch
    {
        GameResult.RedWin => _session.PlayerSide == Side.Red ? "你赢了" : "这盘没赢下来",
        GameResult.BlackWin => _session.PlayerSide == Side.Black ? "你赢了" : "这盘没赢下来",
        _ => _session.Status.Reason == GameEndReason.Stalemate ? "你没子可走了" : "和棋"
    };

    /// <summary>
    /// 点击棋盘格。判定逻辑在 <see cref="BoardClickResolver"/>（Core 层，有回归测试）：
    /// 先判合法落点，再判取消 / 切换，保证走向空格的着法不会被当成「取消选中」。
    /// </summary>
    public void OnCellClicked(int index)
    {
        if (IsThinking || _session.IsOver) return;
        if (_session.SideToMove != _session.PlayerSide) return;

        var click = BoardClickResolver.Resolve(_session.Board, _session.PlayerSide, Board.Selected, Board.LegalTargets, index);
        switch (click.Action)
        {
            case BoardClickAction.Move:
                ApplyPlayerMove(click.Move!.Value);
                break;
            case BoardClickAction.Select:
                SelectPiece(index, click.LegalTargets!);
                break;
            case BoardClickAction.Deselect:
                SyncBoard();
                Hint = "";
                break;
            default:
                // 无选中时点空格，或点了吃不到的对方棋子。
                Hint = Piece.SideOf(_session.Board[index]) == Side.None ? "点你自己的棋子"
                    : Board.Selected >= 0 ? IllegalHint(Board.Selected, index) : "这是他的子";
                break;
        }
    }

    private void SelectPiece(int index, int[] targets)
    {
        if (targets.Length == 0) { Hint = "这个子走不了"; return; }
        SyncBoard(index, targets);
        Hint = "";
    }

    private string IllegalHint(int from, int to)
    {
        var type = Piece.TypeOf(_session.Board[from]);
        return type switch
        {
            PieceType.Knight => "马走日哦",
            PieceType.Bishop => "象走田哦，中间不能有子",
            PieceType.Advisor => "士只能在九宫里斜着走",
            PieceType.King => "将只能走一格",
            PieceType.Cannon => "炮要吃子，中间得隔一个",
            PieceType.Pawn => "兵不能后退",
            _ => "这样走不行"
        };
    }

    private void ApplyPlayerMove(Move move)
    {
        var before = Evaluation.Evaluate(_session.Board, Side.Red);
        var afterBoard = _session.Board.Clone();
        var captured = MoveGenerator.MakeMove(afterBoard, move);
        var after = Evaluation.Evaluate(afterBoard, Side.Red);
        _ = captured;

        var status = _session.ApplyMove(move, before, after);
        _games.AppendMove(_session.Id, _session.Moves[^1]);
        _sound.Play(captured != 0 ? SoundService.Cue.Capture : SoundService.Cue.Move);
        SyncBoard();
        Hint = "";

        if (status.IsOver) { Finish(); return; }
        _ = ThinkAndPlayAsync();
    }

    private async Task ThinkAndPlayAsync()
    {
        _aiCts?.Cancel();
        // 捕获本次搜索自己的令牌：await 之后实例字段可能已被新一轮搜索替换，
        // 用旧延续去读 _aiCts 会误判取消状态，甚至把过期着法落到新局面上。
        var cts = new CancellationTokenSource();
        _aiCts = cts;
        IsThinking = true;
        CanUndo = false;
        StatusText = "他正在想…";

        // 3 秒后提示「他想了很久…」；用同一个 CTS 配对取消与释放。
        _slowCts?.Dispose();
        var slowCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        _slowCts = slowCts;
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000, slowCts.Token).ContinueWith(_ => { });
            if (!slowCts.IsCancellationRequested)
                EngineService.PostToUi(() => { if (IsThinking) StatusText = "他想了很久…"; });
        });

        try
        {
            var snapshot = _session.Board.Clone();
            var result = await _engine.FindBestMoveAsync(snapshot, _session.SideToMove, _session.Level, cts.Token);
            if (!_disposed && !cts.IsCancellationRequested && result.BestMove != default)
            {
                var legal = new List<Move>(64);
                MoveGenerator.GenerateLegalMoves(_session.Board, _session.SideToMove, legal);
                var chosen = legal.Contains(result.BestMove) ? result.BestMove : legal.FirstOrDefault();
                if (chosen != default)
                {
                    var before = Evaluation.Evaluate(_session.Board, Side.Red);
                    var afterBoard = _session.Board.Clone();
                    var cap = MoveGenerator.MakeMove(afterBoard, chosen);
                    var after = Evaluation.Evaluate(afterBoard, Side.Red);
                    _ = cap;
                    var status = _session.ApplyMove(chosen, before, after);
                    _games.AppendMove(_session.Id, _session.Moves[^1]);
                    _sound.Play(cap != 0 ? SoundService.Cue.Capture : SoundService.Cue.Move);
                    SyncBoard();
                    if (status.IsOver) Finish();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            slowCts.Cancel();
            // 只有仍在运行的最新一轮才负责清 thinking 状态；旧轮次不能覆盖新轮次。
            if (ReferenceEquals(_aiCts, cts))
            {
                IsThinking = false;
                SyncBoard();
            }
        }
    }

    private void Finish()
    {
        _sound.Play(_session.Status.Result == GameResult.Draw ? SoundService.Cue.Move :
            (_session.Status.Result == GameResult.RedWin) == (_session.PlayerSide == Side.Red) ? SoundService.Cue.Win : SoundService.Cue.Lose);
        _main.FinishGame(_session);
    }

    [RelayCommand]
    private void RequestUndo() => ShowUndoReason = true;

    [RelayCommand]
    private void ConfirmUndo(string? reason)
    {
        ShowUndoReason = false;
        if (string.IsNullOrWhiteSpace(reason) || !int.TryParse(reason, out var n)
            || n <= 0 || n > 3)
        {
            Hint = "没选悔棋原因，已取消";
            return;
        }
        _aiCts?.Cancel();
        var r = (UndoReason)n;
        try
        {
            var removed = _session.Undo(r);
            _games.Undo(_session.Id, _session.MoveCount, r, DateTime.UtcNow);
            _ = removed;
        }
        catch (InvalidOperationException ex)
        {
            Hint = ex.Message;   // 终局/次数用完/无可悔棋等，给用户提示而不是崩溃
            return;
        }
        catch (ArgumentException ex)
        {
            Hint = ex.Message;
            return;
        }
        // 悔棋回到之前的局面：将军提示按新局面重新判断一次。
        _checkAlert.Reset();
        SyncBoard();
        // 执黑悔棋后轮到 AI（Red）走；不重新触发就会永远卡在「他正在想…」之前的空档。
        if (!_session.IsOver && _session.SideToMove != _session.PlayerSide)
            _ = ThinkAndPlayAsync();
    }

    [RelayCommand]
    private void CancelUndo() => ShowUndoReason = false;

    [RelayCommand]
    private void Resign()
    {
        _aiCts?.Cancel();
        _session.Resign();
        Finish();
    }

    [RelayCommand]
    private void ExitGame()
    {
        _aiCts?.Cancel();
        if (_session.MoveCount >= 10) { _session.Resign(); Finish(); }
        else _main.ShowHome();
    }

    public override void Dispose()
    {
        _disposed = true;
        _aiCts?.Cancel();
        _slowCts?.Cancel();
        _aiCts?.Dispose();
        _slowCts?.Dispose();
        _aiCts = null;
        _slowCts = null;
        base.Dispose();
    }
}
