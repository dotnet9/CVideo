using Xunit;
using Xunit.Sdk;

namespace CVideo.Content.Tests;

/// <summary>
/// 流链接体检:外部给一批直连流地址(CVIDEO_STREAM_PROBE_URLS=分号分隔),
/// 逐个以浏览器 UA 拉响应,断言可达且内容像播放列表/媒体(比人手 curl 探测可批量复跑)。
/// 缺省整类跳过,CI 不依赖外部源活性。
/// </summary>
public sealed class StreamLinkProbeTests
{
    private const string BrowserUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    [Fact]
    public async Task ProbedStreams_RespondWithPlayableContent()
    {
        var raw = Environment.GetEnvironmentVariable("CVIDEO_STREAM_PROBE_URLS");
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw SkipException.ForSkip("CVIDEO_STREAM_PROBE_URLS 未设置(分号分隔的直连流地址)。");
        }

        var urls = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(urls);

        var failures = new List<string>();
        foreach (var url in urls)
        {
            try
            {
                using var http = new HttpClient();
                http.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUa);
                http.Timeout = TimeSpan.FromSeconds(15);
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                {
                    failures.Add($"{url}: HTTP {(int)response.StatusCode}");
                    continue;
                }

                var probe = await ReadHeadAsync(response.Content, 4096);
                if (!LooksPlayable(probe, response.Content.Headers.ContentType?.ToString()))
                {
                    failures.Add($"{url}: 内容不像播放列表/媒体({Describe(probe)})");
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{url}: {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0, "以下流链接失效:\n" + string.Join("\n", failures));
    }

    private static async Task<byte[]> ReadHeadAsync(HttpContent content, int maxBytes)
    {
        await using var stream = await content.ReadAsStreamAsync();
        var buffer = new byte[maxBytes];
        var read = 0;
        while (read < maxBytes)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, maxBytes - read));
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return buffer.AsSpan(0, read).ToArray();
    }

    /// <summary>形态判定:HLS/DASH 播放列表、M3U、二进制媒体(含 TS 同步字节 0x47)都算可播。</summary>
    private static bool LooksPlayable(byte[] probe, string? contentType) =>
        ContainsAscii(probe, "#EXTM3U") || ContainsAscii(probe, "#EXT-X") ||
        ContainsAscii(probe, "#M3U") ||
        (contentType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (contentType?.Contains("video/", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (contentType?.Contains("octet-stream", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (probe.Length > 188 && probe[0] == 0x47);

    private static bool ContainsAscii(byte[] data, string marker)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(marker);
        for (var i = 0; i + bytes.Length <= data.Length; i++)
        {
            var hit = true;
            for (var j = 0; j < bytes.Length; j++)
            {
                if (data[i + j] != bytes[j])
                {
                    hit = false;
                    break;
                }
            }

            if (hit)
            {
                return true;
            }
        }

        return false;
    }

    private static string Describe(byte[] probe) =>
        System.Text.Encoding.UTF8.GetString(probe.Take(80).ToArray()).Replace("\n", "\\n");
}
