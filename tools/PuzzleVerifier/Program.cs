using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace PuzzleVerifier;

/// <summary>题库离线校验工具：存在 N 步杀 / 无更短杀 / 解唯一性 / 终局是将死 / 难度合法。不进 App 包。</summary>
internal static class Program
{
    private sealed record Puzzle(string Id, string Category, string Fen, int SideToMove, int MateIn, string Solution, int Difficulty);

    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--generate")
        {
            Generator.Generate(args.Length > 1 ? args[1] : "puzzles/builtin.json");
            return 0;
        }

        var path = args.Length > 0 ? args[0] : "puzzles/builtin.json";
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"题库不存在：{path}");
            return 1;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var puzzles = doc.RootElement.EnumerateArray()
            .Select(e => new Puzzle(
                PuzzleRules.Prop(e,"id").GetString()!,
                PuzzleRules.Prop(e,"category").GetString()!,
                PuzzleRules.Prop(e,"fen").GetString()!,
                PuzzleRules.Prop(e,"side_to_move").GetInt32(),
                PuzzleRules.Prop(e,"mate_in").GetInt32(),
                PuzzleRules.Prop(e,"solution").GetString()!,
                PuzzleRules.Prop(e,"difficulty").GetInt32()))
            .ToArray();

        var solver = new MateSolver();
        var failed = 0;
        foreach (var p in puzzles)
        {
            var board = Fen.Parse(p.Fen);
            var attacker = p.SideToMove == 1 ? Side.Red : Side.Black;
            var maxPlies = p.MateIn * 2 - 1;

            // 验证 0：起始局面合法（两将各一、在九宫、不照面、双方不被将）。
            var startOk = PuzzleRules.IsLegalStart(board, attacker);
            var result = solver.Solve(board, attacker, maxPlies);

            // 验证 1：存在 ≤N 步杀；验证 2：无更短杀（MinPlies 恰为 N 步）；验证 3：首手解唯一。
            var unique = startOk && PuzzleRules.IsUniqueFirstMove(board, attacker, result, solver);
            var ok = startOk && result.Exists && result.MinPlies == maxPlies && unique;

            // 验证 4：难度标签必须是 1..4。
            var difficultyOk = p.Difficulty is >= 1 and <= 4;
            ok = ok && difficultyOk;

            // 验证 5：solution 走完最后一手后，防守方必须被「将死」（困毙不算）。
            var mateOk = false;
            if (ok)
            {
                try
                {
                    var moves = Notation.ParseIccsSequence(p.Solution);
                    var testBoard = Fen.Parse(p.Fen);
                    var side = attacker;
                    foreach (var m in moves)
                    {
                        var legal = new List<Move>(64);
                        MoveGenerator.GenerateLegalMoves(testBoard, side, legal);
                        if (!legal.Contains(m)) { ok = false; break; }
                        MoveGenerator.MakeMove(testBoard, m);
                        side = Piece.Opponent(side);
                    }
                    if (ok)
                    {
                        // 解法最后一手由攻方走出，之后轮到防守方；将死 = 防守方无合法着法且正被将军。
                        var status = Referee.Evaluate(testBoard, Piece.Opponent(attacker));
                        mateOk = status.Reason == GameEndReason.Checkmate
                                && status.Result == (attacker == Side.Red ? GameResult.RedWin : GameResult.BlackWin);
                        ok = ok && mateOk;
                    }
                }
                catch { ok = false; }
            }

            if (!ok)
            {
                failed++;
                Console.WriteLine($"FAIL {p.Id}: legalStart={startOk} unique={unique} exists={result.Exists} minPlies={result.MinPlies} expected={maxPlies} difficulty={p.Difficulty} mate={mateOk} solutions={result.SolutionCount}");
            }
            else
            {
                Console.WriteLine($"OK   {p.Id}: {p.MateIn} 步杀，唯一首手，解数 {result.SolutionCount}，难度 {p.Difficulty}");
            }
        }

        Console.WriteLine($"\n通过 {puzzles.Length - failed}/{puzzles.Length}");
        return failed == 0 ? 0 : 1;
    }
}
