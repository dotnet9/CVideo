using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>内容源管理页:聚合 CMS/网页/M3U 三类真实源;进页自动聚合,行内操作直接落到对应库。</summary>
public partial class SourcesView
{
    private IDisposable? _vmBind;

    public SourcesViewModel? Vm { get; set; }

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

    private void SetNewName(string value)
    {
        if (Vm is not null)
        {
            Vm.NewName = value;
        }
    }

    private void SetNewUrl(string value)
    {
        if (Vm is not null)
        {
            Vm.NewUrl = value;
        }
    }
}
