using CView.Playback;
using TKCode.Arc;

using Xunit;

namespace CView.Playback.Tests;

/// <summary>
/// 选路矩阵(纯逻辑,canPlay 注入):直播一律 Vlc;Arc 后端未就绪一律 Vlc;
/// 本地直连(原生容器+常见编码+非隔行非 HDR)走 Arc;HLS 网络 URL 显式落 Vlc;
/// 网络直链按扩展名探 MIME。simulated 后端被 backendIsReal 门控。
/// </summary>
public sealed class PlaybackRouterTests
{
    private static readonly Uri LocalMp4 = new("file:///media/movie.mp4");
    private static readonly Uri NetworkMp4 = new("https://cdn.example.com/movie.mp4");
    private static readonly Uri NetworkHls = new("https://live.example.com/stream.m3u8");

    private static readonly MediaTrackInfo H264AacMp4 = new("mp4", "h264", "aac", IsHdr: false, IsInterlaced: false);
    private static readonly MediaTrackInfo HdrHevc = new("mp4", "hevc", "aac", IsHdr: true, IsInterlaced: false);

    [Fact]
    public void LiveSources_AlwaysGoToVlc()
    {
        Assert.Equal(PlaybackEngineKind.Vlc, PlaybackRouter.Select(
            NetworkHls, isLive: true, H264AacMp4, backendIsReal: true, canPlay: _ => VideoSupport.Probably));
    }

    [Fact]
    public void SimulatedBackend_FallsBackToVlc()
    {
        Assert.Equal(PlaybackEngineKind.Vlc, PlaybackRouter.Select(
            LocalMp4, isLive: false, H264AacMp4, backendIsReal: false, canPlay: _ => VideoSupport.Probably));
    }

    [Fact]
    public void LocalFileWithoutProbe_FallsBackToVlc()
    {
        Assert.Equal(PlaybackEngineKind.Vlc, PlaybackRouter.Select(
            LocalMp4, isLive: false, probed: null, backendIsReal: true, canPlay: _ => VideoSupport.Probably));
    }

    [Fact]
    public void HdrTrack_IsNotDirectPlay()
    {
        Assert.False(DirectPlayResolver.CanPlayDirect(HdrHevc));
        Assert.Equal(PlaybackEngineKind.Vlc, PlaybackRouter.Select(
            LocalMp4, isLive: false, HdrHevc, backendIsReal: true, canPlay: _ => VideoSupport.Probably));
    }

    [Fact]
    public void DirectPlayableLocal_GoesToArc()
    {
        Assert.True(DirectPlayResolver.CanPlayDirect(H264AacMp4));
        Assert.Equal(PlaybackEngineKind.Arc, PlaybackRouter.Select(
            LocalMp4, isLive: false, H264AacMp4, backendIsReal: true, canPlay: _ => VideoSupport.Probably));
    }

    [Fact]
    public void DirectPlayableButSystemCannot_GoesToVlc()
    {
        Assert.Equal(PlaybackEngineKind.Vlc, PlaybackRouter.Select(
            LocalMp4, isLive: false, H264AacMp4, backendIsReal: true, canPlay: _ => VideoSupport.No));
    }

    [Fact]
    public void NetworkHls_ExplicitlyGoesToVlc()
    {
        Assert.Equal(PlaybackEngineKind.Vlc, PlaybackRouter.Select(
            NetworkHls, isLive: false, probed: null, backendIsReal: true, canPlay: _ => VideoSupport.Probably));
    }

    [Theory]
    [InlineData("https://cdn.example.com/movie.mp4?token=abc", PlaybackEngineKind.Arc)]
    [InlineData("https://cdn.example.com/movie.mkv", PlaybackEngineKind.Vlc)]
    public void NetworkDirectLinks_DecideByExtension(string url, PlaybackEngineKind expected)
    {
        var engine = PlaybackRouter.Select(
            new Uri(url), isLive: false, probed: null, backendIsReal: true, canPlay: _ => VideoSupport.Probably);
        Assert.Equal(expected, engine);
    }
}
