using AwAUI;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;
using CView.Shell.Ui;
using CView.Shell.ViewModels;
using CView.Shell.Views;
using CView.Modules.Video.ViewModels;

using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CVideo.App.Views;

/// <summary>
/// CVideo 壳组装:自绘标题栏 + 数据驱动侧栏 + 产品模块面板。启动链路(载设置/恢复库/欢迎窗)
/// 与播放器就绪接线在这里。
/// </summary>
public partial class ProductShellView
{
    private IDisposable? _vmBind;
    private Window? _playerWindow;
    private PlayerWindowView? _playerView;

    public VideoAppViewModel? Vm { get; set; }

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        if (Vm is ShellViewModel shell)
        {
            shell.PlayerReady += OnPlayerReady;
            shell.RequestWelcome += (_, _) => ShowWelcome();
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
            shell.PlayerReady -= OnPlayerReady;
            shell.RequestWelcome -= (_, _) => ShowWelcome();
        }
        base.OnUnmount();
    }

    private async Task StartupAsync()
    {
        if (Vm is not ShellViewModel shell)
        {
            return;
        }

        shell.LoadAppSettings();
        // 恢复上次库是尽力而为:库里任何坏数据都不该让启动链路崩掉。
        try
        {
            await shell.OpenLastLibraryAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[CVideo] 恢复上次库失败:{ex}");
            shell.StatusLine = $"恢复上次库失败:{ex.Message};可重新选择文件夹。";
        }

        if (!shell.HasLibrary)
        {
            ShowWelcome();
        }
    }

    /// <summary>播放器就绪:弹模态播放窗,关闭后刷影院续看进度。</summary>
    private void OnPlayerReady(object? sender, PlayerViewModel player)
    {
        if (Root?.Host?.TopLevel is not { } owner)
        {
            return;
        }

        _playerView = new PlayerWindowView { Vm = player };
        _playerWindow = new Window(new WindowOptions
        {
            Title = player.Title,
            Size = new Size(1120, 700),
            Owner = owner.Host?.Window,
            IsModal = true,
            StartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        })
        {
            Content = _playerView,
        };
        _playerWindow.Closed += OnPlayerWindowClosed;
        _playerWindow.Show();
        _playerView.OnHostAttached(_playerWindow);
    }

    private void OnPlayerWindowClosed(Window window)
    {
        window.Closed -= OnPlayerWindowClosed;
        _playerView?.Dispose();
        _playerView = null;
        _playerWindow = null;
        if (Vm is VideoAppViewModel typed)
        {
            typed.CinemaModule?.RefreshProgress();
        }
    }

    /// <summary>欢迎窗:模态;库就绪(VM.LibraryOpened)后自动关闭。</summary>
    private async void ShowWelcome()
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
