using System.Text;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Shadcn;
using AwAUI.UI;
using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Modules.Video.ViewModels;
using CVideo.Playback.Engine;
using CVideo.Shell;
using CVideo.Snaps;
using CVideo.Shell.ViewModels;
using CVideo.Shell.ViewModels.Ai;

// 界面快照(AwAUI.Headless):无头渲染各模块视图为 PNG + AI 能力边界断言。
// 用法:dotnet run --project tests/CVideo.Snaps -- [输出目录]
var outDir = args.FirstOrDefault(a => !a.StartsWith("--"))
    ?? Path.Combine(Path.GetTempPath(), "cvideo-snaps");
Directory.CreateDirectory(outDir);
AwUi.SetDispatcher(null); // 无头环境:AwUi.Post 同步执行,宿主调度器在 HostConfiguring 里再注入
ShellProgram.InitializeLocalization(); // 必须在任何 VM 构造之前(VM 缓存构造期文案)

var root = Path.Combine(Path.GetTempPath(), "cvideo-snaps-lib");
if (Directory.Exists(root))
{
    Directory.Delete(root, recursive: true);
}

var tvSeedDir = Path.Combine(root, "seed");
var dataRoot = Path.Combine(root, "data");
Directory.CreateDirectory(tvSeedDir);

// 影视库:最小占位影片文件 + 演示电视源。
var movies = Path.Combine(root, "movies");
GenerateMovies(movies);
var videoVm = new VideoAppViewModel(SnapsProduct.Value,
    new LibrarySessionFactory(dataRoot), () => VideoPlayerSession.CreateShared(),
    new SettingsStore(Path.Combine(dataRoot, "settings.cvideo.json")));
await videoVm.OpenLibraryAsync(movies);
SeedTv(videoVm.TV!, tvSeedDir);
// 种子落在开库之后:装载时的自动选中已错过,显式重载一次让 SelectedPlaylist 落首位(否则频道墙永空)。
videoVm.TvModule?.ReloadPlaylists();

var report = new StringBuilder();
var failures = 0;
UIRoot? snapsRoot = null;

// 无头宿主:软件渲染 + 单视图生命周期挂 SnapsShell(侧栏 + 模块面板,同产品壳结构)。
var platform = new HeadlessPlatform { DefaultScale = 1.0 };
var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
{
    Title = "CVideo.Snaps",
    Size = new Size(1360, 860),
});
using var renderer = new SoftwareRenderBackend();
var textEngine = new AwAUI.Text.DefaultTextEngine(AwAUI.Text.SystemFonts.CreateCollection());
var clock = new ManualUIClock();

var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, textEngine)
{
    HostConfiguring = host =>
    {
        host.Root.Clock = clock;
        CVideo.Shell.Localization.LangBootstrap.Initialize();
        ShadcnTheme.Register();
        ShellProgram.ApplyAccent(host.Root, SnapsProduct.Value.AccentHex);
        AwUi.SetDispatcher(host.Dispatcher);
        snapsRoot = host.Root;
    },
};

using var session = lifetime.Attach(new SnapsApplication(videoVm), []);
Settle(90);

void Settle(int frames = 60)
{
    for (var frame = 0; frame < frames; frame++)
    {
        clock.Advance(platform.FrameInterval);
        platform.RunFrame();
    }
}

// 主模块 × 两档尺寸:导航 → 落定 → 抓帧。
foreach (var (width, height) in new[] { (1360, 860), (1100, 700) })
{
    window.SetClientSize(new Size(width, height));
    Settle();
    foreach (var module in new[] { "cinema", "netcinema", "resources", "tv", "ai", "settings" })
    {
        await videoVm.NavigateToAsync(module);
        Settle();
        failures += Snap(window, $"cvideo-{module}-{width}x{height}", outDir, report);
    }
}

// 深色外观各来一张主视图(shadcn 变量直接打根,与 ShadcnTheme.SetDark 正路一致)。
ShadcnTheme.SetDark(snapsRoot!, dark: true);
Settle();
foreach (var module in new[] { "cinema", "netcinema", "tv" })
{
    await videoVm.NavigateToAsync(module);
    Settle();
    failures += Snap(window, $"cvideo-{module}-dark-1360x860", outDir, report);
}

ShadcnTheme.SetDark(snapsRoot!, dark: false);
Settle();
await videoVm.NavigateToAsync("tv");
Settle();

// —— 交互自动化:电视频道选中(无头环境 VLC 后端建不了 HWND 子窗,只断言选择链路与无崩溃) ——
var tv = videoVm.TvModule!;
if (tv.ChannelItems.FirstOrDefault(i => i.Channel.IsHls) is not { } firstChannel)
{
    failures++;
    report.AppendLine("## tv-click: 频道墙为空,无从点击 ✗");
}
else
{
    tv.SelectedItem = firstChannel;
    tv.PlayChannel(firstChannel);
    Settle();
    var selectOk = tv.SelectedItem?.Name == firstChannel.Name;
    failures += selectOk ? 0 : 1;
    report.AppendLine(selectOk
        ? $"## tv-click: 频道选中 ✓ ({firstChannel.Name};内嵌播放错误态按无头预期)"
        : $"## tv-click: 频道选中失败 ✗");
}

// —— 能力边界 + ask_user 目录断言(复用共享层 AI 依赖,不需要模型与 Key) ——
failures += RunBoundaryChecks(report);

File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
Console.WriteLine(report.ToString());
Console.WriteLine(failures > 0 ? $"CVideo.Snaps:失败 {failures} 项" : "CVideo.Snaps:全部通过 ✓");
return failures > 0 ? 1 : 0;

static int Snap(HeadlessWindow window, string name, string outDir, StringBuilder report)
{
    var frame = window.Framebuffer;
    if (frame is null)
    {
        report.AppendLine($"## {name}: 无帧输出 ✗");
        return 1;
    }

    PngCodec.Save(frame, Path.Combine(outDir, name + ".png"));
    report.AppendLine($"## {name}: ✓ ({frame.Width}x{frame.Height})");
    return 0;
}

static void GenerateMovies(string root)
{
    Directory.CreateDirectory(root);
    foreach (var name in new[]
    {
        "Inception.2010.1080p.BluRay.mkv",
        "The Adam Project (2022).mp4",
        "Dune Part Two 2024.mkv",
        "Breaking Bad S01E01.mkv",
        "Breaking Bad S01E02.mkv",
        "The Bear S02E01.mkv",
    })
    {
        File.WriteAllBytes(Path.Combine(root, name), new byte[64]);
    }
}

static void SeedTv(CVideo.Infrastructure.TV.TVDatabase db, string root)
{
    var groups = new[] { "香港", "台湾", "美国", "日本", "韩国", "英国", "法国", "德国", "意大利", "新加坡" };
    var lines = new List<string> { "#EXTM3U" };
    var index = 1;
    foreach (var group in groups)
    {
        for (var i = 0; i < 6; i++)
        {
            lines.Add($"#EXTINF:-1 tvg-id=\"ch{index}\" tvg-name=\"频道 {index}\" group-title=\"{group}\",频道 {group} {i + 1}");
            lines.Add($"http://127.0.0.1:9/{index}.m3u8");
            index++;
        }
    }

    db.ImportPlaylist("演示源", Path.Combine(root, "demo.m3u"), string.Join("\n", lines));
}

static int RunBoundaryChecks(StringBuilder report)
{
    // 能力边界 + ask_user 目录断言(复用共享层 AI 依赖,不需要模型与 Key)。
    var failures = 0;

    void Check(bool ok, string name)
    {
        if (!ok)
        {
            failures++;
        }

        report.AppendLine(ok ? $"## boundary: {name} ✓" : $"## boundary: {name} ✗");
    }

    var names = AiToolCatalog.Build().Select(t => t.Def.Name).ToList();
    Check(names.Contains("ask_user"), "ask_user 已进目录");

    var dir = Path.Combine(Path.GetTempPath(), "cvideo-boundary-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    var settings = new SettingsStore(Path.Combine(dir, "settings.json"));
    var aiTools = new AiTools(new MetadataStore(new GalleryDatabase(dir)), dir);

    var videoSet = new HashSet<AiToolModule> { AiToolModule.Cinema, AiToolModule.Resource, AiToolModule.Tv };
    var vm = new AiViewModel(aiTools, settings, videoSet);
    var full = vm.CandidateSpecs("deep", videoSet).Select(t => t.Def.Name).ToList();
    Check(full.Contains("ask_user") && full.Contains("search_movies") && !full.Contains("search_photos"),
        "视频模块集候选含 ask_user 与影院工具,不含图库工具");

    vm.ApplyRuntimeModules(videoSet);
    var prompt = vm.CurrentSystemPrompt();
    Check(prompt.Contains("已开启模块:") && prompt.Contains("影院")
        && prompt.Contains("网络资源") && prompt.Contains("电视") && !prompt.Contains("图库"),
        "提示词能力边界只列已开启模块");

    settings.Save(settings.Load() with { AiRolePrompt = "你是细致的影视管家;先汇报再行动。" });
    Check(vm.CurrentSystemPrompt().StartsWith("你是细致的影视管家"), "角色提示词组装在前");

    var miss = aiTools.DispatchAsync("ask_user", "{}").GetAwaiter().GetResult();
    Check(miss.Contains("question 不能为空"), "ask_user 坏参数可读报错");
    var hitAsk = aiTools.DispatchAsync("ask_user",
        "{\"question\":\"删哪些?\",\"options\":[\"全部\",\"仅重复\"] }").GetAwaiter().GetResult();
    Check(hitAsk.Contains("删哪些?") && hitAsk.Contains("仅重复"), "ask_user 直通回执");

    return failures;
}
