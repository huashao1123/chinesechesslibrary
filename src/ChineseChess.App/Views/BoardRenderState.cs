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

    /// <summary>
    /// 查看对方走法：被点中的对方棋子所在格（-1 表示没在查看）。
    /// 与 <see cref="Selected"/> 互斥——查看对方子时己方一定没有选中，否则点对方子就是吃子而不是查看。
    /// </summary>
    public int Inspected { get; set; } = -1;

    /// <summary>
    /// 被查看的对方棋子的合法落点。仅用于显示，<b>绝不</b>当作玩家的落点：
    /// 它不能放进 <see cref="LegalTargets"/>，否则下一次点击会被判定成「落子」。
    /// </summary>
    public int[] InspectTargets { get; set; } = [];

    /// <summary>复盘三层高亮（M2 用）。</summary>
    public int[] ThreatSquares { get; set; } = [];
    public int[] SuggestedSquares { get; set; } = [];

    /// <summary>推演模式：棋盘显示的是「试走副本」，底色/边框要明显区分真实对局。</summary>
    public bool IsTrialMode { get; set; }

    /// <summary>推演模式下最近一手试走（虚线框），不与真实对局的 LastMove 混用。</summary>
    public Move? TrialLastMove { get; set; }

    /// <summary>推演剩余步数（3 → 0）。UI 与测试都能读，避免把上限写死在 XAML。</summary>
    public int TrialStepsLeft { get; set; }
}
