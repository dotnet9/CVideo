using System.Text.Json;
using CVideo.Playback.Ffmpeg;

namespace CVideo.Playback.Probe;

/// <summary>
/// ffprobe 探针:读容器、视频/音频编码、HDR 与隔行标记,
/// 产出 <see cref="MediaTrackInfo" /> 供直连判定与播放引擎选路。
/// </summary>
public static class MediaProbe
{
    private static readonly HashSet<string> HdrTransfers = new(StringComparer.Ordinal)
        { "smpte2084", "arib-std-b67" };

    private static readonly HashSet<string> ProgressiveFields = new(StringComparer.Ordinal)
        { "progressive", "unknown", "" };

    public static async Task<MediaTrackInfo?> ProbeAsync(
        FfmpegPaths paths, string mediaFile, CancellationToken cancellationToken = default)
    {
        var arguments =
            $"-v quiet -print_format json -show_format -show_streams \"{mediaFile}\"";
        var result = await FfmpegRunner.RunAsync(paths.Ffprobe, arguments, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Success)
        {
            return null;
        }

        return Parse(result.StdOut);
    }

    /// <summary>解析 ffprobe 的 JSON 输出;公开以便对采样数据做单测。</summary>
    public static MediaTrackInfo? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        string container = string.Empty;
        if (root.TryGetProperty("format", out var format)
            && format.TryGetProperty("format_name", out var formatName))
        {
            container = formatName.GetString() ?? string.Empty;
        }

        string videoCodec = string.Empty;
        string audioCodec = string.Empty;
        var isHdr = false;
        var isInterlaced = false;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var type = stream.TryGetProperty("codec_type", out var codecType)
                    ? codecType.GetString()
                    : null;
                var codec = stream.TryGetProperty("codec_name", out var codecName)
                    ? codecName.GetString() ?? string.Empty
                    : string.Empty;

                if (type == "video" && videoCodec.Length == 0)
                {
                    videoCodec = codec;
                    isHdr |= IsHdr(stream);
                    isInterlaced |= IsInterlaced(stream);
                }
                else if (type == "audio" && audioCodec.Length == 0)
                {
                    audioCodec = codec;
                }
            }
        }

        if (videoCodec.Length == 0 && audioCodec.Length == 0)
        {
            return null;
        }

        return new MediaTrackInfo(container, videoCodec, audioCodec, isHdr, isInterlaced);
    }

    private static bool IsHdr(JsonElement stream)
    {
        if (stream.TryGetProperty("color_transfer", out var transfer)
            && transfer.ValueKind == JsonValueKind.String
            && HdrTransfers.Contains(transfer.GetString()!))
        {
            return true;
        }

        return stream.TryGetProperty("color_primaries", out var primaries)
            && primaries.ValueKind == JsonValueKind.String
            && primaries.GetString() == "bt2020";
    }

    private static bool IsInterlaced(JsonElement stream)
    {
        var fieldOrder = stream.TryGetProperty("field_order", out var order)
            ? order.GetString() ?? string.Empty
            : string.Empty;
        return !ProgressiveFields.Contains(fieldOrder);
    }
}
