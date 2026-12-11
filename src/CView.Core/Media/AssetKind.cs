namespace CVideo.Core.Media;

/// <summary>资产类型:照片与视频是两类一等公民,后续按需细分(实况、截屏等)。</summary>
public enum AssetKind
{
    Image,
    Video,
}

public static class AssetKindExtensions
{
    /// <summary>按文件扩展名判定类型;返回 null 表示不是受支持的媒体文件。</summary>
    public static AssetKind? FromExtension(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff" => AssetKind.Image,
            ".mp4" or ".mov" or ".m4v" or ".mkv" or ".avi" or ".webm" => AssetKind.Video,
            _ => null,
        };
    }
}
