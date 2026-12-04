namespace ChineseChess.Core;

/// <summary>
/// 走法生成。对外只暴露「合法走法」——已经过滤掉走后被将军（含对脸将）的着法。
/// </summary>
public static class MoveGenerator
{
    private static readonly (int Dr, int Dc)[] OrthogonalDirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    private static readonly (int Dr, int Dc)[] DiagonalDirs = [(-1, -1), (-1, 1), (1, -1), (1, 1)];
    private static readonly (int Dr, int Dc)[] BishopDirs = [(-2, -2), (-2, 2), (2, -2), (2, 2)];

    /// <summary>Dr/Dc = 目标位移；LegR/LegC = 马腿相对起点的偏移。</summary>
    private static readonly (int Dr, int Dc, int LegR, int LegC)[] KnightMoves =
    [
        (-2, -1, -1, 0), (-2, 1, -1, 0),
        (2, -1, 1, 0), (2, 1, 1, 0),
        (-1, -2, 0, -1), (1, -2, 0, -1),
        (-1, 2, 0, 1), (1, 2, 0, 1)
    ];

    // ============================================================
    // 对外入口
    // ============================================================

    /// <summary>生成该方的全部合法走法，写入 <paramref name="moves"/>（会先清空）。</summary>
    public static void GenerateLegalMoves(Board board, Side side, List<Move> moves)
    {
        moves.Clear();
        GeneratePseudoMoves(board, side, moves);

        var write = 0;
        var count = moves.Count;
        for (var i = 0; i < count; i++)
        {
            var move = moves[i];
            var captured = MakeMove(board, move);
            var legal = !IsInCheck(board, side);
            UnmakeMove(board, move, captured);
            if (legal) moves[write++] = move;
        }

        if (write < count) moves.RemoveRange(write, count - write);
    }

    /// <summary>生成伪合法走法（不检查走后是否被将军）。仅测试与调试用。</summary>
    public static void GeneratePseudoMoves(Board board, Side side, List<Move> moves)
    {
        moves.Clear();
        var sideSign = (int)side;
        var enemyKing = Piece.Encode(Piece.Opponent(side), PieceType.King);

        for (var index = 0; index < Board.Size; index++)
        {
            var value = board[index];
            if (value == 0 || Math.Sign(value) != sideSign) continue;

            var row = Board.RowOf(index);
            var col = Board.ColOf(index);

            switch ((PieceType)Math.Abs((int)value))
            {
                case PieceType.King:
                    AddPalaceSteps(board, side, row, col, OrthogonalDirs, moves);
                    break;
                case PieceType.Advisor:
                    AddPalaceSteps(board, side, row, col, DiagonalDirs, moves);
                    break;
                case PieceType.Bishop:
                    AddBishop(board, side, row, col, moves);
                    break;
                case PieceType.Knight:
                    AddKnight(board, side, row, col, moves);
                    break;
                case PieceType.Rook:
                    AddSliding(board, side, row, col, moves, cannon: false);
                    break;
                case PieceType.Cannon:
                    AddSliding(board, side, row, col, moves, cannon: true);
                    break;
                case PieceType.Pawn:
                    AddPawn(board, side, row, col, moves);
                    break;
            }
        }

        // 不能吃对方将/帅：将帅被吃即终局，合法着法里不应出现「吃将」。
        // 注意：perft 已验证的局面中两将始终存在，此过滤不改变任何合法着法计数。
        var write = 0;
        for (var i = 0; i < moves.Count; i++)
        {
            if (board[moves[i].To] != enemyKing) moves[write++] = moves[i];
        }
        if (write < moves.Count) moves.RemoveRange(write, moves.Count - write);
    }

    // ============================================================
    // 走子 / 撤销（避免每步克隆棋盘）
    // ============================================================

    /// <summary>在棋盘上落子，返回被吃的子（0 表示空）。</summary>
    public static sbyte MakeMove(Board board, Move move)
    {
        var captured = board[move.To];
        board[move.To] = board[move.From];
        board[move.From] = 0;
        return captured;
    }

    /// <summary>撤销 <see cref="MakeMove"/>。</summary>
    public static void UnmakeMove(Board board, Move move, sbyte captured)
    {
        board[move.From] = board[move.To];
        board[move.To] = captured;
    }

    // ============================================================
    // 将军判定
    // ============================================================

    /// <summary>该方是否正被将军（含对脸将）。将不存在时视为被将。</summary>
    public static bool IsInCheck(Board board, Side side)
    {
        var kingIndex = FindKing(board, side);
        if (kingIndex < 0) return true;
        return IsAttacked(board, kingIndex, Piece.Opponent(side));
    }

    /// <summary>找到该方将/帅所在格索引，找不到返回 -1。</summary>
    public static int FindKing(Board board, Side side)
    {
        var target = Piece.Encode(side, PieceType.King);
        for (var i = 0; i < Board.Size; i++)
        {
            if (board[i] == target) return i;
        }
        return -1;
    }

    /// <summary><paramref name="bySide"/> 方是否有棋子攻击 <paramref name="index"/> 这一格。</summary>
    public static bool IsAttacked(Board board, int index, Side bySide)
    {
        var row = Board.RowOf(index);
        var col = Board.ColOf(index);
        var bySign = (int)bySide;

        // 1) 直线：车、炮、将（相邻直吃 / 同列对脸将）
        foreach (var (dr, dc) in OrthogonalDirs)
        {
            var r = row + dr;
            var c = col + dc;
            var screens = 0;

            while (Board.InBoard(r, c))
            {
                var value = board[r, c];
                if (value != 0)
                {
                    if (screens == 0)
                    {
                        if (Math.Sign(value) == bySign)
                        {
                            var type = (PieceType)Math.Abs((int)value);
                            if (type == PieceType.Rook) return true;
                            if (type == PieceType.King)
                            {
                                if (Math.Abs(r - row) + Math.Abs(c - col) == 1) return true;  // 将走一格吃
                                if (dc == 0) return true;                                     // 对脸将
                            }
                        }
                        screens = 1;
                    }
                    else
                    {
                        if (Math.Sign(value) == bySign && (PieceType)Math.Abs((int)value) == PieceType.Cannon)
                        {
                            return true;
                        }
                        break;
                    }
                }
                r += dr;
                c += dc;
            }
        }

        // 2) 马：反查 8 个马位，并检查马腿
        foreach (var (dr, dc, legR, legC) in KnightMoves)
        {
            var kr = row + dr;
            var kc = col + dc;
            if (!Board.InBoard(kr, kc)) continue;

            var value = board[kr, kc];
            if (value == 0 || Math.Sign(value) != bySign) continue;
            if ((PieceType)Math.Abs((int)value) != PieceType.Knight) continue;

            // 马从 (kr,kc) 走到 (row,col)，位移是 (-dr,-dc)，其马腿是 (kr,kc) + (-legR,-legC)
            var lr = kr - legR;
            var lc = kc - legC;
            if (!Board.InBoard(lr, lc)) continue;
            if (board[lr, lc] != 0) continue;   // 蹩马腿

            return true;
        }

        // 3) 兵/卒：正后方一格（向前吃），或左右一格（须已过河）
        {
            var forward = bySide == Side.Red ? 1 : -1;   // 兵在目标的「后方」
            var pr = row + forward;
            if (Board.InBoard(pr, col))
            {
                var value = board[pr, col];
                if (value != 0 && Math.Sign(value) == bySign &&
                    (PieceType)Math.Abs((int)value) == PieceType.Pawn)
                {
                    return true;
                }
            }

            if (Board.HasCrossedRiver(bySide, row))
            {
                foreach (var dc in (ReadOnlySpan<int>)[-1, 1])
                {
                    var pc = col + dc;
                    if (!Board.InBoard(row, pc)) continue;
                    var value = board[row, pc];
                    if (value != 0 && Math.Sign(value) == bySign &&
                        (PieceType)Math.Abs((int)value) == PieceType.Pawn)
                    {
                        return true;
                    }
                }
            }
        }

        // 相/仕 无法攻击到对方将帅（相不过河、仕不出九宫），不必检查。
        return false;
    }

    // ============================================================
    // 各类棋子的走法
    // ============================================================

    /// <summary>帅/仕：一步，且必须落在己方九宫内。</summary>
    private static void AddPalaceSteps(Board board, Side side, int row, int col,
        (int Dr, int Dc)[] dirs, List<Move> moves)
    {
        var sideSign = (int)side;

        foreach (var (dr, dc) in dirs)
        {
            var r = row + dr;
            var c = col + dc;
            if (!Board.InPalace(side, r, c)) continue;

            var target = board[r, c];
            if (target != 0 && Math.Sign(target) == sideSign) continue;
            moves.Add(Move.Create(row, col, r, c));
        }
    }

    /// <summary>相/象：田字，塞象眼，不过河。</summary>
    private static void AddBishop(Board board, Side side, int row, int col, List<Move> moves)
    {
        var sideSign = (int)side;

        foreach (var (dr, dc) in BishopDirs)
        {
            var r = row + dr;
            var c = col + dc;
            if (!Board.InBoard(r, c)) continue;

            // 不过河
            if (side == Side.Red && r < 5) continue;
            if (side == Side.Black && r > 4) continue;

            // 塞象眼：田字中心
            if (board[row + dr / 2, col + dc / 2] != 0) continue;

            var target = board[r, c];
            if (target != 0 && Math.Sign(target) == sideSign) continue;
            moves.Add(Move.Create(row, col, r, c));
        }
    }

    /// <summary>马：日字，蹩马腿。</summary>
    private static void AddKnight(Board board, Side side, int row, int col, List<Move> moves)
    {
        var sideSign = (int)side;

        foreach (var (dr, dc, legR, legC) in KnightMoves)
        {
            var r = row + dr;
            var c = col + dc;
            if (!Board.InBoard(r, c)) continue;

            if (board[row + legR, col + legC] != 0) continue;   // 蹩马腿

            var target = board[r, c];
            if (target != 0 && Math.Sign(target) == sideSign) continue;
            moves.Add(Move.Create(row, col, r, c));
        }
    }

    /// <summary>车/炮：直线滑动。炮需隔一个炮架吃子。</summary>
    private static void AddSliding(Board board, Side side, int row, int col, List<Move> moves, bool cannon)
    {
        var sideSign = (int)side;

        foreach (var (dr, dc) in OrthogonalDirs)
        {
            var r = row + dr;
            var c = col + dc;
            var screens = 0;

            while (Board.InBoard(r, c))
            {
                var target = board[r, c];

                if (!cannon)
                {
                    if (target == 0)
                    {
                        moves.Add(Move.Create(row, col, r, c));
                    }
                    else
                    {
                        if (Math.Sign(target) != sideSign) moves.Add(Move.Create(row, col, r, c));
                        break;
                    }
                }
                else
                {
                    if (screens == 0)
                    {
                        if (target == 0) moves.Add(Move.Create(row, col, r, c));
                        else screens = 1;               // 第一个子成为炮架
                    }
                    else
                    {
                        if (target != 0)
                        {
                            if (Math.Sign(target) != sideSign) moves.Add(Move.Create(row, col, r, c));
                            break;
                        }
                    }
                }

                r += dr;
                c += dc;
            }
        }
    }

    /// <summary>兵/卒：只能前进；过河后可横走；不可后退。</summary>
    private static void AddPawn(Board board, Side side, int row, int col, List<Move> moves)
    {
        var sideSign = (int)side;
        var forward = side == Side.Red ? -1 : 1;

        var r = row + forward;
        if (Board.InBoard(r, col))
        {
            var target = board[r, col];
            if (target == 0 || Math.Sign(target) != sideSign) moves.Add(Move.Create(row, col, r, col));
        }

        if (!Board.HasCrossedRiver(side, row)) return;

        foreach (var dc in (ReadOnlySpan<int>)[-1, 1])
        {
            var c = col + dc;
            if (!Board.InBoard(row, c)) continue;

            var target = board[row, c];
            if (target == 0 || Math.Sign(target) != sideSign) moves.Add(Move.Create(row, col, row, c));
        }
    }
}
