using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.NetworkCinema;

/// <summary>一个聚合条目的单源引用:同一部片可能同时挂在多个站点上。</summary>
public sealed record NCSource(string SourceId, string SourceName, int VodId, int EpisodeCount);

/// <summary>一个聚合条目:同名影片跨源归并为一行,详情与播放地址懒补全。</summary>
public sealed record NCItem(
    string Slug,
    string Title,
    string TitleNorm,
    int? Year,
    string Category,
    string? Poster,
    string? Remarks,
    long UpdatedAtMs,
    IReadOnlyList<NCSource> Sources,
    string? Overview = null,
    double? Rating = null,
    string? Genres = null,
    string? Actors = null,
    string? Director = null,
    string? Area = null,
    string? PlayJson = null,
    string? TmdbJson = null)
{
    public bool IsSeries => Category == "电视剧";

    /// <summary>全部源的集数最大值(海报墙角标)。</summary>
    public int MaxEpisodes => Sources.Count == 0 ? 0 : Sources.Max(s => s.EpisodeCount);

    /// <summary>来源名去重列表(「N 源」角标的展开)。</summary>
    public string SourceNames => string.Join("/", Sources.Select(s => s.SourceName).Distinct());
}

/// <summary>
/// 网络影院库:CMS 影视源聚合条目(按归一化标题+年份归并)、
/// 各源播放地址缓存、关注与更新时间。条目只在抓到新数据时刷新。
/// </summary>
public sealed class NetworkCinemaDatabase
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private readonly string _dbPath;

    public NetworkCinemaDatabase(string dbPath) => _dbPath = dbPath;

    /// <summary>建表幂等。</summary>
    public void Initialize()
    {
        using var connection = Open(_dbPath);
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS nc_items (
                slug        TEXT PRIMARY KEY NOT NULL,
                title       TEXT NOT NULL,
                title_norm  TEXT NOT NULL,
                year        INTEGER,
                category    TEXT NOT NULL,
                poster      TEXT,
                remarks     TEXT,
                updated_at  INTEGER NOT NULL,
                sources_json TEXT NOT NULL,
                overview    TEXT,
                rating      REAL,
                genres      TEXT,
                actors      TEXT,
                director    TEXT,
                area        TEXT,
                play_json   TEXT,
                tmdb_json   TEXT
            );
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS idx_nc_updated ON nc_items(updated_at);");
        Execute(connection, "CREATE INDEX IF NOT EXISTS idx_nc_norm ON nc_items(title_norm);");
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS nc_follows (
                title_norm TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                added_at   INTEGER NOT NULL
            );
            """);
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS nc_web_sources (
                id         TEXT PRIMARY KEY NOT NULL,
                kind       TEXT NOT NULL,
                name       TEXT NOT NULL,
                base_url   TEXT NOT NULL,
                user_agent TEXT NOT NULL,
                referer    TEXT NOT NULL,
                added_at   INTEGER NOT NULL
            );
            """);
    }

    /// <summary>一条网页影视源(清单导入的 fofo/ikanpp/iyf)。</summary>
    public sealed record WebSource(string Id, string Kind, string Name, string BaseUrl, string UserAgent, string Referer, long AddedAt);

    /// <summary>新增网页源;同地址(忽略大小写)已存在时返回已有 id。</summary>
    public string AddWebSource(string kind, string name, string baseUrl, string userAgent, string referer)
    {
        using var connection = Open(_dbPath);
        var existing = ReadRows(connection,
            "SELECT id FROM nc_web_sources WHERE base_url = @base COLLATE NOCASE LIMIT 1",
            ("@base", baseUrl));
        if (existing.Count > 0)
        {
            return (string)existing[0][0]!;
        }

        var id = Guid.NewGuid().ToString("N");
        Execute(connection,
            "INSERT INTO nc_web_sources(id, kind, name, base_url, user_agent, referer, added_at) " +
            "VALUES (@id, @kind, @name, @base, @ua, @referer, @now)",
            ("@id", id), ("@kind", kind), ("@name", name), ("@base", baseUrl),
            ("@ua", userAgent), ("@referer", referer), ("@now", DateTimeOffset.Now.ToUnixTimeMilliseconds()));
        return id;
    }

    /// <summary>全部网页源,按导入时间倒序。</summary>
    public IReadOnlyList<WebSource> GetWebSources()
    {
        using var connection = Open(_dbPath);
        return ReadRows(connection,
                "SELECT id, kind, name, base_url, user_agent, referer, added_at " +
                "FROM nc_web_sources ORDER BY added_at DESC")
            .Select(row => new WebSource(
                (string)row[0]!, (string)row[1]!, (string)row[2]!,
                (string)row[3]!, (string)row[4]!, (string)row[5]!, (long)row[6]!))
            .ToList();
    }

    /// <summary>删除网页源。</summary>
    public void DeleteWebSource(string id) =>
        Execute(Open(_dbPath), "DELETE FROM nc_web_sources WHERE id = @id", ("@id", id));

    /// <summary>
    /// 摘要批量入库:按(归一化标题+年份)找已有行则合并来源数组,否则新插;
    /// 同源同 vodId 只刷 updated_at。返回(新增数,合并数)。
    /// </summary>
    public (int Inserted, int Merged) UpsertSummaries(
        string sourceId, string sourceName, string category,
        IReadOnlyList<(int VodId, string Name, string? Pic, string? Remarks, int? Year)> summaries,
        long nowMs)
    {
        using var connection = Open(_dbPath);
        using var transaction = connection.BeginTransaction();
        var inserted = 0;
        var merged = 0;

        foreach (var (vodId, name, pic, remarks, year) in summaries)
        {
            var norm = NormalizeTitle(name);
            if (norm.Length == 0)
            {
                continue;
            }

            var slug = $"{norm}|{year?.ToString() ?? ""}";
            var existing = FindSlug(connection, transaction, slug);
            if (existing is null)
            {
                var sources = JsonSerializer.Serialize(
                    new List<NCSource> { new(sourceId, sourceName, vodId, ParseEpisodeCount(remarks)) }, Options);
                ExecuteTx(connection, transaction,
                    """
                    INSERT INTO nc_items (slug, title, title_norm, year, category, poster, remarks, updated_at, sources_json)
                    VALUES ($slug, $title, $norm, $year, $category, $poster, $remarks, $now, $sources)
                    """,
                    ("$slug", slug), ("$title", name), ("$norm", norm),
                    ("$year", year ?? (object)DBNull.Value), ("$category", category),
                    ("$poster", pic ?? (object)DBNull.Value),
                    ("$remarks", remarks ?? (object)DBNull.Value),
                    ("$now", nowMs), ("$sources", sources));
                inserted++;
            }
            else
            {
                var sources = JsonSerializer.Deserialize<List<NCSource>>(existing.Value.sourcesJson, Options) ?? [];
                if (sources.RemoveAll(s => s.SourceId == sourceId) > 0 || sources.Count > 0)
                {
                    // 换了 vodId 或已有同源引用:统一替换为最新引用。
                    sources.RemoveAll(s => s.SourceId == sourceId);
                }

                sources.Add(new NCSource(sourceId, sourceName, vodId, ParseEpisodeCount(remarks)));
                ExecuteTx(connection, transaction,
                    """
                    UPDATE nc_items SET updated_at = $now, sources_json = $sources,
                        poster = COALESCE($poster, poster),
                        remarks = COALESCE($remarks, remarks)
                    WHERE slug = $slug
                    """,
                    ("$now", nowMs),
                    ("$sources", JsonSerializer.Serialize(sources, Options)),
                    ("$poster", pic ?? (object)DBNull.Value),
                    ("$remarks", remarks ?? (object)DBNull.Value),
                    ("$slug", slug));
                merged++;
            }
        }

        transaction.Commit();
        return (inserted, merged);
    }

    /// <summary>详情补全:简介/评分/类型/演员/导演/地区/播放地址写回(同 slug 覆盖)。</summary>
    public void UpsertDetail(string slug, string? overview, double? rating, string? genres,
        string? actors, string? director, string? area, string? playJson, long nowMs)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE nc_items SET overview = $overview, rating = $rating, genres = $genres,
                actors = $actors, director = $director, area = $area,
                play_json = COALESCE($play, play_json), updated_at = $now
            WHERE slug = $slug
            """;
        command.Parameters.AddWithValue("$overview", overview ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$rating", rating ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$genres", genres ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$actors", actors ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$director", director ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$area", area ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$play", playJson ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$now", nowMs);
        command.Parameters.AddWithValue("$slug", slug);
        command.ExecuteNonQuery();
    }

    /// <summary>TMDB 补全缓存(海报/简介等,JSON 透传)。</summary>
    public void SetTmdbJson(string slug, string tmdbJson)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE nc_items SET tmdb_json = $t WHERE slug = $slug";
        command.Parameters.AddWithValue("$t", tmdbJson);
        command.Parameters.AddWithValue("$slug", slug);
        command.ExecuteNonQuery();
    }

    /// <summary>海报直写(TMDB 命中且详情接口无海报时)。</summary>
    public void UpsertPoster(string slug, string posterUrl)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE nc_items SET poster = $p WHERE slug = $slug";
        command.Parameters.AddWithValue("$p", posterUrl);
        command.Parameters.AddWithValue("$slug", slug);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<NCItem> GetAll()
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + Columns + " FROM nc_items ORDER BY updated_at DESC";
        using var reader = command.ExecuteReader();
        var list = new List<NCItem>();
        while (reader.Read())
        {
            list.Add(ReadItem(reader));
        }

        return list;
    }

    public NCItem? GetItem(string slug)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + Columns + " FROM nc_items WHERE slug = $slug";
        command.Parameters.AddWithValue("$slug", slug);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadItem(reader) : null;
    }

    /// <summary>近 N 天有更新的条目(更新日历口径),按天归组交给调用方。</summary>
    public IReadOnlyList<NCItem> GetRecent(int days, long nowMs)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT " + Columns + " FROM nc_items WHERE updated_at >= $since ORDER BY updated_at DESC LIMIT 200";
        command.Parameters.AddWithValue("$since", nowMs - (long)days * 24 * 3600 * 1000);
        using var reader = command.ExecuteReader();
        var list = new List<NCItem>();
        while (reader.Read())
        {
            list.Add(ReadItem(reader));
        }

        return list;
    }

    /// <summary>删除一个源的全部条目(该源里孤立的行);返回删除数。</summary>
    public int DeleteBySource(string sourceId)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT slug, sources_json FROM nc_items WHERE sources_json LIKE $like";
        command.Parameters.AddWithValue("$like", $"%{sourceId}%");
        var toDelete = new List<string>();
        var toTrim = new List<(string Slug, string Json)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var slug = reader.GetString(0);
                var json = reader.GetString(1);
                var sources = JsonSerializer.Deserialize<List<NCSource>>(json, Options) ?? [];
                sources.RemoveAll(s => s.SourceId == sourceId);
                if (sources.Count == 0)
                {
                    toDelete.Add(slug);
                }
                else
                {
                    toTrim.Add((slug, JsonSerializer.Serialize(sources, Options)));
                }
            }
        }

        foreach (var slug in toDelete)
        {
            Execute(connection, "DELETE FROM nc_items WHERE slug = $slug", ("$slug", slug));
        }

        foreach (var (slug, json) in toTrim)
        {
            Execute(connection, "UPDATE nc_items SET sources_json = $s WHERE slug = $slug",
                ("$s", json), ("$slug", slug));
        }

        return toDelete.Count;
    }

    /// <summary>关注/取关(按条目)。</summary>
    public void SetFollow(string titleNorm, string title, bool follow)
    {
        using var connection = Open(_dbPath);
        if (follow)
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO nc_follows (title_norm, title, added_at) VALUES ($n, $t, $at)
                ON CONFLICT(title_norm) DO UPDATE SET added_at = $at
                """;
            command.Parameters.AddWithValue("$n", titleNorm);
            command.Parameters.AddWithValue("$t", title);
            command.Parameters.AddWithValue("$at", DateTimeOffset.Now.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }
        else
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM nc_follows WHERE title_norm = $n";
            command.Parameters.AddWithValue("$n", titleNorm);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>全部关注(按关注时间倒序)。</summary>
    public IReadOnlyList<(string TitleNorm, string Title, long AddedAtMs)> GetFollows()
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT title_norm, title, added_at FROM nc_follows ORDER BY added_at DESC";
        using var reader = command.ExecuteReader();
        var list = new List<(string, string, long)>();
        while (reader.Read())
        {
            list.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return list;
    }

    public bool IsFollowed(string titleNorm)
    {
        using var connection = Open(_dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM nc_follows WHERE title_norm = $n";
        command.Parameters.AddWithValue("$n", titleNorm);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private const string Columns =
        "slug, title, title_norm, year, category, poster, remarks, updated_at, sources_json, overview, rating, genres, actors, director, area, play_json, tmdb_json";

    private static NCItem ReadItem(SqliteDataReader reader)
    {
        var sources = JsonSerializer.Deserialize<List<NCSource>>(
            reader.GetString(8), Options) ?? [];
        return new NCItem(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : (int?)reader.GetInt32(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt64(7),
            sources,
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : (double?)reader.GetDouble(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16));
    }

    private (string sourcesJson, long updatedAtMs)? FindSlug(
        SqliteConnection connection, SqliteTransaction transaction, string slug)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sources_json, updated_at FROM nc_items WHERE slug = $slug";
        command.Parameters.AddWithValue("$slug", slug);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetInt64(1)) : null;
    }

    /// <summary>归一化标题:去空格/标点/画质与来源水印词,跨源同名归并的 key。</summary>
    public static string NormalizeTitle(string title)
    {
        var text = title.Trim();
        foreach (var noise in new[] { "4K", "8K", "1080P", "720P", "HD", "蓝光", "高清", "国语", "粤语", "中字", "抢先版", "全集" })
        {
            text = text.Replace(noise, string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    /// <summary>从 remarks(「更新至第12集」/「HD」)提取集数;提取不出按 1。</summary>
    public static int ParseEpisodeCount(string? remarks)
    {
        if (string.IsNullOrEmpty(remarks))
        {
            return 1;
        }

        var digits = new string(remarks.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var count) && count > 0 ? Math.Min(count, 9999) : 1;
    }

    private static SqliteConnection Open(string dbPath)
    {
        var connection = new SqliteConnection($"Data Source={dbPath}");
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string text, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }

    /// <summary>通用读行:逐行返回整行值数组(供轻量查询,如网页源表)。</summary>
    private static List<object?[]> ReadRows(
        SqliteConnection connection, string text, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static void ExecuteTx(SqliteConnection connection, SqliteTransaction transaction,
        string text, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }
}
