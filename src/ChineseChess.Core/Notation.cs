using System.Text;

namespace ChineseChess.Core;

/// <summary>
/// ICCS 记谱：列 a–i，行 0–9（与 Board 一致，row 0 为黑方底线）。
/// <c>Move.ToString()</c> 采用同一约定，因此 ToIccs 与之一致。
/// </summary>
public static class Notation
{
    /// <summary>把格子索引转成 ICCS 坐标，如 76 → "e9"。</summary>
    public static string Square(int index)
    {
        if ((uint)index >= Board.Size) throw new ArgumentOutOfRangeException(nameof(index));
        return $"{(char)('a' + Board.ColOf(index))}{Board.RowOf(index)}";
    }

    /// <summary>把一步走法转成 ICCS，如 "e9e8"。</summary>
    public static string ToIccs(Move move) => Square(move.From) + Square(move.To);

    /// <summary>把多步转成空格分隔的 ICCS 序列。</summary>
    public static string MovesToIccs(IEnumerable<Move> moves) => string.Join(' ', moves.Select(ToIccs));

    /// <summary>严格解析单个 ICCS 坐标（两位：a–i 与 0–9）。</summary>
    public static bool TryParseSquare(string text, out int index)
    {
        index = 0;
        if (text is null || text.Length != 2) return false;
        var c = char.ToLowerInvariant(text[0]);
        if (c is < 'a' or > 'i') return false;
        var r = text[1] - '0';
        if (r is < 0 or > 9) return false;
        index = Board.Index(r, c - 'a');
        return true;
    }

    /// <summary>解析一步 ICCS（长度 4，如 "h2e2"）。</summary>
    public static bool TryParseIccs(string text, out Move move)
    {
        move = default;
        if (text is null || text.Length != 4) return false;
        if (!TryParseSquare(text.AsSpan(0, 2).ToString(), out var from)) return false;
        if (!TryParseSquare(text.AsSpan(2, 2).ToString(), out var to)) return false;
        move = new Move((byte)from, (byte)to);
        return true;
    }

    /// <summary>解析空格分隔的 ICCS 序列。非法串抛 <see cref="FormatException"/>。</summary>
    public static IReadOnlyList<Move> ParseIccsSequence(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var result = new List<Move>();
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseIccs(token, out var move))
                throw new FormatException($"非法 ICCS 着法：{token}");
            result.Add(move);
        }
        return result;
    }
}
