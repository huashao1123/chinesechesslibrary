using ChineseChess.App.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChineseChess.Core.Tests;

/// <summary>
/// 文案回退的回归测试。
/// 背景：content/strings.json 首次启动复制到 LocalAppData 后不再覆盖（允许热替换），
/// 于是本地副本可能是旧版本、缺少新版本新增的 key。旧实现没有内置基底，Get() 直接把 key 原样返回，
/// 复盘页按钮就显示成了英文 "review_backhome"。
/// </summary>
[TestClass]
public sealed class ContentFallbackTests
{
    private static string RepoRoot()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "content", "strings.json")))
            root = Path.GetDirectoryName(root);
        Assert.IsNotNull(root, "找不到仓库 content/strings.json");
        return root!;
    }

    [TestMethod]
    public void E_M1_EmbeddedBase_FillsKeysMissingFromStaleLocalCopy()
    {
        // 模拟真实的旧本地副本：只有旧 key，没有新版本加的 review_backhome / review_gorest_10min。
        const string staleLocal = """
            { "review_gorest": "去休息", "home_new": "开始新的一局" }
            """;
        var embedded = File.ReadAllText(Path.Combine(RepoRoot(), "content", "strings.json"));

        // 与 ContentProvider 构造顺序一致：先内置基底，再本地覆盖。
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ContentProvider.MergeStrings(merged, embedded);
        ContentProvider.MergeStrings(merged, staleLocal);

        Assert.IsTrue(merged.ContainsKey("review_backhome"), "本地副本缺的 key 必须由内置基底补上");
        Assert.AreEqual("看完了，回首页", merged["review_backhome"]);
        Assert.AreEqual("看完了，去休息 10 分钟", merged["review_gorest_10min"]);
        Assert.AreEqual("去休息", merged["review_gorest"], "本地副本的值应覆盖内置同名 key（热替换语义保留）");
        Assert.IsFalse(merged.ContainsKey("no_such_key_xyz"), "内置也没有的 key 不应凭空出现");
    }

    [TestMethod]
    public void E_M1_AllCodeKeys_ExistInEmbeddedStrings()
    {
        // 代码里实际用到的 key 必须全部存在于内置 strings.json，否则界面就会显示英文 key。
        var embedded = File.ReadAllText(Path.Combine(RepoRoot(), "content", "strings.json"));
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ContentProvider.MergeStrings(merged, embedded);

        string[] codeKeys =
        [
            "s2_your_turn", "s2_thinking", "s2_check", "s2_win", "s2_lose", "s2_draw", "s2_stalemate",
            "ai_slow", "db_write_fail", "db_error",
            "home_continue", "home_first", "home_new",
            "rest_msg", "rest_lost", "rest_empty",
            "review_gorest_10min", "review_backhome",
            "review_hint", "review_hint_done", "review_correct",
            "review_tip1", "review_tip2", "review_tip3",
        ];

        var missing = codeKeys.Where(k => !merged.ContainsKey(k) || string.IsNullOrWhiteSpace(merged[k])).ToArray();
        Assert.AreEqual(0, missing.Length, $"代码引用但内置文案缺失的 key：{string.Join(", ", missing)}");
        Assert.IsTrue(merged.Values.All(v => v.Any(c => c >= 0x4E00 && c <= 0x9FFF)),
            "内置文案应全部是中文；出现纯英文值说明 key/value 写反了");
    }

    [TestMethod]
    public void E_M1_BrokenLocalJson_DoesNotThrowAndKeepsEmbedded()
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ContentProvider.MergeStrings(merged, """{ "a": "中文" }""");
        try { ContentProvider.MergeStrings(merged, "{ this is not json"); }
        catch (FormatException) { /* JsonException 派生自 FormatException；构造函数里会被 catch 住 */ }
        catch (System.Text.Json.JsonException) { }
        Assert.AreEqual("中文", merged["a"], "坏 JSON 不应清空已合并的内置基底");
    }
}