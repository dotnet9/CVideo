using System.Text;

namespace CVideo.Playback.Subtitles;

/// <summary>
/// 字幕文件装载:同目录外挂发现 + 编码兜底(BOM → 严格 UTF-8 → GB18030)。
/// 中文老字幕常是 GBK 系,直接按 UTF-8 读会出乱码。
/// </summary>
public static class SubtitleLoader
{
    private static readonly string[] SubtitleExtensions = [".srt", ".ass", ".ssa", ".vtt"];

    static SubtitleLoader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>找同名与「同名.*」字幕文件;命名优先 srt > ass > ssa > vtt。</summary>
    public static IReadOnlyList<string> FindSidecarFiles(string mediaFile)
    {
        var stem = Path.GetFileNameWithoutExtension(mediaFile);
        var directory = Path.GetDirectoryName(mediaFile) ?? ".";
        var found = new List<string>();

        foreach (var extension in SubtitleExtensions)
        {
            var candidate = Path.Combine(directory, stem + extension);
            if (File.Exists(candidate))
            {
                found.Add(candidate);
            }
        }

        // 「Movie.chs.srt」这类带语言尾巴的也收进来,排在同名之后。
        foreach (var file in Directory.EnumerateFiles(directory, stem + ".*"))
        {
            if (SubtitleExtensions.Contains(Path.GetExtension(file).ToLowerInvariant())
                && !found.Contains(file, StringComparer.OrdinalIgnoreCase))
            {
                found.Add(file);
            }
        }

        return found;
    }

    public static SubtitleTrack? LoadFile(string path)
    {
        try
        {
            return SubtitleParser.Parse(Decode(File.ReadAllBytes(path)), path);
        }
        catch (Exception ex) when (ex is IOException or DecoderFallbackException or ArgumentException)
        {
            return null;
        }
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return new UTF8Encoding(false).GetString(bytes[3..]);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }
}
