using AwAUI;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;
using CVideo.Shell.Views;
using CVideo.Modules.Video.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.App.Views;

/// <summary>
/// CVideo 壳组装:自绘标题栏 + 数据驱动侧栏 + 产品模块面板。启动链路(载设置/恢复库/欢迎窗)
/// 与播放器就绪接线在这里。
/// </summary>
public partial class ProductShellView
{
    private IDisposable? _vmBind;

    public VideoAppViewModel? Vm { get; set; }

    /// <summary>启动目标(命令行 url/本地路径):开库完成后起播(拖入/外部拉起的确定性入口)。</summary>
    public string? LaunchTarget { get; set; }

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        if (Vm is ShellViewModel shell)
        {
            shell.RequestWelcome += OnRequestWelcome;
            // 亮暗偏好套到本窗口根(shadcn 变量切换);启动即刻按设置定外观。
            shell.Appearance.BindApply(isDark =>
            {
                if (Root is { } root)
                {
                    ShadcnTheme.SetDark(root, isDark);
                }
            });
            shell.Appearance.Initialize();
        }

        _ = StartupAsync();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        if (Vm is ShellViewModel shell)
        {
            shell.RequestWelcome -= OnRequestWelcome;
        }
        base.OnUnmount();
    }

    private async Task StartupAsync()
    {
        if (Vm is not ShellViewModel shell)
        {
            return;
        }

        var log = (string m) => { try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/player-open.log", DateTime.Now.ToString("HH:mm:ss.fff") + " startup: " + m + Environment.NewLine); } catch { } };
        log("begin launch=" + (LaunchTarget ?? "(none)"));
        shell.LoadAppSettings();
        // 恢复上次库是尽力而为:库里任何坏数据都不该让启动链路崩掉。
        try
        {
            await shell.OpenLastLibraryAsync();
            log("library opened, has=" + shell.HasLibrary);
        }
        catch (Exception ex)
        {
            log("library open ERR: " + ex.Message);
            System.Diagnostics.Trace.WriteLine($"[CVideo] 恢复上次库失败:{ex}");
            shell.StatusLine = $"恢复上次库失败:{ex.Message};可重新选择文件夹。";
        }

        if (!shell.HasLibrary)
        {
            ShowWelcome();
            return;
        }

        // 启动目标起播(库就绪后的确定性时点;替代 Opened 事件/线程池兜底等不可靠时序)。
        // owned 播放窗要求 owner 已显示:等主窗 IsShown(无边框主窗 Opened 事件时序不稳,轮询最可靠)。
        if (LaunchTarget is { } target)
        {
            for (var i = 0; i < 100 && !IsOwnerShown(); i++)
            {
                await Task.Delay(100);
            }

            log("owner shown, calling PlayUrlFromArgumentAsync");
            _ = shell.PlayUrlFromArgumentAsync(target);
        }
    }

    private void OnRequestWelcome(object? sender, EventArgs e) => ShowWelcome();

    /// <summary>主窗已显示(owned 播放窗的 owner 前置条件)。</summary>
    private bool IsOwnerShown() => Root?.Host?.TopLevel is { } w && w.IsShown && !w.IsClosed;

    /// <summary>欢迎窗:模态;库就绪(VM.LibraryOpened)后自动关闭。</summary>
    private void ShowWelcome()
    {
        if (Root?.Host?.TopLevel is not { } owner)
        {
            return;
        }

        var welcome = WelcomeWindow.Create(Vm);
        void ReadyHandler(object? s, EventArgs e)
        {
            if (s is ShellViewModel vm)
            {
                vm.LibraryOpened -= ReadyHandler;
            }

            welcome.Close();
        }

        Vm!.LibraryOpened += ReadyHandler;
        welcome.ShowCentered(owner);
    }

    /// <summary>Ctrl+K 聚焦标题栏搜索框(原型约定;焦点在内容区任意处都生效)。</summary>
    private void OnShellKey(KeyEvent e)
    {
        if (e.Key is "k" or "K" && (e.Modifiers & KeyModifiers.Control) != 0)
        {
            e.PreventDefault();
            FocusSearch();
        }
    }

    private void FocusSearch()
    {
        if (Root is not { } root)
        {
            return;
        }

        if (FindByClass(root.RootElement, "tb-search-input") is { } input)
        {
            root.FocusManager.Focus(input);
        }
    }

    private static AwAUI.UI.Element? FindByClass(AwAUI.UI.Element element, string className)
    {
        if (element.ClassName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(className, StringComparer.Ordinal))
        {
            return element;
        }

        foreach (var child in element.Children)
        {
            if (FindByClass(child, className) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }
}
