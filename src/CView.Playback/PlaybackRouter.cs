using CView.Playback.Arc;
using CView.Playback.Engine;
using CView.Playback.Ffmpeg;
using CView.Playback.Probe;
using TKCode.Arc;

namespace CView.Playback;

/// <summary>路由结论:Arc=系统直读内核,Vlc=libvlc(MKV/HLS/多音轨/直读不可用时)。</summary>
public enum PlaybackEngineKind
{
    Vlc,
    Arc,
}

/// <summary>
/// 播放内核选路,对齐参考实现的决策链:
/// ① 直播 / MF 不认的容器 → Vlc;② 本地文件 ffprobe 直连画像全绿且本机内核 CanPlay → Arc;
/// ③ 网络直链按扩展名探 MIME;④ ffprobe 不可用或内核未就绪(simulated)一律 Vlc 兜底。
/// </summary>
public static class PlaybackRouter
{
    private static readonly HashSet<string> DirectUrlExtensions = new(StringComparer.Ordinal)
        { ".mp4", ".m4v", ".mov" };

    /// <summary>本机 Arc 内核是否就绪(原生库加载成功,非 simulated)。</summary>
    public static bool ArcAvailable => ArcVideo.Backend.IsReal;

    /// <summary>
    /// 纯选路逻辑(离线可测):probed 为 ffprobe 画像(本地文件才有),
    /// backendIsReal 门控 simulated,canPlay 注入便于测试。
    /// </summary>
    public static PlaybackEngineKind Select(Uri source, bool isLive, MediaTrackInfo? probed,
        bool backendIsReal, Func<string, VideoSupport> canPlay)
    {
        if (isLive || !backendIsReal)
        {
            return PlaybackEngineKind.Vlc;
        }

        if (source.IsFile)
        {
            if (probed is null || !DirectPlayResolver.CanPlayDirect(probed))
            {
                return PlaybackEngineKind.Vlc;
            }

            var mime = ArcMime.For(probed);
            return mime is not null && mime != ArcMime.Hls && canPlay(mime) != VideoSupport.No
                ? PlaybackEngineKind.Arc
                : PlaybackEngineKind.Vlc;
        }

        // 网络直链:按扩展名探 MIME(剥掉查询串);HLS 与 mkv(Matroska) 显式落 Vlc(M26 规格),
        // 其余不可识别或 CanPlay=No 落 Vlc。
        var urlMime = ArcMime.ForPath(source.ToString());
        return urlMime is not null && urlMime != ArcMime.Hls && urlMime != ArcMime.Matroska
            && canPlay(urlMime) != VideoSupport.No
            ? PlaybackEngineKind.Arc
            : PlaybackEngineKind.Vlc;
    }

    /// <summary>带真实环境探测的选路:本地文件跑 ffprobe(Vendor/ffmpeg 缺失时安全落 Vlc),网络按扩展名。</summary>
    public static async Task<PlaybackEngineKind> SelectAsync(Uri source, bool isLive, FfmpegPaths? ffmpeg = null)
    {
        MediaTrackInfo? probed = null;
        if (source.IsFile)
        {
            ffmpeg ??= FfmpegPaths.Resolve();
            if (ffmpeg is not null)
            {
                probed = await MediaProbe.ProbeAsync(ffmpeg, source.LocalPath);
            }
        }

        return Select(source, isLive, probed, ArcVideo.Backend.IsReal, ArcVideo.Backend.CanPlay);
    }

    /// <summary>选路并创建会话;调用方需在 UI 线程(Arc 事件绑定创建线程的同步上下文)。</summary>
    public static async Task<IPlaybackSession> OpenAsync(Uri source, bool isLive,
        Func<VideoPlayerSession> vlcFactory, FfmpegPaths? ffmpeg = null)
    {
        return await SelectAsync(source, isLive, ffmpeg) == PlaybackEngineKind.Arc
            ? new ArcPlaybackSession()
            : vlcFactory();
    }
}
