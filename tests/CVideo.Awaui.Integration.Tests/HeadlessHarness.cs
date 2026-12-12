using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Shadcn;
using AwAUI.UI;
using Xunit;

using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell.ViewModels;
using CVideo.Playback.Engine;
using CVideo.Shell;

namespace CVideo.Awaui.Integration.Tests;

/// <summary>
/// 无头集成夹具:真视图挂进 AwAUI.Headless 宿主,帧循环推进,断言运行时元素树。
/// 一个夹具实例 = 一个宿主 + 一个开好库的产品 VM(临时数据根,不碰用户数据)。
/// </summary>
public sealed class HeadlessHarness : IDisposable
{
    private readonly HeadlessPlatform _platform;
    private readonly ManualUIClock _clock;
    private readonly HeadlessWindow _window;
    private readonly SingleViewApplicationLifetime _lifetime;
    private readonly IDisposable _session;

    public VideoAppViewModel Vm { get; }

    public UIRoot Root { get; }

    public HeadlessWindow Window => _window;

    public HeadlessHarness()
    {
        ShellProgram.InitializeLocalization(); // 必须在任何 VM 构造之前(VM 缓存构造期文案)
        var root = Path.Combine(Path.GetTempPath(), $"cvideo-awtest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        Vm = new VideoAppViewModel(
            ProductFor(Path.Combine(root, "product-root")),
            new LibrarySessionFactory(Path.Combine(root, "data")),
            () => VideoPlayerSession.CreateShared(),
            new SettingsStore(Path.Combine(root, "data", "settings.cvideo.json")));
        Vm.OpenLibraryAsync(CreateMovieLibrary(root)).GetAwaiter().GetResult();

        _platform = new HeadlessPlatform { DefaultScale = 1.0 };
        _window = (HeadlessWindow)_platform.CreateWindow(new WindowOptions
        {
            Title = "CVideo.Awaui.Integration",
            Size = new Size(1280, 820),
        });
        using var renderer = new SoftwareRenderBackend();
        _clock = new ManualUIClock();
        var textEngine = new AwAUI.Text.DefaultTextEngine(AwAUI.Text.SystemFonts.CreateCollection());
        Root = null!;
        UIRoot? captured = null;
        _lifetime = new SingleViewApplicationLifetime(_window, _platform, renderer, textEngine)
        {
            HostConfiguring = host =>
            {
                host.Root.Clock = _clock;
                ShadcnTheme.Register();
                ShellProgram.ApplyAccent(host.Root, "#6A48E8");
                AwUi.SetDispatcher(host.Dispatcher);
                captured = host.Root;
            },
        };
        _session = _lifetime.Attach(new SidebarOnlyApplication(Vm), []);
        Pump(90);
        Root = captured ?? throw new InvalidOperationException("宿主根未就绪");
    }

    /// <summary>推进 N 帧(动画/重渲染/定时器都靠帧循环落地)。</summary>
    public void Pump(int frames = 40)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            _clock.Advance(_platform.FrameInterval);
            _platform.RunFrame();
        }
    }

    /// <summary>按类名收运行时元素(整词匹配:ClassName 是空白分隔的类 token 序列)。</summary>
    public IReadOnlyList<AwAUI.UI.Element> ElementsByClass(string className)
    {
        var found = new List<AwAUI.UI.Element>();
        void Walk(AwAUI.UI.Element element)
        {
            var tokens = element.ClassName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Contains(className, StringComparer.Ordinal))
            {
                found.Add(element);
            }

            foreach (var child in element.Children)
            {
                Walk(child);
            }
        }

        Walk(Root.RootElement);
        return found;
    }

    /// <summary>在窗口坐标处合成一次真实点击(命中测试 → 按下 → 抬起 → 推帧),走完整输入派发链。</summary>
    public void ClickAt(AwAUI.Point point)
    {
        RawPointerEvent P(RawPointerEventType type, PointerButtons changed, PointerButtons held) =>
            new(type, PointerType.Mouse, 1, point, changed, held, KeyModifiers.None,
                TimeSpan.FromMilliseconds(_timeMs += 16));
        Root.Input.DispatchPointer(P(RawPointerEventType.Move, PointerButtons.None, PointerButtons.None));
        Root.Input.DispatchPointer(P(RawPointerEventType.Down, PointerButtons.Left, PointerButtons.Left));
        Root.Input.DispatchPointer(P(RawPointerEventType.Up, PointerButtons.Left, PointerButtons.None));
        Pump(3);
    }

    /// <summary>点击一个元素的中心(合成点击)。</summary>
    public void Click(AwAUI.UI.Element element) => ClickAt(element.GetBoundingClientRect().Center);

    /// <summary>点击唯一拥有该类名的元素的中心;命中数量不对时直接失败,防误点。</summary>
    public void Click(string className)
    {
        var matches = ElementsByClass(className);
        Assert.True(matches.Count == 1,
            $"按类名「{className}」点击要求唯一元素,实际 {matches.Count} 个。");
        Click(matches[0]);
    }

    double _timeMs;

    public void Dispose()
    {
        _session.Dispose();
        Vm.LocalLlm.Shutdown();
    }

    /// <summary>最小可用影片库:占位文件足以驱动模块 VM 构建。</summary>
    private static string CreateMovieLibrary(string root)
    {
        var movies = Path.Combine(root, "movies");
        Directory.CreateDirectory(movies);
        foreach (var name in new[] { "Inception.2010.1080p.BluRay.mkv", "The Bear S02E01.mkv" })
        {
            File.WriteAllBytes(Path.Combine(movies, name), new byte[32]);
        }

        return movies;
    }

    /// <summary>产品身份:仓库 brand 的 product.json,数据根换成夹具临时目录(record with 克隆)。</summary>
    private static ShellProduct ProductFor(string dataRoot)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CVideo.slnx")))
        {
            dir = dir.Parent;
        }

        var product = CVideo.Shell.Product.ShellProductFileLoader.Load(
            Path.Combine(dir!.FullName, "brand", "cvideo", "product.json"),
            dataRoot,
            "cvideo");
        return product with { DataRoot = dataRoot, AuditPath = Path.Combine(dataRoot, "mcp-audit.jsonl") };
    }

    /// <summary>单视图应用:只挂壳(侧栏 + 模块面板),免产品工程依赖。</summary>
    private sealed class SidebarOnlyApplication(VideoAppViewModel vm) : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is SingleViewApplicationLifetime singleView)
            {
                singleView.MainView = new SnapsShellLike(vm);
            }
        }
    }

    /// <summary>与产品壳同构的最小组件:侧栏 + 模块切换(SnapsHost.cs 的同款,不跨工程引用它)。</summary>
    private sealed class SnapsShellLike(VideoAppViewModel vm) : AwAUI.UI.Component
    {
        private IDisposable? _bind;

        protected override void OnMount()
        {
            _bind = CVideo.Shell.Ui.VmBinder.Attach(vm, Invalidate);
            base.OnMount();
        }

        protected override void OnUnmount()
        {
            _bind?.Dispose();
            _bind = null;
            base.OnUnmount();
        }

        protected override AwAUI.UI.Node Build()
        {
            var content = vm.ShowSettings
                ? (AwAUI.UI.Node)new CVideo.Shell.Views.SettingsView { Vm = vm }
                : vm.ShowCinema && vm.CinemaModule is { } cinema
                    ? new CVideo.Modules.Video.Views.CinemaView { Vm = cinema }
                    : vm.ShowNetworkCinema && vm.NetworkCinemaModule is { } net
                        ? new CVideo.Modules.Video.Views.NetworkCinemaView { Vm = net }
                        : vm.ShowResource && vm.ResourceModule is { } resource
                            ? new CVideo.Modules.Video.Views.ResourceView { Vm = resource }
                            : vm.ShowTV && vm.TvModule is { } tv
                                ? new CVideo.Modules.Video.Views.TvView { Vm = tv }
                                : vm.ShowAi && vm.AiModule is { } ai
                                    ? new CVideo.Shell.Views.AiView { Vm = ai }
                                    : new AwAUI.UI.Div { Children = [new AwAUI.UI.Text(vm.StatusLine)] };

            return new AwAUI.UI.Div
            {
                Style = "display:flex;flex-direction:column;width:100%;height:100%;background:var(--background);",
                Children =
                [
                    new CVideo.Shell.Views.TitleBarView { Vm = vm },
                    new AwAUI.UI.Div
                    {
                        Style = "flex:1;min-width:0;min-height:0;display:flex;flex-direction:row;overflow:hidden;",
                        Children =
                        [
                            new CVideo.Shell.Views.ShellSidebarView { Vm = vm },
                            new AwAUI.UI.Div
                            {
                                Style = "flex:1;min-width:0;min-height:0;overflow:hidden;",
                                Children = [content],
                            },
                        ],
                    },
                ],
            };
        }
    }
}
