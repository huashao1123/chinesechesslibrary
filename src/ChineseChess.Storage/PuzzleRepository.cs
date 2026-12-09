using System.Text.Json;
using Microsoft.Data.Sqlite;
using ChineseChess.Core;

namespace ChineseChess.Storage;

/// <summary>杀法题库仓储：按内容版本导入，修复旧题库缓存导致的对脸将/多解问题。</summary>
public sealed class PuzzleRepository
{
    private readonly Db _db;

    public PuzzleRepository(Db db) => _db = db;

    public int Count()
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM puzzles;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static JsonElement Prop(JsonElement e, string name)
    {
        var flat = name.Replace("_", "");
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name.Replace("_", ""), flat, StringComparison.OrdinalIgnoreCase)) return p.Value;
        throw new KeyNotFoundException(name);
    }

    /// <summary>
    /// 可选字符串属性：大小写不敏感，且把 PascalCase（VerifiedAt）与 snake_case（verified_at）视为同一个键。
    /// 原来用 e.TryGetProperty("verified_at") 对 PascalCase 题库永远返回 false，verified_at/engine 全部丢失。
    /// </summary>
    private static string? PropOrNull(JsonElement e, string name)
    {
        var flat = name.Replace("_", "");
        foreach (var p in e.EnumerateObject())
        {
            if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(p.Name.Replace("_", ""), flat, StringComparison.OrdinalIgnoreCase)) continue;
            return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
        }
        return null;
    }

    private sealed record PuzzleJson(string Id, string Category, string Fen, int SideToMove, int MateIn, string Solution, int Difficulty, string? VerifiedAt, string? VerifiedEngine);

    /// <summary>
    /// 导入内置题库。同一内容版本只导入一次；新版本覆盖同 id 内容并停用已删除 id。
    /// 旧实现用 INSERT OR IGNORE，会让错误题库永久驻留，必须替换。
    /// </summary>
    public int ImportBuiltin(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return 0;
        var bytes = File.ReadAllBytes(jsonPath);
        var contentVersion = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var puzzles = new List<PuzzleJson>();
        using (var doc = JsonDocument.Parse(bytes))
        {
            foreach (var e in doc.RootElement.EnumerateArray())
                puzzles.Add(new PuzzleJson(
                    Prop(e, "id").GetString()!, Prop(e, "category").GetString()!,
                    Prop(e, "fen").GetString()!, Prop(e, "side_to_move").GetInt32(),
                    Prop(e, "mate_in").GetInt32(), Prop(e, "solution").GetString()!,
                    Prop(e, "difficulty").GetInt32(),
                    PropOrNull(e, "verified_at"),
                    PropOrNull(e, "verified_engine")));
        }


        using var connection = _db.Open();

        // 版本检查必须在开事务之前：事务内直接 return 会让它既不提交也不回滚（依赖 Dispose 隐式回滚），
        // 以后若在 return 前加了写入就会静默丢数据。
        using (var versionCmd = connection.CreateCommand())
        {
            versionCmd.CommandText = "SELECT value FROM app_meta WHERE key = 'puzzle_content_version'";
            if (Equals(versionCmd.ExecuteScalar(), contentVersion))
                return 0;
        }

        using var tx = connection.BeginTransaction();

        using (var retireCmd = connection.CreateCommand())
        {
            retireCmd.Transaction = tx;
            retireCmd.CommandText = "UPDATE puzzles SET is_retired = 1 WHERE is_retired = 0;";
            retireCmd.ExecuteNonQuery();
        }

        var imported = 0;
        foreach (var p in puzzles)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO puzzles (id, category, fen, side_to_move, mate_in, solution, difficulty, verified_at, verified_engine, is_retired, content_version)
                VALUES ($id, $cat, $fen, $side, $mate, $sol, $diff, $at, $engine, 0, $version)
                ON CONFLICT(id) DO UPDATE SET
                    category = excluded.category,
                    fen = excluded.fen,
                    side_to_move = excluded.side_to_move,
                    mate_in = excluded.mate_in,
                    solution = excluded.solution,
                    difficulty = excluded.difficulty,
                    verified_at = excluded.verified_at,
                    verified_engine = excluded.verified_engine,
                    is_retired = 0,
                    content_version = excluded.content_version;
                """;
            cmd.Parameters.AddWithValue("$id", p.Id);
            cmd.Parameters.AddWithValue("$cat", p.Category);
            cmd.Parameters.AddWithValue("$fen", p.Fen);
            cmd.Parameters.AddWithValue("$side", p.SideToMove);
            cmd.Parameters.AddWithValue("$mate", p.MateIn);
            cmd.Parameters.AddWithValue("$sol", p.Solution);
            cmd.Parameters.AddWithValue("$diff", p.Difficulty);
            cmd.Parameters.AddWithValue("$at", (object?)p.VerifiedAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$engine", (object?)p.VerifiedEngine ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$version", contentVersion);
            imported += cmd.ExecuteNonQuery();
        }

        using (var metaCmd = connection.CreateCommand())
        {
            metaCmd.Transaction = tx;
            metaCmd.CommandText = """
                INSERT INTO app_meta (key, value) VALUES ('puzzle_content_version', $version)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            metaCmd.Parameters.AddWithValue("$version", contentVersion);
            metaCmd.ExecuteNonQuery();
        }
        tx.Commit();
        return imported;
    }

    /// <summary>按分类列出关卡（含完成星级）。</summary>
    public IReadOnlyList<(string Id, string Category, int Difficulty, int Stars)> ListPuzzles()
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.id, p.category, p.difficulty, COALESCE(MAX(a.stars), 0)
            FROM puzzles p LEFT JOIN puzzle_attempts a ON a.puzzle_id = p.id
            WHERE p.is_retired = 0
            GROUP BY p.id;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<(string Id, string Category, int Difficulty, int Stars)>();
        while (reader.Read())
            list.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)));
        // 关卡按 Id 里的数字排序（P01→P02→…→P28），不能按 category 排：
        // 中文分类的字典序会把 P23 排在 P17 前面，孩子看到的题目顺序就乱了。
        return list.OrderBy(p => ParseLevelNumber(p.Id)).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
    }

    private static int ParseLevelNumber(string id)
    {
        var i = 0;
        while (i < id.Length && !char.IsDigit(id[i])) i++;
        var start = i;
        while (i < id.Length && char.IsDigit(id[i])) i++;
        return start < i && int.TryParse(id[start..i], out var n) ? n : int.MaxValue;
    }

    /// <summary>读取关卡详情。</summary>
    public (string Fen, int SideToMove, int MateIn, string Solution)? GetPuzzle(string id)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT fen, side_to_move, mate_in, solution FROM puzzles WHERE id = $id AND is_retired = 0;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3));
    }

    public void RecordAttempt(string puzzleId, DateTime startedAtUtc, bool solved, int stars, int movesUsed, long durationMs)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO puzzle_attempts (puzzle_id, started_at, solved, stars, moves_used, duration_ms)
            VALUES ($pid, $started, $solved, $stars, $moves, $duration);
            """;
        cmd.Parameters.AddWithValue("$pid", puzzleId);
        cmd.Parameters.AddWithValue("$started", startedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$solved", solved ? 1 : 0);
        cmd.Parameters.AddWithValue("$stars", stars);
        cmd.Parameters.AddWithValue("$moves", movesUsed);
        cmd.Parameters.AddWithValue("$duration", durationMs);
        cmd.ExecuteNonQuery();
    }
}
