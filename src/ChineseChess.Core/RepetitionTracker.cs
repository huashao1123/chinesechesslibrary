namespace ChineseChess.Core;

/// <summary>
/// 重复局面 / 长将判定用的历史栈。每个局面键记出现次数；同时记每手「谁走的、是否将军、走后局面键」。
/// <para>长将：某局面第 3 次出现，且自第 2 次出现以来该方每手都在将军 → 判该方负。</para>
/// </summary>
public sealed class RepetitionTracker
{
    private readonly struct Ply(Side mover, bool gaveCheck, ulong keyAfter)
    {
        public readonly Side Mover = mover;
        public readonly bool GaveCheck = gaveCheck;
        public readonly ulong KeyAfter = keyAfter;
    }

    private readonly Dictionary<ulong, int> _counts = [];
    private readonly List<Ply> _plies = [];

    /// <summary>推入一手：<paramref name="keyAfter"/> 是走完后的局面键（含走子方），<paramref name="gaveCheck"/> 表示这手是否将军。</summary>
    public int Push(ulong keyAfter, Side mover, bool gaveCheck)
    {
        _counts.TryGetValue(keyAfter, out var count);
        count++;
        _counts[keyAfter] = count;
        _plies.Add(new Ply(mover, gaveCheck, keyAfter));
        return count;
    }

    /// <summary>撤销最后一手（简单悔棋路径；完整悔棋建议从存档重放）。</summary>
    public void Pop()
    {
        if (_plies.Count == 0) return;
        var last = _plies[^1];
        _plies.RemoveAt(_plies.Count - 1);
        if (_counts.TryGetValue(last.KeyAfter, out var count))
        {
            if (count <= 1) _counts.Remove(last.KeyAfter);
            else _counts[last.KeyAfter] = count - 1;
        }
    }

    /// <summary>该局面出现次数。</summary>
    public int Count(ulong key) => _counts.TryGetValue(key, out var c) ? c : 0;

    /// <summary>历史手数。</summary>
    public int CountPlies => _plies.Count;

    /// <summary>
    /// 长将判定：局面键至少出现 3 次，且从第 2 次出现到第 3 次出现之间，
    /// <paramref name="side"/> 的每一手都在将军（中间不能夹该方的非将军手）。
    /// </summary>
    public bool IsLongCheckBy(ulong key, Side side)
    {
        if (Count(key) < 3) return false;

        // 从后往前找最近两次该局面出现的位置（位置 = ply 索引）。
        var last = -1;
        var secondLast = -1;
        for (var i = _plies.Count - 1; i >= 0; i--)
        {
            if (_plies[i].KeyAfter != key) continue;
            if (last < 0) last = i;
            else { secondLast = i; break; }
        }
        if (last < 0 || secondLast < 0) return false;

        // 局面键含走子方，同一局面两次出现之间必然是红黑交替的偶数手。
        // 因此只看该方自己下的那些手：每一手都必须将军；对方的手不影响判定。
        var sawMoverPly = false;
        for (var i = secondLast + 1; i <= last; i++)
        {
            var p = _plies[i];
            if (p.Mover != side) continue;      // 对方的应招不参与长将判定
            sawMoverPly = true;
            if (!p.GaveCheck) return false;     // 该方中间夹了一手非将军 → 不是长将
        }
        return sawMoverPly;
    }

    public void Clear()
    {
        _counts.Clear();
        _plies.Clear();
    }
}
