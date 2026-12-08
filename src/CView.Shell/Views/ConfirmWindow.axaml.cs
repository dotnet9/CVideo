using Avalonia.Controls;
using Avalonia.Interactivity;

namespace CView.Shell.Views;

/// <summary>
/// 通用确认弹窗(删除源等不可逆操作的二次确认):标题/正文由调用方传,按钮文案走 Shell 资源。
/// <see cref="ShowAsync" /> 经 <see cref="AppDialogs.ShowModalAsync" /> 弹出,返回是否确认。
/// </summary>
public partial class ConfirmWindow : Window
{
    private bool _confirmed;

    public ConfirmWindow()
    {
        InitializeComponent();
    }

    /// <summary>预填标题与正文后弹给用户;关闭窗口按取消算。</summary>
    public static async Task<bool> ShowAsync(string title, string message, Avalonia.Visual owner)
    {
        var window = new ConfirmWindow
        {
            Title = title,
        };
        window.TitleText.Text = title;
        window.MessageText.Text = message;
        await AppDialogs.ShowModalAsync(owner, window);
        return window._confirmed;
    }

    private void OnOkClicked(object? sender, RoutedEventArgs e)
    {
        _confirmed = true;
        Close();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close();
}
