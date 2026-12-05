namespace ChineseChess.Core;

/// <summary>点击窗口关闭按钮时的行为。</summary>
public enum CloseBehavior
{
    /// <summary>每次都弹窗询问。</summary>
    Ask,
    /// <summary>直接退出应用。</summary>
    Exit,
    /// <summary>隐藏到系统托盘，应用继续运行（休息锁照常计时）。</summary>
    Tray
}

/// <summary>关闭行为的文本约定与解析：设置里只存小写文本，未知值一律回退到「每次询问」。</summary>
public static class CloseBehaviorPolicy
{
    public const string Key = "close_behavior";

    /// <summary>解析设置值。null / 空 / 未知 / 不同大小写都安全回退到 <see cref="CloseBehavior.Ask"/>。</summary>
    public static CloseBehavior Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "exit" => CloseBehavior.Exit,
        "tray" => CloseBehavior.Tray,
        "ask" => CloseBehavior.Ask,
        _ => CloseBehavior.Ask
    };

    /// <summary>按行为取设置文本。Ask 不写入也可以（它是默认值），这里仍给出规范文本。</summary>
    public static string ToText(CloseBehavior behavior) => behavior switch
    {
        CloseBehavior.Exit => "exit",
        CloseBehavior.Tray => "tray",
        _ => "ask"
    };

    /// <summary>设置页显示用的中文文案。</summary>
    public static string ToLabel(CloseBehavior behavior) => behavior switch
    {
        CloseBehavior.Exit => "直接退出",
        CloseBehavior.Tray => "最小化到托盘",
        _ => "每次询问"
    };
}
