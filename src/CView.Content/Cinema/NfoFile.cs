using System.Xml.Linq;

namespace CVideo.Content.Cinema;

/// <summary>一条 NFO 元数据(movie/tvshow/episodedetails 三种根)。</summary>
public sealed record NfoInfo(
    string Kind,
    string? Title,
    string? OriginalTitle,
    int? Year,
    string? Plot,
    double? Rating,
    int? RuntimeMinutes,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Directors,
    IReadOnlyList<TmdbCastMember> Cast,
    int? TmdbId,
    int? Season,
    int? Episode,
    string? ShowTitle,
    string? ReleaseDate)
{
    public bool IsEpisode => Kind == "episode";
    public bool IsTvShow => Kind == "tvshow";
}

/// <summary>
/// Kodi 系 NFO 读写(Kodi/Emby/Jellyfin 通用格式):解析容忍 &lt;xml&gt; 包裹与缺字段,
/// 导出输出带缩进的合法 XML。本地海报按社区约定探测:poster.jpg / 文件名-poster.jpg / folder.jpg。
/// </summary>
public static class NfoFile
{
    /// <summary>解析 NFO;根不是 movie/tvshow/episodedetails 或 XML 损坏返回 null。</summary>
    public static NfoInfo? Parse(string xml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }

        if (document.Root is null)
        {
            return null;
        }

        // Kodi 部分工具会把内容再包一层 <xml>。
        var root = document.Root.Name.LocalName == "xml"
            ? document.Root.Elements().FirstOrDefault()
            : document.Root;
        if (root is null)
        {
            return null;
        }

        var kind = root.Name.LocalName;
        if (kind is not ("movie" or "tvshow" or "episodedetails"))
        {
            return null;
        }

        return new NfoInfo(
            kind == "episodedetails" ? "episode" : kind,
            Text(root, "title"),
            Text(root, "originaltitle"),
            IntOf(Text(root, "year")),
            Text(root, "plot"),
            DoubleOf(Text(root, "rating") ?? Text(root, "value")),
            IntOf(Text(root, "runtime")),
            root.Elements("genre").Select(e => e.Value.Trim()).Where(g => g.Length > 0).ToList(),
            root.Elements("director").Select(e => e.Value.Trim()).Where(g => g.Length > 0).ToList(),
            root.Elements("actor")
                .Select(actor => new TmdbCastMember(
                    Text(actor, "name") ?? string.Empty,
                    Text(actor, "role")))
                .Where(member => member.Name.Length > 0)
                .ToList(),
            TmdbIdOf(root),
            IntOf(Text(root, "season")),
            IntOf(Text(root, "episode")),
            Text(root, "showtitle"),
            Text(root, "premiered") ?? Text(root, "releasedate"));
    }

    /// <summary>导出电影 NFO(&lt;movie&gt; 根)。</summary>
    public static string WriteMovie(TmdbMovieDetail detail, int tmdbId) =>
        new XDocument(
            new XElement("movie",
                new XElement("title", detail.Title),
                new XElement("originaltitle", detail.OriginalTitle ?? string.Empty),
                Optional("plot", detail.Overview),
                Optional("rating", detail.Rating > 0 ? detail.Rating.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : null),
                Optional("year", detail.ReleaseDate is { Length: >= 4 } d ? d[..4] : null),
                Optional("premiered", detail.ReleaseDate),
                Optional("runtime", detail.RuntimeMinutes > 0 ? detail.RuntimeMinutes.ToString() : null),
                detail.Genres.Select(g => new XElement("genre", g)),
                detail.Directors.Select(d => new XElement("director", d)),
                detail.Cast.Select(c => new XElement("actor",
                    new XElement("name", c.Name),
                    new XElement("role", c.Character ?? string.Empty))),
                new XElement("id", tmdbId),
                new XElement("uniqueid", new XAttribute("type", "tmdb"), tmdbId)))
            .ToString();

    /// <summary>导出剧集 NFO(&lt;tvshow&gt; 根,放系列首个分集旁)。</summary>
    public static string WriteTvShow(TmdbTvDetail detail, int tmdbId) =>
        new XDocument(
            new XElement("tvshow",
                new XElement("title", detail.Title),
                new XElement("originaltitle", detail.OriginalTitle ?? string.Empty),
                Optional("plot", detail.Overview),
                Optional("rating", detail.Rating > 0 ? detail.Rating.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : null),
                Optional("premiered", detail.FirstAirDate),
                Optional("season", detail.SeasonCount > 0 ? detail.SeasonCount.ToString() : null),
                detail.Genres.Select(g => new XElement("genre", g)),
                detail.Cast.Select(c => new XElement("actor",
                    new XElement("name", c.Name),
                    new XElement("role", c.Character ?? string.Empty))),
                new XElement("id", tmdbId),
                new XElement("uniqueid", new XAttribute("type", "tmdb"), tmdbId)))
            .ToString();

    /// <summary>导出分集 NFO(&lt;episodedetails&gt; 根,每集一个)。</summary>
    public static string WriteEpisode(
        string? showTitle, string? episodeTitle, int? season, int? episode,
        string? plot, double? rating, int? tmdbId) =>
        new XDocument(
            new XElement("episodedetails",
                new XElement("title", episodeTitle ?? string.Empty),
                Optional("showtitle", showTitle),
                Optional("season", season?.ToString()),
                Optional("episode", episode?.ToString()),
                Optional("plot", plot),
                Optional("rating", rating is > 0
                    ? rating.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    : null),
                new XElement("id", tmdbId?.ToString() ?? "0")))
            .ToString();

    /// <summary>视频文件旁的 NFO:&lt;同名&gt;.nfo 优先,其次同目录 movie.nfo;都没有返回 null。</summary>
    public static string? FindForVideo(string videoPath)
    {
        var stem = Path.ChangeExtension(videoPath, ".nfo");
        if (File.Exists(stem))
        {
            return stem;
        }

        var sibling = Path.Combine(Path.GetDirectoryName(videoPath) ?? ".", "movie.nfo");
        return File.Exists(sibling) ? sibling : null;
    }

    /// <summary>本地海报:文件名-poster.jpg / poster.jpg / folder.jpg(jpg|png),没有返回 null。</summary>
    public static string? FindLocalPoster(string videoPath) =>
        FindLocalArt(videoPath, "poster", ["folder.jpg"]);

    /// <summary>本地背景图:文件名-fanart.jpg / fanart.jpg(jpg|png),没有返回 null。</summary>
    public static string? FindLocalBackdrop(string videoPath) =>
        FindLocalArt(videoPath, "fanart", []);

    private static string? FindLocalArt(string videoPath, string kind, string[] extraNames)
    {
        var directory = Path.GetDirectoryName(videoPath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        foreach (var name in new[]
                 {
                     $"{stem}-{kind}.jpg", $"{stem}-{kind}.png",
                     $"{kind}.jpg", $"{kind}.png",
                 }.Concat(extraNames))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static int? TmdbIdOf(XElement root) =>
        IntOf(root.Elements("uniqueid")
            .Where(e => (string?)e.Attribute("type") == "tmdb")
            .Select(e => e.Value)
            .FirstOrDefault())
        ?? IntOf(root.Elements("id").Select(e => e.Value).FirstOrDefault(v => v.All(char.IsDigit)));

    private static string? Text(XElement parent, string name) =>
        parent.Elements(name).Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);

    private static int? IntOf(string? text) =>
        int.TryParse(text, out var value) ? value : null;

    private static double? DoubleOf(string? text) =>
        double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    private static IEnumerable<XElement> Optional(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        return [new XElement(name, value)];
    }
}
