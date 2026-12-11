using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// 收藏 / 追剧聚合页(同一模板两态):Favorites 与 Following 各挂一份 VM,文案按模式区分。
/// </summary>
public partial class CollectionsView
{
    private IDisposable? _vmBind;

    public CollectionsViewModel? Vm { get; set; }

    /// <summary>追剧态 = true(标题/空态文案换成追剧口径)。</summary>
    public bool Following { get; set; }

    public string Title => Tr.R(Following ? Lang.Following.Title : Lang.Favorites.Title);

    public string EmptyTitle => Tr.R(Following ? Lang.Following.EmptyTitle : Lang.Favorites.EmptyTitle);

    public string EmptyHint => Tr.R(Following ? Lang.Following.EmptyHint : Lang.Favorites.EmptyHint);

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

    private void GoDiscover()
    {
        _ = Vm?.DiscoverCommand.ExecuteAsync(null);
    }
}
