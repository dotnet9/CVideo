using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Playback;

/// <summary>一条续看记录:毫秒位置与总时长。</summary>
public sealed record PlaybackPosition(long PositionMs, long DurationMs, long UpdatedAtMs);

/// <summary>
/// 播放进度库(每图库一套 Playback.db):约每 10 秒落一次、关窗强制落一次,
/// 打开时 >5 秒且未播完则续播。
/// </summary>
public sealed class PlaybackProgressStore
{
    private const long ResumeThresholdMs = 5_000;
    private const long NearEndMs = 10_000;

    private readonly string _dbPath;

    public PlaybackProgressStore(string dbPath)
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
            CREATE TABLE IF NOT EXISTS progress (
                file_path   TEXT PRIMARY KEY NOT NULL,
                position_ms INTEGER NOT NULL,
                duration_ms INTEGER NOT NULL,
                updated_at  INTEGER NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>写进度;接近片尾(最后 10 秒)按看完处理,清零避免「续播剩 3 秒」。</summary>
    public void Save(string filePath, long positionMs, long durationMs)
    {
        var position = durationMs > 0 && positionMs > durationMs - NearEndMs ? 0 : positionMs;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO progress (file_path, position_ms, duration_ms, updated_at)
            VALUES ($p, $pos, $dur, $at)
            ON CONFLICT(file_path) DO UPDATE SET
                position_ms = $pos,
                duration_ms = $dur,
                updated_at = $at
            """;
        command.Parameters.AddWithValue("$p", filePath);
        command.Parameters.AddWithValue("$pos", position);
        command.Parameters.AddWithValue("$dur", durationMs);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>读续播位置;不够 5 秒或已基本看完返回 null(从头播)。</summary>
    public PlaybackPosition? GetResumable(string filePath)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT position_ms, duration_ms, updated_at FROM progress WHERE file_path = $p";
        command.Parameters.AddWithValue("$p", filePath);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var position = reader.GetInt64(0);
        var duration = reader.GetInt64(1);
        if (position < ResumeThresholdMs || (duration > 0 && position > duration - NearEndMs))
        {
            return null;
        }

        return new PlaybackPosition(position, duration, reader.GetInt64(2));
    }

    /// <summary>继续观看清单:按更新时间倒序,只留真正可续播的。</summary>
    public IReadOnlyList<PlaybackPosition> GetResumableAll(int limit = 20)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT file_path, position_ms, duration_ms, updated_at FROM progress ORDER BY updated_at DESC LIMIT $n";
        command.Parameters.AddWithValue("$n", limit);
        using var reader = command.ExecuteReader();
        var list = new List<PlaybackPosition>();
        while (reader.Read())
        {
            var position = reader.GetInt64(1);
            var duration = reader.GetInt64(2);
            if (position >= ResumeThresholdMs && (duration <= 0 || position <= duration - NearEndMs))
            {
                list.Add(new PlaybackPosition(position, duration, reader.GetInt64(3)));
            }
        }

        return list;
    }

    /// <summary>全部进度(路径 → 位置),供影院卡片统计已看/在看。</summary>
    public IReadOnlyDictionary<string, PlaybackPosition> GetAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT file_path, position_ms, duration_ms, updated_at FROM progress";
        using var reader = command.ExecuteReader();
        var map = new Dictionary<string, PlaybackPosition>();
        while (reader.Read())
        {
            map[reader.GetString(0)] =
                new PlaybackPosition(reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
        }

        return map;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }
}
