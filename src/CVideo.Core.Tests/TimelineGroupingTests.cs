using CVideo.Core.Media;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>时间轴纯逻辑:月计数按年归组(倒序/合计);样张等距抽取(首尾必含、去撞、不足全取)。</summary>
public sealed class TimelineGroupingTests
{
    [Fact]
    public void GroupMonthsByYear_TotalsAndOrdering()
    {
        var cards = TimelineGrouping.GroupMonthsByYear(
            [("2024-09", 3), ("2024-05", 2), ("2023-11", 7), ("2023-03", 1)]);

        Assert.Equal(2, cards.Count);
        Assert.Equal("2024", cards[0].Year);
        Assert.Equal(5, cards[0].Count);
        Assert.Equal(new[] { "2024-09", "2024-05" }, cards[0].Months);
        Assert.Equal("2023", cards[1].Year);
        Assert.Equal(8, cards[1].Count);
        Assert.Equal(new[] { "2023-11", "2023-03" }, cards[1].Months);
    }

    [Fact]
    public void PickSpread_EvenSampling_KeepsEnds()
    {
        var ids = Enumerable.Range(0, 100).Select(i => $"id{i:000}").ToList();

        var picked = TimelineGrouping.PickSpread(ids, 4);

        Assert.Equal(4, picked.Count);
        Assert.Equal("id000", picked[0]);      // 首张必含
        Assert.Equal("id099", picked[^1]);     // 尾张必含
        Assert.Equal(picked.Distinct().Count(), picked.Count);
    }

    [Fact]
    public void PickSpread_FewerThanCount_ReturnsAll()
    {
        Assert.Equal(["a", "b"], TimelineGrouping.PickSpread(["a", "b"], 4));
        Assert.Empty(TimelineGrouping.PickSpread(["a"], 0));
    }
}
