using System.Net;
using System.Net.Http;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>下载进度:已收字节与总字节(总字节未知时为 -1)。</summary>
public sealed record LocalLlmDownloadProgress(long Received, long Total);

/// <summary>
/// 大文件(GGUF / Ollama 运行时)下载器:写 <c>.part</c> 中转文件,
/// 断点续传(Range),多源按序回退(镜像失败换直连),全部分源都失败才抛错。
/// 挂起检测:单源连续两分钟没有新字节就切下一个源。
/// </summary>
public static class LocalLlmDownloader
{
    private const int CopyBufferSize = 1 << 20;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(2);

    private static readonly Lazy<HttpClient> Client = new(() =>
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            // Range 续传的偏移按原始字节算,任何自动解压都会把对位搞乱。
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        });
        // 下载动辄几个 GB,HttpClient 默认 100s 总超时会把大文件掐死;流量控制交给挂起检测。
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    });

    /// <summary>把 urls 依次尝试下载到 destinationPath;成功返回,全失败抛 HttpRequestException。</summary>
    public static async Task DownloadAsync(
        IReadOnlyList<string> urls,
        string destinationPath,
        long expectedBytes,
        IProgress<LocalLlmDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        if (urls.Count == 0)
        {
            throw new HttpRequestException("没有可用的下载源");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var partPath = destinationPath + ".part";

        // 已是完整文件(上次下载完成但后续步骤失败)直接放行。
        if (expectedBytes > 0 && File.Exists(destinationPath)
            && new FileInfo(destinationPath).Length == expectedBytes)
        {
            progress?.Report(new LocalLlmDownloadProgress(expectedBytes, expectedBytes));
            return;
        }

        Exception? lastError = null;
        foreach (var url in urls)
        {
            try
            {
                await DownloadFromSourceAsync(url, partPath, destinationPath, expectedBytes, progress, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 非用户取消的取消异常(典型:SocketsHttpHandler 连接超时抛 TaskCanceledException)
                // 一律当作「本源失败」:换源续传,.part 留在原地。
                lastError = ex is OperationCanceledException oce
                    ? new HttpRequestException("下载源连接超时或中断", oce)
                    : ex;
            }
        }

        throw new HttpRequestException($"下载失败:{lastError?.Message}", lastError);
    }

    private static async Task DownloadFromSourceAsync(
        string url,
        string partPath,
        string destinationPath,
        long expectedBytes,
        IProgress<LocalLlmDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var client = Client.Value;
        var resumeFrom = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (expectedBytes > 0 && resumeFrom > expectedBytes)
        {
            File.Delete(partPath);
            resumeFrom = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (resumeFrom > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(resumeFrom, null);
        }

        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        // 断点恰好等于全长:.part 下载完但还没改名,直接当完成处理。
        if ((int)response.StatusCode == (int)HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            if (expectedBytes > 0 && resumeFrom == expectedBytes)
            {
                FinishPart(partPath, destinationPath);
                progress?.Report(new LocalLlmDownloadProgress(expectedBytes, expectedBytes));
                return;
            }

            // 断点比服务器内容长(源换过文件):丢断点,换下一源从头来。
            File.Delete(partPath);
            throw new HttpRequestException($"断点失效({url})");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"下载源返回 {(int)response.StatusCode}({url})");
        }

        // 服务器不支持续传(200 而不是 206):FileMode.Create 覆写从头下,不换源。
        var appending = (int)response.StatusCode == (int)HttpStatusCode.PartialContent && resumeFrom > 0;
        if (!appending)
        {
            resumeFrom = 0;
        }

        long total = expectedBytes;
        if (response.Content.Headers.ContentLength is { } length)
        {
            total = appending ? resumeFrom + length : length;
            if (expectedBytes > 0 && total != expectedBytes)
            {
                // 源上的文件和我们预期不一致:残件必须重建,否则注册出的模型是坏的。
                File.Delete(partPath);
                throw new HttpRequestException($"下载源体积与清单不符({url})");
            }
        }

        var received = resumeFrom;
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var target = new FileStream(
            partPath,
            appending ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            CopyBufferSize,
            FileOptions.SequentialScan))
        {
            var buffer = new byte[CopyBufferSize];
            var reported = received;
            while (true)
            {
                // 挂起检测:每次读前重置,两分钟没有任何字节就切源。
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                stall.CancelAfter(StallTimeout);
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new HttpRequestException("下载源挂起,已超时");
                }

                if (read == 0)
                {
                    break;
                }

                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (received - reported >= CopyBufferSize * 4)
                {
                    reported = received;
                    progress?.Report(new LocalLlmDownloadProgress(received, total > 0 ? total : -1));
                }
            }
        }

        // 终检:总字节对不上(断在半路且服务器没给长度)就留 .part 供下次续传,本次算失败。
        if (total > 0 && received != total)
        {
            throw new HttpRequestException("下载不完整,已保留断点");
        }
        if (expectedBytes > 0 && new FileInfo(partPath).Length != expectedBytes)
        {
            File.Delete(partPath);
            throw new HttpRequestException("下载体积与清单不符");
        }

        FinishPart(partPath, destinationPath);
        progress?.Report(new LocalLlmDownloadProgress(
            expectedBytes > 0 ? expectedBytes : received,
            expectedBytes > 0 ? expectedBytes : received));
    }

    private static void FinishPart(string partPath, string destinationPath)
    {
        if (File.Exists(destinationPath))
        {
            File.Delete(destinationPath);
        }

        File.Move(partPath, destinationPath);
    }
}
