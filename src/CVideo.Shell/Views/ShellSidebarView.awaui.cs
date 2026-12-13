using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>
/// 壳层侧栏(数据驱动,严格对齐原型 rail):纯文字导航行 + 留白分组。
/// 导航结构来自 ShellViewModel.NavItems,产品外壳重写 BuildNavItems 即换侧栏。
/// </summary>
public partial class ShellSidebarView
{
    private IDisposable? _vmBind;

    public ShellViewModel? Vm { get; set; }

    public bool IsDark => Vm?.Appearance.IsDark == true;

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        // 拖入视频即播(主窗 HWND 上注册 OLE 拖放);挂载时 Host 可能未就绪,延迟一拍再取 HWND。
        AwUi.Post(() =>
        {
            var window = Root?.Host?.TopLevel;
            if (window is { } win && win.Host?.Window is AwAUI.Win32.Win32Window win32 && win32.Handle != nint.Zero)
            {
                Platform.FileDropTarget.Register(win32.Handle, files => Vm?.PlayDroppedFiles(files));
            }
        });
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
