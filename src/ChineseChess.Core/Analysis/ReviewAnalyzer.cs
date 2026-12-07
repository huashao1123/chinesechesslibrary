using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Analysis;

/// <summary>
/// 确定性复盘分析：读 moves 的走前/走后评估求 drop → top-8 → 相邻 3 手合并留最大 →
/// 输局强制含崩盘手 → 取 3。局部 Search 用固定档位 + 固定 seed，禁随机。
/// </summary>
public sealed class ReviewAnalyzer : IReviewAnalyzer
{
    public ReviewReport Analyze(GameRecord record, AnalysisOptions options, CancellationToken cancellationToken = default)
    {
        if (record.Moves.Count == 0) return new ReviewReport([]);

        // 1. drop = 走子方视角的分数损失（正数=变差）。
        // 红方永远是首手（Fen.Initial 为 "w"），与玩家执红/执黑无关；
        // 早期版本用 PlayerSide 当首手，导致执黑时每一手的走子方与 loss 符号全反。
        //
        // 关键修复：复盘只挑「玩家自己」的失误。原来把 AI 走的着法也一起按 drop 排序，
        // 结果关键点里混进 AI 的失误，界面却写成「你丢了一个子」——显示的其实是 AI 的失误。
        var scored = new List<(int Index, int Loss)>();
        for (var i = 0; i < record.Moves.Count; i++)
        {
            var mover = record.Moves[i].Mover;
            if (mover != record.PlayerSide) continue;   // 跳过 AI 的着法
            var m = record.Moves[i];
            var loss = EvalDelta.Loss(m.EvalBeforeCp, m.EvalAfterCp, mover);
            scored.Add((i, loss));
        }
        if (scored.Count == 0) return new ReviewReport([]);

        // 2. 取 drop 最大的前 8。
        var candidates = scored.OrderByDescending(x => x.Loss).Take(8).ToList();

        // 3. 相邻 3 手内只保留 drop 最大者。
        var merged = new List<int>();
        foreach (var (index, _) in candidates)
        {
            if (merged.Any(j => Math.Abs(j - index) <= 2)) continue;
            merged.Add(index);
        }

        // 4. 输局强制包含崩盘手（drop 最大者）。
        if (IsPlayerLoss(record) && scored.Count > 0)
        {
            var worst = scored.OrderByDescending(x => x.Loss).First().Index;
            if (!merged.Contains(worst)) merged.Insert(0, worst);
        }

        // 5. 取前 3，按 ply 排序。
        var selected = merged.Take(3).OrderBy(i => i).ToArray();

        // 复盘用的「无失误」档：Noise=0、BlunderRate=0，专门给建议着法。
        // 原来用 AiLevel.Classmate（Noise=90 / BlunderRate=0.35）会注入人类失误噪声，
        // 算出来的「最佳着法」本身可能就是坏棋，不能拿来当正确答案。
        var reviewLevel = new AiLevel("review", MaxDepth: 5, Noise: 0,
            BlunderRate: 0, MinBlunderLoss: 0, MaxBlunderLoss: 0, TimeLimitMs: 2000);
        var analyzer = new Search(options.Seed);
        var points = new List<KeyPoint>();
        foreach (var idx in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var move = record.Moves[idx];
            var mover = move.Mover;
            var loss = scored.First(s => s.Index == idx).Loss;

            // 走子前的局面：重放到 idx-1。
            var boardAt = ReplayTo(record, idx);
            var beforeFen = Fen.ToFen(boardAt, mover);

            var best = FindBetterMove(analyzer, boardAt, mover, move.Move, reviewLevel, cancellationToken);

            var errorType = Classify(analyzer, record, idx, move, best, reviewLevel, cancellationToken);
            var (threats, suggestions) = BuildHighlights(boardAt, best, errorType);

            // LossCp 必须是「走子方视角的损失」，与上面 scored 使用 EvalDelta.Loss 的口径一致；
            // 直接写 before-after 会让黑方走子的符号反号。
            points.Add(new KeyPoint(
                idx, errorType, loss,
                move.Move, best, beforeFen, threats, suggestions));
        }

        return new ReviewReport(points);
    }


    /// <summary>
    /// 在走子前的局面里找一个「更好、且不同于玩家实际走法」的着法。
    /// 绝不能把玩家刚走的那步当成建议——否则界面会说「更好的走法」却高亮同一个错棋，
    /// 第三屏还会把重走错棋判成「对了」。
    /// </summary>
    private static Move FindBetterMove(Search analyzer, Board boardAt, Side mover,
        Move played, AiLevel reviewLevel, CancellationToken ct)
    {
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(boardAt, mover, legal);
        if (legal.Count == 0) return played;

        var searchBoard = boardAt.Clone();
        var result = analyzer.FindBestMove(searchBoard, mover, reviewLevel, ct);
        if (result.BestMove != default && result.BestMove != played && legal.Contains(result.BestMove))
            return result.BestMove;

        // 搜索结果恰好就是玩家走的错棋（或返回空）：退而从合法着法里挑一个不同的。
        // 用静态评估给候选排序，取对走子方最有利的一个，至少不是原错棋。
        var moverSign = mover == Side.Red ? 1 : -1;   // Evaluate 恒为红方视角
        Move fallback = default;
        var bestScore = int.MinValue;
        foreach (var m in legal)
        {
            if (m == played) continue;
            var after = boardAt.Clone();
            MoveGenerator.MakeMove(after, m);
            var score = moverSign * Evaluation.Evaluate(after, Side.Red);
            if (score > bestScore) { bestScore = score; fallback = m; }
        }
        return fallback != default ? fallback : (legal.Count > 0 ? legal[0] : played);
    }

    /// <summary>
    /// 归到玩家名下的失误关键点数，用于 games.blunder_count（难度自适应）。
    /// <para>
    /// 关键点是从双方所有走法里按损失挑出来的，其中可能夹着 AI 的失误；
    /// 统计玩家失误时必须只数玩家自己走的那几手。
    /// 这里仍是「关键点」口径而不是逐手搜索的真实失误数——落库的评估只是走前/走后的静态分，
    /// 用它数失误会把「送子」这类最典型的失误全部漏掉，所以保留分析器搜索得出的口径。
    /// </para>
    /// </summary>
    public static int CountPlayerKeyPoints(ReviewReport report, Side playerSide)
    {
        ArgumentNullException.ThrowIfNull(report);
        // Ply 是 0-based 着法下标；报告里没有存 Mover，按「初始红先」推算（与 Analyze 的兜底口径一致）。
        return report.Points.Count(p => (p.Ply % 2 == 0 ? Side.Red : Side.Black) == playerSide);
    }

    private static bool IsPlayerLoss(GameRecord record) => record.Result == 2;

    /// <summary>
    /// 从初始局面重放到指定半回合。当前 GameRecord 不保存 initial_fen，
    /// 所有对局均由 Fen.Initial 开始，故此写法正确；若将来支持自定义开局，需同步改此处。
    /// </summary>
    private static Board ReplayTo(GameRecord record, int plyIndex)
    {
        var board = Fen.Parse(Fen.Initial);
        for (var i = 0; i < plyIndex; i++)
        {
            var m = record.Moves[i];
            MoveGenerator.MakeMove(board, m.Move);
        }
        return board;
    }

    private static ErrorType Classify(Search analyzer, GameRecord record, int idx, MoveRecord played, Move best,
        AiLevel reviewLevel, CancellationToken ct)
    {
        // miss_capture：一步内净得 ≥200 厘兵的吃子着法未走。
        // 必须做 2-3 层安全评估：白吃一个子却被反吃（净收益为负）不算「该吃没吃」，
        // 否则会教孩子去送子。净收益 = 吃到的子 − 走完后该子被对方立即吃掉时的损失。
        if (played.Captured == 0)
        {
            var board = ReplayTo(record, idx);
            var mover = played.Mover;
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(board, mover, legal);
            foreach (var m in legal)
            {
                var captured = board[m.To];
                var capturedType = Piece.TypeOf(captured);
                // 仕/相虽然标称 200 分，但不是有价值的「该吃的大子」；排除掉避免误报。
                if (captured == 0 || capturedType is PieceType.Advisor or PieceType.Bishop
                    || Evaluation.ValueOf(capturedType) < 200 || m == played.Move)
                    continue;

                var after = board.Clone();
                MoveGenerator.MakeMove(after, m);
                var opponent = Piece.Opponent(mover);
                var replies = new List<Move>(64);
                MoveGenerator.GenerateLegalMoves(after, opponent, replies);
                var worstReply = 0;
                foreach (var reply in replies)
                {
                    if (reply.To != m.To || after[reply.To] == 0) continue;
                    var recapture = Evaluation.ValueOf(Piece.TypeOf(after[reply.To]));
                    if (recapture > worstReply) worstReply = recapture;
                }

                // 净收益 = 吃到的子价值 − 被反吃时损失的价值；净收益 ≥200 才报。
                var netGain = Evaluation.ValueOf(capturedType) - worstReply;
                if (netGain >= 200) return ErrorType.MissCapture;
            }
        }

        // hang_piece：该手后 ≤2 手内该子被吃且损失 ≥200。
        if (played.Captured == 0 && idx + 2 < record.Moves.Count)
        {
            // 必须重放到 idx+1（走完该手之后），否则 played.Move.To 还是空格，
            // target != 0 恒为 false，本分支永远不可达。
            var board = ReplayTo(record, idx + 1);
            var target = board[played.Move.To];
            if (target != 0 && Evaluation.ValueOf(Piece.TypeOf(target)) >= 200)
            {
                for (var j = idx + 1; j <= Math.Min(idx + 2, record.Moves.Count - 1); j++)
                {
                    if (record.Moves[j].Move.To == played.Move.To && record.Moves[j].Captured != 0)
                        return ErrorType.HangPiece;
                }
            }
        }

        // miss_mate：复用同一个分析器与「无失误」复盘档位，透传取消令牌；
        // 不再 new Search(...).FindBestMove(..., AiLevel.Senior)——那一档会注入噪声与失误。
        var afterBoard = ReplayTo(record, idx + 1);
        var mateProbe = analyzer.FindBestMove(afterBoard, Piece.Opponent(played.Mover), reviewLevel, ct);
        if (mateProbe.Score >= Search.MateScore - 200) return ErrorType.MissMate;

        return ErrorType.Generic;
    }

    private static (IReadOnlyList<int> Threats, IReadOnlyList<int> Suggestions) BuildHighlights(
        Board board, Move best, ErrorType type)
    {
        var threats = type == ErrorType.HangPiece ? new[] { (int)best.To } : [];
        var suggestions = new[] { (int)best.From, (int)best.To };
        return (threats, suggestions);
    }
}
