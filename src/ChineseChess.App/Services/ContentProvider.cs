using System.Text.Json;
using ChineseChess.Storage;

namespace ChineseChess.App.Services;

/// <summary>
/// 内容文件读取。两类内容语义不同，不要混为一谈：
/// <list type="bullet">
/// <item><b>可热替换</b>：<c>content/strings.json</c>、<c>content/templates.json</c>。首次启动复制到 LocalAppData，
/// 之后以本地副本为准，可以直接改文件换文案/模板（坏 JSON 会被忽略并回退到内置 key）。</item>
/// <item><b>随包只读</b>：<c>puzzles/builtin.json</c>。题库的正确性经过校验器验证，
/// 每次启动都与包内版本逐字节比对，不一致就覆盖本地副本——本地改动不会保留，不要手改。</item>
/// </list>
/// </summary>
public sealed class ContentProvider
{
    private readonly Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JsonElement> _templates = new(StringComparer.OrdinalIgnoreCase);

    public ContentProvider()
    {
        // 1) 先把内置内容读进内存作为基底。本地副本只在缺失时写入、之后不再覆盖（允许热替换），
        //    所以本地文件可能是旧版本、缺少新版本新增的 key；没有内置基底就会把这些 key 原样显示成英文。
        TryLoadEmbedded("content/strings.json", LoadStrings);
        TryLoadEmbedded("content/templates.json", LoadTemplates);

        // 2) 可热替换：只在本地缺失时写入一份，之后不再覆盖。
        CopyIfMissing("content/strings.json");
        CopyIfMissing("content/templates.json");
        // 随包只读：题库必须跟包内容一致，否则旧题库一旦落地就会长期污染闯关数据。
        CopyIfChanged("puzzles/builtin.json");

        // 3) 本地副本覆盖内置同名 key：用户改过的文案优先，本地没有的 key 用内置兜底。
        //    坏 JSON 不能让应用启动失败，失败时只剩内置基底。
        var stringsPath = Path.Combine(Db.DatabaseDirectory, "content", "strings.json");
        if (File.Exists(stringsPath))
        {
            try { LoadStrings(File.ReadAllText(stringsPath)); }
            catch (Exception) { /* 文件坏掉时保留内置基底 */ }
        }

        var templatesPath = Path.Combine(Db.DatabaseDirectory, "content", "templates.json");
        if (File.Exists(templatesPath))
        {
            try { LoadTemplates(File.ReadAllText(templatesPath)); }
            catch (Exception) { /* 文件坏掉时保留内置基底 */ }
        }
    }

    /// <summary>
    /// 取文案。内置基底保证所有 key 都有值；只有代码写了 strings.json 里根本不存在的 key 才会回退显示 key 本身
    /// （那是编码错误，应该直接暴露出来而不是显示成空白）。
    /// </summary>
    public string Get(string key) => _strings.TryGetValue(key, out var value) ? value : key;

    public IReadOnlyDictionary<string, JsonElement> Templates => _templates;

    /// <summary>读取包内资源并交给 loader；资源缺失或解析失败时静默，让本地副本 / key 回退接管。</summary>
    private static void TryLoadEmbedded(string assetName, Action<string> load)
    {
        try
        {
            using var source = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://ChineseChess.App/{assetName}"));
            using var reader = new StreamReader(source);
            load(reader.ReadToEnd());
        }
        catch { /* 内置资源缺失时由本地副本兜底 */ }
    }

    private static void CopyIfMissing(string assetName)
    {
        var target = Path.Combine(Db.DatabaseDirectory, assetName.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(target)) return;
        WriteAsset(target, assetName);
    }

    /// <summary>
    /// 随包内容与本地副本字节不同时覆盖。用于题库这类正确性敏感内容：
    /// 不能因为用户机器上存在旧文件，就让旧局面永久生效。
    /// </summary>
    private static void CopyIfChanged(string assetName)
    {
        var target = Path.Combine(Db.DatabaseDirectory, assetName.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            using var source = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://ChineseChess.App/{assetName}"));
            using var sourceBuffer = new MemoryStream();
            source.CopyTo(sourceBuffer);
            var sourceBytes = sourceBuffer.ToArray();

            if (File.Exists(target))
            {
                var targetBytes = File.ReadAllBytes(target);
                if (sourceBytes.AsSpan().SequenceEqual(targetBytes)) return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".tmp";
            File.WriteAllBytes(temp, sourceBytes);
            File.Move(temp, target, overwrite: true);
        }
        catch { /* 资源缺失或目录不可写时忽略，后续导入会走空题库/回退路径 */ }
    }

    private static void WriteAsset(string target, string assetName)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://ChineseChess.App/{assetName}"));
            using var dest = File.Create(target);
            source.CopyTo(dest);
        }
        catch { /* 资源缺失时忽略，界面回退 key */ }
    }

    private void LoadStrings(string json) => MergeStrings(_strings, json);

    private void LoadTemplates(string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var prop in doc.RootElement.EnumerateObject())
            _templates[prop.Name] = prop.Value.Clone();
    }

    /// <summary>
    /// 把一段 strings JSON 合并进目标字典：同 key 覆盖，不同 key 保留。
    /// 内置基底先合并、本地副本后合并，于是「本地改过的优先、本地没有的用内置兜底」。
    /// 单独抽成静态方法是为了能用单测守住合并语义（回归：本地旧副本缺 key 时界面显示英文 key）。
    /// </summary>
    internal static void MergeStrings(Dictionary<string, string> target, string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                target[prop.Name] = prop.Value.GetString()!;
        }
    }
}
