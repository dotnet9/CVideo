using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Shell.Product;
using CVideo.Shell.ViewModels;
using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>
/// 内容源管理页:壳级工具页导航门控、三类源(CMS/网页/M3U)聚合、检测结论落行、移除必经确认。
/// 数据用临时库;检测只打本机回环的关闭端口(立即拒绝),测试不碰外网。
/// </summary>
public sealed class SourcesViewModelTests : IDisposable
{
    private readonly string _root;
    private readonly SettingsStore _settings;
    private readonly ShellProduct _product;

    public SourcesViewModelTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"cvideo-sources-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _settings = new SettingsStore(Path.Combine(_root, "settings.cvideo.json"));
        _product = ShellProductFileLoader.FromJson("""
            {
              "id": "cvideo", "brand": "CVideo", "chineseName": "包场",
              "windowTitle": "本地优先的影视库", "welcomeTagline": "整座影院,只放给你",
              "defaultModule": "home", "alwaysModules": ["home", "cinema", "netcinema"],
              "optionalModules": ["resources", "tv"], "accentHex": "#6A48E8", "defaultMcpPort": 17910
            }
            """);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ShellViewModel CreateVm() =>
        new(_product, new LibrarySessionFactory(_root), () => null!, _settings);

    private void SeedSources(ShellViewModel vm)
    {
        var session = vm.Session!;
        session.NetworkCinema.Initialize(); // 生产里建表在网络影院模块构造;测试直连库,先幂等建表
        session.Resources.AddSource("CMS 源", "https://a.example/api.php/provide/vod/");
        session.NetworkCinema.AddWebSource(
            "fofo", "FoFo影院", "https://www.fofo33.com", "UA", "https://www.fofo33.com/");
        session.TV.ImportPlaylist("演示列表", "http://x.example/list.m3u", "#EXTM3U\n#EXTINF:-1,CCTV1\nhttp://x.example/1");
    }

    [Fact]
    public void SourcesPage_NeedsLibrary_ButSkipsModuleToggle()
    {
        var vm = CreateVm();
        Assert.Equal("home", vm.CurrentModule);

        // 没开库:壳级工具页与业务模块一样要开库。
        vm.NavigateToAsync("sources").GetAwaiter().GetResult();
        Assert.False(vm.ShowSources);

        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        vm.NavigateToAsync("sources").GetAwaiter().GetResult();
        Assert.True(vm.ShowSources);
        Assert.Equal("sources", vm.CurrentModule);
    }

    [Fact]
    public void Refresh_AggregatesThreeSourceKindsWithStats()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        SeedSources(vm);
        var sources = vm.Sources;

        sources.Refresh();

        Assert.Equal(3, sources.Rows.Count);
        Assert.Equal(2, sources.MediaSourceCount);
        Assert.Equal(1, sources.TvListCount);
        Assert.Equal(0, sources.OkCount); // 没检测过:如实为 0
        Assert.Equal(["CMS", "WEB", "M3U"], sources.Rows.Select(r => r.KindLabel).ToArray());
        Assert.All(sources.Rows, r => Assert.False(r.IsProbed));
    }

    [Fact]
    public async Task ProbeRow_LandsFailureOnClosedLoopbackPort()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        var session = vm.Session!;
        session.TV.ImportPlaylist("坏列表", "http://127.0.0.1:9/list.m3u", "#EXTM3U\n#EXTINF:-1,CCTV1\nhttp://127.0.0.1:9/1");
        var sources = vm.Sources;
        sources.Refresh();
        var row = Assert.Single(sources.Rows);

        await sources.ProbeRowCommand.ExecuteAsync(row);

        Assert.True(row.IsProbed);
        Assert.False(row.IsOk);
        Assert.Contains("失败", row.StatusText);
        Assert.False(sources.OkCount > 0);
    }

    [Fact]
    public async Task RemoveRow_RequiresConfirmation_EvenWithoutHostWindow()
    {
        // 无宿主窗口时确认弹窗按取消算:绝不静默删源(测试环境没有 MainWindow)。
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        SeedSources(vm);
        var sources = vm.Sources;
        sources.Refresh();
        var row = sources.Rows[0];

        await sources.RemoveRowCommand.ExecuteAsync(row);

        Assert.Equal(3, sources.Rows.Count);
        Assert.Equal(3, vm.Session!.Resources.GetSources().Count
            + vm.Session.NetworkCinema.GetWebSources().Count
            + vm.Session.TV.GetPlaylists().Count);
    }

    [Fact]
    public void Refresh_MirrorsDirectDatabaseDeletes()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        SeedSources(vm);
        var sources = vm.Sources;
        sources.Refresh();
        var cmsId = vm.Session!.Resources.GetSources()[0].Id;

        vm.Session.Resources.DeleteSource(cmsId);
        sources.Refresh();

        Assert.Equal(2, sources.Rows.Count);
        Assert.DoesNotContain(sources.Rows, r => r.KindCode == "cms");
    }
}
