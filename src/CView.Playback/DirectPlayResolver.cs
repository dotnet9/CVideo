namespace CVideo.Playback;

/// <summary>
/// 直连判定:什么组合可以不经 ffmpeg、直接交给系统播放器播。
/// 规则对齐参考实现:原生容器 + 常见编码 + 非隔行 + 非 HDR 映射场景;其余走管道引擎。
/// </summary>
public static class DirectPlayResolver
{
    private static readonly HashSet<string> DirectContainers = new(StringComparer.Ordinal)
        { "mp4", "mov", "m4v" };

    private static readonly HashSet<string> DirectVideoCodecs = new(StringComparer.Ordinal)
        { "h264", "hevc", "vp9", "av1" };

    private static readonly HashSet<string> DirectAudioCodecs = new(StringComparer.Ordinal)
        { "aac", "mp3", "alac", "opus", "flac" };

    public static bool CanPlayDirect(MediaTrackInfo info)
    {
        return ContainsAny(DirectContainers, info.Container)
            && DirectVideoCodecs.Contains(Normalize(info.VideoCodec))
            && (info.AudioCodec.Length == 0
                || DirectAudioCodecs.Contains(Normalize(info.AudioCodec)))
            && !info.IsInterlaced
            && !info.IsHdr;
    }

    /// <summary>容器名形如「mov,mp4,m4a,3gp」,命中任意一个即可。</summary>
    private static bool ContainsAny(HashSet<string> candidates, string names) =>
        Normalize(names)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(candidates.Contains);

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
}
