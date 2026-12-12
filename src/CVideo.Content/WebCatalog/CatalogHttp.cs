using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace CVideo.Content.WebCatalog;

/// <summary>目录源请求失败:带 HTTP 状态码(0 = 网络不可达),地址失效类错误供上层换镜像重试。</summary>
public class CatalogHttpException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    /// <summary>连不上/超时/5xx/403:值得换镜像或重新解析地址后再试。</summary>
    public bool IsAddressFailure =>
        Status == 0 || Status >= 500 || Status == 403;
}

/// <summary>
/// 站点可达但确实没有这一条(下架,或换源后 id 失效)。和「站点挂了」分开:
/// 上层据此按名重搜,而不是把整个源判成失败。404 让 IsAddressFailure 保持 false
/// (地址失效类错误是 0/5xx/403)。每个适配器找不到内容时都抛这一种。
/// </summary>
public sealed class CatalogNotFoundException(string message) : CatalogHttpException(404, message);

/// <summary>
/// 目录源的 HTTP 层:单例客户端(带 Cookie 会话,站点登录态/验证 Cookie 自动保持),
/// 页面头(UA/Accept/语言/Referer),429/5xx 退避重试,同主机限流(并发 2)。
/// </summary>
public static class CatalogHttp
{
    private const int MaxRetries = 2;
    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    private static readonly Lazy<HttpClient> Client = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        return new HttpClient(handler) { Timeout = DefaultTimeout };
    });

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> HostGates = new();

    // AsyncLocal keeps test transports isolated across parallel xUnit cases and async flows.
    private static readonly AsyncLocal<HttpClient?> TestClient = new();

    internal static IDisposable UseClientForTesting(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var previous = TestClient.Value;
        TestClient.Value = client;
        return new ClientScope(previous);
    }

    private static HttpClient CurrentClient => TestClient.Value ?? Client.Value;

    private sealed class ClientScope(HttpClient? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            TestClient.Value = previous;
            _disposed = true;
        }
    }

    /// <summary>页面请求头:UA / Accept / 语言 / Referer。</summary>
    public static Dictionary<string, string> PageHeaders(string userAgent, string referer, string? cookie = null)
    {
        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = userAgent,
            ["Accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
            ["Accept-Language"] = "zh-CN,zh;q=0.9",
            ["Referer"] = referer,
        };
        if (!string.IsNullOrEmpty(cookie))
        {
            headers["Cookie"] = cookie;
        }

        return headers;
    }

    /// <summary>取页面文本;状态码不在 accepting 时抛 CatalogHttpException。</summary>
    public static async Task<string> FetchPageAsync(
        string url, string userAgent, string referer, string? cookie = null,
        IReadOnlySet<int>? accepting = null, CancellationToken cancellationToken = default)
    {
        var bytes = await FetchBytesAsync(url, PageHeaders(userAgent, referer, cookie),
            accepting, cancellationToken).ConfigureAwait(false);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    /// <summary>取字节(封面/接口);429 与 5xx 退避重试两次。</summary>
    public static async Task<byte[]> FetchBytesAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        IReadOnlySet<int>? accepting = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        accepting ??= new HashSet<int> { 200 };
        var gate = HostGate(new Uri(url).Host);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await SendAsync(HttpMethod.Get, url, headers, null, accepting, timeout, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (CatalogHttpException ex) when (attempt < MaxRetries && (ex.Status == 429 || ex.Status >= 500))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(BaseDelay.TotalMilliseconds * (attempt + 1)),
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>POST 表单/JSON(返回原始字节,由调用方解读)。</summary>
    public static Task<byte[]> PostAsync(
        string url,
        IReadOnlyDictionary<string, string> headers,
        byte[] body,
        CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, url, headers, body, new HashSet<int> { 200 }, null, cancellationToken);

    private static async Task<byte[]> SendAsync(
        HttpMethod method, string url, IReadOnlyDictionary<string, string>? headers,
        byte[]? body, IReadOnlySet<int> accepting, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
            }

            if (headers is not null)
            {
                foreach (var (key, value) in headers)
                {
                    // Content-Type belongs to HttpContentHeaders, not request headers.
                    if (!request.Headers.TryAddWithoutValidation(key, value))
                    {
                        request.Content?.Headers.TryAddWithoutValidation(key, value);
                    }
                }
            }

            if (timeout is { } span)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                linked.CancelAfter(span);
                using var response = await CurrentClient.SendAsync(request, linked.Token).ConfigureAwait(false);
                return await ReadAsync(response, url, accepting).ConfigureAwait(false);
            }

            using var plain = await CurrentClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return await ReadAsync(plain, url, accepting).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CatalogHttpException(0, "请求超时");
        }
        catch (HttpRequestException ex)
        {
            throw new CatalogHttpException(0, $"站点连接失败:{ex.Message}");
        }
    }

    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, string url, IReadOnlySet<int> accepting)
    {
        if (!accepting.Contains((int)response.StatusCode))
        {
            throw new CatalogHttpException((int)response.StatusCode,
                $"站点返回 {(int)response.StatusCode}({url})");
        }

        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static SemaphoreSlim HostGate(string host) =>
        HostGates.GetOrAdd(host, _ => new SemaphoreSlim(2, 2));
}
