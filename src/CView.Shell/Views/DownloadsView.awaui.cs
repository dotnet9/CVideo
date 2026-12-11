using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>下载任务页:任务行随 DownloadService 事件自动刷新;加任务/暂停/继续/移除都走真实队列。</summary>
public partial class DownloadsView
{
    private IDisposable? _vmBind;

    public DownloadsViewModel? Vm { get; set; }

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

    private void SetNewTitle(string value)
    {
        if (Vm is not null)
        {
            Vm.NewTitle = value;
        }
    }

    private void SetNewUrl(string value)
    {
        if (Vm is not null)
        {
            Vm.NewUrl = value;
        }
    }

    /// <summary>进度条宽度;总大小未知(服务器不给 Content-Length)显示缓冲动画样式。</summary>
    private string ProgressStyle(DownloadRowViewModel row) =>
        row.TotalBytes > 0 ? $"width:{row.ProgressPercent}%;" : "width:30%;opacity:0.5;";
}
