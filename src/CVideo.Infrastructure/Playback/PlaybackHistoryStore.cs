using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Playback;

/// <summary>一条播放历史:标题、类别(local = 本地文件 / live = 直播电视)、来源键(路径或直播地址)与最近观看信息。</summary>
public sealed record PlaybackHistoryEntry(
    string Title,
    string Kind,
    string Source,
    long PositionMs,
    long DurationMs,
    long LastPlayedAtMs);

/// <summary>
/// 播放历史库(每图库一套 PlaybackHistory.db):看过什么、最近什么时候看的;
/// 按来源键去重(反复看同一部片只留一行,刷新时间与播放次数不计),清空即全删。
/// </summary>
public sealed class PlaybackHistoryStore
{
    private readonly string _dbPath;

    public PlaybackHistoryStore(string dbPath)
    {
        _dbPath = dbPath;
        var dir = Path.GetDirectoryName(_dbPath);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS history (
                source       TEXT PRIMARY KEY NOT NULL,
                title        TEXT NOT NULL,
                kind         TEXT NOT NULL,
                position_ms  INTEGER NOT NULL,
                duration_ms  INTEGER NOT NULL,
                last_played  INTEGER NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>记一笔(存在则刷新标题与时间;kind/来源不变);直播与本地播放都从这里走。</summary>
    public void Record(string title, string kind, string source)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO history (source, title, kind, position_ms, duration_ms, last_played)
            VALUES ($s, $t, $k, 0, 0, $at)
            ON CONFLICT(source) DO UPDATE SET
                title = $t,
                last_played = $at
            """;
        command.Parameters.AddWithValue("$s", source);
        command.Parameters.AddWithValue("$t", title);
        command.Parameters.AddWithValue("$k", kind);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>进度落盘时同步历史行(约每 10 秒一次;行不存在则跳过,起播记录已建)。</summary>
    public void UpdatePosition(string source, long positionMs, long durationMs)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE history SET position_ms = $pos, duration_ms = $dur, last_played = $at
            WHERE source = $s
            """;
        command.Parameters.AddWithValue("$pos", positionMs);
        command.Parameters.AddWithValue("$dur", durationMs);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$s", source);
        command.ExecuteNonQuery();
    }

    /// <summary>最近观看在前;不足 limit 条全量返回。</summary>
    public IReadOnlyList<PlaybackHistoryEntry> List(int limit = 200)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT title, kind, source, position_ms, duration_ms, last_played FROM history ORDER BY last_played DESC LIMIT $n";
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var entries = new List<PlaybackHistoryEntry>();
        while (reader.Read())
        {
            entries.Add(new PlaybackHistoryEntry(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5)));
        }

        return entries;
    }

    /// <summary>删除单条(历史行的 × 按钮)。</summary>
    public void Delete(string source)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM history WHERE source = $s";
        command.Parameters.AddWithValue("$s", source);
        command.ExecuteNonQuery();
    }

    /// <summary>清空全部(观看历史页的「清空记录」,走确认弹窗)。</summary>
    public void Clear()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM history";
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }
}
