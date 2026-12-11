
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Music;

/// <summary>一首本地曲目(标签来自 TagLibSharp;file_path 为库内相对路径,与图库同约定)。</summary>
public sealed record MusicTrack(
    string FilePath,
    string Title,
    string Artist,
    string Album,
    string AlbumArtist,
    string Genre,
    int? Year,
    int? TrackNumber,
    long DurationMs,
    long FileSize,
    long AddedAt,
    bool Favorite = false,
    int PlayCount = 0,
    long LastPlayedAt = 0,
    string CoverPath = "")
{
    /// <summary>专辑归组键:专辑名 + 专辑艺术家(合辑不同艺术家分列)。</summary>
    public string AlbumKey => $"{AlbumArtist}\n{Album}";

    public bool IsCloud => false; // 与影院行同款护栏位:本地行恒 false。
}

/// <summary>一个网络电台/音源(按 kind 走对应 Provider;paramsJson 存 kind 专属参数包)。</summary>
public sealed record MusicSource(long Id, string Name, string Url, long AddedAt,
    string Kind = "m3u", string ParamsJson = "");

/// <summary>一个电台/网络音频站点(从 M3U 展开入库)。</summary>
public sealed record MusicStation(
    long Id,
    string Name,
    string Url,
    string Group,
    long SourceId,
    bool Favorite = false);

/// <summary>
/// 音乐库:本地曲目(标签/时长/收藏)+ 电台源与站点。SQLite 旁挂,与图库同目录约定;
/// 表结构升级走逐条 ALTER(缺列补列),旧库直接兼容。
/// </summary>
public sealed class MusicDatabase
{
    private readonly string _path;
    private readonly object _gate = new();

    public MusicDatabase(string path)
    {
        _path = path;
        EnsureSchema();
    }

    /// <summary>库文件所在目录(封面缓存等旁挂资产落这里)。</summary>
    public string DataDirectory => Path.GetDirectoryName(Path.GetFullPath(_path))!;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString());
        connection.Open();
        return connection;
    }

    private bool ColumnExists(string table, string column)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 FROM pragma_table_info('{table}') WHERE name = $col";
        command.Parameters.AddWithValue("$col", column);
        return command.ExecuteScalar() is not null;
    }


    private void EnsureSchema()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE IF NOT EXISTS tracks (
                    file_path    TEXT PRIMARY KEY,
                    title        TEXT NOT NULL,
                    artist       TEXT NOT NULL DEFAULT '',
                    album        TEXT NOT NULL DEFAULT '',
                    album_artist TEXT NOT NULL DEFAULT '',
                    genre        TEXT NOT NULL DEFAULT '',
                    year         INTEGER,
                    track_number INTEGER,
                    duration_ms  INTEGER NOT NULL DEFAULT 0,
                    file_size    INTEGER NOT NULL DEFAULT 0,
                    added_at     INTEGER NOT NULL DEFAULT 0,
                    favorite     INTEGER NOT NULL DEFAULT 0,
                    play_count   INTEGER NOT NULL DEFAULT 0,
                    last_played  REAL
                );
                CREATE TABLE IF NOT EXISTS playlists (
                    id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    name       TEXT NOT NULL,
                    created_at INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS playlist_tracks (
                    playlist_id INTEGER NOT NULL,
                    file_path   TEXT NOT NULL,
                    position    INTEGER NOT NULL DEFAULT 0,
                    added_at    INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (playlist_id, file_path)
                );
                CREATE TABLE IF NOT EXISTS sources (
                    id       INTEGER PRIMARY KEY AUTOINCREMENT,
                    name     TEXT NOT NULL,
                    url      TEXT NOT NULL,
                    added_at INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS stations (
                    id        INTEGER PRIMARY KEY AUTOINCREMENT,
                    name      TEXT NOT NULL,
                    url       TEXT NOT NULL UNIQUE,
                    grp       TEXT NOT NULL DEFAULT '',
                    source_id INTEGER NOT NULL DEFAULT 0,
                    favorite  INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS app_kv (
                    key   TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS play_history (
                    id        INTEGER PRIMARY KEY AUTOINCREMENT,
                    file_path TEXT NOT NULL,
                    played_at INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_play_history_time ON play_history (played_at);
                """;
            command.ExecuteNonQuery();

            // M47:老库升列播放统计(新库建表已含)。
            if (!ColumnExists("tracks", "play_count"))
            {
                command.CommandText = "ALTER TABLE tracks ADD COLUMN play_count INTEGER NOT NULL DEFAULT 0;";
                command.ExecuteNonQuery();
            }

            if (!ColumnExists("sources", "kind"))
            {
                command.CommandText = "ALTER TABLE sources ADD COLUMN kind TEXT NOT NULL DEFAULT 'm3u';";
                command.ExecuteNonQuery();
            }

            if (!ColumnExists("sources", "params_json"))
            {
                command.CommandText = "ALTER TABLE sources ADD COLUMN params_json TEXT NOT NULL DEFAULT '';";
                command.ExecuteNonQuery();
            }

            if (!ColumnExists("tracks", "cover_path"))
            {
                command.CommandText = "ALTER TABLE tracks ADD COLUMN cover_path TEXT NOT NULL DEFAULT '';";
                command.ExecuteNonQuery();
            }

            if (!ColumnExists("tracks", "last_played"))
            {
                command.CommandText = "ALTER TABLE tracks ADD COLUMN last_played REAL;";
                command.ExecuteNonQuery();
            }
        }
    }

    // —— 曲目 ——

    /// <summary>扫描入库 upsert(按 file_path);返回新增条数。</summary>
    public int UpsertTracks(IEnumerable<MusicTrack> tracks)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO tracks (file_path, title, artist, album, album_artist, genre, year, track_number, duration_ms, file_size, added_at, cover_path)
                VALUES ($p, $t, $a, $al, $aa, $g, $y, $n, $d, $s, $at, $cover)
                ON CONFLICT(file_path) DO UPDATE SET
                    title = $t, artist = $a, album = $al, album_artist = $aa,
                    genre = $g, year = $y, track_number = $n, duration_ms = $d, file_size = $s,
                    cover_path = $cover
                """;
            var p = command.Parameters.Add("$p", SqliteType.Text);
            var t = command.Parameters.Add("$t", SqliteType.Text);
            var a = command.Parameters.Add("$a", SqliteType.Text);
            var al = command.Parameters.Add("$al", SqliteType.Text);
            var aa = command.Parameters.Add("$aa", SqliteType.Text);
            var g = command.Parameters.Add("$g", SqliteType.Text);
            var y = command.Parameters.Add("$y", SqliteType.Integer);
            var n = command.Parameters.Add("$n", SqliteType.Integer);
            var d = command.Parameters.Add("$d", SqliteType.Integer);
            var sz = command.Parameters.Add("$s", SqliteType.Integer);
            var at = command.Parameters.Add("$at", SqliteType.Integer);
            var cover = command.Parameters.Add("$cover", SqliteType.Text);

            var inserted = 0;
            foreach (var track in tracks)
            {
                p.Value = track.FilePath;
                t.Value = track.Title;
                a.Value = track.Artist;
                al.Value = track.Album;
                aa.Value = track.AlbumArtist;
                g.Value = track.Genre;
                y.Value = (object?)track.Year ?? DBNull.Value;
                n.Value = (object?)track.TrackNumber ?? DBNull.Value;
                d.Value = track.DurationMs;
                sz.Value = track.FileSize;
                at.Value = track.AddedAt;
                cover.Value = track.CoverPath ?? string.Empty;

                var before = Count(connection, transaction,
                    "SELECT COUNT(*) FROM tracks WHERE file_path = $p", ("$p", track.FilePath));
                command.ExecuteNonQuery();
                if (before == 0)
                {
                    inserted++;
                }
            }

            transaction.Commit();
            return inserted;
        }
    }

    // —— 歌单(M55) ——

    /// <summary>一个库内歌单(曲目数与封面随查询聚合)。</summary>
    public sealed record PlaylistRow(long Id, string Name, int TrackCount, string CoverPath);

    /// <summary>建歌单(重名允许);返回新行。</summary>
    public PlaylistRow CreatePlaylist(string name)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO playlists (name, created_at) VALUES ($n, $at)";
            command.Parameters.AddWithValue("$n", name.Trim());
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
            return new PlaylistRow(LastInsertId(connection), name.Trim(), 0, string.Empty);
        }
    }

    /// <summary>歌单墙(曲目数 + 任一封面随查询聚合;创建时间升序)。</summary>
    public IReadOnlyList<PlaylistRow> GetPlaylists()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT p.id, p.name, COUNT(pt.file_path) AS n,
                       MAX(NULLIF(t.cover_path, '')) AS cover
                FROM playlists p
                LEFT JOIN playlist_tracks pt ON pt.playlist_id = p.id
                LEFT JOIN tracks t ON t.file_path = pt.file_path
                GROUP BY p.id, p.name ORDER BY p.created_at, p.id
                """;
            var list = new List<PlaylistRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PlaylistRow(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3)));
            }

            return list;
        }
    }

    /// <summary>重命名歌单。</summary>
    public void RenamePlaylist(long id, string name)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE playlists SET name = $n WHERE id = $id";
            command.Parameters.AddWithValue("$n", name.Trim());
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>删歌单(曲目关联一并清理);返回删除的歌单数。</summary>
    public int DeletePlaylist(long id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var affected = 0;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM playlists WHERE id = $id";
                command.Parameters.AddWithValue("$id", id);
                affected = command.ExecuteNonQuery();
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM playlist_tracks WHERE playlist_id = $id";
                command.Parameters.AddWithValue("$id", id);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            return affected;
        }
    }

    /// <summary>曲目加入歌单(幂等;追加到尾部)。</summary>
    /// <summary>歌单曲目上移/下移(M100):与相邻行交换 position;越界返回 false 不动库。</summary>
    public bool MovePlaylistTrack(long playlistId, string filePath, int direction)
    {
        if (direction is not (-1 or 1))
        {
            return false;
        }

        lock (_gate)
        {
            using var connection = Open();
            var paths = new List<string>();
            using (var read = connection.CreateCommand())
            {
                read.CommandText =
                    "SELECT file_path FROM playlist_tracks WHERE playlist_id = $id ORDER BY position, added_at";
                read.Parameters.AddWithValue("$id", playlistId);
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    paths.Add(reader.GetString(0));
                }
            }

            var index = paths.IndexOf(filePath);
            var target = index + direction;
            if (index < 0 || target < 0 || target >= paths.Count)
            {
                return false;
            }

            (paths[index], paths[target]) = (paths[target], paths[index]);
            using var write = connection.CreateCommand();
            write.CommandText = "UPDATE playlist_tracks SET position = $pos WHERE playlist_id = $id AND file_path = $fp";
            var pos = write.Parameters.Add("$pos", SqliteType.Integer);
            var id = write.Parameters.Add("$id", SqliteType.Integer);
            var fp = write.Parameters.Add("$fp", SqliteType.Text);
            for (var i = 0; i < paths.Count; i++)
            {
                pos.Value = i;
                id.Value = playlistId;
                fp.Value = paths[i];
                write.ExecuteNonQuery();
            }

            return true;
        }
    }

    public void AddTracksToPlaylist(long playlistId, IEnumerable<string> filePaths)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var position = 0;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT COALESCE(MAX(position), -1) + 1 FROM playlist_tracks WHERE playlist_id = $id";
                command.Parameters.AddWithValue("$id", playlistId);
                position = Convert.ToInt32(command.ExecuteScalar());
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var path in filePaths)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    """
                    INSERT INTO playlist_tracks (playlist_id, file_path, position, added_at)
                    VALUES ($id, $fp, $pos, $at)
                    ON CONFLICT(playlist_id, file_path) DO NOTHING
                    """;
                command.Parameters.AddWithValue("$id", playlistId);
                command.Parameters.AddWithValue("$fp", path);
                command.Parameters.AddWithValue("$pos", position);
                command.Parameters.AddWithValue("$at", now);
                command.ExecuteNonQuery();
                position++;
            }

            transaction.Commit();
        }
    }

    /// <summary>从歌单移除一首(详情页行内操作)。</summary>
    public void RemoveTrackFromPlaylist(long playlistId, string filePath)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM playlist_tracks WHERE playlist_id = $id AND file_path = $fp";
            command.Parameters.AddWithValue("$id", playlistId);
            command.Parameters.AddWithValue("$fp", filePath);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>歌单曲目列表(按加入顺序)。</summary>
    public IReadOnlyList<MusicTrack> GetPlaylistTracks(long playlistId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT t.* FROM playlist_tracks pt
                JOIN tracks t ON t.file_path = pt.file_path
                WHERE pt.playlist_id = $id
                ORDER BY pt.position, pt.added_at
                """;
            command.Parameters.AddWithValue("$id", playlistId);
            return ReadTracks(command);
        }
    }

    /// <summary>仍在被曲目引用的封面缓存路径(孤儿缓存清理用)。</summary>
    public IReadOnlyList<string> GetUsedCoverPaths()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT DISTINCT cover_path FROM tracks WHERE cover_path != ''";
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }

            return list;
        }
    }

    /// <summary>全部曲目(标题升序)。</summary>
    public IReadOnlyList<MusicTrack> GetAllTracks()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM tracks ORDER BY title COLLATE NOCASE";
            return ReadTracks(command);
        }
    }

    /// <summary>按库内相对路径取一条曲目(没有返回 null;播放条收藏键按路径回查用,免整表扫描)。</summary>
    public MusicTrack? FindTrack(string filePath)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM tracks WHERE file_path = $p LIMIT 1";
            command.Parameters.AddWithValue("$p", filePath);
            return ReadTracks(command).FirstOrDefault();
        }
    }

    /// <summary>按关键词搜曲目(标题/艺术家/专辑/流派,大小写不敏感)。</summary>
    public IReadOnlyList<MusicTrack> SearchTracks(string query, int limit = 20)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT * FROM tracks
                WHERE title LIKE $q OR artist LIKE $q OR album LIKE $q OR genre LIKE $q
                ORDER BY title COLLATE NOCASE LIMIT $lim
                """;
            command.Parameters.AddWithValue("$q", $"%{query}%");
            command.Parameters.AddWithValue("$lim", limit);
            return ReadTracks(command);
        }
    }

    /// <summary>收藏/取消收藏一批曲目;返回(操作后收藏态,变更数)。</summary>
    /// <summary>播放统计:次数 +1、最近播放落库(M47);M105 起同步记播放历史明细。</summary>
    public void BumpPlay(string filePath)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                "UPDATE tracks SET play_count = play_count + 1, last_played = $now WHERE file_path = $fp";
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$fp", filePath);
            command.ExecuteNonQuery();
        }

        using (var history = connection.CreateCommand())
        {
            history.Transaction = transaction;
            history.CommandText =
                "INSERT INTO play_history (file_path, played_at) VALUES ($fp, $now)";
            history.Parameters.AddWithValue("$fp", filePath);
            history.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            history.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>近 N 天播放次数(M105 数据面;days<=0 只算今天)。</summary>
    public long CountPlayHistory(int days)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var since = days <= 0
                ? (long)new DateTimeOffset(DateTime.Today, TimeZoneInfo.Local.GetUtcOffset(DateTime.Today)).ToUnixTimeSeconds()
                : DateTimeOffset.UtcNow.ToUnixTimeSeconds() - days * 86_400;
            command.CommandText = "SELECT COUNT(*) FROM play_history WHERE played_at >= $since";
            command.Parameters.AddWithValue("$since", since);
            var raw = command.ExecuteScalar();
            return raw is long value ? value : 0;
        }
    }

    /// <summary>播放历史明细(M105 数据面;最近播放页/年度回顾类功能的取数层)。</summary>
    public IReadOnlyList<(string FilePath, long PlayedAt)> GetPlayHistory(int days, int limit = 500)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var since = days <= 0
                ? (long)new DateTimeOffset(DateTime.Today, TimeZoneInfo.Local.GetUtcOffset(DateTime.Today)).ToUnixTimeSeconds()
                : DateTimeOffset.UtcNow.ToUnixTimeSeconds() - days * 86_400;
            command.CommandText =
                "SELECT file_path, played_at FROM play_history WHERE played_at >= $since ORDER BY played_at DESC LIMIT $limit";
            command.Parameters.AddWithValue("$since", since);
            command.Parameters.AddWithValue("$limit", limit);
            var result = new List<(string, long)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add((reader.GetString(0), reader.GetInt64(1)));
            }

            return result;
        }
    }

    /// <summary>最常听(次数降序,同次数按最近播放);零次的曲不进榜。</summary>
    public IReadOnlyList<MusicTrack> GetMostPlayed(int limit = 100)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        // last_played 是秒级:同次数且同一秒内播过的曲,先后靠播放明细的自增 id 定(否则由扫表顺序决定,会抖);
        // 没有明细的老数据回落时间戳。
        command.CommandText =
            """
            SELECT * FROM tracks AS t
            WHERE t.play_count > 0
            ORDER BY t.play_count DESC,
                     (SELECT MAX(id) FROM play_history AS h WHERE h.file_path = t.file_path) DESC,
                     t.last_played DESC
            LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);
        return ReadTracks(command);
    }

    /// <summary>最近播放(最近播放时间降序);没播过的不进榜(QQ 音乐「最近播放」页)。</summary>
    public IReadOnlyList<MusicTrack> GetRecentlyPlayed(int limit = 200)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        // last_played 是秒级:同一秒内连播/快切的先后靠播放明细的自增 id 定,没有明细的老数据回落时间戳。
        command.CommandText =
            """
            SELECT * FROM tracks AS t
            WHERE t.last_played > 0
            ORDER BY (SELECT MAX(id) FROM play_history AS h WHERE h.file_path = t.file_path) DESC,
                     t.last_played DESC
            LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);
        return ReadTracks(command);
    }

    /// <summary>同 kind+url 重复源自愈(保留最早一条),返回清理数;开库播种前调用。</summary>
    public int RemoveDuplicateSources()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM sources WHERE id NOT IN (SELECT MIN(id) FROM sources GROUP BY kind, url)";
            return command.ExecuteNonQuery();
        }
    }

    // —— 搜索历史(app_kv 单行 JSON 数组;QQ 音乐式搜索历史,在线搜歌用) ——

    private const string SearchHistoryKey = "music.search_history";

    /// <summary>搜索历史(最新在前,去重,上限 10)。</summary>
    public IReadOnlyList<string> GetSearchHistory()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM app_kv WHERE key = $key";
            command.Parameters.AddWithValue("$key", SearchHistoryKey);
            var raw = command.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return [];
            }

            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(raw);
                return document.RootElement.EnumerateArray()
                    .Select(e => e.GetString() ?? string.Empty)
                    .Where(s => s.Length > 0)
                    .ToList();
            }
            catch (System.Text.Json.JsonException)
            {
                return []; // 坏数据当无历史,下次写入即覆盖。
            }
        }
    }

    /// <summary>记一条搜索历史:去重置顶,超限截尾。</summary>
    public void AddSearchHistory(string keyword)
    {
        var trimmed = keyword.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            var history = GetSearchHistory().ToList();
            history.RemoveAll(h => string.Equals(h, trimmed, StringComparison.OrdinalIgnoreCase));
            history.Insert(0, trimmed);
            if (history.Count > 10)
            {
                history = history.Take(10).ToList();
            }

            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO app_kv(key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = $value
                """;
            command.Parameters.AddWithValue("$key", SearchHistoryKey);
            command.Parameters.AddWithValue("$value",
                System.Text.Json.JsonSerializer.Serialize(history));
            command.ExecuteNonQuery();
        }
    }

    /// <summary>清空搜索历史。</summary>
    public void ClearSearchHistory()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM app_kv WHERE key = $key";
            command.Parameters.AddWithValue("$key", SearchHistoryKey);
            command.ExecuteNonQuery();
        }
    }

    // —— app_kv 通用读写(单曲库源记忆 / 电台搜索历史等小状态;值 = JSON 或裸字符串) ——

    /// <summary>读一个字符串设置;键不存在返回 null。</summary>
    public string? GetAppKv(string key)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM app_kv WHERE key = $key";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        }
    }

    /// <summary>写一个字符串设置(不存在则插入,存在则覆盖)。</summary>
    public void SetAppKv(string key, string value)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO app_kv(key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = $value
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>读一个 JSON 数组设置(坏数据当无值);无此键返回空表。</summary>
    public IReadOnlyList<string> GetAppKvList(string key)
    {
        var raw = GetAppKv(key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(raw);
            return document.RootElement.EnumerateArray()
                .Select(e => e.GetString() ?? string.Empty)
                .Where(s => s.Length > 0)
                .ToList();
        }
        catch (System.Text.Json.JsonException)
        {
            return []; // 坏数据当无值,下次写入即覆盖。
        }
    }

    /// <summary>写一个 JSON 数组设置。</summary>
    public void SetAppKvList(string key, IReadOnlyList<string> values)
    {
        SetAppKv(key, System.Text.Json.JsonSerializer.Serialize(values));
    }

    public (bool Favorite, int Changed) SetTracksFavorite(IReadOnlyList<string> filePaths, bool favorite)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var ids = string.Join(",", filePaths.Select((_, i) => $"$id{i}"));
            command.CommandText = $"UPDATE tracks SET favorite = $f WHERE file_path IN ({ids})";
            command.Parameters.AddWithValue("$f", favorite ? 1 : 0);
            for (var i = 0; i < filePaths.Count; i++)
            {
                command.Parameters.AddWithValue($"$id{i}", filePaths[i]);
            }

            return (favorite, command.ExecuteNonQuery());
        }
    }

    public IReadOnlyList<MusicTrack> GetFavoriteTracks()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM tracks WHERE favorite = 1 ORDER BY title COLLATE NOCASE";
            return ReadTracks(command);
        }
    }

    /// <summary>专辑归组:(专辑键, 专辑名, 艺术家, 曲目数, 总时长)。</summary>
    public IReadOnlyList<(string AlbumKey, string Album, string Artist, int Tracks, long DurationMs, string CoverPath)> GetAlbums()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT album_artist, album, COUNT(*) AS n, SUM(duration_ms) AS total,
                       MAX(NULLIF(cover_path, '')) AS cover
                FROM tracks GROUP BY album_artist, album ORDER BY album COLLATE NOCASE
                """;
            var list = new List<(string, string, string, int, long, string)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add((reader.GetString(0) + "\n" + reader.GetString(1),
                    reader.GetString(1), reader.GetString(0), reader.GetInt32(2), reader.GetInt64(3),
                    reader.IsDBNull(4) ? string.Empty : reader.GetString(4)));
            }

            return list;
        }
    }

    /// <summary>歌手归组:(艺术家, 曲目数, 专辑数)。</summary>
    public IReadOnlyList<(string Artist, int Tracks, int Albums)> GetArtists()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT artist, COUNT(*) AS n, COUNT(DISTINCT album) AS albums
                FROM tracks WHERE artist != '' GROUP BY artist ORDER BY artist COLLATE NOCASE
                """;
            var list = new List<(string, int, int)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add((reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
            }

            return list;
        }
    }

    public IReadOnlyList<MusicTrack> GetTracksByAlbum(string albumKey)
    {
        // 归并键 = 专辑艺术家 + 换行 + 专辑名;没有换行的键(只有专辑名的旧键)按专辑名查。
        var separator = albumKey.IndexOf('\n');
        var albumArtist = separator < 0 ? string.Empty : albumKey[..separator];
        var album = separator < 0 ? albumKey : albumKey[(separator + 1)..];
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = separator < 0
                ? "SELECT * FROM tracks WHERE album = $al ORDER BY track_number, title COLLATE NOCASE"
                : """
                  SELECT * FROM tracks WHERE album_artist = $aa AND album = $al
                  ORDER BY track_number, title COLLATE NOCASE
                  """;
            if (separator >= 0)
            {
                command.Parameters.AddWithValue("$aa", albumArtist);
            }

            command.Parameters.AddWithValue("$al", album);
            return ReadTracks(command);
        }
    }

    public IReadOnlyList<MusicTrack> GetTracksByArtist(string artist)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT * FROM tracks WHERE artist = $a ORDER BY album COLLATE NOCASE, track_number";
            command.Parameters.AddWithValue("$a", artist);
            return ReadTracks(command);
        }
    }

    public long CountTracks()
    {
        lock (_gate)
        {
            using var connection = Open();
            return Count(connection, null, "SELECT COUNT(*) FROM tracks");
        }
    }

    /// <summary>曲库统计(音乐馆首页):曲目/专辑/歌手数与占用字节;空库各项为 0。</summary>
    public (long Tracks, int Albums, int Artists, long TotalBytes) GetLibraryStats()
    {
        lock (_gate)
        {
            using var connection = Open();
            var tracks = Count(connection, null, "SELECT COUNT(*) FROM tracks");
            var albums = Count(connection, null, "SELECT COUNT(DISTINCT album) FROM tracks WHERE album <> ''");
            var artists = Count(connection, null,
                "SELECT COUNT(DISTINCT CASE WHEN album_artist <> '' THEN album_artist ELSE artist END) FROM tracks WHERE artist <> '' OR album_artist <> ''");
            long bytes = 0;
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(SUM(file_size), 0) FROM tracks";
            var raw = command.ExecuteScalar();
            if (raw is long value)
            {
                bytes = value;
            }
            else if (raw != null && long.TryParse(raw.ToString(), out var parsed))
            {
                bytes = parsed;
            }

            return (tracks, (int)albums, (int)artists, bytes);
        }
    }

    /// <summary>清掉库里已不存在于磁盘的曲目(重扫后);返回清理数。</summary>
    public int PruneTracks(ISet<string> existingRelativePaths)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT file_path FROM tracks";
            var stale = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var path = reader.GetString(0);
                    if (!existingRelativePaths.Contains(path))
                    {
                        stale.Add(path);
                    }
                }
            }

            if (stale.Count == 0)
            {
                return 0;
            }

            using var delete = connection.CreateCommand();
            var ids = string.Join(",", stale.Select((_, i) => $"$id{i}"));
            delete.CommandText = $"DELETE FROM tracks WHERE file_path IN ({ids})";
            for (var i = 0; i < stale.Count; i++)
            {
                delete.Parameters.AddWithValue($"$id{i}", stale[i]);
            }

            return delete.ExecuteNonQuery();
        }
    }

    // —— 电台源与站点 ——

    public MusicSource AddSource(string name, string url, string kind = "m3u", string paramsJson = "")
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO sources (name, url, added_at, kind, params_json) VALUES ($n, $u, $at, $kind, $params)";
            var name2 = string.IsNullOrWhiteSpace(name) ? "电台源" : name.Trim();
            command.Parameters.AddWithValue("$n", name2);
            command.Parameters.AddWithValue("$u", url.Trim());
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$params", paramsJson ?? string.Empty);
            command.ExecuteNonQuery();
            return new MusicSource(LastInsertId(connection), name2, url.Trim(),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), kind, paramsJson ?? string.Empty);
        }
    }

    public IReadOnlyList<MusicSource> GetSources()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, name, url, added_at, kind, params_json FROM sources ORDER BY id";
            var list = new List<MusicSource>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                // kind/params_json 由 EnsureSchema 保证存在且 NOT NULL(建表/补列均带默认值)。
                list.Add(new MusicSource(reader.GetInt64(0), reader.GetString(1),
                    reader.GetString(2), reader.GetInt64(3), reader.GetString(4), reader.GetString(5)));
            }

            return list;
        }
    }

    public int RemoveSource(long id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM sources WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            var affected = command.ExecuteNonQuery();
            using var stations = connection.CreateCommand();
            stations.CommandText = "DELETE FROM stations WHERE source_id = $id";
            stations.Parameters.AddWithValue("$id", id);
            stations.ExecuteNonQuery();
            return affected;
        }
    }

    /// <summary>站点 upsert(按 url 去重);返回新增数。</summary>
    public int UpsertStations(IEnumerable<(string Name, string Url, string Group, long SourceId)> stations)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO stations (name, url, grp, source_id) VALUES ($n, $u, $g, $s)
                ON CONFLICT(url) DO UPDATE SET name = $n, grp = $g, source_id = $s
                """;
            var n = command.Parameters.Add("$n", SqliteType.Text);
            var u = command.Parameters.Add("$u", SqliteType.Text);
            var g = command.Parameters.Add("$g", SqliteType.Text);
            var s = command.Parameters.Add("$s", SqliteType.Integer);
            var inserted = 0;
            foreach (var (name, url, group, sourceId) in stations)
            {
                n.Value = name;
                u.Value = url;
                g.Value = group;
                s.Value = sourceId;
                var before = Count(connection, transaction,
                    "SELECT COUNT(*) FROM stations WHERE url = $u", ("$u", url));
                command.ExecuteNonQuery();
                if (before == 0)
                {
                    inserted++;
                }
            }

            transaction.Commit();
            return inserted;
        }
    }

    public IReadOnlyList<MusicStation> GetStations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            // 收藏置顶(电台日常从收藏听),其余按名排序。
            command.CommandText = """
                SELECT id, name, url, grp, source_id, favorite FROM stations
                ORDER BY favorite DESC, name COLLATE NOCASE
                """;
            return ReadStations(command);
        }
    }

    /// <summary>收藏的电台(侧栏「收藏电台」分区;收藏置顶同名序)。</summary>
    public IReadOnlyList<MusicStation> GetFavoriteStations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id, name, url, grp, source_id, favorite FROM stations
                WHERE favorite = 1 ORDER BY name COLLATE NOCASE
                """;
            return ReadStations(command);
        }
    }

    public IReadOnlyList<MusicStation> SearchStations(string query, int limit = 30)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT id, name, url, grp, source_id, favorite FROM stations
                WHERE name LIKE $q OR grp LIKE $q ORDER BY name COLLATE NOCASE LIMIT $lim
                """;
            command.Parameters.AddWithValue("$q", $"%{query}%");
            command.Parameters.AddWithValue("$lim", limit);
            return ReadStations(command);
        }
    }

    public bool SetStationFavorite(long id, bool favorite)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE stations SET favorite = $f WHERE id = $id";
            command.Parameters.AddWithValue("$f", favorite ? 1 : 0);
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery() > 0;
        }
    }

    // —— 内部 ——

    private static IReadOnlyList<MusicTrack> ReadTracks(SqliteCommand command)
    {
        var list = new List<MusicTrack>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new MusicTrack(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.GetInt64(10),
                reader.GetInt64(11) == 1,
                reader.FieldCount > 12 ? (int)reader.GetInt64(12) : 0,
                reader.FieldCount > 13 && !reader.IsDBNull(13) ? (long)reader.GetDouble(13) : 0L,
                reader.FieldCount > 14 ? reader.GetString(14) : ""));
        }

        return list;
    }

    private static IReadOnlyList<MusicStation> ReadStations(SqliteCommand command)
    {
        var list = new List<MusicStation>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new MusicStation(reader.GetInt64(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetInt64(4),
                reader.GetInt64(5) == 1));
        }

        return list;
    }

    private static long Count(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static long LastInsertId(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
