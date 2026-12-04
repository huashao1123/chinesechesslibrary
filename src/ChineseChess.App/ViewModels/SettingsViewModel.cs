using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Services;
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

    [ObservableProperty] private int _restMinutes;
    [ObservableProperty] private bool _soundEnabled;
    [ObservableProperty] private bool _autoDifficulty;
    [ObservableProperty] private string _playerSide = "red";
    [ObservableProperty] private string _status = "";

    public IReadOnlyList<string> SideOptions => ["red", "black", "random"];

    public SettingsViewModel(MainViewModel main, SettingsRepository settings, ContentProvider content, Db db, SoundService sound)
    {
        _main = main;
        _settings = settings;
        _content = content;
        _db = db;
        _sound = sound;
        _restMinutes = settings.GetInt("rest_seconds", 600) / 60;
        _soundEnabled = settings.GetBool("sound_enabled", true);
        _autoDifficulty = settings.GetBool("auto_difficulty", true);
        _playerSide = settings.Get("player_side", "red");
    }

    [RelayCommand]
    private void ChangeRest(string minutes)
    {
        if (!int.TryParse(minutes, out var m) || m is < 1 or > 120)
        {
            Status = "休息时长要在 1–120 分钟之间";
            return;
        }
        _settings.SetInt("rest_seconds", m * 60);
        RestMinutes = m;
        Status = $"改成 {m} 分钟了";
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
    [RelayCommand] private void ToggleAutoDifficulty() => _settings.SetBool("auto_difficulty", AutoDifficulty);
    [RelayCommand] private void ChangeSide(string side) => _settings.Set("player_side", side);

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
