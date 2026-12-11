using System.Globalization;
using System.Text.RegularExpressions;

namespace CVideo.Playback.Ffmpeg;

/// <summary>片头片尾探测结果(秒):片尾可能为 null(未见结尾静音);探测不到整体返回 null。</summary>
public sealed record IntroSkipResult(double? IntroEnd, double? OutroStart);

/// <summary>
/// 片头/片尾探测(ffmpeg silencedetect,解析离线可测):
/// 片头 = 开头 10s 内起、结束落在 [15s, 900s] 的第一段静音(OP 前的黑场/静音);
/// 片尾 = 静音段起点落在 [时长-900s, 时长) 的最后一段。纯解析 + 一次 ffmpeg 调用。
/// </summary>
public static partial class IntroSkipper
{
    public const int MaxRangeSeconds = 900;
    private const double IntroStartMax = 10;
    private const double IntroEndMin = 15;

    [GeneratedRegex(@"silence_start:\s*(-?[\d.]+)")]
    private static partial Regex StartPattern();

    [GeneratedRegex(@"silence_end:\s*(-?[\d.]+)")]
    private static partial Regex EndPattern();

    /// <summary>对本地媒体跑 silencedetect 并解析(调用方自带时长;网络源与直播不适用)。</summary>
    public static async Task<IntroSkipResult?> AnalyzeAsync(
        FfmpegPaths paths, string mediaPath, double durationSeconds,
        CancellationToken cancellationToken = default)
    {
        var arguments = $"-hide_banner -i \"{mediaPath}\" -af silencedetect=noise=-50dB:d=2 -f null -";
        var result = await FfmpegRunner.RunAsync(paths, arguments, cancellationToken).ConfigureAwait(false);
        return Parse(result.StdError, durationSeconds);
    }

    public static IntroSkipResult? Parse(string silencedetectLog, double durationSeconds)
    {
        var starts = StartPattern().Matches(silencedetectLog)
            .Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();
        var ends = EndPattern().Matches(silencedetectLog)
            .Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();

        double? introEnd = null;
        var pairCount = Math.Min(starts.Count, ends.Count);
        for (var i = 0; i < pairCount; i++)
        {
            if (starts[i] <= IntroStartMax && ends[i] is >= IntroEndMin and <= MaxRangeSeconds)
            {
                introEnd = ends[i];
                break;
            }
        }

        double? outroStart = null;
        for (var i = starts.Count - 1; i >= 0; i--)
        {
            if (durationSeconds > 0 && starts[i] >= durationSeconds - MaxRangeSeconds && starts[i] < durationSeconds)
            {
                outroStart = starts[i];
                break;
            }
        }

        return introEnd is null && outroStart is null ? null : new IntroSkipResult(introEnd, outroStart);
    }
}
