using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Music;
using CVideo.Infrastructure.Platform;
using System.Text.Json;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>音乐 AI 工具(M93):歌单三件套与在线连播的分发行为、欢迎案例可达成性。</summary>
public sealed class AiToolsMusicToolsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly MusicDatabase _db;
    private readonly AiTools _tools;

    public AiToolsMusicToolsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"cvideo-aitools-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "library.db");
        _db = new MusicDatabase(_dbPath);
        _tools = new AiTools(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery"))), _dir, music: _db);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void SeedTracks()
    {
        _db.UpsertTracks(
        [
            new("a.mp3", "歌A", "歌手一", "专辑一", "歌手一", "", null, null, 180_000, 1, 0),
            new("b.mp3", "歌B", "歌手一", "专辑一", "歌手一", "", null, null, 200_000, 1, 0),
            new("c.mp3", "歌C", "歌手二", "专辑二", "歌手二", "", null, null, 190_000, 1, 0),
        ]);
        _db.BumpPlay("a.mp3");
        _db.BumpPlay("a.mp3");
        _db.BumpPlay("b.mp3");
    }

    private JsonElement Args(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public async Task ListPlaylists_ReturnsSeededPlaylists()
    {
        _db.CreatePlaylist("通勤");
        _db.CreatePlaylist("夜听");

        var result = await _tools.DispatchAsync("list_music_playlists", "{}");

        Assert.Contains("通勤", result);
        Assert.Contains("夜听", result);
        Assert.Contains("\"total\":2", result);
    }

    [Fact]
    public async Task CreatePlaylist_FillsFromMostPlayed()
    {
        SeedTracks();

        var result = await _tools.DispatchAsync("create_playlist",
            Args("""{"name":"AI 精选","from":"most-played","limit":10}""").ToString());

        Assert.DoesNotContain("\"error\"", result);
        var playlists = _db.GetPlaylists();
        Assert.Single(playlists);
        Assert.Equal("AI 精选", playlists[0].Name);
        Assert.Equal(2, playlists[0].TrackCount); // 只有播过 a/b 进最常听
        var tracks = _db.GetPlaylistTracks(playlists[0].Id);
        Assert.Contains(tracks, t => t.Title == "歌A");
    }

    [Fact]
    public async Task CreatePlaylist_DuplicateName_FailsReadable()
    {
        _db.CreatePlaylist("我的歌单");

        var result = await _tools.DispatchAsync("create_playlist",
            Args("""{"name":"我的歌单"}""").ToString());

        Assert.Contains("error", result);
        Assert.Contains("已存在", result);
    }

    [Fact]
    public async Task AddTrackToPlaylist_AddsMatchedTracks()
    {
        SeedTracks();
        _db.CreatePlaylist("歌单甲");

        var result = await _tools.DispatchAsync("add_track_to_playlist",
            Args("""{"query":"歌手二","name":"歌单甲"}""").ToString());

        Assert.DoesNotContain("\"error\"", result);
        Assert.Single(_db.GetPlaylistTracks(_db.GetPlaylists()[0].Id));
    }

    [Fact]
    public async Task PlayOnlineMusic_WithoutSource_GivesReadableError()
    {
        var result = await _tools.DispatchAsync("play_online_music",
            Args("""{"query":"日落大道"}""").ToString());

        Assert.Contains("error", result);
        Assert.Contains("搜歌音源", result);
    }

    [Fact]
    public async Task QueueTools_InfoAndSkip_ViaDelegates()
    {
        string? skipped = null;
        var tools = new AiTools(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery3"))), _dir,
            queueInfo: () => "队列 2 首,当前第 1 首",
            queueNext: () => { skipped = "next"; return Task.FromResult("已切到下一首:歌B"); },
            queuePrevious: () => Task.FromResult("已切到上一首:歌A"));

        var info = await tools.DispatchAsync("queue_info", "{}");
        Assert.Contains("队列 2 首", info);

        var next = await tools.DispatchAsync("queue_next", "{}");
        Assert.Equal("next", skipped);
        Assert.Contains("已切到下一首", next);

        var prev = await tools.DispatchAsync("queue_previous", "{}");
        Assert.Contains("已切到上一首", prev);
    }

    [Fact]
    public async Task QueueTools_WithoutDelegates_GiveReadableError()
    {
        var tools = new AiTools(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery4"))), _dir);

        var info = await tools.DispatchAsync("queue_info", "{}");
        Assert.Contains("未就绪", info);

        var next = await tools.DispatchAsync("queue_next", "{}");
        Assert.Contains("未就绪", next);
    }

    [Fact]
    public async Task PlayMusic_WithQueueDelegate_PlaysWholeList()
    {
        SeedTracks();
        string? received = null;
        var tools = new AiTools(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery2"))), _dir,
            music: _db,
            playLocalQueue: query =>
            {
                received = query;
                return Task.FromResult<string?>($"本地命中 2 首,从「歌A」起播整列连播");
            });

        var result = await tools.DispatchAsync("play_music",
            Args("""{"query":"歌A"}""").ToString());

        Assert.Equal("歌A", received);
        Assert.Contains("queue", result);
        Assert.Contains("连播", result);
    }

    private AiTools ExactPlayTools(Action<IReadOnlyList<string>, string> onPlay) =>
        new(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery-exact-" + Guid.NewGuid().ToString("N")))), _dir,
            music: _db,
            playExactQueue: (files, start) =>
            {
                onPlay(files, start);
                return Task.CompletedTask;
            });

    [Fact]
    public async Task PlayMusic_WithFile_PlaysTheWholeColumn_StartingThere()
    {
        SeedTracks();
        List<string>? queue = null;
        string? start = null;
        var tools = ExactPlayTools((files, file) => { queue = [.. files]; start = file; });

        var result = await tools.DispatchAsync("play_music",
            Args("""{"file":"b.mp3","queue":["a.mp3","b.mp3","c.mp3"]}""").ToString());

        Assert.DoesNotContain("\"error\"", result);
        Assert.Equal(["a.mp3", "b.mp3", "c.mp3"], queue); // 整列按给定顺序入队,不是把点的那首挪到最前
        Assert.Equal("b.mp3", start);
        Assert.Contains("\"played\":\"歌B\"", result);
        Assert.Contains("\"queued\":3", result);
    }

    [Fact]
    public async Task PlayMusic_WithFileOnly_QueuesJustThatTrack()
    {
        SeedTracks();
        List<string>? queue = null;
        string? start = null;
        var tools = ExactPlayTools((files, file) => { queue = [.. files]; start = file; });

        var result = await tools.DispatchAsync("play_music", Args("""{"file":"c.mp3"}""").ToString());

        Assert.DoesNotContain("\"error\"", result);
        Assert.Equal(["c.mp3"], queue);
        Assert.Equal("c.mp3", start);
        Assert.Contains("\"played\":\"歌C\"", result);
    }

    [Fact]
    public async Task PlayMusic_QueueSkipsUnknownAndDuplicatePaths_AndPutsTheFileFirstWhenItIsNotListed()
    {
        SeedTracks();
        List<string>? queue = null;
        string? start = null;
        var tools = ExactPlayTools((files, file) => { queue = [.. files]; start = file; });

        var result = await tools.DispatchAsync("play_music",
            Args("""{"file":"b.mp3","queue":["c.mp3","zzz.mp3","c.mp3"]}""").ToString());

        Assert.DoesNotContain("\"error\"", result);
        Assert.Equal(["b.mp3", "c.mp3"], queue);
        Assert.Equal("b.mp3", start);
    }

    [Fact]
    public async Task PlayMusic_WithUnknownFile_SaysSo_AndPlaysNothing()
    {
        SeedTracks();
        var plays = 0;
        var tools = new AiTools(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery-unknown"))), _dir,
            music: _db,
            playFile: (_, _) => plays++,
            playExactQueue: (_, _) => { plays++; return Task.CompletedTask; });

        var result = await tools.DispatchAsync("play_music", Args("""{"file":"nope.mp3"}""").ToString());

        Assert.Contains("\"error\"", result);
        Assert.Contains("nope.mp3", result);
        Assert.Equal(0, plays);
    }

    [Fact]
    public async Task PlayMusic_WithoutQueueDelegate_FallsBackToPlayingJustThatFile()
    {
        SeedTracks();
        (string Title, string Path)? played = null;
        var tools = new AiTools(new MetadataStore(new GalleryDatabase(Path.Combine(_dir, "gallery-single"))), _dir,
            music: _db,
            playFile: (title, path) => played = (title, path));

        var result = await tools.DispatchAsync("play_music", Args("""{"file":"a.mp3"}""").ToString());

        Assert.DoesNotContain("\"error\"", result);
        Assert.Equal(("歌A", "a.mp3"), played);
    }

    [Fact]
    public async Task PlayMusic_WithNeitherQueryNorFile_GivesReadableError()
    {
        var result = await _tools.DispatchAsync("play_music", "{}");

        Assert.Contains("\"error\"", result);
        Assert.Contains("至少给一个", result);
    }
}
