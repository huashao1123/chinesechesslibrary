using System.Text.Json;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Tests;

/// <summary>
/// P-Q 组：题库质量契约（第二期升级）。
/// 守护：6 分类 40 关、difficulty 1–4、多步杀标注、解法终局是将死、解题状态机支持多步杀。
/// 数据源直接读仓库 puzzles/builtin.json，与线上导入的是同一份文件。
/// </summary>
[TestClass]
public sealed class PuzzleQualityTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ChineseChess.slnx")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("找不到仓库根目录");
        }
    }

    private sealed record BuiltinPuzzle(string Id, string Category, string Fen, int MateIn, string Solution, int Difficulty);

    /// <summary>解析成普通 record，避免 JsonDocument 释放后 JsonElement 失效。</summary>
    private static BuiltinPuzzle[] LoadPuzzles()
    {
        var path = Path.Combine(RepoRoot, "puzzles", "builtin.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray().Select(e => new BuiltinPuzzle(
            e.GetProperty("Id").GetString()!,
            e.GetProperty("Category").GetString()!,
            e.GetProperty("Fen").GetString()!,
            e.GetProperty("MateIn").GetInt32(),
            e.GetProperty("Solution").GetString()!,
            e.GetProperty("Difficulty").GetInt32())).ToArray();
    }

    private static string Str(BuiltinPuzzle p, string name) => name switch
    {
        "Id" => p.Id,
        "Category" => p.Category,
        "Fen" => p.Fen,
        "Solution" => p.Solution,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    private static int Int(BuiltinPuzzle p, string name) => name switch
    {
        "Difficulty" => p.Difficulty,
        "MateIn" => p.MateIn,
        "SideToMove" => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    [TestMethod]
    public void PQ1_Builtin_Has40PuzzlesIn6Categories_WithExactQuota()
    {
        var puzzles = LoadPuzzles();
        var byCategory = puzzles.GroupBy(p => Str(p, "Category")).ToDictionary(g => g.Key, g => g.Count());

        Assert.AreEqual(40, puzzles.Length, "题库必须正好 40 关");
        var expected = new Dictionary<string, int>
        {
            ["一步杀"] = 8,
            ["双车错/重炮/天地炮"] = 6,
            ["马后炮/卧槽马"] = 8,
            ["铁门栓/白脸将/对面笑"] = 6,
            ["大胆穿心/二鬼拍门"] = 6,
            ["车马冷着/海底捞月"] = 6,
        };
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), byCategory.Keys.ToArray(),
            "分类名必须与产品方案完全一致（PuzzleUnlock 按字符串分组解锁）");
        foreach (var (category, count) in expected)
            Assert.AreEqual(count, byCategory[category], $"{category} 的关卡数");
    }

    [TestMethod]
    public void PQ2_EveryPuzzle_DifficultyWithin1To4_AndAllBandsCovered()
    {
        var puzzles = LoadPuzzles();
        foreach (var p in puzzles)
        {
            var d = Int(p, "Difficulty");
            Assert.IsTrue(d is >= 1 and <= 4, $"{Str(p, "Id")} 的 difficulty={d} 越界");
        }
        var bands = puzzles.Select(p => Int(p, "Difficulty")).Distinct().OrderBy(x => x).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, bands, "difficulty 1–4 必须全覆盖");
    }

    [TestMethod]
    public void PQ3_MultiMoveMates_Exist_AndAreLabeledCorrectly()
    {
        var puzzles = LoadPuzzles();
        var multi = puzzles.Where(p => Int(p, "MateIn") >= 2).ToArray();
        Assert.IsTrue(multi.Length > 0, "题库必须含多步杀");
        Assert.IsTrue(multi.All(p => Int(p, "MateIn") == 2), "本期多步杀统一为 2 步杀");
        Assert.IsTrue(puzzles.Any(p => Int(p, "MateIn") == 1), "一步杀也必须保留");
        // 多步杀的解法长度必须是 2*N-1 个半回合
        foreach (var p in multi)
        {
            var plies = Str(p, "Solution").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(Int(p, "MateIn") * 2 - 1, plies.Length, $"{Str(p, "Id")} 的 solution 半回合数");
        }
    }

    [TestMethod]
    public void PQ4_Solution_EndsWithCheckmate_NotStalemate()
    {
        foreach (var p in LoadPuzzles())
        {
            var board = Fen.Parse(p.Fen);
            var attacker = Side.Red;   // 本期题库全部红先
            var side = attacker;
            foreach (var m in Notation.ParseIccsSequence(p.Solution))
            {
                var legal = new List<Move>(64);
                MoveGenerator.GenerateLegalMoves(board, side, legal);
                Assert.IsTrue(legal.Contains(m), $"{p.Id}: 解法着法 {Notation.ToIccs(m)} 不合法");
                MoveGenerator.MakeMove(board, m);
                side = Piece.Opponent(side);
            }
            var status = Referee.Evaluate(board, Piece.Opponent(attacker));
            Assert.AreEqual(GameEndReason.Checkmate, status.Reason, $"{p.Id}: 解法终局必须是将死");
            Assert.AreEqual(GameResult.RedWin, status.Result, $"{p.Id}: 胜方必须是攻方");
        }
    }

    [TestMethod]
    public void PQ5_PuzzleSession_SolvesMultiMovePuzzle_EndToEnd()
    {
        var puzzles = LoadPuzzles();
        var multi = puzzles.First(p => Int(p, "MateIn") == 2);
        var id = Str(multi, "Id");
        var session = new PuzzleSession(
            Str(multi, "Fen"), Side.Red, Int(multi, "MateIn"),
            Notation.ParseIccsSequence(Str(multi, "Solution")));
        Assert.IsFalse(session.InvalidSolution, $"{id}: 内置题库解法必须逐手合法");

        var moves = Notation.ParseIccsSequence(Str(multi, "Solution"));
        // 攻方走第 1 手 → 防守方自动应招；攻方走第 2 手 → 将死
        var first = session.TryAttackerMove(moves[0]);
        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, first, "多步杀第一手后防守方应自动应招");
        Assert.AreEqual(1, session.AttackerMoves);
        var second = session.TryAttackerMove(moves[2]);
        Assert.AreEqual(PuzzleStepOutcome.Solved, second, "多步杀最后一手必须过关");
        Assert.IsTrue(session.Solved);
        Assert.AreEqual(2, session.AttackerMoves);
    }

    [TestMethod]
    public void PQ6_MultiMove_WrongFirstMove_DoesNotAdvance()
    {
        var puzzles = LoadPuzzles();
        var multi = puzzles.First(p => Int(p, "MateIn") == 2);
        var session = new PuzzleSession(
            Str(multi, "Fen"), Side.Red, Int(multi, "MateIn"),
            Notation.ParseIccsSequence(Str(multi, "Solution")));
        var moves = Notation.ParseIccsSequence(Str(multi, "Solution"));

        // 找一个不是解法首手的合法着法
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(session.Board, Side.Red, legal);
        var wrong = legal.First(m => m != moves[0]);

        var outcome = session.TryAttackerMove(wrong);
        Assert.AreEqual(PuzzleStepOutcome.WrongMove, outcome, "非解法着法不能推进");
        Assert.AreEqual(0, session.AttackerMoves, "走错不推进攻方手数");
        Assert.AreEqual(1, session.Mistakes);
        var retry = session.TryAttackerMove(moves[0]);
        Assert.AreEqual(PuzzleStepOutcome.DefenderReplied, retry, "走错后仍可用正确首手继续");
        Assert.AreEqual(1, session.AttackerMoves);
    }
}
