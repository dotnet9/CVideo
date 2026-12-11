namespace CVideo.Infrastructure.Cinema;

/// <summary>
/// 追剧口径(纯逻辑,离线可测):在看 = 看过且未看完;更新流 = 入库时间在窗口内。
/// 影院墙的「追剧」分类与「本周入库」筛选都走这里。
/// </summary>
public static class CinemaFollow
{
    public const long DayMs = 24 * 3_600_000L;

    /// <summary>在看:至少看过一集且还有没看的。</summary>
    public static bool IsFollowing(int watchedEpisodes, int totalEpisodes) =>
        watchedEpisodes > 0 && watchedEpisodes < totalEpisodes;

    /// <summary>入库时间在近 N 天内(AddedAt=0 的旧行不算,避免整库老片混进更新流)。</summary>
    public static bool AddedWithinDays(long addedAtMs, long nowMs, int days) =>
        addedAtMs > 0 && nowMs >= addedAtMs && nowMs - addedAtMs <= days * DayMs;
}
