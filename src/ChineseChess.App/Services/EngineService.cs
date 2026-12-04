using Avalonia.Threading;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace ChineseChess.App.Services;

/// <summary>引擎服务：后台搜索 + 结果回 UI 线程。UI 绝不能同步调用 FindBestMove。</summary>
public sealed class EngineService
{
    private readonly IEngine _engine;

    public EngineService(IEngine? engine = null) => _engine = engine ?? new Search();

    /// <summary>后台搜索棋盘快照，结果通过 Post 回到 UI 线程。</summary>
    public async Task<SearchResult> FindBestMoveAsync(
        Board snapshot, Side side, AiLevel level, CancellationToken ct)
    {
        var result = await _engine.FindBestMoveAsync(snapshot, side, level, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>把动作投递到 UI 线程（不用 Invoke，避免死锁）。</summary>
    public static void PostToUi(Action action) => Dispatcher.UIThread.Post(action);
}
