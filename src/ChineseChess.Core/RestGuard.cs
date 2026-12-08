namespace ChineseChess.Core;

/// <summary>
/// 强制休息守卫（纯状态机）。单调时钟为主，墙上时钟用于跨进程流逝；
/// 系统时间回拨 >2 分钟按剩余时间重置锚点（不抵扣、不提前解锁）。
/// </summary>
public sealed class RestGuard
{
    private const long ClockRollbackToleranceMs = 120_000;   // 2 分钟

    private readonly IClock _clock;
    private readonly IRestStateStore _store;

    public RestGuard(IClock clock, IRestStateStore store)
    {
        _clock = clock;
        _store = store;
    }

    /// <summary>标记首局已完成（首局免休息但要解除豁免，否则下一局仍会被当成首局）。</summary>
    public void MarkFirstGameDone()
    {
        var state = _store.Load();
        if (state.FirstGameDone) return;
        state.FirstGameDone = true;
        _store.Save(state);
    }

    /// <summary>首局免休息；否则开始休息（时长秒）。</summary>
    public bool Start(int totalSeconds)
    {
        var state = _store.Load();
        if (!state.FirstGameDone)
        {
            state.FirstGameDone = true;
            state.IsResting = false;
            state.RemainingMs = 0;
            _store.Save(state);
            return false;
        }

        state.TotalSeconds = totalSeconds;
        state.RemainingMs = totalSeconds * 1000L;
        state.IsResting = true;
        state.MonotonicAnchor = _clock.MonotonicMs;
        state.WallAnchorUtc = _clock.WallUtcNow;
        _store.Save(state);
        return true;
    }

    /// <summary>当前是否处于休息中（读盘，供启动判断）。</summary>
    public bool IsResting => _store.Load().IsResting;

    /// <summary>
    /// 下一次调用 <see cref="Start"/> 是否会因「首局免休息」而跳过休息页。
    /// 只读、无副作用，供 UI 在复盘页/首页提前给出说明，避免用户以为休息页没出现。
    /// </summary>
    public bool IsFirstGameRestExempt => !_store.Load().FirstGameDone;

    /// <summary>剩余毫秒。每 30 s 或退出前调用 Checkpoint 落盘。</summary>
    public long Tick()
    {
        var state = _store.Load();
        if (!state.IsResting) return 0;

        var monotonicElapsed = _clock.MonotonicMs - state.MonotonicAnchor;
        if (monotonicElapsed < 0) monotonicElapsed = 0;   // 单调时钟重启（跨进程）由 Checkpoint 处理

        var wallDelta = (_clock.WallUtcNow - (state.WallAnchorUtc ?? _clock.WallUtcNow)).TotalMilliseconds;
        if (wallDelta < -ClockRollbackToleranceMs)
        {
            // 检测到大幅回拨：重设双锚点，保留剩余时间不抵扣。
            state.MonotonicAnchor = _clock.MonotonicMs;
            state.WallAnchorUtc = _clock.WallUtcNow;
            _store.Save(state);
            return state.RemainingMs;
        }

        // 同进程用单调流逝；跨进程（Stopwatch 归零）用墙上时钟差值补扣。
        // 取两者较大值：系统休眠时 QPC 可能不推进而墙上时钟推进，只信单调时钟会少扣休息时间
        // （产品口径要求休眠计入休息）。回拨已在上面处理，这里 wallDelta 不会为负。
        var elapsed = Math.Clamp(Math.Max(monotonicElapsed, wallDelta), 0, state.RemainingMs);
        var remaining = state.RemainingMs - (long)elapsed;
        if (remaining <= 0)
        {
            state.IsResting = false;
            state.RemainingMs = 0;
            _store.Save(state);
            return 0;
        }
        return remaining;
    }

    /// <summary>存盘当前剩余时间（自锚点以来的单调流逝）。重启后由 ResumeOnStartup 补扣跨进程时间。</summary>
    public void Checkpoint()
    {
        var state = _store.Load();
        if (!state.IsResting) return;

        var elapsed = _clock.MonotonicMs - state.MonotonicAnchor;
        if (elapsed > 0)
        {
            state.RemainingMs = Math.Max(0, state.RemainingMs - elapsed);
            if (state.RemainingMs <= 0) state.IsResting = false;
        }
        state.MonotonicAnchor = _clock.MonotonicMs;
        state.WallAnchorUtc = _clock.WallUtcNow;
        _store.Save(state);
    }

    /// <summary>应用启动时恢复：若 rest_state 标记为休息中，按墙上时钟差值补扣跨进程时间。</summary>
    public long ResumeOnStartup()
    {
        var state = _store.Load();
        if (!state.IsResting) return 0;

        // 上次 checkpoint 的 wall_anchor 到现在的流逝（含关机/休眠）。
        var wallDelta = (_clock.WallUtcNow - (state.WallAnchorUtc ?? _clock.WallUtcNow)).TotalMilliseconds;
        if (wallDelta < -ClockRollbackToleranceMs)
        {
            // 回拨：保留 remaining，重设锚点。
            state.MonotonicAnchor = _clock.MonotonicMs;
            state.WallAnchorUtc = _clock.WallUtcNow;
            _store.Save(state);
            return state.RemainingMs;
        }

        // 异常大的 wallDelta（时钟被大幅前调、或 state 文件损坏）只按剩余时间扣完，不产生负数/溢出。
        var deducted = Math.Clamp(wallDelta, 0, state.RemainingMs);
        var remaining = state.RemainingMs - deducted;
        if (remaining <= 0)
        {
            state.IsResting = false;
            state.RemainingMs = 0;
        }
        else
        {
            state.RemainingMs = (long)remaining;
        }
        state.MonotonicAnchor = _clock.MonotonicMs;
        state.WallAnchorUtc = _clock.WallUtcNow;
        _store.Save(state);
        return Math.Max(0, (long)remaining);
    }
}
