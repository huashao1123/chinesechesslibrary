namespace ChineseChess.Core;

/// <summary>闯关中攻方走一手之后的结果。</summary>
public enum PuzzleStepOutcome
{
    /// <summary>不是本题解法的着法：局面不变，记一次失误。</summary>
    WrongMove,
    /// <summary>走对了，防守方已自动应招，继续下一步。</summary>
    DefenderReplied,
    /// <summary>防守方被将死（或困毙），过关。</summary>
    Solved,
    /// <summary>攻方走满 N 手仍未取胜。</summary>
    Failed
}

/// <summary>
/// 杀法题的走子状态机（无 UI）。只接受 <c>solution</c> 里的攻方着法，走对后自动走出题面给的防守应招。
/// <para>步数口径统一为「攻方手数」：<see cref="AttackerMoves"/> 只在攻方落子时 +1，
/// 防守方的自动应招不计入，因此 N 步杀就是攻方走满 N 手。</para>
/// </summary>
public sealed class PuzzleSession
{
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
        if (NextExpected is not { } expected || move != expected)
        {
            Mistakes++;
            return PuzzleStepOutcome.WrongMove;
        }

        MoveGenerator.MakeMove(_board, move);
        _ply++;
        AttackerMoves++;

        if (DefenderIsLost())
        {
            Solved = true;
            return PuzzleStepOutcome.Solved;
        }
        if (AttackerMoves >= _mateIn)
        {
            Failed = true;
            return PuzzleStepOutcome.Failed;
        }

        // 防守方自动应招：取题面解法的下一手。解法里没有应招时可走的棋已用尽，按失败处理。
        if (_ply >= _solution.Count)
        {
            Failed = true;
            return PuzzleStepOutcome.Failed;
        }
        MoveGenerator.MakeMove(_board, _solution[_ply]);
        _ply++;
        return PuzzleStepOutcome.DefenderReplied;
    }

    private bool DefenderIsLost()
    {
        var status = Referee.Evaluate(_board, DefenderSide);
        return status.Result == (AttackerSide == Side.Red ? GameResult.RedWin : GameResult.BlackWin);
    }
}
