using CVideo.Infrastructure.Intelligence;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 审批档归一与闸门:用户没填档时落到产品默认档(卡带 = 原型默认的「高危询问」);
/// 旧免审批开关仍优先;闸门按风险分级——只读永不问,常规写只有「每次询问」问,高危「自动」以外都问。
/// </summary>
public sealed class AiPolicyApprovalModeTests
{
    [Theory]
    [InlineData(null, false, "highrisk", "highrisk")] // 没填档:产品默认
    [InlineData("", false, "highrisk", "highrisk")]
    [InlineData(" HighRisk ", false, "each", "highrisk")] // 用户选过的档照旧(去空白、不分大小写)
    [InlineData("bogus", false, "highrisk", "highrisk")] // 非法值 = 没填
    [InlineData(null, true, "highrisk", "auto")] // 旧 AiAutoApprove 开关优先于产品默认
    [InlineData(null, false, "nonsense", "each")] // 默认档本身非法:回 each
    [InlineData(null, false, null, "each")] // 没给默认档:回 each
    [InlineData("bogus", false, null, "each")] // 既有行为不变
    public void NormalizeApprovalMode_FallsBackToTheProductDefault(
        string? mode, bool legacyAutoApprove, string? defaultMode, string expected)
    {
        Assert.Equal(expected, AiPolicy.NormalizeApprovalMode(mode, legacyAutoApprove, defaultMode));
    }

    [Fact]
    public void ShouldAsk_FollowsThePrototypeRule()
    {
        // 只读工具:任何档都不问
        Assert.False(AiPolicy.ShouldAsk(AiToolKind.Read, AiToolRisk.High, "each"));
        // 常规写(播放 / 收藏 / 建歌单):只有「每次询问」问
        Assert.True(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.Normal, "each"));
        Assert.False(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.Normal, "highrisk"));
        Assert.False(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.Normal, "auto"));
        // 高危(添加 / 删除电台源):「自动」以外都问
        Assert.True(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.High, "each"));
        Assert.True(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.High, "highrisk"));
        Assert.False(AiPolicy.ShouldAsk(AiToolKind.Write, AiToolRisk.High, "auto"));
    }
}
