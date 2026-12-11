using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Media;
using AwAUI.Platform;
using AwAUI.Win32;
using CVideo.Playback.Engine;
using LibVLCSharp.Shared;

namespace CVideo.Playback.AwMedia;

/// <summary>
/// libvlc 的 AwAUI.Media 后端:与 Win32MediaBackend 同款「子 HWND + NativeViewHandle」模式,
/// 把现有 <see cref="VideoPlayerSession"/> 的 libvlc 能力(共享核心/HLS/多音轨/防盗链头/slave 字幕)
/// 挂进 <c>&lt;Video&gt;</c> 组件。选路归 PlaybackRouter:HLS/MKV/直播等系统内核覆盖不了的源落本后端。
/// </summary>
public sealed class VlcMediaBackend : MediaBackend
{
    /// <summary>
    /// 会话工厂:默认在共享 libvlc 核心上开一路独立 MediaPlayer(与旧 DI Func&lt;VideoPlayerSession&gt; 一致);
    /// 悬浮预览这类并发起播场景由调用方换成 CreateStandalone(libvlc 3 共享核心并发建 Media 有原生竞态)。
    /// </summary>
    public static Func<VideoPlayerSession> SessionFactory { get; set; } = VideoPlayerSession.CreateOnSharedCore;

    /// <summary>直播/不可拖动的流加大缓冲(毫秒),对齐旧网络直播的 network-caching 经验值。</summary>
    internal const int LiveNetworkCachingMs = 3000;

    private static readonly HashSet<string> LiveExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".m3u8", ".mkv", ".flv", ".ts" };

    public override string Name => "vlc";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.CustomHttpHeaders
        | MediaCapabilities.TrackSelection
        | MediaCapabilities.HardwareAcceleration;

    public override Task<MediaPlayerInstance> CreatePlayerAsync(
        MediaKind kind,
        WindowImpl? hostWindow,
        MediaCreationOptions options,
        IMediaPlayerEvents events,
        CancellationToken ct)
    {
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindows())
        {
            throw new MediaInitializationException(
                MediaErrorCode.NativeHostUnsupported,
                "The VLC media backend currently targets Windows child-HWND output.");
        }

        IntPtr parentHwnd = hostWindow is Win32Window win32 ? win32.Handle : IntPtr.Zero;
        if (kind == MediaKind.Video && parentHwnd == IntPtr.Zero)
        {
            throw new MediaInitializationException(
                MediaErrorCode.NativeHostUnsupported,
                "VLC video playback requires a Win32 window host.");
        }

        var session = SessionFactory();
        IntPtr videoHwnd = IntPtr.Zero;
        try
        {
            if (kind == MediaKind.Video)
            {
                videoHwnd = VlcChildWindow.Create(parentHwnd);
                session.Player.Hwnd = videoHwnd;
            }

            LastSession = session;
            return Task.FromResult<MediaPlayerInstance>(new VlcMediaPlayerInstance(session, videoHwnd, events));
        }
        catch
        {
            session.Dispose();
            if (videoHwnd != IntPtr.Zero) VlcChildWindow.Destroy(videoHwnd);
            throw;
        }
    }

    /// <summary>最近创建的会话(均衡器等 libvlc 专属增强的落点;多画面场景以主播放为先)。</summary>
    public VideoPlayerSession? LastSession { get; private set; }

    /// <summary>libvlc 音效预置总数。</summary>
    public int EqualizerPresetCount => (int)new Equalizer().PresetCount;

    /// <summary>预置名;越界返回 null。</summary>
    public string? EqualizerPresetName(int preset)
    {
        if (preset < 0 || preset >= EqualizerPresetCount) return null;
        return new Equalizer().PresetName((uint)preset);
    }

    /// <summary>应用音效预置(-1 = 关闭);会话未就绪时静默。</summary>
    public void ApplyEqualizerPreset(int preset)
    {
        if (LastSession is not { } session) return;
        if (preset < 0)
        {
            session.Player.UnsetEqualizer();
            return;
        }
        if (preset < EqualizerPresetCount)
        {
            session.Player.SetEqualizer(new Equalizer((uint)preset));
        }
    }

    /// <summary>URL 是否按直播对待(加大 network-caching)。</summary>
    internal static bool IsLiveLike(Uri source) =>
        !source.IsFile
        && (source.Scheme is "rtsp" or "udp" or "rtp" or "rtmp"
            || LiveExtensions.Contains(Path.GetExtension(Uri.UnescapeDataString(source.AbsolutePath))));
}

/// <summary>libvlc 播放实例:命令面透传 MediaPlayer,状态/进度经事件回调上抛(MediaController 负责线程封送)。</summary>
internal sealed class VlcMediaPlayerInstance : MediaPlayerInstance
{
    private readonly VideoPlayerSession _session;
    private readonly IMediaPlayerEvents _events;
    private readonly IntPtr _videoHwnd;
    private readonly MediaPlayer _player;
    private bool _looping;
    private bool _disposed;
    private long _lastLengthMs = -1;

    public VlcMediaPlayerInstance(VideoPlayerSession session, IntPtr videoHwnd, IMediaPlayerEvents events)
    {
        _session = session;
        _videoHwnd = videoHwnd;
        _events = events;
        _player = session.Player;

        _player.Playing += OnPlaying;
        _player.Paused += OnPaused;
        _player.Stopped += OnStopped;
        _player.EncounteredError += OnError;
        _player.EndReached += OnEndReached;
        _player.TimeChanged += OnTimeChanged;
        _player.LengthChanged += OnLengthChanged;
        _player.Buffering += OnBuffering;
    }

    public override NativeViewHandle NativeHandle =>
        _videoHwnd != IntPtr.Zero ? new NativeViewHandle(_videoHwnd, "vlc_video") : NativeViewHandle.Empty;

    public override void Open(MediaSource source)
    {
        if (_disposed || source?.Uri is not { } uri) return;
        var headers = source.Headers.Count > 0
            ? new Dictionary<string, string>(source.Headers)
            : null;
        _session.Play(uri, headers, VlcMediaBackend.IsLiveLike(uri) ? VlcMediaBackend.LiveNetworkCachingMs : null);
    }

    public override void Play()
    {
        if (!_disposed) _player.Play();
    }

    public override void Pause()
    {
        if (!_disposed) _player.Pause();
    }

    public override void Stop()
    {
        if (!_disposed) _player.Stop();
    }

    public override void Seek(TimeSpan position)
    {
        if (!_disposed) _player.Time = (long)position.TotalMilliseconds;
    }

    public override void SetVolume(double volume)
    {
        if (!_disposed) _player.Volume = (int)(Math.Clamp(volume, 0, 1) * 100);
    }

    public override void SetMuted(bool muted)
    {
        if (!_disposed) _player.Mute = muted;
    }

    public override void SetPlaybackRate(double rate)
    {
        if (!_disposed) _player.SetRate((float)rate);
    }

    public override void SetLooping(bool looping) => _looping = looping;

    public override void SelectTrack(global::AwAUI.Media.MediaTrack track)
    {
        if (_disposed || track.Kind != MediaTrackKind.Audio) return;
        if (!int.TryParse(track.Id, out int id)) return;
        _player.SetAudioTrack(id);
    }

    /// <summary>libvlc 无法截帧:返回 null,空域冻结回落到海报(弹窗时画面停留最后截图,不做帧级冻结)。</summary>
    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct) => Task.FromResult<Bitmap?>(null);

    private void PushTracks()
    {
        try
        {
            var tracks = _player.AudioTrackDescription;
            if (tracks is not { Length: > 0 }) return;
            _events.OnTracksChanged(tracks.Select(t =>
                new global::AwAUI.Media.MediaTrack(t.Id.ToString(), MediaTrackKind.Audio, t.Name)).ToArray());
        }
        catch
        {
            // 直播流等无音频输出场景,libvlc 抛异常按无轨处理。
        }
    }

    private void OnPlaying(object? sender, EventArgs e)
    {
        PushTracks();
        _events.OnStateChanged(MediaPlaybackState.Playing);
    }

    private void OnPaused(object? sender, EventArgs e) => _events.OnStateChanged(MediaPlaybackState.Paused);

    private void OnStopped(object? sender, EventArgs e) => _events.OnStateChanged(MediaPlaybackState.Stopped);

    private void OnError(object? sender, EventArgs e) =>
        _events.OnError(MediaErrorCode.DecodeError, "libvlc reported an playback error.");

    private void OnEndReached(object? sender, EventArgs e)
    {
        if (_looping)
        {
            _player.Time = 0;
            _player.Play();
            return;
        }
        _events.OnCompleted();
    }

    private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e) =>
        _events.OnPositionChanged(TimeSpan.FromMilliseconds(e.Time), TimeSpan.FromMilliseconds(_lastLengthMs >= 0 ? _lastLengthMs : _player.Length));

    private void OnLengthChanged(object? sender, MediaPlayerLengthChangedEventArgs e)
    {
        _lastLengthMs = e.Length;
        _events.OnDurationChanged(TimeSpan.FromMilliseconds(e.Length));
    }

    private void OnBuffering(object? sender, MediaPlayerBufferingEventArgs e) =>
        _events.OnBufferingChanged(e.Cache < 100f, e.Cache / 100f);

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _player.Playing -= OnPlaying;
        _player.Paused -= OnPaused;
        _player.Stopped -= OnStopped;
        _player.EncounteredError -= OnError;
        _player.EndReached -= OnEndReached;
        _player.TimeChanged -= OnTimeChanged;
        _player.LengthChanged -= OnLengthChanged;
        _player.Buffering -= OnBuffering;

        _session.Dispose();
        if (_videoHwnd != IntPtr.Zero) VlcChildWindow.Destroy(_videoHwnd);
    }
}

/// <summary>视频输出的 Win32 子窗(STATIC 类),布局由 AwAUI 的 NativeViewHostManager 同步。</summary>
internal static class VlcChildWindow
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsClipsiblings = 0x04000000;
    private const int WsClipchildren = 0x02000000;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    public static IntPtr Create(IntPtr parent) =>
        CreateWindowExW(0, "STATIC", string.Empty,
            WsChild | WsVisible | WsClipsiblings | WsClipchildren,
            0, 0, 1, 1, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

    public static void Destroy(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
    }
}
