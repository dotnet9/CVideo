using AwAUI.Media;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Infrastructure.TV;
using CVideo.Modules.Video.ViewModels;
using CVideo.Playback;
using CVideo.Playback.AwMedia;
using CVideo.Shell;
using CVideo.Shell.Ui;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.Views;

/// <summary>
/// 电视直播面板:导入列表、分组频道墙、数字键切台、回看与录制。
/// 播放:面板内 MediaControllerSession(libvlc 后端,HLS/防盗链头),双击进系统全屏,Esc 同效。
/// </summary>
public partial class TvView
{
    private readonly Ref<Element> _rootRef = new();
    private readonly State<MediaController?> _controller = new((MediaController?)null);
    private readonly State<MediaBackend?> _backend = new((MediaBackend?)null);

    private IDisposable? _vmBind;
    private System.Threading.Timer? _ticker;

    /// <summary>内嵌播放会话(面板内视频区);换台/关闭时释放。</summary>
    private MediaControllerSession? _inlineSession;

    /// <summary>全屏前的窗口状态(退出时还原)。</summary>
    private WindowState _preFullscreenState = WindowState.Normal;

    /// <summary>双击判定:上一次画面点击的节拍(450ms 内二次点击 = 双击)。</summary>
    private long _lastVideoClickTicks;

    private TVViewModel? _vm;

    /// <summary>电视面板 VM(开库重建模块时会换实例:setter 里重挂事件与绑定)。</summary>
    public TVViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value))
            {
                return;
            }

            // 归还旧 VM 的界面态:停播、退出系统全屏。
            StopInline();
            if (_vm is { IsFullscreen: true } oldFullscreen && TopWindow is { } oldWindow)
            {
                oldWindow.WindowState = _preFullscreenState;
                oldFullscreen.IsFullscreen = false;
            }

            if (_vm is { } old)
            {
                old.PlayRequested -= OnVmChannelPlayRequested;
                old.PlayRequestedEvent -= OnVmPlayRequested;
            }

            _vm = value;
            if (_vm is { } vm)
            {
                vm.PlayRequested += OnVmChannelPlayRequested;
                vm.PlayRequestedEvent += OnVmPlayRequested;
            }

            _vmBind?.Dispose();
            _vmBind = VmBinder.Attach(_vm, Invalidate);
            Invalidate();
        }
    }

    private Window? TopWindow => Root?.Host?.TopLevel;

    protected override void OnMount()
    {
        if (_vmBind is null)
        {
            _vmBind = VmBinder.Attach(_vm, Invalidate);
        }

        // 每分钟刷一次选中频道的正在播/下一档与时间轴。
        _ticker = new System.Threading.Timer(
            _ => AwUi.Post(() => Vm?.RefreshNowNext()), null,
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        AwUi.Post(() => _rootRef.Current?.Focus());
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _ticker?.Dispose();
        _ticker = null;
        StopInline();
        if (Vm is { IsFullscreen: true } fullscreenVm && TopWindow is { } window)
        {
            window.WindowState = _preFullscreenState;
            fullscreenVm.IsFullscreen = false;
        }

        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }

    // —— 播放(面板内单路) ——

    /// <summary>频道级播放(卡片单击/回车/数字键/提醒):内嵌播放。</summary>
    private void OnVmChannelPlayRequested(object? sender, TVChannel channel)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        vm.SelectedItem = vm.ChannelItems.FirstOrDefault(i => i.Channel.Id == channel.Id) ?? vm.SelectedItem;
        PlayInline(channel.Name, new Uri(channel.Url), channel.Headers);
    }

    /// <summary>播放请求(直播/回看/时间轴)统一走面板内播放。</summary>
    private void OnVmPlayRequested(object? sender, (string Title, Uri Url) request) =>
        PlayInline(request.Title, request.Url, Vm?.PendingHeaders);

    /// <summary>面板内起播:换会话(libvlc 直播管线)、挂控制器、播放;源失败时画面报错。</summary>
    private void PlayInline(string title, Uri url, IReadOnlyDictionary<string, string>? headers = null)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        StopInline();
        var session = new MediaControllerSession(PlaybackRouter.VlcBackend, useAppSubtitles: false);
        _inlineSession = session;
        session.Failed += OnSessionFailed;
        _controller.Value = session.Controller;
        _backend.Value = session.ExplicitBackend;
        HideFullscreen();
        vm.PlayingTitle = title;
        vm.PlayError = string.Empty;
        vm.ShowNotice(Tr.F(Lang.Tv.PlayingNowFormat, title));
        vm.IsPlaying = true;
        session.PlayWithHeaders(url, headers);
    }

    /// <summary>停止并释放内嵌播放。</summary>
    private void StopInline()
    {
        if (_inlineSession is { } session)
        {
            session.Failed -= OnSessionFailed;
            try
            {
                session.Stop();
                session.Dispose();
            }
            catch
            {
                // 会话可能已被宿主释放。
            }

            _inlineSession = null;
        }

        _controller.Value = null;
        _backend.Value = null;
        if (Vm is { } vm)
        {
            vm.IsPlaying = false;
        }
    }

    private void OnSessionFailed(object? sender, string message) => AwUi.Post(() =>
    {
        if (Vm is not { } vm)
        {
            return;
        }

        vm.PlayError = Tr.R(Lang.Tv.PlayErrorSignal);
        vm.StatusLine = Tr.R(Lang.Tv.PlayFailed);
    });

    // —— 全屏 ——

    /// <summary>双击视频(450ms 内两次点击):进入/退出系统全屏;Esc 同效。</summary>
    private void OnVideoClick()
    {
        var now = Environment.TickCount64;
        if (now - _lastVideoClickTicks < 450)
        {
            _lastVideoClickTicks = 0;
            ToggleFullscreen();
            return;
        }

        _lastVideoClickTicks = now;
    }

    private void ToggleFullscreen()
    {
        if (Vm is not { } vm || _inlineSession is null)
        {
            return;
        }

        var window = TopWindow;
        if (!vm.IsFullscreen)
        {
            if (window is not null)
            {
                _preFullscreenState = window.WindowState;
                window.WindowState = WindowState.FullScreen;
            }

            vm.IsFullscreen = true;
            vm.StatusLine = Tr.R(Lang.Tv.FullscreenHintCs);
        }
        else
        {
            HideFullscreen();
        }
    }

    /// <summary>退出全屏:还原窗口状态(画面同一控制器,随挂载回面板内播放器)。</summary>
    private void HideFullscreen()
    {
        if (Vm is not { IsFullscreen: true } vm)
        {
            return;
        }

        if (TopWindow is { } window)
        {
            window.WindowState = _preFullscreenState;
        }

        vm.IsFullscreen = false;
    }

    // —— 键盘:数字键切台、↑↓ 换台、回车开播;输入框聚焦时不拦 ——

    private void OnKey(KeyEvent e)
    {
        if (Vm is not { } vm || e.Target is InputElement)
        {
            return;
        }

        switch (e.Key)
        {
            case "Escape":
                HideFullscreen();
                e.PreventDefault();
                break;
            case "ArrowUp":
                vm.CycleChannelCommand.Execute(-1);
                e.PreventDefault();
                break;
            case "ArrowDown":
                vm.CycleChannelCommand.Execute(1);
                e.PreventDefault();
                break;
            case "Enter" or " ":
                vm.PlayCommand.Execute(null);
                e.PreventDefault();
                break;
            default:
                if (e.Key.Length == 1 && char.IsAsciiDigit(e.Key[0]))
                {
                    vm.AppendDigit(e.Key[0]);
                    e.PreventDefault();
                }

                break;
        }
    }

    // —— 播放列表与源管理 ——

    /// <summary>点选播放列表行。</summary>
    private void SelectPlaylist(TVPlaylist playlist)
    {
        if (Vm is { } vm)
        {
            vm.SelectedPlaylist = playlist;
        }
    }

    private async void ImportFile()
    {
        if (TopWindow?.StorageProvider is not { } storage || Vm is not { } vm)
        {
            return;
        }

        try
        {
            var m3uType = new FilePickerFileType(Tr.R(Lang.Tv.M3uFileType));
            m3uType.Patterns.Add("*.m3u");
            m3uType.Patterns.Add("*.m3u8");
            m3uType.Patterns.Add("*.txt");
            var options = new FilePickerOptions { Title = Tr.R(Lang.Tv.M3uPickerTitle) };
            options.FileTypes.Add(m3uType);
            var file = await storage.OpenFileAsync(options);
            if (file is not null)
            {
                await vm.ImportFromFileAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            vm.StatusLine = ex.Message;
        }
    }

    private async void ImportSources()
    {
        if (TopWindow?.StorageProvider is not { } storage || Vm is not { } vm)
        {
            return;
        }

        try
        {
            var options = CatalogPickerOptions(Tr.R(Lang.Tv.CatalogPickerTitle));
            var file = await storage.OpenFileAsync(options);
            if (file is not null)
            {
                await vm.ImportSourcesFileAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            vm.StatusLine = Tr.F(Lang.Vm.CatalogImportFailedFormat, ex.Message);
        }
    }

    private async void ExportSources()
    {
        if (TopWindow?.StorageProvider is not { } storage || Vm is not { } vm)
        {
            return;
        }

        try
        {
            var options = CatalogPickerOptions(Tr.R(Lang.Tv.ExportCatalogTitle));
            options.SuggestedFileName = "cvideo-television.sources.json";
            options.DefaultExtension = "json";
            var file = await storage.SaveFileAsync(options);
            if (file is not null)
            {
                await vm.ExportSourcesFileAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            vm.StatusLine = Tr.F(Lang.Vm.CatalogExportFailedFormat, ex.Message);
        }
    }

    /// <summary>源清单 JSON 的选择器选项(FileTypes/Patterns 是只读集合,逐项 Add)。</summary>
    private static FilePickerOptions CatalogPickerOptions(string title)
    {
        var jsonType = new FilePickerFileType(Tr.R(Lang.Tv.CatalogFileType));
        jsonType.Patterns.Add("*.json");
        var options = new FilePickerOptions { Title = title };
        options.FileTypes.Add(jsonType);
        return options;
    }

    // —— 频道墙 ——

    /// <summary>列表行单击即播(与卡片单击一致)。</summary>
    private void PlayListRow(TVChannelItemViewModel item)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        vm.SelectedItem = item;
        vm.PlayChannel(item);
    }

    // —— 多画面 ——

    /// <summary>点格子:关掉多画面,该频道回全屏单路。</summary>
    private void PromoteCell(MultiviewCellViewModel cell) => Vm?.PromoteMultiviewCell(cell);

    /// <summary>关掉一路:停播并释放该路会话。</summary>
    private void CloseCell(MultiviewCellViewModel cell) => Vm?.CloseMultiviewCell(cell);
}
