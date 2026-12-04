namespace ChineseChess.Core;

/// <summary>
/// 应用状态机：Idle → Playing → Reviewing → Resting → Idle。
/// <para>Playing 不能直接跳 Resting；Reviewing/Resting 不可逆、无取消。</para>
/// </summary>
public sealed class AppStateMachine
{
    public AppState Current { get; private set; } = AppState.Idle;

    /// <summary>能否开新局：仅 Idle 可以（Resting 期间按钮不渲染）。</summary>
    public bool CanStartNewGame => Current == AppState.Idle;

    /// <summary>状态转移。非法转移抛 InvalidOperationException。</summary>
    public AppState TransitionTo(AppState next)
    {
        var legal = Current switch
        {
            AppState.Idle => next is AppState.Playing,
            AppState.Playing => next is AppState.Reviewing,
            AppState.Reviewing => next is AppState.Resting,
            AppState.Resting => next is AppState.Idle,
            _ => false
        };
        if (!legal)
            throw new InvalidOperationException($"非法状态转移：{Current} → {next}");
        Current = next;
        return Current;
    }

    /// <summary>从任意状态重置到 Idle（仅供应用启动/异常恢复，不参与正常流转）。</summary>
    public void ResetToIdle() => Current = AppState.Idle;
}
