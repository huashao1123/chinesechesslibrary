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
    private readonly CloseBehaviorService _closeBehavior;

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
        _closeBehavior = new CloseBehaviorService(settings);
    }

    public AppStateMachine Machine { get; } = new();

    /// <summary>本次复盘结束后是否会因「首局免休息」而不进休息页（只读，供复盘页按钮文案使用）。</summary>
    public bool FirstGameRestExempt => _restGuard.IsFirstGameRestExempt;

    /// <param name="notice">一次性提示，用于「首局免休息」等需要解释的场景；普通返回首页传 null。</param>
    public void ShowHome(string? notice = null)
    {
        Machine.ResetToIdle();
        State = Machine.Current;
        var home = new HomeViewModel(this, _games, _settings, _content, _puzzles);
        home.RefreshPuzzleProgress();   // 从闯关 / 解题页返回时重新读取进度
        if (!string.IsNullOrEmpty(notice)) home.Notice = notice;
        SetCurrent(home);
    }

    public void ShowRest()
    {
        if (Machine.Current != AppState.Resting)
        {
            if (Machine.Current == AppState.Idle) { Machine.TransitionTo(AppState.Playing); Machine.TransitionTo(AppState.Reviewing); }
            Machine.TransitionTo(AppState.Resting);
        }
        State = Machine.Current;
        SetCurrent(new RestViewModel(this, _restGuard, _games, _settings, _content));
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

        SetCurrent(new GameViewModel(this, session, _engine, _games, _settings, _content, _sound));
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

    /// <summary>
    /// 终局：只落库，不立刻跳页——让对局页先显示胜负结算遮罩。
    /// 状态机保持在 Playing；用户点「看复盘」时才由 <see cref="ShowReview"/> 转到 Reviewing。
    /// </summary>
    public GameRecord FinishGame(GameSession session)
    {
        if (Machine.Current != AppState.Playing)
            return session.ToGameRecord(session.Level.Name);

        var record = session.ToGameRecord(session.Level.Name);
        _games.Finish(record);
        return record;
    }

    /// <summary>从对局结算面板进入复盘（唯一的状态转移入口）。</summary>
    public void ShowReview(Guid gameId)
    {
        if (Machine.Current == AppState.Playing) Machine.TransitionTo(AppState.Reviewing);
        if (Machine.Current != AppState.Reviewing) return;
        State = Machine.Current;

        var record = _games.Load(gameId);
        if (record is null) { ShowHome(); return; }
        SetCurrent(new ReviewViewModel(this, record, _games, _content));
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

        // 休息时长固定 5 分钟（产品要求）；旧版本存在数据库的 10/15 分钟设置一律忽略，
        // 同时把键值写回 300，避免设置页回显与实际不符。
        const int total = 300;
        _settings.SetInt("rest_seconds", total);
        // Start() 内部会把 FirstGameDone 置 true，所以必须先读取是否属于「首局免休息」。
        var firstGameExempt = _restGuard.IsFirstGameRestExempt;
        var resting = _restGuard.Start(total);
        if (resting) ShowRest();
        else
        {
            // 首局免休息时给一次性说明，避免用户以为「说好的休息页没出现」。
            var notice = firstGameExempt
                ? "第一局辛苦啦！这一局不用休息，从下一局开始我们会在每局之后提醒你歇一会儿。"
                : null;
            ShowHome(notice);
        }
    }

    public void ShowSettings()
        => SetCurrent(new SettingsViewModel(this, _settings, _content, _db, _sound, _closeBehavior));

    public void ShowMyGames()
    {
        if (!App.DbAvailable) { ShowHome(); return; }
        SetCurrent(new MyGamesViewModel(this, _games, _content));
    }

    /// <summary>打开只读回放。fromRest=true 表示从休息页进入：回放页的返回按钮回休息页，保持硬锁。</summary>
    public void ShowReplay(GameRecord record, bool fromRest = false)
        => SetCurrent(new ReplayViewModel(this, record, fromRest));

    public void ShowPuzzles()
    {
        if (!App.DbAvailable) { ShowHome(); return; }
        SetCurrent(new PuzzleListViewModel(this, _content, _puzzles));
    }

    public void ShowPuzzleSolve(string id, (string Fen, int SideToMove, int MateIn, string Solution) puzzle)
        => SetCurrent(new PuzzleSolveViewModel(this, id, puzzle, _puzzles, _sound));

    private static Side ParseSide(string value) => value switch
    {
        "black" => Side.Black,
        "random" => Random.Shared.Next(2) == 0 ? Side.Red : Side.Black,
        _ => Side.Red
    };

    internal void SetCurrent(ViewModelBase next)
    {
        if (ReferenceEquals(Current, next)) return;
        Current?.Dispose();
        Current = next;
    }

    public void Dispose()
    {
        Current?.Dispose();
        Current = null;
    }
}
