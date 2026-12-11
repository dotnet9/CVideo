using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Modules.Video.Views;
using CVideo.Shell.Product;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;
using CVideo.Shell.Views;

namespace CVideo.Snaps;

/// <summary>Snaps 用的 ShellProduct:与产品宿主同一份 product.json,数据根落在临时目录。</summary>
public static class SnapsProduct
{
    public static ShellProduct Value { get; } =
        ShellProductFileLoader.Load(
            FindRepoRoot() is { } root
                ? Path.Combine(root, "brand", "cvideo", "product.json")
                : "product.json",
            Path.Combine(Path.GetTempPath(), "cvideo-snaps-lib", "product-root"),
            "cvideo");

    internal static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CVideo.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName;
    }
}

/// <summary>Snaps 专用 Application:单视图生命周期挂 SnapsShell(与产品壳同构,无标题栏/欢迎窗)。</summary>
public sealed class SnapsApplication(VideoAppViewModel vm) : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is SingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new SnapsShell(vm);
        }
    }
}

/// <summary>快照壳:数据驱动侧栏 + 模块面板(与 ProductShellView 同一结构,免产品工程依赖)。</summary>
public sealed partial class SnapsShell : Component
{
    private readonly VideoAppViewModel _vm;
    private IDisposable? _vmBind;

    public SnapsShell(VideoAppViewModel vm)
    {
        _vm = vm;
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

    protected override Node Build()
    {
        var content = _vm.ShowSettings
            ? (Node)new SettingsView { Vm = _vm }
            : _vm.ShowCinema && _vm.CinemaModule is { } cinema
                ? new CinemaView { Vm = cinema }
                : _vm.ShowNetworkCinema && _vm.NetworkCinemaModule is { } net
                    ? new NetworkCinemaView { Vm = net }
                    : _vm.ShowResource && _vm.ResourceModule is { } resource
                        ? new ResourceView { Vm = resource }
                        : _vm.ShowTV && _vm.TvModule is { } tv
                            ? new TvView { Vm = tv }
                            : _vm.ShowAi && _vm.AiModule is { } ai
                                ? new AiView { Vm = ai }
                                : new Div { Children = [new Text(_vm.StatusLine)] };

        return new Div
        {
            Style = "display:flex;flex-direction:row;width:100%;height:100%;background:var(--background);",
            Children =
            [
                new ShellSidebarView { Vm = _vm },
                new Div
                {
                    Style = "flex:1;min-width:0;min-height:0;overflow:hidden;",
                    Children = [content],
                },
            ],
        };
    }
}
