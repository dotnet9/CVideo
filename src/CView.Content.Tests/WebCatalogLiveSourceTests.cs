using System.Net;
using System.Net.Http.Headers;
using CVideo.Content.WebCatalog;
using Xunit;
using Xunit.Sdk;

namespace CVideo.Content.Tests;

/// <summary>
/// 真实免费源端到端契约测试。默认跳过，显式设置 CVIDEO_LIVE_SOURCE_TESTS=1 后执行。
/// 每个源抽样多个分类/视频，完整走列表、详情、分集和媒体探测。
/// </summary>
public sealed class WebCatalogLiveSourceTests
{
    private const int CategorySampleCount = 3;
    private const int ItemSampleCount = 2;

    [Theory]
    [InlineData("fofo")]
    [InlineData("ikanpp")]
    [InlineData("iyf")]
    [InlineData("maccms")]
    public async Task Source_CanBrowseToPlayableStream(string kind)
    {
        if (!LiveSourceTestsEnabled)
        {
            throw SkipException.ForSkip("设置 CVIDEO_LIVE_SOURCE_TESTS=1 后执行真实站点请求。");
        }

        var source = CreateSource(kind);
        var provider = WebCatalogProviders.Create(kind);
        Assert.NotNull(provider);

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var categories = await provider.CategoriesAsync(source);
        Assert.NotEmpty(categories);

        var candidates = categories.Where(item => !item.IsGroup).Take(CategorySampleCount).ToArray();
        if (candidates.Length == 0)
        {
            candidates = categories.Take(1).ToArray();
        }

        var failures = new List<string>();
        var playableCount = 0;
        foreach (var category in candidates)
        {
            try
            {
                var page = await provider.ListAsync(source, category, 1);
                foreach (var item in page.Items.Take(ItemSampleCount))
                {
                    try
                    {
                        Assert.False(string.IsNullOrWhiteSpace(item.Id));
                        Assert.False(string.IsNullOrWhiteSpace(item.Title));
                        var detail = await provider.DetailAsync(source, item.Id);
                        if (detail.Episodes.Count == 0)
                        {
                            failures.Add($"{category.Name}/{item.Title}: 详情没有分集");
                            continue;
                        }

                        foreach (var episode in detail.Episodes.Take(ItemSampleCount))
                        {
                            try
                            {
                                var stream = await provider.StreamAsync(source, episode);
                                await AssertStreamPlayableAsync(client, stream);
                                playableCount++;
                                break;
                            }
                            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                or CatalogHttpException or XunitException or InvalidOperationException)
                            {
                                failures.Add($"{category.Name}/{item.Title}/{episode.Title}: {ex.Message}");
                            }
                        }

                        if (playableCount > 0)
                        {
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                        or CatalogHttpException or XunitException or InvalidOperationException)
                    {
                        failures.Add($"{category.Name}/{item.Title}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CatalogHttpException)
            {
                failures.Add($"{category.Name}: {ex.Message}");
            }

            if (playableCount > 0)
            {
                break;
            }
        }

        Assert.True(playableCount > 0,
            $"{kind} 已获取分类但抽样视频未能完成实际媒体探测。尝试结果：{string.Join(" | ", failures)}");
    }

    private static bool LiveSourceTestsEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("CVIDEO_LIVE_SOURCE_TESTS"), "1",
            StringComparison.Ordinal);

    private static WCSource CreateSource(string kind)
    {
        if (kind.Equals("maccms", StringComparison.OrdinalIgnoreCase))
        {
            const string root = "https://www.lzzy.tv";
            return new WCSource(kind, "量子资源", root, MacCMSCatalogProvider.UserAgent,
                root + "/", root + "/api.php/provide/vod/", MacCMSCatalogProvider.LzzyCategories);
        }

        return WebCatalogRegistry.Defaults.Single(source =>
            source.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task AssertStreamPlayableAsync(HttpClient client, WCStream stream)
    {
        Assert.True(Uri.TryCreate(stream.Url, UriKind.Absolute, out var streamUri), stream.Url);
        Assert.Contains(streamUri!.Scheme, new[] { Uri.UriSchemeHttp, Uri.UriSchemeHttps });

        if (stream.IsHls || streamUri.AbsolutePath.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            await ProbeHlsAsync(client, streamUri, stream.Headers, depth: 0);
            return;
        }

        using var response = await SendMediaRequestAsync(client, streamUri, stream.Headers);
        Assert.True(response.IsSuccessStatusCode,
            $"媒体地址返回 {(int)response.StatusCode} {response.ReasonPhrase}: {stream.Url}");
        AssertMediaContentType(response.Content.Headers.ContentType?.MediaType, stream.Url);
        await AssertBodyHasBytesAsync(response, stream.Url);
    }

    private static async Task ProbeHlsAsync(
        HttpClient client, Uri playlistUri, IReadOnlyDictionary<string, string> headers, int depth)
    {
        Assert.True(depth <= 2, $"HLS 主播放列表嵌套超过限制: {playlistUri}");
        using var request = CreateMediaRequest(playlistUri, headers, range: false);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.True(response.IsSuccessStatusCode,
            $"HLS 播放列表返回 {(int)response.StatusCode} {response.ReasonPhrase}: {playlistUri}");

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        Assert.True(mediaType is null || mediaType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase),
            $"HLS 地址返回了非播放列表内容类型 {mediaType}: {playlistUri}");

        var playlist = await response.Content.ReadAsStringAsync();
        var normalizedPlaylist = playlist.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        Assert.True(normalizedPlaylist.StartsWith("#EXTM3U", StringComparison.Ordinal),
            $"HLS 响应没有 #EXTM3U 标记: {playlistUri}");

        var lines = playlist.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var nextResource = lines.FirstOrDefault(line => !line.StartsWith('#'));
        Assert.False(string.IsNullOrWhiteSpace(nextResource), $"HLS 播放列表没有媒体分片: {playlistUri}");
        var finalPlaylistUri = response.RequestMessage?.RequestUri ?? playlistUri;
        var resourceUri = Uri.TryCreate(nextResource, UriKind.Absolute, out var absolute)
            ? absolute
            : new Uri(finalPlaylistUri, nextResource);

        if (nextResource.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            await ProbeHlsAsync(client, resourceUri, headers, depth + 1);
            return;
        }

        using var segmentResponse = await SendMediaRequestAsync(client, resourceUri, headers);
        Assert.True(segmentResponse.IsSuccessStatusCode,
            $"HLS 首个分片返回 {(int)segmentResponse.StatusCode} {segmentResponse.ReasonPhrase}: {resourceUri}");
        AssertMediaContentType(segmentResponse.Content.Headers.ContentType?.MediaType, resourceUri.ToString());
        await AssertBodyHasBytesAsync(segmentResponse, resourceUri.ToString());
    }

    private static async Task<HttpResponseMessage> SendMediaRequestAsync(
        HttpClient client, Uri uri, IReadOnlyDictionary<string, string> headers)
    {
        using var request = CreateMediaRequest(uri, headers, range: true);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    private static HttpRequestMessage CreateMediaRequest(
        Uri uri, IReadOnlyDictionary<string, string> headers, bool range)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (range)
        {
            request.Headers.Range = new RangeHeaderValue(0, 1023);
        }

        foreach (var (name, value) in headers)
        {
            if (!name.Equals("Range", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return request;
    }

    private static void AssertMediaContentType(string? mediaType, string url)
    {
        Assert.False(mediaType is not null
            && (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase)
                || mediaType.Contains("application/json", StringComparison.OrdinalIgnoreCase)
                || mediaType.Contains("text/plain", StringComparison.OrdinalIgnoreCase)
                || mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)),
            $"媒体地址实际返回网页、文本或 JSON，而不是视频: {mediaType}; {url}");
    }

    private static async Task AssertBodyHasBytesAsync(HttpResponseMessage response, string url)
    {
        await using var body = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[1024];
        var read = await body.ReadAsync(buffer);
        Assert.True(read > 0, $"媒体地址返回空内容: {url}");

        // 防止 CDN 把 200 错误页/风控提示伪装成媒体响应。
        var prefix = System.Text.Encoding.UTF8.GetString(buffer, 0, read)
            .TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        Assert.False(prefix.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || prefix.StartsWith("{", StringComparison.Ordinal)
            || prefix.StartsWith("访问受限", StringComparison.Ordinal)
            || prefix.StartsWith("Access Denied", StringComparison.OrdinalIgnoreCase),
            $"媒体地址返回了错误页面内容: {url}");
    }
}
