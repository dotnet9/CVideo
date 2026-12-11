using System.Text.Json;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 爱看片片(ikanpp)适配器。
/// 站点是 Next.js 应用,页面数据在 self.__next_f.push([...]) 的 RSC 负载里:
/// 列表/搜索可走站内接口(/api/library/browse、/api/suggest),失败退回页面解析;
/// 详情 = /title/&lt;entityId&gt; 的负载里取 entity;
/// 播放 = /api/lines?title=&lt;entityId&gt; 返回各线路分集,优先挑直链 m3u8 最多的线路。
/// </summary>
public sealed class IKanPPCatalogProvider : IWebCatalogProvider
{
    public const string UserAgent = WebCatalogSupport.DefaultUserAgent;

    /// <summary>entity 找不到时的空对象落副本(避免悬空 JsonElement)。</summary>
    private static readonly JsonElement EmptyObject = BuildEmptyObject();

    private static JsonElement BuildEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static readonly string[] Zones = ["movie", "tv", "anime", "variety", "documentary", "short"];
    private static readonly string[] ZoneTitles = ["电影", "电视剧", "动漫", "综艺", "纪录片", "短剧"];

    private static readonly string[] Genres =
    [
        "动作", "喜剧", "爱情", "科幻", "悬疑", "犯罪", "警匪", "枪战", "谍战", "惊悚",
        "恐怖", "战争", "灾难", "冒险", "奇幻", "魔幻", "武侠", "历史", "剧情", "传记",
        "动画", "歌舞",
    ];

    /// <summary>适配器内置分类骨架:二级 id 用「专区?genre=类型」记下筛选条件。</summary>
    public static IReadOnlyList<WCCategory> DefaultCategories { get; } = BuildDefaults();

    private static IReadOnlyList<WCCategory> BuildDefaults()
    {
        var result = new List<WCCategory>();
        for (var i = 0; i < Zones.Length; i++)
        {
            result.Add(new WCCategory(Zones[i], ZoneTitles[i]));
            foreach (var genre in Genres)
            {
                result.Add(new WCCategory($"{Zones[i]}?genre={Uri.EscapeDataString(genre)}", genre, ZoneTitles[i]));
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
            var root = source.Root;
            var html = await CatalogHttp.FetchPageAsync(root + "/", source.UserAgent, source.Referer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new WCPage(ParseItems(html, source), 1, HasMore: false);
        }

        // 站内列表接口:同时支持专区与类型筛选,并带总数/总页数;不可用时退回页面解析(只保证第一页)。
        try
        {
            return await BrowseAsync(source, category.Id, page, cancellationToken).ConfigureAwait(false);
        }
        catch (CatalogHttpException)
        {
            if (page > 1)
            {
                return new WCPage([], page, HasMore: false);
            }

            var path = category.Id.Split('?')[0];
            var html = await CatalogHttp.FetchPageAsync(source.Root + "/" + path, source.UserAgent, source.Referer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new WCPage(ParseItems(html, source), page, HasMore: false);
        }
    }

    private static async Task<WCPage> BrowseAsync(WCSource source, string categoryId, int page, CancellationToken ct)
    {
        var parts = categoryId.Split('?', 2);
        var type = parts[0];
        var query = $"type={Uri.EscapeDataString(type)}&page={Math.Max(1, page)}&limit=24&sort=time_added";
        if (parts.Length > 1)
        {
            foreach (var pair in parts[1].Split('&'))
            {
                if (pair.StartsWith("genre=", StringComparison.Ordinal))
                {
                    query += "&" + pair;
                }
            }
        }

        var data = await CatalogHttp.FetchBytesAsync(source.Root + "/api/library/browse?" + query,
            new Dictionary<string, string>
            {
                ["User-Agent"] = source.UserAgent,
                ["Referer"] = source.Root + "/",
                ["Accept"] = "application/json",
            }, cancellationToken: ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(data));
        var root = document.RootElement;
        if (!root.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new CatalogHttpException(0, "列表接口返回的不是 JSON");
        }

        var items = new List<WCItem>();
        foreach (var raw in list.EnumerateArray())
        {
            var id = Text(raw, "id");
            var title = Text(raw, "title");
            if (id is null || title is null)
            {
                continue;
            }

            items.Add(new WCItem(id, title,
                CatalogHtml.FixUrl(Text(raw, "cover") ?? string.Empty, source.Root),
                Text(raw, "remarks") ?? string.Empty,
                type.Length == 0 ? null : type));
        }

        var pageCount = root.TryGetProperty("pagecount", out var count) && count.TryGetInt32(out var parsed)
            ? parsed : 1;
        return new WCPage(items, page, page < pageCount);
    }

    public async Task<WCPage> SearchAsync(WCSource source, string keyword, int page,
        CancellationToken cancellationToken = default)
    {
        if (page > 1)
        {
            return new WCPage([], page, HasMore: false);
        }

        var encoded = WebCatalogSupport.QueryEncoded(keyword);
        // 搜索下拉接口 /api/suggest 直接返回规范条目;不可用退回搜索页解析。
        try
        {
            var data = await CatalogHttp.FetchBytesAsync(
                source.Root + "/api/suggest?q=" + encoded + "&limit=24",
                new Dictionary<string, string>
                {
                    ["User-Agent"] = source.UserAgent,
                    ["Referer"] = source.Root + "/search",
                    ["Accept"] = "application/json",
                }, cancellationToken: cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(data));
            var root = document.RootElement;
            if (!root.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                throw new CatalogHttpException(0, "搜索接口返回的不是 JSON");
            }

            var seen = new HashSet<string>();
            var items = new List<WCItem>();
            foreach (var raw in list.EnumerateArray())
            {
                var id = Text(raw, "id");
                var title = Text(raw, "title");
                if (id is null || title is null)
                {
                    continue;
                }

                var cover = Text(raw, "poster") ?? string.Empty;
                var year = Text(raw, "year") ?? string.Empty;
                // 站点会给同一部片留新旧两个条目:同海报+同年份合并成一条。
                if (!seen.Add(cover.Length == 0 ? $"{title}#{year}" : $"{cover}#{year}"))
                {
                    continue;
                }

                items.Add(new WCItem(id, title, CatalogHtml.FixUrl(cover, source.Root),
                    Text(raw, "status") ?? string.Empty, Text(raw, "type")));
            }

            return new WCPage(items, 1, HasMore: false);
        }
        catch (CatalogHttpException)
        {
            var html = await CatalogHttp.FetchPageAsync(source.Root + "/search?q=" + encoded,
                source.UserAgent, source.Referer, cancellationToken: cancellationToken).ConfigureAwait(false);
            return new WCPage(ParseItems(html, source), page, HasMore: false);
        }
    }

    public async Task<WCDetail> DetailAsync(WCSource source, string itemId,
        CancellationToken cancellationToken = default)
    {
        var titlePath = source.Root + "/title/" + itemId;
        var html = await CatalogHttp.FetchPageAsync(titlePath, source.UserAgent, source.Referer,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var payload = RscText(html);
        // 站点会按标题重排条目 ID(旧 ID 308 跳新 ID):以 canonical 里的 ID 为准取 entity。
        var entityId = CatalogHtml.First(
            @"<link[^>]+rel=""canonical""[^>]+href=""[^""]*/title/(ik\d+)", html) ?? itemId;
        var objects = JsonObjectsContaining(payload, $"\"entityId\":\"{entityId}\"");
        var entity = objects.FirstOrDefault(o =>
            Text(o, "cover") is not null && Text(o, "description") is not null);
        if (entity.ValueKind != JsonValueKind.Object)
        {
            entity = objects.FirstOrDefault(o => o.ValueKind == JsonValueKind.Object);
        }

        if (entity.ValueKind != JsonValueKind.Object)
        {
            entity = EmptyObject;
        }

        var title = Text(entity, "title") ?? string.Empty;
        if (title.Length == 0)
        {
            if (html.Contains("回家TV") || html.Contains("Unavailable For Legal Reasons"))
            {
                throw new CatalogHttpException(0, "站点返回了访问限制页,请稍后重试");
            }

            throw new CatalogHttpException(0, "没有找到条目资料");
        }

        var facts = new List<(string, string)>();
        AddFact(facts, "类型", Strings(entity, "genres"));
        AddFact(facts, "年份", Text(entity, "year"));
        AddFact(facts, "地区", Text(entity, "region"));
        AddFact(facts, "导演", Strings(entity, "directors"));
        AddFact(facts, "主演", Strings(entity, "actors"));
        AddFact(facts, "状态", Text(entity, "status"));

        var description = Text(entity, "description") ?? string.Empty;
        var episodes = await LinesAsync(source, itemId, titlePath, cancellationToken).ConfigureAwait(false);
        var item = new WCItem(itemId, title,
            CatalogHtml.FixUrl(Text(entity, "cover") ?? string.Empty, source.Root),
            Text(entity, "status") ?? string.Empty,
            Text(entity, "type"));
        return new WCDetail(item, episodes,
            description.Length == 0 ? [] : [description], facts);
    }

    public Task<WCStream> StreamAsync(WCSource source, WCEpisode episode, CancellationToken cancellationToken = default)
    {
        var raw = CatalogHtml.FixUrl(episode.PageUrl, source.Root);
        if (!Uri.TryCreate(raw, UriKind.Absolute, out _))
        {
            throw new CatalogHttpException(0, "播放地址无效");
        }

        var looksLikePage = raw.Contains("/api/play", StringComparison.Ordinal);
        return Task.FromResult(new WCStream(raw,
            new Dictionary<string, string>
            {
                ["User-Agent"] = source.UserAgent,
                ["Referer"] = source.Referer,
                ["Accept"] = "*/*",
            },
            IsHls: raw.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || looksLikePage));
    }

    public Task<byte[]> CoverBytesAsync(WCSource source, string coverUrl, CancellationToken cancellationToken = default) =>
        WebCatalogSupport.CoverBytesAsync(source, coverUrl, cancellationToken);

    // ── 列表解析(RSC 负载) ──────────────────────────────────────────────────

    public static IReadOnlyList<WCItem> ParseItems(string html, WCSource source)
    {
        var payload = RscText(html);
        if (payload.Length == 0)
        {
            return [];
        }

        var seen = new HashSet<string>();
        var items = new List<WCItem>();
        foreach (var raw in JsonObjectsContaining(payload, "\"entityId\":\"ik"))
        {
            var id = Text(raw, "entityId");
            var title = Text(raw, "title");
            if (id is null || !id.StartsWith("ik", StringComparison.Ordinal)
                || title is null || !seen.Add(id))
            {
                continue;
            }

            var remark = Text(raw, "updateBadge")
                ?? Text(raw, "episodes_info")
                ?? Text(raw, "remarks")
                ?? string.Empty;
            items.Add(new WCItem(id, title,
                CatalogHtml.FixUrl(Text(raw, "cover") ?? string.Empty, source.Root),
                remark, Text(raw, "type")));
            if (items.Count >= 240)
            {
                break;
            }
        }

        return items;
    }

    // ── 分集(/api/lines,挑直链 m3u8 最多的线路) ─────────────────────────────

    private static async Task<IReadOnlyList<WCEpisode>> LinesAsync(
        WCSource source, string itemId, string referer, CancellationToken ct)
    {
        try
        {
            var data = await CatalogHttp.FetchBytesAsync(
                source.Root + "/api/lines?title=" + WebCatalogSupport.QueryEncoded(itemId),
                new Dictionary<string, string>
                {
                    ["User-Agent"] = source.UserAgent,
                    ["Referer"] = referer,
                    ["Accept"] = "*/*",
                    ["Sec-Fetch-Site"] = "same-origin",
                    ["Sec-Fetch-Mode"] = "cors",
                    ["Sec-Fetch-Dest"] = "empty",
                }, cancellationToken: ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(data));
            if (!document.RootElement.TryGetProperty("lines", out var lines)
                || lines.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            JsonElement? best = null;
            var bestScore = -1;
            foreach (var line in lines.EnumerateArray())
            {
                if (!line.TryGetProperty("episodes", out var episodes)
                    || episodes.ValueKind != JsonValueKind.Array || episodes.GetArrayLength() == 0)
                {
                    continue;
                }

                var direct = episodes.EnumerateArray().Count(ep =>
                    Text(ep, "url") is { } url
                    && url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    && !url.Contains("/api/play", StringComparison.Ordinal));
                var score = direct * 1000 + episodes.GetArrayLength();
                if (score > bestScore)
                {
                    bestScore = score;
                    best = episodes;
                }
            }

            if (best is null)
            {
                return [];
            }

            var result = new List<WCEpisode>();
            var index = 0;
            foreach (var raw in best.Value.EnumerateArray())
            {
                index++;
                var address = CatalogHtml.FixUrl(Text(raw, "url") ?? string.Empty, source.Root);
                if (address.Length == 0)
                {
                    continue;
                }

                var name = Text(raw, "name") ?? $"第 {index} 集";
                result.Add(new WCEpisode(index, address, name));
            }

            return result;
        }
        catch (Exception ex) when (ex is CatalogHttpException or JsonException)
        {
            return [];
        }
    }

    // ── RSC 负载工具 ─────────────────────────────────────────────────────────

    /// <summary>把 HTML 里所有 self.__next_f.push([1,"…"]) 的字符串解码拼接。</summary>
    public static string RscText(string html)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(
            html, @"self\.__next_f\.push\(\[1,""((?:[^""\\]|\\.)*)""\]\)");
        var output = new System.Text.StringBuilder();
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            try
            {
                using var document = JsonDocument.Parse("\"" + match.Groups[1].Value + "\"");
                output.Append(document.RootElement.GetString());
            }
            catch (JsonException)
            {
                // 解不了的片段跳过。
            }
        }

        return output.ToString();
    }

    /// <summary>找出负载里所有包含指定片段的 JSON 对象(花括号配对,跳过字符串内部)。</summary>
    public static IReadOnlyList<JsonElement> JsonObjectsContaining(string text, string needle)
    {
        var results = new List<JsonElement>();
        var searchFrom = 0;
        while (searchFrom < text.Length)
        {
            var hit = text.IndexOf(needle, searchFrom, StringComparison.Ordinal);
            if (hit < 0)
            {
                break;
            }

            var braceStart = text.LastIndexOf('{', hit);
            if (braceStart >= 0 && MatchingBrace(text, braceStart) is { } end && end > braceStart)
            {
                try
                {
                    using var document = JsonDocument.Parse(text[braceStart..(end + 1)]);
                    results.Add(document.RootElement.Clone());
                }
                catch (JsonException)
                {
                    // 片段不是完整 JSON 就跳过。
                }
            }

            searchFrom = hit + needle.Length;
        }

        return results;
    }

    private static int? MatchingBrace(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var index = start; index < text.Length; index++)
        {
            var code = text[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (code == '\\')
                {
                    escaped = true;
                }
                else if (code == '"')
                {
                    inString = false;
                }
            }
            else if (code == '"')
            {
                inString = true;
            }
            else if (code == '{')
            {
                depth++;
            }
            else if (code == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return index;
                }
            }
        }

        return null;
    }

    // ── 小工具 ───────────────────────────────────────────────────────────────

    private static string? Text(JsonElement element, string key)
    {
        if (!element.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim() is { Length: > 0 } text
                && text is not ("$undefined" or "$null" or "$NaN") ? text : null,
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static string? Strings(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
            ? string.Join("、", value.EnumerateArray()
                .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null)
                .Where(s => !string.IsNullOrEmpty(s)))
            : null;

    private static void AddFact(List<(string, string)> facts, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            facts.Add((label, value));
        }
    }
}
