namespace ChineseChess.Core.Engine;

/// <summary>
/// AI 难度档位。四档，不是十档——孩子面对太多档位会决策瘫痪，还会滑向「刷最低档」。
/// <para>
/// 核心设计：<b>弱化不靠「限制搜索深度」</b>。限深的引擎会走出人类根本不会走的棋，
/// 孩子既学不到东西，还会建立错误棋感。这里的做法是「限深 + 评估噪声 + 按人类失误分布采样」三层叠加。
/// </para>
/// </summary>
/// <param name="Name">档位名，UI 直接显示。</param>
/// <param name="MaxDepth">最大搜索深度。</param>
/// <param name="Noise">评估噪声幅度（分）。模拟「看错形势」。</param>
/// <param name="BlunderRate">失误概率。0 表示总走最优。</param>
/// <param name="MinBlunderLoss">失误的<b>最小</b>损失（分）。必须有下界——否则 AI 会白送车，人类不会犯这种错。</param>
/// <param name="MaxBlunderLoss">失误的最大损失（分）。超过这个值不选，避免走出荒谬的棋。</param>
/// <param name="TimeLimitMs">单步思考时限（毫秒），到点即返回当前最优。</param>
public sealed record AiLevel(
    string Name,
    int MaxDepth,
    int Noise,
    double BlunderRate,
    int MinBlunderLoss,
    int MaxBlunderLoss,
    int TimeLimitMs)
{
    /// <summary>L1：会看漏、会贪吃，但不会白送大子。</summary>
    public static readonly AiLevel Beginner =
        new("小师弟", MaxDepth: 2, Noise: 150, BlunderRate: 0.60, MinBlunderLoss: 0, MaxBlunderLoss: 300, TimeLimitMs: 400);

    /// <summary>L2：能算两三步，优势时会冒进。</summary>
    public static readonly AiLevel Classmate =
        new("同班同学", MaxDepth: 3, Noise: 90, BlunderRate: 0.35, MinBlunderLoss: 0, MaxBlunderLoss: 220, TimeLimitMs: 800);

    /// <summary>L3：能算四五步，偶尔看漏。</summary>
    public static readonly AiLevel Senior =
        new("大师兄", MaxDepth: 5, Noise: 40, BlunderRate: 0.15, MinBlunderLoss: 0, MaxBlunderLoss: 160, TimeLimitMs: 1_600);

    /// <summary>L4：全力搜索，不注入失误。目标棋力约业余成人。</summary>
    public static readonly AiLevel Master =
        new("小棋王", MaxDepth: 6, Noise: 0, BlunderRate: 0.0, MinBlunderLoss: 0, MaxBlunderLoss: 0, TimeLimitMs: 2_500);

    /// <summary>
    /// 提示 / 教学分析用：无评估噪声、无失误注入、深度较高。
    /// <para>
    /// 不属于四档难度，**不要放进 <see cref="All"/>**。对局档位（尤其小师弟/同班同学）会按
    /// <see cref="BlunderRate"/> 注入失误，拿它给「提示」会把坏棋当成好棋推荐给孩子。
    /// </para>
    /// </summary>
    public static readonly AiLevel Hint =
        new("提示", MaxDepth: 5, Noise: 0, BlunderRate: 0,
            MinBlunderLoss: 0, MaxBlunderLoss: 0, TimeLimitMs: 1_500);

    /// <summary>四档按从弱到强排列，供 UI 直接绑定。</summary>
    public static readonly AiLevel[] All = [Beginner, Classmate, Senior, Master];

    /// <summary>按 0..3 取档位，越界自动收敛到边界。</summary>
    public static AiLevel FromIndex(int index) => All[Math.Clamp(index, 0, All.Length - 1)];
}
