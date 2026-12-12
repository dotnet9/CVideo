using System.Text.Json;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// FoFo 类站点适配器(具体镜像域名由用户按源清单导入)。
/// 站点没有 JSON 接口,全部靠服务端渲染的 HTML:
/// 列表/搜索卡片在 &lt;li&gt; 里,链接形如 /dianying/153021;
/// 详情页有 var urlList = decryptDict({...}),线路名与集名用「字符 -1 位移」编码;
/// 播放把 sid POST 到 /source/,接口直接返回 m3u8 地址。
/// 注意:站点有 Cloudflare 验证,CVideo 无浏览器内核,验证页会明确报错提示。
/// </summary>
public sealed class FoFoCatalogProvider : IWebCatalogProvider
{
    public const string UserAgent = WebCatalogSupport.DefaultUserAgent;

    private static readonly (string Title, string Id)[] FeatureGenres =
    [
        ("剧情", "1"), ("喜剧", "2"), ("动作", "3"), ("爱情", "4"), ("科幻", "5"),
        ("悬疑", "6"), ("惊悚", "7"), ("恐怖", "8"), ("犯罪", "9"), ("同性", "10"),
        ("音乐", "11"), ("歌舞", "12"), ("传记", "13"), ("历史", "14"), ("战争", "15"),
        ("西部", "16"), ("奇幻", "17"), ("冒险", "18"), ("灾难", "19"), ("武侠", "20"),
        ("伦理", "21"),
    ];

    private static readonly (string Title, string Id)[] VarietyGenres =
    [
        ("真人秀", "1"), ("脱口秀", "2"), ("纪录片", "3"), ("传记", "4"), ("歌舞", "5"),
    ];

    private static readonly string[] TopCategories = ["dianying", "dianshiju", "zongyi", "dongman"];
    private static readonly string[] TopTitles = ["电影", "电视剧", "综艺", "动漫"];

    /// <summary>适配器内置分类骨架:一级 + 二级(二级拍平带 Group,一级本身也可浏览)。</summary>
    public static IReadOnlyList<WCCategory> DefaultCategories { get; } = BuildDefaults();

    private static IReadOnlyList<WCCategory> BuildDefaults()
    {
        var result = new List<WCCategory>();
        for (var i = 0; i < TopCategories.Length; i++)
        {
            var top = TopCategories[i];
            result.Add(new WCCategory(top, TopTitles[i]));
            var genres = i == 2
                ? VarietyGenres.Select(g => (g.Title, $"{top}/{g.Id}-0-0-0"))
                : FeatureGenres.Select(g => (g.Title, $"{top}/{g.Id}-0-0-0"));
            foreach (var (title, id) in genres)
            {
                result.Add(new WCCategory(id, title, TopTitles[i]));
            }
        }

        return result;
    }

    public Task<IReadOnlyList<WCCategory>> CategoriesAsync(WCSource source, CancellationToken cancellationToken = default) =>
        Task.FromResult(source.Categories is { Count: > 0 } ? source.Categories : DefaultCategories);

    public async Task<WCPage> ListAsync(WCSource source, WCCategory? category, int page,
        CancellationToken cancellationToken = default)
    {
        if (category is null)
        {
            var home = await FetchHtmlAsync(source, "/", cancellationToken).ConfigureAwait(false);
            return new WCPage(ParseList(home, source), 1, HasMore: false);
        }

        var path = "/" + category.Id;
        if (page > 1)
        {
            path += $"?page={page}";
        }

        var html = await FetchHtmlAsync(source, path, cancellationToken).ConfigureAwait(false);
        var items = ParseList(html, source);
        return new WCPage(items, page, items.Count > 0 && html.Contains($"page={page + 1}", StringComparison.Ordinal));
    }

    public async Task<WCPage> SearchAsync(WCSource source, string keyword, int page,
        CancellationToken cancellationToken = default)
    {
        var path = "/search?q=" + WebCatalogSupport.QueryEncoded(keyword);
        if (page > 1)
        {
            path += $"&page={page}";
        }

        var html = await FetchHtmlAsync(source, path, cancellationToken).ConfigureAwait(false);
        var items = ParseList(html, source);
        return new WCPage(items, page, items.Count > 0 && html.Contains($"page={page + 1}", StringComparison.Ordinal));
    }

    public async Task<WCDetail> DetailAsync(WCSource source, string itemId,
        CancellationToken cancellationToken = default)
    {
        var canonicalId = itemId.StartsWith('/') ? itemId[1..] : itemId;
        var html = await FetchHtmlAsync(source, "/" + canonicalId, cancellationToken).ConfigureAwait(false);

        var headingHtml = CatalogHtml.First(@"<h[12][^>]*class=""product-title""[^>]*>([\s\S]*?)</h[12]>", html) ?? string.Empty;
        var title = CatalogHtml.Collapse(CatalogHtml.StripTags(headingHtml.Split('<')[0]))
            .Trim(' ', '-', '—', '·');
        if (title.Length == 0)
        {
            throw new CatalogHttpException(0, "没有找到条目标题");
        }

        var cover = CatalogHtml.First(@"<img[^>]+src=""([^""]+)""[^>]*class=""thumb""", html) ?? string.Empty;
        var rating = CatalogHtml.First(@"<span class=""rate"">\s*([\d.]+)\s*</span>", html) ?? string.Empty;

        var facts = new List<(string, string)>();
        AddFact(facts, "类型", Excerpt("类型", html));
        AddFact(facts, "地区", Excerpt("制片国家/地区", html));
        AddFact(facts, "导演", Excerpt("导演", html));
        AddFact(facts, "主演", Excerpt("主演", html));
        if (double.TryParse(rating, out var score) && score > 0)
        {
            facts.Add(("评分", score.ToString("0.0")));
        }

        var synopsis = Excerpt("剧情简介", html);
        var episodes = ParsePlaylist(html);
        var item = new WCItem(canonicalId, title,
            CatalogHtml.FixUrl(cover, source.Root), rating, null);
        return new WCDetail(item, episodes,
            synopsis.Length == 0 ? [] : [synopsis], facts);
    }

    public async Task<WCStream> StreamAsync(WCSource source, WCEpisode episode,
        CancellationToken cancellationToken = default)
    {
        // fofo://play/<sid>:sid 只在本适配器内部使用。
        var sid = episode.PageUrl.Split('/').Last();
        if (string.IsNullOrEmpty(sid))
        {
            throw new CatalogHttpException(0, "播放地址无效");
        }

        var data = await CatalogHttp.PostAsync(
            source.Root + "/source/",
            new Dictionary<string, string>
            {
                ["User-Agent"] = source.UserAgent,
                ["Cookie"] = string.Empty,
                ["Referer"] = source.Referer,
                ["Accept"] = "text/html,application/xhtml+xml,application/json,*/*;q=0.8",
                ["Accept-Language"] = "zh-CN,zh;q=0.9",
                ["Content-Type"] = "application/x-www-form-urlencoded; charset=UTF-8",
                ["X-Requested-With"] = "XMLHttpRequest",
            },
            System.Text.Encoding.UTF8.GetBytes($"id={sid}"),
            cancellationToken).ConfigureAwait(false);
        var raw = System.Text.Encoding.UTF8.GetString(data).Trim();
        if (!raw.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            throw new CatalogHttpException(0, "站点没有返回可用的播放地址");
        }

        return new WCStream(raw,
            new Dictionary<string, string> { ["User-Agent"] = source.UserAgent, ["Referer"] = source.Referer },
            IsHls: raw.Contains(".m3u8", StringComparison.OrdinalIgnoreCase));
    }

    public Task<byte[]> CoverBytesAsync(WCSource source, string coverUrl, CancellationToken cancellationToken = default) =>
        WebCatalogSupport.CoverBytesAsync(source, coverUrl, cancellationToken);

    // ── 页面请求(403 = Cloudflare 验证页,明确报错) ──────────────────────────

    private static async Task<string> FetchHtmlAsync(WCSource source, string path, CancellationToken ct)
    {
        try
        {
            return await CatalogHttp.FetchPageAsync(source.Root + path, source.UserAgent, source.Referer,
                accepting: new HashSet<int> { 200 }, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (CatalogHttpException ex) when (ex.Status == 403 || ex.Status == 503)
        {
            throw new CatalogHttpException(ex.Status,
                "站点要求浏览器验证(Cloudflare),请稍后重试或在浏览器打开一次该站点");
        }
    }

    // ── 列表解析 ─────────────────────────────────────────────────────────────

    /// <summary>站点把卡片放在 &lt;li&gt; 里;导航栏也是 &lt;li&gt;,靠链接形态过滤。</summary>
    public static IReadOnlyList<WCItem> ParseList(string html, WCSource source)
    {
        var seen = new HashSet<string>();
        var items = new List<WCItem>();
        foreach (var block in CatalogHtml.Blocks(@"<li(?:\s[^>]*)?>", html))
        {
            var href = CatalogHtml.First(@"href=""\/((?:dianying|dianshiju|zongyi|dongman)\/\d+)""", block);
            if (href is null || !seen.Add(href))
            {
                continue;
            }

            var title = CatalogHtml.StripTags(CatalogHtml.First(@"<h2><a[^>]*>([\s\S]*?)</a></h2>", block) ?? string.Empty);
            if (title.Length == 0)
            {
                continue;
            }

            var cover = CatalogHtml.First(@"<img[^>]+src=""([^""]+)""", block) ?? string.Empty;
            var note = CatalogHtml.StripTags(CatalogHtml.First(@"<div class=""note""><span>([\s\S]*?)</span>", block) ?? string.Empty);
            var area = CatalogHtml.StripTags(CatalogHtml.First(@"<div class=""countrie"">([\s\S]*?)</div>", block) ?? string.Empty);
            var rate = CatalogHtml.First(@"<span class=""rate"">\s*([\d.]+)\s*</span>", block) ?? string.Empty;

            var remark = note;
            if (remark.Length == 0)
            {
                remark = CatalogHtml.Collapse(area);
            }

            if (remark.Length == 0 && double.TryParse(rate, out var score) && score > 0)
            {
                remark = $"{score:0.0} 分";
            }

            items.Add(new WCItem(href, title, CatalogHtml.FixUrl(cover, source.Root), remark,
                href.Split('/')[0]));
        }

        return items;
    }

    // ── 播放线路解析 ─────────────────────────────────────────────────────────

    /// <summary>
    /// urlList 用「字符 -1 位移」藏起键名与字符串值:'tpvsdf'→source、'vsm mjtu'→url_list。
    /// 把单引号字符串逐个还原,拼成合法 JSON 再解析。
    /// </summary>
    public static IReadOnlyList<WCEpisode> ParsePlaylist(string html)
    {
        var literal = CatalogHtml.First(@"decryptDict\((\{[\s\S]*?\})\)", html);
        if (literal is null || ShiftedJson(literal) is not { } json)
        {
            return [];
        }

        List<JsonElement>? best = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("url_list", out var lines)
                || lines.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            foreach (var line in lines.EnumerateArray())
            {
                if (line.ValueKind == JsonValueKind.Array
                    && (best is null || line.GetArrayLength() > best.Count))
                {
                    best = line.EnumerateArray().ToList();
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        if (best is null)
        {
            return [];
        }

        var episodes = new List<WCEpisode>();
        var index = 0;
        foreach (var raw in best)
        {
            index++;
            // 站点偶尔混进非对象元素(字符串/嵌套数组),跳过而不是裸抛。
            if (raw.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var sid = raw.TryGetProperty("sid", out var sidElement) ? TextOf(sidElement) : null;
            if (string.IsNullOrEmpty(sid))
            {
                continue;
            }

            var name = raw.TryGetProperty("title", out var titleElement) ? TextOf(titleElement) : null;
            episodes.Add(new WCEpisode(index, $"fofo://play/{sid}",
                string.IsNullOrEmpty(name) ? $"第 {index} 集" : name));
        }

        return episodes;
    }

    private static string? TextOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString()?.Trim() is { Length: > 0 } text ? text : null,
        JsonValueKind.Number => element.GetRawText(),
        _ => null,
    };

    /// <summary>把字面量里的单引号字符串(-1 位移解码)替换成双引号 JSON 字符串。</summary>
    private static string? ShiftedJson(string literal)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(literal, @"'([^']*)'");
        if (matches.Count == 0)
        {
            return null;
        }

        var output = new System.Text.StringBuilder();
        var cursor = 0;
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            if (match.Index > cursor)
            {
                output.Append(literal[cursor..match.Index]);
            }

            output.Append('"').Append(JsonEscape(DecodeShifted(match.Groups[1].Value))).Append('"');
            cursor = match.Index + match.Length;
        }

        if (cursor < literal.Length)
        {
            output.Append(literal[cursor..]);
        }

        return output.ToString();
    }

    /// <summary>逐字符 -1;还原出 JSON 字符串字面量(\uXXXX)时再解一层。</summary>
    private static string DecodeShifted(string raw)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var scalar in raw)
        {
            var value = scalar > '\0' ? (char)(scalar - 1) : scalar;
            builder.Append(value);
        }

        var shifted = builder.ToString();
        if (shifted.StartsWith('"') && WebCatalogSupport.ExtractJsonObject("\"" + shifted[1..] + "\"") is { } candidate)
        {
            try
            {
                using var document = JsonDocument.Parse(candidate);
                if (document.RootElement.ValueKind == JsonValueKind.String)
                {
                    return document.RootElement.GetString() ?? shifted;
                }
            }
            catch (JsonException)
            {
                // 不是字面量就按原样返回。
            }
        }

        return shifted;
    }

    private static string JsonEscape(string text)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (ch < ' ')
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    // ── 小工具 ───────────────────────────────────────────────────────────────

    /// <summary>详情页的「导演:&lt;span&gt;…&lt;/span&gt;」一类字段。</summary>
    private static string Excerpt(string label, string html)
    {
        var raw = CatalogHtml.First(
            $@"<div class=""product-excerpt"">{label}:<span>([\s\S]*?)</span>", html) ?? string.Empty;
        return CatalogHtml.Collapse(CatalogHtml.StripTags(raw));
    }

    private static void AddFact(List<(string, string)> facts, string label, string value)
    {
        if (value.Length > 0)
        {
            facts.Add((label, value));
        }
    }
}
