using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace PuzzleVerifier;

/// <summary>题库生成器：枚举车/炮/马配合的残局，用 MateSolver 筛出真实一步杀局面。</summary>
internal static class Generator
{
    private sealed record Puzzle(string Id, string Category, string Fen, int SideToMove, int MateIn,
        string Solution, int Difficulty, string VerifiedAt, string VerifiedEngine);

    /// <summary>
    /// 起始局面合法性：两将各一、在九宫、不照面、非走子方不被将。
    /// 枚举出的残局必须满足这些条件，否则题目本身非法。
    /// </summary>
    private static bool IsLegalStart(Board board, Side sideToMove)
    {
        if (MoveGenerator.FindKing(board, Side.Red) < 0) return false;
        if (MoveGenerator.FindKing(board, Side.Black) < 0) return false;

        var redKing = MoveGenerator.FindKing(board, Side.Red);
        var blackKing = MoveGenerator.FindKing(board, Side.Black);
        if (!Board.InPalace(Side.Red, Board.RowOf(redKing), Board.ColOf(redKing))) return false;
        if (!Board.InPalace(Side.Black, Board.RowOf(blackKing), Board.ColOf(blackKing))) return false;

        // 将帅照面：同列且中间无子（IsAttacked 已含此判定，但这里显式检查更清晰）。
        if (Board.ColOf(redKing) == Board.ColOf(blackKing))
        {
            var r1 = Math.Min(Board.RowOf(redKing), Board.RowOf(blackKing));
            var r2 = Math.Max(Board.RowOf(redKing), Board.RowOf(blackKing));
            var clear = true;
            for (var r = r1 + 1; r < r2; r++)
                if (board[r, Board.ColOf(redKing)] != 0) { clear = false; break; }
            if (clear) return false;
        }

        // 非走子方不能已被将军。
        if (MoveGenerator.IsInCheck(board, Piece.Opponent(sideToMove))) return false;
        // 走子方也不能同时被将（局面本身不合法）。
        if (MoveGenerator.IsInCheck(board, sideToMove)) return false;
        return true;
    }

    /// <summary>最短杀是否唯一：首手能达成最短杀的着法必须恰好只有一招。</summary>
    private static bool IsUniqueFirstMove(Board board, Side attacker, MateSolution result, MateSolver solver)
    {
        if (!result.Exists || result.PrincipalVariation.Count == 0) return false;
        var winning = result.PrincipalVariation[0];
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, attacker, moves);
        var count = 0;
        foreach (var m in moves)
        {
            var captured = MoveGenerator.MakeMove(board, m);
            bool wins;
            if (result.MinPlies == 1)
            {
                // 题库口径：N 步杀要求将死，困毙不计入，保证解唯一。
                var status = Referee.Evaluate(board, Piece.Opponent(attacker));
                wins = status.Result == (attacker == Side.Red ? GameResult.RedWin : GameResult.BlackWin)
                       && status.Reason == GameEndReason.Checkmate;
            }
            else
            {
                // 攻方首手之后轮到防守方（剩余 ply 为偶数），用 CanForceWinWithin 求解。
                wins = solver.CanForceWinWithin(board, Piece.Opponent(attacker), attacker, result.MinPlies - 1);
            }
            MoveGenerator.UnmakeMove(board, m, captured);
            if (wins)
            {
                count++;
                if (count > 1) return false;
            }
        }
        return count == 1 && winning != default;
    }

    public static void Generate(string outputPath)
    {
        var solver = new MateSolver();
        var puzzles = new List<Puzzle>();
        var categories = new[]
        {
            "一步杀", "双车错/重炮/天地炮", "马后炮/卧槽马", "铁门栓/白脸将/对面笑",
            "大胆穿心/二鬼拍门", "车马冷着/海底捞月"
        };
        var quota = new[] { 8, 6, 8, 6, 6, 6 };

        // 枚举：黑将在 (0,4)，红帅在 (9,4)，另加两枚红子（车/炮/马组合）；找一步杀。
        // 不同分类用不同子力组合，保证局面多样。
        var pieceSets = new[]
        {
            (PieceType.Rook, PieceType.Rook), (PieceType.Rook, PieceType.Cannon),
            (PieceType.Knight, PieceType.Cannon), (PieceType.Rook, PieceType.Knight),
            (PieceType.Cannon, PieceType.Cannon), (PieceType.Rook, PieceType.Pawn)
        };

        for (var cat = 0; cat < categories.Length && puzzles.Count < 40; cat++)
        {
            var found = 0;
            var (t1, t2) = pieceSets[cat % pieceSets.Length];
            for (var r1 = 0; r1 < 10 && found < quota[cat]; r1++)
            for (var c1 = 0; c1 < 9 && found < quota[cat]; c1++)
            for (var r2 = 0; r2 < 10 && found < quota[cat]; r2++)
            for (var c2 = 0; c2 < 9 && found < quota[cat]; c2++)
            {
                if (r1 == 0 && c1 == 4) continue;      // 黑将位置
                if (r1 == 9 && c1 == 3) continue;      // 红帅位置（错开一列，避免对脸将）
                if (r2 == 0 && c2 == 4) continue;
                if (r2 == 9 && c2 == 3) continue;
                if (r1 == r2 && c1 == c2) continue;

                var board = new Board();
                board[0, 4] = Piece.Encode(Side.Black, PieceType.King);
                board[9, 3] = Piece.Encode(Side.Red, PieceType.King);
                board[r1, c1] = Piece.Encode(Side.Red, t1);
                board[r2, c2] = Piece.Encode(Side.Red, t2);
                if (!IsLegalStart(board, Side.Red)) continue;

                // 候选局面：红方一步杀（最短 + 唯一首手）。
                var result = solver.Solve(board, Side.Red, 1);
                if (!result.Exists || result.MinPlies != 1 || result.SolutionCount == 0) continue;
                if (!IsUniqueFirstMove(board, Side.Red, result, solver)) continue;

                var solution = Notation.MovesToIccs(result.PrincipalVariation);
                if (string.IsNullOrWhiteSpace(solution)) continue;
                if (puzzles.Any(p => p.Solution == solution)) continue;

                var fen = Fen.ToFen(board, Side.Red);
                var id = $"P{puzzles.Count + 1:D2}";
                var difficulty = Math.Clamp(cat + 1, 1, 4);
                puzzles.Add(new Puzzle(id, categories[cat], fen, 1, 1, solution, difficulty,
                    DateTime.UtcNow.ToString("O"), "MateSolver/2.0"));
                found++;
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(puzzles,
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"生成 {puzzles.Count} 关 → {outputPath}");
    }
}
