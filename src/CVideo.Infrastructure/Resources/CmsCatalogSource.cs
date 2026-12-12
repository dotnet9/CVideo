using CVideo.Content.WebCatalog;

namespace CVideo.Infrastructure.Resources;

/// <summary>
/// 把资源库里的 CMS 接口源包成统一接口(IWebCatalogProvider)的网页源:
/// 接口地址走 ApiBase 原样直达;站点根取接口地址的源站,给相对封面链接落地用。
/// </summary>
public static class CmsCatalogSource
{
    public static WCSource Of(ResourceSource source)
    {
        var root = Uri.TryCreate(source.ApiUrl, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Authority).TrimEnd('/')
            : source.ApiUrl.TrimEnd('/');
        return new WCSource("maccms", source.Name, root, WebCatalogSupport.DefaultUserAgent,
            root + "/", ApiBase: source.ApiUrl);
    }
}
