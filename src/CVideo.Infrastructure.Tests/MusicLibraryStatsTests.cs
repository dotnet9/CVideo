using CVideo.Infrastructure.Music;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>曲库统计(MusicDatabase.GetLibraryStats,音乐馆首页数据面):计数与字节聚合、空库零值。</summary>
public sealed class MusicLibraryStatsTests : IDisposable
{
    private readonly string _path;
    private readonly MusicDatabase _db;

    public MusicLibraryStatsTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"cvideo-stats-{Guid.NewGuid():N}.db");
        _db = new MusicDatabase(_path);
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
    public void Stats_CountsTracksAlbumsArtistsAndBytes()
    {
        _db.UpsertTracks(
        [
            new("a.mp3", "歌A", "歌手一", "专辑一", "歌手一", "", null, null, 180_000, 100, 0),
            new("b.mp3", "歌B", "歌手一", "专辑一", "歌手一", "", null, null, 200_000, 200, 0),
            new("c.mp3", "歌C", "歌手二", "专辑二", "歌手二", "", null, null, 190_000, 300, 0),
            new("d.mp3", "歌D", "", "", "", "", null, null, 10_000, 400, 0),
        ]);

        var (tracks, albums, artists, bytes) = _db.GetLibraryStats();

        Assert.Equal(4, tracks);
        Assert.Equal(2, albums); // 专辑一/专辑二;无标签行不计专辑
        Assert.Equal(2, artists);
        Assert.Equal(1000, bytes);
    }

    [Fact]
    public void Stats_EmptyLibrary_AllZero()
    {
        var stats = _db.GetLibraryStats();

        Assert.Equal(0, stats.Tracks);
        Assert.Equal(0, stats.Albums);
        Assert.Equal(0, stats.Artists);
        Assert.Equal(0, stats.TotalBytes);
    }
}
