using Avalonia.Controls;
using Avalonia.Interactivity;
using CView.Shell.ViewModels;

namespace CView.Shell.Views;

/// <summary>
/// 设置页共享核心:按序摆开外观 / AI 助理 / 本地语言模型 / MCP 服务四个分区(<see cref="Settings.SettingsSection" /> 家族),
/// 末尾一颗保存键。各分区的交互都在自己的视图里,这里只管顺序与保存。
/// </summary>
public partial class SettingsCoreView : UserControl
{
    private ShellViewModel? Vm => DataContext as ShellViewModel;

    public SettingsCoreView()
    {
        InitializeComponent();
    }

    private void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        Vm?.SaveAppSettings();
        LocalLlm.Refresh(); // 保存改写了开关记忆与档位:本地模型卡刷一次
    }
}
