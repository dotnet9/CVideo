namespace CVideo.Infrastructure.Intelligence.Presets;

/// <summary>
/// AI 服务预设目录(原型:DeepSeek · Kimi · GLM · Ollama):
/// 设置页的「服务预设」键按它循环,并按当前接口地址认出当前是哪一家。
/// 地址与模型名只写在这里,界面不再各写一份。
/// </summary>
public static class AiServicePresets
{
    public static readonly AiServicePreset DeepSeek =
        new("deepseek", "DeepSeek", "https://api.deepseek.com", "deepseek-chat", NeedsKey: true);

    public static readonly AiServicePreset Kimi =
        new("kimi", "Kimi", "https://api.moonshot.cn/v1", "moonshot-v1-8k", NeedsKey: true);

    public static readonly AiServicePreset Glm =
        new("glm", "GLM", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", NeedsKey: true);

    public static readonly AiServicePreset Ollama =
        new("ollama", "Ollama", "http://localhost:11434/v1", string.Empty, NeedsKey: false);

    /// <summary>全部预设,按点击循环的顺序。</summary>
    public static readonly IReadOnlyList<AiServicePreset> All = [DeepSeek, Kimi, Glm, Ollama];

    /// <summary>按键找预设(没有返回 null)。</summary>
    public static AiServicePreset? Find(string? key) => All.FirstOrDefault(preset => preset.Key == key);

    /// <summary>按接口地址认当前预设;地址被改过、哪家都不是 = null(界面上算「自定义」)。</summary>
    public static AiServicePreset? Match(string? baseUrl) => All.FirstOrDefault(preset => preset.Matches(baseUrl));
}
