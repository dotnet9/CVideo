using System.Text.Json;
using System.Text.Json.Serialization;

namespace CVideo.Infrastructure.Mcp;

/// <summary>一次 MCP 调用的审计记录(JSONL 落盘 + 内存环)。</summary>
public sealed record McpOperationRecord(
    DateTimeOffset Timestamp,
    string Tool,
    string Target,
    string OperationType,
    bool RequiresConfirmation,
    bool Confirmed,
    bool Succeeded,
    string? Error = null,
    long DurationMs = 0);

/// <summary>
/// MCP 操作审计:最近 100 条内存环 + JSONL 追加文件(超 1MB 轮转 .1.jsonl)。
/// 外部 AI 客户端对图库的每次读写都留痕,cvideo_get_operation_audit 工具可回查。
/// </summary>
public sealed class McpOperationAuditService
{
    private const int MaxRecords = 100;
    private const long MaxLogFileBytes = 1024 * 1024;
    private readonly Lock _syncRoot = new();
    private readonly Queue<McpOperationRecord> _records = new(MaxRecords);
    private readonly string _logFilePath;

    public McpOperationAuditService(string? logFilePath = null)
    {
        _logFilePath = logFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CVideo", "mcp-audit.jsonl");
    }

    public string LogFilePath => _logFilePath;

    public IReadOnlyList<McpOperationRecord> GetRecent()
    {
        lock (_syncRoot)
        {
            return _records.ToArray();
        }
    }

    public void Record(McpOperationRecord record)
    {
        lock (_syncRoot)
        {
            while (_records.Count >= MaxRecords)
            {
                _records.Dequeue();
            }

            _records.Enqueue(record);
        }

        AppendToLogFile(record);
    }

    private void AppendToLogFile(McpOperationRecord record)
    {
        try
        {
            var directory = Path.GetDirectoryName(_logFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(_logFilePath) && new FileInfo(_logFilePath).Length > MaxLogFileBytes)
            {
                var rotatedPath = Path.ChangeExtension(_logFilePath, ".1.jsonl");
                File.Move(_logFilePath, rotatedPath, overwrite: true);
            }

            File.AppendAllText(_logFilePath, JsonSerializer.Serialize(record, JsonOptions) + Environment.NewLine);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 审计落盘失败不影响主流程,内存记录仍然可用。
        }
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
