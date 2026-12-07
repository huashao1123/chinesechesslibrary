using System.Diagnostics;
using ChineseChess.Core;
using ChineseChess.Core.Engine;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 真 Search 线程复测：后台 FindBestMoveAsync 不应长时间阻塞调用线程。
/// 必须有「故意在调用线程同步跑」的对照组，否则无法证明测量有效（技术验证报告 §2.3 教训）。
/// </summary>
[TestClass]
[DoNotParallelize]   // 真 Search 吃满 CPU，和其它测试并行会放大计时抖动（M-11）
public sealed class ThreadingTests
{
    [TestMethod]
    [Timeout(30_000)]
    public async Task RealSearch_Background_DoesNotBlockCaller()
    {
        var board = Board.CreateInitial();
        var search = new Search(seed: 42);

        // 对照组：同步调用真 Search 的耗时（证明引擎确实 CPU 密集）。
        var sw = Stopwatch.StartNew();
        var sync = search.FindBestMove(board, Side.Red, AiLevel.Senior);
        sw.Stop();
        Assert.IsTrue(sw.ElapsedMilliseconds > 50, $"对照组耗时过短，测量无效：{sw.ElapsedMilliseconds} ms");

        // 实验组：后台搜索期间，调用线程每 10 ms 打点，最大间隔应远小于同步耗时。
        using var cts = new CancellationTokenSource();
        var task = search.FindBestMoveAsync(board, Side.Red, AiLevel.Senior, cts.Token);

        var maxGap = 0L;
        var last = Stopwatch.GetTimestamp();
        while (!task.IsCompleted)
        {
            await Task.Delay(10);
            var now = Stopwatch.GetTimestamp();
            var gap = (long)((now - last) * 1000.0 / Stopwatch.Frequency);
            if (gap > maxGap) maxGap = gap;
            last = now;
        }
        await task;

        Assert.IsTrue(maxGap < sw.ElapsedMilliseconds / 2,
            $"后台搜索卡顿 {maxGap} ms，对照同步 {sw.ElapsedMilliseconds} ms");
    }
}
