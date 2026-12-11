using System.Net;
using System.Text;
using CVideo.Content.WebCatalog;
using Xunit;

namespace CVideo.Content.Tests;

/// <summary>
/// 使用真实 HttpClient + 可记录的 HttpMessageHandler，验证目录源实际发出的请求。
/// 不访问公网，也不依赖站点当前是否在线。
/// </summary>
public sealed class WebCatalogHttpContractTests
{
    private const string Root = "https://catalog.example";
    private static readonly WCSource Source = new("test", "测试源", Root, "CVideo-Test/1.0", Root + "/");

    [Fact]
    public async Task CatalogHttp_Get_SendsPageHeadersAndReturnsBody()
    {
        var handler = new RecordingHandler(_ => Response(HttpStatusCode.OK, "<html>ok</html>"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);

        var html = await CatalogHttp.FetchPageAsync(Root + "/catalog", Source.UserAgent, Source.Referer);

        Assert.Equal("<html>ok</html>", html);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/catalog", request.Uri.AbsolutePath);
        Assert.Equal(Source.UserAgent, request.Headers["User-Agent"]);
        Assert.Equal(Source.Referer, request.Headers["Referer"]);
        Assert.Contains("text/html", request.Headers["Accept"]);
        Assert.Contains("zh-CN", request.Headers["Accept-Language"]);
    }

    [Fact]
    public async Task CatalogHttp_Post_SendsFormBodyAndAjaxHeaders()
    {
        var handler = new RecordingHandler(_ => Response(HttpStatusCode.OK, "https://media.example/live.m3u8"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);

        var body = Encoding.UTF8.GetBytes("id=episode-42");
        var result = await CatalogHttp.PostAsync(Root + "/source/",
            new Dictionary<string, string>
            {
                ["User-Agent"] = Source.UserAgent,
                ["Referer"] = Source.Referer,
                ["Content-Type"] = "application/x-www-form-urlencoded; charset=UTF-8",
                ["X-Requested-With"] = "XMLHttpRequest"
            }, body);

        Assert.Equal("https://media.example/live.m3u8", Encoding.UTF8.GetString(result));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("id=episode-42", request.Body);
        Assert.Equal("XMLHttpRequest", request.Headers["X-Requested-With"]);
        Assert.Contains("application/x-www-form-urlencoded", request.Headers["Content-Type"]);
    }

    [Fact]
    public async Task CatalogHttp_NonAcceptedStatus_ThrowsWithStatusCode()
    {
        var handler = new RecordingHandler(_ => Response(HttpStatusCode.NotFound, "missing"));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);

        var exception = await Assert.ThrowsAsync<CatalogHttpException>(
            () => CatalogHttp.FetchBytesAsync(Root + "/missing"));

        Assert.Equal(404, exception.Status);
        Assert.False(exception.IsAddressFailure);
    }

    [Fact]
    public async Task FoFo_ListAndStream_UseExpectedPageAndPostContracts()
    {
        var handler = new RecordingHandler(request =>
        {
            if (request.Uri.AbsolutePath == "/dianying/1-0-0-0")
                return Response(HttpStatusCode.OK, """
                    <li><a href="/dianying/123"><img src="/poster.jpg"></a>
                    <h2><a href="/dianying/123">测试电影</a></h2></li>
                    """);
            if (request.Uri.AbsolutePath == "/dianying/123")
                return Response(HttpStatusCode.OK, """
                    <h1 class="product-title">测试电影</h1>
                    <img src="/poster.jpg" class="thumb">
                    """);
            if (request.Uri.AbsolutePath == "/source/")
                return Response(HttpStatusCode.OK, "https://cdn.example/video.m3u8");
            return Response(HttpStatusCode.NotFound, "");
        });
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var provider = new FoFoCatalogProvider();

        var page = await provider.ListAsync(Source, new WCCategory("dianying/1-0-0-0", "剧情"), 1);
        var item = Assert.Single(page.Items);
        Assert.Equal("测试电影", item.Title);
        var detail = await provider.DetailAsync(Source, item.Id);
        Assert.Equal("测试电影", detail.Item.Title);
        Assert.Equal("https://catalog.example/poster.jpg", detail.Item.CoverUrl);

        var stream = await provider.StreamAsync(Source, new WCEpisode(1, "fofo://play/sid-7", "第1集"));
        Assert.Equal("https://cdn.example/video.m3u8", stream.Url);
        Assert.True(stream.IsHls);

        Assert.Collection(handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/dianying/1-0-0-0", request.Uri.AbsolutePath);
                Assert.Equal(Source.Referer, request.Headers["Referer"]);
            },
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/dianying/123", request.Uri.AbsolutePath);
            },
            request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/source/", request.Uri.AbsolutePath);
                Assert.Equal("id=sid-7", request.Body);
                Assert.Equal("XMLHttpRequest", request.Headers["X-Requested-With"]);
            });
    }

    [Fact]
    public async Task IKanPP_Browse_EncodesCategoryAndParsesItems()
    {
        var handler = new RecordingHandler(_ => Response(HttpStatusCode.OK, """
            {"list":[{"id":"ik-1","title":"测试剧","cover":"/cover.jpg","remarks":"更新中"}],"pagecount":3}
            """));
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var provider = new IKanPPCatalogProvider();

        var page = await provider.ListAsync(Source, new WCCategory("movie?genre=科幻", "科幻"), 2);

        var item = Assert.Single(page.Items);
        Assert.Equal("ik-1", item.Id);
        Assert.Equal("https://catalog.example/cover.jpg", item.CoverUrl);
        Assert.True(page.HasMore);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api/library/browse", request.Uri.AbsolutePath);
        Assert.Equal("movie", Query(request.Uri)["type"]);
        Assert.Equal("2", Query(request.Uri)["page"]);
        Assert.Equal("24", Query(request.Uri)["limit"]);
        Assert.Equal("科幻", Query(request.Uri)["genre"]);
        Assert.Equal("application/json", request.Headers["Accept"]);
        Assert.Equal(Root + "/", request.Headers["Referer"]);
    }

    [Fact]
    public async Task IKanPP_DetailLoadsEntityAndEpisodeLines()
    {
        var handler = new RecordingHandler(request =>
        {
            if (request.Uri.AbsolutePath == "/title/ik-55")
                return Response(HttpStatusCode.OK, """
                    <script>
                    self.__next_f.push([1,"{\"entityId\":\"ik-55\",\"title\":\"详情剧\",\"cover\":\"/detail.jpg\",\"description\":\"剧情简介\",\"type\":\"tv\"}"]);
                    </script>
                    """);
            return Response(HttpStatusCode.OK, """
                {"lines":[{"episodes":[{"name":"第1集","url":"https://cdn.example/ik.m3u8"}]}]}
                """);
        });
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var provider = new IKanPPCatalogProvider();

        var detail = await provider.DetailAsync(Source, "ik-55");

        Assert.Equal("详情剧", detail.Item.Title);
        Assert.Equal("剧情简介", Assert.Single(detail.Paragraphs));
        Assert.Equal("https://catalog.example/detail.jpg", detail.Item.CoverUrl);
        Assert.Equal("https://cdn.example/ik.m3u8", Assert.Single(detail.Episodes).PageUrl);
        var stream = await provider.StreamAsync(Source, detail.Episodes[0]);
        Assert.Equal("https://cdn.example/ik.m3u8", stream.Url);
        Assert.True(stream.IsHls);
        Assert.Equal("/title/ik-55", handler.Requests[0].Uri.AbsolutePath);
        Assert.Equal("/api/lines", handler.Requests[1].Uri.AbsolutePath);
        Assert.Equal("ik-55", Query(handler.Requests[1].Uri)["title"]);
    }

    [Fact]
    public async Task IYF_Search_UsesSignedSearchEndpointAndParsesResults()
    {
        var source = new WCSource("iyf", "IYF", "https://search.catalog.example",
            Source.UserAgent, "https://search.catalog.example/");
        var handler = new RecordingHandler(request =>
        {
            if (request.Uri.Host == "search.catalog.example")
                return Response(HttpStatusCode.OK, "<html></html>");
            return Response(HttpStatusCode.OK, """
                {"data":{"info":[{"maxpage":2,"recordcount":48,"result":[
                  {"key":"movie-9","title":"搜索电影","image":"https://img.example/poster.jpg","score":"8.1"}
                ]}]}}
                """);
        });
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var provider = new IYFCatalogProvider();

        var page = await provider.SearchAsync(source, "科幻 & 冒险", 1);

        var item = Assert.Single(page.Items);
        Assert.Equal("movie-9", item.Id);
        Assert.Equal("搜索电影", item.Title);
        Assert.True(page.HasMore);
        var api = Assert.Single(handler.Requests.Where(request =>
            request.Uri.AbsolutePath == "/api/list/Search"));
        Assert.Equal("m10.search.catalog.example", api.Uri.Host);
        Assert.Equal("/api/list/Search", api.Uri.AbsolutePath);
        Assert.Equal("科幻 & 冒险", Query(api.Uri)["tags"]);
        Assert.Equal("1", Query(api.Uri)["page"]);
        Assert.True(Query(api.Uri).ContainsKey("vv"));
        Assert.True(Query(api.Uri).ContainsKey("pub"));
        Assert.Equal(Source.UserAgent, api.Headers["User-Agent"]);
        Assert.Equal(source.Referer, api.Headers["Referer"]);
    }

    [Fact]
    public async Task IYF_Detail_ResolvesMetadataAndCreatesPlayableEpisodeReference()
    {
        var source = new WCSource("iyf", "IYF", "https://detail.catalog.example",
            Source.UserAgent, "https://detail.catalog.example/");
        var handler = new RecordingHandler(request =>
        {
            if (request.Uri.Host == "detail.catalog.example")
                return Response(HttpStatusCode.OK, "<html></html>");
            return Response(HttpStatusCode.OK, """
                {"data":{"info":[{"title":"IYF详情","cid":"0,1,3","isSerial":false,
                "imgPath":"/iyf.jpg","contxt":"剧情介绍"}]}}
                """);
        });
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var provider = new IYFCatalogProvider();

        var detail = await provider.DetailAsync(source, "video-123");

        Assert.Equal("IYF详情", detail.Item.Title);
        Assert.Equal("https://detail.catalog.example/iyf.jpg", detail.Item.CoverUrl);
        Assert.Equal("剧情介绍", Assert.Single(detail.Paragraphs));
        Assert.Equal("iyf://movie/video-123", Assert.Single(detail.Episodes).PageUrl);
        var api = Assert.Single(handler.Requests.Where(request =>
            request.Uri.AbsolutePath == "/v3/video/detail"));
        Assert.Equal("video-123", Query(api.Uri)["id"]);
    }

    [Fact]
    public async Task IYF_Stream_ChoosesFeatureHlsOverShortAdvertisement()
    {
        var source = new WCSource("iyf", "IYF", "https://stream.catalog.example",
            Source.UserAgent, "https://stream.catalog.example/");
        var handler = new RecordingHandler(request =>
        {
            if (request.Uri.Host == "stream.catalog.example")
                return Response(HttpStatusCode.OK, "<html></html>");
            return Response(HttpStatusCode.OK, """
                {"data":{"info":[{"flvPathList":[
                  {"result":"https://ads.example/spot.mp4","duration":20,"isHls":false},
                  {"result":"https://cdn.example/feature.m3u8","duration":0,"isHls":true}
                ]}]}}
                """);
        });
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var provider = new IYFCatalogProvider();

        var stream = await provider.StreamAsync(source, new WCEpisode(1, "iyf://ep/episode-key", "第1集"));

        Assert.Equal("https://cdn.example/feature.m3u8", stream.Url);
        Assert.True(stream.IsHls);
        var api = Assert.Single(handler.Requests.Where(request =>
            request.Uri.AbsolutePath == "/v3/video/play"));
        Assert.Equal("m10.stream.catalog.example", api.Uri.Host);
        Assert.Equal("/v3/video/play", api.Uri.AbsolutePath);
        Assert.Equal("episode-key", Query(api.Uri)["id"]);
        Assert.Equal("0", Query(api.Uri)["a"]);
        Assert.Equal("1", Query(api.Uri)["usersign"]);
        Assert.True(Query(api.Uri).ContainsKey("vv"));
        Assert.True(Query(api.Uri).ContainsKey("pub"));
    }

    [Fact]
    public async Task MacCms_CategoriesListAndDetail_UseExpectedApiParameters()
    {
        var handler = new RecordingHandler(request =>
        {
            var query = Query(request.Uri);
            if (query.GetValueOrDefault("ac") == "list")
                return Response(HttpStatusCode.OK, """
                    {"class":[{"type_id":"1","type_name":"电影","type_pid":"0"},
                    {"type_id":"6","type_name":"动作","type_pid":"1"}]}
                    """);
            if (query.GetValueOrDefault("ids") == "88")
                return Response(HttpStatusCode.OK, """
                    {"list":[{"vod_id":"88","vod_name":"CMS电影","vod_pic":"/p.jpg",
                    "vod_play_url":"正片$https://cdn.example/a.m3u8","vod_content":"简介"}]}
                    """);
            return Response(HttpStatusCode.OK, """
                {"pagecount":4,"list":[{"vod_id":"88","vod_name":"CMS电影","vod_pic":"/p.jpg"}]}
                """);
        });
        using var client = new HttpClient(handler);
        using var scope = CatalogHttp.UseClientForTesting(client);
        var source = new WCSource("maccms", "CMS", Root, Source.UserAgent, Source.Referer,
            ApiBase: Root + "/api.php/provide/vod/");
        var provider = new MacCMSCatalogProvider();

        var categories = await provider.CategoriesAsync(source);
        Assert.Contains(categories, category => category.Id == "6" && category.Group == "电影");
        var page = await provider.ListAsync(source, new WCCategory("6", "动作"), 2);
        Assert.Equal("88", Assert.Single(page.Items).Id);
        var detail = await provider.DetailAsync(source, "88");
        Assert.Equal("CMS电影", detail.Item.Title);
        Assert.Equal("https://cdn.example/a.m3u8", Assert.Single(detail.Episodes).PageUrl);
        var stream = await provider.StreamAsync(source, detail.Episodes[0]);
        Assert.Equal("https://cdn.example/a.m3u8", stream.Url);
        Assert.True(stream.IsHls);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("list", Query(handler.Requests[0].Uri)["ac"]);
        Assert.Equal("6", Query(handler.Requests[1].Uri)["t"]);
        Assert.Equal("2", Query(handler.Requests[1].Uri)["pg"]);
        Assert.Equal("88", Query(handler.Requests[2].Uri)["ids"]);
        foreach (var request in handler.Requests)
        {
            Assert.Equal(Source.UserAgent, request.Headers["User-Agent"]);
            Assert.Equal(Source.Referer, request.Headers["Referer"]);
            Assert.Contains("application/json", request.Headers["Accept"]);
        }
    }

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]),
                pair => pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace("+", " ")) : "");

    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class RecordingHandler(Func<CapturedRequest, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var contentHeaders = request.Content is null
                ? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>()
                : request.Content.Headers.AsEnumerable();
            var headers = request.Headers.AsEnumerable().Concat(contentHeaders)
                .ToDictionary(pair => pair.Key, pair => string.Join(",", pair.Value),
                    StringComparer.OrdinalIgnoreCase);
            var captured = new CapturedRequest(request.Method, request.RequestUri!,
                headers, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            Requests.Add(captured);
            return responder(captured);
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string Body);
}
