using ChineseChess.Core;

namespace ChineseChess.Core.Tests;

/// <summary>闯关「同分类内顺序解锁」规则测试。</summary>
[TestClass]
public sealed class PuzzleUnlockTests
{
    private static PuzzleLockEntry E(string id, string category, int order, bool solved)
        => new(id, category, order, solved);

    [TestMethod]
    public void FirstInEachCategory_IsUnlocked()
    {
        var result = PuzzleUnlock.Evaluate([
            E("P01", "一步杀", 1, false),
            E("P02", "一步杀", 2, false),
            E("P09", "马后炮", 9, false)
        ]);

        Assert.IsTrue(result["P01"], "每组第一关永远解锁");
        Assert.IsTrue(result["P09"], "另一组的第一关也应解锁");
    }

    [TestMethod]
    public void Second_IsLockedUntilFirstSolved()
    {
        var locked = PuzzleUnlock.Evaluate([
            E("P01", "一步杀", 1, false),
            E("P02", "一步杀", 2, false)
        ]);
        Assert.IsFalse(locked["P02"], "上一关未通关时第二关应锁定");

        var unlocked = PuzzleUnlock.Evaluate([
            E("P01", "一步杀", 1, true),
            E("P02", "一步杀", 2, false)
        ]);
        Assert.IsTrue(unlocked["P02"], "上一关通关后第二关解锁");
    }

    [TestMethod]
    public void Categories_DoNotAffectEachOther()
    {
        var result = PuzzleUnlock.Evaluate([
            E("P01", "一步杀", 1, false),
            E("P02", "一步杀", 2, false),
            E("P10", "马后炮", 10, false)
        ]);

        Assert.IsFalse(result["P02"]);
        Assert.IsTrue(result["P10"], "另一组的第一关不受前面分类影响");
    }

    [TestMethod]
    public void OrderIsRespected_NotInputOrder()
    {
        // 输入顺序打乱：P02 排在 P01 前面，仍应按 order 判断。
        var result = PuzzleUnlock.Evaluate([
            E("P02", "一步杀", 2, false),
            E("P01", "一步杀", 1, true)
        ]);

        Assert.IsTrue(result["P01"]);
        Assert.IsTrue(result["P02"], "P01 已通关，P02 应解锁");
    }
}
