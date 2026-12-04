namespace ChineseChess.Core.Engine;

/// <summary>
/// 局面评估：子力价值 + 位置价值，从走子方视角返回分数（正数表示走子方占优）。
/// <para>对儿童产品的四档 AI，评估精度要求不高——决定棋力的是搜索深度和失误注入，不是 PST 的精细度。</para>
/// </summary>
public static class Evaluation
{
    /// <summary>将帅的「无穷大」价值。被吃意味着输，评估时必须远大于其他子力总和。</summary>
    public const int KingValue = 10_000;

    /// <summary>索引对应 <see cref="PieceType"/>：None / King / Advisor / Bishop / Knight / Rook / Cannon / Pawn。</summary>
    private static readonly int[] PieceValues =
    [
        0,          // None
        KingValue,  // King
        200,        // Advisor 仕
        200,        // Bishop 相
        400,        // Knight 马
        900,        // Rook 车
        450,        // Cannon 炮
        100         // Pawn 兵
    ];

    /// <summary>从 <paramref name="side"/> 视角评估局面。正数表示该方占优。</summary>
    public static int Evaluate(Board board, Side side)
    {
        var score = 0;

        for (var index = 0; index < Board.Size; index++)
        {
            var value = board[index];
            if (value == 0) continue;

            var type = Piece.TypeOf(value);
            var row = Board.RowOf(index);
            var col = Board.ColOf(index);
            var pieceScore = PieceValues[(int)type] + PositionBonus(type, row, col, Piece.SideOf(value));

            score += value > 0 ? pieceScore : -pieceScore;
        }

        return side == Side.Red ? score : -score;
    }

    /// <summary>子力价值（不含位置），供走法排序使用。</summary>
    public static int ValueOf(PieceType type) => PieceValues[(int)type];

    private static int PositionBonus(PieceType type, int row, int col, Side side)
    {
        // 统一换成红方视角（红方底线在 row 9、前进方向 row 递减）
        if (side == Side.Black) row = Board.Rows - 1 - row;

        return type switch
        {
            PieceType.Pawn => PawnBonus(row, col),
            PieceType.Knight => CenterBonus(row, col, weight: 3),
            PieceType.Cannon => CenterBonus(row, col, weight: 2),
            PieceType.Rook => CenterBonus(row, col, weight: 1),
            _ => 0   // 将/仕/相 固定在九宫，位置差异没有意义
        };
    }

    /// <summary>兵/卒：越靠近对方底线越值钱，过河额外加分，中间列略高。</summary>
    private static int PawnBonus(int row, int col)
    {
        if (row >= 6) return 0;                 // 未过河、还在初始位置附近

        var advance = 6 - row;                  // 1..6
        var bonus = advance * 15;

        if (row <= 4) bonus += 20;              // 已过河
        if (row == 0) bonus -= 20;              // 到底线，不能再前进，价值回落

        bonus += (4 - Math.Abs(col - 4)) * 2;   // 中间列略高
        return bonus;
    }

    /// <summary>越靠近棋盘中心越好。用曼哈顿距离的近似。</summary>
    private static int CenterBonus(int row, int col, int weight)
    {
        var dr = Math.Abs(row - 4.5);
        var dc = Math.Abs(col - 4.0);
        var closeness = 9.0 - dr - dc;          // 中心约 9，边角约 0
        return (int)(closeness * weight / 2);
    }
}
