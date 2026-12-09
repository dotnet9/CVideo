using AwAUI.Platform;
using AwAUI.UI;
using CView.Shell.Ui;
using CView.Shell.ViewModels;

using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views;

/// <summary>
/// 自绘标题栏(无边框窗口 chrome):品牌 + 标题栏搜索 + AI/主题钮 + 窗口钮。
/// 搜索回车走功能搜索;Shift+回车 / AI 钮发助手浮窗。拖动/最大化由窗口 chrome 完成。
/// </summary>
public partial class TitleBarView
{
    private readonly State<string> _draft = new(string.Empty);
    private readonly State<bool> _isMaximized = new(false);
    private IDisposable? _vmBind;

    public ShellViewModel? Vm { get; set; }

    public string Title => Vm?.Title ?? string.Empty;

    public string SearchPlaceholder => Tr.R(Lang.Search.Placeholder);

    public bool IsDark => Vm?.Appearance.IsDark == true;

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        if (Root?.Host?.TopLevel is { } window)
        {
            window.StateChanged += OnWindowStateChanged;
            _isMaximized.Value = window.IsMaximized;
        }
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        if (Root?.Host?.TopLevel is { } window)
        {
            window.StateChanged -= OnWindowStateChanged;
        }
        base.OnUnmount();
    }

    private void OnWindowStateChanged(Window window) => _isMaximized.Value = window.IsMaximized;

    private Window? CurrentWindow => Root?.Host?.TopLevel;

    private void OnDragStart(PointerEvent e)
    {
        if (e.Button == PointerButtons.Left)
        {
            CurrentWindow?.BeginDragMove();
        }
    }

    private void Minimize() => CurrentWindow?.Minimize();

    private void ToggleMaximize() => CurrentWindow?.ToggleMaximize();

    private void Close() => CurrentWindow?.Close();

    /// <summary>标题栏搜索键:回车功能搜索,Shift+回车发助手。</summary>
    private void OnSearchKey(KeyEvent e)
    {
        if (e.Key != "Enter" || Vm is null)
        {
            return;
        }

        e.PreventDefault();
        if ((e.Modifiers & KeyModifiers.Shift) != 0)
        {
            _ = Vm.AskAiCommand.ExecuteAsync(null);
            return;
        }

        Vm.TitleSearch = _draft.Value;
        _ = Vm.SubmitTitleSearchCommand.ExecuteAsync(null);
    }

    private void AskAi()
    {
        if (Vm is not null)
        {
            _ = Vm.AskAiCommand.ExecuteAsync(null);
        }
    }

    private void ToggleTheme() => Vm?.Appearance.ToggleCommand.Execute(null);
}
