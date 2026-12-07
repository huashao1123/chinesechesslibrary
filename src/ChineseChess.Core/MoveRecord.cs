namespace ChineseChess.Core;

/// <summary>
/// 棋谱中的一手（含复盘分析所需评估数据）。
/// <para><see cref="Mover"/> 是走出这一手的一方，由 <c>GameSession.ApplyMove</c> 记录；从数据库加载时按 ply 与初始红先口径兜底。</para>
/// </summary>
public readonly record struct MoveRecord(
    int Ply,
    Move Move,
    sbyte Captured,
    bool IsCheck,
    int EvalBeforeCp,
    int EvalAfterCp,
    Side Mover = Side.Red);
