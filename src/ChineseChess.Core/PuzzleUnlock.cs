namespace ChineseChess.Core;

/// <summary>闯关列表项的最小信息：分类、顺序与是否已通关。</summary>
/// <param name="Id">关卡 id。</param>
/// <param name="Category">分类名。</param>
/// <param name="Order">组内顺序（越小越靠前）。</param>
/// <param name="Solved">是否已通关（星级 &gt; 0）。</param>
public readonly record struct PuzzleLockEntry(string Id, string Category, int Order, bool Solved);

/// <summary>
/// 闯关解锁规则（纯函数）：同分类内顺序解锁，分类之间互不影响。
/// <para>
/// 规则：每组第一关永远解锁；其余关卡只有「组内前一关已通关」才解锁。
/// </para>
/// </summary>
public static class PuzzleUnlock
{
    /// <summary>返回每个关卡 id 是否解锁。</summary>
    public static IReadOnlyDictionary<string, bool> Evaluate(IEnumerable<PuzzleLockEntry> entries)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);

        foreach (var group in entries.GroupBy(e => e.Category, StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(e => e.Order).ThenBy(e => e.Id, StringComparer.Ordinal).ToArray();
            for (var i = 0; i < ordered.Length; i++)
            {
                var unlocked = i == 0 || ordered[i - 1].Solved;
                result[ordered[i].Id] = unlocked;
            }
        }

        return result;
    }
}
