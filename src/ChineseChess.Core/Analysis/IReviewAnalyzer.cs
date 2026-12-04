namespace ChineseChess.Core.Analysis;

/// <summary>复盘分析器：确定性选取 ≤3 个关键点、分类错误并给建议着法。</summary>
public interface IReviewAnalyzer
{
    ReviewReport Analyze(GameRecord record, AnalysisOptions options, CancellationToken cancellationToken = default);
}
