using System.Text.RegularExpressions;

namespace CVideo.Content.Iptv;

/// <summary>M3U 播放列表里的一条原始记录。</summary>
public sealed record M3UEntry(
    string Name,
    string RawName,
    string? TvgId,
    string? LogoUrl,
    string? GroupTitle,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    bool IsHls,
    string? CatchUpSource,
    int? CatchUpDays);

/// <summary>一个频道挑出来的最佳线路:同频道多条线路时主线路带备选。</summary>
public sealed record M3UChannelCandidate(
    string Key,
    string Name,
    string? GroupTitle,
    M3UEntry Entry,
    int Quality,
    string? QualityLabel,
    int LineCount,
    IReadOnlyList<M3UEntry> AlternateEntries);

/// <summary>
/// IPTV 的 M3U 播放列表解析与择线:纯文本处理不发请求,便于单独检查。
/// 支持 EXTINF 属性、EXTGRP、EXTVLCOPT、头部 catchup 默认值与同名频道择优。
/// </summary>
public static partial class M3UPlaylist
{
    private const string ExtInfMark = "#EXTINF:";
    private const string ExtGrpMark = "#EXTGRP:";
    private const string ExtVlcOptMark = "#EXTVLCOPT:";
    private const string HeaderMark = "#EXTM3U";

    [GeneratedRegex(@"(\d{3,4})[pi]", RegexOptions.IgnoreCase)]
    private static partial Regex QualityPattern();

    [GeneratedRegex(@"\s*\(\d{3,4}[pi]\)$", RegexOptions.IgnoreCase)]
    private static partial Regex SuffixResPattern();

    [GeneratedRegex(@"\s*\(\d[Kk]\)$")]
    private static partial Regex Suffix4KPattern();

    [GeneratedRegex(@"\s*\((HD|SD)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex SuffixHdPattern();

    /// <summary>头部声明的 EPG 地址:APTV 常用 url-tvg 或 x-tvg-url。</summary>
    public static string? ExtractEpgUrl(string text)
    {
        foreach (var line in text.Split('\n').Take(8))
        {
            if (!line.StartsWith(HeaderMark, StringComparison.Ordinal))
            {
                break;
            }

            var values = new Dictionary<string, string>();
            ScanAttributes(line[HeaderMark.Length..], values);
            if (values.TryGetValue("url-tvg", out var epg) && epg.Length > 0)
            {
                return epg;
            }

            if (values.TryGetValue("x-tvg-url", out epg) && epg.Length > 0)
            {
                return epg;
            }
        }

        return null;
    }

    /// <summary>解析整份播放列表。</summary>
    public static IReadOnlyList<M3UEntry> Parse(string text)
    {
        var entries = new List<M3UEntry>();
        var headerDefaults = new Dictionary<string, string>();
        Pending? pending = null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith(HeaderMark, StringComparison.Ordinal))
            {
                ScanAttributes(line[HeaderMark.Length..], headerDefaults);
                continue;
            }

            if (line.StartsWith(ExtInfMark, StringComparison.Ordinal))
            {
                pending = ParseExtInf(line[ExtInfMark.Length..]);
                // APTV 等列表把回看默认值写在头部。
                if (pending.CatchUpSource is null)
                {
                    pending = pending with { CatchUpSource = ValueOrNull(headerDefaults, "catchup-source") };
                }

                if (pending.CatchUpDays is null)
                {
                    pending = pending with { CatchUpDays = IntOrNull(headerDefaults, "catchup-days") };
                }

                continue;
            }

            if (line.StartsWith(ExtGrpMark, StringComparison.Ordinal))
            {
                if (pending is not null)
                {
                    pending = pending with { GroupTitle = line[ExtGrpMark.Length..].Trim() };
                }

                continue;
            }

            if (line.StartsWith(ExtVlcOptMark, StringComparison.Ordinal))
            {
                pending = ApplyVlcOption(line[ExtVlcOptMark.Length..], pending);
                continue;
            }

            if (line.StartsWith('#') || pending is null)
            {
                continue;
            }

            var item = pending;
            pending = null;
            var name = item.DisplayName.Length > 0 ? item.DisplayName : item.TvgName ?? "未命名频道";
            entries.Add(new M3UEntry(
                name, item.RawName, ValueOrNull(item.Values, "tvg-id"), ValueOrNull(item.Values, "tvg-logo"),
                item.GroupTitle, line, item.Headers, IsHls(line), item.CatchUpSource, item.CatchUpDays));
        }

        return entries;
    }

    /// <summary>同一频道多线路择优:主线路评分最高,其余去重后最多留三条备选。</summary>
    public static IReadOnlyList<M3UChannelCandidate> BestChannels(IEnumerable<M3UEntry> entries)
    {
        var grouped = new Dictionary<string, List<M3UChannelCandidate>>();
        foreach (var entry in entries)
        {
            if (!IsPlayableUrl(entry.Url))
            {
                continue;
            }

            var quality = QualityValue(entry.RawName);
            var candidate = new M3UChannelCandidate(
                DedupeKey(entry), entry.Name, entry.GroupTitle, entry, quality,
                quality > 0 ? $"{quality}p" : null, 1, []);
            grouped.GetOrCreate(candidate.Key).Add(candidate);
        }

        var result = new List<M3UChannelCandidate>();
        foreach (var list in grouped.Values)
        {
            var sorted = list.OrderByDescending(Score).ToList();
            if (sorted.Count == 0)
            {
                continue;
            }

            var best = sorted[0];
            var seen = new HashSet<string>(StringComparer.Ordinal) { best.Entry.Url };
            var alternates = new List<M3UEntry>();
            foreach (var candidate in sorted.Skip(1))
            {
                if (seen.Add(candidate.Entry.Url))
                {
                    alternates.Add(candidate.Entry);
                    if (alternates.Count == 3)
                    {
                        break;
                    }
                }
            }

            result.Add(best with { AlternateEntries = alternates, LineCount = 1 + alternates.Count });
        }

        return result
            .OrderBy(c => c.Name, StringComparer.CurrentCulture)
            .ThenBy(c => c.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>去掉画质与状态标记,保留干净频道名。</summary>
    public static string CleanName(string raw)
    {
        var name = raw;
        foreach (var marker in new[] { "[Geo-blocked]", "[Not 24/7]", "[24/7]" })
        {
            name = name.Replace(marker, string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        // 标记移除后可能留下尾随空格,先收拢再做结尾后缀匹配。
        name = name.Trim();
        foreach (var pattern in new[] { SuffixResPattern(), Suffix4KPattern(), SuffixHdPattern() })
        {
            name = pattern.Replace(name, string.Empty);
        }

        return name.Trim();
    }

    private sealed record Pending(
        string DisplayName,
        string RawName,
        string? TvgName,
        string? GroupTitle,
        string? CatchUpSource,
        int? CatchUpDays,
        IReadOnlyDictionary<string, string> Values,
        IReadOnlyDictionary<string, string> Headers);

    private static Pending ParseExtInf(string body)
    {
        // 属性与展示名之间以第一个引号外的逗号分隔。
        var inQuote = false;
        var splitIndex = -1;
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '"')
            {
                inQuote = !inQuote;
            }
            else if (body[i] == ',' && !inQuote)
            {
                splitIndex = i;
                break;
            }
        }

        var attributeText = splitIndex >= 0 ? body[..splitIndex] : body;
        var displayName = (splitIndex >= 0 ? body[(splitIndex + 1)..] : string.Empty).Trim();

        var values = new Dictionary<string, string>();
        ScanAttributes(attributeText, values);
        var headers = new Dictionary<string, string>();
        if (values.TryGetValue("http-user-agent", out var userAgent) && userAgent.Length > 0)
        {
            headers["User-Agent"] = userAgent;
        }

        var referer = values.TryGetValue("http-referer", out var r1) ? r1
            : values.TryGetValue("http-referrer", out var r2) ? r2 : null;
        if (referer is { Length: > 0 })
        {
            headers["Referer"] = referer;
        }

        return new Pending(
            CleanName(displayName),
            displayName,
            NullableValue(values, "tvg-name") is { } tvgName ? CleanName(tvgName) : null,
            ValueOrNull(values, "group-title"),
            ValueOrNull(values, "catchup-source"),
            IntOrNull(values, "catchup-days"),
            values,
            headers);
    }

    private static Pending ApplyVlcOption(string option, Pending? pending)
    {
        if (pending is null)
        {
            return pending!;
        }

        var trimmed = option.Trim();
        var headers = new Dictionary<string, string>(pending.Headers);
        if (trimmed.StartsWith("http-referrer=", StringComparison.Ordinal))
        {
            var value = trimmed["http-referrer=".Length..];
            if (value.Length > 0)
            {
                headers["Referer"] = value;
            }
        }
        else if (trimmed.StartsWith("http-user-agent=", StringComparison.Ordinal))
        {
            var value = trimmed["http-user-agent=".Length..];
            if (value.Length > 0)
            {
                headers["User-Agent"] = value;
            }
        }

        return pending with { Headers = headers };
    }

    /// <summary>扫描 key="value" 属性(值必须带引号);key 一律转小写。</summary>
    private static void ScanAttributes(string text, Dictionary<string, string> into)
    {
        var index = 0;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            var keyStart = index;
            while (index < text.Length && text[index] != '=' && !char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            var key = text[keyStart..index].ToLowerInvariant();
            if (index >= text.Length || text[index] != '=')
            {
                continue;
            }

            index++;
            if (index >= text.Length || text[index] != '"')
            {
                continue;
            }

            index++;
            var valueStart = index;
            while (index < text.Length && text[index] != '"')
            {
                index++;
            }

            into[key] = text[valueStart..index];
            index++;
        }
    }

    /// <summary>同频道去重键:tvg-id(@后视为画质后缀)或标准化频道名。</summary>
    private static string DedupeKey(M3UEntry entry)
    {
        var tvgId = entry.TvgId?.ToLowerInvariant();
        if (!string.IsNullOrEmpty(tvgId))
        {
            var at = tvgId.IndexOf('@');
            return at >= 0 ? tvgId[..at] : tvgId;
        }

        return CleanName(entry.Name).ToLowerInvariant().Replace(" ", string.Empty);
    }

    private static int QualityValue(string name)
    {
        var match = QualityPattern().Match(name);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var value))
        {
            return value;
        }

        var lower = name.ToLowerInvariant();
        return lower.Contains("4k") || lower.Contains("uhd") ? 2160 : 0;
    }

    private static int Score(M3UChannelCandidate candidate)
    {
        var entry = candidate.Entry;
        var value = candidate.Quality;
        if (entry.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value += 10;
        }

        if (entry.IsHls)
        {
            value += 6;
        }

        var lower = entry.RawName.ToLowerInvariant();
        if (lower.Contains("not 24/7"))
        {
            value -= 3;
        }

        if (lower.Contains("geo-blocked"))
        {
            value -= 4;
        }

        if (string.Equals(entry.GroupTitle, "undefined", StringComparison.OrdinalIgnoreCase))
        {
            value -= 1;
        }

        return value;
    }

    private static bool IsHls(string url) => url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlayableUrl(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string? ValueOrNull(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    private static int? IntOrNull(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && int.TryParse(value, out var number) ? number : null;

    private static string? NullableValue(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : null;
}

/// <summary>Dictionary 扩展:GetOrCreate 通道。</summary>
internal static class DictionaryExtensions
{
    public static TValue GetOrCreate<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key)
        where TKey : notnull
        where TValue : new()
    {
        if (dictionary.TryGetValue(key, out var value))
        {
            return value;
        }

        var created = new TValue();
        dictionary[key] = created;
        return created;
    }
}
