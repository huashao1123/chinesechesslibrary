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

/// <summary>分析选项（固定档位 + 固定 seed 保证确定性）。</summary>
public sealed record AnalysisOptions(int Seed = 20261203);
