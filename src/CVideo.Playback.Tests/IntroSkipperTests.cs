using CVideo.Playback.Ffmpeg;

using Xunit;

namespace CVideo.Playback.Tests;

/// <summary>
/// 片头片尾探测解析:片头 = 开头 10s 内起、结束 ∈ [15s, 900s] 的第一段静音;
/// 片尾 = 起点落在 [时长-900s, 时长) 的最后一段;两者皆无 → null。
/// </summary>
public sealed class IntroSkipperTests
{
    private const string IntroAndOutroLog = """
        [00:00.500] Stream #0:1: Audio: aac, 48000 Hz
        [silencedetect @ 0x0] silence_start: 0.8
        [silencedetect @ 0x0] silence_end: 95.2 | silence_duration: 94.4
        [silencedetect @ 0x0] silence_start: 5600.5
        [silencedetect @ 0x0] silence_end: 5712 | silence_duration: 111.5
        """;

    [Fact]
    public void IntroAndOutro_BothDetected()
    {
        var result = IntroSkipper.Parse(IntroAndOutroLog, durationSeconds: 5720);

        Assert.NotNull(result);
        Assert.Equal(95.2, result!.IntroEnd);
        Assert.Equal(5600.5, result.OutroStart);
    }

    [Fact]
    public void SilenceStartingLate_IsNotAnIntro()
    {
        const string log = """
            [silencedetect @ 0x0] silence_start: 300
            [silencedetect @ 0x0] silence_end: 330 | silence_duration: 30
            """;
        Assert.Null(IntroSkipper.Parse(log, durationSeconds: 3600));
    }

    [Fact]
    public void IntroEndBeyondLimit_Rejected()
    {
        const string log = """
            [silencedetect @ 0x0] silence_start: 2
            [silencedetect @ 0x0] silence_end: 950 | silence_duration: 948
            """;
        Assert.Null(IntroSkipper.Parse(log, durationSeconds: 3600));
    }

    [Fact]
    public void OutroOnly_WhenNoLeadingSilence()
    {
        const string log = """
            [silencedetect @ 0x0] silence_start: 5580
            [silencedetect @ 0x0] silence_end: 5700 | silence_duration: 120
            """;
        var result = IntroSkipper.Parse(log, durationSeconds: 5720);
        Assert.NotNull(result);
        Assert.Null(result!.IntroEnd);
        Assert.Equal(5580, result.OutroStart);
    }

    [Fact]
    public void NoSilence_ReturnsNull()
    {
        Assert.Null(IntroSkipper.Parse("no silence lines here", durationSeconds: 600));
    }

    [Fact]
    public void TrailingSilenceWithoutDuration_IgnoresOutro()
    {
        const string log = """
            [silencedetect @ 0x0] silence_start: 5580
            [silencedetect @ 0x0] silence_end: 5700 | silence_duration: 120
            """;
        var result = IntroSkipper.Parse(log, durationSeconds: 0);
        Assert.Null(result);
    }
}
