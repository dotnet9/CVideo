using CVideo.Content.Hongguo;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 适配器注册表:kind 字符串(大小写不敏感)→ 实现,未知返回 null。
/// 站点源由用户按源清单格式导入(kind 写在清单条目里);
/// 唯一例外是红果短剧——免登录免 Key 的内置源,ohg.exe 缺失时界面自动隐藏。
/// </summary>
public static class WebCatalogProviders
{
    /// <summary>内置红果源(免导入,始终可用性由 ohg.exe 是否存在决定)。</summary>
    public static readonly WCSource HongguoSource =
        new("hongguo", HongguoCatalogProvider.SourceName, "hongguo://local", string.Empty, string.Empty);

    /// <summary>受支持的网页源 kind;清单里「哪些 kind 归网页源」从这里推导,新增适配器只改这一处。</summary>
    public static readonly string[] SupportedKinds = ["fofo", "hongguo", "ikanpp", "iyf", "maccms"];

    public static IWebCatalogProvider? Create(string kind) => kind.ToLowerInvariant() switch
    {
        "fofo" => new FoFoCatalogProvider(),
        "hongguo" => new HongguoCatalogProvider(),
        "ikanpp" => new IKanPPCatalogProvider(),
        "iyf" => new IYFCatalogProvider(),
        "maccms" => new MacCMSCatalogProvider(),
        _ => null,
    };

    /// <summary>导入清单时判断 kind 是否为可驱动的网页源。</summary>
    public static bool IsSupportedKind(string? kind) =>
        kind is not null && SupportedKinds.Contains(kind.ToLowerInvariant());
}
