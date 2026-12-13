namespace CVideo.Content.Hongguo;

/// <summary>
/// hongguo:// 寻址与本地缓存文件名:分集按画质分目录缓存(hongguo-cache/720p/第001集.mp4),
/// 换画质不互相覆盖、已下过的画质秒切;已存在即视为下载解密完成,直接播本地文件
/// (红果原始流是 CENC 加密,必须经 ohg+ffmpeg 解密)。
/// </summary>
public static class HongguoCache
{
    private const string Scheme = "hongguo://";

    /// <summary>ohg download 的 --quality 取值档位(界面芯片顺序即此顺序)。</summary>
    public static readonly string[] Qualities = ["1080p", "720p", "540p", "480p", "360p"];

    /// <summary>分集寻址串,塞进 WCEpisode.PageUrl 供 StreamAsync 反解。</summary>
    public static string PageUrl(string seriesId, int number) => $"{Scheme}{seriesId}/{number}";

    public static bool TryParsePageUrl(string? url, out string seriesId, out int number)
    {
        seriesId = string.Empty;
        number = 0;
        if (string.IsNullOrEmpty(url) || !url.StartsWith(Scheme, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = url[Scheme.Length..];
        var slash = rest.IndexOf('/');
        if (slash <= 0 || !int.TryParse(rest[(slash + 1)..], out number) || number <= 0)
        {
            return false;
        }

        seriesId = rest[..slash];
        return seriesId.Length > 0;
    }

    /// <summary>画质目录名即 ohg --quality 值;未知画质按原样落子目录。</summary>
    public static string QualityDirName(string quality) => quality.Trim().ToLowerInvariant();

    public static string FileNameFor(int number) => $"第{number:D3}集.mp4";

    public static string CachedPath(string cacheDir, string quality, int number) =>
        Path.Combine(cacheDir, QualityDirName(quality), FileNameFor(number));

    public static bool IsCached(string cacheDir, string quality, int number)
    {
        var path = CachedPath(cacheDir, quality, number);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }
}
