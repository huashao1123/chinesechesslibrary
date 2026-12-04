namespace ChineseChess.Core;

/// <summary>休息状态的持久化数据（单行表 rest_state）。</summary>
public sealed class RestState
{
    public int TotalSeconds { get; set; } = 600;
    public long RemainingMs { get; set; }
    public bool IsResting { get; set; }
    public long MonotonicAnchor { get; set; }
    public DateTime? WallAnchorUtc { get; set; }
    public bool FirstGameDone { get; set; }
}

/// <summary>休息状态存储端口。由 Storage 项目实现（SQLite）。</summary>
public interface IRestStateStore
{
    RestState Load();
    void Save(RestState state);
}
