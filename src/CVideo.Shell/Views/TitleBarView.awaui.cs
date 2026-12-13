using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// 自绘标题栏(无边框窗口 chrome,腾讯式):品牌名+菜单栏左,全局搜索居中,
/// 右侧 历史/下载/AI/主题 快捷钮 + 我头像,窗口钮最右。拖动/最大化由窗口 chrome 完成。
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
        if (e.Button != PointerButtons.Left) return;
        // 收口:命中目标落在交互控件里时绝不进入拖动 —— Win32 拖动是模态循环,
        // 会吞掉按钮的 click(窗口钮/搜索框全部失灵)。
        if (HitsInteractiveControl(e.Target)) return;
        CurrentWindow?.BeginDragMove();
    }

    /// <summary>沿命中目标的父链找交互控件(窗口钮/AI/主题钮/搜索框/菜单)。</summary>
    internal static bool HitsInteractiveControl(AwAUI.UI.Element? target)
    {
        for (var node = target; node is not null; node = node.Parent)
        {
            var tokens = node.ClassName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var token in tokens)
            {
                if (token is "tb-win" or "tb-action" or "tb-search" or "tb-menu-wrap")
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 标题栏上的交互控件(菜单/搜索/窗口钮)阻断 pointerdown 冒泡到整条标题栏的拖动处理器:
    /// 否则点击会进 Win32 模态拖动循环,click 被吞——窗口钮与标题栏搜索全部失灵。
    /// OnDragStart 里的 HitsInteractiveControl 是第二道收口(双保险)。
    /// </summary>
    private void StopDragBubbling(PointerEvent e) => e.StopPropagation();

    private void Minimize() => CurrentWindow?.Minimize();

    private void ToggleMaximize() => CurrentWindow?.ToggleMaximize();

    private void Close() => CurrentWindow?.Close();

    private void ChooseLibrary()
    {
        if (Vm is not null)
        {
            _ = ShellNavigation.ChooseLibraryAsync(Vm, CurrentWindow);
        }
    }

    /// <summary>搜索键:回车功能搜索,Shift+回车发助手(全局唯一搜索入口,标题栏居中)。</summary>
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

    // —— 菜单栏(文件/视图/播放/工具/帮助):只放有真实承接的项 ——

    private void OpenMedia()
    {
        if (Vm is not null)
        {
            _ = Vm.OpenMediaFileAsync(CurrentWindow);
        }
    }

    private void NavigateTo(string module)
    {
        if (Vm is not null)
        {
            _ = Vm.NavigateToAsync(module);
        }
    }

    private void RunAction(string action) => Vm?.RunSidebarAction(action);

    private void ExitApp() => CurrentWindow?.Close();

    /// <summary>「关于」:产品名/定位/版本,数据取 ShellProduct 与入口程序集,不写死产品文案。</summary>
    private void OpenAbout()
    {
        if (Vm is null)
        {
            return;
        }

        var version = $"v{System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)}";
        _ = CVideoDialogs.InfoAsync(
            Tr.F(Lang.About.WindowTitle, Vm.Title),
            $"{Vm.Product.Brand} {Vm.Product.ChineseName} · {Vm.Product.WindowTitle}\n{Vm.Product.WelcomeTagline}\n{version}",
            Tr.R(Lang.Confirm.Ok));
    }
}
