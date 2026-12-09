namespace ChineseChess.Core;

/// <summary>
/// 「一次连续使用」内的休息累计计数器（纯内存、可单测）。
/// <para>
/// 口径：完成一局 +1 局并累加对局时长；不足 10 手的短局只累加时长、不计局数。
/// 任一条件达到阈值即触发休息。计数不在这里落盘——跨进程恢复由 <see cref="IRestSessionStore"/> 负责，
/// 是否开启新会话由 <see cref="RestSessionPolicy"/> 判断。
/// </para>
/// </summary>
public sealed class RestSessionCounter
{
    private readonly int _maxGames;
    private readonly int _maxSeconds;

    public RestSessionCounter(int maxGames, int maxSeconds)
    {
        if (maxGames <= 0) throw new ArgumentOutOfRangeException(nameof(maxGames));
        if (maxSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(maxSeconds));
        _maxGames = maxGames;
        _maxSeconds = maxSeconds;
    }

    /// <summary>本次使用累计完成的局数（不含短局退出）。</summary>
    public int Games { get; private set; }

    /// <summary>本次使用累计的对局在线秒数（含短局退出）。</summary>
    public int Seconds { get; private set; }

    /// <summary>是否已达到休息阈值。</summary>
    public bool ReachedRest => Games >= _maxGames || Seconds >= _maxSeconds;

    /// <summary>完成一局：局数 +1、时长累加；返回是否达到阈值。</summary>
    public bool AddCompletedGame(int playedSeconds)
    {
        Games++;
        AddSeconds(playedSeconds);
        return ReachedRest;
    }

    /// <summary>未完成短局：只累加时长，不计局数；返回是否达到阈值。</summary>
    public bool AddAbandonedGame(int playedSeconds)
    {
        AddSeconds(playedSeconds);
        return ReachedRest;
    }

    /// <summary>从持久化状态恢复（不校验阈值，由调用方决定）。</summary>
    public void Restore(int games, int seconds)
    {
        Games = Math.Max(0, games);
        Seconds = Math.Clamp(seconds, 0, _maxSeconds);
    }

    public void Reset()
    {
        Games = 0;
        Seconds = 0;
    }

    private void AddSeconds(int playedSeconds)
    {
        // 单次时长最多计到阈值，防止异常值一次就触发。
        Seconds = Math.Clamp(Seconds + Math.Clamp(playedSeconds, 0, _maxSeconds), 0, _maxSeconds);
    }
}
