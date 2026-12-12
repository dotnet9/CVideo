using System.Net;
using CVideo.Content.WebCatalog;
using Xunit;

namespace CVideo.Content.Tests;

/// <summary>
/// MacCMS 适配器的请求与错误契约(走可记录的假 HTTP,不碰公网):
/// 列表/详情发出标准 ac= 参数;站点空手而回抛 CatalogNotFoundException(与「站点挂了」分开,
/// 上层换源重搜靠这个区分)。
/// </summary>
public sealed class MacCmsContractTests
{
    private static readonly WCSource Source = new("maccms", "测试站", "https://cms.example", "ua", "https://cms.example/");

    [Fact]
    public async Task List_SendsAcDetailWithCategoryAndPage()
    {
        var handler = new StubHandler(_ => Ok(@"{""list"":[],""pagecount"":1}"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);

        var page = await new MacCMSCatalogProvider().ListAsync(
            Source, new WCCategory("36", "短剧"), 3);

        Assert.False(page.HasMore);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api.php/provide/vod/", request.AbsolutePath);
        Assert.Contains("ac=detail", request.Query);
        Assert.Contains("t=36", request.Query);
        Assert.Contains("pg=3", request.Query);
    }

    [Fact]
    public async Task Search_SendsKeyword()
    {
        var handler = new StubHandler(_ => Ok(@"{""list"":[],""pagecount"":0}"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);

        await new MacCMSCatalogProvider().SearchAsync(Source, "流浪地球", 1);

        var request = Assert.Single(handler.Requests);
        Assert.Contains("wd=%E6%B5%81%E6%B5%AA%E5%9C%B0%E7%90%83", request.Query);
    }

    [Fact]
    public async Task Detail_EmptyList_ThrowsNotFoundNotAddressFailure()
    {
        // 站点活着但没这一条:必须是 CatalogNotFoundException,否则上层会把整个源误判成挂了。
        var handler = new StubHandler(_ => Ok(@"{""list"":[]}"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);

        var exception = await Assert.ThrowsAsync<CatalogNotFoundException>(
            () => new MacCMSCatalogProvider().DetailAsync(Source, "42"));
        Assert.False(exception.IsAddressFailure);
    }

    [Fact]
    public async Task Categories_FallbackToSavedSkeletonWhenApiFails()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.InternalServerError, "boom"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var source = Source with { Categories = [new WCCategory("9", "保存的分类")] };

        var categories = await new MacCMSCatalogProvider().CategoriesAsync(source);

        Assert.Equal(["9"], categories.Select(c => c.Id));
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body),
    };

    /// <summary>假 HTTP:记录请求,按回调生成响应(429/5xx 会触发重试,这里一次性返回非 200 也行)。</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
