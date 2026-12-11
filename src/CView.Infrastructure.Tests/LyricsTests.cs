using CVideo.Infrastructure.Music;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 歌词解析与查找:多时间戳行展开、offset 全局偏移、乱序排序、空行/元数据行跳过;
/// 同目录同名 .lrc 优先于内嵌;坏音频静默返回 null 不炸。
/// </summary>
public sealed class LyricsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cvideo-lyrics-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Parse_MultiTimestampLine_ExpandsAndSorts()
    {
        const string lrc = """
            [ti:测试歌曲]
            [offset:500]
            [02:00.5]副歌
            [00:10.20][01:05.00]主歌一句
            """;

        var lyrics = LrcParser.Parse(lrc);

        Assert.NotNull(lyrics);
        Assert.True(lyrics!.Synced);
        Assert.Equal(3, lyrics.Lines.Count);
        Assert.Equal((10700, "主歌一句"), lyrics.Lines[0]);   // 10s200ms + offset 500
        Assert.Equal((65500, "主歌一句"), lyrics.Lines[1]);   // 1:05.00 + offset
        Assert.Equal((121000, "副歌"), lyrics.Lines[2]);      // 2:00.5 + offset;乱序自动排序
    }

    [Fact]
    public void Parse_PlainTextWithoutTimestamps_ReturnsNull()
    {
        Assert.Null(LrcParser.Parse("没有时间戳的文本\n第二行"));
        Assert.Null(LrcParser.Parse(""));
    }

    [Fact]
    public void Find_SidecarLrcWinsOverEverything()
    {
        Directory.CreateDirectory(_root);
        var audio = Path.Combine(_root, "song.mp3");
        File.WriteAllText(audio, "not real audio");
        File.WriteAllText(Path.Combine(_root, "song.lrc"), "[00:01.000]旁挂歌词");

        var lyrics = LyricsLookup.Find(audio);

        Assert.NotNull(lyrics);
        Assert.True(lyrics!.Synced);
        Assert.Equal("旁挂歌词", lyrics.Lines[0].Text);
    }

    [Fact]
    public void Find_BrokenAudioWithoutSidecar_ReturnsNull()
    {
        Directory.CreateDirectory(_root);
        var audio = Path.Combine(_root, "broken.mp3");
        File.WriteAllText(audio, "not real audio");

        Assert.Null(LyricsLookup.Find(audio));
    }

    [Fact]
    public void Find_ExplicitFallbackText_ParsedAsLrc()
    {
        Directory.CreateDirectory(_root);
        var audio = Path.Combine(_root, "song.mp3");
        File.WriteAllText(audio, "not real audio");

        var lyrics = LyricsLookup.Find(audio, fallbackText: "[00:03.000]注入歌词");
        Assert.NotNull(lyrics);
        Assert.Equal(3000, lyrics!.Lines[0].TimeMs);
    }
}
