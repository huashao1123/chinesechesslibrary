namespace ChineseChess.Core;

/// <summary>棋谱回放游标（无 UI）：上一步 / 下一步 / 跳转 / 播放状态。</summary>
public sealed class ReplayCursor
{
    private readonly IReadOnlyList<MoveRecord> _moves;
    private readonly string _initialFen;

    public ReplayCursor(IReadOnlyList<MoveRecord> moves, string? initialFen = null)
    {
        _moves = moves;
        _initialFen = initialFen ?? Fen.Initial;
        Ply = 0;
    }

    /// <summary>当前显示的半回合数（0 = 初始局面）。</summary>
    public int Ply { get; private set; }
    public bool IsPlaying { get; private set; }
    public int Count => _moves.Count;
    public bool CanNext => Ply < Count;
    public bool CanPrevious => Ply > 0;

    public void Next() { if (CanNext) Ply++; }
    public void Previous() { if (CanPrevious) Ply--; }
    public void Seek(int ply) => Ply = Math.Clamp(ply, 0, Count);
    public void Play() => IsPlaying = true;
    public void Pause() => IsPlaying = false;

    /// <summary>从记录的初始局面（缺省为标准初始局面）重放到当前游标的局面。</summary>
    public Board BuildBoard()
    {
        var board = Fen.Parse(_initialFen);
        for (var i = 0; i < Ply; i++) MoveGenerator.MakeMove(board, _moves[i].Move);
        return board;
    }
}
