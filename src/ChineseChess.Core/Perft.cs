namespace ChineseChess.Core;

/// <summary>
/// perft：统计指定深度下的合法走法总数，用于验证走法生成的正确性。
/// 这是规则层的金标准——比「我自己下几盘看看」可靠得多。
/// </summary>
public static class Perft
{
    /// <summary>统计该方在 <paramref name="depth"/> 层内的合法走法总数。</summary>
    public static long Count(Board board, Side side, int depth)
    {
        if (depth <= 0) return 1;

        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, moves);

        if (depth == 1) return moves.Count;

        long nodes = 0;
        var opponent = Piece.Opponent(side);

        foreach (var move in moves)
        {
            var captured = MoveGenerator.MakeMove(board, move);
            nodes += Count(board, opponent, depth - 1);
            MoveGenerator.UnmakeMove(board, move, captured);
        }

        return nodes;
    }

    /// <summary>
    /// 分治统计：返回每个根走法对应的子节点数。
    /// perft 对不上时用它逐根对比参考实现，锁定是哪个棋子/哪个边界出错。
    /// </summary>
    public static List<(Move Move, long Nodes)> Divide(Board board, Side side, int depth)
    {
        var result = new List<(Move, long)>();
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, moves);

        var opponent = Piece.Opponent(side);

        foreach (var move in moves)
        {
            var captured = MoveGenerator.MakeMove(board, move);
            var nodes = depth <= 1 ? 1 : Count(board, opponent, depth - 1);
            MoveGenerator.UnmakeMove(board, move, captured);
            result.Add((move, nodes));
        }

        return result;
    }
}
