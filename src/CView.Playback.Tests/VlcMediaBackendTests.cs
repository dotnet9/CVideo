using AwAUI.Media;
using CVideo.Playback;
using CVideo.Playback.AwMedia;
using Xunit;

namespace CVideo.Playback.Tests;

/// <summary>libvlc 后端契约:直播识别(加大 network-caching 的依据)、能力位与均衡器面。</summary>
public sealed class VlcMediaBackendTests
{
    [Theory]
    [InlineData("http://x/live.m3u8", true)]
    [InlineData("http://x/live.m3u8?token=1", true)]
    [InlineData("rtsp://cam.local/stream", true)]
    [InlineData("udp://239.1.1.1:5000", true)]
    [InlineData("rtp://239.1.1.1:5000", true)]
    [InlineData("rtmp://live.example.com/app", true)]
    [InlineData("http://x/movie.mkv", true)]
    [InlineData("http://x/stream.flv", true)]
    [InlineData("http://x/clip.ts", true)]
    [InlineData("http://x/movie.mp4", false)]
    [InlineData("http://x/movie.mov?token=1", false)]
    [InlineData("C:\\media\\movie.mp4", false)]
    public void IsLiveLike_ClassifiesBySchemeAndExtension(string url, bool expected)
    {
        Assert.Equal(expected, VlcMediaBackend.IsLiveLike(new Uri(url)));
    }

    [Fact]
    public void Capabilities_CoverPlayerSurface()
    {
        var caps = PlaybackRouter.VlcBackend.Capabilities;

        Assert.True(caps.HasFlag(MediaCapabilities.Video));
        Assert.True(caps.HasFlag(MediaCapabilities.Seek));
        Assert.True(caps.HasFlag(MediaCapabilities.PlaybackRate));
        Assert.True(caps.HasFlag(MediaCapabilities.NetworkStreaming));
        Assert.True(caps.HasFlag(MediaCapabilities.CustomHttpHeaders)); // 防盗链头经媒体选项下发
        Assert.True(caps.HasFlag(MediaCapabilities.TrackSelection));   // 多音轨切换
        // SnapshotCapture 未支持:空域冻结回落海报,弹窗覆盖场景不做帧级冻结。
        Assert.False(caps.HasFlag(MediaCapabilities.SnapshotCapture));
    }

    [Fact]
    public void ApplyEqualizerPreset_WithoutSession_IsSilent()
    {
        // 无已创建会话(LastSession=null)时应用预置:静默不抛,不触碰原生 libvlc(单测无原生库)。
        PlaybackRouter.VlcBackend.ApplyEqualizerPreset(-1);
        PlaybackRouter.VlcBackend.ApplyEqualizerPreset(0);
        Assert.Equal("vlc", PlaybackRouter.VlcBackend.Name);
    }
}
