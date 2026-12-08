using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;

namespace CView.Shell.Views;

/// <summary>
/// 通用输入弹窗(新建歌单/重命名等短文本录入):标题由调用方传;
/// 按钮文案由调用方设置(避免 Shell 层为业务弹窗塞专用资源)。回车提交,Esc 取消。
/// </summary>
public partial class PromptWindow : Window
{
    private bool _submitted;

    public PromptWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ValueInput.Focus();
        ValueInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _submitted = true;
                Close();
            }
        };
    }

    /// <summary>预填标题与初始值后弹给用户;返回输入文本(取消返回 null)。</summary>
    public static async Task<string?> ShowAsync(string title, string? initial, Avalonia.Visual owner,
        string okText, string cancelText)
    {
        var window = new PromptWindow { Title = title };
        window.TitleText.Text = title;
        window.ValueInput.Text = initial ?? string.Empty;
        window.OkBtn.Content = okText;
        window.CancelBtn.Content = cancelText;
        await AppDialogs.ShowModalAsync(owner, window);
        return window._submitted && !string.IsNullOrWhiteSpace(window.ValueInput.Text)
            ? window.ValueInput.Text.Trim()
            : null;
    }

    private void OnOkClicked(object? sender, RoutedEventArgs e)
    {
        _submitted = true;
        Close();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close();
}
