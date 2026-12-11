using CVideo.Infrastructure.Music;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>歌单 CRUD:建/删/重命名、加歌幂等与顺序、移歌、级联清理、封面聚合。</summary>
public sealed class MusicPlaylistTests : IDisposable
{
    private readonly string _path;
    private readonly MusicDatabase _db;

    public MusicPlaylistTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"cvideo-playlist-{Guid.NewGuid():N}.db");
        _db = new MusicDatabase(_path);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (IOException)
        {
        }
    }

    private void SeedTracks()
    {
        _db.UpsertTracks(
        [
            new("a.mp3", "歌A", "歌手", "专辑", "歌手", "", null, null, 180_000, 1, 0),
            new("b.mp3", "歌B", "歌手", "专辑", "歌手", "", null, null, 180_000, 1, 0),
            new("c.mp3", "歌C", "歌手", "专辑", "歌手", "", null, null, 180_000, 1, 0, CoverPath: @"E:\c\cc.jpg"),
        ]);
    }

    [Fact]
    public void Create_Rename_Delete_RoundTrip()
    {
        var created = _db.CreatePlaylist("我的最爱");
        Assert.Equal("我的最爱", created.Name);

        _db.RenamePlaylist(created.Id, "改名后");
        var renamed = _db.GetPlaylists().Single();
        Assert.Equal("改名后", renamed.Name);

        Assert.Equal(1, _db.DeletePlaylist(created.Id));
        Assert.Empty(_db.GetPlaylists());
    }

    [Fact]
    public void AddTracks_IdempotentAndOrdered()
    {
        SeedTracks();
        var playlist = _db.CreatePlaylist("顺序单");
        _db.AddTracksToPlaylist(playlist.Id, ["b.mp3", "a.mp3"]);
        _db.AddTracksToPlaylist(playlist.Id, ["a.mp3"]); // 重复加入:幂等不重复

        Assert.Equal(2, _db.GetPlaylistTracks(playlist.Id).Count);
        Assert.Equal(["b.mp3", "a.mp3"], _db.GetPlaylistTracks(playlist.Id).Select(t => t.FilePath));

        _db.AddTracksToPlaylist(playlist.Id, ["c.mp3"]); // 追加到尾部
        Assert.Equal("c.mp3", _db.GetPlaylistTracks(playlist.Id).Last().FilePath);
    }

    [Fact]
    public void RemoveTrack_FromPlaylist()
    {
        SeedTracks();
        var playlist = _db.CreatePlaylist("单");
        _db.AddTracksToPlaylist(playlist.Id, ["a.mp3", "b.mp3"]);

        _db.RemoveTrackFromPlaylist(playlist.Id, "a.mp3");
        Assert.Equal(["b.mp3"], _db.GetPlaylistTracks(playlist.Id).Select(t => t.FilePath));
    }

    [Fact]
    public void DeletePlaylist_CascadesMembership()
    {
        SeedTracks();
        var playlist = _db.CreatePlaylist("将删");
        _db.AddTracksToPlaylist(playlist.Id, ["a.mp3"]);

        _db.DeletePlaylist(playlist.Id);
        Assert.Empty(_db.GetPlaylists());
        // 新建同 id 不会复活旧收录(AUTOINCREMENT 不复用 id;即便复用,关联已物理删除)。
        var fresh = _db.CreatePlaylist("新单");
        Assert.Empty(_db.GetPlaylistTracks(fresh.Id));
    }

    [Fact]
    public void GetPlaylists_AggregatesCountAndCover()
    {
        SeedTracks();
        var withCover = _db.CreatePlaylist("有封面");
        _db.AddTracksToPlaylist(withCover.Id, ["a.mp3", "c.mp3"]);
        var empty = _db.CreatePlaylist("空歌单");

        var playlists = _db.GetPlaylists();
        Assert.Equal(2, playlists.Count);
        Assert.Equal(2, playlists.Single(p => p.Id == withCover.Id).TrackCount);
        Assert.EndsWith("cc.jpg", playlists.Single(p => p.Id == withCover.Id).CoverPath);
        Assert.Equal(0, playlists.Single(p => p.Id == empty.Id).TrackCount);
        Assert.Equal(string.Empty, playlists.Single(p => p.Id == empty.Id).CoverPath);
    }
}

/// <summary>歌单曲目排序(M100):与相邻行交换 position,越界无害。</summary>
public sealed class PlaylistMoveTests : IDisposable
{
    private readonly string _path;
    private readonly MusicDatabase _db;

    public PlaylistMoveTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"cvideo-move-{Guid.NewGuid():N}.db");
        _db = new MusicDatabase(_path);
        // GetPlaylistTracks 与 tracks 表 JOIN:排序测试也要先有曲目行。
        _db.UpsertTracks(
        [
            new("a.mp3", "歌A", "歌手", "专辑", "歌手", "", null, null, 180_000, 1, 0),
            new("b.mp3", "歌B", "歌手", "专辑", "歌手", "", null, null, 200_000, 1, 0),
            new("c.mp3", "歌C", "歌手", "专辑", "歌手", "", null, null, 190_000, 1, 0),
        ]);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void MoveDown_SwapsWithNeighbor_AndPersists()
    {
        var playlist = _db.CreatePlaylist("排序歌单");
        _db.AddTracksToPlaylist(playlist.Id, ["a.mp3", "b.mp3", "c.mp3"]);

        Assert.True(_db.MovePlaylistTrack(playlist.Id, "a.mp3", +1));

        var order = _db.GetPlaylistTracks(playlist.Id).Select(t => t.FilePath).ToList();
        Assert.Equal(["b.mp3", "a.mp3", "c.mp3"], order);
    }

    [Fact]
    public void MoveUp_AndBoundary_AreSafe()
    {
        var playlist = _db.CreatePlaylist("边界歌单");
        _db.AddTracksToPlaylist(playlist.Id, ["a.mp3", "b.mp3"]);

        Assert.False(_db.MovePlaylistTrack(playlist.Id, "a.mp3", -1)); // 已在首位
        Assert.True(_db.MovePlaylistTrack(playlist.Id, "b.mp3", -1));
        Assert.Equal(["b.mp3", "a.mp3"], _db.GetPlaylistTracks(playlist.Id).Select(t => t.FilePath).ToList());
    }
}

/// <summary>播放历史明细(M105):BumpPlay 同步记明细,近 N 天计数口径。</summary>
public sealed class PlayHistoryTests : IDisposable
{
    private readonly string _path;
    private readonly MusicDatabase _db;

    public PlayHistoryTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"cvideo-history-{Guid.NewGuid():N}.db");
        _db = new MusicDatabase(_path);
        _db.UpsertTracks(
        [
            new("a.mp3", "歌A", "歌手", "专辑", "歌手", "", null, null, 180_000, 1, 0),
            new("b.mp3", "歌B", "歌手", "专辑", "歌手", "", null, null, 200_000, 1, 0),
        ]);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void BumpPlay_WritesHistoryDetail_AndCounts()
    {
        _db.BumpPlay("a.mp3");
        _db.BumpPlay("a.mp3");
        _db.BumpPlay("b.mp3");

        Assert.Equal(3, _db.CountPlayHistory(7)); // 三次播放都记明细

        var detail = _db.GetPlayHistory(7);
        Assert.Equal(3, detail.Count);
        Assert.Equal("b.mp3", detail[0].FilePath); // 最新在前
    }

    [Fact]
    public void EmptyHistory_CountsZero()
    {
        Assert.Equal(0, _db.CountPlayHistory(7));
        Assert.Empty(_db.GetPlayHistory(7));
    }

    [Fact]
    public void MostPlayed_CountFirst_ThenTheLatestPlayAmongEquals()
    {
        _db.BumpPlay("a.mp3"); // 先播 a
        _db.BumpPlay("b.mp3"); // 再播 b:同次数,后播的在前(与两下是否落在同一秒无关)
        _db.BumpPlay("a.mp3"); // a 两次:次数优先

        Assert.Equal(["a.mp3", "b.mp3"], _db.GetMostPlayed().Select(t => t.FilePath).ToList());
    }

    [Fact]
    public void MostPlayed_EqualCounts_WithinTheSameSecond_AreOrderedByPlayDetail()
    {
        _db.BumpPlay("a.mp3");
        _db.BumpPlay("b.mp3");

        // last_played 只精确到秒:这两下几乎总在同一秒,先后只能靠播放明细的自增 id 定(存量缺陷:此前由扫表顺序决定,偶尔翻过来)
        Assert.Equal(["b.mp3", "a.mp3"], _db.GetMostPlayed().Select(t => t.FilePath).ToList());
    }
}
