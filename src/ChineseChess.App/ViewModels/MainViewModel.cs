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

        // 这一局已经彻底结算，它的「已用时长」记录不能再留——否则下次同一 id 被读到会把旧时间加到新对局上。
        ClearPlayedSeconds(gameId);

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

    // ============================================================
    // 离开对局但保留续局：已用时长必须跨进程接上
    // ============================================================
    //
    // 对局的实际在线时长只存在于 GameViewModel 的内存计时器里，没有落库。
    // 「返回主页」保留对局后，孩子可以 下 N 手 → 返回 → 继续 反复进出；跨进程重启也会丢。
    // 不把已花时间记下来，45 分钟的休息阈值就能被这样绕过，所以按对局 id 持久化。
    // 用现成的 settings 表存 key-value，不需要改 schema / 迁移。

    private const string PlayedSecondsKeyPrefix = "game_played_seconds:";

    private string PlayedSecondsKey(Guid gameId) => PlayedSecondsKeyPrefix + gameId.ToString("N");

    /// <summary>
    /// 记下这一局到目前为止的在线秒数。只增不减：取「已有值」与「新值」的较大者，
    /// 防止时钟异常或重复调用把已累计的时间改小（那会让 45 分钟阈值被绕过）。
    /// 写失败只记日志，不能挡住返回首页。
    /// </summary>
    private void SavePlayedSeconds(Guid gameId, int seconds)
    {
        try { _settings.SetInt(PlayedSecondsKey(gameId), Math.Max(LoadPlayedSeconds(gameId), Math.Max(0, seconds))); }
        catch (Exception ex) { AppLog.Error(ex, "对局时长保存失败"); }
    }

    /// <summary>读回这一局之前累计的在线秒数；没有记录或读失败按 0。</summary>
    private int LoadPlayedSeconds(Guid gameId)
    {
        try { return Math.Max(0, _settings.GetInt(PlayedSecondsKey(gameId), 0)); }
        catch (Exception ex) { AppLog.Error(ex, "对局时长读取失败，按 0 处理"); return 0; }
    }

    /// <summary>这一局已经彻底结束（结算完、或被放弃）：删掉它的时长记录，不在 settings 里留空行。</summary>
    private void ClearPlayedSeconds(Guid gameId)
    {
        try { _settings.Remove(PlayedSecondsKey(gameId)); }
        catch (Exception ex) { AppLog.Error(ex, "对局时长清理失败"); }
    }

    /// <summary>
    /// 返回主页但对局保留：状态机回 Idle，不结算休息累计（对局还没结束），只记下已用时长。
    /// 之后从首页「继续上次对局」时由 <see cref="ResumeGame"/> 接上计时。
    /// </summary>
    public void LeaveGameKeepingResumable(Guid gameId, int playedSeconds)
    {
        SavePlayedSeconds(gameId, playedSeconds);
        Machine.TryExitGame();
        State = Machine.Current;
        ShowHome();
    }

    /// <summary>这一局到目前为止的总在线秒数（含之前离开前累计的）。只读，供计时器与测试使用。</summary>
    public int PlayedSecondsOfGame(Guid gameId) => LoadPlayedSeconds(gameId);

    /// <summary>
    /// 放弃没下完的旧局、准备开新的一局。上一盘<b>按手数结算</b>：
    /// <list type="bullet">
    /// <item><b>≥10 手</b>：按认输结束——落库 result=玩家负、end_reason=resign，出现在棋谱里，并计入休息累计的一局；</item>
    /// <item><b>&lt;10 手</b>：不算一局——不留棋谱（直接删掉），只把它花掉的在线时长累计进去，不消耗首局豁免。</item>
    /// </list>
    /// 结算后若已到休息阈值就进休息页。
    /// </summary>
    /// <returns>false 表示已进入休息页，调用方不要再开新局（休息结束回首页，由孩子再点开始）；true 可以接着开新局。</returns>
    public bool AbandonGameForNewOne(GameRecord old)
    {
        if (Machine.Current != AppState.Idle) return true;   // 不在首页（不该发生）：按可以开局处理

        var played = LoadPlayedSeconds(old.Id);
        if (old.MoveCount >= 10)
        {
            // 重新走一遍着法，用 GameSession 正常「认输」，保证落库字段与对局页点认输完全一致。
            try
            {
                var session = GameSession.StartNew(old.Id, AiLevel.FromIndex(old.AiLevelIndex), old.PlayerSide, old.StartedAtUtc);
                foreach (var move in old.Moves) session.ApplyMove(move.Move, move.EvalBeforeCp, move.EvalAfterCp);
                session.RestoreUndoHistory(old.UndoEvents);
                session.Resign();
                _games.Finish(session.ToGameRecord(session.Level.Name));
            }
            catch (Exception ex)
            {
                // 重放 / 落库失败：这一盘没法按认输记，退回到「只累计时长」，不能让首页卡死。
                AppLog.Error(ex, "放弃旧局时按认输落库失败，改为只累计时长");
                SettleGame(old.Id, played, completed: false);
                return FinishAbandon();
            }
            // 计一局：与对局页点认输走同一个结算入口（解除首局豁免、局数 +1）。
            SettleGame(old.Id, played, completed: true);
        }
        else
        {
            // 短局不留记录：删掉对局（外键级联删 moves / undo_events），否则 ResumeUnfinished 会一直捡到它。
            try { _games.Delete(old.Id); }
            catch (Exception ex) { AppLog.Error(ex, "删除未成局记录失败"); }
            SettleGame(old.Id, played, completed: false);
        }

        return FinishAbandon();

        bool FinishAbandon()
        {
            if (!_pendingRest) return true;
            _pendingRest = false;
            _session.Reset();
            PersistSession();
            _restGuard.Start(_restDurationSeconds);
            ShowRest();
            return false;
        }
    }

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
