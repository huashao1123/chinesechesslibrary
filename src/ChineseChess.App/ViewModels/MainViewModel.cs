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

        _session = new RestSessionCounter(RestAfterGames, RestAfterSeconds);
        _sessionStore = new RestSessionStore(settings);
        _restDurationSeconds = ReadRestDurationSeconds();
        RestoreOrStartSession();
    }

    // ============================================================
    // 强制休息：一次连续使用内累计
    // ============================================================

    private readonly RestSessionCounter _session;
    private readonly IRestSessionStore _sessionStore;
    private int _restDurationSeconds;
    /// <summary>已结算的对局 id，保证同一局只累计一次（幂等）。</summary>
    private Guid? _lastSettledGameId;
    /// <summary>已累计到阈值、等待复盘结束后进休息页。</summary>
    private bool _pendingRest;

    /// <summary>启动时恢复或重置本次使用的累计状态。</summary>
    private void RestoreOrStartSession()
    {
        RestSessionState state;
        try { state = _sessionStore.Load(); }
        catch (Exception ex)
        {
            AppLog.Error(ex, "休息会话状态读取失败，按新会话处理");
            _session.Reset();
            return;
        }

        if (RestSessionPolicy.ShouldStartNewSession(
                state.LastActivityUtc, state.SessionDate, DateTime.Now, DateTime.UtcNow))
        {
            _session.Reset();
        }
        else
        {
            _session.Restore(state.Games, state.Seconds);
        }
    }

    /// <summary>把当前累计状态落盘，并刷新最后活动时间。</summary>
    public void PersistSession()
    {
        try
        {
            _sessionStore.Save(new RestSessionState(
                _session.Games, _session.Seconds, DateTime.UtcNow, DateTime.Now.Date));
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "休息会话状态落盘失败");
        }
    }

    /// <summary>
    /// 结算一局（对局结束即调用，不依赖复盘页是否打开）。同一 gameId 只结算一次。
    /// <paramref name="completed"/> 为 true 才计局数并解除首局豁免；短局只累计时长。
    /// </summary>
    public void SettleGame(Guid gameId, int playedSeconds, bool completed)
    {
        if (_lastSettledGameId == gameId) return;
        _lastSettledGameId = gameId;

        if (completed)
        {
            _restGuard.MarkFirstGameDone();   // 只有真正打完一局才解除首局豁免
            _pendingRest = _session.AddCompletedGame(playedSeconds);
        }
        else
        {
            _pendingRest = _session.AddAbandonedGame(playedSeconds);
        }

        PersistSession();
    }

    /// <summary>本次使用已累计的局数 / 秒数（供测试与 UI 只读展示）。</summary>
    public int SessionGames => _session.Games;
    public int SessionSeconds => _session.Seconds;

    /// <summary>是否已累计到休息阈值、正等待复盘结束。</summary>
    public bool PendingRest => _pendingRest;

    /// <summary>休息守卫（只读，供 UI / 测试查询是否正在休息）。</summary>
    public RestGuard RestGuard => _restGuard;

    /// <summary>当前休息时长（分钟），供复盘页按钮等文案使用。</summary>
    public int RestDurationMinutes => _restDurationSeconds / 60;

    private int ReadRestDurationSeconds()
    {
        try
        {
            var minutes = _settings.GetInt("rest_duration_minutes", 10);
            if (minutes is not (5 or 10 or 15)) minutes = 10;
            return minutes * 60;
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "休息时长读取失败，按 10 分钟");
            return 10 * 60;
        }
    }

    /// <summary>设置页修改休息时长后调用，使下一次休息立即生效。</summary>
    public void ReloadRestDuration() => _restDurationSeconds = ReadRestDurationSeconds();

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
    /// 短局（&lt;10 手）中途退出：只累计时长、不计局数，也不消耗首局豁免。
    /// 返回 true 表示本次退出已触发休息页；调用方据此决定是否回首页。
    /// </summary>
    public bool RecordAbandonedGame(Guid gameId, int playedSeconds)
    {
        // 状态机先回 Idle，后续 ShowHome 里的 ResetToIdle 只是兜底。
        Machine.TryExitGame();
        State = Machine.Current;

        SettleGame(gameId, playedSeconds, completed: false);

        if (_pendingRest)
        {
            _pendingRest = false;
            _session.Reset();
            PersistSession();
            _restGuard.Start(_restDurationSeconds);
            ShowRest();
            return true;
        }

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
        SetCurrent(new RestViewModel(this, _restGuard, _games, _content));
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

    /// <summary>
    /// 本次复盘结束后是否会进入休息（供复盘页按钮文案使用）。
    /// 纯查询：结算已在 <see cref="SettleGame"/> 完成，这里只看是否已累计到阈值。
    /// </summary>
    public bool WillRestAfterReview(Guid gameId, int playedSeconds) => _pendingRest;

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

        // 对局一结束就结算休息累计，不依赖用户是否进复盘页。
        SettleGame(record.Id, LastGamePlayedSeconds, completed: true);
        return record;
    }

    /// <summary>从对局结算面板进入复盘（唯一的状态转移入口）。</summary>
    public void ShowReview(Guid gameId)
    {
        if (Machine.Current == AppState.Playing) Machine.TransitionTo(AppState.Reviewing);
        if (Machine.Current != AppState.Reviewing) return;
        State = Machine.Current;

        var record = _games.Load(gameId);
        if (record is null)
        {
            // 复盘打不开也要按已结算的结果决定去向，不能直接回首页绕过休息。
            ApplyRestDecision(notice: null);
            return;
        }
        // 复盘页按钮文案要用本局累计时长；LastGamePlayedSeconds 在 FinishGame 已锁定。
        SetCurrent(new ReviewViewModel(this, record, _games, _content));
    }

    /// <summary>
    /// 统一出口：按已结算的 <see cref="_pendingRest"/> 决定进休息页还是回首页。
    /// 所有对局结束后的路径（复盘完成、复盘失败、直接回首页）都必须经过这里。
    /// </summary>
    public void ApplyRestDecision(string? notice)
    {
        if (_pendingRest)
        {
            _pendingRest = false;
            _session.Reset();
            PersistSession();
            _restGuard.Start(_restDurationSeconds);
            ShowRest();
            return;
        }

        ShowHome(notice);
    }

    /// <summary>复盘结束（含跳过）→ 按已结算结果决定休息或回首页。</summary>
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
        // 自动难度：只在用户没有在首页手动选过难度（difficulty_manual_override=1）时生效。
        if (_settings.GetBool("auto_difficulty", true) && _settings.Get("difficulty_manual_override", "0") != "1")
        {
            var currentIndex = _settings.GetInt("difficulty", 1);
            var recent = _games.RecentSummaries();
            var adjusted = DifficultyRules.Evaluate(recent, currentIndex, false);
            if (adjusted.LevelIndex != currentIndex)
                _settings.SetInt("difficulty", adjusted.LevelIndex);
        }

        // 强制休息：结算已在 FinishGame/SettleGame 完成，这里只按结果决定去向。
        // 首局免休息：SettleGame 里只在真正完成一局时才解除豁免，因此首局不会累计到阈值。
        ApplyRestDecision(notice: null);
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
