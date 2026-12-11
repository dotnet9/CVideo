using CVideo.Content.Cinema;
using CVideo.Infrastructure.Cinema;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 海报手动挑选锁定(M50):override 入库 + artwork_locked 置位;
/// 锁定后 TMDB 匹配写回不再覆写海报/背景;解锁后恢复可覆写;EffectivePoster 手动优先。
/// </summary>
public sealed class CinemaPosterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cvideo-poster-tests", Guid.NewGuid().ToString("N"));
    private readonly CinemaDatabase _db;

    public CinemaPosterTests()
    {
        Directory.CreateDirectory(_root);
        _db = new CinemaDatabase(Path.Combine(_root, "cinema.db"));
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

    private void InsertMovie(string path, string title)
    {
        // ImportFolder 只认盘上真实文件;占位字节即可入档。
        var fullPath = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "placeholder video bytes");
        _db.ImportFolder(_root);
    }

    private string Full(string path) => Path.Combine(_root, path);

    private CinemaMovie? Get(string path) =>
        _db.GetAll().FirstOrDefault(m => m.FilePath.EndsWith(path, StringComparison.Ordinal));

    private void SaveMatch(string filePath)
    {
        var detail = new TmdbMovieDetail(
            42, "TMDB 标题", null, "TMDB 简介", "tmdb-poster.jpg", "tmdb-backdrop.jpg",
            "2024-01-01", 7.5, ["科幻", "灾难"], 120,
            ["郭帆"], [new TmdbCastMember("吴京", "刘培强")], null);
        _db.SaveMatch(filePath, detail, 42);
    }

    [Fact]
    public void Override_RoundTrips_And_Locks()
    {
        InsertMovie("a.mkv", "测试影片");
        _db.SetPosterOverride(Full("a.mkv"), @"C:\data\posters\x.jpg");

        var entry = Get("a.mkv");
        Assert.Equal(@"C:\data\posters\x.jpg", entry!.PosterOverride);
        Assert.True(entry.ArtworkLocked);
        Assert.Equal(@"C:\data\posters\x.jpg", entry.EffectivePoster);
    }

    [Fact]
    public void LockedMovie_TmdbMatch_DoesNotOverwritePoster()
    {
        InsertMovie("a.mkv", "测试影片");
        _db.SetPosterOverride(Full("a.mkv"), @"C:\data\posters\x.jpg");
        SaveMatch(Full("a.mkv"));

        var entry = Get("a.mkv");
        Assert.Equal(@"C:\data\posters\x.jpg", entry!.PosterOverride);
        Assert.Null(entry.PosterPath);              // 锁定时 TMDB 海报不落 poster_path 海报照常入库,只是不抢展示位
        Assert.Equal("TMDB 标题", entry.Title);            // 其余元数据照常更新
    }

    [Fact]
    public void UnlockedMovie_TmdbMatch_OverwritesPoster()
    {
        InsertMovie("b.mkv", "未锁定影片");
        SaveMatch(Full("b.mkv"));

        Assert.Equal("tmdb-poster.jpg", Get("b.mkv")!.PosterPath);
    }

    [Fact]
    public void ClearOverride_Unlocks_AndRestoresTmdbPoster()
    {
        InsertMovie("a.mkv", "测试影片");
        SaveMatch(Full("a.mkv"));
        _db.SetPosterOverride(Full("a.mkv"), @"C:\data\posters\x.jpg");
        _db.SetPosterOverride(Full("a.mkv"), null);

        var entry = Get("a.mkv");
        Assert.Null(entry!.PosterOverride);
        Assert.False(entry.ArtworkLocked);
        Assert.Equal("tmdb-poster.jpg", entry.EffectivePoster); // 解锁后回落 TMDB 海报
    }

    [Fact]
    public void EffectivePoster_FallsBackWhenNoOverride()
    {
        var withPoster = new CinemaMovie(
            "c.mkv", "标题", null, 0, null, "fallback.jpg", null, null, null,
            "movie", null, null, null, null, null, null, 0, false, "local");
        Assert.Equal("fallback.jpg", withPoster.EffectivePoster);

        var withoutPoster = new CinemaMovie(
            "d.mkv", "标题", null, 0, null, null, null, null, null,
            "movie", null, null, null, null, null, null, 0, false, "local");
        Assert.Null(withoutPoster.EffectivePoster);
    }
}
