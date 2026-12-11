using System.Text.Json;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 爱壹帆(iyf.tv)/Kubb 适配器。
/// Angular 应用,数据两层来源:频道页服务端渲染的 var injectJson = {...}(海报清晰),
/// 与 m10.&lt;域名&gt; / v3 接口(列表分页/搜索/详情/分集/播放)。
/// 接口要求 vv/pub 签名:vv = md5(publicKey + "&amp;" + 小写查询串 + "&amp;" + privateKey),
/// 签名材料从页面 injectJson.config[0].pConfig 读取,读不到用内置兜底。
/// </summary>
public sealed class IYFCatalogProvider : IWebCatalogProvider
{
    public const string UserAgent = WebCatalogSupport.DefaultUserAgent;

    private static readonly (string Title, string TopId, (string Genre, string Id)[] Genres)[] Zones =
    [
        ("电影", "0,1,3", [("喜剧", "19"), ("爱情", "20"), ("动作", "21"), ("犯罪", "22"), ("科幻", "23"),
            ("奇幻", "24"), ("冒险", "25"), ("灾难", "26"), ("恐怖", "123"), ("惊悚", "27"),
            ("剧情", "28"), ("战争", "29"), ("歌舞", "30"), ("经典", "31"), ("悬疑", "32"),
            ("动画", "113"), ("同性", "124"), ("网络电影", "125")]),
        ("电视剧", "0,1,4", [("偶像", "129"), ("言情", "127"), ("爱情", "146"), ("古装", "126"), ("历史", "141"),
            ("玄幻", "142"), ("谍战", "136"), ("都市", "132"), ("历险", "143"), ("科幻", "144"),
            ("军旅", "135"), ("喜剧", "133"), ("武侠", "128"), ("江湖", "145"), ("罪案", "138"),
            ("青春", "131"), ("家庭", "130"), ("战争", "134"), ("悬疑", "137"), ("穿越", "139"),
            ("宫廷", "140"), ("神话", "147"), ("商战", "148"), ("警匪", "149"), ("动作", "150"),
            ("惊悚", "151"), ("剧情", "152"), ("同性", "153"), ("奇幻", "154")]),
        ("综艺", "0,1,5", [("真人秀", "39"), ("选秀", "38"), ("网综", "94"), ("脱口秀", "43"), ("搞笑", "40"),
            ("竞技", "91"), ("情感", "33"), ("访谈", "34"), ("演唱会", "44"), ("晚会", "92"), ("其它", "45")]),
        ("动漫", "0,1,6", [("热血", "46"), ("格斗", "47"), ("机战", "48"), ("少女", "49"), ("竞技", "51"),
            ("科幻", "52"), ("魔幻", "53"), ("爆笑", "54"), ("推理", "55"), ("冒险", "121"),
            ("恋爱", "120"), ("校园", "119"), ("治愈", "118"), ("泡面", "117"), ("穿越", "116"),
            ("灵异", "56"), ("耽美", "122"), ("剧场版", "57"), ("其它", "58")]),
        ("纪录片", "0,1,7", [("文化", "50"), ("探索", "59"), ("军事", "60"), ("解密", "61"), ("科技", "62"),
            ("历史", "63"), ("人物", "64"), ("自然", "66"), ("其它", "67")]),
        ("短剧", "0,1,8", [("偶像", "68"), ("爱情", "69"), ("言情", "72"), ("古装", "70"), ("历史", "141"),
            ("玄幻", "73"), ("谍战", "74"), ("都市", "158"), ("历险", "159"), ("科幻", "160"),
            ("军旅", "161"), ("喜剧", "162"), ("武侠", "163"), ("江湖", "164"), ("罪案", "165"),
            ("青春", "166"), ("家庭", "167"), ("战争", "168"), ("悬疑", "169"), ("穿越", "170"),
            ("宫廷", "171"), ("神话", "172"), ("商战", "175"), ("警匪", "176"), ("动作", "177"),
            ("惊悚", "178"), ("剧情", "179"), ("同性", "180"), ("奇幻", "181")]),
    ];

    private static readonly string[] DramaRegions = ["大陆", "香港", "台湾", "日本", "韩国", "欧美", "英国", "泰国", "其它"];

    private static readonly Dictionary<string, string> LandingPaths = new()
    {
        ["0,1,3"] = "movie",
        ["0,1,4"] = "drama",
        ["0,1,5"] = "variety",
        ["0,1,6"] = "anime",
        ["0,1,7"] = "documentary",
        ["0,1,8"] = "short",
    };

    /// <summary>适配器内置分类骨架:二级 id =「一级 cid,站点类型 id」或「一级?region=地区」。</summary>
    public static IReadOnlyList<WCCategory> DefaultCategories { get; } = BuildDefaults();

    private static IReadOnlyList<WCCategory> BuildDefaults()
    {
        var result = new List<WCCategory>();
        foreach (var (title, topId, genres) in Zones)
        {
            result.Add(new WCCategory(topId, title));
            if (title == "电视剧")
            {
                foreach (var region in DramaRegions)
                {
                    result.Add(new WCCategory($"{topId}?region={Uri.EscapeDataString(region)}", region, title));
                }
            }

            foreach (var (genreTitle, genreId) in genres)
            {
                result.Add(new WCCategory($"{topId},{genreId}", genreTitle, title));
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
            return await ListHomeAsync(source, page, cancellationToken).ConfigureAwait(false);
        }

        var (cid, region) = ParseCategoryQuery(category.Id);
        var items = new List<WCItem>();
        if (page <= 1 && region is null && LandingPaths.TryGetValue(cid, out var landing))
        {
            // 频道页路径:服务端渲染的海报比列表接口里的动图更清晰。
            try
            {
                items.AddRange(await SsrItemsAsync("/" + landing, source, cancellationToken).ConfigureAwait(false));
            }
            catch (CatalogHttpException)
            {
                // SSR 失败不影响接口列表。
            }
        }

        try
        {
            var listed = await SearchListAsync(source, cid, region, page, cancellationToken).ConfigureAwait(false);
            items = Merge(items, listed.Items);
            return new WCPage(items, page, listed.HasMore);
        }
        catch (CatalogHttpException) when (items.Count > 0)
        {
            return new WCPage(items, page, HasMore: false);
        }
    }

    public async Task<WCPage> SearchAsync(WCSource source, string keyword, int page,
        CancellationToken cancellationToken = default)
    {
        var trimmed = keyword.Trim();
        if (trimmed.Length == 0)
        {
            return new WCPage([], page, HasMore: false);
        }

        // 站点真实搜索:/api/list/Search 用 tags 传关键词。
        var query = $"cinema=1&page={Math.Max(1, page)}&size=24&orderby=0&desc=1"
            + "&isserial=-1&isIndex=-1&isfree=-1&isVertical=-1&v=1&tags="
            + WebCatalogSupport.QueryEncoded(trimmed);
        var root = await ApiGetAsync(ApiHost(source) + "/api/list/Search", query, source, cancellationToken)
            .ConfigureAwait(false);
        var first = InfoArray(root).FirstOrDefault();
        if (first.ValueKind == JsonValueKind.Undefined)
        {
            return new WCPage([], page, HasMore: false);
        }

        var (items, hasMore) = ListFrom(first, page);
        return new WCPage(items, page, hasMore);
    }

    public async Task<WCDetail> DetailAsync(WCSource source, string itemId,
        CancellationToken cancellationToken = default)
    {
        var key = WebCatalogSupport.QueryEncoded(itemId);
        var query = $"ispath=false&cinema=1&id={key}&device=desktop&player=CkPlayer"
            + "&tech=HLS&country=HU&lang=cns&v=1";
        var root = await ApiGetAsync(ApiV3(source) + "/video/detail", query, source, cancellationToken)
            .ConfigureAwait(false);
        var raw = InfoArray(root).FirstOrDefault();
        if (raw.ValueKind == JsonValueKind.Undefined)
        {
            throw new CatalogHttpException(0, "没有找到条目资料");
        }

        var title = Text(raw, "title") ?? string.Empty;
        if (title.Length == 0)
        {
            throw new CatalogHttpException(0, "没有找到条目标题");
        }

        var facts = new List<(string, string)>();
        AddFact(facts, "频道", Text(raw, "channel"));
        AddFact(facts, "类型", Text(raw, "videoType"));
        AddFact(facts, "地区", Text(raw, "regional"));
        AddFact(facts, "语言", Text(raw, "language"));
        AddFact(facts, "导演", Text(raw, "directors"));
        AddFact(facts, "主演", Text(raw, "stars"));
        AddFact(facts, "评分", Text(raw, "score"));
        var isSerial = Bool(raw, "isSerial");
        var serialCount = IntOf(raw, "serialCount") ?? 0;
        if (isSerial && serialCount > 0)
        {
            facts.Add(("集数", $"{serialCount} 集"));
        }

        var cid = Text(raw, "cid") ?? string.Empty;
        var episodes = new List<WCEpisode>();
        if (isSerial)
        {
            var listQuery = $"cinema=1&vid={key}&lsk=1&taxis=0&cid={cid}&v=1";
            try
            {
                var listObject = await ApiGetAsync(ApiV3(source) + "/video/languagesplaylist",
                    listQuery, source, cancellationToken).ConfigureAwait(false);
                var first = InfoArray(listObject).FirstOrDefault();
                if (first.ValueKind != JsonValueKind.Undefined
                    && first.TryGetProperty("playList", out var playList)
                    && playList.ValueKind == JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var entry in playList.EnumerateArray())
                    {
                        index++;
                        if (Text(entry, "key") is not { Length: > 0 } episodeKey)
                        {
                            continue;
                        }

                        episodes.Add(new WCEpisode(index, $"iyf://ep/{episodeKey}",
                            Text(entry, "name") ?? $"第 {index} 集"));
                    }
                }
            }
            catch (Exception ex) when (ex is CatalogHttpException or JsonException)
            {
                // 分集接口失败退回单集。
            }
        }

        if (episodes.Count == 0)
        {
            episodes.Add(new WCEpisode(1, $"iyf://movie/{key}", "正片"));
        }

        var synopsis = CatalogHtml.StripTags(Text(raw, "contxt") ?? string.Empty);
        var item = new WCItem(itemId, title,
            CatalogHtml.FixUrl(Text(raw, "imgPath") ?? string.Empty, source.Root),
            string.Empty, cid);
        return new WCDetail(item, episodes,
            synopsis.Length == 0 ? [] : [synopsis], facts);
    }

    public async Task<WCStream> StreamAsync(WCSource source, WCEpisode episode,
        CancellationToken cancellationToken = default)
    {
        var address = episode.PageUrl;
        string key;
        var isEpisode = false;
        if (address.StartsWith("iyf://ep/", StringComparison.Ordinal))
        {
            key = address["iyf://ep/".Length..];
            isEpisode = true;
        }
        else if (address.StartsWith("iyf://movie/", StringComparison.Ordinal))
        {
            key = address["iyf://movie/".Length..];
        }
        else
        {
            throw new CatalogHttpException(0, "播放地址无效");
        }

        var query = $"cinema=1&id={WebCatalogSupport.QueryEncoded(key)}&a={(isEpisode ? 0 : 1)}&usersign=1"
            + "&region=GL.&device=1&isMasterSupport=1&v=1";
        var root = await ApiGetAsync(ApiV3(source) + "/video/play", query, source, cancellationToken)
            .ConfigureAwait(false);
        var info = InfoArray(root).FirstOrDefault();
        if (info.ValueKind == JsonValueKind.Undefined
            || !info.TryGetProperty("flvPathList", out var paths)
            || paths.ValueKind != JsonValueKind.Array)
        {
            throw new CatalogHttpException(0, "暂时没有可用的播放线路");
        }

        JsonElement? chosen = null;
        // 第一条常是 20 秒广告(mp4);优先正片 HLS,其次非广告直链。
        foreach (var path in paths.EnumerateArray())
        {
            var result = Text(path, "result");
            if (Bool(path, "isHls") && result is not null && result.Contains(".m3u8"))
            {
                chosen = path;
                break;
            }
        }

        chosen ??= paths.EnumerateArray().FirstOrDefault(path =>
        {
            var result = Text(path, "result");
            if (result is null || !result.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var duration = IntOf(path, "duration") ?? 0;
            return duration == 0 || duration > 30;
        });

        var raw = chosen is null ? null : Text(chosen.Value, "result");
        if (string.IsNullOrEmpty(raw))
        {
            throw new CatalogHttpException(0, "该片可能需要会员,或暂时没有可用线路");
        }

        return new WCStream(raw,
            new Dictionary<string, string> { ["User-Agent"] = source.UserAgent, ["Referer"] = source.Referer },
            IsHls: raw.Contains(".m3u8", StringComparison.OrdinalIgnoreCase));
    }

    public Task<byte[]> CoverBytesAsync(WCSource source, string coverUrl, CancellationToken cancellationToken = default) =>
        WebCatalogSupport.CoverBytesAsync(source, coverUrl, cancellationToken);

    // ── 服务端渲染的频道条目 ─────────────────────────────────────────────────

    private async Task<IReadOnlyList<WCItem>> SsrItemsAsync(string path, WCSource source, CancellationToken ct)
    {
        var data = await CatalogHttp.FetchBytesAsync(source.Root + path, PageHeaders(source),
            cancellationToken: ct).ConfigureAwait(false);
        var html = System.Text.Encoding.UTF8.GetString(data);
        var json = InjectJson(html) ?? throw new CatalogHttpException(0, "页面数据解析失败");
        if (SignatureFrom(json) is { } signature)
        {
            Remember(signature, Domain(source));
        }

        var seen = new HashSet<string>();
        var items = new List<WCItem>();
        foreach (var value in json.EnumerateObject())
        {
            if (value.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var raw in value.Value.EnumerateArray())
            {
                if (raw.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = Text(raw, "listPath") ?? Text(raw, "key");
                var title = Text(raw, "title");
                if (id is null || title is null || !seen.Add(id) || Bool(raw, "external"))
                {
                    continue;
                }

                var cover = Text(raw, "img") ?? Text(raw, "image") ?? string.Empty;
                items.Add(new WCItem(id, title, CatalogHtml.FixUrl(cover, source.Root),
                    Text(raw, "subTitle") ?? string.Empty));
            }
        }

        return items;
    }

    private async Task<WCPage> ListHomeAsync(WCSource source, int page, CancellationToken ct)
    {
        var items = new List<WCItem>();
        var hasMore = false;
        try
        {
            var html = await CatalogHttp.FetchPageAsync(source.Root + "/", source.UserAgent, source.Referer,
                cancellationToken: ct).ConfigureAwait(false);
            items.AddRange(SsrItemsFromHtml(html, source));
        }
        catch (CatalogHttpException)
        {
            // SSR 失败继续走接口。
        }

        // 首选 /api/list/Search(Kubb 等站点会关掉 /api/list/index 的签名校验但 Search 仍可用)。
        (IReadOnlyList<WCItem> Items, bool HasMore) api;
        try
        {
            api = await SearchListAsync(source, "0", null, page, ct).ConfigureAwait(false);
        }
        catch (CatalogHttpException)
        {
            api = await ApiListAsync("0", page, source, ct).ConfigureAwait(false);
        }

        items = Merge(items, api.Items);
        hasMore = api.HasMore;
        if (items.Count == 0)
        {
            throw new CatalogHttpException(0, "暂时没有内容");
        }

        return new WCPage(items, page, hasMore);
    }

    private static IReadOnlyList<WCItem> SsrItemsFromHtml(string html, WCSource source)
    {
        var json = InjectJson(html);
        if (json is null)
        {
            return [];
        }

        if (SignatureFrom(json) is { } signature)
        {
            Remember(signature, Domain(source));
        }

        var seen = new HashSet<string>();
        var items = new List<WCItem>();
        foreach (var value in json.Value.EnumerateObject())
        {
            if (value.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var raw in value.Value.EnumerateArray())
            {
                if (raw.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = Text(raw, "listPath") ?? Text(raw, "key");
                var title = Text(raw, "title");
                if (id is null || title is null || !seen.Add(id) || Bool(raw, "external"))
                {
                    continue;
                }

                var cover = Text(raw, "img") ?? Text(raw, "image") ?? string.Empty;
                items.Add(new WCItem(id, title, CatalogHtml.FixUrl(cover, source.Root),
                    Text(raw, "subTitle") ?? string.Empty));
            }
        }

        return items;
    }

    // ── 列表接口 ─────────────────────────────────────────────────────────────

    private static async Task<(IReadOnlyList<WCItem> Items, bool HasMore)> ApiListAsync(
        string cid, int page, WCSource source, CancellationToken ct)
    {
        var query = $"cinema=1&page={Math.Max(1, page)}&cid={cid}&size=24&isn=0&isfree=-1&v=1";
        var root = await ApiGetAsync(ApiHost(source) + "/api/list/index", query, source, ct).ConfigureAwait(false);
        var items = InfoArray(root)
            .Select(ItemFromList)
            .Where(i => i is not null)
            .Cast<WCItem>()
            .ToList();
        return (items, items.Count >= 24);
    }

    private static (string Cid, string? Region) ParseCategoryQuery(string id)
    {
        var parts = id.Split('?', 2);
        string? region = null;
        if (parts.Length > 1)
        {
            foreach (var pair in parts[1].Split('&'))
            {
                if (pair.StartsWith("region=", StringComparison.Ordinal))
                {
                    region = Uri.UnescapeDataString(pair["region=".Length..]);
                }
            }
        }

        return (parts[0], region);
    }

    private static async Task<(IReadOnlyList<WCItem> Items, bool HasMore)> SearchListAsync(
        WCSource source, string cid, string? region, int page, CancellationToken ct)
    {
        var query = $"cinema=1&page={Math.Max(1, page)}&size=24&orderby=0&desc=1"
            + $"&cid={cid}&isserial=-1&isIndex=-1&isfree=-1&isVertical=-1&v=1";
        if (region is not null)
        {
            query += "&region=" + WebCatalogSupport.QueryEncoded(region);
        }

        var root = await ApiGetAsync(ApiHost(source) + "/api/list/Search", query, source, ct).ConfigureAwait(false);
        var first = InfoArray(root).FirstOrDefault();
        if (first.ValueKind == JsonValueKind.Undefined)
        {
            return ([], false);
        }

        return ListFrom(first, page);
    }

    private static (IReadOnlyList<WCItem> Items, bool HasMore) ListFrom(JsonElement first, int page)
    {
        var items = new List<WCItem>();
        if (first.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array)
        {
            items = result.EnumerateArray()
                .Select(ItemFromList)
                .Where(i => i is not null)
                .Cast<WCItem>()
                .ToList();
        }

        var maxPage = IntOf(first, "maxpage") ?? 0;
        var total = IntOf(first, "recordcount") ?? 0;
        var hasMore = maxPage > 0 ? page < maxPage : total > page * items.Count;
        return (items, hasMore);
    }

    private static WCItem? ItemFromList(JsonElement raw)
    {
        var id = Text(raw, "key");
        var title = Text(raw, "title");
        if (id is null || title is null)
        {
            return null;
        }

        string remark;
        if (Bool(raw, "isSerial"))
        {
            var last = Text(raw, "lastName") ?? string.Empty;
            var total = IntOf(raw, "serialCount") ?? 0;
            remark = int.TryParse(last, out var number) && number > 0
                ? total == number && total > 0 ? $"全{total}集" : $"更新至{number}集"
                : last;
        }
        else
        {
            remark = Text(raw, "vipResource") ?? Text(raw, "score") ?? Text(raw, "rating") ?? string.Empty;
        }

        return new WCItem(id, title,
            CatalogHtml.FixUrl(Text(raw, "image") ?? string.Empty, string.Empty),
            remark);
    }

    /// <summary>SSR 与接口两边条目合并:页面链接与播放 key 的 id 不一定一致,按顺序去重补备注。</summary>
    private static List<WCItem> Merge(IReadOnlyList<WCItem> ssr, IReadOnlyList<WCItem> api)
    {
        var byId = new Dictionary<string, WCItem>();
        var order = new List<string>();
        foreach (var item in ssr)
        {
            if (byId.TryAdd(item.Id, item))
            {
                order.Add(item.Id);
            }
        }

        foreach (var item in api)
        {
            if (byId.TryGetValue(item.Id, out var existing))
            {
                if (string.IsNullOrEmpty(existing.Remark))
                {
                    byId[item.Id] = existing with { Remark = item.Remark };
                }
            }
            else
            {
                order.Add(item.Id);
                byId[item.Id] = item;
            }
        }

        return order.Select(id => byId[id]).ToList();
    }

    // ── 签名与请求 ───────────────────────────────────────────────────────────

    private readonly record struct Signature(string PublicKey, string PrivateKey);

    /// <summary>站点 pConfig 读不到时的兜底(与页面内联配置一致)。</summary>
    private static readonly Signature FallbackSignature = new(
        "CJSvDJGuD3KtE2utCLya9QzCZGmC3erDc4mEZXZCZevCp5cEcKrPcCwP3GmC3fYPMOqEcCqOpbVCJWtDpCpCs8rPJOrD64rDpbbOcCoCcPXCZ4tOM8vE3DVOJGvCp4rCJGuEJ8nPZOtDpSsOJTcDZPcC38pEJOmCp3",
        "SvDJJSvDJGuD3KtE2utC");

    private static readonly object SignatureLock = new();
    private static readonly Dictionary<string, Signature> SignatureCache = new();

    private static Signature? CachedSignature(string host)
    {
        lock (SignatureLock)
        {
            return SignatureCache.GetValueOrDefault(host);
        }
    }

    private static void Remember(Signature signature, string host)
    {
        lock (SignatureLock)
        {
            SignatureCache[host] = signature;
        }
    }

    private static void Forget(string host)
    {
        lock (SignatureLock)
        {
            SignatureCache.Remove(host);
        }
    }

    private static async Task<Signature> SignatureForAsync(WCSource source, CancellationToken ct)
    {
        var host = Domain(source);
        if (CachedSignature(host) is { } cached)
        {
            return cached;
        }

        try
        {
            var data = await CatalogHttp.FetchBytesAsync(source.Root + "/", PageHeaders(source),
                cancellationToken: ct).ConfigureAwait(false);
            if (SignatureFrom(InjectJson(System.Text.Encoding.UTF8.GetString(data))) is { } parsed)
            {
                Remember(parsed, host);
                return parsed;
            }
        }
        catch (CatalogHttpException)
        {
            // 首页拉不到就用兜底签名。
        }

        var fallback = FallbackSignature;
        Remember(fallback, host);
        return fallback;
    }

    private static Signature? SignatureFrom(JsonElement? json)
    {
        if (json is null || json.Value.ValueKind != JsonValueKind.Object
            || !json.Value.TryGetProperty("config", out var configs)
            || configs.ValueKind != JsonValueKind.Array || configs.GetArrayLength() == 0)
        {
            return null;
        }

        var first = configs.EnumerateArray().First();
        if (!first.TryGetProperty("pConfig", out var pConfig)
            || pConfig.ValueKind != JsonValueKind.Object
            || Text(pConfig, "publicKey") is not { Length: > 0 } publicKey
            || !pConfig.TryGetProperty("privateKey", out var privateKey)
            || privateKey.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var key = privateKey.EnumerateArray()
            .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null)
            .FirstOrDefault(s => !string.IsNullOrEmpty(s));
        return string.IsNullOrEmpty(key) ? null : new Signature(publicKey, key);
    }

    private static Uri SignedUrl(string baseUrl, string query, Signature signature)
    {
        var vv = WebCatalogSupport.Md5Hex(signature.PublicKey + "&" + query.ToLowerInvariant() + "&" + signature.PrivateKey);
        return new Uri($"{baseUrl}?{query}&vv={vv}&pub={signature.PublicKey}");
    }

    private static async Task<JsonElement> ApiGetAsync(
        string baseAddress, string query, WCSource source, CancellationToken ct)
    {
        var host = Domain(source);
        var signature = await SignatureForAsync(source, ct).ConfigureAwait(false);
        var root = await SendGetAsync(baseAddress, query, signature, source, ct).ConfigureAwait(false);
        if (IsSignatureError(root))
        {
            Forget(host);
            signature = await SignatureForAsync(source, ct).ConfigureAwait(false);
            root = await SendGetAsync(baseAddress, query, signature, source, ct).ConfigureAwait(false);
        }

        return root;
    }

    private static async Task<JsonElement> SendGetAsync(
        string baseAddress, string query, Signature signature, WCSource source, CancellationToken ct)
    {
        var url = SignedUrl(baseAddress, query, signature);
        var data = await CatalogHttp.FetchBytesAsync(url.ToString(), PageHeaders(source), cancellationToken: ct)
            .ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(data));
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new CatalogHttpException(0, "接口返回的不是 JSON");
        }
    }

    private static bool IsSignatureError(JsonElement root) =>
        root.TryGetProperty("data", out var data)
        && data.ValueKind == JsonValueKind.Object
        && IntOf(data, "code") == 1
        && Text(data, "msg") is { } message
        && message.Contains("签名", StringComparison.Ordinal);

    private static JsonElement[] InfoArray(JsonElement root) =>
        root.TryGetProperty("data", out var data)
        && data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty("info", out var info)
        && info.ValueKind == JsonValueKind.Array
            ? info.EnumerateArray().ToArray()
            : [];

    private static Dictionary<string, string> PageHeaders(WCSource source) => new()
    {
        ["User-Agent"] = source.UserAgent,
        ["Referer"] = source.Referer,
        ["Accept"] = "text/html,application/json,application/xhtml+xml,*/*;q=0.8",
        ["Accept-Language"] = "zh-CN,zh;q=0.9",
    };

    // ── 站点内联数据 ─────────────────────────────────────────────────────────

    private static JsonElement? InjectJson(string html)
    {
        const string marker = "var injectJson = ";
        var begin = html.IndexOf(marker, StringComparison.Ordinal);
        if (begin < 0)
        {
            return null;
        }

        begin += marker.Length;
        var end = MatchingBrace(html, begin - 1);
        if (end is null || end <= begin)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(html[begin..(end.Value + 1)]);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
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

    // ── 站点域名与小工具 ─────────────────────────────────────────────────────

    private static string Domain(WCSource source)
    {
        var host = Uri.TryCreate(source.Root, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? uri.Host
            : source.Root;
        host = host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private static string ApiHost(WCSource source) => "https://m10." + Domain(source);

    private static string ApiV3(WCSource source) => ApiHost(source) + "/v3";

    private static bool Bool(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetString() is "true" or "1",
            _ => false,
        };

    private static int? IntOf(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number) ? number : null;

    private static string? Text(JsonElement element, string key)
    {
        if (!element.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim() is { Length: > 0 } text ? text : null,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.Array => string.Join("、", value.EnumerateArray()
                .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())
                .Where(s => !string.IsNullOrEmpty(s))) is { Length: > 0 } joined ? joined : null,
            _ => null,
        };
    }

    private static void AddFact(List<(string, string)> facts, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            facts.Add((label, value));
        }
    }
}
