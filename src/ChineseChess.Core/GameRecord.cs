namespace ChineseChess.Core;

/// <summary>悔棋事件（含归因）。</summary>
public readonly record struct UndoEvent(int Ply, UndoReason Reason, DateTime AtUtc);

/// <summary>
/// 完整棋谱：走法序列 + 结果 + 时间 + 元数据。落库与回放的唯一数据源。
/// </summary>
public sealed class GameRecord
{
    public required Guid Id { get; init; }
    public required DateTime StartedAtUtc { get; init; }
    public DateTime? EndedAtUtc { get; init; }
    public required int AiLevelIndex { get; init; }
    public required string AiLevelName { get; init; }
    public required Side PlayerSide { get; init; }
    public int Result { get; init; }          // 0=进行中 1=玩家胜 2=玩家负 3=和
    public GameEndReason EndReason { get; init; }
    /// <summary>列表查询从 games.move_count 读取的计数；未加载完整棋谱时用于显示真实手数。</summary>
    public int? RecordedMoveCount { get; init; }
    /// <summary>列表查询从 games.undo_count 读取的计数。</summary>
    public int? RecordedUndoCount { get; init; }
    public int MoveCount => RecordedMoveCount ?? Moves.Count;
    public int UndoCount => RecordedUndoCount ?? UndoEvents.Count;
    public int? BlunderCount { get; init; }
    public int? FixedCount { get; init; }
    public bool ReviewSkipped { get; init; }
    public bool IsComplete { get; init; }
    public string? FinalFen { get; init; }
    /// <summary>
    /// 初始局面 FEN。为 null 时按标准初始局面（<see cref="Fen.Initial"/>）解释。
    /// 复盘/回放重放棋谱时必须从这里开始，否则残局棋谱会重放错位。
    /// </summary>
    public string? InitialFen { get; init; }
    public required IReadOnlyList<MoveRecord> Moves { get; init; }
    public required IReadOnlyList<UndoEvent> UndoEvents { get; init; }
}
