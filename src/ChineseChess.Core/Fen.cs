using System.Text;

namespace ChineseChess.Core;

/// <summary>
/// FEN 读写。用于导入局面（杀法题、残局训练、复盘初始局面）。
/// <para>象棋 FEN 与国象类似：10 行用 / 分隔，从黑方底线（row 0）开始；数字表示连续空格。</para>
/// <para>棋子字母：K 帅/将、A 仕/士、E 或 B 相/象、H 或 N 马、R 车、C 炮、P 兵/卒；大写红、小写黑。</para>
/// </summary>
public static class Fen
{
    public const string Initial = "rheakaehr/9/1c5c1/p1p1p1p1p/9/9/P1P1P1P1P/1C5C1/9/RHEAKAEHR w - - 0 1";

    public static Board Parse(string fen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fen);

        var rows = fen.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Split('/');
        if (rows.Length != Board.Rows)
        {
            throw new FormatException($"FEN 应有 {Board.Rows} 行，实际 {rows.Length} 行：{fen}");
        }

        var board = new Board();

        for (var r = 0; r < Board.Rows; r++)
        {
            var col = 0;
            foreach (var ch in rows[r])
            {
                if (char.IsAsciiDigit(ch))
                {
                    col += ch - '0';
                    continue;
                }

                if (col >= Board.Cols)
                {
                    throw new FormatException($"FEN 第 {r} 行超出 {Board.Cols} 列：{rows[r]}");
                }

                board[r, col] = ParsePiece(ch, fen);
                col++;
            }

            if (col != Board.Cols)
            {
                throw new FormatException($"FEN 第 {r} 行应为 {Board.Cols} 列，实际 {col} 列：{rows[r]}");
            }
        }

        return board;
    }

    /// <summary>解析 FEN 中的走子方（w = 红，b = 黑），缺省为红。</summary>
    public static Side ParseSideToMove(string fen)
    {
        var parts = fen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts[1].Equals("b", StringComparison.OrdinalIgnoreCase)
            ? Side.Black
            : Side.Red;
    }

    /// <summary>完整局面：棋盘 + 走子方 + 半回合钟 + 回合数。</summary>
    public readonly record struct FenPosition(Board Board, Side SideToMove, int HalfmoveClock, int FullmoveNumber);

    /// <summary>解析 6 段 FEN（含走子方、半回合钟、回合数）。缺段给默认值；非法输入抛 FormatException。</summary>
    public static FenPosition ParseFull(string fen)
    {
        var board = Parse(fen);
        var parts = fen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var side = parts.Length > 1 && parts[1].Equals("b", StringComparison.OrdinalIgnoreCase)
            ? Side.Black : Side.Red;

        var half = 0;
        var full = 1;
        if (parts.Length > 4 && !int.TryParse(parts[4], out half)) half = 0;
        if (parts.Length > 5 && !int.TryParse(parts[5], out full)) full = 1;

        return new FenPosition(board, side, Math.Max(0, half), Math.Max(1, full));
    }

    public static string ToFen(Board board, Side sideToMove = Side.Red)
        => ToFen(board, sideToMove, 0, 1);

    /// <summary>序列化完整 FEN：6 段（castling/en-passant 恒为 -）。</summary>
    public static string ToFen(Board board, Side sideToMove, int halfmoveClock, int fullmoveNumber)
    {
        var sb = new StringBuilder();

        for (var r = 0; r < Board.Rows; r++)
        {
            var empty = 0;
            for (var c = 0; c < Board.Cols; c++)
            {
                var value = board[r, c];
                if (value == 0)
                {
                    empty++;
                    continue;
                }

                if (empty > 0)
                {
                    sb.Append(empty);
                    empty = 0;
                }
                sb.Append(ToChar(value));
            }

            if (empty > 0) sb.Append(empty);
            if (r < Board.Rows - 1) sb.Append('/');
        }

        sb.Append(sideToMove == Side.Red ? " w - - " : " b - - ");
        sb.Append(Math.Max(0, halfmoveClock)).Append(' ').Append(Math.Max(1, fullmoveNumber));
        return sb.ToString();
    }

    private static sbyte ParsePiece(char ch, string fen)
    {
        var type = char.ToUpperInvariant(ch) switch
        {
            'K' => PieceType.King,
            'A' => PieceType.Advisor,
            'E' or 'B' => PieceType.Bishop,
            'H' or 'N' => PieceType.Knight,
            'R' => PieceType.Rook,
            'C' => PieceType.Cannon,
            'P' => PieceType.Pawn,
            _ => throw new FormatException($"FEN 含未知棋子 '{ch}'：{fen}")
        };

        return Piece.Encode(char.IsUpper(ch) ? Side.Red : Side.Black, type);
    }

    private static char ToChar(sbyte value)
    {
        var ch = Piece.TypeOf(value) switch
        {
            PieceType.King => 'K',
            PieceType.Advisor => 'A',
            PieceType.Bishop => 'E',
            PieceType.Knight => 'H',
            PieceType.Rook => 'R',
            PieceType.Cannon => 'C',
            PieceType.Pawn => 'P',
            _ => '?'
        };

        return value > 0 ? ch : char.ToLowerInvariant(ch);
    }
}
