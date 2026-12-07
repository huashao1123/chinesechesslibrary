using System.Diagnostics;

namespace ChineseChess.Core.Engine;

/// <summary>一个根走法及其搜索分数。</summary>
public readonly record struct ScoredMove(Move Move, int Score);

/// <summary>搜索输出。</summary>
public sealed class SearchResult
{
    public Move BestMove { get; init; }
    public int Score { get; init; }
    public int Depth { get; init; }
    public long Nodes { get; init; }
    public TimeSpan Elapsed { get; init; }

    /// <summary>全部根走法及其分数。难度层用它做「人类失误分布」采样。</summary>
    public IReadOnlyList<ScoredMove> RootMoves { get; init; } = [];

    /// <summary>是否因超时提前返回（此时 <see cref="Depth"/> 是最后完成的深度）。</summary>
    public bool TimedOut { get; init; }
}

/// <summary>AI 引擎契约。UI 层只依赖这个接口，不依赖具体搜索实现。</summary>
public interface IEngine
{
    /// <summary>同步搜索。CPU 密集，**不要在 UI 线程直接调用**。</summary>
    SearchResult FindBestMove(Board board, Side side, AiLevel level, CancellationToken cancellationToken = default);

    /// <summary>异步包装，内部走线程池。</summary>
    Task<SearchResult> FindBestMoveAsync(Board board, Side side, AiLevel level, CancellationToken cancellationToken = default);
}

/// <summary>
/// 极小化极大搜索：negamax + alpha-beta + 迭代加深 + 静态搜索。
/// <para>
/// 三个必须有的东西，少一个 AI 就会显得蠢：
/// <list type="number">
/// <item>静态搜索（quiescence）：不做的话，AI 在搜索边界吃子后不继续算，会以为赚了实际被反杀——「水平线效应」。</item>
/// <item>走法排序（MVV-LVA）：alpha-beta 的效率完全取决于先搜哪个。不排序的剪枝率会差一个数量级。</item>
/// <item>迭代加深：先用浅层结果定序，深层搜索更快找到好棋，也让超时能安全返回。</item>
/// </list>
/// </para>
/// </summary>
public sealed class Search : IEngine
{
    /// <summary>将死分数。远大于任何子力总和，确保「宁可丢车也要避免被将死」。</summary>
    public const int MateScore = 30_000;

    private const int Infinity = 1_000_000;
    private const int MaxQuiescenceDepth = 8;

    // 只有随机源是实例状态（seed 决定可复现性），用 lock 保证并发调用不踩踏。
    // 其它搜索状态全部放进 per-call 的 Context，同一实例可被并发安全地调用。
    private readonly Random _rng;
    private readonly int _noiseSeed;

    /// <summary>单次搜索的可变状态。绝不作为实例字段共享。</summary>
    private sealed class SearchContext
    {
        public required Board Board { get; init; }
        public long Nodes;
        public long Deadline;
        public bool TimedOut;
        public CancellationToken Cancellation;
        public int NoiseAmplitude;
        public int NoiseSeed;
        public readonly int[] OrderKeys = new int[Board.Size * Board.Size];

        // 搜索路径上的局面键栈（含走子方），用于识别「走出重复局面 / 长将」。
        // 根局面在 FindBestMove 里压入；之后每走一手压入走完后的键、回退时弹出。
        public readonly List<ulong> PathKeys = new(64);
        // PathChecks[i] = 「从 PathKeys[i] 这个局面出发的那一手是否将军」，长度与 PathKeys 对齐。
        public readonly List<bool> PathChecks = new(64);
        /// <summary>根局面的走子方；PathKeys[i] 的走子方按 i 的奇偶推算（偶数=RootSide）。</summary>
        public Side RootSide;

        // 每层一个走法缓冲区，避免搜索热路径上每节点 new List<Move>（H-6）。
        // 最大深度 = MaxDepth(6) + 静态搜索延伸(8) + 余量，按 32 层预分配足够。
        public readonly List<Move>[] MoveBuffers = CreateBuffers(32);
        public readonly List<Move> QuiBuffer = new(64);
        public readonly List<Move> QuiCaptures = new(32);

        private static List<Move>[] CreateBuffers(int count)
        {
            var buffers = new List<Move>[count];
            for (var i = 0; i < count; i++) buffers[i] = new List<Move>(64);
            return buffers;
        }

        public bool ShouldStop()
            => Cancellation.IsCancellationRequested || Stopwatch.GetTimestamp() > Deadline;
    }

    /// <summary><paramref name="seed"/> 固定时，失误注入可复现（测试用）。</summary>
    public Search(int? seed = null)
    {
        _rng = seed is null ? new Random() : new Random(seed.Value);
        _noiseSeed = seed ?? 0;
    }

    public SearchResult FindBestMove(Board board, Side side, AiLevel level, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(level);

        var started = Stopwatch.GetTimestamp();
        var ctx = new SearchContext
        {
            Board = board.Clone(),              // 内部克隆，保证调用方的棋盘不被并发修改
            Cancellation = cancellationToken,
            NoiseAmplitude = level.Noise,        // 档位噪声：模拟「看错形势」
            NoiseSeed = _noiseSeed,
            Deadline = level.TimeLimitMs <= 0
                ? long.MaxValue
                : started + (long)(level.TimeLimitMs / 1000.0 * Stopwatch.Frequency)
        };

        var rootMoves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(ctx.Board, side, rootMoves);

        if (rootMoves.Count == 0)
        {
            return Finish(ctx, default, -MateScore, 0, started, [], timedOut: false);
        }

        if (rootMoves.Count == 1)
        {
            return Finish(ctx, rootMoves[0], 0, 1, started, [new ScoredMove(rootMoves[0], 0)], timedOut: false);
        }

        // 根节点记录搜索起点局面键（含走子方）；子节点走完一手后压入新键，回退时弹出。
        ctx.RootSide = side;
        ctx.PathKeys.Add(Zobrist.Compute(ctx.Board, side));
        ctx.PathChecks.Add(false);

        var ordered = rootMoves;
        List<ScoredMove>? lastComplete = null;
        var completedDepth = 0;

        // 需要做失误注入的档位，根节点用全窗口拿到每个走法的**精确**分数；
        // 不需要注入的档位正常用 alpha 剪枝——否则 44 个根走法各搜一遍全窗口，深度根本上不去。
        var needExactScores = level.BlunderRate > 0;

        for (var depth = 1; depth <= level.MaxDepth; depth++)
        {
            var scored = new List<ScoredMove>(ordered.Count);
            var bestScore = -Infinity;
            var alpha = -Infinity;

            foreach (var move in ordered)
            {
                if (ctx.ShouldStop())
                {
                    ctx.TimedOut = true;
                    break;
                }

                var captured = MoveGenerator.MakeMove(ctx.Board, move);
                var score = needExactScores
                    ? -Negamax(ctx, Piece.Opponent(side), depth - 1, -Infinity, Infinity, 1)
                    : -Negamax(ctx, Piece.Opponent(side), depth - 1, -Infinity, -alpha, 1);
                MoveGenerator.UnmakeMove(ctx.Board, move, captured);

                scored.Add(new ScoredMove(move, score));
                if (score > bestScore) bestScore = score;
                if (score > alpha) alpha = score;
            }

            // 超时发生在最后一手搜索内部时，最后一个分数只是部分搜索结果，
            // 不能把这一轮当成「完整深度」。否则可能用它选出很差的着法。
            if (scored.Count == ordered.Count && !ctx.TimedOut)
            {
                lastComplete = scored;
                completedDepth = depth;

                // 用本轮结果给下一轮定序：好的先搜，剪枝更早
                ordered = [.. scored.OrderByDescending(x => x.Score).Select(x => x.Move)];

                // 已经找到确定的杀棋，再深也不会更好
                if (Math.Abs(bestScore) > MateScore - 200) break;
            }

            if (ctx.TimedOut) break;
        }

        var final = lastComplete ?? [new ScoredMove(ordered[0], 0)];
        var chosen = ChooseWithHumanError(final, level);
        var finalScore = final.FirstOrDefault(x => x.Move == chosen).Score;

        return Finish(ctx, chosen, finalScore, completedDepth, started, final, ctx.TimedOut);
    }

    public Task<SearchResult> FindBestMoveAsync(Board board, Side side, AiLevel level,
        CancellationToken cancellationToken = default)
        => Task.Run(() => FindBestMove(board, side, level, cancellationToken), cancellationToken);

    // ============================================================
    // 搜索
    // ============================================================

    private int Negamax(SearchContext ctx, Side side, int depth, int alpha, int beta, int ply)
    {
        ctx.Nodes++;

        if ((ctx.Nodes & 1023) == 0 && ctx.ShouldStop())
        {
            ctx.TimedOut = true;
            return 0;
        }

        if (depth <= 0) return Quiescence(ctx, side, alpha, beta, 0);

        var moves = ctx.MoveBuffers[Math.Min(ply, ctx.MoveBuffers.Length - 1)];
        MoveGenerator.GenerateLegalMoves(ctx.Board, side, moves);

        if (moves.Count == 0) return -MateScore + ply;   // 将死或困毙，越晚发生越好

        OrderMoves(ctx, moves);

        var best = -Infinity;

        foreach (var move in moves)
        {
            var captured = MoveGenerator.MakeMove(ctx.Board, move);
            var givesCheck = MoveGenerator.IsInCheck(ctx.Board, Piece.Opponent(side));
            var keyAfter = Zobrist.Compute(ctx.Board, Piece.Opponent(side));

            int score;
            if (IsRepetitionOnPath(ctx, keyAfter, out var lastSeen))
            {
                // 走出重复局面：按和棋分处理，避免 AI 为了躲坏局面无限循环；
                // 若从上次出现到现在本方每一手都在将军，则是长将，按规则判负。
                var longCheck = IsLongCheck(ctx, lastSeen, ctx.PathKeys.Count, side);
                score = longCheck ? -MateScore + ply : 0;
            }
            else
            {
                ctx.PathKeys.Add(keyAfter);
                ctx.PathChecks.Add(givesCheck);
                score = -Negamax(ctx, Piece.Opponent(side), depth - 1, -beta, -alpha, ply + 1);
                ctx.PathKeys.RemoveAt(ctx.PathKeys.Count - 1);
                ctx.PathChecks.RemoveAt(ctx.PathChecks.Count - 1);
            }
            MoveGenerator.UnmakeMove(ctx.Board, move, captured);

            if (ctx.TimedOut) return best == -Infinity ? 0 : best;

            if (score > best) best = score;
            if (score > alpha) alpha = score;
            if (alpha >= beta) break;                    // beta 截断
        }

        return best;
    }

    /// <summary>路径上（含根）是否已出现该局面键；出现则给出上一次出现的下标。</summary>
    private static bool IsRepetitionOnPath(SearchContext ctx, ulong key, out int lastSeen)
    {
        lastSeen = -1;
        // List 按下标遍历，避免 foreach 分配枚举器。
        for (var i = ctx.PathKeys.Count - 1; i >= 0; i--)
        {
            if (ctx.PathKeys[i] != key) continue;
            lastSeen = i;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 长将判定：局面 <c>PathKeys[currentIndex]</c>（即将走出的这一手）重复出现，
    /// 且从 <paramref name="lastSeen"/> 到 <paramref name="currentIndex"/> 之间，
    /// 走子方 <paramref name="side"/> 的每一手都在将军。
    /// <para>
    /// PathKeys[i] 的走子方 = (i 为偶数 ? RootSide : 对手)。同一局面两次出现之间长度必为偶数，
    /// 所以从 lastSeen 起每 2 个 ply 恰好是同一方走。只检查本方那几手，对方的应招不参与。
    /// </para>
    /// </summary>
    private static bool IsLongCheck(SearchContext ctx, int lastSeen, int currentIndex, Side side)
    {
        var opponent = Piece.Opponent(ctx.RootSide);
        for (var i = lastSeen; i < currentIndex; i += 2)
        {
            var mover = (i % 2 == 0) ? ctx.RootSide : opponent;
            if (mover != side) continue;
            if (!ctx.PathChecks[i]) return false;   // 本方夹了一手非将军 → 不是长将
        }
        return true;
    }

    /// <summary>静态搜索：只延伸吃子，把「吃子链」算完，消除水平线效应。</summary>
    private int Quiescence(SearchContext ctx, Side side, int alpha, int beta, int depth)
    {
        ctx.Nodes++;

        if ((ctx.Nodes & 1023) == 0 && ctx.ShouldStop())
        {
            ctx.TimedOut = true;
            return 0;
        }

        var standPat = Evaluation.Evaluate(ctx.Board, side);
        if (ctx.NoiseAmplitude > 0)
            standPat += DeterministicNoise(ctx, side);

        if (depth >= MaxQuiescenceDepth) return standPat;
        if (standPat >= beta) return beta;
        if (standPat > alpha) alpha = standPat;

        // 静态搜索只延伸吃子；all / captures 都用 context 级缓冲，避免每节点分配。
        var all = ctx.QuiBuffer;
        MoveGenerator.GenerateLegalMoves(ctx.Board, side, all);

        var captures = ctx.QuiCaptures;
        captures.Clear();
        foreach (var move in all)
            if (ctx.Board[move.To] != 0) captures.Add(move);

        OrderMoves(ctx, captures);

        for (var ci = 0; ci < captures.Count; ci++)
        {
            var move = captures[ci];
            var captured = MoveGenerator.MakeMove(ctx.Board, move);
            var score = -Quiescence(ctx, Piece.Opponent(side), -beta, -alpha, depth + 1);
            MoveGenerator.UnmakeMove(ctx.Board, move, captured);

            if (ctx.TimedOut) return alpha;
            if (score >= beta) return beta;
            if (score > alpha) alpha = score;
        }

        return alpha;
    }

    /// <summary>MVV-LVA：优先搜「吃大子、用小子吃」的走法。</summary>
    private static void OrderMoves(SearchContext ctx, List<Move> moves)
    {
        if (moves.Count < 2) return;

        // 先把排序键算好：Sort 的比较器会被调用 O(n log n) 次，不能在里面查棋盘
        foreach (var move in moves)
        {
            var target = ctx.Board[move.To];
            ctx.OrderKeys[move.From * Board.Size + move.To] = target == 0
                ? 0
                : Evaluation.ValueOf(Piece.TypeOf(target)) * 10
                  - Evaluation.ValueOf(Piece.TypeOf(ctx.Board[move.From])) / 10;
        }

        moves.Sort((a, b) => ctx.OrderKeys[b.From * Board.Size + b.To]
            .CompareTo(ctx.OrderKeys[a.From * Board.Size + a.To]));
    }

    /// <summary>
    /// 确定性评估噪声：由 seed + 局面键 + 走子方混合得到，同一 seed 下完全可复现。
    /// 用局面哈希而不是可变 Random，保证并发调用互不影响、也不依赖调用顺序。
    /// </summary>
    private static int DeterministicNoise(SearchContext ctx, Side side)
    {
        var h = (ulong)(uint)ctx.NoiseSeed;
        for (var i = 0; i < Board.Size; i++)
            h = (h ^ (ulong)(byte)(ctx.Board[i] + 128)) * 1099511628211UL;
        h ^= (ulong)(uint)(int)side + 0x9E3779B9UL;
        h ^= h >> 33;
        var span = 2 * ctx.NoiseAmplitude + 1;
        return (int)(h % (uint)span) - ctx.NoiseAmplitude;
    }

    // ============================================================
    // 难度：人类失误分布
    // ============================================================

    /// <summary>
    /// 按档位选择最终走法。
    /// <para>
    /// 关键：失误必须在 <see cref="AiLevel.MinBlunderLoss"/>..<see cref="AiLevel.MaxBlunderLoss"/> 区间内。
    /// 没有下界会白送车（人类不会犯），没有上界会走出荒谬的棋。
    /// </para>
    /// </summary>
    private Move ChooseWithHumanError(List<ScoredMove> scored, AiLevel level)
    {
        var best = scored[0];
        foreach (var item in scored)
        {
            if (item.Score > best.Score) best = item;
        }

        if (level.BlunderRate <= 0 || scored.Count <= 1) return best.Move;

        // _rng 是唯一的实例状态；加锁保证并发调用不会互相踩踏随机序列。
        double roll;
        lock (_rng) roll = _rng.NextDouble();
        if (roll > level.BlunderRate) return best.Move;

        var candidates = new List<Move>();
        foreach (var item in scored)
        {
            var loss = best.Score - item.Score;
            if (loss >= level.MinBlunderLoss && loss <= level.MaxBlunderLoss) candidates.Add(item.Move);
        }

        if (candidates.Count == 0) return best.Move;
        lock (_rng) return candidates[_rng.Next(candidates.Count)];
    }

    private static SearchResult Finish(SearchContext ctx, Move best, int score, int depth, long started,
        IReadOnlyList<ScoredMove> rootMoves, bool timedOut) => new()
        {
            BestMove = best,
            Score = score,
            Depth = depth,
            Nodes = ctx.Nodes,
            Elapsed = Stopwatch.GetElapsedTime(started),
            RootMoves = rootMoves,
            TimedOut = timedOut
        };
}
