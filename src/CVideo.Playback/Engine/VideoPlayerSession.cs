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







    // 原生 HWND 输出被自绘引擎的 D3D 呈现(flip 与 bitblt 均不挖洞)整体覆盖,画面永远不可见,







    // 因此视频画面一律走软件帧;音频仍由 libvlc 原生输出,不受影响。















    private const int FrameWidth = 720;







    private const int FrameHeight = 1280;















    private IntPtr _frameA = IntPtr.Zero;







    private IntPtr _frameB = IntPtr.Zero;







    private IntPtr _frameWrite = IntPtr.Zero;







    private IntPtr _frameDisplay = IntPtr.Zero;







    private AwAUI.Graphics.Bitmap? _frameBitmap;







    private readonly object _frameGate = new();







    private bool _softwareVideo;

    private int _negotiatedWidth;
    private int _negotiatedHeight;

    /// <summary>格式协商后的视频宽高(像素);未协商时 (0,0)。界面按此比例 letterbox。</summary>
    public (int Width, int Height) VideoSize => (_negotiatedWidth, _negotiatedHeight);







    // 委托保活:libvlc 持有的是函数指针,回调委托被 GC 回收会直接闪退。







    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoFormatCb? _formatCb;







    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoLockCb? _lockCb;







    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoUnlockCb? _unlockCb;







    private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoDisplayCb? _displayCb;















    /// <summary>当前展示帧(界面 <c>Image</c> 的位图;收到 <see cref="FrameDisplayed"/> 后调 Invalidate 重绘)。</summary>







    public AwAUI.Graphics.Bitmap? FrameBitmap => _softwareVideo ? _frameBitmap : null;















    /// <summary>libvlc 输出一帧(解码线程);位图内容已就绪,订阅方在 UI 线程触发重绘。</summary>







    public event EventHandler? FrameDisplayed;















    /// <summary>







    /// 启用软件帧输出:libvlc 解码帧回调进双缓冲 BGRA 内存(默认 720×1280 竖屏,短剧规格;







    /// 格式回调按媒体真实宽高动态协商),<see cref="FrameBitmap"/> 零所有权包装展示缓冲;







    /// 缓冲由 <see cref="Dispose"/> 释放。启用后不再走 HWND 视频宿主。







    /// </summary>







    public void EnableSoftwareVideoOutput()







    {







        if (_softwareVideo) return;







        _softwareVideo = true;







        _formatCb = FormatSetup;







        _lockCb = LockVideo;







        _unlockCb = UnlockVideo;







        _displayCb = DisplayVideo;







        RebuildFrameBuffers(FrameWidth, FrameHeight);







        // 动态格式协商:libvlc 打开媒体后按视频真实宽高回调(RV32=BGRA8888,







        // 与展示位图同格式同 stride),横竖屏自适应;Display 时零转换拷贝进展示缓冲。







        Player.SetVideoFormatCallbacks(_formatCb, FormatCleanup);







        Player.SetVideoCallbacks(_lockCb, _unlockCb, _displayCb);







    }















    /// <summary>按协商出的尺寸重建双缓冲与展示位图(横竖屏/任意分辨率自适应)。</summary>







    private unsafe void RebuildFrameBuffers(uint width, uint height)







    {







        lock (_frameGate)







        {







            FreeFrameBuffers();







            var bytes = width * 4L * height;







            _frameA = Marshal.AllocHGlobal(new IntPtr(bytes));







            _frameB = Marshal.AllocHGlobal(new IntPtr(bytes));







            new Span<byte>((void*)_frameA, checked((int)bytes)).Clear();







            new Span<byte>((void*)_frameB, checked((int)bytes)).Clear();







            _frameWrite = _frameA;







            _frameDisplay = _frameA;







            _frameBitmap = AwAUI.Graphics.Bitmap.Wrap(_frameDisplay,







                new AwAUI.PixelSize((int)width, (int)height),







                (int)(width * 4), AwAUI.Graphics.PixelFormat.Bgra8888);







        }







    }















    private unsafe uint FormatSetup(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height,







        ref uint pitches, ref uint lines)







    {







        // 按视频真实宽高重建缓冲:libvlc 将以 pitches/lines 写入,缓冲不足会堆越界。







        RebuildFrameBuffers(width, height);







        var dst = (byte*)chroma;







        dst[0] = (byte)'R';







        dst[1] = (byte)'V';







        dst[2] = (byte)'3';







        dst[3] = (byte)'2';







        dst[4] = 0;







        _negotiatedWidth = (int)width;
        _negotiatedHeight = (int)height;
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







            planePtr[0] = _frameWrite;







            return _frameWrite;







        }







    }















    private void UnlockVideo(IntPtr opaque, IntPtr picture, IntPtr planes)







    {







    }















    private long _lastNotifyMs;
    private long _lastNotifiedFrame;
    private long _diagFrames;

    private unsafe void DisplayVideo(IntPtr opaque, IntPtr picture)







    {







        lock (_frameGate)







        {







            // 写缓冲 → 展示缓冲:界面读取侧永不与解码写入同块,防撕裂。







            Buffer.MemoryCopy((void*)_frameWrite, (void*)_frameDisplay,







                FrameWidth * 4L * FrameHeight, FrameWidth * 4L * FrameHeight);







            _frameWrite = _frameWrite == _frameA ? _frameB : _frameA;







        }















        // 丢帧节流:解码可达 30-60fps,UI 跟不上时只画最新帧,避免堆积卡顿。
        var now = Environment.TickCount64;
        if (now - _lastNotifyMs < 30 && _diagFrames - _lastNotifiedFrame < 8)
        {
            return;
        }

        _lastNotifyMs = now;
        _lastNotifiedFrame = _diagFrames;
        FrameDisplayed?.Invoke(this, EventArgs.Empty);







    }















    private void FreeFrameBuffers()







    {







        if (_frameA != IntPtr.Zero)







        {







            Marshal.FreeHGlobal(_frameA);







            _frameA = IntPtr.Zero;







        }















        if (_frameB != IntPtr.Zero)







        {







            Marshal.FreeHGlobal(_frameB);







            _frameB = IntPtr.Zero;







        }















        _frameBitmap = null;







    }







}







