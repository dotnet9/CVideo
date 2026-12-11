using CVideo.Infrastructure.Music;
using Microsoft.Data.Sqlite;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>音乐库源 kind:新库写入往返、旧库缺列迁移、删源级联清站点。</summary>
public sealed class MusicDatabaseSourceTests : IDisposable
{
    private readonly string _path;

    public MusicDatabaseSourceTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"cvideo-musicsrc-{Guid.NewGuid():N}.db");
    }

    public void Dispose()
    {
        // Microsoft.Data.Sqlite 连接池持有句柄:先清池再删,Windows 下否则报占用。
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
            // 句柄释放时序兜底:留临时文件,不影响断言。
        }
    }

    [Fact]
    public void AddSource_KindRoundTrip()
    {
        var db = new MusicDatabase(_path);
        var gd = db.AddSource("GD音乐台", "https://music-api.gdstudio.xyz/api.php", "gdmusic");
        var m3u = db.AddSource("iptv-org", "https://iptv-org.example/music.m3u"); // 默认 m3u

        var sources = db.GetSources();
        Assert.Equal(2, sources.Count);
        Assert.Equal("gdmusic", sources.Single(s => s.Id == gd.Id).Kind);
        Assert.Equal("m3u", sources.Single(s => s.Id == m3u.Id).Kind);
    }

    [Fact]
    public void LegacyDatabase_WithoutKindColumn_MigratesWithDefault()
    {
        // 预建旧结构(sources 无 kind 列),模拟升级前库。
        using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE sources (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    url TEXT NOT NULL,
                    added_at INTEGER NOT NULL
                );
                INSERT INTO sources (name, url, added_at) VALUES ('旧源', 'http://old.example/a.m3u', 100);
                """;
            command.ExecuteNonQuery();
        }

        var db = new MusicDatabase(_path);
        var sources = db.GetSources();
        Assert.Single(sources);
        Assert.Equal("m3u", sources[0].Kind); // 缺列补列后旧行回落默认 kind

        var added = db.AddSource("新源", "http://new.example/b.m3u", "radio-browser");
        Assert.Equal("radio-browser", db.GetSources().Single(s => s.Id == added.Id).Kind);
    }

    [Fact]
    public void AddSource_ParamsJsonRoundTrip()
    {
        var db = new MusicDatabase(_path);
        const string parameters = """{"SourceId":"netease","Br":320}""";
        var added = db.AddSource("GD音乐台", "https://music-api.gdstudio.xyz/api.php", "gdmusic", parameters);

        var row = db.GetSources().Single(s => s.Id == added.Id);
        Assert.Equal("gdmusic", row.Kind);
        Assert.Equal(parameters, row.ParamsJson);
    }

    [Fact]
    public void RemoveSource_CascadesStations()
    {
        var db = new MusicDatabase(_path);
        var keep = db.AddSource("保留", "http://keep.example/a.m3u");
        var gone = db.AddSource("待删", "http://gone.example/b.m3u");
        db.UpsertStations([("Jazz FM", "http://jazz.example/stream", "jazz", gone.Id)]);
        db.UpsertStations([("Pop FM", "http://pop.example/stream", "pop", keep.Id)]);

        db.RemoveSource(gone.Id);

        var stations = db.GetStations();
        Assert.Single(stations);
        Assert.Equal("Pop FM", stations[0].Name);
        Assert.DoesNotContain(db.GetSources(), s => s.Id == gone.Id);
    }

    [Fact]
    public void SearchHistory_DedupesTrimsAndClears()
    {
        var db = new MusicDatabase(_path);
        Assert.Empty(db.GetSearchHistory());

        db.AddSearchHistory("周杰伦");
        db.AddSearchHistory("林俊杰");
        db.AddSearchHistory(" 周杰伦 "); // 去重置顶(去首尾空白)。
        var history = db.GetSearchHistory();
        Assert.Equal(2, history.Count);
        Assert.Equal("周杰伦", history[0]);

        for (var i = 0; i < 12; i++)
        {
            db.AddSearchHistory($"词{i}");
        }

        Assert.Equal(10, db.GetSearchHistory().Count); // 超限截尾。

        db.ClearSearchHistory();
        Assert.Empty(db.GetSearchHistory());
    }
}
