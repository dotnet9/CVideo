using CVideo.Playback.AwMedia;
using CVideo.Playback.Engine;
using CVideo.Playback.Ffmpeg;
using CVideo.Playback.Probe;

namespace CVideo.Playback;

/// <summary>路由结论:AwMedia=系统直读内核(MF),Vlc=libvlc(MKV/HLS/多音轨/直读不可用时)。</summary>
public enum PlaybackEngineKind
{
    Vlc,
    AwMedia,
}

/// <summary>canPlayType 三态(原 TKCode.Arc 的 CanPlay 口径):Yes=可直读,Maybe=可能可播,No=不支持。</summary>
public enum VideoSupport
{
    No,
    Maybe,
    Yes,
}

/// <summary>
/// 播放内核选路,对齐参考实现的决策链:
/// ① 直播 / MF 不认的容器 → Vlc;② 本地文件 ffprobe 直连画像全绿且本机内核 CanPlay → AwMedia;
/// ③ 网络直链按扩展名探 MIME;④ ffprobe 不可用或内核未就绪一律 Vlc 兜底。
/// </summary>
public static class PlaybackRouter
{
    private static readonly HashSet<string> DirectUrlExtensions = new(StringComparer.Ordinal)
        { ".mp4", ".m4v", ".mov" };

    /// <summary>本机直读内核是否就绪(Media Foundation 系统组件,桌面恒真;预留给能力探测)。</summary>
    public static bool AwMediaAvailable => OperatingSystem.IsWindows();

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

            var mime = PlaybackMime.For(probed);
            return mime is not null && mime != PlaybackMime.Hls && canPlay(mime) != VideoSupport.No
                ? PlaybackEngineKind.AwMedia
                : PlaybackEngineKind.Vlc;
        }

        // 网络直链:按扩展名探 MIME(剥掉查询串);HLS 与 mkv(Matroska) 显式落 Vlc(M26 规格),
        // 其余不可识别或 CanPlay=No 落 Vlc。
        var urlMime = PlaybackMime.ForPath(source.ToString());
        return urlMime is not null && urlMime != PlaybackMime.Hls && urlMime != PlaybackMime.Matroska
            && canPlay(urlMime) != VideoSupport.No
            ? PlaybackEngineKind.AwMedia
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

        return Select(source, isLive, probed, AwMediaAvailable, CanPlayDirect);
    }

    /// <summary>
    /// 选路并创建会话;调用方需在 UI 侧挂 <c>&lt;Video&gt;</c> 组件(MediaController 命令先排队,挂载即起播)。
    /// AwMedia=MF 直读(默认注册表后端);Vlc=自研 libvlc 后端(共享核心)。
    /// </summary>
    public static async Task<IPlaybackSession> OpenAsync(Uri source, bool isLive, FfmpegPaths? ffmpeg = null)
    {
        // 网络源一律 libvlc 软件帧(原生 HWND 输出被 D3D 呈现覆盖,画面无法显示);
        // 本地直读失败的 Vlc 兜底同样落软件帧会话。
        return await SelectAsync(source, isLive, ffmpeg) == PlaybackEngineKind.AwMedia
            ? new MediaControllerSession()
            : Engine.VideoPlayerSession.CreateSoftwareFrameOnSharedCore();
    }

    /// <summary>MF 对 MIME 的解码能力查询(系统内核总是可播常见直读组合;预留给探测注入)。</summary>
    private static VideoSupport CanPlayDirect(string mime) => VideoSupport.Yes;

    /// <summary>进程级 libvlc 后端:会话工厂默认共享核心,悬浮预览场景由调用方换 Standalone。</summary>
    public static VlcMediaBackend VlcBackend { get; } = new();
}
