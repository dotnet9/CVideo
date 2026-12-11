using CVideo.Infrastructure.Music;
using Microsoft.Data.Sqlite;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>曲库封面列:upsert 往返、旧库缺列迁移、专辑封面聚合(MAX 非空)。</summary>
public sealed class MusicDatabaseCoverTests : IDisposable
{
    private readonly string _path;

    public MusicDatabaseCoverTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"cvideo-cover-{Guid.NewGuid():N}.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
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

    private static MusicTrack Track(string path, string title, string album, string coverPath = "") =>
        new(path, title, "歌手", album, "歌手", "", null, null, 180_000, 1024, 0, CoverPath: coverPath);

    [Fact]
    public void CoverPath_RoundTrip()
    {
        var db = new MusicDatabase(_path);
        db.UpsertTracks(
        [
            Track("a.mp3", "歌A", "专辑一", @"E:\lib\CoverCache\aa.jpg"),
            Track("b.mp3", "歌B", "专辑一", @"E:\lib\CoverCache\aa.jpg"),
            Track("c.mp3", "歌C", "专辑二"), // 无封面
        ]);

        var tracks = db.GetAllTracks();
        Assert.All(tracks.Where(t => t.Title != "歌C"), t => Assert.EndsWith("aa.jpg", t.CoverPath));
        Assert.Equal(string.Empty, tracks.Single(t => t.Title == "歌C").CoverPath);
    }

    [Fact]
    public void LegacyTracksTable_WithoutCoverColumn_Migrates()
    {
        // 预建旧结构(tracks 无 cover_path),模拟升级前库;EnsureSchema 补列后正常读写。
        using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE tracks (
                    file_path TEXT PRIMARY KEY, title TEXT, artist TEXT, album TEXT,
                    album_artist TEXT, genre TEXT, year INTEGER, track_number INTEGER,
                    duration_ms INTEGER, file_size INTEGER, added_at INTEGER,
                    favorite INTEGER NOT NULL DEFAULT 0, play_count INTEGER NOT NULL DEFAULT 0,
                    last_played REAL
                );
                """;
            command.ExecuteNonQuery();
        }

        var db = new MusicDatabase(_path);
        db.UpsertTracks([Track("old.mp3", "老歌", "老专辑", @"E:\lib\CoverCache\x.jpg")]);
        Assert.EndsWith("x.jpg", db.GetAllTracks().Single().CoverPath);
    }

    [Fact]
    public void GetAlbums_AggregatesFirstNonEmptyCover()
    {
        var db = new MusicDatabase(_path);
        db.UpsertTracks(
        [
            Track("a.mp3", "歌A", "专辑一", ""), // 空封面
            Track("b.mp3", "歌B", "专辑一", @"E:\lib\CoverCache\bb.jpg"),
            Track("c.mp3", "歌C", "专辑二", @"E:\lib\CoverCache\cc.jpg"),
        ]);

        var albums = db.GetAlbums();
        Assert.Equal(2, albums.Count);
        Assert.EndsWith("bb.jpg", albums.Single(a => a.Album == "专辑一").CoverPath); // MAX 取到非空
        Assert.EndsWith("cc.jpg", albums.Single(a => a.Album == "专辑二").CoverPath);
    }
}
