using System.Text.RegularExpressions;

namespace CVideo.Playback.Subtitles;

/// <summary>单条字幕:起止毫秒与已清洗文本(去掉标记标签、换行转空格保留语义)。</summary>
public sealed record SubtitleCue(long StartMs, long EndMs, string Text);

/// <summary>整条字幕轨。</summary>
public sealed record SubtitleTrack(IReadOnlyList<SubtitleCue> Cues, string Format);

/// <summary>
/// 外挂字幕解析:srt / vtt / ass / ssa。
/// 时间统一毫秒;srt/vtt 去标记标签,ass/ssa 去覆盖标签并把 \N 折成换行。
/// 解析是纯函数,坏块跳过不抛错。
/// </summary>
public static partial class SubtitleParser
{
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"\{\\[^}]*\}")]
    private static partial Regex AssOverridePattern();

    [GeneratedRegex(@"^\s*(\d+):(\d{1,2}):(\d{1,2})[,.](\d{1,3})\s*-->\s*(\d+):(\d{1,2}):(\d{1,2})[,.](\d{1,3})")]
    private static partial Regex SrtTimingPattern();

    /// <summary>VTT 的小时段可省略:MM:SS.mmm 也合法。</summary>
    [GeneratedRegex(@"^\s*(?:(\d+):)?(\d{1,2}):(\d{1,2})\.(\d{1,3})\s*-->\s*(?:(\d+):)?(\d{1,2}):(\d{1,2})\.(\d{1,3})")]
    private static partial Regex VttTimingPattern();

    public static SubtitleTrack Parse(string content, string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".ass" or ".ssa" => ParseAss(content, extension[1..].ToUpperInvariant()),
            ".vtt" => ParseWebVtt(content),
            _ => ParseSrt(content),
        };
    }

    private static SubtitleTrack ParseSrt(string content)
    {
        var cues = new List<SubtitleCue>();
        foreach (var block in SplitBlocks(content))
        {
            var lines = block.Split('\n');
            var timingIndex = Array.FindIndex(lines, l => SrtTimingPattern().IsMatch(l));
            if (timingIndex < 0)
            {
                continue;
            }

            var (start, end) = ReadSrtTiming(lines[timingIndex]);
            var text = string.Join('\n', lines[(timingIndex + 1)..])
                .Replace("\r", string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            cues.Add(new SubtitleCue(start, end, TagPattern().Replace(text, string.Empty)));
        }

        cues.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return new SubtitleTrack(cues, "SRT");
    }

    private static SubtitleTrack ParseWebVtt(string content)
    {
        var cues = new List<SubtitleCue>();
        foreach (var block in SplitBlocks(content))
        {
            var lines = block.Split('\n');
            var timingIndex = Array.FindIndex(lines, l => VttTimingPattern().IsMatch(l));
            if (timingIndex < 0)
            {
                continue;
            }

            var match = VttTimingPattern().Match(lines[timingIndex]);
            long start = ToMs(match.Groups[1], match.Groups[2], match.Groups[3], match.Groups[4].Value);
            long end = ToMs(match.Groups[5], match.Groups[6], match.Groups[7], match.Groups[8].Value);
            var text = string.Join('\n', lines[(timingIndex + 1)..])
                .Replace("\r", string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            cues.Add(new SubtitleCue(start, end, TagPattern().Replace(text, string.Empty)));
        }

        cues.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return new SubtitleTrack(cues, "WEBVTT");
    }

    private static SubtitleTrack ParseAss(string content, string format)
    {
        var cues = new List<SubtitleCue>();
        string[] fields = ["layer", "start", "end", "style", "name", "marginl", "marginr", "marginv", "effect", "text"];

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').Trim();
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase)
                && line.Contains("Start", StringComparison.OrdinalIgnoreCase))
            {
                // 事件区字段顺序以 Format 行为准,小写比对。
                var names = line["Format:".Length..].Split(',', StringSplitOptions.TrimEntries);
                fields = names.Select(n => n.ToLowerInvariant()).ToArray();
                continue;
            }

            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var values = line["Dialogue:".Length..].Split(',');
            var startIndex = Array.IndexOf(fields, "start");
            var endIndex = Array.IndexOf(fields, "end");
            var textIndex = Array.IndexOf(fields, "text");
            if (startIndex < 0 || endIndex < 0 || textIndex < 0 || values.Length <= textIndex)
            {
                continue;
            }

            if (!TryReadAssTime(values[startIndex], out var start)
                || !TryReadAssTime(values[endIndex], out var end))
            {
                continue;
            }

            // text 是最后一个字段,自身可能含逗号:把剩余全部并回。
            var text = string.Join(',', values[textIndex..])
                .Replace("\\N", "\n").Replace("\\n", "\n");
            text = AssOverridePattern().Replace(text, string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            cues.Add(new SubtitleCue(start, end, text));
        }

        cues.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return new SubtitleTrack(cues, format);
    }

    private static (long Start, long End) ReadSrtTiming(string line)
    {
        var match = SrtTimingPattern().Match(line);
        if (!match.Success)
        {
            return (0, 0);
        }

        long start = ToMs(match.Groups[1], match.Groups[2], match.Groups[3], match.Groups[4].Value);
        long end = ToMs(match.Groups[5], match.Groups[6], match.Groups[7], match.Groups[8].Value);
        return (start, end);
    }

    private static IEnumerable<string> SplitBlocks(string content) =>
        content.Replace("\r\n", "\n").Replace("\r", "\n")
            .Split(["\n\n"], StringSplitOptions.RemoveEmptyEntries);

    private static long ToMs(Group hours, Group minutes, Group seconds, string fraction)
    {
        var fractionMs = fraction.Length switch
        {
            1 => int.Parse(fraction) * 100,
            2 => int.Parse(fraction) * 10,
            _ => int.Parse(fraction[..3].PadRight(3, '0')),
        };
        var hourValue = hours.Success ? int.Parse(hours.Value) : 0;
        return hourValue * 3_600_000
            + int.Parse(minutes.Value) * 60_000
            + int.Parse(seconds.Value) * 1_000
            + fractionMs;
    }

    private static bool TryReadAssTime(string value, out long ms)
    {
        // ass 时间:H:MM:SS.CC(百分秒)
        var parts = value.Trim().Split(':');
        if (parts.Length != 3 || !double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            ms = 0;
            return false;
        }

        ms = int.Parse(parts[0]) * 3_600_000
            + int.Parse(parts[1]) * 60_000
            + (long)Math.Round(seconds * 1_000);
        return true;
    }
}
