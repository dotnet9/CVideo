using System.Net.Http;
using System.Text;
using Avalonia.Threading;
using CView.Infrastructure.Mcp;
using CView.Infrastructure.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.ViewModels;

/// <summary>
/// 设置页「MCP 服务」卡片:把 CView 的助手工具暴露给外部 AI 客户端(Claude Desktop / Cursor)。
/// 开关 + 端口 + 令牌 + 确认策略,保存即重启服务;附测试连接与可复制的客户端配置。
/// </summary>
public partial class McpViewModel : ObservableObject
{
    private readonly SettingsStore _settings;
    private readonly CViewMcpServerHost _host;
    private readonly UiMcpConfirmationGate _gate;

    /// <summary>已提交给宿主的配置(运行中请求的鉴权按这份走,与编辑中的输入解耦)。</summary>
    private McpServerConfig _applied = new();

    public McpViewModel(SettingsStore settings, CViewMcpServerHost host, UiMcpConfirmationGate gate)
    {
        _settings = settings;
        _host = host;
        _gate = gate;
        _host.StatusChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            StatusText = _host.StatusText;
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsFaulted));
        });
    }

    public CViewMcpServerHost Host => _host;

    /// <summary>已提交的运行配置(宿主与分发器经这条读取,与编辑中的输入解耦)。</summary>
    public McpServerConfig CommittedConfig => _applied;

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    public partial string PortText { get; set; } = "17900";

    [ObservableProperty]
    public partial string Token { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RequireConfirmation { get; set; } = true;

    [ObservableProperty]
    public partial string StatusText { get; set; } = Tr.R(Lang.Mcp.StatusStopped);

    [ObservableProperty]
    public partial string Hint { get; set; } = string.Empty;

    public bool IsRunning => _host.IsRunning;

    public bool IsFaulted => _host.State == McpServerState.Faulted;

    /// <summary>HTTP 直连客户端配置(Claude Desktop / Cursor 的 mcpServers 片段)。</summary>
    public string ClientConfigHttp =>
        McpClientConfigBuilder.BuildHttpConfig(_applied.Endpoint, _applied.Token ?? string.Empty);

    /// <summary>stdio 客户端配置(经桥接脚本)。</summary>
    public string ClientConfigStdio => McpClientConfigBuilder.BuildStdioConfig(
        _applied.Endpoint, _applied.Token ?? string.Empty, BridgeScriptPath);

    public static string BridgeScriptPath =>
        Path.Combine(AppContext.BaseDirectory, "Vendor", "mcp", "mcp_stdio_bridge.py");

    /// <summary>启动时从设置恢复输入;开关开着就直接把服务拉起来。</summary>
    public async Task InitializeAsync()
    {
        var app = _settings.Load();
        Enabled = app.McpEnabled;
        PortText = (app.McpPort ?? 17900).ToString();
        // 老安装没有令牌:生成一枚先落盘,避免下次启动又换一枚让客户端配置失效。
        Token = app.McpToken ?? McpTokenGenerator.Generate();
        RequireConfirmation = app.McpRequireConfirmation;
        if (app.McpToken is null)
        {
            _settings.Save(app with { McpToken = Token });
        }

        await ApplyAsync().ConfigureAwait(true);
    }

    /// <summary>把当前输入提交为运行配置:重置「不再询问」记忆,保存设置并(重)启服务。</summary>
    [RelayCommand]
    public async Task ApplyAsync()
    {
        Hint = string.Empty;
        if (!int.TryParse(PortText.Trim(), out var port) || port is < 1024 or > 65535)
        {
            Hint = Tr.R(Lang.Mcp.PortRange);
            return;
        }

        if (string.IsNullOrWhiteSpace(Token) || Token.Trim().Length < 24)
        {
            Hint = Tr.R(Lang.Mcp.TokenTooShort);
            return;
        }

        _gate.Reset();
        _applied = new McpServerConfig(
            Enabled,
            "127.0.0.1",
            port,
            Token.Trim(),
            RequireConfirmation);
        _settings.Save(_settings.Load() with
        {
            McpEnabled = _applied.Enabled,
            McpPort = _applied.Port,
            McpToken = _applied.Token,
            McpRequireConfirmation = _applied.RequireConfirmation,
        });
        await _host.ApplySettingsAsync().ConfigureAwait(true);
        OnPropertyChanged(nameof(ClientConfigHttp));
        OnPropertyChanged(nameof(ClientConfigStdio));
        RefreshStatus();
    }

    [RelayCommand]
    private void RegenerateToken()
    {
        Token = McpTokenGenerator.Generate();
        Hint = Tr.R(Lang.Mcp.TokenRegenerated);
    }

    /// <summary>真实发一次 initialize(带双 Accept 头)验证服务可达;401/406/网络错误分诊。</summary>
    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        Hint = Tr.R(Lang.Mcp.Testing);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Post, _applied.Endpoint);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", _applied.Token ?? string.Empty);
            request.Content = new StringContent(
                """{"jsonrpc":"2.0","id":"probe","method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"cview-probe","version":"1.0"}}}""",
                Encoding.UTF8,
                "application/json");
            using var response = await http.SendAsync(request).ConfigureAwait(true);
            Hint = response.StatusCode switch
            {
                System.Net.HttpStatusCode.OK => Tr.R(Lang.Mcp.TestOk),
                System.Net.HttpStatusCode.Unauthorized => Tr.R(Lang.Mcp.TestUnauthorized),
                System.Net.HttpStatusCode.NotAcceptable => Tr.R(Lang.Mcp.TestNotAcceptable),
                _ => Tr.F(Lang.Mcp.TestHandshakeFailed, (int)response.StatusCode),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Net.Sockets.SocketException or TaskCanceledException)
        {
            Hint = _host.IsRunning
                ? Tr.F(Lang.Mcp.TestConnectFailed, ex.Message)
                : Tr.R(Lang.Mcp.TestNotRunning);
        }

        RefreshStatus();
    }

    /// <summary>应用退出时停服务。</summary>
    public Task ShutdownAsync() => _host.StopAsync();

    private void RefreshStatus()
    {
        StatusText = _host.StatusText;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsFaulted));
    }
}

/// <summary>
/// MCP 写操作的 UI 确认门:弹窗问用户,「本次运行不再询问」按工具记忆(允许/拒绝各一表)。
/// 设置保存时 <see cref="Reset" /> 清空记忆(与 Vex 同策略)。
/// </summary>
public sealed class UiMcpConfirmationGate : IMcpConfirmationGate
{
    private readonly HashSet<string> _allowed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _denied = new(StringComparer.Ordinal);

    public void Reset()
    {
        _allowed.Clear();
        _denied.Clear();
    }

    public async Task<bool> ConfirmAsync(string tool, string target)
    {
        if (_allowed.Contains(tool))
        {
            return true;
        }

        if (_denied.Contains(tool))
        {
            return false;
        }

        var (allowed, remember) = await Dispatcher.UIThread.InvokeAsync(() =>
            Views.McpConfirmationWindow.ConfirmAsync(tool, target, ResolveOwner())).ConfigureAwait(true);
        if (remember)
        {
            _ = (allowed ? _allowed : _denied).Add(tool);
        }

        return allowed;
    }

    private static Avalonia.Controls.Window? ResolveOwner() =>
        (Avalonia.Application.Current?.ApplicationLifetime
            as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
}
