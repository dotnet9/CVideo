using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CView.Shell.ViewModels;

namespace CView.Shell.Views.Settings;

/// <summary>
/// 设置页「本地语言模型」分区:开关 / 档位 / 启停 / 接入助手 / 删除都转发给 <see cref="LocalLlmViewModel" />,
/// 这里只把 VM 的可见状态刷到控件。arc:Checkbox 不暴露 Checked/Unchecked 事件,用 IsChecked 属性变化当开关信号。
/// </summary>
public partial class LocalLlmSection : UserControl
{
    private ShellViewModel? Vm => DataContext as ShellViewModel;

    /// <summary>本地模型开关的程序化回显标记:真事件由用户点击触发,回显事件忽略。</summary>
    private bool _echo;

    private bool _subscribed;

    public LocalLlmSection()
    {
        InitializeComponent();
        LocalLlmToggle.PropertyChanged += OnTogglePropertyChanged;
    }

    /// <summary>宿主保存了设置之后刷新一次(保存会改写开关记忆与档位,VM 未必逐项发通知)。</summary>
    public void Refresh() => UpdateUi();

    /// <summary>开关点击:与运行时状态不一致才是用户操作,程序化回显只消费标记。</summary>
    private void OnTogglePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property.Name != nameof(Avalonia.Controls.CheckBox.IsChecked))
        {
            return;
        }

        if (_echo)
        {
            _echo = false;
            return;
        }

        _ = Vm?.LocalLlm.ToggleCommand.ExecuteAsync(null);
    }

    /// <summary>档位芯片:Tag 是清单里的模型 id;未装时运行时会自动补装。</summary>
    private void OnLocalLlmTierClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Avalonia.Controls.Button button || button.Tag is not string id)
        {
            return;
        }

        _ = Vm.LocalLlm.SelectTierAsync(id);
    }

    private void OnLocalLlmStartClicked(object? sender, RoutedEventArgs e) =>
        _ = Vm?.LocalLlm.StartServerCommand.ExecuteAsync(null);

    private void OnLocalLlmLinkClicked(object? sender, RoutedEventArgs e) =>
        Vm?.LocalLlm.LinkAssistantCommand.Execute(null);

    private void OnLocalLlmDeleteClicked(object? sender, RoutedEventArgs e) =>
        _ = Vm?.LocalLlm.DeleteCommand.ExecuteAsync(null);

    /// <summary>把 ViewModel 的可见状态刷到控件(阶段行 / 进度条 / 环境行 / 说明行)。</summary>
    private void UpdateUi()
    {
        if (Vm?.LocalLlm is not { } llm)
        {
            return;
        }

        LocalLlmStage.Text = llm.StageText;
        LocalLlmEnvironment.Text = llm.EnvironmentLine;
        LocalLlmTierDetail.Text = llm.TierDetail;
        LocalLlmHint.Text = llm.Hint;
        LocalLlmProgress.IsVisible = llm.ShowProgress;
        LocalLlmProgress.Value = llm.ProgressPercent;
        LocalLlmDelete.Content = llm.DeleteLabel;
        if (LocalLlmToggle.IsChecked != llm.Enabled)
        {
            _echo = true;
            LocalLlmToggle.IsChecked = llm.Enabled;
        }
    }

    private void OnLocalLlmPropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateUi();

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Vm is { } vm && !_subscribed)
        {
            vm.LocalLlm.PropertyChanged += OnLocalLlmPropertyChanged;
            _subscribed = true;
            // 进设置页顺手探测一次环境(拉起服务 / 重建参数都走这里)。
            _ = vm.LocalLlm.RefreshAsync();
        }

        UpdateUi();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_subscribed && Vm is { } vm)
        {
            vm.LocalLlm.PropertyChanged -= OnLocalLlmPropertyChanged;
            _subscribed = false;
        }
    }
}
