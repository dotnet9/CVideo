using Avalonia.Controls;
using Avalonia.Interactivity;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views;

/// <summary>
/// MCP 写操作确认弹窗:外部 AI 客户端要改图库数据时先问用户。
/// <see cref="ConfirmAsync" /> 返回放行结果与「本次运行不再询问」标记,由调用方按工具记忆。
/// </summary>
public partial class McpConfirmationWindow : Window
{
    private bool _allowed;
    private bool _remember;

    public McpConfirmationWindow()
    {
        InitializeComponent();
    }

    /// <summary>预填工具名与目标摘要后弹给用户;ShowDialog 返回即拿到结果。</summary>
    public static async Task<(bool Allowed, bool Remember)> ConfirmAsync(string tool, string target, Window? owner)
    {
        var window = new McpConfirmationWindow();
        window.ToolText.Text = Tr.F(Lang.Mcp.ToolLine, tool);
        window.TargetText.Text = string.IsNullOrEmpty(target)
            ? Tr.R(Lang.Mcp.NoTarget)
            : Tr.F(Lang.Mcp.TargetLine, target);
        if (owner is not null)
        {
            await window.ShowDialog(owner);
        }
        else
        {
            // 无主窗口(极端时序):退化为独立窗口等用户点掉,拿不到结果按拒绝算。
            window.Show();
        }

        return (window._allowed, window._remember);
    }

    private void OnAllowClicked(object? sender, RoutedEventArgs e)
    {
        _allowed = true;
        _remember = RememberCheck.IsChecked == true;
        Close();
    }

    private void OnRejectClicked(object? sender, RoutedEventArgs e)
    {
        _allowed = false;
        _remember = RememberCheck.IsChecked == true;
        Close();
    }
}
