using System.Net;
using System.Text;
using CVideo.Content.WebCatalog;

namespace CVideo.Content.Hongguo;

/// <summary>
/// 红果短剧 → 网页影视源契约的适配器。浏览/搜索/详情直接走 ohg 匿名 SDK;
/// 播放特殊:原始流是 CENC 加密(libvlc 播会黑屏),StreamAsync 先经 ohg
/// 下载+ffmpeg 解密到本地缓存,再回 file:// 地址给播放内核。
/// </summary>
public sealed class HongguoCatalogProvider : IWebCatalogProvider
{
    /// <summary>浏览频道的固定骨架:ohg discover 频道名 → 界面分类名。</summary>
    private static readonly (string Channel, string Name)[] Channels =
    [
        ("推荐", "推荐"),
        ("首页真人剧", "真人短剧"),
        ("首页漫剧", "漫剧"),
        ("电影", "电影"),
    ];

    public const string SourceName = "红果短剧";

    /// <summary>当前画质档(ohg --quality);播放器侧栏切换后回写这里,下次下载按新档取。</summary>
    public string Quality { get; set; } = "1080p";

    private readonly OhgCli _cli;
    private readonly string _cacheDir;

    public HongguoCatalogProvider(OhgCli? cli = null, string? cacheDir = null)
    {
        _cli = cli ?? new OhgCli();
        _cacheDir = cacheDir ?? DefaultCacheDir();
        Directory.CreateDirectory(_cacheDir);
    }

    /// <summary>ohg 不可用(没带 ohg.exe)时界面隐藏此源。</summary>
    public bool IsAvailable => _cli.IsAvailable();

    public Task<IReadOnlyList<WCCategory>> CategoriesAsync(WCSource source, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<WCCategory> categories = Channels
            .Select(c => new WCCategory(c.Channel, c.Name))
            .ToList();
        return Task.FromResult(categories);
    }

    public async Task<WCPage> ListAsync(WCSource source, WCCategory? category, int page, CancellationToken cancellationToken = default)
    {
        var channel = category?.Id ?? "推荐";
        var result = await _cli.RunAsync($"discover --channel {Quote(channel)} --json", cancellationToken)
            .ConfigureAwait(false);
        return ToPage(result, page);
    }

    public async Task<WCPage> SearchAsync(WCSource source, string keyword, int page, CancellationToken cancellationToken = default)
    {
        var result = await _cli.RunAsync($"search {Quote(keyword)} --json", cancellationToken).ConfigureAwait(false);
        return ToPage(result, page);
    }

    /// <summary>详情 = 批量 info(拿封面/热度/标签)+ episodes(全集)。</summary>
    public async Task<WCDetail> DetailAsync(WCSource source, string itemId, CancellationToken cancellationToken = default)
    {
        var info = await _cli.RunAsync($"info {Quote(itemId)} --json", cancellationToken).ConfigureAwait(false);
        var series = HongguoJson.ParseSeriesList(info.Stdout).FirstOrDefault();
        if (series is null)
        {
            throw new CatalogHttpException(0, $"红果详情获取失败:{Summary(info.Stderr)}");
        }

        var episodesJson = await _cli.RunAsync($"episodes {Quote(itemId)} --json", cancellationToken).ConfigureAwait(false);
        var episodes = HongguoJson.ParseEpisodes(episodesJson.Stdout);

        var item = new WCItem(
            series.Id,
            series.Title,
            series.CoverUrl ?? string.Empty,
            series.RightText ?? $"{series.EpisodeCount}集",
            CategoryName: series.Tags is { Count: > 0 } ? series.Tags[0] : null);
        var wcEpisodes = episodes
            .Select(e => new WCEpisode(e.Number - 1, HongguoCache.PageUrl(series.Id, e.Number), e.Title, e.DurationSeconds))
            .ToList();

        var facts = new List<(string Label, string Value)>();
        if (series.Heat > 0)
        {
            facts.Add(("热度", series.Heat.ToString("N0")));
        }

        if (series.EpisodeCount > 0)
        {
            facts.Add(("集数", series.RightText ?? $"{series.EpisodeCount}集"));
        }

        if (series.Tags is { Count: > 0 })
        {
            facts.Add(("标签", string.Join(" · ", series.Tags)));
        }

        if (series.Roles is not null)
        {
            facts.Add(("角色", series.Roles));
        }

        var meta = new WCMeta(
            series.Tags is { Count: > 0 } ? series.Tags[0] : null,
            null, null, null,
            series.Roles ?? string.Empty,
            series.Description,
            0);

        return new WCDetail(item, wcEpisodes, string.IsNullOrEmpty(series.Description) ? [] : [series.Description], facts, Meta: meta);
    }

    /// <summary>出流:已缓存直接播;未缓存先下载解密(几秒到十几秒)。</summary>
    public async Task<WCStream> StreamAsync(WCSource source, WCEpisode episode, CancellationToken cancellationToken = default)
    {
        if (!HongguoCache.TryParsePageUrl(episode.PageUrl, out var seriesId, out var number))
        {
            throw new CatalogHttpException(0, "红果分集地址无法识别");
        }

        if (!HongguoCache.IsCached(_cacheDir, Quality, number))
        {
            // 画质子目录即 --dir:ohg 落盘的 第NNN集.mp4 天然按画质分目录。
            var qualityDir = HongguoCache.CachedPath(_cacheDir, Quality, number);
            Directory.CreateDirectory(Path.GetDirectoryName(qualityDir)!);
            var result = await _cli.RunAsync(
                    $"download {Quote(seriesId)} --episodes {number} --dir {Quote(Path.GetDirectoryName(qualityDir)!)} --quality {Quality}",
                    cancellationToken)
                .ConfigureAwait(false);
            var downloaded = HongguoJson.ParseDownloadedPath(result.Stdout);
            if (downloaded is null || !File.Exists(downloaded))
            {
                throw new CatalogHttpException(0, $"红果缓存下载失败:{Summary(result.Stderr)}");
            }
        }

        // file:/// URI:播放内核与 libvlc 都直接吃。
        return new WCStream(new Uri(HongguoCache.CachedPath(_cacheDir, Quality, number)).AbsoluteUri, new Dictionary<string, string>(), false);
    }

    /// <summary>封面在字节小说 CDN,无防盗链,普通 GET 即可。</summary>
    public async Task<byte[]> CoverBytesAsync(WCSource source, string coverUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(coverUrl) || !Uri.TryCreate(coverUrl, UriKind.Absolute, out _))
        {
            throw new CatalogHttpException(0, "封面地址无效");
        }

        using var http = BuildCoverClient();
        using var response = await http.GetAsync(coverUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HttpClient BuildCoverClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    private static WCPage ToPage(OhgResult result, int page)
    {
        if (!result.Ok && result.Stdout.Length == 0)
        {
            throw new CatalogHttpException(0, $"红果接口失败:{Summary(result.Stderr)}");
        }

        var items = HongguoJson.ParseSeriesList(result.Stdout)
            .Where(s => s.Id.Length > 0 && s.EpisodeCount > 0) // 合集卡片没有分集,过滤
            .Select(s => new WCItem(
                s.Id,
                s.Title,
                s.CoverUrl ?? string.Empty,
                s.RightText ?? (s.EpisodeCount > 0 ? $"{s.EpisodeCount}集" : string.Empty),
                CategoryName: s.Tags is { Count: > 0 } ? s.Tags[0] : null))
            .ToList();
        return new WCPage(items, page, HasMore: false, TotalCount: items.Count);
    }

    private static string Quote(string text)
    {
        var escaped = text.Replace("\"", "\\\"");
        return $"\"{escaped}\"";
    }

    private static string Summary(string stderr)
    {
        var text = stderr.Trim();
        if (text.Length == 0)
        {
            return "未知错误";
        }

        var newline = text.IndexOfAny(['\r', '\n']);
        var first = newline > 0 ? text[..newline] : text;
        return first.Length > 120 ? first[..120] : first;
    }

    private static string DefaultCacheDir()
    {
        const string root = "CVideo";
        var base_ = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(base_, root, "hongguo-cache");
    }
}
