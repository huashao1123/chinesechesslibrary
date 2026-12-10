using ChineseChess.App.Services;
using ChineseChess.App.ViewModels;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Core.Tests;

/// <summary>
/// K-T 组：推演模式（第二期）。守护口径：
/// 试走只在副本上、3 步上限、不触发 AI、不落库、退出后真实局面逐格一致。
/// </summary>
[TestClass]
public sealed class TrialModeTests
{
    private sealed class Scope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;
        public Scope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-trial-{Guid.NewGuid():N}.db");
            Db = new Db(_path);
            Migrations.Migrate(Db);
        }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var p = _path + suffix;
                if (File.Exists(p)) File.Delete(p);
            }
        }
    }

    private static (GameViewModel vm, GameSession session, GameRepository games) Create()
    {
        var scope = new Scope();
        var db = scope.Db;
        var settings = new SettingsRepository(db);
        var content = new ContentProvider();
        var guard = new RestGuard(new SystemClock(), new RestStateStore(db));
        var main = new MainViewModel(db, settings, content, guard);
        var games = new GameRepository(db);
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.Beginner, Side.Red, DateTime.UtcNow);
        games.Create(session.ToGameRecord(AiLevel.Beginner.Name));
        var vm = new GameViewModel(main, session, new EngineService(), games, content, new SoundService());
        return (vm, session, games);
    }

    private static Move AnyLegalMove(Board board, Side side)
    {
        var legal = new List<Move>(64);
        MoveGenerator.GenerateLegalMoves(board, side, legal);
        return legal[0];
    }

    [TestMethod]
    public void KT1_EnterTrial_ClonesBoard_RealBoardUntouched()
    {
        var (vm, session, _) = Create();
        var before = session.Board.Clone();
        vm.EnterTrialCommand.Execute(null);
        Assert.IsTrue(vm.IsTrialMode);
        Assert.AreEqual(GameViewModel.MaxTrialSteps, vm.TrialStepsLeft);
        Assert.IsTrue(vm.Board.IsTrialMode, "推演态必须让棋盘切到推演视图");
        CollectionAssert.AreEqual(Enumerable.Range(0, Board.Size).Select(i => session.Board[i]).ToArray(),
            Enumerable.Range(0, Board.Size).Select(i => before[i]).ToArray(), "进入推演不能改真实局面");
    }

    [TestMethod]
    public void KT2_TrialMove_DoesNotTouchGameSession_OrDatabase()
    {
        var (vm, session, games) = Create();
        vm.EnterTrialCommand.Execute(null);
        var move = AnyLegalMove(session.Board, Side.Red);
        // 模拟拖拽松手
        vm.OnDragDropped((move.From, move.To));

        Assert.AreEqual(0, session.MoveCount, "推演走子绝不能调用 GameSession.ApplyMove");
        Assert.AreEqual(Side.Red, session.SideToMove, "真实走子方不变");
        Assert.AreEqual(1, vm.TrialMoveCountForTest);
        Assert.AreEqual(GameViewModel.MaxTrialSteps - 1, vm.TrialStepsLeft);

        var record = games.ResumeUnfinished();
        Assert.AreEqual(0, record?.Moves.Count ?? 0, "推演不能落库");
    }

    [TestMethod]
    public void KT3_ThreeStepLimit_Exhausted_BlocksFurtherMoves()
    {
        var (vm, session, _) = Create();
        vm.EnterTrialCommand.Execute(null);
        var side = Side.Red;
        var board = session.Board.Clone();
        for (var i = 0; i < GameViewModel.MaxTrialSteps; i++)
        {
            var m = AnyLegalMove(board, side);
            vm.OnDragDropped((m.From, m.To));
            MoveGenerator.MakeMove(board, m);
            side = Piece.Opponent(side);
        }
        Assert.AreEqual(0, vm.TrialStepsLeft, "3 步用尽");
        Assert.AreEqual(GameViewModel.MaxTrialSteps, vm.TrialMoveCountForTest);

        // 第 4 步：再拖也不接受
        var extra = AnyLegalMove(board, side);
        vm.OnDragDropped((extra.From, extra.To));
        Assert.AreEqual(GameViewModel.MaxTrialSteps, vm.TrialMoveCountForTest, "用尽后不能再走");
    }

    [TestMethod]
    public void KT4_UndoTrialStep_RestoresTrialBoard_AndRefundsStep()
    {
        var (vm, session, _) = Create();
        vm.EnterTrialCommand.Execute(null);
        var move = AnyLegalMove(session.Board, Side.Red);
        vm.OnDragDropped((move.From, move.To));
        vm.UndoTrialStepCommand.Execute(null);

        Assert.AreEqual(0, vm.TrialMoveCountForTest);
        Assert.AreEqual(GameViewModel.MaxTrialSteps, vm.TrialStepsLeft, "撤销要还回步数");
        CollectionAssert.AreEqual(
            Enumerable.Range(0, Board.Size).Select(i => vm.TrialBoardForTest![i]).ToArray(),
            Enumerable.Range(0, Board.Size).Select(i => session.Board[i]).ToArray(),
            "撤销后推演棋盘应回到进入推演时的局面");
    }

    [TestMethod]
    public void KT5_ExitTrial_DiscardsAllTrialMoves_RealBoardIdentical()
    {
        var (vm, session, _) = Create();
        var realBefore = session.Board.Clone();
        vm.EnterTrialCommand.Execute(null);
        var side = Side.Red;
        var board = session.Board.Clone();
        for (var i = 0; i < 2; i++)
        {
            var m = AnyLegalMove(board, side);
            vm.OnDragDropped((m.From, m.To));
            MoveGenerator.MakeMove(board, m);
            side = Piece.Opponent(side);
        }
        vm.ExitTrialCommand.Execute(null);

        Assert.IsFalse(vm.IsTrialMode);
        Assert.AreEqual(0, vm.TrialMoveCountForTest);
        CollectionAssert.AreEqual(
            Enumerable.Range(0, Board.Size).Select(i => session.Board[i]).ToArray(),
            Enumerable.Range(0, Board.Size).Select(i => realBefore[i]).ToArray(),
            "退出推演后真实局面必须逐格一致");
    }

    [TestMethod]
    public void KT6_TrialMode_BlocksRealUndoAndHint()
    {
        var (vm, _, _) = Create();
        vm.EnterTrialCommand.Execute(null);
        Assert.IsFalse(vm.CanUndoReal, "推演中不能悔真实棋");
        Assert.IsFalse(vm.CanHintReal, "推演中不能用真实提示");
        vm.RequestUndoCommand.Execute(null);
        Assert.IsFalse(vm.ShowUndoReason, "推演中点悔棋不应弹出原因弹层");
    }
}
