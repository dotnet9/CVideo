using CVideo.Infrastructure.TV;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 同名频道跨源线路挑选:台名归一(去空白/符号/大小写)后匹配;
/// 当前播放列表的备用线路排前;上限截断;自身 URL 排除。
/// </summary>
public sealed class TVLinePickerTests
{
    private static readonly (string Name, string PlaylistId, string Url)[] Channels =
    [
        ("CCTV-1 综合", "iptv-org", "http://a.example.com/cctv1"),
        ("cctv1 综合", "本地源", "http://home.example.com/cctv1"),
        ("CCTV1综合", "香港源", "http://hk.example.com/cctv1"),
        ("CCTV-5 体育", "iptv-org", "http://a.example.com/cctv5"),
        ("CCTV1 (失效)", "香港源", "http://hk.example.com/dead"),
    ];

    [Fact]
    public void SameName_AcrossPlaylists_Aggregated_InSourceFirst()
    {
        var lines = TVLinePicker.PickLines(Channels, "CCTV-1 综合", "http://a.example.com/cctv1", "iptv-org");

        Assert.Equal(2, lines.Count);
        Assert.Equal("http://home.example.com/cctv1", lines[0]);
        Assert.Equal("http://hk.example.com/cctv1", lines[1]);
        Assert.DoesNotContain("http://a.example.com/cctv1", lines); // 自身排除
    }

    [Fact]
    public void NormalizeName_IgnoresCaseSpacesAndSymbols()
    {
        Assert.Equal(TVLinePicker.NormalizeName("CCTV-1 综合"), TVLinePicker.NormalizeName("cctv1 综合"));
        Assert.Equal(TVLinePicker.NormalizeName("CCTV1"), TVLinePicker.NormalizeName(" CCTV·1 "));
    }

    [Fact]
    public void MaxLines_Caps()
    {
        var lines = TVLinePicker.PickLines(Channels, "CCTV1综合", "http://hk.example.com/cctv1", "香港源", max: 1);
        Assert.Single(lines);
    }

    [Fact]
    public void NoAlternatives_ReturnsEmpty()
    {
        Assert.Empty(TVLinePicker.PickLines(Channels, "不存在频道", "http://x", "iptv-org"));
    }
}
