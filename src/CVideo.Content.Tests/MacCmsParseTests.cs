using System.Text.Json;
using CVideo.Content.WebCatalog;

using Xunit;

namespace CVideo.Content.Tests;

/// <summary>
/// MacCMS 采集站解析:两级分类(父作分组)、去重、无父级兜底一层;条目字段抽取;
/// 多线路($$$ 分线路,# 分集,$ 分「集名$地址」,m3u8 直链多的线路优先)。
/// 真实站点 id 时而是 JSON 数字时而是字符串,两种形态都必须解析得出——这里用真实抓包形态锁死。
/// </summary>
public sealed class MacCmsParseTests
{
    private static readonly WCSource Source = new("maccms", "测试站", "https://cms.example.com/", "ua", "https://cms.example.com/");

    [Fact]
    public void ParseCategories_BuildsGroupsWithChildren()
    {
        const string json = """
            {
              "class": [
                { "type_id": "1", "type_name": "电影", "type_pid": "0" },
                { "type_id": "6", "type_name": "动作片", "type_pid": "1" },
                { "type_id": "7", "type_name": "喜剧片", "type_pid": "1" },
                { "type_id": "2", "type_name": "剧集", "type_pid": "0" },
                { "type_id": "6", "type_name": "重复占位", "type_pid": "0" }
              ]
            }
            """;
        using var document = JsonDocument.Parse(json);

        var categories = MacCMSCatalogProvider.ParseCategories(document.RootElement);

        // 顺序:电影(组) → 动作片/喜剧片(挂组) → 剧集;重复 type_id 被去重。
        Assert.Collection(categories,
            c => { Assert.Equal("电影", c.Name); Assert.True(c.IsGroup); },
            c => { Assert.Equal("动作片", c.Name); Assert.Equal("电影", c.Group); },
            c => { Assert.Equal("喜剧片", c.Name); Assert.Equal("电影", c.Group); },
            c => { Assert.Equal("剧集", c.Name); Assert.False(c.IsGroup); });
    }

    [Fact]
    public void ParseCategories_NumericIds_AreKept()
    {
        // 非凡/360 等站的真实形态:type_id 全是 JSON 数字;顶级分类在前,子分类挂组。
        using var document = JsonDocument.Parse(
            """{"class":[{"type_id":36,"type_pid":2,"type_name":"短剧"},{"type_id":2,"type_pid":0,"type_name":"连续剧"}]}""");

        var categories = MacCMSCatalogProvider.ParseCategories(document.RootElement);

        Assert.Collection(categories,
            c => { Assert.Equal("2", c.Id); Assert.True(c.IsGroup); },
            c => { Assert.Equal("36", c.Id); Assert.Equal("连续剧", c.Group); });
    }

    [Fact]
    public void ParseCategories_WithoutClassArray_ReturnsEmpty()
    {
        using var document = JsonDocument.Parse("""{ "code": 1 }""");
        Assert.Empty(MacCMSCatalogProvider.ParseCategories(document.RootElement));
    }

    [Fact]
    public void ParseItem_ExtractsCoreFields()
    {
        using var document = JsonDocument.Parse(
            """{ "vod_id": "42", "vod_name": "测试影片", "vod_pic": "/pic/42.jpg", "vod_remarks": "HD", "type_id": "1" }""");

        var item = MacCMSCatalogProvider.ParseItem(document.RootElement, Source);

        Assert.NotNull(item);
        Assert.Equal("42", item!.Id);
        Assert.Equal("测试影片", item.Title);
        Assert.Equal("https://cms.example.com/pic/42.jpg", item.CoverUrl);
        Assert.Equal("HD", item.Remark);
        Assert.Equal("1", item.CategoryId);
    }

    [Fact]
    public void ParseItem_NumericVodId_IsNotDropped()
    {
        // 曾经的回归:解析只认字符串 id,真实站点(数字 vod_id)的整墙条目被静默丢弃。
        using var document = JsonDocument.Parse(
            """{"vod_id":100731,"type_id":36,"type_name":"短剧","vod_name":"独闯权术之通天令","vod_remarks":"更新至第80集","vod_pic":"https://img.example/a.jpg"}""");

        var item = MacCMSCatalogProvider.ParseItem(document.RootElement, Source);

        Assert.NotNull(item);
        Assert.Equal("100731", item!.Id);
        Assert.Equal("短剧", item.CategoryName);
    }

    [Fact]
    public void ParseItem_WithoutName_ReturnsNull()
    {
        using var document = JsonDocument.Parse("""{ "vod_id": "42" }""");
        Assert.Null(MacCMSCatalogProvider.ParseItem(document.RootElement, Source));
    }

    [Fact]
    public void ParseLines_NamesGroupsFromPlayFromAndKeepsEpisodeTitles()
    {
        // 非凡的真实形态:两条线路,第一条是网页分享页、第二条才是 m3u8 直链。
        using var document = JsonDocument.Parse("""
            {"vod_play_from":"feifan$$$ffm3u8",
             "vod_play_url":"第01集$https://vip.example/share/a#第02集$https://vip.example/share/b$$$第01集$https://cdn.example/2026/1/index.m3u8#第02集$https://cdn.example/2026/2/index.m3u8"}
            """);

        var lines = MacCMSCatalogProvider.ParseLines(document.RootElement, Source);

        Assert.Equal(2, lines.Count);
        Assert.Equal("feifan", lines[0].Name);
        Assert.Equal("ffm3u8", lines[1].Name);
        Assert.Equal("第02集", lines[1].Episodes[1].Title);
        Assert.Equal("https://cdn.example/2026/2/index.m3u8", lines[1].Episodes[1].PageUrl);
    }

    [Fact]
    public void ParseEpisodes_PrefersTheLineWithMostDirectM3u8()
    {
        using var document = JsonDocument.Parse("""
            {"vod_play_from":"web$$$m3u8",
             "vod_play_url":"第1集$https://share.example/a$$$第1集$https://cdn.example/a.m3u8#第2集$https://cdn.example/b.m3u8"}
            """);

        var episodes = MacCMSCatalogProvider.ParseEpisodes(document.RootElement, Source);

        Assert.Equal(2, episodes.Count);
        Assert.StartsWith("https://cdn.example/", episodes[0].PageUrl);
    }

    [Fact]
    public void ParseLines_WithoutHttpLinks_ReturnsEmpty()
    {
        // 磁力/网盘链接播不了:不进线路,别让详情页出现点了就挂的假分集。
        using var document = JsonDocument.Parse(
            """{"vod_play_url":"第1集$magnet:?xt=urn:btih:abc"}""");

        Assert.Empty(MacCMSCatalogProvider.ParseLines(document.RootElement, Source));
    }

    [Fact]
    public void ParseDetail_CarriesMetaLinesAndPreferredEpisodes()
    {
        using var document = JsonDocument.Parse("""
            {"vod_id":9,"vod_name":"漫长的季节","vod_score":"9.0","vod_year":"2023","type_name":"电视剧",
             "vod_area":"中国大陆","vod_director":"辛爽","vod_actor":"范伟,秦昊","vod_content":"<p>出租车司机王响……</p>",
             "vod_remarks":"全12集","vod_play_from":"qiyi$$$youku",
             "vod_play_url":"第1集$https://v/1.m3u8#第2集$https://v/2.m3u8$$$第1集$https://y/1.mp4"}
            """);

        var detail = MacCMSCatalogProvider.ParseDetail(document.RootElement, Source);

        Assert.NotNull(detail);
        Assert.Equal("9", detail!.Item.Id);
        Assert.Equal(9.0, detail.Meta!.Rating);
        Assert.Equal("范伟,秦昊", detail.Meta.Actors);
        Assert.Equal("2023", detail.Meta.Year);
        Assert.Equal(["出租车司机王响……"], detail.Paragraphs);
        Assert.Equal(2, detail.AllLines.Count);
        Assert.Equal(2, detail.Episodes.Count);
        Assert.Contains(detail.Facts, fact => fact is ("主演", "范伟,秦昊"));
    }
}
