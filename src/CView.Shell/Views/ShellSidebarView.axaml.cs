using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using CView.Shell.ViewModels;
using MenuEntry = TKCode.Arc.MenuEntry;
using TKCode.Arc.Icons.Lucide;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views;

/// <summary>
/// 壳层侧栏(数据驱动):图库卡 + 分区导航 + 底部状态。
/// 导航结构来自 ShellViewModel.NavItems,产品外壳重写 BuildNavItems 即换侧栏。
/// </summary>
public partial class ShellSidebarView : UserControl
{
    private ShellViewModel Vm => (ShellViewModel)DataContext!;

    public ShellSidebarView()
    {
        AvaloniaXamlLoader.Load(this);
        // 产品源项(action:source:{id})右键 → 删除确认菜单。
        ContextRequested += OnSidebarContextRequested;
    }

    /// <summary>侧边导航:Tag 携带模块键;路由规则在 <see cref="ShellNavigation" />(产品自绘侧栏共用)。</summary>
    private async void OnNavClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
        {
            await ShellNavigation.ActivateAsync(Vm, this, key);
        }
    }

    private async void OnChooseLibraryClicked(object? sender, RoutedEventArgs e)
    {
        await ShellNavigation.ChooseLibraryAsync(Vm, this);
    }

    /// <summary>在线源项右键:在指针处弹「删除源」菜单,确认后删除该源(含已拉取站点;侧栏即时重建)。</summary>
    private void OnSidebarContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!e.TryGetPosition(this, out var pt))
        {
            return;
        }

        var hit = this.InputHitTest(pt) as Avalonia.Visual;
        for (var node = hit; node is not null; node = node.GetVisualParent())
        {
            if (node is Button { Tag: string tag } btn
                && tag.StartsWith("action:source:", StringComparison.Ordinal)
                && Vm is CView.Shell.ViewModels.ShellViewModel shellVm)
            {
                e.Handled = true;
                ArcMenu.Show(btn, e.TryGetPosition(btn, out var at) ? at : null, new MenuEntry
                {
                    Header = Lang.Sidebar.RemoveSource,
                    Command = new RelayCommandWrapper(() => _ = RemoveSourceAsync(shellVm, tag)),
                });
                return;
            }
        }
    }

    private async Task RemoveSourceAsync(CView.Shell.ViewModels.ShellViewModel shellVm, string tag)
    {
        var id = long.Parse(tag["action:source:".Length..]);
        var name = shellVm.NavItems.FirstOrDefault(n => n.Module == tag)?.Label ?? tag;
        if (await ConfirmWindow.ShowAsync(Lang.Sidebar.RemoveSource, Tr.F(Lang.Sidebar.RemoveConfirmFormat, name), this))
        {
            shellVm.RunSidebarAction($"removesource:{id}");
        }
    }

    /// <summary>最小命令包装(动态菜单项;项目无现成 DelegateCommand)。</summary>
    private sealed class RelayCommandWrapper(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }

    /// <summary>左下角设置按钮:等价于导航到设置页。</summary>
    private void OnSettingsClicked(object? sender, RoutedEventArgs e)
    {
        _ = Vm.NavigateToAsync("settings");
    }
}

/// <summary>Lucide 图标名 → 枚举;未知名回退 Images。</summary>
public sealed class LucideKindConverter : Avalonia.Data.Converters.IValueConverter
{
    public object? Convert(object? value, System.Type targetType, object? parameter, CultureInfo culture) =>
        value is string name
        && System.Enum.TryParse(name, ignoreCase: true, out LucideIconKind kind)
            ? kind
            : LucideIconKind.Images;

    public object? ConvertBack(object? value, System.Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString();
}

/// <summary>模式色资源键 → 画刷(应用级资源查找)。</summary>
public sealed class ResourceKeyToBrushConverter : Avalonia.Data.Converters.IValueConverter
{
    public object? Convert(object? value, System.Type targetType, object? parameter, CultureInfo culture) =>
        value is string key
        && Application.Current?.TryFindResource(key, out var resource) == true
            ? resource as IBrush
            : Brushes.Transparent;

    public object? ConvertBack(object? value, System.Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>子级行图标 14,模块行图标 16。</summary>
public sealed class NavIconSizeConverter : Avalonia.Data.Converters.IValueConverter
{
    public object Convert(object? value, System.Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? 14d : 16d;

    public object? ConvertBack(object? value, System.Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
