using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.App.Views;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Avalonia.Threading;

namespace ChineseChess.App.ViewModels;

/// <summary>S2 对局：选子/落点、AI 后台思考、悔棋、认输、终局。</summary>
public sealed partial class GameViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameSession _session;
    /// <summary>
    /// 当前对局（仅程序集内可见，主要供测试读取 id / 手数 / 终局状态）。
    /// 不设为 public：GameSession.ApplyMove 是公开的，外部拿到它就能绕过本类的守卫直接改局面。
    /// </summary>
    internal GameSession Session => _session;
    private readonly EngineService _engine;
    private readonly GameRepository _games;
    private readonly ContentProvider _content;
    private readonly SoundService _sound;
    private CancellationTokenSource? _aiCts;
    private CancellationTokenSource? _slowCts;
    private bool _disposed;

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
    [ObservableProperty] private string _opponentName = "同班同学";
    [ObservableProperty] private string _playerSideText = "红方";
    [ObservableProperty] private string _opponentSideText = "黑方";
    [ObservableProperty] private string _elapsedText = "00:00";

    // ---------------- 保存状态（常驻小字） ----------------
    /// <summary>
    /// 面板上常驻的保存状态。每手走完自动落库，所以正常时一直是「已保存 · 第 N 手」；
    /// 某一手没写进库时变成「这盘暂时存不下来」，并<b>保持到对局结束</b>。
    /// </summary>
    [ObservableProperty] private string _saveStatus = "";
    /// <summary>本局是否有一手没写进数据库。一旦置位就不清除：中间丢过的手不会因为后面写成功而补回来。</summary>
    [ObservableProperty] private bool _saveFailed;

    /// <summary>
    /// 真正写进数据库的手数。与 <see cref="GameSession.MoveCount"/>（内存手数）分开记：
    /// 某手落库失败后内存仍会往前走，只有这个数才代表「库里到底存到第几手」。
    /// </summary>
    private int _persistedMoveCount;

    /// <summary>真正写进库的手数（只读，供测试校验「显示的 N 是已存手数而不是内存手数」）。</summary>
    internal int PersistedMoveCountForTest => _persistedMoveCount;

    /// <summary>按当前状态刷新常驻的保存状态。</summary>
    private void RefreshSaveStatus()
    {
        if (SaveFailed)
        {
            SaveStatus = _content.Get("db_write_fail");
            return;
        }
        // 终局后棋谱已整体落库，不再逐手计数。
        if (_session.IsOver)
        {
            SaveStatus = _content.Get("s2_saved_final");
            return;
        }
        SaveStatus = _session.MoveCount == 0
            ? _content.Get("s2_saved_none")
            : string.Format(_content.Get("s2_saved_n"), _persistedMoveCount);
    }
    // 终局结算面板（类天天象棋的胜负遮罩）
    [ObservableProperty] private bool _showResult;
    [ObservableProperty] private bool _resultIsWin;
    /// <summary>本局是和棋：结算面板用中性色显示标题。</summary>
    [ObservableProperty] private bool _resultIsDraw;
    /// <summary>本局玩家输了。与 <see cref="ResultIsDraw"/> 互斥——和棋不能显示成红色「没赢」。</summary>
    [ObservableProperty] private bool _resultIsLoss;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultReason = "";
    // 提示功能：每局 3 次，后台算最佳着法并高亮，不改变棋局。
    [ObservableProperty] private int _hintRemaining = 3;
    [ObservableProperty] private bool _canHint = true;

    // ---------------- 查看对方走法（第三期） ----------------
    /// <summary>正在查看走法的对方棋子所在格；-1 表示没在查看。</summary>
    private int _inspected = -1;
    private int[] _inspectTargets = [];

    /// <summary>
    /// 当前局面是否允许协议和棋（双方评估差 ≤ 300 厘兵）。只读，供按钮文案与测试使用；
    /// 按钮不禁用——不均衡时照样能点，由 <see cref="OfferDraw"/> 在面板里给出提示。
    /// </summary>
    public bool CanOfferDraw => _session.IsDrawOfferAllowed;

    // ---------------- 推演模式（第二期） ----------------
    /// <summary>推演副本：绝不调用 GameSession.ApplyMove，真实对局不受影响。</summary>
    private Board? _trialBoard;
    /// <summary>推演已走的试走（用于撤销与退出丢弃）。</summary>
    private readonly List<Move> _trialMoves = new();
    /// <summary>推演中的选中格与合法落点。</summary>
    private int _trialSelected = -1;
    private int[] _trialLegalTargets = [];
    private Side _trialSide;

    /// <summary>推演步数上限。</summary>
    public const int MaxTrialSteps = 3;

    [ObservableProperty] private bool _isTrialMode;
    [ObservableProperty] private int _trialStepsLeft = MaxTrialSteps;
    [ObservableProperty] private string _trialStatus = "";

    /// <summary>推演中不能悔真实棋。</summary>
    public bool CanUndoReal => CanUndo && !IsTrialMode;
    partial void OnIsTrialModeChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUndoReal));
        OnPropertyChanged(nameof(CanHintReal));
    }
    public bool CanHintReal => CanHint && !IsTrialMode;
    partial void OnCanUndoChanged(bool value) => OnPropertyChanged(nameof(CanUndoReal));
    partial void OnCanHintChanged(bool value) => OnPropertyChanged(nameof(CanHintReal));

    private readonly System.Diagnostics.Stopwatch _elapsed = System.Diagnostics.Stopwatch.StartNew();
    /// <summary>
    /// 续局前这一局已经花掉的时间（离开过首页 / 跨进程重启）。计时器从 0 重新开始，所以总量 = 这个 + 计时器。
    /// 不接上它，「下几手 → 返回主页 → 继续」就能让对局时间永远不涨，45 分钟的休息阈值形同虚设。
    /// </summary>
    private readonly TimeSpan _previousElapsed;
    /// <summary>这一局到目前为止的总在线时长（含续局前的部分）。</summary>
    private TimeSpan TotalElapsed => _previousElapsed + _elapsed.Elapsed;
    // 对局时间必须由独立定时器每秒驱动；只在走子后的 SyncBoard 里赋值会让数字静止。
    private readonly DispatcherTimer _clock;

    public GameViewModel(MainViewModel main, GameSession session, EngineService engine,
        GameRepository games, ContentProvider content, SoundService sound)
    {
        _main = main;
        _session = session;
        _engine = engine;
        _games = games;
        _content = content;
        _sound = sound;
        _previousElapsed = TimeSpan.FromSeconds(main.PlayedSecondsOfGame(session.Id));
        OpponentName = session.Level.Name;
        PlayerSideText = session.PlayerSide == Side.Red ? "红方" : "黑方";
        OpponentSideText = session.PlayerSide == Side.Red ? "黑方" : "红方";
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => RefreshElapsed();
        _clock.Start();
        RefreshSaveStatus();
        SyncBoard();

        if (_session.SideToMove != _session.PlayerSide) _ = ThinkAndPlayAsync();
    }

    /// <summary>刷新棋盘与侧栏。selection：当前选中的棋子及其合法落点（不传表示未选中）。</summary>
    private void SyncBoard(int selected = -1, int[]? legalTargets = null)
    {
        var playerInCheck = MoveGenerator.IsInCheck(_session.Board, _session.PlayerSide);
        // 将军语音由走子处统一决策（见 PlayMoveCue）：那一步若同时吃子又将军，只说「将军」。
        // 这里只负责棋盘红框标记，不再发声，避免「吃、将军」两个语音排队。
        var king = playerInCheck ? MoveGenerator.FindKing(_session.Board, _session.PlayerSide) : -1;

        // BoardRenderState 不发通知，必须整体替换 Board 才会触发重绘。
        // 推演模式：棋盘显示试走副本，不显示评估分 / 真实 LastMove / 提示，AI 与落库都不触发。
        var source = IsTrialMode && _trialBoard is not null ? _trialBoard : _session.Board;
        Board = new BoardRenderState
        {
            Cells = Enumerable.Range(0, global::ChineseChess.Core.Board.Size).Select(i => source[i]).ToArray(),
            Selected = IsTrialMode ? _trialSelected : selected,
            LegalTargets = IsTrialMode ? _trialLegalTargets : legalTargets ?? [],
            LastMove = IsTrialMode ? null : _session.Moves.Count > 0 ? _session.Moves[^1].Move : null,
            CheckedKing = IsTrialMode ? -1 : king,
            HintMove = IsTrialMode ? null : _currentHint,
            // 查看对方走法：与「选中己方子」互斥。推演中不显示，避免和试走落点混淆。
            Inspected = IsTrialMode ? -1 : _inspected,
            InspectTargets = IsTrialMode ? [] : _inspectTargets,
            IsTrialMode = IsTrialMode,
            TrialLastMove = IsTrialMode && _trialMoves.Count > 0 ? _trialMoves[^1] : null,
            TrialStepsLeft = IsTrialMode ? TrialStepsLeft : 0
        };
        MoveNumber = _session.MoveCount;
        RefreshElapsed();
        UndoRemaining = _session.UndoRemaining;
        CanUndo = !IsThinking && !_session.IsOver && UndoRemaining > 0;
        CanHint = !IsThinking && !_session.IsOver && HintRemaining > 0 && _session.SideToMove == _session.PlayerSide;
        StatusText = IsTrialMode
            ? TrialStatusText()
            : _session.IsOver ? ResultText() : playerInCheck ? _content.Get("s2_check")
            : IsThinking ? _content.Get("s2_thinking") : _content.Get("s2_your_turn");
        // 吃子统计按「走子方」归属，而不是被吃子的颜色：执黑时玩家吃的是红子，按颜色分必然反。
        CapturedByPlayer = string.Join(" ", _session.Moves
            .Where(m => m.Mover == _session.PlayerSide && m.Captured != 0)
            .Select(m => Piece.NameOf(m.Captured)));
        CapturedByAi = string.Join(" ", _session.Moves
            .Where(m => m.Mover != _session.PlayerSide && m.Captured != 0)
            .Select(m => Piece.NameOf(m.Captured)));
    }

    /// <summary>刷新对局时间显示；终局后停表并停掉定时器，数字定格在结束那一刻。</summary>
    private void RefreshElapsed()
    {
        if (_session.IsOver)
        {
            _elapsed.Stop();
            _clock.Stop();
        }
        ElapsedText = FormatElapsed(TotalElapsed);
        // 每 tick 把累计在线时长报给主 VM，供休息阈值判定（不再用 UtcNow - StartedAtUtc）。
        _main.ReportGameplaySeconds((int)TotalElapsed.TotalSeconds);
    }

    /// <summary>已用时间 → MM:SS，超过一小时用 HH:MM:SS。</summary>
    internal static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private string ResultText() => _session.Status.Result switch
    {
        GameResult.RedWin => _session.PlayerSide == Side.Red ? _content.Get("s2_win") : _content.Get("s2_lose"),
        GameResult.BlackWin => _session.PlayerSide == Side.Black ? _content.Get("s2_win") : _content.Get("s2_lose"),
        _ => _session.Status.Reason == GameEndReason.Stalemate ? _content.Get("s2_stalemate") : _content.Get("s2_draw")
    };

    /// <summary>
    /// 点击棋盘格。判定逻辑在 <see cref="BoardClickResolver"/>（Core 层，有回归测试）：
    /// 先判合法落点，再判取消 / 切换，保证走向空格的着法不会被当成「取消选中」。
    /// <para>点对方棋子只查看它的走法（紫色虚线），不落子；已选中己方子时点可吃的对方子仍然是吃子。</para>
    /// </summary>
    public void OnCellClicked(int index)
    {
        if (IsTrialMode) { TrialClick(index); return; }
        if (IsThinking || _session.IsOver) return;
        if (_session.SideToMove != _session.PlayerSide) return;

        var click = BoardClickResolver.Resolve(_session.Board, _session.PlayerSide, Board.Selected, Board.LegalTargets, index, allowInspect: true);
        switch (click.Action)
        {
            case BoardClickAction.Move:
                ClearInspect();
                ApplyPlayerMove(click.Move!.Value);
                break;
            case BoardClickAction.Select:
                // 选中己方子：查看对方走法的标记必须清掉，两种高亮不能同时存在。
                ClearInspect();
                SelectPiece(index, click.LegalTargets!);
                break;
            case BoardClickAction.Deselect:
                ClearInspect();
                SyncBoard();
                Hint = "";
                break;
            case BoardClickAction.Inspect:
                // 只显示，不动棋局。对方子走不了时也选中它并提示，让孩子知道「这个子被憋住了」。
                _inspected = index;
                _inspectTargets = click.LegalTargets ?? [];
                SyncBoard();
                Hint = _inspectTargets.Length == 0 ? _content.Get("s2_inspect_none") : "";
                break;
            default:
                // 无选中时点空格。
                ClearInspect();
                SyncBoard();
                Hint = "点你自己的棋子";
                break;
        }
    }

    /// <summary>清掉「查看对方走法」标记（走子 / 选中己方子 / 取消 / 开新局时调用）。</summary>
    private void ClearInspect()
    {
        _inspected = -1;
        _inspectTargets = [];
    }

    private void SelectPiece(int index, int[] targets)
    {
        if (targets.Length == 0) { Hint = "这个子走不了"; return; }
        SyncBoard(index, targets);
        Hint = "";
    }

    /// <summary>
    /// 走子音效统一决策：将军优先于吃子——这一步若让对方被将，只播「将军」语音，
    /// 不播「吃」；终局让位给胜负音效；其余按有无吃子播报。
    /// </summary>
    private void PlayMoveCue(Board boardAfter, Side moverSide, bool captured)
    {
        if (_session.IsOver) return;
        var opponent = Piece.Opponent(moverSide);
        var givesCheck = MoveGenerator.IsInCheck(boardAfter, opponent);
        if (givesCheck) _sound.Play(SoundService.Cue.Check);
        else if (captured) _sound.Play(SoundService.Cue.Capture);
        else _sound.Play(SoundService.Cue.Move);
    }

    // ==================== 推演模式 ====================

    private string TrialStatusText()
    {
        if (TrialStepsLeft <= 0) return _content.Get("s2_trial_exhausted");
        return string.Format(_content.Get("s2_trial_steps"), TrialStepsLeft);
    }

    /// <summary>
    /// 进入推演：从当前真实局面克隆一份副本。L3/L4 不自动关闭——归档稿的「自动关闭」口径已作废，
    /// 必须由孩子自己点「退出推演」。
    /// </summary>
    [RelayCommand]
    private void EnterTrial()
    {
        if (IsThinking || _session.IsOver || IsTrialMode) return;
        _currentHint = null;
        _trialBoard = _session.Board.Clone();
        _trialSide = _session.SideToMove;
        _trialMoves.Clear();
        _trialSelected = -1;
        _trialLegalTargets = [];
        TrialStepsLeft = MaxTrialSteps;
        IsTrialMode = true;
        TrialStatus = TrialStatusText();
        Hint = _content.Get("s2_trial_entered");
        SyncBoard();
    }

    /// <summary>退出推演：丢弃全部试走，恢复真实局面。真实对局一步都没动过。</summary>
    [RelayCommand]
    private void ExitTrial()
    {
        if (!IsTrialMode) return;
        IsTrialMode = false;
        _trialBoard = null;
        _trialMoves.Clear();
        _trialSelected = -1;
        _trialLegalTargets = [];
        TrialStepsLeft = MaxTrialSteps;
        TrialStatus = "";
        Hint = _content.Get("s2_trial_exited");
        SyncBoard();
    }

    /// <summary>撤销上一步试走（不消耗真实悔棋次数）。</summary>
    [RelayCommand]
    private void UndoTrialStep()
    {
        if (!IsTrialMode || _trialBoard is null || _trialMoves.Count == 0) return;
        var last = _trialMoves[^1];
        _trialMoves.RemoveAt(_trialMoves.Count - 1);
        var captured = _trialCaptured.Pop();
        MoveGenerator.UnmakeMove(_trialBoard, last, captured);
        _trialSide = Piece.Opponent(_trialSide);
        TrialStepsLeft++;
        _trialSelected = -1;
        _trialLegalTargets = [];
        TrialStatus = TrialStatusText();
        SyncBoard();
    }

    /// <summary>推演点击：选中 / 落子都只在副本上。</summary>
    private void TrialClick(int index)
    {
        if (_trialBoard is null) return;
        if (TrialStepsLeft <= 0) { Hint = _content.Get("s2_trial_exhausted"); return; }

        var click = BoardClickResolver.Resolve(_trialBoard, _trialSide, _trialSelected, _trialLegalTargets, index);
        switch (click.Action)
        {
            case BoardClickAction.Move:
                ApplyTrialMove(click.Move!.Value);
                break;
            case BoardClickAction.Select:
                if (click.LegalTargets!.Length == 0) { Hint = "这个子走不了"; return; }
                _trialSelected = index;
                _trialLegalTargets = click.LegalTargets;
                SyncBoard();
                Hint = "";
                break;
            case BoardClickAction.Deselect:
                _trialSelected = -1;
                _trialLegalTargets = [];
                SyncBoard();
                Hint = "";
                break;
            default:
                Hint = "点你自己的棋子";
                break;
        }
    }

    /// <summary>拖拽松手：从 from 拖到 to。与点击走子共用同一套合法性判定。</summary>
    public void OnDragDropped((int From, int To) drop)
    {
        var (from, to) = drop;
        if (!IsTrialMode || _trialBoard is null || TrialStepsLeft <= 0) return;
        var targets = BoardClickResolver.LegalTargetsFrom(_trialBoard, _trialSide, from);
        if (targets.Length == 0 || !targets.Contains(to)) { Hint = "这样走不了"; return; }
        ApplyTrialMove(new Move((byte)from, (byte)to));
    }

    private void ApplyTrialMove(Move move)
    {
        if (_trialBoard is null) return;
        var captured = MoveGenerator.MakeMove(_trialBoard, move);
        _trialMoves.Add(move);
        _trialCaptured.Push(captured);
        _trialSide = Piece.Opponent(_trialSide);
        TrialStepsLeft--;
        _trialSelected = -1;
        _trialLegalTargets = [];
        TrialStatus = TrialStatusText();
        Hint = TrialStepsLeft <= 0 ? _content.Get("s2_trial_exhausted") : "";
        SyncBoard();
    }

    private readonly Stack<sbyte> _trialCaptured = new();

    /// <summary>推演当前局面（只读，供测试校验「副本与真实局面独立」）。</summary>
    internal Board? TrialBoardForTest => _trialBoard;
    internal int TrialMoveCountForTest => _trialMoves.Count;

    private void ApplyPlayerMove(Move move)
    {
        _currentHint = null;   // 走了新棋，旧提示作废
        var before = Evaluation.Evaluate(_session.Board, Side.Red);
        var afterBoard = _session.Board.Clone();
        var captured = MoveGenerator.MakeMove(afterBoard, move);
        var after = Evaluation.Evaluate(afterBoard, Side.Red);
        _ = captured;

        var status = _session.ApplyMove(move, before, after);
        // 落库失败只提示、不中断对局：early-return 会让「轮到 AI 但 AI 永不思考」卡死棋盘。
        TryAppendMove(_session.Id, _session.Moves[^1]);
        // 这步若将军：只说「将军」，不再说「吃」；否则按有无吃子播报。
        PlayMoveCue(afterBoard, moverSide: _session.PlayerSide, captured != 0);
        SyncBoard();
        Hint = "";

        if (status.IsOver) { Finish(); return; }
        _ = ThinkAndPlayAsync();
    }

    private async Task ThinkAndPlayAsync()
    {
        var thinkStarted = DateTime.UtcNow;   // 保证对手「想」至少 1 秒，走棋不突兀
        _aiCts?.Cancel();
        // 捕获本次搜索自己的令牌：await 之后实例字段可能已被新一轮搜索替换，
        // 用旧延续去读 _aiCts 会误判取消状态，甚至把过期着法落到新局面上。
        var cts = new CancellationTokenSource();
        _aiCts = cts;
        IsThinking = true;
        CanUndo = false;
        StatusText = _content.Get("s2_thinking");

        // 3 秒后提示「他想了很久…」；用同一个 CTS 配对取消与释放。
        _slowCts?.Dispose();
        var slowCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        _slowCts = slowCts;
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000, slowCts.Token).ContinueWith(_ => { });
            if (!slowCts.IsCancellationRequested)
                EngineService.PostToUi(() => { if (IsThinking) StatusText = _content.Get("ai_slow"); });
        });

        try
        {
            var snapshot = _session.Board.Clone();
            var result = await _engine.FindBestMoveAsync(snapshot, _session.SideToMove, _session.Level, cts.Token);
            // 低难度引擎算得太快（几百毫秒），补足到 1 秒再落子，孩子才看得清对方「在想」。
            var elapsed = DateTime.UtcNow - thinkStarted;
            if (elapsed < TimeSpan.FromSeconds(1))
                await Task.Delay(TimeSpan.FromSeconds(1) - elapsed, cts.Token);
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
                    TryAppendMove(_session.Id, _session.Moves[^1]);
                    // AI 走子同理：将军优先于吃子语音。
                    PlayMoveCue(afterBoard, moverSide: Piece.Opponent(_session.PlayerSide), cap != 0);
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

        var record = _main.FinishGame(_session, out var saved);
        _finishedGameId = record.Id;
        ShowResult = true;
        // 胜 / 负 / 和三档互斥，结算面板各用一种颜色。
        ResultIsDraw = _session.Status.Result == GameResult.Draw;
        ResultIsWin = !ResultIsDraw && (_session.Status.Result == GameResult.RedWin) == (_session.PlayerSide == Side.Red);
        ResultIsLoss = !ResultIsDraw && !ResultIsWin;
        ResultTitle = ResultText();
        ResultReason = _session.Status.Reason switch
        {
            GameEndReason.Checkmate => "把对方将住了",
            GameEndReason.Stalemate => "对方没子可走了",
            GameEndReason.Resign => "这盘认输了",
            GameEndReason.DrawAgreed => "你们商量好，这盘算和棋",
            GameEndReason.Repetition => "三次重复局面",
            GameEndReason.SixtyMoves => "太久没吃子",
            GameEndReason.InsufficientMaterial => "两边都只剩下将士象",
            _ => "这盘结束了"
        };
        // 终局落库失败才算失败；进行中已经存不下来的局，不能在这里被覆盖成「已保存」。
        if (!saved) SaveFailed = true;
        RefreshSaveStatus();
        _clock.Stop();
    }

    private Guid _finishedGameId;
    private Move? _currentHint;   // 当前提示着法；走子或悔棋后清除

    /// <summary>结算面板「看复盘」：先收起遮罩，再交给主 VM 切页（状态机在那时转移）。</summary>
    [RelayCommand]
    private void GoReview()
    {
        ShowResult = false;
        if (_finishedGameId != Guid.Empty) _main.ShowReview(_finishedGameId);
    }

    /// <summary>结算面板「回首页」：终局经复盘/休息流程由主 VM 统一处理。</summary>
    [RelayCommand]
    private void ResultExit() => ExitGame();

    /// <summary>
    /// 提示：每局 3 次。后台用当前难度引擎算一步好棋，只在棋盘上高亮，不替玩家走。
    /// 高亮持续到玩家走棋 / 悔棋 / 重开为止。
    /// </summary>
    [RelayCommand]
    private async Task GiveHintAsync()
    {
        if (!CanHint || IsTrialMode) return;
        CanHint = false;
        HintRemaining--;
        OnPropertyChanged(nameof(HintRemaining));
        Hint = "看看绿色的子，想想怎么走…";
        StatusText = "正在想个好走法…";

        var cts = new CancellationTokenSource();
        var moveCountAtRequest = _session.MoveCount;   // 计算期间若玩家走了棋，旧提示作废
        try
        {
            var snapshot = _session.Board.Clone();
            // 提示必须用无噪声、无失误注入的分析档：对局档位（小师弟 60% / 同班同学 35%）
            // 会按设计走出坏棋，拿来当「好走法」推荐会直接教坏孩子。
            var result = await _engine.FindBestMoveAsync(snapshot, _session.SideToMove, AiLevel.Hint, cts.Token);
            if (!_disposed && !cts.IsCancellationRequested && _session.MoveCount == moveCountAtRequest && result.BestMove != default)
            {
                var legal = new List<Move>(64);
                MoveGenerator.GenerateLegalMoves(_session.Board, _session.SideToMove, legal);
                var chosen = legal.Contains(result.BestMove) ? result.BestMove : legal.FirstOrDefault();
                if (chosen != default)
                {
                    _currentHint = chosen;
                    SyncBoard();
                    Hint = $"试试：{Notation.Square(chosen.From)} → {Notation.Square(chosen.To)}";
                    StatusText = "轮到你走";
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            cts.Dispose();
            if (!_disposed) SyncBoard();
        }
    }

    [RelayCommand]
    private void RequestUndo()
    {
        if (IsTrialMode) { Hint = _content.Get("s2_trial_blocked"); return; }
        ShowUndoReason = true;
    }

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
        _currentHint = null;   // 悔棋后局面变了，旧提示作废
        var r = (UndoReason)n;
        IReadOnlyList<MoveRecord> removed;
        try
        {
            // 内存回退先做；终局/次数用完/无可悔棋等会在这里抛出，直接提示并中止。
            removed = _session.Undo(r);
        }
        catch (InvalidOperationException ex)
        {
            Hint = ex.Message;
            return;
        }
        catch (ArgumentException ex)
        {
            Hint = ex.Message;
            return;
        }

        // 落库单独兜底：库写失败不能让内存回退白做，也不能把异常抛到 UI 线程。
        // 此时内存已回退、库未回退，提示用户这一手没记进库，后续落库仍按内存手数继续。
        try
        {
            // 第二个参数就是回退后的手数（Undo 内部 SET move_count = $ply），成功后库里与内存重新一致。
            _games.Undo(_session.Id, _session.MoveCount, r, DateTime.UtcNow);
            _persistedMoveCount = _session.MoveCount;
            RefreshSaveStatus();
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "悔棋落库失败");
            // 内存已回退、库没回退：从这一刻起库里与实际对局不一致，按「存不下来」处理并保持到对局结束。
            SaveFailed = true;
            RefreshSaveStatus();
        }
        _ = removed;
        SyncBoard();
        // 执黑悔棋后轮到 AI（Red）走；不重新触发就会永远卡在「他正在想…」之前的空档。
        if (!_session.IsOver && _session.SideToMove != _session.PlayerSide)
            _ = ThinkAndPlayAsync();
    }

    [RelayCommand]
    private void CancelUndo() => ShowUndoReason = false;

    /// <summary>
    /// 结束并重新开局：这一盘**按认输结束**（不管多少手），再走正常的结算 → 复盘 → 休息流程。
    /// <para>
    /// 和「返回主页」的区别：返回主页是保留对局、以后能接着下；这里是明确放弃这一盘。
    /// 不能直接 StartNewGame——Playing 状态下状态机禁止开新局，且会绕过休息硬锁。
    /// </para>
    /// </summary>
    [RelayCommand]
    private void Restart()
    {
        ExitTrial();
        _aiCts?.Cancel();
        _session.Resign();
        Finish();
    }

    [RelayCommand]
    private void Resign()
    {
        ExitTrial();
        _aiCts?.Cancel();
        _session.Resign();
        Finish();
    }

    /// <summary>
    /// 提出和棋。只有局面均衡（双方评估差 ≤ 300 厘兵）对方才同意；否则对局继续并在面板内提示。
    /// <para>
    /// 不弹窗、不禁用按钮：孩子随时能点，点完立刻知道结果。和棋与胜负一样走 <see cref="Finish"/>，
    /// 正常落库、进复盘、计入休息累计的一局。
    /// </para>
    /// </summary>
    [RelayCommand]
    private void OfferDraw()
    {
        if (IsTrialMode) { Hint = _content.Get("s2_trial_blocked"); return; }
        if (IsThinking || _session.IsOver) return;
        if (_session.SideToMove != _session.PlayerSide) return;

        ClearInspect();
        switch (_session.OfferDraw())
        {
            case GameSession.DrawOfferResult.Accepted:
                Finish();
                break;
            case GameSession.DrawOfferResult.Declined:
                Hint = _content.Get("s2_draw_declined");
                SyncBoard();
                break;
        }
    }

    [RelayCommand]
    private void ExitGame()
    {
        ExitTrial();
        _aiCts?.Cancel();
        // 已终局：结算面板上的「回首页」也要经过休息判断，不能直接 ShowHome 绕过强制休息。
        if (_session.IsOver)
        {
            ShowResult = false;
            if (_finishedGameId != Guid.Empty) _main.ShowReview(_finishedGameId);
            else _main.ApplyRestDecision(notice: null);
            return;
        }

        // 未终局：对局原样保留（什么都不删、不判负），回首页后可以「继续上次对局」。
        // 这一次离开不结算休息累计——对局还没结束，等它真正结束时再结算，避免同一局被算两次。
        // 但已花的时间要记下来，续局时接上，否则「下几手就返回再继续」能把 45 分钟阈值绕过去。
        ClearInspect();
        _main.LeaveGameKeepingResumable(_session.Id, (int)TotalElapsed.TotalSeconds);
    }

    /// <summary>
    /// 落库一手。失败时置位 <see cref="SaveFailed"/>（常驻小字随之变成「存不下来」）并返回 false，不抛异常炸掉对局页。
    /// 调用方不据此中断对局：跳过 AI 思考会让棋盘卡死，比「这一手没记进库」严重得多。
    /// </summary>
    private bool TryAppendMove(Guid gameId, MoveRecord move)
    {
        try
        {
            _games.AppendMove(gameId, move);
            // 只有「紧接在已存序列之后」的一手才让已存手数前进。中间若有一手没存上，
            // 后面的手即使写成功，库里也是缺了一块的，计数必须停住，不能追平内存手数把缺口盖掉。
            if (move.Ply == _persistedMoveCount) _persistedMoveCount = move.Ply + 1;
            RefreshSaveStatus();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "落库失败");
            // 置位后不再清除：中间丢掉的手不会因为后面写成功而补回来，必须让孩子 / 家长一直看得到。
            SaveFailed = true;
            RefreshSaveStatus();
            return false;
        }
    }

    public override void Dispose()
    {
        _disposed = true;
        _clock.Stop();
        _aiCts?.Cancel();
        _slowCts?.Cancel();
        _aiCts?.Dispose();
        _slowCts?.Dispose();
        _aiCts = null;
        _slowCts = null;
        base.Dispose();
    }
}
