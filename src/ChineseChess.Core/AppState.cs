namespace ChineseChess.Core;

/// <summary>应用状态。硬约束由 <see cref="AppStateMachine"/> 守卫，不靠 UI 禁用。</summary>
public enum AppState
{
    Idle,
    Playing,
    Reviewing,
    Resting
}
