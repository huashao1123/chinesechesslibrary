using ChineseChess.App.Services;
using ChineseChess.Core;
using ChineseChess.Storage;
using Microsoft.Data.Sqlite;

namespace ChineseChess.Core.Tests;

/// <summary>关闭行为策略与持久化回归：默认必须是「每次询问」，未知值安全回退。</summary>
[TestClass]
public sealed class CloseBehaviorTests
{
    [TestMethod]
    [DataRow(null, CloseBehavior.Ask)]
    [DataRow("", CloseBehavior.Ask)]
    [DataRow("   ", CloseBehavior.Ask)]
    [DataRow("ask", CloseBehavior.Ask)]
    [DataRow("ASK", CloseBehavior.Ask)]
    [DataRow(" exit ", CloseBehavior.Exit)]
    [DataRow("EXIT", CloseBehavior.Exit)]
    [DataRow("Tray", CloseBehavior.Tray)]
    [DataRow("minimize", CloseBehavior.Ask)]
    [DataRow("乱七八糟", CloseBehavior.Ask)]
    public void Parse_FallsBackToAsk(string? text, CloseBehavior expected)
        => Assert.AreEqual(expected, CloseBehaviorPolicy.Parse(text));

    [TestMethod]
    [DataRow(CloseBehavior.Ask, "ask", "每次询问")]
    [DataRow(CloseBehavior.Exit, "exit", "直接退出")]
    [DataRow(CloseBehavior.Tray, "tray", "最小化到托盘")]
    public void RoundTripTextAndLabel(CloseBehavior behavior, string text, string label)
    {
        Assert.AreEqual(text, CloseBehaviorPolicy.ToText(behavior));
        Assert.AreEqual(label, CloseBehaviorPolicy.ToLabel(behavior));
        Assert.AreEqual(behavior, CloseBehaviorPolicy.Parse(CloseBehaviorPolicy.ToText(behavior)));
    }

    [TestMethod]
    public void CloseBehaviorService_DefaultsToAsk()
    {
        using var scope = new TempDbScope();
        var service = new CloseBehaviorService(new SettingsRepository(scope.Db));
        Assert.AreEqual(CloseBehavior.Ask, service.Get());
        Assert.AreEqual("每次询问", service.CurrentLabel);
    }

    [TestMethod]
    public void CloseBehaviorService_RemembersChoiceAcrossInstances()
    {
        using var scope = new TempDbScope();
        var settings = new SettingsRepository(scope.Db);
        var first = new CloseBehaviorService(settings);

        Assert.IsTrue(first.Set(CloseBehavior.Tray));
        Assert.AreEqual(CloseBehavior.Tray, first.Get());

        // 弹窗每次关窗都重新读库，这里用新实例模拟重启后的读取。
        var second = new CloseBehaviorService(new SettingsRepository(scope.Db));
        Assert.AreEqual(CloseBehavior.Tray, second.Get(), "记住的选择必须跨实例 / 重启保留");

        Assert.IsTrue(second.Set(CloseBehavior.Exit));
        Assert.AreEqual(CloseBehavior.Exit, first.Get());
        Assert.IsTrue(second.Set(CloseBehavior.Ask));
        Assert.AreEqual(CloseBehavior.Ask, first.Get(), "设置页改回「每次询问」后应恢复弹窗");
        Assert.AreEqual("ask", settings.Get(CloseBehaviorPolicy.Key));
    }

    private sealed class TempDbScope : IDisposable
    {
        public Db Db { get; }
        private readonly string _path;

        public TempDbScope()
        {
            _path = Path.Combine(Path.GetTempPath(), $"cc-close-{Guid.NewGuid():N}.db");
            Db = new Db(_path);
            Migrations.Migrate(Db);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var p = _path + suffix;
                if (File.Exists(p)) File.Delete(p);
            }
        }
    }
}
