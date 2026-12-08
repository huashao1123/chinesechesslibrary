namespace ChineseChess.Core.Analysis;

/// <summary>错误分类（3+1）。generic 兜底只给建议着法、不给话术。</summary>
public enum ErrorType
{
    HangPiece,
    MissMate,
    MissCapture,
    Generic
}

/// <summary>一个复盘关键点。</summary>
public readonly record struct KeyPoint(
    int Ply,
    ErrorType ErrorType,
    int LossCp,
    Move PlayedMove,
    Move BestMove,
    string BeforeFen,
    IReadOnlyList<int> ThreatSquares,
    IReadOnlyList<int> SuggestedSquares);

/// <summary>复盘报告（关键点 ≤3）。</summary>
public sealed record ReviewReport(IReadOnlyList<KeyPoint> Points);

/// <summary>
/// 分析选项。固定 seed + 固定深度 + 无噪声，保证同一棋谱每次分析结果一致。
/// </summary>
/// <param name="Seed">搜索随机种子（复盘档无失误注入，主要用于可复现）。</param>
/// <param name="Depth">每手精确搜索的深度（厘兵口径的决策损失由该深度决定）。</param>
/// <param name="BlunderThresholdCp">失误阈值：损失 ≥ 该值（厘兵）才记为失误，默认 200。</param>
public sealed record AnalysisOptions(
    int Seed = 20261203,
    int Depth = 4,
    int BlunderThresholdCp = 200);
