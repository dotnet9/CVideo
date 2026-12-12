using System.Net;
using CVideo.Content.WebCatalog;
using CVideo.Infrastructure.Interop;
using CVideo.Infrastructure.NetworkCinema;
using CVideo.Infrastructure.Resources;
using CVideo.Infrastructure.TV;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 源清单落库。清单导入是站点源进应用的唯一入口,所以这几件事必须是硬保证:
/// 三类条目各进各库、重导同一份清单不翻倍、清单里的请求头与节目单地址生效、坏条目只计数不打断。
/// 数据用临时库;网络走假 HttpClient,测试不碰外网。
/// </summary>
public sealed class SourcesImportServiceTests : IDisposable
{
    private const string M3U = "#EXTM3U\n#EXTINF:-1 tvg-id=\"cctv1\" tvg-name=\"CCTV1\",CCTV1\nhttp://127.0.0.1:1/1.m3u8\n";
    private const string M3UWithInlineEpg =
        "#EXTM3U url-tvg=\"https://inline.example/e.xml\"\n#EXTINF:-1,CCTV1\nhttp://127.0.0.1:1/1.m3u8\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"cvideo-sources-import-{Guid.NewGuid():N}");

    public SourcesImportServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        // Microsoft.Data.Sqlite 连接池持有句柄:先清池再删,Windows 下否则报占用。
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 句柄释放时序兜底:留临时目录,不影响断言。
        }
    }

    [Fact]
    public async Task Import_AddsEachKindToItsOwnStore()
    {
        var manifest = Parse("""
            {"format":"cvideo.sources","items":[
            {"kind":"maccms","name":"采集站","baseURL":"https://api.example/api.php/provide/vod/"},
            {"kind":"fofo","name":"网页源","baseURL":"https://web.example","userAgent":"UA/1","referer":"https://web.example/"},
            {"kind":"iptv","name":"直播","urlString":"https://live.example/a.m3u","epgURLString":"https://epg.example/g.xml"},
            {"kind":"knit","name":"不认识的类型","baseURL":"https://a.example"}]}
            """);
        var resources = new ResourceDatabase(Path.Combine(_root, "resources.db"));
        var cinema = new NetworkCinemaDatabase(Path.Combine(_root, "cinema.db"));
        var tv = new TVDatabase(Path.Combine(_root, "tv.db"));
        using var http = CreateHttp(out var handler, ("https://live.example/a.m3u", M3U));

        var result = await SourcesImportService.ImportAsync(manifest!, resources, cinema, tv, http,
            defaultCmsName: "清单源", defaultTvName: "清单列表", TestContext.Current.CancellationToken);

        Assert.Equal(1, result.CmsAdded);
        Assert.Equal(1, result.WebAdded);
        Assert.Equal(1, result.TvImported);
        Assert.Equal(1, result.Unsupported);

        var cms = Assert.Single(resources.GetSources());
        Assert.Equal("采集站", cms.Name);
        Assert.Equal("https://api.example/api.php/provide/vod", cms.ApiUrl);

        // 清单给的请求头原样入库(防盗链站点各不相同)。
        var web = Assert.Single(cinema.GetWebSources());
        Assert.Equal(("fofo", "网页源", "https://web.example", "UA/1", "https://web.example/"),
            (web.Kind, web.Name, web.BaseUrl, web.UserAgent, web.Referer));

        var playlist = Assert.Single(tv.GetPlaylists());
        Assert.Equal("直播", playlist.Name);
        Assert.Equal("https://live.example/a.m3u", playlist.Source);
        Assert.Equal("https://epg.example/g.xml", playlist.EpgUrl);
        Assert.Equal([playlist.Id], result.ImportedPlaylistIds);
        Assert.Equal(["https://live.example/a.m3u"], handler.Requests);
    }

    [Fact]
    public async Task Import_SameManifestTwice_DoesNotDuplicateAnything()
    {
        var manifest = Parse("""
            {"format":"cvideo.sources","items":[
            {"kind":"maccms","name":"采集站","baseURL":"https://api.example/api.php/provide/vod/"},
            {"kind":"fofo","name":"网页源","baseURL":"https://web.example"},
            {"kind":"iptv","name":"直播","urlString":"https://live.example/a.m3u"}]}
            """);
        var resources = new ResourceDatabase(Path.Combine(_root, "resources.db"));
        var cinema = new NetworkCinemaDatabase(Path.Combine(_root, "cinema.db"));
        var tv = new TVDatabase(Path.Combine(_root, "tv.db"));
        using var http = CreateHttp(out var handler, ("https://live.example/a.m3u", M3U));

        var first = await SourcesImportService.ImportAsync(manifest!, resources, cinema, tv, http,
            cancellationToken: TestContext.Current.CancellationToken);
        // 换域名后重导是常态:地址尾斜杠、主机大小写不同也算同一个源。
        var second = await SourcesImportService.ImportAsync(
            Parse("""
                {"format":"cvideo.sources","items":[
                {"kind":"maccms","name":"采集站","baseURL":"https://API.example/api.php/provide/vod"},
                {"kind":"fofo","name":"网页源","baseURL":"https://WEB.example/"},
                {"kind":"iptv","name":"直播","urlString":"https://live.example/a.m3u"}]}
                """)!, resources, cinema, tv, http, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((1, 1, 1), (first.CmsAdded, first.WebAdded, first.TvImported));
        Assert.Equal((0, 0, 0), (second.CmsAdded, second.WebAdded, second.TvImported));
        Assert.Equal((1, 1, 1), (second.CmsAlreadyPresent, second.WebAlreadyPresent, second.TvAlreadyPresent));
        Assert.Empty(second.ImportedPlaylistIds);

        Assert.Single(resources.GetSources());
        Assert.Single(cinema.GetWebSources());
        Assert.Single(tv.GetPlaylists());
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Import_DuplicateEntriesInsideOneManifest_CountedOnce()
    {
        var manifest = Parse("""
            {"format":"cvideo.sources","items":[
            {"kind":"maccms","name":"采集站","baseURL":"https://api.example/api.php/provide/vod/"},
            {"kind":"maccms","name":"采集站","baseURL":"https://api.example/api.php/provide/vod/"},
            {"kind":"fofo","name":"网页源","baseURL":"https://web.example"},
            {"kind":"fofo","name":"网页源","baseURL":"https://web.example"}]}
            """);
        var resources = new ResourceDatabase(Path.Combine(_root, "resources.db"));
        var cinema = new NetworkCinemaDatabase(Path.Combine(_root, "cinema.db"));
        using var http = CreateHttp(out _);

        var result = await SourcesImportService.ImportAsync(manifest!, resources, cinema, null, http,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((1, 1), (result.CmsAdded, result.CmsAlreadyPresent));
        Assert.Equal((1, 1), (result.WebAdded, result.WebAlreadyPresent));
        Assert.Single(resources.GetSources());
        Assert.Single(cinema.GetWebSources());
    }

    [Fact]
    public async Task Import_WebSourceWithoutHeaders_FallsBackToAdapterDefaults()
    {
        var manifest = Parse("""{"format":"cvideo.sources","items":[{"kind":"fofo","baseURL":"https://web.example"}]}""");
        var cinema = new NetworkCinemaDatabase(Path.Combine(_root, "cinema.db"));
        using var http = CreateHttp(out _);

        await SourcesImportService.ImportAsync(manifest!, null, cinema, null, http,
            cancellationToken: TestContext.Current.CancellationToken);

        var web = Assert.Single(cinema.GetWebSources());
        Assert.Equal(WebCatalogSupport.DefaultUserAgent, web.UserAgent);
        Assert.Equal("https://web.example/", web.Referer);
        Assert.Equal("https://web.example", web.Name);
    }

    [Fact]
    public async Task Import_ManifestEpg_FillsInOnlyWhenThePlaylistHasNone()
    {
        var withEpg = Parse("""
            {"format":"cvideo.sources","items":[{"urlString":"https://live.example/plain.m3u","epgURLString":"https://epg.example/g.xml"}]}
            """);
        var declaresOwn = Parse("""
            {"format":"cvideo.sources","items":[{"urlString":"https://live.example/inline.m3u","epgURLString":"https://epg.example/g.xml"}]}
            """);
        var tv = new TVDatabase(Path.Combine(_root, "tv.db"));
        using var http = CreateHttp(out _,
            ("https://live.example/plain.m3u", M3U),
            ("https://live.example/inline.m3u", M3UWithInlineEpg));

        await SourcesImportService.ImportAsync(withEpg!, null, null, tv, http, cancellationToken: TestContext.Current.CancellationToken);
        await SourcesImportService.ImportAsync(declaresOwn!, null, null, tv, http, cancellationToken: TestContext.Current.CancellationToken);

        var playlists = tv.GetPlaylists().ToDictionary(playlist => playlist.Source, playlist => playlist.EpgUrl);
        Assert.Equal("https://epg.example/g.xml", playlists["https://live.example/plain.m3u"]);
        Assert.Equal("https://inline.example/e.xml", playlists["https://live.example/inline.m3u"]);
    }

    [Fact]
    public async Task Import_UnreachablePlaylists_CountFailuresAndKeepGoing()
    {
        var manifest = Parse("""
            {"format":"cvideo.sources","items":[
            {"urlString":"https://live.example/a.m3u"},
            {"urlString":"https://live.example/missing.m3u"},
            {"kind":"iptv","urlString":"not-a-url"}]}
            """);
        var tv = new TVDatabase(Path.Combine(_root, "tv.db"));
        using var http = CreateHttp(out _, ("https://live.example/a.m3u", M3U));

        var result = await SourcesImportService.ImportAsync(manifest!, null, null, tv, http,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, result.TvImported);
        Assert.Equal(2, result.TvFailed);
        Assert.Equal("https://live.example/a.m3u", Assert.Single(tv.GetPlaylists()).Source);
    }

    [Fact]
    public async Task Import_WithoutStore_CountsEntriesAsDeferredAndTouchesNoNetwork()
    {
        // 电视页只带电视库、资源页只带资源库和网页源库:轮不到自己的条目要如实计数,用来提示到对应页面导入。
        var manifest = Parse("""
            {"format":"cvideo.sources","items":[
            {"kind":"maccms","baseURL":"https://api.example/api.php/provide/vod/"},
            {"kind":"fofo","baseURL":"https://web.example"},
            {"urlString":"https://live.example/a.m3u"}]}
            """);
        using var http = CreateHttp(out var handler);

        var result = await SourcesImportService.ImportAsync(manifest!, null, null, null, http,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((1, 1, 1), (result.CmsDeferred, result.WebDeferred, result.TvDeferred));
        Assert.Equal((0, 0, 0, 0), (result.CmsAdded, result.WebAdded, result.TvImported, result.Unsupported));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Import_BlankName_FallsBackToPageDefaultThenAddress()
    {
        var manifest = Parse("""
            {"format":"cvideo.sources","items":[
            {"kind":"maccms","baseURL":"https://api.example/api.php/provide/vod/"},
            {"kind":"fofo","baseURL":"https://web.example"},
            {"kind":"iptv","urlString":"https://live.example/a.m3u"}]}
            """);
        var resources = new ResourceDatabase(Path.Combine(_root, "resources.db"));
        var cinema = new NetworkCinemaDatabase(Path.Combine(_root, "cinema.db"));
        var tv = new TVDatabase(Path.Combine(_root, "tv.db"));
        using var http = CreateHttp(out _, ("https://live.example/a.m3u", M3U));

        await SourcesImportService.ImportAsync(manifest!, resources, cinema, tv, http,
            defaultCmsName: "清单源", defaultTvName: "清单列表", TestContext.Current.CancellationToken);

        Assert.Equal("清单源", Assert.Single(resources.GetSources()).Name);
        Assert.Equal("https://web.example", Assert.Single(cinema.GetWebSources()).Name);
        Assert.Equal("清单列表", Assert.Single(tv.GetPlaylists()).Name);
    }

    [Fact]
    public async Task Import_BeforeWebSourceTableExists_InitializesIt()
    {
        // 网页源表建表挂在网上影院模块构造,资源页可能先于它抵达。
        var manifest = Parse("""{"format":"cvideo.sources","items":[{"kind":"fofo","baseURL":"https://web.example"}]}""");
        var cinema = new NetworkCinemaDatabase(Path.Combine(_root, "cinema.db"));
        using var http = CreateHttp(out _);

        var result = await SourcesImportService.ImportAsync(manifest!, null, cinema, null, http,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, result.WebAdded);
        Assert.Single(cinema.GetWebSources());
    }

    [Fact]
    public void ResourceDatabase_AddSource_SameAddressReturnsExistingId()
    {
        var db = new ResourceDatabase(Path.Combine(_root, "resources.db"));

        var first = db.AddSource("采集站", "https://api.example/api.php/provide/vod/");
        var same = db.AddSource("换个名字", "https://API.example/api.php/provide/vod");
        var other = db.AddSource("另一个站", "https://other.example/api.php/provide/vod/");

        Assert.Equal(first, same);
        Assert.NotEqual(first, other);
        Assert.Equal(2, db.GetSources().Count);
    }

    private static ExternalSourcesFile? Parse(string json) => SourcesFileCodec.Parse(json);

    private static HttpClient CreateHttp(out FakeHandler handler, params (string Url, string Body)[] bodies)
    {
        handler = new FakeHandler(bodies.ToDictionary(entry => entry.Url, entry => entry.Body));
        return new HttpClient(handler);
    }

    /// <summary>假 HTTP:按地址回放预设响应,没预设的一律 404;记录每个请求,用来断言「碰没碰网络」。</summary>
    private sealed class FakeHandler(IReadOnlyDictionary<string, string> bodies) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            return Task.FromResult(bodies.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("missing") });
        }
    }
}
