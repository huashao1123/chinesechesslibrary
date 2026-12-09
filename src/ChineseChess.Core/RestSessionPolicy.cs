namespace ChineseChess.Core;

/// <summary>
/// 「一次连续使用」的边界判定。纯函数，便于覆盖边界场景。
/// <para>
/// 新会话条件（任一成立）：没有历史记录、空闲超过 <see cref="IdleTimeout"/>、或跨了自然日。
/// 这样「下 9 局后退出、马上重开」不会清零，堵住靠重启绕过累计的漏洞。
/// </para>
/// </summary>
public static class RestSessionPolicy
{
    /// <summary>离开应用超过该时长即视为新的一次使用。</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

    public static bool ShouldStartNewSession(
        DateTime? lastActivityUtc, DateTime? sessionDate, DateTime nowLocal, DateTime nowUtc)
    {
        if (lastActivityUtc is null || sessionDate is null) return true;

        var idle = nowUtc - lastActivityUtc.Value;
        if (idle > IdleTimeout) return true;

        return sessionDate.Value.Date != nowLocal.Date;
    }
}
