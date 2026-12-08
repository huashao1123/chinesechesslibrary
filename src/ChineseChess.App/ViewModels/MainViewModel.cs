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
        bool soundEnabled = true;
        try { soundEnabled = settings.GetBool("sound_enabled", true); }
        catch (Exception ex) { AppLog.Error(ex, "音效设置读取失败，按默认开启"); }
        _sound = new SoundService { Enabled = soundEnabled };
        _puzzles = new PuzzleRepository(db);
        _closeBehavior = new CloseBehaviorService(settings);
    }

    /// <summary>当前对局累计在线秒数（由 GameViewModel 每 tick 上报，不含离开 / 挂机）。供休息阈值判定使用。</summary>
    private int _currentGamePlayedSeconds;
    /// <summary>上一局（已结束、进入复盘）的累计在线秒数；复盘页按钮文案与 EndReview 都用它。</summary>
    public int LastGamePlayedSeconds { get; private set; }

    /// <summary>对局页上报累计在线时长。只在 Playing 状态接收，避免旧页面的定时器污染后续状态。</summary>
    public void ReportGameplaySeconds(int seconds)
    {
        if (Machine.Current != AppState.Playing) return;
        _currentGamePlayedSeconds = Math.Max(0, seconds);
    }

    /// <summary>对局结束时锁定累计时长，供复盘页读取（状态机此时仍是 Playing，见 FinishGame）。</summary>
    internal void LockGameplaySeconds()
    {
        LastGamePlayedSeconds = _currentGamePlayedSeconds;
    }

    public AppStateMachine Machine { get; } = new();

    /// <summary>
    /// 短局（&lt;10 手）中途退出也要计入休息累计，否则反复「开 9 手就退」可以永远绕过 10 局 / 45 分钟提醒。
    /// 返回 true 表示本次退出已触发休息页；调用方据此决定是否回首页。
    /// </summary>
    public bool RecordAbandonedGame(int playedSeconds)
    {
        // 状态机先回 Idle，后续 ShowHome 里的 ResetToIdle 只是兜底。
        Machine.TryExitGame();
        State = Machine.Current;

        if (_restGuard.IsFirstGameRestExempt)
        {
            _restGuard.MarkFirstGameDone();
            return false;
        }

        var games = _settings.GetInt("rest_session_games", 0) + 1;
        var seconds = _settings.GetInt("rest_session_seconds", 0) + Math.Clamp(playedSeconds, 0, RestAfterSeconds);
        if (games >= RestAfterGames || seconds >= RestAfterSeconds)
        {
            _settings.SetInt("rest_session_games", 0);
            _settings.SetInt("rest_session_seconds", 0);
            _settings.SetInt("rest_seconds", RestDurationSeconds);
            _restGuard.Start(RestDurationSeconds);
            ShowRest();
            return true;
        }

        _settings.SetInt("rest_session_games", games);
        _settings.SetInt("rest_session_seconds", seconds);
        return false;
    }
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

    /// <summary>
    /// 开始新局：仅 Idle 可以（硬锁）。
    /// <para>落库失败时回滚状态机并给出提示，不能把界面卡在「已进入 Playing 但没有对局」的状态。</para>
    /// </summary>
    public bool StartNewGame(int levelIndex, Side? playerSide = null)
    {
        if (!App.DbAvailable || !Machine.CanStartNewGame) return false;
        _currentGamePlayedSeconds = 0;
        Machine.TransitionTo(AppState.Playing);
        State = Machine.Current;

        var side = playerSide ?? ParseSide(_settings.Get("player_side", "red"));
        var session = GameSession.StartNew(Guid.NewGuid(), AiLevel.FromIndex(levelIndex), side, DateTime.UtcNow);
        try
        {
            _games.Create(session.ToGameRecord(AiLevel.FromIndex(levelIndex).Name));
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "开新局落库失败");
            Machine.TryExitGame();
            ShowHome(_content.Get("db_write_fail"));
            return false;
        }

        SetCurrent(new GameViewModel(this, session, _engine, _games, _content, _sound));
        return true;
    }

    /// <summary>从 S1 恢复未完成对局。读库/重放失败时回首页并提示，不留半个对局。</summary>
    public void ResumeGame()
    {
        if (!App.DbAvailable || !Machine.CanStartNewGame) return;

        GameRecord? record;
        GameSession session;
        try
        {
            record = _games.ResumeUnfinished();
            if (record is null) return;
            session = GameSession.StartNew(record.Id, AiLevel.FromIndex(record.AiLevelIndex), record.PlayerSide, record.StartedAtUtc);
            foreach (var move in record.Moves)
                session.ApplyMove(move.Move, move.EvalBeforeCp, move.EvalAfterCp);
            // ResumeUnfinished 已加载 undo_events；必须恢复已用次数，否则 3 次硬限制被绕过。
            session.RestoreUndoHistory(record.UndoEvents);
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "续局读取/重放失败");
            ShowHome(_content.Get("db_error"));
            return;
        }

        _currentGamePlayedSeconds = 0;
        Machine.TransitionTo(AppState.Playing);
        State = Machine.Current;
        SetCurrent(new GameViewModel(this, session, _engine, _games, _content, _sound));
    }

    private const int RestAfterGames = 10;
    private const int RestAfterSeconds = 45 * 60;
    private const int RestDurationSeconds = 10 * 60;

    /// <summary>
    /// 本次复盘结束后是否会进入休息（供复盘页按钮文案使用），与 EndReview 同一套阈值口径。
    /// 纯查询，不改状态。对局时长用 <see cref="GameViewModel"/> 上报的累计在线秒数，
    /// 而不是 UtcNow - StartedAtUtc（后者会把中途离开、挂机的时间全算进去）。
    /// </summary>
    public bool WillRestAfterReview(Guid gameId, int playedSeconds)
    {
        if (_restGuard.IsFirstGameRestExempt) return false;
        var games = _settings.GetInt("rest_session_games", 0) + 1;
        var seconds = _settings.GetInt("rest_session_seconds", 0) + Math.Clamp(playedSeconds, 0, RestAfterSeconds);
        return games >= RestAfterGames || seconds >= RestAfterSeconds;
    }

    /// <summary>
    /// 终局：只落库，不立刻跳页——让对局页先显示胜负结算遮罩。
    /// 状态机保持在 Playing；用户点「看复盘」时才由 <see cref="ShowReview"/> 转到 Reviewing。
    /// </summary>
    public GameRecord FinishGame(GameSession session, out bool saved)
    {
        if (Machine.Current != AppState.Playing)
        {
            saved = false;
            return session.ToGameRecord(session.Level.Name);
        }

        LockGameplaySeconds();
        var record = session.ToGameRecord(session.Level.Name);
        try
        {
            _games.Finish(record);
            saved = true;
        }
        catch (Exception ex)
        {
            // 落库失败也要让结算面板正常显示，只是告诉用户这一局没存下来。
            AppLog.Error(ex, "终局落库失败");
            saved = false;
        }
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
        // 复盘页按钮文案要用本局累计时长；LastGamePlayedSeconds 在 FinishGame 已锁定。
        SetCurrent(new ReviewViewModel(this, record, _games, _content));
    }

    /// <summary>复盘结束（含跳过）→ 休息。</summary>
    public void EndReview(Guid gameId, bool skipped, int playedSeconds = 0)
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
        // 自动难度：只在用户没有在首页手动选过难度（difficulty_manual_override=1）时生效。
        if (_settings.GetBool("auto_difficulty", true) && _settings.Get("difficulty_manual_override", "0") != "1")
        {
            var currentIndex = _settings.GetInt("difficulty", 1);
            var recent = _games.RecentSummaries();
            var adjusted = DifficultyRules.Evaluate(recent, currentIndex, false);
            if (adjusted.LevelIndex != currentIndex)
                _settings.SetInt("difficulty", adjusted.LevelIndex);
        }

        // 强制休息新规：上次休息后累计满 10 局，或累计游戏时长满 45 分钟 → 休息 10 分钟。
        // 计数器在休息开始时清零，休息后重新累计。首局仍免休息。
        var firstGameExempt = _restGuard.IsFirstGameRestExempt;
        var games = _settings.GetInt("rest_session_games", 0);
        var seconds = _settings.GetInt("rest_session_seconds", 0);

        if (!firstGameExempt)
        {
            games++;
            // 本局时长：用对局页实际上报的累计在线秒数（不含中途离开 / 挂机），
            // 上限 45 分钟与阈值一致，防止异常值一次就触发休息。
            seconds += Math.Clamp(playedSeconds, 0, RestAfterSeconds);
        }

        var needRest = !firstGameExempt && (games >= RestAfterGames || seconds >= RestAfterSeconds);

        if (needRest)
        {
            // 开始休息即清零计数，休息结束后重新累计。
            _settings.SetInt("rest_session_games", 0);
            _settings.SetInt("rest_session_seconds", 0);
            _settings.SetInt("rest_seconds", RestDurationSeconds);
            _restGuard.Start(RestDurationSeconds);
            ShowRest();
        }
        else
        {
            if (firstGameExempt) _restGuard.MarkFirstGameDone();   // 首局免休息，但要解除豁免
            _settings.SetInt("rest_session_games", games);
            _settings.SetInt("rest_session_seconds", seconds);
            var notice = firstGameExempt
                ? "第一局辛苦啦！攒够 10 局或玩满 45 分钟，我们会提醒你歇 10 分钟。"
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
