using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CView.Shell.ViewModels;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views.Settings;

/// <summary>
/// 设置页「MCP 服务」分区:开关 / 端口 / 令牌 / 确认策略转发给 <see cref="McpViewModel" />,
/// 这里只把 VM 状态刷到控件。arc:Checkbox 不暴露 Checked/Unchecked 事件,用 IsChecked 属性变化当开关信号。
/// </summary>
public partial class McpSection : UserControl
{
    private ShellViewModel? Vm => DataContext as ShellViewModel;

    private bool _echo;

    private bool _subscribed;

    public McpSection()
    {
        InitializeComponent();
        McpToggle.PropertyChanged += OnMcpToggleChanged;
        McpConfirmToggle.PropertyChanged += OnMcpConfirmToggleChanged;
    }

    private void OnMcpApplyClicked(object? sender, RoutedEventArgs e) =>
        _ = Vm?.Mcp.ApplyCommand.ExecuteAsync(null);

    private void OnMcpRegenerateClicked(object? sender, RoutedEventArgs e) =>
        Vm?.Mcp.RegenerateTokenCommand.Execute(null);

    private void OnMcpTestClicked(object? sender, RoutedEventArgs e) =>
        _ = Vm?.Mcp.TestConnectionCommand.ExecuteAsync(null);

    private async void OnMcpCopyHttpClicked(object? sender, RoutedEventArgs e) =>
        await CopyToClipboardAsync(Vm?.Mcp.ClientConfigHttp, Tr.R(Lang.Settings.CopyHttpLabel));

    private async void OnMcpCopyStdioClicked(object? sender, RoutedEventArgs e) =>
        await CopyToClipboardAsync(Vm?.Mcp.ClientConfigStdio, Tr.R(Lang.Settings.CopyStdioLabel));

    /// <summary>复制文本到剪贴板并回状态行(Avalonia 12 DataTransfer 模型);失败不炸界面。</summary>
    private async Task CopyToClipboardAsync(string? text, string label)
    {
        if (string.IsNullOrEmpty(text) || TopLevel.GetTopLevel(this) is not { } topLevel
            || topLevel.Clipboard is not { } clipboard)
        {
            return;
        }

        try
        {
            var transfer = new Avalonia.Input.DataTransfer();
            var entry = new Avalonia.Input.DataTransferItem();
            entry.SetText(text);
            transfer.Add(entry);
            await clipboard.SetDataAsync(transfer);
            if (Vm is not null)
            {
                Vm.StatusLine = Tr.F(Lang.Settings.McpCopied, label);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            // 剪贴板不可用:静默,状态行不打扰。
        }
    }

    /// <summary>MCP 卡片:把 VM 状态刷到控件(开关回显用标记防循环)。</summary>
    private void UpdateUi()
    {
        if (Vm?.Mcp is not { } mcp)
        {
            return;
        }

        McpStatus.Text = mcp.StatusText;
        McpHint.Text = mcp.Hint;
        if (McpToggle.IsChecked != mcp.Enabled)
        {
            _echo = true;
            McpToggle.IsChecked = mcp.Enabled;
        }

        if (McpConfirmToggle.IsChecked != mcp.RequireConfirmation)
        {
            _echo = true;
            McpConfirmToggle.IsChecked = mcp.RequireConfirmation;
        }
    }

    private void OnMcpToggleChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_echo)
        {
            _echo = false;
            return;
        }

        if (Vm is { } vm && sender is Avalonia.Controls.CheckBox toggle)
        {
            vm.Mcp.Enabled = toggle.IsChecked == true;
        }
    }

    private void OnMcpConfirmToggleChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_echo)
        {
            _echo = false;
            return;
        }

        if (Vm is { } vm && sender is Avalonia.Controls.CheckBox toggle)
        {
            vm.Mcp.RequireConfirmation = toggle.IsChecked == true;
        }
    }

    private void OnMcpPropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateUi();

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Vm is { } vm && !_subscribed)
        {
            vm.Mcp.PropertyChanged += OnMcpPropertyChanged;
            _subscribed = true;
        }

        UpdateUi();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_subscribed && Vm is { } vm)
        {
            vm.Mcp.PropertyChanged -= OnMcpPropertyChanged;
            _subscribed = false;
        }
    }
}
