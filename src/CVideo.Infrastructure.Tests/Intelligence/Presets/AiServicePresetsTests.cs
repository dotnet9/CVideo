using CVideo.Infrastructure.Intelligence.Presets;
using Xunit;

namespace CVideo.Infrastructure.Tests.Intelligence.Presets;

/// <summary>AI 服务预设目录:四家按点击循环的顺序排列;按当前接口地址认得出是哪一家,地址被手改过就认不出。</summary>
public sealed class AiServicePresetsTests
{
    [Fact]
    public void All_ListsTheFourPresets_InTheOrderTheKeyCycles()
    {
        Assert.Equal(
            ["deepseek", "kimi", "glm", "ollama"],
            AiServicePresets.All.Select(preset => preset.Key).ToList());
        Assert.Equal(
            ["DeepSeek", "Kimi", "GLM", "Ollama"],
            AiServicePresets.All.Select(preset => preset.Name).ToList());
    }

    [Fact]
    public void Find_ReturnsThePresetByKey_AndNullForUnknownKeys()
    {
        Assert.Same(AiServicePresets.Glm, AiServicePresets.Find("glm"));
        Assert.Null(AiServicePresets.Find("GLM")); // 键区分大小写:界面传的是目录里的键
        Assert.Null(AiServicePresets.Find(null));
        Assert.Null(AiServicePresets.Find(string.Empty));
    }

    [Theory]
    [InlineData("https://api.deepseek.com", "deepseek")]
    [InlineData("HTTPS://API.DEEPSEEK.COM/", "deepseek")] // 大小写与末尾斜杠不算
    [InlineData("  https://open.bigmodel.cn/api/paas/v4  ", "glm")] // 首尾空白不算
    [InlineData("https://api.moonshot.cn/v1", "kimi")]
    [InlineData("http://localhost:11434/v1", "ollama")]
    public void Match_RecognizesThePresetFromItsAddress(string baseUrl, string expectedKey)
    {
        Assert.Equal(expectedKey, AiServicePresets.Match(baseUrl)?.Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://api.deepseek.com/v1")] // 同一家但路径被改过:算人手改的
    [InlineData("https://my-proxy.example/v1")]
    public void Match_IsNullWhenNoPresetOwnsTheAddress(string? baseUrl)
    {
        Assert.Null(AiServicePresets.Match(baseUrl));
    }

    [Fact]
    public void EachPreset_HasItsOwnAddress_AndTheLocalServiceNeedsNoKeyOrModel()
    {
        Assert.Equal(AiServicePresets.All.Count, AiServicePresets.All.Select(preset => preset.BaseUrl).Distinct().Count());

        var local = AiServicePresets.Ollama;
        Assert.False(local.NeedsKey);
        Assert.Equal(string.Empty, local.Model); // 模型名填自己本地拉取的
        Assert.All(AiServicePresets.All.Where(preset => preset != local), preset => Assert.True(preset.NeedsKey));
    }
}
