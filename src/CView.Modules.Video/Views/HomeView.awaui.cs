using CView.Modules.Video.ViewModels;
using CView.Shell.Ui;

namespace CView.Modules.Video.Views;

/// <summary>CVideo 首页:使用本地媒体库与网络影院真实数据,快捷入口直达现有模块。</summary>
public partial class HomeView
{
    private VideoAppViewModel? _vm;
    private IDisposable? _vmBind;

    public VideoAppViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value)) return;
            _vmBind?.Dispose();
            _vm = value;
            _vmBind = IsMounted ? VmBinder.Attach(_vm, Invalidate) : null;
            Invalidate();
        }
    }

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(_vm, Invalidate);
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }
}
