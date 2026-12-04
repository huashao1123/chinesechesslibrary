namespace ChineseChess.Core;

/// <summary>
/// 局面哈希（Zobrist）。固定种子生成，跨进程/存档稳定，供重复局面与长将判定使用。
/// <para>键包含「走子方」：同一盘面红走与黑走是不同局面。</para>
/// </summary>
public static class Zobrist
{
    private const int PieceKinds = 7;   // PieceType 1..7
    private const int Sides = 2;

    // xorshift64*：固定种子 → 每次进程启动序列完全一致（不用 Random，避免框架版本差异）。
    // 注意：必须声明在 Keys / SideToMoveBlack 之前，静态字段按文本顺序初始化。
    private static ulong _state = 0x9E3779B97F4A7C15UL;

    /// <summary>[棋种-1, 颜色 0=红 1=黑] → 随机数。定长 90×7×2。</summary>
    private static readonly ulong[,,] Keys = BuildKeys();

    /// <summary>轮到黑方走时叠加的键（红方为 0）。</summary>
    public static ulong SideToMoveBlack { get; } = NextUInt64();

    private static ulong[,,] BuildKeys()
    {
        var keys = new ulong[Board.Size, PieceKinds, Sides];
        for (var i = 0; i < Board.Size; i++)
        for (var t = 0; t < PieceKinds; t++)
        for (var s = 0; s < Sides; s++)
            keys[i, t, s] = NextUInt64();
        return keys;
    }

    private static ulong NextUInt64()
    {
        var x = _state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        _state = x;
        return x * 2685821657736338717UL;
    }

    /// <summary>计算局面键（含走子方）。</summary>
    public static ulong Compute(Board board, Side sideToMove)
    {
        var hash = 0UL;
        for (var i = 0; i < Board.Size; i++)
        {
            var value = board[i];
            if (value == 0) continue;
            var type = (int)Piece.TypeOf(value) - 1;
            var side = value > 0 ? 0 : 1;
            if ((uint)type < PieceKinds) hash ^= Keys[i, type, side];
        }
        if (sideToMove == Side.Black) hash ^= SideToMoveBlack;
        return hash;
    }
}
