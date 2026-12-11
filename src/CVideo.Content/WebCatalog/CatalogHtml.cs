using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace CVideo.Content.WebCatalog;

/// <summary>
/// 网页影视源的 HTML 工具:正则统一 Singleline(等价 Swift dotMatchesLineSeparators)、
/// 按模式缓存编译、取首组/全匹配/块切片/去标签/补地址。
/// </summary>
public static class CatalogHtml
{
    private static readonly ConcurrentDictionary<string, Regex> RegexCache = new();

    private static Regex Pattern(string pattern) =>
        RegexCache.GetOrAdd(pattern, p => new Regex(p, RegexOptions.Singleline | RegexOptions.Compiled, TimeSpan.FromSeconds(5)));

    /// <summary>首个匹配的指定捕获组;没有匹配返回 null。</summary>
    public static string? First(string pattern, string text, int group = 1)
    {
        var match = Pattern(pattern).Match(text);
        if (!match.Success || group >= match.Groups.Count)
        {
            return null;
        }

        return match.Groups[group].Success ? match.Groups[group].Value : null;
    }

    /// <summary>全部整匹配文本。</summary>
    public static IReadOnlyList<string> FullMatches(string pattern, string text) =>
        Pattern(pattern).Matches(text).Select(m => m.Value).ToList();

    /// <summary>
    /// 从每个匹配的「标签结尾」切到下一个匹配的起点(等价脚本的 block 切片),末段到文末。
    /// </summary>
    public static IReadOnlyList<string> Blocks(string pattern, string text)
    {
        var matches = Pattern(pattern).Matches(text);
        if (matches.Count == 0)
        {
            return [];
        }

        var result = new List<string>(matches.Count);
        for (var i = 0; i < matches.Count; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            if (end > start)
            {
                result.Add(text[start..end]);
            }
        }

        return result;
    }

    /// <summary>去 script/style/标签并还原常见 HTML 实体。</summary>
    public static string StripTags(string text)
    {
        var value = Regex.Replace(text, @"<script[\s\S]*?</script>", string.Empty);
        value = Regex.Replace(value, @"<style[\s\S]*?</style>", string.Empty);
        value = Regex.Replace(value, @"<[^>]*>", string.Empty);
        value = value.Replace("&nbsp;", " ")
            .Replace("&amp;", "&")
            .Replace("&quot;", "\"")
            .Replace("&#39;", "'");
        return value.Trim();
    }

    /// <summary>补全协议与站点前缀,并还原 HTML 实体。</summary>
    public static string FixUrl(string raw, string baseUrl)
    {
        var value = raw.Trim().Replace("&amp;", "&");
        if (value.Length == 0)
        {
            return string.Empty;
        }

        if (value.StartsWith("//", StringComparison.Ordinal))
        {
            value = "https:" + value;
        }

        if (value.StartsWith('/', StringComparison.Ordinal))
        {
            value = baseUrl + value;
        }

        return value;
    }

    /// <summary>折叠连续空白并去首尾。</summary>
    public static string Collapse(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();

    /// <summary>
    /// 从单个 &lt;img …&gt; 标签里挑「最大的一张」:srcset 最大宽度项 &gt;
    /// data-original/data-src 等懒加载属性 &gt; src。
    /// </summary>
    public static string? BestImageUrl(string tag, string baseUrl)
    {
        var srcset = First(@"srcset=""([^""]+)""", tag);
        if (srcset is not null)
        {
            var best = LargestFromSrcset(srcset);
            if (best is not null)
            {
                return FixUrl(best, baseUrl);
            }
        }

        foreach (var attribute in new[] { "data-original", "data-src", "data-lazy-src", "data-echo", "data-url" })
        {
            var raw = First(attribute + "=\"([^\"]+)\"", tag);
            if (!string.IsNullOrEmpty(raw) && !raw.StartsWith("data:", StringComparison.Ordinal))
            {
                return FixUrl(raw, baseUrl);
            }
        }

        var src = First(@"<img[^>]+src=""([^""]+)""", tag);
        if (!string.IsNullOrEmpty(src) && !src.StartsWith("data:", StringComparison.Ordinal))
        {
            return FixUrl(src, baseUrl);
        }

        return null;
    }

    private static string? LargestFromSrcset(string srcset)
    {
        string? bestUrl = null;
        var bestWeight = -1.0;
        foreach (var part in srcset.Split(','))
        {
            var pieces = part.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (pieces.Length == 0 || string.IsNullOrEmpty(pieces[0]))
            {
                continue;
            }

            var weight = 1.0;
            if (pieces.Length > 1)
            {
                var descriptor = pieces[1].TrimEnd('w', 'x');
                if (double.TryParse(descriptor, out var parsed))
                {
                    weight = pieces[1].EndsWith('w') ? parsed : parsed * 1000;
                }
            }

            if (weight > bestWeight)
            {
                bestWeight = weight;
                bestUrl = pieces[0];
            }
        }

        return bestUrl;
    }
}
