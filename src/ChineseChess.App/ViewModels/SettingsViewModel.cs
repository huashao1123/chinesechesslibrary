using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.ViewModels;

/// <summary>S7 设置最小集：休息时长（长按 3 秒）、音效、执方、自动难度、导出、关于。</summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly SettingsRepository _settings;
    private readonly ContentProvider _content;
    private readonly Db _db;
    private readonly SoundService _sound;
    private readonly CloseBehaviorService _closeBehavior;

    [ObservableProperty] private string _closeBehaviorText = "每次询问";
    [ObservableProperty] private bool _soundEnabled;
    [ObservableProperty] private bool _autoDifficulty;
    [ObservableProperty] private string _playerSide = "red";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _themeMode = Services.ThemeService.Light;
    [ObservableProperty] private string _saveHint = "改动会立刻保存";
    [ObservableProperty] private string _versionText = "";

    public IReadOnlyList<string> SideOptions => ["red", "black", "random"];

    // 选中态用 Arc Button Variant 表达；Primary=选中，Secondary=未选中。
    public string LightVariant => ThemeMode == Services.ThemeService.Light ? "Primary" : "Secondary";
    public string DarkVariant => ThemeMode == Services.ThemeService.Dark ? "Primary" : "Secondary";
    public string SystemVariant => ThemeMode == Services.ThemeService.System ? "Primary" : "Secondary";
    public string RedVariant => PlayerSide == "red" ? "Primary" : "Secondary";
    public string BlackVariant => PlayerSide == "black" ? "Primary" : "Secondary";
    public string RandomVariant => PlayerSide == "random" ? "Primary" : "Secondary";
    public string AskVariant => CloseBehaviorText == "每次询问" ? "Primary" : "Secondary";
    public string ExitVariant => CloseBehaviorText == "直接退出" ? "Primary" : "Secondary";
    public string TrayVariant => CloseBehaviorText == "最小化到托盘" ? "Primary" : "Secondary";
    public string ThemeHelp => ThemeMode switch
    {
        Services.ThemeService.Dark => "现在用深色",
        Services.ThemeService.System => "跟着电脑的设置走",
        _ => "现在用浅色"
    };

    partial void OnThemeModeChanged(string value)
    {
        OnPropertyChanged(nameof(LightVariant));
        OnPropertyChanged(nameof(DarkVariant));
        OnPropertyChanged(nameof(SystemVariant));
        OnPropertyChanged(nameof(ThemeHelp));
    }

    partial void OnPlayerSideChanged(string value)
    {
        OnPropertyChanged(nameof(RedVariant));
        OnPropertyChanged(nameof(BlackVariant));
        OnPropertyChanged(nameof(RandomVariant));
    }

    partial void OnCloseBehaviorTextChanged(string value)
    {
        OnPropertyChanged(nameof(AskVariant));
        OnPropertyChanged(nameof(ExitVariant));
        OnPropertyChanged(nameof(TrayVariant));
    }

    public SettingsViewModel(MainViewModel main, SettingsRepository settings, ContentProvider content, Db db,
        SoundService sound, CloseBehaviorService closeBehavior)
    {
        _main = main;
        _settings = settings;
        _content = content;
        _db = db;
        _sound = sound;
        _closeBehavior = closeBehavior;
        try
        {
            _soundEnabled = settings.GetBool("sound_enabled", true);
            _autoDifficulty = settings.GetBool("auto_difficulty", true);
            _playerSide = settings.Get("player_side", "red");
            _closeBehaviorText = closeBehavior.CurrentLabel;
        }
        catch (Exception ex)
        {
            // 读库失败不能让设置页打不开：保留默认值，并给出可见说明。
            AppLog.Error(ex, "设置页读取失败");
            Status = _content.Get("db_error");
        }
        // 版本号从程序集读（csproj <Version>），不要在 UI 里写死，否则发版必忘改。
        var appVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        VersionText = $"版本 {appVersion} · 数据位置 {Db.DatabaseDirectory}";
        _themeMode = App.Theme?.Mode ?? Services.ThemeService.Light;
    }

    /// <summary>主题切换：立即生效并持久化，选中态随 ThemeMode 属性通知刷新。</summary>
    [RelayCommand]
    private void ChangeTheme(string mode)
    {
        App.Theme?.SetMode(mode);
        ThemeMode = App.Theme?.Mode ?? Services.ThemeService.Light;
        Status = $"主题：{ThemeHelp}";
        SaveHint = "已保存";
    }

    /// <summary>关闭窗口行为：ask / exit / tray。写库后立刻回显，下一次关窗就按新值走。</summary>
    [RelayCommand]
    private void ChangeCloseBehavior(string value)
    {
        var behavior = CloseBehaviorPolicy.Parse(value);
        Status = _closeBehavior.Set(behavior)
            ? $"关窗时：{CloseBehaviorPolicy.ToLabel(behavior)}"
            : "设置没存下来，请稍后再试";
        if (behavior == CloseBehavior.Ask || Status.StartsWith("关窗时"))
            CloseBehaviorText = _closeBehavior.CurrentLabel;
    }


    /// <summary>音效开关：写库的同时立刻改运行中的 SoundService，不用重启就生效。
    /// 复选框先改 SoundEnabled 再触发命令，所以这里读到的已是新状态。</summary>
    [RelayCommand]
    private void ToggleSound()
    {
        _settings.SetBool("sound_enabled", SoundEnabled);
        _sound.Enabled = SoundEnabled;
        Status = SoundEnabled ? "音效已打开" : "音效已关掉";
        // 打开时响一声，让用户当场确认开关确实生效。
        if (SoundEnabled) _sound.Play(SoundService.Cue.Move);
    }
    [RelayCommand] private void ToggleAutoDifficulty()
    {
        _settings.SetBool("auto_difficulty", AutoDifficulty);
        // 历史遗留的「首页手动选过难度」标记：自动难度打开时清掉，否则旧用户即使开了开关也永远不生效。
        if (AutoDifficulty) _settings.Set("difficulty_manual_override", "0");
        SaveHint = "已保存";
    }

    [RelayCommand] private void ChangeSide(string side)
    {
        if (side is not ("red" or "black" or "random")) return;
        _settings.Set("player_side", side);
        PlayerSide = side;
        Status = $"你执{side switch { "red" => "红", "black" => "黑", _ => "随机" }}方";
        SaveHint = "已保存";
    }

    [RelayCommand]
    private void ExportData()
    {
        try
        {
            var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"chess-backup-{DateTime.Now:yyyyMMdd-HHmm}.db");
            new BackupService(_db).Export(target);
            Status = "导出好了";
        }
        catch { Status = "没存下来，换个位置试试"; }
    }

    [RelayCommand] private void Back() => _main.ShowHome();
}
