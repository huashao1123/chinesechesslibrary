namespace ChineseChess.Core;

/// <summary>棋谱中的一手（含复盘分析所需评估数据）。</summary>
public readonly record struct MoveRecord(
    int Ply,
    Move Move,
    sbyte Captured,
    bool IsCheck,
    int EvalBeforeCp,
    int EvalAfterCp);
