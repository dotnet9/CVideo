using CVideo.Core.Media;
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Data;

/// <summary>一条智能相簿规则:可整体还原为查询条件。</summary>
public sealed record SmartAlbum(
    string Id,
    string Name,
    AssetKind? Kind,
    bool? Favorite,
    string? Keyword,
    string? Month,
    PhotoSort Sort,
    int? RatingMin = null,
    int? Flag = null,
    string? Label = null);


/// <summary>排序方式:七种覆盖名称/时间/尺寸/类型。</summary>
public enum PhotoSort
{
    CapturedDesc,
    CapturedAsc,
    TitleAsc,
    TitleDesc,
    SizeDesc,
    SizeAsc,
    KindAsc,
}

/// <summary>分页查询条件:类型/收藏/关键词筛选 + 排序 + 月份(yyyy-MM)+ 相簿 + 评分/旗标/色标。</summary>
public sealed record AssetQuery(
    int Offset,
    int Limit,
    AssetKind? Kind = null,
    bool? Favorite = null,
    string? Keyword = null,
    PhotoSort Sort = PhotoSort.CapturedDesc,
    string? Month = null,
    string? AlbumId = null,
    int? RatingMin = null,
    int? Flag = null,
    string? Label = null,
    bool Hidden = false,
    string? Day = null,
    long CapturedFrom = 0,
    long CapturedTo = 0);

/// <summary>
/// 图库主元数据库访问:assets 表的建表、批量对账、分页查询。
/// 查询下推 SQLite、按窗口翻页,大图库不把全量拉进内存。
/// </summary>
public sealed class MetadataStore
{
    private readonly string _dbPath;

    public MetadataStore(GalleryDatabase gallery) => _dbPath = gallery.MetadataPath;

    /// <summary>建表幂等;v0 阶段不做迁移,升列时在此追加 ALTER。</summary>
    public void Initialize()
    {
        using var connection = Open();
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS assets (
                id           TEXT PRIMARY KEY NOT NULL,
                filename     TEXT NOT NULL,
                captured_at  REAL NOT NULL,
                added_at     REAL NOT NULL,
                pixel_width  INTEGER NOT NULL,
                pixel_height INTEGER NOT NULL,
                file_size    INTEGER NOT NULL,
                kind         TEXT NOT NULL,
                deleted_at   REAL
            );
            """);
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS asset_analysis (
                asset_id    TEXT PRIMARY KEY NOT NULL,
                tags_json   TEXT NOT NULL,
                analyzed_at REAL NOT NULL
            );
            """);
        // 旧库升列:M1 的库没有 favorite / keywords 列。
        if (!ColumnExists(connection, "assets", "favorite"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN favorite INTEGER NOT NULL DEFAULT 0;");
        }

        if (!ColumnExists(connection, "assets", "keywords"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN keywords TEXT NOT NULL DEFAULT '';");
        }

        if (!ColumnExists(connection, "assets", "sha256"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN sha256 TEXT;");
        }

        // M28:评分(0-5)/旗标(0=无 1=标红)/色标(色名)。
        if (!ColumnExists(connection, "assets", "rating"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN rating INTEGER NOT NULL DEFAULT 0;");
        }

        if (!ColumnExists(connection, "assets", "flag"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN flag INTEGER NOT NULL DEFAULT 0;");
        }

        if (!ColumnExists(connection, "assets", "label"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN label TEXT NOT NULL DEFAULT '';");
        }

        // M39a:EXIF 提纯列(信息面板);重扫由扫描器回填,列可空 = 未知。
        if (!ColumnExists(connection, "assets", "camera"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN camera TEXT;");
        }

        if (!ColumnExists(connection, "assets", "lens"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN lens TEXT;");
        }

        if (!ColumnExists(connection, "assets", "aperture"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN aperture REAL;");
        }

        if (!ColumnExists(connection, "assets", "exposure"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN exposure REAL;");
        }

        if (!ColumnExists(connection, "assets", "iso"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN iso INTEGER NOT NULL DEFAULT 0;");
        }

        if (!ColumnExists(connection, "assets", "focal"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN focal REAL;");
        }

        // M39e:隐藏资产(默认浏览不可见,「已隐藏」筛选可找回;独立于回收站)。
        if (!ColumnExists(connection, "assets", "hidden"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN hidden INTEGER NOT NULL DEFAULT 0;");
        }

        // M41:GPS 坐标(十进制度,南纬/西经为负;可空 = 拍摄地未知)。
        if (!ColumnExists(connection, "assets", "geo_lat"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN geo_lat REAL;");
        }

        if (!ColumnExists(connection, "assets", "geo_lon"))
        {
            Execute(connection, "ALTER TABLE assets ADD COLUMN geo_lon REAL;");
        }

        Execute(connection, "CREATE INDEX IF NOT EXISTS idx_assets_sha ON assets(sha256);");

        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS albums (
                id              TEXT PRIMARY KEY NOT NULL,
                name            TEXT NOT NULL,
                cover_asset_id  TEXT,
                added_at        INTEGER NOT NULL
            );
            """);
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS album_assets (
                album_id TEXT NOT NULL,
                asset_id TEXT NOT NULL,
                added_at INTEGER NOT NULL,
                PRIMARY KEY (album_id, asset_id)
            );
            """);
        Execute(connection,
            """
            CREATE TABLE IF NOT EXISTS smart_albums (
                id       TEXT PRIMARY KEY NOT NULL,
                name     TEXT NOT NULL,
                kind     TEXT,
                favorite INTEGER,
                keyword  TEXT,
                month    TEXT,
                sort     TEXT NOT NULL,
                added_at INTEGER NOT NULL
            );
            """);
        Execute(connection, "CREATE INDEX IF NOT EXISTS idx_album_assets_album ON album_assets(album_id);");

        Execute(connection, "CREATE INDEX IF NOT EXISTS idx_assets_captured ON assets(captured_at);");
        Execute(connection, "CREATE INDEX IF NOT EXISTS idx_assets_deleted ON assets(deleted_at);");

        // 智能相簿规则同步支持 M28 条件(可空 = 不限);必须在建表之后升列。
        if (!ColumnExists(connection, "smart_albums", "rating_min"))
        {
            Execute(connection, "ALTER TABLE smart_albums ADD COLUMN rating_min INTEGER;");
        }

        if (!ColumnExists(connection, "smart_albums", "flag"))
        {
            Execute(connection, "ALTER TABLE smart_albums ADD COLUMN flag INTEGER;");
        }

        if (!ColumnExists(connection, "smart_albums", "label"))
        {
            Execute(connection, "ALTER TABLE smart_albums ADD COLUMN label TEXT;");
        }
    }

    /// <summary>批量对账写入:新资产插入(含可选指纹)、已有资产刷新大小与时间戳。</summary>
    public void UpsertAssets(IReadOnlyList<AssetRecord> assets)
    {
        if (assets.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO assets (id, filename, captured_at, added_at, pixel_width, pixel_height, file_size, kind, deleted_at, sha256, camera, lens, aperture, exposure, iso, focal, hidden, geo_lat, geo_lon)
            VALUES ($id, $filename, $captured, $added, $w, $h, $size, $kind, NULL, $sha, $camera, $lens, $aperture, $exposure, $iso, $focal, 0, $geoLat, $geoLon)
            ON CONFLICT(id) DO UPDATE SET
                filename     = $filename,
                captured_at  = $captured,
                pixel_width  = $w,
                pixel_height = $h,
                file_size    = $size,
                deleted_at   = NULL,
                sha256       = COALESCE($sha, sha256),
                camera       = COALESCE($camera, camera),
                lens         = COALESCE($lens, lens),
                aperture     = COALESCE($aperture, aperture),
                exposure     = COALESCE($exposure, exposure),
                iso          = CASE WHEN $iso > 0 THEN $iso ELSE iso END,
                focal        = COALESCE($focal, focal),
                geo_lat      = COALESCE($geoLat, geo_lat),
                geo_lon      = COALESCE($geoLon, geo_lon)
            """;

        var id = command.Parameters.Add("$id", SqliteType.Text);
        var filename = command.Parameters.Add("$filename", SqliteType.Text);
        var captured = command.Parameters.Add("$captured", SqliteType.Real);
        var added = command.Parameters.Add("$added", SqliteType.Real);
        var width = command.Parameters.Add("$w", SqliteType.Integer);
        var height = command.Parameters.Add("$h", SqliteType.Integer);
        var size = command.Parameters.Add("$size", SqliteType.Integer);
        var kind = command.Parameters.Add("$kind", SqliteType.Text);
        var sha = command.Parameters.Add("$sha", SqliteType.Text);
        var camera = command.Parameters.Add("$camera", SqliteType.Text);
        var lens = command.Parameters.Add("$lens", SqliteType.Text);
        var aperture = command.Parameters.Add("$aperture", SqliteType.Real);
        var exposure = command.Parameters.Add("$exposure", SqliteType.Real);
        var iso = command.Parameters.Add("$iso", SqliteType.Integer);
        var focal = command.Parameters.Add("$focal", SqliteType.Real);
        var geoLat = command.Parameters.Add("$geoLat", SqliteType.Real);
        var geoLon = command.Parameters.Add("$geoLon", SqliteType.Real);

        foreach (var asset in assets)
        {
            id.Value = asset.Id;
            filename.Value = asset.FileName;
            captured.Value = asset.CapturedAt;
            added.Value = asset.AddedAt;
            width.Value = asset.PixelWidth;
            height.Value = asset.PixelHeight;
            size.Value = asset.FileSize;
            kind.Value = asset.Kind.ToString();
            sha.Value = (object?)asset.Sha256 ?? DBNull.Value;
            camera.Value = (object?)asset.Camera ?? DBNull.Value;
            lens.Value = (object?)asset.Lens ?? DBNull.Value;
            aperture.Value = (object?)asset.Aperture ?? DBNull.Value;
            exposure.Value = (object?)asset.ExposureSeconds ?? DBNull.Value;
            iso.Value = asset.Iso;
            focal.Value = (object?)asset.FocalLengthMm ?? DBNull.Value;
            geoLat.Value = (object?)asset.GeoLat ?? DBNull.Value;
            geoLon.Value = (object?)asset.GeoLon ?? DBNull.Value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>批量软删除:扫描发现文件已消失的资产进回收站。</summary>
    public void MarkDeleted(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE assets SET deleted_at = $now WHERE id = $id AND deleted_at IS NULL";
        var now = command.Parameters.Add("$now", SqliteType.Real);
        var id = command.Parameters.Add("$id", SqliteType.Text);

        foreach (var assetId in ids)
        {
            now.Value = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            id.Value = assetId;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>按拍摄时间倒序分页(默认查询的便捷重载);deleted 资产默认不出现。</summary>
    public IReadOnlyList<AssetRecord> QueryPage(int offset, int limit) =>
        QueryPage(new AssetQuery(offset, limit));

    /// <summary>带排序与筛选的分页查询:排序 6 种、类型/收藏筛选、关键词模糊(文件名+关键词列)。</summary>
    public IReadOnlyList<AssetRecord> QueryPage(AssetQuery query)
    {
        var where = "WHERE deleted_at IS NULL";
        if (query.Kind is { } kind)
        {
            where += " AND kind = $kind";
        }

        if (query.Favorite is { } favorite)
        {
            where += $" AND favorite = {(favorite ? 1 : 0)}";
        }

        if (query.Keyword is { Length: > 0 } keyword)
        {
            where += " AND (filename LIKE $kw OR keywords LIKE $kw)";
        }

        if (query.Month is { Length: > 0 } month)
        {
            where += " AND strftime('%Y-%m', captured_at, 'unixepoch') = $month";
        }

        if (query.Day is { Length: > 0 } day)
        {
            where += " AND strftime('%Y-%m-%d', captured_at, 'unixepoch') = $day";
        }

        if (query.CapturedFrom > 0)
        {
            where += " AND captured_at >= $from";
        }

        if (query.CapturedTo > 0)
        {
            where += " AND captured_at < $to";
        }

        if (query.AlbumId is { Length: > 0 } album)
        {
            where += " AND id IN (SELECT asset_id FROM album_assets WHERE album_id = $album)";
        }

        if (query.RatingMin is { } ratingMin)
        {
            where += $" AND rating >= {ratingMin}";
        }

        if (query.Flag is { } flag)
        {
            where += $" AND flag = {flag}";
        }

        if (query.Label is { Length: > 0 } label)
        {
            where += $" AND label = '{label.Replace('\'', '_')}'";
        }

        // 隐藏资产:默认浏览不可见;Hidden=true 进「已隐藏」筛选找回。
        where += query.Hidden ? " AND hidden = 1" : " AND (hidden IS NULL OR hidden = 0)";

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT id, filename, captured_at, added_at, pixel_width, pixel_height, file_size, kind, deleted_at, favorite, sha256, rating, flag, label, camera, lens, aperture, exposure, iso, focal, hidden, geo_lat, geo_lon
            FROM assets
            {where}
            ORDER BY {SortClause(query.Sort)}
            LIMIT $limit OFFSET $offset
            """;
        if (query.Kind is { } k)
        {
            command.Parameters.AddWithValue("$kind", k.ToString());
        }

        command.Parameters.AddWithValue("$kw", $"%{query.Keyword ?? string.Empty}%");
        if (query.Month is { Length: > 0 } m)
        {
            command.Parameters.AddWithValue("$month", m);
        }

        if (query.AlbumId is { Length: > 0 } a)
        {
            command.Parameters.AddWithValue("$album", a);
        }
        if (query.Day is { Length: > 0 } dayValue)
        {
            command.Parameters.AddWithValue("$day", dayValue);
        }
        if (query.CapturedFrom > 0)
        {
            command.Parameters.AddWithValue("$from", query.CapturedFrom);
        }
        if (query.CapturedTo > 0)
        {
            command.Parameters.AddWithValue("$to", query.CapturedTo);
        }
        command.Parameters.AddWithValue("$limit", query.Limit);
        command.Parameters.AddWithValue("$offset", query.Offset);

        using var reader = command.ExecuteReader();
        var result = new List<AssetRecord>();
        while (reader.Read())
        {
            result.Add(ReadAsset(reader));
        }

        return result;
    }

    /// <summary>隐藏开关:隐藏资产退出默认浏览与体检,「已隐藏」筛选可找回(独立于回收站)。</summary>
    public void SetHidden(IReadOnlyList<string> ids, bool hidden)
    {
        if (ids.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE assets SET hidden = $v WHERE id = $id";
        var value = command.Parameters.Add("$v", SqliteType.Integer);
        var id = command.Parameters.Add("$id", SqliteType.Text);

        foreach (var assetId in ids)
        {
            value.Value = hidden ? 1 : 0;
            id.Value = assetId;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>收藏开关。</summary>
    public void SetFavorite(string id, bool favorite)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE assets SET favorite = $f WHERE id = $id";
        command.Parameters.AddWithValue("$f", favorite ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>批量设评分(0-5);返回各 id 原值(撤销还原用)。</summary>
    public IReadOnlyDictionary<string, int> SetRatings(IReadOnlyList<string> ids, int rating)
    {
        var before = GetIntStates(ids, "rating");
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
        {
            ExecuteTx(connection, transaction,
                "UPDATE assets SET rating = $v WHERE id = $id", ("$v", rating), ("$id", id));
        }

        transaction.Commit();
        return before;
    }

    /// <summary>批量设旗标(0=无 1=标红);返回原值。</summary>
    public IReadOnlyDictionary<string, int> SetFlags(IReadOnlyList<string> ids, int flag)
    {
        var before = GetIntStates(ids, "flag");
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
        {
            ExecuteTx(connection, transaction,
                "UPDATE assets SET flag = $v WHERE id = $id", ("$v", flag), ("$id", id));
        }

        transaction.Commit();
        return before;
    }

    /// <summary>批量设色标(空串 = 清除);返回原值。</summary>
    public IReadOnlyDictionary<string, string> SetLabels(IReadOnlyList<string> ids, string label)
    {
        var before = GetStringStates(ids, "label");
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
        {
            ExecuteTx(connection, transaction,
                "UPDATE assets SET label = $v WHERE id = $id", ("$v", label), ("$id", id));
        }

        transaction.Commit();
        return before;
    }

    /// <summary>读一批资产的整数列原值(撤销还原用)。</summary>
    private IReadOnlyDictionary<string, int> GetIntStates(IReadOnlyList<string> ids, string column)
    {
        var map = new Dictionary<string, int>();
        if (ids.Count == 0)
        {
            return map;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, {column} FROM assets WHERE id IN ({string.Join(',', ids.Select((_, i) => $"$p{i}"))})";
        for (var i = 0; i < ids.Count; i++)
        {
            command.Parameters.AddWithValue($"$p{i}", ids[i]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = (int)reader.GetInt64(1);
        }

        return map;
    }

    /// <summary>读一批资产的文本列原值(撤销还原用)。</summary>
    private IReadOnlyDictionary<string, string> GetStringStates(IReadOnlyList<string> ids, string column)
    {
        var map = new Dictionary<string, string>();
        if (ids.Count == 0)
        {
            return map;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, {column} FROM assets WHERE id IN ({string.Join(',', ids.Select((_, i) => $"$p{i}"))})";
        for (var i = 0; i < ids.Count; i++)
        {
            command.Parameters.AddWithValue($"$p{i}", ids[i]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetString(1);
        }

        return map;
    }

    /// <summary>读一批资产的收藏态(撤销时还原用)。</summary>
    public IReadOnlyDictionary<string, bool> GetFavoriteStates(IReadOnlyList<string> ids)
    {
        var map = new Dictionary<string, bool>();
        if (ids.Count == 0)
        {
            return map;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        var names = string.Join(',', ids.Select((_, i) => $"$id{i}"));
        command.CommandText = $"SELECT id, favorite FROM assets WHERE id IN ({names})";
        for (var i = 0; i < ids.Count; i++)
        {
            command.Parameters.AddWithValue($"$id{i}", ids[i]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetInt64(1) != 0;
        }

        return map;
    }

    /// <summary>整组覆盖关键词(撤销/重做时还原快照)。</summary>
    public void SetKeywords(string id, IReadOnlyList<string> keywords)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE assets SET keywords = $kw WHERE id = $id";
        command.Parameters.AddWithValue("$kw", string.Join(',', keywords));
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>关键词增删(逗号分隔存列);返回更新后的关键词集。</summary>
    public IReadOnlyList<string> ToggleKeyword(string id, string keyword)
    {
        var current = GetKeywords(id).ToList();
        if (current.Contains(keyword, StringComparer.OrdinalIgnoreCase))
        {
            current.RemoveAll(k => k.Equals(keyword, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            current.Add(keyword);
        }

        var joined = string.Join(',', current);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE assets SET keywords = $kw WHERE id = $id";
        command.Parameters.AddWithValue("$kw", joined);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        return current;
    }

    public IReadOnlyList<string> GetKeywords(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT keywords FROM assets WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        var value = command.ExecuteScalar() as string ?? string.Empty;
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>全部端侧分析行(场景页一次拉全,内存里挑每图最高分标签);坏行跳过。</summary>
    public IReadOnlyList<(string AssetId, string TagId, double Score)> GetAllAnalysis()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT asset_id, tags_json FROM asset_analysis";
        using var reader = command.ExecuteReader();
        var list = new List<(string AssetId, string TagId, double Score)>();
        while (reader.Read())
        {
            var assetId = reader.GetString(0);
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(reader.GetString(1));
                foreach (var tag in document.RootElement.EnumerateArray())
                {
                    var id = tag.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                    var score = tag.TryGetProperty("score", out var scoreElement)
                        && scoreElement.ValueKind == System.Text.Json.JsonValueKind.Number
                        ? scoreElement.GetDouble()
                        : 0;
                    if (id is { Length: > 0 })
                    {
                        list.Add((assetId, id, score));
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // 坏行跳过,不炸整表。
            }
        }

        return list;
    }

    /// <summary>全部可见资产的关键词列原文(逗号分隔),AI 关键词统计一次拉取不逐条查询。</summary>
    public IReadOnlyList<string> GetKeywordColumns()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT keywords FROM assets WHERE deleted_at IS NULL";
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            list.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
        }

        return list;
    }

    /// <summary>排序子句:全部可走索引或小结果集,不进内存排序。</summary>
    private static string SortClause(PhotoSort sort) => sort switch
    {
        PhotoSort.CapturedAsc => "captured_at ASC, id ASC",
        PhotoSort.TitleAsc => "filename COLLATE NOCASE ASC",
        PhotoSort.TitleDesc => "filename COLLATE NOCASE DESC",
        PhotoSort.SizeDesc => "file_size DESC",
        PhotoSort.SizeAsc => "file_size ASC",
        PhotoSort.KindAsc => "kind ASC, captured_at DESC",
        _ => "captured_at DESC, id DESC",
    };

    /// <summary>月份统计(yyyy-MM → 张数),倒序;时间轴分组数据源。</summary>
    public IReadOnlyList<(string Month, int Count)> GetMonthCounts()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT strftime('%Y-%m', captured_at, 'unixepoch') AS month, COUNT(*) AS n
            FROM assets WHERE deleted_at IS NULL AND (hidden IS NULL OR hidden = 0)
            GROUP BY month ORDER BY month DESC
            """;
        using var reader = command.ExecuteReader();
        var list = new List<(string, int)>();
        while (reader.Read())
        {
            list.Add((reader.GetString(0), reader.GetInt32(1)));
        }

        return list;
    }

    /// <summary>年计数(时间轴年卡片);排除回收站与隐藏。</summary>
    public IReadOnlyList<(string Year, int Count)> GetYearCounts()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT strftime('%Y', captured_at, 'unixepoch') AS year, COUNT(*) AS n
            FROM assets WHERE deleted_at IS NULL AND (hidden IS NULL OR hidden = 0)
            GROUP BY year ORDER BY year DESC
            """;
        using var reader = command.ExecuteReader();
        var list = new List<(string, int)>();
        while (reader.Read())
        {
            list.Add((reader.GetString(0), reader.GetInt32(1)));
        }

        return list;
    }

    /// <summary>某月内按日计数(时间轴日卡片);排除回收站与隐藏。</summary>
    public IReadOnlyList<(string Day, int Count)> GetDayCounts(string month)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT strftime('%Y-%m-%d', captured_at, 'unixepoch') AS day, COUNT(*) AS n
            FROM assets WHERE deleted_at IS NULL AND (hidden IS NULL OR hidden = 0)
              AND strftime('%Y-%m', captured_at, 'unixepoch') = $month
            GROUP BY day ORDER BY day DESC
            """;
        command.Parameters.AddWithValue("$month", month);
        using var reader = command.ExecuteReader();
        var list = new List<(string, int)>();
        while (reader.Read())
        {
            list.Add((reader.GetString(0), reader.GetInt32(1)));
        }

        return list;
    }

    /// <summary>时间轴样张:给定年/月/日(可空)范围,按拍摄时间升序返回全部资产,供等距抽帧。</summary>
    public IReadOnlyList<AssetRecord> GetTimelineSampleAssets(string? year, string? month, string? day)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = "deleted_at IS NULL AND (hidden IS NULL OR hidden = 0)";
        if (year is { Length: > 0 })
        {
            where += " AND strftime('%Y', captured_at, 'unixepoch') = $year";
        }

        if (month is { Length: > 0 })
        {
            where += " AND strftime('%Y-%m', captured_at, 'unixepoch') = $month";
        }

        if (day is { Length: > 0 })
        {
            where += " AND strftime('%Y-%m-%d', captured_at, 'unixepoch') = $day";
        }

        command.CommandText =
            $"SELECT id, filename, captured_at, added_at, pixel_width, pixel_height, file_size, kind, deleted_at, favorite, sha256 FROM assets WHERE {where} ORDER BY captured_at";
        if (year is { Length: > 0 })
        {
            command.Parameters.AddWithValue("$year", year);
        }

        if (month is { Length: > 0 })
        {
            command.Parameters.AddWithValue("$month", month);
        }

        if (day is { Length: > 0 })
        {
            command.Parameters.AddWithValue("$day", day);
        }

        using var reader = command.ExecuteReader();
        var list = new List<AssetRecord>();
        while (reader.Read())
        {
            list.Add(ReadAsset(reader));
        }

        return list;
    }

    /// <summary>建相簿;返回相簿 ID。</summary>
    public string CreateAlbum(string name)
    {
        var id = Guid.NewGuid().ToString("N");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO albums (id, name, cover_asset_id, added_at) VALUES ($id, $name, NULL, $at)";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>重命名相簿。</summary>
    public void RenameAlbum(string albumId, string name)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE albums SET name = $name WHERE id = $id";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$id", albumId);
        command.ExecuteNonQuery();
    }

    /// <summary>删除相簿(级联删成员关系;资产本身不动)。</summary>
    public void DeleteAlbum(string albumId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        ExecuteTx(connection, transaction,
            "DELETE FROM album_assets WHERE album_id = $id", ("$id", albumId));
        ExecuteTx(connection, transaction, "DELETE FROM albums WHERE id = $id", ("$id", albumId));
        transaction.Commit();
    }

    /// <summary>全部相簿,按创建顺序;Count 为成员数,Cover 为封面(未指定时首个成员)。</summary>
    public IReadOnlyList<(string Id, string Name, int Count, string? CoverAssetId)> GetAlbums()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT a.id, a.name, a.cover_asset_id,
                   (SELECT COUNT(*) FROM album_assets m WHERE m.album_id = a.id) AS n
            FROM albums a ORDER BY a.added_at
            """;
        using var reader = command.ExecuteReader();
        var list = new List<(string, string, int, string?)>();
        while (reader.Read())
        {
            list.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(3),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return list;
    }

    /// <summary>加入相簿(已存在则忽略)。</summary>
    public void AddToAlbum(string albumId, IEnumerable<string> assetIds)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var assetId in assetIds)
        {
            ExecuteTx(connection, transaction,
                "INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at) VALUES ($a, $s, $at)",
                ("$a", albumId), ("$s", assetId), ("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()));
        }

        transaction.Commit();
    }

    /// <summary>从相簿移除。</summary>
    public void RemoveFromAlbum(string albumId, IEnumerable<string> assetIds)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var assetId in assetIds)
        {
            ExecuteTx(connection, transaction,
                "DELETE FROM album_assets WHERE album_id = $a AND asset_id = $s",
                ("$a", albumId), ("$s", assetId));
        }

        transaction.Commit();
    }

    /// <summary>相簿成员(按加入顺序)。</summary>
    public IReadOnlyList<AssetRecord> GetAlbumAssets(string albumId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT a.id, a.filename, a.captured_at, a.added_at, a.pixel_width, a.pixel_height,
                   a.file_size, a.kind, a.deleted_at
            FROM album_assets m JOIN assets a ON a.id = m.asset_id
            WHERE m.album_id = $id
            ORDER BY m.added_at
            """;
        command.Parameters.AddWithValue("$id", albumId);
        using var reader = command.ExecuteReader();
        var list = new List<AssetRecord>();
        while (reader.Read())
        {
            list.Add(ReadAsset(reader));
        }

        return list;
    }

    /// <summary>指定封面。</summary>
    public void SetAlbumCover(string albumId, string assetId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE albums SET cover_asset_id = $c WHERE id = $id";
        command.Parameters.AddWithValue("$c", assetId);
        command.Parameters.AddWithValue("$id", albumId);
        command.ExecuteNonQuery();
    }

    /// <summary>创建智能相簿规则;返回 ID。</summary>
    public string CreateSmartAlbum(string name, AssetKind? kind, bool? favorite,
        string? keyword, string? month, PhotoSort sort,
        int? ratingMin = null, int? flag = null, string? label = null)
    {
        var id = Guid.NewGuid().ToString("N");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO smart_albums (id, name, kind, favorite, keyword, month, sort, rating_min, flag, label, added_at)
            VALUES ($id, $name, $kind, $fav, $kw, $month, $sort, $rmin, $flag, $label, $at)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$kind", kind?.ToString() ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$fav", favorite is null ? DBNull.Value : (favorite.Value ? 1 : 0));
        command.Parameters.AddWithValue("$kw", keyword ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$month", month ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$rmin", ratingMin ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$flag", flag ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$label", label ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$sort", sort.ToString());
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>全部智能相簿规则,按创建顺序。</summary>
    public IReadOnlyList<SmartAlbum> GetSmartAlbums()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, name, kind, favorite, keyword, month, sort, rating_min, flag, label FROM smart_albums ORDER BY added_at";
        using var reader = command.ExecuteReader();
        var list = new List<SmartAlbum>();
        while (reader.Read())
        {
            list.Add(new SmartAlbum(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : Enum.Parse<AssetKind>(reader.GetString(2)),
                reader.IsDBNull(3) ? null : reader.GetInt64(3) != 0,
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                Enum.TryParse<PhotoSort>(reader.GetString(6), out var s) ? s : PhotoSort.CapturedDesc,
                reader.IsDBNull(7) ? null : (int)reader.GetInt64(7),
                reader.IsDBNull(8) ? null : (int)reader.GetInt64(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return list;
    }

    /// <summary>删除智能相簿规则。</summary>
    public void DeleteSmartAlbum(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM smart_albums WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>智能相簿规则 → 查询条件(与图库分页同构)。</summary>
    public static AssetQuery ToQuery(SmartAlbum album, int offset, int limit) => new(
        offset, limit, album.Kind, album.Favorite, album.Keyword, album.Sort,
        string.IsNullOrEmpty(album.Month) ? null : album.Month, AlbumId: null,
        album.RatingMin, album.Flag,
        string.IsNullOrEmpty(album.Label) ? null : album.Label);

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

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $c";
        command.Parameters.AddWithValue("$c", column);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    /// <summary>全部资产 ID(含已删除),扫描对账用。</summary>
    public IReadOnlyList<string> AllIds()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM assets";
        using var reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    public int CountVisibleAssets()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM assets WHERE deleted_at IS NULL AND (hidden IS NULL OR hidden = 0)";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>
    /// 资产在「可见集按当前排序」中的序号(0 基);网格顺序与此一致,
    /// 查看器据此定位,不必把整个列表拉进内存。
    /// </summary>
    public int GetVisibleIndex(string id, PhotoSort sort = PhotoSort.CapturedDesc,
        AssetKind? kind = null, bool? favorite = null, string? keyword = null,
        string? month = null, string? albumId = null)
    {
        var where = "deleted_at IS NULL";
        if (kind is { } k)
        {
            where += $" AND kind = '{k}'";
        }

        if (favorite is { } f)
        {
            where += $" AND favorite = {(f ? 1 : 0)}";
        }

        if (keyword is { Length: > 0 } kw)
        {
            var escaped = kw.Replace("'", "''");
            where += $" AND (filename LIKE '%{escaped}%' OR keywords LIKE '%{escaped}%')";
        }

        if (albumId is { Length: > 0 } album)
        {
            where += $" AND id IN (SELECT asset_id FROM album_assets WHERE album_id = '{album}')";
        }

        if (month is { Length: > 0 } m)
        {
            where += $" AND strftime('%Y-%m', captured_at, 'unixepoch') = '{m}'";
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT idx FROM (
                SELECT id, ROW_NUMBER() OVER (ORDER BY {SortClause(sort)}) AS idx
                FROM assets
                WHERE {where}
            )
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", id);
        var value = command.ExecuteScalar();
        return value is long count ? (int)count - 1 : Convert.ToInt32(value ?? 0L);
    }

    /// <summary>可见资产计数;与查询同条件,供分页与状态行。</summary>
    public int CountVisibleAssets(AssetKind? kind = null, bool? favorite = null,
        string? keyword = null, string? albumId = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = "deleted_at IS NULL";
        if (kind is { } k)
        {
            where += $" AND kind = '{k}'";
        }

        if (favorite is { } f)
        {
            where += $" AND favorite = {(f ? 1 : 0)}";
        }

        if (keyword is { Length: > 0 } kw)
        {
            var escaped = kw.Replace("'", "''");
            where += $" AND (filename LIKE '%{escaped}%' OR keywords LIKE '%{escaped}%')";
        }

        if (albumId is { Length: > 0 } a)
        {
            where += $" AND id IN (SELECT asset_id FROM album_assets WHERE album_id = '{a}')";
        }

        command.CommandText = $"SELECT COUNT(*) FROM assets WHERE {where} AND (hidden IS NULL OR hidden = 0)";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static AssetRecord ReadAsset(SqliteDataReader reader)
    {
        var deletedAt = reader.IsDBNull(8) ? null : (double?)reader.GetDouble(8);
        var favorite = reader.FieldCount > 9 && !reader.IsDBNull(9) && reader.GetInt64(9) != 0;
        var sha = reader.FieldCount > 10 && !reader.IsDBNull(10) ? reader.GetString(10) : null;
        var rating = reader.FieldCount > 11 && !reader.IsDBNull(11) ? (int)reader.GetInt64(11) : 0;
        var flag = reader.FieldCount > 12 && !reader.IsDBNull(12) ? (int)reader.GetInt64(12) : 0;
        var label = reader.FieldCount > 13 && !reader.IsDBNull(13) ? reader.GetString(13) : string.Empty;
        var camera = reader.FieldCount > 14 && !reader.IsDBNull(14) ? reader.GetString(14) : null;
        var lens = reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetString(15) : null;
        var aperture = reader.FieldCount > 16 && !reader.IsDBNull(16) ? (double?)reader.GetDouble(16) : null;
        var exposure = reader.FieldCount > 17 && !reader.IsDBNull(17) ? (double?)reader.GetDouble(17) : null;
        var iso = reader.FieldCount > 18 ? (int)reader.GetInt64(18) : 0;
        var focal = reader.FieldCount > 19 && !reader.IsDBNull(19) ? (double?)reader.GetDouble(19) : null;
        var isHidden = reader.FieldCount > 20 && reader.GetInt64(20) != 0;
        var geoLat = reader.FieldCount > 21 && !reader.IsDBNull(21) ? (double?)reader.GetDouble(21) : null;
        var geoLon = reader.FieldCount > 22 && !reader.IsDBNull(22) ? (double?)reader.GetDouble(22) : null;
        return new AssetRecord(
            reader.GetString(0),
            reader.GetString(1),
            (long)reader.GetDouble(2),
            (long)reader.GetDouble(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetInt64(6),
            Enum.Parse<AssetKind>(reader.GetString(7)),
            deletedAt is not null,
            favorite,
            sha,
            rating,
            flag,
            label,
            camera,
            lens,
            aperture,
            exposure,
            iso,
            focal,
            isHidden,
            geoLat,
            geoLon);
    }

    /// <summary>恢复回收站里的资产(撤销删除)。</summary>
    public void RestoreDeleted(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE assets SET deleted_at = NULL WHERE id = $id AND deleted_at IS NOT NULL";
        var id = command.Parameters.Add("$id", SqliteType.Text);
        foreach (var assetId in ids)
        {
            id.Value = assetId;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>回收站张数。</summary>
    public int CountDeleted()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM assets WHERE deleted_at IS NOT NULL";
        return (int)(long)(command.ExecuteScalar() ?? 0L);
    }

    /// <summary>回收站分页:按删除时间倒序。</summary>
    public IReadOnlyList<AssetRecord> QueryDeletedPage(int offset, int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, filename, captured_at, added_at, pixel_width, pixel_height, file_size, kind, deleted_at, favorite, sha256
            FROM assets
            WHERE deleted_at IS NOT NULL
            ORDER BY deleted_at DESC
            LIMIT $limit OFFSET $offset
            """;
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var list = new List<AssetRecord>();
        while (reader.Read())
        {
            list.Add(ReadAsset(reader));
        }

        return list;
    }

    /// <summary>全部可见资产(不限分页):体检、全库统计用;记录很小,万级无压力。</summary>
    public IReadOnlyList<AssetRecord> GetVisibleAssets()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id, filename, captured_at, added_at, pixel_width, pixel_height, file_size, kind, deleted_at, favorite, sha256
            FROM assets WHERE deleted_at IS NULL AND (hidden IS NULL OR hidden = 0)
            """;
        using var reader = command.ExecuteReader();
        var list = new List<AssetRecord>();
        while (reader.Read())
        {
            list.Add(ReadAsset(reader));
        }

        return list;
    }

    /// <summary>按 ID 集合取资产,保持调用方顺序(体检分组浏览按结论排序);已删除的跳过。</summary>
    public IReadOnlyList<AssetRecord> GetAssetsByIds(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        var names = string.Join(',', ids.Select((_, i) => $"$id{i}"));
        command.CommandText =
            $"""
            SELECT id, filename, captured_at, added_at, pixel_width, pixel_height, file_size, kind, deleted_at, favorite, sha256
            FROM assets WHERE deleted_at IS NULL AND id IN ({names})
            """;
        for (var i = 0; i < ids.Count; i++)
        {
            command.Parameters.AddWithValue($"$id{i}", ids[i]);
        }

        using var reader = command.ExecuteReader();
        var byId = new Dictionary<string, AssetRecord>();
        while (reader.Read())
        {
            var asset = ReadAsset(reader);
            byId[asset.Id] = asset;
        }

        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    /// <summary>指纹查重:同指纹的未删除资产 ID;没有指纹列命中的返回 null。</summary>
    public string? FindIdBySha256(string sha256)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id FROM assets WHERE sha256 = $sha AND deleted_at IS NULL LIMIT 1";
        command.Parameters.AddWithValue("$sha", sha256);
        return command.ExecuteScalar() as string;
    }

    /// <summary>记录一批资产的 SHA-256(已有指纹不覆盖)。</summary>
    public void SetSha256(IReadOnlyList<(string Id, string Sha)> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "UPDATE assets SET sha256 = $sha WHERE id = $id AND sha256 IS NULL";
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var sha = command.Parameters.Add("$sha", SqliteType.Text);
        foreach (var (assetId, hash) in entries)
        {
            id.Value = assetId;
            sha.Value = hash;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>记录一条资产的分析结果:命中的标签 ID 与得分(JSON)。</summary>
    public void SaveAnalysis(string assetId, IReadOnlyList<(string TagId, double Score)> tags)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(tags.Select(t => new
        {
            id = t.TagId,
            score = Math.Round(t.Score, 4),
        }));

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO asset_analysis (asset_id, tags_json, analyzed_at)
            VALUES ($id, $tags, $at)
            ON CONFLICT(asset_id) DO UPDATE SET
                tags_json = $tags,
                analyzed_at = $at
            """;
        command.Parameters.AddWithValue("$id", assetId);
        command.Parameters.AddWithValue("$tags", payload);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
    }

    /// <summary>读回某资产的分析标签;未分析过返回空表。</summary>
    public IReadOnlyList<(string TagId, double Score)> GetAnalysis(string assetId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT tags_json FROM asset_analysis WHERE asset_id = $id";
        command.Parameters.AddWithValue("$id", assetId);
        var json = command.ExecuteScalar() as string;
        if (json is null)
        {
            return [];
        }

        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("id").GetString() ?? string.Empty, e.GetProperty("score").GetDouble()))
            .ToList();
    }

    /// <summary>已分析资产数;体检页展示覆盖进度用。</summary>
    public int CountAnalyzedAssets()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM asset_analysis";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>待识别照片(未写过分析、未删除、限图片),按加入时间先后。</summary>
    public IReadOnlyList<AssetRecord> GetUnanalyzedAssets(int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT a.id, a.filename, a.captured_at, a.added_at, a.pixel_width, a.pixel_height,
                   a.file_size, a.kind, a.deleted_at, a.favorite, a.sha256
            FROM assets a
            LEFT JOIN asset_analysis x ON x.asset_id = a.id
            WHERE x.asset_id IS NULL AND a.deleted_at IS NULL AND a.kind = 'Image'
            ORDER BY a.added_at
            LIMIT $n
            """;
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var list = new List<AssetRecord>();
        while (reader.Read())
        {
            list.Add(ReadAsset(reader));
        }

        return list;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string text)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        command.ExecuteNonQuery();
    }
}
