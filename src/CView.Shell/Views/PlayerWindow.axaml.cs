using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CView.Shell.ViewModels;
using CView.Playback;
using CView.Playback.Arc;
using CView.Playback.Engine;
using SkiaSharp;

namespace CView.Shell.Views;

/// <summary>
/// 播放窗口:空格暂停、Esc 关闭;双宿主按会话内核切换
/// (vlc=LibVLCSharp VideoView 原生宿主,Arc=VideoSurface 合成器画面)。
/// Arc 起播早期失败自动换 libvlc 重开;关闭前解绑宿主、落进度并释放 Arc 会话。
/// </summary>
public partial class PlayerWindow : Window
{
    private readonly PlayerViewModel _vm;
    private readonly DispatcherTimer _ticker;
    private IPlaybackSession? _hooked;

    public PlayerWindow(PlayerViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;

        // 先把会话绑到视频宿主,再起播,确保视频输出落在窗口内。
        HookSession(_vm.Session);
        _vm.Open(_vm.Source);
        _vm.RefreshFromPlayer();

        _vm.RequestClose += (_, _) => Close();
        _vm.RequestPipToggle += (_, _) => Dispatcher.UIThread.Post(TogglePip);
        _vm.SessionReplaced += (_, _) =>
        {
            HookSession(_vm.Session);
            _vm.Open(_vm.Source);
        };

        // 歌词高亮行变化:把当前行滚到面板中部(行高约 30px)。
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.LyricCurrentIndex))
            {
                Dispatcher.UIThread.Post(CenterLyrics);
            }
        };
        Closed += (_, _) =>
        {
            _ticker.Stop();
            _thumbTimer?.Stop();
            _grabber?.Dispose();
            VideoHost.MediaPlayer = null;
            ArcHost.Player = null;
            _vm.Persist?.Invoke(_vm.Session.TimeMs, _vm.Session.LengthMs);
            _vm.Stop();
            if (_hooked is ArcPlaybackSession)
            {
                // libvlc 会话是共享单例不能销毁;Arc 会话按次创建,用完即释。
                _hooked.Dispose();
            }
        };

        _ticker = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background,
            (_, _) =>
            {
                // 续播时机/进度回填/自动连播/歌词推进都在 VM 内处理。
                _vm.RefreshFromPlayer();
                if (_vm.Session.IsPlaying && _vm.Session.LengthMs > 0)
                {
                    _vm.Persist?.Invoke(_vm.Session.TimeMs, _vm.Session.LengthMs);
                }
            });
        _ticker.Start();

        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Space:
                    _vm.ToggleCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Left:
                    _vm.SeekByCommand.Execute(-10);
                    e.Handled = true;
                    break;
                case Key.Right:
                    _vm.SeekByCommand.Execute(10);
                    e.Handled = true;
                    break;
                case Key.Up:
                    _vm.SeekByCommand.Execute(30);
                    e.Handled = true;
                    break;
                case Key.Down:
                    _vm.SeekByCommand.Execute(-30);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    Close();
                    break;
            }
        };
    }

    /// <summary>会话挂接:解绑旧会话事件,按内核类型切宿主并重订事件。</summary>
    private void HookSession(IPlaybackSession session)
    {
        if (_hooked is not null)
        {
            _hooked.Ended -= OnSessionEnded;
            _hooked.Failed -= OnSessionFailed;
            _hooked.SubtitleCueChanged -= OnSubtitleCue;
        }

        _hooked = session;
        session.Ended += OnSessionEnded;
        session.Failed += OnSessionFailed;
        session.SubtitleCueChanged += OnSubtitleCue;

        switch (session)
        {
            case VideoPlayerSession vlc:
                VideoHost.IsVisible = true;
                ArcHost.IsVisible = false;
                VideoHost.MediaPlayer = vlc.Player;
                break;
            case ArcPlaybackSession arc:
                VideoHost.IsVisible = false;
                ArcHost.IsVisible = true;
                ArcHost.Player = arc.Player;
                arc.AttachSurface(ArcHost);
                break;
        }
    }

    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => _vm.Stop());

    private void OnSessionFailed(object? sender, string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // Arc 起播早期失败(进度 <2 秒的本地文件)→ 换 libvlc 重开,保留续播位置;
            // 播放中途的失败只记日志,不打断。
            if (_vm.Session is ArcPlaybackSession && _vm.CanFallbackToVlc && _vm.Session.TimeMs < 2000)
            {
                _vm.ReplaceSessionWithVlc();
                return;
            }

            System.Diagnostics.Trace.WriteLine($"[CView] 播放失败({_vm.Session.EngineName}):{message}");
        });
    }

    private void OnSubtitleCue(object? sender, string? text) => _vm.SubtitleText = text ?? string.Empty;

    // —— 进度条悬停缩略图(Arc 直读会话):移动时记录目标点,防抖后抓帧 —— /

    private ArcFrameGrabber? _grabber;
    private DispatcherTimer? _thumbTimer;
    private long _thumbTargetMs;
    private double _thumbTargetX;

    private void OnSeekSliderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_vm.Session is not ArcPlaybackSession
            || !ArcFrameGrabber.Available
            || _vm.Session.LengthMs <= 0
            || sender is not Avalonia.Controls.Slider slider)
        {
            return;
        }

        var fraction = Math.Clamp(e.GetPosition(slider).X / Math.Max(1, slider.Bounds.Width), 0, 1);
        _thumbTargetMs = (long)(fraction * _vm.Session.LengthMs);
        _thumbTargetX = e.GetPosition(this).X;
        if (_grabber is null)
        {
            _grabber = new ArcFrameGrabber();
            _thumbTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Background,
                (_, _) =>
                {
                    _thumbTimer!.Stop();
                    _ = GrabThumbAsync();
                });
        }

        ShowThumbPlaceholder();
        _thumbTimer!.Stop();
        _thumbTimer.Start();
    }

    private void OnSeekSliderPointerExited(object? sender, RoutedEventArgs e) => SeekPreview.IsVisible = false;

    private async Task GrabThumbAsync()
    {
        if (_grabber is null || _vm.Session is not ArcPlaybackSession)
        {
            return;
        }

        var bitmap = await _grabber.GrabAsync(_vm.Source, _thumbTargetMs);
        if (bitmap is null || _pip)
        {
            return;
        }

        using (bitmap)
        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 80))
        using (var stream = new MemoryStream(data.AsSpan().ToArray()))
        {
            ThumbImage.Source = new Avalonia.Media.Imaging.Bitmap(stream);
            ThumbTime.Text = FormatMs(_thumbTargetMs);
        }
    }

    private void ShowThumbPlaceholder()
    {
        var x = Math.Clamp(_thumbTargetX - 94, 8, Width - 200);
        SeekPreview.Margin = new Avalonia.Thickness(x, 0, 0, 92);
        SeekPreview.IsVisible = !_pip;
        ThumbTime.Text = FormatMs(_thumbTargetMs);
    }

    private static string FormatMs(long ms)
    {
        var total = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{total.Minutes:D2}:{total.Seconds:D2}";
    }

    // —— 画中画:置顶迷你窗;退出还原尺寸与状态 ——

    private bool _pip;
    private double _savedWidth;
    private double _savedHeight;
    private WindowState _savedState;

    private void TogglePip()
    {
        _pip = !_pip;
        _vm.IsPip = _pip;
        TopBar.IsVisible = !_pip;
        BottomBar.IsVisible = !_pip;
        if (_pip)
        {
            _savedWidth = Width;
            _savedHeight = Height;
            _savedState = WindowState;
            WindowState = WindowState.Normal;
            Topmost = true;
            ShowInTaskbar = false;
            Width = 416;
            Height = 254;
        }
        else
        {
            Topmost = false;
            ShowInTaskbar = true;
            Width = _savedWidth;
            Height = _savedHeight;
            WindowState = _savedState;
        }
    }

    // 进度条拖跳:按下停写、松手落点跳转(滑条本身由 VM 的 SeekValue 驱动)。
    private void OnSeekPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm.BeginSeekCommand.Execute(null);
    }

    private void OnSeekPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _vm.EndSeekCommand.Execute(null);
    }

    /// <summary>歌词当前行滚到面板中部;行高约 30px(13 号字 + 10 底距)。</summary>
    private void CenterLyrics()
    {
        if (LyricsScroller.Bounds.Height <= 0 || _vm.LyricCurrentIndex < 0)
        {
            return;
        }

        const double lineExtent = 30;
        var target = _vm.LyricCurrentIndex * lineExtent + lineExtent / 2 - LyricsScroller.Bounds.Height / 2;
        LyricsScroller.Offset = new Vector(0, Math.Max(0, target));
    }
}
