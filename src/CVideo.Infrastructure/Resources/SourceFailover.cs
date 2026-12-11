using CVideo.Content.Resources;

namespace CVideo.Infrastructure.Resources;

/// <summary>
/// 资源站点多源故障转移(纯逻辑,离线可测):
/// 首选源打头、其余按原顺序兜底;换源后 id 不可复用,按名重搜取同名条目。
/// </summary>
public static class SourceFailover
{
    /// <summary>尝试顺序:preferred 排头(不在列表则整体原序),其余保持原顺序。</summary>
    public static IReadOnlyList<ResourceSource> Order(
        IReadOnlyList<ResourceSource> sources, ResourceSource? preferred)
    {
        if (preferred is null)
        {
            return sources;
        }

        return [preferred, .. sources.Where(s => s.Id != preferred.Id)];
    }

    /// <summary>
    /// 跨源按名挑条目:精确等名(忽略大小写)优先,其次包含名;都不中给 null。
    /// </summary>
    public static CmsVodSummary? PickMatch(IReadOnlyList<CmsVodSummary> items, string name)
    {
        if (name.Length == 0)
        {
            return null;
        }

        return items.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? items.FirstOrDefault(item => item.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
                || name.Contains(item.Name, StringComparison.OrdinalIgnoreCase));
    }
}
