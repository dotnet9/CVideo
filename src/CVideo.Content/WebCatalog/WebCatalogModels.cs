namespace CVideo.Content.WebCatalog;

/// <summary>一个网页影视源(站点地址/请求头/分类骨架)。</summary>
public sealed record WCSource(
    string Kind,
    string Name,
    string BaseUrl,
    string UserAgent,
    string Referer,
    string? ApiBase = null,
    IReadOnlyList<WCCategory>? Categories = null)
{
    /// <summary>站点根:去尾斜杠;页面相对链接、封面都落在同一台。</summary>
    public string Root => BaseUrl.TrimEnd('/');
}

/// <summary>一个分类。Group = 所属分组标题(二级拍平);IsGroup = 父分类分组(点它等于打开第一个子分类)。</summary>
public sealed record WCCategory(string Id, string Name, string? Group = null, bool IsGroup = false);

/// <summary>列表/搜索结果里的一条。CategoryName / Year 站点给了才有。</summary>
public sealed record WCItem(
    string Id,
    string Title,
    string CoverUrl,
    string Remark,
    string? CategoryId = null,
    string? CategoryName = null,
    string? Year = null);

/// <summary>
/// 一页列表与翻页标记。TotalPages / TotalCount 是站点报的数(没报时按本页推一个下界),
/// 翻页以 HasMore 为准。
/// </summary>
public sealed record WCPage(
    IReadOnlyList<WCItem> Items,
    int Page,
    bool HasMore,
    int TotalPages = 0,
    int TotalCount = 0);

/// <summary>一集:PageUrl 是适配器内部寻址(可能带自定义 scheme,如 fofo://play/sid);秒数站点给了才有。</summary>
public sealed record WCEpisode(int Index, string PageUrl, string Title, int DurationSeconds = 0);

/// <summary>一条播放线路 = 一组分集。苹果CMS 用 $$$ 分隔多线路;多数站点只有一条。</summary>
public sealed record WCLine(string Name, IReadOnlyList<WCEpisode> Episodes);

/// <summary>详情里的结构化信息:站点给了哪项才有哪项(Actors 恒为字符串,便于直接拆分)。</summary>
public sealed record WCMeta(
    string? CategoryName,
    string? Year,
    string? Area,
    string? Director,
    string Actors,
    string? Overview,
    double Rating);

/// <summary>
/// 详情:条目 + 首选线路的分集 + 正文段落 + 结构化信息(label:value)。
/// Lines 是全部线路(只有一条的站点可以不给);Meta 是强类型字段。
/// </summary>
public sealed record WCDetail(
    WCItem Item,
    IReadOnlyList<WCEpisode> Episodes,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<(string Label, string Value)> Facts,
    IReadOnlyList<WCLine>? Lines = null,
    WCMeta? Meta = null)
{
    /// <summary>全部线路;适配器没分线路时,Episodes 就是唯一那条。</summary>
    public IReadOnlyList<WCLine> AllLines =>
        Lines is { Count: > 0 } lines ? lines : [new WCLine(string.Empty, Episodes)];
}

/// <summary>可播放地址 + 请求头(libvlc 需要带 Referer/UA 的站点)。</summary>
public sealed record WCStream(string Url, IReadOnlyDictionary<string, string> Headers, bool IsHls);
