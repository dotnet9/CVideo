namespace CVideo.Content.WebCatalog;

/// <summary>
/// 适配器注册表:kind 字符串(大小写不敏感)→ 实现,未知返回 null。
/// 这里只有「怎么驱动一种站点」,没有「有哪些站点」——站点源一律不内置,
/// 由用户按源清单格式导入(kind 写在清单条目里)。
/// </summary>
public static class WebCatalogProviders
{
    /// <summary>受支持的网页源 kind;清单里「哪些 kind 归网页源」从这里推导,新增适配器只改这一处。</summary>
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
