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
        // 可热替换：只在本地缺失时写入一份，之后不再覆盖。
        CopyIfMissing("content/strings.json");
        CopyIfMissing("content/templates.json");
        // 随包只读：题库必须跟包内容一致，否则旧题库一旦落地就会长期污染闯关数据。
        CopyIfChanged("puzzles/builtin.json");

        // 可热替换的文件可能被改坏；坏 JSON 不能让应用启动失败，失败时回退到内置的 key / 空模板。
        var stringsPath = Path.Combine(Db.DatabaseDirectory, "content", "strings.json");
        if (File.Exists(stringsPath))
        {
            try { LoadStrings(File.ReadAllText(stringsPath)); }
            catch (Exception) { /* 文件坏掉时保留内置回退 */ }
        }

        var templatesPath = Path.Combine(Db.DatabaseDirectory, "content", "templates.json");
        if (File.Exists(templatesPath))
        {
            try { LoadTemplates(File.ReadAllText(templatesPath)); }
            catch (Exception) { /* 文件坏掉时保留内置回退 */ }
        }
    }

    /// <summary>取文案，缺失时回退 key 本身（保证界面不空）。</summary>
    public string Get(string key) => _strings.TryGetValue(key, out var value) ? value : key;

    public IReadOnlyDictionary<string, JsonElement> Templates => _templates;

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

    private void LoadStrings(string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                _strings[prop.Name] = prop.Value.GetString()!;
        }
    }

    private void LoadTemplates(string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var prop in doc.RootElement.EnumerateObject())
            _templates[prop.Name] = prop.Value.Clone();
    }
}
