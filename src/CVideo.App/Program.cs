using AwAUI.Desktop;
using AwAUI.Media.Desktop;
using CVideo.Shell;
using CVideo.App;

namespace CVideo.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 诊断:静默崩溃(非 UI 线程未观察异常/未处理异常)落盘,进程消失但无日志最坑。
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/player-open.log", DateTime.Now.ToString("HH:mm:ss.fff") + " UNHANDLED(" + e.IsTerminating + "): " + e.ExceptionObject + Environment.NewLine); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/player-open.log", DateTime.Now.ToString("HH:mm:ss.fff") + " UNOBSERVED: " + e.Exception.Message + Environment.NewLine); } catch { }
        };

        // 语言引导必须在任何 VM 构造之前(VM 缓存构造期文案)。
        ShellProgram.InitializeLocalization();
        var preferGpu = Array.IndexOf(args, "--software") < 0;
        var withDevTools = Array.IndexOf(args, "--devtools") >= 0 || DebuggerIsAttached();

        var builder = AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(preferGpu)
            .UseDefaultTextEngine()
            // 桌面媒体组合根:显式注册 Windows MF 后端(Media.Desktop 元包的 lib 分支按 Linux 编译,
    // 不得依赖其 RID 解析);VLC 由 CVideo.Playback 的 VlcMediaBackend 提供。
            .UseMedia(o => o.CustomBackend = new AwAUI.Media.Win32.Win32MediaBackend());

        if (withDevTools)
        {
            builder.UseDevTools();
        }

        return builder
            .ConfigureHost(host => AwUi.SetDispatcher(host.Dispatcher))
            .ConfigureHost(host => ShellProgram.ConfigureHost(host, App.Product.AccentHex, App.Product.Id))
            .Run<App>(args);
    }

    private static bool DebuggerIsAttached() => System.Diagnostics.Debugger.IsAttached;
}
