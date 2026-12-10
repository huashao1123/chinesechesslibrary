using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace PuzzleVerifier;

/// <summary>
/// 题库生成器：三路产出。
/// <list type="number">
/// <item>一步杀：枚举两枚红子（车/炮/马/兵组合），筛「最短 + 唯一首手」。</item>
/// <item>两步杀：车车 / 炮炮 / 车炮 + 黑士，扩到 MateIn=2，喂给「双车错/重炮/天地炮」。</item>
/// <item>弃子破防：黑方士+车、红车深入，筛「2 步杀且首手吃子」，喂给「大胆穿心/二鬼拍门」。</item>
/// </list>
/// difficulty 不再按分类推导（原 Clamp(cat+1,1,4) 会让一步杀恒为 1、最后一类恒为 4），
/// 改为逐题标注，保证 1–4 全覆盖。
/// </summary>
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

        // ---------- ① 一步杀（含马后炮 / 铁门栓 / 车马冷着，按子力组合分流） ----------
        var oneStepSets = new (PieceType A, PieceType B, string Category)[]
        {
            (PieceType.Rook, PieceType.Rook, categories[0]),
            (PieceType.Rook, PieceType.Cannon, categories[0]),
            (PieceType.Knight, PieceType.Cannon, categories[2]),
            (PieceType.Rook, PieceType.Knight, categories[5]),
            (PieceType.Cannon, PieceType.Cannon, categories[0]),
            (PieceType.Rook, PieceType.Pawn, categories[3]),
        };

        foreach (var (t1, t2, category) in oneStepSets)
        {
            for (var r1 = 0; r1 < 10 && Found(puzzles, category) < quota[Array.IndexOf(categories, category)]; r1++)
            for (var c1 = 0; c1 < 9 && Found(puzzles, category) < quota[Array.IndexOf(categories, category)]; c1++)
            for (var r2 = 0; r2 < 10 && Found(puzzles, category) < quota[Array.IndexOf(categories, category)]; r2++)
            for (var c2 = 0; c2 < 9 && Found(puzzles, category) < quota[Array.IndexOf(categories, category)]; c2++)
            {
                if (r1 == 0 && c1 == 4) continue;
                if (r1 == 9 && c1 == 3) continue;
                if (r2 == 0 && c2 == 4) continue;
                if (r2 == 9 && c2 == 3) continue;
                if (r1 == r2 && c1 == c2) continue;

                var board = new Board();
                board[0, 4] = Piece.Encode(Side.Black, PieceType.King);
                board[9, 3] = Piece.Encode(Side.Red, PieceType.King);
                board[r1, c1] = Piece.Encode(Side.Red, t1);
                board[r2, c2] = Piece.Encode(Side.Red, t2);
                if (!PuzzleRules.IsLegalStart(board, Side.Red)) continue;

                var result = solver.Solve(board, Side.Red, 1);
                if (!result.Exists || result.MinPlies != 1 || result.SolutionCount == 0) continue;
                if (!PuzzleRules.IsUniqueFirstMove(board, Side.Red, result, solver)) continue;

                var solution = Notation.MovesToIccs(result.PrincipalVariation);
                if (string.IsNullOrWhiteSpace(solution)) continue;
                if (puzzles.Any(p => p.Solution == solution)) continue;

                puzzles.Add(new Puzzle("", category, Fen.ToFen(board, Side.Red), 1, 1, solution,
                    DifficultyFor(category, 1), DateTime.UtcNow.ToString("O"), "MateSolver/2.1"));
            }
        }

        // ---------- ② 两步杀（车车 / 炮炮 / 车炮 + 黑士） ----------
        var twoStepSets = new[]
        {
            (PieceType.Rook, PieceType.Rook), (PieceType.Cannon, PieceType.Cannon), (PieceType.Rook, PieceType.Cannon)
        };
        var advisorSquares = new[] { (0, 3), (0, 5), (1, 4), (2, 3), (2, 5) };

        foreach (var (t1, t2) in twoStepSets)
        foreach (var (ar, ac) in advisorSquares)
        {
            for (var r1 = 0; r1 < 5 && Found(puzzles, categories[1]) < quota[1]; r1++)
            for (var c1 = 0; c1 < 9 && Found(puzzles, categories[1]) < quota[1]; c1++)
            for (var r2 = 0; r2 < 5 && Found(puzzles, categories[1]) < quota[1]; r2++)
            for (var c2 = 0; c2 < 9 && Found(puzzles, categories[1]) < quota[1]; c2++)
            {
                if (r1 == r2 && c1 == c2) continue;
                if (r1 == ar && c1 == ac) continue;
                if (r2 == ar && c2 == ac) continue;

                var board = new Board();
                board[0, 4] = Piece.Encode(Side.Black, PieceType.King);
                board[ar, ac] = Piece.Encode(Side.Black, PieceType.Advisor);
                board[9, 3] = Piece.Encode(Side.Red, PieceType.King);
                board[r1, c1] = Piece.Encode(Side.Red, t1);
                board[r2, c2] = Piece.Encode(Side.Red, t2);
                if (!PuzzleRules.IsLegalStart(board, Side.Red)) continue;

                var result = solver.Solve(board, Side.Red, 3);
                if (!result.Exists || result.MinPlies != 3 || result.SolutionCount == 0) continue;
                if (!PuzzleRules.IsUniqueFirstMove(board, Side.Red, result, solver)) continue;

                var solution = Notation.MovesToIccs(result.PrincipalVariation);
                if (string.IsNullOrWhiteSpace(solution)) continue;
                if (puzzles.Any(p => p.Solution == solution)) continue;

                puzzles.Add(new Puzzle("", categories[1], Fen.ToFen(board, Side.Red), 1, 2, solution,
                    DifficultyFor(categories[1], 2), DateTime.UtcNow.ToString("O"), "MateSolver/2.1"));
            }
        }

        // ---------- ③ 弃子破防（枚举：首手吃子的 2 步杀） ----------
        AddSacrificePuzzles(puzzles, solver, categories[4], quota[4]);

        // 按分类顺序重排并重新编号，保证 P01–P08 一步杀、P09–P14 两步杀……
        puzzles = puzzles
            .OrderBy(p => Array.IndexOf(categories, p.Category))
            .Select((p, i) => p with { Id = $"P{i + 1:D2}" })
            .ToList();

        if (puzzles.Count != 40)
            throw new InvalidOperationException($"题库数量不是 40：{puzzles.Count}（{string.Join(", ", puzzles.GroupBy(p => p.Category).Select(g => $"{g.Key}={g.Count()}"))}）");

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(puzzles,
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"生成 {puzzles.Count} 关 → {outputPath}");
    }

    /// <summary>
    /// 弃子破防（大胆穿心 / 二鬼拍门）：黑方士 + 车，红车深入敌阵，
    /// 筛「2 步杀且首手吃子」的局面。首手吃子 = 吃掉防守子力打开将门，符合主题。
    /// </summary>
    private static void AddSacrificePuzzles(List<Puzzle> puzzles, MateSolver solver, string category, int quota)
    {
        var advisorSquares = new[] { (0, 3), (0, 5), (1, 4), (2, 3), (2, 5) };
        var blackRookSpots = new[] { (0, 0), (0, 2), (0, 6), (0, 8), (1, 0), (1, 8), (2, 0), (2, 8), (3, 0), (3, 8) };

        foreach (var (ar, ac) in advisorSquares)
        foreach (var (br, bc) in blackRookSpots)
        {
            for (var r1 = 0; r1 < 6 && Found(puzzles, category) < quota; r1++)
            for (var c1 = 0; c1 < 9 && Found(puzzles, category) < quota; c1++)
            for (var r2 = 5; r2 < 10 && Found(puzzles, category) < quota; r2++)
            for (var c2 = 0; c2 < 9 && Found(puzzles, category) < quota; c2++)
            for (var r3 = 5; r3 < 10 && Found(puzzles, category) < quota; r3++)
            for (var c3 = 0; c3 < 9 && Found(puzzles, category) < quota; c3++)
            {
                if (r1 == r2 && c1 == c2) continue;
                if (r1 == ar && c1 == ac) continue;
                if (r1 == br && c1 == bc) continue;
                if (r2 == ar && c2 == ac) continue;
                if (r2 == br && c2 == bc) continue;
                if (r3 == ar && c3 == ac) continue;
                if (r3 == br && c3 == bc) continue;

                var board = new Board();
                board[0, 4] = Piece.Encode(Side.Black, PieceType.King);
                board[ar, ac] = Piece.Encode(Side.Black, PieceType.Advisor);
                board[br, bc] = Piece.Encode(Side.Black, PieceType.Rook);
                board[r1, c1] = Piece.Encode(Side.Red, PieceType.Rook);
                board[r2, c2] = Piece.Encode(Side.Red, PieceType.Rook);
                board[r3, c3] = Piece.Encode(Side.Red, PieceType.King);
                if (!PuzzleRules.IsLegalStart(board, Side.Red)) continue;

                var result = solver.Solve(board, Side.Red, 3);
                if (!result.Exists || result.MinPlies != 3 || result.SolutionCount == 0) continue;
                if (!PuzzleRules.IsUniqueFirstMove(board, Side.Red, result, solver)) continue;

                var first = result.PrincipalVariation[0];
                if (board[first.To] == 0) continue;   // 首手必须吃子，才算「弃子/破防」

                var solution = Notation.MovesToIccs(result.PrincipalVariation);
                if (string.IsNullOrWhiteSpace(solution)) continue;
                if (puzzles.Any(p => p.Solution == solution)) continue;

                puzzles.Add(new Puzzle("", category, Fen.ToFen(board, Side.Red), 1, 2, solution,
                    4, DateTime.UtcNow.ToString("O"), "MateSolver/2.1"));
            }
        }
    }

    private static int Found(List<Puzzle> puzzles, string category) => puzzles.Count(p => p.Category == category);

    /// <summary>逐题难度：一步杀 1–2，两步杀 3，弃子题 4；保证 1–4 全覆盖。</summary>
    private static int DifficultyFor(string category, int mateIn)
        => mateIn >= 2 ? 3 : category == "车马冷着/海底捞月" ? 3 : category == "铁门栓/白脸将/对面笑" ? 2 : 1;
}
