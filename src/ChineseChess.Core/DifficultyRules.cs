namespace ChineseChess.Core;

/// <summary>难度自适应规则（沿用归档 v0.2）。只统计「完整对局且未跳过复盘」的局。</summary>
public static class DifficultyRules
{
    /// <summary>判定结果：新档位索引（0..3）与是否明确告知玩家。</summary>
    public readonly record struct Adjustment(int LevelIndex, bool Notify);

    /// <summary>
    /// <paramref name="recent"/> 为最近的完整对局（is_complete=1 且 review_skipped=0），按时间从新到旧。
    /// <para>连赢 3 盘且平均失误 &lt; 2 → 升一档并告知；连输 2 盘 → 降一档不告知。</para>
    /// </summary>
    public static Adjustment Evaluate(IReadOnlyList<GameSummary> recent, int currentLevelIndex, bool manualOverride)
    {
        if (manualOverride) return new Adjustment(currentLevelIndex, false);

        var window = recent.Take(5).ToArray();
        if (window.Length == 0) return new Adjustment(currentLevelIndex, false);

        // 连赢判定（最近 3 局都是玩家胜）
        if (window.Length >= 3 && window[0].IsWin && window[1].IsWin && window[2].IsWin
            && window.Take(3).Average(g => g.Blunders) < 2
            && currentLevelIndex < 3)
            return new Adjustment(currentLevelIndex + 1, true);

        // 连输判定（最近 2 局都是玩家负；和棋不能算作输）
        if (window.Length >= 2 && window[0].IsLoss && window[1].IsLoss
            && currentLevelIndex > 0)
            return new Adjustment(currentLevelIndex - 1, false);

        return new Adjustment(currentLevelIndex, false);
    }
}

/// <summary>难度判定用的对局摘要（从 DB 聚合）。和棋既不是胜也不是负。</summary>
public readonly record struct GameSummary(bool IsWin, bool IsLoss, int Blunders);
