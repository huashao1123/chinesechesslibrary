namespace ChineseChess.Core;

/// <summary>
/// 终局判定所需的对局上下文（不可变 struct）。Board 自身不记录历史，这些字段由 GameSession 维护。
/// </summary>
/// <param name="SideToMove">当前走子方。</param>
/// <param name="HalfmoveClock">无吃子的半回合数（吃子归零；兵/卒移动不归零，符合中国象棋 120 ply 规则）。</param>
/// <param name="FullmoveNumber">完整回合数，从 1 开始。</param>
/// <param name="History">重复局面 / 长将历史。</param>
public readonly record struct RuleContext(
    Side SideToMove,
    int HalfmoveClock,
    int FullmoveNumber,
    RepetitionTracker? History)
{
    /// <summary>120 ply（60 回合）无吃子判和阈值。</summary>
    public const int SixtyMovesPlyLimit = 120;

    /// <summary>构造初始上下文（初始局面、无历史）。</summary>
    public static RuleContext Initial() => new(Side.Red, 0, 1, new RepetitionTracker());
}
