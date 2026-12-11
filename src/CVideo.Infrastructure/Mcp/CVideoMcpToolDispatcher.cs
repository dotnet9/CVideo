using System.Text.Json;
using CVideo.Infrastructure.Intelligence;
using ModelContextProtocol.Protocol;
using McpSdk = ModelContextProtocol.Server;

namespace CVideo.Infrastructure.Mcp;

/// <summary>MCP 工具/资源分发契约;主机只认这个接口,测试可换假实现。</summary>
public interface ICVideoMcpToolDispatcher
{
    ListToolsResult ListTools();

    Task<CallToolResult> CallToolAsync(string name, JsonElement? arguments, CancellationToken cancellationToken = default);

    Task<ListResourcesResult> ListResourcesAsync(CancellationToken cancellationToken = default);

    ReadResourceResult ReadResource(string uri);
}

/// <summary>
/// CVideo 的 MCP 工具分发器:把助手的 73 件工具(AiToolCatalog)原样暴露给外部 AI 客户端,
/// 另加 cvideo_get_operation_audit / cvideo_get_app_status 两件管理工具与一个库状态资源。
///
/// 与 Vex 的差异:Vex 的工具操作编辑器状态必须回 UI 线程;CVideo 的 AiTools 打 SQLite/文件,
/// 天然线程安全,直接异步分发即可。写操作(Kind=Write)在「需要确认」开启时走确认门,
/// 拒绝与成败全部进审计。
/// </summary>
public sealed class CVideoMcpToolDispatcher : ICVideoMcpToolDispatcher
{
    public const string StatusResourceUri = "cvideo://library/status";
    public const string AuditToolName = "cvideo_get_operation_audit";
    public const string AppStatusToolName = "cvideo_get_app_status";

    private const string EmptySchema = """{"type":"object","properties":{},"additionalProperties":false}""";
    private const string AuditToolSchema = """
        {"type":"object","properties":{"limit":{"type":"integer","minimum":1,"maximum":100,"description":"返回最近 N 条,默认 20"}},"additionalProperties":false}
        """;

    private readonly Func<AiTools?> _toolsProvider;
    private readonly Func<string?> _libraryPathProvider;
    private readonly Func<bool> _requireConfirmation;
    private readonly IMcpConfirmationGate _confirmationGate;
    private readonly McpOperationAuditService _audit;
    private readonly Dictionary<string, AiToolSpec> _specs;

    public CVideoMcpToolDispatcher(
        Func<AiTools?> toolsProvider,
        Func<string?> libraryPathProvider,
        Func<bool> requireConfirmation,
        IMcpConfirmationGate confirmationGate,
        McpOperationAuditService audit,
        IReadOnlySet<AiToolModule>? modules = null)
    {
        _toolsProvider = toolsProvider;
        _libraryPathProvider = libraryPathProvider;
        _requireConfirmation = requireConfirmation;
        _confirmationGate = confirmationGate;
        _audit = audit;
        var all = AiToolCatalog.Build();
        _specs = (modules is null ? all : all.Where(s => modules.Contains(s.Module)))
            .ToDictionary(s => s.Def.Name, StringComparer.Ordinal);
    }

    public ListToolsResult ListTools()
    {
        var tools = new List<Tool>(_specs.Count + 2);
        foreach (var spec in _specs.Values)
        {
            tools.Add(Tool(spec.Def.Name, spec.Def.Description, spec.Def.ParametersJson));
        }

        tools.Add(Tool(AppStatusToolName, "获取 CVideo 当前图库与 MCP 服务状态(库路径、工具数、确认策略)", EmptySchema));
        tools.Add(Tool(AuditToolName, "回查 MCP 操作审计(最近的读写记录,含拒绝与失败)", AuditToolSchema));
        return new ListToolsResult { Tools = tools };
    }

    public async Task<CallToolResult> CallToolAsync(
        string name, JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        var toolName = NormalizeToolName(name);
        var started = DateTimeOffset.Now;
        try
        {
            var result = await InvokeAsync(toolName, arguments, cancellationToken);
            RecordAudit(toolName, arguments, started, succeeded: true, error: null, confirmed: true);
            return TextResult(result);
        }
        catch (Exception exception)
        {
            var rejected = exception is McpConfirmationRejectedException;
            RecordAudit(toolName, arguments, started,
                succeeded: false, error: exception.Message, confirmed: !rejected);
            return TextResult(exception.Message, isError: true);
        }
    }

    public Task<ListResourcesResult> ListResourcesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ListResourcesResult
        {
            Resources =
            [
                new Resource
                {
                    Uri = StatusResourceUri,
                    Name = "library-status",
                    Description = "CVideo 当前图库状态(路径、MCP 配置、可用工具数)",
                    MimeType = "application/json",
                },
            ],
        });

    public ReadResourceResult ReadResource(string uri)
    {
        if (!uri.Equals(StatusResourceUri, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"未知资源:{uri}");
        }

        return new ReadResourceResult
        {
            Contents =
            [
                new TextResourceContents
                {
                    Uri = StatusResourceUri,
                    MimeType = "application/json",
                    Text = BuildStatusJson(),
                },
            ],
        };
    }

    private async Task<string> InvokeAsync(string toolName, JsonElement? arguments, CancellationToken cancellationToken)
    {
        if (toolName == AuditToolName)
        {
            var limit = 20;
            if (arguments is { ValueKind: JsonValueKind.Object } args
                && args.TryGetProperty("limit", out var limitElement)
                && limitElement.TryGetInt32(out var parsed))
            {
                limit = Math.Clamp(parsed, 1, 100);
            }

            var recent = _audit.GetRecent().TakeLast(limit).Reverse();
            return JsonSerializer.Serialize(recent, McpOperationAuditService.JsonOptions);
        }

        if (toolName == AppStatusToolName)
        {
            return BuildStatusJson();
        }

        var tools = _toolsProvider()
            ?? throw new InvalidOperationException("图库未打开:先在 CVideo 里打开一个图库再用工具。");
        if (!_specs.TryGetValue(toolName, out var spec))
        {
            throw new InvalidOperationException($"未知工具:{toolName}");
        }

        var target = DescribeTarget(arguments);
        if (spec.NeedsApproval && _requireConfirmation())
        {
            var allowed = await _confirmationGate.ConfirmAsync(toolName, target).ConfigureAwait(false);
            if (!allowed)
            {
                throw new McpConfirmationRejectedException($"用户拒绝执行 {toolName}({target})");
            }
        }

        var argumentsJson = arguments is { ValueKind: JsonValueKind.Object } value
            ? value.GetRawText()
            : "{}";
        return await tools.DispatchAsync(toolName, argumentsJson).ConfigureAwait(false);
    }

    /// <summary>状态 JSON:资源读取与管理工具共用。</summary>
    private string BuildStatusJson()
    {
        var libraryPath = _libraryPathProvider();
        return JsonSerializer.Serialize(new
        {
            app = "cvideo",
            libraryPath,
            libraryOpen = !string.IsNullOrEmpty(libraryPath),
            toolCount = _specs.Count + 2,
            requireConfirmation = _requireConfirmation(),
            endpoint = StatusResourceUri,
        }, McpOperationAuditService.JsonOptions);
    }

    /// <summary>给确认弹窗与审计看的调用摘要:取第一个字符串参数值,截 80 字符。</summary>
    public static string DescribeTarget(JsonElement? arguments)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } args)
        {
            return string.Empty;
        }

        foreach (var property in args.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String
                && property.Value.GetString() is { Length: > 0 } text)
            {
                return text.Length <= 80 ? text : text[..80] + "…";
            }
        }

        return string.Empty;
    }

    private void RecordAudit(
        string toolName, JsonElement? arguments, DateTimeOffset started, bool succeeded, string? error, bool confirmed)
    {
        var spec = _specs.GetValueOrDefault(toolName);
        _audit.Record(new McpOperationRecord(
            DateTimeOffset.Now,
            toolName,
            DescribeTarget(arguments),
            toolName == AuditToolName || toolName == AppStatusToolName ? "manage" : spec?.Kind.ToString().ToLowerInvariant() ?? "unknown",
            spec?.NeedsApproval ?? false,
            confirmed,
            succeeded,
            error,
            (long)(DateTimeOffset.Now - started).TotalMilliseconds));
    }

    private static Tool Tool(string name, string description, string inputSchema)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(inputSchema) ? EmptySchema : inputSchema);
        return new Tool { Name = name, Description = description, InputSchema = document.RootElement.Clone() };
    }

    private static CallToolResult TextResult(string text, bool isError = false) => new()
    {
        Content = [new TextContentBlock { Text = text }],
        IsError = isError,
    };

    private static string NormalizeToolName(string name) => name.Replace('.', '_');

    /// <summary>确认门拒绝:走 IsError 结果而不是异常逃逸,审计记「已确认=false」。</summary>
    private sealed class McpConfirmationRejectedException(string message) : Exception(message);
}
