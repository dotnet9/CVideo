using CVideo.Core.Media;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// 自然语言日期解析:固定「now」断言跨年/跨月边界与左闭右开区间;
/// 整串全匹配才命中,非日期回落关键词;非法月日拒绝。
/// </summary>
public sealed class SearchDateParserTests
{
    private static readonly DateTimeOffset Now = new(2024, 6, 15, 12, 0, 0, TimeSpan.FromHours(8));

    private static long Unix(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();

    [Fact]
    public void ThisYear_CoversJanFirstToNextYear()
    {
        Assert.True(SearchDateParser.TryParse("今年", Now, out var range));
        Assert.Equal(Unix(2024, 1, 1), range.FromUnix);
        Assert.Equal(Unix(2025, 1, 1), range.ToUnix);
        Assert.Equal("2024", range.Label);
    }

    [Fact]
    public void LastYear_And_LastMonth_HandleYearBoundary()
    {
        Assert.True(SearchDateParser.TryParse("去年", Now, out var lastYear));
        Assert.Equal(Unix(2023, 1, 1), lastYear.FromUnix);
        Assert.Equal(Unix(2024, 1, 1), lastYear.ToUnix);

        var december = new DateTimeOffset(2024, 1, 15, 0, 0, 0, TimeSpan.FromHours(8));
        Assert.True(SearchDateParser.TryParse("上个月", december, out var prevMonth));
        Assert.Equal(Unix(2023, 12, 1), prevMonth.FromUnix);
        Assert.Equal(Unix(2024, 1, 1), prevMonth.ToUnix);
    }

    [Theory]
    [InlineData("2024")]
    [InlineData("2024年")]
    public void BareYear_Parses(string query)
    {
        Assert.True(SearchDateParser.TryParse(query, Now, out var range));
        Assert.Equal(Unix(2024, 1, 1), range.FromUnix);
        Assert.Equal(Unix(2025, 1, 1), range.ToUnix);
    }

    [Theory]
    [InlineData("2024年3月")]
    [InlineData("2024-3")]
    [InlineData("2024/03")]
    [InlineData("今年3月")]
    public void YearMonth_VariantsParse(string query)
    {
        Assert.True(SearchDateParser.TryParse(query, Now, out var range));
        Assert.Equal(Unix(2024, 3, 1), range.FromUnix);
        Assert.Equal(Unix(2024, 4, 1), range.ToUnix);
        Assert.Equal("2024-03", range.Label);
    }

    [Fact]
    public void MonthName_WithoutYear_UsesCurrentYear()
    {
        Assert.True(SearchDateParser.TryParse("6月", Now, out var range));
        Assert.Equal(Unix(2024, 6, 1), range.FromUnix);
        Assert.Equal(Unix(2024, 7, 1), range.ToUnix);
    }

    [Fact]
    public void FullDate_SingleDayRange()
    {
        Assert.True(SearchDateParser.TryParse("2024-05-12", Now, out var range));
        Assert.Equal(Unix(2024, 5, 12), range.FromUnix);
        Assert.Equal(Unix(2024, 5, 13), range.ToUnix);
        Assert.Equal("2024-05-12", range.Label);
    }

    [Theory]
    [InlineData("海边")]
    [InlineData("海边2024")]
    [InlineData("1899")]
    [InlineData("2024年13月")]
    [InlineData("")]
    [InlineData(null)]
    public void NonDateQueries_FallBackToKeyword(string? query)
    {
        Assert.False(SearchDateParser.TryParse(query, Now, out _));
    }
}
