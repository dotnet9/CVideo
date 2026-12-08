using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CView.Infrastructure.Library;
using CView.Infrastructure.Platform;
using CView.Playback.Engine;
using CView.Shell.ViewModels;
using CView.Modules.Video.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using CVideo.App.Views;

namespace CVideo.App;

public partial class App : Avalonia.Application
{
    /// <summary>产品身份:品牌文案/模块集/MCP 端口;三个产品各不相同。</summary>
    /// <summary>产品配置:从应用输出目录 product.json 加载,用户目录可覆盖。</summary>
    public static readonly ShellProduct Product =
        CView.Shell.Product.ShellProductFileLoader.Load(
            Path.Combine(AppContext.BaseDirectory, "product.json"),
            CView.Core.Data.AppData.EnsureProductRoot("cvideo"),
            "cvideo");

    /// <summary>应用级宿主:服务注册集中在 <see cref="BuildHost" />,界面只取用。</summary>
    public IHost AppHost { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this); // XamlIl 要求类型内可见 Load 调用,否则 AVLN3000 跳过整个程序集的 populate 发射

    public override void OnFrameworkInitializationCompleted()
    {
        AppHost = BuildHost();
        AppHost.Start();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = AppHost.Services.GetRequiredService<VideoAppViewModel>(),
            };
            var mainVm = (VideoAppViewModel)desktop.MainWindow.DataContext;
            // MCP 服务随应用启动恢复(开关开着就监听);本地模型开关开着也顺手把服务拉起来。
            _ = mainVm.Mcp.InitializeAsync();
            _ = mainVm.LocalLlm.RefreshAsync();
            desktop.ShutdownRequested += (_, _) =>
            {
                mainVm.LocalLlm.Shutdown();
                _ = mainVm.Mcp.ShutdownAsync();
                _ = AppHost.StopAsync(TimeSpan.FromSeconds(3));
            };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime factoryLifetime)
        {
            // 移动端(Avalonia 12):活动生命周期用工厂供给壳层视图。
            factoryLifetime.MainViewFactory = () => new ProductShellView
            {
                DataContext = AppHost.Services.GetRequiredService<VideoAppViewModel>(),
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new ProductShellView
            {
                DataContext = AppHost.Services.GetRequiredService<VideoAppViewModel>(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static IHost BuildHost()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();

        // 数据根目录:产品根(%LocalAppData%\CVideo),旁挂数据/设置都在这;旧 settings.json 回落。
        var dataRoot = App.Product.DataRoot;
        var settingsPath = Path.Combine(dataRoot, "settings.cvideo.json");
        builder.Services.AddSingleton(new SettingsStore(settingsPath,
            Path.Combine(dataRoot, "settings.json"), App.Product.DefaultMcpPort));
        builder.Services.AddSingleton<ILibrarySessionFactory>(new LibrarySessionFactory(dataRoot,
            CView.Core.Data.AppData.LegacyRoot()));
        builder.Services.AddSingleton<Func<VideoPlayerSession>>(() => VideoPlayerSession.CreateShared());
        builder.Services.AddSingleton<VideoAppViewModel>(sp => ActivatorUtilities.CreateInstance<VideoAppViewModel>(
            sp, App.Product, sp.GetRequiredService<ILibrarySessionFactory>(),
            sp.GetRequiredService<Func<VideoPlayerSession>>(),
            sp.GetRequiredService<SettingsStore>()));

        return builder.Build();
    }
}
