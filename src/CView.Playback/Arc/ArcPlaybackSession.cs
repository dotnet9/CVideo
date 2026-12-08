using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using CView.Playback.Subtitles;
using TKCode.Arc;

namespace CView.Playback.Arc;

/// <summary>
/// Arc 系统直读会话:tkcode_video 内核(Windows=Media Foundation / macOS=AVFoundation / Linux=GStreamer),
/// GPU 帧零拷贝进 Avalonia 合成器。装载走 LoadAsync(接口是同步语义,内部 fire-and-forget,
/// 失败经 Failed 事件上报);外挂字幕由本会话解析并以 SubtitleCueChanged 供界面画 overlay。
/// 无音轨枚举 API(AudioTrackNames 恒空),多音轨源由路由层落 libvlc。
/// </summary>
public sealed class ArcPlaybackSession : IDisposable, IPlaybackSession
{
    private readonly IVideoPlayer _player;
    private VideoSurface? _surface;
    private IReadOnlyList<(string Name, SubtitleTrack Track)> _subtitleTracks = [];
    private int _activeSubtitle = -1;
    private string? _currentCue;
    private string? _pendingAspect;
    private bool _failedReported;
    private CancellationTokenSource? _loadCts;

    public ArcPlaybackSession()
    {
        _player = ArcVideo.Backend.CreatePlayer(new VideoPlayerOptions { PreferGpuFrames = true });
        _player.StateChanged += OnStateChanged;
        _player.PositionChanged += OnPositionChanged;
        _player.NaturalSizeChanged += OnNaturalSizeChanged;
        _player.Failed += OnFailed;
    }

    public string EngineName => ArcVideo.Backend.Name;

    /// <summary>底层播放器;界面把它绑到 VideoSurface.Player。</summary>
    public IVideoPlayer Player => _player;

    /// <summary>画面宿主就位后由窗口回填;数字画面比例的布局落在宿主上。</summary>
    public void AttachSurface(VideoSurface surface)
    {
        _surface = surface;
        surface.Player = _player;
        if (_pendingAspect is not null)
        {
            SetAspect(_pendingAspect);
        }
    }

    public bool IsPlaying => _player.State == VideoPlaybackState.Playing;

    public long TimeMs
    {
        get => (long)_player.Position.TotalMilliseconds;
        set => _player.Seek(TimeSpan.FromMilliseconds(value), VideoSeekMode.Accurate);
    }

    public long LengthMs => (long)_player.Duration.TotalMilliseconds;

    public (int Width, int Height) NaturalSize =>
        (_player.NaturalSize.Width, _player.NaturalSize.Height);

    public void Play(Uri source)
    {
        Stop();
        _failedReported = false;
        _currentCue = null;
        _activeSubtitle = -1;
        // 外挂字幕全部解析成候选轨,默认选第一轨(与 vlc slave 行为对齐);可 SubtitleTrackNames 切换。
        _subtitleTracks = source.IsFile
            ? SubtitleLoader.FindSidecarFiles(source.LocalPath)
                .Select(path => (Name: Path.GetFileName(path), Track: SubtitleLoader.LoadFile(path)))
                .Where(pair => pair.Track is not null)
                .Select(pair => (pair.Name, pair.Track!))
                .ToList()
            : [];
        _activeSubtitle = _subtitleTracks.Count > 0 ? 0 : -1;
        _loadCts = new CancellationTokenSource();
        _ = LoadAndStartAsync(source, _loadCts.Token);
    }

    public void Pause() => _player.Pause();

    /// <summary>无参 Play:恢复暂停或重播已结束媒体(HTML 语义)。</summary>
    public void Resume() => _player.Play();

    public void SetRate(double rate) => _player.PlaybackRate = rate;

    public void SetAspect(string? ratio)
    {
        if (_surface is null)
        {
            _pendingAspect = ratio;
            return;
        }

        if (ratio is null)
        {
            // 回到适应:清掉强制框,宿主铺满容器由 Stretch 统一留黑边。
            _surface.Width = double.NaN;
            _surface.Height = double.NaN;
            _surface.HorizontalAlignment = HorizontalAlignment.Stretch;
            _surface.VerticalAlignment = VerticalAlignment.Stretch;
            _surface.Stretch = Stretch.Uniform;
            _pendingAspect = null;
            return;
        }

        if (_player.NaturalSize.Width == 0)
        {
            // 尺寸未知(还在 Loading):记下待 NaturalSizeChanged 重放。
            _pendingAspect = ratio;
            return;
        }

        // 数字比例 = 变形撑满(与 libvlc AspectRatio 同语义):
        // 在容器内按比例取最大内接框,画面 Fill 进框。
        var (w, h) = ParseRatio(ratio);
        if (w <= 0 || h <= 0 || _surface.Parent is not Layoutable container)
        {
            return;
        }

        var scale = Math.Min(container.Bounds.Width / w, container.Bounds.Height / h);
        _surface.Width = w * scale;
        _surface.Height = h * scale;
        _surface.HorizontalAlignment = HorizontalAlignment.Center;
        _surface.VerticalAlignment = VerticalAlignment.Center;
        _surface.Stretch = Stretch.Fill;
        _pendingAspect = null;
    }

    public void Stop()
    {
        _loadCts?.Cancel();
        _player.Pause();
        if (_player.Position > TimeSpan.Zero)
        {
            _player.Seek(TimeSpan.Zero, VideoSeekMode.Fast);
        }
    }

    public IReadOnlyList<string> AudioTrackNames => [];

    public string? SelectAudioTrack(int index) => null;

    public IReadOnlyList<string> SubtitleTrackNames =>
        _subtitleTracks.Select(pair => pair.Name).ToList();

    public string? SelectSubtitleTrack(int index)
    {
        if (index < -1 || index >= _subtitleTracks.Count)
        {
            return null;
        }

        _activeSubtitle = index;
        _currentCue = null;
        SubtitleCueChanged?.Invoke(this, null);
        return index >= 0 ? _subtitleTracks[index].Name : "关闭";
    }

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0, 1);
    }

    public bool IsMuted
    {
        get => _player.IsMuted;
        set => _player.IsMuted = value;
    }

    public event EventHandler? Ended;

    public event EventHandler<string>? Failed;

    public event EventHandler<string?>? SubtitleCueChanged;

    private async Task LoadAndStartAsync(Uri source, CancellationToken cancellationToken)
    {
        try
        {
            await _player.LoadAsync(VideoSource.FromUri(source), cancellationToken);
            _player.Play();
            if (_pendingAspect is not null)
            {
                SetAspect(_pendingAspect);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportFailure(ex.Message);
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (_player.State == VideoPlaybackState.Ended)
        {
            Ended?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnNaturalSizeChanged(object? sender, EventArgs e)
    {
        if (_pendingAspect is not null && _surface is not null)
        {
            SetAspect(_pendingAspect);
        }
    }

    private void OnPositionChanged(object? sender, EventArgs e)
    {
        var track = _activeSubtitle >= 0 && _activeSubtitle < _subtitleTracks.Count
            ? _subtitleTracks[_activeSubtitle].Track
            : null;
        var text = CueAt(track, TimeMs);
        if (text != _currentCue)
        {
            _currentCue = text;
            SubtitleCueChanged?.Invoke(this, text);
        }
    }

    private void OnFailed(object? sender, VideoErrorEventArgs e) => ReportFailure(e.Message);

    private void ReportFailure(string message)
    {
        if (_failedReported)
        {
            return;
        }

        _failedReported = true;
        Failed?.Invoke(this, message);
    }

    /// <summary>按播放位置取当前 cue 文本;不在任何 cue 内返回 null。纯函数,离线可测。</summary>
    public static string? CueAt(SubtitleTrack? track, long positionMs)
    {
        if (track is null)
        {
            return null;
        }

        foreach (var cue in track.Cues)
        {
            if (cue.StartMs > positionMs)
            {
                break;
            }

            if (positionMs < cue.EndMs)
            {
                return cue.Text;
            }
        }

        return null;
    }

    private static (double W, double H) ParseRatio(string ratio)
    {
        var parts = ratio.Split(':');
        if (parts.Length == 2
            && double.TryParse(parts[0], out var w)
            && double.TryParse(parts[1], out var h))
        {
            return (w, h);
        }

        return (0, 0);
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _player.StateChanged -= OnStateChanged;
        _player.PositionChanged -= OnPositionChanged;
        _player.NaturalSizeChanged -= OnNaturalSizeChanged;
        _player.Failed -= OnFailed;
        _player.Dispose();
    }
}
