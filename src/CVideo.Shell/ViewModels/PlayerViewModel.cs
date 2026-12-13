using CVideo.Playback;



using CVideo.Playback.Engine;







using CVideo.Playback.AwMedia;

using AwAUI;







using CommunityToolkit.Mvvm.ComponentModel;







using System.Collections.ObjectModel;







using CommunityToolkit.Mvvm.Input;







using Lang = CVideo.Shell.Localization.Language;







using Tr = CVideo.Shell.Localization.Tr;















namespace CVideo.Shell.ViewModels;















/// <summary>







/// 播放窗口状态:进度条拖跳、±10 秒步进、倍速循环、音轨切换与画面比例;







/// 进度由窗口的节拍器回填,拖动中的滑条不被节拍器覆盖。







/// 会话由 PlaybackRouter 按片源选型(Arc 系统直读 / libvlc),本类只面向 IPlaybackSession 门面。







/// </summary>







public partial class PlayerViewModel : ObservableObject







{







    private static readonly float[] Rates = [1f, 1.25f, 1.5f, 2f, 0.5f];















    // 画面比例档位:稳定键模式 —— "fit" 是逻辑键(显示名走资源),数字比例原样即显示名。







    private const string AspectFitKey = "fit";







    private static readonly (string? Ratio, string Key)[] Aspects =







        [(null, AspectFitKey), ("16:9", "16:9"), ("4:3", "4:3"), ("2.35:1", "2.35:1"), ("1:1", "1:1")];















    private static string AspectName(int index)







    {







        var (ratio, key) = Aspects[index];







        return key == AspectFitKey ? Tr.R(Lang.Player.AspectFit) : key;







    }















    private IPlaybackSession _session;







    private int _rateIndex;







    private int _aspectIndex;







    private int _audioTrackIndex = -1;















    public PlayerViewModel(IPlaybackSession session, string title, Uri source,







        long resumeMs = 0, Action<long, long>? persist = null, bool isLive = false,







        IReadOnlyDictionary<string, string>? headers = null,







        bool introAutoSkip = true,







        bool autoNext = true)







    {







        _session = session;







        Title = title;







        Source = source;







        ResumeMs = resumeMs;







        Persist = persist;







        IsLive = isLive;







        Headers = headers;







        IntroAutoSkip = introAutoSkip;







        AutoNext = autoNext;







        ShowEq = _session is MediaControllerSession { SupportsEqualizer: true } && !IsLive;







        _resumePendingMs = resumeMs;















        // 直播线路失败换线(M45):转到 UI 线程,窗口自关后由 Shell 用剩余线路重开;只换一次。







        _session.Failed += (_, _) =>







        {







            if (_lineReopen is null || _lineSwitched)







            {







                return;







            }















            _lineSwitched = true;







            AwUi.Post(async () =>







            {







                LineFailed?.Invoke(this, EventArgs.Empty);







                await Task.Delay(200);







                await _lineReopen();







            });







        };







    }















    /// <summary>静态工厂:按片源路由内核。直播/带请求头/forceVlc 固定 libvlc,其余走 PlaybackRouter。</summary>







    public static async Task<PlayerViewModel> CreateAsync(string title,







        Uri source, long resumeMs = 0, Action<long, long>? persist = null, bool isLive = false,







        bool forceVlc = false, IReadOnlyDictionary<string, string>? headers = null,







        bool introAutoSkip = true, bool autoNext = true)







    {







        // 网络源一律 libvlc 软件帧(原生 HWND 输出被 D3D 呈现覆盖,画面无法显示);







        // 本地文件仍走 PlaybackRouter(MF 直读优先,Vlc 兜底为软件帧会话)。







        var needsVlc = forceVlc || isLive || headers is { Count: > 0 } || !source.IsFile;







        var session = needsVlc







            ? VideoPlayerSession.CreateSoftwareFrameOnSharedCore()







            : await PlaybackRouter.OpenAsync(source, isLive);







        var vm = new PlayerViewModel(session, title, source, resumeMs, persist, isLive, headers,







            introAutoSkip, autoNext);



        vm.HookSoftwareFrame(session);



        return vm;







    }















    public IPlaybackSession Session => _session;







    /// <summary>软件帧会话的当前帧(libvlc 解码进内存位图);非软件帧会话为 null。</summary>




    public AwAUI.Graphics.Bitmap? SoftwareFrame => (Session as VideoPlayerSession)?.FrameBitmap;

    /// <summary>软件帧的界面来源(<c>&lt;Image&gt;</c> 元素直接画位图);非软件帧会话为 null。</summary>
    /// <summary>格式协商后的视频宽高(像素);未协商时 (0,0),界面按此比例 letterbox。</summary>
    public (int Width, int Height) VideoSize => (Session as VideoPlayerSession)?.VideoSize ?? (0, 0);

    public AwAUI.UI.ImageSource? FrameSource =>
        SoftwareFrame is { } frame ? AwAUI.UI.ImageSource.FromBitmap(frame) : null;

    /// <summary>当前会话是否为软件帧视频(界面挂 <c>&lt;Image&gt;</c> 而非 <c>&lt;Video&gt;</c> 原生宿主)。</summary>
    public bool ShowSoftwareFrame => Session is VideoPlayerSession;







    private void HookSoftwareFrame(IPlaybackSession session)



    {



        if (session is not VideoPlayerSession vlc) return;






    }







    private void UnhookSoftwareFrame(IPlaybackSession session)



    {



        if (session is not VideoPlayerSession vlc) return;






    }











    /// <summary>直读会话起播早期失败(进度&lt;2 秒)时换 libvlc 重开;直播不回退。</summary>







    public bool CanFallbackToVlc => !IsLive && Source.IsFile;















    /// <summary>换 libvlc 会话重开(直读早失败回退);窗口订阅 SessionReplaced 重绑宿主。</summary>







    public void ReplaceSessionWithVlc()







    {







        var old = _session;







        // 保留已播进度:新会话起播后由 RefreshFromPlayer 的续播逻辑跳回。







        _resumePendingMs = Math.Max(_resumePendingMs, old.TimeMs);







        old.Stop();







        old.Dispose();







        UnhookSoftwareFrame(old);



        _session = VideoPlayerSession.CreateSoftwareFrameOnSharedCore();



        HookSoftwareFrame(_session);







        // 音量/静音状态跨会话保留。







        _session.Volume = Volume;







        _session.IsMuted = IsMuted;







        _openWatch.Restart();







        SessionReplaced?.Invoke(this, EventArgs.Empty);







    }















    /// <summary>会话被替换(回退)事件;窗口重绑视频宿主并恢复播放位置。</summary>







    public event EventHandler? SessionReplaced;















    /// <summary>播放目标;窗口绑定视频宿主后再启动播放。</summary>







    public Uri Source { get; }















    /// <summary>续播起点毫秒;0 表示从头播。</summary>







    public long ResumeMs { get; }















    /// <summary>进度落盘回调(位置,时长);窗口节拍器周期调用。</summary>







    public Action<long, long>? Persist { get; }















    /// <summary>直播源(HLS):支持时移——暂停缓冲、回退已缓冲段、回到直播边缘。</summary>







    [ObservableProperty]







    public partial bool IsLive { get; set; }















    /// <summary>时移状态行:贴边显示「● 直播」,落后显示「时移 −mm:ss」。</summary>







    [ObservableProperty]







    public partial string LiveLabel { get; set; } = string.Empty;















    [ObservableProperty]







    public partial string Title { get; set; }















    [ObservableProperty]







    public partial string PositionLabel { get; set; } = "00:00 / 00:00";















    /// <summary>当前进度单独标签(QQ 音乐式播放条两端时间;与 PositionLabel 同步回写)。</summary>







    [ObservableProperty]







    public partial string PositionCurrentLabel { get; set; } = "00:00";















    /// <summary>总时长单独标签(直播/未知时长保持 --:-- 由 Format 兜底)。</summary>







    [ObservableProperty]







    public partial string DurationLabel { get; set; } = "00:00";















    partial void OnPositionLabelChanged(string value)







    {







        // 三处回写点(节拍器/步进/拖跳)统一拆分;「cur / total」形态是既有契约,解析即得。







        var parts = value.Split(" / ", 2);







        PositionCurrentLabel = parts[0];







        if (parts.Length > 1)







        {







            DurationLabel = parts[1];







        }







    }















    [ObservableProperty]







    public partial bool IsPlaying { get; set; }















    /// <summary>进度条位置 0~1000(滑条档位);拖动中不被节拍器回写。</summary>







    [ObservableProperty]







    public partial double SeekValue { get; set; }















    [ObservableProperty]







    public partial bool IsSeeking { get; set; }















    [ObservableProperty]







    public partial string SpeedLabel { get; set; } = "1.0x";















    [ObservableProperty]







    public partial string AspectLabel { get; set; } = Tr.F(Lang.Player.AspectFormat, Tr.R(Lang.Player.AspectFit));















    [ObservableProperty]







    public partial string AudioTrackLabel { get; set; } = Tr.R(Lang.Player.AudioDefault);















    /// <summary>当前字幕 cue 文本;仅 Arc 等界面外渲染字幕的引擎会更新(vlc slave 内渲染)。</summary>







    [ObservableProperty]







    public partial string SubtitleText { get; set; } = string.Empty;















    public bool HasSubtitle => SubtitleText.Length > 0;















    partial void OnSubtitleTextChanged(string value) => OnPropertyChanged(nameof(HasSubtitle));















    /// <summary>音量 0~1;窗口滑杆/静音按钮双向。</summary>







    [ObservableProperty]







    public partial double Volume { get; set; } = 1.0;















    partial void OnVolumeChanged(double value) => _session.Volume = value;















    [ObservableProperty]







    public partial bool IsMuted { get; set; }















    partial void OnIsMutedChanged(bool value)







    {







        _session.IsMuted = value;







        MuteLabel = value ? "🔇" : "🔊";







    }















    /// <summary>静音按钮文案。</summary>







    [ObservableProperty]







    public partial string MuteLabel { get; set; } = "🔊";















    [ObservableProperty]







    public partial string SubtitleLabel { get; set; } = Tr.R(Lang.Player.Subtitle);















    /// <summary>可选外挂字幕轨(Arc 界面渲染);vlc slave 内渲染无轨概念,列表为空。</summary>







    public IReadOnlyList<string> SubtitleTrackNames => _session.SubtitleTrackNames;















    /// <summary>字幕循环:关闭 → 逐轨;vlc 会话无外挂轨时提示「内渲染」。</summary>







    [RelayCommand]







    private void CycleSubtitleTrack()







    {







        var names = _session.SubtitleTrackNames;







        if (names.Count == 0)







        {







            SubtitleLabel = Tr.R(Lang.Player.SubtitleInternal);







            return;







        }















        _subtitleIndex = _subtitleIndex + 1 > names.Count - 1 ? -1 : _subtitleIndex + 1;







        var name = _session.SelectSubtitleTrack(_subtitleIndex);







        SubtitleLabel = name is null ? Tr.R(Lang.Player.SubtitleOff) : Tr.F(Lang.Player.SubtitleFormat, name);







    }















    private int _subtitleIndex = -1;















    /// <summary>请求切换画中画(置顶小窗);窗口负责实际形态切换。</summary>







    public event EventHandler? RequestPipToggle;















    [RelayCommand]







    private void TogglePip() => RequestPipToggle?.Invoke(this, EventArgs.Empty);















    /// <summary>画中画状态;按钮文案由窗口翻转。</summary>







    [ObservableProperty]







    public partial bool IsPip { get; set; }

    /// <summary>独立窗右栏(选集/清晰度)开合;收起后视频舞台占满全宽,腾讯式。</summary>
    [ObservableProperty]
    public partial bool IsSidePanelOpen { get; set; } = true;















    /// <summary>静音切换。</summary>







    [RelayCommand]







    private void ToggleMute() => IsMuted = !IsMuted;















    public event EventHandler? RequestClose;















    /// <summary>防盗链请求头(网页影视源的 m3u8 常带 Referer/UA);libvlc 会话经媒体选项下发。</summary>







    public IReadOnlyDictionary<string, string>? Headers { get; }















    public void Open(Uri source)







    {







        if (Headers is { Count: > 0 } && _session is MediaControllerSession media)







        {







            media.PlayWithHeaders(source, Headers);







            return;







        }















        _session.Play(source);







    }















    [RelayCommand]







    private void Toggle()







    {







        if (_session.IsPlaying)







        {







            _session.Pause();







        }







        else







        {







            _session.Resume();







        }







    }















    [RelayCommand]







    public void Stop()







    {







        _introCts?.Cancel();







        _session.Stop();







        PositionLabel = "00:00 / 00:00";







        SeekValue = 0;







    }















    [RelayCommand]







    private void Close() => RequestClose?.Invoke(this, EventArgs.Empty);















    /// <summary>±N 秒步进(键盘 ←→ 与按钮共用)。</summary>







    [RelayCommand]







    private void SeekBy(int seconds)







    {







        var length = _session.LengthMs;







        if (length <= 0)







        {







            return;







        }















        var target = Math.Clamp(_session.TimeMs + seconds * 1000L, 0, length);







        _session.TimeMs = target;







        SeekValue = target * 1000.0 / length;







        PositionLabel = $"{Format(target)} / {Format(length)}";







    }















    /// <summary>拖动开始:节拍器停写滑条。</summary>







    [RelayCommand]







    private void BeginSeek() => IsSeeking = true;















    /// <summary>拖动结束:按档位落点跳转。</summary>







    [RelayCommand]







    private void EndSeek()







    {







        IsSeeking = false;







        CommitSeek();







    }















    /// <summary>键盘 ±N 秒(原型 ←/→;走与拖动同一道闸门:进 seeking 档、按当前时长落点提交并收档)。</summary>







    public void NudgeSeek(int seconds)







    {







        var length = _session.LengthMs;







        if (length <= 0)







        {







            return;







        }















        BeginSeek();







        SeekValue = Math.Clamp(_session.TimeMs + seconds * 1000L, 0, length) * 1000.0 / length;







        EndSeek();







    }















    /// <summary>进度条聚焦时的键盘(原型 role=slider):←/→ ±5s、PageUp/Down ±15s、Home=0、End=总时长;







    /// key 为 AwAUI KeyEvent.Key 的 W3C 键名;处理了返回 true(调用方把事件标已处理,免得全局快捷键再跳一次)。</summary>







    public bool HandleSeekKey(string key)







    {







        switch (key)







        {







            case "ArrowLeft":







                NudgeSeek(-5);







                return true;







            case "ArrowRight":







                NudgeSeek(+5);







                return true;







            case "PageUp":







                NudgeSeek(+15);







                return true;







            case "PageDown":







                NudgeSeek(-15);







                return true;







            case "Home":







                NudgeSeek(int.MinValue); // 大负数:钳到 0







                return true;







            case "End":







                NudgeSeek(int.MaxValue); // 大正数:钳到总时长







                return true;







            default:







                return false;







        }







    }















    /// <summary>把 SeekValue 的档位落点写进会话并刷新时长文案(拖动结束与键盘共用)。</summary>







    private void CommitSeek()







    {







        var length = _session.LengthMs;







        if (length <= 0)







        {







            return;







        }















        var target = (long)(SeekValue / 1000.0 * length);







        _session.TimeMs = target;







        PositionLabel = $"{Format(target)} / {Format(length)}";







    }















    /// <summary>倍速循环 1.0 → 1.25 → 1.5 → 2.0 → 0.5 → 1.0。</summary>







    [RelayCommand]







    private void CycleSpeed()







    {







        _rateIndex = (_rateIndex + 1) % Rates.Length;







        var rate = Rates[_rateIndex];







        _session.SetRate(rate);







        SpeedLabel = $"{rate:0.##}x";







    }















    /// <summary>画面比例循环:适应 → 16:9 → 4:3 → 2.35:1 → 1:1(数字比例 = 变形撑满)。</summary>







    [RelayCommand]







    private void CycleAspect()







    {







        _aspectIndex = (_aspectIndex + 1) % Aspects.Length;







        var (ratio, _) = Aspects[_aspectIndex];







        _session.SetAspect(ratio);







        AspectLabel = Tr.F(Lang.Player.AspectFormat, AspectName(_aspectIndex));







    }















    /// <summary>音轨循环:默认 → 逐轨;单轨或引擎不支持(如 Arc)时保持默认。</summary>







    [RelayCommand]







    private void CycleAudioTrack()







    {







        var names = _session.AudioTrackNames;







        if (names.Count <= 1)







        {







            _audioTrackIndex = -1;







            AudioTrackLabel = Tr.R(Lang.Player.AudioDefault);







            return;







        }















        _audioTrackIndex = (_audioTrackIndex + 1) % names.Count;







        var name = _session.SelectAudioTrack(_audioTrackIndex);







        AudioTrackLabel = name is null ? Tr.R(Lang.Player.AudioDefault) : Tr.F(Lang.Player.AudioFormat, name);







    }















    /// <summary>由宿主节拍器周期调用,回填进度与播放态(含续播时机/自动连播/歌词推进)。</summary>







    public void RefreshFromPlayer()







    {







        IsPlaying = _session.IsPlaying;







        var time = _session.TimeMs;







        var length = _session.LengthMs;







        PositionLabel = $"{Format(time)} / {Format(length)}";







        if (!IsSeeking && length > 0)







        {







            SeekValue = Math.Clamp(time * 1000.0 / length, 0, 1000);







        }















        // 续播:时长就绪(可 Seek)后跳一次,过早 Seek 会被解码器吞掉。







        if (_resumePendingMs > 0 && length > 0)







        {







            _session.TimeMs = _resumePendingMs;







            _resumePendingMs = 0;







        }















        if (IsLive)







        {







            // HLS 直播:窗口在涨,贴边算直播,落后算时移。







            LiveLabel = length <= 0 || length - time < 15_000







                ? Tr.R(Lang.Player.LiveBadge)







                : Tr.F(Lang.Player.TimeshiftFormat, Format(length - time));







        }















        WatchdogOpeningStall();







        TickIntroSkip(time, length);







    }















    private long _resumePendingMs;















    // —— 直读内核卡死看门狗:Opening 停留超 6 秒且零进度(MFPlay 异步事件送达失败这类内核侧







    //    故障不会走 Failed 事件),本地文件自动换 libvlc 重开,不给用户留一个永远转圈的窗口。 ——















    private readonly System.Diagnostics.Stopwatch _openWatch = System.Diagnostics.Stopwatch.StartNew();







    private bool _openingStallHandled;















    private void WatchdogOpeningStall()







    {







        if (_openingStallHandled







            || _session is not MediaControllerSession { ExplicitBackend: null, IsOpening: true }







            || _session.TimeMs != 0







            || !CanFallbackToVlc







            || _openWatch.ElapsedMilliseconds < 6_000)







        {







            return;







        }















        _openingStallHandled = true;







        System.Diagnostics.Trace.WriteLine($"[CVideo] 直读内核 Opening 卡死({_session.EngineName}),自动换 libvlc 重开。");







        ReplaceSessionWithVlc();







    }















    // —— 片头跳过(M42):本地文件后台 ffmpeg silencedetect 探测,自动/手动跳到片头结束 ——















    private double _introEnd;







    private bool _introAnalysisStarted;







    private bool _introAutoSkipped;







    private CancellationTokenSource? _introCts;















    /// <summary>自动跳过片头(设置可关;仅控制自动,手动按钮恒可用)。</summary>







    public bool IntroAutoSkip { get; set; } = true;















    /// <summary>「跳过片头」按钮可见性:探测到片头且当前位置仍在片头内。</summary>







    [ObservableProperty]







    public partial bool ShowSkipIntro { get; private set; }















    private void TickIntroSkip(long timeMs, long lengthMs)







    {







        if (!_introAnalysisStarted && Source.IsFile && !IsLive && lengthMs > 60_000







            && CVideo.Playback.Ffmpeg.FfmpegPaths.Resolve() is { } paths)







        {







            _introAnalysisStarted = true;







            _introCts = new CancellationTokenSource();







            var cts = _introCts;







            var mediaPath = Source.LocalPath;







            _ = Task.Run(async () =>







            {







                try







                {







                    var result = await CVideo.Playback.Ffmpeg.IntroSkipper.AnalyzeAsync(







                        paths, mediaPath, lengthMs / 1000.0, cts.Token);







                    if (result?.IntroEnd is { } end)







                    {







                        _introEnd = end;







                    }







                }







                catch (OperationCanceledException)







                {







                }







                catch (Exception)







                {







                    // 探测失败静默:跳过是增强,不挡播放。







                }







            }, cts.Token);







        }















        var timeSec = timeMs / 1000.0;







        ShowSkipIntro = _introEnd > 0 && !_introAutoSkipped && timeSec < _introEnd - 0.5;







        if (IntroAutoSkip && !_introAutoSkipped && _introEnd > 0 && IsPlaying







            && timeMs < (long)(_introEnd * 1000) - 250)







        {







            _introAutoSkipped = true;







            _session.TimeMs = (long)(_introEnd * 1000);







        }















        AutoPickSubtitle();







        TickAutoNext(timeMs, lengthMs);







        TickLyrics(timeMs);







    }















    // —— 字幕中文偏好自动选轨(M43):起播后轨名就绪即按 简>繁>中>英 自动选中一次 ——















    private bool _subtitleAutoSelected;















    private void AutoPickSubtitle()







    {







        if (_subtitleAutoSelected)







        {







            return;







        }















        var names = _session.SubtitleTrackNames;







        if (names.Count == 0)







        {







            return; // 轨名可能尚未就绪,等下一个节拍。







        }















        _subtitleAutoSelected = true;







        if (CVideo.Playback.Subtitles.SubtitlePreference.Pick(names) is { } index)







        {







            _subtitleIndex = index;







            var name = _session.SelectSubtitleTrack(index);







            SubtitleLabel = name is null ? Tr.R(Lang.Player.SubtitleOff) : Tr.F(Lang.Player.SubtitleFormat, name);







        }







    }















    /// <summary>手动跳过片头(自动跳过关闭时同样可用)。</summary>







    [RelayCommand]







    private void SkipIntro()







    {







        if (_introEnd > 0)







        {







            _introAutoSkipped = true;







            _session.TimeMs = (long)(_introEnd * 1000);







        }







    }















    // —— 均衡器(M52):仅 libvlc 会话支持(MF 内核无 EQ);预置循环,关闭回环 ——















    /// <summary>均衡器按钮可见性:当前会话是 libvlc 才有 EQ 能力。</summary>







    [ObservableProperty]







    public partial bool ShowEq { get; private set; }















    /// <summary>均衡器按钮文案(预置名/关闭)。</summary>







    [ObservableProperty]







    public partial string EqLabel { get; private set; } = Tr.R(Lang.Player.EqOff);















    private int _eqPreset = -1; // -1 = 关闭















    /// <summary>音效预置变更(M104):宿主(播放中心)订阅持久化,换歌恢复。</summary>







    public event EventHandler<int>? EqualizerChanged;















    /// <summary>循环音效预置:关闭 → 预置 0..N-1 → 关闭。</summary>







    [RelayCommand]







    private void CycleEq() => ApplyEqualizer(_eqPreset + 1 >= PresetCount() ? -1 : _eqPreset + 1);















    /// <summary>应用音效预置(M104 抽出):越界钳回关闭;供换歌恢复与循环切换共用。</summary>







    public void ApplyEqualizer(int preset)







    {







        if (_session is not MediaControllerSession media)







        {







            return;







        }















        _eqPreset = preset >= PresetCount() ? -1 : preset;







        media.ApplyEqualizerPreset(_eqPreset);







        EqLabel = _eqPreset < 0







            ? Tr.R(Lang.Player.EqOff)







            : Tr.F(Lang.Player.EqFormat, media.EqualizerPresetName(_eqPreset) ?? string.Empty);















        EqualizerChanged?.Invoke(this, _eqPreset);







    }















    private int PresetCount() =>







        _session is MediaControllerSession media ? media.EqualizerPresetCountSafe() : 0;















    // —— 下一集(M44):挂上后片尾出现「下一集」按钮,设置开着时播完自动连播 ——















    private Func<Task>? _playNext;







    private string? _nextTitle;







    private bool _autoNextTriggered;















    /// <summary>自动连播(设置 AutoNextEpisode,默认开)。</summary>







    public bool AutoNext { get; set; } = true;















    /// <summary>「下一集」按钮可见性:挂了下一集且播到最后一分钟。</summary>







    [ObservableProperty]







    public partial bool ShowNextEpisode { get; private set; }















    /// <summary>下一集按钮标题(分集名)。</summary>







    [ObservableProperty]







    public partial string NextEpisodeTitle { get; private set; } = string.Empty;















    /// <summary>挂下一集:标题 + 打开回调(回调里关当前窗、起新播放器)。</summary>







    public void AttachNext(string nextTitle, Func<Task> playNext)







    {







        _nextTitle = nextTitle;







        _playNext = playNext;







        NextEpisodeTitle = nextTitle;







    }















    // —— 独立播放窗右栏:作品副标 + 选集列表(模块建会话时挂进来) ——

    /// <summary>右栏作品副标(片名下的信息行;空则不显示)。</summary>
    [ObservableProperty]
    public partial string WorkSubtitle { get; private set; } = string.Empty;

    /// <summary>右栏选集条目:标题 + 点按回调(回调里起新会话进同一个独立窗);Duration 可空(右栏行尾时长)。</summary>
    public sealed record PlayerEpisodeEntry(string Title, Func<Task> Play, string? Duration = null);

    /// <summary>选集列表;空 = 右栏不显选集区。</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlayerEpisodeEntry> Episodes { get; } = new();

    /// <summary>当前集标题(右栏高亮;null = 无高亮)。</summary>
    [ObservableProperty]
    public partial string? ActiveEpisodeTitle { get; private set; }

    /// <summary>清晰度条目:腾讯式标签(1080P 蓝光…) + 切换回调(重缓存后续播)。</summary>
    public sealed record PlayerQualityEntry(string Label, Func<Task> Switch);

    /// <summary>清晰度档位;空 = 控制条不显清晰度(直连流无档位)。</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlayerQualityEntry> Qualities { get; } = new();

    /// <summary>当前清晰度标签(控制条文本 + 弹层高亮;null = 无)。</summary>
    [ObservableProperty]
    public partial string? ActiveQuality { get; private set; }

    /// <summary>画质弹层开关(点控制条清晰度文本弹出)。</summary>
    [ObservableProperty]
    public partial bool ShowQualityPicker { get; set; }

    /// <summary>弹层里选档:收起弹层并触发重缓存续播。</summary>
    public void PickQuality(PlayerQualityEntry entry)
    {
        ShowQualityPicker = false;
        _ = entry.Switch();
    }

    /// <summary>控制条画质文本点按:开/关弹层。</summary>
    public void ToggleQualityPicker() => ShowQualityPicker = !ShowQualityPicker;

    /// <summary>右栏当前 tab:true=详情,false=选集(默认)。</summary>
    [ObservableProperty]
    public partial bool IsDetailTab { get; set; }

    /// <summary>详情 tab 元信息行(标签/年份/集数;空则整行不显示)。</summary>
    [ObservableProperty]
    public partial string SideDetailMeta { get; private set; } = string.Empty;

    /// <summary>详情 tab 简介段落(空则不显示)。</summary>
    [ObservableProperty]
    public partial string SideDetailOverview { get; private set; } = string.Empty;

    /// <summary>挂作品副标与选集列表;activeIndex 高亮当前集(-1 = 无)。</summary>
    public void AttachEpisodes(string workSubtitle,
        IReadOnlyList<(string Title, Func<Task> Play)> episodes, int activeIndex,
        IReadOnlyList<(string Label, Func<Task> Switch)>? qualities = null, string? activeQuality = null,
        IReadOnlyList<string>? episodeDurations = null,
        string? detailMeta = null, string? detailOverview = null,
        IReadOnlyList<(string Label, Func<Task> Switch)>? lines = null, string? activeLine = null)
    {
        WorkSubtitle = workSubtitle;
        Episodes.Clear();
        for (var i = 0; i < episodes.Count; i++)
        {
            var duration = episodeDurations is not null && i < episodeDurations.Count
                ? episodeDurations[i]
                : null;
            Episodes.Add(new PlayerEpisodeEntry(episodes[i].Title, episodes[i].Play, duration));
        }

        ActiveEpisodeTitle = activeIndex >= 0 && activeIndex < episodes.Count
            ? episodes[activeIndex].Title
            : null;

        Qualities.Clear();
        if (qualities is not null)
        {
            foreach (var (label, switchTo) in qualities)
            {
                Qualities.Add(new PlayerQualityEntry(label, switchTo));
            }
        }

        ActiveQuality = activeQuality;
        ShowQualityPicker = false;
        IsDetailTab = false;
        SideDetailMeta = detailMeta ?? string.Empty;
        SideDetailOverview = detailOverview ?? string.Empty;

        // 播放线路(多源片选源):复用清晰度条目类型,右栏顶部芯片行。
        Lines.Clear();
        if (lines is not null)
        {
            foreach (var (label, switchTo) in lines)
            {
                Lines.Add(new PlayerQualityEntry(label, switchTo));
            }
        }

        ActiveLine = activeLine;
    }

    /// <summary>播放线路条目(多源片:量子资源(9集) 等;点击切线路续播)。</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlayerQualityEntry> Lines { get; } = new();

    /// <summary>当前线路标签(右栏高亮;null = 单源不显线路行)。</summary>
    [ObservableProperty]
    public partial string? ActiveLine { get; private set; }

    /// <summary>当前播放位置(换画质续播用;无会话给 0)。</summary>
    public long CurrentPositionMs => _session?.TimeMs ?? 0;

    // —— 直播线路失败换线(M45):播放失败 → 窗口自关 → Shell 用备用线路重开 ——















    private Func<Task>? _lineReopen;







    private bool _lineSwitched;















    /// <summary>起播失败/流中断信号(仅直播换线用)。</summary>







    public event EventHandler? LineFailed;















    /// <summary>挂备用线路重开回调(Shell 递归传入剩余线路)。</summary>







    public void AttachLiveReopen(Func<Task> reopen) => _lineReopen = reopen;















    /// <summary>手动切下一集。</summary>







    [RelayCommand]







    private async Task PlayNextEpisodeAsync()







    {







        if (_playNext is not null)







        {







            _autoNextTriggered = true; // 手动触发后,自动连播不再重复触发。







            await _playNext();







        }







    }















    // —— 歌词(M46):本地音频带 .lrc 旁挂或内嵌歌词时,右侧滚动面板逐行高亮 ——















    /// <summary>歌词行(加载后定形;IsCurrent 随播放推进刷新)。</summary>







    public ObservableCollection<LyricLineViewModel> LyricLines { get; } = new();















    /// <summary>歌词面板可见(有歌词才显示)。</summary>







    public bool HasLyrics => LyricLines.Count > 0;















    /// <summary>当前高亮行序号(纯文本歌词恒 0;无歌词 -1)。</summary>







    [ObservableProperty]







    public partial int LyricCurrentIndex { get; private set; } = -1;















    private IReadOnlyList<long>? _lyricTimes;







    private bool _lyricsLoaded;















    /// <summary>外部注入歌词文本(LRC 或纯文本;在线歌宿主在起播前赋值,优先生效)。</summary>







    public string? ExternalLyricsText { get; set; }















    private void TickLyrics(long timeMs)







    {







        if (!_lyricsLoaded && _session.LengthMs > 0)







        {







            var external = ExternalLyricsText;







            if (Source.IsFile)







            {







                _lyricsLoaded = true;







                var path = Source.LocalPath;







                _ = Task.Run(() =>







                {







                    try







                    {







                        return CVideo.Infrastructure.Music.LyricsLookup.Find(path);







                    }







                    catch (Exception)







                    {







                        return null;







                    }







                }).ContinueWith(t => ApplyLyrics(t.Result));







            }







            else if (!string.IsNullOrWhiteSpace(external))







            {







                // 在线歌:宿主注入的 LRC/纯文本,不走文件查找。







                _lyricsLoaded = true;







                ApplyLyrics(CVideo.Infrastructure.Music.LyricsLookup.FindByText(external));







            }







        }















        if (_lyricTimes is not null && LyricLines.Count > 0 && _lyricTimes.Count == LyricLines.Count)







        {







            // 二分查找当前时间之前的最后一条歌词。首个时间戳尚未到达(或回退到它之前)时,







            // 不应提前高亮第一行;这也让拖动进度条回到歌曲开头时状态能正确清空。







            var low = 0;







            var high = _lyricTimes.Count - 1;







            var index = -1;







            while (low <= high)







            {







                var middle = low + (high - low) / 2;







                if (_lyricTimes[middle] <= timeMs)







                {







                    index = middle;







                    low = middle + 1;







                }







                else







                {







                    high = middle - 1;







                }







            }















            if (index != LyricCurrentIndex)







            {







                if (LyricCurrentIndex >= 0 && LyricCurrentIndex < LyricLines.Count)







                {







                    LyricLines[LyricCurrentIndex].IsCurrent = false;







                }















                if (index >= 0)







                {







                    LyricLines[index].IsCurrent = true;







                }















                LyricCurrentIndex = index;







            }







        }







    }















    /// <summary>歌词行装载(本地查找与在线注入共用;空歌词静默)。</summary>







    private void ApplyLyrics(CVideo.Infrastructure.Music.LyricsLookup.Lyrics? lyrics)







    {







        if (lyrics is null || lyrics.Lines.Count == 0)







        {







            return;







        }















        _lyricTimes = lyrics.Lines.Select(l => l.TimeMs).ToList();







        AwUi.Post(() =>







        {







            foreach (var line in lyrics.Lines)







            {







                LyricLines.Add(new LyricLineViewModel(line.Text));







            }















            OnPropertyChanged(nameof(HasLyrics));







        });







    }















    private void TickAutoNext(long timeMs, long lengthMs)







    {







        if (_playNext is null)







        {







            return;







        }















        var remaining = lengthMs > 0 ? lengthMs - timeMs : long.MaxValue;







        ShowNextEpisode = remaining < 60_000;







        if (AutoNext && !_autoNextTriggered && lengthMs > 0 && timeMs >= lengthMs - 800)







        {







            _autoNextTriggered = true;







            _ = _playNext();







        }







    }















    // —— 时移(直播 HLS):暂停继续用 ⏯;回退吃缓冲段,回到直播跳到播放窗口边缘 ——















    /// <summary>时移回退 N 秒(在已缓冲窗口内,直播 HLS 的 Length 随播放增长)。</summary>







    [RelayCommand]







    private void ShiftBack(int seconds)







    {







        if (_session.TimeMs <= 0)







        {







            return;







        }















        _session.TimeMs = Math.Max(0, _session.TimeMs - seconds * 1000L);







        StatusHint = Tr.F(Lang.Player.ShiftBackHint, seconds);







    }















    /// <summary>回到直播边缘:跳到播放窗口末端;没有长度信息时提示重新切台。</summary>







    [RelayCommand]







    private void ShiftToLive()







    {







        if (_session.LengthMs > 0)







        {







            _session.TimeMs = Math.Max(0, _session.LengthMs - 1_000);







            StatusHint = Tr.R(Lang.Player.LiveEdgeHint);







            return;







        }















        StatusHint = Tr.R(Lang.Player.NoLiveWindowHint);







    }















    /// <summary>播放器给窗口的状态提示(时移操作反馈)。</summary>







    [ObservableProperty]







    public partial string StatusHint { get; set; } = string.Empty;















    private static string Format(long milliseconds)







    {







        var total = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));







        return total.Hours > 0







            ? $"{total.Hours}:{total.Minutes:D2}:{total.Seconds:D2}"







            : $"{total.Minutes:D2}:{total.Seconds:D2}";







    }







}







