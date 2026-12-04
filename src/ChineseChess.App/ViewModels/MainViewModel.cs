using CommunityToolkit.Mvvm.ComponentModel;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>顶层导航 ViewModel：Current 是当前屏；状态机守卫在此强制执行。</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly Db _db;
    private readonly SettingsRepository _settings;
    private readonly ContentProvider _content;
    private readonly RestGuard _restGuard;
    private readonly GameRepository _games;
    private readonly EngineService _engine;
    private readonly SoundService _sound;
    private readonly PuzzleRepository _puzzles;

    [ObservableProperty] private ViewModelBase? _current;
    [ObservableProperty] private AppState _state = AppState.Idle;

    public MainViewModel(Db db, SettingsRepository settings, ContentProvider content, RestGuard restGuard)
    {
        _db = db;
        _settings = settings;
        _content = content;
        _restGuard = restGuard;
        _games = new GameRepository(db);
        _engine = new EngineService();
        _sound = new SoundService { Enabled = settings.GetBool("sound_enabled", true) };
        _puzzles = new PuzzleRepository(db);
    }

    public AppStateMachine Machine { get; } = new();

    public void ShowHome()
    {
        Machine.ResetToIdle();
        State = Machine.Current;
        var home = new HomeViewModel(this, _games, _settings, _content, _puzzles);
        home.RefreshPuzzleProgress();   // 从闯关 / 解题页返回时重新读取进度
        Current = home;
    }

    public void ShowRest()
    {
        if (Machine.Current != AppState.Resting)
        {
            if (Machine.Current == AppState.Idle) { Machine.TransitionTo(AppState.Playing); Machine.TransitionTo(AppState.Reviewing); }
            Machine.TransitionTo(AppState.Resting);
        }
        State = Machine.Current;
        Current = new RestViewModel(this, _restGuard, _games, _settings, _content);
    }

    /// <summary>开始新局：仅 Idle 可以（硬锁）。</summary>
    public void StartNewGame(int levelIndex, Side? playerSide = null)
    {
        if (!App.DbAvailable || !Machine.CanStartNewGame) return;
        Machine.TransitionTo(AppState.Playing);
        State = Machine.Current;

        var side = playerSide ?? ParseSide(_settings.Get("player_side", "red"));
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.FromIndex(levelIndex), side, DateTime.UtcNow);
        _games.Create(session.ToGameRecord(AiLevel.FromIndex(levelIndex).Name));

        Current = new GameViewModel(this, session, _engine, _games, _settings, _content, _sound);
    }

    /// <summary>从 S1 恢复未完成对局。</summary>
    public void ResumeGame()
    {
        if (!App.DbAvailable || !Machine.CanStartNewGame) return;
        var record = _games.ResumeUnfinished();
        if (record is null) return;

        Machine.TransitionTo(AppState.Playing);
        State = Machine.Current;
        var session = GameSession.StartNew(record.Id, AiLevel.FromIndex(record.AiLevelIndex), record.PlayerSide, record.StartedAtUtc);
        foreach (var move in record.Moves)
            session.ApplyMove(move.Move, move.EvalBeforeCp, move.EvalAfterCp);
        // ResumeUnfinished 已加载 undo_events；必须恢复已用次数，否则 3 次硬限制被绕过。
        session.RestoreUndoHistory(record.UndoEvents);
        Current = new GameViewModel(this, session, _engine, _games, _settings, _content, _sound);
    }

    /// <summary>终局 → 复盘占位（M1）→ 休息。</summary>
    public void FinishGame(GameSession session)
    {
        if (Machine.Current != AppState.Playing) return;
        Machine.TransitionTo(AppState.Reviewing);
        State = Machine.Current;

        var record = session.ToGameRecord(session.Level.Name);
        _games.Finish(record);

        Current = new ReviewViewModel(this, record, _games, _content);
    }

    /// <summary>复盘结束（含跳过）→ 休息。</summary>
    public void EndReview(Guid gameId, bool skipped)
    {
        if (skipped)
        {
            using var connection = _db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE games SET review_skipped = 1 WHERE id = $gid;";
            cmd.Parameters.AddWithValue("$gid", gameId.ToString());
            cmd.ExecuteNonQuery();
        }

        // 难度自适应：M2 起 blunder_count 有值，按 v0.2 规则调整。
        if (_settings.GetBool("auto_difficulty", true) && _settings.Get("difficulty_manual_override", "0") != "1")
        {
            var currentIndex = _settings.GetInt("difficulty", 1);
            var recent = _games.RecentSummaries();
            var adjusted = DifficultyRules.Evaluate(recent, currentIndex, false);
            if (adjusted.LevelIndex != currentIndex)
                _settings.SetInt("difficulty", adjusted.LevelIndex);
        }

        var total = _settings.GetInt("rest_seconds", 600);
        var resting = _restGuard.Start(total);
        if (resting) ShowRest();
        else ShowHome();
    }

    public void ShowSettings()
        => Current = new SettingsViewModel(this, _settings, _content, _db, _sound);

    public void ShowMyGames()
    {
        if (!App.DbAvailable) { ShowHome(); return; }
        Current = new MyGamesViewModel(this, _games, _content);
    }

    public void ShowReplay(GameRecord record)
        => Current = new ReplayViewModel(this, record);

    public void ShowPuzzles()
    {
        if (!App.DbAvailable) { ShowHome(); return; }
        Current = new PuzzleListViewModel(this, _content, _puzzles);
    }

    public void ShowPuzzleSolve(string id, (string Fen, int SideToMove, int MateIn, string Solution) puzzle)
        => Current = new PuzzleSolveViewModel(this, id, puzzle, _puzzles, _sound);

    private static Side ParseSide(string value) => value switch
    {
        "black" => Side.Black,
        "random" => Random.Shared.Next(2) == 0 ? Side.Red : Side.Black,
        _ => Side.Red
    };

    public void Dispose() { }
}
