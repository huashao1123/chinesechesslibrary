using ChineseChess.Core;

namespace ChineseChess.App.Views;

/// <summary>BoardView 的纯数据输入：棋盘 + 高亮层。ViewModel 只更新此类，不持有控件引用。</summary>
public sealed class BoardRenderState
{
    public sbyte[] Cells { get; set; } = new sbyte[90];
    public int Selected { get; set; } = -1;
    public int[] LegalTargets { get; set; } = [];
    public Move? LastMove { get; set; }
    public int CheckedKing { get; set; } = -1;
    public bool IsInteractive { get; set; } = true;

    /// <summary>提示着法：高亮「从哪走到哪」，由提示按钮写入，不改动棋局。</summary>
    public Move? HintMove { get; set; }

    /// <summary>复盘三层高亮（M2 用）。</summary>
    public int[] ThreatSquares { get; set; } = [];
    public int[] SuggestedSquares { get; set; } = [];
}
