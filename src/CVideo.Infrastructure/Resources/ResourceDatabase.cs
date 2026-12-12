using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Resources;

/// <summary>一个资源站点(苹果 CMS v10 JSON 接口地址)。</summary>
public sealed record ResourceSource(string Id, string Name, string ApiUrl, long AddedAt);

/// <summary>稍后看书签:站点 + 站内条目摘要。</summary>
public sealed record ResourceBookmark(
    string SourceId, string SourceName, int VodId, string Name, string? Pic, string? Remarks, long AddedAt);

/// <summary>
/// 网络资源库(每图库一套 Resources.db):站点源与稍后看书签;
/// 海报墙数据不落库,直连站点接口拉取。
/// </summary>
public sealed class ResourceDatabase
{
    private readonly string _dbPath;

    public ResourceDatabase(string dbPath)
    {
        _dbPath = dbPath;
        var dir = Path.GetDirectoryName(_dbPath);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        Initialize();
    }

    public IReadOnlyList<ResourceSource> GetSources()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, api_url, added_at FROM sources ORDER BY added_at DESC";
        using var reader = command.ExecuteReader();
        var list = new List<ResourceSource>();
        while (reader.Read())
        {
            list.Add(new ResourceSource(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
        }

        return list;
    }

    /// <summary>新增站点;同地址(忽略首尾空白与末尾斜杠)已存在时返回已有 id,不重复入库。</summary>
    public string AddSource(string name, string apiUrl)
    {
        var url = apiUrl.Trim();
        using var connection = Open();
        if (FindByUrl(connection, url) is { } existing)
        {
            return existing;
        }

        using var command = connection.CreateCommand();
        var id = Guid.NewGuid().ToString("N");
        command.CommandText =
            "INSERT INTO sources (id, name, api_url, added_at) VALUES ($id, $name, $url, $at)";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>同地址站点是否已存在(与 <see cref="AddSource"/> 同一套归一规则)。</summary>
    public bool HasSource(string apiUrl)
    {
        using var connection = Open();
        return FindByUrl(connection, apiUrl.Trim()) is not null;
    }

    private static string? FindByUrl(SqliteConnection connection, string apiUrl)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id FROM sources WHERE trim(api_url) <> '' " +
            "AND rtrim(trim(api_url), '/') = rtrim(trim($url), '/') COLLATE NOCASE LIMIT 1";
        command.Parameters.AddWithValue("$url", apiUrl);
        return command.ExecuteScalar() as string;
    }

    public void DeleteSource(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM sources WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>稍后看:同站点同条目去重,最多 200 条。</summary>
    public void AddBookmark(string sourceId, string sourceName, int vodId,
        string name, string? pic, string? remarks)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO bookmarks (source_id, source_name, vod_id, name, pic, remarks, added_at)
            VALUES ($sid, $sname, $vid, $name, $pic, $remarks, $at)
            ON CONFLICT(source_id, vod_id) DO UPDATE SET added_at = $at
            """;
        command.Parameters.AddWithValue("$sid", sourceId);
        command.Parameters.AddWithValue("$sname", sourceName);
        command.Parameters.AddWithValue("$vid", vodId.ToString());
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$pic", (object?)pic ?? DBNull.Value);
        command.Parameters.AddWithValue("$remarks", (object?)remarks ?? DBNull.Value);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
        TrimBookmarks(connection);
    }

    public IReadOnlyList<ResourceBookmark> GetBookmarks(int limit = 100)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT source_id, source_name, vod_id, name, pic, remarks, added_at "
            + "FROM bookmarks ORDER BY added_at DESC LIMIT $n";
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var list = new List<ResourceBookmark>();
        while (reader.Read())
        {
            list.Add(new ResourceBookmark(
                reader.GetString(0), reader.GetString(1),
                reader.GetInt32(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt64(6)));
        }

        return list;
    }

    public bool IsBookmarked(string sourceId, int vodId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM bookmarks WHERE source_id = $sid AND vod_id = $vid";
        command.Parameters.AddWithValue("$sid", sourceId);
        command.Parameters.AddWithValue("$vid", vodId.ToString());
        return (long)(command.ExecuteScalar() ?? 0L) > 0;
    }

    /// <summary>移除稍后看书签;返回是否真删了一行。</summary>
    public bool RemoveBookmark(string sourceId, int vodId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM bookmarks WHERE source_id = $sid AND vod_id = $vid";
        command.Parameters.AddWithValue("$sid", sourceId);
        command.Parameters.AddWithValue("$vid", vodId.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    private static void TrimBookmarks(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM bookmarks WHERE rowid IN "
            + "(SELECT rowid FROM bookmarks ORDER BY added_at DESC LIMIT -1 OFFSET 200)";
        command.ExecuteNonQuery();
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

    private void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS sources (
                id       TEXT PRIMARY KEY NOT NULL,
                name     TEXT NOT NULL,
                api_url  TEXT NOT NULL,
                added_at INTEGER NOT NULL
            );
            """;
        command.ExecuteNonQuery();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS bookmarks (
                source_id   TEXT NOT NULL,
                source_name TEXT NOT NULL,
                vod_id      TEXT NOT NULL,
                name        TEXT NOT NULL,
                pic         TEXT,
                remarks     TEXT,
                added_at    INTEGER NOT NULL,
                PRIMARY KEY (source_id, vod_id)
            );
            """;
        command.ExecuteNonQuery();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS follows (
                name     TEXT PRIMARY KEY NOT NULL,
                added_at INTEGER NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>关注/取关演员(按名字;CMS 站内 wd 搜索可命中其作品)。</summary>
    public void SetFollow(string name, bool follow)
    {
        using var connection = Open();
        if (follow)
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO follows (name, added_at) VALUES ($n, $at)
                ON CONFLICT(name) DO UPDATE SET added_at = $at
                """;
            command.Parameters.AddWithValue("$n", name);
            command.Parameters.AddWithValue("$at", DateTimeOffset.Now.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }
        else
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM follows WHERE name = $n";
            command.Parameters.AddWithValue("$n", name);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>全部关注的演员(按关注时间倒序)。</summary>
    public IReadOnlyList<(string Name, long AddedAtMs)> GetFollows()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, added_at FROM follows ORDER BY added_at DESC";
        using var reader = command.ExecuteReader();
        var list = new List<(string, long)>();
        while (reader.Read())
        {
            list.Add((reader.GetString(0), reader.GetInt64(1)));
        }

        return list;
    }

    public bool IsFollowed(string name)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM follows WHERE name = $n";
        command.Parameters.AddWithValue("$n", name);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
