namespace CVideo.Playback;

/// <summary>
/// 播放会话门面:界面层与具体内核(libvlc / Arc 系统直读)之间的统一播放面。
/// 路由层(PlaybackRouter)按片源决定会话实现,窗口按具体类型绑定视频宿主。
/// </summary>
public interface IPlaybackSession : IDisposable
{
    /// <summary>内核名("vlc" / "mediafoundation" / …),状态提示与诊断用。</summary>
    string EngineName { get; }

    /// <summary>正在播放(暂停、缓冲都算否)。</summary>
    bool IsPlaying { get; }

    /// <summary>播放位置毫秒;写入即跳转(Seek)。</summary>
    long TimeMs { get; set; }

    /// <summary>时长毫秒;未知或直播为 0。</summary>
    long LengthMs { get; }

    /// <summary>自然画面尺寸(像素);未知为 (0,0)。数字画面比例的布局需要。</summary>
    (int Width, int Height) NaturalSize { get; }

    /// <summary>装载并起播;外挂字幕由实现自行处理(vlc=slave 内渲染,Arc=cue 回调)。</summary>
    void Play(Uri source);

    /// <summary>起播或从暂停恢复。</summary>
    void Resume();

    void Pause();

    /// <summary>倍速;引擎不支持时夹到最近可用档。</summary>
    void SetRate(double rate);

    /// <summary>
    /// 画面比例:null=适应;数字串("16:9")=按该比例重排画面。
    /// 数字比例语义为变形撑满(与 libvlc AspectRatio 一致)。
    /// </summary>
    void SetAspect(string? ratio);

    void Stop();

    /// <summary>可选音轨名(按切换顺序);单轨或引擎不支持时为空。</summary>
    IReadOnlyList<string> AudioTrackNames { get; }

    /// <summary>按 AudioTrackNames 的序号切音轨;返回轨名,不支持或失败返回 null。</summary>
    string? SelectAudioTrack(int index);

    /// <summary>可选外挂字幕轨名(按发现顺序);无外挂字幕或引擎内渲染时为空。</summary>
    IReadOnlyList<string> SubtitleTrackNames { get; }

    /// <summary>按 SubtitleTrackNames 的序号切外挂字幕;-1 = 关闭;返回轨名,不支持返回 null。</summary>
    string? SelectSubtitleTrack(int index);

    /// <summary>音量 0~1;引擎不支持时写入被忽略。</summary>
    double Volume { get; set; }

    /// <summary>静音。</summary>
    bool IsMuted { get; set; }

    /// <summary>播到片尾(非循环)。</summary>
    event EventHandler? Ended;

    /// <summary>装载或播放失败;携带简述,是否「早失败」由调用方按 TimeMs 判断。</summary>
    event EventHandler<string>? Failed;

    /// <summary>
    /// 当前字幕 cue 文本(无字幕为 null);仅由界面外渲染字幕的引擎(Arc)触发,
    /// vlc 的 slave 字幕在画面内渲染,不触发本事件。
    /// </summary>
    event EventHandler<string?>? SubtitleCueChanged;
}
