using CommunityToolkit.Mvvm.ComponentModel;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;
using Avalonia.Threading;

namespace ChineseChess.App.ViewModels;

/// <summary>S4 休息（硬锁）：自绘倒计时 + 只读棋谱列表。无任何关闭/跳过入口。</summary>
public sealed partial class RestViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly RestGuard _guard;
    private readonly GameRepository _games;
    private readonly DispatcherTimer _timer;

    [ObservableProperty] private string _countdown = "10:00";
    [ObservableProperty] private string _message = "歇会儿。看看你上次怎么赢的。";
    [ObservableProperty] private IReadOnlyList<string> _recentGames = [];

    public RestViewModel(MainViewModel main, RestGuard guard, GameRepository games, SettingsRepository settings, ContentProvider content)
    {
        _main = main;
        _guard = guard;
        _games = games;

        var records = games.ListGames(0, 5);
        RecentGames = records.Select(r => $"{r.StartedAtUtc:MM月dd日 HH:mm} · {(r.Result == 1 ? "赢" : r.Result == 2 ? "输" : "和")} · {r.AiLevelName} · {r.MoveCount} 手").ToArray();
        if (records.Count == 0) Message = "歇会儿。等会儿再下一盘。";
        else if (records[0].Result == 2) Message = "歇会儿。看看上次那盘是怎么输的。";

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            var remaining = guard.Tick();
            Countdown = $"{remaining / 60_000:00}:{remaining / 1000 % 60:00}";
            if (remaining <= 0)
            {
                _timer.Stop();
                Countdown = "可以了";
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1000);
                    Dispatcher.UIThread.Post(() => _main.ShowHome());
                });
            }
        };
        _timer.Start();
        var initial = guard.Tick();
        Countdown = $"{initial / 60_000:00}:{initial / 1000 % 60:00}";
    }

    public override void Dispose() => _timer.Stop();
}
