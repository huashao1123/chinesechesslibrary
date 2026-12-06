using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using ChineseChess.Storage;
using TKCode.Arc;

namespace ChineseChess.App.Services;

/// <summary>
/// 主题服务：在 Arc 既有主题机制上扩展「浅色 / 深色 / 跟随系统」三态，
/// 并即时改变 Arc 强调色与 Avalonia RequestedThemeVariant。
/// <para>
/// 所有设计令牌由 Arc 的 ArcThemeManager 发布，这里只改状态、不自建资源字典；
/// 主题状态持久化到 SettingsRepository（键 theme_mode）。
/// </para>
/// </summary>
public sealed class ThemeService(SettingsRepository settings)
{
    public const string Light = "light";
    public const string Dark = "dark";
    public const string System = "system";

    private readonly SettingsRepository _settings = settings;

    /// <summary>当前选择：light / dark / system。</summary>
    public string Mode { get; private set; } = Normalize(settings.Get("theme_mode", Light));

    /// <summary>当前是否深色（system 跟随操作系统）。</summary>
    public bool IsDark => ArcThemeManager.Current?.IsDark ?? false;

    /// <summary>应用启动时调用；ArcTheme 由 UseArcControls() 创建于 AppBuilder。</summary>
    public void ApplyStartup()
    {
        Apply(Mode, persist: false);
    }

    /// <summary>切换主题并持久化。无效值回退为浅色。</summary>
    public bool SetMode(string? mode)
    {
        var value = Normalize(mode);
        if (value != Mode)
        {
            Mode = value;
            _settings.Set("theme_mode", value);
        }
        Apply(value, persist: false);
        return true;
    }

    private static string Normalize(string? value) => value switch
    {
        Dark => Dark,
        System => System,
        _ => Light
    };

    private void Apply(string mode, bool persist)
    {
        if (persist) _settings.Set("theme_mode", mode);

        var appearance = mode switch
        {
            Dark => ArcAppearance.Dark,
            System => ArcAppearance.System,
            _ => ArcAppearance.Light
        };

        // Arc 的 ArcTheme.Apply 在 1.3.2 存在（见 Foundation XML 文档 ArcThemeManager.Apply）。
        // 失败不能让应用起不来：保留既有主题即可。
        try
        {
            ArcTheme.Apply(t => t.Appearance(appearance));
        }
        catch
        {
            // 主题切换失败不影响棋局逻辑。
        }

        var variant = mode switch
        {
            Dark => ThemeVariant.Dark,
            System => ThemeVariant.Default,
            _ => ThemeVariant.Light
        };
        if (Application.Current is not null)
            Application.Current.RequestedThemeVariant = variant;
    }
}
