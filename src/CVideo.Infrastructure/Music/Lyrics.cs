using System.Globalization;
using System.Text.RegularExpressions;

namespace CVideo.Infrastructure.Music;

/// <summary>
/// 歌词查找与 LRC 解析:同目录同名 .lrc 优先(无需开音频),回落读音频内嵌歌词(TagLib
/// 的 ID3 USLT / FLAC LYRICS / MP4 ©lyr);内嵌文本带 [mm:ss] 时间戳按同步歌词解析,
/// 否则整段作纯文本展示。都找不到返回空。
/// </summary>
public static class LyricsLookup
{
    /// <summary>按给定文本解析歌词(LRC 或纯文本;在线歌/测试注入用,不做文件查找)。</summary>
    public static LyricsLookup.Lyrics? FindByText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return LrcParser.Parse(text) ?? new LyricsLookup.Lyrics([(0, text.Trim())], Synced: false);
    }

    /// <summary>同步歌词行(时间升序);纯文本歌词为单行 TimeMs=0。</summary>
    public sealed record Lyrics(IReadOnlyList<(long TimeMs, string Text)> Lines, bool Synced);

    public static LyricsLookup.Lyrics? Find(string audioPath, string? fallbackText = null)
    {
        // 1) 同目录同名 .lrc 旁挂(改歌名不破坏,存在即权威)。
        var lrcPath = Path.ChangeExtension(audioPath, ".lrc");
        if (File.Exists(lrcPath))
        {
            var parsed = LrcParser.Parse(File.ReadAllText(lrcPath));
            if (parsed is not null)
            {
                return parsed;
            }
        }

        // 2) 内嵌歌词(TagLib;坏音频/无标签静默回落)。
        try
        {
            using var file = TagLib.File.Create(audioPath);
            var text = file.Tag?.Lyrics;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var parsed = LrcParser.Parse(text);
                if (parsed is not null)
                {
                    return parsed;
                }

                return new LyricsLookup.Lyrics([(0, text.Trim())], Synced: false);
            }
        }
        catch (Exception)
        {
            // 非 TagLib 支持的格式/损坏文件:歌词路径静默放弃。
        }

        // 3) 调用方显式给的文本(测试/AI 工具注入)。
        if (!string.IsNullOrWhiteSpace(fallbackText))
        {
            return LrcParser.Parse(fallbackText) ?? new LyricsLookup.Lyrics([(0, fallbackText.Trim())], Synced: false);
        }

        return null;
    }
}

/// <summary>LRC 文本解析(纯逻辑,离线可测):[mm:ss.xx] 可多个一行,支持 [offset:+/-ms] 全局偏移,乱序输入自动排序。</summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,2}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex TimestampPattern();

    [GeneratedRegex(@"\[offset:\s*([+-]?\d+)\]")]
    private static partial Regex OffsetPattern();

    public static LyricsLookup.Lyrics? Parse(string lrcText)
    {
        if (string.IsNullOrWhiteSpace(lrcText))
        {
            return null;
        }

        var offsetMs = 0L;
        var offset = OffsetPattern().Match(lrcText);
        if (offset.Success)
        {
            offsetMs = long.Parse(offset.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        var lines = new List<(long TimeMs, string Text)>();
        foreach (var raw in lrcText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var matches = TimestampPattern().Matches(line);
            if (matches.Count == 0)
            {
                continue; // 元数据标签行([ti:][ar:]…)与纯说明行不进歌词轴。
            }

            var text = TimestampPattern().Replace(line, string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            foreach (var match in matches.Cast<Match>())
            {
                var minutes = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var seconds = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var fraction = match.Groups[3].Success
                    ? long.Parse(match.Groups[3].Value.PaddingRight(3), CultureInfo.InvariantCulture)
                    : 0L;
                var timeMs = (minutes * 60 + seconds) * 1000 + fraction + offsetMs;
                lines.Add((Math.Max(0, timeMs), text));
            }
        }

        if (lines.Count == 0)
        {
            return null;
        }

        lines.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return new LyricsLookup.Lyrics(lines, Synced: true);
    }
}

internal static class PaddingExtensions
{
    public static string PaddingRight(this string text, int total) =>
        text.Length >= total ? text : text.PadRight(total, '0');
}
