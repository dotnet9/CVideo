using System.Net;
using System.Net.Http.Headers;
using CView.Content.WebCatalog;
using Xunit;
using Xunit.Sdk;

namespace CView.Content.Tests;

/// <summary>
/// 真实免费源端到端契约测试。默认跳过，显式设置 CVIDEO_LIVE_SOURCE_TESTS=1 后执行。
/// 每个源完整走分类、列表、详情、分集、播放地址，并对播放地址发起 Range 请求。
/// </summary>
public sealed class WebCatalogLiveSourceTests
{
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

        var categories = await provider.CategoriesAsync(source);
        Assert.NotEmpty(categories);

        var category = categories.FirstOrDefault(item => !item.IsGroup) ?? categories[0];
        var page = await provider.ListAsync(source, category, 1);
        Assert.NotEmpty(page.Items);

        var item = page.Items[0];
        Assert.False(string.IsNullOrWhiteSpace(item.Id));
        Assert.False(string.IsNullOrWhiteSpace(item.Title));

        var detail = await provider.DetailAsync(source, item.Id);
        Assert.NotEmpty(detail.Episodes);

        var episode = detail.Episodes.First();
        var stream = await provider.StreamAsync(source, episode);
        Assert.True(Uri.TryCreate(stream.Url, UriKind.Absolute, out var streamUri), stream.Url);
        Assert.Contains(streamUri!.Scheme, new[] { Uri.UriSchemeHttp, Uri.UriSchemeHttps });
        Assert.NotEmpty(stream.Headers);

        await AssertStreamRespondsAsync(stream);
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

    private static async Task AssertStreamRespondsAsync(WCStream stream)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        using var request = new HttpRequestMessage(HttpMethod.Get, stream.Url);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        foreach (var (name, value) in stream.Headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.True(
            response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent,
            $"播放地址返回 {(int)response.StatusCode} {response.ReasonPhrase}: {stream.Url}");

        await using var body = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[256];
        var read = await body.ReadAsync(buffer);
        Assert.True(read > 0, $"播放地址返回空内容: {stream.Url}");
    }
}
