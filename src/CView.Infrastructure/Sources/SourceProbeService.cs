using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace CVideo.Infrastructure.Sources;

/// <summary>内容源检测结论:是否可用、总耗时(毫秒)、说明(正常描述或失败原因)。</summary>
public sealed record SourceProbeResult(bool Ok, int LatencyMs, string Detail);

/// <summary>
/// 内容源真实检测:DNS 解析 → HTTP GET → 按源类型校验响应内容
/// (CMS 接口看影视 JSON、M3U 看条目文本、网页目录看状态码)。只读探测,不写任何库;
/// 单源 10 秒超时,失败一律带人话原因(解析失败/网络不可达/超时/格式不符)。
/// </summary>
public sealed class SourceProbeService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<SourceProbeResult> ProbeAsync(string kindCode, string url,
        string? userAgent = null, string? referer = null)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var uri = BuildProbeUri(kindCode, url);
            try
            {
                using var dnsCts = new CancellationTokenSource(Timeout);
                await Dns.GetHostAddressesAsync(uri.Host, dnsCts.Token);
            }
            catch (Exception ex)
            {
                return new SourceProbeResult(false, (int)stopwatch.ElapsedMilliseconds, Friendly(ex, resolve: true));
            }

            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(
                string.IsNullOrWhiteSpace(userAgent) ? "CVideo/1.0 (+local media library)" : userAgent);
            if (!string.IsNullOrWhiteSpace(referer))
            {
                request.Headers.Add("Referer", referer);
            }

            using var cts = new CancellationTokenSource(Timeout);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if ((int)response.StatusCode >= 400)
            {
                return new SourceProbeResult(false, (int)stopwatch.ElapsedMilliseconds,
                    $"HTTP {(int)response.StatusCode}");
            }

            var body = kindCode is "cms" or "m3u"
                ? Truncate(await response.Content.ReadAsStringAsync(cts.Token), 512 * 1024)
                : string.Empty;
            return kindCode switch
            {
                "cms" => JudgeCms(body, stopwatch),
                "m3u" => JudgeM3U(body, stopwatch),
                _ => new SourceProbeResult(true, (int)stopwatch.ElapsedMilliseconds,
                    $"可达 · {stopwatch.ElapsedMilliseconds:0} ms"),
            };
        }
        catch (Exception ex)
        {
            return new SourceProbeResult(false, (int)stopwatch.ElapsedMilliseconds, Friendly(ex));
        }
    }

    /// <summary>CMS 探测地址:MacCMS 约定的 ac=list 列表端点(已带参数用 &amp; 追加)。</summary>
    private static Uri BuildProbeUri(string kindCode, string url)
    {
        var raw = url.Trim();
        if (kindCode != "cms")
        {
            return new Uri(raw);
        }

        var probe = raw.Contains('?') ? raw + "&ac=list" : raw.TrimEnd('/') + "?ac=list";
        return new Uri(probe);
    }

    private static SourceProbeResult JudgeCms(string body, Stopwatch stopwatch)
    {
        var looksJson = body.TrimStart().StartsWith('{');
        var hasList = body.Contains("\"list\"", StringComparison.OrdinalIgnoreCase);
        return looksJson && hasList
            ? new SourceProbeResult(true, (int)stopwatch.ElapsedMilliseconds,
                $"接口正常 · {stopwatch.ElapsedMilliseconds:0} ms")
            : new SourceProbeResult(false, (int)stopwatch.ElapsedMilliseconds, "HTTP 200 · 响应不是 CMS 影视 JSON");
    }

    private static SourceProbeResult JudgeM3U(string body, Stopwatch stopwatch)
    {
        var looksM3u = body.Contains("#EXTM3U", StringComparison.OrdinalIgnoreCase)
            || body.Contains("#EXTINF", StringComparison.OrdinalIgnoreCase);
        return looksM3u
            ? new SourceProbeResult(true, (int)stopwatch.ElapsedMilliseconds,
                $"列表可解析 · {stopwatch.ElapsedMilliseconds:0} ms")
            : new SourceProbeResult(false, (int)stopwatch.ElapsedMilliseconds, "HTTP 200 · 内容不是 M3U/M3U8");
    }

    private static string Friendly(Exception ex, bool resolve = false) => ex switch
    {
        UriFormatException => "地址无效(需完整 http/https 地址)",
        SocketException when resolve => "域名解析失败",
        SocketException => "网络不可达",
        HttpRequestException when resolve => "域名解析失败",
        HttpRequestException => "连接失败",
        TaskCanceledException => "连接超时(10 秒)",
        _ => ex.Message,
    };

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max];
}
