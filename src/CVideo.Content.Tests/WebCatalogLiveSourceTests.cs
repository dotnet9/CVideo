using System.Net;
using System.Text.Json;
using CVideo.Content.Iptv;
using CVideo.Content.WebCatalog;
using Xunit;
using Xunit.Sdk;

namespace CVideo.Content.Tests;

/// <summary>
/// 在线体检:真实站点浏览到详情/分集,清单里给的请求头原样生效。
/// 站点源不内置——被测站点来自用户自己的源清单(和导入用同一种格式):
/// 设 CVIDEO_SOURCES_MANIFEST=&lt;清单路径&gt; 后执行,缺省整类跳过,CI 不依赖私有数据。
/// 本测试只引用解析层:清单按字段形态就地分类,与导入器同一套判定口径。
/// </summary>
public sealed class WebCatalogLiveSourceTests
{
    private const int CategorySampleCount = 3;
    private const int ItemSampleCount = 2;

    [Fact]
    public async Task CmsSources_CanBrowseCategoriesListAndDetail()
    {
        var sources = LoadManifest().Where(entry => entry.IsCms).ToList();
        if (sources.Count == 0)
        {
            throw SkipException.ForSkip("CVIDEO_SOURCES_MANIFEST 未设置或清单里没有 CMS 接口源。");
        }

        var failures = new List<string>();
        var browsed = 0;
        foreach (var source in sources)
        {
            try
            {
                var provider = new MacCMSCatalogProvider();
                var categories = await provider.CategoriesAsync(source.Web);
                if (categories.Count == 0)
                {
                    failures.Add($"{source.Web.Name}: 没有分类");
                    continue;
                }

                var attempts = await BrowseAsync(provider, source.Web, categories);
                if (attempts.Count == 0)
                {
                    browsed++;
                }
                else
                {
                    failures.Add($"{source.Web.Name}: {Describe(attempts)}");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or CatalogHttpException or InvalidOperationException)
            {
                failures.Add($"{source.Web.Name}: {ex.Message}");
            }
        }

        Assert.True(browsed > 0, $"没有任何 CMS 源可用。{Describe(failures)}");
    }

    [Fact]
    public async Task WebSources_CanBrowseCategoriesListAndDetail()
    {
        var sources = LoadManifest().Where(entry => entry.WebKind is not null).ToList();
        if (sources.Count == 0)
        {
            throw SkipException.ForSkip("CVIDEO_SOURCES_MANIFEST 未设置或清单里没有网页源。");
        }

        var failures = new List<string>();
        var browsed = 0;
        foreach (var source in sources)
        {
            var provider = WebCatalogProviders.Create(source.WebKind!);
            Assert.NotNull(provider);
            try
            {
                var categories = await provider.CategoriesAsync(source.Web);
                if (categories.Count == 0)
                {
                    failures.Add($"{source.Web.Name}: 没有分类");
                    continue;
                }

                var attempts = await BrowseAsync(provider, source.Web, categories);
                if (attempts.Count == 0)
                {
                    browsed++;
                }
                else
                {
                    failures.Add($"{source.Web.Name}: {Describe(attempts)}");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or CatalogHttpException or InvalidOperationException)
            {
                failures.Add($"{source.Web.Name}: {ex.Message}");
            }
        }

        Assert.True(browsed > 0, $"没有任何网页源可用。{Describe(failures)}");
    }

    [Fact]
    public async Task TvSources_PlaylistsDownloadAndParse()
    {
        var sources = LoadManifest().Where(entry => entry.PlaylistUrl is not null).ToList();
        if (sources.Count == 0)
        {
            throw SkipException.ForSkip("CVIDEO_SOURCES_MANIFEST 未设置或清单里没有电视源。");
        }

        var failures = new List<string>();
        var usable = 0;
        foreach (var source in sources)
        {
            try
            {
                var text = await CatalogHttp.FetchPageAsync(
                    source.PlaylistUrl!, WebCatalogSupport.DefaultUserAgent, source.PlaylistUrl!);
                Assert.StartsWith("#EXTM3U", text.TrimStart('\uFEFF'));

                Assert.NotEmpty(M3UPlaylist.BestChannels(M3UPlaylist.Parse(text)));
                usable++;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or CatalogHttpException or InvalidOperationException)
            {
                failures.Add($"{source.Web.Name}: {ex.Message}");
            }
        }

        Assert.True(usable > 0, $"没有任何电视列表可下载解析。{Describe(failures)}");
    }

    // ── 公共抽样:分类 → 列表 → 详情(分集) ─────────────────────────────────

    /// <summary>抽样走「分类 → 列表 → 详情」;返回尝试失败的明细,空列表 = 走通了至少一条。</summary>
    private static async Task<IReadOnlyList<string>> BrowseAsync(
        IWebCatalogProvider provider, WCSource source, IReadOnlyList<WCCategory> categories)
    {
        var failures = new List<string>();
        var candidates = categories.Where(category => !category.IsGroup).Take(CategorySampleCount).ToArray();
        if (candidates.Length == 0)
        {
            candidates = categories.Take(1).ToArray();
        }

        foreach (var category in candidates)
        {
            try
            {
                var page = await provider.ListAsync(source, category, 1);
                if (page.Items.Count == 0)
                {
                    failures.Add($"{category.Name}: 列表为空");
                    continue;
                }

                foreach (var item in page.Items.Take(ItemSampleCount))
                {
                    try
                    {
                        Assert.False(string.IsNullOrWhiteSpace(item.Id));
                        var detail = await provider.DetailAsync(source, item.Id);
                        Assert.NotEmpty(detail.Episodes);
                        Assert.All(detail.Episodes,
                            episode => Assert.True(episode.PageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)));
                        Assert.NotEmpty(detail.Item.Title);
                        return [];
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                        or CatalogHttpException or XunitException or InvalidOperationException)
                    {
                        failures.Add($"{category.Name}/{item.Title}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or CatalogHttpException or InvalidOperationException)
            {
                failures.Add($"{category.Name}: {ex.Message}");
            }
        }

        return failures;
    }

    private static string Describe(IReadOnlyList<string> failures) =>
        failures.Count == 0 ? string.Empty : $" 尝试:{string.Join(" | ", failures.Take(8))}";

    // ── 清单装载(自包含:只按字段形态分类,口径与导入器一致) ─────────────────

    private sealed record Entry(WCSource Web, string? WebKind, string? PlaylistUrl)
    {
        public bool IsCms => Web.ApiBase is not null;
    }

    private static string? ManifestPath => Environment.GetEnvironmentVariable("CVIDEO_SOURCES_MANIFEST");

    private static IReadOnlyList<Entry> LoadManifest()
    {
        var path = ManifestPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return [];
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var entries = new List<Entry>();
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            string? Str(string name) =>
                item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;

            var kind = Str("kind");
            var name = Str("name");
            var baseUrl = Str("baseURL");
            var apiBase = Str("apiBase");
            var urlString = Str("urlString");

            if (urlString is { Length: > 0 })
            {
                var root = HostOf(urlString);
                entries.Add(new Entry(new WCSource("iptv", name ?? root, root,
                    WebCatalogSupport.DefaultUserAgent, root + "/"), null, urlString));
            }
            else if (kind is not null && kind.Contains("maccms", StringComparison.OrdinalIgnoreCase)
                || kind is not null && kind.Contains("cms", StringComparison.OrdinalIgnoreCase)
                || baseUrl is not null && baseUrl.Contains("api.php", StringComparison.OrdinalIgnoreCase))
            {
                var api = NonEmpty(apiBase)
                    ?? (baseUrl!.Contains("api.php", StringComparison.OrdinalIgnoreCase)
                        ? baseUrl.TrimEnd('/')
                        : baseUrl.TrimEnd('/') + "/api.php/provide/vod/");
                var root = HostOf(api);
                entries.Add(new Entry(new WCSource("maccms", name ?? root, root,
                    WebCatalogSupport.DefaultUserAgent, root + "/", ApiBase: api), null, null));
            }
            else if (kind is not null && WebCatalogProviders.IsSupportedKind(kind)
                && !kind.Contains("cms", StringComparison.OrdinalIgnoreCase)
                && baseUrl is { Length: > 0 })
            {
                var root = baseUrl.Trim().TrimEnd('/');
                entries.Add(new Entry(new WCSource(kind, name ?? root, root,
                    NonEmpty(Str("userAgent")) ?? WebCatalogSupport.DefaultUserAgent,
                    NonEmpty(Str("referer")) ?? root + "/"), kind.ToLowerInvariant(), null));
            }
        }

        return entries;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Authority).TrimEnd('/')
            : url.TrimEnd('/');
}
