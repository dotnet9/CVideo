using CVideo.Content.Iptv;

using Xunit;

namespace CVideo.Content.Tests;

/// <summary>电视频道地区归组:group-title 关键词命中,频道名兜底,未命中 null(调用方落「其他」)。</summary>
public sealed class RegionClassifierTests
{
    [Theory]
    [InlineData("央视", "CCTV-1", "中国大陆")]
    [InlineData(null, "湖南卫视", "中国大陆")]
    [InlineData("港澳台", "TVB 翡翠台", "香港")]
    [InlineData(null, "NHK 综合", "日本")]
    [InlineData("欧美", "CNN HD", "美国")]
    [InlineData("东南亚", "TV5 泰国", "东南亚")]
    public void KnownChannels_ClassifyToRegion(string? groupTitle, string channelName, string expected)
    {
        Assert.Equal(expected, RegionClassifier.Classify(groupTitle, channelName));
    }

    [Fact]
    public void UnknownChannel_ReturnsNull()
    {
        Assert.Null(RegionClassifier.Classify("神秘分组", "无法识别频道"));
        Assert.Null(RegionClassifier.Classify(null, null));
    }

    [Fact]
    public void Regions_HaveStableOrder_WithChinaFirst()
    {
        var regions = RegionClassifier.Regions;
        Assert.Equal("中国大陆", regions[0]);
        Assert.True(regions.Count >= 10);
    }
}
