using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Shell;
using CVideo.Shell.Product;
using CVideo.Shell.ViewModels;
using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Playback.AwMedia;
using CVideo.Playback.Engine;
using CVideo.Modules.Video.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CVideo.App;

/// <summary>
/// CVideo 应用宿主:产品身份(product.json)→ DI 容器 → 主窗口(无边框自绘 chrome)。
/// MCP 服务随应用启动恢复;退出时停本地模型/MCP/宿主。
/// </summary>
public sealed class App : Application
{
    /// <summary>产品身份:品牌文案/模块集/MCP 端口;三个产品各不相同。用户目录可覆盖。</summary>
    public static readonly ShellProduct Product =
        ShellProductFileLoader.Load(
            Path.Combine(AppContext.BaseDirectory, "product.json"),
            CVideo.Core.Data.AppData.EnsureProductRoot("cvideo"),
            "cvideo");

    /// <summary>应用级宿主:服务注册集中在 <see cref="BuildHost" />,界面只取用。</summary>
    public IHost AppHost { get; private set; } = null!;

    public override void OnFrameworkInitializationCompleted()
    {
        AppHost = BuildHost();
        AppHost.Start();

        if (Lifetime is DesktopApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var mainVm = AppHost.Services.GetRequiredService<VideoAppViewModel>();
            desktop.MainWindow = new Window(new WindowOptions
            {
                Title = Product.WindowTitle,
                Size = new Size(1280, 820),
                MinWidth = 960,
                MinHeight = 600,
                Decorations = WindowDecorations.None,
                Icon = LoadAppIcon(),
            })
            {
                Content = new Views.ProductShellView
                {
                    Vm = mainVm,
                },
            };

            // MCP 服务随应用启动恢复(开关开着就监听);本地模型开关开着也顺手把服务拉起来。
            _ = mainVm.Mcp.InitializeAsync();
            _ = mainVm.LocalLlm.RefreshAsync();

            // 命令行目标(CVideo.exe <url|本地路径>):外部拉起播放测试,走统一播放管线(桌面多窗进独立播放窗)。
            // owned 播放窗依赖已显示的 owner:等主窗 Opened 后再起播,提前开会被吞。
            var argTarget = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(static a =>
                (Uri.TryCreate(a, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                || File.Exists(a));
            if (argTarget is not null)
            {
                void OnMainOpened(Window window)
                {
                    desktop.MainWindow!.Opened -= OnMainOpened;
                    _ = mainVm.PlayUrlFromArgumentAsync(argTarget);
                }

                desktop.MainWindow!.Opened += OnMainOpened;
            }
            desktop.ShutdownRequested += e =>
            {
                mainVm.LocalLlm.Shutdown();
                _ = mainVm.Mcp.ShutdownAsync();
                _ = AppHost.StopAsync(TimeSpan.FromSeconds(3));
            };
        }
    }

    private static IHost BuildHost()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();

        // 数据根目录:产品根(%LocalAppData%\CVideo),旁挂数据/设置都在这;旧 settings.json 回落。
        var dataRoot = Product.DataRoot;
        var settingsPath = Path.Combine(dataRoot, "settings.cvideo.json");
        builder.Services.AddSingleton(new SettingsStore(settingsPath,
            Path.Combine(dataRoot, "settings.json"), Product.DefaultMcpPort));
        builder.Services.AddSingleton<ILibrarySessionFactory>(new LibrarySessionFactory(dataRoot,
            CVideo.Core.Data.AppData.LegacyRoot()));
        builder.Services.AddSingleton<Func<VideoPlayerSession>>(() => VideoPlayerSession.CreateShared());
        builder.Services.AddSingleton<VideoAppViewModel>(sp => ActivatorUtilities.CreateInstance<VideoAppViewModel>(
            sp, Product, sp.GetRequiredService<ILibrarySessionFactory>(),
            sp.GetRequiredService<Func<VideoPlayerSession>>(),
            sp.GetRequiredService<SettingsStore>()));

        return builder.Build();
    }

    /// <summary>应用图标:随包 Assets/logo.png(csproj 已暂存),Win32 后端同步到原生标题栏与任务栏;缺文件返回 null 走系统默认。</summary>
    private static AwAUI.Graphics.Bitmap? LoadAppIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
        if (!File.Exists(iconPath))
        {
            return null;
        }

        try
        {
            return AwAUI.Imaging.ImageDecoder.Decode(File.ReadAllBytes(iconPath));
        }
        catch (Exception)
        {
            return null;
        }
    }
}
