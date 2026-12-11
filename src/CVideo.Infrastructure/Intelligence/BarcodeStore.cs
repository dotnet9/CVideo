using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// 码库:派生缓存库(DerivedCache.db)的 barcode 表,可随时重建;
/// 记每图识别出的码内容(与 OCR 文本库同款口径,避免重复跑)。
/// </summary>
public sealed class BarcodeStore
{
    private readonly string _dbPath;

    public BarcodeStore(string derivedCacheDbPath) => _dbPath = derivedCacheDbPath;

    /// <summary>记录识别结果(覆盖写)。</summary>
    public void Save(string assetId, string text, string format)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO barcode (asset_id, text, format, done_at)
            VALUES ($id, $text, $format, $at)
            ON CONFLICT(asset_id) DO UPDATE SET
                text = $text, format = $format, done_at = $at
            """;
        command.Parameters.AddWithValue("$id", assetId);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$format", format);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
    }

    /// <summary>已识别过的资产 ID 集(避免重复跑)。</summary>
    public HashSet<string> DoneIds()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT asset_id FROM barcode";
        using var reader = command.ExecuteReader();
        var set = new HashSet<string>();
        while (reader.Read())
        {
            set.Add(reader.GetString(0));
        }

        return set;
    }

    public int CountAll()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM barcode";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static void EnsureSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS barcode (
                asset_id TEXT PRIMARY KEY NOT NULL,
                text     TEXT NOT NULL,
                format   TEXT NOT NULL,
                done_at  REAL NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }
}
