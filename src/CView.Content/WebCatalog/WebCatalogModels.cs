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

/// <summary>列表/搜索结果里的一条。</summary>
public sealed record WCItem(string Id, string Title, string CoverUrl, string Remark, string? CategoryId = null);

/// <summary>一页列表与翻页标记。</summary>
public sealed record WCPage(IReadOnlyList<WCItem> Items, int Page, bool HasMore);

/// <summary>一集:PageUrl 是适配器内部寻址(可能带自定义 scheme,如 fofo://play/sid)。</summary>
public sealed record WCEpisode(int Index, string PageUrl, string Title);

/// <summary>详情:条目 + 分集 + 正文段落 + 结构化信息(label:value)。</summary>
public sealed record WCDetail(
    WCItem Item,
    IReadOnlyList<WCEpisode> Episodes,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<(string Label, string Value)> Facts);

/// <summary>可播放地址 + 请求头(libvlc 需要带 Referer/UA 的站点)。</summary>
public sealed record WCStream(string Url, IReadOnlyDictionary<string, string> Headers, bool IsHls);
