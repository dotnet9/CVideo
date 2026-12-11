using System.Text.Json;
using CVideo.Content.WebCatalog;

using Xunit;

namespace CVideo.Content.Tests;

/// <summary>MacCMS 采集站解析:两级分类(父作分组)、去重、无父级兜底一层;条目字段抽取;分集线路择优。</summary>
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
    public void ParseItem_WithoutName_ReturnsNull()
    {
        using var document = JsonDocument.Parse("""{ "vod_id": "42" }""");
        Assert.Null(MacCMSCatalogProvider.ParseItem(document.RootElement, Source));
    }
}
