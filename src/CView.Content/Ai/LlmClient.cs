using System.Text;
using System.Text.Json;

namespace CVideo.Content.Ai;

/// <summary>一条对话消息;tool 角色带 CallId,assistant 的工具调用挂在 ToolCalls。</summary>
public sealed record AiMessage(
    string Role,
    string? Content = null,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    string? ToolCallId = null)
{
    public static AiMessage User(string content) => new("user", content);

    public static AiMessage System(string content) => new("system", content);

    public static AiMessage Assistant(string content) => new("assistant", content);

    public static AiMessage AssistantWithCalls(IReadOnlyList<AiToolCall> calls) => new("assistant", null, calls);

    public static AiMessage ToolResult(string callId, string content) => new("tool", content, null, callId);
}

/// <summary>模型发起的一次工具调用(arguments 是 JSON 字符串,原样透传)。</summary>
public sealed record AiToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>工具定义:OpenAI function 形态(参数 JSON Schema 原样)。</summary>
public sealed record AiToolDef(string Name, string Description, string ParametersJson);

/// <summary>一轮对话结果:文本回复与(或)工具调用;FinishReason 原样保留。</summary>
public sealed record AiChatResult(
    string? Content,
    IReadOnlyList<AiToolCall> ToolCalls,
    string? FinishReason)
{
    public bool HasToolCalls => ToolCalls.Count > 0;
}

/// <summary>
/// LLM 客户端:OpenAI 兼容 chat/completions 协议,DeepSeek/Kimi/GLM/Ollama 一套通吃。
/// 请求构造与响应解析独立成静态方法,采样 JSON 即可全量测试;网络层仅在配置好地址后可用。
/// </summary>
public sealed class LlmClient
{
    private readonly HttpClient _http;

    public LlmClient(HttpClient? httpClient = null) => _http = httpClient ?? new HttpClient();

    /// <summary>发一轮对话;失败抛 HttpRequestException/InvalidOperationException。</summary>
    public async Task<AiChatResult> ChatAsync(
        string baseUrl, string apiKey, string model,
        IReadOnlyList<AiMessage> messages,
        IReadOnlyList<AiToolDef>? tools = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, BuildEndpoint(baseUrl));
        request.Content = new StringContent(
            BuildRequestJson(model, messages, tools), Encoding.UTF8, "application/json");
        if (apiKey.Length > 0)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"LLM 接口返回 {(int)response.StatusCode}:{Truncate(body, 200)}");
        }

        return ParseResponse(body);
    }

    public static string BuildEndpoint(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + "/chat/completions";
    }

    /// <summary>构造请求体;公开以便采样测试。</summary>
    public static string BuildRequestJson(
        string model, IReadOnlyList<AiMessage> messages, IReadOnlyList<AiToolDef>? tools, bool streaming = false)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream,
            new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model);
            writer.WriteStartArray("messages");
            foreach (var message in messages)
            {
                writer.WriteStartObject();
                writer.WriteString("role", message.Role);
                if (message.Content is { } content)
                {
                    writer.WriteString("content", content);
                }
                else
                {
                    writer.WriteNull("content");
                }

                if (message.ToolCalls is { Count: > 0 } calls)
                {
                    writer.WriteStartArray("tool_calls");
                    foreach (var call in calls)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("id", call.Id);
                        writer.WriteString("type", "function");
                        writer.WriteStartObject("function");
                        writer.WriteString("name", call.Name);
                        writer.WriteString("arguments", call.ArgumentsJson);
                        writer.WriteEndObject();
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                }

                if (message.ToolCallId is { } callId)
                {
                    writer.WriteString("tool_call_id", callId);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (streaming)
            {
                writer.WriteBoolean("stream", true);
            }

            if (tools is { Count: > 0 })
            {
                writer.WriteStartArray("tools");
                foreach (var tool in tools)
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "function");
                    writer.WriteStartObject("function");
                    writer.WriteString("name", tool.Name);
                    writer.WriteString("description", tool.Description);
                    // 参数 Schema 是调用方给的 JSON 文本,原样嵌入。
                    using var schema = JsonDocument.Parse(tool.ParametersJson);
                    writer.WritePropertyName("parameters");
                    schema.RootElement.WriteTo(writer);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>解析响应;公开以便采样测试。结构坏掉返回空结果不抛。</summary>
    public static AiChatResult ParseResponse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var choice = document.RootElement.GetProperty("choices")[0];
            var message = choice.GetProperty("message");
            var content = message.TryGetProperty("content", out var contentElement)
                && contentElement.ValueKind == JsonValueKind.String
                    ? contentElement.GetString()
                    : null;

            var calls = new List<AiToolCall>();
            if (message.TryGetProperty("tool_calls", out var callsElement)
                && callsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var call in callsElement.EnumerateArray())
                {
                    var id = call.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                    var function = call.GetProperty("function");
                    var name = function.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                    var arguments = function.TryGetProperty("arguments", out var argsElement)
                        && argsElement.ValueKind == JsonValueKind.String
                            ? argsElement.GetString()
                            : "{}";
                    if (name is not null)
                    {
                        calls.Add(new AiToolCall(id ?? Guid.NewGuid().ToString("N"), name, arguments ?? "{}"));
                    }
                }
            }

            var finish = choice.TryGetProperty("finish_reason", out var finishElement)
                && finishElement.ValueKind == JsonValueKind.String
                    ? finishElement.GetString()
                    : null;
            return new AiChatResult(content, calls, finish);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or IndexOutOfRangeException)
        {
            return new AiChatResult(null, [], null);
        }
    }

    /// <summary>流式一轮:stream=true + SSE 逐块解析;内容增量经 onDelta 回调(累计全文),工具调用整块返回。</summary>
    public async Task<AiChatResult> ChatStreamAsync(
        string baseUrl, string apiKey, string model,
        IReadOnlyList<AiMessage> messages,
        IReadOnlyList<AiToolDef>? tools,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildEndpoint(baseUrl));
        request.Content = new StringContent(
            BuildRequestJson(model, messages, tools, streaming: true), Encoding.UTF8, "application/json");
        if (apiKey.Length > 0)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"LLM 接口返回 {(int)response.StatusCode}:{Truncate(body, 200)}");
        }

        var content = new StringBuilder();
        // 工具调用按 index 分片到达:id/name 首块给,arguments 多块拼。
        var calls = new SortedDictionary<int, (string? Id, string? Name, StringBuilder Args)>();
        var finish = default(string?);

        await foreach (var data in SseDataAsync(response, cancellationToken).ConfigureAwait(false))
        {
            if (data == "[DONE]")
            {
                break;
            }

            try
            {
                using var document = JsonDocument.Parse(data);
                var choice = document.RootElement.GetProperty("choices")[0];
                if (choice.TryGetProperty("finish_reason", out var finishElement)
                    && finishElement.ValueKind == JsonValueKind.String)
                {
                    finish = finishElement.GetString();
                }

                if (!choice.TryGetProperty("delta", out var delta))
                {
                    continue;
                }

                if (delta.TryGetProperty("content", out var contentElement)
                    && contentElement.ValueKind == JsonValueKind.String
                    && contentElement.GetString() is { Length: > 0 } piece)
                {
                    content.Append(piece);
                    onDelta?.Invoke(content.ToString());
                }

                if (delta.TryGetProperty("tool_calls", out var toolCalls)
                    && toolCalls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var call in toolCalls.EnumerateArray())
                    {
                        var index = call.TryGetProperty("index", out var indexElement) && indexElement.TryGetInt32(out var i)
                            ? i : calls.Count;
                        var entry = calls.TryGetValue(index, out var existing)
                            ? existing
                            : (null, null, new StringBuilder());
                        if (call.TryGetProperty("id", out var idElement)
                            && idElement.ValueKind == JsonValueKind.String)
                        {
                            entry.Item1 = idElement.GetString();
                        }

                        if (call.TryGetProperty("function", out var function))
                        {
                            if (function.TryGetProperty("name", out var nameElement)
                                && nameElement.ValueKind == JsonValueKind.String)
                            {
                                entry.Item2 = nameElement.GetString();
                            }

                            if (function.TryGetProperty("arguments", out var argsElement)
                                && argsElement.ValueKind == JsonValueKind.String)
                            {
                                entry.Args.Append(argsElement.GetString());
                            }
                        }

                        calls[index] = entry;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException)
            {
                // 单块解析失败跳过,不让一个坏帧废掉整轮。
            }
        }

        var result = calls.Select(kv => new AiToolCall(
                kv.Value.Item1 ?? Guid.NewGuid().ToString("N"),
                kv.Value.Item2 ?? string.Empty,
                kv.Value.Args.Length == 0 ? "{}" : kv.Value.Args.ToString()))
            .ToList();
        var finalText = content.Length == 0 ? null : content.ToString();
        return new AiChatResult(finalText, result, finish);
    }

    /// <summary>逐条读 SSE data 行(跨行 frame 按 data: 前缀拼接)。</summary>
    private static async IAsyncEnumerable<string> SseDataAsync(
        HttpResponseMessage response, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length > 0 && line.StartsWith("data:", StringComparison.Ordinal))
            {
                yield return line[5..].Trim();
            }
        }
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
