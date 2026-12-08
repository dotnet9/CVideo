using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;

namespace CView.Modules.Video.Views;

/// <summary>频道卡:台标懒加载,单击选中、双击开播。</summary>
public partial class TVChannelCardView : UserControl
{
    public static readonly StyledProperty<object?> HostProperty =
        AvaloniaProperty.Register<TVChannelCardView, object?>(nameof(Host));

    private bool _logoRequested;

    public TVChannelCardView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => _logoRequested = false;
    }

    /// <summary>宿主(电视面板 VM),台标加载走它的内存缓存。</summary>
    public object? Host
    {
        get => GetValue(HostProperty);
        set => SetValue(HostProperty, value);
    }

    /// <summary>悬浮进入:请求弹出静音直播预览。</summary>
    public event EventHandler<TVChannelItemViewModel>? PreviewRequested;

    /// <summary>悬浮离开:收起预览。</summary>
    public event EventHandler? PreviewClosed;

    private void OnPreviewPointerEntered(object? sender, PointerEventArgs e)
    {
        if (DataContext is TVChannelItemViewModel item)
        {
            PreviewRequested?.Invoke(this, item);
        }
    }

    private void OnPreviewPointerExited(object? sender, PointerEventArgs e)
    {
        PreviewClosed?.Invoke(this, EventArgs.Empty);
    }

    private bool _previewWired;

    /// <summary>宿主面板挂接预览事件(幂等,由面板在卡片就绪后调用)。</summary>
    public void EnsurePreviewWired(EventHandler<TVChannelItemViewModel> requested, EventHandler closed)
    {
        if (_previewWired)
        {
            return;
        }

        _previewWired = true;
        PreviewRequested += requested;
        PreviewClosed += closed;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_logoRequested || Host is not TVViewModel vm || DataContext is not TVChannelItemViewModel item)
        {
            return;
        }

        _logoRequested = true;
        vm.LoadLogoFor(item);
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is TVChannelItemViewModel item && Host is TVViewModel vm)
        {
            vm.SelectedItem = item;
            // 单击即播(面板内嵌,换台即点):IPTV 惯例;双击走同一路径幂等。
            vm.PlayCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is TVChannelItemViewModel item && Host is TVViewModel vm)
        {
            vm.SelectedItem = item;
            vm.PlayCommand.Execute(null);
        }
    }
}
