using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>顶部频道条:数据驱动(Channels + ActiveChannel),点击走频道导航接缝(NavigateToChannelAsync)。</summary>
public partial class ChannelBarView
{
    private IDisposable? _vmBind;

    public ShellViewModel? Vm { get; set; }

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }

    private void Activate(string channel)
    {
        if (Vm is not null)
        {
            _ = Vm.NavigateToChannelAsync(channel);
        }
    }
}
