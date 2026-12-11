using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>一张图的 OCR 结果。</summary>
public sealed record OcrTextResult(string AssetId, string Text, int LineCount, long DoneAt);

/// <summary>
/// OCR 文本库:放派生缓存库(DerivedCache.db)的 ocr_text 表,可随时重建;
/// 识别文本另行并入关键词列进入搜索,这里存原文与完成标记(避免重复跑)。
/// </summary>
public sealed class OcrTextStore
{
    private readonly string _dbPath;

    public OcrTextStore(string derivedCacheDbPath) => _dbPath = derivedCacheDbPath;

    /// <summary>记录一条识别结果(覆盖写)。</summary>
    public void Save(string assetId, string text, int lineCount)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO ocr_text (asset_id, text, line_count, done_at)
            VALUES ($id, $text, $lines, $at)
            ON CONFLICT(asset_id) DO UPDATE SET
                text = $text, line_count = $lines, done_at = $at
            """;
        command.Parameters.AddWithValue("$id", assetId);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$lines", lineCount);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
    }

    /// <summary>已识别过的资产 ID 集(避免重复跑)。</summary>
    public HashSet<string> DoneIds()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT asset_id FROM ocr_text";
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
        command.CommandText = "SELECT COUNT(*) FROM ocr_text";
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
            CREATE TABLE IF NOT EXISTS ocr_text (
                asset_id   TEXT PRIMARY KEY NOT NULL,
                text       TEXT NOT NULL,
                line_count INTEGER NOT NULL,
                done_at    REAL NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }
}
