using CVideo.Content.Hongguo;
using Xunit;

namespace CVideo.Content.Tests;

/// <summary>
/// 红果短剧 ohg CLI 的 JSON 契约解析:fixture 来自真实抓包(search/info/episodes)。
/// 改字段名之前先在这里改测试——契约退化会在单元测试里先暴露。
/// </summary>
public sealed class HongguoJsonTests
{
    private const string SearchJson = """
    {
      "items": [
        {
          "id": "7691182205371960345",
          "title": "卿本红尘却相宜",
          "description": "宣和七年，清北历史系高材生傅卿尘坠井魂附成了受尽白眼的魏国公府废物纨绔赘婿。",
          "cover_expires_at": "0001-01-01T00:00:00Z",
          "episode_count": 103
        },
        {
          "id": "7706077062456413209",
          "title": "卿本红尘却相宜第二季",
          "description": "清北大学历史系学生傅卿尘跌进宣和七年的汴京。",
          "cover_expires_at": "0001-01-01T00:00:00Z",
          "episode_count": 111
        }
      ]
    }
    """;

    private const string InfoJson = """
    [
      {
        "id": "7691182205371960345",
        "title": "卿本红尘却相宜",
        "description": "宣和七年，清北历史系高材生傅卿尘坠井魂附成了受尽白眼的魏国公府废物纨绔赘婿。",
        "cover_url": "https://p3-reading-sign.fqnovelpic.com/novel-pic/784df858eabd00e0315f13ec08fdfe9",
        "episode_count": 103,
        "heat": 61100611,
        "play_count": 44216601,
        "right_text": "全103集",
        "is_multi_season": true,
        "season_index": 1,
        "rows": [
          { "kind": 43, "text": "第1季" },
          { "kind": 3, "text": "古装" },
          { "kind": 3, "text": "朝堂谋略" },
          { "kind": 48, "text": "角色·韩相宜 傅卿尘" }
        ]
      }
    ]
    """;

    private const string EpisodesJson = """
    {
      "has_more": false,
      "items": [
        {
          "id": "7691184456421362713",
          "number": 1,
          "title": "第1集",
          "series_id": "7691182205371960345",
          "duration_seconds": 248,
          "playable": true,
          "cover_url": "https://p6-novel.byteimg.com/novel-pic/3b1a601c"
        },
        {
          "id": "7706067749709024281",
          "number": 103,
          "title": "第103集",
          "series_id": "7691182205371960345",
          "duration_seconds": 169,
          "playable": true
        }
      ]
    }
    """;

    [Fact]
    public void ParseSeriesList_ReadsSearchItems()
    {
        var list = HongguoJson.ParseSeriesList(SearchJson);

        Assert.Equal(2, list.Count);
        Assert.Equal("7691182205371960345", list[0].Id);
        Assert.Equal("卿本红尘却相宜", list[0].Title);
        Assert.Equal(103, list[0].EpisodeCount);
        Assert.Null(list[0].CoverUrl);
        Assert.StartsWith("宣和七年", list[0].Description);
    }

    [Fact]
    public void ParseSeriesList_ToleratesEmptyPayload()
    {
        Assert.Empty(HongguoJson.ParseSeriesList("{ }"));
        Assert.Empty(HongguoJson.ParseSeriesList("not json at all"));
        Assert.Empty(HongguoJson.ParseSeriesList(string.Empty));
    }

    [Fact]
    public void ParseSeriesList_ReadsBareInfoObject()
    {
        // 单 id 的 info 返回裸对象(无 items 信封)。
        var list = HongguoJson.ParseSeriesList("""
        { "id": "7691182205371960345", "title": "卿本红尘却相宜", "episode_count": 103,
          "cover_url": "https://p3-reading-sign.fqnovelpic.com/novel-pic/784" }
        """);

        Assert.Single(list);
        Assert.Equal(103, list[0].EpisodeCount);
        Assert.NotNull(list[0].CoverUrl);
    }

    [Fact]
    public void ParseSeriesList_ReadsBatchInfoArray()
    {
        var list = HongguoJson.ParseSeriesList(InfoJson);

        Assert.Single(list);
        Assert.Equal("https://p3-reading-sign.fqnovelpic.com/novel-pic/784df858eabd00e0315f13ec08fdfe9", list[0].CoverUrl);
        Assert.Equal(61100611, list[0].Heat);
        Assert.Equal("全103集", list[0].RightText);
        Assert.Contains("古装", list[0].Tags);
        Assert.Contains("朝堂谋略", list[0].Tags);
        Assert.Equal("角色·韩相宜 傅卿尘", list[0].Roles);
    }

    [Fact]
    public void ParseEpisodes_ReadsNumberTitleDuration()
    {
        var list = HongguoJson.ParseEpisodes(EpisodesJson);

        Assert.Equal(2, list.Count);
        Assert.Equal(1, list[0].Number);
        Assert.Equal("第1集", list[0].Title);
        Assert.Equal(248, list[0].DurationSeconds);
        Assert.Equal(103, list[1].Number);
    }

    [Fact]
    public void ParseEpisodes_ToleratesEmptyPayload()
    {
        Assert.Empty(HongguoJson.ParseEpisodes("{ }"));
        Assert.Empty(HongguoJson.ParseEpisodes("garbage"));
    }

    [Theory]
    [InlineData("第1集", 1)]
    [InlineData("第103集", 103)]
    [InlineData("第001集", 1)]
    [InlineData("番外", 0)]
    public void EpisodeNumberOf_ExtractsNumber(string title, int expected)
    {
        Assert.Equal(expected, HongguoJson.EpisodeNumberOf(title));
    }

    [Fact]
    public void ParseDownloadedPath_ReadsTabSeparatedLine()
    {
        const string stdout = "ohg: episode 1: downloading\r\n1\tD:\\cache\\第001集.mp4\t11362701\r\n";

        var path = HongguoJson.ParseDownloadedPath(stdout);

        Assert.Equal(@"D:\cache\第001集.mp4", path);
    }

    [Fact]
    public void ParseDownloadedPath_ReturnsNullWhenNothingDownloaded()
    {
        Assert.Null(HongguoJson.ParseDownloadedPath("ohg: 1 of 1 episodes failed"));
        Assert.Null(HongguoJson.ParseDownloadedPath(string.Empty));
    }
}

/// <summary>hongguo:// 寻址与缓存文件名:纯函数,无 IO。</summary>
public sealed class HongguoCacheTests
{
    [Fact]
    public void PageUrl_RoundTrips()
    {
        var url = HongguoCache.PageUrl("7691182205371960345", 12);

        Assert.Equal("hongguo://7691182205371960345/12", url);
        Assert.True(HongguoCache.TryParsePageUrl(url, out var seriesId, out var number));
        Assert.Equal("7691182205371960345", seriesId);
        Assert.Equal(12, number);
    }

    [Theory]
    [InlineData("hongguo://id/ep")]
    [InlineData("https://example.com/video.m3u8")]
    [InlineData("")]
    public void TryParsePageUrl_RejectsForeignUrls(string url)
    {
        Assert.False(HongguoCache.TryParsePageUrl(url, out _, out _));
    }

    [Theory]
    [InlineData(1, "第001集.mp4")]
    [InlineData(103, "第103集.mp4")]
    public void FileNameFor_UsesZeroPaddedNumber(int number, string expected)
    {
        Assert.Equal(expected, HongguoCache.FileNameFor(number));
    }

    [Fact]
    public void CachedPath_SeparatesQualitySubdirectories()
    {
        Assert.EndsWith(Path.Combine("1080p", "第002集.mp4"), HongguoCache.CachedPath(@"C:\cache", "1080p", 2));
        Assert.EndsWith(Path.Combine("720p", "第002集.mp4"), HongguoCache.CachedPath(@"C:\cache", "720P", 2));
        Assert.NotEqual(HongguoCache.CachedPath(@"C:\cache", "1080p", 2), HongguoCache.CachedPath(@"C:\cache", "720p", 2));
    }

    [Fact]
    public void CachedOrDownloadTarget_PicksExistingFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cvideo-hongguo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 未缓存 → 需要下载
            Assert.False(HongguoCache.IsCached(dir, "1080p", 2));

            // 已缓存(>0 字节) → 直接播;换画质后又是未缓存
            var path = HongguoCache.CachedPath(dir, "1080p", 2);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
            Assert.True(HongguoCache.IsCached(dir, "1080p", 2));
            Assert.False(HongguoCache.IsCached(dir, "720p", 2));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
