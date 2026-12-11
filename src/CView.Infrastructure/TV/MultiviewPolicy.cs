namespace CVideo.Infrastructure.TV;

/// <summary>
/// 多画面规则(纯逻辑,离线可测):仅 HLS 直播流可入(原生 ts 流多路解码内存与音频竞争不可控,
/// 上游同款限制),上限 4 路,重复频道拒绝。
/// </summary>
public static class MultiviewPolicy
{
    public const int MaxCells = 4;

    /// <summary>可入格返回 null;否则返回给用户看的拒绝原因。</summary>
    public static string? Validate(TVChannel? channel, int currentCount, IEnumerable<string> addedIds)
    {
        if (channel is null)
        {
            return "先选一个频道。";
        }

        if (currentCount >= MaxCells)
        {
            return $"多画面最多 {MaxCells} 路;先关一路再加。";
        }

        if (!channel.IsHls)
        {
            return "多画面只支持 HLS 频道(原生流多路解码不稳)。";
        }

        if (addedIds.Contains(channel.Id))
        {
            return "该频道已在多画面里。";
        }

        return null;
    }
}
