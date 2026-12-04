namespace ChineseChess.Core;

/// <summary>棋子种类。数值与棋盘数组元素的绝对值一致。</summary>
public enum PieceType
{
    None = 0,
    King = 1,
    Advisor = 2,
    Bishop = 3,
    Knight = 4,
    Rook = 5,
    Cannon = 6,
    Pawn = 7
}

/// <summary>对弈方。红为正、黑为负，与棋盘数组元素的符号一致。</summary>
public enum Side
{
    None = 0,
    Red = 1,
    Black = -1
}

/// <summary>棋子编码工具。棋盘用 <see cref="sbyte"/> 存子：符号表示颜色，绝对值表示棋种。</summary>
public static class Piece
{
    /// <summary>取棋种（忽略颜色）。</summary>
    public static PieceType TypeOf(sbyte value) => (PieceType)Math.Abs((int)value);

    /// <summary>取颜色。空格返回 <see cref="Side.None"/>。</summary>
    public static Side SideOf(sbyte value) => value > 0 ? Side.Red : value < 0 ? Side.Black : Side.None;

    /// <summary>对方。Side.None 无对方，原样返回 None。</summary>
    public static Side Opponent(Side side) => side switch
    {
        Side.Red => Side.Black,
        Side.Black => Side.Red,
        _ => Side.None
    };

    /// <summary>按「颜色 + 棋种」编码成棋盘值。</summary>
    public static sbyte Encode(Side side, PieceType type) => (sbyte)((int)side * (int)type);

    /// <summary>中文名，用于测试失败时的可读输出。</summary>
    public static string NameOf(sbyte value) => value switch
    {
        0 => "空",
        1 => "帅", -1 => "将",
        2 => "仕", -2 => "士",
        3 => "相", -3 => "象",
        4 => "马", -4 => "马",
        5 => "车", -5 => "车",
        6 => "炮", -6 => "炮",
        7 => "兵", -7 => "卒",
        _ => "?"
    };
}
