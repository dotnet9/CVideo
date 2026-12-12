using CVideo.Content.WebCatalog;
using CVideo.Infrastructure.NetworkCinema;
using CVideo.Infrastructure.Resources;
using CVideo.Infrastructure.TV;

namespace CVideo.Infrastructure.Interop;

/// <summary>
/// 一次清单导入的落地结果。「新增」与「本来就在」分开计——重导同一份清单不会翻倍;
/// 「未落库」是这次没给对应库的条目数(由另一类页面负责),用来提示到对应页面导入。
/// </summary>
public sealed record SourcesImportResult(
    int CmsAdded,
    int CmsAlreadyPresent,
    int WebAdded,
    int WebAlreadyPresent,
    int TvImported,
    int TvAlreadyPresent,
    int TvFailed,
    int Unsupported,
    int CmsDeferred,
    int WebDeferred,
    int TvDeferred,
    IReadOnlyList<string> ImportedPlaylistIds);

/// <summary>
/// 源清单落库:页面只管挑文件和拼状态行,「一条条目进哪个库、重导怎么算」只写在这里。
/// 给了哪个库就导哪一类——资源库收 CMS 接口源,网页源库收网页适配器源,电视库收 M3U 列表。
/// </summary>
public static class SourcesImportService
{
    public static async Task<SourcesImportResult> ImportAsync(
        ExternalSourcesFile file,
        ResourceDatabase? resources,
        NetworkCinemaDatabase? webCatalog,
        TVDatabase? television,
        HttpClient http,
        string? defaultCmsName = null,
        string? defaultTvName = null,
        CancellationToken cancellationToken = default)
    {
        var counts = new SourcesImportCounts();
        var importedPlaylistIds = new List<string>();
        // 网页源表建表挂在网上影院模块构造,资源页可能先于它抵达:这里幂等补一次。
        webCatalog?.Initialize();
        // 同一份清单里重复的站点也只算「本来就在」。
        var knownWebRoots = webCatalog?.GetWebSources()
            .Select(source => source.BaseUrl.Trim().TrimEnd('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        foreach (var (item, target) in SourcesImportPlanner.Plan(file).Items)
        {
            switch (target)
            {
                case SourcesImportTarget.CmsApi when resources is not null:
                {
                    var api = SourcesImportPlanner.CmsApiUrl(item).TrimEnd('/');
                    if (api.Length == 0)
                    {
                        counts.Unsupported++;
                        break;
                    }

                    if (resources.HasSource(api))
                    {
                        counts.CmsAlreadyPresent++;
                    }
                    else
                    {
                        counts.CmsAdded++;
                    }

                    resources.AddSource(NameOf(item.Name, defaultCmsName, api), api);
                    break;
                }

                case SourcesImportTarget.CmsApi:
                    counts.CmsDeferred++;
                    break;

                case SourcesImportTarget.WebCatalog when webCatalog is not null
                    && item.BaseUrl is not null && WebCatalogProviders.IsSupportedKind(item.Kind):
                {
                    var root = item.BaseUrl.Trim().TrimEnd('/');
                    if (root.Length == 0)
                    {
                        counts.Unsupported++;
                        break;
                    }

                    // 清单给了请求头就用清单的(防盗链站点各不相同),没给退回适配器通用值。
                    webCatalog.AddWebSource(item.Kind!.ToLowerInvariant(), NameOf(item.Name, null, root), root,
                        item.UserAgent ?? WebCatalogSupport.DefaultUserAgent,
                        item.Referer ?? root + "/");
                    if (knownWebRoots.Add(root))
                    {
                        counts.WebAdded++;
                    }
                    else
                    {
                        counts.WebAlreadyPresent++;
                    }

                    break;
                }

                case SourcesImportTarget.WebCatalog:
                    counts.WebDeferred++;
                    break;

                case SourcesImportTarget.Television when television is not null && item.Url is not null:
                {
                    var url = item.Url.Trim();
                    if (url.Length == 0)
                    {
                        counts.Unsupported++;
                        break;
                    }

                    if (television.FindPlaylistBySource(url) is not null)
                    {
                        counts.TvAlreadyPresent++;
                        break;
                    }

                    try
                    {
                        var text = await http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
                        var playlistId = television.ImportPlaylist(NameOf(item.Name, defaultTvName, url), url, text);
                        if (!string.IsNullOrWhiteSpace(item.EpgUrl))
                        {
                            television.SetPlaylistEpg(playlistId, item.EpgUrl);
                        }

                        importedPlaylistIds.Add(playlistId);
                        counts.TvImported++;
                    }
                    catch (Exception)
                    {
                        // 清单是用户给的:单条地址拉不动/不是 M3U 只计数,不打断其余条目。
                        counts.TvFailed++;
                    }

                    break;
                }

                case SourcesImportTarget.Television:
                    counts.TvDeferred++;
                    break;

                default:
                    counts.Unsupported++;
                    break;
            }
        }

        return counts.ToResult(importedPlaylistIds);
    }

    /// <summary>条目名:清单没写就用页面给的通用名,连通用名也没有(或为空白)时退回地址本身。</summary>
    private static string NameOf(string? name, string? fallback, string address) =>
        !string.IsNullOrWhiteSpace(name) ? name.Trim()
            : !string.IsNullOrWhiteSpace(fallback) ? fallback.Trim()
            : address;

    /// <summary>计数器:导入过程中逐条累加,收尾一次成型为不可变结果。</summary>
    private sealed class SourcesImportCounts
    {
        public int CmsAdded, CmsAlreadyPresent, WebAdded, WebAlreadyPresent;
        public int TvImported, TvAlreadyPresent, TvFailed, Unsupported, CmsDeferred, WebDeferred, TvDeferred;

        public SourcesImportResult ToResult(IReadOnlyList<string> importedPlaylistIds) =>
            new(CmsAdded, CmsAlreadyPresent, WebAdded, WebAlreadyPresent,
                TvImported, TvAlreadyPresent, TvFailed, Unsupported,
                CmsDeferred, WebDeferred, TvDeferred, importedPlaylistIds);
    }
}
