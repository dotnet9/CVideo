using CVideo.Core.Media;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// 图库分组纯逻辑:场景 = 标签聚组(忽略大小写,张数倒序,空标签跳过);
/// 时段 = 拍摄时间按 gapDays 切段,零散单张(不足 minPhotos)不成段,返回时间倒序。
/// </summary>
public sealed class GalleryGroupingTests
{
    [Fact]
    public void SceneClusters_GroupsCaseInsensitive_CountsDescending()
    {
        var tagged = new (string AssetId, string? TopTag)[]
        {
            ("a", "海边"), ("b", "海边"), ("c", "海边"),
            ("d", "Bike"), ("e", "bike"),
        };

        var clusters = GalleryGrouping.SceneClusters(tagged);

        Assert.Equal(2, clusters.Count);
        Assert.Equal(("海边", 3), clusters[0]);           // 张数倒序在前
        Assert.Equal(("Bike", 2), clusters[1]);           // 展示取首见写法
    }

    [Fact]
    public void SceneClusters_SkipsBlankTags_NeedsTwoPhotos()
    {
        // 契约:≥2 张才成组;空标签跳过。
        var clusters = GalleryGrouping.SceneClusters(
            [("a", "山"), ("b", "山"), ("c", ""), ("d", null), ("e", "  ")]);
        Assert.Single(clusters);
        Assert.Equal(("山", 2), clusters[0]);
    }

    [Fact]
    public void TripClusters_SplitsOnGap_DropsLonelyPhotos()
    {
        var day = 24 * 3_600_000L;
        var hour = 3_600_000L;
        // 出行 3 张(12 小时一张;时间戳必须 > 0,0 被视为无效) + 零散 1 张(第 40 天) + 再出行 2 张(第 80 天)。
        long[] captured =
        [
            hour, 13 * hour, 25 * hour,
            40 * day,
            80 * day, 80 * day + 12 * hour,
        ];

        var trips = GalleryGrouping.TripClusters(captured, gapDays: 2, minPhotos: 2);

        Assert.Equal(2, trips.Count);
        Assert.Equal((80 * day, 80 * day + 12 * hour, 2), trips[0]); // 时间倒序:新出行在前
        Assert.Equal((hour, 25 * hour, 3), trips[1]);
    }

    [Fact]
    public void TripClusters_IgnoresNonPositiveTimestamps()
    {
        var day = 24 * 3_600_000L;
        var trips = GalleryGrouping.TripClusters([0, -5, 10 * day, 10 * day + 3_600_000L], gapDays: 2, minPhotos: 2);
        Assert.Single(trips);
        Assert.Equal(2, trips[0].Count);
    }
}
