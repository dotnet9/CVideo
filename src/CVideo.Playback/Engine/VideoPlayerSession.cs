using System.Runtime.InteropServices;
using CVideo.Playback.Subtitles;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using AwAUI;

namespace CVideo.Playback.Engine;

/// <summary>
/// libvlc 播放会话:一个 LibVLC 核心全应用共享,每个播放窗口持有一个 MediaPlayer。
/// 视频画面走软件帧输出(见 <see cref="EnableSoftwareVideoOutput"/>):libvlc 解码帧回调进
/// 内存位图,由界面 <c>Image</c> 画进自绘表面 —— 原生 HWND 叠加在自绘引擎的 D3D 呈现窗口上
/// 会被交换链内容整体覆盖(airspace),画面无法显示,因此不再走 HWND 视频宿主。
/// 音频仍由 libvlc 原生输出。字幕走 media slave 由 libvlc 在画面内渲染,不触发 SubtitleCueChanged。
/// </summary>
public sealed class VideoPlayerSession : IDisposable, IPlaybackSession
{
    public static VideoPlayerSession? Shared { get; private set; }

    private readonly LibVLC _libVlc;
    private readonly bool _ownsCore;
    private TrackDescription[]? _audioTracks;
    private bool _disposed;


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
    /// 共享核心 + 软件帧输出:视频画面经 libvlc 回调进内存位图,由界面 <c>Image</c> 画进自绘表面。
    /// 原生 HWND 输出被自绘引擎的 D3D 呈现整体覆盖(airspace),画面无法显示,视频一律走本工厂。
    /// </summary>
    public static VideoPlayerSession CreateSoftwareFrameOnSharedCore()
    {
        var session = CreateOnSharedCore();
        session.EnableSoftwareVideoOutput();
        return session;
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

    public bool IsPlaying => !_disposed && Player.IsPlaying;

    public long TimeMs
    {
        get => _disposed ? 0 : Player.Time;
        set
        {
            if (!_disposed) Player.Time = value;
        }
    }

    public long LengthMs => _disposed ? 0 : Player.Length;

    public (int Width, int Height) NaturalSize => (0, 0);

    /// <summary>播放本地文件或网络地址;本地文件自动挂外挂字幕(slave)。</summary>
    public void Play(Uri source)
    {
        if (_disposed) return;
        var media = new Media(_libVlc, source);
        if (!source.IsFile)
        {
            // 部分 CDN(防爬)拦 libvlc 默认 UA(CMS 直链无源站头可用),统一带浏览器 UA。
            media.AddOption(":http-user-agent=Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            // HLS 分片下载在默认 300ms 缓冲下必然卡顿;加大到 3s 平滑网络抖动。
            media.AddOption(":network-caching=10000");
        }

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
        if (_disposed)
        {
            return;
        }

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
    /// 带自定义请求头播放:networkCachingMs 给直播流加大缓冲(HLS 抖动场景,建议 3000–5000)。
    /// </summary>
    public void Play(Uri source, IReadOnlyDictionary<string, string>? headers = null, int? networkCachingMs = null)
    {
        if (_disposed) return;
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
        if (_disposed)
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

    public void Pause()
    {
        if (!_disposed) Player.Pause();
    }

    /// <summary>无参 Play:恢复暂停或重播已结束媒体。</summary>
    public void Resume()
    {
        if (!_disposed) Player.Play();
    }

    public void SetRate(double rate)
    {
        if (!_disposed) Player.SetRate((float)rate);
    }

    public void SetAspect(string? ratio)
    {
        if (_disposed) return;
        try
        {
            Player.AspectRatio = ratio;
        }
        catch (Exception)
        {
            // 直播流等无视频输出场景比例不生效。
        }
    }

    public void Stop()
    {
        if (!_disposed) Player.Stop();
    }

    public IReadOnlyList<string> AudioTrackNames
    {
        get
        {
            if (_disposed) return [];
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
        if (_disposed || _audioTracks is null || index < 0 || index >= _audioTracks.Length)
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
        get => _disposed ? 1.0 : Player.Volume / 100.0;
        set
        {
            if (!_disposed) Player.Volume = (int)(Math.Clamp(value, 0, 1) * 100);
        }
    }

    public bool IsMuted
    {
        get => _disposed || Player.Mute;
        set
        {
            if (!_disposed) Player.Mute = value;
        }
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
        // 置位先行:进度定时器可能与 Dispose 竞态,之后所有成员调用安全返回。
        _disposed = true;
        Player.Dispose();
        FreeFrameBuffers();
        if (_ownsCore)
        {
            _libVlc.Dispose();
            if (Shared == this)
            {
                Shared = null;
            }
        }
    }

    // —— 软件帧输出:libvlc 解码帧回调进双缓冲 BGRA 内存,界面 <Image> 直接画位图 ——

    private const int InitialFrameWidth = 720;
    private const int InitialFrameHeight = 1280;
    // 原生 HWND 输出被自绘引擎的 D3D 呈现(flip 与 bitblt 均不挖洞)整体覆盖,画面永远不可见,
    // 因此视频画面一律走软件帧;音频仍由 libvlc 原生输出,不受影响。

    // 解码侧:三块轮换缓冲(libvlc 写第 N 块时,UI 在读第 N-1 块,第 N+1 块待命)。
    private readonly IntPtr[] _decodeBlocks = [IntPtr.Zero, IntPtr.Zero, IntPtr.Zero];
    private int _writeIdx;
    private IntPtr _frameReady = IntPtr.Zero;
    private int _readyWidth;
    private int _readyHeight;
    private long _frameBytes;
    private readonly object _frameGate = new();
    private bool _softwareVideo;
    private int _negotiatedWidth;
    private int _negotiatedHeight;

    // UI 侧:展示位图(分配/写入/替换全部只在 UI 线程;严格满足框架契约"两帧之间改写")。
    private IntPtr _uiDisplay = IntPtr.Zero;
    private int _uiWidth;
    private int _uiHeight;
    private AwAUI.Graphics.Bitmap? _uiBitmap;

    /// <summary>格式协商后的视频宽高(像素);未协商时 (0,0)。界面按此比例 letterbox。</summary>
    public (int Width, int Height) VideoSize => (_negotiatedWidth, _negotiatedHeight);

    // 委托保活:libvlc 持有的是函数指针,回调委托被 GC 回收会直接闪退。
    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoFormatCb? _formatCb;
    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoLockCb? _lockCb;
    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoUnlockCb? _unlockCb;
    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoDisplayCb? _displayCb;

    /// <summary>当前展示帧(界面 <c>Image</c> 的位图;收到 <see cref="FrameDisplayed"/> 后调 Invalidate 重绘)。</summary>
    public AwAUI.Graphics.Bitmap? FrameBitmap => _softwareVideo && !_disposed ? _uiBitmap : null;

    /// <summary>libvlc 输出一帧(解码线程);位图内容已就绪,订阅方在 UI 线程触发重绘。</summary>
    public event EventHandler? FrameDisplayed;

    /// <summary>
    /// 启用软件帧输出:libvlc 解码帧回调进双缓冲 BGRA 内存,格式回调按媒体真实宽高
    /// 动态协商(RV32=BGRA8888,横竖屏自适应),<see cref="FrameBitmap"/> 零所有权包装展示缓冲;
    /// 缓冲由 <see cref="Dispose"/> 释放。启用后不再走 HWND 视频宿主。
    /// </summary>
    public void EnableSoftwareVideoOutput()
    {
        if (_softwareVideo) return;
        _softwareVideo = true;
        RebuildFrameBuffers(InitialFrameWidth, InitialFrameHeight);
        _formatCb = FormatSetup;
        _lockCb = LockVideo;
        _unlockCb = UnlockVideo;
        _displayCb = DisplayVideo;
        // 动态格式协商:libvlc 打开媒体后按视频真实宽高回调(RV32=BGRA8888,
        // 与展示位图同格式同 stride),横竖屏自适应;Display 时零转换拷贝进展示缓冲。
        Player.SetVideoFormatCallbacks(_formatCb, FormatCleanup);
        Player.SetVideoCallbacks(_lockCb, _unlockCb, _displayCb);
    }

    /// <summary>按协商宽高重建解码三块轮换缓冲(仅解码线程触碰;展示位图由 UI 线程惰性建)。</summary>
    private unsafe void RebuildFrameBuffers(uint width, uint height)
    {
        lock (_frameGate)
        {
            for (var i = 0; i < _decodeBlocks.Length; i++)
            {
                if (_decodeBlocks[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_decodeBlocks[i]);
                }

                _decodeBlocks[i] = Marshal.AllocHGlobal(new IntPtr(width * 4L * height));
                new Span<byte>((void*)_decodeBlocks[i], checked((int)(width * 4L * height))).Clear();
            }

            _frameBytes = width * 4L * height;
            _writeIdx = 0;
            _frameReady = IntPtr.Zero;
            _negotiatedWidth = (int)width;
            _negotiatedHeight = (int)height;
        }
    }

    private unsafe uint FormatSetup(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height,
        ref uint pitches, ref uint lines)
    {
        // 输出降采样到显示尺寸量级:libvlc 按(修改后的)宽高缩放输出,
        // 解码回读/帧拷贝/纹理上传全链像素数减为源的四分之一,大幅降低软解帧路径的负载。
        // 界面按位图纵横比 letterbox,画质损失在预览场景可接受。
        width = width > 1280 ? width / 2 : width;
        height = height > 720 ? height / 2 : height;
        if (width % 2 != 0) width--;
        if (height % 2 != 0) height--;
        // 按协商尺寸重建缓冲:libvlc 将以 pitches/lines 写入,缓冲不足会堆越界。
        RebuildFrameBuffers(width, height);
        _negotiatedWidth = (int)width;
        _negotiatedHeight = (int)height;
        var dst = (byte*)chroma;
        dst[0] = (byte)'R';
        dst[1] = (byte)'V';
        dst[2] = (byte)'3';
        dst[3] = (byte)'2';
        dst[4] = 0;
        pitches = width * 4;
        lines = height;
        return 1;
    }

    private void FormatCleanup(ref IntPtr opaque)
    {
    }

    private unsafe IntPtr LockVideo(IntPtr opaque, IntPtr planes)
    {
        lock (_frameGate)
        {
            var planePtr = (IntPtr*)planes;
            planePtr[0] = _decodeBlocks[_writeIdx];
            return _decodeBlocks[_writeIdx];
        }
    }

    private void UnlockVideo(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
    }

    private unsafe void DisplayVideo(IntPtr opaque, IntPtr picture)
    {
        lock (_frameGate)
        {
            // 解码线程只做缓冲轮换:刚完成的块交给 UI,下一帧写下一块。
            _frameReady = _decodeBlocks[_writeIdx];
            _readyWidth = _negotiatedWidth;
            _readyHeight = _negotiatedHeight;
            _writeIdx = (_writeIdx + 1) % _decodeBlocks.Length;
        }

        _fpsFrames++;
        var now = Environment.TickCount64;
        if (now - _fpsWindowStart >= 1000)
        {
            try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/fps.log",
                "display " + (_fpsFrames - _fpsPrev) + " fps" + System.Environment.NewLine); } catch { }
            _fpsPrev = _fpsFrames;
            _fpsWindowStart = now;
        }

        FrameDisplayed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// UI 线程:取出最新完成帧并搬运进展示位图,返回该位图(调用方据此 NotifyChanged 重绘)。
    /// 分配/释放/写入全部发生在 UI 线程且串行于光栅化 —— 严格满足框架契约,AV 不可能;
    /// UI 慢于解码超过两帧时该帧可能撕裂,但内存始终有效。
    /// </summary>
    public unsafe AwAUI.Graphics.Bitmap? PresentPendingFrame()
    {
        if (_disposed || !_softwareVideo)
        {
            return null;
        }

        IntPtr ready;
        int w;
        int h;
        lock (_frameGate)
        {
            ready = _frameReady;
            _frameReady = IntPtr.Zero;
            w = _readyWidth;
            h = _readyHeight;
        }

        if (ready == IntPtr.Zero || w <= 0 || h <= 0)
        {
            return _uiBitmap;
        }

        var bytes = w * 4L * h;
        if (_uiWidth != w || _uiHeight != h)
        {
            if (_uiDisplay != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_uiDisplay);
            }

            _uiDisplay = Marshal.AllocHGlobal(new IntPtr(bytes));
            _uiWidth = w;
            _uiHeight = h;
            _uiBitmap = AwAUI.Graphics.Bitmap.Wrap(_uiDisplay,
                new PixelSize(w, h), w * 4, AwAUI.Graphics.PixelFormat.Bgra8888);
        }

        unsafe
        {
            Buffer.MemoryCopy((void*)ready, (void*)_uiDisplay, bytes, bytes);
        }

        return _uiBitmap;
    }

    /// <summary>
    /// UI 线程:把最新待显帧拷进展示位图(与解码线程的缓冲交换互斥)。
    /// 随后由调用方 Images.NotifyChanged 递增版本并重绘;两者同在 UI 线程即满足框架契约。
    /// UI 落后解码超过一帧时本帧像素可能撕裂,但内存始终有效(AV 不可能)。
    /// </summary>


    private long _fpsFrames;
    private long _fpsPrev;
    private long _fpsWindowStart;

    private void FreeFrameBuffers()
    {
        _frameReady = IntPtr.Zero;
        for (var i = 0; i < _decodeBlocks.Length; i++)
        {
            if (_decodeBlocks[i] != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_decodeBlocks[i]);
                _decodeBlocks[i] = IntPtr.Zero;
            }
        }

        // _uiDisplay 属 UI 线程资产:Dispose 可能来自任意线程,交由进程退出回收
        // (单会话体量 ~ 数 MB,泄漏有界)。
    }
}
