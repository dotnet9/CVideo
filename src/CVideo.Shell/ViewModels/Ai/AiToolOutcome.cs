using System.Text.Json;
using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels.Ai;

/// <summary>
/// 工具回执讲成一句给人看的话:成功取 payload 压成一行(轨迹与对话流以它为准),
/// 失败取 error(没有就「执行失败」),坏 JSON 截断原样并按失败论。
/// </summary>
internal static class AiToolOutcome
{
    private static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>(是否成功, 那一句话)。</summary>
    public static (bool Ok, string Text) Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ok", out var ok)
                || ok.ValueKind != JsonValueKind.True)
            {
                var error = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("error", out var message)
                    && message.ValueKind == JsonValueKind.String
                        ? message.GetString()
                        : null;
                return (false, string.IsNullOrEmpty(error) ? Tr.R(Lang.Ai.ExecFailed) : error);
            }

            return (true, root.TryGetProperty("payload", out var payload)
                ? JsonSerializer.Serialize(payload, Compact)
                : json);
        }
        catch (JsonException)
        {
            return (false, json.Length > 200 ? json[..200] + "…" : json);
        }
    }
}
