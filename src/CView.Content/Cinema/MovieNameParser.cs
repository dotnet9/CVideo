using System.Text.RegularExpressions;

namespace CVideo.Content.Cinema;

/// <summary>从文件名解析出的影片信息;剧集带季集号,电影两项为空。</summary>
public sealed record ParsedMovie(string Title, int? Year, int? Season = null, int? Episode = null)
{
    /// <summary>解析出集号即视为剧集。</summary>
    public bool IsSeries => Episode is not null;
}

/// <summary>
/// 影片文件名解析:剥扩展名与发布标签(1080p/BluRay/x264…),优先取括号/开头的年份;
/// 剧集识别 S01E02 / s1e2 / EP02 / 第2集 等标记,「庆余年.S02E05.2024.mkv」→ (庆余年, 2024, 2, 5)。
/// </summary>
public static partial class MovieNameParser
{
    [GeneratedRegex(@"\b(19\d{2}|20\d{2})\b")]
    private static partial Regex YearPattern();

    [GeneratedRegex(
        @"\b(1080p|720p|2160p|4k|uhd|bluray|blu-ray|bdrip|web-?dl|webrip|hdtv|dvdrip|hdrip|" +
        @"x264|x265|h\.?264|h\.?265|hevc|avc|aac|flac|dts(?:-hd)?|truehd|atmos|ac3|" +
        @"chs|cht|gb|big5|mp3|10bit|hdr|dv|remux|extended|unrated|remastered|repack|proper)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseTagPattern();

    /// <summary>剧集标记:S01E02 / s2e10,允许点、横线做分隔。</summary>
    [GeneratedRegex(@"\b[Ss](\d{1,2})[\s.\-_]?[Ee](\d{1,3})\b")]
    private static partial Regex SeasonEpisodePattern();

    /// <summary>只有集号:EP02 / E02(避免把普通词里的 E 当集,要求边界 + 前面不是字母)。</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])[Ee][Pp]?(\d{1,3})\b")]
    private static partial Regex EpisodeOnlyPattern();

    /// <summary>中文标记:第 2 季 / 第05集;季出现而集未出现时集按 1 处理由调用方决定,这里只记已标注的。</summary>
    [GeneratedRegex(@"第\s*(\d{1,2})\s*季|第\s*(\d{1,4})\s*[集话話期]")]
    private static partial Regex CjkSeasonEpisodePattern();

    public static ParsedMovie Parse(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName).Replace('.', ' ').Replace('_', ' ');

        int? season = null;
        int? episode = null;

        // 先取年份(供搜索与展示),再剥剧集标记,最后滤发布标签。
        int? year = null;
        var yearMatch = YearPattern().Match(stem);
        if (yearMatch.Success)
        {
            year = int.Parse(yearMatch.Groups[1].Value);
            stem = stem[..yearMatch.Index];
        }

        var seMatch = SeasonEpisodePattern().Match(stem);
        if (seMatch.Success)
        {
            season = int.Parse(seMatch.Groups[1].Value);
            episode = int.Parse(seMatch.Groups[2].Value);
            stem = stem[..seMatch.Index];
        }
        else
        {
            var cjk = CjkSeasonEpisodePattern().Match(stem);
            if (cjk.Success)
            {
                if (cjk.Groups[1].Success)
                {
                    season = int.Parse(cjk.Groups[1].Value);
                }

                if (cjk.Groups[2].Success)
                {
                    episode = int.Parse(cjk.Groups[2].Value);
                }

                // 「第2季 第10集」:季在前集在后,季命中后再扫其后片段找集号。
                if (season is not null && episode is null)
                {
                    var rest = stem[(cjk.Index + cjk.Length)..];
                    var next = CjkSeasonEpisodePattern().Match(rest);
                    if (next.Success && next.Groups[2].Success)
                    {
                        episode = int.Parse(next.Groups[2].Value);
                    }
                }

                stem = stem[..cjk.Index];
            }
            else
            {
                var epMatch = EpisodeOnlyPattern().Match(stem);
                if (epMatch.Success)
                {
                    episode = int.Parse(epMatch.Groups[1].Value);
                    stem = stem[..epMatch.Index];
                }
            }
        }

        // 逐段过滤发布标签,保留空格分隔的可读词。
        var title = ReleaseTagPattern().Replace(stem, " ");
        title = Regex.Replace(title, @"\s{2,}", " ").Trim(' ', '-', '(', ')', '[', ']', '.', '~');
        if (title.Length == 0)
        {
            title = Path.GetFileNameWithoutExtension(fileName);
        }

        return new ParsedMovie(title, year, season, episode);
    }
}
