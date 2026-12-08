using Avalonia.Controls;
using Avalonia;
using CView.Modules.Video.ViewModels;
using CView.Modules.Video.Views;
using CView.Shell.ViewModels;
using CView.Shell.Views;

namespace CView.Snaps;

/// <summary>Snaps 测试窗口:侧栏 + 包场模块面板(含模块 DataContext),不依赖产品 App 工程。</summary>
public static class SnapsWindow
{
    private static Avalonia.Controls.GridLength MakeGridLength(double v) => new(v, Avalonia.Controls.GridUnitType.Pixel);
    private static Avalonia.Controls.GridLength MakeGridLength(double v, Avalonia.Controls.GridUnitType u) => new(v, u);

    public static Window Create(ShellViewModel vm)
    {
        var window = new Window
        {
            Title = vm.Title,
            Width = 1280,
            Height = 820,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = MakeGridLength(248) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = MakeGridLength(1, Avalonia.Controls.GridUnitType.Star) });

        var sidebar = new ShellSidebarView { DataContext = vm };
        root.Children.Add(sidebar);
        Grid.SetColumn(sidebar, 0);

        var content = new Grid();
        Grid.SetColumn(content, 1);
        root.Children.Add(content);

        // 模块面板:DataContext 绑到各自模块 VM;IsVisible 绑定 Show* 属性(与产品壳一致)。
        void AddModule(Control view, Avalonia.Data.Binding isVisibleBinding, object? moduleVm)
        {
            view.DataContext = moduleVm ?? vm;
            var panel = new Panel();
            panel.Bind(Panel.IsVisibleProperty, isVisibleBinding);
            panel.Children.Add(view);
            content.Children.Add(panel);
        }

        if (vm is VideoAppViewModel video)
        {
            AddModule(new CinemaView(), new Avalonia.Data.Binding("ShowCinema") { Source = vm }, video.CinemaModule);
            AddModule(new NetworkCinemaView(), new Avalonia.Data.Binding("ShowNetworkCinema") { Source = vm }, video.NetworkCinemaModule);
            AddModule(new ResourceView(), new Avalonia.Data.Binding("ShowResource") { Source = vm }, video.ResourceModule);
            AddModule(new TVView(), new Avalonia.Data.Binding("ShowTV") { Source = vm }, video.TvModule);
        }

        // 设置面板(与产品壳共用,DataContext = 壳)
        var settingsPanel = new Panel();
        settingsPanel.Bind(Panel.IsVisibleProperty, new Avalonia.Data.Binding("ShowSettings") { Source = vm });
        var settingsView = new SettingsCoreView { DataContext = vm };
        settingsPanel.Children.Add(settingsView);
        content.Children.Add(settingsPanel);

        window.Content = root;
        window.DataContext = vm;
        return window;
    }
}
