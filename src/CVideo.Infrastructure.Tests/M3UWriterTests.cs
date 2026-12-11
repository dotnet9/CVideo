using CVideo.Infrastructure.Music;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>M3U 歌单导出:头行 + EXTINF 秒数与「艺术家 - 标题」,路径反斜杠归一。</summary>
public sealed class M3UWriterTests
{
    [Fact]
    public void Write_StandardHeader_ExtInfAndNormalizedPaths()
    {
        var content = M3UWriter.Write(
        [
            ("晴天", "周杰伦", 269_300, @"E:\music\qing_tian.mp3"),
            ("无伴奏", "", 0, "/music/a.flac"),
        ]);

        Assert.StartsWith("#EXTM3U\n", content);
        Assert.Contains("#EXTINF:269,周杰伦 - 晴天\n", content);
        Assert.Contains("E:/music/qing_tian.mp3\n", content);
        Assert.Contains("#EXTINF:0, - 无伴奏\n", content);
        Assert.DoesNotContain('\\', content);
    }

    [Fact]
    public void Write_EmptyList_HeaderOnly()
    {
        Assert.Equal("#EXTM3U\n", M3UWriter.Write([]));
    }
}
