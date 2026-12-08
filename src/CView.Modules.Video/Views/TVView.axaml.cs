using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;
using CView.Infrastructure.TV;
using CView.Playback.Engine;

using Lang = CView.Modules.Video.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Modules.Video.Views;

/// <summary>电视直播面板:导入列表、分组频道墙、数字键切台、回看与录制。</summary>
public partial class TVView : UserControl
{
    private DispatcherTimer? _ticker;
    private VideoPlayerSession? _previewSession;
    private DispatcherTimer? _previewDelay;

    public TVView()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            _ticker = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background,
                (_, _) => (DataContext as TVViewModel)?.RefreshNowNext());
            _ticker.Start();
        };
        Unloaded += (_, _) =>
        {
            _ticker?.Stop();
            StopInline();
            HidePreview();
            _previewSession?.Dispose();
            _previewSession = null;
            if (DataContext is TVViewModel fm && fm.IsFullscreen && TopLevel.GetTopLevel(this) is Window w)
            {
                w.WindowState = _preFullscreenState;
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (_boundVm is not null)
            {
                _boundVm.PropertyChanged -= OnVmPropertyChanged;
                _boundVm.PlayRequestedEvent -= OnVmPlayRequested;
                _boundVm.PlayRequested -= OnVmChannelPlayRequested;
            }

            _boundVm = DataContext as TVViewModel;
            if (_boundVm is not null)
            {
                _boundVm.PropertyChanged += OnVmPropertyChanged;
                _boundVm.PlayRequestedEvent += OnVmPlayRequested;
                _boundVm.PlayRequested += OnVmChannelPlayRequested;
                _boundVm.ChannelItems.CollectionChanged += (_, _) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(WireCardPreviews);
            }

            BindMultiviewVideos();
        };
    }

    private TVViewModel? _boundVm;

    /// <summary>内嵌播放会话(面板内视频区);换台/关闭时释放。</summary>
    private VideoPlayerSession? _inlineSession;

    /// <summary>频道级播放(卡片单击/回车/数字键/提醒):内嵌播放。</summary>
    private void OnVmChannelPlayRequested(object? sender, TVChannel channel)
    {
        if (DataContext is TVViewModel vm)
        {
            vm.SelectedItem = vm.ChannelItems.FirstOrDefault(i => i.Channel.Id == channel.Id)
                ?? vm.SelectedItem;
        }

        PlayInline(channel.Name, new Uri(channel.Url), channel.Headers);
    }

    /// <summary>播放请求(直播/回看)统一走面板内播放,不再弹窗。</summary>
    private void OnVmPlayRequested(object? sender, (string Title, Uri Url) request)
    {
        PlayInline(request.Title, request.Url, _boundVm?.PendingHeaders);
    }

    /// <summary>面板内起播:换会话、挂视频宿主、播放;源打不开时状态行报错。</summary>
    private void PlayInline(string title, Uri url, IReadOnlyDictionary<string, string>? headers = null)
    {
        if (DataContext is not TVViewModel vm)
        {
            return;
        }

        StopInline();
        _inlineSession = vm.PlayerFactory();
        InlineVideo.MediaPlayer = _inlineSession.Player;
        _inlineSession.Player.EncounteredError += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                vm.PlayError = Tr.R(Lang.Tv.PlayErrorSignal);
                vm.StatusLine = Tr.R(Lang.Tv.PlayFailed);
            });
        HidePreview();
        vm.PlayingTitle = title;
        vm.PlayError = string.Empty;
        vm.IsFullscreen = false;
        vm.ShowNotice(Tr.F(Lang.Tv.PlayingNowFormat, title));
        vm.IsPlaying = true;
        // 直播 HLS 加大缓冲(4s)抗抖动;网速波动时优先连续性。
        _inlineSession.Play(url, headers, networkCachingMs: 4000);
    }

    /// <summary>停止并释放内嵌播放。</summary>
    private void StopInline()
    {
        HidePreview();
        InlineVideo.MediaPlayer = null;
        _inlineSession?.Dispose();
        _inlineSession = null;
        if (DataContext is TVViewModel vm)
        {
            vm.IsPlaying = false;
        }
    }

    private void OnCloseInlineClicked(object? sender, RoutedEventArgs e) => StopInline();

    /// <summary>全屏前的窗口状态(退出时还原)。</summary>
    private WindowState _preFullscreenState = WindowState.Normal;

    /// <summary>双击视频:进入/退出系统全屏;画面在两个宿主间搬运(MediaPlayer 单实例)。</summary>
    private void ToggleFullscreen()
    {
        if (DataContext is not TVViewModel vm || _inlineSession is null)
        {
            return;
        }

        var top = TopLevel.GetTopLevel(this) as Window;
        if (!vm.IsFullscreen)
        {
            if (top is not null)
            {
                _preFullscreenState = top.WindowState;
                top.WindowState = WindowState.FullScreen;
            }

            InlineVideo.MediaPlayer = null;
            FullVideo.MediaPlayer = _inlineSession.Player;
            vm.IsFullscreen = true;
            vm.StatusLine = Tr.R(Lang.Tv.FullscreenHintCs);
        }
        else
        {
            FullVideo.MediaPlayer = null;
            if (top is not null)
            {
                top.WindowState = _preFullscreenState;
            }

            InlineVideo.MediaPlayer = _inlineSession.Player;
            vm.IsFullscreen = false;
        }
    }

    private void OnVideoDoubleTapped(object? sender, RoutedEventArgs e)
    {
        ToggleFullscreen();
        e.Handled = true;
    }

    private void OnExitFullscreenClicked(object? sender, RoutedEventArgs e) => ToggleFullscreen();

    /// <summary>槽位或开关变化时重绑四路 VideoView(VideoView 靠代码后置挂 MediaPlayer)。</summary>
    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TVViewModel.Slots) or nameof(TVViewModel.IsMultiview))
        {
            BindMultiviewVideos();
            Avalonia.Threading.Dispatcher.UIThread.Post(WireCardPreviews);
        }
    }

    private void BindMultiviewVideos()
    {
        if (DataContext is not TVViewModel vm)
        {
            return;
        }

        var slots = vm.Slots;
        MultiVideo0.MediaPlayer = slots[0]?.Session.Player;
        MultiVideo1.MediaPlayer = slots[1]?.Session.Player;
        MultiVideo2.MediaPlayer = slots[2]?.Session.Player;
        MultiVideo3.MediaPlayer = slots[3]?.Session.Player;
    }

    private void OnCloseCell(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TVViewModel vm
            || sender is not Avalonia.Controls.Button { Tag: int index })
        {
            return;
        }

        if (vm.Slots[index] is { } cell)
        {
            vm.CloseMultiviewCell(cell);
        }
    }

    private void OnPromoteCell(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TVViewModel vm
            || sender is not Avalonia.Controls.Button { Tag: int index })
        {
            return;
        }

        if (vm.Slots[index] is { } cell)
        {
            vm.PromoteMultiviewCell(cell);
        }
    }

    private void Play(TVChannel channel)
    {
        if (DataContext is not TVViewModel vm)
        {
            return;
        }

        vm.TouchRecent(channel);
        // 直播固定 libvlc(MF 不接 HLS);面板内播放,不再弹窗;频道自带防盗链/UA 头透传。
        PlayInline(channel.Name, new Uri(channel.Url), channel.Headers);
    }

    /// <summary>点时间轴条目:过去的回看、未来的设提醒(口径在 VM)。</summary>
    private void OnTimelineClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TVViewModel vm
            && sender is Avalonia.Controls.Button { DataContext: TVViewModel.TVTimelineItem item })
        {
            vm.TimelineItemClicked(item);
        }
    }

    /// <summary>数字键切台、↑↓ 换台、回车开播;输入框聚焦时不拦。</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TVViewModel vm
            || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        if (e.Key == Key.Escape && vm.IsFullscreen)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }

        var digit = e.Key switch
        {
            Key.D0 or Key.NumPad0 => '0',
            Key.D1 or Key.NumPad1 => '1',
            Key.D2 or Key.NumPad2 => '2',
            Key.D3 or Key.NumPad3 => '3',
            Key.D4 or Key.NumPad4 => '4',
            Key.D5 or Key.NumPad5 => '5',
            Key.D6 or Key.NumPad6 => '6',
            Key.D7 or Key.NumPad7 => '7',
            Key.D8 or Key.NumPad8 => '8',
            Key.D9 or Key.NumPad9 => '9',
            _ => default(char?),
        };

        if (digit is { } d)
        {
            vm.AppendDigit(d);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            vm.CycleChannelCommand.Execute(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            vm.CycleChannelCommand.Execute(1);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space)
        {
            vm.PlayCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void OnImportFileClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || DataContext is not TVViewModel vm)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.R(Lang.Tv.M3uPickerTitle),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Tr.R(Lang.Tv.M3uFileType)) { Patterns = ["*.m3u", "*.m3u8", "*.txt"] },
            ],
        });

        if (files.Count > 0)
        {
            await vm.ImportFromFileAsync(files[0].Path.LocalPath);
        }
    }

    private async void OnSourcesImportClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || DataContext is not TVViewModel vm)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.R(Lang.Tv.CatalogPickerTitle),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Tr.R(Lang.Tv.CatalogFileType)) { Patterns = ["*.json"] }],
        });

        if (files.Count > 0)
        {
            await vm.ImportSourcesFileAsync(files[0].Path.LocalPath);
        }
    }

    private async void OnSourcesExportClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || DataContext is not TVViewModel vm)
        {
            return;
        }

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.R(Lang.Tv.ExportCatalogTitle),
            SuggestedFileName = "cview-television.sources.json",
            FileTypeChoices = [new FilePickerFileType(Tr.R(Lang.Tv.CatalogFileType)) { Patterns = ["*.json"] }],
        });

        if (file?.Path.LocalPath is { } path)
        {
            await vm.ExportSourcesFileAsync(path);
        }
    }

    // —— 悬浮直播预览:单会话静音小窗,贴在卡片上方;0.5s 延迟防误触 ——

    private void WireCardPreviews()
    {
        if (_boundVm is null)
        {
            return;
        }

        foreach (var card in this.GetVisualDescendants().OfType<TVChannelCardView>())
        {
            card.EnsurePreviewWired(OnCardPreviewRequested, OnCardPreviewClosed);
        }
    }

    private void OnCardPreviewRequested(object? sender, TVChannelItemViewModel item)
    {
        if (DataContext is not TVViewModel vm || vm.PreviewFactory is null)
        {
            return;
        }

        // 正在内嵌播的频道不再弹预览(避免同流双解码)。
        if (vm.IsPlaying && vm.PlayingTitle == item.Channel.Name)
        {
            HidePreview();
            return;
        }

        var card = sender as Control;
        _previewDelay?.Stop();
        _previewDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background,
            (_, _) =>
            {
                _previewDelay?.Stop();
                if (card is not null)
                {
                    ShowPreview(card, vm, item.Channel);
                }
            });
        _previewDelay.Start();
    }

    private void OnCardPreviewClosed(object? sender, EventArgs e) => HidePreview();

    private void ShowPreview(Control anchor, TVViewModel vm, TVChannel channel)
    {
        try
        {
            // 预览用独立核心:与主播放的共享核心完全隔离,杜绝并发建 Media 的原生竞态。
            _previewSession ??= VideoPlayerSession.CreateStandalone();

            // 定位:卡片上方 8px,横向以卡片中心对齐,钳制在面板内。
            var matrix = anchor.TransformToVisual(this) ?? Avalonia.Matrix.Identity;
            var center = new Point(anchor.Bounds.Width / 2, 0).Transform(matrix);
            var left = Math.Clamp(center.X - 120, 8, Math.Max(8, Bounds.Width - 248));
            var top = center.Y - 150;
            if (top < 8)
            {
                top = center.Y + anchor.Bounds.Height + 8;
            }

            PreviewLayer.RenderTransform = new Avalonia.Media.TranslateTransform(left, top);
            PreviewLayer.IsVisible = true;
            PreviewVideo.MediaPlayer = _previewSession.Player;
            _previewSession.Player.Mute = true;
            _previewSession.Play(new Uri(channel.Url), channel.Headers, networkCachingMs: 1500);
        }
        catch (Exception)
        {
            HidePreview();
        }
    }

    private void HidePreview()
    {
        _previewDelay?.Stop();
        PreviewLayer.IsVisible = false;
        // 停播延后:与原生窗口解绑错峰,避开 libvlc 停止时对已拆宿主的访问崩溃。
        var session = _previewSession;
        if (session is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200);
                    session.Player.Stop();
                }
                catch
                {
                    // 会话可能已释放。
                }
            });
        }
    }

    /// <summary>列表行单击即播(与卡片单击一致)。</summary>
    private void OnChannelTapped(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TVViewModel vm && sender is Border { DataContext: TVChannelItemViewModel item })
        {
            vm.SelectedItem = item;
            Play(item.Channel);
            e.Handled = true;
        }
    }

    private void OnChannelDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TVViewModel vm && sender is Border { DataContext: TVChannelItemViewModel item })
        {
            vm.SelectedItem = item;
            Play(item.Channel);
            e.Handled = true;
        }
    }

    /// <summary>点选播放列表行。</summary>
    private void OnPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TVViewModel vm && sender is TKCode.Arc.Button { DataContext: CView.Infrastructure.TV.TVPlaylist playlist })
        {
            vm.SelectedPlaylist = playlist;
        }
    }
}
