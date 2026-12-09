namespace ChineseChess.Core;

/// <summary>「一次连续使用」的累计状态，用于跨进程恢复。</summary>
/// <param name="Games">已完成的局数。</param>
/// <param name="Seconds">累计对局在线秒数。</param>
/// <param name="LastActivityUtc">最后一次活动时间（UTC），用于判断空闲是否超过阈值。</param>
/// <param name="SessionDate">该次使用所属的本地日期，用于跨日清零。</param>
public readonly record struct RestSessionState(
    int Games,
    int Seconds,
    DateTime? LastActivityUtc,
    DateTime? SessionDate);

/// <summary>休息会话状态持久化端口。由 Storage 实现（复用 settings 表）。</summary>
public interface IRestSessionStore
{
    RestSessionState Load();
    void Save(RestSessionState state);
}
