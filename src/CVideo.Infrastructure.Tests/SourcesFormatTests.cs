using System.Text.Json;
using CVideo.Content.WebCatalog;
using CVideo.Infrastructure.Interop;
using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 源清单格式。站点源不内置,用户按这份格式导入,所以格式本身就是对外契约:
/// 文档里写的字段解析必须认全、导出再导入不丢、逐条分类规则明确、
/// 随仓库发布的示例文件必须能原样导入。
/// </summary>
public sealed class SourcesFormatTests
{
    private const string Manifest = """
        {"format":"cvideo.sources","version":1,"scope":"networkCinema","exportedAt":"2026-12-12T00:00:00Z","items":[
        {"kind":"fofo","name":"网页源","baseURL":"https://web.example/","userAgent":"UA/1","referer":"https://web.example/",
         "id":"ignored","categories":[{"id":"1","title":"电影"}],"isEnabled":true},
        {"kind":"maccms","name":"采集站","baseURL":"https://site.example","apiBase":"https://api.example/api.php/provide/vod/"},
        {"kind":"iptv","name":"直播","urlString":"https://live.example/a.m3u","epgURLString":"https://epg.example/g.xml","region":"CN"}
        ]}
        """;

    [Fact]
    public void Parse_ReadsEveryDocumentedField()
    {
        var file = SourcesFileCodec.Parse(Manifest);

        Assert.NotNull(file);
        Assert.Equal("networkCinema", file!.Scope);
        Assert.Equal("2026-12-12T00:00:00Z", file.ExportedAt);
        Assert.Equal(1, file.Version);
        Assert.Equal(3, file.Items.Count);

        var web = file.Items[0];
        Assert.Equal("fofo", web.Kind);
        Assert.Equal("网页源", web.Name);
        Assert.Equal("https://web.example/", web.BaseUrl);
        Assert.Equal("UA/1", web.UserAgent);
        Assert.Equal("https://web.example/", web.Referer);
        Assert.Null(web.ApiBase);

        var cms = file.Items[1];
        Assert.Equal("https://site.example", cms.BaseUrl);
        Assert.Equal("https://api.example/api.php/provide/vod/", cms.ApiBase);
        Assert.Null(cms.UserAgent);

        var tv = file.Items[2];
        Assert.Equal("https://live.example/a.m3u", tv.Url);
        Assert.Equal("https://epg.example/g.xml", tv.EpgUrl);
        Assert.Equal("CN", tv.Region);
    }

    [Fact]
    public void Build_ThenParse_RoundTripsEveryDocumentedField()
    {
        var exported = SourcesFileCodec.Build("catalogResource",
        [
            SourcesFileCodec.CmsApiItem("接口站", "https://api.example/api.php/provide/vod/"),
            SourcesFileCodec.WebCatalogItem("fofo", "网页站", "https://web.example", "UA/1", "https://web.example/"),
            SourcesFileCodec.TelevisionItem("直播", "https://live.example/a.m3u", "https://epg.example/g.xml"),
        ], "2026-12-12T00:00:00Z");

        var parsed = SourcesFileCodec.Parse(exported);

        Assert.NotNull(parsed);
        Assert.Equal("catalogResource", parsed!.Scope);
        Assert.Equal(ExternalSourcesFile.WireVersion, parsed.Version);
        Assert.Collection(parsed.Items,
            cms =>
            {
                Assert.Equal("cms", cms.Kind);
                Assert.Equal("接口站", cms.Name);
                Assert.Equal("https://api.example/api.php/provide/vod/", cms.BaseUrl);
            },
            web =>
            {
                // 网页源的请求头必须带出去:防盗链站点各不相同,丢了就换不回来。
                Assert.Equal("fofo", web.Kind);
                Assert.Equal("UA/1", web.UserAgent);
                Assert.Equal("https://web.example/", web.Referer);
                Assert.Null(web.Url);
            },
            tv =>
            {
                Assert.Equal("https://live.example/a.m3u", tv.Url);
                Assert.Equal("https://epg.example/g.xml", tv.EpgUrl);
            });
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"format":"cvideo.export","items":[]}""")]
    [InlineData("""[{"name":"源A","urlString":"https://x.example/a.m3u"}]""")]
    public void Parse_RejectsNonCatalogJsonWithoutThrowing(string json)
    {
        // 第三方影视 JSON 形态千奇百怪:认不出就回 null,绝不抛。
        Assert.Null(SourcesFileCodec.Parse(json));
    }

    [Fact]
    public void Parse_ToleratesBadEntriesAndFillsDefaults()
    {
        var file = SourcesFileCodec.Parse(
            """{"format":"upstream.sources","scope":1,"items":["垃圾",null,{"kind":"iptv","urlString":"https://e.example/x.m3u"}]}""");

        Assert.NotNull(file);
        Assert.Equal(string.Empty, file!.Scope);
        Assert.Equal(string.Empty, file.ExportedAt);
        Assert.Equal(ExternalSourcesFile.WireVersion, file.Version);
        var item = Assert.Single(file.Items);
        Assert.Equal("https://e.example/x.m3u", item.Url);
        Assert.Null(item.Name);
    }

    [Theory]
    [InlineData("https://api.example/api.php/provide/vod/", null, "https://api.example/api.php/provide/vod")]
    [InlineData("https://site.example", null, "https://site.example/api.php/provide/vod/")]
    [InlineData("https://site.example", "https://api.example/api.php/provide/vod/", "https://api.example/api.php/provide/vod")]
    [InlineData("https://site.example/", "  ", "https://site.example/api.php/provide/vod/")]
    [InlineData("", null, "")]
    [InlineData(null, null, "")]
    // 地址统一去掉末尾斜杠:同一个接口写不写斜杠都算同一个源。
    public void CmsApiUrl_PrefersApiBaseThenFullUrlThenSiteRoot(string? baseUrl, string? apiBase, string expected)
    {
        var item = new ExternalSourceItem("maccms", "站", baseUrl, null, null, null, null, ApiBase: apiBase);

        Assert.Equal(expected, SourcesImportPlanner.CmsApiUrl(item));
    }

    [Theory]
    [InlineData("""{"kind":"maccms","baseURL":"https://api.example/api.php/provide/vod/"}""", SourcesImportTarget.CmsApi)]
    [InlineData("""{"kind":"cms","baseURL":"https://api.example/api.php/provide/vod/"}""", SourcesImportTarget.CmsApi)]
    [InlineData("""{"kind":"MaCcMs","baseURL":"https://site.example"}""", SourcesImportTarget.CmsApi)]
    [InlineData("""{"kind":"maccms","apiBase":"https://api.example/api.php/provide/vod/"}""", SourcesImportTarget.CmsApi)]
    [InlineData("""{"baseURL":"https://site.example/api.php/provide/vod/"}""", SourcesImportTarget.CmsApi)]
    [InlineData("""{"kind":"fofo","baseURL":"https://web.example"}""", SourcesImportTarget.WebCatalog)]
    [InlineData("""{"kind":"ikanpp","baseURL":"https://web.example"}""", SourcesImportTarget.WebCatalog)]
    [InlineData("""{"kind":"iyf","baseURL":"https://web.example"}""", SourcesImportTarget.WebCatalog)]
    [InlineData("""{"kind":"iptv","urlString":"https://live.example/a"}""", SourcesImportTarget.Television)]
    [InlineData("""{"urlString":"https://live.example/a.m3u8"}""", SourcesImportTarget.Television)]
    [InlineData("""{"urlString":"https://live.example/a","epgURLString":"https://epg.example/g.xml"}""", SourcesImportTarget.Television)]
    [InlineData("""{"kind":"knit","baseURL":"https://a.example"}""", SourcesImportTarget.Skipped)]
    [InlineData("""{"name":"没有地址"}""", SourcesImportTarget.Skipped)]
    [InlineData("""{"kind":"fofo"}""", SourcesImportTarget.Skipped)]
    [InlineData("""{"kind":"maccms"}""", SourcesImportTarget.Skipped)]
    public void Plan_ClassifiesEachEntryByKindAndShape(string itemJson, SourcesImportTarget expected)
    {
        var file = SourcesFileCodec.Parse($$"""{"format":"cvideo.sources","items":[{{itemJson}}]}""");

        Assert.NotNull(file);
        var (_, target) = Assert.Single(SourcesImportPlanner.Plan(file!).Items);
        Assert.Equal(expected, target);
    }

    [Fact]
    public void Plan_CountsEachTarget()
    {
        var plan = SourcesImportPlanner.Plan(SourcesFileCodec.Parse(Manifest)!);

        Assert.Equal(1, plan.CmsApiCount);
        Assert.Equal(1, plan.WebCatalogCount);
        Assert.Equal(1, plan.TelevisionCount);
        Assert.Equal(0, plan.SkippedCount);
    }

    [Fact]
    public void WebCatalogKinds_FollowTheProviderRegistry()
    {
        // 「哪些 kind 归网页源」从 provider 注册表推导,新增适配器不必再来这里补词表。
        var expected = WebCatalogProviders.SupportedKinds
            .Where(kind => !kind.Contains("cms", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Equal(expected, SourcesImportPlanner.WebCatalogKinds);
        Assert.All(SourcesImportPlanner.WebCatalogKinds,
            kind => Assert.NotNull(WebCatalogProviders.Create(kind)));
    }

    [Fact]
    public void ShippedExampleFile_DeclaresTheCanonicalFormat()
    {
        // docs/source-format.example.json 是用户照着写自己清单的样板,文件头必须是规范写法。
        using var document = JsonDocument.Parse(File.ReadAllText(RepoFile("docs/source-format.example.json")));

        Assert.Equal(ExternalSourcesFile.WireFormatTag, document.RootElement.GetProperty("format").GetString());
        Assert.Equal(ExternalSourcesFile.WireVersion, document.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public void ShippedExampleFile_ImportsWithNothingSkipped()
    {
        var file = SourcesFileCodec.Parse(File.ReadAllText(RepoFile("docs/source-format.example.json")));

        Assert.NotNull(file);
        var plan = SourcesImportPlanner.Plan(file!);
        Assert.Equal(0, plan.SkippedCount);
        Assert.Equal(file!.Items.Count, plan.CmsApiCount + plan.WebCatalogCount + plan.TelevisionCount);
        Assert.All(file.Items.Where(item => item.BaseUrl is not null),
            item => Assert.StartsWith("https://", item.BaseUrl!, StringComparison.Ordinal));
        Assert.All(plan.Items.Where(entry => entry.Target == SourcesImportTarget.WebCatalog),
            entry => Assert.NotNull(WebCatalogProviders.Create(entry.Item.Kind!)));
    }

    /// <summary>仓库文件:从测试输出目录向上找到 CVideo.slnx 的那一层再取相对路径。</summary>
    private static string RepoFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CVideo.slnx")))
            {
                return Path.Combine(directory.FullName, relativePath);
            }
        }

        throw new DirectoryNotFoundException("找不到仓库根(CVideo.slnx)。");
    }
}
