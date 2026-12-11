using System.Net;
using System.Net.Sockets;
using System.Text;
using CVideo.Infrastructure.Downloads;
using Xunit;

namespace CVideo.Infrastructure.Tests.Downloads;

/// <summary>
/// 下载队列:真实 HTTP 落盘(本机回环 HttpListener 供片)、失败落状态、重启恢复队列、磁盘占用口径。
/// 不碰外网;监听端口取自临时 TCP 空位。
/// </summary>
public sealed class DownloadServiceTests : IDisposable
{
    private readonly string _root;
    private readonly HttpListener _listener;
    private readonly int _port;
    private readonly byte[] _payload = Encoding.UTF8.GetBytes(new string('片', 128 * 1024)); // ~384KB UTF-8

    public DownloadServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"cvideo-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _port = FreePort();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public void Dispose()
    {
        try
        {
            _listener.Close();
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
            // 清理尽力而为
        }
    }

    private DownloadService CreateService() =>
        new(Path.Combine(_root, "Downloads.db"), Path.Combine(_root, "Downloads"));

    private string Url(string path) => $"http://127.0.0.1:{_port}{path}";

    /// <summary>喂固定字节流;HEAD/Range 不支持 —— 服务对无 Content-Length 与非 206 都能落完成/失败态。</summary>
    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                context.Response.ContentType = "video/mp4";
                context.Response.ContentLength64 = _payload.Length;
                await context.Response.OutputStream.WriteAsync(_payload);
                context.Response.OutputStream.Close();
            }
            catch (Exception)
            {
                return; // 监听已关
            }
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }

    private static async Task<DownloadItem> WaitForStateAsync(DownloadService service, string id, string state)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        var last = "missing";
        while (DateTime.UtcNow < deadline)
        {
            var item = service.List().FirstOrDefault(i => i.Id == id);
            if (item?.State == state)
            {
                return item;
            }

            last = item?.State ?? "missing";
            await Task.Delay(50);
        }

        throw new TimeoutException($"任务没有在 15 秒内进入 {state} 态(最后状态:{last})");
    }

    [Fact]
    public async Task Enqueue_DownloadsRealBytes_ToDestFile()
    {
        var service = CreateService();
        var id = service.Enqueue("夜车", Url("/film.mkv"));

        var item = await WaitForStateAsync(service, id, DownloadService.StateCompleted);

        Assert.True(item.ReceivedBytes > 0);
        Assert.True(File.Exists(item.DestPath));
        Assert.Equal(".mkv", Path.GetExtension(item.DestPath));
        Assert.Equal(item.ReceivedBytes, new FileInfo(item.DestPath).Length);
        Assert.True(service.UsedBytes >= item.ReceivedBytes);
    }

    [Fact]
    public async Task FailedUrl_LandsFailedState_WithReason()
    {
        var service = CreateService();
        var id = service.Enqueue("坏任务", "http://127.0.0.1:9/film.mkv");

        var item = await WaitForStateAsync(service, id, DownloadService.StateFailed);

        Assert.False(string.IsNullOrWhiteSpace(item.Error));
        Assert.False(File.Exists(item.DestPath));
    }

    [Fact]
    public async Task Remove_DeletesPartialAndCompletedRow()
    {
        var service = CreateService();
        var id = service.Enqueue("夜车", Url("/film.mkv"));
        await WaitForStateAsync(service, id, DownloadService.StateCompleted);

        service.Remove(id);

        Assert.DoesNotContain(service.List(), i => i.Id == id);
    }

    [Fact]
    public void RequeueRunning_RecoversCrashedQueue()
    {
        var dbPath = Path.Combine(_root, "crash.db");
        var destDir = Path.Combine(_root, "crash-dl");

        // 模拟崩溃现场:一行 running 态留在库里
        var first = new DownloadService(dbPath, destDir);
        first.RequeueRunning();
        first.Enqueue("遗留任务", Url("/crash.mkv"));
        // 直接把库里状态改成 running,模拟下载中途进程退出
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE downloads SET state = 'running'";
            command.ExecuteNonQuery();
        }

        var reopened = new DownloadService(dbPath, destDir);
        reopened.RequeueRunning();

        Assert.All(reopened.List(), i => Assert.Equal(DownloadService.StateQueued, i.State));
    }
}
