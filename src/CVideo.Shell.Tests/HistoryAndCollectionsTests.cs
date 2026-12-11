using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Shell.Product;
using CVideo.Shell.ViewModels;
using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>
/// 观看历史与收藏/追剧聚合:历史库按来源键去重、进度同步、清空;聚合页只收各库真实标记。
/// 临时库跑,不碰外网。
/// </summary>
public sealed class HistoryAndCollectionsTests : IDisposable
{
    private readonly string _root;
    private readonly SettingsStore _settings;
    private readonly ShellProduct _product;

    public HistoryAndCollectionsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"cvideo-hist-{Guid.NewGuid():N}");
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

    [Fact]
    public void HistoryStore_DedupsBySource_AndSyncsPosition()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        var history = vm.History!;

        history.Record("夜车", "local", @"C:\films\夜车.mkv");
        history.Record("夜车", "local", @"C:\films\夜车.mkv"); // 同来源键:仍一行
        history.UpdatePosition(@"C:\films\夜车.mkv", 600_000, 5_400_000);
        history.Record("新闻联播", "live", "http://tv.example/cctv1.m3u8");

        var rows = history.List();
        Assert.Equal(2, rows.Count);
        var movie = Assert.Single(rows, r => r.Kind == "local");
        Assert.Equal(600_000, movie.PositionMs);
        Assert.Equal(5_400_000, movie.DurationMs);
        Assert.Equal("夜车", movie.Title);

        history.Delete("http://tv.example/cctv1.m3u8");
        Assert.Single(history.List());
        history.Clear();
        Assert.Empty(history.List());
    }

    [Fact]
    public void HistoryPage_RefreshMirrorsStore_AndSkipsModuleToggle()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        vm.History!.Record("夜车", "local", @"C:\films\夜车.mkv");

        vm.NavigateToAsync("history").GetAwaiter().GetResult(); // history 不在模块清单里,工具页应放行
        Assert.True(vm.ShowHistory);
        Assert.Single(vm.HistoryPage.Rows);

        vm.HistoryPage.RemoveCommand.Execute(vm.HistoryPage.Rows[0]);
        Assert.Empty(vm.HistoryPage.Rows);
        Assert.Empty(vm.History.List());
    }

    [Fact]
    public void Favorites_AggregatesCinemaResourceAndTv()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        var session = vm.Session!;
        session.NetworkCinema.Initialize();
        var favoritePath = ImportFilm(vm, "夜车.2007.mkv", favorite: true);
        ImportFilm(vm, "海边的散步.2019.mkv", favorite: false);
        session.Resources.AddSource("资源站", "https://a.example/api.php/provide/vod/");
        var sourceId = session.Resources.GetSources()[0].Id;
        session.Resources.AddBookmark(sourceId, "资源站", 42, "流浪地球", null, "科幻");
        session.TV.ImportPlaylist("演示列表", "http://x.example/list.m3u",
            "#EXTM3U\n#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"央视\",CCTV1\nhttp://x.example/1");
        var channel = session.TV.GetChannels(session.TV.GetPlaylists()[0].Id)[0];
        session.TV.SetFavorite(channel.Id, true);

        vm.NavigateToAsync("favorites").GetAwaiter().GetResult();
        var favorites = vm.Favorites;
        favorites.Refresh();

        Assert.Equal(3, favorites.Rows.Count);
        Assert.Contains(favorites.Rows, r => r.ModuleKey == "cinema" && r.Payload == favoritePath);
        Assert.Contains(favorites.Rows, r => r.Title == "流浪地球");
        Assert.Contains(favorites.Rows, r => r.Title == "CCTV1");
        // 未收藏的影片不得混进来
        Assert.DoesNotContain(favorites.Rows, r => r.Payload!.Contains("海边的散步"));
    }

    [Fact]
    public void Following_AggregatesNetCinemaFollowsAndWantedSeries()
    {
        var vm = CreateVm();
        vm.OpenLibraryAsync(_root).GetAwaiter().GetResult();
        var session = vm.Session!;
        session.NetworkCinema.Initialize();
        session.NetworkCinema.SetFollow("流浪地球", "流浪地球", true);
        var wantedPath = ImportFilm(vm, "漫长的季节 S01E01.mkv", favorite: false, want: true);
        ImportFilm(vm, "夜车.2007.mkv", favorite: false, want: false);

        vm.NavigateToAsync("following").GetAwaiter().GetResult();
        var following = vm.Following;
        following.Refresh();

        Assert.Equal(2, following.Rows.Count);
        Assert.Contains(following.Rows, r => r.Title == "流浪地球" && r.ModuleKey == "netcinema");
        Assert.Contains(following.Rows, r => r.ModuleKey == "cinema" && r.Payload == wantedPath);
    }

    /// <summary>造真实临时文件走 ImportFolder 入库(影院库没有直插面),返回库内文件路径。</summary>
    private string ImportFilm(ShellViewModel vm, string fileName, bool favorite, bool want = false)
    {
        var films = Path.Combine(_root, $"films-{Guid.NewGuid():N}");
        Directory.CreateDirectory(films);
        var path = Path.Combine(films, fileName);
        File.WriteAllBytes(path, new byte[64]);
        var imported = vm.Session!.Cinema.ImportFolder(films);
        Assert.True(imported > 0, $"导入失败:{fileName}");
        var stored = vm.Session.Cinema.GetAll().Single(m => m.FilePath == path);
        if (favorite)
        {
            vm.Session.Cinema.SetFavorite(path, true);
        }

        if (want)
        {
            vm.Session.Cinema.SetWant(path, true);
        }

        return stored.FilePath;
    }
}
