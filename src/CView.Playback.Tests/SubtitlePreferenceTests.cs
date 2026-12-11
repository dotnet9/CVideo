using CVideo.Playback.Subtitles;

using Xunit;

namespace CVideo.Playback.Tests;

/// <summary>字幕中文偏好:简>繁>泛中文>英文;default 加分、forced 降权;无中文轨返回 null。</summary>
public sealed class SubtitlePreferenceTests
{
    [Fact]
    public void Simplified_BeatsTraditional_AndEnglish()
    {
        var pick = SubtitlePreference.Pick(["English", "繁體中文", "简体中文"]);
        Assert.Equal(2, pick);
    }

    [Theory]
    [InlineData("chs")]
    [InlineData("简体中文")]
    [InlineData("zh-hans")]
    [InlineData("Big5 繁體")]
    [InlineData("Chinese (ZH)")]
    public void ChineseVariants_PreferredOverEnglish(string trackName)
    {
        // 英文轨在 0 位,中文轨在 1 位:中文轨必须胜出。
        Assert.Equal(1, SubtitlePreference.Pick(["English", trackName]));
    }

    [Fact]
    public void DefaultMark_BreaksTie()
    {
        var pick = SubtitlePreference.Pick(["中文", "中文 [Default]"]);
        Assert.Equal(1, pick);
    }

    [Fact]
    public void ForcedFlag_Demoted()
    {
        var pick = SubtitlePreference.Pick(["中文", "简体 [Forced]"]);
        // forced 简体仍带 40-5=35 分 > 泛中文 20 → 仍选简体。
        Assert.Equal(1, pick);
    }

    [Fact]
    public void NoChineseTrack_ReturnsNull()
    {
        Assert.Null(SubtitlePreference.Pick(["English", "French", "Deutsch"]));
        Assert.Null(SubtitlePreference.Pick([]));
        Assert.Null(SubtitlePreference.Pick(["English"]));
        Assert.Equal(0, SubtitlePreference.Score("English"));
        Assert.Equal(0, SubtitlePreference.Score("Track 1"));
    }
}
