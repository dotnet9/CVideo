namespace CView.Playback.Arc;

/// <summary>
/// 容器 / 编码 → MIME+codecs 串(HTML canPlayType 口径):
/// Arc 系统内核用它按「容器+编码」查询本机真实解码能力(tkcode_video 的 CanPlay)。
/// ffprobe 的编解码名与 RFC codecs 参数的映射表在这里,只收直读相关的常见组合。
/// </summary>
public static class ArcMime
{
    /// <summary>HLS 播放列表的 MIME;桌面 Media Foundation 不接 HLS,路由层显式落 libvlc。</summary>
    public const string Hls = "application/vnd.apple.mpegurl";

    /// <summary>Matroska 的 MIME;M26 规格「mkv 一律 libvlc」,路由层网络直链同样排除。</summary>
    public const string Matroska = "video/x-matroska";

    /// <summary>容器映射,数组顺序即优先级:mp4 排在 mov 之前——
    /// ffprobe 对 .mp4 报的 format_name 是「mov,mp4,m4a,3gp」,同一串按主流变体 video/mp4 选。</summary>
    private static readonly (string Key, string Mime)[] Containers =
    [
        ("mp4", "video/mp4"),
        ("m4v", "video/mp4"),
        ("mov", "video/quicktime"),
        ("mkv", "video/x-matroska"),
        ("webm", "video/webm"),
        ("ts", "video/mp2t"),
        ("avi", "video/x-msvideo"),
        ("wmv", "video/x-ms-wmv"),
        ("flv", "video/x-flv"),
        ("m3u8", Hls),
    ];

    private static readonly Dictionary<string, string> VideoCodecs = new(StringComparer.Ordinal)
    {
        ["h264"] = "avc1",
        ["hevc"] = "hvc1",
        ["vp9"] = "vp09",
        ["av1"] = "av01",
        ["wmv3"] = "wmv3",
        ["wvc1"] = "wvc1",
    };

    private static readonly Dictionary<string, string> AudioCodecs = new(StringComparer.Ordinal)
    {
        ["aac"] = "mp4a.40.2",
        ["mp3"] = "mp3",
        ["opus"] = "opus",
        ["flac"] = "flac",
        ["alac"] = "alac",
        ["ac3"] = "ac-3",
        ["eac3"] = "ec-3",
    };

    /// <summary>
    /// 由轨道画像组 MIME;容器不认识返回 null(调用方放弃 Arc 选路)。
    /// 例:mp4+h264+aac → <c>video/mp4; codecs="avc1, mp4a.40.2"</c>。
    /// </summary>
    public static string? For(MediaTrackInfo info)
    {
        var container = ContainerMime(info.Container);
        if (container is null)
        {
            return null;
        }

        var codecs = new List<string>();
        if (FirstKnown(info.VideoCodec, VideoCodecs) is { } video)
        {
            codecs.Add(video);
        }

        if (info.AudioCodec.Length > 0 && FirstKnown(info.AudioCodec, AudioCodecs) is { } audio)
        {
            codecs.Add(audio);
        }

        return codecs.Count == 0
            ? container
            : $"{container}; codecs=\"{string.Join(", ", codecs)}\"";
    }

    /// <summary>路径(本地或 URL,容忍查询串)→ MIME;扩展名不认识返回 null。</summary>
    public static string? ForPath(string path)
    {
        var extension = Path.GetExtension(Uri.UnescapeDataString(new Uri(path).AbsolutePath));
        return extension.Length == 0
            ? null
            : ContainerMime(extension.TrimStart('.'));
    }

    /// <summary>
    /// 容器名形如「mov,mp4,m4a,3gp」(ffprobe 的 format_name 顺序不定):
    /// 按数组优先级逐个映射,取第一个「能匹配任一 token」的映射。
    /// </summary>
    private static string? ContainerMime(string names)
    {
        foreach (var (key, mime) in Containers)
        {
            foreach (var name in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (name.Trim().Equals(key, StringComparison.Ordinal))
                {
                    return mime;
                }
            }
        }

        return null;
    }

    /// <summary>编码只取第一个认识的(ffprobe 报单编码,顺序无关)。</summary>
    private static string? FirstKnown(string names, Dictionary<string, string> map)
    {
        foreach (var name in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (map.TryGetValue(name.Trim().ToLowerInvariant(), out var known))
            {
                return known;
            }
        }

        return null;
    }
}
