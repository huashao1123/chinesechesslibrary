using ChineseChess.Core;
using ChineseChess.Storage;

namespace ChineseChess.App.Services;

/// <summary>
/// 关闭行为的持久化服务。每次关闭窗口都重新读库，
/// 因此设置页的修改和弹窗里「记住我的选择」都会立即生效，不需要重启。
/// </summary>
public sealed class CloseBehaviorService(SettingsRepository settings)
{
    private readonly SettingsRepository _settings = settings;

    /// <summary>读取当前行为。DB 不可用时安全回退「每次询问」。</summary>
    public CloseBehavior Get()
    {
        try { return CloseBehaviorPolicy.Parse(_settings.Get(CloseBehaviorPolicy.Key, "ask")); }
        catch { return CloseBehavior.Ask; }
    }

    /// <summary>持久化新行为。写库失败时返回 false，由调用方给出提示。</summary>
    public bool Set(CloseBehavior behavior)
    {
        try
        {
            _settings.Set(CloseBehaviorPolicy.Key, CloseBehaviorPolicy.ToText(behavior));
            return true;
        }
        catch { return false; }
    }

    /// <summary>当前行为的中文标签，供设置页显示。</summary>
    public string CurrentLabel => CloseBehaviorPolicy.ToLabel(Get());
}
