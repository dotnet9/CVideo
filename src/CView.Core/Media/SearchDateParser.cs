using System.Text.RegularExpressions;

namespace CVideo.Core.Media;

/// <summary>搜索命中的拍摄时间范围(左闭右开,Unix 秒)与展示标签。</summary>
public sealed record DateRange(long FromUnix, long ToUnix, string Label);

/// <summary>
/// 搜索栏自然语言日期解析(纯逻辑,离线可测;now 注入便于断言跨年边界):
/// 今年/去年、本月/上个月、yyyy(1900-2099)、yyyy年M月、yyyy-M、yyyy/M、
/// yyyy年M月d日(单日)、今年M月/去年M月、M月(当年)。
/// 整串全匹配才命中,否则回落关键词搜索——「海边2024」仍走关键词。
/// </summary>
public static partial class SearchDateParser
{
    [GeneratedRegex(@"^(19|20)\d{2}年?$")]
    private static partial Regex YearPattern();

    [GeneratedRegex(@"^((19|20)\d{2})[-/年](\d{1,2})月?$")]
    private static partial Regex YearMonthPattern();

    [GeneratedRegex(@"^((19|20)\d{2})[-/年](\d{1,2})月?[-/](\d{1,2})日?$")]
    private static partial Regex FullDatePattern();

    [GeneratedRegex(@"^(今年|去年)?(\d{1,2})月$")]
    private static partial Regex MonthNamePattern();

    public static bool TryParse(string? query, DateTimeOffset now, out DateRange range)
    {
        range = new DateRange(0, 0, string.Empty);
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        var text = query.Trim();
        if (text is "今年" or "this year")
        {
            range = YearRange(now.Year, now.Offset);
            return true;
        }

        if (text is "去年" or "last year")
        {
            range = YearRange(now.Year - 1, now.Offset);
            return true;
        }

        if (text is "本月" or "这个月" or "this month")
        {
            range = MonthRange(now.Year, now.Month, now.Offset);
            return true;
        }

        if (text is "上个月" or "上月" or "last month")
        {
            var (year, month) = now.Month == 1 ? (now.Year - 1, 12) : (now.Year, now.Month - 1);
            range = MonthRange(year, month, now.Offset);
            return true;
        }

        if (YearPattern().IsMatch(text))
        {
            range = YearRange(int.Parse(text.TrimEnd('年')), now.Offset);
            return true;
        }

        var yearMonth = YearMonthPattern().Match(text);
        if (yearMonth.Success && ValidMonth(yearMonth.Groups[3].Value))
        {
            range = MonthRange(int.Parse(yearMonth.Groups[1].Value), int.Parse(yearMonth.Groups[3].Value), now.Offset);
            return true;
        }

        var fullDate = FullDatePattern().Match(text);
        if (fullDate.Success && ValidMonth(fullDate.Groups[3].Value) && ValidDay(fullDate.Groups[4].Value))
        {
            var year = int.Parse(fullDate.Groups[1].Value);
            var month = int.Parse(fullDate.Groups[3].Value);
            var day = int.Parse(fullDate.Groups[4].Value);
            var start = new DateTimeOffset(year, month, day, 0, 0, 0, now.Offset);
            var end = start.AddDays(1);
            range = new DateRange(start.ToUnixTimeSeconds(), end.ToUnixTimeSeconds(),
                $"{year:D4}-{month:D2}-{day:D2}");
            return true;
        }

        var monthName = MonthNamePattern().Match(text);
        if (monthName.Success && ValidMonth(monthName.Groups[2].Value))
        {
            var year = monthName.Groups[1].Value switch
            {
                "今年" => now.Year,
                "去年" => now.Year - 1,
                _ => now.Year,
            };
            range = MonthRange(year, int.Parse(monthName.Groups[2].Value), now.Offset);
            return true;
        }

        return false;
    }

    private static DateRange YearRange(int year, TimeSpan offset) =>
        new(new DateTimeOffset(year, 1, 1, 0, 0, 0, offset).ToUnixTimeSeconds(),
            new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, offset).ToUnixTimeSeconds(),
            year.ToString());

    private static DateRange MonthRange(int year, int month, TimeSpan offset)
    {
        var start = new DateTimeOffset(year, month, 1, 0, 0, 0, offset);
        var end = month == 12
            ? new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, offset)
            : new DateTimeOffset(year, month + 1, 1, 0, 0, 0, offset);
        return new DateRange(start.ToUnixTimeSeconds(), end.ToUnixTimeSeconds(), $"{year:D4}-{month:D2}");
    }

    private static bool ValidMonth(string text) => int.TryParse(text, out var month) && month is >= 1 and <= 12;

    private static bool ValidDay(string text) => int.TryParse(text, out var day) && day is >= 1 and <= 31;
}
