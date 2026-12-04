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
        var scored = new List<(int Index, int Loss)>();
        for (var i = 0; i < record.Moves.Count; i++)
        {
            var m = record.Moves[i];
            var mover = MoverAt(i);
            var loss = EvalDelta.Loss(m.EvalBeforeCp, m.EvalAfterCp, mover);
            scored.Add((i, loss));
        }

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

        var analyzer = new Search(options.Seed);
        var points = new List<KeyPoint>();
        foreach (var idx in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var move = record.Moves[idx];
            var mover = MoverAt(idx);
            var loss = scored.First(s => s.Index == idx).Loss;

            // 走子前的局面：重放到 idx-1。
            var boardAt = ReplayTo(record, idx);
            var beforeFen = Fen.ToFen(boardAt, mover);

            // 局部浅层搜索取最佳着法（固定 Classmate 档 + 固定 seed）。
            var result = analyzer.FindBestMove(boardAt, mover, AiLevel.Classmate, cancellationToken);
            var best = result.BestMove != default ? result.BestMove : move.Move;

            var errorType = Classify(record, idx, move, best);
            var (threats, suggestions) = BuildHighlights(boardAt, best, errorType);

            // LossCp 必须是「走子方视角的损失」，与上面 scored 使用 EvalDelta.Loss 的口径一致；
            // 直接写 before-after 会让黑方走子的符号反号。
            points.Add(new KeyPoint(
                idx, errorType, loss,
                move.Move, best, beforeFen, threats, suggestions));
        }

        return new ReviewReport(points);
    }

    /// <summary>第 idx 手的走子方：初始局面红先，之后红黑交替。</summary>
    private static Side MoverAt(int idx) => idx % 2 == 0 ? Side.Red : Side.Black;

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
        return report.Points.Count(p => MoverAt(p.Ply) == playerSide);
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

    private static ErrorType Classify(GameRecord record, int idx, MoveRecord played, Move best)
    {
        // miss_capture：一步内净得 ≥200 厘兵的吃子着法未走。
        if (played.Captured == 0)
        {
            var board = ReplayTo(record, idx);
            var mover = MoverAt(idx);
            var legal = new List<Move>(64);
            MoveGenerator.GenerateLegalMoves(board, mover, legal);
            foreach (var m in legal)
            {
                var captured = board[m.To];
                var capturedType = Piece.TypeOf(captured);
                // 仕/相虽然标称 200 分，但不是有价值的「该吃的大子」；排除掉避免误报。
                if (captured != 0 && capturedType is not (PieceType.Advisor or PieceType.Bishop)
                    && Evaluation.ValueOf(capturedType) >= 200 && m != played.Move)
                    return ErrorType.MissCapture;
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

        // miss_mate：搜索发现对方 ≤3 步杀且该手未解除威胁（简化：搜索分数为负杀分）。
        var afterBoard = ReplayTo(record, idx + 1);
        var opponent = Piece.Opponent(MoverAt(idx));
        var mateProbe = new Search(20261203).FindBestMove(afterBoard, opponent, AiLevel.Senior);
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
