namespace CVideo.Core.Layout;

/// <summary>
/// 缩略图档位:不为请求尺寸无限生成,只维护有限几档、显示端再缩放。
/// 值即该档的最长边像素。
/// </summary>
public enum ThumbnailTier
{
    Tiny = 96,
    Small = 256,
    Medium = 512,
    Large = 1024,
}

public static class ThumbnailTierExtensions
{
    /// <summary>为请求的最长边挑选「足够且最小」的档位。</summary>
    public static ThumbnailTier ForLongestEdge(int longestEdge) =>
        longestEdge <= (int)ThumbnailTier.Tiny ? ThumbnailTier.Tiny
        : longestEdge <= (int)ThumbnailTier.Small ? ThumbnailTier.Small
        : longestEdge <= (int)ThumbnailTier.Medium ? ThumbnailTier.Medium
        : ThumbnailTier.Large;
}
