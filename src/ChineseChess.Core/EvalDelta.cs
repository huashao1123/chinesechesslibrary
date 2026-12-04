namespace ChineseChess.Core;

/// <summary>评估分损失计算（单位：厘兵）。正数 = 走子方变差（亏了）。</summary>
public static class EvalDelta
{
    /// <summary>
    /// <paramref name="before"/> / <paramref name="after"/> 均为红方视角静态评估。
    /// 红方走：before-after；黑方走：after-before。
    /// </summary>
    public static int Loss(int before, int after, Side mover)
        => mover == Side.Red ? before - after : after - before;
}
