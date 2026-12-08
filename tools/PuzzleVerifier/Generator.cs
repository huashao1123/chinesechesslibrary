using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace PuzzleVerifier;

/// <summary>题库生成器：枚举车/炮/马配合的残局，用 MateSolver 筛出真实一步杀局面。</summary>
internal static class Generator
{
    private sealed record Puzzle(string Id, string Category, string Fen, int SideToMove, int MateIn,
        string Solution, int Difficulty, string VerifiedAt, string VerifiedEngine);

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
                if (!PuzzleRules.IsLegalStart(board, Side.Red)) continue;

                // 候选局面：红方一步杀（最短 + 唯一首手）。
                var result = solver.Solve(board, Side.Red, 1);
                if (!result.Exists || result.MinPlies != 1 || result.SolutionCount == 0) continue;
                if (!PuzzleRules.IsUniqueFirstMove(board, Side.Red, result, solver)) continue;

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
