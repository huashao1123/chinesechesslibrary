namespace ChineseChess.Core;

/// <summary>
/// 一步走法，用 0..89 的格子索引表示起止点。
/// 索引约定：<c>index = row * 9 + col</c>，<c>row 0</c> 为黑方底线、<c>row 9</c> 为红方底线。
/// </summary>
public readonly record struct Move(byte From, byte To)
{
    public static Move Create(int fromRow, int fromCol, int toRow, int toCol)
    {
        if (!Board.InBoard(fromRow, fromCol))
            throw new ArgumentOutOfRangeException(nameof(Create), $"起点越界：({fromRow},{fromCol})");
        if (!Board.InBoard(toRow, toCol))
            throw new ArgumentOutOfRangeException(nameof(Create), $"终点越界：({toRow},{toCol})");
        return new Move((byte)Board.Index(fromRow, fromCol), (byte)Board.Index(toRow, toCol));
    }

    public int FromRow => Board.RowOf(From);
    public int FromCol => Board.ColOf(From);
    public int ToRow => Board.RowOf(To);
    public int ToCol => Board.ColOf(To);

    /// <summary>坐标串，如 <c>e9e8</c>（列用 a–i，行用 0–9）。</summary>
    public override string ToString() => $"{Square(From)}{Square(To)}";

    private static string Square(int index) => $"{(char)('a' + Board.ColOf(index))}{Board.RowOf(index)}";
}
