namespace CVideo.Core.Media;

/// <summary>
/// 图库资产记录:与 SQLite 的 assets 表一一对应。
/// Id 用「图库内相对路径」——稳定、可读、重扫即可对账;
/// 时间戳统一 Unix 秒;EXIF 提纯列(相机/镜头/曝光三要素)扫描时读入,重扫自动补齐旧库。
/// </summary>
public sealed record AssetRecord(
    string Id,
    string FileName,
    long CapturedAt,
    long AddedAt,
    int PixelWidth,
    int PixelHeight,
    long FileSize,
    AssetKind Kind,
    bool IsDeleted,
    bool Favorite = false,
    string? Sha256 = null,
    int Rating = 0,
    int Flag = 0,
    string Label = "",
    string? Camera = null,
    string? Lens = null,
    double? Aperture = null,
    double? ExposureSeconds = null,
    int Iso = 0,
    double? FocalLengthMm = null,
    bool IsHidden = false,
    double? GeoLat = null,
    double? GeoLon = null)
{
    /// <summary>未删除资产才参与浏览;回收站由 deleted_at 承载。</summary>
    public bool IsVisible => !IsDeleted;
}
