using System.Collections.Specialized;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Controls;
using CView.Shell.ViewModels.Ai;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views;

/// <summary>AI 助手面板:CView 版式对话流(右侧用户气泡 / 左侧助手行)+ 回车发送。</summary>
public partial class AiView : UserControl
{
    private AiViewModel? Vm => DataContext as AiViewModel;
    private AiViewModel? _hookedVm;

    public AiView()
    {
        InitializeComponent();
        // 回车发送:隧道阶段截获 —— 单行输入框会把 Enter 吞掉(handled),
        // 隧道在它之前走,标记 Handled 阻止其处理;Shift+Enter 透传。
        ChatInput.AddHandler(KeyDownEvent, OnChatInputKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => HookAutoScroll();
    }

    private void OnChatInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = Vm?.SendCommand.ExecuteAsync(null);
            return;
        }

        // 空输入时 ↑ 载入最近一条提问、继续 ↑ 往更早;↓ 回到更新一条并还原草稿。
        if (e.Key is Key.Up && string.IsNullOrEmpty(Vm?.Input))
        {
            e.Handled = true;
            Vm?.BrowseInputHistory(-1);
        }
        else if (e.Key is Key.Down && !string.IsNullOrEmpty(Vm?.Input))
        {
            e.Handled = true;
            Vm?.BrowseInputHistory(1);
        }
    }

    /// <summary>新消息进流自动滚到底;助手模块随图库重建,换 VM 就重新挂。</summary>
    private void HookAutoScroll()
    {
        if (Vm is null || ReferenceEquals(Vm, _hookedVm))
        {
            return;
        }

        _hookedVm = Vm;
        Vm.Messages.CollectionChanged += (_, _) => ScrollToBottom();
        // 流式增量也跟到底部。
        Vm.ChatAppended += (_, _) => ScrollToBottom();
    }

    private void ScrollToBottom() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ChatScroller.ScrollToEnd());

    /// <summary>消息行悬停切换:按钮只在悬停时显示。</summary>
    private void OnMessageHoverChanged(object? sender, PointerEventArgs e)
    {
        if (sender is Avalonia.Controls.StackPanel { DataContext: AiChatItemViewModel item })
        {
            item.IsHovered = e.RoutedEvent == Avalonia.Input.InputElement.PointerEnteredEvent;
        }
    }

    /// <summary>编辑最后一条用户消息(回滚后回填输入框)。</summary>
    private void OnEditUserClicked(object? sender, RoutedEventArgs e) => Vm?.EditLastUserCommand.Execute(null);

    /// <summary>欢迎页案例卡点按:提示词填进输入框。</summary>
    private void OnCaseTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (Vm is not null && sender is Avalonia.Controls.Border { DataContext: WelcomeCaseViewModel caseItem })
        {
            Vm.Input = caseItem.Prompt;
        }
    }

    /// <summary>复制该条正文原文(含 Markdown 标记)到剪贴板(Avalonia 12 DataTransfer 模型)。</summary>
    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Button { DataContext: AiChatItemViewModel item }
            && TopLevel.GetTopLevel(this) is { } topLevel
            && topLevel.Clipboard is { } clipboard)
        {
            var transfer = new Avalonia.Input.DataTransfer();
            var entry = new Avalonia.Input.DataTransferItem();
            entry.SetText(item.Text);
            transfer.Add(entry);
            await clipboard.SetDataAsync(transfer);
        }
    }
}
