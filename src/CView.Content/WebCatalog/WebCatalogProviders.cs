namespace CVideo.Content.WebCatalog;

/// <summary>
/// 适配器注册表:kind 字符串(大小写不敏感)→ 实现,未知返回 null。
/// 默认源仅收录 CVideo 同款的正规影视站;站点地址以用户导入为准。
/// </summary>
public static class WebCatalogProviders
{
    /// <summary>受支持的网页源 kind。</summary>
    public static readonly string[] SupportedKinds = ["fofo", "ikanpp", "iyf", "maccms"];

    public static IWebCatalogProvider? Create(string kind) => kind.ToLowerInvariant() switch
    {
        "fofo" => new FoFoCatalogProvider(),
        "ikanpp" => new IKanPPCatalogProvider(),
        "iyf" => new IYFCatalogProvider(),
        "maccms" => new MacCMSCatalogProvider(),
        _ => null,
    };

    /// <summary>导入清单时判断 kind 是否为可驱动的网页源。</summary>
    public static bool IsSupportedKind(string? kind) =>
        kind is not null && SupportedKinds.Contains(kind.ToLowerInvariant());
}

/// <summary>内置默认源(正规影视站;用户导入的源覆盖这些默认值)。</summary>
public static class WebCatalogRegistry
{
    public static IReadOnlyList<WCSource> Defaults { get; } =
    [
        new("fofo", "FoFo影院", "https://www.fofo33.com",
            FoFoCatalogProvider.UserAgent, "https://www.fofo33.com/",
            Categories: FoFoCatalogProvider.DefaultCategories),
        new("ikanpp", "爱看片片", "https://www.ikanpp.com",
            IKanPPCatalogProvider.UserAgent, "https://www.ikanpp.com/",
            Categories: IKanPPCatalogProvider.DefaultCategories),
        new("iyf", "Kubb", "https://www.kubb.tv",
            IYFCatalogProvider.UserAgent, "https://www.kubb.tv/",
            Categories: IYFCatalogProvider.DefaultCategories),
    ];
}
