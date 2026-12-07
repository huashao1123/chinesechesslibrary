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
            AppState.Playing => next is AppState.Reviewing or AppState.Idle,
            AppState.Reviewing => next is AppState.Resting,
            AppState.Resting => next is AppState.Idle,
            _ => false
        };
        if (!legal)
            throw new InvalidOperationException($"非法状态转移：{Current} → {next}");
        Current = next;
        return Current;
    }

    /// <summary>
    /// 对局中途退出（未终局、&lt;10 手不记负）时走这条合法转移：Playing → Idle。
    /// 与 <see cref="ResetToIdle"/> 不同，它是状态机认可的正常流转，不是异常恢复。
    /// </summary>
    public bool TryExitGame()
    {
        if (Current != AppState.Playing) return false;
        Current = AppState.Idle;
        return true;
    }

    /// <summary>从任意状态重置到 Idle（仅供应用启动/异常恢复，不参与正常流转）。</summary>
    public void ResetToIdle() => Current = AppState.Idle;
}
