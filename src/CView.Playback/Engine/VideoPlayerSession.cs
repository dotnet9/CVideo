using CVideo.Playback.Subtitles;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;

namespace CVideo.Playback.Engine;

/// <summary>
/// libvlc 播放会话:一个 LibVLC 核心全应用共享,每个播放窗口持有一个 MediaPlayer。
/// 界面只负责把 MediaPlayer 绑到视频宿主,真正的解码由 libvlc 完成——
/// MKV/HLS/多音轨等系统内核覆盖不了的源由路由层落到本会话。
/// 字幕走 media slave 由 libvlc 在画面内渲染,不触发 SubtitleCueChanged。
/// </summary>
public sealed class VideoPlayerSession : IDisposable, IPlaybackSession
{
    public static VideoPlayerSession? Shared { get; private set; }

    private readonly LibVLC _libVlc;
    private readonly bool _ownsCore;
    private TrackDescription[]? _audioTracks;

    private VideoPlayerSession(LibVLC libVlc, bool ownsCore)
    {
        _libVlc = libVlc;
        _ownsCore = ownsCore;
        Player = new MediaPlayer(_libVlc) { EnableHardwareDecoding = true };
        Player.EndReached += (_, _) => Ended?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>进程级单例;libvlc 核心只应初始化一次。</summary>
    public static VideoPlayerSession CreateShared()
    {
        if (Shared is not null)
        {
            return Shared;
        }

        LibVLCSharp.Shared.Core.Initialize();
        Shared = new VideoPlayerSession(new LibVLC("--no-video-title-show"), ownsCore: true);
        return Shared;
    }

    /// <summary>
    /// 多画面:在共享 libvlc 核心上再开一路独立 MediaPlayer;
    /// 核心生命周期仍归 Shared,子路 Dispose 只销毁自己的播放器。
    /// </summary>
    public static VideoPlayerSession CreateOnSharedCore()
    {
        CreateShared();
        return new VideoPlayerSession(Shared!._libVlc, ownsCore: false);
    }

    /// <summary>
    /// 独立核心会话:自带一个新 LibVLC 实例。悬浮预览这类与主播放并发起播的场景
    /// 必须用它 —— 共享核心上并发创建 Media 会命中 libvlc 3 的内部竞态(原生崩溃)。
    /// </summary>
    public static VideoPlayerSession CreateStandalone() =>
        new(new LibVLC("--no-video-title-show"), ownsCore: true);

    /// <summary>绑定到界面视频宿主后使用(LibVLCSharp VideoView)。</summary>
    public MediaPlayer Player { get; }

    public string EngineName => "vlc";

    public bool IsPlaying => Player.IsPlaying;

    public long TimeMs
    {
        get => Player.Time;
        set => Player.Time = value;
    }

    public long LengthMs => Player.Length;

    public (int Width, int Height) NaturalSize => (0, 0);

    /// <summary>播放本地文件或网络地址;本地文件自动挂外挂字幕(slave)。</summary>
    public void Play(Uri source)
    {
        var media = new Media(_libVlc, source);
        if (source.IsFile)
        {
            foreach (var path in SubtitleLoader.FindSidecarFiles(source.LocalPath))
            {
                media.AddSlave(MediaSlaveType.Subtitle, 0, new Uri(path).ToString());
            }
        }

        Player.Play(media);
    }

    /// <summary>
    /// 带自定义请求头播放:网页影视源的 m3u8 常带 Referer/UA 防盗链,
    /// 经 libvlc 的 http-user-agent / http-referrer 媒体选项下发;其余头映射成带前缀选项。
    /// </summary>
    public void Play(Uri source, IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            Play(source);
            return;
        }

        var media = new Media(_libVlc, source);
        foreach (var (key, value) in headers)
        {
            media.AddOption(key.ToLowerInvariant() switch
            {
                "user-agent" => $":http-user-agent={value}",
                "referer" => $":http-referrer={value}",
                _ => $":http-{key.ToLowerInvariant()}={value}",
            });
        }

        Player.Play(media);
    }

    /// <summary>
    /// 带自定义请求头播放:网页影视源的 m3u8 常带 Referer/UA 防盗链,
    /// 经 libvlc 的 http-user-agent / http-referrer 媒体选项下发;其余头映射成带前缀选项。
    /// networkCachingMs 给直播流加大缓冲(HLS 抖动场景,建议 3000–5000)。
    /// </summary>
    public void Play(Uri source, IReadOnlyDictionary<string, string>? headers = null, int? networkCachingMs = null)
    {
        var media = new Media(_libVlc, source);
        if (networkCachingMs is { } caching)
        {
            media.AddOption($":network-caching={caching}");
            media.AddOption($":live-caching={caching}");
        }

        foreach (var (key, value) in headers ?? new Dictionary<string, string>())
        {
            media.AddOption(key.ToLowerInvariant() switch
            {
                "user-agent" => $":http-user-agent={value}",
                "referer" => $":http-referrer={value}",
                _ => $":http-{key.ToLowerInvariant()}={value}",
            });
        }

        Player.Play(media);
    }

    /// <summary>播放并显式挂载字幕 slave(多画面等不走路由的场景用)。</summary>
    public void Play(Uri source, IReadOnlyList<Uri>? subtitleSlaves)
    {
        if (subtitleSlaves is null)
        {
            Play(source);
            return;
        }

        var media = new Media(_libVlc, source);
        foreach (var slave in subtitleSlaves)
        {
            media.AddSlave(MediaSlaveType.Subtitle, 0, slave.ToString());
        }

        Player.Play(media);
    }

    public void Pause() => Player.Pause();

    /// <summary>无参 Play:恢复暂停或重播已结束媒体。</summary>
    public void Resume() => Player.Play();

    public void SetRate(double rate) => Player.SetRate((float)rate);

    public void SetAspect(string? ratio)
    {
        try
        {
            Player.AspectRatio = ratio;
        }
        catch (Exception)
        {
            // 直播流等无视频输出场景比例不生效。
        }
    }

    public void Stop() => Player.Stop();

    public IReadOnlyList<string> AudioTrackNames
    {
        get
        {
            try
            {
                _audioTracks = Player.AudioTrackDescription;
                return _audioTracks?.Select(t => t.Name).ToArray() ?? [];
            }
            catch (Exception)
            {
                // 直播流等无音频输出场景,libvlc 抛异常按无轨处理。
                return [];
            }
        }
    }

    public string? SelectAudioTrack(int index)
    {
        if (_audioTracks is null || index < 0 || index >= _audioTracks.Length)
        {
            return null;
        }

        return Player.SetAudioTrack(_audioTracks[index].Id) ? _audioTracks[index].Name : null;
    }

    // vlc 的外挂字幕走 slave 在画面内渲染,没有可切换的轨道概念(全部同时挂载)。
    public IReadOnlyList<string> SubtitleTrackNames => [];

    public string? SelectSubtitleTrack(int index) => null;

    public double Volume
    {
        get => Player.Volume / 100.0;
        set => Player.Volume = (int)(Math.Clamp(value, 0, 1) * 100);
    }

    public bool IsMuted
    {
        get => Player.Mute;
        set => Player.Mute = value;
    }

    public event EventHandler? Ended;

    // vlc 会话不上报失败事件(libvlc 自身的错误以状态呈现,回退只针对 Arc 早失败),显式空实现。
    public event EventHandler<string>? Failed
    {
        add { }
        remove { }
    }

    public event EventHandler<string?>? SubtitleCueChanged
    {
        add { }
        remove { }
    }

    public void Dispose()
    {
        Player.Dispose();
        if (_ownsCore)
        {
            _libVlc.Dispose();
            if (Shared == this)
            {
                Shared = null;
            }
        }
    }
}
