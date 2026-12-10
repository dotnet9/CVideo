using AwAUI.UI;
using CView.Shell.Ui;
using CView.Shell.ViewModels;

namespace CView.Shell.Views;

/// <summary>观看历史页:真实播放记录陈列,重播/删除/清空都直接落到当前库的历史库。</summary>
public partial class HistoryView
{
    private IDisposable? _vmBind;

    public HistoryViewModel? Vm { get; set; }

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        Vm?.RefreshCommand.Execute(null);
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }
}
