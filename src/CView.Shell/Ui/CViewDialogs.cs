using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Shadcn;

using Button = AwAUI.Shadcn.Button;
using Input = AwAUI.Shadcn.Input;
using Checkbox = AwAUI.Shadcn.Checkbox;
using AwAUI.UI;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Ui;

/// <summary>
/// 模态弹窗收口:确认/输入/MCP 写操作确认。桌面走 Owner+IsModal 系统模态,
/// 无主窗口时返回默认值(极端时序,按取消算)。窗口承载 shadcn Dialog,结果经 TCS 回传。
/// </summary>
public static class CVideoDialogs
{
    /// <summary>宿主主窗口(无运行宿主时 null,快照/测试场景)。</summary>
    public static Window? MainWindow =>
        AwAUI.UI.Application.Current?.Lifetime as AwAUI.UI.DesktopApplicationLifetime is { } desktop
            ? desktop.MainWindow
            : null;

    /// <summary>通用确认(删除源等不可逆操作);关窗按取消算。</summary>
    public static async Task<bool> ConfirmAsync(string title, string message,
        string? okText = null, string? cancelText = null)
    {
        var owner = MainWindow;
        if (owner is null) return false;

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = CreateModal(owner, title, new Size(400, 210));
        window.Content = new ConfirmDialog(title, message,
            okText ?? Tr.R(Lang.Confirm.Ok),
            cancelText ?? Tr.R(Lang.Confirm.Cancel),
            result => { completion.TrySetResult(result); window.Close(); });
        window.Closed += _ => completion.TrySetResult(false);
        window.Show();
        return await completion.Task;
    }

    /// <summary>通用输入弹窗(重命名/添加源等短文本);回车提交,关窗/取消返回 null。</summary>
    public static async Task<string?> PromptAsync(string title, string? initial, string okText, string cancelText)
    {
        var owner = MainWindow;
        if (owner is null) return null;

        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = CreateModal(owner, title, new Size(420, 220));
        window.Content = new PromptDialog(title, initial ?? string.Empty, okText, cancelText,
            value => { completion.TrySetResult(value); window.Close(); });
        window.Closed += _ => completion.TrySetResult(null);
        window.Show();
        return await completion.Task;
    }

    /// <summary>信息弹窗(关于等单按钮提示);关窗即收尾。</summary>
    public static async Task InfoAsync(string title, string message, string? okText = null)
    {
        var owner = MainWindow;
        if (owner is null) return;

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = CreateModal(owner, title, new Size(420, 220));
        window.Content = new InfoDialog(message, okText ?? Tr.R(Lang.Confirm.Ok),
            () => { completion.TrySetResult(true); window.Close(); });
        window.Closed += _ => completion.TrySetResult(true);
        window.Show();
        await completion.Task;
    }

    /// <summary>MCP 写操作确认;remember=「本次运行不再询问」。</summary>
    public static async Task<(bool Allowed, bool Remember)> ConfirmMcpWriteAsync(string tool, string target)
    {
        var owner = MainWindow;
        if (owner is null) return (false, false);

        var completion = new TaskCompletionSource<(bool, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = CreateModal(owner, Tr.R(Lang.Mcp.WindowTitle), new Size(460, 280));
        window.Content = new McpConfirmDialog(tool, target,
            (allowed, remember) => { completion.TrySetResult((allowed, remember)); window.Close(); });
        window.Closed += _ => completion.TrySetResult((false, false));
        window.Show();
        return await completion.Task;
    }

    private static Window CreateModal(Window owner, string title, Size size) => new(new WindowOptions
    {
        Title = title,
        Size = size,
        Owner = owner.Host?.Window,
        IsModal = true,
        StartupLocation = WindowStartupLocation.CenterOwner,
        Resizable = false,
        ShowInTaskbar = false,
        MinWidth = size.Width,
        MinHeight = size.Height,
        MaxWidth = size.Width,
        MaxHeight = size.Height,
    });
}

/// <summary>确认对话体:标题/正文/取消与确认按钮。</summary>
public sealed partial class ConfirmDialog : Component
{
    public ConfirmDialog(string title, string message, string okText, string cancelText, Action<bool> onResult)
    {
        Title = title;
        Message = message;
        OkText = okText;
        CancelText = cancelText;
        OnResult = onResult;
    }

    public string Title { get; set; }
    public string Message { get; set; }
    public string OkText { get; set; }
    public string CancelText { get; set; }
    public Action<bool> OnResult { get; set; }

    protected override Node Build() => new Div
    {
        Class = "dlg-root",
        Children =
        [
            new Div { Class = "dlg-title", Children = [new AwAUI.UI.Text(Title)] },
            new Div { Class = "dlg-message", Children = [new AwAUI.UI.Text(Message)] },
            new Div
            {
                Class = "dlg-actions",
                Children =
                [
                    new Button
                    {
                        Variant = ButtonVariant.Outline,
                        OnClick = _ => OnResult(false),
                        Children = [new AwAUI.UI.Text(CancelText)],
                    },
                    new Button
                    {
                        OnClick = _ => OnResult(true),
                        Children = [new AwAUI.UI.Text(OkText)],
                    },
                ],
            },
        ],
    };
}

/// <summary>信息对话体:多行说明 + 单个关闭按钮(关于等)。</summary>
public sealed partial class InfoDialog : Component
{
    public InfoDialog(string message, string okText, Action onOk)
    {
        Message = message;
        OkText = okText;
        OnOk = onOk;
    }

    public string Message { get; set; }
    public string OkText { get; set; }
    public Action OnOk { get; set; }

    protected override Node Build() => new Div
    {
        Class = "dlg-root",
        Children =
        [
            new Div { Class = "dlg-message", Children = [new AwAUI.UI.Text(Message)] },
            new Div
            {
                Class = "dlg-actions",
                Children =
                [
                    new Button
                    {
                        OnClick = _ => OnOk(),
                        Children = [new AwAUI.UI.Text(OkText)],
                    },
                ],
            },
        ],
    };
}

/// <summary>输入对话体:标题/输入框/取消与提交按钮;回车提交。</summary>
public sealed partial class PromptDialog : Component
{
    private readonly State<string> _value;

    public PromptDialog(string title, string initial, string okText, string cancelText, Action<string?> onResult)
    {
        Title = title;
        OkText = okText;
        CancelText = cancelText;
        OnResult = onResult;
        _value = new State<string>(initial);
    }

    public string Title { get; set; }
    public string OkText { get; set; }
    public string CancelText { get; set; }
    public Action<string?> OnResult { get; set; }

    protected override Node Build() => new Div
    {
        Class = "dlg-root",
        Children =
        [
            new Div { Class = "dlg-title", Children = [new AwAUI.UI.Text(Title)] },
            new Input { Value = _value.Value, ValueChanged = v => _value.Value = v, OnSubmit = _ => Submit() },
            new Div
            {
                Class = "dlg-actions",
                Children =
                [
                    new Button
                    {
                        Variant = ButtonVariant.Outline,
                        OnClick = _ => OnResult(null),
                        Children = [new AwAUI.UI.Text(CancelText)],
                    },
                    new Button
                    {
                        OnClick = _ => Submit(),
                        Children = [new AwAUI.UI.Text(OkText)],
                    },
                ],
            },
        ],
    };

    private void Submit()
    {
        var value = _value.Value?.Trim();
        OnResult(string.IsNullOrWhiteSpace(value) ? null : value);
    }
}

/// <summary>MCP 写操作确认体:工具名/目标摘要/「本次不再询问」复选。</summary>
public sealed partial class McpConfirmDialog : Component
{
    private readonly State<bool> _remember = new(false);

    public McpConfirmDialog(string tool, string target, Action<bool, bool> onResult)
    {
        Tool = tool;
        Target = target;
        OnResult = onResult;
    }

    public string Tool { get; set; }
    public string Target { get; set; }
    public Action<bool, bool> OnResult { get; set; }

    protected override Node Build() => new Div
    {
        Class = "dlg-root",
        Children =
        [
            new Div { Class = "dlg-title", Children = [new AwAUI.UI.Text(Tr.R(Lang.Mcp.WindowTitle))] },
            new Div { Class = "dlg-message", Children =
            [
                new AwAUI.UI.Text(Tr.F(Lang.Mcp.ToolLine, Tool)),
                new AwAUI.UI.Text(string.IsNullOrEmpty(Target)
                    ? Tr.R(Lang.Mcp.NoTarget)
                    : Tr.F(Lang.Mcp.TargetLine, Target)),
            ] },
            new Div
            {
                Class = "dlg-check",
                Children =
                [
                    new Checkbox
                    {
                        Checked = _remember.Value,
                        CheckedChanged = v => _remember.Value = v,
                    },
                    new AwAUI.UI.Text(Tr.R(Lang.Mcp.RememberChoice)) { Class = "dlg-checklabel" },
                ],
            },
            new Div
            {
                Class = "dlg-actions",
                Children =
                [
                    new Button
                    {
                        Variant = ButtonVariant.Outline,
                        OnClick = _ => OnResult(false, _remember.Value),
                        Children = [new AwAUI.UI.Text(Tr.R(Lang.Mcp.Reject))],
                    },
                    new Button
                    {
                        OnClick = _ => OnResult(true, _remember.Value),
                        Children = [new AwAUI.UI.Text(Tr.R(Lang.Mcp.Allow))],
                    },
                ],
            },
        ],
    };
}
