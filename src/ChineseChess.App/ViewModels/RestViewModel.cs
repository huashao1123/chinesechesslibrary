using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;
using Avalonia.Threading;

namespace ChineseChess.App.ViewModels;

/// <summary>休息页棋谱列表项：带上 Id 才能点开回放，显示文本与 Id 分开存。</summary>
public sealed record RestGameItem(Guid Id, string Display);

/// <summary>S4 休息（硬锁）：自绘倒计时 + 只读棋谱列表（可点开只读回放）。无任何关闭/跳过入口。</summary>
public sealed partial class RestViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly RestGuard _guard;
    private readonly GameRepository _games;
    private readonly ContentProvider _content;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _returnHomeCts;
    private bool _disposed;

    [ObservableProperty] private string _countdown = "";
    [ObservableProperty] private string _countdownHint = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private IReadOnlyList<RestGameItem> _recentGames = [];

    public RestViewModel(MainViewModel main, RestGuard guard, GameRepository games, SettingsRepository settings, ContentProvider content)
    {
        _main = main;
        _guard = guard;
        _games = games;
        _content = content;

        try
        {
            var records = games.ListGames(0, 5);
            RecentGames = records.Select(r => new RestGameItem(r.Id,
                $"{r.StartedAtUtc.ToLocalTime():MM月dd日 HH:mm} · {ResultLabel(r.Result)} · {r.AiLevelName} · {r.MoveCount} 手")).ToArray();
            Message = records.Count == 0 ? _content.Get("rest_empty")
                : records[0].Result == 2 ? _content.Get("rest_lost")
                : _content.Get("rest_msg");
        }
        catch (Exception ex)
        {
            // 读库失败不能挡住休息页：休息本身不依赖数据库。
            AppLog.Error(ex, "休息页棋谱读取失败");
            RecentGames = [];
            Message = _content.Get("rest_msg");
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            var remaining = guard.Tick();
            ShowCountdown(remaining);
            if (remaining <= 0)
            {
                _timer.Stop();
                _returnHomeCts?.Dispose();
                var cts = new CancellationTokenSource();
                _returnHomeCts = cts;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(1000, cts.Token);
                        Dispatcher.UIThread.Post(() => { if (!_disposed) _main.ShowHome(); });
                    }
                    catch (OperationCanceledException) { }
                });
            }
        };
        _timer.Start();
        ShowCountdown(guard.Tick());
    }

    /// <summary>对局结果文案。result=0 是进行中/被放弃的对局，不能显示成「和」。</summary>
    internal static string ResultLabel(int result) => result switch
    {
        1 => "赢",
        2 => "输",
        3 => "和",
        _ => "没下完"
    };

    /// <summary>点开最近棋谱：进入只读回放；回放页的返回会回到休息页，不绕过硬锁。</summary>
    [RelayCommand]
    private void OpenGame(RestGameItem? item)
    {
        if (item is null) return;
        var record = _games.Load(item.Id);
        if (record is not null) _main.ShowReplay(record, fromRest: true);
    }

    /// <summary>同时刷新顶部的大号数字和下方的中文说明，两者始终对应同一个剩余时间。</summary>
    private void ShowCountdown(long remainingMs)
    {
        Countdown = FormatClock(remainingMs);
        CountdownHint = FormatHint(remainingMs);
    }

    /// <summary>剩余时间 → 大号数字 MM:SS（不足一秒按一秒向上取整）：10:00 / 09:59 / 00:00。</summary>
    internal static string FormatClock(long remainingMs)
    {
        var totalSeconds = Math.Max(0, remainingMs + 999) / 1000;
        return $"{totalSeconds / 60:00}:{totalSeconds % 60:00}";
    }

    /// <summary>剩余时间 → 给孩子看的中文说明，保留「分 / 秒」单位，不催促。</summary>
    internal static string FormatHint(long remainingMs)
    {
        if (remainingMs <= 0) return "可以了，继续下棋吧";
        var totalSeconds = (remainingMs + 999) / 1000;
        var duration = totalSeconds >= 60
            ? $"还要休息 {totalSeconds / 60} 分 {totalSeconds % 60} 秒"
            : $"还要休息 {totalSeconds} 秒";
        return $"{duration}，时间到了就能继续下棋";
    }

    public override void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _returnHomeCts?.Cancel();
        _returnHomeCts?.Dispose();
        _returnHomeCts = null;
        base.Dispose();
    }
}
