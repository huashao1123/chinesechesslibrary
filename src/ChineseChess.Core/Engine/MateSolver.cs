namespace ChineseChess.Core.Engine;

/// <summary>杀棋求解结果。</summary>
public sealed record MateSolution(bool Exists, int MinPlies, IReadOnlyList<Move> PrincipalVariation, int SolutionCount);

/// <summary>
/// 强制 mate 搜索（区别于评估型 Search）：判断是否存在 ≤N 步杀、最短步数、解的数量。
/// 用于杀法题库校验流水线（§5.8.3）。
/// </summary>
public sealed class MateSolver
{
    /// <summary>
    /// 求解：进攻方先走，能否在 <paramref name="maxPlies"/> 半回合内取胜。
    /// <para>进攻方先走且最后一步也由进攻方走，所以 maxPlies 必须为奇数；偶数直接返回无解。</para>
    /// <para>
    /// <paramref name="countStalemate"/> 默认 false：题库里的「N 步杀」要求将死，
    /// 困毙不计入，否则会把非将死首手算成解，破坏既有题库的唯一性。
    /// 纯规则分析（中国象棋困毙判负）可显式传 true。
    /// </para>
    /// </summary>
    public MateSolution Solve(Board board, Side attacker, int maxPlies, bool countStalemate = false)
    {
        if (maxPlies <= 0 || maxPlies % 2 == 0) return new MateSolution(false, 0, [], 0);

        var solutions = new List<List<Move>>();
        var defender = Piece.Opponent(attacker);

        for (var plies = 1; plies <= maxPlies; plies += 2)
        {
            solutions.Clear();
            FindForcedMate(board, attacker, defender, plies, new List<Move>(), solutions, countStalemate);
            if (solutions.Count > 0)
            {
                var best = solutions[0];
                return new MateSolution(true, plies, best, solutions.Count);
            }
        }

        return new MateSolution(false, 0, [], 0);
    }

    /// <summary>进攻方走：存在一手使防守方在剩余 ply 内无论怎么走都被将死。</summary>
    private bool FindForcedMate(Board board, Side attacker, Side defender, int plies,
        List<Move> pv, List<List<Move>> solutions, bool countStalemate)
    {
        if (plies <= 0) return false;

        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, attacker, moves);
        var any = false;

        foreach (var move in moves)
        {
            var captured = MoveGenerator.MakeMove(board, move);
            pv.Add(move);

            bool forced;
            if (plies == 1)
            {
                var status = Referee.Evaluate(board, defender);
                var attackerWon = status.Result == (attacker == Side.Red ? GameResult.RedWin : GameResult.BlackWin);
                forced = attackerWon &&
                         (status.Reason == GameEndReason.Checkmate ||
                          (countStalemate && status.Reason == GameEndReason.Stalemate));
            }
            else
            {
                forced = DefenderAllLost(board, attacker, defender, plies - 1, pv, solutions, countStalemate);
            }

            if (forced)
            {
                any = true;
                if (solutions.Count < 8) solutions.Add(new List<Move>(pv));
            }
            pv.RemoveAt(pv.Count - 1);
            MoveGenerator.UnmakeMove(board, move, captured);
        }
        return any;
    }

    /// <summary>防守方层面：防守方所有应招都导致进攻方在剩余 ply 内取胜。</summary>
    private bool DefenderAllLost(Board board, Side attacker, Side defender, int plies,
        List<Move> pv, List<List<Move>> solutions, bool countStalemate)
    {
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, defender, moves);
        // 防守方无棋可走时已经终局；是否算胜取决于调用方的口径。
        if (moves.Count == 0) return countStalemate;

        foreach (var reply in moves)
        {
            var captured = MoveGenerator.MakeMove(board, reply);
            pv.Add(reply);
            // 用局部列表判定该防守分支是否真的被杀；只有全部防守都被杀才算成功。
            var branch = new List<List<Move>>();
            var ok = FindForcedMate(board, attacker, defender, plies - 1, pv, branch, countStalemate);
            pv.RemoveAt(pv.Count - 1);
            MoveGenerator.UnmakeMove(board, reply, captured);
            if (!ok) return false;            // 有一个防守逃脱 → 不是强制杀
            // 所有防守都被杀才把该分支的解并入总表。
            foreach (var s in branch)
                if (solutions.Count < 8) solutions.Add(s);
        }
        return true;
    }

    /// <summary>
    /// 从任意走子方出发，判断进攻方能否在 <paramref name="maxPlies"/> 半回合内强制取胜。
    /// 与 <see cref="Solve"/> 不同：允许剩余半回合为偶数（此时由防守方先走），供题库校验多步杀的首手使用。
    /// </summary>
    public bool CanForceWinWithin(Board board, Side sideToMove, Side attacker, int maxPlies,
        bool countStalemate = false)
    {
        if (maxPlies <= 0) return false;

        if (sideToMove == attacker)
        {
            // 攻方最后一步必须落在奇数 ply 上；偶数上限收敛到 maxPlies-1。
            var limit = maxPlies % 2 == 1 ? maxPlies : maxPlies - 1;
            return limit > 0 && Solve(board, attacker, limit, countStalemate).Exists;
        }

        // 防守方先走：每一种应招都必须被攻方在剩余 ply 内取胜。
        var replies = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, sideToMove, replies);
        if (replies.Count == 0) return countStalemate;

        foreach (var reply in replies)
        {
            var captured = MoveGenerator.MakeMove(board, reply);
            var ok = CanForceWinWithin(board, attacker, attacker, maxPlies - 1, countStalemate);
            MoveGenerator.UnmakeMove(board, reply, captured);
            if (!ok) return false;
        }
        return true;
    }
}
