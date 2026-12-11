using System.Globalization;

namespace CVideo.Content.Iptv;

/// <summary>一档节目的回看时间窗。</summary>
public sealed record CatchupWindow(long StartMs, long EndMs);

/// <summary>
/// 把 M3U 的 catchup-source 模板展开成某档节目的回看地址。
/// 支持 ${start}/${end}/${utc}/${utcstart}/${utcend}/${lutc}/${timestamp}/${duration}
/// 及不带 $、URL 编码 %7B 变体;APTV 常见的 ${(b)yyyyMMddHHmmss} 起止写法也覆盖。
/// 模板以 ? 开头时并入基准地址查询串(不丢已有参数);相对地址按频道地址解析。
/// </summary>
public static class CatchupBuilder
{
    public static string? Build(
        string template, string channelUrl, CatchupWindow window)
    {
        var trimmed = template.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var startLocal = LocalFormatted(window.StartMs);
        var endLocal = LocalFormatted(window.EndMs);
        var startEpoch = (window.StartMs / 1000).ToString(CultureInfo.InvariantCulture);
        var endEpoch = (window.EndMs / 1000).ToString(CultureInfo.InvariantCulture);
        var durationMinutes = ((window.EndMs - window.StartMs) / 60000)
            .ToString(CultureInfo.InvariantCulture);

        var expanded = trimmed
            .Replace("${start}", startLocal)
            .Replace("{$start}", startLocal)
            .Replace("%7Bstart%7D", startLocal)
            .Replace("${end}", endLocal)
            .Replace("{$end}", endLocal)
            .Replace("%7Bend%7D", endLocal)
            .Replace("${utc}", startEpoch)
            .Replace("${utcstart}", startEpoch)
            .Replace("${utcend}", endEpoch)
            .Replace("${lutc}", startEpoch)
            .Replace("${timestamp}", startEpoch)
            .Replace("${duration}", durationMinutes)
            .Replace("${(b)yyyyMMddHHmmss}", startLocal)
            .Replace("{(b)yyyyMMddHHmmss}", startLocal)
            .Replace("${(e)yyyyMMddHHmmss}", endLocal)
            .Replace("{(e)yyyyMMddHHmmss}", endLocal)
            .Replace("&amp;", "&");

        // ? 开头 = 追加查询串,不丢频道地址里已有的参数。
        if (expanded.StartsWith('?'))
        {
            var query = expanded[1..];
            return channelUrl.Contains('?', StringComparison.Ordinal)
                ? $"{channelUrl}&{query}"
                : $"{channelUrl}?{query}";
        }

        return Uri.TryCreate(expanded, UriKind.Absolute, out var absolute) ? absolute.ToString()
            : Uri.TryCreate(new Uri(channelUrl), expanded, out var relative) ? relative.ToString()
            : null;
    }

    private static string LocalFormatted(long ms)
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(
            DateTimeOffset.FromUnixTimeMilliseconds(ms).DateTime);
        return DateTimeOffset.FromUnixTimeMilliseconds(ms)
            .ToOffset(offset)
            .ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
    }
}
