namespace ChineseChess.Core;

/// <summary>时钟端口。隔离单调时钟与墙上时钟，便于单测注入假时钟。</summary>
public interface IClock
{
    /// <summary>进程单调时钟毫秒（Stopwatch，免疫系统时间修改）。</summary>
    long MonotonicMs { get; }

    /// <summary>墙上时钟（UTC），用于跨进程流逝计算。</summary>
    DateTime WallUtcNow { get; }
}

/// <summary>系统时钟实现。</summary>
public sealed class SystemClock : IClock
{
    private static readonly long Start = System.Diagnostics.Stopwatch.GetTimestamp();

    public long MonotonicMs =>
        (long)((System.Diagnostics.Stopwatch.GetTimestamp() - Start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

    public DateTime WallUtcNow => DateTime.UtcNow;
}
