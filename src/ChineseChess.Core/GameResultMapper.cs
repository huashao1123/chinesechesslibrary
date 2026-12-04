namespace ChineseChess.Core;

/// <summary>
/// 把按颜色表达的 <see cref="GameResult"/> 映射到数据库按玩家视角的结果与原因字符串。
/// <para>games.result：0=进行中，1=玩家胜，2=玩家负，3=和。</para>
/// </summary>
public static class GameResultMapper
{
    public static int ToPlayerResult(GameResult result, Side playerSide)
    {
        return result switch
        {
            GameResult.RedWin => playerSide == Side.Red ? 1 : 2,
            GameResult.BlackWin => playerSide == Side.Black ? 1 : 2,
            GameResult.Draw => 3,
            _ => 0
        };
    }

    /// <summary>终局原因 → DDL end_reason 字符串。</summary>
    public static string ToEndReasonString(GameEndReason reason) => reason switch
    {
        GameEndReason.Checkmate => "checkmate",
        GameEndReason.Stalemate => "stalemate",
        GameEndReason.Resign => "resign",
        GameEndReason.DrawAgreed => "draw_agreed",
        GameEndReason.Repetition => "repetition",
        GameEndReason.SixtyMoves => "sixty_moves",
        GameEndReason.InsufficientMaterial => "insufficient_material",
        GameEndReason.LongCheck => "long_check",
        _ => "none"
    };

    /// <summary>
    /// DDL end_reason 字符串 → 终局原因。与 <see cref="ToEndReasonString"/> 严格对称。
    /// <para>兼容历史数据：早期版本曾把枚举名（如 "LongCheck"）直接写入数据库。</para>
    /// </summary>
    public static GameEndReason ParseEndReasonString(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return GameEndReason.None;
        // 先统一去掉下划线、转小写，同时匹配蛇形串与旧版枚举名。
        var flat = text.Replace("_", "").ToLowerInvariant();
        return flat switch
        {
            "checkmate" => GameEndReason.Checkmate,
            "stalemate" => GameEndReason.Stalemate,
            "resign" => GameEndReason.Resign,
            "drawagreed" => GameEndReason.DrawAgreed,
            "repetition" => GameEndReason.Repetition,
            "sixtymoves" => GameEndReason.SixtyMoves,
            "insufficientmaterial" => GameEndReason.InsufficientMaterial,
            "longcheck" => GameEndReason.LongCheck,
            "none" => GameEndReason.None,
            _ => GameEndReason.None
        };
    }
}
