using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core.Engine;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S1 首页：继续上次对局 / 选难度开新局 / 三个入口。</summary>
public sealed partial class HomeViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly GameRepository _games;
    private readonly SettingsRepository _settings;
    private readonly ContentProvider _content;
    private readonly PuzzleRepository _puzzles;

    [ObservableProperty] private bool _hasUnfinished;
    [ObservableProperty] private string _mainTitle = "开始第一局";
    [ObservableProperty] private string _mainSubtitle = "先选个对手";
    [ObservableProperty] private bool _showLevelPicker;
    [ObservableProperty] private int _selectedLevelIndex = -1;
    [ObservableProperty] private string _themeLabel = "浅色";
    [ObservableProperty] private string _footerStatus = "象棋小馆 · 离线人机对弈";
    [ObservableProperty] private bool _dbAvailable = App.DbAvailable;
    [ObservableProperty] private string _puzzleProgress = "";
    /// <summary>一次性提示（如「首局免休息」说明），进入首页时由 MainViewModel 设置。</summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>是否显示提示条（与 Notice 同步刷新绑定）。</summary>
    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    partial void OnNoticeChanged(string value) => OnPropertyChanged(nameof(HasNotice));

    public IReadOnlyList<string> LevelNames => AiLevel.All.Select(l => l.Name).ToArray();
    /// <summary>版本标签：从程序集读，HomeView 右上角显示，不再写死 v1.0。</summary>
    public string VersionText => "v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(2) ?? "0.0");


    /// <summary>主卡片按钮文案：有未完成对局时直接继续，否则展开难度选择。</summary>
    public string MainActionText => HasUnfinished ? "继续对局" : "开始对弈";

    /// <summary>主题按钮文案（当前模式的简短说明）。</summary>
    public string ThemeButtonText => ThemeLabel;

    partial void OnHasUnfinishedChanged(bool value)
    {
        OnPropertyChanged(nameof(MainActionText));
        if (!value) FooterStatus = "选个对手，下一盘马上开始";
    }

    public HomeViewModel(MainViewModel main, GameRepository games, SettingsRepository settings, ContentProvider content, PuzzleRepository puzzles)
    {
        _main = main;
        _games = games;
        _settings = settings;
        _content = content;
        _puzzles = puzzles;

        try
        {
            var unfinished = games.ResumeUnfinished();
            HasUnfinished = unfinished is not null;
            if (unfinished is not null)
            {
                MainTitle = _content.Get("home_continue");
                MainSubtitle = $"{unfinished.AiLevelName} · 第 {unfinished.MoveCount} 手";
            }
            else if (_settings.Get("first_run", "1") == "1")
                MainTitle = _content.Get("home_first");
            else
                MainTitle = _content.Get("home_new");

            RefreshPuzzleProgress();
        }
        catch (Exception ex)
        {
            // 页面级降级：读库失败也要能进首页，只是「继续对局」不可用并给出可见说明。
            AppLog.Error(ex, "首页读取失败");
            HasUnfinished = false;
            MainTitle = _content.Get("home_new");
            MainSubtitle = _content.Get("db_error");
            FooterStatus = _content.Get("db_error");
            PuzzleProgress = _content.Get("db_error");
        }
        ThemeLabel = App.Theme?.Mode switch
        {
            Services.ThemeService.Dark => "深色",
            Services.ThemeService.System => "跟随系统",
            _ => "浅色"
        };
    }

    /// <summary>
    /// 重新读取闯关进度。进度来自 puzzle_attempts，解题后回到首页必须重新查询，
    /// 所以每次进入首页（ShowHome）都会调用，而不是只在构造时算一次。
    /// 降级模式下给出可见说明而不是留空。
    /// </summary>
    public void RefreshPuzzleProgress()
    {
        if (!DbAvailable)
        {
            PuzzleProgress = _content.Get("db_error");
            return;
        }
        try
        {
            var puzzleList = _puzzles.ListPuzzles();
            PuzzleProgress = $"{puzzleList.Count(p => p.Stars > 0)} / {puzzleList.Count} 关";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "闯关进度读取失败");
            PuzzleProgress = _content.Get("db_error");
        }
    }

    [RelayCommand]
    private void MainCard()
    {
        if (!DbAvailable) return;
        if (HasUnfinished) { _main.ResumeGame(); return; }
        ShowLevelPicker = !ShowLevelPicker;
    }

    /// <summary>按档位开新局：写难度设置并交给主 VM 开局。</summary>
    private void StartAtLevel(int level)
    {
        _settings.SetInt("difficulty", level);
        // 不再写 difficulty_manual_override=1：首页选难度是「这一局用这个对手」，不是「关掉自动难度」。
        // 自动难度只由设置页的开关（auto_difficulty）控制，否则孩子一旦在首页选过一次难度，
        // 自动难度就永久失效且无处恢复。
        _settings.Set("first_run", "0");
        _main.StartNewGame(level);
    }

    /// <summary>
    /// 难度分段控件的选中项变化（TwoWay 绑定）：只有难度选择区已展开、选中 0-3、
    /// 且允许开局时才按该档开新局；其余情况一律复位为 -1，避免控件自选首项导致误开局
    /// 或同一档被重复触发。
    /// </summary>
    partial void OnSelectedLevelIndexChanged(int value)
    {
        if (value is < 0 or > 3) return;
        if (!ShowLevelPicker || !DbAvailable || HasUnfinished)
        {
            SelectedLevelIndex = -1;
            return;
        }

        ShowLevelPicker = false;
        SelectedLevelIndex = -1;
        StartAtLevel(value);
    }

    /// <summary>主题按钮：在浅色 / 深色 / 跟随系统之间循环，立即生效。</summary>
    [RelayCommand]
    private void ToggleTheme()
    {
        var next = ThemeLabel switch
        {
            "浅色" => Services.ThemeService.Dark,
            "深色" => Services.ThemeService.System,
            _ => Services.ThemeService.Light
        };
        App.Theme?.SetMode(next);
        ThemeLabel = next switch
        {
            Services.ThemeService.Dark => "深色",
            Services.ThemeService.System => "跟随系统",
            _ => "浅色"
        };
        FooterStatus = $"主题已切换：{ThemeLabel}";
    }

    [RelayCommand]
    private void CancelLevelPicker()
    {
        SelectedLevelIndex = -1;
        ShowLevelPicker = false;
    }

    [RelayCommand] private void MyGames() { if (DbAvailable) _main.ShowMyGames(); }
    [RelayCommand] private void Puzzles() { if (DbAvailable) _main.ShowPuzzles(); }
    [RelayCommand] private void Settings() => _main.ShowSettings();
    [RelayCommand] private void Retry() => _main.ShowHome();
}
