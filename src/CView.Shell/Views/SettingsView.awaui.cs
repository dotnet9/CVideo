using AwAUI.UI;
using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Intelligence.Presets;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// 设置页共享核心:按序摆开外观 / AI 助理 / 本地语言模型 / MCP 服务四个分区,末尾一颗保存键。
/// 各分区的交互都转发给 <see cref="ShellViewModel" />(及其 LocalLlm / Mcp / Appearance 子视图模型)。
/// </summary>
public partial class SettingsView
{
    private readonly List<IDisposable?> _vmBinds = [];

    public ShellViewModel? Vm { get; set; }

    private ShellViewModel? _vm => Vm;

    private Window? TopWindow => Root?.Host?.TopLevel;

    /// <summary>当前深色外观(与标题栏月亮钮同一偏好)。</summary>
    public bool IsDark => Vm?.Appearance.IsDark == true;

    // —— 档位芯片文案:激活档加 ▸ 前缀(对齐旧 AiSection 的 MarkChip) ——

    private static string Chip(string tag, string mode, string label) => tag == mode ? "▸ " + label : label;

    public string ApprovalEachLabel => Vm is null
        ? Tr.R(Lang.Settings.ApprovalEach)
        : Chip("each", Vm.AiApprovalMode, Tr.R(Lang.Settings.ApprovalEach));

    public string ApprovalHighRiskLabel => Vm is null
        ? Tr.R(Lang.Settings.ApprovalHighRisk)
        : Chip("highrisk", Vm.AiApprovalMode, Tr.R(Lang.Settings.ApprovalHighRisk));

    public string ApprovalAutoLabel => Vm is null
        ? Tr.R(Lang.Settings.ApprovalAuto)
        : Chip("auto", Vm.AiApprovalMode, Tr.R(Lang.Settings.ApprovalAuto));

    public string ToolFastLabel => Vm is null
        ? Tr.R(Lang.Settings.ToolTierFast)
        : Chip("fast", Vm.AiToolMode, Tr.R(Lang.Settings.ToolTierFast));

    public string ToolStandardLabel => Vm is null
        ? Tr.R(Lang.Settings.ToolTierStandard)
        : Chip("standard", Vm.AiToolMode, Tr.R(Lang.Settings.ToolTierStandard));

    public string ToolDeepLabel => Vm is null
        ? Tr.R(Lang.Settings.ToolTierDeep)
        : Chip("deep", Vm.AiToolMode, Tr.R(Lang.Settings.ToolTierDeep));

    protected override void OnMount()
    {
        // 外壳本体与三个子视图模型各挂一份绑定,谁变了都重渲染。
        if (Vm is { } vm)
        {
            _vmBinds.Add(VmBinder.Attach(vm, Invalidate));
            _vmBinds.Add(VmBinder.Attach(vm.Appearance, Invalidate));
            _vmBinds.Add(VmBinder.Attach(vm.LocalLlm, Invalidate));
            _vmBinds.Add(VmBinder.Attach(vm.Mcp, Invalidate));
            // 进设置页顺手探测一次环境(拉起服务 / 重建参数都走这里)。
            _ = vm.LocalLlm.RefreshAsync();
        }

        base.OnMount();
    }

    protected override void OnUnmount()
    {
        foreach (var bind in _vmBinds)
        {
            bind?.Dispose();
        }

        _vmBinds.Clear();
        base.OnUnmount();
    }

    // —— 外观 ——

    private void ToggleTheme() => Vm?.Appearance.ToggleCommand.Execute(null);

    private void ApplyLangEn() => Vm?.ApplyLanguageCommand.Execute("en-US");

    private void ApplyLangZh() => Vm?.ApplyLanguageCommand.Execute("zh-CN");

    // —— AI 助理 ——

    private void ApplyPresetDeepSeek() => ApplyPreset(AiServicePresets.DeepSeek);

    private void ApplyPresetKimi() => ApplyPreset(AiServicePresets.Kimi);

    private void ApplyPresetGlm() => ApplyPreset(AiServicePresets.Glm);

    private void ApplyPresetOllama() => ApplyPreset(AiServicePresets.Ollama);

    /// <summary>AI 预设一键填地址与模型名;Key 需要自己填(Ollama 免 Key)。</summary>
    private void ApplyPreset(AiServicePreset preset)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        vm.AiBaseUrl = preset.BaseUrl;
        vm.AiModel = preset.Model;
        vm.StatusLine = preset == AiServicePresets.Ollama
            ? Tr.R(Lang.Settings.PresetOllamaHint)
            : Tr.R(Lang.Settings.PresetHint);
    }

    /// <summary>写操作审批档:each 逐项 / highrisk 仅高危 / auto 自动。</summary>
    private void SetApprovalEach() => SetApprovalMode("each");

    private void SetApprovalHighRisk() => SetApprovalMode("highrisk");

    private void SetApprovalAuto() => SetApprovalMode("auto");

    private void SetApprovalMode(string mode)
    {
        if (Vm is { } vm)
        {
            vm.AiApprovalMode = mode;
        }
    }

    /// <summary>工具档:fast 快速 / standard 标准 / deep 深度。</summary>
    private void SetToolFast() => SetToolMode("fast");

    private void SetToolStandard() => SetToolMode("standard");

    private void SetToolDeep() => SetToolMode("deep");

    private void SetToolMode(string mode)
    {
        if (Vm is { } vm)
        {
            vm.AiToolMode = mode;
        }
    }

    /// <summary>角色提示词(≤800 字;空 = 默认;超长截断对齐旧 MaxLength)。</summary>
    private void OnRolePromptInput(InputEvent e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        vm.AiRolePrompt = e.Value.Length <= 800 ? e.Value : e.Value[..800];
    }

    // —— 本地语言模型 ——

    /// <summary>开关点击:交给 VM 的 Toggle(装运行时 / 启停都在那里)。</summary>
    private void OnLocalLlmToggle(bool value) => _ = Vm?.LocalLlm.ToggleCommand.ExecuteAsync(null);

    /// <summary>档位芯片:未装时运行时会自动补装。</summary>
    private void SelectTier(LocalLlmOption option) => _ = Vm?.LocalLlm.SelectTierAsync(option.Id);

    private void StartLocalLlmServer() => _ = Vm?.LocalLlm.StartServerCommand.ExecuteAsync(null);

    private void LinkLocalLlmAssistant() => Vm?.LocalLlm.LinkAssistantCommand.Execute(null);

    /// <summary>删除运行时与模型;第一次点击只进入确认态(标签由 VM 换),再点一次才真删。</summary>
    private void DeleteLocalLlm() => _ = Vm?.LocalLlm.DeleteCommand.ExecuteAsync(null);

    // —— MCP 服务 ——

    private void ApplyMcp() => _ = Vm?.Mcp.ApplyCommand.ExecuteAsync(null);

    private void RegenerateMcpToken() => Vm?.Mcp.RegenerateTokenCommand.Execute(null);

    private void TestMcp() => _ = Vm?.Mcp.TestConnectionCommand.ExecuteAsync(null);

    private void CopyMcpHttpConfig() => _ = CopyMcpConfigAsync(http: true);

    private void CopyMcpStdioConfig() => _ = CopyMcpConfigAsync(http: false);

    /// <summary>复制客户端配置到剪贴板并回状态行;剪贴板不可用时静默。</summary>
    private async Task CopyMcpConfigAsync(bool http)
    {
        if (Vm?.Mcp is not { } mcp || TopWindow?.Host?.Window?.Clipboard is not { } clipboard)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(http ? mcp.ClientConfigHttp : mcp.ClientConfigStdio);
            Vm.StatusLine = Tr.F(Lang.Settings.McpCopied,
                Tr.R(http ? Lang.Settings.CopyHttpLabel : Lang.Settings.CopyStdioLabel));
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            // 剪贴板不可用:静默,状态行不打扰。
        }
    }

    // —— 保存 ——

    private void SaveSettings() => Vm?.SaveAppSettings();
}
