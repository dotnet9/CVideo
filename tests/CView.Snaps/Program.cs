using System.Text;
using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia;
using CView.Infrastructure.Data;
using CView.Infrastructure.Intelligence;
using CView.Infrastructure.Library;
using CView.Infrastructure.Platform;
using CView.Modules.Video.ViewModels;
using CView.Modules.Video.Views;
using CView.Playback.Engine;
using CView.Shell.ViewModels;
using CView.Shell.ViewModels.Ai;
using CView.Shell;
using CView.Snaps;
using SkiaSharp;

// 界面快照:无头渲染各视图为 PNG,并做布局自检——
// 越界(被窗口边缘切掉)/挤压(容器装不下)/无模板(Arc 未覆盖的控件,渲染为空白)。
// 用法:dotnet run --project tests/CView.Snaps -- [输出目录]
var outDir = args.FirstOrDefault(a => !a.StartsWith("--"))
    ?? Path.Combine(Path.GetTempPath(), "cview-snaps");
Directory.CreateDirectory(outDir);

// 注意:必须直接调 ConfigureApp(builder),不能 builder.With(ConfigureApp)——
// Avalonia 的 With(Action<AppBuilder>) 会丢掉 UseArc 在 AfterSetup 里注册的安装回调,
// 实测两者分别得到 2123 个设计令牌与 0 个令牌(控件全部裸奔)。
var appBuilder = AppBuilder.Configure<SnapsApp>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
ShellProgram.ConfigureApp(appBuilder);
appBuilder.SetupWithoutStarting();

var exitCode = 0;
var interactionFailures = 0;
using var done = new CancellationTokenSource();
Dispatcher.UIThread.Post(async () =>
{
    try
    {
        interactionFailures = await SnapAllAsync(outDir);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        exitCode = 1;
    }
    finally
    {
        done.Cancel();
    }
});
Dispatcher.UIThread.MainLoop(done.Token);
if (interactionFailures > 0)
{
    Console.WriteLine($"CView.Snaps:点击自动化 {interactionFailures} 项失败");
    exitCode = 1;
}
return exitCode;

static async Task<int> SnapAllAsync(string outDir)
{
    var root = Path.Combine(Path.GetTempPath(), "cview-snaps-lib");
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
    var videoVm = new VideoAppViewModel(SnapsProducts.CVideo,
        new LibrarySessionFactory(dataRoot), () => VideoPlayerSession.CreateShared(),
        new SettingsStore(Path.Combine(dataRoot, "settings.cvideo.json")));
    await videoVm.OpenLibraryAsync(movies);
    SeedTv(videoVm.TV!, tvSeedDir);
    // 种子落在开库之后:装载时的自动选中已错过,显式重载一次让 SelectedPlaylist 落首位(否则频道墙永空)。
    videoVm.TvModule?.ReloadPlaylists();

    var report = new StringBuilder();
    var clippedTotal = 0;

    var videoWindow = SnapsWindow.Create(videoVm);
    videoWindow.Show();
    await Task.Delay(2500);

    foreach (var (width, height) in new[] { (1360, 860), (1100, 700) })
    {
        foreach (var module in new[] { "cinema", "netcinema", "resources", "tv", "ai", "settings" })
        {
            await videoVm.NavigateToAsync(module);
            await SnapTasks.SettleAsync();
            clippedTotal += await SnapTasks.SnapAsync(videoWindow, $"cvideo-{module}-{width}x{height}", outDir, width, height, report);
        }
    }

    // 深色外观各来一张主视图。
    // 注意:外观切换必须走 ArcThemeManager(ThemeSwitcher 的正路)——直接设 Application 的
    // RequestedThemeVariant 只会翻 x:ThemeDictionaries 字典,Arc 令牌不会重算,两半各亮各的。
    TKCode.Arc.ArcThemeManager.Current.Apply(t => t.Appearance(TKCode.Arc.ArcAppearance.Dark));
    await SnapTasks.SettleAsync();
    foreach (var module in new[] { "cinema", "netcinema", "tv" })
    {
        await videoVm.NavigateToAsync(module);
        await SnapTasks.SettleAsync();
        clippedTotal += await SnapTasks.SnapAsync(videoWindow, $"cvideo-{module}-dark-1360x860", outDir, 1360, 860, report);
    }

    TKCode.Arc.ArcThemeManager.Current.Apply(t => t.Appearance(TKCode.Arc.ArcAppearance.Light));
    await SnapTasks.SettleAsync();

    // —— UI 自动化点击:电视频道卡单击即播(无头鼠标事件走真实输入管线) ——
    var clickFailures = 0;
    await videoVm.NavigateToAsync("tv");
    await SnapTasks.SettleAsync();
    // 频道卡异步装载(主题切换后首帧尤其慢):轮询至多 3s,找不到才算失败。
    TVChannelCardView? tvCard = null;
    for (var waited = 0; waited < 3000; waited += 200)
    {
        tvCard = videoWindow.GetVisualDescendants().OfType<TVChannelCardView>().FirstOrDefault();
        if (tvCard is not null)
        {
            break;
        }

        await Task.Delay(200);
    }
    var tvView = videoWindow.GetVisualDescendants().OfType<TVView>().FirstOrDefault();
    report.AppendLine($"## tv-diag: tvView={tvView is not null}, dc={tvView?.DataContext?.GetType().Name ?? "null"}, cards={videoWindow.GetVisualDescendants().OfType<TVChannelCardView>().Count()}");
    if (tvCard is null)
    {
        clickFailures++;
        report.AppendLine("## tv-click: 电视墙里找不到频道卡");
    }
    else
    {
        var matrix = tvCard.TransformToVisual(videoWindow) ?? Avalonia.Matrix.Identity;
        var clickPoint = new Point(tvCard.Bounds.Width / 2, tvCard.Bounds.Height / 2).Transform(matrix);
        videoWindow.MouseMove(clickPoint);
        videoWindow.MouseDown(clickPoint, MouseButton.Left);
        videoWindow.MouseUp(clickPoint, MouseButton.Left);
        await SnapTasks.SettleAsync();
        var tv = videoVm.TvModule!;
        var clickedName = tv.SelectedItem?.Name ?? string.Empty;
        var playOk = tv.IsPlaying && tv.PlayingTitle == clickedName;
        if (!playOk)
        {
            clickFailures++;
        }

        report.AppendLine(playOk
            ? $"## tv-click: 单击即播 ✓ ({clickedName})"
            : $"## tv-click: 单击后未进入播放态(selected={clickedName}, playing={tv.IsPlaying})");
    }

    await SnapTasks.SettleAsync();

    // —— 交互自动化:影视(设置页保存真实落盘) ——
    var videoFailures = 0;
    await videoVm.NavigateToAsync("settings");
    await SnapTasks.SettleAsync();
    var saveButton = HeadlessClick.ArcButtonWithText(videoWindow, "保存设置");
    if (saveButton is null)
    {
        videoFailures++;
        report.AppendLine("## video-ui: 找不到保存按钮 ✗");
    }
    else
    {
        await HeadlessClick.ClickAsync(videoWindow, saveButton);
        var settingsFile = Path.Combine(dataRoot, "settings.cvideo.json");
        var saved = File.Exists(settingsFile);
        if (!saved)
        {
            videoFailures++;
        }

        report.AppendLine(saved ? "## video-ui: 保存设置落盘 ✓" : "## video-ui: 保存设置未落盘 ✗");
    }

    videoWindow.Hide();
    var boundaryFailures = RunBoundaryChecks(report);
    File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
    Console.WriteLine(report.ToString());
    return clickFailures + videoFailures + boundaryFailures;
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

static void SeedTv(CView.Infrastructure.TV.TVDatabase db, string root)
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

    var dir = Path.Combine(Path.GetTempPath(), "cview-boundary-" + Guid.NewGuid().ToString("N"));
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

    Console.WriteLine($"## boundary: 能力边界/ask_user 断言完成,失败 {failures}");
    return failures;
}
