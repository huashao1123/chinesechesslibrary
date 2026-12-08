using Microsoft.Data.Sqlite;

namespace ChineseChess.Storage;

/// <summary>settings 键值表仓储。</summary>
public sealed class SettingsRepository
{
    private readonly Db _db;

    public SettingsRepository(Db db) => _db = db;

    public string? Get(string key)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    public string Get(string key, string fallback) => Get(key) ?? fallback;

    public int GetInt(string key, int fallback) =>
        int.TryParse(Get(key), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public bool GetBool(string key, bool fallback) =>
        bool.TryParse(Get(key), out var value) ? value : fallback;

    public void Set(string key, string value)
    {
        using var connection = _db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    public void SetInt(string key, int value) =>
        Set(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public void SetBool(string key, bool value) =>
        Set(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
