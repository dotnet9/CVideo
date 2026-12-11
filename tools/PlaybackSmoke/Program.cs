using AwAUI;
using AwAUI.Desktop;
using AwAUI.Media.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Playback;
using CVideo.Playback.AwMedia;

// 播放双内核实播冒烟:一个真窗口并排两个 <Video>(左=MF 直读,右=libvlc 子 HWND),
// 同一路本地 mp4 同时起播,10 秒内断言两路都 Playing 且进度 > 500ms。
// 用法:dotnet run --project tools/PlaybackSmoke -- <视频路径>
if (args.Length == 0 || !File.Exists(args[0]))
{
    Console.WriteLine("用法:dotnet run --project tools/PlaybackSmoke -- <视频路径>");
    return 2;
}

var videoPath = Path.GetFullPath(args[0]);
return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseSoftwareRenderer()
    .UseDefaultTextEngine()
    // MF 直读显式注册 Windows 后端(见 CVideo.App/Program.cs 同注);VLC 由 VlcMediaBackend 显式注入。
    .UseMedia(o => o.CustomBackend = new AwAUI.Media.Win32.Win32MediaBackend())
    .Run<SmokeApp>([videoPath]);

public sealed class SmokeApp : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
        {
            return;
        }

        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.MainWindow = new Window(new WindowOptions
        {
            Title = "Playback Smoke",
            Size = new Size(800, 460),
        })
        {
            Content = new SmokeHost((string)desktop.Args[0]),
        };
    }
}

public sealed class SmokeHost : Component
{
    private readonly MediaControllerSession _mf;
    private readonly MediaControllerSession _vlc;

    public SmokeHost(string videoPath)
    {
        var uri = new Uri(videoPath);
        // MF 直读:默认注册表后端;应用侧字幕 cue 开启(直读会话的标准形态)。
        _mf = new MediaControllerSession();
        // VLC:显式 libvlc 后端(共享核心),slave 字幕内渲染。
        _vlc = new MediaControllerSession(PlaybackRouter.VlcBackend, useAppSubtitles: false);
        _mf.Play(uri);
        _vlc.Play(uri);
        _ = WatchAsync();
    }

    protected override Node Build() => new Div
    {
        Style = "display:flex;flex-direction:row;width:100%;height:100%;background:#0a0a0a;",
        Children =
        [
            new AwAUI.Media.Video
            {
                Controller = _mf.Controller,
                Backend = _mf.ExplicitBackend,
                Style = "flex:1;min-width:0;height:100%;background:#000;",
            },
            new AwAUI.Media.Video
            {
                Controller = _vlc.Controller,
                Backend = _vlc.ExplicitBackend,
                Style = "flex:1;min-width:0;height:100%;background:#000;",
            },
        ],
    };

    private async Task WatchAsync()
    {
        var (mfOk, vlcOk) = (false, false);
        for (var waited = 0; waited < 12_000; waited += 500)
        {
            await Task.Delay(500);
            if (!mfOk && _mf.IsPlaying && _mf.TimeMs > 500)
            {
                mfOk = true;
                Console.WriteLine($"MF   :Playing ✓ (pos={_mf.TimeMs}ms, engine={_mf.EngineName})");
            }

            if (!vlcOk && _vlc.IsPlaying && _vlc.TimeMs > 500)
            {
                vlcOk = true;
                Console.WriteLine($"VLC  :Playing ✓ (pos={_vlc.TimeMs}ms, engine={_vlc.EngineName})");
            }

            if (mfOk && vlcOk)
            {
                break;
            }
        }

        if (!mfOk)
        {
            Console.WriteLine($"MF   :未进入播放 ✗ (state={_mf.Controller.State}, err={_mf.Controller.LastErrorMessage})");
        }

        if (!vlcOk)
        {
            Console.WriteLine($"VLC  :未进入播放 ✗ (state={_vlc.Controller.State}, err={_vlc.Controller.LastErrorMessage})");
        }

        var ok = mfOk && vlcOk;
        Console.WriteLine(ok ? "PlaybackSmoke:双内核全部通过 ✓" : "PlaybackSmoke:存在失败项 ✗");
        Environment.Exit(ok ? 0 : 1);
    }
}
