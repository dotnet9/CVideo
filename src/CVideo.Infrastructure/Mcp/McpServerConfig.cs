using System.Text.Json;

namespace CVideo.Infrastructure.Mcp;

/// <summary>
/// MCP 服务端配置;持久化在设置文件里(McpEnabled/McpPort/McpToken/McpRequireConfirmation)。
/// 默认端口 17900(Vex 占 17891,两者可同机共存)。
/// </summary>
public sealed record McpServerConfig(
    bool Enabled = false,
    string Host = "127.0.0.1",
    int Port = 17900,
    string? Token = null,
    bool RequireConfirmation = true)
{
    /// <summary>Streamable HTTP 端点(含尾斜杠,与客户端配置一致)。</summary>
    public string Endpoint => $"http://{FormatHost(Host)}:{Port}/mcp/";

    public static string FormatHost(string host) =>
        host.Contains(':') && !host.StartsWith("[") ? $"[{host}]" : host;
}

/// <summary>给外部 AI 客户端(Claude Desktop / Cursor 等)的 mcpServers 配置片段。</summary>
public static class McpClientConfigBuilder
{
    /// <summary>HTTP 直连形态:支持 Streamable HTTP 的客户端直接可用。</summary>
    public static string BuildHttpConfig(string endpoint, string token) => JsonSerializer.Serialize(
        new Dictionary<string, object>
        {
            ["mcpServers"] = new Dictionary<string, object>
            {
                ["cvideo"] = new Dictionary<string, object>
                {
                    ["url"] = endpoint,
                    ["headers"] = new Dictionary<string, string>
                    {
                        ["Authorization"] = $"Bearer {token}",
                    },
                },
            },
        },
        JsonOptions);

    /// <summary>stdio 形态:只讲 stdio 的客户端经桥接脚本连本机 HTTP 服务。</summary>
    public static string BuildStdioConfig(string endpoint, string token, string bridgeScriptPath) =>
        JsonSerializer.Serialize(
            new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    ["cvideo"] = new Dictionary<string, object>
                    {
                        ["command"] = "python",
                        ["args"] = new[] { bridgeScriptPath, "--endpoint", endpoint },
                        ["env"] = new Dictionary<string, string>
                        {
                            ["CVIDEO_MCP_TOKEN"] = token,
                        },
                    },
                },
            },
            JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
}
