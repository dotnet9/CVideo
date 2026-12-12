using System.Globalization;
using System.Text.Json;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 苹果CMS(MacCMS V10)通用适配器——全应用唯一的一份 MacCMS 实现:资源页、网络影院聚合、
/// AI 工具都经统一接口(IWebCatalogProvider)走这里,不再有第二份解析。
/// 接口形如 https://example.com/api.php/provide/vod/?ac=list:
/// 分类 = ac=list 的 class(type_id/type_name/type_pid);
/// 列表/搜索/详情 = ac=detail 配 pg/t/wd/ids;
/// 播放 = vod_play_url 里 $$$ 分线路、# 分集、$ 分「集名$地址」。
/// 同一个字段不同站点时而给数字时而给字符串(vod_id/type_id/pagecount 两种都见过),解析一律都认。
/// 站点地址全部由用户导入,App 不内置任何源。
/// </summary>
public sealed class MacCMSCatalogProvider : IWebCatalogProvider
{
    public const string UserAgent = WebCatalogSupport.DefaultUserAgent;

    /// <summary>
    /// 苹果CMS 的 type_id 每个站不同,适配器不写死任何站的分类骨架:
    /// 分类以站点 ac=list 实时返回为准,拉不到时才退回清单/用户给的骨架。
    /// </summary>
    public static IReadOnlyList<WCCategory> DefaultCategories { get; } = [];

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
        page = Math.Max(1, page);
        if (category is null)
        {
            return FetchPageAsync(source, [("ac", "detail"), ("pg", page.ToString())], page, cancellationToken);
        }

        // 父分类页通常只有极少数直属条目,真正的列表在子分类里:点分组等于打开第一个子分类。
        var target = category.IsGroup ? FirstChild(category, source) : category;
        return FetchPageAsync(source,
            [("ac", "detail"), ("t", target.Id), ("pg", page.ToString())], page, cancellationToken);
    }

    private static WCCategory FirstChild(WCCategory group, WCSource source) =>
        source.Categories?.FirstOrDefault(c => c.Group == group.Name) ?? group;

    public Task<WCPage> SearchAsync(WCSource source, string keyword, int page,
        CancellationToken cancellationToken = default) =>
        FetchPageAsync(source,
            [("ac", "detail"), ("wd", keyword), ("pg", Math.Max(1, page).ToString())],
            Math.Max(1, page), cancellationToken);

    public async Task<WCDetail> DetailAsync(WCSource source, string itemId,
        CancellationToken cancellationToken = default)
    {
        var json = await FetchJsonAsync(source, [("ac", "detail"), ("ids", itemId)], cancellationToken)
            .ConfigureAwait(false);
        if (!json.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array
            || list.GetArrayLength() == 0)
        {
            throw new CatalogNotFoundException("没有找到这一条内容");
        }

        return ParseDetail(list[0], source) ?? throw new CatalogNotFoundException("没有找到这一条内容");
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

    private static async Task<WCPage> FetchPageAsync(
        WCSource source, IReadOnlyList<(string Key, string Value)> query, int page, CancellationToken ct)
    {
        var json = await FetchJsonAsync(source, query, ct).ConfigureAwait(false);
        return ParsePage(json, page, source);
    }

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

    private static async Task<JsonElement> FetchJsonAsync(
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

    // ── 解析(公开以便采样测试)────────────────────────────────────────────────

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

    /// <summary>一页列表:条目 + 翻页。站点没报 pagecount 时按「本页是否够 20 条」判断还有没有下一页。</summary>
    public static WCPage ParsePage(JsonElement json, int page, WCSource source)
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
        var total = IntOf(json, "total");
        var hasMore = totalPages > 0 ? page < totalPages : items.Count >= 20;
        return new WCPage(items, page, hasMore,
            TotalPages: totalPages > 0 ? totalPages : (hasMore ? page + 1 : page),
            TotalCount: total > 0 ? total : items.Count);
    }

    public static WCItem? ParseItem(JsonElement raw, WCSource source)
    {
        var id = Text(raw, "vod_id");
        var name = Text(raw, "vod_name");
        if (id is null || name is null)
        {
            return null;
        }

        return new WCItem(id, name,
            CatalogHtml.FixUrl(Text(raw, "vod_pic") ?? string.Empty, source.Root),
            Text(raw, "vod_remarks") ?? string.Empty,
            Text(raw, "type_id"),
            CategoryName: Text(raw, "type_name"),
            Year: Text(raw, "vod_year"));
    }

    /// <summary>
    /// vod_play_url 以 $$$ 分线路、# 分集、$ 分「集名$地址」;线路名取 vod_play_from(按位置对应,缺名给「线路N」)。
    /// 只留 http(s) 地址:磁力/网盘链接等没法直接播。
    /// </summary>
    public static IReadOnlyList<WCLine> ParseLines(JsonElement raw, WCSource source)
    {
        var value = Text(raw, "vod_play_url");
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        var names = (Text(raw, "vod_play_from") ?? string.Empty).Split("$$$");
        var groups = value.Split("$$$");
        var lines = new List<WCLine>();
        for (var i = 0; i < groups.Length; i++)
        {
            var episodes = ParseEpisodes(groups[i], source);
            if (episodes.Count == 0)
            {
                continue;
            }

            var name = i < names.Length && names[i].Trim().Length > 0 ? names[i].Trim() : $"线路{i + 1}";
            lines.Add(new WCLine(name, episodes));
        }

        return lines;
    }

    /// <summary>首选线路的分集:m3u8 直链最多的那条;一条 m3u8 都没有就取第一条有分集的。</summary>
    public static IReadOnlyList<WCEpisode> ParseEpisodes(JsonElement raw, WCSource source)
    {
        var lines = ParseLines(raw, source);
        if (lines.Count == 0)
        {
            return [];
        }

        var mostHls = lines.Max(CountHls);
        return mostHls > 0
            ? lines.First(line => CountHls(line) == mostHls).Episodes
            : lines[0].Episodes;
    }

    /// <summary>一条 vod 的详情:条目 + 首选线路 + 全部线路 + 简介 + 结构化字段;缺 id 或名字时给 null。</summary>
    public static WCDetail? ParseDetail(JsonElement raw, WCSource source)
    {
        if (ParseItem(raw, source) is not { } item)
        {
            return null;
        }

        var lines = ParseLines(raw, source);
        var overview = Text(raw, "vod_content");
        var paragraphs = new List<string>();
        if (overview is { Length: > 0 })
        {
            paragraphs.Add(CatalogHtml.StripTags(overview));
        }

        var rating = ScoreOf(raw);
        var meta = new WCMeta(item.CategoryName, item.Year, Text(raw, "vod_area"), Text(raw, "vod_director"),
            Text(raw, "vod_actor") ?? string.Empty, overview, rating);

        var facts = new List<(string, string)>();
        foreach (var (label, key) in new[] { ("类型", "type_name"), ("年份", "vod_year"), ("地区", "vod_area"),
                     ("语言", "vod_lang"), ("导演", "vod_director"), ("主演", "vod_actor") })
        {
            AddFact(facts, label, Text(raw, key));
        }

        if (rating > 0)
        {
            facts.Add(("评分", rating.ToString("0.0", CultureInfo.InvariantCulture)));
        }

        AddFact(facts, "备注", Text(raw, "vod_remarks"));
        var preferred = lines.Count == 0 ? (IReadOnlyList<WCEpisode>)[]
            : ParseEpisodes(raw, source);
        return new WCDetail(item, preferred, paragraphs, facts, lines, meta);
    }

    private static int CountHls(WCLine line) =>
        line.Episodes.Count(episode => episode.PageUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase));

    private static List<WCEpisode> ParseEpisodes(string group, WCSource source)
    {
        var episodes = new List<WCEpisode>();
        foreach (var chunk in group.Split('#'))
        {
            var trimmed = chunk.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var separator = trimmed.IndexOf('$');
            var name = separator > 0 ? trimmed[..separator].Trim() : null;
            var address = (separator > 0 ? trimmed[(separator + 1)..] : trimmed).Trim();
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

    /// <summary>取字符串字段;站点把数字写成 JSON 数字时也取得到(统一成数字的原文)。</summary>
    private static string? Text(JsonElement element, string key)
    {
        if (!element.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : null,
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static int IntOf(JsonElement element, string key)
    {
        if (!element.TryGetProperty(key, out var value))
        {
            return 0;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number
            : value.ValueKind == JsonValueKind.String
              && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
    }

    /// <summary>评分 vod_score:数字或数字字符串都认;站点写「0」或空视为没有。</summary>
    private static double ScoreOf(JsonElement element)
    {
        if (!element.TryGetProperty("vod_score", out var value))
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String
               && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }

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
