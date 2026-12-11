using CVideo.Core.Media;

namespace CVideo.Core.Imaging;

/// <summary>
/// 查重组的保留建议(纯逻辑,离线可测,对齐上游 pickBest 加权思路):
/// 收藏 &gt; 评分 &gt; 分辨率+文件大小 &gt; 先入库;模糊副本先剔除(全模糊才回退);
/// 组内按「建议保留优先」排序,KeepId 恒为首位。
/// </summary>
public static class DuplicateAdvisor
{
    /// <summary>
    /// 给一组候选挑建议保留项并排序。返回 KeepId(首位)与排序后的全部 Id;
    /// 候选不足 2 张时原样返回(KeepId = 首张)。
    /// </summary>
    public static (string KeepId, IReadOnlyList<string> OrderedIds) PickKeep(
        IReadOnlyList<AssetRecord> candidates,
        IReadOnlySet<string>? blurryIds = null)
    {
        if (candidates.Count == 0)
        {
            throw new ArgumentException("查重组候选不能为空。", nameof(candidates));
        }

        var pool = blurryIds is { Count: > 0 }
            ? candidates.Where(a => !blurryIds.Contains(a.Id)).ToList()
            : candidates.ToList();
        if (pool.Count == 0)
        {
            pool = candidates.ToList(); // 全是模糊副本:回退全员竞争。
        }

        var ordered = pool
            .OrderByDescending(Score)
            .ThenBy(a => a.AddedAt)
            .ToList();
        var keepId = ordered[0].Id;
        var rest = candidates.Where(a => a.Id != keepId).Select(a => a.Id).ToList();
        return (keepId, [keepId, .. rest]);
    }

    /// <summary>保留分:收藏 +1e9、评分星级 +1e8/星、像素 + 文件×0.001;平分取先入库(调用方 ThenBy)。</summary>
    public static double Score(AssetRecord asset) =>
        (asset.Favorite ? 1e9 : 0)
        + asset.Rating * 1e8
        + (double)asset.PixelWidth * asset.PixelHeight
        + asset.FileSize * 0.001;
}
