using AwAUI.Media;
using CVideo.Playback.Subtitles;

namespace CVideo.Playback.AwMedia;

/// <summary>
/// AwAUI.Media 播放会话:把 <see cref="MediaController"/> 命令面适配成 <see cref="IPlaybackSession"/>。
/// 视频画面由界面侧的 <c>&lt;Video&gt;</c> 组件挂载(命令先安全排队,原生实例随挂载创建);
/// 后端默认经 MediaRegistry 解析(桌面=MF 直读),传入 vlc 后端时由路由层兜底 HLS/MKV/多音轨。
/// 外挂字幕:MF 不内渲染 sidecar → 本会话解析并按进度驱动 SubtitleCueChanged 供 overlay 画;
/// vlc 后端走 slave 在画面内渲染,不触发 cue(对齐旧 vlc 会话行为,useAppSubtitles=false)。
/// </summary>
public sealed class MediaControllerSession : IPlaybackSession
{
    private readonly MediaController _controller;
    private readonly MediaBackend? _backend;
    private readonly bool _appSubtitles;
    private IReadOnlyList<(string Name, SubtitleTrack Track)> _subtitleTracks = [];
    private int _activeSubtitle = -1;
    private string? _currentCue;
    private bool _failedReported;
    private bool _disposed;

    public MediaControllerSession(MediaBackend? backend = null, bool useAppSubtitles = true)
    {
        _backend = backend;
        _appSubtitles = useAppSubtitles && backend is null;
        _controller = new MediaController(MediaKind.Video, new MediaCreationOptions
        {
            // 窗口内组件随页面切换重挂:保留原生实例与进度,复挂即恢复(DisposeOnDetach 会整段重来)。
            DetachPolicy = MediaDetachPolicy.PauseAndKeepAlive,
        });
        _controller.Completed += () => Ended?.Invoke(this, EventArgs.Empty);
        _controller.ErrorOccurred += e => ReportFailure(e.Message);
        _controller.PositionChanged += OnPositionChanged;
    }

    /// <summary>界面侧 <c>&lt;Video Controller=…&gt;</c> 绑定的控制器。</summary>
    public MediaController Controller => _controller;

    /// <summary>显式后端(<c>&lt;Video Backend=…&gt;</c> 用);null 走 MediaRegistry 默认(MF)。</summary>
    public MediaBackend? ExplicitBackend => _backend;

    /// <summary>均衡器能力:仅 libvlc 后端(MF 无 EQ);按钮可见性用它门控。</summary>
    public bool SupportsEqualizer => _backend is VlcMediaBackend;

    /// <summary>应用音效预置(-1 = 关闭);非 vlc 会话无事发生。</summary>
    public void ApplyEqualizerPreset(int preset) => (_backend as VlcMediaBackend)?.ApplyEqualizerPreset(preset);

    /// <summary>预置名;越界或非 vlc 会话返回 null。</summary>
    public string? EqualizerPresetName(int preset) => (_backend as VlcMediaBackend)?.EqualizerPresetName(preset);

    /// <summary>音效预置总数;非 vlc 会话为 0。</summary>
    public int EqualizerPresetCountSafe() => (_backend as VlcMediaBackend)?.EqualizerPresetCount ?? 0;

    public string EngineName => _backend?.Name ?? "mediafoundation";

    public bool IsPlaying => !_disposed && _controller.State is MediaPlaybackState.Playing or MediaPlaybackState.Buffering;

    /// <summary>后端已挂载但媒体还在装载中(卡在此态=内核事件送达失败,如 MFPlay 异步回调未到)。</summary>
    public bool IsOpening => !_disposed && _controller.State == MediaPlaybackState.Opening;

    public long TimeMs
    {
        get => _disposed ? 0 : (long)_controller.Position.TotalMilliseconds;
        set => _controller.Seek(TimeSpan.FromMilliseconds(value));
    }

    public long LengthMs => _disposed ? 0 : (long)_controller.Duration.TotalMilliseconds;

    public (int Width, int Height) NaturalSize
    {
        get
        {
            var size = _controller.VideoSize;
            return size.IsEmpty ? (0, 0) : (size.Width, size.Height);
        }
    }

    /// <summary>装载并起播;界面可先经 <see cref="PlayWithHeaders"/> 带防盗链头。</summary>
    public void Play(Uri source) => PlayWithHeaders(source, null);

    /// <summary>带自定义请求头装载并起播:网页影视源的 m3u8 常带 Referer/UA 防盗链。</summary>
    public void PlayWithHeaders(Uri source, IReadOnlyDictionary<string, string>? headers)
    {
        if (_disposed) return;
        _failedReported = false;
        _currentCue = null;
        _activeSubtitle = -1;
        _subtitleTracks = [];
        _controller.Open(source, headers);
        _controller.Play();

        if (_appSubtitles && source.IsFile)
        {
            // 外挂字幕全部解析成候选轨,默认选第一轨(与旧 Arc 会话一致);SubtitleTrackNames 可切换。
            _subtitleTracks = SubtitleLoader.FindSidecarFiles(source.LocalPath)
                .Select(path => (Name: Path.GetFileName(path), Track: SubtitleLoader.LoadFile(path)))
                .Where(pair => pair.Track is not null)
                .Select(pair => (pair.Name, pair.Track!))
                .ToList();
            _activeSubtitle = _subtitleTracks.Count > 0 ? 0 : -1;
        }
    }

    public void Resume() => _controller.Play();

    public void Pause() => _controller.Pause();

    public void SetRate(double rate) => _controller.PlaybackRate = rate;

    /// <summary>画面比例:null=适应(信箱留黑);数字比例=变形撑满(与 libvlc AspectRatio 同语义)。</summary>
    public void SetAspect(string? ratio) =>
        _controller.Stretch = ratio is null ? VideoStretch.Uniform : VideoStretch.Fill;

    public void Stop() => _controller.Stop();

    public IReadOnlyList<string> AudioTrackNames =>
        _controller.Tracks.Where(t => t.Kind == MediaTrackKind.Audio).Select(t => t.Label).ToList();

    public string? SelectAudioTrack(int index)
    {
        var track = _controller.Tracks.Where(t => t.Kind == MediaTrackKind.Audio).ElementAtOrDefault(index);
        if (track is null) return null;
        _controller.SelectTrack(track);
        return track.Label;
    }

    public IReadOnlyList<string> SubtitleTrackNames =>
        _appSubtitles ? _subtitleTracks.Select(pair => pair.Name).ToList() : [];

    public string? SelectSubtitleTrack(int index)
    {
        if (!_appSubtitles || index < -1 || index >= _subtitleTracks.Count) return null;
        _activeSubtitle = index;
        _currentCue = null;
        SubtitleCueChanged?.Invoke(this, null);
        return index >= 0 ? _subtitleTracks[index].Name : "关闭";
    }

    public double Volume
    {
        get => _controller.Volume;
        set => _controller.Volume = value;
    }

    public bool IsMuted
    {
        get => _controller.IsMuted;
        set => _controller.IsMuted = value;
    }

    public event EventHandler? Ended;

    public event EventHandler<string>? Failed;

    public event EventHandler<string?>? SubtitleCueChanged;

    private void OnPositionChanged(MediaPositionChangedEventArgs e)
    {
        var track = _activeSubtitle >= 0 && _activeSubtitle < _subtitleTracks.Count
            ? _subtitleTracks[_activeSubtitle].Track
            : null;
        var text = CueAt(track, (long)e.Position.TotalMilliseconds);
        if (text == _currentCue) return;
        _currentCue = text;
        SubtitleCueChanged?.Invoke(this, text);
    }

    private void ReportFailure(string message)
    {
        if (_failedReported || _disposed) return;
        _failedReported = true;
        Failed?.Invoke(this, message);
    }

    /// <summary>按播放位置毫秒取当前 cue 文本;不在任何 cue 内返回 null。纯函数,离线可测。</summary>
    public static string? CueAt(SubtitleTrack? track, long positionMs)
    {
        if (track is null) return null;
        foreach (var cue in track.Cues)
        {
            if (cue.StartMs > positionMs) break;
            if (positionMs < cue.EndMs) return cue.Text;
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _controller.PositionChanged -= OnPositionChanged;
        _controller.Dispose();
    }
}
