namespace CVideo.Core.Media;

/// <summary>
/// 时间轴总览纯逻辑(离线可测):月计数按年归组(年合计=各月和,年内月份倒序,年份倒序);
/// 样张均匀抽帧——按拍摄顺序等距取 n 张(首尾必含),不足全取,四舍五入撞索引去重。
/// </summary>
public static class TimelineGrouping
{
    /// <summary>月计数 → 年卡片(年份倒序;months 为该年内月份倒序,供逐月下钻)。</summary>
    public static IReadOnlyList<(string Year, int Count, IReadOnlyList<string> Months)> GroupMonthsByYear(
        IReadOnlyList<(string Month, int Count)> monthCounts)
    {
        return monthCounts
            .Where(m => m.Month.Length >= 4)
            .GroupBy(m => m.Month[..4])
            .OrderByDescending(group => group.Key)
            .Select(group => (group.Key,
                group.Sum(m => m.Count),
                (IReadOnlyList<string>)group.OrderByDescending(m => m.Month).Select(m => m.Month).ToList()))
            .ToList();
    }

    /// <summary>从按拍摄时间升序的 Id 序列里等距抽 n 张;首尾必含,不足全取。</summary>
    public static IReadOnlyList<string> PickSpread(IReadOnlyList<string> orderedIds, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        if (orderedIds.Count <= count)
        {
            return orderedIds.ToList();
        }

        var picked = Enumerable.Range(0, count)
            .Select(i => orderedIds[(int)Math.Round(i * (double)(orderedIds.Count - 1) / (count - 1))])
            .Distinct()
            .ToList();
        // 撞索引去重后可能少于 n:从尾部补未选过的,保证张数尽量接近请求值。
        if (picked.Count < count)
        {
            picked.AddRange(orderedIds.Where(id => !picked.Contains(id))
                .Take(count - picked.Count));
        }

        return picked;
    }
}
