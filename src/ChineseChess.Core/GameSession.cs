using ChineseChess.Core.Engine;

namespace ChineseChess.Core;

/// <summary>
/// 一局对局的状态：棋盘、走子方、历史、悔棋次数、终局判定。
/// <para>非线程安全——只在 UI 线程变更；传给引擎前先 Clone()。Board 不记录历史，全部由本类维护。</para>
/// </summary>
public sealed class GameSession
{
    public const int MaxUndos = 3;

    private readonly List<MoveRecord> _moves = [];
    private readonly List<UndoEvent> _undoEvents = [];
    private readonly RepetitionTracker _history = new();
    private readonly List<(Board Board, Side SideToMove, RuleContext Context)> _snapshots = [];

    private GameSession(Guid id, AiLevel level, Side playerSide, DateTime startedAtUtc, Board board, Side sideToMove)
    {
        Id = id;
        Level = level;
        PlayerSide = playerSide;
        StartedAtUtc = startedAtUtc;
        Board = board;
        SideToMove = sideToMove;
    }

    public Guid Id { get; }
    public AiLevel Level { get; }
    public Side PlayerSide { get; }
    public DateTime StartedAtUtc { get; }
    public Board Board { get; }
    public Side SideToMove { get; private set; }
    public int HalfmoveClock { get; private set; }
    public int FullmoveNumber { get; private set; } = 1;
    public int MoveCount => _moves.Count;
    public int UndoRemaining => MaxUndos - _undoEvents.Count;
    public GameStatus Status { get; private set; } = new(GameResult.Ongoing, GameEndReason.None);
    public bool IsOver => Status.IsOver;
    public IReadOnlyList<MoveRecord> Moves => _moves;
    public IReadOnlyList<UndoEvent> UndoEvents => _undoEvents;

    public static GameSession StartNew(Guid id, AiLevel level, Side playerSide, DateTime utcNow, string initialFen = Fen.Initial)
    {
        var pos = Fen.ParseFull(initialFen);
        return new GameSession(id, level, playerSide, utcNow, pos.Board, pos.SideToMove)
        {
            HalfmoveClock = pos.HalfmoveClock,
            FullmoveNumber = pos.FullmoveNumber
        };
    }

    /// <summary>当前判定上下文。</summary>
    private RuleContext Context => new(SideToMove, HalfmoveClock, FullmoveNumber, _history);

    /// <summary>走一手。<paramref name="evalBeforeCp"/> / <paramref name="evalAfterCp"/> 均为红方视角静态评估。</summary>
    public GameStatus ApplyMove(Move move, int evalBeforeCp, int evalAfterCp)
    {
        if (IsOver) throw new InvalidOperationException("对局已结束，不能再走子");

        // 合法性校验
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(Board, SideToMove, legal);
        if (!legal.Contains(move))
            throw new ArgumentException("非法着法", nameof(move));

        // 快照（供悔棋重放）
        _snapshots.Add((Board.Clone(), SideToMove, Context));

        var mover = SideToMove;
        var captured = MoveGenerator.MakeMove(Board, move);
        var givesCheck = MoveGenerator.IsInCheck(Board, Piece.Opponent(mover));

        // 半回合钟：本实现按「无吃子」计数，只有吃子才归零；兵/卒移动不归零。
        // 这与 docs/测试用例矩阵.md E6「吃子/兵动重置计数」口径不同：中国象棋的
        // 「六十回合规则」通常按无吃子计，这里沿用无吃子口径，不改规则行为。
        HalfmoveClock = captured != 0 ? 0 : HalfmoveClock + 1;

        if (mover == Side.Black) FullmoveNumber++;

        _moves.Add(new MoveRecord(_moves.Count, move, captured, givesCheck, evalBeforeCp, evalAfterCp, mover));

        var keyAfter = Zobrist.Compute(Board, Piece.Opponent(mover));
        _history.Push(keyAfter, mover, givesCheck);

        SideToMove = Piece.Opponent(mover);
        Status = Referee.Evaluate(Board, SideToMove, Context);
        return Status;
    }

    /// <summary>便捷重载：只走子、不记评估（用于无复盘分析的场景）。</summary>
    public GameStatus ApplyMove(Move move)
        => ApplyMove(move, 0, 0);

    /// <summary>认输：按玩家视角记负。</summary>
    public void Resign()
    {
        if (IsOver) return;
        Status = new GameStatus(
            PlayerSide == Side.Red ? GameResult.BlackWin : GameResult.RedWin,
            GameEndReason.Resign);
    }

    /// <summary>
    /// 协议和棋请求的判定结果。
    /// </summary>
    public enum DrawOfferResult
    {
        /// <summary>对方同意，对局以和棋结束。</summary>
        Accepted,
        /// <summary>局面差距太大，对方不同意和棋，对局继续。</summary>
        Declined,
        /// <summary>对局已结束，请求无效。</summary>
        NotApplicable
    }

    /// <summary>
    /// 局面均衡阈值（厘兵）。双方静态评估差的绝对值不超过它，才视为「势均力敌」、允许协议和棋。
    /// <para>
    /// 300 厘兵约等于一匹马。这是产品口径而不是规则：中国象棋的协议和棋本是双方同意即可，
    /// 没有客观标准；这里给 AI 一个「同意与否」的依据，避免孩子一逆风就点和棋逃掉。
    /// </para>
    /// </summary>
    public const int DrawBalanceLimit = 300;

    /// <summary>
    /// 当前局面是否允许协议和棋：双方静态评估差的绝对值 ≤ <see cref="DrawBalanceLimit"/>。
    /// </summary>
    public bool IsDrawOfferAllowed
        => !IsOver && Math.Abs(Evaluation.Evaluate(Board, Side.Red)) <= DrawBalanceLimit;

    /// <summary>
    /// 向对手提出和棋。只有局面均衡（<see cref="IsDrawOfferAllowed"/>）时对方才同意；
    /// 否则对局继续，返回 <see cref="DrawOfferResult.Declined"/>。
    /// </summary>
    public DrawOfferResult OfferDraw()
    {
        if (IsOver) return DrawOfferResult.NotApplicable;
        if (!IsDrawOfferAllowed) return DrawOfferResult.Declined;
        Status = new GameStatus(GameResult.Draw, GameEndReason.DrawAgreed);
        return DrawOfferResult.Accepted;
    }

    /// <summary>
    /// 悔棋：回退 2 手（AI + 玩家），回到玩家该走的局面。固定 3 次、必选原因、终局后无效。
    /// <para>
    /// 必须有 ≥2 份快照：每手落子前各存一份，回退 2 手就是连续弹出 2 份并把棋盘恢复到
    /// 第 1 份快照的状态（即玩家上一手之前的局面），这样轮到的才是玩家自己。
    /// 只有 1 份快照时（玩家刚走、AI 还没走）回退会停在「AI 该走」的局面，玩家仍然动不了，
    /// 所以直接抛「还没有可悔的棋」。
    /// </para>
    /// </summary>
    public IReadOnlyList<MoveRecord> Undo(UndoReason reason)
    {
        if (IsOver) throw new InvalidOperationException("终局后不能悔棋");
        if (reason == UndoReason.None) throw new ArgumentException("必须选择悔棋原因", nameof(reason));
        if (UndoRemaining <= 0) throw new InvalidOperationException("悔棋次数已用完");
        if (_snapshots.Count < 2) throw new InvalidOperationException("还没有可悔的棋");

        var removed = new List<MoveRecord>();
        for (var i = 0; i < 2; i++)
        {
            var snapshot = _snapshots[^1];
            _snapshots.RemoveAt(_snapshots.Count - 1);

            var last = _moves[^1];
            _moves.RemoveAt(_moves.Count - 1);
            removed.Add(last);

            Board.Clear();
            for (var j = 0; j < Board.Size; j++) Board[j] = snapshot.Board[j];
            SideToMove = snapshot.SideToMove;
            HalfmoveClock = snapshot.Context.HalfmoveClock;
            FullmoveNumber = snapshot.Context.FullmoveNumber;
            _history.Pop();
            // 不做「快照用完就提前 break」：上面已保证至少 2 份快照，循环固定回退 2 手。
            // 若真的只回退 1 手，_history 与 _moves 会不同步，所以宁可让它抛，也不静默留下不一致。
        }

        _undoEvents.Add(new UndoEvent(_moves.Count, reason, DateTime.UtcNow));
        Status = new GameStatus(GameResult.Ongoing, GameEndReason.None);
        return removed;
    }

    /// <summary>
    /// 恢复断点续局前已用掉的悔棋次数。次数只由 UndoEvents 决定，
    /// 快照与重复局面历史已从 moves 重放重建，无需恢复。
    /// </summary>
    public void RestoreUndoHistory(IReadOnlyList<UndoEvent> events)
    {
        _undoEvents.Clear();
        foreach (var e in events) _undoEvents.Add(e);
    }

    /// <summary>导出棋谱（终局或断点续局时落库）。</summary>
    public GameRecord ToGameRecord(string levelName)
    {
        var playerResult = GameResultMapper.ToPlayerResult(Status.Result, PlayerSide);
        return new GameRecord
        {
            Id = Id,
            StartedAtUtc = StartedAtUtc,
            EndedAtUtc = IsOver ? DateTime.UtcNow : null,
            AiLevelIndex = Array.IndexOf(AiLevel.All, Level),
            AiLevelName = levelName,
            PlayerSide = PlayerSide,
            Result = playerResult,
            EndReason = Status.Reason,
            IsComplete = MoveCount >= 10 && IsOver,
            FinalFen = Fen.ToFen(Board, SideToMove, HalfmoveClock, FullmoveNumber),
            Moves = _moves.ToArray(),
            UndoEvents = _undoEvents.ToArray()
        };
    }
}
