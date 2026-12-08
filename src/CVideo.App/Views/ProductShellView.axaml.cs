using Avalonia.Controls;
using CView.Shell.ViewModels;
using CView.Modules.Video.ViewModels;
using CView.Shell.Views;

namespace CVideo.App.Views;

/// <summary>
/// CVideo 壳组装:数据驱动侧栏 + 产品模块面板。启动链路(载设置/恢复库/欢迎窗)
/// 与播放器就绪接线在这里。
/// </summary>
public partial class ProductShellView : UserControl
{
    private ShellViewModel Vm => (ShellViewModel)DataContext!;

    public ProductShellView()
    {
        InitializeComponent();

        Loaded += async (_, _) =>
        {
            Vm.LoadAppSettings();
            // 恢复上次库是尽力而为:库里任何坏数据都不该让启动链路崩掉。
            try
            {
                await Vm.OpenLastLibraryAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[CVideo] 恢复上次库失败:{ex}");
                Vm.StatusLine = $"恢复上次库失败:{ex.Message};可重新选择文件夹。";
            }

            if (!Vm.HasLibrary)
            {
                ShowWelcome();
            }
        };

        DataContextChanged += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.PlayerReady += (_, player) => _ = AppDialogs.ShowModalAsync(this, new PlayerWindow(player))
                    .ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => OnPlayerClosed(viewModel)));
                viewModel.RequestWelcome += (_, _) => ShowWelcome();
            }
        };
    }

    /// <summary>播放器关闭后刷影院续看进度(CVideo 影院模块;其余产品无操作)。</summary>
    partial void OnPlayerClosedHook(ShellViewModel viewModel);

    private void OnPlayerClosed(ShellViewModel viewModel)
    {
        if (viewModel is VideoAppViewModel typed)
        {
            typed.CinemaModule?.RefreshProgress();
        }
    }

    /// <summary>欢迎窗:模态;库就绪(VM.LibraryOpened)后自动关闭。</summary>
    private async void ShowWelcome()
    {
        var welcome = new WelcomeWindow { DataContext = Vm };
        void ReadyHandler(object? s, EventArgs e)
        {
            if (s is ShellViewModel vm)
            {
                vm.LibraryOpened -= ReadyHandler;
            }

            welcome.Close();
        }

        Vm.LibraryOpened += ReadyHandler;
        await AppDialogs.ShowModalAsync(this, welcome);
    }
}
