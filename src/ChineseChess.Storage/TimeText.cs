using System.Globalization;

namespace ChineseChess.Storage;

/// <summary>
/// SQLite 里以 "O" 格式保存的 UTC 时间文本的读取工具。
/// <para>
/// 不能直接 <c>DateTime.Parse</c>：带 "Z" 的文本会被默认解析成 <see cref="DateTimeKind.Local"/>
/// （数值换算成本地时间），再和 <see cref="DateTime.UtcNow"/> 相减就带上时区偏差。
/// RestGuard 曾因此每拍都误判「系统时间被回拨」，倒计时静止不动。
/// </para>
/// </summary>
internal static class TimeText
{
    /// <summary>读取 "O" 格式文本并保留原始 Kind（带 Z 的仍是 UTC）。</summary>
    public static DateTime ParseUtcRoundtrip(string text)
        => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
