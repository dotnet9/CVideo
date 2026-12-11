using System.Text.Json;
using CVideo.Infrastructure.Intelligence;
using ModelContextProtocol.Protocol;
using McpSdk = ModelContextProtocol.Server;

#if !CVIDEO_MOBILE && !CVIDEO_IOS
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.AspNetCore;
#endif

namespace CVideo.Infrastructure.Mcp;

/// <summary>服务状态机:已停止 / 运行中 / 故障(原因在 StatusText);桌面与移动 stub 共用。</summary>
public enum McpServerState
{
    Stopped,
    Running,
    Faulted,
}

#if !CVIDEO_MOBILE && !CVIDEO_IOS

/// <summary>
/// CVideo 的 MCP 服务端宿主:进程内 Kestrel 承载官方 SDK 的 Streamable HTTP 传输
/// (会话握手、协议版本协商由 SDK 处理),Bearer 鉴权在路由前拦截;
/// 工具与资源的业务实现在 <see cref="CVideoMcpToolDispatcher" />。与 Vex 的 McpServerHost 同构。
/// </summary>
public sealed class CVideoMcpServerHost
{
    private readonly Func<McpServerConfig> _configProvider;
    private readonly ICVideoMcpToolDispatcher _dispatcher;
    private WebApplication? _app;
    private Task? _runTask;
    private CancellationTokenSource? _cts;

    public CVideoMcpServerHost(Func<McpServerConfig> configProvider, ICVideoMcpToolDispatcher dispatcher)
    {
        _configProvider = configProvider;
        _dispatcher = dispatcher;
    }

    public McpServerState State { get; private set; } = McpServerState.Stopped;

    public bool IsRunning => State == McpServerState.Running;

    public event EventHandler? StatusChanged;

    public string StatusText { get; private set; } = "已停止";

    /// <summary>按当前配置(重)启服务:停旧 → 读配置 → 校验 → 起 Kestrel。任何失败落 Faulted。</summary>
    public async Task ApplySettingsAsync()
    {
        await StopAsync().ConfigureAwait(false);
        var config = _configProvider();
        if (!config.Enabled)
        {
            State = McpServerState.Stopped;
            SetStatus("已停止");
            return;
        }

        if (string.IsNullOrWhiteSpace(config.Token))
        {
            State = McpServerState.Faulted;
            SetStatus("缺少授权令牌:先在设置里生成 MCP 令牌");
            return;
        }

        var host = string.IsNullOrWhiteSpace(config.Host) ? "127.0.0.1" : config.Host.Trim();
        var port = Math.Clamp(config.Port, 1, 65535);
        if (host is not "127.0.0.1" and not "localhost" and not "::1")
        {
            // 只许回环:图库数据不出机,这是与 Vex 一致的安全底线。
            State = McpServerState.Faulted;
            SetStatus("只允许本机地址(127.0.0.1 / localhost / ::1)");
            return;
        }

        var endpoint = $"http://{McpServerConfig.FormatHost(host)}:{port}/mcp/";
        try
        {
            _cts = new CancellationTokenSource();
            var builder = WebApplication.CreateBuilder();
            builder.Services
                .AddMcpServer(o =>
                {
                    o.ServerInfo = new Implementation
                    {
                        Name = "cvideo",
                        Title = "CVideo",
                        Version = typeof(CVideoMcpServerHost).Assembly.GetName().Version?.ToString(3) ?? "1.0",
                    };
                })
                .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateful)
                .WithListToolsHandler((_, _) => ValueTask.FromResult(_dispatcher.ListTools()))
                .WithCallToolHandler(HandleCallAsync)
                .WithListResourcesHandler(async (_, _) => await _dispatcher.ListResourcesAsync())
                .WithReadResourceHandler((ctx, _) =>
                    ValueTask.FromResult(_dispatcher.ReadResource(ctx.Params?.Uri ?? string.Empty)));

            _app = builder.Build();
            _app.Urls.Add($"http://{McpServerConfig.FormatHost(host)}:{port}");
            _app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/mcp") && !IsAuthorized(context.Request))
                {
                    context.Response.StatusCode = 401;
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    await context.Response.CompleteAsync();
                    return;
                }

                await next(context);
            });
            _app.MapMcp("/mcp");

            await _app.StartAsync(_cts.Token).ConfigureAwait(false);
            _runTask = _app.WaitForShutdownAsync(_cts.Token);
            State = McpServerState.Running;
            SetStatus($"运行中 · {endpoint}");
        }
        catch (Exception exception) when (exception is SocketException or IOException or InvalidOperationException)
        {
            // 先释放监听器再落状态:StopAsync 会把状态改回「已停止」,失败原因必须写在它之后。
            await StopAsync().ConfigureAwait(false);
            State = McpServerState.Faulted;
            SetStatus(exception is SocketException or IOException
                ? $"端口 {port} 被占用:换一个端口再试"
                : exception.Message);
        }
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_app is not null)
        {
            try
            {
                await _app.StopAsync().ConfigureAwait(false);
            }
            catch
            {
                // 已停止
            }

            try
            {
                await _app.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 已释放
            }
        }

        _app = null;
        _cts?.Dispose();
        _cts = null;
        _runTask = null;
        State = McpServerState.Stopped;
        SetStatus("已停止");
    }

    private async ValueTask<CallToolResult> HandleCallAsync(
        McpSdk.RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
    {
        var arguments = context.Params?.Arguments;
        JsonElement? args = arguments is { Count: > 0 }
            ? JsonSerializer.SerializeToElement(arguments)
            : null;
        return await _dispatcher.CallToolAsync(context.Params?.Name ?? string.Empty, args, cancellationToken);
    }

    private bool IsAuthorized(Microsoft.AspNetCore.Http.HttpRequest request)
    {
        var token = _configProvider().Token;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var authorization = request.Headers.Authorization.ToString();
        return authorization?.Equals($"Bearer {token}", StringComparison.Ordinal) == true;
    }

    private void SetStatus(string text)
    {
        StatusText = text;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}

#else

/// <summary>
/// 移动端 stub:与本尊同签名,不做网络监听(MCP Streamable HTTP 依赖 AspNetCore,
/// 移动 RID 无运行时包;移动端状态恒为「已停止」,设置项保留但不生效)。
/// </summary>
public sealed class CVideoMcpServerHost
{
    public CVideoMcpServerHost(Func<McpServerConfig> configProvider, ICVideoMcpToolDispatcher dispatcher)
    {
        _ = configProvider;
        _ = dispatcher;
    }

    public McpServerState State { get; private set; } = McpServerState.Stopped;

    public bool IsRunning => false;

    public event EventHandler? StatusChanged
    {
        add { }
        remove { }
    }

    public string StatusText { get; private set; } = "移动端暂不开放(桌面版提供 MCP 服务)";

    public Task ApplySettingsAsync() => Task.CompletedTask;

    public Task StopAsync() => Task.CompletedTask;
}
#endif
