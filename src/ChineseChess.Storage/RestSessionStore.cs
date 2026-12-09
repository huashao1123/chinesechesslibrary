using ChineseChess.Core;

namespace ChineseChess.Storage;

/// <summary>
/// 「一次连续使用」累计状态的持久化实现，复用 settings 表（不新增表、不改 schema）。
/// 时间统一按 UTC "O" 格式存，读取用 <see cref="TimeText"/> 保留 Kind。
/// </summary>
public sealed class RestSessionStore : IRestSessionStore
{
    private const string GamesKey = "rest_session_games";
    private const string SecondsKey = "rest_session_seconds";
    private const string LastUtcKey = "rest_session_last_utc";
    private const string DateKey = "rest_session_date";

    private readonly SettingsRepository _settings;

    public RestSessionStore(SettingsRepository settings) => _settings = settings;

    public RestSessionState Load()
    {
        var games = _settings.GetInt(GamesKey, 0);
        var seconds = _settings.GetInt(SecondsKey, 0);

        DateTime? last = null;
        var lastText = _settings.Get(LastUtcKey);
        if (!string.IsNullOrWhiteSpace(lastText))
        {
            try { last = TimeText.ParseUtcRoundtrip(lastText); }
            catch (FormatException) { last = null; }
        }

        DateTime? date = null;
        var dateText = _settings.Get(DateKey);
        if (!string.IsNullOrWhiteSpace(dateText)
            && DateTime.TryParseExact(dateText, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
        {
            date = parsed;
        }

        return new RestSessionState(games, seconds, last, date);
    }

    public void Save(RestSessionState state)
    {
        _settings.SetInt(GamesKey, state.Games);
        _settings.SetInt(SecondsKey, state.Seconds);
        _settings.Set(LastUtcKey, (state.LastActivityUtc ?? DateTime.UtcNow).ToString("O"));
        _settings.Set(DateKey, (state.SessionDate ?? DateTime.Now).ToString("yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture));
    }
}
