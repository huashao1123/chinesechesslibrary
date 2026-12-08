using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Analysis;

/// <summary>
/// 确定性复盘分析。
/// <para>
/// 核心口径：**逐手精确搜索**。对玩家走过的每一手，在走子前的局面用固定深度、全窗口搜索
/// 求「最佳着法分」与「实际着法分」，两者之差（走子方视角）就是决策损失。
/// 不能再用落库的静态评估分差——静态评估看不到「走完之后会被吃」，会把白送车算成几乎无损。
/// </para>
/// <para>
/// 损失 ≥ <see cref="AnalysisOptions.BlunderThresholdCp"/> 的手记为失误，按损失降序取 ≤3 个关键点
/// （相邻 3 手只留最大、输局强制含崩盘手）。每个关键点再按搜索结果分类：
/// 漏杀 / 送子 / 漏吃 / 一般。
/// </para>
/// </summary>
public sealed class ReviewAnalyzer : IReviewAnalyzer
{
    public ReviewReport Analyze(GameRecord record, AnalysisOptions options, CancellationToken cancellationToken = default)
        => Analyze(record, options, cancellationToken, onProgress: null);

    /// <summary>
    /// 带进度的分析重载：<paramref name="onProgress"/> 在每分析完一手玩家着法后回调 (已完成, 总数)，
    /// 供 UI 显示进度。接口签名保持不变，避免动 Core 契约。
    /// </summary>
    public ReviewReport Analyze(GameRecord record, AnalysisOptions options,
        CancellationToken cancellationToken, Action<int, int>? onProgress)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (record.Moves.Count == 0) return new ReviewReport([]);

        // 复盘用「无失误」档：固定深度、无噪声、无失误注入，保证同一棋谱每次分析结果一致。
        var level = new AiLevel("review", options.Depth, Noise: 0,
            BlunderRate: 0, MinBlunderLoss: 0, MaxBlunderLoss: 0, TimeLimitMs: 0);
        var analyzer = new Search(options.Seed);

        // 1. 逐手精确评分：只分析玩家自己的着法。
        var scored = new List<(int Index, int Loss, Move Best, int BestScore)>();
        var playerMoveIndexes = new List<int>();
        for (var i = 0; i < record.Moves.Count; i++)
            if (record.Moves[i].Mover == record.PlayerSide) playerMoveIndexes.Add(i);

        var done = 0;
        foreach (var i in playerMoveIndexes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onProgress?.Invoke(done++, playerMoveIndexes.Count);

            var move = record.Moves[i];
            var boardAt = ReplayTo(record, i);
            var (best, bestScore) = FindBest(analyzer, boardAt, move.Mover, level, cancellationToken);

            // 棋谱可能来自旧版本/被手改，着法未必合法：此时无法评估，跳过而不是让整盘复盘崩掉。
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(boardAt, move.Mover, legal);
            if (best == default || !legal.Contains(move.Move)) continue;

            var playedScore = analyzer.EvaluateMoveAtDepth(boardAt, move.Mover, move.Move, options.Depth, cancellationToken);

            // 只有唯一合法着法时，FindBestMove 走的是「单根着法」早退分支，Score 固定为 0，
            // 不能拿来当最佳分；此时玩家没有选择余地，损失必然为 0。
            var loss = best == move.Move ? 0 : bestScore - playedScore;
            scored.Add((i, loss, best, bestScore));
        }

        // 2. 只把损失达到阈值的手算作失误。
        var blunders = scored.Where(s => s.Loss >= options.BlunderThresholdCp).ToList();
        if (blunders.Count == 0) return new ReviewReport([]);

        // 3. 取损失最大的前 8。
        var candidates = blunders.OrderByDescending(x => x.Loss).Take(8).ToList();

        // 4. 相邻 3 手内只保留损失最大者。
        var merged = new List<int>();
        foreach (var (index, _, _, _) in candidates)
        {
            if (merged.Any(j => Math.Abs(j - index) <= 2)) continue;
            merged.Add(index);
        }

        // 5. 输局强制包含崩盘手（损失最大者），并确保它不会被后面的 Take 截掉。
        if (IsPlayerLoss(record))
        {
            var worst = blunders.OrderByDescending(x => x.Loss).First().Index;
            merged.Remove(worst);
            merged.Insert(0, worst);
        }

        // 6. 取前 3，按 ply 排序。
        var selected = merged.Take(3).OrderBy(i => i).ToArray();

        var points = new List<KeyPoint>();
        foreach (var idx in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var s = scored.First(x => x.Index == idx);
            var move = record.Moves[idx];
            var boardAt = ReplayTo(record, idx);
            var beforeFen = Fen.ToFen(boardAt, move.Mover);

            var (errorType, threats) = Classify(
                boardAt, move, s.Best, options);
            var suggestions = new[] { (int)s.Best.From, (int)s.Best.To };

            points.Add(new KeyPoint(
                idx, errorType, s.Loss, move.Move, s.Best, beforeFen, threats, suggestions));
        }

        return new ReviewReport(points);
    }

    /// <summary>在走子前的局面里搜索最佳着法（固定深度、无噪声）。</summary>
    private static (Move Best, int Score) FindBest(Search analyzer, Board boardAt, Side mover,
        AiLevel level, CancellationToken ct)
    {
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(boardAt, mover, legal);
        if (legal.Count == 0) return (default, -Search.MateScore);

        // 全窗口根搜索：Score 与每个根走法的分数都是精确值，才能和 EvaluateMoveAtDepth 相减。
        var result = analyzer.FindBestMove(boardAt.Clone(), mover, level, ct, exactRootScores: true);
        // 理论上总有最佳着法；若搜索异常返回空，退化为合法首手，避免把「无建议」当成失误。
        var best = legal.Contains(result.BestMove) ? result.BestMove : legal[0];
        return (best, result.Score);
    }

    /// <summary>
    /// 归到玩家名下的失误关键点数，用于 games.blunder_count（难度自适应）。
    /// 关键点已按「逐手搜索损失 ≥ 阈值」筛出，因此这里就是玩家的真实失误数（最多 3）。
    /// </summary>
    public static int CountPlayerKeyPoints(ReviewReport report, Side playerSide)
    {
        ArgumentNullException.ThrowIfNull(report);
        // Ply 是 0-based 着法下标；报告里没有存 Mover，按「初始红先」推算（与 Analyze 的口径一致）。
        return report.Points.Count(p => (p.Ply % 2 == 0 ? Side.Red : Side.Black) == playerSide);
    }

    private static bool IsPlayerLoss(GameRecord record) => record.Result == 2;

    /// <summary>从棋谱记录的初始局面（缺省为标准初始局面）重放到指定半回合。</summary>
    private static Board ReplayTo(GameRecord record, int plyIndex)
    {
        var board = Fen.Parse(record.InitialFen ?? Fen.Initial);
        for (var i = 0; i < plyIndex; i++)
            MoveGenerator.MakeMove(board, record.Moves[i].Move);
        return board;
    }

    /// <summary>
    /// 失误分类。所有判定都基于「走子前局面 + 最佳着法」，与损失口径一致。
    /// 优先级：漏杀 → 送子 → 漏吃 → 一般。
    /// </summary>
    private static (ErrorType Type, IReadOnlyList<int> Threats) Classify(
        Board boardAt, MoveRecord played, Move best, AnalysisOptions options)
    {
        var opponent = Piece.Opponent(played.Mover);

        // 漏杀：本可以一步取胜却没走。最佳着法走完后对方无合法着法即负——
        // 中国象棋将死与困毙都判负，所以两者都算「漏杀」。
        if (best != default && best != played.Move)
        {
            var afterBest = boardAt.Clone();
            MoveGenerator.MakeMove(afterBest, best);
            if (IsLost(afterBest, opponent))
                return (ErrorType.MissMate, []);
        }

        // 送子：走完之后，被移动的棋子（或走到目标格上的子）在对方一步之内可被白吃。
        // 用「对方最佳着法能否吃到该子且净收益 ≥ 阈值」判定，不再依赖静态分。
        var movedTo = played.Move.To;
        var movedPiece = boardAt[played.Move.From];
        if (movedPiece != 0)
        {
            var afterPlayed = boardAt.Clone();
            MoveGenerator.MakeMove(afterPlayed, played.Move);
            if (CanCaptureProfitably(afterPlayed, opponent, movedTo, movedPiece, options))
                return (ErrorType.HangPiece, [movedTo]);
        }

        // 漏吃：最佳着法是净得 ≥ 阈值的吃子，玩家却走了别的（非吃子或吃了更小的）。
        if (best != default && best != played.Move && boardAt[best.To] != 0)
        {
            // 复核：最佳吃子确实安全（对方吃回后净收益仍 ≥ 阈值），避免推荐「吃了被反吃」。
            var afterBest = boardAt.Clone();
            var gained = MoveGenerator.MakeMove(afterBest, best);
            var recapture = BestCaptureValue(afterBest, opponent, best.To);
            var netGain = Evaluation.ValueOf(Piece.TypeOf(gained)) - recapture;
            if (netGain >= options.BlunderThresholdCp)
                return (ErrorType.MissCapture, []);
        }

        return (ErrorType.Generic, []);
    }

    /// <summary>该方是否已负：无合法着法。中国象棋将死与困毙都判负，故不再区分是否被将军。</summary>
    private static bool IsLost(Board board, Side side)
    {
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, moves);
        return moves.Count == 0;
    }

    /// <summary>
    /// 对方是否能白吃 <paramref name="target"/> 上的子。
    /// 条件：吃子本身合法、被吃子价值 ≥ 阈值、且吃子后我方一步内吃不到同等或更大的子（净收益 ≥ 阈值）。
    /// </summary>
    private static bool CanCaptureProfitably(Board board, Side opponent,
        int target, sbyte piece, AnalysisOptions options)
    {
        var pieceValue = Evaluation.ValueOf(Piece.TypeOf(piece));
        if (pieceValue < options.BlunderThresholdCp) return false;

        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, opponent, moves);
        foreach (var m in moves)
        {
            if (m.To != target || board[m.To] == 0) continue;
            var after = board.Clone();
            MoveGenerator.MakeMove(after, m);
            // 吃子后我方能否反吃：反吃价值 ≥ 被吃子价值时，对方这一步不赚，不算白吃。
            var recapture = BestCaptureValue(after, Piece.Opponent(opponent), m.To);
            if (pieceValue - recapture >= options.BlunderThresholdCp) return true;
        }
        return false;
    }

    /// <summary>该方在一步之内能吃掉 <paramref name="target"/> 上棋子的最大价值（0 表示吃不到）。</summary>
    private static int BestCaptureValue(Board board, Side side, int target)
    {
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, moves);
        var best = 0;
        foreach (var m in moves)
        {
            if (m.To != target || board[m.To] == 0) continue;
            var value = Evaluation.ValueOf(Piece.TypeOf(board[m.To]));
            if (value > best) best = value;
        }
        return best;
    }
}
