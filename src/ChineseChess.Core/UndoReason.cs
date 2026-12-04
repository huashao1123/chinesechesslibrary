namespace ChineseChess.Core;

/// <summary>悔棋归因（零惩罚，但必须选）。</summary>
public enum UndoReason
{
    None = 0,
    Oversight = 1,   // 我看漏了
    Miscalc = 2,     // 我算错了
    Misclick = 3     // 点错了
}

/// <summary>悔棋原因 ↔ 数据库字符串。</summary>
public static class UndoReasons
{
    public static string ToString(UndoReason reason) => reason switch
    {
        UndoReason.Oversight => "oversight",
        UndoReason.Miscalc => "miscalc",
        UndoReason.Misclick => "misclick",
        _ => "none"
    };

    public static UndoReason Parse(string text) => text switch
    {
        "oversight" => UndoReason.Oversight,
        "miscalc" => UndoReason.Miscalc,
        "misclick" => UndoReason.Misclick,
        _ => UndoReason.None
    };
}
