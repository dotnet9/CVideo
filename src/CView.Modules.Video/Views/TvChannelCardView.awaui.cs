using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell.Ui;

namespace CVideo.Modules.Video.Views;

/// <summary>频道卡:台标懒加载,单击选中并开播;选中态由条目 VM 驱动。</summary>
public partial class TvChannelCardView
{
    private IDisposable? _itemBind;
    private bool _logoRequested;

    /// <summary>频道条目(一行频道数据)。</summary>
    public TVChannelItemViewModel? Item { get; set; }

    /// <summary>宿主(电视面板 VM):台标加载与播放都走它。</summary>
    public TVViewModel? Host { get; set; }

    protected override void OnMount()
    {
        // 台标/选中态在条目 VM 上,单独挂一份绑定让卡片跟着重渲染。
        _itemBind = VmBinder.Attach(Item, Invalidate);
        if (!_logoRequested && Item is { } item && Host is { } vm)
        {
            _logoRequested = true;
            vm.LoadLogoFor(item);
        }

        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _itemBind?.Dispose();
        _itemBind = null;
        _logoRequested = false; // 重挂时重新申请(台标可能已被面板清缓存)。
        base.OnUnmount();
    }

    /// <summary>单击即播:选中条目后走面板的 Play 命令(面板内嵌播放)。</summary>
    private void OnTapped()
    {
        if (Item is not { } item || Host is not { } vm)
        {
            return;
        }

        vm.SelectedItem = item;
        vm.PlayCommand.Execute(null);
    }
}
