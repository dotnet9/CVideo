using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>个人中心:本地观影者卡 + 真实入口宫格(历史/收藏/追剧/播放列表/下载/设置),导航都走壳层接缝。</summary>
public partial class ProfileView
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

    private void Navigate(string module)
    {
        if (Vm is not null)
        {
            _ = Vm.NavigateToAsync(module);
        }
    }

    private void GoHistory() => Navigate("history");

    private void GoFavorites() => Navigate("favorites");

    private void GoFollowing() => Navigate("following");

    /// <summary>「播放列表」入口:播放列表管理落在电视页(真实功能位),原型 playlist 独立页待真实队列服务后另立。</summary>
    private void GoPlaylist() => Navigate("tv");

    private void GoDownloads() => Navigate("downloads");

    private void OpenSettings() => Navigate("settings");
}
