using Avalonia.Controls;
using Avalonia.Interactivity;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;

namespace CView.Modules.Video.Views;

/// <summary>CVideo 设置页:媒体库入口、模块开关、TMDB 刮削(共享核心嵌底部)。</summary>
public partial class VideoSettingsView : UserControl
{
    private VideoAppViewModel? Vm => DataContext as VideoAppViewModel;

    public VideoSettingsView()
    {
        InitializeComponent();
    }

    private void OnWelcomeClicked(object? sender, RoutedEventArgs e) => Vm?.OpenWelcomeCommand.Execute(null);
}
