using System.Text.Json;
using CVideo.Content.WebCatalog;
using Xunit;

namespace CVideo.Content.Tests;

/// <summary>
/// 网页影视源适配器的基础契约测试。
/// 覆盖注册表、默认源配置以及各站点列表/详情解析的关键边界。
/// 在线站点可用性与播放连通性另由显式启用的 LiveSource 集成测试负责。
/// </summary>
public sealed class WebCatalogProviderContractTests
{
    [Theory]
    [InlineData("fofo", typeof(FoFoCatalogProvider))]
    [InlineData("ikanpp", typeof(IKanPPCatalogProvider))]
    [InlineData("iyf", typeof(IYFCatalogProvider))]
    [InlineData("maccms", typeof(MacCMSCatalogProvider))]
    [InlineData("FOFO", typeof(FoFoCatalogProvider))]
    [InlineData("MaCcMs", typeof(MacCMSCatalogProvider))]
    public void Create_ResolvesEverySupportedKindCaseInsensitively(string kind, Type expectedType)
    {
        var provider = WebCatalogProviders.Create(kind);

        Assert.NotNull(provider);
        Assert.IsType(expectedType, provider);
        Assert.True(WebCatalogProviders.IsSupportedKind(kind));
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("iptv")]
    public void Create_ReturnsNullForUnsupportedKind(string kind)
    {
        Assert.Null(WebCatalogProviders.Create(kind));
        Assert.False(WebCatalogProviders.IsSupportedKind(kind));
    }

    [Fact]
    public void SupportedKinds_AreUniqueAndHaveProviderFactories()
    {
        Assert.Equal(
            WebCatalogProviders.SupportedKinds.Length,
            WebCatalogProviders.SupportedKinds.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var kind in WebCatalogProviders.SupportedKinds)
        {
            Assert.NotNull(WebCatalogProviders.Create(kind));
        }
    }

    [Fact]
    public void BuiltInSources_HaveValidAbsoluteUrlsAndMatchingProviderKinds()
    {
        Assert.NotEmpty(WebCatalogRegistry.Defaults);

        foreach (var source in WebCatalogRegistry.Defaults)
        {
            Assert.True(Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var root), source.Name);
            Assert.Equal("https", root!.Scheme);
            Assert.True(Uri.TryCreate(source.Referer, UriKind.Absolute, out _), source.Name);
            Assert.True(WebCatalogProviders.IsSupportedKind(source.Kind), source.Name);
            Assert.NotNull(WebCatalogProviders.Create(source.Kind));
            Assert.False(string.IsNullOrWhiteSpace(source.UserAgent), source.Name);
            Assert.NotEmpty(source.Categories ?? []);
        }
    }

    [Fact]
    public void FoFo_ParseList_ExtractsVideoCardsAndRemovesDuplicateLinks()
    {
        const string html = """
            <ul>
              <li>
                <a href="/dianying/153021"><img src="/covers/movie.jpg"></a>
                <h2><a href="/dianying/153021">示例电影</a></h2>
                <div class="note"><span>高清</span></div>
              </li>
              <li>
                <a href="/dianying/153021"><img src="/covers/duplicate.jpg"></a>
                <h2><a href="/dianying/153021">重复电影</a></h2>
              </li>
            </ul>
            """;
        var source = new WCSource("fofo", "FoFo", "https://fofo.example", "ua", "https://fofo.example/");

        var items = FoFoCatalogProvider.ParseList(html, source);

        var item = Assert.Single(items);
        Assert.Equal("dianying/153021", item.Id);
        Assert.Equal("示例电影", item.Title);
        Assert.Equal("https://fofo.example/covers/movie.jpg", item.CoverUrl);
        Assert.Equal("高清", item.Remark);
        Assert.Equal("dianying", item.CategoryId);
    }

    [Fact]
    public void IKanPP_ParseItems_ExtractsRscPayloadAndNormalizesCover()
    {
        const string html = """
            <script>
            self.__next_f.push([1,"{\"entityId\":\"ik123\",\"title\":\"示例剧集\",\"cover\":\"/images/ik123.jpg\",\"updateBadge\":\"更新至第 8 集\",\"type\":\"tv\"}"]);
            </script>
            """;
        var source = new WCSource("ikanpp", "爱看片片", "https://ikanpp.example", "ua", "https://ikanpp.example/");

        var items = IKanPPCatalogProvider.ParseItems(html, source);

        var item = Assert.Single(items);
        Assert.Equal("ik123", item.Id);
        Assert.Equal("示例剧集", item.Title);
        Assert.Equal("https://ikanpp.example/images/ik123.jpg", item.CoverUrl);
        Assert.Equal("更新至第 8 集", item.Remark);
        Assert.Equal("tv", item.CategoryId);
    }

    [Fact]
    public void MacCms_ParseEpisodes_ExtractsMultipleEpisodesAndKeepsAbsoluteUrls()
    {
        const string json = """
            {
              "vod_play_url": "线路一$https://cdn.example/one.m3u8#第二集$https://cdn.example/two.m3u8"
            }
            """;
        using var document = JsonDocument.Parse(json);
        var source = new WCSource("maccms", "CMS", "https://cms.example", "ua", "https://cms.example/");

        var episodes = MacCMSCatalogProvider.ParseEpisodes(document.RootElement, source);

        Assert.Collection(episodes,
            episode =>
            {
                Assert.Equal(1, episode.Index);
                Assert.Equal("线路一", episode.Title);
                Assert.Equal("https://cdn.example/one.m3u8", episode.PageUrl);
            },
            episode =>
            {
                Assert.Equal(2, episode.Index);
                Assert.Equal("第二集", episode.Title);
                Assert.Equal("https://cdn.example/two.m3u8", episode.PageUrl);
            });
    }

    [Fact]
    public void MacCms_AlignedNavigation_KeepsKnownOrderAndAppendsUnknownCategories()
    {
        var categories = new[]
        {
            new WCCategory("6", "动作片", "电影片"),
            new WCCategory("1", "电影片", null, true),
            new WCCategory("999", "新分类"),
        };

        var aligned = MacCMSCatalogProvider.AlignedWithLzzyNavigation(categories);

        var groupIndex = aligned.ToList().FindIndex(category => category.Id == "1");
        var childIndex = aligned.ToList().FindIndex(category => category.Id == "6");
        Assert.True(groupIndex >= 0);
        Assert.True(childIndex > groupIndex);
        Assert.Contains(aligned, category => category.Id == "999");
    }

    [Fact]
    public void SearchEncoding_ProtectsReservedQueryCharacters()
    {
        Assert.Equal("A%26B%3DC%2BD", WebCatalogSupport.QueryEncoded("A&B=C+D"));
        Assert.Equal("https://example.com", WebCatalogSupport.BaseFromAddress("https://example.com/path/page"));
        Assert.Equal("https://example.com", WebCatalogSupport.BaseFromAddress("example.com"));
    }
}
