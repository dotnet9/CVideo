using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CView.Infrastructure.Intelligence.Presets;
using CView.Shell.ViewModels;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views.Settings;

/// <summary>设置页「AI 助理」分区:预设 / 审批档 / 工具档三排芯片,点选写回外壳 VM。</summary>
public partial class AiSection : UserControl
{
    private ShellViewModel? Vm => DataContext as ShellViewModel;

    public AiSection()
    {
        InitializeComponent();
    }

    /// <summary>AI 预设一键填地址与模型名(地址与模型名取自预设目录);Key 需要自己填(Ollama 免 Key)。</summary>
    private void OnAiPresetClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Avalonia.Controls.Button button || button.Tag is not string presetKey
            || AiServicePresets.Find(presetKey) is not { } preset)
        {
            return;
        }

        (Vm.AiBaseUrl, Vm.AiModel) = (preset.BaseUrl, preset.Model);
        Vm.StatusLine = preset == AiServicePresets.Ollama
            ? Tr.R(Lang.Settings.PresetOllamaHint)
            : Tr.R(Lang.Settings.PresetHint);
    }

    /// <summary>写操作审批档芯片:each 逐项 / highrisk 仅高危 / auto 自动。</summary>
    private void OnAiApprovalClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Avalonia.Controls.Button button || button.Tag is not string mode)
        {
            return;
        }

        Vm.AiApprovalMode = mode;
        UpdateAiChips();
    }

    /// <summary>工具档芯片:fast / standard / deep。</summary>
    private void OnAiToolModeClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Avalonia.Controls.Button button || button.Tag is not string mode)
        {
            return;
        }

        Vm.AiToolMode = mode;
        UpdateAiChips();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateAiChips();
    }

    /// <summary>激活档位加 ▸ 前缀;两排芯片一起刷。</summary>
    private void UpdateAiChips()
    {
        if (Vm is null)
        {
            return;
        }

        MarkChip(AiApprovalEach, "each", Vm.AiApprovalMode, Tr.R(Lang.Settings.ApprovalEach));
        MarkChip(AiApprovalHighRisk, "highrisk", Vm.AiApprovalMode, Tr.R(Lang.Settings.ApprovalHighRisk));
        MarkChip(AiApprovalAuto, "auto", Vm.AiApprovalMode, Tr.R(Lang.Settings.ApprovalAuto));
        MarkChip(AiToolFast, "fast", Vm.AiToolMode, Tr.R(Lang.Settings.ToolTierFast));
        MarkChip(AiToolStandard, "standard", Vm.AiToolMode, Tr.R(Lang.Settings.ToolTierStandard));
        MarkChip(AiToolDeep, "deep", Vm.AiToolMode, Tr.R(Lang.Settings.ToolTierDeep));
    }

    private static void MarkChip(Avalonia.Controls.Button button, string tag, string mode, string label) =>
        button.Content = tag == mode ? "▸ " + label : label;
}
