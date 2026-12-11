namespace CVideo.Core.Media;

/// <summary>
/// 图库分组(纯逻辑,离线可测):
/// 场景 = 每图最高分端侧标签聚合(≥2 张成组,张数倒序);
/// 时段/旅行 = 拍摄日期连续段(间隔超 gapDays 开新段,≥minPhotos 才算一段)。
/// </summary>
public static class GalleryGrouping
{
    public const long DayMs = 24 * 3_600_000L;

    /// <summary>场景组:标签非空、按张数倒序;同标签忽略大小写归一,展示取首见写法。</summary>
    public static IReadOnlyList<(string Tag, int Count)> SceneClusters(
        IReadOnlyList<(string AssetId, string? TopTag)> tagged)
    {
        var groups = new Dictionary<string, (string Display, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (assetId, tag) in tagged)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (groups.TryGetValue(tag, out var existing))
            {
                groups[tag] = (existing.Display, existing.Count + 1);
            }
            else
            {
                groups[tag] = (tag, 1);
            }
        }

        return groups
            .Where(pair => pair.Value.Count >= 2)
            .OrderByDescending(pair => pair.Value.Count)
            .ThenBy(pair => pair.Value.Display, StringComparer.Ordinal)
            .Select(pair => (pair.Value.Display, pair.Value.Count))
            .ToList();
    }

    /// <summary>
    /// 时段聚类:拍摄时间排序后按「与前张间隔 > gapDays 天」切段;
    /// 不足 minPhotos 的段丢弃(零散单张不成段)。返回按时间倒序的段。
    /// </summary>
    public static IReadOnlyList<(long StartMs, long EndMs, int Count)> TripClusters(
        IEnumerable<long> capturedMs, int gapDays, int minPhotos)
    {
        var ordered = capturedMs.Where(ms => ms > 0).OrderBy(ms => ms).ToList();
        if (ordered.Count == 0)
        {
            return [];
        }

        var gapMs = gapDays * DayMs;
        var clusters = new List<(long Start, long End, int Count)>();
        var start = ordered[0];
        var last = ordered[0];
        var count = 1;
        foreach (var stamp in ordered.Skip(1))
        {
            if (stamp - last > gapMs)
            {
                clusters.Add((start, last, count));
                start = stamp;
                count = 1;
            }
            else
            {
                count++;
            }

            last = stamp;
        }

        clusters.Add((start, last, count));

        return clusters
            .Where(cluster => cluster.Count >= minPhotos)
            .OrderByDescending(cluster => cluster.Start)
            .Select(cluster => (cluster.Start, cluster.End, cluster.Count))
            .ToList();
    }
}
