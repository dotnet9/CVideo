using System.Globalization;
using System.Text.Json;
using CVideo.Content.Ai;
using CVideo.Content.WebCatalog;
using CVideo.Infrastructure.Cinema;
using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Playback;
using CVideo.Infrastructure.Resources;
using CVideo.Infrastructure.Scanning;
using CVideo.Infrastructure.TV;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// CVideo 的 AI 工具集(85 件,目录见 AiToolCatalog):图库 36 + 影院 14 + 网络资源 10 + 电视 7 + 音乐 17。
/// 只读直通;写操作按审批档先问用户再执行。派发结果一律是 JSON 字符串,回喂给模型形成执行轨迹。
/// CMS 检索与长任务(体检/重扫)走异步;其余处理器同步直查各模块库。
/// </summary>
public sealed class AiTools(MetadataStore store, string photoRoot,
    CinemaDatabase? cinema = null, TVDatabase? tv = null,
    ResourceDatabase? resources = null,
    PlaybackProgressStore? progress = null,
    Action<string, string>? playFile = null,
    Music.MusicDatabase? music = null,
    Func<string, Task<string?>>? playLocalQueue = null,
    Func<IReadOnlyList<string>, string, Task>? playExactQueue = null,
    Func<string, Task<string>>? searchAndPlayOnline = null,
    Func<string>? queueInfo = null,
    Func<Task<string>>? queueNext = null,
    Func<Task<string>>? queuePrevious = null)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        // 本地工具链,中文保持可读(模型与执行轨迹都是自家数据,无转义注入面)。
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>CMS 直连的站外请求上限;工具调用不该挂住对话。</summary>
    private static readonly TimeSpan CmsTimeout = TimeSpan.FromSeconds(10);

    /// <summary>全部工具定义(模型看到的 schema;候选集按模式再筛)。</summary>
    public IReadOnlyList<AiToolSpec> Specs { get; } = AiToolCatalog.Build();

    /// <summary>派发一次工具调用;未知工具或参数坏掉返回错误 JSON(模型可自纠)。</summary>
    public async Task<string> DispatchAsync(string name, string argumentsJson)
    {
        JsonElement args;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            args = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Err($"参数不是合法 JSON:{Truncate(argumentsJson, 120)}");
        }

        try
        {
            switch (name)
            {
                case "search_resource":
                    return await SearchResourceAsync(args);
                case "get_resource_detail":
                    return await GetResourceDetailAsync(args);
                case "get_resource_categories":
                    return await GetResourceCategoriesAsync(args);
                case "play_resource":
                    return await PlayResourceAsync(args);
                case "bookmark_resource":
                    return await BookmarkResourceAsync(args);
                case "run_health_check":
                    return await Task.Run(RunHealthCheck);
                case "play_music":
                    return await PlayMusic(args); // 本地连播管线(playLocalQueue)是异步的
                case "play_online_music":
                    return await PlayOnlineMusicAsync(args);
                case "queue_next":
                    return queueNext is null ? Err("播放中心未就绪。") : Ok(new { result = await queueNext() });
                case "queue_previous":
                    return queuePrevious is null ? Err("播放中心未就绪。") : Ok(new { result = await queuePrevious() }); // 在线解析是异步的
                case "rescan_cinema":
                    if (cinema is null)
                    {
                        return Err("影院库未就绪。");
                    }

                    var imported = await Task.Run(() => cinema.ImportFolder(photoRoot));
                    return Ok(new { imported, hint = "重扫完成:新片入库,已匹配行不动" });
                default:
                    return DispatchSync(name, args);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException
            or HttpRequestException or TaskCanceledException or System.Net.Sockets.SocketException
            or System.IO.IOException or JsonException)
        {
            return Err($"工具执行失败:{ex.Message}");
        }
    }

    private string DispatchSync(string name, JsonElement args) => name switch
    {
        // 图库·只读
        "search_photos" => SearchPhotos(args),
        "get_stats" => GetStats(),
        "get_photo_detail" => GetPhotoDetail(args),
        "list_recent" => ListRecent(args),
        "list_favorites" => ListFavorites(args),
        "list_videos" => ListVideos(args),
        "list_months" => ListMonths(),
        "list_photos_by_month" => ListPhotosByMonth(args),
        "list_keywords" => ListKeywords(),
        "list_deleted" => ListDeleted(args),
        "list_albums" => ListAlbums(),
        "get_album_photos" => GetAlbumPhotos(args),
        "list_smart_albums" => ListSmartAlbums(),
        "preview_smart_album" => PreviewSmartAlbum(args),
        "get_analysis_tags" => GetAnalysisTags(args),
        "get_ai_progress" => GetAiProgress(),
        "find_by_sha256" => FindBySha256(args),
        "get_duplicates_report" => GetDuplicatesReport(),
        "list_large_files" => ListLargeFiles(args),
        "get_watch_history" => GetWatchHistory(),
        "get_storage_overview" => GetStorageOverview(),

        // 图库·写
        "favorite_photos" => FavoritePhotos(args),
        "tag_photos" => TagPhotos(args),
        "remove_keyword" => RemoveKeyword(args),
        "add_to_album" => AddToAlbum(args),
        "remove_from_album" => RemoveFromAlbum(args),
        "create_album" => CreateAlbum(args),
        "rename_album" => RenameAlbum(args),
        "delete_album" => DeleteAlbum(args),
        "set_album_cover" => SetAlbumCover(args),
        "create_smart_album" => CreateSmartAlbum(args),
        "delete_smart_album" => DeleteSmartAlbum(args),
        "delete_photos" => DeletePhotos(args),
        "restore_photos" => RestorePhotos(args),
        "play_media" => PlayMedia(args),

        // 影院
        "search_movies" => SearchMovies(args),
        "get_movie_detail" => GetMovieDetail(args),
        "list_series" => ListSeries(),
        "list_episodes" => ListEpisodes(args),
        "list_movies_by_genre" => ListMoviesByGenre(args),
        "list_favorite_movies" => ListFavoriteMovies(),
        "list_recent_movies" => ListRecentMovies(args),
        "get_cinema_resume" => GetCinemaResume(),
        "list_unmatched_movies" => ListUnmatchedMovies(),
        "list_missing_art" => ListMissingArt(),
        "play_episode" => PlayEpisode(args),
        "favorite_movie" => FavoriteMovie(args),
        "remove_movie_from_library" => RemoveMovieFromLibrary(args),

        // 网络资源(同步部分)
        "list_resource_sources" => ListResourceSources(),
        "list_bookmarks" => ListBookmarks(args),
        "remove_bookmark" => RemoveBookmark(args),
        "add_resource_source" => AddResourceSource(args),
        "delete_resource_source" => DeleteResourceSource(args),
        "ask_user" => AskUser(args),
        "search_music" => SearchMusic(args),
        "list_radio_stations" => ListRadioStations(args),
        "music_stats" => MusicStats(),
        "music_albums" => ListMusicAlbums(args),
        "music_artists" => ListMusicArtists(args),
        "list_favorite_tracks" => ListFavoriteTracks(),
        "toggle_favorite_music" => ToggleFavoriteMusic(args),
        "add_radio_source" => AddRadioSource(args),
        "remove_radio_source" => RemoveRadioSource(args),
        "list_music_playlists" => ListMusicPlaylists(args),
        "queue_info" => queueInfo is null ? Err("播放中心未就绪。") : Ok(new { queue = queueInfo() }),
        "create_playlist" => CreatePlaylist(args),
        "add_track_to_playlist" => AddTrackToPlaylist(args),

        // 网盘

        // 电视
        "list_playlists" => ListPlaylists(),
        "search_channels" => SearchChannels(args),
        "get_epg_now" => GetEpgNow(args),
        "list_favorite_channels" => ListFavoriteChannels(args),
        "list_recent_channels" => ListRecentChannels(args),
        "favorite_channel" => FavoriteChannel(args),
        "play_channel" => PlayChannel(args),

        _ => Err($"未知工具:{name}"),
    };

    // —— 图库·只读 ——

    private string SearchPhotos(JsonElement args)
    {
        var query = new AssetQuery(0, Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50),
            Kind: Str(args, "kind") == "Video" ? CVideo.Core.Media.AssetKind.Video
                : Str(args, "kind") == "Image" ? CVideo.Core.Media.AssetKind.Image
                : null,
            Favorite: BoolOpt(args, "favorite"),
            Keyword: Str(args, "keyword"),
            Sort: ParseSort(Str(args, "sort")),
            Month: Str(args, "month"));
        var page = store.QueryPage(query);
        var total = store.CountVisibleAssets(query.Kind, query.Favorite, query.Keyword, query.Month);
        return Ok(new
        {
            total,
            returned = page.Count,
            photos = page.Select(a => new
            {
                id = a.Id,
                filename = a.FileName,
                kind = a.Kind.ToString(),
                captured = DateTimeOffset.FromUnixTimeSeconds(a.CapturedAt).ToString("yyyy-MM-dd"),
                favorite = a.Favorite,
            }),
            hint = "路径 = 图库根目录 + id",
        });
    }

    private string GetStats()
    {
        var all = store.GetVisibleAssets();
        return Ok(new
        {
            photos = all.Count(a => a.Kind == CVideo.Core.Media.AssetKind.Image),
            videos = all.Count(a => a.Kind == CVideo.Core.Media.AssetKind.Video),
            favorites = all.Count(a => a.Favorite),
            albums = store.GetAlbums().Count,
            deleted = store.CountDeleted(),
            movies = cinema?.GetAll().Count ?? 0,
            channels = tv is not null && tv.GetPlaylists() is { Count: > 0 } playlists
                ? playlists.Sum(p => p.ChannelCount)
                : 0,
            photoRoot,
        });
    }

    private string GetPhotoDetail(JsonElement args)
    {
        var id = Str(args, "id");
        var asset = store.GetAssetsByIds([id]).FirstOrDefault();
        if (asset is null)
        {
            return Err($"没找到资产 {id}。");
        }

        return Ok(new
        {
            asset.Id,
            asset.FileName,
            kind = asset.Kind.ToString(),
            width = asset.PixelWidth,
            height = asset.PixelHeight,
            sizeBytes = asset.FileSize,
            captured = DateTimeOffset.FromUnixTimeSeconds(asset.CapturedAt).ToString("yyyy-MM-dd HH:mm"),
            added = DateTimeOffset.FromUnixTimeSeconds(asset.AddedAt).ToString("yyyy-MM-dd"),
            asset.Favorite,
            asset.Sha256,
            keywords = store.GetKeywords(id),
            path = Path.Combine(photoRoot, asset.Id),
        });
    }

    private string ListRecent(JsonElement args) => AssetList(
        store.GetVisibleAssets().OrderByDescending(a => a.AddedAt), IntOpt(args, "limit") ?? 20);

    private string ListFavorites(JsonElement args) => AssetList(
        store.GetVisibleAssets().Where(a => a.Favorite)
            .OrderByDescending(a => a.CapturedAt), IntOpt(args, "limit") ?? 20);

    private string ListVideos(JsonElement args) => AssetList(
        store.GetVisibleAssets().Where(a => a.Kind == CVideo.Core.Media.AssetKind.Video)
            .OrderByDescending(a => a.CapturedAt), IntOpt(args, "limit") ?? 20);

    private string ListMonths() => Ok(new
    {
        months = store.GetMonthCounts(),
        hint = "yyyy-MM → 张数",
    });

    private string ListPhotosByMonth(JsonElement args)
    {
        var month = Str(args, "month");
        if (month.Length == 0)
        {
            return Err("month 不能为空(yyyy-MM)。");
        }

        return Ok(AssetPayload(store.QueryPage(new AssetQuery(0, Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50),
            Month: month))));
    }

    private string ListKeywords() => Ok(new
    {
        keywords = store.GetKeywordColumns()
            .SelectMany(text => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .GroupBy(keyword => keyword, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .Take(30)
            .Select(group => new { keyword = group.Key, count = group.Count() }),
    });

    private string ListDeleted(JsonElement args) => AssetList(
        store.QueryDeletedPage(0, Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50)),
        Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50));

    private string ListAlbums() => Ok(new
    {
        albums = store.GetAlbums().Select(a => new { id = a.Id, name = a.Name, count = a.Count }),
    });

    private string GetAlbumPhotos(JsonElement args)
    {
        var album = ResolveAlbum(Str(args, "album"));
        if (album is null)
        {
            return Err($"没找到相簿「{Str(args, "album")}」。");
        }

        var limit = Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50);
        return Ok(AssetPayload(store.GetAlbumAssets(album.Value.Id).Take(limit).ToList()));
    }

    private string ListSmartAlbums() => Ok(new
    {
        smartAlbums = store.GetSmartAlbums().Select(a => new
        {
            a.Name,
            kind = a.Kind?.ToString(),
            favorite = a.Favorite,
            a.Keyword,
            a.Month,
        }),
    });

    private string PreviewSmartAlbum(JsonElement args)
    {
        var name = Str(args, "name");
        var album = store.GetSmartAlbums().FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (album is null)
        {
            return Err($"没找到智能相簿「{name}」。");
        }

        var limit = Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50);
        return Ok(AssetPayload(store.QueryPage(MetadataStore.ToQuery(album, 0, limit))));
    }

    private string GetAnalysisTags(JsonElement args)
    {
        var id = Str(args, "id");
        var tags = store.GetAnalysis(id);
        if (tags.Count == 0)
        {
            return Err($"资产 {id} 还没有端侧分析结果。");
        }

        return Ok(new
        {
            id,
            tags = tags.OrderByDescending(t => t.Score).Select(t => new { tag = t.TagId, score = Math.Round(t.Score, 3) }),
        });
    }

    private string GetAiProgress()
    {
        var analyzed = store.CountAnalyzedAssets();
        var total = store.CountVisibleAssets();
        return Ok(new
        {
            analyzed,
            total,
            remaining = total - analyzed,
            unanalyzedSample = store.GetUnanalyzedAssets(5).Select(a => a.FileName),
        });
    }

    private string FindBySha256(JsonElement args)
    {
        var sha = Str(args, "sha");
        var id = store.FindIdBySha256(sha);
        return Ok(new { sha, exists = id is not null, id });
    }

    private string GetDuplicatesReport()
    {
        var groups = store.GetVisibleAssets()
            .Where(a => a.Sha256 is not null)
            .GroupBy(a => a.Sha256!, StringComparer.Ordinal)
            .Where(group => group.Count() >= 2)
            .ToList();
        return Ok(new
        {
            duplicateGroups = groups.Count,
            items = groups.Take(10).Select(group => new
            {
                sha = group.Key[..Math.Min(12, group.Key.Length)] + "…",
                count = group.Count(),
                files = group.Select(a => a.FileName),
            }),
            hint = "全部重复组可在体检页浏览",
        });
    }

    private string ListLargeFiles(JsonElement args)
    {
        var minBytes = (long)Math.Max(1, IntOpt(args, "min_mb") ?? 100) << 20;
        var limit = Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50);
        return Ok(AssetPayload(store.GetVisibleAssets()
            .Where(a => a.FileSize >= minBytes)
            .OrderByDescending(a => a.FileSize)
            .Take(limit)
            .ToList()));
    }

    private string GetWatchHistory()
    {
        if (progress is null)
        {
            return Err("播放进度库未就绪。");
        }

        var titles = MovieTitleLookup();
        var items = progress.GetAll()
            .Where(kv => kv.Value.PositionMs >= 5_000)
            .OrderByDescending(kv => kv.Value.UpdatedAtMs)
            .Take(20)
            .Select(kv => new
            {
                key = kv.Key,
                title = titles.TryGetValue(kv.Key, out var title) ? title : Path.GetFileName(kv.Key),
                positionMin = kv.Value.PositionMs / 60_000,
                durationMin = kv.Value.DurationMs / 60_000,
                percent = kv.Value.DurationMs > 0 ? (int)(100 * kv.Value.PositionMs / kv.Value.DurationMs) : 0,
            });
        return Ok(new { items });
    }

    private string GetStorageOverview()
    {
        var all = store.GetVisibleAssets();
        var images = all.Where(a => a.Kind == CVideo.Core.Media.AssetKind.Image).ToList();
        var videos = all.Where(a => a.Kind == CVideo.Core.Media.AssetKind.Video).ToList();
        var largest = all.OrderByDescending(a => a.FileSize).FirstOrDefault();
        return Ok(new
        {
            totalBytes = all.Sum(a => a.FileSize),
            imageBytes = images.Sum(a => a.FileSize),
            imageCount = images.Count,
            videoBytes = videos.Sum(a => a.FileSize),
            videoCount = videos.Count,
            largest = largest is null ? null : new { largest.FileName, mb = largest.FileSize >> 20 },
        });
    }

    // —— 图库·写 ——

    private string FavoritePhotos(JsonElement args)
    {
        var ids = Ids(args);
        var favorite = Bool(args, "favorite");
        foreach (var id in ids)
        {
            store.SetFavorite(id, favorite);
        }

        return Ok(new { done = ids.Count, favorite });
    }

    private string TagPhotos(JsonElement args)
    {
        var ids = Ids(args);
        var keyword = Str(args, "keyword");
        if (keyword.Length == 0)
        {
            return Err("keyword 不能为空。");
        }

        foreach (var id in ids)
        {
            var keywords = store.GetKeywords(id).ToList();
            if (!keywords.Contains(keyword, StringComparer.OrdinalIgnoreCase))
            {
                keywords.Add(keyword);
            }

            store.SetKeywords(id, keywords);
        }

        return Ok(new { done = ids.Count, keyword });
    }

    private string RemoveKeyword(JsonElement args)
    {
        var ids = Ids(args);
        var keyword = Str(args, "keyword");
        if (keyword.Length == 0)
        {
            return Err("keyword 不能为空。");
        }

        var done = 0;
        foreach (var id in ids)
        {
            var current = store.GetKeywords(id);
            var keywords = current
                .Where(k => !k.Equals(keyword, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (keywords.Count != current.Count)
            {
                store.SetKeywords(id, keywords);
                done++;
            }
        }

        return Ok(new { done, keyword });
    }

    private string AddToAlbum(JsonElement args) => MutateAlbum(args, add: true);

    private string RemoveFromAlbum(JsonElement args) => MutateAlbum(args, add: false);

    private string MutateAlbum(JsonElement args, bool add)
    {
        var name = Str(args, "album");
        var ids = Ids(args);
        if (name.Length == 0)
        {
            return Err("album 不能为空。");
        }

        var albumId = store.GetAlbums().FirstOrDefault(a =>
            a.Id == name || a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Id;
        if (albumId is not { Length: > 0 })
        {
            if (!add)
            {
                return Err($"没找到相簿「{name}」。");
            }

            albumId = store.CreateAlbum(name);
        }

        if (add)
        {
            store.AddToAlbum(albumId, ids);
        }
        else
        {
            store.RemoveFromAlbum(albumId, ids);
        }

        return Ok(new { album = name, affected = ids.Count, add });
    }

    private string CreateAlbum(JsonElement args)
    {
        var name = Str(args, "name");
        if (name.Length == 0)
        {
            return Err("name 不能为空。");
        }

        var existing = store.GetAlbums().FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing.Name is not null)
        {
            return Ok(new { id = existing.Id, name, existed = true, count = existing.Count });
        }

        return Ok(new { id = store.CreateAlbum(name), name, existed = false });
    }

    private string RenameAlbum(JsonElement args)
    {
        var album = ResolveAlbum(Str(args, "album"));
        if (album is null)
        {
            return Err($"没找到相簿「{Str(args, "album")}」。");
        }

        var newName = Str(args, "new_name");
        if (newName.Length == 0)
        {
            return Err("new_name 不能为空。");
        }

        store.RenameAlbum(album.Value.Id, newName);
        return Ok(new { oldName = album.Value.Name, newName });
    }

    private string DeleteAlbum(JsonElement args)
    {
        var album = ResolveAlbum(Str(args, "album"));
        if (album is null)
        {
            return Err($"没找到相簿「{Str(args, "album")}」。");
        }

        store.DeleteAlbum(album.Value.Id);
        return Ok(new { deleted = album.Value.Name, hint = "只删相簿,资产本体不动" });
    }

    private string SetAlbumCover(JsonElement args)
    {
        var album = ResolveAlbum(Str(args, "album"));
        if (album is null)
        {
            return Err($"没找到相簿「{Str(args, "album")}」。");
        }

        var assetId = Str(args, "asset_id");
        if (store.GetAssetsByIds([assetId]).Count == 0)
        {
            return Err($"没找到资产 {assetId}。");
        }

        store.SetAlbumCover(album.Value.Id, assetId);
        return Ok(new { album = album.Value.Name, cover = assetId });
    }

    private string CreateSmartAlbum(JsonElement args)
    {
        var name = Str(args, "name");
        if (name.Length == 0)
        {
            return Err("name 不能为空。");
        }

        var kind = Str(args, "kind") == "Video" ? CVideo.Core.Media.AssetKind.Video
            : Str(args, "kind") == "Image" ? CVideo.Core.Media.AssetKind.Image
            : (CVideo.Core.Media.AssetKind?)null;
        var id = store.CreateSmartAlbum(name, kind, BoolOpt(args, "favorite"),
            NullIfEmpty(Str(args, "keyword")), NullIfEmpty(Str(args, "month")), PhotoSort.CapturedDesc);
        return Ok(new { id, name });
    }

    private string DeleteSmartAlbum(JsonElement args)
    {
        var name = Str(args, "name");
        var album = store.GetSmartAlbums().FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (album is null)
        {
            return Err($"没找到智能相簿「{name}」。");
        }

        store.DeleteSmartAlbum(album.Id);
        return Ok(new { deleted = album.Name });
    }

    private string DeletePhotos(JsonElement args)
    {
        var ids = Ids(args);
        store.MarkDeleted(ids);
        return Ok(new { deleted = ids.Count, hint = "已进回收站,可恢复" });
    }

    private string RestorePhotos(JsonElement args)
    {
        var ids = Ids(args);
        store.RestoreDeleted(ids);
        return Ok(new { restored = ids.Count });
    }

    private string RunHealthCheck()
    {
        var report = new HealthScanner(store, photoRoot).Run();
        return Ok(new
        {
            scanned = report.Scanned,
            fingerprintsAdded = report.FingerprintsAdded,
            groups = report.Groups.Select(g => new { kind = g.Kind, title = g.Title, count = g.AssetIds.Count }),
            hint = "详情到体检页按结论浏览",
        });
    }

    private string PlayMedia(JsonElement args)
    {
        var query = Str(args, "query");
        if (query.Length == 0)
        {
            return Err("query 不能为空。");
        }

        if (playFile is null)
        {
            return Err("外壳未接播放管线。");
        }

        // 先影片后照片;命中即起播(外壳统一管线,网盘键也走这里)。
        if (cinema is not null)
        {
            var movie = cinema.GetAll().FirstOrDefault(m =>
                m.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (m.SeriesTitle ?? "").Contains(query, StringComparison.OrdinalIgnoreCase));
            if (movie is not null)
            {
                var title = movie.IsSeries ? movie.SeriesTitle ?? movie.Title : movie.Title;
                playFile(title, movie.FilePath);
                return Ok(new { played = title, file = movie.FilePath });
            }
        }

        // 只匹配视频资产(图片不进播放器)。
        var photo = store.QueryPage(new AssetQuery(0, 1,
            Kind: CVideo.Core.Media.AssetKind.Video,
            Keyword: query)).FirstOrDefault();
        if (photo is not null)
        {
            playFile(photo.FileName, Path.Combine(photoRoot, photo.Id));
            return Ok(new { played = photo.FileName, file = photo.Id });
        }

        return Err($"没找到匹配「{query}」的影片或照片。");
    }

    // —— 影院·只读 ——

    private string SearchMovies(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var query = Str(args, "query");
        var all = cinema.GetAll();
        var results = MatchMovies(all, query)
            .GroupBy(m => m.IsSeries ? m.SeriesTitle ?? m.Title : m.Title)
            .Select(g => g.First())
            .Take(10)
            .ToList();
        return Ok(new
        {
            total = results.Count,
            movies = results.Select(m => new
            {
                title = m.IsSeries ? m.SeriesTitle ?? m.Title : m.Title,
                year = m.Year,
                rating = m.Rating,
                series = m.IsSeries,
                episodes = all.Count(x =>
                    (x.SeriesTitle ?? x.Title) == (m.IsSeries ? m.SeriesTitle ?? m.Title : m.Title)),
                file = m.FilePath,
                cloud = m.IsCloud,
            }),
            hint = "file 是播放键:本地为路径,网盘为云端键,play_media 直接用",
        });
    }

    private string GetMovieDetail(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var movie = MatchMovies(cinema.GetAll(), Str(args, "query")).FirstOrDefault();
        if (movie is null)
        {
            return Err($"没找到匹配「{Str(args, "query")}」的影片。");
        }

        object? episodes = null;
        if (movie.IsSeries)
        {
            episodes = cinema.GetAll()
                .Where(x => (x.SeriesTitle ?? x.Title) == (movie.SeriesTitle ?? movie.Title))
                .OrderBy(x => x.Season ?? 0).ThenBy(x => x.Episode ?? 0)
                .Select(x => new { season = x.Season, episode = x.Episode, title = x.Title, file = x.FilePath });
        }
        return Ok(new
        {
            title = movie.IsSeries ? movie.SeriesTitle ?? movie.Title : movie.Title,
            episodeTitle = movie.IsSeries ? movie.Title : null,
            movie.Year,
            movie.Rating,
            runtimeMin = movie.RuntimeMinutes,
            genres = movie.Genres,
            overview = movie.Overview,
            cast = movie.Cast.Take(8).Select(c => c.Name),
            tmdbId = movie.TmdbId,
            movie.Favorite,
            file = movie.FilePath,
            cloud = movie.IsCloud,
            episodes,
        });
    }

    private string ListSeries()
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        return Ok(new
        {
            series = cinema.GetAll().Where(m => m.IsSeries)
                .GroupBy(m => m.SeriesTitle ?? m.Title)
                .Select(g => new
                {
                    title = g.Key,
                    episodes = g.Count(),
                    year = g.First().Year,
                    rating = g.First().Rating,
                })
                .OrderBy(s => s.title)
                .Take(50),
        });
    }

    private string ListEpisodes(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var rows = MatchMovies(cinema.GetAll(), Str(args, "series"))
            .Where(m => m.IsSeries)
            .OrderBy(m => m.Season ?? 0).ThenBy(m => m.Episode ?? 0)
            .ToList();
        if (rows.Count == 0)
        {
            return Err($"没找到剧集「{Str(args, "series")}」。");
        }

        return Ok(new
        {
            series = rows[0].SeriesTitle ?? rows[0].Title,
            total = rows.Count,
            episodes = rows.Select(m => new
            {
                season = m.Season,
                episode = m.Episode,
                title = m.Title,
                file = m.FilePath,
            }),
        });
    }

    private string ListMoviesByGenre(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var genre = Str(args, "genre");
        var limit = Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50);
        return Ok(new
        {
            movies = cinema.GetAll()
                .Where(m => !m.IsSeries && (m.Genres ?? "").Contains(genre, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.Rating ?? 0)
                .Take(limit)
                .Select(m => new { m.Title, m.Year, m.Rating, m.Genres }),
        });
    }

    private string ListFavoriteMovies()
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        return Ok(new
        {
            movies = cinema.GetAll().Where(m => m.Favorite)
                .Select(m => new
                {
                    title = m.IsSeries ? m.SeriesTitle ?? m.Title : m.Title,
                    m.Year,
                    m.Rating,
                    file = m.FilePath,
                })
                .Take(50),
        });
    }

    private string ListRecentMovies(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var limit = Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 50);
        return Ok(new
        {
            movies = cinema.GetAll()
                .OrderByDescending(m => m.AddedAt)
                .Take(limit)
                .Select(m => new
                {
                    title = m.IsSeries ? $"{m.SeriesTitle ?? m.Title} S{m.Season}E{m.Episode}" : m.Title,
                    m.Year,
                    added = m.AddedAt > 0
                        ? DateTimeOffset.FromUnixTimeMilliseconds(m.AddedAt).ToString("yyyy-MM-dd")
                        : null,
                    file = m.FilePath,
                }),
        });
    }

    private string GetCinemaResume()
    {
        if (cinema is null || progress is null)
        {
            return Err("影院或进度库未就绪。");
        }

        var files = cinema.GetAll().Select(m => m.FilePath).ToHashSet();
        var titles = MovieTitleLookup();
        var items = progress.GetAll()
            .Where(kv => files.Contains(kv.Key) && kv.Value.PositionMs >= 5_000)
            .OrderByDescending(kv => kv.Value.UpdatedAtMs)
            .Take(20)
            .Select(kv => new
            {
                file = kv.Key,
                title = titles.TryGetValue(kv.Key, out var title) ? title : Path.GetFileName(kv.Key),
                percent = kv.Value.DurationMs > 0 ? (int)(100 * kv.Value.PositionMs / kv.Value.DurationMs) : 0,
            });
        return Ok(new { items });
    }

    private string ListUnmatchedMovies()
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        return Ok(new
        {
            movies = cinema.GetUnmatched(50).Select(m => new { m.Title, m.Year, file = m.FilePath }),
        });
    }

    private string ListMissingArt()
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        return Ok(new
        {
            movies = cinema.GetIdsWithoutArt().Select(m => new { m.Title, m.Year, file = m.FilePath }),
            hint = "补全走影院详情页刮削",
        });
    }

    // —— 影院·写 ——

    private string PlayEpisode(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        if (playFile is null)
        {
            return Err("外壳未接播放管线。");
        }

        var rows = MatchMovies(cinema.GetAll(), Str(args, "series"))
            .Where(m => m.IsSeries)
            .ToList();
        var season = IntOpt(args, "season");
        var episode = IntOpt(args, "episode");
        if (season is { } s)
        {
            rows = rows.Where(m => (m.Season ?? 1) == s).ToList();
        }

        if (episode is { } e)
        {
            rows = rows.Where(m => (m.Episode ?? 1) == e).ToList();
        }

        var pick = rows.OrderBy(m => m.Season ?? 0).ThenBy(m => m.Episode ?? 0).FirstOrDefault();
        if (pick is null)
        {
            return Err($"没找到匹配「{Str(args, "series")}」的分集。");
        }

        var title = pick.IsSeries ? $"{pick.SeriesTitle ?? pick.Title} S{pick.Season}E{pick.Episode}" : pick.Title;
        playFile(title, pick.FilePath);
        return Ok(new { played = title, file = pick.FilePath });
    }

    private string FavoriteMovie(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var movie = MatchMovies(cinema.GetAll(), Str(args, "query")).FirstOrDefault();
        if (movie is null)
        {
            return Err($"没找到匹配「{Str(args, "query")}」的影片。");
        }

        var favorite = Bool(args, "favorite");
        cinema.SetFavorite(movie.FilePath, favorite);
        return Ok(new { movie = movie.Title, favorite });
    }

    private string RemoveMovieFromLibrary(JsonElement args)
    {
        if (cinema is null)
        {
            return Err("影院库未就绪。");
        }

        var query = Str(args, "query");
        if (query.Length == 0)
        {
            return Err("query 不能为空(标题或文件键)。");
        }

        var all = cinema.GetAll();
        var rows = all.Where(m => m.FilePath == query).ToList();
        if (rows.Count == 0)
        {
            rows = MatchMovies(all, query).ToList();
            if (Bool(args, "series") && rows.Count > 0)
            {
                var seriesTitle = rows[0].SeriesTitle ?? rows[0].Title;
                rows = all.Where(m => (m.SeriesTitle ?? m.Title) == seriesTitle).ToList();
            }
            else
            {
                rows = rows.Take(1).ToList();
            }
        }

        if (rows.Count == 0)
        {
            return Err($"没找到匹配「{query}」的影片行。");
        }

        var removed = rows.Sum(row => cinema.RemoveMovie(row.FilePath));
        return Ok(new { removed, titles = rows.Select(r => r.Title).Take(20) });
    }

    // —— 网络资源 ——

    private string ListResourceSources() => resources is null
        ? Err("网络资源模块未就绪。")
        : Ok(new { sources = resources.GetSources().Select(s => new { s.Id, s.Name, s.ApiUrl }) });

    private async Task<string> SearchResourceAsync(JsonElement args)
    {
        var (source, error) = RequireSource(args);
        if (source is null)
        {
            return Err(error);
        }

        var query = Str(args, "query");
        if (query.Length == 0)
        {
            return Err("query 不能为空。");
        }

        var page = Math.Max(1, IntOpt(args, "page") ?? 1);
        using var cts = new CancellationTokenSource(CmsTimeout);
        var result = await new MacCMSCatalogProvider().SearchAsync(
            CmsCatalogSource.Of(source), query, page, cts.Token);
        return Ok(new
        {
            source = source.Name,
            page = result.Page,
            pageCount = result.TotalPages,
            total = result.TotalCount,
            items = result.Items.Take(20).Select(v => new
            {
                vodId = v.Id,
                name = v.Title,
                pic = v.CoverUrl,
                remark = v.Remark,
                year = v.Year,
                category = v.CategoryName,
            }),
        });
    }

    private async Task<string> GetResourceDetailAsync(JsonElement args)
    {
        var (source, error) = RequireSource(args);
        if (source is null)
        {
            return Err(error);
        }

        var vodId = ResourceId(args);
        if (vodId.Length == 0)
        {
            return Err("vod_id 不能为空。");
        }

        using var cts = new CancellationTokenSource(CmsTimeout);
        var detail = await new MacCMSCatalogProvider().DetailAsync(CmsCatalogSource.Of(source), vodId, cts.Token);
        return Ok(new
        {
            vodId = detail.Item.Id,
            name = detail.Item.Title,
            pic = detail.Item.CoverUrl,
            remark = detail.Item.Remark,
            category = detail.Meta?.CategoryName,
            detail.Meta?.Year,
            detail.Meta?.Area,
            detail.Meta?.Director,
            detail.Meta?.Actors,
            detail.Meta?.Overview,
            detail.Meta?.Rating,
            playGroups = detail.AllLines.Select(line => new
            {
                group = line.Name,
                count = line.Episodes.Count,
                episodes = line.Episodes.Take(60).Select(e => e.Title),
            }),
        });
    }

    private async Task<string> GetResourceCategoriesAsync(JsonElement args)
    {
        var (source, error) = RequireSource(args);
        if (source is null)
        {
            return Err(error);
        }

        using var cts = new CancellationTokenSource(CmsTimeout);
        var categories = await new MacCMSCatalogProvider().CategoriesAsync(CmsCatalogSource.Of(source), cts.Token);
        return Ok(new
        {
            source = source.Name,
            categories = categories.Select(c => new { id = c.Id, name = c.Name }),
        });
    }

    private async Task<string> PlayResourceAsync(JsonElement args)
    {
        var (source, error) = RequireSource(args);
        if (source is null)
        {
            return Err(error);
        }

        if (playFile is null)
        {
            return Err("外壳未接播放管线。");
        }

        var vodId = ResourceId(args);
        if (vodId.Length == 0)
        {
            return Err("vod_id 不能为空。");
        }

        using var cts = new CancellationTokenSource(CmsTimeout);
        WCDetail detail;
        try
        {
            detail = await new MacCMSCatalogProvider().DetailAsync(CmsCatalogSource.Of(source), vodId, cts.Token);
        }
        catch (CatalogNotFoundException)
        {
            return Err($"站点没有资源 {vodId} 的详情。");
        }

        var episodes = detail.AllLines.FirstOrDefault()?.Episodes ?? [];
        if (episodes.Count == 0)
        {
            return Err($"资源 {detail.Item.Title} 没有播放地址。");
        }

        var episodeKey = Str(args, "episode");
        WCEpisode pick;
        if (episodeKey.Length == 0)
        {
            pick = episodes[0];
        }
        else if (int.TryParse(episodeKey, out var index))
        {
            pick = episodes[Math.Clamp(index - 1, 0, episodes.Count - 1)];
        }
        else
        {
            pick = episodes.FirstOrDefault(e => e.Title.Contains(episodeKey, StringComparison.OrdinalIgnoreCase))
                ?? episodes[0];
        }

        playFile($"{detail.Item.Title}·{pick.Title}", pick.PageUrl);
        return Ok(new { played = $"{detail.Item.Title}·{pick.Title}", source = source.Name });
    }

    private async Task<string> BookmarkResourceAsync(JsonElement args)
    {
        var (source, error) = RequireSource(args);
        if (source is null)
        {
            return Err(error);
        }

        var vodId = IntOpt(args, "vod_id");
        if (vodId is null)
        {
            return Err("vod_id 不能为空。");
        }

        var name = Str(args, "name");
        string? pic = null;
        string? remarks = null;
        if (name.Length == 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(CmsTimeout);
                var detail = await new MacCMSCatalogProvider().DetailAsync(
                    CmsCatalogSource.Of(source), vodId.Value.ToString(), cts.Token);
                name = detail.Item.Title;
                pic = detail.Item.CoverUrl;
                remarks = detail.Item.Remark;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CatalogHttpException)
            {
                name = $"资源{vodId}";
            }
        }

        resources!.AddBookmark(source.Id, source.Name, vodId.Value, name, pic, remarks);
        return Ok(new { bookmarked = name, source = source.Name });
    }

    private string ListBookmarks(JsonElement args) => resources is null
        ? Err("网络资源模块未就绪。")
        : Ok(new
        {
            bookmarks = resources.GetBookmarks(Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 100))
                .Select(b => new
                {
                    source = b.SourceName,
                    vodId = b.VodId,
                    b.Name,
                    b.Remarks,
                    added = DateTimeOffset.FromUnixTimeMilliseconds(b.AddedAt).ToString("yyyy-MM-dd"),
                }),
        });

    private string RemoveBookmark(JsonElement args)
    {
        if (resources is null)
        {
            return Err("网络资源模块未就绪。");
        }

        var vodId = IntOpt(args, "vod_id");
        if (vodId is null)
        {
            return Err("vod_id 不能为空。");
        }

        var source = ResolveSource(args);
        if (source is null)
        {
            return Err("没有可用站点源;书签按站点+资源 ID 定位。");
        }

        return Ok(new { removed = resources.RemoveBookmark(source.Id, vodId.Value), source = source.Name });
    }

    private string AddResourceSource(JsonElement args)
    {
        if (resources is null)
        {
            return Err("网络资源模块未就绪。");
        }

        var name = Str(args, "name");
        var apiUrl = Str(args, "api_url");
        if (name.Length == 0 || apiUrl.Length == 0)
        {
            return Err("name 与 api_url 都不能为空。");
        }

        return Ok(new { id = resources.AddSource(name, apiUrl), name });
    }

    private string DeleteResourceSource(JsonElement args)
    {
        if (resources is null)
        {
            return Err("网络资源模块未就绪。");
        }

        var key = Str(args, "source");
        var source = resources.GetSources().FirstOrDefault(s => s.Id == key)
            ?? resources.GetSources().FirstOrDefault(s => s.Name.Contains(key, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return Err($"没找到站点「{key}」。");
        }

        resources.DeleteSource(source.Id);
        return Ok(new { deleted = source.Name });
    }

    // —— 控制:ask_user 直通(助手循环会在派发前拦截并暂停问卡;MCP 直调给可读回执) ——

    private string AskUser(JsonElement args)
    {
        var question = Str(args, "question");
        if (question.Length == 0)
        {
            return Err("question 不能为空。");
        }

        var options = new List<string>();
        if (args.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
        {
            options = opts.EnumerateArray().Select(o => o.GetString() ?? string.Empty)
                .Where(o => o.Length > 0).Take(4).ToList();
        }

        return Ok(new { asked = question, options, hint = "等待用户点选或自由回答" });
    }

    // —— 音乐 ——

    private string SearchMusic(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var query = Str(args, "query");
        var limit = IntOpt(args, "limit") ?? 20;
        var hits = music.SearchTracks(query, limit);
        return Ok(new
        {
            total = hits.Count,
            tracks = hits.Select(t => new
            {
                file = t.FilePath,
                title = t.Title,
                artist = t.Artist,
                album = t.Album,
                duration_ms = t.DurationMs,
                favorite = t.Favorite,
            }),
        });
    }

    private string ListRadioStations(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var query = Str(args, "query");
        var limit = IntOpt(args, "limit") ?? 30;
        var hits = query.Length == 0
            ? music.GetStations().Take(limit).ToList()
            : music.SearchStations(query, limit);
        return Ok(new
        {
            total = hits.Count,
            stations = hits.Select(st => new
            {
                id = st.Id,
                name = st.Name,
                url = st.Url,
                group = st.Group,
                favorite = st.Favorite,
            }),
        });
    }

    private string MusicStats()
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var sources = music.GetSources();
        return Ok(new
        {
            tracks = music.CountTracks(),
            albums = music.GetAlbums().Count,
            artists = music.GetArtists().Count,
            favorites = music.GetFavoriteTracks().Count,
            radio_sources = sources.Count,
            radio_stations = music.GetStations().Count,
        });
    }

    private string ListMusicAlbums(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var limit = IntOpt(args, "limit") ?? 30;
        var albums = music.GetAlbums().Take(limit);
        return Ok(new
        {
            total = albums.Count(),
            albums = albums.Select(a => new
            {
                album = a.Album,
                artist = a.Artist,
                tracks = a.Tracks,
                duration_ms = a.DurationMs,
                key = a.AlbumKey.Replace("\n", " / "),
            }),
        });
    }

    private string ListMusicArtists(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var limit = IntOpt(args, "limit") ?? 30;
        var artists = music.GetArtists().Take(limit);
        return Ok(new
        {
            total = artists.Count(),
            artists = artists.Select(a => new
            {
                name = a.Artist,
                tracks = a.Tracks,
                albums = a.Albums,
            }),
        });
    }

    private string ListFavoriteTracks()
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var favorites = music.GetFavoriteTracks();
        return Ok(new
        {
            total = favorites.Count,
            tracks = favorites.Select(t => new
            {
                file = t.FilePath,
                title = t.Title,
                artist = t.Artist,
                album = t.Album,
            }),
        });
    }

    private async Task<string> PlayMusic(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        // 给了 file(结果卡上的「播放」键)就是精确一首:不走关键词整列连播。
        var file = Str(args, "file");
        if (file.Length > 0)
        {
            return await PlayExactAsync(args, file);
        }

        var query = Str(args, "query");
        if (query.Length == 0)
        {
            return Err("query 与 file 至少给一个。");
        }

        // M93:接线了本地连播管线时,整列命中入队从最优先命中起播(QQ 音乐式连播)。
        if (playLocalQueue is not null)
        {
            var message = await playLocalQueue(query);
            if (message is not null)
            {
                return Ok(new { played = query, kind = "queue", note = message });
            }
        }

        var hit = music.SearchTracks(query, 1).FirstOrDefault();
        if (hit is null)
        {
            // 曲库没命中再试电台站点。
            var station = music.SearchStations(query, 1).FirstOrDefault();
            if (station is null)
            {
                return Err($"没找到与「{query}」匹配的曲目或电台。");
            }

            playFile?.Invoke(station.Name, station.Url);
            return Ok(new { played = station.Name, kind = "station", url = station.Url });
        }

        playFile?.Invoke(hit.Title, hit.FilePath);
        return Ok(new { played = hit.Title, artist = hit.Artist, file = hit.FilePath });
    }

    /// <summary>
    /// 精确播放(M134):file 是要起播的那一首(search_music / list_favorite_tracks 返回的路径);
    /// queue 是整列(同一次返回里的 file,按给定顺序),整列入队、从 file 起播——没给 queue、或 queue 里没有 file,file 排在最前。
    /// </summary>
    private async Task<string> PlayExactAsync(JsonElement args, string file)
    {
        var start = music!.FindTrack(file);
        if (start is null)
        {
            return Err($"曲库里没有路径为「{file}」的曲目。");
        }

        var queue = new List<string>();
        if (args.TryGetProperty("queue", out var listed) && listed.ValueKind == JsonValueKind.Array)
        {
            // 同列的曲目按给定顺序整列入队;不在曲库里的路径、重复的路径跳过。
            foreach (var entry in listed.EnumerateArray())
            {
                var path = entry.ValueKind == JsonValueKind.String ? entry.GetString() ?? string.Empty : string.Empty;
                if (path.Length > 0 && queue.IndexOf(path) < 0 && music.FindTrack(path) is not null)
                {
                    queue.Add(path);
                }
            }
        }

        if (queue.IndexOf(file) < 0)
        {
            queue.Insert(0, file);
        }

        if (playExactQueue is null)
        {
            playFile?.Invoke(start.Title, start.FilePath); // 外壳没接整列管线:退到只播这一首
        }
        else
        {
            await playExactQueue(queue, file);
        }

        return Ok(new { played = start.Title, artist = start.Artist, file = start.FilePath, queued = queue.Count });
    }

    /// <summary>歌单列表(AI 工具,M93):名称与曲目数。</summary>
    private string ListMusicPlaylists(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var limit = IntOpt(args, "limit") ?? 30;
        var all = music.GetPlaylists();
        return Ok(new
        {
            total = all.Count,
            playlists = all.Take(limit).Select(p => new { id = p.Id, name = p.Name, tracks = p.TrackCount }),
        });
    }

    /// <summary>建歌单并收歌(AI 工具,M93):from=most-played/favorites,覆盖欢迎案例「整理最常听」。</summary>
    private string CreatePlaylist(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var name = Str(args, "name");
        if (name.Length == 0)
        {
            return Err("name 不能为空。");
        }

        if (music.GetPlaylists().Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))
        {
            return Err($"歌单「{name}」已存在,收歌请用 add_track_to_playlist。");
        }

        var from = Str(args, "from");
        var limit = Math.Clamp(IntOpt(args, "limit") ?? 20, 1, 100);
        var byFavorites = from.Equals("favorites", StringComparison.OrdinalIgnoreCase);
        var tracks = byFavorites
            ? music.GetFavoriteTracks().Take(limit).ToList()
            : music.GetMostPlayed(limit).ToList();
        var created = music.CreatePlaylist(name);
        if (tracks.Count > 0)
        {
            music.AddTracksToPlaylist(created.Id, tracks.Select(t => t.FilePath));
        }

        return Ok(new
        {
            id = created.Id,
            name = created.Name,
            added = tracks.Count,
            source = tracks.Count == 0 ? "empty" : byFavorites ? "favorites" : "most-played",
        });
    }

    /// <summary>按关键词收歌进歌单(AI 工具,M93;歌单名精确优先,退含匹配)。</summary>
    private string AddTrackToPlaylist(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var query = Str(args, "query");
        var name = Str(args, "name");
        if (query.Length == 0 || name.Length == 0)
        {
            return Err("query 与 name 不能为空。");
        }

        var playlist = music.GetPlaylists().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))
            ?? music.GetPlaylists().FirstOrDefault(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (playlist is null)
        {
            return Err($"没找到歌单「{name}」,可先 list_playlists 查看。");
        }

        var limit = Math.Clamp(IntOpt(args, "limit") ?? 3, 1, 20);
        var hits = music.SearchTracks(query, limit).ToList();
        if (hits.Count == 0)
        {
            return Err($"没找到与「{query}」匹配的曲目。");
        }

        music.AddTracksToPlaylist(playlist.Id, hits.Select(t => t.FilePath));
        return Ok(new
        {
            playlist = playlist.Name,
            added = hits.Count,
            titles = hits.Select(t => t.Title).Take(10),
        });
    }

    /// <summary>在线搜歌连播(AI 工具,M93):管线在音乐模块(解析直链/连播由播放中心承担)。</summary>
    private async Task<string> PlayOnlineMusicAsync(JsonElement args)
    {
        var query = Str(args, "query");
        if (query.Length == 0)
        {
            return Err("query 不能为空。");
        }

        if (searchAndPlayOnline is null)
        {
            return Err("在线搜歌源未就绪:先在「在线电台」添加搜歌音源。");
        }

        var message = await searchAndPlayOnline(query);
        return Ok(new { result = message });
    }

    private string ToggleFavoriteMusic(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var query = Str(args, "query");
        var hits = music.SearchTracks(query, 10).ToList();
        if (hits.Count == 0)
        {
            return Err($"没找到与「{query}」匹配的曲目。");
        }

        var makeFavorite = hits.Any(t => !t.Favorite);
        var (_, changed) = music.SetTracksFavorite(
            hits.Select(t => t.FilePath).ToList(), makeFavorite);
        return Ok(new
        {
            favorite = makeFavorite,
            changed,
            titles = hits.Select(t => t.Title).Take(10),
        });
    }

    private string AddRadioSource(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var name = Str(args, "name");
        var url = Str(args, "url");
        if (url.Length == 0)
        {
            return Err("url 不能为空(M3U 地址)。");
        }

        var source = music.AddSource(name, url);
        return Ok(new { id = source.Id, name = source.Name, url = source.Url,
            hint = "站点列表在音乐页「电台」里重拉后可见" });
    }

    private string RemoveRadioSource(JsonElement args)
    {
        if (music is null)
        {
            return Err("音乐模块未就绪。");
        }

        var key = Str(args, "name");
        var source = music.GetSources().FirstOrDefault(s => s.Id.ToString() == key)
            ?? music.GetSources().FirstOrDefault(s => s.Name.Contains(key, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return Err($"没找到电台源「{key}」。");
        }

        music.RemoveSource(source.Id);
        return Ok(new { removed = source.Name });
    }

    // —— 电视 ——

    private string ListPlaylists() => tv is null
        ? Err("电视库未就绪。")
        : Ok(new
        {
            playlists = tv.GetPlaylists().Select(p => new
            {
                p.Id,
                p.Name,
                p.ChannelCount,
                epg = p.EpgUrl,
            }),
        });

    private string SearchChannels(JsonElement args)
    {
        if (tv is null || tv.GetPlaylists() is not { Count: > 0 } playlists)
        {
            return Err("电视库没有播放列表。");
        }

        var query = Str(args, "query");
        var limit = Math.Clamp(IntOpt(args, "limit") ?? 10, 1, 50);
        var channels = playlists
            .SelectMany(p => tv.GetChannels(p.Id))
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (c.GroupTitle ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .ToList();
        return Ok(new
        {
            total = channels.Count,
            channels = channels.Select(c => new
            {
                name = c.Name,
                group = c.GroupTitle,
                url = c.Url,
                favorite = c.Favorite,
                catchupDays = c.CatchUpDays,
            }),
        });
    }

    private string GetEpgNow(JsonElement args)
    {
        if (tv is null || tv.GetPlaylists() is not { Count: > 0 } playlists)
        {
            return Err("电视库没有播放列表。");
        }

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var channelQuery = Str(args, "channel");
        if (channelQuery.Length > 0)
        {
            var hit = FindChannel(channelQuery);
            if (hit is null)
            {
                return Err($"没找到频道「{channelQuery}」。");
            }

            var around = tv.GetAround(hit.Value.Channel.Id, nowMs);
            return Ok(new
            {
                channel = hit.Value.Channel.Name,
                now = ProgramView(around.FirstOrDefault()),
                next = ProgramView(around.Skip(1).FirstOrDefault()),
            });
        }

        var playlist = Str(args, "playlist").Length == 0
            ? playlists[0]
            : playlists.FirstOrDefault(p => p.Id == Str(args, "playlist")
                || p.Name.Contains(Str(args, "playlist"), StringComparison.OrdinalIgnoreCase)) ?? playlists[0];
        var nowMap = tv.GetNowPrograms(playlist.Id, nowMs);
        var names = tv.GetChannels(playlist.Id).ToDictionary(c => c.Id, c => c.Name);
        return Ok(new
        {
            playlist = playlist.Name,
            onAir = nowMap.Take(10).Select(kv => new
            {
                channel = names.TryGetValue(kv.Key, out var name) ? name : kv.Key,
                program = kv.Value.Title,
                start = DateTimeOffset.FromUnixTimeMilliseconds(kv.Value.StartMs).ToString("HH:mm"),
                end = DateTimeOffset.FromUnixTimeMilliseconds(kv.Value.EndMs).ToString("HH:mm"),
            }),
        });
    }

    private string ListFavoriteChannels(JsonElement args)
    {
        if (tv is null || tv.GetPlaylists() is not { Count: > 0 } playlists)
        {
            return Err("电视库没有播放列表。");
        }

        var target = ResolvePlaylist(Str(args, "playlist"), playlists);
        var channels = (target is null
                ? playlists.SelectMany(p => tv.GetFavorites(p.Id))
                : tv.GetFavorites(target.Id))
            .Take(50)
            .ToList();
        return Ok(new
        {
            total = channels.Count,
            channels = channels.Select(c => new { c.Name, group = c.GroupTitle, url = c.Url }),
        });
    }

    private string ListRecentChannels(JsonElement args)
    {
        if (tv is null || tv.GetPlaylists() is not { Count: > 0 } playlists)
        {
            return Err("电视库没有播放列表。");
        }

        var target = ResolvePlaylist(Str(args, "playlist"), playlists);
        var limit = Math.Clamp(IntOpt(args, "limit") ?? 10, 1, 50);
        var channels = (target is null
                ? playlists.SelectMany(p => tv.GetRecent(p.Id, limit))
                : tv.GetRecent(target.Id, limit))
            .Take(limit)
            .ToList();
        return Ok(new
        {
            channels = channels.Select(c => new { c.Name, group = c.GroupTitle, url = c.Url }),
        });
    }

    private string FavoriteChannel(JsonElement args)
    {
        if (tv is null)
        {
            return Err("电视库未就绪。");
        }

        var hit = FindChannel(Str(args, "query"));
        if (hit is null)
        {
            return Err($"没找到频道「{Str(args, "query")}」。");
        }

        var favorite = Bool(args, "favorite");
        tv.SetFavorite(hit.Value.Channel.Id, favorite);
        return Ok(new { channel = hit.Value.Channel.Name, favorite });
    }

    private string PlayChannel(JsonElement args)
    {
        if (tv is null)
        {
            return Err("电视库未就绪。");
        }

        if (playFile is null)
        {
            return Err("外壳未接播放管线。");
        }

        var hit = FindChannel(Str(args, "query"));
        if (hit is null)
        {
            return Err($"没找到频道「{Str(args, "query")}」。");
        }

        tv.TouchRecent(hit.Value.Channel.Id);
        playFile(hit.Value.Channel.Name, hit.Value.Channel.Url);
        return Ok(new { played = hit.Value.Channel.Name, url = hit.Value.Channel.Url });
    }

    // —— 私有助手 ——

    private string AssetList(IEnumerable<CVideo.Core.Media.AssetRecord> assets, int limit) =>
        Ok(AssetPayload(assets.Take(limit).ToList()));

    private object AssetPayload(IReadOnlyList<CVideo.Core.Media.AssetRecord> assets) => new
    {
        returned = assets.Count,
        photos = assets.Select(a => new
        {
            id = a.Id,
            filename = a.FileName,
            kind = a.Kind.ToString(),
            sizeBytes = a.FileSize,
            captured = DateTimeOffset.FromUnixTimeSeconds(a.CapturedAt).ToString("yyyy-MM-dd"),
            favorite = a.Favorite,
        }),
    };

    private (string Id, string Name)? ResolveAlbum(string key)
    {
        if (key.Length == 0)
        {
            return null;
        }

        var albums = store.GetAlbums();
        var exact = albums.FirstOrDefault(a => a.Id == key);
        if (exact.Id is not null)
        {
            return (exact.Id, exact.Name);
        }

        var byName = albums.FirstOrDefault(a => a.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (byName.Id is not null)
        {
            return (byName.Id, byName.Name);
        }

        var fuzzy = albums.FirstOrDefault(a => a.Name.Contains(key, StringComparison.OrdinalIgnoreCase));
        return fuzzy.Id is null ? null : (fuzzy.Id, fuzzy.Name);
    }

    /// <summary>标题/系列/文件键匹配;空查询给空集,避免「全量当候选」。</summary>
    private IEnumerable<CinemaMovie> MatchMovies(IReadOnlyList<CinemaMovie> all, string query)
    {
        if (query.Length == 0)
        {
            return [];
        }

        return all.Where(m => m.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (m.SeriesTitle ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
            || m.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyDictionary<string, string> MovieTitleLookup() => (cinema?.GetAll() ?? [])
        .GroupBy(m => m.FilePath)
        .ToDictionary(g => g.Key, g => g.First().IsSeries
            ? $"{g.First().SeriesTitle ?? g.First().Title} S{g.First().Season}E{g.First().Episode}"
            : g.First().Title);

    private (TVChannel Channel, TVPlaylist Playlist)? FindChannel(string query)
    {
        if (tv is null || query.Length == 0 || tv.GetPlaylists() is not { Count: > 0 } playlists)
        {
            return null;
        }

        foreach (var playlist in playlists)
        {
            foreach (var channel in tv.GetChannels(playlist.Id))
            {
                if (channel.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (channel.GroupTitle ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    return (channel, playlist);
                }
            }
        }

        return null;
    }

    private static TVPlaylist? ResolvePlaylist(string key, IReadOnlyList<TVPlaylist> playlists) =>
        key.Length == 0 ? null
            : playlists.FirstOrDefault(p => p.Id == key)
                ?? playlists.FirstOrDefault(p => p.Name.Contains(key, StringComparison.OrdinalIgnoreCase));

    private static object? ProgramView(TVProgram? program) => program is null
        ? null
        : new
        {
            program.Title,
            subtitle = program.Subtitle,
            start = DateTimeOffset.FromUnixTimeMilliseconds(program.StartMs).ToString("HH:mm"),
            end = DateTimeOffset.FromUnixTimeMilliseconds(program.EndMs).ToString("HH:mm"),
        };

    private (ResourceSource? Source, string Error) RequireSource(JsonElement args)
    {
        if (resources is null)
        {
            return (null, "网络资源模块未就绪。");
        }

        var source = ResolveSource(args);
        return source is null
            ? (null, "没有可用站点源;先在资源页或用 add_resource_source 添加。")
            : (source, string.Empty);
    }

    private ResourceSource? ResolveSource(JsonElement args)
    {
        var key = Str(args, "source");
        var sources = resources?.GetSources() ?? [];
        return key.Length == 0
            ? sources.FirstOrDefault()
            : sources.FirstOrDefault(s => s.Id == key)
                ?? sources.FirstOrDefault(s => s.Name.Contains(key, StringComparison.OrdinalIgnoreCase))
                ?? sources.FirstOrDefault(s => s.ApiUrl.Contains(key, StringComparison.OrdinalIgnoreCase));
    }

    private static PhotoSort ParseSort(string sort) => sort.ToLowerInvariant() switch
    {
        "captured_asc" => PhotoSort.CapturedAsc,
        "title_asc" => PhotoSort.TitleAsc,
        "title_desc" => PhotoSort.TitleDesc,
        "size_desc" => PhotoSort.SizeDesc,
        "size_asc" => PhotoSort.SizeAsc,
        "kind_asc" => PhotoSort.KindAsc,
        _ => PhotoSort.CapturedDesc,
    };

    // —— 参数读取小工具 ——

    private static string Str(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool Bool(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static bool? BoolOpt(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static int? IntOpt(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : null;

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>资源条目 id:站点之间字符串/数字都有,vod_id 参数两种都收,统一成字符串。</summary>
    private static string ResourceId(JsonElement args) =>
        Str(args, "vod_id") is { Length: > 0 } text ? text
            : IntOpt(args, "vod_id") is { } number ? number.ToString(CultureInfo.InvariantCulture)
            : string.Empty;

    private static List<string> Ids(JsonElement args)
    {
        if (!args.TryGetProperty("ids", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return value.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String)
            .Select(e => e.GetString() ?? string.Empty)
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static string Ok(object payload) =>
        JsonSerializer.Serialize(new { ok = true, payload }, Options);

    private static string Err(string message) =>
        JsonSerializer.Serialize(new { ok = false, error = message }, Options);

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
