namespace ChineseChess.Core;

/// <summary>闯关中攻方走一手之后的结果。</summary>
public enum PuzzleStepOutcome
{
    /// <summary>不是本题解法的着法：局面不变，记一次失误。</summary>
    WrongMove,
    /// <summary>走对了，防守方已自动应招，继续下一步。</summary>
    DefenderReplied,
    /// <summary>防守方被将死，过关（困毙不算，与题库校验口径一致）。</summary>
    Solved,
    /// <summary>攻方走满 N 手仍未取胜。</summary>
    Failed
}

/// <summary>闯关里实际走出的一手（攻方或防守方自动应招），供界面给出「吃子 / 将军 / 上一步」反馈。</summary>
/// <param name="Move">着法。</param>
/// <param name="Captured">被吃的子（棋盘编码，带颜色符号；0 表示没吃子）。</param>
/// <param name="GivesCheck">走完这一手后，对方处于被将军状态。</param>
/// <param name="ByAttacker">是否由攻方走出（否则是防守方的自动应招）。</param>
public readonly record struct PuzzlePly(Move Move, sbyte Captured, bool GivesCheck, bool ByAttacker);

/// <summary>
/// 杀法题的走子状态机（无 UI）。只接受 <c>solution</c> 里的攻方着法，走对后自动走出题面给的防守应招。
/// <para>步数口径统一为「攻方手数」：<see cref="AttackerMoves"/> 只在攻方落子时 +1，
/// 防守方的自动应招不计入，因此 N 步杀就是攻方走满 N 手。</para>
/// <para>每次 <see cref="TryAttackerMove"/> 之后都会更新 <see cref="LastTurnPlies"/>（这一轮走出的所有半回合）、
/// <see cref="LastMove"/>、<see cref="LastCaptured"/>、<see cref="LastMoveGivesCheck"/> 和 <see cref="CheckedKing"/>，
/// 界面据此显示上一步框、将军红标以及吃子 / 将军提示。</para>
/// </summary>
public sealed class PuzzleSession
{
    private static readonly PuzzlePly[] NoPlies = [];

    private readonly int _mateIn;
    private readonly IReadOnlyList<Move> _solution;
    private readonly Board _board;
    private int _ply;   // 已走的半回合数（攻方 + 防守方），同时是 solution 的下标

    public PuzzleSession(string fen, Side attackerSide, int mateIn, IReadOnlyList<Move> solution)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fen);
        ArgumentNullException.ThrowIfNull(solution);

        _board = Fen.Parse(fen);
        AttackerSide = attackerSide;
        _mateIn = Math.Max(1, mateIn);
        _solution = solution;
        InvalidSolution = !ValidateSolution();
    }

    /// <summary>
    /// 题面解法在当前局面上逐手是否合法。题库损坏或被手改时可能为 true——
    /// 此时不能照单执行（会移动空格上的棋子），直接判失败并提示跳过。
    /// </summary>
    public bool InvalidSolution { get; }

    /// <summary>在副本棋盘上按攻守交替重放解法，逐手校验合法性。</summary>
    private bool ValidateSolution()
    {
        var board = _board.Clone();
        var side = AttackerSide;
        foreach (var move in _solution)
        {
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(board, side, legal);
            if (!legal.Contains(move)) return false;
            MoveGenerator.MakeMove(board, move);
            side = Piece.Opponent(side);
        }
        return true;
    }

    public Board Board => _board;
    public Side AttackerSide { get; }
    public Side DefenderSide => Piece.Opponent(AttackerSide);

    /// <summary>攻方已走的手数（不含防守方应招）。</summary>
    public int AttackerMoves { get; private set; }
    /// <summary>走了不属于解法的着法的次数。</summary>
    public int Mistakes { get; private set; }
    public bool Solved { get; private set; }
    public bool Failed { get; private set; }
    /// <summary>已过关或已判失败：不再接受走子。</summary>
    public bool IsFinished => Solved || Failed;

    /// <summary>最近一次 TryAttackerMove 实际走出的半回合，按先后顺序（攻方一手，若有应招再加防守方一手）。走错时为空。</summary>
    public IReadOnlyList<PuzzlePly> LastTurnPlies { get; private set; } = NoPlies;
    /// <summary>棋盘上最近走过的那一手（含防守方自动应招）；尚未走子时为 null。</summary>
    public Move? LastMove => LastTurnPlies.Count > 0 ? LastTurnPlies[^1].Move : null;
    /// <summary>最近这一轮里有没有吃到子（任一方）。</summary>
    public bool AnyCaptureInLastTurn => LastTurnPlies.Any(p => p.Captured != 0);
    /// <summary>最近这一轮里有没有将军（攻方将军或防守方应招时反将）。</summary>
    public bool AnyCheckInLastTurn => LastTurnPlies.Any(p => p.GivesCheck);
    /// <summary>最近一手走出后对方是否处于被将军状态（防守方应招后通常已解除）。</summary>
    public bool LastMoveGivesCheck => LastTurnPlies.Count > 0 && LastTurnPlies[^1].GivesCheck;

    /// <summary>当前轮到走的一方。</summary>
    public Side SideToMove => _ply % 2 == 0 ? AttackerSide : DefenderSide;

    /// <summary>当前正被将军的将/帅所在格索引；没有被将军时为 -1。</summary>
    public int CheckedKing
    {
        get
        {
            var side = SideToMove;
            return MoveGenerator.IsInCheck(_board, side) ? MoveGenerator.FindKing(_board, side) : -1;
        }
    }

    /// <summary>当前该攻方走的那一手（题面解法的下一手）。</summary>
    public Move? NextExpected
        => _solution.Count > 0 ? (Move?)_solution[Math.Min(_ply, _solution.Count - 1)] : null;

    /// <summary>
    /// 攻方尝试走一手。不是解法着法时不改变局面。
    /// 走满 <c>mateIn</c> 手仍未取胜即判失败，保证界面不会停在「轮到防守方」的死局。
    /// </summary>
    public PuzzleStepOutcome TryAttackerMove(Move move)
    {
        if (IsFinished) return Failed ? PuzzleStepOutcome.Failed : PuzzleStepOutcome.Solved;
        if (InvalidSolution)
        {
            Failed = true;
            return PuzzleStepOutcome.Failed;
        }
        if (NextExpected is not { } expected || move != expected)
        {
            Mistakes++;
            // 局面没变，「上一步」框和上一轮的反馈保持原样，不清空。
            return PuzzleStepOutcome.WrongMove;
        }

        var plies = new List<PuzzlePly>(2);
        PlayPly(move, byAttacker: true, plies);

        if (DefenderIsLost())
        {
            Solved = true;
            LastTurnPlies = plies;
            return PuzzleStepOutcome.Solved;
        }
        // 将死之外的无子可走是「困毙」：按题库口径不算过关。但此时防守方已无合法着法，
        // 题面解法里的应招根本走不出来，硬走就是非法棋——直接判失败，不要让状态机卡在「轮到防守方」。
        var defenderMoves = new List<Move>(16);
        MoveGenerator.GenerateLegalMoves(_board, DefenderSide, defenderMoves);
        if (defenderMoves.Count == 0)
        {
            Failed = true;
            LastTurnPlies = plies;
            return PuzzleStepOutcome.Failed;
        }
        if (AttackerMoves >= _mateIn)
        {
            Failed = true;
            LastTurnPlies = plies;
            return PuzzleStepOutcome.Failed;
        }

        // 防守方自动应招：取题面解法的下一手。解法里没有应招时可走的棋已用尽，按失败处理。
        if (_ply >= _solution.Count)
        {
            Failed = true;
            LastTurnPlies = plies;
            return PuzzleStepOutcome.Failed;
        }
        PlayPly(_solution[_ply], byAttacker: false, plies);
        LastTurnPlies = plies;
        return PuzzleStepOutcome.DefenderReplied;
    }

    private void PlayPly(Move move, bool byAttacker, List<PuzzlePly> plies)
    {
        var captured = MoveGenerator.MakeMove(_board, move);
        _ply++;
        if (byAttacker) AttackerMoves++;
        // 走完后轮到对方：对方被将军即这一手「将军」。
        var givesCheck = MoveGenerator.IsInCheck(_board, Piece.Opponent(byAttacker ? AttackerSide : DefenderSide));
        plies.Add(new PuzzlePly(move, captured, givesCheck, byAttacker));
    }

    /// <summary>
    /// 防守方是否已败。与题库校验器（MateSolver 默认口径）保持一致：只认「将死」，
    /// 困毙不算过关。否则运行时会把困毙当成解、而题库校验认为无解，两边口径不一致。
    /// </summary>
    private bool DefenderIsLost()
    {
        var status = Referee.Evaluate(_board, DefenderSide);
        return status.Reason == GameEndReason.Checkmate;
    }
}

/// <summary>
/// 「将军提示」去重状态机：只在从「未被将军」变为「被将军」的那一刻提示一次。
/// 界面每次刷新都会调用 <see cref="ShouldAlert"/>，同一被将军状态下重复刷新不会再提示。
/// </summary>
public struct CheckAlertTracker
{
    private bool _wasInCheck;
    private bool _initialized;

    /// <summary>当前是否处于被将军状态（上次更新的结果）。</summary>
    public readonly bool IsInCheck => _wasInCheck;

    /// <summary>
    /// 用最新局面更新状态，返回本次是否应给出将军提示。
    /// <paramref name="gameOver"/> 为真时不提示（终局音效 / 文案优先）。
    /// </summary>
    public bool ShouldAlert(bool inCheck, bool gameOver = false)
    {
        var alert = inCheck && (!_initialized || !_wasInCheck) && !gameOver;
        _wasInCheck = inCheck;
        _initialized = true;
        return alert;
    }

    /// <summary>悔棋 / 重开等回到之前的局面时调用：下一次刷新按全新状态判断。</summary>
    public void Reset()
    {
        _wasInCheck = false;
        _initialized = false;
    }
}
