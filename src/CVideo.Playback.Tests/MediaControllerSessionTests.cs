using AwAUI.Media;
using CVideo.Playback.AwMedia;
using CVideo.Playback.Subtitles;
using Xunit;

namespace CVideo.Playback.Tests;

/// <summary>
/// AwAUI.Media 会话适配器:cue 取词、外挂字幕轨装载与切换(命令先安全排队,无需 UI 宿主)、
/// 命令面透传(比例/音量/静音)与引擎名。播放链路本身由 tools/PlaybackSmoke 真窗口冒烟覆盖。
/// </summary>
public sealed class MediaControllerSessionTests
{
    // —— cue 取词(Arc 会话时代的纯函数契约,签名与语义保持不变) ——

    [Fact]
    public void CueAt_InSegmentReturnsText()
    {
        var track = new SubtitleTrack(
            [new SubtitleCue(0, 1000, "第一句"), new SubtitleCue(2000, 3000, "第二句")], "srt");

        Assert.Equal("第一句", MediaControllerSession.CueAt(track, 500));
    }

    [Fact]
    public void CueAt_GapBetweenCuesIsNull()
    {
        var track = new SubtitleTrack(
            [new SubtitleCue(0, 1000, "第一句"), new SubtitleCue(2000, 3000, "第二句")], "srt");

        Assert.Null(MediaControllerSession.CueAt(track, 1500));
    }

    [Fact]
    public void CueAt_BeyondAllIsNull()
    {
        var track = new SubtitleTrack([new SubtitleCue(0, 1000, "第一句")], "srt");

        Assert.Null(MediaControllerSession.CueAt(track, 4000));
        Assert.Null(MediaControllerSession.CueAt(null, 500));
    }

    // —— 外挂字幕:命令排队安全(无 UI 宿主),轨装载/切换不依赖播放就绪 ——

    private static (string MoviePath, string SubtitlePath) CreateSidecarPair()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"cvideo-mcs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var movie = Path.Combine(dir, "Movie.2024.mp4");
        File.WriteAllBytes(movie, new byte[32]);
        var subtitle = Path.Combine(dir, "Movie.2024.chs.srt");
        File.WriteAllText(subtitle, "1\n00:00:01,000 --> 00:00:02,000\n你好\n");
        return (movie, subtitle);
    }

    [Fact]
    public void PlayWithHeaders_LoadsSidecarTracksAndSwitches()
    {
        var (movie, subtitle) = CreateSidecarPair();
        try
        {
            using var session = new MediaControllerSession();

            session.PlayWithHeaders(new Uri(movie), null);

            var names = session.SubtitleTrackNames;
            var name = Assert.Single(names);
            Assert.Equal(Path.GetFileName(subtitle), name);

            Assert.Equal(name, session.SelectSubtitleTrack(0));
            Assert.Equal("关闭", session.SelectSubtitleTrack(-1));
            Assert.Null(session.SelectSubtitleTrack(99)); // 越界
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(movie)!, recursive: true);
        }
    }

    [Fact]
    public void VlcMode_SkipsAppSideSubtitles()
    {
        var (movie, _) = CreateSidecarPair();
        try
        {
            using var session = new MediaControllerSession(PlaybackRouter.VlcBackend, useAppSubtitles: false);

            session.PlayWithHeaders(new Uri(movie), null);

            Assert.Empty(session.SubtitleTrackNames); // slave 内渲染,无轨概念
            Assert.Null(session.SelectSubtitleTrack(0));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(movie)!, recursive: true);
        }
    }

    [Fact]
    public void AudioTracks_EmptyBeforeInstanceReady()
    {
        using var session = new MediaControllerSession();

        Assert.Empty(session.AudioTrackNames); // 实例未挂载,轨道未上报
        Assert.Null(session.SelectAudioTrack(0));
    }

    // —— 命令面透传(写进控制器,实例挂载后生效) ——

    [Fact]
    public void SetAspect_MapsFitAndNumericToStretch()
    {
        using var session = new MediaControllerSession();

        session.SetAspect(null);
        Assert.Equal(VideoStretch.Uniform, session.Controller.Stretch);

        session.SetAspect("16:9");
        Assert.Equal(VideoStretch.Fill, session.Controller.Stretch); // 变形撑满(与 libvlc AspectRatio 同语义)
    }

    [Fact]
    public void VolumeAndMute_PassThrough()
    {
        using var session = new MediaControllerSession();

        session.Volume = 0.35;
        session.IsMuted = true;

        Assert.Equal(0.35, session.Volume);
        Assert.True(session.IsMuted);
        Assert.Equal(0.35, session.Controller.Volume);
        Assert.True(session.Controller.IsMuted);
    }

    [Fact]
    public void EngineName_ReflectsBackend()
    {
        using var mf = new MediaControllerSession();
        using var vlc = new MediaControllerSession(PlaybackRouter.VlcBackend);

        Assert.Equal("mediafoundation", mf.EngineName);
        Assert.Equal("vlc", vlc.EngineName);
        Assert.Same(PlaybackRouter.VlcBackend, vlc.ExplicitBackend);
        Assert.Null(mf.ExplicitBackend);
    }

    // —— 均衡器能力门控:MF 无 EQ,vlc 有 ——

    [Fact]
    public void Equalizer_GatedByBackend()
    {
        using var mf = new MediaControllerSession();
        using var vlc = new MediaControllerSession(PlaybackRouter.VlcBackend);

        Assert.False(mf.SupportsEqualizer);
        Assert.True(vlc.SupportsEqualizer);

        // 预置数/预置名触碰原生 libvlc(单测无原生库,由 tools/PlaybackSmoke 真窗口覆盖);
        // 这里只断言:能力门控正确,且无会话时应用预置静默不抛。
        mf.ApplyEqualizerPreset(0);
        vlc.ApplyEqualizerPreset(-1);
    }
}
