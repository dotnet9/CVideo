namespace CVideo.Infrastructure.Intelligence.Presets;

/// <summary>
/// 一个 AI 服务预设(设置页「服务预设」的一档):选它 = 把接口地址与模型名填成这家服务的。
/// </summary>
/// <param name="Key">稳定键(随语言不变)。</param>
/// <param name="Name">给人看的名字(品牌名,不翻译)。</param>
/// <param name="BaseUrl">OpenAI 兼容接口地址。</param>
/// <param name="Model">模型名(本地服务留空,由人填自己拉取的)。</param>
/// <param name="NeedsKey">要不要 API Key(本地服务不要)。</param>
public sealed record AiServicePreset(string Key, string Name, string BaseUrl, string Model, bool NeedsKey)
{
    /// <summary>某个接口地址是不是这家服务的:比规范化后的地址,大小写与末尾斜杠不算。</summary>
    public bool Matches(string? baseUrl) => Normalize(BaseUrl) == Normalize(baseUrl);

    private static string Normalize(string? url) => url?.Trim().TrimEnd('/').ToLowerInvariant() ?? string.Empty;
}
