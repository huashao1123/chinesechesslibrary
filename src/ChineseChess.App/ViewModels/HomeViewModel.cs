using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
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

    /// <summary>有未完成对局时，选难度前先记住它，供确认弹窗显示「上一盘和谁下到第几手」。</summary>
    private GameRecord? _pendingDiscard;

    /// <summary>确认弹窗的正文：说明上一盘会被怎么处理。按手数区分（见 <see cref="ConfirmStartNew"/>）。</summary>
    public string DiscardConfirmBody
    {
        get
        {
            if (_pendingDiscard is not { } g) return "";
            // 「≥10 手会记成认输」「不足 10 手不留记录」两种后果不同，必须说清楚。
            var key = g.MoveCount >= 10 ? "home_discard_body_long" : "home_discard_body_short";
            // {0} = 「小师弟下到了第 12 手」；文案 key 回退成 key 本身时没有占位符，Format 会原样返回。
            return string.Format(_content.Get(key), string.Format(_content.Get("home_discard_who"), g.AiLevelName, g.MoveCount));
        }
    }

    /// <summary>确认弹窗的两个按钮文案（与 strings.json 同源，方便统一改口吻）。</summary>
    public string DiscardCancelText => _content.Get("home_discard_cancel");
    public string DiscardOkText => _content.Get("home_discard_ok");
    public string SwitchOpponentText => _content.Get("home_switch");

    /// <summary>确认弹窗里显示的新局难度（<see cref="SelectedLevelIndex"/> 在弹窗打开时已复位为 -1，所以要单独存）。</summary>
    private int SelectedLevelForConfirm { get; set; }

    /// <summary>确认弹窗的标题。</summary>
    public string DiscardConfirmTitle => _content.Get("home_discard_title");

    /// <summary>是否显示「上一盘还没下完」的确认弹窗。</summary>
    [ObservableProperty] private bool _showDiscardConfirm;

    partial void OnShowDiscardConfirmChanged(bool value) => OnPropertyChanged(nameof(DiscardConfirmBody));

    /// <summary>
    /// 主卡片：有未完成对局时直接续局；否则展开 / 收起难度选择。
    /// </summary>
    [RelayCommand]
    private void MainCard()
    {
        if (!DbAvailable) return;
        if (HasUnfinished) { _main.ResumeGame(); return; }
        ShowLevelPicker = !ShowLevelPicker;
    }

    /// <summary>「换个对手」：有未完成对局时也允许展开难度选择，选中后先确认。</summary>
    [RelayCommand]
    private void NewGameAnyway()
    {
        if (!DbAvailable) return;
        ShowLevelPicker = !ShowLevelPicker;
    }

    [RelayCommand]
    private void CancelDiscard()
    {
        ShowDiscardConfirm = false;
        _pendingDiscard = null;
    }

    /// <summary>
    /// 确认放弃上一盘、开新的一局。上一盘按手数结算：
    /// <list type="bullet">
    /// <item>≥10 手：按认输记，出现在棋谱里，并计入休息累计的一局；</item>
    /// <item>&lt;10 手：不算一局，只累计在线时长，不留棋谱。</item>
    /// </list>
    /// 结算后若已到休息阈值，先进休息页；休息结束回首页，由孩子再点开始（不在休息期间暂存「待开新局」）。
    /// </summary>
    [RelayCommand]
    private void ConfirmStartNew()
    {
        ShowDiscardConfirm = false;
        var level = SelectedLevelForConfirm;
        var old = _pendingDiscard;
        _pendingDiscard = null;

        if (old is not null && !_main.AbandonGameForNewOne(old)) return;   // 已进入休息页

        StartAtLevel(level);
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
    /// 难度分段控件的选中项变化（TwoWay 绑定）：只有难度选择区已展开、选中 0-3 时才处理。
    /// 没有未完成对局 → 直接开新局；有 → 先弹确认。其余情况一律复位为 -1，
    /// 避免控件自选首项导致误开局或同一档被重复触发。
    /// </summary>
    partial void OnSelectedLevelIndexChanged(int value)
    {
        if (value is < 0 or > 3) return;
        if (!ShowLevelPicker || !DbAvailable)
        {
            SelectedLevelIndex = -1;
            return;
        }

        ShowLevelPicker = false;
        SelectedLevelIndex = -1;
        if (HasUnfinished)
        {
            // 有上一盘没下完：先把它的信息读出来给确认弹窗用，再弹窗。
            try { _pendingDiscard = _games.ResumeUnfinished(); }
            catch (Exception ex) { AppLog.Error(ex, "读取未完成对局失败"); _pendingDiscard = null; }
            SelectedLevelForConfirm = value;
            ShowDiscardConfirm = true;
            return;
        }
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
