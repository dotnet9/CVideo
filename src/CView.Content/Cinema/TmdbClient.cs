using System.Text.Json;

namespace CVideo.Content.Cinema;

/// <summary>搜索结果条目。</summary>
public sealed record TmdbSearchItem(
    int Id,
    string Title,
    string? OriginalTitle,
    string? Overview,
    string? PosterUrl,
    string? ReleaseDate,
    double Rating);

/// <summary>演职人员:演员名 + 饰演角色。</summary>
public sealed record TmdbCastMember(string Name, string? Character);

/// <summary>影片详情:含类型、演职员、导演与预告片。</summary>
public sealed record TmdbMovieDetail(
    int Id,
    string Title,
    string? OriginalTitle,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    string? ReleaseDate,
    double Rating,
    IReadOnlyList<string> Genres,
    int RuntimeMinutes,
    IReadOnlyList<string> Directors,
    IReadOnlyList<TmdbCastMember> Cast,
    string? TrailerUrl);

/// <summary>剧集详情:季数来自 number_of_seasons,集表按文件实际行展示。</summary>
public sealed record TmdbTvDetail(
    int Id,
    string Title,
    string? OriginalTitle,
    string? Overview,
    string? PosterUrl,
    string? BackdropUrl,
    string? FirstAirDate,
    double Rating,
    IReadOnlyList<string> Genres,
    int SeasonCount,
    IReadOnlyList<TmdbCastMember> Cast,
    string? TrailerUrl);

/// <summary>
/// TMDB 刮削客户端:中文优先,图片走 image.tmdb.org。
/// 解析逻辑独立成静态方法,采样 JSON 即可全量测试;网络层仅在设置好 Key 后可用。
/// </summary>
public sealed class TmdbClient(string apiKey, string language = "zh-CN", HttpClient? httpClient = null)
{
    private const string Base = "https://api.themoviedb.org/3";

    private readonly HttpClient _http = httpClient ?? new HttpClient();
    private readonly string _apiKey = apiKey;

    public async Task<IReadOnlyList<TmdbSearchItem>> SearchMovieAsync(
        string query, int? year = null, CancellationToken cancellationToken = default)
    {
        var url = $"{Base}/search/movie?api_key={_apiKey}&language={language}&query={Uri.EscapeDataString(query)}";
        if (year is > 0)
        {
            url += $"&year={year}";
        }

        var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        return ParseSearch(json);
    }

    public async Task<IReadOnlyList<TmdbSearchItem>> SearchTvAsync(
        string query, int? firstAirYear = null, CancellationToken cancellationToken = default)
    {
        var url = $"{Base}/search/tv?api_key={_apiKey}&language={language}&query={Uri.EscapeDataString(query)}";
        if (firstAirYear is > 0)
        {
            url += $"&first_air_date_year={firstAirYear}";
        }

        var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        return ParseSearch(json, tv: true);
    }

    public async Task<TmdbMovieDetail?> GetMovieAsync(
        int id, CancellationToken cancellationToken = default)
    {
        var url = $"{Base}/movie/{id}?api_key={_apiKey}&language={language}&append_to_response=credits,videos";
        var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        return ParseDetail(json);
    }

    public async Task<TmdbTvDetail?> GetTvAsync(
        int id, CancellationToken cancellationToken = default)
    {
        var url = $"{Base}/tv/{id}?api_key={_apiKey}&language={language}&append_to_response=credits,videos";
        var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        return ParseTvDetail(json);
    }

    /// <summary>海报/背景图完整地址。</summary>
    public static string ImageUrl(string? path, string size = "w500") =>
        string.IsNullOrEmpty(path) ? string.Empty : $"https://image.tmdb.org/t/p/{size}{path}";

    /// <summary>解析搜索响应;公开以便采样测试。剧集搜索结果字段是 name/first_air_date。</summary>
    public static IReadOnlyList<TmdbSearchItem> ParseSearch(string json, bool tv = false)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<TmdbSearchItem>();
        foreach (var item in document.RootElement.GetProperty("results").EnumerateArray())
        {
            var title = tv
                ? (Str(item, "name") ?? string.Empty)
                : (Str(item, "title") ?? string.Empty);
            var original = tv ? Str(item, "original_name") : Str(item, "original_title");
            var date = tv ? Str(item, "first_air_date") : Str(item, "release_date");
            items.Add(new TmdbSearchItem(
                item.GetProperty("id").GetInt32(),
                title,
                original,
                Str(item, "overview"),
                ImageUrl(Str(item, "poster_path"), "w342"),
                date is { Length: > 0 } ? date : null,
                item.TryGetProperty("vote_average", out var rating) ? rating.GetDouble() : 0));
        }

        return items;
    }

    /// <summary>解析详情响应(credits + videos);公开以便采样测试。</summary>
    public static TmdbMovieDetail ParseDetail(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var cast = ParseCast(root);

        var genres = ParseGenres(root);

        var directors = new List<string>();
        if (root.TryGetProperty("credits", out var credits)
            && credits.TryGetProperty("crew", out var crew))
        {
            foreach (var member in crew.EnumerateArray())
            {
                if (member.TryGetProperty("job", out var job) && job.ValueKind == JsonValueKind.String
                    && job.GetString() == "Director"
                    && member.TryGetProperty("name", out var directorName))
                {
                    directors.Add(directorName.GetString() ?? string.Empty);
                }
            }
        }

        return new TmdbMovieDetail(
            root.GetProperty("id").GetInt32(),
            Str(root, "title") ?? string.Empty,
            Str(root, "original_title"),
            Str(root, "overview"),
            ImageUrl(Str(root, "poster_path")),
            ImageUrl(Str(root, "backdrop_path"), "w1280"),
            Str(root, "release_date") is { Length: > 0 } date ? date : null,
            root.TryGetProperty("vote_average", out var vote) ? vote.GetDouble() : 0,
            genres,
            root.TryGetProperty("runtime", out var runtime) ? runtime.GetInt32() : 0,
            directors,
            cast,
            ParseTrailer(root));
    }

    /// <summary>解析剧集详情;公开以便采样测试。</summary>
    public static TmdbTvDetail ParseTvDetail(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new TmdbTvDetail(
            root.GetProperty("id").GetInt32(),
            Str(root, "name") ?? string.Empty,
            Str(root, "original_name"),
            Str(root, "overview"),
            ImageUrl(Str(root, "poster_path")),
            ImageUrl(Str(root, "backdrop_path"), "w1280"),
            Str(root, "first_air_date") is { Length: > 0 } date ? date : null,
            root.TryGetProperty("vote_average", out var vote) ? vote.GetDouble() : 0,
            ParseGenres(root),
            root.TryGetProperty("number_of_seasons", out var seasons) ? seasons.GetInt32() : 0,
            ParseCast(root),
            ParseTrailer(root));
    }

    private static IReadOnlyList<string> ParseGenres(JsonElement root)
    {
        var genres = new List<string>();
        if (root.TryGetProperty("genres", out var genreArray))
        {
            foreach (var g in genreArray.EnumerateArray())
            {
                if (g.TryGetProperty("name", out var name))
                {
                    genres.Add(name.GetString() ?? string.Empty);
                }
            }
        }

        return genres;
    }

    private static IReadOnlyList<TmdbCastMember> ParseCast(JsonElement root)
    {
        var cast = new List<TmdbCastMember>();
        if (root.TryGetProperty("credits", out var credits)
            && credits.TryGetProperty("cast", out var castArray))
        {
            foreach (var member in castArray.EnumerateArray().Take(6))
            {
                var name = Str(member, "name");
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                cast.Add(new TmdbCastMember(name, Str(member, "character")));
            }
        }

        return cast;
    }

    private static string? ParseTrailer(JsonElement root)
    {
        string? trailer = null;
        if (root.TryGetProperty("videos", out var videos)
            && videos.TryGetProperty("results", out var videoList))
        {
            foreach (var video in videoList.EnumerateArray())
            {
                var site = video.TryGetProperty("site", out var siteEl) ? siteEl.GetString() : null;
                var type = video.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                if (site == "YouTube" && (type == "Trailer" || trailer is null))
                {
                    if (video.TryGetProperty("key", out var key))
                    {
                        trailer = $"https://youtu.be/{key.GetString()}";
                        if (type == "Trailer")
                        {
                            break;
                        }
                    }
                }
            }
        }

        return trailer;
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
