using System.Text.Json;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 苹果CMS(MacCMS V10)通用适配器。
/// 国内大量影视站共用同一套只读 JSON 接口,接口形如
/// https://example.com/api.php/provide/vod/?ac=detail&amp;pg=1:
/// 分类 = ac=list 的 class(type_id/type_name/type_pid);
/// 列表/搜索/详情 = ac=detail 配 pg/t/wd/ids;
/// 播放 = vod_play_url 里每集就是播放地址(常见 m3u8 直链),多线路用 $$$ 分隔。
/// 站点地址全部由用户导入,App 不内置任何源。
/// </summary>
public sealed class MacCMSCatalogProvider : IWebCatalogProvider
{
    public const string UserAgent = WebCatalogSupport.DefaultUserAgent;

    /// <summary>苹果CMS 的 type_id 每个站不同,不能写死分类骨架;站点返回 class 时才知道分类。</summary>
    public static IReadOnlyList<WCCategory> DefaultCategories { get; } = [];

    /// <summary>量子资源(lzzy.tv)的分类骨架:一级、二级及顺序照站点导航排列,type_id 长期稳定。</summary>
    public static IReadOnlyList<WCCategory> LzzyCategories { get; } =
    [
        new("52", "AI漫剧"),
        new("1", "电影片", null, true),
        new("6", "动作片", "电影片"), new("7", "喜剧片", "电影片"), new("9", "科幻片", "电影片"),
        new("10", "恐怖片", "电影片"), new("8", "爱情片", "电影片"), new("11", "剧情片", "电影片"),
        new("12", "战争片", "电影片"), new("20", "记录片", "电影片"), new("34", "伦理片", "电影片"),
        new("45", "预告片", "电影片"), new("49", "动画片", "电影片"),
        new("2", "连续剧", null, true),
        new("13", "国产剧", "连续剧"), new("16", "欧美剧", "连续剧"), new("14", "香港剧", "连续剧"),
        new("15", "韩国剧", "连续剧"), new("21", "台湾剧", "连续剧"), new("22", "日本剧", "连续剧"),
        new("23", "海外剧", "连续剧"), new("24", "泰国剧", "连续剧"),
        new("4", "动漫片", null, true),
        new("29", "国产动漫", "动漫片"), new("30", "日韩动漫", "动漫片"), new("31", "欧美动漫", "动漫片"),
        new("32", "港台动漫", "动漫片"), new("33", "海外动漫", "动漫片"),
        new("46", "短剧"),
        new("3", "综艺片", null, true),
        new("25", "大陆综艺", "综艺片"), new("26", "港台综艺", "综艺片"), new("27", "日韩综艺", "综艺片"),
        new("28", "欧美综艺", "综艺片"),
        new("35", "电影解说"),
        new("36", "体育", null, true),
        new("37", "足球", "体育"), new("38", "篮球", "体育"), new("39", "网球", "体育"), new("40", "斯诺克", "体育"),
    ];

    /// <summary>把已保存/接口返回的分类对齐到量子资源的真实导航:按骨架重排,补缺失,多余追加。</summary>
    public static IReadOnlyList<WCCategory> AlignedWithLzzyNavigation(IReadOnlyList<WCCategory> categories)
    {
        if (categories.Count == 0)
        {
            return LzzyCategories;
        }

        var savedById = categories.ToDictionary(c => c.Id, c => c);
        var aligned = new List<WCCategory>();
        var known = new HashSet<string>();
        foreach (var skeleton in LzzyCategories)
        {
            known.Add(skeleton.Id);
            if (skeleton.IsGroup)
            {
                // 二级:骨架顺序打底,保存分类里的同组条目按骨架位次落座,站点新增的追加在后面。
                var savedChildren = categories.Where(c => c.Group == skeleton.Name).ToList();
                var skeletonChildIds = LzzyCategories.Where(c => c.Group == skeleton.Name)
                    .Select(c => c.Id).ToHashSet();
                var ordered = LzzyCategories.Where(c => c.Group == skeleton.Name)
                    .Select(s => savedChildren.FirstOrDefault(c => c.Id == s.Id) ?? s).ToList();
                ordered.AddRange(savedChildren.Where(c => !skeletonChildIds.Contains(c.Id)));
                aligned.Add(savedById.GetValueOrDefault(skeleton.Id) ?? skeleton);
                aligned.AddRange(ordered);
            }
            else
            {
                aligned.Add(savedById.GetValueOrDefault(skeleton.Id) ?? skeleton);
            }
        }

        aligned.AddRange(categories.Where(c => !known.Contains(c.Id) && c.Group is null));
        return aligned;
    }

    public async Task<IReadOnlyList<WCCategory>> CategoriesAsync(WCSource source, CancellationToken cancellationToken = default)
    {
        try
        {
            var json = await FetchJsonAsync(source, [("ac", "list")], cancellationToken).ConfigureAwait(false);
            var live = ParseCategories(json);
            if (live.Count > 0)
            {
                return live;
            }
        }
        catch (CatalogHttpException)
        {
            // 实时分类失败时退回保存的骨架。
        }

        return source.Categories is { Count: > 0 } saved ? saved : DefaultCategories;
    }

    public Task<WCPage> ListAsync(WCSource source, WCCategory? category, int page,
        CancellationToken cancellationToken = default)
    {
        if (category is null)
        {
            return ListHomeAsync(source, page, cancellationToken);
        }

        // 父分类页通常只有极少数直属条目,真正的列表在子分类里:点分组等于打开第一个子分类。
        var target = category.IsGroup ? FirstChild(category, source) : category;
        return ListCategoryAsync(source, target, page, cancellationToken);
    }

    private async Task<WCPage> ListHomeAsync(WCSource source, int page, CancellationToken ct)
    {
        var json = await FetchJsonAsync(source, [("ac", "detail"), ("pg", Math.Max(1, page).ToString())], ct)
            .ConfigureAwait(false);
        return PageFrom(json, page, source);
    }

    private async Task<WCPage> ListCategoryAsync(WCSource source, WCCategory category, int page, CancellationToken ct)
    {
        var json = await FetchJsonAsync(source,
            [("ac", "detail"), ("t", category.Id), ("pg", Math.Max(1, page).ToString())], ct).ConfigureAwait(false);
        return PageFrom(json, page, source);
    }

    private static WCCategory FirstChild(WCCategory group, WCSource source) =>
        source.Categories?.FirstOrDefault(c => c.Group == group.Name) ?? group;

    public async Task<WCPage> SearchAsync(WCSource source, string keyword, int page,
        CancellationToken cancellationToken = default)
    {
        var json = await FetchJsonAsync(source,
            [("ac", "detail"), ("wd", keyword), ("pg", Math.Max(1, page).ToString())], cancellationToken)
            .ConfigureAwait(false);
        return PageFrom(json, page, source);
    }

    public async Task<WCDetail> DetailAsync(WCSource source, string itemId,
        CancellationToken cancellationToken = default)
    {
        var json = await FetchJsonAsync(source, [("ac", "detail"), ("ids", itemId)], cancellationToken)
            .ConfigureAwait(false);
        if (!json.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array
            || list.GetArrayLength() == 0)
        {
            throw new CatalogHttpException(0, "没有找到这一条内容");
        }

        var raw = list[0];
        var item = ParseItem(raw, source) ?? throw new CatalogHttpException(0, "没有找到这一条内容");
        var episodes = ParseEpisodes(raw, source);
        var paragraphs = new List<string>();
        if (Text(raw, "vod_content") is { Length: > 0 } synopsis)
        {
            paragraphs.Add(CatalogHtml.StripTags(synopsis));
        }

        var facts = new List<(string, string)>();
        foreach (var (label, key) in new[] { ("类型", "type_name"), ("年份", "vod_year"), ("地区", "vod_area"),
            ("语言", "vod_lang"), ("导演", "vod_director"), ("主演", "vod_actor") })
        {
            AddFact(facts, label, Text(raw, key));
        }

        AddFact(facts, "备注", Text(raw, "vod_remarks"));
        return new WCDetail(item, episodes, paragraphs, facts);
    }

    /// <summary>苹果CMS 的分集地址就是播放地址,不再需要二次解析播放页。</summary>
    public Task<WCStream> StreamAsync(WCSource source, WCEpisode episode, CancellationToken cancellationToken = default)
    {
        var raw = CatalogHtml.FixUrl(episode.PageUrl, source.Root);
        if (!Uri.TryCreate(raw, UriKind.Absolute, out _))
        {
            throw new CatalogHttpException(0, "播放地址无效");
        }

        return Task.FromResult(new WCStream(raw,
            new Dictionary<string, string> { ["User-Agent"] = source.UserAgent, ["Referer"] = source.Referer },
            IsHls: raw.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)));
    }

    public Task<byte[]> CoverBytesAsync(WCSource source, string coverUrl, CancellationToken cancellationToken = default) =>
        WebCatalogSupport.CoverBytesAsync(source, coverUrl, cancellationToken);

    // ── 请求 ─────────────────────────────────────────────────────────────────

    private static string ApiUrl(WCSource source, IReadOnlyList<(string Key, string Value)> query)
    {
        var raw = string.IsNullOrWhiteSpace(source.ApiBase)
            ? source.Root + "/api.php/provide/vod/"
            : source.ApiBase;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            throw new CatalogHttpException(0, "接口地址无效");
        }

        var builder = new UriBuilder(uri) { Query = BuildQuery(uri.Query, query) };
        return builder.Uri.ToString();
    }

    private static string BuildQuery(string existing, IReadOnlyList<(string Key, string Value)> query)
    {
        var parts = new List<string>();
        if (existing.Length > 1)
        {
            parts.Add(existing[1..]);
        }

        parts.AddRange(query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        return string.Join("&", parts);
    }

    private async Task<JsonElement> FetchJsonAsync(
        WCSource source, IReadOnlyList<(string Key, string Value)> query, CancellationToken ct)
    {
        var url = ApiUrl(source, query);
        var data = await CatalogHttp.FetchBytesAsync(url, new Dictionary<string, string>
        {
            ["User-Agent"] = source.UserAgent,
            ["Accept"] = "application/json, text/plain, */*",
            ["Referer"] = source.Referer,
        }, cancellationToken: ct).ConfigureAwait(false);
        return ParseObject(data);
    }

    /// <summary>兼容 JSONP:部分站点的接口被包了一层 callback({...})。</summary>
    private static JsonElement ParseObject(byte[] data)
    {
        var text = System.Text.Encoding.UTF8.GetString(data);
        try
        {
            using var direct = JsonDocument.Parse(text);
            direct.RootElement.CloneInto(out var element);
            if (element.ValueKind == JsonValueKind.Object)
            {
                return element;
            }
        }
        catch (JsonException)
        {
            // 落到 JSONP 剥壳。
        }

        var candidate = WebCatalogSupport.ExtractJsonObject(text)
            ?? throw new CatalogHttpException(0, "接口未返回 JSON,站点可能改版或需要验证");
        using var document = JsonDocument.Parse(candidate);
        document.RootElement.CloneInto(out var parsed);
        return parsed;
    }

    // ── 解析 ─────────────────────────────────────────────────────────────────

    public static IReadOnlyList<WCCategory> ParseCategories(JsonElement json)
    {
        if (!json.TryGetProperty("class", out var classes) || classes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var tops = new List<WCCategory>();
        var children = new Dictionary<string, List<WCCategory>>();
        var seen = new HashSet<string>();
        foreach (var item in classes.EnumerateArray())
        {
            var id = Text(item, "type_id");
            var name = Text(item, "type_name");
            if (id is null || name is null || name.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            var parent = Text(item, "type_pid") ?? "0";
            if (parent is "0" or "")
            {
                tops.Add(new WCCategory(id, name));
            }
            else
            {
                children.GetOrAddNew(parent).Add(new WCCategory(id, name));
            }
        }

        if (tops.Count == 0)
        {
            // 站点只返回一层分类:全部当一级。
            return children.Values.SelectMany(v => v).ToList();
        }

        var result = new List<WCCategory>();
        var known = tops.Select(t => t.Id).ToHashSet();
        foreach (var top in tops)
        {
            if (children.TryGetValue(top.Id, out var kids) && kids.Count > 0)
            {
                result.Add(top with { IsGroup = true });
                result.AddRange(kids.Select(k => k with { Group = top.Name }));
            }
            else
            {
                result.Add(top);
            }
        }

        // 父分类缺失的孤儿子分类提升为一级,别让它们消失。
        foreach (var (parent, kids) in children.Where(kv => !known.Contains(kv.Key)))
        {
            result.AddRange(kids);
        }

        return result;
    }

    private static WCPage PageFrom(JsonElement json, int page, WCSource source)
    {
        var items = new List<WCItem>();
        if (json.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var raw in list.EnumerateArray())
            {
                if (ParseItem(raw, source) is { } item)
                {
                    items.Add(item);
                }
            }
        }

        var totalPages = IntOf(json, "pagecount");
        // pagecount 缺失时按「本页是否够 20 条」兜底。
        var hasMore = totalPages > 0 ? page < totalPages : items.Count >= 20;
        return new WCPage(items, page, hasMore);
    }

    public static WCItem? ParseItem(JsonElement raw, WCSource source)
    {
        var id = Text(raw, "vod_id");
        var name = Text(raw, "vod_name");
        if (id is null || string.IsNullOrEmpty(name))
        {
            return null;
        }

        return new WCItem(id, name,
            CatalogHtml.FixUrl(Text(raw, "vod_pic") ?? string.Empty, source.Root),
            Text(raw, "vod_remarks") ?? string.Empty,
            Text(raw, "type_id"));
    }

    /// <summary>vod_play_url:「第1集$url#第2集$url」,多线路用 $$$ 分隔;优先选 m3u8 数量最多的线路。</summary>
    public static IReadOnlyList<WCEpisode> ParseEpisodes(JsonElement raw, WCSource source)
    {
        var value = Text(raw, "vod_play_url");
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        var chosen = value.Split("$$$")
            .OrderByDescending(line => line.ToLowerInvariant().Split(".m3u8").Length - 1)
            .FirstOrDefault() ?? string.Empty;
        var episodes = new List<WCEpisode>();
        foreach (var chunk in chosen.Split('#'))
        {
            var trimmed = chunk.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var separator = trimmed.IndexOf('$');
            var name = separator > 0 ? trimmed[..separator] : null;
            var address = separator > 0 ? trimmed[(separator + 1)..] : trimmed;
            var url = CatalogHtml.FixUrl(address, source.Root);
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            episodes.Add(new WCEpisode(episodes.Count + 1, url,
                string.IsNullOrEmpty(name) ? $"第 {episodes.Count + 1} 集" : name));
        }

        return episodes;
    }

    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() is { Length: > 0 } text ? text : null
            : null;

    private static int? IntOf(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number) ? number : null;

    private static void AddFact(List<(string, string)> facts, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            facts.Add((label, value));
        }
    }
}

/// <summary>Dictionary 扩展:取或建列表。</summary>
internal static class MacCmsDictionaryExtensions
{
    public static List<T> GetOrAddNew<TKey, T>(this Dictionary<TKey, List<T>> dictionary, TKey key)
        where TKey : notnull
    {
        if (!dictionary.TryGetValue(key, out var list))
        {
            list = [];
            dictionary[key] = list;
        }

        return list;
    }
}

/// <summary>JsonElement 落地副本(防止 using document 释放后访问)。</summary>
internal static class JsonElementExtensions
{
    public static void CloneInto(this JsonElement element, out JsonElement clone) =>
        clone = element.Clone();
}
