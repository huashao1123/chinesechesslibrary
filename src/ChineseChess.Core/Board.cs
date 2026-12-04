namespace ChineseChess.Core;

/// <summary>
/// 棋盘：9 列 × 10 行，一维 <see cref="sbyte"/> 数组，<c>index = row * 9 + col</c>。
/// <para>row 0 = 黑方底线，row 9 = 红方底线；col 0 = 红方视角最左。</para>
/// <para>元素值：0 为空；正数红方、负数黑方；绝对值是 <see cref="PieceType"/>。</para>
/// </summary>
public sealed class Board
{
    public const int Cols = 9;
    public const int Rows = 10;
    public const int Size = Cols * Rows;

    private readonly sbyte[] _cells;

    public Board() => _cells = new sbyte[Size];

    private Board(sbyte[] cells) => _cells = cells;

    public sbyte this[int index]
    {
        get => _cells[index];
        set => _cells[index] = value;
    }

    public sbyte this[int row, int col]
    {
        get => _cells[row * Cols + col];
        set => _cells[row * Cols + col] = value;
    }

    public static int Index(int row, int col) => row * Cols + col;
    public static int RowOf(int index) => index / Cols;
    public static int ColOf(int index) => index % Cols;
    public static bool InBoard(int row, int col) => (uint)row < Rows && (uint)col < Cols;

    public Board Clone() => new((sbyte[])_cells.Clone());

    public void Clear() => Array.Clear(_cells);

    /// <summary>红方九宫（row 7..9）或黑方九宫（row 0..2），列恒为 3..5。</summary>
    public static bool InPalace(Side side, int row, int col)
    {
        if (col < 3 || col > 5) return false;
        return side == Side.Red ? row is >= 7 and <= 9 : row is >= 0 and <= 2;
    }

    /// <summary>该方是否已过河。<paramref name="row"/> 传棋子自身所在行。</summary>
    public static bool HasCrossedRiver(Side side, int row) => side == Side.Red ? row <= 4 : row >= 5;

    /// <summary>初始局面。</summary>
    public static Board CreateInitial()
    {
        var b = new Board();

        // 车马象士将士象马车（col 0..8 对应 车马象士将士象马车）
        int[] back = [5, 4, 3, 2, 1, 2, 3, 4, 5];

        for (var c = 0; c < Cols; c++)
        {
            b[0, c] = (sbyte)-back[c];   // 黑方底线
            b[9, c] = (sbyte)back[c];    // 红方底线
        }

        b[2, 1] = -6; b[2, 7] = -6;      // 黑炮
        b[7, 1] = 6; b[7, 7] = 6;        // 红炮

        for (var c = 0; c < Cols; c += 2)
        {
            b[3, c] = -7;                // 黑卒
            b[6, c] = 7;                 // 红兵
        }

        return b;
    }

    /// <summary>把棋盘渲染成 10 行文本，供测试失败时肉眼核对。</summary>
    public string ToAscii()
    {
        var sb = new System.Text.StringBuilder();
        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c < Cols; c++)
            {
                sb.Append(Piece.NameOf(this[r, c]));
                if (c < Cols - 1) sb.Append(' ');
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
