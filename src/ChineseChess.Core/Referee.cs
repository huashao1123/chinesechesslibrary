namespace ChineseChess.Core;

/// <summary>对局结果。</summary>
public enum GameResult
{
    Ongoing = 0,
    RedWin = 1,
    BlackWin = 2,
    Draw = 3
}

/// <summary>终局原因。用于复盘与文案（"将死"和"困毙"对孩子说法不同）。</summary>
public enum GameEndReason
{
    None = 0,
    Checkmate = 1,
    Stalemate = 2,
    Resign = 3,
    DrawAgreed = 4,
    Repetition = 5,
    SixtyMoves = 6,
    InsufficientMaterial = 7,
    LongCheck = 8
}

/// <summary>对局判定结果。</summary>
public readonly record struct GameStatus(GameResult Result, GameEndReason Reason)
{
    public bool IsOver => Result != GameResult.Ongoing;
}

/// <summary>
/// 终局裁判。中国象棋：将死与困毙都判负；长将判负；三次重复判和；120 ply 无吃子判和；子力不足判和。
/// </summary>
public static class Referee
{
    /// <summary>
    /// 只判「无合法走法」（将死 / 困毙）。保留此重载以兼容既有调用与单测。
    /// </summary>
    public static GameStatus Evaluate(Board board, Side sideToMove)
    {
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, sideToMove, moves);

        if (moves.Count > 0)
            return new GameStatus(GameResult.Ongoing, GameEndReason.None);

        return NoLegalMoveResult(board, sideToMove);
    }

    /// <summary>
    /// 完整终局判定（M1 全部 6 类）。
    /// <para>判定优先级：无合法走法 → 子力不足 → 120 ply → 重复（长将优先于普通重复）。</para>
    /// </summary>
    public static GameStatus Evaluate(Board board, Side sideToMove, in RuleContext ctx)
    {
        // 1. 无合法走法：被将军即将死，否则困毙。中国象棋都判该方负。
        var moves = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, sideToMove, moves);
        if (moves.Count == 0)
            return NoLegalMoveResult(board, sideToMove);

        // 2. 双方都无进攻子力（只剩将/仕/相）→ 和棋。
        if (IsInsufficientMaterial(board))
            return new GameStatus(GameResult.Draw, GameEndReason.InsufficientMaterial);

        // 3. 120 ply（60 回合）无吃子 → 和棋。
        if (ctx.HalfmoveClock >= RuleContext.SixtyMovesPlyLimit)
            return new GameStatus(GameResult.Draw, GameEndReason.SixtyMoves);

        // 4. 重复局面：第 3 次出现。长将优先判负。
        if (ctx.History is { } history)
        {
            var key = Zobrist.Compute(board, sideToMove);
            if (history.Count(key) >= 3)
            {
                if (history.IsLongCheckBy(key, Piece.Opponent(sideToMove)))
                {
                    var longChecker = Piece.Opponent(sideToMove);
                    return new GameStatus(
                        longChecker == Side.Red ? GameResult.BlackWin : GameResult.RedWin,
                        GameEndReason.LongCheck);
                }
                return new GameStatus(GameResult.Draw, GameEndReason.Repetition);
            }
        }

        return new GameStatus(GameResult.Ongoing, GameEndReason.None);
    }

    private static GameStatus NoLegalMoveResult(Board board, Side sideToMove)
    {
        var inCheck = MoveGenerator.IsInCheck(board, sideToMove);
        var loserIsRed = sideToMove == Side.Red;
        return new GameStatus(
            loserIsRed ? GameResult.BlackWin : GameResult.RedWin,
            inCheck ? GameEndReason.Checkmate : GameEndReason.Stalemate);
    }

    /// <summary>双方均无进攻子力（车马炮兵全无）判和。</summary>
    public static bool IsInsufficientMaterial(Board board)
    {
        for (var i = 0; i < Board.Size; i++)
        {
            var value = board[i];
            if (value == 0) continue;
            var type = Piece.TypeOf(value);
            if (type is PieceType.King or PieceType.Advisor or PieceType.Bishop) continue;
            return false;   // 还有车马炮兵，不算子力不足
        }
        return true;
    }
}
