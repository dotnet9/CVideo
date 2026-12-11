using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels.Ai;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// AI 助手面板:CVideo 版式对话流(右侧用户气泡 / 左侧助手行)+ 回车发送。
/// IsDock=true 时作为主窗口右侧浮舱(省略外层留白);独立页与浮舱共用本组件。
/// 助手正文暂以纯文本渲染(富文本 Markdown 待 AwAUI Markdown 组件补齐)。
/// </summary>
public partial class AiView
{
    private readonly State<string> _draft = new(string.Empty);
    private IDisposable? _vmBind;

    public AiViewModel? Vm { get; set; }

    /// <summary>浮舱形态(嵌入主窗右侧);独立模块页为 false。</summary>
    public bool IsDock { get; set; }

    private AiViewModel? _vm => Vm;

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }

    /// <summary>输入键:回车发送(Shift+Enter 透传);空输入 ↑ 载入历史、↓ 回退。</summary>
    private void OnInputKey(KeyEvent e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (e.Key == "Enter" && (e.Modifiers & KeyModifiers.Shift) == 0)
        {
            e.PreventDefault();
            vm.Input = _draft.Value;
            _draft.Value = string.Empty;
            _ = vm.SendCommand.ExecuteAsync(null);
            return;
        }

        if (e.Key == "ArrowUp" && string.IsNullOrEmpty(vm.Input))
        {
            e.PreventDefault();
            vm.BrowseInputHistory(-1);
            SyncDraftFromInput(vm);
        }
        else if (e.Key == "ArrowDown" && !string.IsNullOrEmpty(vm.Input))
        {
            e.PreventDefault();
            vm.BrowseInputHistory(1);
            SyncDraftFromInput(vm);
        }
    }

    private void SyncDraftFromInput(AiViewModel vm) => _draft.Value = vm.Input;

    private void Send()
    {
        if (Vm is not { } vm)
        {
            return;
        }

        vm.Input = _draft.Value;
        _draft.Value = string.Empty;
        _ = vm.SendCommand.ExecuteAsync(null);
    }

    /// <summary>欢迎案例卡点按:提示词填进输入框。</summary>
    private void UseCase(WelcomeCaseViewModel caseItem)
    {
        if (Vm is { } vm)
        {
            _draft.Value = caseItem.Prompt;
        }
    }

    /// <summary>复制该条正文原文到剪贴板。</summary>
    private async Task CopyAsync(AiChatItemViewModel item)
    {
        var clipboard = Root?.Host?.Window?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(item.Text);
        }
    }

    /// <summary>头像字:助手 ✦ / 动作 ⌘ / 错误 ! / 审批 ?。</summary>
    internal static string AvatarGlyph(AiChatItemViewModel item) => item.Kind switch
    {
        "assistant" => "✦",
        "error" => "!",
        "approval" => "?",
        _ => "⌘",
    };

    /// <summary>角色标签:助手/工具名/审批/错误。</summary>
    internal static string RoleLabel(AiChatItemViewModel item) => item.Kind switch
    {
        "approval" => Tr.R(Lang.Ai.RoleApproval),
        "toolcall" => item.ToolName ?? Tr.R(Lang.Ai.RoleTool),
        "toolresult" => item.ToolName ?? Tr.R(Lang.Ai.RoleTool),
        _ => Tr.R(Lang.Ai.RoleAssistant),
    };
}
