using System.Text.Json;
using CVideo.Content.Cinema;
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Cinema;

/// <summary>影院里的一部影片(剧集时一行=一集):来自本地视频文件或网盘,刮削信息可后补。</summary>
public sealed record CinemaMovie(
    string FilePath,
    string Title,
    int? Year,
    long FileSize,
    int? TmdbId,
    string? PosterPath,
    string? Overview,
    double? Rating,
    int? RuntimeMinutes,
    string Kind = "movie",
    string? SeriesTitle = null,
    int? Season = null,
    int? Episode = null,
    string? BackdropPath = null,
    string? Genres = null,
    string? CastJson = null,
    long AddedAt = 0,
    bool Favorite = false,
    string Source = "local",
    bool Want = false,
    int MyRating = 0,
    string? PosterOverride = null,
    bool ArtworkLocked = false)
{
    public bool IsSeries => Kind == "series";

    /// <summary>展示用海报:手动挑选的本地副本优先,未锁定走 TMDB/旁挂(M50)。</summary>
    public string? EffectivePoster => PosterOverride ?? PosterPath;

    /// <summary>网盘行:FilePath 是「webdav://{账号Id}/{路径}」键,播放走云缓存管线。</summary>
    public bool IsCloud => !string.Equals(Source, "local", StringComparison.Ordinal);

    /// <summary>演员表(JSON 数组 [{n,c}]),刮削后才有。</summary>
    public IReadOnlyList<TmdbCastMember> Cast =>
        string.IsNullOrEmpty(CastJson)
            ? []
            : JsonSerializer.Deserialize<List<TmdbCastMember>>(CastJson) ?? [];
}

/// <summary>
/// 影院库(每图库一套 Cinema.db):本地影片扫描入库,TMDB 补全后缓存海报与简介;
/// 剧集按 series_title 归组,剧集级海报简介冗余在每个分集行上,避免联表。
/// </summary>
public sealed class CinemaDatabase
{
    private static readonly JsonSerializerOptions CastOptions = new();

    private readonly string _dbPath;

    public CinemaDatabase(string dbPath)
    {
        _dbPath = dbPath;
        var dir = Path.GetDirectoryName(_dbPath);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        Initialize();
    }

    /// <summary>
    /// 扫描影片文件夹:递归视频文件、按文件名解析标题年份与剧集季集、新片插入旧片保留刮削状态。
    /// 旁挂 NFO(Kodi/Emby/Jellyfin 通用)优先于文件名:新片带元数据入库,已入库未匹配的行回填;
    /// 本地海报(poster.jpg/文件名-poster.jpg)与背景(fanart.jpg)探测后记为本地路径。
    /// </summary>
    public int ImportFolder(string rootFolder, CancellationToken cancellationToken = default)
    {
        var inserted = 0;
        var updated = 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        foreach (var file in Directory.EnumerateFiles(rootFolder, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsVideoFile(file))
            {
                continue;
            }

            var parsed = MovieNameParser.Parse(Path.GetFileName(file));
            var nfo = LoadNfo(file);
            var size = new FileInfo(file).Length;
            var existing = Count(connection, transaction,
                "SELECT COUNT(*) FROM movies WHERE file_path = $p", ("$p", file));
            if (existing > 0)
            {
                // 已有 TMDB 匹配的行不动;未匹配的行让 NFO 补全(纠文件名解析错漏/离线补元数据)。
                if (nfo is not null)
                {
                    updated += UpdateFromNfo(connection, transaction, file, nfo.Value);
                }

                continue;
            }

            // 文件名解析打底,NFO 逐项覆盖;分集行的 title 是分集名,series_title 才是系列名。
            var title = parsed.Title;
            var year = parsed.Year;
            var season = parsed.Season;
            var episode = parsed.Episode;
            var seriesTitle = parsed.IsSeries ? parsed.Title : null;
            string? plot = null, genres = null, castJson = null, poster = null, backdrop = null;
            double? rating = null;
            int? runtime = null, tmdbId = null;
            if (nfo is not null)
            {
                var info = nfo.Value.Info;
                title = info.Title ?? title;
                year = info.Year ?? year;
                season = info.Season ?? season;
                episode = info.Episode ?? episode;
                if (info.IsEpisode)
                {
                    seriesTitle = info.ShowTitle ?? seriesTitle ?? title;
                    title = info.Title ?? title; // 分集名。
                }
                else if (info.IsTvShow)
                {
                    seriesTitle = seriesTitle ?? title;
                }

                plot = info.Plot;
                rating = info.Rating;
                runtime = info.RuntimeMinutes;
                tmdbId = info.TmdbId;
                poster = nfo.Value.Poster;
                backdrop = nfo.Value.Backdrop;
                if (info.Genres.Count > 0)
                {
                    genres = string.Join('/', info.Genres);
                }

                if (info.Cast.Count > 0)
                {
                    castJson = System.Text.Json.JsonSerializer.Serialize(info.Cast, CastOptions);
                }
            }

            Insert(connection, transaction,
                """
                INSERT INTO movies (file_path, title, year, file_size, tmdb_id, poster_path, backdrop_path,
                                    overview, rating, runtime, genres, cast_json,
                                    kind, series_title, season, episode, added_at)
                VALUES ($p, $t, $y, $s, $id, $po, $bd, $ov, $r, $rt, $g, $c, $k, $st, $se, $ep, $at)
                """,
                ("$p", file), ("$t", title), ("$y", year?.ToString()),
                ("$s", size.ToString()), ("$id", tmdbId?.ToString()),
                ("$po", poster), ("$bd", backdrop),
                ("$ov", plot), ("$r", rating?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("$rt", runtime?.ToString()),
                ("$g", genres), ("$c", castJson),
                ("$k", seriesTitle is not null ? "series" : "movie"),
                ("$st", seriesTitle),
                ("$se", season?.ToString()), ("$ep", episode?.ToString()),
                ("$at", now.ToString()));
            inserted++;
        }

        transaction.Commit();
        return inserted + updated;
    }

    /// <summary>NFO + 本地海报探测结果;没 NFO 返回 null(本地海报随之不生效)。</summary>
    private static (CVideo.Content.Cinema.NfoInfo Info, string? Poster, string? Backdrop)? LoadNfo(string videoFile)
    {
        var nfoPath = NfoFile.FindForVideo(videoFile);
        if (nfoPath is null)
        {
            return null;
        }

        NfoInfo? info;
        try
        {
            info = NfoFile.Parse(File.ReadAllText(nfoPath));
        }
        catch (IOException)
        {
            return null;
        }

        if (info is null)
        {
            return null;
        }

        return (info, NfoFile.FindLocalPoster(videoFile), NfoFile.FindLocalBackdrop(videoFile));
    }

    /// <summary>给未匹配的存量行回填 NFO 元数据;已匹配(tmdb_id 非空)的行不动。返回受影响行数。</summary>
    private static int UpdateFromNfo(SqliteConnection connection, SqliteTransaction transaction,
        string file, (NfoInfo Info, string? Poster, string? Backdrop) nfo)
    {
        var info = nfo.Info;
        var season = info.Season;
        var episodeNo = info.Episode;
        string? seriesTitle = null;
        var title = info.Title;
        if (info.IsEpisode)
        {
            seriesTitle = info.ShowTitle ?? title;
            season = info.Season ?? season;
            episodeNo = info.Episode ?? episodeNo;
        }
        else if (info.IsTvShow)
        {
            seriesTitle = title;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE movies SET
                title        = COALESCE($t, title),
                year         = COALESCE($y, year),
                overview     = COALESCE($ov, overview),
                rating       = COALESCE($r, rating),
                runtime      = COALESCE($rt, runtime),
                genres       = COALESCE($g, genres),
                cast_json    = COALESCE($c, cast_json),
                tmdb_id      = COALESCE($id, tmdb_id),
                poster_path  = COALESCE($po, poster_path),
                backdrop_path= COALESCE($bd, backdrop_path),
                series_title = COALESCE($st, series_title),
                season       = COALESCE($se, season),
                episode      = COALESCE($ep, episode),
                kind         = CASE WHEN $st IS NOT NULL THEN 'series' ELSE kind END
            WHERE file_path = $p AND tmdb_id IS NULL
            """;
        command.Parameters.AddWithValue("$t", (object?)title ?? DBNull.Value);
        command.Parameters.AddWithValue("$y", (object?)info.Year?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$ov", (object?)info.Plot ?? DBNull.Value);
        command.Parameters.AddWithValue("$r", (object?)info.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$rt", (object?)info.RuntimeMinutes?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$g", info.Genres.Count > 0 ? string.Join('/', info.Genres) : DBNull.Value);
        command.Parameters.AddWithValue("$c", info.Cast.Count > 0
            ? System.Text.Json.JsonSerializer.Serialize(info.Cast, CastOptions) : DBNull.Value);
        command.Parameters.AddWithValue("$id", (object?)info.TmdbId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$po", (object?)nfo.Poster ?? DBNull.Value);
        command.Parameters.AddWithValue("$bd", (object?)nfo.Backdrop ?? DBNull.Value);
        command.Parameters.AddWithValue("$st", (object?)seriesTitle ?? DBNull.Value);
        command.Parameters.AddWithValue("$se", (object?)season?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$ep", (object?)episodeNo?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$p", file);
        return command.ExecuteNonQuery();
    }

    /// <summary>有 TMDB ID 但还没有海报的行(NFO 带 id 入库、离线导入):按 id 直接补详情,不走搜索。</summary>
    public IReadOnlyList<CinemaMovie> GetIdsWithoutArt(int limit = 100)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT file_path, title, year, file_size, tmdb_id, poster_path, overview, rating, runtime,
                   kind, series_title, season, episode, backdrop_path, genres, cast_json, added_at, favorite, source, want, my_rating, poster_override, artwork_locked
            FROM movies
            WHERE tmdb_id IS NOT NULL AND (poster_path IS NULL OR poster_path = '')
            ORDER BY added_at
            LIMIT $n
            """;
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var list = new List<CinemaMovie>();
        var seenSeries = new HashSet<string>();
        while (reader.Read())
        {
            var movie = ReadMovie(reader);
            if (movie.IsSeries)
            {
                var key = movie.SeriesTitle ?? movie.Title;
                if (!seenSeries.Add(key))
                {
                    continue;
                }
            }

            list.Add(movie);
        }

        return list;
    }

    /// <summary>待刮削影片(没有 TMDB ID 的),供刮削循环取用;剧集按系列去重取首集。</summary>
    public IReadOnlyList<CinemaMovie> GetUnmatched(int limit = 50)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT file_path, title, year, file_size, tmdb_id, poster_path, overview, rating, runtime,
                   kind, series_title, season, episode, backdrop_path, genres, cast_json, added_at, favorite, source, want, my_rating, poster_override, artwork_locked
            FROM movies
            WHERE tmdb_id IS NULL
            ORDER BY CASE WHEN series_title IS NOT NULL THEN 1 ELSE 0 END, title, season, episode
            LIMIT $n
            """;
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var list = new List<CinemaMovie>();
        var seenSeries = new HashSet<string>();
        while (reader.Read())
        {
            var movie = ReadMovie(reader);
            if (movie.IsSeries)
            {
                var key = movie.SeriesTitle ?? movie.Title;
                if (!seenSeries.Add(key))
                {
                    continue;
                }
            }

            list.Add(movie);
        }

        return list;
    }

    public IReadOnlyList<CinemaMovie> GetAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT file_path, title, year, file_size, tmdb_id, poster_path, overview, rating, runtime,
                   kind, series_title, season, episode, backdrop_path, genres, cast_json, added_at, favorite, source, want, my_rating, poster_override, artwork_locked
            FROM movies
            ORDER BY COALESCE(series_title, title), season, episode, title
            """;
        using var reader = command.ExecuteReader();
        var list = new List<CinemaMovie>();
        while (reader.Read())
        {
            list.Add(ReadMovie(reader));
        }

        return list;
    }

    /// <summary>把 TMDB 电影匹配结果写回影片(背景图/类型/演员一并入库)。</summary>
    public void SaveMatch(string filePath, TmdbMovieDetail detail, int tmdbId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE movies SET tmdb_id = $id, poster_path = CASE WHEN artwork_locked = 1 THEN poster_path ELSE $poster END,
                              backdrop_path = CASE WHEN artwork_locked = 1 THEN backdrop_path ELSE $backdrop END,
                              overview = $overview, rating = $rating, runtime = $runtime, title = $title,
                              genres = $genres, cast_json = $cast
            WHERE file_path = $p
            """;
        command.Parameters.AddWithValue("$id", tmdbId);
        command.Parameters.AddWithValue("$poster", detail.PosterUrl);
        command.Parameters.AddWithValue("$backdrop", detail.BackdropUrl);
        command.Parameters.AddWithValue("$overview", (object?)detail.Overview ?? DBNull.Value);
        command.Parameters.AddWithValue("$rating", detail.Rating);
        command.Parameters.AddWithValue("$runtime", detail.RuntimeMinutes);
        command.Parameters.AddWithValue("$title", detail.Title);
        command.Parameters.AddWithValue("$genres", string.Join("/", detail.Genres));
        command.Parameters.AddWithValue("$cast", JsonSerializer.Serialize(detail.Cast, CastOptions));
        command.Parameters.AddWithValue("$p", filePath);
        command.ExecuteNonQuery();
    }

    /// <summary>把 TMDB 剧集匹配写回整个系列的所有分集(系列级字段冗余在每行)。</summary>
    public int SaveTvMatch(string seriesTitle, TmdbTvDetail detail, int tmdbId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE movies SET tmdb_id = $id, poster_path = CASE WHEN artwork_locked = 1 THEN poster_path ELSE $poster END,
                              backdrop_path = CASE WHEN artwork_locked = 1 THEN backdrop_path ELSE $backdrop END,
                              overview = $overview, rating = $rating, title = $title,
                              genres = $genres, cast_json = $cast
            WHERE series_title = $st
            """;
        command.Parameters.AddWithValue("$id", tmdbId);
        command.Parameters.AddWithValue("$poster", detail.PosterUrl);
        command.Parameters.AddWithValue("$backdrop", detail.BackdropUrl);
        command.Parameters.AddWithValue("$overview", (object?)detail.Overview ?? DBNull.Value);
        command.Parameters.AddWithValue("$rating", detail.Rating);
        command.Parameters.AddWithValue("$title", detail.Title);
        command.Parameters.AddWithValue("$genres", string.Join("/", detail.Genres));
        command.Parameters.AddWithValue("$cast", JsonSerializer.Serialize(detail.Cast, CastOptions));
        command.Parameters.AddWithValue("$st", seriesTitle);
        return command.ExecuteNonQuery();
    }

    /// <summary>收藏开关。</summary>
    public void SetFavorite(string filePath, bool favorite)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE movies SET favorite = $f WHERE file_path = $p";
        command.Parameters.AddWithValue("$f", favorite ? "1" : "0");
        command.Parameters.AddWithValue("$p", filePath);
        command.ExecuteNonQuery();
    }

    /// <summary>海报手动挑选锁定(M50):本地副本路径入库并锁定;传 null 解锁恢复 TMDB 海报。</summary>
    public void SetPosterOverride(string filePath, string? overridePath)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE movies SET poster_override = $o, artwork_locked = CASE WHEN $o IS NULL THEN 0 ELSE 1 END WHERE file_path = $fp";
        command.Parameters.AddWithValue("$o", (object?)overridePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$fp", filePath);
        command.ExecuteNonQuery();
    }

    /// <summary>想看开关(剧集传首集键即整系列各集同改由调用方循环)。</summary>
    public void SetWant(string filePath, bool want)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE movies SET want = $w WHERE file_path = $p";
        command.Parameters.AddWithValue("$w", want ? "1" : "0");
        command.Parameters.AddWithValue("$p", filePath);
        command.ExecuteNonQuery();
    }

    /// <summary>个人星级 0-5(0 = 清除)。</summary>
    public void SetMyRating(string filePath, int rating)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE movies SET my_rating = $r WHERE file_path = $p";
        command.Parameters.AddWithValue("$r", Math.Clamp(rating, 0, 5));
        command.Parameters.AddWithValue("$p", filePath);
        command.ExecuteNonQuery();
    }

    /// <summary>读一批影片的想看态(file_path → want)。</summary>
    public IReadOnlyDictionary<string, bool> GetWantStates(IReadOnlyList<string> paths)
    {
        var map = new Dictionary<string, bool>();
        if (paths.Count == 0)
        {
            return map;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT file_path, want FROM movies WHERE file_path IN ({string.Join(',', paths.Select((_, i) => $"$p{i}"))})";
        for (var i = 0; i < paths.Count; i++)
        {
            command.Parameters.AddWithValue($"$p{i}", paths[i]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetString(1) == "1";
        }

        return map;
    }

    /// <summary>读一批影片的个人星级(file_path → 0-5)。</summary>
    public IReadOnlyDictionary<string, int> GetMyRatingStates(IReadOnlyList<string> paths)
    {
        var map = new Dictionary<string, int>();
        if (paths.Count == 0)
        {
            return map;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT file_path, my_rating FROM movies WHERE file_path IN ({string.Join(',', paths.Select((_, i) => $"$p{i}"))})";
        for (var i = 0; i < paths.Count; i++)
        {
            command.Parameters.AddWithValue($"$p{i}", paths[i]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = (int)reader.GetInt64(1);
        }

        return map;
    }

    /// <summary>按文件键移除影片行(本地路径或网盘云端键);返回删除行数。不动文件本体。</summary>
    public int RemoveMovie(string filePath)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM movies WHERE file_path = $p";
        command.Parameters.AddWithValue("$p", filePath);
        return command.ExecuteNonQuery();
    }

    /// <summary>清除整个系列的刮削信息(重新刮削前用);返回受影响行数。</summary>
    public int ClearSeriesMatch(string seriesTitle)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE movies SET tmdb_id = NULL, poster_path = NULL, backdrop_path = NULL, overview = NULL, "
            + "rating = NULL, genres = NULL, cast_json = NULL WHERE series_title = $st";
        command.Parameters.AddWithValue("$st", seriesTitle);
        return command.ExecuteNonQuery();
    }

    private static CinemaMovie ReadMovie(SqliteDataReader reader)
    {
        var runtime = reader.IsDBNull(8) ? null : (int?)reader.GetInt32(8);
        var rating = reader.IsDBNull(7) ? null : (double?)reader.GetDouble(7);
        var addedAt = reader.IsDBNull(16) ? 0L : reader.GetInt64(16);
        var source = reader.FieldCount > 18 && !reader.IsDBNull(18) ? reader.GetString(18) : "local";
        var want = reader.FieldCount > 19 && !reader.IsDBNull(19) && reader.GetString(19) == "1";
        var myRating = reader.FieldCount > 20 && !reader.IsDBNull(20) ? (int)reader.GetInt64(20) : 0;
        var posterOverride = reader.FieldCount > 21 && !reader.IsDBNull(21) ? reader.GetString(21) : null;
        var artworkLocked = reader.FieldCount > 22 && reader.GetInt64(22) != 0;
        return new CinemaMovie(
            reader.GetString(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : (int?)reader.GetInt32(2),
            reader.GetInt64(3),
            reader.IsDBNull(4) ? null : (int?)reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            rating, runtime,
            reader.IsDBNull(9) ? "movie" : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : (int?)reader.GetInt32(11),
            reader.IsDBNull(12) ? null : (int?)reader.GetInt32(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            addedAt,
            reader.IsDBNull(17) ? false : reader.GetString(17) == "1",
            source,
            want,
            myRating,
            posterOverride,
            artworkLocked);
    }

    private static long Count(SqliteConnection connection, SqliteTransaction transaction,
        string text, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (long)(command.ExecuteScalar() ?? 0L);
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

    private static bool IsVideoFile(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        return extension is ".mp4" or ".mkv" or ".avi" or ".mov" or ".m4v" or ".webm" or ".wmv" or ".ts";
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
            CREATE TABLE IF NOT EXISTS movies (
                file_path   TEXT PRIMARY KEY NOT NULL,
                title       TEXT NOT NULL,
                year        INTEGER,
                file_size   INTEGER NOT NULL,
                tmdb_id     INTEGER,
                poster_path TEXT,
                overview    TEXT,
                rating      REAL,
                runtime     INTEGER
            );
            """;
        command.ExecuteNonQuery();
        command.CommandText = "CREATE INDEX IF NOT EXISTS idx_movies_title ON movies(title);";
        command.ExecuteNonQuery();

        // 旧库升级:逐列补齐新字段(SQLite 无 ADD COLUMN IF NOT EXISTS)。
        var existing = new HashSet<string>();
        using (var probe = connection.CreateCommand())
        {
            probe.CommandText = "PRAGMA table_info(movies)";
            using var reader = probe.ExecuteReader();
            while (reader.Read())
            {
                existing.Add(reader.GetString(1));
            }
        }

        foreach (var (column, ddl) in new[]
                 {
                     ("kind", "ALTER TABLE movies ADD COLUMN kind TEXT NOT NULL DEFAULT 'movie'"),
                     ("series_title", "ALTER TABLE movies ADD COLUMN series_title TEXT"),
                     ("season", "ALTER TABLE movies ADD COLUMN season INTEGER"),
                     ("episode", "ALTER TABLE movies ADD COLUMN episode INTEGER"),
                     ("backdrop_path", "ALTER TABLE movies ADD COLUMN backdrop_path TEXT"),
                     ("genres", "ALTER TABLE movies ADD COLUMN genres TEXT"),
                     ("cast_json", "ALTER TABLE movies ADD COLUMN cast_json TEXT"),
                     ("added_at", "ALTER TABLE movies ADD COLUMN added_at INTEGER"),
                     ("favorite", "ALTER TABLE movies ADD COLUMN favorite TEXT NOT NULL DEFAULT '0'"),
                     ("source", "ALTER TABLE movies ADD COLUMN source TEXT NOT NULL DEFAULT 'local'"),
                     ("want", "ALTER TABLE movies ADD COLUMN want TEXT NOT NULL DEFAULT '0'"),
                     ("my_rating", "ALTER TABLE movies ADD COLUMN my_rating INTEGER NOT NULL DEFAULT 0"),
                     ("poster_override", "ALTER TABLE movies ADD COLUMN poster_override TEXT"),
                     ("artwork_locked", "ALTER TABLE movies ADD COLUMN artwork_locked INTEGER NOT NULL DEFAULT 0"),
                 })
        {
            if (!existing.Contains(column))
            {
                command.CommandText = ddl;
                command.ExecuteNonQuery();
            }
        }

        command.CommandText = "CREATE INDEX IF NOT EXISTS idx_movies_series ON movies(series_title);";
        command.ExecuteNonQuery();
    }
}
