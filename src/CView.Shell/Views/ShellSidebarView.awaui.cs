using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// 壳层侧栏(数据驱动):图库卡 + 分区导航 + 底部状态。
/// 导航结构来自 ShellViewModel.NavItems,产品外壳重写 BuildNavItems 即换侧栏。
/// </summary>
public partial class ShellSidebarView
{
    private IDisposable? _vmBind;

    public ShellViewModel? Vm { get; set; }

    public string LibraryIconKey => IconKey(Vm?.LibraryCardIcon);

    public bool IsDark => Vm?.Appearance.IsDark == true;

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

    /// <summary>侧栏导航:路由规则在 <see cref="ShellNavigation" />(产品侧栏共用)。</summary>
    private async void Activate(string key) => await ShellNavigation.ActivateAsync(Vm!, CurrentWindow, key);

    private async void ChooseLibrary() => await ShellNavigation.ChooseLibraryAsync(Vm!, CurrentWindow);

    private void OpenSettings() => _ = Vm!.NavigateToAsync("settings");

    private void ToggleTheme() => Vm?.Appearance.ToggleCommand.Execute(null);

    private Window? CurrentWindow => Root?.Host?.TopLevel;

    /// <summary>导航图标名(旧 Lucide 枚举名)→ 图标键;未知名回退 film。</summary>
    internal static string IconKey(string? name)
    {
        var key = (name ?? "film").ToLowerInvariant();
        // 旧枚举名与现图标文件的差异别名。
        return key switch
        {
            "images" => "image",
            "gallery" => "image",
            "grid" => "layout-grid",
            "warning" => "triangle-alert",
            _ => key,
        };
    }
}
