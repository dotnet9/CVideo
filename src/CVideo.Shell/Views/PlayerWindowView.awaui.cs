using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Media;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.Win32;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;
using CVideo.Playback;
using CVideo.Playback.AwMedia;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// 播放器内容:全幅 Video 组件(控制器=会话的 MediaController,后端按路由注入)+ 字幕 overlay +
/// 顶栏/底部控制条/直播时移条/歌词面板。空格暂停、Esc 关闭、←→ ±10s、↑↓ ±30s;
/// 500ms 节拍器驱动进度回填与持久化。悬停缩略图待 ffmpeg 抽帧复刻(旧 ArcFrameGrabber 已随迁移移除)。
/// </summary>
public partial class PlayerWindowView
{
    private readonly State<MediaController?> _controller = new((MediaController?)null);
    private readonly State<float> _frameWidth = new(1280);
    private readonly State<float> _frameHeight = new(720);
    private readonly State<MediaBackend?> _backend = new((MediaBackend?)null);
    private readonly Ref<Element> _rootRef = new();
    private IDisposable? _vmBind;
    private IPlaybackSession? _hooked;
    private System.Threading.Timer? _ticker;
    private Window? _window;
    private bool _pip;
    private double _savedWidth;
    private double _savedHeight;
    private WindowState _savedState;

    public PlayerViewModel? Vm { get; set; }

    private PlayerViewModel? _vm => Vm;

    /// <summary>
    /// 内嵌模式(腾讯视频节奏):播放器直接长在主窗内容区,不弹独立窗。
    /// 挂载即起播,卸载即落进度/停会话;关闭动作经 VM 的 Close 命令交壳层收层。
    /// </summary>
    public bool Embedded { get; set; }

    /// <summary>
    /// 宿主窗可缩放(独立播放窗):画中画直接缩放宿主窗并置顶;
    /// 内嵌层宿主是主窗,不能缩,置 false 隐藏画中画入口。
    /// </summary>
    public bool AllowWindowResize { get; set; }

    /// <summary>letterbox 计算时从窗宽额外扣掉的水平占位(独立窗右栏 300px)。</summary>
    public float ExtraHorizontalChrome { get; set; }

    /// <summary>当前会话是否软件帧视频(挂 Image 而非原生宿主)。</summary>
    private bool ShowSoftwareFrame => Vm?.Session is CVideo.Playback.Engine.VideoPlayerSession;

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        if (Vm is { } vm)
        {
            vm.RequestPipToggle += OnVmPipToggle;
            vm.SessionReplaced += OnSessionReplaced;
            vm.PropertyChanged += OnVmPropertyChanged;
            BindSessionFrom(vm);
        }

        if (Embedded)
        {
            // 主窗即宿主(全屏/焦点仍可用);起播、订阅与节拍器在这里。
            _window = Root?.Host?.TopLevel;
            HookSession(Vm?.Session);
            if (Vm is { } player)
            {
                player.Open(player.Source);
                player.RefreshFromPlayer();
            }

            AwUi.Post(() => _rootRef.Current?.Focus());
            _ticker = new System.Threading.Timer(_ => AwUi.Post(Tick), null, 500, 500);
        }

        base.OnMount();
    }

    protected override void OnUnmount()
    {
        if (Vm is { } vm)
        {
            vm.RequestPipToggle -= OnVmPipToggle;
            vm.SessionReplaced -= OnSessionReplaced;
            vm.PropertyChanged -= OnVmPropertyChanged;
        }

        // 卸载即收尾:停节拍器、解绑、落进度、释放会话(内嵌收层/独立窗关闭/换片同一语义;
        // 换片场景旧会话停掉,新视图挂载时以新会话起播)。
        _ticker?.Dispose();
        _ticker = null;
        UnhookSession();
        if (Vm is { } player)
        {
            player.Persist?.Invoke(player.Session.TimeMs, player.Session.LengthMs);
            player.Stop();
            player.Session.Dispose();
        }

        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }

    // —— 会话挂接:MediaControllerSession 的控制器/后端喂给 Video 组件,事件上钩 ——

    private void BindSessionFrom(PlayerViewModel vm)
    {
        if (vm.Session is MediaControllerSession media)
        {
            _controller.Value = media.Controller;
            _backend.Value = media.ExplicitBackend;
        }
        else
        {
            _controller.Value = null;
            _backend.Value = null;
        }
    }

    private void HookSession(IPlaybackSession? session)
    {
        UnhookSession();
        _hooked = session;
        if (session is not null)
        {
            session.Ended += OnSessionEnded;
            session.Failed += OnSessionFailed;
            session.SubtitleCueChanged += OnSubtitleCue;
            if (session is CVideo.Playback.Engine.VideoPlayerSession vlc)
            {
                vlc.FrameDisplayed += OnFrameDisplayed;
            }
        }
    }

    private void UnhookSession()
    {
        if (_hooked is not null)
        {
            _hooked.Ended -= OnSessionEnded;
            _hooked.Failed -= OnSessionFailed;
            _hooked.SubtitleCueChanged -= OnSubtitleCue;
            if (_hooked is CVideo.Playback.Engine.VideoPlayerSession vlc)
            {
                vlc.FrameDisplayed -= OnFrameDisplayed;
            }
            _hooked = null;
        }
    }

    private void OnSessionReplaced(object? sender, EventArgs e)
    {
        if (Vm is { } vm)
        {
            HookSession(vm.Session);
            BindSessionFrom(vm);
            vm.Open(vm.Source);
        }
    }

    private void OnSessionEnded(object? sender, EventArgs e) => AwUi.Post(() => Vm?.Stop());

    private void OnSessionFailed(object? sender, string message)
    {
        AwUi.Post(() =>
        {
            if (Vm is not { } vm)
            {
                return;
            }

            // 直读会话起播早期失败(进度 <2 秒的本地文件)→ 换 libvlc 重开,保留续播位置;
            // 播放中途的失败只记日志,不打断。
            if (vm.Session is MediaControllerSession { ExplicitBackend: null } && vm.CanFallbackToVlc && vm.Session.TimeMs < 2000)
            {
                vm.ReplaceSessionWithVlc();
                return;
            }

            // 网络源死链(VLC 也打不开)在这里可见化:顶部状态提示,不再黑屏无声。
            vm.StatusHint = Tr.R(Lang.Player.PlaybackFailedHint);
            System.Diagnostics.Trace.WriteLine($"[CVideo] 播放失败({vm.Session.EngineName}):{message}");
        });
    }

    /// <summary>
    /// 解码帧到达:UI 线程取出完成帧、搬运进展示位图并 NotifyChanged 递增版本重绘。
    /// 位图的分配/写入/替换全部只在 UI 线程(框架契约),解码线程永不触碰展示内存。
    /// </summary>
    private void OnFrameDisplayed(object? sender, EventArgs e) => AwUi.Post(() =>
    {
        if (Vm?.Session is CVideo.Playback.Engine.VideoPlayerSession vlc)
        {
            var frame = vlc.PresentPendingFrame();
            if (frame is not null && Root?.Images is { } images)
            {
                images.NotifyChanged(AwAUI.UI.ImageSource.FromBitmap(frame));
            }
        }
    });

    private void OnSubtitleCue(object? sender, string? text)
    {
        if (Vm is { } vm)
        {
            AwUi.Post(() => vm.SubtitleText = text ?? string.Empty);
        }
    }

    // —— 节拍器:续播/进度回填/自动连播/歌词推进都在 VM 内处理 ——

    private void Tick()
    {
        if (Vm is not { } vm)
        {
            return;
        }

        // 软件帧视频区按视频纵横比 letterbox:等比缩放、居中于 stage,余下留黑边。
        // 可用区域 = 窗口客户区 - 顶部标题行(38) - 底部控制区(~92) - stage 水平边距(36) - 右栏等额外占位。
        // 客户区尺寸走 Win32 实时读数:Window.ClientSize 是钉住的初始值,最大化/拖拽后不刷新(播放区不跟随的根因)。
        if (_window is { } window && ShowSoftwareFrame)
        {
            var size = LiveClientSize(window);
            var availW = Math.Max(200f, size.Width - 36f - ExtraHorizontalChrome);
            var availH = Math.Max(150, size.Height - 38 - 92 - 20);
            var (vw, vh) = vm.VideoSize;
            if (vw > 0 && vh > 0)
            {
                var scale = Math.Min(availW / (float)vw, availH / (float)vh);
                _frameWidth.Value = vw * scale;
                _frameHeight.Value = vh * scale;
            }
            else
            {
                _frameWidth.Value = availW;
                _frameHeight.Value = availH;
            }
        }

        vm.RefreshFromPlayer();
        if (vm.Session.IsPlaying && vm.Session.LengthMs > 0)
        {
            vm.Persist?.Invoke(vm.Session.TimeMs, vm.Session.LengthMs);
        }
    }

    // —— 键盘与进度 ——

    private void OnKey(KeyEvent e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case " ":
                vm.ToggleCommand.Execute(null);
                e.PreventDefault();
                break;
            case "ArrowLeft":
                vm.SeekByCommand.Execute(-10);
                e.PreventDefault();
                break;
            case "ArrowRight":
                vm.SeekByCommand.Execute(10);
                e.PreventDefault();
                break;
            case "ArrowUp":
                vm.SeekByCommand.Execute(30);
                e.PreventDefault();
                break;
            case "ArrowDown":
                vm.SeekByCommand.Execute(-30);
                e.PreventDefault();
                break;
            case "Escape":
                Vm.CloseCommand.Execute(null); // 经 VM 交壳层收内嵌层
                e.PreventDefault();
                break;
            default:
                break;
        }
    }

    /// <summary>滑条拖动:首拍进入 seeking 档(节拍器停写),松手由 OnPointerUp 收档跳转。</summary>
    private void OnSeekValue(double value)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (!vm.IsSeeking)
        {
            vm.BeginSeekCommand.Execute(null);
        }

        vm.SeekValue = value;
    }

    private void OnPointerUp(PointerEvent e)
    {
        if (Vm is { IsSeeking: true } vm)
        {
            vm.EndSeekCommand.Execute(null);
        }
    }

    private void OnVolumeChange(double value)
    {
        if (Vm is { } vm)
        {
            vm.Volume = value;
        }
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.LyricCurrentIndex))
        {
            AwUi.Post(CenterLyrics);
        }
    }

    /// <summary>歌词当前行滚到面板中部;行高约 30px(13 号字 + 10 底距)。</summary>
    private void CenterLyrics()
    {
        // 滚动定位待 ScrollController 接入(歌词行数有限,初版接受不自动居中)。
    }

    // —— 画中画:置顶迷你窗;退出还原尺寸与状态(内嵌模式不提供,避免缩放主窗) ——

    private void OnVmPipToggle(object? sender, EventArgs e) => AwUi.Post(TogglePip);

    private WindowState _preFullscreenState = WindowState.Normal;

    private readonly State<bool> _topmost = new(false);

    /// <summary>置顶切换(腾讯式);状态驱动图标。</summary>
    private void ToggleTopmost()
    {
        if (_window is not { } window)
        {
            return;
        }

        window.Topmost = !window.Topmost;
        _topmost.Value = window.Topmost;
    }

    /// <summary>⛶ 全屏切换(腾讯式):记录前态,再点还原。</summary>
    private void ToggleFullscreen()
    {
        if (!AllowWindowResize || _window is not { } window)
        {
            return;
        }

        if (window.WindowState == WindowState.FullScreen)
        {
            window.WindowState = _preFullscreenState;
        }
        else
        {
            _preFullscreenState = window.WindowState;
            window.WindowState = WindowState.FullScreen;
        }
    }

    /// <summary>窗口实时客户区:Windows 下直读 Win32(最大化/拖拽后 Window.ClientSize 不刷新)。
    /// 引擎布局按逻辑单位(DIP),物理像素按窗口 DPI 折算。</summary>
    private static Size LiveClientSize(Window window)
    {
        if (OperatingSystem.IsWindows()
            && window.Host?.Window is AwAUI.Win32.Win32Window win32
            && win32.Handle != IntPtr.Zero
            && GetClientRect(win32.Handle, out var rect))
        {
            var dpi = GetDpiForWindow(win32.Handle);
            if (dpi <= 0)
            {
                dpi = 96;
            }

            var scale = 96f / dpi;
            return new Size((rect.Right - rect.Left) * scale, (rect.Bottom - rect.Top) * scale);
        }

        return window.ClientSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private void TogglePip()
    {
        if (!AllowWindowResize || _window is not { } window || Vm is not { } vm)
        {
            return;
        }

        _pip = !_pip;
        vm.IsPip = _pip;
        var impl = window.Host?.Window;
        if (impl is null)
        {
            return;
        }

        if (_pip)
        {
            _savedWidth = window.ClientSize.Width;
            _savedHeight = window.ClientSize.Height;
            _savedState = window.WindowState;
            window.WindowState = WindowState.Normal;
            window.Topmost = true;
            window.Options.ShowInTaskbar = false;
            impl.SetClientSize(new Size(416, 254));
        }
        else
        {
            window.Topmost = false;
            window.Options.ShowInTaskbar = true;
            impl.SetClientSize(new Size((float)_savedWidth, (float)_savedHeight));
            window.WindowState = _savedState;
        }
    }
}
