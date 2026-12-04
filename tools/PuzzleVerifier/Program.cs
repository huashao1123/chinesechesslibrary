using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace PuzzleVerifier;

/// <summary>题库离线校验工具：存在 N 步杀 / 无更短杀 / 解唯一性。不进 App 包。</summary>
internal static class Program
{
    private static JsonElement Prop(JsonElement e, string name)
    {
        // 兼容 snake_case 与 PascalCase/camelCase（side_to_move ↔ SideToMove）。
        var flat = name.Replace("_", "");
        foreach (var p in e.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name.Replace("_", ""), flat, StringComparison.OrdinalIgnoreCase)) return p.Value;
        }
        throw new KeyNotFoundException(name);
    }

    private sealed record Puzzle(string Id, string Category, string Fen, int SideToMove, int MateIn, string Solution, int Difficulty);

    /// <summary>起始局面合法性：两将各一、在九宫、不照面、双方都不被将。</summary>
    private static bool IsLegalStart(Board board, Side sideToMove)
    {
        var redKing = MoveGenerator.FindKing(board, Side.Red);
        var blackKing = MoveGenerator.FindKing(board, Side.Black);
        if (redKing < 0 || blackKing < 0) return false;
        if (!Board.InPalace(Side.Red, Board.RowOf(redKing), Board.ColOf(redKing))) return false;
        if (!Board.InPalace(Side.Black, Board.RowOf(blackKing), Board.ColOf(blackKing))) return false;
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

    /// <summary>首手解唯一性：能达成最短杀的首手恰好一招。</summary>
    /// <remarks>
    /// 攻方走完首手后轮到防守方，剩余半回合为偶数；Solver.Solve 只接受奇数 ply，
    /// 必须改用 CanForceWinWithin 从防守方视角继续求解，否则所有多步杀都会被误判为「不唯一」。
    /// </remarks>
    private static bool IsUniqueFirstMove(Board board, Side attacker, MateSolution result, MateSolver solver)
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
                Prop(e,"id").GetString()!,
                Prop(e,"category").GetString()!,
                Prop(e,"fen").GetString()!,
                Prop(e,"side_to_move").GetInt32(),
                Prop(e,"mate_in").GetInt32(),
                Prop(e,"solution").GetString()!,
                Prop(e,"difficulty").GetInt32()))
            .ToArray();

        var solver = new MateSolver();
        var failed = 0;
        foreach (var p in puzzles)
        {
            var board = Fen.Parse(p.Fen);
            var attacker = p.SideToMove == 1 ? Side.Red : Side.Black;
            var maxPlies = p.MateIn * 2 - 1;

            // 验证 0：起始局面合法（两将各一、在九宫、不照面、双方不被将）。
            var startOk = IsLegalStart(board, attacker);
            var result = solver.Solve(board, attacker, maxPlies);

            // 验证 1：存在 ≤N 步杀；验证 2：无更短杀（MinPlies 恰为 N 步）；验证 3：首手解唯一。
            var unique = startOk && IsUniqueFirstMove(board, attacker, result, solver);
            var ok = startOk && result.Exists && result.MinPlies == maxPlies && unique;
            if (ok)
            {
                // 验证 solution 的着法合法。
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
                }
                catch { ok = false; }
            }

            if (!ok)
            {
                failed++;
                Console.WriteLine($"FAIL {p.Id}: legalStart={startOk} unique={unique} exists={result.Exists} minPlies={result.MinPlies} expected={maxPlies} solutions={result.SolutionCount}");
            }
            else
            {
                Console.WriteLine($"OK   {p.Id}: {p.MateIn} 步杀，唯一首手，解数 {result.SolutionCount}");
            }
        }

        Console.WriteLine($"\n通过 {puzzles.Length - failed}/{puzzles.Length}");
        return failed == 0 ? 0 : 1;
    }
}
