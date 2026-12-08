using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace PuzzleVerifier;

/// <summary>
/// 题库生成与校验共用的规则判定。Program 与 Generator 曾各写一份，口径一旦漂移，
/// 「生成时通过、校验时失败」或反之都会发生，所以集中在这里。
/// </summary>
internal static class PuzzleRules
{
    /// <summary>按名字取 JSON 属性，兼容 snake_case 与 PascalCase/camelCase（side_to_move ↔ SideToMove）。</summary>
    public static JsonElement Prop(JsonElement e, string name)
    {
        var flat = name.Replace("_", "");
        foreach (var p in e.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name.Replace("_", ""), flat, StringComparison.OrdinalIgnoreCase)) return p.Value;
        }
        throw new KeyNotFoundException(name);
    }

    /// <summary>起始局面合法性：两将各一、在九宫、不照面、双方都不被将。</summary>
    public static bool IsLegalStart(Board board, Side sideToMove)
    {
        var redKing = MoveGenerator.FindKing(board, Side.Red);
        var blackKing = MoveGenerator.FindKing(board, Side.Black);
        if (redKing < 0 || blackKing < 0) return false;
        if (!Board.InPalace(Side.Red, Board.RowOf(redKing), Board.ColOf(redKing))) return false;
        if (!Board.InPalace(Side.Black, Board.RowOf(blackKing), Board.ColOf(blackKing))) return false;

        // 将帅照面：同列且中间无子（IsAttacked 已含此判定，这里显式检查更清晰）。
        if (Board.ColOf(redKing) == Board.ColOf(blackKing))
        {
            var r1 = Math.Min(Board.RowOf(redKing), Board.RowOf(blackKing));
            var r2 = Math.Max(Board.RowOf(redKing), Board.RowOf(blackKing));
            var clear = true;
            for (var r = r1 + 1; r < r2; r++)
                if (board[r, Board.ColOf(redKing)] != 0) { clear = false; break; }
            if (clear) return false;
        }

        return !MoveGenerator.IsInCheck(board, Side.Red) && !MoveGenerator.IsInCheck(board, Side.Black);
    }

    /// <summary>首手解唯一性：能达成最短杀的着法恰好一招。</summary>
    /// <remarks>
    /// 攻方走完首手后轮到防守方，剩余半回合为偶数；Solver.Solve 只接受奇数 ply，
    /// 必须改用 CanForceWinWithin 从防守方视角继续求解，否则所有多步杀都会被误判为「不唯一」。
    /// </remarks>
    public static bool IsUniqueFirstMove(Board board, Side attacker, MateSolution result, MateSolver solver)
    {
        if (!result.Exists || result.PrincipalVariation.Count == 0) return false;
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, attacker, moves);
        var count = 0;
        foreach (var m in moves)
        {
            var captured = MoveGenerator.MakeMove(board, m);
            bool wins;
            if (result.MinPlies == 1)
            {
                var status = Referee.Evaluate(board, Piece.Opponent(attacker));
                // 题库口径：N 步杀要求将死；困毙不计入，否则会破坏题库解的唯一性。
                wins = status.Result == (attacker == Side.Red ? GameResult.RedWin : GameResult.BlackWin)
                       && status.Reason == GameEndReason.Checkmate;
            }
            else
            {
                wins = solver.CanForceWinWithin(board, Piece.Opponent(attacker), attacker, result.MinPlies - 1);
            }
            MoveGenerator.UnmakeMove(board, m, captured);
            if (wins)
            {
                count++;
                if (count > 1) return false;
            }
        }
        return count == 1;
    }
}
