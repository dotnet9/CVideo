using CVideo.Core.Imaging;
using CVideo.Core.Layout;
using CVideo.Infrastructure.Backup;
using CVideo.Content.Ai;
using CVideo.Content.Cinema;
using CVideo.Content.WebCatalog;
using CVideo.Content.Iptv;
using CVideo.Core.Media;
using CVideo.Core.Matching;
using CVideo.Infrastructure.Cinema;
using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Imaging;
using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Mcp;
using CVideo.Infrastructure.Platform;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using CVideo.Infrastructure.Interop;
using CVideo.Infrastructure.Playback;
using CVideo.Infrastructure.Resources;
using CVideo.Infrastructure.Scanning;
using CVideo.Infrastructure.TV;
using CVideo.Playback;
using CVideo.Playback.AwMedia;
using CVideo.Playback.Ffmpeg;
using CVideo.Playback.Probe;
using CVideo.Playback.TvClip;
using CVideo.Playback.Subtitles;
using System.IO.Compression;
using LibVLCSharp.Shared;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using System.Text;

// 无 UI 断言自测(命令行工具链不引测试框架,先用可执行 target 做检查)。
var failures = new List<string>();

const string SampleFfprobeJson = """
{
  "streams": [
    {
      "codec_name": "h264",
      "codec_type": "video",
      "field_order": "progressive",
      "color_range": "tv"
    },
    {
      "codec_name": "aac",
      "codec_type": "audio"
    }
  ],
  "format": {
    "format_name": "mov,mp4,m4a,3gp,3g2,mj2"
  }
}
""";

const string SampleFfprobeHdrJson = """
{
  "streams": [
    {
      "codec_name": "hevc",
      "codec_type": "video",
      "field_order": "tt",
      "color_transfer": "smpte2084",
      "color_primaries": "bt2020"
    }
  ],
  "format": {
    "format_name": "mov,mp4,m4a,3gp,3g2,mj2"
  }
}
""";

RunSettingsChecks();
RunLocalLlmAdvisorChecks();
await RunPlaybackChecks();
await RunVlcChecks();
RunSubtitleChecks();
RunIptvChecks();
RunCatchupChecks();
RunLogoChecks();
RunEpgChecks();
RunTVChecks();
RunTmdbChecks();
RunCinemaChecks();
RunResourceChecks();
await RunNetworkCinemaChecks();
RunQueryChecks();
RunAiLoopChecks();
RunClipChecks();
RunProgressChecks();
RunNfoChecks();
RunTvDeepChecks();
RunFailoverChecks();
RunSourcesInteropChecks();
await RunPlaybackRouteChecks();
RunLocalLlmChecks();
await RunMcpChecks();
RunLocalizationChecks();

if (failures.Count == 0)
{
    Console.WriteLine("CVideo.Checks:全部通过 ✓");
    return 0;
}

foreach (var failure in failures)
{
    Console.WriteLine($"✗ {failure}");
}

Console.WriteLine($"CVideo.Checks:失败 {failures.Count} 项");
return 1;

void Expect(bool condition, string name)
{
    if (!condition)
    {
        failures.Add(name);
    }
}

/// <summary>从当前目录向上找指定相对路径(仓库根处运行 dotnet run 时即命中)。</summary>
static string? FindDirectoryUpward(string relativePath)
{
    var directory = new DirectoryInfo(Environment.CurrentDirectory);
    for (var i = 0; i < 6 && directory is not null; i++)
    {
        var candidate = Path.Combine(directory.FullName, relativePath);
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        directory = directory.Parent;
    }

    return null;
}

/// <summary>编码布局校验:pad 段之前一位必须是 eos(全满时 eos 在末尾)。</summary>
void RunSettingsChecks()
{
    // 设置存取:写读回环,损坏文件回退默认值。
    var file = Path.Combine(Path.GetTempPath(), "cvideo-settings-" + Guid.NewGuid().ToString("N") + ".json");
    var store = new SettingsStore(file);

    Expect(store.Load().LastLibraryPath is null, "无文件时返回默认设置");

    store.Save(new AppSettings(@"D:\Photos"));
    var reloaded = new SettingsStore(file).Load();
    Expect(reloaded.LastLibraryPath == @"D:\Photos", "保存后能原样读回");

    File.WriteAllText(file, "{ broken json");
    Expect(new SettingsStore(file).Load().LastLibraryPath is null, "损坏文件回退默认值");

    try
    {
        File.Delete(file);
    }
    catch (IOException)
    {
        // 临时文件清理失败不作为检查失败。
    }
}

void RunLocalizationChecks()
{
    // i18n 往返:双库 JSON 装载 + zh/en 双向切换(设置页语言选择器的底层断言)。
    CVideo.Shell.Localization.LangBootstrap.Initialize();
    var shell = CVideo.Shell.Localization.Language.Settings.Save;
    var mgr = CodeWF.Toolkit.Lang.I18nManager.Instance;
    Expect(mgr.GetResource(shell) == "保存设置", "Shell zh-CN 资源命中(默认)");
    CVideo.Shell.Localization.LangBootstrap.SetCulture("en-US");
    Expect(mgr.GetResource(shell) == "Save Settings", "Shell en-US 切换命中");
    Expect(mgr.GetResource(CVideo.Modules.Video.Localization.Language.Tv.Play) == "▶ Play",
        "Video en-US 资源命中");
    CVideo.Shell.Localization.LangBootstrap.SetCulture("zh-CN");
    Expect(mgr.GetResource(CVideo.Modules.Video.Localization.Language.Tv.Play) == "▶ 播放",
        "Video 切回 zh-CN");
}

void RunLocalLlmAdvisorChecks()
{
    // 从真清单取档位:1.5B(1.1GB)/3B-VL(2.8GB)/4B-VL(3.3GB)/8B-VL(6.2GB)。
    var catalog = LocalLlmCatalog.Load(FindRepoFile("Resources", "Models", "local-llm.json"));
    var byId = catalog.Options.ToDictionary(o => o.Id);
    Expect(byId.Count >= 5, $"清单档位齐全(实际 {byId.Count})");

    // 家用机:RTX 4070 12G + 32G 内存 → 全档 GPU 加速,8B 顶格可跑。
    var home = new LocalLlmHardware(32L * 1024 * 1024 * 1024, "NVIDIA GeForce RTX 4070", 12L * 1024 * 1024 * 1024);
    Expect(LocalLlmAdvisor.Fit(byId["cvideo-qwen3vl:8b"], home) == LocalLlmFitKind.GpuOk, "家用机 8B 走 GPU");
    Expect(LocalLlmAdvisor.Fit(byId["cvideo-qwen2.5:1.5b"], home) == LocalLlmFitKind.GpuOk, "家用机 1.5B 走 GPU");

    // 笔记本:核显(无独立显存)+ 32G 内存 → 全档 CPU 可跑(偏慢)。
    var laptop = new LocalLlmHardware(32L * 1024 * 1024 * 1024, null, null);
    Expect(LocalLlmAdvisor.Fit(byId["cvideo-qwen3vl:4b"], laptop) == LocalLlmFitKind.CpuOk, "笔记本 4B 走 CPU");
    Expect(LocalLlmAdvisor.Fit(byId["cvideo-qwen2.5:1.5b"], laptop) == LocalLlmFitKind.CpuOk, "笔记本 1.5B 走 CPU");

    // 低配:8G 内存无独显 → 8B 资源不足,1.5B 可跑。
    var low = new LocalLlmHardware(8L * 1024 * 1024 * 1024, null, null);
    Expect(LocalLlmAdvisor.Fit(byId["cvideo-qwen3vl:8b"], low) == LocalLlmFitKind.Insufficient, "低配 8B 资源不足");
    Expect(LocalLlmAdvisor.Fit(byId["cvideo-qwen2.5:1.5b"], low) == LocalLlmFitKind.CpuOk, "低配 1.5B 可跑");

    // 徽标文案三态。
    Expect(LocalLlmAdvisor.Badge(LocalLlmFitKind.GpuOk) == "GPU 加速", "GPU 徽标文案");
    Expect(LocalLlmAdvisor.Badge(LocalLlmFitKind.CpuOk).Contains("CPU"), "CPU 徽标文案");
    Expect(LocalLlmAdvisor.Badge(LocalLlmFitKind.Insufficient) == "资源不足", "不足徽标文案");

    // 真机探测冒烟:内存总量必须 > 0(显卡探测结果因机器而异,不断言)。
    var hardware = LocalLlmHardwareProbe.Probe();
    Expect(hardware.RamBytes > 0, $"真机内存探测 > 0(实际 {hardware.RamBytes / 1024 / 1024} MB)");
    Console.WriteLine($"## llm-hw: {hardware.SummaryText}");
}

static string FindRepoFile(params string[] parts)
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    for (var i = 0; i < 10 && directory is not null; i++)
    {
        var candidate = directory.FullName;
        foreach (var part in parts)
        {
            candidate = Path.Combine(candidate, part);
        }

        if (File.Exists(candidate))
        {
            return candidate;
        }

        directory = directory.Parent;
    }

    throw new FileNotFoundException("找不到 " + string.Join("/", parts));
}

async Task RunPlaybackChecks()
{
    // 直连判定矩阵:容器/编码/隔行/HDR 的排列组合。
    Expect(DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("mov,mp4,m4a,3gp,3g2,mj2", "h264", "aac", IsHdr: false, IsInterlaced: false)),
        "mp4+h264+aac 直连");
    Expect(DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("mp4", "hevc", "", IsHdr: false, IsInterlaced: false)),
        "mp4+hevc 无音轨直连");
    Expect(!DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("matroska,mkv", "h264", "aac", IsHdr: false, IsInterlaced: false)),
        "mkv 不直连");
    Expect(!DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("mp4", "mpeg2video", "aac", IsHdr: false, IsInterlaced: false)),
        "mpeg2 不直连");
    Expect(!DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("mp4", "h264", "dts", IsHdr: false, IsInterlaced: false)),
        "dts 音轨不直连");
    Expect(!DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("mp4", "h264", "aac", IsHdr: false, IsInterlaced: true)),
        "隔行不直连");
    Expect(!DirectPlayResolver.CanPlayDirect(
            new MediaTrackInfo("mp4", "h264", "aac", IsHdr: true, IsInterlaced: false)),
        "HDR 不直连");

    // 探针解析:用采样 JSON 断言字段提取与 HDR/隔行标记。
    var probed = MediaProbe.Parse(SampleFfprobeJson);
    Expect(probed is not null, "采样 ffprobe JSON 可解析");
    Expect(probed!.Container.Contains("mov") && probed.Container.Contains("mp4"), "容器名完整保留");
    Expect(probed.VideoCodec == "h264" && probed.AudioCodec == "aac", "主视频/音频编码提取正确");
    Expect(!probed.IsHdr && !probed.IsInterlaced, "SDR 逐行采样无 HDR/隔行标记");

    var hdrProbed = MediaProbe.Parse(SampleFfprobeHdrJson);
    Expect(hdrProbed is not null && hdrProbed.IsHdr && hdrProbed.IsInterlaced,
        "HDR10 隔行采样正确标记");

    // 真实链路:本机有 ffmpeg 才跑 —— 定位、生成测试片、探针回读。
    var paths = FfmpegPaths.Resolve();
    if (paths is null)
    {
        Console.WriteLine("  (未找到 ffmpeg,跳过真实探针链路;tools/fetch-ffmpeg.ps1 可补齐)");
        return;
    }

    var work = Path.Combine(Path.GetTempPath(), "cvideo-playback-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    var clip = Path.Combine(work, "clip.mp4");
    var generated = await FfmpegRunner.RunAsync(paths,
        $"-f lavfi -i testsrc=duration=0.5:size=128x96:rate=15 -pix_fmt yuv420p -y \"{clip}\"");
    Expect(generated.Success && File.Exists(clip), "ffmpeg 生成测试片成功");

    var info = await MediaProbe.ProbeAsync(paths, clip);
    Expect(info is not null && info.Container.Contains("mp4") && info.VideoCodec == "h264",
        "真实探针回读 mp4/h264");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

async Task RunPlaybackRouteChecks()
{
    // MIME 映射:容器+编码 → canPlayType 口径的 MIME+codecs 串。
    var mp4Mime = PlaybackMime.For(new MediaTrackInfo("mov,mp4,m4a,3gp", "h264", "aac", IsHdr: false, IsInterlaced: false));
    Expect(mp4Mime == "video/mp4; codecs=\"avc1, mp4a.40.2\"", "mp4+h264+aac → MIME+codecs");
    var hevcMime = PlaybackMime.For(new MediaTrackInfo("mp4", "hevc", "", IsHdr: false, IsInterlaced: false));
    Expect(hevcMime == "video/mp4; codecs=\"hvc1\"", "mp4+hevc 无音轨 → 仅视频 codecs");
    var dtsMime = PlaybackMime.For(new MediaTrackInfo("matroska,mkv", "h264", "dts", IsHdr: false, IsInterlaced: false));
    Expect(dtsMime == "video/x-matroska; codecs=\"avc1\"", "未知音轨编码跳过不整串放弃");
    Expect(PlaybackMime.For(new MediaTrackInfo("rm", "cook", "", IsHdr: false, IsInterlaced: false)) is null,
        "未知容器 → null(放弃直读选路)");
    Expect(PlaybackMime.ForPath(@"C:\a\movie.mp4") == "video/mp4", "本地路径扩展名 → MIME");
    Expect(PlaybackMime.ForPath("http://x/y.mp4?token=1") == "video/mp4", "URL 查询串被剥掉");
    Expect(PlaybackMime.ForPath("http://x/z.m3u8") == "application/vnd.apple.mpegurl", "m3u8 → HLS MIME");
    Expect(PlaybackMime.ForPath("http://x/noext") is null, "无扩展名 → null");

    // 选路矩阵:isLive / simulated 门控 / 直连画像 / CanPlay 态度 / 扩展名。
    var direct = new MediaTrackInfo("mp4", "h264", "aac", IsHdr: false, IsInterlaced: false);
    var mkv = new MediaTrackInfo("matroska,mkv", "h264", "dts", IsHdr: false, IsInterlaced: false);
    var file = new Uri(@"C:\a\movie.mp4");
    var url = new Uri("http://x/y.mp4");
    var hls = new Uri("http://x/z.m3u8");
    var noExt = new Uri("http://x/play");

    VideoSupport Probably(string _) => VideoSupport.Maybe;
    VideoSupport No(string _) => VideoSupport.No;

    Expect(PlaybackRouter.Select(url, isLive: true, direct, backendIsReal: true, Probably)
        == PlaybackEngineKind.Vlc, "直播一律 Vlc");
    Expect(PlaybackRouter.Select(url, isLive: false, direct, backendIsReal: false, Probably)
        == PlaybackEngineKind.Vlc, "simulated 内核门控 → Vlc");
    Expect(PlaybackRouter.Select(file, isLive: false, direct, backendIsReal: true, Probably)
        == PlaybackEngineKind.AwMedia, "本地直连画像全绿 + CanPlay → AwMedia");
    Expect(PlaybackRouter.Select(file, isLive: false, direct, backendIsReal: true, No)
        == PlaybackEngineKind.Vlc, "本机 CanPlay=No → Vlc");
    Expect(PlaybackRouter.Select(file, isLive: false, mkv, backendIsReal: true, Probably)
        == PlaybackEngineKind.Vlc, "mkv+dts 画像不直连 → Vlc");
    Expect(PlaybackRouter.Select(file, isLive: false, null, backendIsReal: true, Probably)
        == PlaybackEngineKind.Vlc, "探针失败兜底 Vlc");
    Expect(PlaybackRouter.Select(hls, isLive: false, null, backendIsReal: true, Probably)
        == PlaybackEngineKind.Vlc, "网络 m3u8 → Vlc(MF 不接 HLS)");
    Expect(PlaybackRouter.Select(url, isLive: false, null, backendIsReal: true, Probably)
        == PlaybackEngineKind.AwMedia, "网络 mp4 直链 → AwMedia");
    Expect(PlaybackRouter.Select(noExt, isLive: false, null, backendIsReal: true, Probably)
        == PlaybackEngineKind.Vlc, "无扩展名直链 → Vlc");

    // 真实环境门控:MF 是系统组件(Windows 恒可用);网络 mp4 直链按扩展名落 AwMedia,HLS 落 Vlc。
    Expect(PlaybackRouter.AwMediaAvailable == OperatingSystem.IsWindows(), "直读内核可用性与平台一致");
    Expect(await PlaybackRouter.SelectAsync(url, isLive: false) == PlaybackEngineKind.AwMedia,
        "SelectAsync 网络 mp4 直链 → AwMedia(Windows)");
    Expect(await PlaybackRouter.SelectAsync(hls, isLive: false) == PlaybackEngineKind.Vlc,
        "SelectAsync 网络直播流落 Vlc");

    // 字幕 cue 取词:位置落段内、段间空隙、段外、空轨。
    var track = new CVideo.Playback.Subtitles.SubtitleTrack(
        [new CVideo.Playback.Subtitles.SubtitleCue(0, 1000, "第一句"),
         new CVideo.Playback.Subtitles.SubtitleCue(2000, 3000, "第二句")], "srt");
    Expect(MediaControllerSession.CueAt(track, 500) == "第一句", "cue 落段内");
    Expect(MediaControllerSession.CueAt(track, 1500) is null, "cue 段间空隙为空");
    Expect(MediaControllerSession.CueAt(track, 2500) == "第二句", "cue 落第二段");
    Expect(MediaControllerSession.CueAt(track, 4000) is null, "cue 段外为空");
    Expect(MediaControllerSession.CueAt(null, 500) is null, "空轨为空");
}

async Task RunVlcChecks()
{
    // 真实播放链路:生成测试片 → libvlc 无界面起播 → 数秒内进入 Playing 且时间在走。
    var paths = FfmpegPaths.Resolve();
    if (paths is null)
    {
        Console.WriteLine("  (未找到 ffmpeg,跳过 libvlc 播放链路)");
        return;
    }

    var work = Path.Combine(Path.GetTempPath(), "cvideo-vlc-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    var clip = Path.Combine(work, "tone.mp3");
    var generated = await FfmpegRunner.RunAsync(paths,
        $"-f lavfi -i sine=frequency=440:duration=2 -c:a libmp3lame -y \"{clip}\"");
    if (!generated.Success)
    {
        Expect(false, "libvlc 链路前置:生成测试音频");
        return;
    }

    LibVLCSharp.Shared.Core.Initialize();
    using var libVlc = new LibVLC();
    using var player = new MediaPlayer(libVlc);

    var playingSeen = false;
    var endedSeen = false;
    player.Playing += (_, _) => playingSeen = true;
    player.EndReached += (_, _) => endedSeen = true;

    player.Play(new Media(libVlc, new Uri(clip)));

    for (var waited = 0; waited < 10000 && !endedSeen; waited += 100)
    {
        await Task.Delay(100);
    }

    Expect(playingSeen, "libvlc 起播进入 Playing");
    Expect(endedSeen, "libvlc 播放走完到结尾(时钟推进)");

    player.Stop();

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunSubtitleChecks()
{
    // SRT:标签剥离、逗号/点毫秒都认、无序号块也认。
    var srt = SubtitleParser.Parse(
        """
        1
        00:00:01,000 --> 00:00:04,500
        <i>Hello</i> world

        2
        00:00:05.000 --> 00:00:07,000
        第二行字幕
        多行文本

        损坏块没有时间轴,应被跳过
        """, "demo.srt");
    Expect(srt.Format == "SRT" && srt.Cues.Count == 2, "SRT 解析出 2 条并跳过坏块");
    Expect(srt.Cues[0].StartMs == 1_000 && srt.Cues[0].EndMs == 4_500, "SRT 逗号毫秒换算正确");
    Expect(srt.Cues[0].Text == "Hello world", "SRT 标签已剥离");
    Expect(srt.Cues[1].Text.Contains('\n'), "SRT 多行文本保留换行");

    // VTT:小数毫秒与 cue 设置尾巴不干扰。
    var vtt = SubtitleParser.Parse(
        """
        WEBVTT

        00:01.000 --> 00:03.000 position:50%
        Web cue
        """, "demo.vtt");
    Expect(vtt.Format == "WEBVTT" && vtt.Cues.Count == 1, "VTT 解析 1 条");
    Expect(vtt.Cues[0].StartMs == 1_000, "VTT 分钟:秒.毫秒换算正确");

    // ASS:Format 行定字段序、覆盖标签剥离、\N 折行、文本含逗号。
    var ass = SubtitleParser.Parse(
        """
        [Script Info]
        Title: demo

        [Events]
        Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
        Dialogue: 0,0:00:01.00,0:00:03.50,Default,,0,0,0,,{\pos(1,2)}你好,世界
        Dialogue: 0,0:00:04.00,0:00:06.00,Default,,0,0,0,,第一行\N第二行
        """, "demo.ass");
    Expect(ass.Format == "ASS" && ass.Cues.Count == 2, "ASS 解析 2 条 Dialogue");
    Expect(ass.Cues[0].StartMs == 1_000 && ass.Cues[0].EndMs == 3_500, "ASS 百分秒时间换算正确");
    Expect(ass.Cues[0].Text == "你好,世界", "ASS 覆盖标签剥离且文本逗号保留");
    Expect(ass.Cues[1].Text.Contains('\n'), "ASS \\N 折成换行");

    // 外挂发现:同名优先、语言尾巴在后。
    var sidecarDir = Path.Combine(Path.GetTempPath(), "cvideo-subs-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(sidecarDir);
    var mediaFile = Path.Combine(sidecarDir, "Movie.mp4");
    File.WriteAllBytes(mediaFile, []);
    File.WriteAllBytes(Path.Combine(sidecarDir, "Movie.ass"), "empty"u8);
    File.WriteAllBytes(Path.Combine(sidecarDir, "Movie.chs.srt"), "empty"u8);
    File.WriteAllBytes(Path.Combine(sidecarDir, "Unrelated.srt"), "empty"u8);
    var sidecars = SubtitleLoader.FindSidecarFiles(mediaFile);
    Expect(sidecars.Count == 2, "只发现 Movie 的 2 个外挂字幕");
    Expect(sidecars[0].EndsWith("Movie.ass", StringComparison.OrdinalIgnoreCase),
        "同名 ass 排在语言尾巴 srt 之前");

    // GB18030 兜底:非 UTF-8 中文字幕可读。
    File.WriteAllBytes(Path.Combine(sidecarDir, "Movie.srt"),
        Encoding.GetEncoding("GB18030").GetBytes("1\n00:00:01,000 --> 00:00:02,000\n中文测试\n"));
    var gbkTrack = SubtitleLoader.LoadFile(Path.Combine(sidecarDir, "Movie.srt"));
    Expect(gbkTrack is not null && gbkTrack.Cues[0].Text == "中文测试", "GB18030 字幕正确解码");

    try
    {
        Directory.Delete(sidecarDir, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunIptvChecks()
{
    var playlist = """
        #EXTM3U url-tvg="https://epg.example.com/xml" catchup-source="?playseek=${begin}-${end}" catchup-days="4"
        #EXTINF:-1 tvg-id="CCTV1.cn" tvg-name="CCTV-1" tvg-logo="https://logo/cctv1.png" group-title="央视" http-user-agent="IPTV/1.0",CCTV-1 综合 (1080p)
        https://live.example.com/cctv1.m3u8
        #EXTINF:-1 tvg-id="CCTV1.cn@HD" group-title="央视",CCTV-1 综合
        http://mirror.example.com/cctv1.ts
        #EXTINF:-1 tvg-id="CCTV1.cn" group-title="央视",CCTV-1 [Geo-blocked]
        #EXTGRP:地方
        #EXTVLCOPT:http-referrer=https://tv.example.com
        http://gz.example.com/cctv1.m3u8
        #EXTINF:-1,本地频道 (无属性)
        ftp://not-playable.local/stream
        """;

    var entries = M3UPlaylist.Parse(playlist);
    Expect(entries.Count == 4, "解析出 4 个频道(ftp 条目也解析,择线时再过滤)");
    var first = entries[0];
    Expect(first.Name == "CCTV-1 综合" && first.RawName.EndsWith("(1080p)"), "展示名清洗掉画质后缀但保留原文");
    Expect(first.TvgId == "CCTV1.cn" && first.LogoUrl == "https://logo/cctv1.png" && first.GroupTitle == "央视",
        "EXTINF 属性提取完整");
    Expect(first.Headers.TryGetValue("User-Agent", out var ua) && ua == "IPTV/1.0", "EXTINF 里的 UA 进请求头");
    Expect(first.IsHls, "m3u8 识别为 HLS");
    Expect(first.CatchUpDays == 4 && first.CatchUpSource == "?playseek=${begin}-${end}",
        "头部 catchup 默认值落到条目");

    var second = entries[1];
    Expect(second.TvgId == "CCTV1.cn@HD", "tvg-id 原样保留(择线时才去掉画质后缀)");

    var third = entries[2];
    Expect(third.GroupTitle == "地方", "EXTGRP 覆盖 EXTINF 分组");
    Expect(third.Headers.TryGetValue("Referer", out var referer) && referer == "https://tv.example.com",
        "EXTVLCOPT 的 referrer 进请求头");
    Expect(third.Name == "CCTV-1", "Geo-blocked 标记从展示名清洗掉");

    // 择线:ftp 不可播被滤掉;1080p+https+HLS 为主线路,两条备用按分排序。
    var best = M3UPlaylist.BestChannels(entries);
    Expect(best.Count == 1, "同频道(tvg-id 去画质后缀)归并为一档");
    Expect(best[0].Quality == 1080 && best[0].QualityLabel == "1080p", "主线路画质评分 1080");
    Expect(best[0].LineCount == 3 && best[0].AlternateEntries.Count == 2, "两条备用线路随主线路");
    Expect(best[0].AlternateEntries[0].Url == "http://gz.example.com/cctv1.m3u8",
        "备选按分数排序:带 HLS 的镜像在前");

    // 清洗与画质工具函数。
    Expect(M3UPlaylist.CleanName("新闻 (4K) [Not 24/7]") == "新闻", "4K 后缀与状态标记一并清洗");
}

void RunEpgChecks()
{
    var xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <tv>
          <channel id="CCTV1.cn">
            <display-name lang="zh">CCTV-1 综合</display-name>
            <display-name>CCTV1</display-name>
            <display-name lang="zh">CCTV-1 综合</display-name>
          </channel>
          <channel id="gz.nanlong">
            <display-name>广东南方</display-name>
          </channel>
          <programme start="20261125120000 +0800" stop="20261125130000 +0800" channel="CCTV1.cn">
            <title lang="zh">新闻联播</title>
            <sub-title lang="zh">晚间报道</sub-title>
            <desc lang="zh">多行简介
            第二行内容。</desc>
          </programme>
          <programme start="20261125130000 +0800" stop="20261125120000 +0800" channel="CCTV1.cn">
            <title>倒挂节目应被丢弃</title>
          </programme>
          <programme start="20261125130000 +0800" stop="20261125123000 +0800" channel="gz.nanlong">
            <desc>只有简介没有标题,也丢弃</desc>
          </programme>
          <programme start="20261125130000 +0800" stop="20261125140000 +0800" channel="CCTV1.cn">
            <title>天气预报</title>
          </programme>
        </tv>
        """;

    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    var (channels, programs) = XmltvParser.Parse(stream);
    Expect(channels.Count == 2, "解析出 2 个频道");
    var cctv = channels.Single(c => c.Id == "CCTV1.cn");
    Expect(cctv.Names.Count == 2 && cctv.Names[0] == "CCTV-1 综合", "display-name 去重收集");

    Expect(programs.Count == 2, "倒挂与无标题节目被丢弃");
    var news = programs[0];
    Expect(news.Id == "CCTV1.cn#1795579200", "节目 id 为频道#起始秒");
    Expect(news.Title == "新闻联播" && news.Subtitle == "晚间报道", "标题与副标题提取");
    Expect(news.Overview!.Contains('\n') && news.Overview.Contains("第二行内容"), "多行简介保留换行");
    Expect(news.EndMs - news.StartMs == 3_600_000, "+0800 时区换算为一小时时长");

    var weather = programs[1];
    Expect(weather.ChannelId == "CCTV1.cn" && weather.Title == "天气预报", "后续节目继续正确解析");

    // 日期工具:无时区按本地、ISO8601 兜底。
    Expect(XmltvParser.ParseXmltvDate("20261125120000 +0800") is not null, "标准带时区可解析");
    Expect(XmltvParser.ParseXmltvDate("2026-11-25T12:00:00Z") is not null, "ISO8601 兜底可解析");
    Expect(XmltvParser.ParseXmltvDate("") is null && XmltvParser.ParseXmltvDate(null) is null,
        "空值返回 null");
}

void RunTVChecks()
{
    // 电视库:导入 → 频道存取 → EPG 挂接 → 现在/接下来 → 级联删除。
    var work = Path.Combine(Path.GetTempPath(), "cvideo-tv-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    var db = new CVideo.Infrastructure.TV.TVDatabase(Path.Combine(work, "Television.db"));

    var m3u = """
        #EXTM3U url-tvg="https://epg.example.com/xml"
        #EXTINF:-1 tvg-id="CCTV1.cn" tvg-logo="https://logo/cctv1.png" group-title="央视" http-user-agent="CV/1.0",CCTV-1 综合 (1080p)
        https://live.example.com/cctv1.m3u8
        """;
    var playlistId = db.ImportPlaylist("测试列表", "local.m3u", m3u);

    var playlists = db.GetPlaylists();
    Expect(playlists.Count == 1 && playlists[0].EpgUrl == "https://epg.example.com/xml",
        "播放列表入库并记录 EPG 地址");
    var channels = db.GetChannels(playlistId);
    Expect(channels.Count == 1, "择线后落库 1 个频道");
    Expect(channels[0].Name == "CCTV-1 综合" && channels[0].Headers.ContainsKey("User-Agent") && channels[0].IsHls,
        "频道字段与请求头完整");

    var xml = """
        <tv>
          <channel id="CCTV1.cn"><display-name>CCTV-1 综合</display-name></channel>
          <programme start="20261125120000 +0800" stop="20261125130000 +0800" channel="CCTV1.cn">
            <title>新闻联播</title>
          </programme>
          <programme start="20261125130000 +0800" stop="20261125140000 +0800" channel="CCTV1.cn">
            <title>天气预报</title>
          </programme>
        </tv>
        """;
    var matched = db.ImportEpg(new MemoryStream(Encoding.UTF8.GetBytes(xml)), channels);
    Expect(matched == 1, "tvg-id 命中挂上节目");

    // 取 12:30(+0800 → UTC 04:30)作为「现在」:现在=新闻联播,接下来=天气预报。
    var nowMs = XmltvParser.ParseXmltvDate("20261125123000 +0800")!.Value;
    var around = db.GetAround(channels[0].Id, nowMs);
    Expect(around.Count == 2 && around[0].Title == "新闻联播" && around[1].Title == "天气预报",
        "现在/接下来查询正确");

    // 收藏、最近观看与一屏节目单。
    var first = db.GetChannels(playlistId)[0];
    db.SetFavorite(first.Id, true);
    Expect(db.GetChannels(playlistId)[0].Favorite, "收藏开关落库");
    db.SetFavorite(first.Id, false);
    Expect(!db.GetChannels(playlistId)[0].Favorite, "取消收藏生效");

    db.TouchRecent(first.Id);
    var recent = db.GetRecent(playlistId);
    Expect(recent.Count == 1 && recent[0].Id == first.Id, "最近观看记录");
    for (var i = 0; i < 45; i++)
    {
        db.TouchRecent(first.Id);
    }

    Expect(db.GetRecent(playlistId).Count <= 40, "最近观看去重且不超 40 条");

    var nowMap = db.GetNowPrograms(playlistId, nowMs);
    Expect(nowMap.Count == 1 && nowMap[first.Id].Title == "新闻联播", "一屏节目单按频道归位");
    var laterMap = db.GetNowPrograms(playlistId,
        XmltvParser.ParseXmltvDate("20261125150000 +0800")!.Value);
    Expect(laterMap.Count == 0, "档期外一屏节目单为空");

    // M34:时间轴窗口 + 地区分类。
    var timeline = db.GetTimeline(first.Id, nowMs);
    Expect(timeline.Count == 2 && timeline[0].Title == "新闻联播" && timeline[1].Title == "天气预报",
        "时间轴取覆盖窗口的全部节目");
    Expect(db.GetTimeline("no-such-channel", nowMs).Count == 0, "无节目频道时间轴为空");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("CCTV-1 综合", null) == "中国大陆",
        "央视归中国大陆");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("TVB 資訊台", null) == "香港", "TVB 归香港");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("广东体育", null) == "中国大陆", "省级归中国大陆");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("凤凰中文", null) == "香港", "凤凰归香港");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("NHK World", null) == "日本", "NHK 归日本");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("Sky Sports", null) == "英国", "Sky 归英国");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify("некий канал", null) is null,
        "未命中关键词落其他");
    Expect(CVideo.Content.Iptv.RegionClassifier.Classify(null, "凤凰资讯") == "香港", "无分组时按频道名兜底");

    db.DeletePlaylist(playlistId);
    Expect(db.GetPlaylists().Count == 0 && db.GetChannels(playlistId).Count == 0,
        "删除列表级联清掉频道与节目");

    // 旧库升级:无 favorite 列的 channels 表打开时自动补列。
    var oldTvPath = Path.Combine(work, "Old.db");
    using (var old = new SqliteConnection($"Data Source={oldTvPath}"))
    {
        old.Open();
        using var create = old.CreateCommand();
        create.CommandText =
            """
            CREATE TABLE IF NOT EXISTS playlists (
                id            TEXT PRIMARY KEY NOT NULL,
                name          TEXT NOT NULL,
                source        TEXT NOT NULL,
                epg_url       TEXT NOT NULL,
                channel_count INTEGER NOT NULL,
                added_at      INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS channels (
                id             TEXT PRIMARY KEY NOT NULL,
                playlist_id    TEXT NOT NULL,
                name           TEXT NOT NULL,
                tvg_id         TEXT,
                logo_url       TEXT,
                group_title    TEXT,
                url            TEXT NOT NULL,
                headers_json   TEXT NOT NULL,
                is_hls         INTEGER NOT NULL,
                catchup_source TEXT,
                catchup_days   INTEGER,
                sort           INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS programs (
                channel_id TEXT NOT NULL,
                title      TEXT NOT NULL,
                subtitle   TEXT,
                overview   TEXT,
                start_ms   INTEGER NOT NULL,
                end_ms     INTEGER NOT NULL,
                PRIMARY KEY (channel_id, start_ms)
            );
            INSERT INTO playlists (id, name, source, epg_url, channel_count, added_at)
            VALUES ('p1', '旧列表', 'old.m3u', '', '1', '0');
            INSERT INTO channels (id, playlist_id, name, url, headers_json, is_hls, sort)
            VALUES ('c1', 'p1', '旧频道', 'https://x/y.m3u8', '{}', '1', '1');
            """;
        create.ExecuteNonQuery();
    }

    var upgraded = new CVideo.Infrastructure.TV.TVDatabase(oldTvPath);
    var oldChannels = upgraded.GetChannels("p1");
    Expect(oldChannels.Count == 1 && !oldChannels[0].Favorite, "旧电视库自动补列升级,旧行不丢");
    upgraded.SetFavorite("c1", true);
    Expect(upgraded.GetChannels("p1")[0].Favorite, "升级后的旧行可收藏");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunTmdbChecks()
{
    // 解析层:采样搜索与详情 JSON,不联网。
    const string searchJson = """
    {
      "results": [
        {
          "id": 27205,
          "title": "盗梦空间",
          "original_title": "Inception",
          "overview": "A thief who steals corporate secrets...",
          "poster_path": "/9gk7adHYeDvHkCfiPzby9zsoawW.jpg",
          "release_date": "2010-07-16",
          "vote_average": 8.4
        },
        { "id": 999 }
      ]
    }
    """;
    var search = TmdbClient.ParseSearch(searchJson);
    Expect(search.Count == 2, "搜索解析 2 条(缺字段的也容忍)");
    Expect(search[0].Id == 27205 && search[0].Title == "盗梦空间" && search[0].OriginalTitle == "Inception",
        "搜索标题与原名");
    Expect(search[0].PosterUrl.EndsWith("/9gk7adHYeDvHkCfiPzby9zsoawW.jpg") && search[0].PosterUrl.StartsWith("https://image.tmdb.org/t/p/w342"),
        "海报地址拼装为 w342");
    Expect(search[1].Title.Length == 0 && search[1].PosterUrl.Length == 0, "缺字段条目安全降级");

    const string detailJson = """
    {
      "id": 27205,
      "title": "盗梦空间",
      "overview": "科布是一名熟练的窃贼……",
      "backdrop_path": "/s3TBrRGB1iav7gFOCNx3H31MoES.jpg",
      "vote_average": 8.4,
      "genres": [ { "id": 28, "name": "动作" }, { "id": 878, "name": "科幻" } ],
      "runtime": 148,
      "credits": {
        "crew": [
          { "name": "诺兰", "job": "Director" },
          { "name": "摄影", "job": "Director of Photography" }
        ]
      },
      "videos": {
        "results": [
          { "site": "YouTube", "type": "Clip", "key": "clip123" },
          { "site": "YouTube", "type": "Trailer", "key": "trailerXYZ" }
        ]
      }
    }
    """;
    var detail = TmdbClient.ParseDetail(detailJson);
    Expect(detail.Id == 27205 && detail.RuntimeMinutes == 148, "详情基础字段");
    Expect(detail.Genres.Count == 2 && detail.Genres[1] == "科幻", "类型提取");
    Expect(detail.Directors.Count == 1 && detail.Directors[0] == "诺兰", "导演按 job 过滤");
    Expect(detail.TrailerUrl == "https://youtu.be/trailerXYZ", "优先取正式预告片");
    Expect(detail.BackdropUrl.StartsWith("https://image.tmdb.org/t/p/w1280"), "背景图用 w1280");
    Expect(detail.Cast.Count == 0, "无演员时安全为空");

    const string castJson = """
    {
      "id": 1,
      "title": "普通电影",
      "credits": {
        "crew": [],
        "cast": [
          { "name": "演员甲", "character": "主角" },
          { "name": "演员乙", "character": "配角" },
          { "name": "演员丙" }
        ]
      }
    }
    """;
    var castDetail = TmdbClient.ParseDetail(castJson);
    Expect(castDetail.Cast.Count == 3 && castDetail.Cast[0].Name == "演员甲"
        && castDetail.Cast[0].Character == "主角", "演员表提取");
    Expect(castDetail.Cast[2].Character is null, "缺角色字段安全为空");

    const string searchTvJson = """
    {
      "results": [
        {
          "id": 94605,
          "name": "诡秘之主",
          "original_name": "Lord of the Mysteries",
          "poster_path": "/abc.jpg",
          "first_air_date": "2025-06-02",
          "vote_average": 8.7
        }
      ]
    }
    """;
    var searchTv = TmdbClient.ParseSearch(searchTvJson, tv: true);
    Expect(searchTv.Count == 1 && searchTv[0].Title == "诡秘之主"
        && searchTv[0].OriginalTitle == "Lord of the Mysteries"
        && searchTv[0].ReleaseDate == "2025-06-02",
        "剧集搜索按 name/first_air_date 解析");

    const string tvDetailJson = """
    {
      "id": 94605,
      "name": "诡秘之主",
      "original_name": "Lord of the Mysteries",
      "overview": "蒸汽与机械的浪潮……",
      "backdrop_path": "/bg.jpg",
      "first_air_date": "2025-06-02",
      "vote_average": 8.7,
      "number_of_seasons": 2,
      "genres": [ { "id": 10765, "name": "科幻" }, { "id": 16, "name": "动画" } ],
      "credits": {
        "cast": [ { "name": "克莱恩", "character": "愚者" } ]
      },
      "videos": {
        "results": [ { "site": "YouTube", "type": "Trailer", "key": "tvTrailer1" } ]
      }
    }
    """;
    var tvDetail = TmdbClient.ParseTvDetail(tvDetailJson);
    Expect(tvDetail.Id == 94605 && tvDetail.Title == "诡秘之主" && tvDetail.SeasonCount == 2,
        "剧集详情基础字段");
    Expect(tvDetail.Genres.Count == 2 && tvDetail.Cast[0].Name == "克莱恩",
        "剧集类型与演员提取");
    Expect(tvDetail.TrailerUrl == "https://youtu.be/tvTrailer1", "剧集预告片提取");

    // 真实链路:设置了 TMDB_API_KEY 才联网验证。
    var apiKey = Environment.GetEnvironmentVariable("TMDB_API_KEY");
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        Console.WriteLine("  (未设置 TMDB_API_KEY,跳过真实刮削链路)");
        return;
    }

    var client = new TmdbClient(apiKey);
    var results = client.SearchMovieAsync("Inception", 2010).GetAwaiter().GetResult();
    Expect(results.Count > 0 && results.Any(r => r.Id == 27205), "真实搜索命中盗梦空间");
}

void RunCinemaChecks()
{
    // 文件名解析:中文+年份+发布标签、纯英文名、无信息名。
    var p1 = MovieNameParser.Parse("肖申克的救赎.1994.BluRay.1080p.x264-CHS.mkv");
    Expect(p1.Title == "肖申克的救赎" && p1.Year == 1994 && !p1.IsSeries, "中文名+年份+标签解析");
    var p2 = MovieNameParser.Parse("Inception (2010) 1080p WEB-DL H265.mp4");
    Expect(p2.Title == "Inception" && p2.Year == 2010, "括号年份与 Web-DL 标签解析");
    var p3 = MovieNameParser.Parse(" home movie.mp4 ");
    Expect(p3.Title == "home movie" && p3.Year is null, "无标签文件名原样保留");

    // 剧集标记:S01E02 / s2e10 / 纯集号 / 中文第几集第几季。
    var s1 = MovieNameParser.Parse("庆余年.S02E05.2024.2160p.WEB-DL.mp4");
    Expect(s1.Title == "庆余年" && s1.Year == 2024 && s1.Season == 2 && s1.Episode == 5 && s1.IsSeries,
        "SxxExx 剧集解析");
    var s2 = MovieNameParser.Parse("Friends.s1e2.The.One.Where.mkv");
    Expect(s2.Title == "Friends" && s2.Season == 1 && s2.Episode == 2, "小写 s1e2 解析");
    var s3 = MovieNameParser.Parse("某综艺.EP03.2025.mp4");
    Expect(s3.Title == "某综艺" && s3.Season is null && s3.Episode == 3, "EP 集号解析");
    var s4 = MovieNameParser.Parse("故宫 第03集 1080p.mkv");
    Expect(s4.Title == "故宫" && s4.Episode == 3, "中文「第N集」解析");
    var s5 = MovieNameParser.Parse("琅琊榜 第2季 第10集.mkv");
    Expect(s5.Title == "琅琊榜" && s5.Season == 2 && s5.Episode == 10, "中文季+集解析");

    // 影院库:扫描入库(含剧集)→ 剧集归组 → 匹配写回 → 收藏。
    var work = Path.Combine(Path.GetTempPath(), "cvideo-cinema-" + Guid.NewGuid().ToString("N"));
    var movies = Path.Combine(work, "movies");
    Directory.CreateDirectory(Path.Combine(movies, "sub"));
    File.WriteAllBytes(Path.Combine(movies, "肖申克的救赎.1994.mkv"), "v"u8);
    File.WriteAllBytes(Path.Combine(movies, "sub", "Inception.2010.1080p.BluRay.mkv"), "v"u8);
    File.WriteAllBytes(Path.Combine(movies, "诡秘之主.S01E01.2025.mkv"), "v"u8);
    File.WriteAllBytes(Path.Combine(movies, "诡秘之主.S01E02.2025.mkv"), "v"u8);
    File.WriteAllBytes(Path.Combine(movies, "诡秘之主.S01E03.2025.mkv"), "v"u8);
    File.WriteAllBytes(Path.Combine(movies, "notes.txt"), "忽略"u8);

    var db = new CVideo.Infrastructure.Cinema.CinemaDatabase(Path.Combine(work, "Cinema.db"));
    var inserted = db.ImportFolder(movies);
    Expect(inserted == 5, "递归扫描入库 5 个视频(文本文件忽略)");

    var all0 = db.GetAll();
    Expect(all0.Count == 5, "全表 5 行(剧集按分集存)");
    var series = all0.Where(m => m.IsSeries).ToList();
    Expect(series.Count == 3 && series.All(m => m.SeriesTitle == "诡秘之主"),
        "剧集行归到同一 series_title");

    var unmatched = db.GetUnmatched();
    Expect(unmatched.Count == 3, "剧集按系列去重后待刮削 3 项(电影 2 + 剧集 1)");
    Expect(unmatched.Count(m => m.IsSeries) == 1, "剧集待刮削只出现一次");

    var movieDetail = new TmdbMovieDetail(27205, "Inception", "Inception", "A thief...",
        "https://image.tmdb.org/t/p/w500/x.jpg", string.Empty, "2010-07-16", 8.4,
        ["科幻"], 148, ["诺兰"], [new TmdbCastMember("演员甲", "主角")], "https://youtu.be/x");
    var inception = unmatched.Single(m => m.Title == "Inception");
    db.SaveMatch(inception.FilePath, movieDetail, 27205);

    var tvDetail = new TmdbTvDetail(94605, "诡秘之主", "Lord of the Mysteries", "蒸汽与机械……",
        "https://image.tmdb.org/t/p/w500/tv.jpg", "https://image.tmdb.org/t/p/w1280/bg.jpg",
        "2025-06-02", 8.7, ["科幻", "动画"], 2,
        [new TmdbCastMember("克莱恩", "愚者")], "https://youtu.be/tv");
    var updated = db.SaveTvMatch("诡秘之主", tvDetail, 94605);
    Expect(updated == 3, "剧集匹配写回全部 3 个分集");

    var all = db.GetAll();
    var matched = all.Single(m => m.TmdbId == 27205);
    Expect(matched.Title == "Inception" && matched.RuntimeMinutes == 148
        && matched.PosterPath is not null && matched.Year == 2010 && matched.Cast.Count == 1,
        "电影刮削信息写回且本地年份保留");
    var episodes = all.Where(m => m.TmdbId == 94605).ToList();
    Expect(episodes.Count == 3 && episodes.All(e => e.PosterPath == tvDetail.PosterUrl)
        && episodes.All(e => e.Genres == "科幻/动画") && episodes.All(e => e.Cast.Count == 1),
        "剧集海报/类型/演员冗余到每个分集");

    db.SetFavorite(episodes[0].FilePath, true);
    Expect(db.GetAll().Single(m => m.FilePath == episodes[0].FilePath).Favorite,
        "收藏开关落库");

    // M31:想看 / 个人星级 往返 + 批量读。
    db.SetWant(episodes[0].FilePath, true);
    db.SetMyRating(episodes[1].FilePath, 4);
    var wantStates = db.GetWantStates(episodes.Select(e => e.FilePath).ToList());
    var ratingStates = db.GetMyRatingStates(episodes.Select(e => e.FilePath).ToList());
    Expect(wantStates[episodes[0].FilePath] && !wantStates[episodes[1].FilePath],
        "想看开关按文件键落库");
    Expect(ratingStates[episodes[1].FilePath] == 4 && ratingStates[episodes[2].FilePath] == 0,
        "个人星级 0-5 落库,未评为 0");
    db.SetMyRating(episodes[1].FilePath, 0);
    Expect(db.GetMyRatingStates([episodes[1].FilePath])[episodes[1].FilePath] == 0,
        "星级清零");
    db.SetWant(episodes[0].FilePath, false);
    Expect(!db.GetWantStates([episodes[0].FilePath])[episodes[0].FilePath],
        "取消想看");

    // 旧库升级:按旧表结构建库再打开,新列自动补齐。
    var oldDbPath = Path.Combine(work, "Old.db");
    using (var old = new SqliteConnection($"Data Source={oldDbPath}"))
    {
        old.Open();
        using var create = old.CreateCommand();
        create.CommandText =
            """
            CREATE TABLE IF NOT EXISTS movies (
                file_path   TEXT PRIMARY KEY NOT NULL,
                title       TEXT NOT NULL,
                year        INTEGER,
                file_size   INTEGER NOT NULL,
                tmdb_id     INTEGER,
                poster_path TEXT,
                overview    TEXT,
                rating      REAL,
                runtime     INTEGER
            );
            INSERT INTO movies (file_path, title, year, file_size)
            VALUES ('/x/老片.mkv', '老片', '1999', '10');
            """;
        create.ExecuteNonQuery();
    }

    var upgraded = new CVideo.Infrastructure.Cinema.CinemaDatabase(oldDbPath);
    var migrated = upgraded.GetAll();
    Expect(migrated.Count == 1 && migrated[0].Kind == "movie" && !migrated[0].Favorite,
        "旧库自动补列升级,旧行不丢");
    Expect(upgraded.GetUnmatched().Count == 1, "升级后的旧行仍可刮削");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunResourceChecks()
{
    // CMS 解析:分类、分页、详情与多线路播放地址(真实站点形态:id 是 JSON 数字)。
    const string classJson = """
    { "class": [
        { "type_id": 1, "type_name": "电视剧" },
        { "type_id": 2, "type_name": "电影" },
        { "type_id": 6, "type_name": "" }
    ] }
    """;
    using (var document = JsonDocument.Parse(classJson))
    {
        var categories = MacCMSCatalogProvider.ParseCategories(document.RootElement);
        // 数字 type_id 都认;空名字分类跳过,不进导航。
        Expect(categories.Count == 2 && categories[0].Id == "1" && categories[0].Name == "电视剧",
            "CMS 分类解析(数字 type_id,空名跳过)");
    }

    const string pageJson = """
    {
      "page": "2", "pagecount": 15, "total": 300,
      "list": [
        { "vod_id": 9, "vod_name": "漫长的季节", "vod_pic": "/pic/1.jpg",
          "vod_remarks": "全12集", "type_id": 1, "type_name": "电视剧", "vod_year": "2023" },
        { "vod_id": 12, "vod_name": "隐秘的角落" }
      ]
    }
    """;
    var cmsSource = new WCSource("maccms", "测试站", "https://cms.example", "ua", "https://cms.example/");
    WCPage page;
    using (var document = JsonDocument.Parse(pageJson))
    {
        page = MacCMSCatalogProvider.ParsePage(document.RootElement, 2, cmsSource);
    }

    Expect(page.Page == 2 && page.TotalPages == 15 && page.TotalCount == 300 && page.Items.Count == 2,
        "CMS 分页字段解析(混合形态:page 字符串/pagecount 数字)");
    Expect(page.Items[0].Title == "漫长的季节" && page.Items[0].Remark == "全12集"
        && page.Items[0].Year == "2023", "条目摘要字段解析");
    Expect(page.Items[1].Remark.Length == 0 && page.Items[1].Year is null, "缺字段条目安全降级");

    const string detailJson = """
    {
      "list": [
        {
          "vod_id": 9, "vod_name": "漫长的季节", "vod_score": "9.0",
          "vod_area": "中国大陆", "vod_director": "辛爽", "vod_actor": "范伟,秦昊",
          "vod_content": "出租车司机王响……", "vod_year": "2023", "type_name": "电视剧",
          "vod_play_from": "qiyi$$$youku",
          "vod_play_url": "第1集$https://v/1.m3u8#第2集$https://v/2.m3u8$$$第1集$https://y/1.mp4"
        }
      ]
    }
    """;
    WCDetail detail;
    using (var document = JsonDocument.Parse(detailJson))
    {
        detail = MacCMSCatalogProvider.ParseDetail(document.RootElement.GetProperty("list")[0], cmsSource)!;
    }

    Expect(detail.Item.Title == "漫长的季节" && detail.Meta!.Rating == 9.0
        && detail.Meta.Director == "辛爽", "详情字段解析(字符串评分)");
    Expect(detail.AllLines.Count == 2 && detail.AllLines[0].Name == "qiyi"
        && detail.AllLines[1].Name == "youku", "线路按 vod_play_from 命名");
    Expect(detail.AllLines[0].Episodes.Count == 2
        && detail.AllLines[0].Episodes[1].PageUrl == "https://v/2.m3u8", "分集标题与链接解析");
    Expect(detail.Episodes.Count == 2, "首选线路 = m3u8 直链最多的那条");

    // 站点源与稍后看:去重、时间倒序、上限裁剪。
    var work = Path.Combine(Path.GetTempPath(), "cvideo-res-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    var db = new CVideo.Infrastructure.Resources.ResourceDatabase(Path.Combine(work, "Resources.db"));
    var sourceId = db.AddSource("测试站", "https://example.com/api.php/provide/vod/");
    db.AddSource("另一个站", "https://other.example.com/vod/");
    Expect(db.GetSources().Count == 2, "站点源入库");

    db.AddBookmark(sourceId, "测试站", 9, "漫长的季节", "/pic/1.jpg", "全12集");
    db.AddBookmark(sourceId, "测试站", 9, "漫长的季节", "/pic/1.jpg", "全12集");
    db.AddBookmark(sourceId, "测试站", 12, "隐秘的角落", null, "12集");
    Expect(db.GetBookmarks().Count == 2, "同站点同条目去重");
    Expect(db.IsBookmarked(sourceId, 9) && !db.IsBookmarked(sourceId, 99), "稍后看命中查询");

    for (var i = 100; i < 320; i++)
    {
        db.AddBookmark(sourceId, "测试站", i, $"条目{i}", null, null);
    }

    Expect(db.GetBookmarks(500).Count <= 200, "稍后看保留上限 200 条");

    db.DeleteSource(sourceId);
    Expect(db.GetSources().Count == 1, "删除站点源");

    // M33:演员关注往返。
    db.SetFollow("杨洋", true);
    db.SetFollow("金晨", true);
    db.SetFollow("杨洋", true);
    var follows = db.GetFollows();
    Expect(follows.Count == 2 && follows.Any(f => f.Name == "杨洋"), "演员关注去重落库");
    Expect(db.IsFollowed("金晨") && !db.IsFollowed("没有人"), "关注判定");
    db.SetFollow("杨洋", false);
    Expect(db.GetFollows().Count == 1 && db.GetFollows()[0].Name == "金晨", "取关生效");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

async Task RunNetworkCinemaChecks()
{
    // 归一化与集数解析(跨源归并 key 的纯逻辑)。
    Expect(Normalize("凡人修仙传 4K") == Normalize("凡人修仙传"), "画质词不参与归并");
    Expect(Normalize("斗罗大陆（2024）") == Normalize("斗罗大陆2024"), "标点剔除后可比");
    Expect(Normalize("庆余年 第二季 HD") == Normalize("庆余年第二季"), "大小写与空格无关");
    Expect(CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase.ParseEpisodeCount("更新至第12集") == 12,
        "remarks 提取集数");
    Expect(CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase.ParseEpisodeCount("HD") == 1,
        "无数字按 1 集");

    var work = Path.Combine(Path.GetTempPath(), "cvideo-nc-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    var db = new CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase(Path.Combine(work, "NC.db"));
    db.Initialize();

    var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    // 同源同片不同 vodId:引用替换不重复;跨源同名:归并成一行两个源。
    var (i1, m1) = db.UpsertSummaries("s1", "站点A", "电视剧",
        [(101, "凡人修仙传", "http://p/1.jpg", "更新至第12集", 2024)], now);
    var (i2, m2) = db.UpsertSummaries("s1", "站点A", "电视剧",
        [(205, "凡人修仙传 4K", "http://p/1.jpg", "更新至第20集", 2024)], now + 1);
    var (i3, m3) = db.UpsertSummaries("s2", "站点B", "电视剧",
        [(77, "凡人修仙传", null, "全30集", 2024)], now + 2);
    Expect(i1 == 1 && m1 == 0, "首条摘要新增");
    Expect(i2 == 0 && m2 == 1, "同源换 vodId 归并更新");
    Expect(i3 == 0 && m3 == 1, "跨源同名归并");
    var item = db.GetItem("凡人修仙传|2024");
    Expect(item is not null && item.Sources.Count == 2 && item.MaxEpisodes == 30,
        "两个源引用合并,集数取最大");
    Expect(item!.SourceNames.Contains("站点A") && item.SourceNames.Contains("站点B"),
        "来源名展开");

    // 详情与播放缓存写回。
    db.UpsertDetail(item.Slug, "韩立求仙问药。", 8.6, "奇幻/修仙", "杨洋,金晨", null, "中国大陆",
        """{"s2":[{"sid":"s2","sname":"站点B","gi":0,"gn":"线路1","eps":[{"t":"第01集","u":"http://v/1","g":0,"i":0}]}]}""",
        now + 3);
    var fresh = db.GetItem(item.Slug);
    Expect(fresh!.Overview == "韩立求仙问药。" && fresh.Rating == 8.6 && fresh.Actors == "杨洋,金晨",
        "详情字段写回");

    // 关注往返。
    db.SetFollow(item.TitleNorm, item.Title, true);
    Expect(db.IsFollowed(item.TitleNorm), "关注落库");
    Expect(db.GetFollows().Single(f => f.TitleNorm == item.TitleNorm).Title == "凡人修仙传",
        "关注列表带标题");
    db.SetFollow(item.TitleNorm, item.Title, false);
    Expect(!db.IsFollowed(item.TitleNorm), "取关");

    // 删源:双源条目瘦身,单源条目整体删除。
    db.UpsertSummaries("s3", "站点C", "电影",
        [(9, "独行月球", null, null, 2022)], now + 4);
    db.DeleteBySource("s2");
    var afterDelete = db.GetItem("凡人修仙传|2024");
    Expect(afterDelete is not null && afterDelete.Sources.Count == 1
        && afterDelete.Sources[0].SourceId == "s1", "删源后条目瘦身保留另一源");
    Expect(db.GetItem("独行月球|2022") is not null, "无关源的条目不受影响");
    db.DeleteBySource("s3");
    Expect(db.GetItem("独行月球|2022") is null, "单源条目随源删除");

    // 更新日历窗口。
    Expect(db.GetRecent(1, now + 10).Any(x => x.Slug == "凡人修仙传|2024"), "近 1 天窗口命中");
    Expect(!db.GetRecent(1, now + 10 + 3L * 24 * 3600 * 1000).Any(), "窗口外不命中");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

static string Normalize(string title) =>
    CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase.NormalizeTitle(title);

void RunQueryChecks()
{
    // 排序/筛选/关键词:纯数据库,不落真实文件。
    var work = Path.Combine(Path.GetTempPath(), "cvideo-query-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);

    // 先在工作目录造一个「旧版」Metadata.db(无 favorite/keywords 列)验证升列迁移。
    using (var legacy = new Microsoft.Data.Sqlite.SqliteConnection(
        $"Data Source={Path.Combine(work, "Metadata.db")}"))
    {
        legacy.Open();
        using var command = legacy.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE assets (
                id TEXT PRIMARY KEY NOT NULL, filename TEXT NOT NULL,
                captured_at REAL NOT NULL, added_at REAL NOT NULL,
                pixel_width INTEGER NOT NULL, pixel_height INTEGER NOT NULL,
                file_size INTEGER NOT NULL, kind TEXT NOT NULL, deleted_at REAL
            );
            INSERT INTO assets VALUES ('old.jpg','old.jpg',1,1,1,1,1,'Image',NULL);
            """;
        command.ExecuteNonQuery();
    }

    var db = new CVideo.Infrastructure.Data.MetadataStore(new GalleryDatabase(work));
    db.Initialize();

    var t0 = 1_000_000L;
    var records = new List<AssetRecord>
    {
        new("alpha.png", "alpha.png", t0, t0, 10, 10, 100, AssetKind.Image, false),
        new("beta.mp4", "beta.mp4", t0 + 10, t0 + 10, 20, 20, 500, AssetKind.Video, false),
        new("gamma.png", "gamma.png", t0 + 20, t0 + 20, 30, 30, 300, AssetKind.Image, false),
    };
    db.UpsertAssets(records);

    var titleAsc = db.QueryPage(new CVideo.Infrastructure.Data.AssetQuery(0, 10,
        Sort: CVideo.Infrastructure.Data.PhotoSort.TitleAsc));
    Expect(titleAsc[0].FileName == "alpha.png" && titleAsc[2].FileName == "gamma.png",
        "名称 A-Z 排序正确");

    var sizeDesc = db.QueryPage(new CVideo.Infrastructure.Data.AssetQuery(0, 10,
        Sort: CVideo.Infrastructure.Data.PhotoSort.SizeDesc));
    Expect(sizeDesc[0].FileName == "beta.mp4" && sizeDesc[0].FileSize == 500,
        "体积 大→小 排序正确");

    var images = db.QueryPage(new CVideo.Infrastructure.Data.AssetQuery(0, 10,
        Kind: AssetKind.Image));
    Expect(images.Count == 3, "类型筛选含迁移旧图共 3 张");

    db.SetFavorite("gamma.png", true);
    var favorites = db.QueryPage(new CVideo.Infrastructure.Data.AssetQuery(0, 10,
        Favorite: true));
    Expect(favorites.Count == 1 && favorites[0].FileName == "gamma.png", "收藏筛选");

    db.ToggleKeyword("alpha.png", "mountain");
    var byKeyword = db.QueryPage(new CVideo.Infrastructure.Data.AssetQuery(0, 10,
        Keyword: "mountain"));
    Expect(byKeyword.Count == 1 && byKeyword[0].FileName == "alpha.png", "关键词命中");

    var byFilename = db.QueryPage(new CVideo.Infrastructure.Data.AssetQuery(0, 10,
        Keyword: "alph"));
    Expect(byFilename.Count == 1 && byFilename[0].FileName == "alpha.png", "文件名模糊命中");

    Expect(db.GetVisibleIndex("alpha.png",
        CVideo.Infrastructure.Data.PhotoSort.TitleAsc) == 0, "当前排序下序号 0(查看器定位)");
    Expect(db.GetVisibleIndex("gamma.png",
        CVideo.Infrastructure.Data.PhotoSort.TitleAsc) == 2, "当前排序下序号 2");

    // 旧库迁移:同文件升列后,旧数据仍在、新功能可用。
    var old = db.QueryPage(0, 10);
    Expect(old.Count == 4, "升列迁移后含旧数据 1 条 + 新写入 3 条");
    Expect(db.CountVisibleAssets(favorite: true) == 1, "升列库上收藏筛选可用");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunAiLoopChecks()
{
    static byte[] EncodePng(int width, int height)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        bitmap.Erase(new SkiaSharp.SKColor(90, 140, 220));
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // 模型仓库:目录导入(取最大 onnx)→ 原子替换 → 卸载。
    var modelHome = Path.Combine(Path.GetTempPath(), "cvideo-models-" + Guid.NewGuid().ToString("N"));
    var store = new CVideo.Infrastructure.Intelligence.ModelStore(modelHome);
    Expect(!store.IsInstalled, "模型初始未安装");

    var source = Path.Combine(modelHome, "src");
    Directory.CreateDirectory(source);
    File.WriteAllBytes(Path.Combine(source, "small.onnx"), [1, 2, 3]);
    File.WriteAllBytes(Path.Combine(source, "big.onnx"), [1, 2, 3, 4, 5, 6]);
    Expect(store.ImportFromDirectory(source) == store.ModelPath && store.IsInstalled,
        "模型从目录导入成功(落位 model.onnx)");
    var installed = File.ReadAllBytes(store.ModelPath);
    Expect(installed.Length == 6, "同目录多个 ONNX 时取最大的一个");
    store.Uninstall();
    Expect(!store.IsInstalled, "卸载只删模型文件");
    Expect(store.ImportFromDirectory(Path.Combine(modelHome, "empty")) is null,
        "无 ONNX 目录导入安全返回 null");

    // 待识别照片查询:图片优先、视频排除、删除排除、分析过排除。
    var root = Path.Combine(Path.GetTempPath(), "cvideo-ai-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    File.WriteAllBytes(Path.Combine(root, "p1.png"), EncodePng(8, 8));
    File.WriteAllBytes(Path.Combine(root, "p2.png"), EncodePng(9, 9));
    File.WriteAllBytes(Path.Combine(root, "clip.mp4"), []);

    var gallery = new GalleryDatabase(root);
    var metadata = new MetadataStore(gallery);
    metadata.Initialize();
    new LibraryScanner().ScanAsync(root, metadata).GetAwaiter().GetResult();

    Expect(metadata.GetUnanalyzedAssets(10).Count == 2, "两张未分析照片在队列");
    metadata.SaveAnalysis("p1.png", [("sea", 0.9)]);
    Expect(metadata.GetUnanalyzedAssets(10).Single().Id == "p2.png", "分析过的照片出队");
    metadata.MarkDeleted(["p2.png"]);
    Expect(metadata.GetUnanalyzedAssets(10).Count == 0, "回收站照片不入识别队列");

    try
    {
        Directory.Delete(modelHome, recursive: true);
        Directory.Delete(root, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunProgressChecks()
{
    // 续看语义:5 秒内不续、接近片尾清零、中间可续、清单按时间倒序。
    var dbPath = Path.Combine(Path.GetTempPath(), "cvideo-progress-" + Guid.NewGuid().ToString("N"));
    var db = new CVideo.Infrastructure.Playback.PlaybackProgressStore(dbPath);

    Expect(db.GetResumable("a.mkv") is null, "无记录不续播");

    db.Save("a.mkv", 2_000, 120_000);
    Expect(db.GetResumable("a.mkv") is null, "不足 5 秒不续播");

    db.Save("a.mkv", 30_000, 120_000);
    var resume = db.GetResumable("a.mkv");
    Expect(resume is not null && resume!.PositionMs == 30_000 && resume.DurationMs == 120_000,
        "中间位置可续播");

    db.Save("b.mkv", 115_000, 120_000);
    Expect(db.GetResumable("b.mkv") is null, "接近片尾按看完处理(清零)");

    db.Save("a.mkv", 45_000, 120_000);
    var all = db.GetResumableAll();
    Expect(all.Count == 1 && all[0].PositionMs == 45_000, "清单只含可续播且为最新位置");

    db.Save("c.mp4", 10_000, 90_000);
    Expect(db.GetResumableAll().Count == 2, "两部影片均在续看清单");

    try
    {
        File.Delete(dbPath);
    }
    catch (IOException)
    {
        // 临时文件清理失败不作为检查失败。
    }
}

void RunCatchupChecks()
{
    // ${} 与 {} 变体、utc/lutc/timestamp 同值、duration 按分钟。
    var window = new CatchupWindow(
        DateTimeOffset.Parse("2026-11-25T12:00:00+08:00").ToUnixTimeMilliseconds(),
        DateTimeOffset.Parse("2026-11-25T13:00:00+08:00").ToUnixTimeMilliseconds());
    // CatchupBuilder 按运行机器的本地时区展开;断言也按本地时区计算,避免 CI 与开发机时区不同导致误报。
    var startLocal = DateTimeOffset.FromUnixTimeMilliseconds(window.StartMs).ToLocalTime()
        .ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
    var endLocal = DateTimeOffset.FromUnixTimeMilliseconds(window.EndMs).ToLocalTime()
        .ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);

    var built = CatchupBuilder.Build(
        "https://epg.example.com/catchup?channel=1&start=${start}&end=${end}",
        "https://live.example.com/cctv1.m3u8", window);
    Expect(built is not null && built.Contains($"start={startLocal}") && built.Contains($"end={endLocal}"),
        "标准 ${start}/${end} 展开");

    var aptv = CatchupBuilder.Build(
        "https://epg.example.com/seek?${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}",
        "https://live.example.com/cctv1.m3u8", window);
    Expect(aptv is not null && aptv.Contains($"{startLocal}-{endLocal}"), "APTV 起止变体展开");

    var appended = CatchupBuilder.Build(
        "?playseek=${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}",
        "https://live.example.com/cctv1.m3u8?id=fhzw", window);
    Expect(appended.Contains("id=fhzw") && appended.Contains("playseek="),
        "? 开头模板并入原查询串不丢参数");

    var utc = CatchupBuilder.Build(
        "https://epg.example.com/u?utc=${utc}&lutc=${lutc}&ts=${timestamp}&dur=${duration}",
        "https://live.example.com/cctv1.m3u8", window);
    Expect(utc.Contains("dur=60"), "duration 按分钟展开");
    Expect(!utc.Contains("${"), "占位符全部展开");

    // 相对模板按频道地址解析。
    var relative = CatchupBuilder.Build(
        "catchup/20261125120000", "https://live.example.com/cctv1/", window);
    Expect(relative == "https://live.example.com/cctv1/catchup/20261125120000",
        "相对模板按频道地址解析");

    Expect(CatchupBuilder.Build("  ", "https://x", window) is null, "空模板返回 null");
}

void RunLogoChecks()
{
    // 台标缓存:路径稳定、写读一致、扩展名保留。
    var work = Path.Combine(Path.GetTempPath(), "cvideo-logo-" + Guid.NewGuid().ToString("N"));
    var cache = new CVideo.Infrastructure.TV.TvLogoCache(work);
    var url = "https://logo.example.com/cctv1.png";
    var path = cache.PathFor(url);
    var path2 = cache.PathFor(url);
    Expect(path == path2 && path.EndsWith(".png"), "同 URL 路径稳定且保留扩展名");
    Expect(!cache.TryGetCached(url, out _), "未写入前不命中");

    File.WriteAllBytes(path, [1, 2, 3]);
    Expect(cache.TryGetCached(url, out var hit) && hit == path, "命中已缓存台标");
    cache.Write(url, [9]);
    Expect(File.ReadAllBytes(path)[0] == 9, "Write 覆盖缓存内容");

    // FNV-1a 与参考实现同源:同串同哈希、异串异哈希。
    Expect(CVideo.Infrastructure.TV.TvLogoCache.Fnv1a64("abc")
        == CVideo.Infrastructure.TV.TvLogoCache.Fnv1a64("abc"), "哈希确定");
    Expect(CVideo.Infrastructure.TV.TvLogoCache.Fnv1a64("abc")
        != CVideo.Infrastructure.TV.TvLogoCache.Fnv1a64("abd"), "异串异哈希");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}


async Task RunClipChecks()
{
    var paths = FfmpegPaths.Resolve();
    if (paths is null)
    {
        Console.WriteLine("  (未找到 ffmpeg,跳过片段录制检查)");
        return;
    }

    var work = Path.Combine(Path.GetTempPath(), "cvideo-clip-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    var source = Path.Combine(work, "src.mp4");
    var generated = await FfmpegRunner.RunAsync(paths,
        $"-f lavfi -i testsrc2=s=320x240:d=4 -f lavfi -i sine=frequency=330:duration=4 -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest -y {Quote(source)}");
    if (!generated.Success)
    {
        Expect(false, "录制前置:生成源片");
        return;
    }

    var target = Path.Combine(work, "clip.mp4");
    var result = await TvClipRecorder.RecordAsync(paths, source, target, 2);
    Expect(File.Exists(target) && new FileInfo(target).Length > 0, "片段录制落盘");
    var probe = await MediaProbe.ProbeAsync(paths, target);
    Expect(probe is not null && probe.VideoCodec == "h264", "录制片段可探针且为 h264");
    var dur = await FfmpegRunner.RunAsync(paths.Ffprobe,
        $"-v quiet -show_entries format=duration -of csv=p=0 {Quote(target)}");
    var seconds = double.TryParse(dur.StdOut.Trim(), System.Globalization.CultureInfo.InvariantCulture, out var d)
        ? d : 0;
    Expect(seconds is > 1.5 and < 3.0, $"录制时长约 2 秒(实测 {seconds:0.0})");

    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

static string Quote(string path) => char.ConvertFromUtf32(34) + path + char.ConvertFromUtf32(34);


void RunNfoChecks()
{
    // —— 解析:Kodi 标准电影 NFO(含 <xml> 包裹变体) ——
    var movieXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <movie>
          <title>流浪地球 2</title>
          <originaltitle>The Wandering Earth II</originaltitle>
          <plot>太阳即将毁灭,人类启动流浪地球计划。</plot>
          <rating>8.3</rating>
          <year>2023</year>
          <premiered>2023-01-22</premiered>
          <runtime>173</runtime>
          <genre>科幻</genre>
          <genre>灾难</genre>
          <director>郭帆</director>
          <actor><name>吴京</name><role>刘培强</role></actor>
          <actor><name>刘德华</name><role>图恒宇</role></actor>
          <uniqueid type="imdb">tt13535928</uniqueid>
          <uniqueid type="tmdb">766051</uniqueid>
        </movie>
        """;
    var movie = NfoFile.Parse(movieXml);
    Expect(movie is not null && movie!.Kind == "movie", "电影 NFO 解析出 movie 根");
    Expect(movie!.Title == "流浪地球 2" && movie!.Year == 2023, "标题与年份正确");
    Expect(movie!.Rating == 8.3 && movie!.RuntimeMinutes == 173, "评分与片长正确");
    Expect(movie!.TmdbId == 766051, "tmdb uniqueid 被选中(imdb 不干扰)");
    Expect(movie!.Genres.Count == 2 && movie!.Genres[0] == "科幻", "类型列表正确");
    Expect(movie!.Cast.Count == 2 && movie!.Cast[1].Name == "刘德华"
        && movie!.Cast[1].Character == "图恒宇", "演员表含角色名");

    var wrapped = NfoFile.Parse($"<xml>{movieXml.Replace("<?xml version=\"1.0\" encoding=\"utf-8\"?>", "")}</xml>");
    Expect(wrapped is not null && wrapped!.Title == "流浪地球 2", "<xml> 包裹变体同样可读");

    var episode = NfoFile.Parse("""
        <episodedetails>
          <title>开始</title>
          <showtitle>三体</showtitle>
          <season>1</season>
          <episode>2</episode>
          <plot>奇异信号.</plot>
          <uniqueid type="tmdb">4217103</uniqueid>
        </episodedetails>
        """);
    Expect(episode is not null && episode!.IsEpisode, "分集 NFO 解析出 episodedetails");
    Expect(episode!.ShowTitle == "三体" && episode!.Season == 1 && episode!.Episode == 2,
        "分集的剧名/季/集正确");

    Expect(NfoFile.Parse("<html>not nfo</html>") is null, "非 NFO 根返回 null");
    Expect(NfoFile.Parse("<<broken") is null, "坏 XML 返回 null");

    // —— 导出回环:写出的电影/分集 NFO 再解析回来字段一致 ——
    var detail = new TmdbMovieDetail(766051, "流浪地球 2", "The Wandering Earth II",
        "太阳即将毁灭。", "/poster.jpg", "/backdrop.jpg", "2023-01-22", 8.3,
        ["科幻", "灾难"], 173, ["郭帆"], [new TmdbCastMember("吴京", "刘培强")], null);
    var exported = NfoFile.Parse(NfoFile.WriteMovie(detail, 766051));
    Expect(exported is not null && exported!.Title == "流浪地球 2"
        && exported!.TmdbId == 766051 && exported!.Cast.Count == 1,
        "导出电影 NFO 可回读且字段一致");

    var exportedEpisode = NfoFile.Parse(NfoFile.WriteEpisode("三体", "开始", 1, 2, "奇异信号.", 7.5, 4217103));
    Expect(exportedEpisode is not null && exportedEpisode!.ShowTitle == "三体"
        && exportedEpisode!.Episode == 2, "导出分集 NFO 可回读");

    // —— 探测约定:同名 .nfo 优先,poster/fanart 本地海报 ——
    var dir = Path.Combine(Path.GetTempPath(), "cvideo-nfo-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    var video = Path.Combine(dir, "Movie A.mkv");
    File.WriteAllBytes(video, []);
    File.WriteAllText(Path.Combine(dir, "Movie A.nfo"), movieXml);
    File.WriteAllBytes(Path.Combine(dir, "Movie A-poster.jpg"), [1, 2]);
    File.WriteAllBytes(Path.Combine(dir, "fanart.jpg"), [1, 2]);
    Expect(NfoFile.FindForVideo(video) == Path.Combine(dir, "Movie A.nfo"), "同名 .nfo 命中");
    Expect(NfoFile.FindLocalPoster(video) == Path.Combine(dir, "Movie A-poster.jpg"), "文件名-poster 命中");
    Expect(NfoFile.FindLocalBackdrop(video) == Path.Combine(dir, "fanart.jpg"), "fanart 命中");
    var bare = Path.Combine(dir, "B.mkv");
    File.WriteAllBytes(bare, []);
    Expect(NfoFile.FindForVideo(bare) is null, "无 NFO 返回 null");

    // —— 导入集成:NFO 元数据入库、本地海报路径、分集归组、未匹配行回填 ——
    var episodeVideo = Path.Combine(dir, "Pilot.mkv");
    File.WriteAllBytes(episodeVideo, []);
    File.WriteAllText(Path.ChangeExtension(episodeVideo, ".nfo"), """
        <episodedetails>
          <title>起航</title>
          <showtitle>千与剧集</showtitle>
          <season>2</season>
          <episode>5</episode>
        </episodedetails>
        """);

    var store = new CinemaDatabase(Path.Combine(dir, "Cinema.db"));
    var imported = store.ImportFolder(dir);
    Expect(imported == 3, $"NFO 图库导入 3 个视频(实际 {imported})");

    var movieRow = store.GetAll().Single(m => m.FilePath == video);
    Expect(movieRow.Title == "流浪地球 2" && movieRow.TmdbId == 766051, "电影行取 NFO 标题与 TMDB ID");
    Expect(movieRow.PosterPath == Path.Combine(dir, "Movie A-poster.jpg"), "本地海报路径入库");
    Expect(movieRow.BackdropPath == Path.Combine(dir, "fanart.jpg"), "本地背景路径入库");
    Expect(movieRow.RuntimeMinutes == 173 && movieRow.Genres == "科幻/灾难", "片长与类型入库");

    var episodeRow = store.GetAll().Single(m => m.FilePath == episodeVideo);
    Expect(episodeRow.IsSeries && episodeRow.SeriesTitle == "千与剧集"
        && episodeRow.Season == 2 && episodeRow.Episode == 5, "分集行按 showtitle 归组并取季集");

    // 二次导入:已匹配行不重写;后补 NFO 的未匹配行被回填。
    store.ImportFolder(dir);
    Expect(store.GetAll().Single(m => m.FilePath == video).Rating == 8.3, "二次导入不破坏已匹配行");
    File.WriteAllText(Path.ChangeExtension(bare, ".nfo"), """
        <movie><title>手工命名片</title><rating>6.6</rating><uniqueid type="tmdb">42</uniqueid></movie>
        """);
    store.ImportFolder(dir);
    var backfilled = store.GetAll().Single(m => m.FilePath == bare);
    Expect(backfilled.Title == "手工命名片" && backfilled.TmdbId == 42 && backfilled.Rating == 6.6,
        "后补 NFO 回填未匹配行");

    // 有 ID 无海报的行进补详情队列;Movie A 有本地海报、Pilot 分集无 ID,都不进队。
    var needsArt = store.GetIdsWithoutArt();
    Expect(needsArt.Count == 1 && needsArt[0].FilePath == bare,
        "补详情队列只收有 ID 无海报的行");

    try
    {
        Directory.Delete(dir, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }
}

void RunTvDeepChecks()
{
    // —— 多画面规则:HLS-only、上限 4、去重 ——
    var hls = new TVChannel("c1", "p1", "CCTV-HLS", null, null, "央视", "http://g/hls.m3u8",
        new Dictionary<string, string>(), IsHls: true, null, null, 1);
    var ts = new TVChannel("c2", "p1", "CCTV-TS", null, null, "央视", "udp://g/ts",
        new Dictionary<string, string>(), IsHls: false, null, null, 2);
    var added = new List<string>();
    Expect(MultiviewPolicy.Validate(hls, 0, added) is null, "HLS 频道可入格");
    added.Add(hls.Id);
    Expect(MultiviewPolicy.Validate(ts, 1, added) == "多画面只支持 HLS 频道(原生流多路解码不稳)。",
        "非 HLS 拒绝");
    Expect(MultiviewPolicy.Validate(hls, 1, added) == "该频道已在多画面里。", "同频道拒绝");
    var hls2 = new TVChannel("c3", "p1", "卫视-HLS", null, null, "卫视", "http://g/2.m3u8",
        new Dictionary<string, string>(), IsHls: true, null, null, 3);
    Expect(MultiviewPolicy.Validate(hls2, 4, []) == "多画面最多 4 路;先关一路再加。",
        "第 5 路拒绝");
    Expect(MultiviewPolicy.Validate(null, 0, []) == "先选一个频道。", "空频道拒绝");

    // —— 节目提醒:幂等、到点窗口、触发标记、取消 ——
    var dir = Path.Combine(Path.GetTempPath(), "cvideo-tvdeep-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    var tv = new TVDatabase(Path.Combine(dir, "Television.db"));
    var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    var soon = now + 60_000;
    var far = now + 3_600_000;
    var past = now - 2 * 3_600_000;

    var id1 = tv.AddReminder("c1", "CCTV-1", "新闻联播", soon);
    var idDup = tv.AddReminder("c1", "CCTV-1", "新闻联播", soon);
    Expect(id1 == idDup, "同频道同档提醒幂等");
    tv.AddReminder("c2", "东方卫视", "晚档", far);
    tv.AddReminder("c3", "深圳卫视", "早档", past);

    var pending = tv.GetPendingReminders();
    Expect(pending.Count == 3 && pending[0].StartMs == past, "待提醒按开播时间升序");

    Expect(tv.FindDue(now, 60_000)?.Id == id1, "开播前 1 分钟算到点");
    Expect(tv.FindDue(soon + 10 * 60_000, 60_000)?.Id == id1, "过档未超 1 小时仍补提醒");
    Expect(tv.FindDue(now, 0) is null, "窗口为 0 时不提前触发");
    Expect(tv.FindDue(now, 60_000)?.Title == "新闻联播", "到点带节目名");

    tv.MarkFired(id1);
    Expect(tv.FindDue(now, 60_000) is null, "已触发不再提醒");
    Expect(tv.GetPendingReminders().Count == 2, "触发后从待提醒移除");

    tv.CancelReminder(tv.GetPendingReminders()[0].Id);
    Expect(tv.GetPendingReminders().Count == 1, "取消提醒生效");

    try
    {
        Directory.Delete(dir, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }

    Console.WriteLine("  电视深水区:多画面规则/提醒闭环 断言全过");
}

void RunFailoverChecks()
{
    var s1 = new ResourceSource("id1", "主站", "https://a/api.php", 1);
    var s2 = new ResourceSource("id2", "备站", "https://b/api.php", 2);
    var s3 = new ResourceSource("id3", "备站2", "https://c/api.php", 3);
    var sources = new List<ResourceSource> { s1, s2, s3 };

    // 尝试顺序:首选打头,其余原序。
    var order = SourceFailover.Order(sources, s2).Select(s => s.Id).ToList();
    Expect(order.SequenceEqual(["id2", "id1", "id3"]), "首选源排头兜底保持原序");
    Expect(SourceFailover.Order(sources, null).Select(s => s.Id).SequenceEqual(["id1", "id2", "id3"]),
        "无首选时原序");

    // 跨源挑同名:精确优先,其次包含,不中给 null。
    var items = new List<WCItem>
    {
        new("9", "凡人修仙传特别篇", "", "连载"),
        new("7", "凡人修仙传", "", "全80集"),
    };
    Expect(SourceFailover.PickMatch(items, "凡人修仙传")?.Id == "7", "精确等名优先");
    Expect(SourceFailover.PickMatch(items, "凡人")?.Id == "9" || SourceFailover.PickMatch(items, "凡人")?.Id == "7",
        "包含名可兜底");
    Expect(SourceFailover.PickMatch(items, "不存在") is null, "不中给 null");
    Expect(SourceFailover.PickMatch([], "x") is null, "空列表安全");

    // 故障转移循环:主站挂、备站活 → 结果来自备站。
    var calls = new List<string>();
    string Fetch(ResourceSource source)
    {
        calls.Add(source.Id);
        if (source.Id == "id1")
        {
            throw new HttpRequestException("主站不可达");
        }

        return $"ok:{source.Id}";
    }

    var attempted = false;
    string result = string.Empty;
    async Task run()
    {
        result = await FailoverLoop();
    }

    async Task<string> FailoverLoop()
    {
        Exception? last = null;
        foreach (var source in SourceFailover.Order(sources, s1))
        {
            try
            {
                return Fetch(source);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                last = ex;
            }
        }

        throw last!;
    }

    run().GetAwaiter().GetResult();
    attempted = true;
    Expect(attempted && result == "ok:id2" && calls.SequenceEqual(["id1", "id2"]),
        "主站挂了自动切备站拿到结果");

    // 追剧口径:在看 = 看过且未看完;更新流 = 近 N 天。
    Expect(CVideo.Infrastructure.Cinema.CinemaFollow.IsFollowing(1, 10)
        && !CVideo.Infrastructure.Cinema.CinemaFollow.IsFollowing(0, 10)
        && !CVideo.Infrastructure.Cinema.CinemaFollow.IsFollowing(10, 10), "在看口径:看过≥1 且未看完");
    var nowMs = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    Expect(CVideo.Infrastructure.Cinema.CinemaFollow.AddedWithinDays(nowMs - 100, nowMs, 7)
        && !CVideo.Infrastructure.Cinema.CinemaFollow.AddedWithinDays(nowMs - 8 * CVideo.Infrastructure.Cinema.CinemaFollow.DayMs, nowMs, 7)
        && !CVideo.Infrastructure.Cinema.CinemaFollow.AddedWithinDays(0, nowMs, 7), "更新流口径:近 7 天,旧行不算");

    Console.WriteLine("  多源故障转移/追剧口径:断言全过");
}

async Task RunAiChecks()
{
    // —— 请求构造:模型/消息角色/工具 schema 嵌入 ——
    var tools = new List<AiToolDef>
    {
        new("search_photos", "搜索照片", "{\"type\":\"object\",\"properties\":{}}"),
    };
    var request = LlmClient.BuildRequestJson("deepseek-chat",
    [
        AiMessage.System("系统提示"),
        AiMessage.User("找照片"),
        AiMessage.AssistantWithCalls([new AiToolCall("call_1", "search_photos", "{\"keyword\":\"海\"}")]),
        AiMessage.ToolResult("call_1", "{\"ok\":true}"),
        AiMessage.Assistant("找到了 3 张"),
    ], tools);
    Expect(request.Contains("\"model\":\"deepseek-chat\""), "请求带模型名");
    Expect(request.Contains("\"role\":\"system\"") && request.Contains("\"role\":\"user\""), "角色齐全");
    Expect(request.Contains("\"tool_call_id\":\"call_1\""), "工具结果带调用 ID");
    Expect(request.Contains("\"type\":\"function\"") && request.Contains("\"parameters\""), "工具 schema 嵌入");
    Expect(request.Contains("搜索照片"), "工具描述进入请求");

    // —— 端点归一:补 /chat/completions,完整地址原样 ——
    Expect(LlmClient.BuildEndpoint("https://api.deepseek.com") == "https://api.deepseek.com/chat/completions",
        "DeepSeek 地址补全");
    Expect(LlmClient.BuildEndpoint("https://api.moonshot.cn/v1/") == "https://api.moonshot.cn/v1/chat/completions",
        "Kimi 地址补全去尾斜杠");
    Expect(LlmClient.BuildEndpoint("http://localhost:11434/v1/chat/completions")
        == "http://localhost:11434/v1/chat/completions", "完整端点不重复拼接");

    // —— 响应解析:纯文本、带工具调用、坏 JSON ——
    var textOnly = LlmClient.ParseResponse("""
        {"choices":[{"message":{"role":"assistant","content":"你好"},"finish_reason":"stop"}]}
        """);
    Expect(textOnly.Content == "你好" && !textOnly.HasToolCalls, "纯文本响应解析");

    // 工具调用样本:外层 JSON 语法引号是普通引号,只有 arguments 值里的引号要转义。
    var argsJson = "{\"ids\":[\"a\"]}";
    var sampleJson = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"c9\",\"type\":\"function\",\"function\":{\"name\":\"delete_photos\",\"arguments\":\""
        + argsJson.Replace("\"", "\\\"")
        + "\"}}]},\"finish_reason\":\"tool_calls\"}]}";

    var withCalls = LlmClient.ParseResponse(sampleJson);
    Expect(withCalls.HasToolCalls && withCalls.ToolCalls[0].Name == "delete_photos"
        && withCalls.ToolCalls[0].ArgumentsJson.Contains("a"), "工具调用解析出名字与参数");
    var broken = LlmClient.ParseResponse("<html>bad</html>");
    Expect(broken.Content is null && !broken.HasToolCalls, "坏响应返回空结果不抛");

    // —— 工具集:77 件目录(含音乐 10 件),分档,高危 7 件,审批门禁纯逻辑 ——
    var dir = Path.Combine(Path.GetTempPath(), "cvideo-ai-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    var gallery = new GalleryDatabase(dir);
    var store = new MetadataStore(gallery);
    store.Initialize();
    File.WriteAllBytes(Path.Combine(dir, "海1.png"), EncodePng(24, 18));
    File.WriteAllBytes(Path.Combine(dir, "文档截图.png"), EncodePng(30, 12));
    File.WriteAllBytes(Path.Combine(dir, "样片.mp4"), []);
    new LibraryScanner().ScanAsync(dir, store).GetAwaiter().GetResult();

    var cinemaDb = new CinemaDatabase(Path.Combine(dir, "Cinema.db"));
    cinemaDb.ImportFolder(dir);
    var resourceDb = new ResourceDatabase(Path.Combine(dir, "Resources.db"));
    var progressDb = new PlaybackProgressStore(Path.Combine(dir, "Playback.db"));
    var tvDb = new TVDatabase(Path.Combine(dir, "Television.db"));
    tvDb.ImportPlaylist("测试源", "local",
        """
        #EXTM3U
        #EXTINF:-1 tvg-id="cctv1" group-title="央视",CCTV-1 综合
        http://g1/cctv1
        #EXTINF:-1 group-title="卫视",东方卫视
        http://g1/dongshi
        """);

    var played = new List<string>();
    var aiTools = new AiTools(store, dir, cinemaDb, tvDb, resourceDb, progressDb,
        playFile: (t, f) => played.Add(t + "|" + f));

    var specs = aiTools.Specs;
    var names = specs.Select(s => s.Def.Name).ToList();
    Expect(names.Count == 85, $"工具共 85 件(实际 {names.Count})");
    Expect(names.Distinct().Count() == 85, "工具名无重复");
    Expect(specs.All(s => s.Def.Description.Length > 0), "每个工具都有描述");
    var schemaOk = true;
    var knownTypes = new HashSet<string> { "string", "integer", "number", "boolean", "array", "object" };
    foreach (var spec in specs)
    {
        using var schema = System.Text.Json.JsonDocument.Parse(spec.Def.ParametersJson);
        var root = schema.RootElement;
        if (!root.TryGetProperty("type", out var type) || type.GetString() != "object")
        {
            schemaOk = false;
        }

        if (schemaOk && root.TryGetProperty("required", out var required))
        {
            var properties = root.GetProperty("properties");
            schemaOk = required.EnumerateArray()
                .All(r => properties.TryGetProperty(r.GetString() ?? "", out _));
        }

        // 属性类型必须标准(JSON Schema 七类);Ollama 会把 schema 编译成语法树,
        // 非标准写法(如 "array of string")让带工具的请求直接 400。
        if (schemaOk)
        {
            foreach (var property in root.GetProperty("properties").EnumerateObject())
            {
                if (!property.Value.TryGetProperty("type", out var propertyType)
                    || propertyType.GetString() is not { } typeName
                    || !knownTypes.Contains(typeName))
                {
                    schemaOk = false;
                    break;
                }

                if (typeName == "array"
                    && (!property.Value.TryGetProperty("items", out var items)
                        || items.TryGetProperty("type", out var itemType) != true
                        || !knownTypes.Contains(itemType.GetString() ?? "")))
                {
                    schemaOk = false;
                    break;
                }
            }
        }
    }

    Expect(schemaOk, "schema 全部是 object、required ⊆ properties、类型标准且 array 带 items");
    Expect(specs.Where(s => s.Kind == AiToolKind.Read).All(s => !s.NeedsApproval),
        "只读工具一律直通");
    var high = specs.Where(s => s.Risk == AiToolRisk.High).Select(s => s.Def.Name).ToHashSet();
    Expect(high.SetEquals(["delete_photos", "delete_album", "remove_movie_from_library",
            "add_resource_source", "delete_resource_source",
            "add_radio_source", "remove_radio_source"]),
        $"高危 7 件集中在删除/外部端点(实际 {high.Count})");

    int Candidates(string mode) => specs.Count(s => AiPolicy.InCandidates(s, mode));
    Expect(Candidates("fast") == 33, $"快速档 33 件(实际 {Candidates("fast")})");
    Expect(Candidates("standard") == 53, $"标准档 53 件(实际 {Candidates("standard")})");
    Expect(Candidates("deep") == 85, "深度档全量 85 件");
    var fastNames = specs.Where(s => AiPolicy.InCandidates(s, "fast")).Select(s => s.Def.Name).ToHashSet();
    var standardNames = specs.Where(s => AiPolicy.InCandidates(s, "standard")).Select(s => s.Def.Name).ToHashSet();
    Expect(fastNames.IsSubsetOf(standardNames) && standardNames.IsSubsetOf(names.ToHashSet()),
        "候选集 fast ⊆ standard ⊆ deep");
    Expect(AiPolicy.MaxRounds("fast") == 12 && AiPolicy.MaxRounds("standard") == 24
        && AiPolicy.MaxRounds("deep") == 48, "轮数预算 12/24/48");

    Expect(new[] { "each", "highrisk", "auto" }.All(mode =>
        !AiPolicy.ShouldAsk(AiToolKind.Read, AiToolRisk.Normal, mode)), "只读任何审批档都直通");
    Expect(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.Normal, "each")
        && AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.High, "each"), "逐项档写操作全问");
    Expect(!AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.Normal, "highrisk")
        && AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.High, "highrisk"), "仅高危档只问高危");
    Expect(!AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.Normal, "auto")
        && !AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.High, "auto"), "自动档全免(轨迹仍可见)");
    Expect(AiPolicy.NormalizeApprovalMode(null, legacyAutoApprove: true) == "auto",
        "旧免审批开关迁移为 auto");
    Expect(AiPolicy.NormalizeApprovalMode(null) == "each"
        && AiPolicy.NormalizeApprovalMode("HIGHRISK") == "highrisk"
        && AiPolicy.NormalizeApprovalMode("bogus") == "each", "审批档归一:未知回退逐项");

    // —— 只读派发:搜索命中文件名,统计口径正确 ——
    var found = await aiTools.DispatchAsync("search_photos", "{\"keyword\":\"海\"}");
    Expect(found.Contains("海1.png") && found.Contains("\"ok\":true"), "照片搜索命中文件名");
    var stats = await aiTools.DispatchAsync("get_stats", "{}");
    Expect(stats.Contains("\"photos\":2") && stats.Contains("\"channels\":2"), "统计计数正确(照片/频道)");
    var unknown = await aiTools.DispatchAsync("nope", "{}");
    Expect(unknown.Contains("未知工具"), "未知工具给错误回报");
    var badArgs = await aiTools.DispatchAsync("search_photos", "{broken");
    Expect(badArgs.Contains("不合法") || badArgs.Contains("非法") || badArgs.Contains("JSON"),
        "坏参数给错误回报");

    // —— 写操作派发真的落库(审批闸在 AiViewModel,这里验证执行本身) ——
    var assets = store.QueryPage(0, 10);
    var ids = assets.Select(a => a.Id).ToList();
    var imageId = assets.First(a => a.FileName == "文档截图.png").Id;
    await aiTools.DispatchAsync("favorite_photos", $"{{\"ids\":[\"{ids[0]}\"],\"favorite\":true}}");
    Expect(store.GetFavoriteStates([ids[0]])[ids[0]], "收藏工具写库生效");
    await aiTools.DispatchAsync("tag_photos", $"{{\"ids\":[\"{ids[0]}\"],\"keyword\":\"海边\"}}");
    Expect(store.GetKeywords(ids[0]).Contains("海边"), "关键词工具写库生效");
    await aiTools.DispatchAsync("delete_photos", $"{{\"ids\":[\"{imageId}\"]}}");
    Expect(store.CountVisibleAssets() == 2, "删除工具软删除生效");
    await aiTools.DispatchAsync("play_media", "{\"query\":\"样片\"}");
    Expect(played.Count == 1 && played[0].Contains("样片"), "播放工具回调外壳管线");
    var playMiss = await aiTools.DispatchAsync("play_media", "{\"query\":\"不存在的片\"}");
    Expect(playMiss.Contains("没找到"), "播放无命中给错误回报");
    await aiTools.DispatchAsync("add_to_album", $"{{\"album\":\"精选\",\"ids\":[\"{ids[0]}\"]}}");
    await aiTools.DispatchAsync("add_to_album", $"{{\"album\":\"精选\",\"ids\":[\"{ids[0]}\"]}}");
    Expect(store.GetAlbums().Single(a => a.Name == "精选").Count == 1, "加相簿工具去重生效");

    // —— 新处理器抽样:相簿闭环 / 智能相簿 / 关键词统计与移除 / 回收站恢复 ——
    await aiTools.DispatchAsync("create_album", "{\"name\":\"旅行\"}");
    await aiTools.DispatchAsync("rename_album", "{\"album\":\"旅行\",\"new_name\":\"行摄\"}");
    await aiTools.DispatchAsync("set_album_cover", $"{{\"album\":\"行摄\",\"asset_id\":\"{ids[0]}\"}}");
    var coverOk = store.GetAlbums().Single(a => a.Name == "行摄").CoverAssetId == ids[0];
    await aiTools.DispatchAsync("delete_album", "{\"album\":\"行摄\"}");
    Expect(coverOk && !store.GetAlbums().Any(a => a.Name == "行摄"), "相簿改名/封面/删除闭环");

    await aiTools.DispatchAsync("create_smart_album", "{\"name\":\"收藏夹\",\"favorite\":true}");
    var smartPreview = await aiTools.DispatchAsync("preview_smart_album", "{\"name\":\"收藏夹\"}");
    Expect(smartPreview.Contains(ids[0]), "智能相簿按收藏条件命中");
    await aiTools.DispatchAsync("delete_smart_album", "{\"name\":\"收藏夹\"}");
    Expect(store.GetSmartAlbums().All(a => a.Name != "收藏夹"), "智能相簿删除生效");

    var keywords = await aiTools.DispatchAsync("list_keywords", "{}");
    Expect(keywords.Contains("海边"), "关键词统计含刚打的标签");
    await aiTools.DispatchAsync("remove_keyword", $"{{\"ids\":[\"{ids[0]}\"],\"keyword\":\"海边\"}}");
    Expect(!store.GetKeywords(ids[0]).Contains("海边"), "关键词移除生效");

    await aiTools.DispatchAsync("delete_photos", $"{{\"ids\":[\"{ids[1]}\"]}}");
    var deletedPage = await aiTools.DispatchAsync("list_deleted", "{}");
    await aiTools.DispatchAsync("restore_photos", $"{{\"ids\":[\"{ids[1]}\"]}}");
    Expect(deletedPage.Contains(ids[1]) && store.CountVisibleAssets() == 2,
        "回收站列出并恢复(早前删的文档截图仍在站)");

    var shaMiss = await aiTools.DispatchAsync("find_by_sha256", "{\"sha\":\"beef\"}");
    Expect(shaMiss.Contains("\"exists\":false"), "SHA 查重无命中干净返回");
    var months = await aiTools.DispatchAsync("list_months", "{}");
    Expect(months.Contains("\"ok\":true"), "月份统计可派发");

    // —— 影院:详情/分集/移除 ——
    var detail = await aiTools.DispatchAsync("get_movie_detail", "{\"query\":\"样片\"}");
    Expect(detail.Contains("样片") && detail.Contains("\"ok\":true"), "影片详情命中本地行");
    var episodeMiss = await aiTools.DispatchAsync("play_episode", "{\"series\":\"样片\"}");
    Expect(episodeMiss.Contains("没找到"), "对影片(非剧集)播分集给错误回报");
    var removed = await aiTools.DispatchAsync("remove_movie_from_library", "{\"query\":\"样片\"}");
    Expect(removed.Contains("\"removed\":1") && cinemaDb.GetAll().Count == 0, "影片行移除生效(文件本体不动)");

    // —— 网络资源(零网络:书签走本地库,站点源增删) ——
    await aiTools.DispatchAsync("add_resource_source",
        "{\"name\":\"测试站\",\"api_url\":\"https://cms.invalid/api.php\"}");
    var sources = await aiTools.DispatchAsync("list_resource_sources", "{}");
    Expect(sources.Contains("测试站"), "站点源添加生效");
    await aiTools.DispatchAsync("bookmark_resource", "{\"vod_id\":7,\"name\":\"手填资源\"}");
    var bookmarks = await aiTools.DispatchAsync("list_bookmarks", "{}");
    var unbookmarked = await aiTools.DispatchAsync("remove_bookmark", "{\"vod_id\":7}");
    Expect(bookmarks.Contains("手填资源") && unbookmarked.Contains("\"removed\":true"),
        "稍后看书签加入与移除");
    await aiTools.DispatchAsync("delete_resource_source", "{\"source\":\"测试站\"}");
    Expect(resourceDb.GetSources().Count == 0, "站点源删除生效");

    // —— 电视:频道搜索/收藏/播放/EPG 骨架 ——
    var channels = await aiTools.DispatchAsync("search_channels", "{\"query\":\"CCTV\"}");
    Expect(channels.Contains("CCTV-1") && channels.Contains("央视"), "频道搜索命中台名与分组");
    await aiTools.DispatchAsync("favorite_channel", "{\"query\":\"CCTV-1\",\"favorite\":true}");
    var favChannels = await aiTools.DispatchAsync("list_favorite_channels", "{}");
    Expect(favChannels.Contains("CCTV-1"), "频道收藏生效");
    var beforePlay = played.Count;
    await aiTools.DispatchAsync("play_channel", "{\"query\":\"东方卫视\"}");
    Expect(played.Count == beforePlay + 1 && played[^1].Contains("http://g1/dongshi"),
        "频道播放回调且最近观看落库");
    var epg = await aiTools.DispatchAsync("get_epg_now", "{\"channel\":\"CCTV\"}");
    Expect(epg.Contains("\"ok\":true") && epg.Contains("CCTV-1"), "EPG 骨架可派发(无节目单时空档)");

    // —— 只读工具健壮性:全量空参派发,一律返回带 ok 字段的 JSON(不抛异常) ——
    var robust = true;
    foreach (var spec in specs.Where(s => s.Kind == AiToolKind.Read))
    {
        var answer = await aiTools.DispatchAsync(spec.Def.Name, "{}");
        if (!answer.Contains("\"ok\":"))
        {
            robust = false;
            Console.WriteLine($"  只读工具 {spec.Def.Name} 异常: {answer[..Math.Min(80, answer.Length)]}");
        }
    }

    Expect(robust, "只读工具空参派发全部安全返回");

    try
    {
        Directory.Delete(dir, recursive: true);
    }
    catch (IOException)
    {
        // 临时目录清理失败不作为检查失败。
    }

    static byte[] EncodePng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(90, 140, 190));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

void RunSourcesInteropChecks()
{
    // 场景:上游清单 JSON → 解析 → 逐条分类(电视/CMS 接口/网页适配器)→ 往返一致。
    // 样例全部内联合成,不读真实导出文件。
    var televisionJson = $$"""
{"exportedAt":"2026-11-27T00:00:00Z","format":"{{ExternalSourcesFile.WireFormatTag}}","scope":"television","version":1,"items":[
{"kind":"iptv","name":"示例源A","urlString":"https://example.org/a.m3u","epgURLString":"https://epg.example.org/xmltv","region":"CN","isEnabled":true},
{"name":"示例源B","urlString":"https://example.org/b.m3u8"}]}
""";
    var television = SourcesFileCodec.Parse(televisionJson);
    Expect(television is { Items.Count: 2 } && television.Scope == "television", "清单 JSON 可解析");
    var tvPlan = SourcesImportPlanner.Plan(television!);
    Expect(tvPlan.TelevisionCount == 2 && tvPlan.CmsApiCount == 0 && tvPlan.SkippedCount == 0,
        $"EPG 形态与 .m3u8 形态都归电视源(实际 电视{tvPlan.TelevisionCount}/CMS{tvPlan.CmsApiCount}/跳过{tvPlan.SkippedCount})");

    var resourceJson = $$"""
{"exportedAt":"2026-11-27T00:00:00Z","format":"{{ExternalSourcesFile.WireFormatTag}}","scope":"catalogResource","version":1,"items":[
{"kind":"cms","name":"接口站","baseURL":"https://site.example.org/api.php/provide/vod/","isEnabled":true},
{"kind":"knit","name":"网页站A","baseURL":"https://a.example.org/"},
{"kind":"missav","name":"网页站B","baseURL":"https://b.example.org/"}]}
""";
    var resource = SourcesFileCodec.Parse(resourceJson);
    var resPlan = SourcesImportPlanner.Plan(resource!);
    Expect(resPlan.CmsApiCount == 1 && resPlan.SkippedCount == 2 && resPlan.TelevisionCount == 0,
        $"CMS 接口归资源站,网页适配器源跳过(实际 电视{resPlan.TelevisionCount}/CMS{resPlan.CmsApiCount}/跳过{resPlan.SkippedCount})");

    // 往返:导出 → 再解析,字段不丢。
    var exported = SourcesFileCodec.Build("television",
        [SourcesFileCodec.TelevisionItem("回环A", "https://example.org/r.m3u", "https://epg.example.org/x"),
         SourcesFileCodec.TelevisionItem("回环B", "https://example.org/s.m3u", null)],
        "2026-11-27T01:02:03Z");
    var roundTrip = SourcesFileCodec.Parse(exported);
    Expect(roundTrip is { Items.Count: 2 }
        && roundTrip.Items[0].EpgUrl == "https://epg.example.org/x"
        && roundTrip.Items[1].EpgUrl is null
        && roundTrip.Items[1].IsEnabled == true,
        "导出再解析字段保真(EPG 有无/isEnabled)");

    // 坏输入:坏 JSON / 缺 format / 格式标签不匹配 → 一律 null。
    Expect(SourcesFileCodec.Parse("{broken") is null, "坏 JSON 回退 null");
    Expect(SourcesFileCodec.Parse("{\"items\":[]}") is null, "缺 format 回退 null");
    Expect(SourcesFileCodec.Parse("{\"format\":\"cvideo.export\",\"items\":[]}") is null, "格式标签不符回退 null");

    // 第三方影视清单形态(根是裸数组)曾抛 InvalidOperationException 崩库,必须回退 null。
    Expect(SourcesFileCodec.Parse("""[{"name":"源A","url":"https://x.example.org/a.m3u"}]""") is null,
        "根为裸数组的第三方影视 JSON 回退 null 不抛");

    // 条目层面跑偏:非对象条目逐条跳过,好条目仍解析;scope 非字符串宽松取空。
    var mixed = SourcesFileCodec.Parse($$"""
{"format":"{{ExternalSourcesFile.WireFormatTag}}","scope":"networkCinema","items":["垃圾",null,{"kind":"iptv","urlString":"https://e.example.org/x.m3u"}]}
""");
    Expect(mixed is { Items.Count: 1 } && mixed.Items[0].Url == "https://e.example.org/x.m3u",
        "非对象条目跳过,好条目仍解析");
    var scopeNum = SourcesFileCodec.Parse($$"""
{"format":"{{ExternalSourcesFile.WireFormatTag}}","scope":1,"items":[]}
""");
    Expect(scopeNum is { Items.Count: 0 } && scopeNum.Scope == string.Empty, "scope 非字符串宽松取空");

    // IPTV 形态判定边界:普通 url 无 EPG 非电视源。
    var plainUrl = new ExternalSourceItem("web", "普通链接", "https://x.example.org/", "https://x.example.org/play", null, null, true);
    Expect(!SourcesFileCodec.IsIptvSource(plainUrl) && !SourcesFileCodec.IsCmsApiSource(plainUrl), "普通网页链接两类都不是");

    Console.WriteLine("  资源清单互导:解析/分类/往返/坏输入 断言全过");
}

void RunLocalLlmChecks()
{
    // —— 清单解析:档位/模板映射/参数合并/默认档 ——
    var manifest = """
{
  "version": 1,
  "runtime": {"release": "v0.40.19", "bytes": 0, "urls": ["https://mirror.example/ollama.zip", "https://github.example/ollama.zip"]},
  "parameters": {"num_ctx": 32768, "temperature": 0.7},
  "defaultModel": "t-qwen3vl:4b",
  "models": [
    {"id": "t-qwen2.5:1.5b", "title": "Q2.5", "template": "chatml",
     "files": [{"file": "a.gguf", "bytes": 1117320736, "urls": ["https://m/a.gguf"]}]},
    {"id": "t-qwen3vl:4b", "title": "Q3VL", "template": "builtin", "parameters": {"num_ctx": 16384},
     "files": [{"file": "b.gguf", "bytes": 2497281664, "urls": ["https://m/b.gguf"]},
               {"file": "mm.gguf", "bytes": 836180256, "urls": ["https://m/mm.gguf"]}]}
  ]
}
""";
    var data = LocalLlmCatalog.Parse(manifest);
    Expect(data is not null && data.Options.Count == 2, "清单解析出两档");
    Expect(data!.Runtime.Urls.Count == 2 && data.Runtime.Release == "v0.40.19", "运行时双源");
    Expect(data.DefaultModelId == "t-qwen3vl:4b", "默认档取 defaultModel");
    var chatml = data.Options[0];
    var builtin = data.Options[1];
    Expect(!chatml.UsesBuiltinTemplate && builtin.UsesBuiltinTemplate, "模板映射:chatml 内置 / builtin 沿用 GGUF");
    Expect(builtin.SupportsVision && !chatml.SupportsVision, "双文件档算视觉档");
    Expect(builtin.Parameters["num_ctx"] == 16384 && builtin.Parameters["temperature"] == 0.7,
        "单模型覆盖全局参数,其余继承");
    Expect(chatml.Parameters["num_ctx"] == 32768, "未覆盖档用全局默认");

    // —— Modelfile:FROM/模板/PARAMETER,整数值不带小数点 ——
    var modelfileChatml = LocalLlmCatalog.BuildModelfile(chatml, ["/tmp/a.gguf"]);
    Expect(modelfileChatml.Contains("FROM \"/tmp/a.gguf\""), "FROM 指向 GGUF 原件");
    Expect(modelfileChatml.Contains("<|im_start|>system") && modelfileChatml.Contains("PARAMETER stop \"<|im_end|>\""),
        "ChatML 模板进 Modelfile");
    Expect(modelfileChatml.Contains("PARAMETER num_ctx 32768") && !modelfileChatml.Contains("PARAMETER num_ctx 32768.0"),
        "整数值参数不带小数点");
    var modelfileBuiltin = LocalLlmCatalog.BuildModelfile(builtin, ["/tmp/b.gguf", "/tmp/mm.gguf"]);
    Expect(modelfileBuiltin.Contains("FROM \"/tmp/b.gguf\"") && modelfileBuiltin.Contains("FROM \"/tmp/mm.gguf\""),
        "视觉档双 FROM(语言 + mmproj)");
    Expect(!modelfileBuiltin.Contains("TEMPLATE"), "builtin 档不写模板(沿用 GGUF 自带)");
    var rebuild = LocalLlmCatalog.BuildParameterModelfile(builtin);
    Expect(rebuild.StartsWith("FROM t-qwen3vl:4b") && rebuild.Contains("PARAMETER num_ctx 16384"),
        "参数重建模板 FROM 现有模型");

    // —— 参数匹配:/api/show 文本多空格容忍 ——
    Expect(LocalLlmCatalog.ParameterMatches("num_ctx              16384\ntemperature           0.7", "num_ctx", 16384),
        "参数匹配容忍多空格");
    Expect(!LocalLlmCatalog.ParameterMatches("num_ctx              4096", "num_ctx", 16384),
        "参数值不符判不匹配");

    // —— 文案工具 ——
    Expect(LocalLlmCatalog.ParameterText(32768) == "32768" && LocalLlmCatalog.ParameterText(0.7) == "0.7",
        "参数文本整数/小数");
    Expect(LocalLlmCatalog.BytesText(2_497_281_664) == "2.3 GB", "字节转 GB 文案");

    // —— 版本号提取 ——
    Expect(LocalLlmRuntime.ExtractVersion("ollama version is 0.40.19") == "v0.40.19", "版本号统一 v 前缀");
    Expect(LocalLlmRuntime.ExtractVersion("not-a-version") is null, "无版本返回 null");

    // —— 兜底与随包清单:缺文件也能拿到可用档位;内置兜底单档;仓库清单 5 档 ——
    var resilient = LocalLlmCatalog.Load(Path.Combine(Path.GetTempPath(),
        "cvideo-llm-missing-" + Guid.NewGuid().ToString("N") + ".json"));
    Expect(resilient.Options.Count >= 1 && resilient.DefaultModelId is not null,
        "清单缺失也能返回可用档位(随包或内置)");
    var fallback = LocalLlmCatalog.Fallback();
    Expect(fallback.Options.Count == 1 && fallback.DefaultModelId == fallback.Options[0].Id,
        "内置兜底单档可用");
    var bundled = LocalLlmCatalog.Load();
    Expect(bundled.Options.Count == 5 && bundled.DefaultModelId == "cvideo-qwen3vl:4b",
        "随包清单 5 档,默认 Qwen3-VL 4B");

    // —— zip 解压:正常条目落位;Zip Slip 条目必须被拒 ——
    var work = Path.Combine(Path.GetTempPath(), "cvideo-llm-zip-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(work, "src", "nested"));
    File.WriteAllText(Path.Combine(work, "src", "ollama.exe"), "bin");
    File.WriteAllText(Path.Combine(work, "src", "nested", "lib.dll"), "lib");
    var zipPath = Path.Combine(work, "rt.zip");
    ZipFile.CreateFromDirectory(Path.Combine(work, "src"), zipPath);
    var dest = Path.Combine(work, "runtime");
    LocalLlmRuntime.ExtractZip(zipPath, dest);
    Expect(File.Exists(Path.Combine(dest, "ollama.exe")) && File.Exists(Path.Combine(dest, "nested", "lib.dll")),
        "zip 解压保留目录结构");
    using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update))
    {
        archive.CreateEntry("../../evil.txt");
    }

    try
    {
        LocalLlmRuntime.ExtractZip(zipPath, dest);
        Expect(false, "Zip Slip 条目应被拒绝");
    }
    catch (LocalizedOperationException)
    {
        Expect(true, "Zip Slip 条目被拒绝");
    }

    Console.WriteLine("  本地语言模型:清单/Modelfile/参数匹配/兜底/zip 防护 断言全过");
}

async Task RunMcpChecks()
{
    // —— 令牌:64 位 hex ——
    var token = McpTokenGenerator.Generate();
    Expect(token.Length == 64 && token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
        "MCP 令牌为 64 字符 hex");
    Expect(McpTokenGenerator.Generate() != token, "令牌每次随机");

    // —— 客户端配置:HTTP 与 stdio 形态可解析、字段齐全 ——
    var httpConfig = McpClientConfigBuilder.BuildHttpConfig("http://127.0.0.1:17910/mcp/", "tok");
    using (var doc = System.Text.Json.JsonDocument.Parse(httpConfig))
    {
        var server = doc.RootElement.GetProperty("mcpServers").GetProperty("cvideo");
        Expect(server.GetProperty("url").GetString() == "http://127.0.0.1:17910/mcp/"
            && server.GetProperty("headers").GetProperty("Authorization").GetString() == "Bearer tok",
            "HTTP 客户端配置带 url 与 Bearer 头");
    }

    using (var doc = System.Text.Json.JsonDocument.Parse(
        McpClientConfigBuilder.BuildStdioConfig("http://127.0.0.1:17910/mcp/", "tok", @"C:\x\bridge.py")))
    {
        var server = doc.RootElement.GetProperty("mcpServers").GetProperty("cvideo");
        Expect(server.GetProperty("command").GetString() == "python"
            && server.GetProperty("args").EnumerateArray().Any(a => a.GetString() == @"C:\x\bridge.py")
            && server.GetProperty("env").GetProperty("CVIDEO_MCP_TOKEN").GetString() == "tok",
            "stdio 客户端配置带命令/参数/环境变量");
    }

    // —— 审计:内存环容量 + JSONL 落盘 ——
    var auditPath = Path.Combine(Path.GetTempPath(), $"cvideo-mcp-audit-{Guid.NewGuid():N}.jsonl");
    var audit = new McpOperationAuditService(auditPath);
    for (var i = 0; i < 103; i++)
    {
        audit.Record(new McpOperationRecord(DateTimeOffset.Now, $"tool_{i % 3}", $"目标{i}", "read",
            RequiresConfirmation: false, Confirmed: true, Succeeded: true));
    }

    Expect(audit.GetRecent().Count == 100, $"审计内存环封顶 100 条(实际 {audit.GetRecent().Count})");
    Expect(audit.GetRecent().First().Tool == "tool_0", "环淘汰最旧记录(记录 3 的工具名)");
    var auditLines = File.ReadAllLines(auditPath);
    Expect(auditLines.Length == 103, "审计 JSONL 全量落盘");
    using (var doc = System.Text.Json.JsonDocument.Parse(auditLines[^1]))
    {
        Expect(doc.RootElement.GetProperty("tool").GetString() == "tool_0", "审计 JSONL 可回读(末条 camelCase)");
    }

    // —— 目标摘要:取首个字符串参数(数组跳过),超长截断 ——
    var targetElement = System.Text.Json.JsonSerializer.SerializeToElement(
        new Dictionary<string, object?> { ["ids"] = new[] { "p1", "p2" }, ["note"] = "备注" });
    Expect(CVideoMcpToolDispatcher.DescribeTarget(targetElement) == "备注", "目标摘要取首个字符串参数");
    var longTarget = System.Text.Json.JsonSerializer.SerializeToElement(
        new Dictionary<string, object?> { ["text"] = new string('长', 200) });
    Expect(CVideoMcpToolDispatcher.DescribeTarget(longTarget).Length == 81
        && CVideoMcpToolDispatcher.DescribeTarget(longTarget).EndsWith("…"),
        "目标摘要超长截 80 字符加省略号");

    // —— 分发器:真库 + 真工具,确认门与审计闭环 ——
    var dir = Path.Combine(Path.GetTempPath(), "cvideo-mcp-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    var gallery = new GalleryDatabase(dir);
    var store = new MetadataStore(gallery);
    store.Initialize();
    File.WriteAllBytes(Path.Combine(dir, "a.png"), McpEncodePng(16, 12));
    new LibraryScanner().ScanAsync(dir, store).GetAwaiter().GetResult();
    var aiTools = new AiTools(store, dir, null, null, null, null, null);
    var dispatcherAudit = new McpOperationAuditService(
        Path.Combine(dir, "audit.jsonl"));

    // 图库未打开:管理工具可用,业务工具报错。
    var closedDispatcher = new CVideoMcpToolDispatcher(
        () => null, () => null, () => false, AllowAllConfirmationGate.Instance, dispatcherAudit);
    var closedCall = await closedDispatcher.CallToolAsync("cvideo_get_app_status", null);
    Expect(closedCall.IsError != true, "图库未开时状态工具可用");
    var closedBiz = await closedDispatcher.CallToolAsync("search_photos", null);
    var closedBizText = (closedBiz.Content[0] as TextContentBlock)?.Text ?? string.Empty;
    Expect(closedBiz.IsError == true && closedBizText.Contains("图库未打开"),
        "图库未开时业务工具明确报错");

    var openDispatcher = new CVideoMcpToolDispatcher(
        () => aiTools, () => dir, () => false, AllowAllConfirmationGate.Instance, dispatcherAudit);

    // 工具清单:77 件助手工具 + 2 件管理工具,schema 可解析。
    var toolList = openDispatcher.ListTools();
    Expect(toolList.Tools.Count == 87, $"工具清单 87 件(实际 {toolList.Tools.Count})");
    Expect(toolList.Tools.Any(t => t.Name == "search_photos")
        && toolList.Tools.Any(t => t.Name == "cvideo_get_operation_audit"),
        "清单含助手工具与管理工具");
    var listSchemaOk = toolList.Tools.All(t => t.InputSchema.ValueKind == JsonValueKind.Object);
    Expect(listSchemaOk, "清单 schema 全部为 object");

    // 管理工具直调。
    var statusCall = await openDispatcher.CallToolAsync("cvideo_get_app_status", null);
    using (var doc = System.Text.Json.JsonDocument.Parse((statusCall.Content[0] as TextContentBlock)!.Text))
    {
        Expect(doc.RootElement.GetProperty("app").GetString() == "cvideo"
            && doc.RootElement.GetProperty("libraryOpen").GetBoolean()
            && doc.RootElement.GetProperty("toolCount").GetInt32() == 87,
            "状态工具返回库与工具信息");
    }

    // 业务只读工具真跑一轮。
    var searchCall = await openDispatcher.CallToolAsync("search_photos",
        System.Text.Json.JsonSerializer.SerializeToElement(new { query = "", limit = 5 }));
    Expect(searchCall.IsError != true, "只读工具 search_photos 直通执行");

    // 未知工具与旧点分名归一。
    var unknown = await openDispatcher.CallToolAsync("no_such_tool", null);
    Expect(unknown.IsError == true, "未知工具报错不抛");
    var dotted = await openDispatcher.CallToolAsync("cvideo.get.app.status", null);
    Expect(dotted.IsError != true, "旧点分工具名归一后可调");

    // 写操作:确认开启 + 拒绝门 → 拒绝并审计;确认关闭 → 直通。
    var writeArgs = System.Text.Json.JsonSerializer.SerializeToElement(
        new Dictionary<string, object?> { ["name"] = "外部相簿" });
    var denyingDispatcher = new CVideoMcpToolDispatcher(
        () => aiTools, () => dir, () => true, DenyAllConfirmationGate.Instance, dispatcherAudit);
    var denied = await denyingDispatcher.CallToolAsync("create_album", writeArgs);
    Expect(denied.IsError == true, "拒绝门挡下写操作");
    var allowedWrite = await openDispatcher.CallToolAsync("create_album", writeArgs);
    Expect(allowedWrite.IsError != true, "确认关闭时写操作直通");

    // 审计闭环:拒绝与成功都有痕,确认标记正确。
    var recent = dispatcherAudit.GetRecent();
    var deniedRecord = recent.FirstOrDefault(r => r.Tool == "create_album" && !r.Succeeded);
    var allowedRecord = recent.FirstOrDefault(r => r.Tool == "create_album" && r.Succeeded);
    Expect(deniedRecord is { RequiresConfirmation: true, Confirmed: false }, "拒绝记录带未确认标记");
    Expect(allowedRecord is { RequiresConfirmation: true, Confirmed: true }, "放行记录带已确认标记");

    // —— 资源:状态资源可读,未知 URI 拒绝 ——
    var resources = await openDispatcher.ListResourcesAsync();
    Expect(resources.Resources.Any(r => r.Uri == "cvideo://library/status"), "资源清单含库状态");
    var resourceText = openDispatcher.ReadResource("cvideo://library/status");
    Expect(resourceText.Contents[0] is TextResourceContents { MimeType: "application/json" },
        "状态资源 JSON 形态");
    try
    {
        openDispatcher.ReadResource("cvideo://other");
        Expect(false, "未知资源应被拒绝");
    }
    catch (InvalidOperationException)
    {
        Expect(true, "未知资源被拒绝");
    }

    // —— 主机端到端:真 Kestrel + 真 SDK Streamable HTTP ——
    var port = FreePort();
    var hostConfig = new McpServerConfig(true, "127.0.0.1", port, "cvideo_mcp_test_token_0123456789abcdef", true);
    var host = new CVideoMcpServerHost(() => hostConfig, openDispatcher);
    await host.ApplySettingsAsync();
    Expect(host.IsRunning && host.StatusText.Contains($":{port}"), $"服务运行并监听 {port}");

    using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
    var (initStatus, initBody, session) = await McpPostAsync(http, hostConfig.Token!, "initialize", new Dictionary<string, object?>
    {
        ["protocolVersion"] = "2024-11-05",
        ["capabilities"] = new Dictionary<string, object?>(),
        ["clientInfo"] = new Dictionary<string, object?> { ["name"] = "Checks", ["version"] = "1.0" },
    });
    Expect(initStatus == 200 && session is { Length: > 0 }, "initialize 握手成功并分配会话");
    Expect(initBody.Contains("cvideo") && initBody.Contains("serverInfo"), "握手回 serverInfo.name=cvideo");

    var (listStatus, listBody, _) = await McpPostAsync(http, hostConfig.Token!, "tools/list", null, session);
    using (var doc = System.Text.Json.JsonDocument.Parse(ExtractSseJson(listBody)))
    {
        var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        Expect(listStatus == 200 && tools.EnumerateArray().Count() == 87, "tools/list 全量 87 件");
    }

    var (callStatus, callBody, _) = await McpPostAsync(http, hostConfig.Token!, "tools/call", new Dictionary<string, object?>
    {
        ["name"] = "cvideo_get_app_status",
        ["arguments"] = new Dictionary<string, object?>(),
    }, session);
    using (var doc = System.Text.Json.JsonDocument.Parse(ExtractSseJson(callBody)))
    {
        Expect(callStatus == 200
            && !doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean()
            && doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text")
                .GetString()!.Contains("cvideo"),
            "tools/call 往返带出状态 JSON");
    }

    var (resListStatus, resListBody, _) = await McpPostAsync(http, hostConfig.Token!, "resources/list", null, session);
    Expect(resListStatus == 200 && resListBody.Contains("cvideo://library/status"), "resources/list 含库状态");

    var (resReadStatus, resReadBody, _) = await McpPostAsync(http, hostConfig.Token!, "resources/read",
        new Dictionary<string, object?> { ["uri"] = "cvideo://library/status" }, session);
    Expect(resReadStatus == 200 && resReadBody.Contains("libraryOpen"), "resources/read 回库状态 JSON");

    // 鉴权:错令牌 401;规范要求的缺双 Accept 头 406。
    var (badStatus, _, _) = await McpPostAsync(http, "wrong_token_000000000000", "tools/list", null, session);
    Expect(badStatus == 401, "错令牌 401");
    var noAccept = new HttpRequestMessage(HttpMethod.Post, "/mcp/")
    {
        Content = new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"X","version":"1"}}}""",
            Encoding.UTF8, "application/json"),
    };
    noAccept.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", hostConfig.Token);
    var noAcceptResponse = await http.SendAsync(noAccept);
    Expect((int)noAcceptResponse.StatusCode == 406, "缺双 Accept 头 406");

    await host.StopAsync();
    Expect(!host.IsRunning, "停用后服务不再监听");

    var disabledHost = new CVideoMcpServerHost(
        () => new McpServerConfig(false, "127.0.0.1", FreePort(), "tok_tok_tok_tok_tok_tok_tok", true),
        openDispatcher);
    await disabledHost.ApplySettingsAsync();
    Expect(disabledHost.State == McpServerState.Stopped, "开关关闭保持已停止");

    Console.WriteLine("  MCP 服务:配置/审计/分发/确认门/主机端到端 断言全过");
}

/// <summary>找一个空闲回环端口(绑定后释放,存在极小竞态,测试场景足够)。</summary>
static int FreePort()
{
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    try
    {
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
    finally
    {
        listener.Stop();
    }
}

/// <summary>造一张最小 PNG(纯色),供扫描器识别为图片资产。</summary>
static byte[] McpEncodePng(int width, int height)
{
    using var bitmap = new SkiaSharp.SKBitmap(width, height);
    bitmap.Erase(SkiaSharp.SKColors.CornflowerBlue);
    using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 80);
    return data.ToArray();
}

/// <summary>POST 一条 JSON-RPC;带双 Accept 头与可选令牌/会话,回状态码、正文与会话 id。</summary>
static async Task<(int Status, string Body, string? Session)> McpPostAsync(
    HttpClient http, string token, string method, Dictionary<string, object?>? parameters, string? session = null)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp/");
    request.Headers.TryAddWithoutValidation("Accept", "application/json");
    request.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
    if (session is not null)
    {
        request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
    }

    var payload = new Dictionary<string, object?>
    {
        ["jsonrpc"] = "2.0",
        ["id"] = Guid.NewGuid().ToString("N"),
        ["method"] = method,
    };
    if (parameters is not null)
    {
        payload["params"] = parameters;
    }

    request.Content = new StringContent(
        System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
    using var response = await http.SendAsync(request);
    var body = await response.Content.ReadAsStringAsync();
    return ((int)response.StatusCode, body, response.Headers.TryGetValues("Mcp-Session-Id", out var values)
        ? values.FirstOrDefault()
        : null);
}

/// <summary>Streamable HTTP 以 SSE 帧回包时提取 data 行 JSON;纯 JSON 原样返回。</summary>
static string ExtractSseJson(string body)
{
    foreach (var line in body.Split('\n'))
    {
        var trimmed = line.TrimEnd('\r');
        if (trimmed.StartsWith("data:", StringComparison.Ordinal))
        {
            return trimmed["data:".Length..].Trim();
        }
    }

    return body;
}
