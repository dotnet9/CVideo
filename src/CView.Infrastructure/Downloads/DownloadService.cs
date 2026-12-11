using System.Diagnostics;
using System.Net.Http;
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Downloads;

/// <summary>一条下载任务:标题、直链、落盘路径、进度与状态(queued/running/paused/completed/failed)。</summary>
public sealed record DownloadItem(
    string Id,
    string Title,
    string Url,
    string DestPath,
    long TotalBytes,
    long ReceivedBytes,
    string State,
    string? Error,
    long AddedAtMs);

/// <summary>
/// 下载队列服务(每图库一套 Downloads.db + Downloads/ 目录):
/// 真实 HTTP 流式下载,串行队列逐个跑;暂停在分块边界生效,取消/移除清掉半截文件;
/// 进度落库(崩溃后队列还在,重启由页面驱动继续)。ItemChanged 在状态迁移与节流的进度点触发,
/// 订阅方注意线程(UI 侧经 VmBinder 封送)。
/// </summary>
public sealed class DownloadService
{
    public const string StateQueued = "queued";
    public const string StateRunning = "running";
    public const string StatePaused = "paused";
    public const string StateCompleted = "completed";
    public const string StateFailed = "failed";

    private const int CopyBufferSize = 1 << 16;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromMinutes(30);

    private readonly string _dbPath;
    private readonly string _destDir;
    private readonly object _gate = new();
    private readonly HttpClient _http = new() { Timeout = HttpTimeout };

    private CancellationTokenSource? _currentCts;
    private volatile bool _pumping;
    private string? _pauseRequested;

    public DownloadService(string dbPath, string destDir)
    {
        _dbPath = dbPath;
        _destDir = destDir;
        var dbDir = Path.GetDirectoryName(_dbPath);
        if (dbDir is not null)
        {
            Directory.CreateDirectory(dbDir);
        }

        Directory.CreateDirectory(_destDir);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS downloads (
                id            TEXT PRIMARY KEY NOT NULL,
                title         TEXT NOT NULL,
                url           TEXT NOT NULL,
                dest_path     TEXT NOT NULL,
                total_bytes   INTEGER NOT NULL,
                received_bytes INTEGER NOT NULL,
                state         TEXT NOT NULL,
                error         TEXT,
                added_at      INTEGER NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>任一任务状态迁移或节流进度时触发(携带最新行快照)。</summary>
    public event Action<DownloadItem>? ItemChanged;

    /// <summary>已占用磁盘(完成文件 + 半截文件,按收到的字节算)。</summary>
    public long UsedBytes => List().Sum(item => item.ReceivedBytes);

    /// <summary>入队(标题做文件名,扩展名取直链;重名自动 (2)(3)…)。启动队列,返回任务 Id。</summary>
    public string Enqueue(string title, string url)
    {
        var id = Guid.NewGuid().ToString("N");
        var name = MakeFileName(title, url);
        var destPath = UniqueDestPath(Path.Combine(_destDir, name));
        var item = new DownloadItem(id, title.Trim(), url.Trim(), destPath, 0, 0, StateQueued, null,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Execute(Open(),
            """
            INSERT INTO downloads (id, title, url, dest_path, total_bytes, received_bytes, state, error, added_at)
            VALUES ($id, $title, $url, $dest, 0, 0, $state, NULL, $at)
            """,
            ("$id", item.Id), ("$title", item.Title), ("$url", item.Url), ("$dest", item.DestPath),
            ("$state", item.State), ("$at", item.AddedAtMs));
        ItemChanged?.Invoke(item);
        StartPump();
        return id;
    }

    /// <summary>全部任务,入队时间倒序。</summary>
    public IReadOnlyList<DownloadItem> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, title, url, dest_path, total_bytes, received_bytes, state, error, added_at " +
            "FROM downloads ORDER BY added_at DESC";
        using var reader = command.ExecuteReader();
        var items = new List<DownloadItem>();
        while (reader.Read())
        {
            items.Add(new DownloadItem(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt64(4), reader.GetInt64(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetInt64(8)));
        }

        return items;
    }

    /// <summary>暂停:运行中在下一个分块边界停下(半截文件保留,续播接着写);排队中的直接挂起。</summary>
    public void Pause(string id)
    {
        var current = Find(id);
        if (current is null || current.State is StateCompleted or StateFailed)
        {
            return;
        }

        if (current.State == StateRunning)
        {
            _pauseRequested = id; // 下载循环看到后落 paused 态
            return;
        }

        SetState(id, StatePaused);
    }

    /// <summary>继续:回到队列并驱动 pumps。</summary>
    public void Resume(string id)
    {
        var current = Find(id);
        if (current is { State: StatePaused })
        {
            SetState(id, StateQueued);
            StartPump();
        }
    }

    /// <summary>移除:运行中的先暂停再等它停稳;然后删库行 + 半截文件(完成的也一并删文件)。</summary>
    public void Remove(string id)
    {
        var current = Find(id);
        if (current is null)
        {
            return;
        }

        if (current.State == StateRunning)
        {
            _pauseRequested = id;
            SpinWait.SpinUntil(() => Find(id)?.State != StateRunning, TimeSpan.FromSeconds(5));
            current = Find(id);
        }

        if (current is { State: StateRunning })
        {
            return; // 没停稳就不动它,下再试
        }

        Execute(Open(), "DELETE FROM downloads WHERE id = $id", ("$id", id));
        try
        {
            if (File.Exists(current.DestPath) && current.State != StateCompleted)
            {
                File.Delete(current.DestPath); // 半截文件清掉;完成的文件交用户在文件管理器里删,避免误删看过的片
            }
        }
        catch (IOException)
        {
            // 文件被占用:行已删,文件留给下次清理
        }

        ItemChanged?.Invoke(current with { State = StateQueued });
    }

    /// <summary>崩溃恢复:上次运行中的行落回排队(半截文件在,后续按 received 续写靠 HTTP Range —— 服务器不支持就重头)。</summary>
    public void RequeueRunning()
    {
        foreach (var item in List().Where(i => i.State == StateRunning))
        {
            SetState(item.Id, StateQueued);
        }
    }

    private DownloadItem? Find(string id)
    {
        return List().FirstOrDefault(item => item.Id == id);
    }

    private void SetState(string id, string state, string? error = null,
        long totalBytes = -1, long receivedBytes = -1)
    {
        var current = Find(id);
        if (current is null)
        {
            return;
        }

        var updated = current with
        {
            State = state,
            Error = error,
            TotalBytes = totalBytes >= 0 ? totalBytes : current.TotalBytes,
            ReceivedBytes = receivedBytes >= 0 ? receivedBytes : current.ReceivedBytes,
        };
        Execute(Open(),
            "UPDATE downloads SET state = $state, error = $err, total_bytes = $total, received_bytes = $recv WHERE id = $id",
            ("$state", updated.State), ("$err", updated.Error), ("$total", updated.TotalBytes),
            ("$recv", updated.ReceivedBytes), ("$id", id));
        ItemChanged?.Invoke(updated);
    }

    private void StartPump()
    {
        lock (_gate)
        {
            if (_pumping)
            {
                return;
            }

            _pumping = true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var next = List().FirstOrDefault(item => item.State == StateQueued);
                    if (next is null)
                    {
                        return;
                    }

                    await DownloadOneAsync(next);
                }
            }
            catch (Exception ex)
            {
                // 泵循环不允许静默死:记录后退出,重启交给下次 Enqueue/Resume。
                System.Diagnostics.Trace.WriteLine($"[DownloadService] pump crashed: {ex}");
            }
            finally
            {
                lock (_gate)
                {
                    _pumping = false;
                }

                // 退出前队列又有了新任务(Enqueue/Resume 撞上正在收尾)就再拉起一程。
                if (List().Any(item => item.State == StateQueued))
                {
                    StartPump();
                }
            }
        });
    }

    private async Task DownloadOneAsync(DownloadItem item)
    {
        _currentCts = new CancellationTokenSource();
        SetState(item.Id, StateRunning);
        var lastReport = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
            if (item.ReceivedBytes > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(item.ReceivedBytes, null);
            }

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _currentCts.Token);
            response.EnsureSuccessStatusCode();

            long total = item.TotalBytes;
            if (response.Content.Headers.ContentLength is { } length)
            {
                total = request.Headers.Range is null ? length : item.ReceivedBytes + length;
            }

            var resumeFrom = item.ReceivedBytes;
            var mode = request.Headers.Range is not null && response.StatusCode == System.Net.HttpStatusCode.PartialContent
                ? FileMode.Append
                : FileMode.Create;
            if (mode == FileMode.Create)
            {
                resumeFrom = 0;
                total = response.Content.Headers.ContentLength ?? total;
            }

            long received = resumeFrom;
            await using var source = await response.Content.ReadAsStreamAsync(_currentCts.Token);
            await using var target = new FileStream(item.DestPath, mode, FileAccess.Write, FileShare.None, CopyBufferSize);
            var buffer = new byte[CopyBufferSize];
            while (true)
            {
                if (_pauseRequested == item.Id)
                {
                    _pauseRequested = null;
                    SetState(item.Id, StatePaused, null, total, received);
                    return;
                }

                var read = await source.ReadAsync(buffer, _currentCts.Token);
                if (read == 0)
                {
                    break;
                }

                await target.WriteAsync(buffer.AsMemory(0, read), _currentCts.Token);
                received += read;
                if (lastReport.Elapsed >= ProgressInterval)
                {
                    lastReport.Restart();
                    SetState(item.Id, StateRunning, null, total, received);
                }
            }

            if (total > 0 && received < total)
            {
                SetState(item.Id, StateFailed, "连接提前中断", total, received);
                return;
            }

            SetState(item.Id, StateCompleted, null, received, received);
        }
        catch (OperationCanceledException)
        {
            // 取消走暂停语义:半截文件与进度都留着
            SetState(item.Id, StatePaused, null);
        }
        catch (Exception ex)
        {
            var received = Find(item.Id)?.ReceivedBytes ?? 0;
            SetState(item.Id, StateFailed, Friendly(ex), -1, received);
        }
    }

    private static string MakeFileName(string title, string url)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safeTitle = string.Concat(title.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
        if (safeTitle.Length == 0)
        {
            safeTitle = "download";
        }

        var extension = Path.GetExtension(new Uri(url).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 6)
        {
            extension = ".mp4";
        }

        return safeTitle + extension;
    }

    private string UniqueDestPath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        var extension = Path.GetExtension(path);
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){extension}";
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException => "网络错误:" + ex.Message,
        TaskCanceledException => "连接超时",
        UriFormatException => "地址无效",
        IOException => "写盘失败:" + ex.Message,
        _ => ex.Message,
    };

    private static SqliteConnection Open(string dbPath)
    {
        var connection = new SqliteConnection($"Data Source={dbPath}");
        connection.Open();
        return connection;
    }

    private SqliteConnection Open() => Open(_dbPath);

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }
}
