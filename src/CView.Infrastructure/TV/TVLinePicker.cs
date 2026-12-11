namespace CVideo.Infrastructure.TV;

/// <summary>
/// 同名频道跨源线路挑选(纯逻辑,离线可测):
/// 台名归一(去空白与符号,小写,"CCTV-1 综合" = "cctv1综合");
/// 备用线路 = 同归一台名的其他 URL,当前播放列表的线路排前(用户心智里本源最熟),上限截断。
/// </summary>
public static class TVLinePicker
{
    public static string NormalizeName(string name) =>
        string.Concat(name.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit));

    public static IReadOnlyList<string> PickLines(
        IReadOnlyList<(string Name, string PlaylistId, string Url)> channels,
        string channelName, string preferredUrl, string preferredPlaylistId, int max = 3)
    {
        if (max <= 0)
        {
            return [];
        }

        var key = NormalizeName(channelName);
        if (key.Length == 0)
        {
            return [];
        }

        var matches = channels
            .Where(c => NormalizeName(c.Name) == key && c.Url != preferredUrl)
            .ToList();
        var lines = matches
            .Where(c => c.PlaylistId == preferredPlaylistId)
            .Select(c => c.Url)
            .Concat(matches.Where(c => c.PlaylistId != preferredPlaylistId).Select(c => c.Url))
            .Take(max);
        return lines.ToList();
    }
}
