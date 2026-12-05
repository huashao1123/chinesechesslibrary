using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Tests;

/// <summary>M1 新增规则：Zobrist / 重复 / 长将 / 120ply / 子力不足 / FEN 完备 / ICCS / 状态机 / 休息 / 难度。</summary>
[TestClass]
public sealed class NewRuleTests
{
    // ---------- Zobrist ----------
    [TestMethod]
    public void Zobrist_SamePosition_SameKey()
    {
        var a = Board.CreateInitial();
        var b = Board.CreateInitial();
        Assert.AreEqual(Zobrist.Compute(a, Side.Red), Zobrist.Compute(b, Side.Red));
        Assert.AreNotEqual(Zobrist.Compute(a, Side.Red), Zobrist.Compute(a, Side.Black));
    }

    [TestMethod]
    public void Zobrist_DifferentPiece_DifferentKey()
    {
        var a = Board.CreateInitial();
        var b = a.Clone();
        var idx = Board.Index(0, 0);
        b[idx] = Piece.Encode(Side.Black, PieceType.Cannon);
        Assert.AreNotEqual(Zobrist.Compute(a, Side.Red), Zobrist.Compute(b, Side.Red));
    }

    // ---------- RepetitionTracker ----------
    [TestMethod]
    public void Repetition_CountsAndLongCheck()
    {
        var tracker = new RepetitionTracker();
        var key = 123UL;
        Assert.AreEqual(1, tracker.Push(key, Side.Red, true));
        Assert.AreEqual(2, tracker.Push(key, Side.Black, false));
        Assert.IsFalse(tracker.IsLongCheckBy(key, Side.Red));
        Assert.AreEqual(3, tracker.Push(key, Side.Red, true));
        // 从第 2 次到第 3 次之间只有红方一手且将军 → 长将成立
        Assert.IsTrue(tracker.IsLongCheckBy(key, Side.Red));
        tracker.Pop();
        Assert.AreEqual(2, tracker.Count(key));
    }

    [TestMethod]
    public void Repetition_NonContinuousCheck_IsNotLongCheck()
    {
        var tracker = new RepetitionTracker();
        var key = 456UL;
        tracker.Push(key, Side.Red, true);
        tracker.Push(key, Side.Black, false);
        tracker.Push(key, Side.Red, false);   // 第 3 次但该手没将军
        Assert.IsFalse(tracker.IsLongCheckBy(key, Side.Red));
    }

    // ---------- 终局：子力不足 / 120ply ----------
    [TestMethod]
    public void InsufficientMaterial_OnlyKings_IsDraw()
    {
        var board = new Board();
        board[Board.Index(0, 4)] = Piece.Encode(Side.Black, PieceType.King);
        board[Board.Index(9, 4)] = Piece.Encode(Side.Red, PieceType.King);
        var ctx = new RuleContext(Side.Red, 0, 1, new RepetitionTracker());
        var status = Referee.Evaluate(board, Side.Red, ctx);
        Assert.AreEqual(GameResult.Draw, status.Result);
        Assert.AreEqual(GameEndReason.InsufficientMaterial, status.Reason);
    }

    [TestMethod]
    public void InsufficientMaterial_SinglePawn_IsNotDraw()
    {
        var board = new Board();
        board[Board.Index(0, 4)] = Piece.Encode(Side.Black, PieceType.King);
        board[Board.Index(9, 4)] = Piece.Encode(Side.Red, PieceType.King);
        board[Board.Index(3, 0)] = Piece.Encode(Side.Black, PieceType.Pawn);
        Assert.IsFalse(Referee.IsInsufficientMaterial(board));
    }

    [TestMethod]
    public void SixtyMoves_120Ply_IsDraw()
    {
        var board = Board.CreateInitial();
        var ctx = new RuleContext(Side.Red, 120, 60, new RepetitionTracker());
        var status = Referee.Evaluate(board, Side.Red, ctx);
        Assert.AreEqual(GameResult.Draw, status.Result);
        Assert.AreEqual(GameEndReason.SixtyMoves, status.Reason);
    }

    // ---------- FEN 完备 ----------
    [TestMethod]
    public void Fen_FullRoundTrip()
    {
        var fen = "rheakaehr/9/1c5c1/p1p1p1p1p/9/9/P1P1P1P1P/1C5C1/9/RHEAKAEHR b - - 12 34";
        var pos = Fen.ParseFull(fen);
        Assert.AreEqual(Side.Black, pos.SideToMove);
        Assert.AreEqual(12, pos.HalfmoveClock);
        Assert.AreEqual(34, pos.FullmoveNumber);
        var output = Fen.ToFen(pos.Board, pos.SideToMove, pos.HalfmoveClock, pos.FullmoveNumber);
        Assert.AreEqual(fen, output);
    }

    [TestMethod]
    public void Fen_Invalid_Throws()
    {
        Throws<FormatException>(() => Fen.Parse("9/9/9/9/9/9/9/9/9"));
        Throws<FormatException>(() => Fen.Parse("rheakaehr/9/1c5c1/p1p1p1p1p/9/9/P1P1P1P1P/1C5C1/9/RHEAKAEHRZ w - - 0 1"));
    }

    // ---------- ICCS ----------
    [TestMethod]
    public void Notation_RoundTrip()
    {
        var move = Move.Create(9, 4, 8, 4);
        Assert.AreEqual("e9e8", Notation.ToIccs(move));
        Assert.AreEqual("e9e8", move.ToString());
        Assert.IsTrue(Notation.TryParseIccs("h2e2", out var parsed));
        Assert.AreEqual("h2e2", Notation.ToIccs(parsed));
        Assert.IsFalse(Notation.TryParseIccs("z9z8", out _));
        Assert.AreEqual(2, Notation.ParseIccsSequence("e9e8 h2e2").Count);
    }

    [TestMethod]
    public void Move_Create_OutOfRange_Throws()
    {
        Throws<ArgumentOutOfRangeException>(() => Move.Create(-1, 0, 0, 0));
        Throws<ArgumentOutOfRangeException>(() => Move.Create(0, 0, 10, 0));
    }

    // ---------- 结果映射 ----------
    [TestMethod]
    public void ResultMapper_PlayerSideMapping()
    {
        Assert.AreEqual(1, GameResultMapper.ToPlayerResult(GameResult.RedWin, Side.Red));
        Assert.AreEqual(2, GameResultMapper.ToPlayerResult(GameResult.RedWin, Side.Black));
        Assert.AreEqual(1, GameResultMapper.ToPlayerResult(GameResult.BlackWin, Side.Black));
        Assert.AreEqual(3, GameResultMapper.ToPlayerResult(GameResult.Draw, Side.Red));
        Assert.AreEqual("sixty_moves", GameResultMapper.ToEndReasonString(GameEndReason.SixtyMoves));
    }

    // ---------- 状态机 ----------
    [TestMethod]
    public void AppStateMachine_LegalAndIllegalTransitions()
    {
        var sm = new AppStateMachine();
        Assert.IsTrue(sm.CanStartNewGame);
        Assert.AreEqual(AppState.Playing, sm.TransitionTo(AppState.Playing));
        Assert.IsFalse(sm.CanStartNewGame);
        Throws<InvalidOperationException>(() => sm.TransitionTo(AppState.Resting));
        Assert.AreEqual(AppState.Reviewing, sm.TransitionTo(AppState.Reviewing));
        Assert.AreEqual(AppState.Resting, sm.TransitionTo(AppState.Resting));
        Assert.IsFalse(sm.CanStartNewGame);
        Assert.AreEqual(AppState.Idle, sm.TransitionTo(AppState.Idle));
    }

    // ---------- 会话 / 悔棋 ----------
    [TestMethod]
    public void Session_Undo_LimitsAndReasons()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Beginner, Side.Red, DateTime.UtcNow);
        Assert.AreEqual(3, session.UndoRemaining);
        Throws<ArgumentException>(() => session.Undo(UndoReason.None));

        // 走两步后悔棋
        var m1 = Move.Create(9, 4, 8, 4);
        session.ApplyMove(m1);
        var m2 = Move.Create(0, 4, 1, 4);
        session.ApplyMove(m2);
        Assert.AreEqual(2, session.MoveCount);

        var removed = session.Undo(UndoReason.Oversight);
        Assert.AreEqual(2, removed.Count);
        Assert.AreEqual(0, session.MoveCount);
        Assert.AreEqual(2, session.UndoRemaining);
        Assert.AreEqual(Side.Red, session.SideToMove);
    }

    [TestMethod]
    public void Session_IllegalMove_Throws()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Beginner, Side.Red, DateTime.UtcNow);
        var illegal = Move.Create(9, 4, 6, 4);  // 帅不能出九宫
        Throws<ArgumentException>(() => session.ApplyMove(illegal));
    }

    [TestMethod]
    public void Session_Resign_MapsToPlayerLoss()
    {
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Beginner, Side.Black, DateTime.UtcNow);
        session.Resign();
        Assert.AreEqual(GameResult.RedWin, session.Status.Result);
        var record = session.ToGameRecord("小师弟");
        Assert.AreEqual(2, record.Result);   // 玩家执黑被红胜 → 玩家负
    }

    // ---------- 休息守卫 ----------
    [TestMethod]
    public void RestGuard_FirstGameRestExemptFlag_TracksStartWithoutSideEffect()
    {
        var store = new FakeRestStore();
        var guard = new RestGuard(new FakeClock(), store);

        // 首局：标志为 true，且反复读取不改变状态（无副作用）。
        Assert.IsTrue(guard.IsFirstGameRestExempt);
        Assert.IsTrue(guard.IsFirstGameRestExempt);
        Assert.IsFalse(guard.IsResting);
        Assert.IsFalse(store.Load().FirstGameDone, "读取标志本身不能把首局标记消费掉");

        // Start() 消费首局免休息后，标志应变为 false。
        Assert.IsFalse(guard.Start(600), "首局免休息");
        Assert.IsFalse(guard.IsFirstGameRestExempt);
        Assert.IsTrue(store.Load().FirstGameDone);

        // 第二局起正常进入休息。
        Assert.IsTrue(guard.Start(600));
        Assert.IsFalse(guard.IsFirstGameRestExempt);
        Assert.IsTrue(guard.IsResting);
    }

    [TestMethod]
    public void RestGuard_FirstGameFreeAndBlocked()
    {
        var store = new FakeRestStore();
        var clock = new FakeClock();
        var guard = new RestGuard(clock, store);

        Assert.IsFalse(guard.Start(600), "首局免休息");
        Assert.IsTrue(guard.Start(600), "第二局起硬锁");
        Assert.IsTrue(guard.IsResting);

        clock.Advance(300_000);
        var remaining = guard.Tick();
        Assert.AreEqual(300_000, remaining);

        clock.SetWallUtc(clock.WallUtcNow.AddMinutes(-5));   // 回拨 5 分钟
        var afterRollback = guard.Tick();
        Assert.AreEqual(300_000, afterRollback, "回拨不抵扣剩余时间");
    }

    // ---------- 难度规则 ----------
    [TestMethod]
    public void DifficultyRules_Win3Lose2()
    {
        var recent = new[]
        {
            new GameSummary(true, false, 1), new GameSummary(true, false, 0), new GameSummary(true, false, 1)
        };
        var adjust = DifficultyRules.Evaluate(recent, 1, false);
        Assert.AreEqual(2, adjust.LevelIndex);
        Assert.IsTrue(adjust.Notify);

        var losses = new[] { new GameSummary(false, true, 0), new GameSummary(false, true, 0) };
        var down = DifficultyRules.Evaluate(losses, 2, false);
        Assert.AreEqual(1, down.LevelIndex);
        Assert.IsFalse(down.Notify);

        var manual = DifficultyRules.Evaluate(recent, 1, true);
        Assert.AreEqual(1, manual.LevelIndex, "手动优先");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        Assert.Fail($"期望抛出 {typeof(T).Name}");
    }

    // ---------- 测试替身 ----------
    private sealed class FakeClock : IClock
    {
        private long _mono;
        private DateTime _wall = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        public long MonotonicMs => _mono;
        public DateTime WallUtcNow => _wall;
        public void Advance(long ms) { _mono += ms; _wall = _wall.AddMilliseconds(ms); }
        public void SetWallUtc(DateTime value) => _wall = value;
    }

    private sealed class FakeRestStore : IRestStateStore
    {
        private RestState _state = new();
        public RestState Load() => _state;
        public void Save(RestState state) => _state = state;
    }
}
