using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using TKCode.Arc;

using CView.Shell.ViewModels;
namespace CVideo.App;

/// <summary>CVideo 主窗口:壳层宿主(ArcWindow 自绘标题栏)。</summary>
public partial class MainWindow : ArcWindow
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>标题栏搜索:回车走功能搜索;Shift+Enter / 右侧按钮发给 AI 助手浮窗。</summary>
    private void OnSearchKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (DataContext is not ShellViewModel vm)
        {
            return;
        }

        if (e.Key == Avalonia.Input.Key.Enter)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift))
            {
                _ = vm.AskAiCommand.ExecuteAsync(null);
            }
            else
            {
                _ = vm.SubmitTitleSearchCommand.ExecuteAsync(null);
            }
        }
    }

    /// <summary>「问 AI」按钮:展开浮窗并把标题栏输入直接发给助手。</summary>
    private void OnAskAiClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel vm)
        {
            _ = vm.AskAiCommand.ExecuteAsync(null);
        }
    }
}
