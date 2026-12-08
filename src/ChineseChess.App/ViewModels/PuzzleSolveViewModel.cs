using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.App.Views;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S6 解题页：N 步将死、对方自动应招、提示分级、星级结算。</summary>
public sealed partial class PuzzleSolveViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly PuzzleRepository _puzzles;
    private readonly SoundService _sound;
    private readonly string _puzzleId;
    private int _mateIn;
    private PuzzleSession _session;
    private bool _usedHint;

    [ObservableProperty] private BoardRenderState _boardState = new();
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private bool _solved;
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private int _stars;
    [ObservableProperty] private string _resultText = "";
    [ObservableProperty] private DateTime _startedAt = DateTime.UtcNow;
    // 闯关结算遮罩 + 下一关导航
    [ObservableProperty] private bool _showResultOverlay;
    [ObservableProperty] private bool _hasNextLevel;
    [ObservableProperty] private string _nextLevelLabel = "下一关";
    [ObservableProperty] private string _starText = "";

    public PuzzleSolveViewModel(MainViewModel main, string id,
        (string Fen, int SideToMove, int MateIn, string Solution) puzzle, PuzzleRepository puzzles, SoundService sound)
    {
        _main = main;
        _puzzleId = id;
        _puzzles = puzzles;
        _sound = sound;
        _mateIn = puzzle.MateIn;
        _session = CreateSession(puzzle.Fen, puzzle.SideToMove, puzzle.MateIn, puzzle.Solution);
        Status = _session.InvalidSolution ? "这道题数据有问题，先跳过吧" : $"{_mateIn} 步之内将死";
        try { RefreshNextLevel(); }   // 按钮文案一开始就正确，不能等通关才更新
        catch (Exception ex) { AppLog.Error(ex, "下一关信息读取失败"); }
        Refresh();
    }

    private static PuzzleSession CreateSession(string fen, int sideToMove, int mateIn, string solution)
        => new(fen, sideToMove == 1 ? Side.Red : Side.Black, mateIn, Notation.ParseIccsSequence(solution));

    /// <summary>
    /// 重建棋盘状态。除了棋子与选中，还带上「上一步」框和「被将军的将/帅」红标——
    /// 这两者是闯关页仅有的走子反馈，缺了就等于没有提示。
    /// BoardRenderState 无通知机制，必须整体替换才会触发重绘。
    /// </summary>
    private void Refresh(int selected = -1, int[]? legalTargets = null)
    {
        var cells = new sbyte[global::ChineseChess.Core.Board.Size];
        for (var i = 0; i < cells.Length; i++) cells[i] = _session.Board[i];
        BoardState = new BoardRenderState
        {
            Cells = cells,
            Selected = selected,
            LegalTargets = legalTargets ?? [],
            LastMove = _session.LastMove,
            CheckedKing = _session.CheckedKing,
            IsInteractive = !_session.IsFinished
        };
    }

    /// <summary>
    /// 点击棋盘格。判定逻辑在 <see cref="BoardClickResolver"/>（Core 层，有回归测试）：
    /// 先判合法落点，再判取消 / 切换。
    /// </summary>
    public void OnCellClicked(int index)
    {
        if (_session.IsFinished) return;

        var state = BoardState;
        var click = BoardClickResolver.Resolve(_session.Board, _session.AttackerSide, state.Selected, state.LegalTargets, index);
        switch (click.Action)
        {
            case BoardClickAction.Move:
                PlayAttackerMove(click.Move!.Value);
                break;
            case BoardClickAction.Select:
                if (click.LegalTargets!.Length == 0) { Hint = "这步不行，再想想"; return; }
                Refresh(index, click.LegalTargets);
                Hint = "";
                break;
            case BoardClickAction.Deselect:
                Refresh();
                Hint = "";
                break;
            default:
                Hint = "这步不行，再想想";
                break;
        }
    }

    private void PlayAttackerMove(Move move)
    {
        var outcome = _session.TryAttackerMove(move);
        if (outcome == PuzzleStepOutcome.WrongMove)
        {
            Hint = "这步不行，再想想";
            return;
        }

        // HasResult 与「是否已结束」绑在同一个表达式上：通关和失败走同一条路，不会再漏掉其中一个。
        HasResult = _session.IsFinished;

        if (outcome == PuzzleStepOutcome.Solved)
        {
            Solved = true;
            Stars = _usedHint || _session.Mistakes >= 2 ? 1 : _session.Mistakes == 1 ? 2 : 3;
            StarText = new string('★', Stars) + new string('☆', 3 - Stars);
            ShowResultOverlay = true;
            RefreshNextLevel();
            ResultText = Stars switch
            {
                3 => $"{_mateIn} 步搞定，漂亮。",
                2 => "过了。再快一点就是三星。",
                _ => "过了。下次试试不用提示。"
            };
            // 题库口径只认将死；能走到 Solved 分支说明 DefenderIsLost() 为真，即防守方被将死。
            Status = "将死，漂亮";
            _puzzles.RecordAttempt(_puzzleId, StartedAt, true, Stars, _session.AttackerMoves,
                (long)(DateTime.UtcNow - StartedAt).TotalMilliseconds);
        }
        else if (outcome == PuzzleStepOutcome.Failed)
        {
            // 攻方走满规定手数仍未取胜：判失败并给出重试出口，界面不再接受走子。
            Status = "这次没将死";
            ShowResultOverlay = true;
            StarText = "";
            ResultText = "差一点，点「重来」换个思路再试。";
            _puzzles.RecordAttempt(_puzzleId, StartedAt, false, 0, _session.AttackerMoves,
                (long)(DateTime.UtcNow - StartedAt).TotalMilliseconds);
        }
        else
        {
            // 对方已自动应招（题面 solution 的下一手即防守方应招）。
            Status = $"已经走了 {_session.AttackerMoves} 步";
        }

        // 即时反馈文案：先说这一手吃了什么、有没有将军，防守方的应招也照说。
        var feedback = DescribePlies();
        if (outcome == PuzzleStepOutcome.Failed)
            feedback = string.IsNullOrEmpty(feedback)
                ? "想想哪一步先将军，逼着对方只能应招。"
                : feedback + "　想想哪一步先将军，逼着对方只能应招。";
        Hint = feedback;

        Refresh();
        // 将死时先听到「将军」语音，再听到胜利音效；普通将军只播语音。
        if (outcome == PuzzleStepOutcome.Solved && _session.AnyCheckInLastTurn)
        {
            _sound.Play(SoundService.Cue.Check);
            _sound.Play(SoundService.Cue.Win);
        }
        else
        {
            _sound.Play(PickCue(outcome));
        }
    }

    /// <summary>把这一轮走出的半回合说成人话：「将军！」「吃掉 车」「对方吃掉 炮」。</summary>
    private string DescribePlies()
    {
        var parts = new List<string>(3);
        foreach (var ply in _session.LastTurnPlies)
        {
            var who = ply.ByAttacker ? "" : "对方";
            if (ply.Captured != 0) parts.Add($"{who}吃掉了{Piece.NameOf(ply.Captured)}");
            if (ply.GivesCheck) parts.Add($"{who}将军！");
        }
        return string.Join("，", parts);
    }

    /// <summary>音效优先级：胜负 &gt; 将军 &gt; 吃子 &gt; 普通走子。</summary>
    private SoundService.Cue PickCue(PuzzleStepOutcome outcome) => outcome switch
    {
        PuzzleStepOutcome.Solved => SoundService.Cue.Win,
        PuzzleStepOutcome.Failed => SoundService.Cue.Lose,
        _ when _session.AnyCheckInLastTurn => SoundService.Cue.Check,
        _ when _session.AnyCaptureInLastTurn => SoundService.Cue.Capture,
        _ => SoundService.Cue.Move
    };

    [RelayCommand]
    private void GiveHint()
    {
        if (_session.IsFinished) return;
        _usedHint = true;
        // 三级提示：方向 → 区域 → 具体落点。
        var next = _session.NextExpected;
        Hint = _hintLevel switch
        {
            0 => "看看将门附近。",
            1 => "注意那一带两三个格子。",
            _ => next is { } m ? $"走这里：{Notation.ToIccs(m)}" : "再看看将门附近。"
        };
        _hintLevel++;
    }

    private int _hintLevel;

    [RelayCommand]
    private void Restart()
    {
        var pos = _puzzles.GetPuzzle(_puzzleId);
        _usedHint = false; _hintLevel = 0;
        Solved = false; HasResult = false; Stars = 0; Hint = ""; ResultText = "";
        ShowResultOverlay = false; StarText = "";
        Status = $"{_mateIn} 步之内将死";
        if (pos is null)
        {
            // 题目已被移除：回关卡列表，不要用初始局面 + 空解法伪造一个「永远解不开」的关。
            _main.ShowPuzzles();
            return;
        }
        RefreshNextLevel();
        StartedAt = DateTime.UtcNow;
        _mateIn = pos.Value.MateIn;
        _session = CreateSession(pos.Value.Fen, pos.Value.SideToMove, pos.Value.MateIn, pos.Value.Solution);
        Refresh();
    }

    /// <summary>从题库顺序里找当前关的下一关，供结算面板显示「下一关」。</summary>
    private void RefreshNextLevel()
    {
        var list = _puzzles.ListPuzzles();
        var index = -1;
        for (var i = 0; i < list.Count; i++)
            if (list[i].Id == _puzzleId) { index = i; break; }

        HasNextLevel = index >= 0 && index + 1 < list.Count;
        NextLevelLabel = HasNextLevel ? $"下一关 · {list[index + 1].Id}" : "回到关卡列表";
    }

    /// <summary>
    /// 「下一关」：无论当前关是否已解开，都进入题库顺序里的下一关。
    /// 只有已经是最后一关时才回关卡列表（此时文案也会显示「回到关卡列表」）。
    /// </summary>
    [RelayCommand]
    private void NextLevel()
    {
        ShowResultOverlay = false;
        var list = _puzzles.ListPuzzles();
        var index = -1;
        for (var i = 0; i < list.Count; i++)
            if (list[i].Id == _puzzleId) { index = i; break; }
        // 没有下一关（最后一关或题目已从题库移除）：回列表。
        if (index < 0 || index + 1 >= list.Count) { _main.ShowPuzzles(); return; }

        var nextId = list[index + 1].Id;
        if (_puzzles.GetPuzzle(nextId) is { } next)
            _main.ShowPuzzleSolve(nextId, next);
        else
            _main.ShowPuzzles();
    }

    /// <summary>结算面板「再试一次」：重置本关并收起遮罩。</summary>
    [RelayCommand]
    private void RetryFromResult()
    {
        ShowResultOverlay = false;
        Restart();
    }

    [RelayCommand] private void Back() => _main.ShowPuzzles();
}
