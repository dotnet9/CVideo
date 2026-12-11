using CVideo.Shell.ViewModels.Ai.Input;
using Xunit;

namespace CVideo.Shell.Tests.Ai;

/// <summary>行动候选:回复里的「A. … / B. …」或「选项A: …」分叉抽成可点 chips。</summary>
public sealed class AiActionChoicesTests
{
    [Fact]
    public void LetteredLines_BecomeChoices()
    {
        var choices = AiActionChoices.Extract("可以这样:\nA. 按专辑整理\nB、按年份整理\nC) 先不整理\n完毕。");

        Assert.Equal(new[] { "按专辑整理", "按年份整理", "先不整理" }, choices);
    }

    [Fact]
    public void OptionPrefixedLines_BecomeChoices()
    {
        var choices = AiActionChoices.Extract("选项A: 只看新入库的\n选项B:全部都看");

        Assert.Equal(new[] { "只看新入库的", "全部都看" }, choices);
    }

    [Fact]
    public void TrailingPeriods_AreTrimmed()
    {
        var choices = AiActionChoices.Extract("A. 整理专辑。\nB. 扫描曲库.");

        Assert.Equal(new[] { "整理专辑", "扫描曲库" }, choices);
    }

    [Fact]
    public void TooShort_TooLong_AndRepeatedLines_AreSkipped()
    {
        var tooLong = new string('长', 61);
        var choices = AiActionChoices.Extract(
            $"A. 去\nB. {tooLong}\nC. 同一个\nC. 同一个\nD. 留下\nE.\nF.  :");

        Assert.Equal(new[] { "同一个", "留下" }, choices);
    }

    [Fact]
    public void AtMostFourChoices()
    {
        var choices = AiActionChoices.Extract("A. 甲一\nB. 乙二\nC. 丙三\nD. 丁四\nE. 戊五\nF. 己六");

        Assert.Equal(new[] { "甲一", "乙二", "丙三", "丁四" }, choices);
    }

    [Fact]
    public void PlainReplies_AndOversizedReplies_GiveNothing()
    {
        Assert.Empty(AiActionChoices.Extract(string.Empty));
        Assert.Empty(AiActionChoices.Extract("好的,这就去办。"));
        Assert.Empty(AiActionChoices.Extract("AB. 这不是分叉"));
        Assert.Empty(AiActionChoices.Extract("A" + new string('字', 4000))); // 超过 4000 字不看
    }
}
