namespace ChineseChess.Core;

/// <summary>点击棋盘格后应执行的动作。</summary>
public enum BoardClickAction
{
    /// <summary>点击的是当前选中棋子的合法落点：落子。</summary>
    Move,
    /// <summary>点击另一枚己方棋子：切换选中（<see cref="BoardClickResult.LegalTargets"/> 可能为一组空目标，表示该子走不了）。</summary>
    Select,
    /// <summary>点回同一子，或点到不在合法落点内的空格：取消选中。</summary>
    /// <remarks>已选中时点到「合法落点内的空格」是落子而不是取消——象棋绝大多数着法都走向空格。</remarks>
    Deselect,
    /// <summary>其余情况：空格且当前无选中、或点了不在合法落点内的对方棋子。</summary>
    Rejected
}

/// <summary>点击判定结果。</summary>
public readonly record struct BoardClickResult(BoardClickAction Action, Move? Move = null, int[]? LegalTargets = null)
{
    public static readonly BoardClickResult Deselect = new(BoardClickAction.Deselect);
    public static readonly BoardClickResult Rejected = new(BoardClickAction.Rejected);
}

/// <summary>
/// 棋盘点击判定的纯逻辑，供对局 / 闯关 / 复盘的点击入口共用，不依赖 UI。
/// <para>判定顺序：</para>
/// <list type="number">
/// <item>点击在选中棋子的合法落点内 → 落子（无论目标格是空格还是对方棋子）；</item>
/// <item>点回同一子，或点到合法落点之外的空格 → 取消选中；</item>
/// <item>点另一枚己方棋子 → 切换选中；</item>
/// <item>其余（无选中时点空格、点合法落点之外的对方棋子）→ 拒绝。</item>
/// </list>
/// <para>注意第 1 条必须排在最前：空格判定若先于落点判定，所有走向空格的着法都会被当成「取消选中」，棋子动不了。</para>
/// </summary>
public static class BoardClickResolver
{
    /// <summary>某格作为起点时的全部合法落点。</summary>
    public static int[] LegalTargetsFrom(Board board, Side side, int from)
    {
        if ((uint)from >= Board.Size || Piece.SideOf(board[from]) != side) return [];

        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, legal);
        return legal.Where(m => m.From == from).Select(m => (int)m.To).ToArray();
    }

    /// <summary>
    /// 判定一次点击。<paramref name="selected"/> 为当前选中格（-1 表示未选中），
    /// <paramref name="legalTargets"/> 为其合法落点；选中格已不是己方棋子时视为未选中。
    /// </summary>
    public static BoardClickResult Resolve(Board board, Side side, int selected, ReadOnlySpan<int> legalTargets, int index)
    {
        if ((uint)index >= Board.Size) return BoardClickResult.Rejected;

        var hasSelection = (uint)selected < Board.Size && Piece.SideOf(board[selected]) == side;
        if (hasSelection)
        {
            foreach (var target in legalTargets)
            {
                if (target == index)
                    return new BoardClickResult(BoardClickAction.Move, new Move((byte)selected, (byte)index));
            }
        }

        var clickedSide = Piece.SideOf(board[index]);
        if (clickedSide == Side.None) return hasSelection ? BoardClickResult.Deselect : BoardClickResult.Rejected;

        if (clickedSide == side)
        {
            if (selected == index) return BoardClickResult.Deselect;
            return new BoardClickResult(BoardClickAction.Select, null, LegalTargetsFrom(board, side, index));
        }

        return BoardClickResult.Rejected;
    }
}
