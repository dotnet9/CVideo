using System.Text.Json;
using CVideo.Content.Iptv;
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.TV;

/// <summary>已导入的播放列表;EpgUrl 来自 M3U 头部声明。</summary>
public sealed record TVPlaylist(string Id, string Name, string Source, string? EpgUrl, int ChannelCount);

/// <summary>一个频道的主线路;请求头播放时随频道下发。</summary>
public sealed record TVChannel(
    string Id,
    string PlaylistId,
    string Name,
    string? TvgId,
    string? LogoUrl,
    string? GroupTitle,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    bool IsHls,
    string? CatchUpSource,
    int? CatchUpDays,
    int Sort,
    bool Favorite = false);

/// <summary>一档节目;时间为 Unix 毫秒。</summary>
public sealed record TVProgram(
    string ChannelId,
    string Title,
    string? Subtitle,
    string? Overview,
    long StartMs,
    long EndMs);

/// <summary>
/// 电视直播库(每图库一套 Television.db):播放列表导入、频道存取、EPG 挂接与现在/接下来查询。
/// </summary>
/// <summary>一条节目提醒;start 为开播时刻(Unix 毫秒),fired 表示已提示过。</summary>
public sealed record TVReminder(
    string Id, string ChannelId, string ChannelName, string Title, long StartMs, bool Fired);

public sealed class TVDatabase
{
    private readonly string _dbPath;

    /// <summary>库文件路径(台标缓存目录按它推导)。</summary>
    public string DbPath => _dbPath;

    public TVDatabase(string dbPath)
    {
        _dbPath = dbPath;
        var dir = Path.GetDirectoryName(_dbPath);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        Initialize();
    }

    /// <summary>导入 M3U 文本:解析 → 择线 → 落库;返回播放列表 ID。</summary>
    public string ImportPlaylist(string name, string source, string m3uText)
    {
        var best = M3UPlaylist.BestChannels(M3UPlaylist.Parse(m3uText));
        var epgUrl = M3UPlaylist.ExtractEpgUrl(m3uText);
        var playlistId = Guid.NewGuid().ToString("N");

        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        Insert(connection, transaction,
            "INSERT INTO playlists (id, name, source, epg_url, channel_count, added_at) VALUES ($id, $name, $source, $epg, $count, $at)",
            ("$id", playlistId), ("$name", name), ("$source", source), ("$epg", epgUrl ?? string.Empty),
            ("$count", best.Count.ToString()), ("$at", NowSeconds().ToString()));

        var sort = 0;
        foreach (var candidate in best)
        {
            var entry = candidate.Entry;
            Insert(connection, transaction,
                """
                INSERT INTO channels (id, playlist_id, name, tvg_id, logo_url, group_title, url,
                                      headers_json, is_hls, catchup_source, catchup_days, sort)
                VALUES ($id, $pid, $name, $tvg, $logo, $group, $url, $headers, $hls, $catchup, $days, $sort)
                """,
                ("$id", Guid.NewGuid().ToString("N")), ("$pid", playlistId), ("$name", entry.Name),
                ("$tvg", entry.TvgId), ("$logo", entry.LogoUrl), ("$group", entry.GroupTitle),
                ("$url", entry.Url), ("$headers", JsonSerializer.Serialize(entry.Headers)),
                ("$hls", entry.IsHls ? "1" : "0"), ("$catchup", entry.CatchUpSource),
                ("$days", entry.CatchUpDays?.ToString()), ("$sort", (++sort).ToString()));
        }

        transaction.Commit();
        return playlistId;
    }

    public IReadOnlyList<TVPlaylist> GetPlaylists()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, source, epg_url, channel_count FROM playlists ORDER BY added_at DESC";
        using var reader = command.ExecuteReader();
        var list = new List<TVPlaylist>();
        while (reader.Read())
        {
            list.Add(new TVPlaylist(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4)));
        }

        return list;
    }

    /// <summary>按来源地址找播放列表(清单重导去重用;忽略首尾空白与末尾斜杠)。</summary>
    public TVPlaylist? FindPlaylistBySource(string source)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, name, source, epg_url, channel_count FROM playlists " +
            "WHERE rtrim(trim(source), '/') = rtrim(trim($source), '/') COLLATE NOCASE LIMIT 1";
        command.Parameters.AddWithValue("$source", source.Trim());
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new TVPlaylist(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4))
            : null;
    }

    /// <summary>给还没有节目单的播放列表补上 EPG 地址(M3U 自带 url-tvg 时不覆盖)。</summary>
    public void SetPlaylistEpg(string playlistId, string epgUrl) =>
        Execute(Open(), null,
            "UPDATE playlists SET epg_url = $epg WHERE id = $id AND (epg_url IS NULL OR epg_url = '')",
            ("$epg", epgUrl.Trim()), ("$id", playlistId));

    /// <summary>删除播放列表并级联删频道与节目。</summary>
    public void DeletePlaylist(string playlistId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction,
            "DELETE FROM programs WHERE channel_id IN (SELECT id FROM channels WHERE playlist_id = $id)",
            ("$id", playlistId));
        Execute(connection, transaction, "DELETE FROM channels WHERE playlist_id = $id", ("$id", playlistId));
        Execute(connection, transaction, "DELETE FROM playlists WHERE id = $id", ("$id", playlistId));
        transaction.Commit();
    }

    /// <summary>全库频道(跨源备用线路挑选用;记录很小,千级无压力)。</summary>
    public IReadOnlyList<TVChannel> GetAllChannels()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, playlist_id, name, tvg_id, logo_url, group_title, url, headers_json,
                   is_hls, catchup_source, catchup_days, sort, favorite
            FROM channels
            """;
        using var reader = command.ExecuteReader();
        var list = new List<TVChannel>();
        while (reader.Read())
        {
            list.Add(ReadChannel(reader));
        }

        return list;
    }

    public IReadOnlyList<TVChannel> GetChannels(string playlistId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, playlist_id, name, tvg_id, logo_url, group_title, url, headers_json,
                   is_hls, catchup_source, catchup_days, sort, favorite
            FROM channels WHERE playlist_id = $id ORDER BY sort
            """;
        command.Parameters.AddWithValue("$id", playlistId);
        using var reader = command.ExecuteReader();
        var list = new List<TVChannel>();
        while (reader.Read())
        {
            list.Add(ReadChannel(reader));
        }

        return list;
    }

    /// <summary>收藏开关。</summary>
    public void SetFavorite(string channelId, bool favorite)
    {
        using var connection = Open();
        Execute(connection, null, "UPDATE channels SET favorite = $f WHERE id = $id",
            ("$f", favorite ? "1" : "0"), ("$id", channelId));
    }

    /// <summary>播放列表内的收藏频道(按台序)。</summary>
    public IReadOnlyList<TVChannel> GetFavorites(string playlistId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, playlist_id, name, tvg_id, logo_url, group_title, url, headers_json,
                   is_hls, catchup_source, catchup_days, sort, favorite
            FROM channels WHERE playlist_id = $id AND favorite = '1' ORDER BY sort
            """;
        command.Parameters.AddWithValue("$id", playlistId);
        using var reader = command.ExecuteReader();
        var list = new List<TVChannel>();
        while (reader.Read())
        {
            list.Add(ReadChannel(reader));
        }

        return list;
    }

    /// <summary>记录一次观看(最近观看去重保留 40 条)。</summary>
    public void TouchRecent(string channelId)
    {
        using var connection = Open();
        Execute(connection, null,
            """
            INSERT INTO recent (channel_id, watched_at) VALUES ($id, $at)
            ON CONFLICT(channel_id) DO UPDATE SET watched_at = $at
            """,
            ("$id", channelId), ("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString()));
        Execute(connection, null,
            """
            DELETE FROM recent WHERE channel_id IN (
                SELECT channel_id FROM recent ORDER BY watched_at DESC LIMIT -1 OFFSET 40
            )
            """);
    }

    /// <summary>最近观看的频道(时间倒序;已删除频道自动排除)。</summary>
    public IReadOnlyList<TVChannel> GetRecent(string playlistId, int limit = 40)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT c.id, c.playlist_id, c.name, c.tvg_id, c.logo_url, c.group_title, c.url, c.headers_json,
                   c.is_hls, c.catchup_source, c.catchup_days, c.sort, c.favorite
            FROM recent r JOIN channels c ON c.id = r.channel_id
            WHERE c.playlist_id = $pid
            ORDER BY r.watched_at DESC
            LIMIT $n
            """;
        command.Parameters.AddWithValue("$pid", playlistId);
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var list = new List<TVChannel>();
        while (reader.Read())
        {
            list.Add(ReadChannel(reader));
        }

        return list;
    }

    /// <summary>一屏节目单:播放列表内每个频道正在播的一档 → 频道 ID。</summary>
    public IReadOnlyDictionary<string, TVProgram> GetNowPrograms(string playlistId, long atMs)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT c.id, p.title, p.subtitle, p.overview, p.start_ms, p.end_ms
            FROM programs p JOIN channels c ON c.id = p.channel_id
            WHERE c.playlist_id = $pid AND p.start_ms <= $at AND p.end_ms > $at
            ORDER BY p.start_ms
            """;
        command.Parameters.AddWithValue("$pid", playlistId);
        command.Parameters.AddWithValue("$at", atMs);
        using var reader = command.ExecuteReader();
        var map = new Dictionary<string, TVProgram>();
        while (reader.Read())
        {
            // 列序:c.id, p.title, p.subtitle, p.overview, p.start_ms, p.end_ms。
            var channelId = reader.GetString(0);
            map[channelId] = new TVProgram(
                channelId, reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4), reader.GetInt64(5));
        }

        return map;
    }

    /// <summary>
    /// 导入 XMLTV:按 tvg-id 优先、display-name 兜底匹配频道,
    /// 命中频道的旧节目先清空再写入;返回挂上节目的频道数。
    /// </summary>
    public int ImportEpg(Stream xml, IReadOnlyList<TVChannel> channels)
    {
        var (xmlChannels, programs) = XmltvParser.Parse(xml);
        var xmlIds = xmlChannels.ToDictionary(c => c.Id, c => c, StringComparer.OrdinalIgnoreCase);
        var nameIndex = xmlChannels
            .SelectMany(c => c.Names.Select(n => (Key: NormalizeName(n), c.Id)))
            .GroupBy(p => p.Key)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

        var matched = 0;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var channel in channels)
        {
            string? xmlId = null;
            if (channel.TvgId is { Length: > 0 } tvg && xmlIds.ContainsKey(tvg))
            {
                xmlId = tvg;
            }
            else if (nameIndex.TryGetValue(NormalizeName(channel.Name), out var byName))
            {
                xmlId = byName;
            }

            if (xmlId is null)
            {
                continue;
            }

            Execute(connection, transaction,
                "DELETE FROM programs WHERE channel_id = $id",
                ("$id", channel.Id));
            foreach (var program in programs.Where(p =>
                         p.ChannelId.Equals(xmlId, StringComparison.OrdinalIgnoreCase)))
            {
                Insert(connection, transaction,
                    """
                    INSERT INTO programs (channel_id, title, subtitle, overview, start_ms, end_ms)
                    VALUES ($id, $title, $sub, $overview, $start, $end)
                    """,
                    ("$id", channel.Id), ("$title", program.Title), ("$sub", program.Subtitle),
                    ("$overview", program.Overview), ("$start", program.StartMs.ToString()),
                    ("$end", program.EndMs.ToString()));
            }

            matched++;
        }

        transaction.Commit();
        return matched;
    }

    /// <summary>现在播放中的一档与接下来的一档;没有 EPG 返回空表。</summary>
    public IReadOnlyList<TVProgram> GetAround(string channelId, long atMs)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT title, subtitle, overview, start_ms, end_ms FROM programs
            WHERE channel_id = $id AND end_ms > $at
            ORDER BY start_ms
            LIMIT 2
            """;
        command.Parameters.AddWithValue("$id", channelId);
        command.Parameters.AddWithValue("$at", atMs);
        using var reader = command.ExecuteReader();
        var list = new List<TVProgram>();
        while (reader.Read())
        {
            list.Add(ReadProgram(reader));
        }

        return list;
    }

    /// <summary>
    /// 时间轴窗口:覆盖 [atMs − backMs, atMs + forwardMs] 的节目(至少含正在播的一档),
    /// 按开播排序;EPG 缺失时返回空表。时间轴可视化与「录完整节目」取时长都用它。
    /// </summary>
    public IReadOnlyList<TVProgram> GetTimeline(string channelId, long atMs,
        long backMs = 6 * 3600 * 1000, long forwardMs = 12 * 3600 * 1000)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT title, subtitle, overview, start_ms, end_ms FROM programs
            WHERE channel_id = $id AND end_ms > $from AND start_ms < $to
            ORDER BY start_ms
            LIMIT 120
            """;
        command.Parameters.AddWithValue("$id", channelId);
        command.Parameters.AddWithValue("$from", atMs - backMs);
        command.Parameters.AddWithValue("$to", atMs + forwardMs);
        using var reader = command.ExecuteReader();
        var list = new List<TVProgram>();
        while (reader.Read())
        {
            list.Add(ReadProgram(reader));
        }

        return list;
    }

    // —— 节目提醒 ——

    /// <summary>设提醒:同一频道同一开播时间幂等(已存在直接返回其 ID)。</summary>
    public string AddReminder(string channelId, string channelName, string title, long startMs)
    {
        using var connection = Open();
        using (var find = connection.CreateCommand())
        {
            find.CommandText = "SELECT id FROM reminders WHERE channel_id = $c AND start_ms = $s";
            find.Parameters.AddWithValue("$c", channelId);
            find.Parameters.AddWithValue("$s", startMs);
            var existing = find.ExecuteScalar() as string;
            if (existing is not null)
            {
                return existing;
            }
        }

        var id = Guid.NewGuid().ToString("N");
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO reminders (id, channel_id, channel_name, title, start_ms, fired, created_at)
            VALUES ($id, $c, $name, $title, $s, 0, $at)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$c", channelId);
        command.Parameters.AddWithValue("$name", channelName);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$s", startMs);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>未触发的提醒,按开播时间升序。</summary>
    public IReadOnlyList<TVReminder> GetPendingReminders()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, channel_id, channel_name, title, start_ms, fired FROM reminders "
            + "WHERE fired = 0 ORDER BY start_ms";
        return ReadReminders(command);
    }

    /// <summary>到点提醒:start 在 [now−1h, now+window] 内的最早一条(过档一小时仍算命中,防错过)。</summary>
    public TVReminder? FindDue(long nowMs, long windowMs)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, channel_id, channel_name, title, start_ms, fired FROM reminders "
            + "WHERE fired = 0 AND start_ms <= $limit AND start_ms >= $floor ORDER BY start_ms LIMIT 1";
        command.Parameters.AddWithValue("$limit", nowMs + windowMs);
        command.Parameters.AddWithValue("$floor", nowMs - 3_600_000);
        return ReadReminders(command).FirstOrDefault();
    }

    public void MarkFired(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE reminders SET fired = 1 WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void CancelReminder(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM reminders WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static IReadOnlyList<TVReminder> ReadReminders(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var list = new List<TVReminder>();
        while (reader.Read())
        {
            list.Add(new TVReminder(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetInt64(4), reader.GetInt64(5) != 0));
        }

        return list;
    }

    private static TVChannel ReadChannel(SqliteDataReader reader)
    {
        var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(7))
            ?? new Dictionary<string, string>();
        var days = reader.IsDBNull(10) ? null : (int?)reader.GetInt32(10);
        var favorite = reader.FieldCount > 12 && !reader.IsDBNull(12) && reader.GetString(12) == "1";
        return new TVChannel(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6), headers, reader.GetInt32(8) != 0,
            reader.IsDBNull(9) ? null : reader.GetString(9),
            days, reader.GetInt32(11), favorite);
    }

    private static TVProgram ReadProgram(SqliteDataReader reader) => new(
        string.Empty, reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetInt64(3), reader.GetInt64(4));

    private static string NormalizeName(string name) =>
        name.Trim().ToLowerInvariant().Replace(" ", string.Empty);

    private static long NowSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        Execute(connection, null, "PRAGMA journal_mode=WAL;");
        return connection;
    }

    private void Initialize()
    {
        using var connection = Open();
        Execute(connection, null,
            """
            CREATE TABLE IF NOT EXISTS playlists (
                id            TEXT PRIMARY KEY NOT NULL,
                name          TEXT NOT NULL,
                source        TEXT NOT NULL,
                epg_url       TEXT NOT NULL,
                channel_count INTEGER NOT NULL,
                added_at      INTEGER NOT NULL
            );
            """);
        Execute(connection, null,
            """
            CREATE TABLE IF NOT EXISTS channels (
                id             TEXT PRIMARY KEY NOT NULL,
                playlist_id    TEXT NOT NULL,
                name           TEXT NOT NULL,
                tvg_id         TEXT,
                logo_url       TEXT,
                group_title    TEXT,
                url            TEXT NOT NULL,
                headers_json   TEXT NOT NULL,
                is_hls         INTEGER NOT NULL,
                catchup_source TEXT,
                catchup_days   INTEGER,
                sort           INTEGER NOT NULL,
                favorite       TEXT NOT NULL DEFAULT '0'
            );
            """);
        Execute(connection, null, "CREATE INDEX IF NOT EXISTS idx_channels_playlist ON channels(playlist_id);");
        Execute(connection, null,
            """
            CREATE TABLE IF NOT EXISTS reminders (
                id           TEXT PRIMARY KEY NOT NULL,
                channel_id   TEXT NOT NULL,
                channel_name TEXT NOT NULL,
                title        TEXT NOT NULL,
                start_ms     INTEGER NOT NULL,
                fired        INTEGER NOT NULL DEFAULT 0,
                created_at   INTEGER NOT NULL
            );
            """);
        Execute(connection, null,
            """
            CREATE TABLE IF NOT EXISTS programs (
                channel_id TEXT NOT NULL,
                title      TEXT NOT NULL,
                subtitle   TEXT,
                overview   TEXT,
                start_ms   INTEGER NOT NULL,
                end_ms     INTEGER NOT NULL,
                PRIMARY KEY (channel_id, start_ms)
            );
            """);

        // 旧库升级:favorite 列与最近观看表。
        var hasFavorite = false;
        using (var probe = connection.CreateCommand())
        {
            probe.CommandText = "PRAGMA table_info(channels)";
            using var reader = probe.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(1) == "favorite")
                {
                    hasFavorite = true;
                }
            }
        }

        if (!hasFavorite)
        {
            Execute(connection, null, "ALTER TABLE channels ADD COLUMN favorite TEXT NOT NULL DEFAULT '0'");
        }

        Execute(connection, null,
            """
            CREATE TABLE IF NOT EXISTS recent (
                channel_id TEXT PRIMARY KEY NOT NULL,
                watched_at INTEGER NOT NULL
            );
            """);
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction,
        string text, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText = text;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction,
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
