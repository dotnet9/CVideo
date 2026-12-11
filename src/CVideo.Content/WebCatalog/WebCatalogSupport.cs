using System.Security.Cryptography;
using System.Text;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 网页影视源适配器契约:分类 / 列表(首页或分类页) / 搜索 / 详情 / 播放地址 / 封面字节。
/// 界面与状态层只依赖此接口,新增站点不需要改 UI。
/// </summary>
public interface IWebCatalogProvider
{
    /// <summary>分类(源带骨架用骨架,否则实时拉取或用适配器内置)。</summary>
    Task<IReadOnlyList<WCCategory>> CategoriesAsync(WCSource source, CancellationToken cancellationToken = default);

    /// <summary>category 为 null 时取站点首页;翻页从 page=2 开始。</summary>
    Task<WCPage> ListAsync(WCSource source, WCCategory? category, int page, CancellationToken cancellationToken = default);

    Task<WCPage> SearchAsync(WCSource source, string keyword, int page, CancellationToken cancellationToken = default);

    Task<WCDetail> DetailAsync(WCSource source, string itemId, CancellationToken cancellationToken = default);

    Task<WCStream> StreamAsync(WCSource source, WCEpisode episode, CancellationToken cancellationToken = default);

    /// <summary>封面原始字节(带防盗链头)。</summary>
    Task<byte[]> CoverBytesAsync(WCSource source, string coverUrl, CancellationToken cancellationToken = default);
}

/// <summary>
/// 网页影视源共用的小工具:取页、取封面、解析 meta、拼播放地址、搜索词转义。
/// </summary>
public static class WebCatalogSupport
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>从用户输入的地址得到不带路径的站点根地址。</summary>
    public static string BaseFromAddress(string address)
    {
        var trimmed = address.Trim();
        if (trimmed.Length == 0)
        {
            throw new CatalogHttpException(0, "地址为空");
        }

        var raw = trimmed.ToLowerInvariant().StartsWith("http", StringComparison.Ordinal) ? trimmed : "https://" + trimmed;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            throw new CatalogHttpException(0, "地址无法识别");
        }

        var builder = new UriBuilder(uri.Scheme, uri.Host, uri.Port);
        var baseText = builder.Uri.GetLeftPart(UriPartial.Authority);
        return baseText.TrimEnd('/');
    }

    /// <summary>源的实际根地址(镜像缓存优先;CVideo 侧暂只回落到 baseURL)。</summary>
    public static string Root(WCSource source) => source.Root;

    /// <summary>封面请求头:防盗链与登录态与页面保持一致。</summary>
    public static Dictionary<string, string> ImageHeaders(WCSource source) => new()
    {
        ["User-Agent"] = source.UserAgent,
        ["Referer"] = source.Referer,
        ["Accept"] = "image/avif,image/webp,image/*,*/*;q=0.8",
    };

    public static async Task<byte[]> CoverBytesAsync(
        WCSource source, string coverUrl, CancellationToken cancellationToken = default)
    {
        var raw = CatalogHtml.FixUrl(coverUrl, source.Root);
        if (!Uri.TryCreate(raw, UriKind.Absolute, out _))
        {
            throw new CatalogHttpException(0, "封面地址无效");
        }

        return await CatalogHttp.FetchBytesAsync(raw, ImageHeaders(source), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>&lt;meta property/name="key" content="…"&gt;,两种属性顺序都认。</summary>
    public static string Meta(string html, string key)
    {
        var direct = CatalogHtml.First($@"<meta[^>]+(?:property|name)=""{key}""[^>]+content=""([^""]+)""", html);
        if (direct is not null)
        {
            return direct;
        }

        return CatalogHtml.First($@"<meta[^>]+content=""([^""]+)""[^>]+(?:property|name)=""{key}""", html) ?? string.Empty;
    }

    public static WCStream Stream(string raw, string baseUrl, string referer, string userAgent)
    {
        var fixedUrl = CatalogHtml.FixUrl(raw, baseUrl);
        if (!Uri.TryCreate(fixedUrl, UriKind.Absolute, out _))
        {
            throw new CatalogHttpException(0, "视频地址解析失败");
        }

        return new WCStream(
            fixedUrl,
            new Dictionary<string, string> { ["User-Agent"] = userAgent, ["Referer"] = referer },
            IsHls: fixedUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>这类站点没有正文章节,把标签整理成一段文字。</summary>
    public static IReadOnlyList<string> TagBlocks(IEnumerable<string> tags)
    {
        var seen = new HashSet<string>();
        var cleaned = tags
            .Select(t => t.Trim())
            .Where(t => t.Length > 0 && seen.Add(t))
            .ToList();
        return cleaned.Count == 0 ? [] : ["标签:" + string.Join(" · ", cleaned)];
    }

    /// <summary>单集详情的便捷构造。</summary>
    public static WCDetail SingleEpisode(string id, string title, string cover, string pageUrl,
        string remark = "", IReadOnlyList<string>? paragraphs = null,
        IReadOnlyList<(string Label, string Value)>? facts = null) =>
        new(new WCItem(id, title, cover, remark),
            [new WCEpisode(1, pageUrl, "正片")],
            paragraphs ?? [],
            facts ?? []);

    /// <summary>列表页是否还有下一页(?page=N / /N.html / /N/ 三种写法)。</summary>
    public static bool HasNextPage(string html, int page) =>
        html.Contains($"page={page + 1}", StringComparison.Ordinal)
        || html.Contains($"/{page + 1}.html", StringComparison.Ordinal)
        || html.Contains($"/{page + 1}/", StringComparison.Ordinal);

    public static IReadOnlyList<string> Unique(IEnumerable<string> values)
    {
        var seen = new HashSet<string>();
        return values.Where(v => v.Length > 0 && seen.Add(v)).ToList();
    }

    /// <summary>搜索词作为查询参数:&amp; = + 这些必须转义。</summary>
    public static string QueryEncoded(string keyword) =>
        Uri.EscapeDataString(keyword).Replace("%2F", "/");

    /// <summary>搜索词作为路径分段:保留常用可读字符,其余转义。</summary>
    public static string PathEncoded(string keyword)
    {
        var builder = new StringBuilder();
        foreach (var ch in keyword)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.' or '_' or '~')
            {
                builder.Append(ch);
            }
            else
            {
                builder.Append(Uri.EscapeDataString(ch.ToString()));
            }
        }

        return builder.ToString();
    }

    /// <summary>JSONP/散落文本里抠 JSON 对象:第一个 { 到最后一个 }。</summary>
    public static string? ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }

    /// <summary>MD5 小写 hex(IYF 签名用)。</summary>
    public static string Md5Hex(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
